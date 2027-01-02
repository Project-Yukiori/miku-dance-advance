// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Yukiori.Physics.SurfaceContact;

internal enum Side { Inside = 1, Outside = -1 }
internal readonly record struct Segment(Point3 Start, Point3 End);
internal readonly record struct Surface(Side Side, Face[] Faces, Segment? Axis = null);
internal readonly record struct Wall(int Sheet, Face Body);
internal sealed record Footprint(Face Body, Point3[] Planes, Point3 Gaps);
internal readonly record struct Witness(Hit First, Hit? Opposite, bool Crease);
internal readonly record struct Hit(int Face, Point3 Weights, int Sign, double Depth, Footprint Patch)
{
    public bool IsSwept => Patch.Body.A < 0;
    public bool IsVertex => Weights.Max >= 1 - ProjectedContacts.ClipSlack;
}

internal static class ProjectedContacts
{
    public const double DepthTolerance = 1e-7;
    private const int PanelPlanes = 3, MaxPlanes = PanelPlanes + 3 + 2 + 1;
    internal const double MinArea = 1e-14;
    public const double ClipSlack = 1e-11;

    private static double Orient(Point3 a, Point3 b, Point3 p) => (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);

    private readonly record struct Triangle(Point3 A, Point3 B, Point3 C)
    {
        public Triangle(Point3[] p, Face f) : this(p[f.A], p[f.B], p[f.C]) { }
        public double Det => Orient(A, B, C);
        public Point3 Heights => new(A.Z, B.Z, C.Z);
        public Point3 Weights(Point3 p, double det) => new(Orient(B, C, p) / det, Orient(C, A, p) / det, Orient(A, B, p) / det);
        public Box Bounds => new(A, B, C);
    }
    internal readonly record struct Box(double Left, double Right, double Bottom, double Top)
    {
        public Box(Point3 a, Point3 b, Point3 c) : this(new(a.X, b.X, c.X), new(a.Y, b.Y, c.Y)) { }
        private Box(Point3 x, Point3 y) : this(x.Min, x.Max, y.Min, y.Max) { }
        public Box Union(Box other) => new(Math.Min(Left, other.Left), Math.Max(Right, other.Right),
            Math.Min(Bottom, other.Bottom), Math.Max(Top, other.Top));
        public bool Overlaps(Box other) =>
            other.Left <= Right && other.Right >= Left && other.Bottom <= Top && other.Top >= Bottom;
    }

    // Establish one winding for the connected sheet, never per frame or per
    // triangle. Keep face indices and use the same corner order for clipping,
    // sweep witnesses, hinge limits and writeback. Support winding is independent.
    internal static Face[] OrientSheet(Face[] sheet, Point3 center, Func<int, Point3> position,
        Func<int, Point3> normal, IEnumerable<Face> surroundings)
    {
        Point3 outward = default;
        foreach (var face in sheet)
        {
            var a = position(face.A);
            var b = position(face.B);
            var c = position(face.C);
            var area = (b - a).Cross(c - a);
            var horizontal = area with { Y = 0 };
            // Require inward geometry about the upright hip axis, contradicted
            // by the authored normals at every corner. Tangents are ambiguous.
            if (horizontal.Dot(a + b + c - 3 * center) >= 0) return sheet;
            foreach (int i in face.Ids)
            {
                var n = normal(i);
                if (!n.IsFinite || n.Dot(area) >= -MinArea || n.Dot(horizontal) >= -MinArea)
                    return sheet;
            }
            outward -= horizontal;
        }
        if (outward.Length() <= MinArea) return sheet;
        var frame = new HipFrame(center, outward.Unit());
        Triangle Project(Face f) => new(frame.Project(position(f.A)),
            frame.Project(position(f.B)), frame.Project(position(f.C)));
        if (!Exposed(sheet, surroundings, Project)) return sheet;
        return Array.ConvertAll(sheet, f => new Face(f.A, f.C, f.B));
    }

    // Conservatively veto possible outer layers and coincident back copies,
    // even when those surfaces have no permission to move. A folded sheet
    // without a common outward projection also keeps its authored winding.
    private static bool Exposed(Face[] sheet, IEnumerable<Face> surroundings, Func<Face, Triangle> project)
    {
        var bounds = project(sheet[0]).Bounds;
        double near = double.PositiveInfinity;
        foreach (var face in sheet)
        {
            var t = project(face);
            if (t.Det >= -MinArea) return false;
            bounds = bounds.Union(t.Bounds);
            near = Math.Min(near, t.Heights.Min);
        }
        if (near <= DepthTolerance) return false;
        foreach (var face in surroundings)
        {
            var t = project(face);
            if (t.Heights.Max >= near - DepthTolerance && bounds.Overlaps(t.Bounds)) return false;
        }
        return true;
    }

