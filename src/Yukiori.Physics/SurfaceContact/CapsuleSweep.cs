// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Yukiori.Physics.SurfaceContact;

internal readonly record struct Capsule(Segment Spine, double Radius);
internal sealed record SweepBinding(int Start, int End, Segment Rest, Capsule[] Capsules);

// In the moving hip frame, subtract the proximal joint from the cloth. It now
// moves linearly while the limb swings about the origin. Joint origins cannot
// recover twist, a half-turn's plane or extra revolutions between steps.
internal static class CapsuleSweep
{
    private const double Tolerance = ProjectedContacts.DepthTolerance;

    private readonly record struct Turn(Point3 Axis, double Angle)
    {
        public static Turn? Between(Point3 from, Point3 to)
        {
            var cross = from.Cross(to);
            double sine = cross.Length(), cosine = from.Dot(to);
            if (sine <= 1e-14) return cosine < 0 ? null : new Turn();
            return new((1 / sine) * cross, Math.Atan2(sine, cosine));
        }

        public Point3 Rotate(Point3 p, double t)
        {
            if (Angle == 0) return p;
            var (s, c) = Math.SinCos(Angle * t);
            return c * p + s * Axis.Cross(p) + ((1 - c) * Axis.Dot(p)) * Axis;
        }
    }

    private static Point3 Lerp(Point3 a, Point3 b, double t) => a + t * (b - a);

    private readonly record struct Sheet(Point3 A, Point3 B, Point3 C)
    {
        public Sheet(Point3[] points, Face face, Point3 pivot)
            : this(points[face.A] - pivot, points[face.B] - pivot, points[face.C] - pivot) { }

        public Point3 Blend(Point3 w) => w.X * A + w.Y * B + w.Z * C;
        public Sheet Slice(Sheet weights) => new(Blend(weights.A), Blend(weights.B), Blend(weights.C));

        public Sheet At(Sheet end, double t) =>
            new(Lerp(A, end.A, t), Lerp(B, end.B, t), Lerp(C, end.C, t));

        public double Gap(Segment spine, Point3 axis) =>
            Math.Min(A.Dot(axis), Math.Min(B.Dot(axis), C.Dot(axis))) -
            Math.Max(spine.Start.Dot(axis), spine.End.Dot(axis));

        public bool Valid => (B - A).Cross(C - A).Z > ProjectedContacts.MinArea;
    }

    private readonly record struct Approach(Point3 Delta, Point3 Weights)
    {
        public double Distance => Delta.Length();
    }

    // The minimum is either a projection into the face (including a piercing
    // spine), or on one of the three closed edges. Keep cloth barycentrics.
    private static Approach Closest(Segment spine, Sheet sheet)
    {
        var (a, b, c) = sheet;
        var d = spine.End - spine.Start;
        double length2 = d.Dot(d);
        var normal = (b - a).Cross(c - a);
        double area2 = normal.Dot(normal);
        Approach best = default;
        double min = double.PositiveInfinity;
        void Consider(Point3 delta, Point3 weights)
        {
            double square = delta.Dot(delta);
            if (square >= min) return;
            min = square;
            best = new(delta, weights);
        }

        double height = normal.Dot(spine.Start - a), slope = normal.Dot(d);
        if (area2 > 0)
        {
            var p = spine.Start + (slope == 0 ? 0 : Math.Clamp(-height / slope, 0, 1)) * d;
            double v = normal.Dot((p - a).Cross(c - a)) / area2;
            double w = normal.Dot((b - a).Cross(p - a)) / area2;
            if (v >= 0 && w >= 0 && v + w <= 1)
                Consider(a + v * (b - a) + w * (c - a) - p, new(1 - v - w, v, w));
        }

        void Edge(Point3 start, Point3 end, Point3 u, Point3 v)
        {
            var e = end - start;
            var r = start - spine.Start;
            double edge2 = e.Dot(e);
            if (edge2 == 0) return;
            void At(double t)
            {
                var offset = r + t * e;
                double s = length2 == 0 ? 0 : Math.Clamp(offset.Dot(d) / length2, 0, 1);
                Consider(offset - s * d, Lerp(u, v, t));
            }

            At(0);
            At(1);
            At(Math.Clamp(-r.Dot(e) / edge2, 0, 1));
            At(Math.Clamp((d - r).Dot(e) / edge2, 0, 1));
            var cross = e.Cross(d);
            double determinant = cross.Dot(cross);
            if (determinant > 0)
                At(Math.Clamp(-r.Cross(d).Dot(cross) / determinant, 0, 1));
        }

        Point3 x = new(1, 0, 0), y = new(0, 1, 0), z = new(0, 0, 1);
        Edge(a, b, x, y);
        Edge(b, c, y, z);
        Edge(c, a, z, x);
        return best;
    }

