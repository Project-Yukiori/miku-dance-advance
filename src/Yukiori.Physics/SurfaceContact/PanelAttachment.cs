// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;

namespace Yukiori.Physics.SurfaceContact;

internal sealed partial class PanelRecognition
{
    private readonly record struct Seam(int Start, int End, int Part, int Copies);
    private readonly Dictionary<(Point3, Point3), Seam> seams = [];

    private static IEnumerable<(int, int, int)> Edges(Face f)
    {
        yield return (f.A, f.B, f.C);
        yield return (f.B, f.C, f.A);
        yield return (f.C, f.A, f.B);
    }

    private void IndexSeams(List<int> yoke)
    {
        // Opposite winding, same positions and identical weights. Count *all* copies
        // at a possible seam, including faces with missing or corrupt weights.
        foreach (var group in SurfaceConnectivity.Components(faces, yoke))
        {
            int part = group.First();
            foreach (int i in group)
            foreach (var (u, v, top) in Edges(faces[i]))
                if (mass[u] > .5 && mass[v] > .5 && mass[top] <= WeightTolerance &&
                    points[top].Y > Math.Max(points[u].Y, points[v].Y))
                    seams[(points[v], points[u])] = new(v, u, part, 0);
        }
        if (seams.Count == 0) return;
        void Count(Point3 a, Point3 b)
        {
            if (seams.TryGetValue((a, b), out var s)) seams[(a, b)] = s with { Copies = s.Copies + 1 };
        }
        foreach (var f in faces)
        foreach (var (u, v, _) in Edges(f))
        {
            Count(points[u], points[v]);
            Count(points[v], points[u]);
        }
    }

    // Two consecutive matches must continue through the same original vertex on
    // one edge-connected upper piece. This evidence never welds the source mesh.
    private HashSet<int> Sewn(Patch patch, HashSet<int> rim)
    {
        var links = new Dictionary<(int Vertex, int Other, int Part), HashSet<int>>();
        void Link(int v, int other, int part, int neighbor)
        {
            var key = (v, other, part);
            if (!links.TryGetValue(key, out var set)) links[key] = set = [];
            set.Add(neighbor);
        }
        foreach (var (u, v) in patch.Boundary)
        {
            if (!rim.Contains(u) || !rim.Contains(v) || !seams.TryGetValue((points[u], points[v]), out var s) ||
                s.Copies != 2 || !weights[u].SequenceEqual(weights[s.Start]) || !weights[v].SequenceEqual(weights[s.End]))
                continue;
            Link(u, s.Start, s.Part, v);
            Link(v, s.End, s.Part, u);
        }
        var sewn = new HashSet<int>();
        foreach (var (key, neighbors) in links)
        {
            if (neighbors.Count != 2) continue;
            sewn.Add(key.Vertex);
            sewn.UnionWith(neighbors);
        }
        return sewn;
    }

    private HashSet<int> UpperContour(Patch patch, out HashSet<int> upperBoundary)
    {
        var adj = patch.Neighbors;
        double high = adj.Keys.Max(i => points[i].Y);
        bool Above(int i, int j) => points[i].Y - points[j].Y > PanelFrame.Horizontal(points[i] - points[j]);
        var band = adj.Keys.Where(u => high - points[u].Y <= .10 * frame.Height && !adj[u].Any(i => Above(i, u)))
            .ToHashSet();
        // Preserve isolated and disconnected upper vertices even when they cannot
        // form a single recoverable path. An empty path does not prove attachment.
        upperBoundary = patch.Boundary.Select(e => e.A).Where(band.Contains).ToHashSet();
        var links = new Dictionary<int, List<int>>();
        void Connect(int a, int b)
        {
            if (!links.TryGetValue(a, out var row)) links[a] = row = [];
            row.Add(b);
        }
        foreach (var (u, v) in patch.Boundary)
        {
            if (!band.Contains(u) || !band.Contains(v) ||
                !adj[u].Any(i => adj[v].Contains(i) && points[i].Y < Math.Min(points[u].Y, points[v].Y))) continue;
            Connect(u, v);
            Connect(v, u);
        }
        if (links.Count < 3 || links.Values.Any(row => row.Count > 2)) return [];
        var seen = new HashSet<int>();
        var todo = new Stack<int>();
        todo.Push(links.Keys.First());
        while (todo.TryPop(out int u))
            if (seen.Add(u))
                foreach (int v in links[u]) todo.Push(v);
        return seen.Count == links.Count ? seen : [];
    }