    public static List<Hit> Collect(Panel mesh, Point3[] points, Surface[] surfaces)
    {
        var panel = new (Triangle Triangle, Box Bounds)[mesh.Faces.Length];
        for (int i = 0; i < panel.Length; i++)
        {
            var triangle = new Triangle(points, mesh.Faces[i]);
            if (triangle.Det <= MinArea) throw new InvalidDataException("Panel must face outward.");
            panel[i] = (triangle, triangle.Bounds);
        }

        // Retain clearance as well as penetration. A correction toward the opposite
        // surface must respect that surface even if it started clear.
        List<Hit> hits = [];
        foreach (var surface in surfaces)
        {
            if (surface.Side is not (Side.Inside or Side.Outside))
                throw new InvalidDataException("Unknown contact side.");
            int sign = (int)surface.Side;
            if (surface.Axis is Segment s && (!s.Start.IsFinite || !s.End.IsFinite ||
                (s.End - s.Start).Length() <= DepthTolerance))
                throw new InvalidDataException("Invalid clipping segment.");
            if (surface.Faces == null) throw new InvalidDataException("Missing surface faces.");
            foreach (var face in surface.Faces)
            {
                if ((uint)face.A >= points.Length || (uint)face.B >= points.Length || (uint)face.C >= points.Length)
                    throw new InvalidDataException("Invalid surface index.");
                var body = new Triangle(points, face);
                double det = body.Det;
                if (sign * det <= MinArea) continue;
                var bounds = body.Bounds;
                for (int i = 0; i < panel.Length; i++)
                    if (bounds.Overlaps(panel[i].Bounds))
                        Intersect(i, panel[i].Triangle, face, body, det, sign, surface.Axis, hits);
            }
        }
        return hits;
    }

    internal static bool OppositeFacing(Face first, Face second, Point3[] projected)
    {
        double a = new Triangle(projected, first).Det, b = new Triangle(projected, second).Det;
        return Math.Min(a, b) < -MinArea && Math.Max(a, b) > MinArea;
    }

    // A swept witness is a single material point, not a footprint covering
    // the whole triangle. Negative IDs cannot alias a support mesh triangle.
    internal static Hit PointHit(int index, int source, Point3 w, Side side, double depth)
    {
        Point3[] planes = [new(-1, -1, 1), new(1, 0, 0), new(0, 1, 0),
            new(1, 0, -w.Y), new(-1, 0, w.Y), new(0, 1, -w.Z), new(0, -1, w.Z)];
        return new(index, w, (int)side, depth, new(new(~source, index, 0), planes, new(depth, depth, depth)));
    }

