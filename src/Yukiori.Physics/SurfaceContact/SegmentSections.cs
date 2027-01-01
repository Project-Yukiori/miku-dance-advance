// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Yukiori.Physics.SurfaceContact;

public enum SurfaceFit
{
    NotAttempted, NoTriangles, LimitedSupport, SparseSections, OneSided,
    IncompleteWidths, OutsideBounds, Accepted
}

public enum SectionStatus { Insufficient, Inconsistent, OutsideBounds, MissingNeighbor, Disagreement, Accepted }

/// <summary>Partial cross sections, in model units. NeighborRadius is the adjacent mesh
/// radius scaled to the target segment's proportions, never a replacement for local evidence.</summary>
public sealed record SectionEstimate(SectionStatus Status, int Count, double? LocalRadius = null,
    double? NeighborRadius = null, bool? NearEnd = null);

internal static class SegmentSections
{
    private const int RayPairs = 8, MinimumPairs = 6, MinimumSections = 3;
    private const double SurfaceFactor = 1.50;
    private static readonly Point3[] Rays = Enumerable.Range(0, 2 * RayPairs)
        .Select(i => new Point3(Math.Cos(i * Math.PI / RayPairs), 0, Math.Sin(i * Math.PI / RayPairs))).ToArray();

    private static double Quantile(double[] sorted, double fraction)
    {
        double at = fraction * (sorted.Length - 1);
        int lower = (int)at;
        return sorted[lower] + (at - lower) * (sorted[(int)Math.Ceiling(at)] - sorted[lower]);
    }

    public static RadiusRange Bounds(Segment axis, IEnumerable<Point3> support, double cap, bool reliable)
    {
        double floor = .20 * cap;
        if (reliable)
        {
            var distances = support.Select(p => AxisProjection.Measure(p, axis))
                .Where(p => p.Fraction is >= .15 and <= .85).Select(p => p.Radius).Order().ToArray();
            double surface = distances.Length >= 2 ? Quantile(distances, .75) : 0;
            if (surface > 0)
            {
                cap = Math.Min(cap, SurfaceFactor * surface);
                floor = Math.Max(floor, .45 * surface);
            }
        }
        return new(floor, cap);
    }

    // Express the support in a local frame in units of segment length. Use only
    // complete triangles, including when measuring widths on flattened surfaces.
    public static (SurfaceFit Status, double Radius) Fit(Segment axis, Dictionary<int, Point3> points,
        Face[] triangles, bool reliable, Point3? across)
    {
        if (triangles.Length == 0) return (SurfaceFit.NoTriangles, 0);
        if (!reliable) return (SurfaceFit.LimitedSupport, 0);
        var (local, length) = Local(axis, points, triangles, across);
        var (status, radius) = across.HasValue ? Widths(local.Values) : Rings(local, triangles);
        return (status, length * radius);
    }

    private static (Dictionary<int, Point3>, double) Local(Segment axis, Dictionary<int, Point3> points,
        Face[] triangles, Point3? across)
    {
        var delta = axis.End - axis.Start;
        var y = delta.Unit();
        double length = delta.Length();
        var seed = across ?? new Point3[] { new(1, 0, 0), new(0, 1, 0), new(0, 0, 1) }
            .MinBy(v => Math.Abs(v.Dot(y)));
        var x = across.HasValue ? y.Cross(seed.Cross(y)).Unit() : y.Cross(seed).Unit();
        var z = x.Cross(y);
        var local = new Dictionary<int, Point3>();
        foreach (int i in triangles.SelectMany(t => t.Ids).Distinct())
        {
            var p = points[i] - axis.Start;
            local.Add(i, new(p.Dot(x) / length, p.Dot(y) / length, p.Dot(z) / length));
        }
        return (local, length);
    }

    private static (SurfaceFit, double) Widths(IEnumerable<Point3> points)
    {
        var radii = new List<double>();
        foreach (double center in new[] { .25, .5, .75 })
        {
            var band = points.Where(p => p.Y >= center - .125 && p.Y < center + .125).ToArray();
            if (band.Length < 8) return (SurfaceFit.IncompleteWidths, 0);
            double width = Span(band.Select(p => p.X).Order().ToArray());
            double thickness = Span(band.Select(p => p.Z).Order().ToArray());
            if (width * thickness <= 0) return (SurfaceFit.IncompleteWidths, 0);
            radii.Add(.5 * Math.Sqrt(width * thickness));
        }
        return (SurfaceFit.Accepted, Quantile(radii.Order().ToArray(), .5));

        static double Span(double[] samples)
        {
            double low = Quantile(samples, .1), high = Quantile(samples, .9);
            return low < 0 && high > 0 ? high - low : 0;
        }
    }