    private bool Recover(Patch patch, HashSet<int> rim, out RimEvidence evidence)
    {
        evidence = RimEvidence.Structural;
        var sewn = Sewn(patch, rim);
        var anchors = rim.Where(u => 1 - mass[u] + WeightTolerance >= (sewn.Contains(u) ? Minimum / 2 : Minimum))
            .ToHashSet();
        if (anchors.Count < 2 || Span(anchors) < .55 * Span(rim)) return false;

        var strips = new Dictionary<int, int[]>();
        foreach (int u in rim)
        {
            var roots = weights[u].Where(w => w.Weight >= Minimum && !frame.Torso.Contains(w.Bone))
                .Select(w => w.Bone).ToHashSet();
            bool Related(int v) => mass[u] < Minimum ||
                weights[v].Any(w => w.Weight >= Minimum && frame.Strand(w.Bone).Any(roots.Contains));
            var below = patch.Neighbors[u].Where(v => !rim.Contains(v) && points[v].Y < points[u].Y &&
                mass[v] > .5 && mass[v] + WeightTolerance >= mass[u] && Related(v)).ToArray();
            if (below.Length == 0 || (anchors.Contains(u) && below.All(v => mass[v] <= mass[u] + WeightTolerance)))
                return false;
            strips.Add(u, below);
        }
        evidence = Motion(patch, rim, strips);
        return true;
    }

    private Point3 Response(int u, Matrix4x4[] pose)
    {
        Point3 Transport(int i)
        {
            var m = pose[i];
            var d = points[u] - frame.Bones[i].Position;
            return new(m.M41 + d.X * m.M11 + d.Y * m.M21 + d.Z * m.M31,
                m.M42 + d.X * m.M12 + d.Y * m.M22 + d.Z * m.M32,
                m.M43 + d.X * m.M13 + d.Y * m.M23 + d.Z * m.M33);
        }
        var rigid = Transport(frame.Pelvis);
        Point3 delta = default;
        foreach (var (bone, weight) in weights[u]) delta += weight * (Transport(bone) - rigid);
        return delta;
    }

    // Compare only the rim and two rings below it, relative to the pelvis.
    // Stationary probes are inconclusive. Agreement cannot replace missing anchors.
    private RimEvidence Motion(Patch patch, HashSet<int> rim, Dictionary<int, int[]> strips)
    {
        var adj = patch.Neighbors;
        var lower = strips.Values.SelectMany(row => row).ToHashSet();
        var next = lower.SelectMany(i => adj[i]).Except(rim).Except(lower).ToHashSet();
        var pairs = strips.SelectMany(pair => pair.Value.Select(v => (pair.Key, v))).ToList();
        foreach (int u in lower)
            foreach (int v in adj[u].Where(next.Contains)) pairs.Add((u, v));
        foreach (var row in new[] { rim, lower, next })
        foreach (int u in row)
        foreach (int v in adj[u])
            if (u < v && row.Contains(v)) pairs.Add((u, v));

        double epsilon = 1e-5 * frame.Stature;
        var result = RimEvidence.Structural;
        foreach (var pose in probes)
        {
            var delta = rim.Concat(lower).Concat(next).ToDictionary(i => i, i => Response(i, pose));
            foreach (var (u, v) in pairs)
            {
                var a = delta[u];
                var b = delta[v];
                double x = a.Length(), y = b.Length();
                if (Math.Min(x, y) <= epsilon) continue;
                double cosine = a.Dot(b) / (x * y);
                if (cosine <= -.5) return RimEvidence.Conflict;
                if (cosine >= .5) result = RimEvidence.Correlated;
            }
        }
        return result;
    }
}