    // Local post-skin pass. A projected overlap alone can put a distant, already
    // separated surface on the wrong side. Require a strict mesh crossing first.
    internal static List<Hit> CollectLocal(Panel mesh, Point3[] projected, int[] allowed, Surface surface, double reach,
        List<Hit> clearances, HashSet<Wall>? previousWalls = null)
    {
        var candidates = new List<(int Index, Triangle Triangle, Box Bounds)>();
        foreach (int index in allowed)
        {
            var cloth = new Triangle(projected, mesh.Faces[index]);
            if (cloth.Heights.Max > 0 && cloth.Det > MinArea)
                candidates.Add((index, cloth, cloth.Bounds));
        }
        if (candidates.Count == 0)
        {
            previousWalls?.Clear();
            return [];
        }

        // Keep the existing whole-side support rule. A straddling pair must
        // qualify independently and cannot activate unrelated projected overlaps.
        bool HasWholeSideCrossing()
        {
            foreach (var face in surface.Faces)
            {
                var body = new Triangle(projected, face);
                var bounds = body.Bounds;
                foreach (var (_, cloth, box) in candidates)
                    if (cloth.Heights.Min > 0 && bounds.Overlaps(box) && body.Heights.Min <= cloth.Heights.Max &&
                        body.Heights.Max >= cloth.Heights.Min && Crosses(cloth, body)) return true;
            }
            return false;
        }

        // Only a crossing may drive motion. A clear support can still limit a
        // push from the opposite side, or a previous offset during release.
        bool crossing = HasWholeSideCrossing();
        List<Hit> hits = [], separated = [];
        int sign = (int)surface.Side;
        foreach (var face in surface.Faces)
        {
            var body = new Triangle(projected, face);
            double det = body.Det;
            if (Math.Abs(det) <= MinArea) continue;
            int facing = Math.Sign(det);
            var bounds = body.Bounds;
            foreach (var (index, cloth, box) in candidates)
            {
                if (!bounds.Overlaps(box)) continue;
                bool mixed = cloth.Heights.Min <= 0;
                bool active = facing == sign && (mixed ? Crosses(cloth, body) : crossing);
                // Only the expected side can drive motion. A separated
                // limb behind the sheet can still block a push or a tail
                // into its near wall, irrespective of the limb's role.
                if (!active && (body.Heights.Min > cloth.Heights.Max + reach ||
                    cloth.Heights.Min > body.Heights.Max + reach)) continue;
                Intersect(index, cloth, face, body, det, facing, surface.Axis, active ? hits : separated, mixed);
            }
        }
        // A strict crossing with only a back wall has no driving pressure.
        // Keep its distance bound through tangency and changes in tilt. When
        // this limb is driving, its own far wall must not stop the correction.
        bool driving = hits.Any(h => h.Depth > DepthTolerance);
        int start = clearances.Count;
        foreach (var hit in separated)
        {
            if (hit.Sign == sign)
            {
                if (hit.Depth <= 0 && hit.Depth >= -reach) clearances.Add(hit);
                continue;
            }
            if (driving || Math.Abs(hit.Depth) > reach) continue;
            // On the departing side, only continue a barrier that was
            // actually in the path of travel on the preceding step.
            if (hit.Depth > 0 && previousWalls?.Contains(new(hit.Face, hit.Patch.Body)) != true) continue;
            clearances.Add(hit with { Depth = -Math.Abs(hit.Depth) });
        }
        if (previousWalls != null)
        {
            previousWalls.Clear();
            for (int i = start; i < clearances.Count; i++)
            {
                var hit = clearances[i];
                if (hit.Sign != sign) previousWalls.Add(new(hit.Face, hit.Patch.Body));
            }
        }
        return hits;
    }

    private static bool Crosses(Triangle a, Triangle b)
    {
        var na = (a.B - a.A).Cross(a.C - a.A);
        var nb = (b.B - b.A).Cross(b.C - b.A);
        var axis = na.Cross(nb);
        return Interval(a, b.A, nb, axis, out var x, clipSide: a.Heights.Min <= 0) &&
            Interval(b, a.A, na, axis, out var y) &&
            Math.Min(x.High, y.High) - Math.Max(x.Low, y.Low) > DepthTolerance * axis.Length();
    }

    // Intersect each triangle with the other plane and compare intervals along
    // the common line. Coplanar, tangent and degenerate triangles cannot activate.
    private static bool Interval(Triangle t, Point3 origin, Point3 normal, Point3 axis,
        out (double Low, double High) interval, bool clipSide = false)
    {
        interval = default;
        double a = (t.A - origin).Dot(normal), b = (t.B - origin).Dot(normal), c = (t.C - origin).Dot(normal);
        double epsilon = DepthTolerance * normal.Length();
        if (Math.Min(a, Math.Min(b, c)) >= -epsilon || Math.Max(a, Math.Max(b, c)) <= epsilon) return false;
        // Strict straddling gives exactly two cuts, counting an on-plane
        // corner once. Clip the sheet segment before intersecting intervals.
        Point3 first = default, last = default;
        void Cut(Point3 p, Point3 q, double u, double v)
        {
            if ((u >= 0) == (v >= 0)) return;
            var point = p + (u / (u - v)) * (q - p);
            if (u < 0) first = point;
            else last = point;
        }
        Cut(t.A, t.B, a, b);
        Cut(t.B, t.C, b, c);
        Cut(t.C, t.A, c, a);
        if (clipSide)
        {
            if (first.Z < last.Z) (first, last) = (last, first);
            if (first.Z <= DepthTolerance) return false;
            if (last.Z < DepthTolerance)
                last += ((DepthTolerance - last.Z) / (first.Z - last.Z)) * (first - last);
        }
        double x = first.Dot(axis), y = last.Dot(axis);
        interval = (Math.Min(x, y), Math.Max(x, y));
        return true;
    }

    public static IOrderedEnumerable<Hit> Ordered(Panel mesh, IEnumerable<Hit> hits) =>
        hits.OrderByDescending(h => h.Depth)
            .ThenBy(h => mesh.Faces[h.Face].A).ThenBy(h => mesh.Faces[h.Face].B).ThenBy(h => mesh.Faces[h.Face].C)
            .ThenByDescending(h => h.Weights.X).ThenByDescending(h => h.Weights.Y).ThenByDescending(h => h.Weights.Z).ThenBy(h => h.Sign);

