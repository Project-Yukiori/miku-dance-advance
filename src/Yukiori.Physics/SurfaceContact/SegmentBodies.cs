// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Yukiori.Physics.SurfaceContact;

[Flags]
public enum ShapeIssue
{
    None = 0, Invalid = 1, TooWide = 2, TooNarrow = 4, OffAxis = 8,
    Misaligned = 16, TooLong = 32, Outside = 64
}

/// <summary>Bind-space dimensions. Angle is unsigned in degrees, absent for spheres.
/// Start and End are fractions of the finite segment inside the solid.</summary>
public sealed record BodyMeasurement(int Index, ShapeIssue Issues, double Radius, double Offset,
    double? Angle, double Start, double End)
{
    public double Coverage => End - Start;
}

internal readonly record struct SegmentBody(int Index, PhysicsShapeKind Kind, Point3 Size, Point3 Center,
    Point3 X, Point3 Y, Point3 Z);

internal readonly record struct RadiusRange(double Minimum, double Maximum)
{
    public ShapeIssue Check(double radius) =>
        (radius < Minimum ? ShapeIssue.TooNarrow : ShapeIssue.None) |
        (radius > Maximum ? ShapeIssue.TooWide : ShapeIssue.None);
}

internal static class SegmentBodies
{
    internal const double RequiredCoverage = .70;
    private const double Epsilon = 1e-12;
    private const double MaxAngle = 30, MaxOffsetOverRadius = .65, MaxSpanOverLength = 2.5;

    private readonly record struct Interval(double A, double B)
    {
        public static Interval Empty => new(double.PositiveInfinity, double.NegativeInfinity);
        public static Interval All => new(double.NegativeInfinity, double.PositiveInfinity);
        public Interval Clip(Interval other) => new(Math.Max(A, other.A), Math.Min(B, other.B));
        public Interval Hull(Interval other) => other.A > other.B ? this
            : new(Math.Min(A, other.A), Math.Max(B, other.B));
    }

    private static Interval Slab(double x, double speed, double half)
    {
        if (Math.Abs(speed) < Epsilon) return Math.Abs(x) <= half ? Interval.All : Interval.Empty;
        double center = -x / speed, width = half / Math.Abs(speed);
        return new(center - width, center + width);
    }

    private static Interval Ball(Point3 x, Point3 speed, double radius)
    {
        double v2 = speed.Dot(speed);
        if (v2 < Epsilon * Epsilon) return x.Dot(x) <= radius * radius ? Interval.All : Interval.Empty;
        double center = -x.Dot(speed) / v2;
        var nearest = x + center * speed;
        double remaining = radius * radius - nearest.Dot(nearest);
        if (remaining < 0) return Interval.Empty;
        double width = Math.Sqrt(remaining / v2);
        return new(center - width, center + width);
    }

    private static Interval Capsule(Point3 x, Point3 speed, Point3 axis, double radius, double half)
    {
        if (half == 0) return Ball(x, speed, radius);
        double h = x.Dot(axis), v = speed.Dot(axis);
        var cylinder = Ball(x - h * axis, speed - v * axis, radius).Clip(Slab(h, v, half));
        // Convex solid. Its intersection with a line has no gaps.
        return Interval.Empty.Hull(cylinder).Hull(Ball(x + half * axis, speed, radius))
            .Hull(Ball(x - half * axis, speed, radius));
    }