    private static (SurfaceFit, double) Rings(Dictionary<int, Point3> points, Face[] triangles)
    {
        var rings = Sample(points, triangles).ToArray();
        if (rings.Length < MinimumSections || rings[^1].Station - rings[0].Station < 3)
            return (SurfaceFit.SparseSections, 0);
        if (rings[0].Station > 5 || rings[^1].Station < 5) return (SurfaceFit.OneSided, 0);
        return (SurfaceFit.Accepted, Quantile(rings.Select(r => r.Radius).Order().ToArray(), .5));
    }

    // A short run cannot establish a full mesh fit. Only extrapolate from the half
    // facing a measured neighbor. Check individual rays too: averaging opposing hits
    // alone would let a badly off-center or flattened patch look circular.
    public static SectionEstimate Corroborate(Segment axis, Dictionary<int, Point3> points, Face[] triangles,
        RadiusRange bounds, double? startRadius, double? endRadius)
    {
        var (local, length) = Local(axis, points, triangles, null);
        var rings = Sample(local, triangles).ToArray();
        int count = rings.Length;
        if (count < MinimumSections) return new(SectionStatus.Insufficient, count);
        var radii = rings.Select(r => length * r.Radius).Order().ToArray();
        double radius = Quantile(radii, .5);
        if (radii.Any(r => bounds.Check(r) != ShapeIssue.None))
            return new(SectionStatus.OutsideBounds, count, radius);
        if (rings[^1].Station - rings[0].Station != count - 1 ||
            (rings[0].Station < 5 && rings[^1].Station > 5) ||
            !Consistent(radii[0], radii[^1]) || rings.Any(r => !r.Balanced()))
            return new(SectionStatus.Inconsistent, count, radius);

        bool nearEnd = rings[0].Station >= 5;
        double? neighbor = nearEnd ? endRadius : startRadius;
        var status = neighbor == null ? SectionStatus.MissingNeighbor
            : radii.All(r => Consistent(r, neighbor.Value)) ? SectionStatus.Accepted : SectionStatus.Disagreement;
        return new(status, count, radius, neighbor, nearEnd);
    }

    private static bool Consistent(double a, double b) => Math.Max(a, b) <= SurfaceFactor * Math.Min(a, b);

    private readonly record struct Ring(int Station, double Radius, double[] Hits)
    {
        public bool Balanced()
        {
            int pairs = 0;
            for (int i = 0; i < RayPairs; i++)
                if (Consistent(Hits[i], Radius) && Consistent(Hits[i + RayPairs], Radius)) pairs++;
            return pairs >= MinimumPairs;
        }
    }

    private static IEnumerable<Ring> Sample(Dictionary<int, Point3> points, Face[] triangles)
    {
        for (int station = 2; station <= 8; station++)
        {
            var hits = new double[Rays.Length];
            Array.Fill(hits, double.PositiveInfinity);
            foreach (var f in triangles)
                Intersect(points[f.A], points[f.B], points[f.C], station / 10d, hits);
            var pairs = new List<double>();
            for (int i = 0; i < RayPairs; i++)
            {
                double mean = .5 * (hits[i] + hits[i + RayPairs]);
                if (double.IsFinite(mean)) pairs.Add(mean);
            }
            if (pairs.Count < MinimumPairs) continue;
            yield return new(station, Quantile(pairs.Order().ToArray(), .5), hits);
        }
    }

    private static void Intersect(Point3 a, Point3 b, Point3 c, double height, double[] hits)
    {
        // Put the lone vertex on its own side of the cutting plane first.
        bool lowA = a.Y <= height, lowB = b.Y <= height, lowC = c.Y <= height;
        if (lowA == lowB && lowB == lowC) return;
        if (lowA == lowB) (a, c) = (c, a);
        else if (lowA == lowC) (a, b) = (b, a);
        var u = a + ((height - a.Y) / (b.Y - a.Y)) * (b - a);
        var v = a + ((height - a.Y) / (c.Y - a.Y)) * (c - a);
        var edge = v - u;
        for (int i = 0; i < Rays.Length; i++)
        {
            double denominator = Cross(Rays[i], edge);
            if (Math.Abs(denominator) <= 1e-12) continue;
            double distance = Cross(u, edge) / denominator;
            double fraction = Cross(u, Rays[i]) / denominator;
            const double tolerance = 1e-10;
            if (fraction >= -tolerance && fraction <= 1 + tolerance && distance > 0)
                hits[i] = Math.Min(hits[i], distance);
        }

        static double Cross(Point3 p, Point3 q) => p.X * q.Z - p.Z * q.X;
    }
}