    private sealed class Motion
    {
        private readonly Segment start, end, finish;
        private readonly Turn swing;
        private readonly double radius, chordError;
        private readonly ProjectedContacts.Box bounds;

        public Motion(Segment start, Segment end, Turn swing, double radius)
        {
            this.start = start;
            this.end = end;
            this.swing = swing;
            this.radius = radius;
            finish = At(1);
            chordError = Math.Max(Error(start.Start, end.Start), Error(start.End, end.End));

            // Relative to the moving pivot, the cloth is linear but the capsule
            // can bow beyond both endpoint boxes. Include its entire curved path.
            var box = new ProjectedContacts.Box(start).Union(new(finish));
            double margin = radius + chordError + Tolerance;
            bounds = new(box.Left - margin, box.Right + margin, box.Bottom - margin, box.Top + margin);
        }

        private Segment At(double t) => new(swing.Rotate(Lerp(start.Start, end.Start, t), t),
            swing.Rotate(Lerp(start.End, end.End, t), t));

        // For a rotated linear vector R(t)v(t), |p''| <= angle² |v| + 2 angle |v'|.
        // On any interval of width h the chord error is at most max|p''| h²/8.
        private double Error(Point3 a, Point3 b) =>
            swing.Angle * (swing.Angle * Math.Max(a.Length(), b.Length()) + 2 * (b - a).Length()) / 8;

        // Clip in material coordinates at both ends. Linear cloth motion
        // keeps every surviving point on this side throughout the step.
        private static int Clip(ReadOnlySpan<Point3> polygon, Span<Point3> result, Point3 heights, double minimum)
        {
            int count = 0;
            var previous = polygon[^1];
            double a = heights.Dot(previous) - minimum;
            foreach (var current in polygon)
            {
                double b = heights.Dot(current) - minimum;
                if ((a < 0 && b > 0) || (a > 0 && b < 0))
                    result[count++] = Lerp(previous, current, a / (a - b));
                if (b >= 0) result[count++] = current;
                previous = current;
                a = b;
            }
            return count;
        }

        public bool Overlaps(PanelPose before, PanelPose now, Face face, Point3 oldPivot, Point3 pivot)
        {
            static ProjectedContacts.Box Relative(ProjectedContacts.Box box, Point3 p) =>
                new(box.Left - p.X, box.Right - p.X, box.Bottom - p.Y, box.Top - p.Y);
            return bounds.Overlaps(Relative(before.Bounds(face), oldPivot).Union(Relative(now.Bounds(face), pivot)));
        }

        public bool TryHit(Sheet from, Sheet to, Point3 before, Point3 now, out Approach hit)
        {
            hit = default;
            if (!from.Valid || !to.Valid || radius <= Tolerance || before.Max <= 0 || now.Max <= 0) return false;
            var cloth = new ProjectedContacts.Box(from.A, from.B, from.C).Union(new(to.A, to.B, to.C));
            if (!bounds.Overlaps(cloth)) return false;
            ReadOnlySpan<Point3> triangle = [new(1, 0, 0), new(0, 1, 0), new(0, 0, 1)];
            // Static contact owns overlap on this side at either endpoint.
            // Check each endpoint's entire local polygon before triangulating
            // the common region, so a fan diagonal cannot restart contact.
            if (Overlaps(start, from, before, triangle) || Overlaps(finish, to, now, triangle)) return false;
            if (before.Min > 0 && now.Min > 0) return SearchSheet(from, to, out hit);

            // A capsule can reach this side even when its closest point on
            // the uncut face lies across the hip. Emit at most one witness.
            Span<Point3> first = stackalloc Point3[4], polygon = stackalloc Point3[5];
            int n = Clip(triangle, first, before, Tolerance);
            if (n < 3) return false;
            n = Clip(first[..n], polygon, now, Tolerance);
            for (int i = 2; i < n; i++)
            {
                var weights = new Sheet(polygon[0], polygon[i - 1], polygon[i]);
                if (!SearchSheet(from.Slice(weights), to.Slice(weights), out var local)) continue;
                hit = local with { Weights = weights.Blend(local.Weights) };
                return true;
            }
            return false;
        }

