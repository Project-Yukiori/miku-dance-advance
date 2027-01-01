// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Yukiori.Physics.SurfaceContact;

internal readonly record struct AxisProjection(double Fraction, double Radius)
{
    public static AxisProjection Measure(Point3 point, Segment axis)
    {
        var delta = point - axis.Start;
        var direction = axis.End - axis.Start;
        double fraction = delta.Dot(direction) / direction.Dot(direction);
        return new(fraction, (delta - fraction * direction).Length());
    }
}

internal readonly record struct SurfaceRegion(int First, int Count, double BodyShare, bool Confirmed);
internal sealed record SegmentSupport(int[] Faces, int[] Vertices, double Mass, double ConnectedSpan)
{
    internal const double Majority = .5;
    private const double EndMargin = .1;

    // Inputs are in bind space. A nearby patch alone cannot establish support when
    // the rest of its region predominantly follows another skeleton or is too wide.
    public static SegmentSupport Measure(Point3[] points, Face[] faces, IEnumerable<SurfaceRegion> regions,
        double[] weights, Segment axis, double radius)
    {
        var projections = new AxisProjection[points.Length];
        for (int i = 0; i < points.Length; i++)
            if (Weighted(i)) projections[i] = AxisProjection.Measure(points[i], axis);

        bool Weighted(int i) => weights[i] >= Majority;
        bool Inside(int i) => Weighted(i) && projections[i].Fraction is >= -EndMargin and <= 1 + EndMargin
            && projections[i].Radius <= radius;

        var accepted = new List<int>();
        foreach (var region in regions)
        {
            if (!region.Confirmed || region.BodyShare < Majority) continue;
            var candidates = new List<int>();
            for (int i = region.First; i < region.First + region.Count; i++)
            {
                var f = faces[i];
                if (f.A == f.B || f.B == f.C || f.C == f.A) continue;
                if (!HasMajority(Weighted(f.A), Weighted(f.B), Weighted(f.C))) continue;
                var normal = (points[f.B] - points[f.A]).Cross(points[f.C] - points[f.A]);
                if (normal != default) candidates.Add(i);
            }
            if (candidates.Count == 0) continue;

            var nearby = new List<int>();
            foreach (var group in SurfaceConnectivity.Components(faces, candidates))
            {
                var distances = group.SelectMany(i => faces[i].Ids).Where(Weighted).Distinct()
                    .Select(i => projections[i].Radius).Order().ToArray();
                double median = (distances[(distances.Length - 1) / 2] + distances[distances.Length / 2]) / 2;
                if (median <= radius) nearby.AddRange(group);
            }

            // Seams can detach a close cuff from a much wider sleeve.
            if (nearby.Count < candidates.Count - nearby.Count) continue;
            foreach (int i in nearby)
            {
                var f = faces[i];
                if (HasMajority(Inside(f.A), Inside(f.B), Inside(f.C))) accepted.Add(i);
            }
        }

        accepted.Sort();
        var vertices = accepted.SelectMany(i => faces[i].Ids).Where(Inside).Distinct().Order().ToArray();
        double span = 0;
        foreach (var group in SurfaceConnectivity.Components(faces, accepted))
        {
            var fractions = group.SelectMany(i => faces[i].Ids).Where(Inside).Select(i => projections[i].Fraction);
            span = Math.Max(span, fractions.Max() - fractions.Min());
        }
        return new(accepted.ToArray(), vertices, vertices.Sum(i => weights[i]), span);
    }

    private static bool HasMajority(bool a, bool b, bool c) => (a && b) || (a && c) || (b && c);
}

internal static class SurfaceConnectivity
{
    // Union by shared edge. A shared vertex alone cannot bridge gaps in the evidence.
    public static IEnumerable<IEnumerable<int>> Components(Face[] faces, List<int> selected)
    {
        var owner = new Dictionary<(int, int), int>();
        var parent = Enumerable.Range(0, selected.Count).ToArray();
        int Root(int i)
        {
            while (i != parent[i]) i = parent[i] = parent[parent[i]];
            return i;
        }

        void Join(int a, int b, int i)
        {
            var edge = a < b ? (a, b) : (b, a);
            if (!owner.TryAdd(edge, i)) parent[Root(i)] = Root(owner[edge]);
        }

        for (int i = 0; i < selected.Count; i++)
        {
            var f = faces[selected[i]];
            Join(f.A, f.B, i);
            Join(f.B, f.C, i);
            Join(f.C, f.A, i);
        }
        return Enumerable.Range(0, selected.Count).GroupBy(Root, i => selected[i]);
    }
}