    private static Point3 Affine(double a, double b, double c) => new(b - a, c - a, a);

    // In panel barycentrics the gap is affine. Its extrema lie at intersections of
    // two boundaries, including edge crossings missed by vertex and centroid tests.
    private static void Intersect(int face, Triangle cloth, Face source, Triangle body, double det, int sign,
        Segment? axis, List<Hit> hits, bool clipSide = false)
    {
        var a = body.Weights(cloth.A, det);
        var b = body.Weights(cloth.B, det);
        var c = body.Weights(cloth.C, det);
        Point3 z = body.Heights, heights = new(a.Dot(z), b.Dot(z), c.Dot(z));
        Point3 gaps = sign * (heights - cloth.Heights);
        // Half-planes in the panel triangle's barycentric coordinates.
        Span<Point3> lines = stackalloc Point3[MaxPlanes];
        lines[0] = new(-1, -1, 1);
        lines[1] = new(1, 0, 0);
        lines[2] = new(0, 1, 0);
        lines[3] = Affine(a.X, b.X, c.X);
        lines[4] = Affine(a.Y, b.Y, c.Y);
        lines[5] = Affine(a.Z, b.Z, c.Z);
        int count = 6;
        if (axis is Segment s)
        {
            Point3 d = s.End - s.Start;
            double sq = d.Dot(d);
            double Station(Point3 p, double h) => d.Dot(new Point3(p.X, p.Y, h) - s.Start) / sq;
            double x = Station(cloth.A, heights.X), y = Station(cloth.B, heights.Y), w = Station(cloth.C, heights.Z);
            lines[count++] = Affine(x, y, w);
            lines[count++] = Affine(1 - x, 1 - y, 1 - w);
        }
        if (clipSide) lines[count++] = Affine(cloth.A.Z, cloth.B.Z, cloth.C.Z);
        lines = lines[..count];
        Footprint? patch = null;
        for (int i = 0; i < lines.Length; i++)
            for (int j = i + 1; j < lines.Length; j++)
            {
                if (!TryVertex(lines, lines[i], lines[j], out var weights)) continue;
                double depth = gaps.Dot(weights);
                if (!double.IsFinite(depth)) throw new InvalidDataException("Nonfinite contact depth.");
                patch ??= new Footprint(source, lines.ToArray(), gaps);
                hits.Add(new(face, weights, sign, depth, patch));
            }
    }

    private static bool TryVertex(ReadOnlySpan<Point3> lines, Point3 l, Point3 r, out Point3 weights)
    {
        weights = default;
        double determinant = l.X * r.Y - l.Y * r.X;
        if (determinant == 0) return false;
        double u = (l.Y * r.Z - l.Z * r.Y) / determinant, v = (r.X * l.Z - l.X * r.Z) / determinant;
        weights = new(1 - u - v, u, v);
        return Covers(lines, weights);
    }

    private static bool Covers(ReadOnlySpan<Point3> lines, Point3 w)
    {
        foreach (var line in lines)
            if (line.X * w.Y + line.Y * w.Z + line.Z < -ClipSlack) return false;
        return true;
    }

    // In a closing gap, start on the same supports that will carry the pinch.
    // Use normal clearance plus distance along the panel chord. A nearby opposing
    // witness then fades out with separation on either axis, even when it slides
    // past the edge of a footprint. Spread handles the remaining pressure.
    public static void SeedSupports(Panel mesh, Point3[] p, List<Hit> hits, double[] caps, int sign, double[] amount)
    {
        var opposite = hits.Where(h => h.Sign != sign)
            .Select(h => (Center: mesh.Faces[h.Face].Blend(p, h.Weights), Gap: -h.Depth)).Distinct().ToArray();
        foreach (var hit in hits)
        {
            if (hit.Sign != sign || hit.Depth <= DepthTolerance) continue;
            var face = mesh.Faces[hit.Face];
            var w = hit.Weights;
            // Satisfy vertex constraints before any interior spreading. A rotated
            // coincident grid can produce extra edge witnesses from roundoff.
            double depth = hit.IsVertex ? hit.Depth : 0;
            var center = face.Blend(p, w);
            double reach = w.Dot(face.Sample(caps));
            foreach (var other in opposite)
            {
                if (depth == hit.Depth) break;
                if (other.Gap >= reach) continue;
                double distance = (other.Center - center).Length();
                depth = Math.Max(depth, Math.Min(hit.Depth, reach - other.Gap - distance));
            }

            void Seed(int i, double weight)
            {
                if (weight > ClipSlack) amount[i] = Math.Max(amount[i], Math.Min(depth, caps[i]));
            }
            Seed(face.A, w.X);
            Seed(face.B, w.Y);
            Seed(face.C, w.Z);
        }
    }