        private bool Overlaps(Segment spine, Sheet sheet, Point3 heights, ReadOnlySpan<Point3> triangle)
        {
            if (Closest(spine, sheet).Distance > radius) return false;
            if (heights.Min >= 0) return true;
            Span<Point3> polygon = stackalloc Point3[4];
            int n = Clip(triangle, polygon, heights, 0);
            for (int i = 2; i < n; i++)
            {
                var slice = sheet.Slice(new(polygon[0], polygon[i - 1], polygon[i]));
                if (Closest(spine, slice).Distance <= radius) return true;
            }
            return false;
        }

        private bool SearchSheet(Sheet from, Sheet to, out Approach hit)
        {
            hit = default;
            if (!from.Valid || !to.Valid) return false;
            // Stop once the entire remaining relative travel is below the
            // same geometric tolerance. No fixed number of time samples.
            double travel = Math.Max((start.Start - end.Start).Length(), (start.End - end.End).Length())
                + swing.Angle * Math.Max(Math.Max(start.Start.Length(), end.Start.Length()),
                    Math.Max(end.End.Length(), start.End.Length()))
                + Math.Max((to.A - from.A).Length(), Math.Max((to.B - from.B).Length(), (to.C - from.C).Length()));
            return Search(0, 1, start, finish, out hit);

            bool Search(double lo, double hi, Segment left, Segment right, out Approach contact)
            {
                double mid = (lo + hi) / 2;
                var sheet = from.At(to, mid);
                var spine = At(mid);
                contact = Closest(spine, sheet);
                double distance = contact.Distance;
                if (sheet.Valid && distance < radius - Tolerance) return true;
                if ((hi - lo) * travel <= Tolerance || mid == lo || mid == hi) return false;

                var first = from.At(to, lo);
                var last = from.At(to, hi);
                // Signed projected area is quadratic in time. With both original
                // ends positive, any invalid portion is one connected interval.
                // Only discard subintervals entirely inside it.
                if (!first.Valid && !last.Valid) return false;
                if (distance > 0)
                {
                    // A single separating direction over both ends, expanded by
                    // the curvature bound, excludes the entire time interval.
                    var axis = (1 / distance) * contact.Delta;
                    double gap = Math.Min(first.Gap(left, axis), last.Gap(right, axis));
                    if (gap - chordError * (hi - lo) * (hi - lo) >= radius - 2 * Tolerance) return false;
                }
                return Search(lo, mid, left, spine, out contact) || Search(mid, hi, spine, right, out contact);
            }
        }
    }

    internal static void Collect(Panel mesh, LocalSurface source, int id, PanelPose before, PanelPose now,
        Segment oldAxis, Segment axis, List<Hit> hits)
    {
        var binding = source.Sweep!;
        var rest = (binding.Rest.End - binding.Rest.Start).Unit();
        var start = (oldAxis.End - oldAxis.Start).Unit();
        var end = (axis.End - axis.Start).Unit();
        if (Turn.Between(start, end) is not { } swing) return;

        // Preserve the selected capsule offsets. A coaxial shape needs no
        // roll convention even when the pose is opposite to the rest axis.
        var initial = Turn.Between(rest, start);
        var final = Turn.Between(rest, end);
        Point3? Place(Point3 point, Point3 direction, Turn? rotation)
        {
            var offset = point - binding.Rest.Start;
            if (rotation is { } turn) return turn.Rotate(offset, 1);
            return offset.Cross(rest).Length() <= Tolerance ? rest.Dot(offset) * direction : null;
        }

        foreach (var capsule in binding.Capsules)
        {
            var (a, b) = capsule.Spine;
            if (Place(a, start, initial) is not { } a0 || Place(b, start, initial) is not { } b0 ||
                Place(a, end, final) is not { } a1 || Place(b, end, final) is not { } b1) continue;
            var path = new Motion(new(a0, b0),
                new(swing.Rotate(a1, -1), swing.Rotate(b1, -1)), swing, capsule.Radius);
            foreach (int index in source.AllowedFaces)
            {
                var face = mesh.Faces[index];
                if (!path.Overlaps(before, now, face, oldAxis.Start, axis.Start)) continue;
                before.Load(face);
                now.Load(face);
                Point3 Heights(Point3[] points) => new(points[face.A].Z, points[face.B].Z, points[face.C].Z);
                if (path.TryHit(new(before.Projected, face, oldAxis.Start), new(now.Projected, face, axis.Start),
                    Heights(before.Projected), Heights(now.Projected), out var contact))
                    hits.Add(ProjectedContacts.PointHit(index, id, contact.Weights, source.Side,
                        capsule.Radius - contact.Distance));
            }
        }
    }
}