    public static BodyMeasurement Measure(Segment axis, RadiusRange bounds, SegmentBody body)
    {
        var size = body.Size;
        bool box = body.Kind == PhysicsShapeKind.Box;
        if (!Enum.IsDefined(body.Kind) || !body.Center.IsFinite || !size.IsFinite || size.Min < 0 ||
            size.X == 0 || (box && size.Min == 0) || !body.X.IsFinite || !body.Y.IsFinite || !body.Z.IsFinite)
            return new(body.Index, ShapeIssue.Invalid, 0, 0, null, 0, 0);

        var x = axis.Start - body.Center;
        var direction = axis.End - axis.Start;
        double length = direction.Length();
        var unit = direction.Unit();
        double offset = (x - x.Dot(unit) * unit).Length();
        double radius = size.X, span;
        Point3? major;
        Interval hit;
        if (box)
        {
            (double Half, Point3 Axis)[] axes = [(size.X, body.X.Unit()), (size.Y, body.Y.Unit()), (size.Z, body.Z.Unit())];
            var ordered = axes.OrderByDescending(a => a.Half).ThenByDescending(a => Math.Abs(a.Axis.Dot(unit))).ToArray();
            span = 2 * ordered[0].Half;
            major = ordered[0].Axis;
            radius = ordered[1].Half;
            hit = Interval.All;
            foreach (var (half, normal) in axes)
                hit = hit.Clip(Slab(x.Dot(normal), unit.Dot(normal), half));
        }
        else
        {
            double height = body.Kind == PhysicsShapeKind.Capsule ? size.Y : 0;
            span = height + 2 * radius;
            major = height > 0 ? body.Y.Unit() : null;
            hit = Capsule(x, unit, major ?? default, radius, height / 2);
        }
        double? angle = major is { } d
            ? Math.Atan2(d.Cross(unit).Length(), Math.Abs(d.Dot(unit))) * 180 / Math.PI : null;
        var issues = bounds.Check(radius);
        // For boxes the reported radius is the wider transverse half-extent.
        // The shortest half-extent is also transverse and must clear the floor.
        if (box && size.Min < bounds.Minimum) issues |= ShapeIssue.TooNarrow;
        if (offset > MaxOffsetOverRadius * radius) issues |= ShapeIssue.OffAxis;
        if (angle > MaxAngle) issues |= ShapeIssue.Misaligned;
        if (span > MaxSpanOverLength * length) issues |= ShapeIssue.TooLong;
        hit = hit.Clip(new(0, length));
        if (hit.B <= hit.A)
        {
            issues |= ShapeIssue.Outside;
            hit = default;
        }
        return new(body.Index, issues, radius, offset, angle, hit.A / length, hit.B / length);
    }

    // Extend each possible start by the farthest reachable end. Prefer fewer bodies,
    // then more coverage, then lower original indices. Never count overlaps twice.
    public static (double Coverage, int[] Indices) Select(BodyMeasurement[] bodies)
    {
        var sorted = bodies.Where(b => b.Issues == ShapeIssue.None)
            .OrderBy(b => b.Start).ThenBy(b => b.Index).ToArray();
        double best = 0;
        int[] indices = [];
        var single = sorted.Where(b => b.Coverage >= RequiredCoverage)
            .OrderByDescending(b => b.Coverage).ThenBy(b => b.Index).FirstOrDefault();
        if (single != null) return (single.Coverage, [single.Index]);

        foreach (var first in sorted)
        {
            var run = new List<int> { first.Index };
            double end = first.End;
            int cursor = 0;
            while (end - first.Start < RequiredCoverage)
            {
                BodyMeasurement? next = null;
                while (cursor < sorted.Length && sorted[cursor].Start <= end + Epsilon)
                {
                    var item = sorted[cursor++];
                    if (item.End > end && (next == null || item.End > next.End ||
                        (item.End == next.End && item.Index < next.Index))) next = item;
                }
                if (next == null) break;
                run.Add(next.Index);
                end = next.End;
            }
            double coverage = end - first.Start;
            if (best >= RequiredCoverage && (coverage < RequiredCoverage || run.Count > indices.Length)) continue;
            if (best < RequiredCoverage || run.Count == indices.Length)
            {
                if (coverage < best || (coverage == best && indices.Length > 0 && first.Index >= indices[0])) continue;
            }
            best = coverage;
            indices = run.ToArray();
        }
        return (best, best >= RequiredCoverage ? indices : []);
    }
}
