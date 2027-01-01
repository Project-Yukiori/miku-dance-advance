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

internal static class SegmentSections
{
    private const int RayPairs = 8, MinimumPairs = 6;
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
                cap = Math.Min(cap, 1.50 * surface);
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
        var (status, radius) = across.HasValue ? Widths(local.Values) : Rings(local, triangles);
        return (status, length * radius);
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
        var radii = new List<double>();
        int first = 10, last = 0;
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
            radii.Add(Quantile(pairs.Order().ToArray(), .5));
            first = Math.Min(station, first);
            last = station;
        }
        if (radii.Count < 3 || last - first < 3) return (SurfaceFit.SparseSections, 0);
        if (first > 5 || last < 5) return (SurfaceFit.OneSided, 0);
        return (SurfaceFit.Accepted, Quantile(radii.Order().ToArray(), .5));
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