    // At each witness only the nearest blocking surface on each side counts.
    // An occluded patch cannot narrow an inverted interval during a pinch.
    private static Hit? Extreme(int face, Point3 w, Footprint[] patches, int sign, out bool crease)
    {
        Hit? best = null;
        crease = false;
        foreach (var patch in patches)
        {
            if (!Covers(patch.Planes, w)) continue;
            double depth = patch.Gaps.Dot(w);
            if (best is Hit current)
            {
                if (depth > current.Depth + DepthTolerance) crease = false;
                else if (Math.Abs(depth - current.Depth) <= DepthTolerance)
                {
                    var change = current.Patch.Gaps - patch.Gaps;
                    crease |= change.Max - change.Min > DepthTolerance;
                }
                if (depth <= current.Depth) continue;
            }
            best = new(face, w, sign, depth, patch);
        }
        return best;
    }

    public static IEnumerable<Witness> Envelope(IEnumerable<Hit> region)
    {
        foreach (var group in region.GroupBy(h => h.Face))
        {
            var patches = group.Select(h => (h.Sign, h.Patch)).Distinct()
                .OrderBy(p => p.Sign).ThenBy(p => p.Patch.Body.A)
                .ThenBy(p => p.Patch.Body.B).ThenBy(p => p.Patch.Body.C).ToArray();
            var points = group.Select(h => h.Weights).ToHashSet();
            List<(Point3 Line, Point3[] Domain)> seams = [];
            for (int i = 0; i < patches.Length; i++)
                for (int j = i + 1; j < patches.Length; j++)
                {
                    var a = patches[i];
                    var b = patches[j];
                    points.UnionWith(CommonVertices(a.Patch, b.Patch, a.Sign == b.Sign, seams));
                }

            // A feasible cell can be enclosed entirely by height crossings.
            // Intersect each clipped seam with every other seam and footprint.
            for (int i = 0; i < seams.Count; i++)
            {
                var (line, domain) = seams[i];
                for (int j = 0; j < i; j++)
                    if (TryVertex(domain, line, seams[j].Line, out var w) && Covers(seams[j].Domain, w))
                        points.Add(w);
                foreach (var (_, patch) in patches)
                    foreach (var edge in patch.Planes)
                        if (TryVertex(domain, line, edge, out var w) && Covers(patch.Planes, w))
                            points.Add(w);
            }

            var inner = patches.Where(p => p.Sign > 0).Select(p => p.Patch).ToArray();
            var outer = patches.Where(p => p.Sign < 0).Select(p => p.Patch).ToArray();
            foreach (var w in points)
            {
                var inside = Extreme(group.Key, w, inner, 1, out bool ridge);
                var outside = Extreme(group.Key, w, outer, -1, out bool valley);
                if (inside is Hit lower) yield return new(lower, outside, ridge || valley);
                else if (outside is Hit upper) yield return new(upper, null, false);
            }
        }
    }

    // Both clipped polygons use the same panel barycentrics. Their intersection
    // can consist entirely of edge crossings, with no matching input corners.
    private static List<Point3> CommonVertices(Footprint first, Footprint second, bool sameSide,
        List<(Point3 Line, Point3[] Domain)> seams)
    {
        Span<Point3> lines = stackalloc Point3[2 * MaxPlanes - PanelPlanes];
        first.Planes.CopyTo(lines);
        second.Planes.AsSpan(PanelPlanes).CopyTo(lines[first.Planes.Length..]);
        lines = lines[..(first.Planes.Length + second.Planes.Length - PanelPlanes)];
        List<Point3> vertices = [];
        for (int i = 0; i < lines.Length; i++)
            for (int j = i + 1; j < lines.Length; j++)
                if (TryVertex(lines, lines[i], lines[j], out var weights))
                    vertices.Add(weights);
        // A crossing switches the active surface on one side or separates
        // a pinch from a feasible interval. Sample both ends of that line.
        var gap = sameSide ? first.Gaps - second.Gaps : first.Gaps + second.Gaps;
        if (vertices.Any(w => gap.Dot(w) > DepthTolerance) && vertices.Any(w => gap.Dot(w) < -DepthTolerance))
        {
            var seam = Affine(gap.X, gap.Y, gap.Z);
            seams.Add((seam, lines.ToArray()));
        }
        return vertices;
    }
}
