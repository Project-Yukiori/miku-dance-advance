// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;

namespace Yukiori.Physics.SurfaceContact;

/// <summary>Immutable bind-pose correspondence. All streams are in original vertex order
/// except node displacements. A source outside the panel has node index -1.</summary>
public sealed class PanelMap
{
    private readonly Face[] geometry;
    private readonly (Face Original, Face Staged)[] affected;
    private readonly int[] sources;
    private readonly int[] first;
    private readonly int[][] incident;
    public IReadOnlyList<int> SourceToNode { get; }
    public IReadOnlyList<IReadOnlyList<int>> NodeToSource { get; }
    public IReadOnlyList<double> Weights { get; }

    internal PanelMap(int[][] groups, int[] inverse, double[] weights, Face[] geometry, Face[] affected,
        HashSet<int> excluded)
    {
        SourceToNode = Array.AsReadOnly(inverse);
        NodeToSource = Array.AsReadOnly(groups.Select(Array.AsReadOnly).ToArray());
        Weights = Array.AsReadOnly(weights);
        this.geometry = geometry;

        // Stage only panel vertices followed by outside corners of adjacent triangles.
        var vertices = groups.SelectMany(g => g).ToList();
        var slots = vertices.Select((id, slot) => (id, slot)).ToDictionary(t => t.id, t => t.slot);
        first = groups.Select(g => slots[g[0]]).Append(vertices.Count).ToArray();
        int Slot(int i)
        {
            if (slots.TryAdd(i, vertices.Count)) vertices.Add(i);
            return slots[i];
        }
        this.affected = affected.Select(f => (f, new Face(Slot(f.A), Slot(f.B), Slot(f.C)))).ToArray();
        sources = vertices.ToArray();
        var links = Enumerable.Range(0, groups.Length).Select(_ => new List<int>()).ToArray();
        for (int i = 0; i < geometry.Length; i++)
            foreach (int node in geometry[i].Ids) links[node].Add(i);
        incident = links.Select((list, j) => groups[j].Any(excluded.Contains) ? [] : list.ToArray()).ToArray();
    }

    internal Dictionary<int, int> StagedSlots() =>
        sources.Select((id, slot) => (id, slot)).ToDictionary(t => t.id, t => t.slot);

    internal static Point3 Point(Vector3 v) => new(v.X, v.Y, v.Z);

    /// <summary>Apply continuous, unweighted node offsets once to the current skinned pose.
    /// Never feed the preceding output back as input. Returns false without modifying either
    /// stream on invalid geometry, a flip or newly dark samples, including adjacent faces.</summary>
    public bool TryApply(Span<Vector3> positions, Span<Vector3> normals, ReadOnlySpan<Vector3> offsets) =>
        TryApply(positions, normals, offsets, null);

    internal bool TryApply(Span<Vector3> positions, Span<Vector3> normals, ReadOnlySpan<Vector3> offsets,
        Func<ReadOnlySpan<Vector3>, ReadOnlySpan<Vector3>, bool>? acceptStaged)
    {
        int count = NodeToSource.Count;
        if (positions.Length != SourceToNode.Count || normals.Length != positions.Length ||
            offsets.Length != count || positions.Overlaps(normals))
            throw new ArgumentException("Expected separate source streams and one displacement per node.");

        var next = new Vector3[sources.Length];
        var before = new Point3[count];
        var after = new Point3[count];
        bool changed = false;
        for (int j = 0; j < count; j++)
        {
            var delta = Weights[j] * Point(offsets[j]);
            if (!delta.IsFinite) return false;
            for (int k = first[j]; k < first[j + 1]; k++)
            {
                int i = sources[k];
                var p = Point(positions[i]);
                var n = Point(normals[i]);
                if (!p.IsFinite || !n.IsFinite || n == default) return false;
                var q = p + delta;
                next[k] = delta == default ? positions[i] : new((float)q.X, (float)q.Y, (float)q.Z);
                if (!Point(next[k]).IsFinite) return false;
                changed |= next[k] != positions[i];
            }
            before[j] = Point(positions[sources[first[j]]]);
            after[j] = Point(next[first[j]]);
        }
        if (!changed) return true;

        if (acceptStaged != null && !acceptStaged(positions, next)) return false;
        var result = new Vector3[sources.Length];
        for (int k = first[^1]; k < sources.Length; k++)
        {
            next[k] = positions[sources[k]];
            result[k] = normals[sources[k]];
        }
        var turns = Array.ConvertAll(geometry, f => PanelRotation.Measure(f, before, after));
        for (int j = 0; j < count; j++)
        {
            var rotation = incident[j].Length == 0 ? default : PanelRotation.Average(incident[j], turns);
            for (int k = first[j]; k < first[j + 1]; k++)
            {
                var n = normals[sources[k]];
                result[k] = rotation.V == default ? n : rotation.Apply(Point(n));
                if (!Point(result[k]).IsFinite) return false;
            }
        }
        foreach (var (original, staged) in affected)
            if (!PreservesFace(original, positions, normals, staged, next, result)) return false;
        for (int k = 0; k < first[^1]; k++)
        {
            positions[sources[k]] = next[k];
            normals[sources[k]] = result[k];
        }
        return true;
    }

    // Test actual rounded source triangles, including reverse copies. Compare against
    // the authored orientation, since some reverse copies deliberately share normals.
    private static bool PreservesFace(Face f, ReadOnlySpan<Vector3> p, ReadOnlySpan<Vector3> n,
        Face staged, ReadOnlySpan<Vector3> q, ReadOnlySpan<Vector3> updated)
    {
        static Point3 Area(Face f, ReadOnlySpan<Vector3> p) =>
            (Point(p[f.B]) - Point(p[f.A])).Cross(Point(p[f.C]) - Point(p[f.A]));
        static Point3 Light(Face f, Point3 area, ReadOnlySpan<Vector3> n) =>
            new(area.Dot(Point(n[f.A])), area.Dot(Point(n[f.B])), area.Dot(Point(n[f.C])));
        var source = Area(f, p);
        var target = Area(staged, q);
        if (!source.IsFinite || !target.IsFinite) return false;
        if (target == default) return source == default;
        var b = Light(staged, target, updated);
        if (!b.IsFinite) return false;
        // A newly visible triangle has no previous orientation to compare against.
        // Require its updated corners to agree with the new geometric normal.
        if (source == default) return b.Min > 0;
        if (source.Dot(target) <= 0) return false;
        var a = Light(f, source, n);
        if (!a.IsFinite) return false;
        double center = a.X + a.Y + a.Z, final = b.X + b.Y + b.Z;
        bool Safe(double x, double y) => x * y >= 0 && (center + 3 * x <= 0 || final + 3 * y > 0);
        return (center <= 0 || final > 0) && Safe(a.X, b.X) && Safe(a.Y, b.Y) && Safe(a.Z, b.Z);
    }
}
