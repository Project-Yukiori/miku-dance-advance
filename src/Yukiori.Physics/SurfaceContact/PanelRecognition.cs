// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;

namespace Yukiori.Physics.SurfaceContact;

public enum PanelRejection
{
    None, InvalidTopology, UncertainUpperBoundary, InconsistentMotion, NoWaistRow,
    SharedWithOtherRegion, IncoherentRim, NarrowOrRemoteRim, InsufficientDrape, NoBroadHem, WeakChainSupport
}

public enum RimEvidence { Direct, Structural, Correlated, Conflict }

/// <summary>Original mesh indices. Only accepted regions have zones. Neither zone membership
/// nor a correlated response grants contact permission or overrides existing simulation.</summary>
public sealed record PanelRegion(IReadOnlyList<int> Faces, PanelRejection Rejection, RimEvidence Evidence,
    IReadOnlyList<int> Fixed, IReadOnlyList<int> Transition, IReadOnlyList<int> Free, IReadOnlyList<int> Inferred);

internal readonly record struct Influence(int Bone, double Weight);

internal sealed partial class PanelRecognition(PanelFrame frame, Point3[] points, Face[] faces,
    Influence[][] weights, Matrix4x4[][] probes)
{
    private const double Minimum = .20, WeightTolerance = 1e-5;
    private readonly double[] mass = new double[points.Length];
    private readonly int[] incidence = new int[points.Length];

    public PanelRegion[] Identify(HashSet<int> excluded)
    {
        var hanging = frame.Hanging();
        for (int i = 0; i < points.Length; i++) mass[i] = FabricShare(i, hanging);
        List<int> cloth = [], yoke = [];
        for (int i = 0; i < faces.Length; i++)
        {
            var f = faces[i];
            incidence[f.A]++;
            incidence[f.B]++;
            incidence[f.C]++;
            if (excluded.Contains(i)) continue;
            var shares = f.Sample(mass);
            if (shares.Min < 0) continue;
            // Stop at the blended edge of a continuous bodice.
            if (shares.Max > .5 && (shares.Min > WeightTolerance || shares.Max >= 1 - WeightTolerance))
                cloth.Add(i);
            else if (shares.Min <= WeightTolerance) yoke.Add(i);
        }
        if (cloth.Count == 0) return [];
        IndexSeams(yoke);
        return SurfaceConnectivity.Components(faces, cloth).Select(g => Assess(g.ToArray())).ToArray();
    }

    // Negative means that the entire vertex is ineligible, including its small influences.
    private double FabricShare(int i, bool[] hanging)
    {
        var p = points[i];
        var d = p - frame.Center;
        double h = frame.Height;
        if (d.Y < -1.15 * h || d.Y > .45 * h || PanelFrame.Horizontal(d) > .75 * h) return -1;
        double share = 0, total = 0;
        foreach (var (k, weight) in weights[i])
        {
            total += weight;
            if (frame.Torso.Contains(k)) continue;
            if (!hanging[k] || (weight >= Minimum && (p - frame.Bones[k].Position).Length() > .19 * h)) return -1;
            share += weight;
        }
        if (Math.Abs(total - 1) > WeightTolerance || (share <= .5 && d.Y < -.18 * h)) return -1;
        return share;
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return .5 * (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]);
    }

    private static double Spread(IEnumerable<Point3> positions)
    {
        double minX = double.PositiveInfinity, minZ = minX, maxX = -minX, maxZ = -minX;
        foreach (var p in positions)
        {
            minX = Math.Min(minX, p.X);
            maxX = Math.Max(maxX, p.X);
            minZ = Math.Min(minZ, p.Z);
            maxZ = Math.Max(maxZ, p.Z);
        }
        return Math.Max(maxX - minX, maxZ - minZ);
    }

    private double Span(IEnumerable<int> ids) => Spread(ids.Select(i => points[i]));

    // A fan of rigid plates can use many bones. Look for independent bends whose
    // weighted descendants are lower both in the rig and on the surface.
    private bool Bends(int[] moving, double span)
    {
        var levels = moving.SelectMany(i => weights[i].Where(w => w.Weight >= Minimum && !frame.Torso.Contains(w.Bone)),
                (i, w) => (w.Bone, points[i].Y))
            .GroupBy(x => x.Bone).ToDictionary(g => g.Key, g => Median(g.Select(x => x.Y)));
        var roots = new HashSet<int>();
        double step = .035 * frame.Height;
        foreach (var (bone, y) in levels)
        {
            foreach (int parent in frame.Strand(bone).Skip(1))
            {
                if (levels.TryGetValue(parent, out double upper) && upper - y > step &&
                    frame.Bones[parent].Position.Y - frame.Bones[bone].Position.Y > step)
                {
                    roots.Add(parent);
                    break;
                }
            }
        }
        var upstream = roots.SelectMany(i => frame.Strand(i).Skip(1)).ToHashSet();
        roots.ExceptWith(upstream);
        return roots.Count >= 2 && Spread(roots.Select(i => frame.Bones[i].Position)) >= .30 * span;
    }

    private sealed class Patch
    {
        public readonly Dictionary<int, HashSet<int>> Neighbors = [];
        public readonly HashSet<(int A, int B)> Boundary = [];
        public readonly Dictionary<int, int> Counts = [];

        public bool Add(int a, int b)
        {
            Counts[a] = Counts.GetValueOrDefault(a) + 1;
            if (!Neighbors.TryGetValue(a, out var edges)) Neighbors[a] = edges = [];
            if (!edges.Add(b)) return false;
            if (!Boundary.Remove((b, a))) Boundary.Add((a, b));
            return true;
        }
    }

    private PanelRegion Assess(int[] group)
    {
        RimEvidence evidence = RimEvidence.Direct;
        PanelRegion Reject(PanelRejection reason) => new(group, reason, evidence, [], [], [], []);
        var patch = new Patch();
        foreach (int i in group)
        {
            var (a, b, c) = faces[i];
            if ((points[b] - points[a]).Cross(points[c] - points[a]) == default ||
                !patch.Add(a, b) || !patch.Add(b, c) || !patch.Add(c, a))
                return Reject(PanelRejection.InvalidTopology);
        }
        var adj = patch.Neighbors;
        foreach (var (u, v) in patch.Boundary) adj[v].Add(u);
        var pins = adj.Keys.Where(u => mass[u] <= .5).ToHashSet();
        bool Anchored(int u) => mass[u] <= 1 - Minimum && adj[u].Any(v => points[v].Y < points[u].Y);
        foreach (var (u, v) in patch.Boundary)
        {
            if (!Anchored(u) || !Anchored(v)) continue;
            pins.Add(u);
            pins.Add(v);
        }

        int[] inferred = [];
        var rim = UpperContour(patch, out var upperBoundary);
        if (pins.IsProperSubsetOf(rim))
        {
            if (!Recover(patch, rim, out evidence)) return Reject(PanelRejection.UncertainUpperBoundary);
            if (evidence == RimEvidence.Conflict) return Reject(PanelRejection.InconsistentMotion);
            inferred = rim.Except(pins).Order().ToArray();
            pins = rim;
        }
        var moving = adj.Keys.Except(pins).ToArray();
        var waist = pins.Where(u => adj[u].Any(v => !pins.Contains(v))).ToHashSet();
        if (waist.Count < 3 || waist.Any(u => !adj[u].Overlaps(waist))) return Reject(PanelRejection.NoWaistRow);
        if (moving.Any(i => patch.Counts[i] != incidence[i])) return Reject(PanelRejection.SharedWithOtherRegion);

        double y = Median(waist.Select(i => points[i].Y)), h = frame.Height;
        if (y - frame.Center.Y < -.16 * h || y - frame.Center.Y > .42 * h ||
            pins.Any(i => Math.Abs(points[i].Y - y) > .10 * h) || moving.Any(i => points[i].Y > y + .065 * h))
            return Reject(PanelRejection.IncoherentRim);
        double span = Span(waist), radius = Median(waist.Select(i => PanelFrame.Horizontal(points[i] - frame.Center)));
        if (span < Math.Max(.065 * h, .40 * frame.Width) || radius < .20 * frame.Width || radius > .32 * h)
            return Reject(PanelRejection.NarrowOrRemoteRim);
        double bottom = moving.Min(i => points[i].Y);
        if (y - bottom < .12 * h || bottom > frame.Center.Y - .025 * h) return Reject(PanelRejection.InsufficientDrape);

        var transition = moving.Where(i => adj[i].Overlaps(pins) || y - points[i].Y < .04 * frame.Stature).ToArray();
        var free = moving.Except(transition).Order().ToArray();
        if (free.Length < 3 || Span(free) < .55 * span) return Reject(PanelRejection.NoBroadHem);
        if (!Bends(moving, span)) return Reject(PanelRejection.WeakChainSupport);
        // Additional fixed points below a partial row cannot justify leaving its
        // remaining upper vertices mobile.
        if (!upperBoundary.IsSubsetOf(pins)) return Reject(PanelRejection.UncertainUpperBoundary);
        return new(group, PanelRejection.None, evidence, pins.Order().ToArray(), transition.Order().ToArray(), free, inferred);
    }
}
