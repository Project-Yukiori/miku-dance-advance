// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Yukiori.Physics.SurfaceContact;

/// <summary>Build once, in bind space. Never identify nodes by posed proximity.</summary>
internal sealed class PanelTopology
{
    private readonly Point3[] rest;
    private readonly Face[] faces;
    private readonly HashSet<int> front;
    private readonly HashSet<int> selected;
    private readonly HashSet<int> open;
    private readonly int[] parent;
    private readonly HashSet<int> conflicted = [];

    public PanelTopology(Point3[] rest, Face[] faces, IReadOnlyList<int> panel, IEnumerable<int> openings)
    {
        this.rest = rest;
        this.faces = faces;
        selected = panel.ToHashSet();
        if (selected.Count != panel.Count || selected.Any(i => (uint)i >= faces.Length))
            throw new ArgumentException("Invalid or repeated panel face.", nameof(panel));
        foreach (var (a, b, c) in faces)
            if ((uint)a >= rest.Length || (uint)b >= rest.Length || (uint)c >= rest.Length)
                throw new InvalidDataException("Invalid source vertex.");
        front = panel.SelectMany(i => faces[i].Ids).ToHashSet();
        open = openings.ToHashSet();
        if (!open.IsSubsetOf(front)) throw new ArgumentException("Opening outside panel.", nameof(openings));
        if (front.Any(i => !rest[i].IsFinite)) throw new InvalidDataException("Nonfinite panel.");
        parent = Enumerable.Range(0, rest.Length).ToArray();
    }

    private int Root(int i)
    {
        while (parent[i] != i) i = parent[i] = parent[parent[i]];
        return i;
    }

    private void Join(int i, int j)
    {
        int a = Root(i), b = Root(j);
        parent[Math.Max(a, b)] = Math.Min(a, b);
    }

    private readonly record struct Edge(int I, int J, int Opposite, int Face);
    private enum MatchKind { Nearby, Local, Exact }

    private IEnumerable<Edge> Boundary()
    {
        foreach (int f in selected)
        {
            var (a, b, c) = faces[f];
            yield return new(a, b, c, f);
            yield return new(b, c, a, f);
            yield return new(c, a, b, f);
        }
    }

    // Require reciprocal unique half-edges. Multiple such seams can meet at a single node.
    public void Stitch(double distance, Func<int, int, bool> compatible)
    {
        var edges = Boundary().GroupBy(e => e.I < e.J ? (e.I, e.J) : (e.J, e.I))
            .Where(g => g.Count() == 1).Select(g => g.Single()).ToArray();
        Point3 Cell(int i) => new(Math.Floor(rest[i].X / distance),
            Math.Floor(rest[i].Y / distance), Math.Floor(rest[i].Z / distance));
        var grid = edges.ToLookup(e => Cell(e.I));
        double SquaredDistance(int i, int j)
        {
            var d = rest[i] - rest[j];
            return d.Dot(d);
        }
        double radiusSquared = distance * distance;
        bool Near(int i, int j) => SquaredDistance(i, j) <= radiusSquared;
        // Opposite sides of a tiny quad can fit inside the search radius. Do not
        // pair an endpoint with a different vertex across a closer third corner.
        bool Correspond(int i, int j, int oppositeI, int oppositeJ)
        {
            double gap = SquaredDistance(i, j);
            return gap <= radiusSquared && gap < SquaredDistance(i, oppositeJ)
                && gap < SquaredDistance(j, oppositeI);
        }
        Point3 Area(Face f) => (rest[f.B] - rest[f.A]).Cross(rest[f.C] - rest[f.A]);
        // Resolve competing short edges only when the endpoint neighborhoods cannot
        // overlap across either triangle. Its smallest altitude is twice area / longest side.
        bool Local(Edge e, double gapSquared)
        {
            var area = Area(faces[e.Face]);
            double longestSquared = Math.Max(SquaredDistance(e.I, e.J),
                Math.Max(SquaredDistance(e.I, e.Opposite), SquaredDistance(e.J, e.Opposite)));
            return 4 * gapSquared * longestSquared < area.Dot(area);
        }
        MatchKind Kind(Edge e, Edge other)
        {
            double gapSquared = Math.Max(SquaredDistance(e.I, other.J), SquaredDistance(e.J, other.I));
            if (gapSquared == 0) return MatchKind.Exact;
            return Local(e, gapSquared) && Local(other, gapSquared) ? MatchKind.Local : MatchKind.Nearby;
        }
        Edge? Match(Edge e)
        {
            Edge? match = null;
            var best = MatchKind.Nearby;
            bool ambiguous = false;
            var cell = Cell(e.J);
            for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
            for (int dz = -1; dz <= 1; dz++)
                foreach (var other in grid[cell + new Point3(dx, dy, dz)])
                {
                    if (other.Face == e.Face || !Correspond(e.J, other.I, e.Opposite, other.Opposite)
                        || !Correspond(e.I, other.J, e.Opposite, other.Opposite)) continue;
                    // On short edges both endpoint orders can be within the search radius.
                    if ((rest[e.J] - rest[e.I]).Dot(rest[other.J] - rest[other.I]) >= 0) continue;
                    var kind = Kind(e, other);
                    if (kind < best) continue;
                    ambiguous = match != null && kind == best;
                    best = kind;
                    match = other;
                }
            return ambiguous ? null : match;
        }
        void Connect(int i, int j)
        {
            if (i != j && !open.Contains(i) && !open.Contains(j)) Join(i, j);
        }
        foreach (var edge in edges)
        {
            if (Match(edge) is not Edge other || edge.Face >= other.Face || Match(other) != edge) continue;
            var (a, b, x, f) = edge;
            var (d, c, y, g) = other;
            // Opposite half-edge directions establish winding even on sharp folds.
            // When all three corners are close, only an exact common edge can distinguish
            // thin neighbors. An exact reverse triangle still needs explicit back pairing.
            if (Near(x, y) && (rest[x] == rest[y] || rest[a] != rest[c] || rest[b] != rest[d])) continue;
            if (Area(faces[f]) == default || Area(faces[g]) == default ||
                !compatible(a, c) || !compatible(b, d)) continue;
            Connect(a, c);
            Connect(b, d);
        }

        // A proximity chain is not a weld. Keep separate indices, but treat the
        // entire junction as an attachment so neither bank can tear away.
        foreach (var group in front.GroupBy(Root))
        {
            if (group.Count() <= 2 || !group.Any(i => group.Any(j => !Near(i, j)))) continue;
            conflicted.UnionWith(group);
            foreach (int i in group) parent[i] = i;
        }
    }

    public void AttachBack(IReadOnlyDictionary<int, int> pairs, Func<int, int, bool> compatible)
    {
        if (!selected.IsSupersetOf(pairs.Keys)) throw new ArgumentException("Unknown front face.", nameof(pairs));
        foreach (var (f, g) in pairs)
        {
            if ((uint)g >= faces.Length || !selected.Add(g))
                throw new ArgumentException("Invalid or repeated back face.", nameof(pairs));
            int[] a = faces[f].Ids, b = faces[g].Ids;
            int start = Array.FindIndex(b, v => rest[v] == rest[a[0]]);
            if (start < 0 || a.Select(i => rest[i]).Distinct().Count() != 3)
                throw new ArgumentException("Ambiguous or missing reverse copy.", nameof(pairs));
            for (int k = 0; k < 3; k++)
            {
                int i = a[k], j = b[(start + 3 - k) % 3];
                if (front.Contains(j) || rest[i] != rest[j] || !compatible(i, j))
                    throw new ArgumentException("Incompatible reverse copy.", nameof(pairs));
                Join(i, j);
            }
        }
    }

    public LinedPanel? BindLining(IReadOnlyList<int> outer, IEnumerable<int> movable,
        IReadOnlyList<int> lining, IEnumerable<int> liningMovable, HashSet<int> excluded,
        double width, double seam, double maximumGap, Func<int, int, bool> compatible)
    {
        if (outer.Count == 0 || outer.Count != lining.Count) return null;
        var pairs = new LiningPair[outer.Count];
        var owners = new Dictionary<int, int>();
        var followers = new Dictionary<int, int>();
        var active = liningMovable.ToHashSet();
        for (int k = 0; k < pairs.Length; k++)
        {
            int index = lining[k];
            if ((uint)index >= faces.Length || !selected.Add(index)) return null;
            var match = LiningPair.Match(faces[outer[k]], faces[index], rest, seam, maximumGap);
            if (match is not { } pair) return null;
            pairs[k] = pair;
            foreach (var (i, j) in pair.Outer.Ids.Zip(pair.Inner.Ids))
            {
                // An inner vertex cannot connect distinct outer nodes, especially slit banks.
                if (front.Contains(j) || !compatible(i, j) || excluded.Contains(i) || excluded.Contains(j) ||
                    (!owners.TryAdd(j, i) && Root(owners[j]) != Root(i))) return null;
                // Multiple index splits on the lining must still describe one physical layer.
                if (!followers.TryAdd(Root(i), j))
                {
                    int other = followers[Root(i)];
                    if ((rest[j] - rest[other]).Length() > seam || !compatible(j, other)) return null;
                }
            }
        }
        if (!active.IsSubsetOf(owners.Keys)) return null;
        var allowed = movable.ToHashSet();
        foreach (var (j, i) in owners)
        {
            if (!active.Contains(j)) allowed.Remove(i);
            Join(i, j);
        }
        return LinedPanel.Create(Build(allowed, excluded, width), pairs, rest);
    }

    public PanelMap Build(IEnumerable<int> activeVertices, HashSet<int> excluded, double width)
    {
        if (!double.IsFinite(width) || width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        var active = activeVertices.ToHashSet();
        if (!active.IsSubsetOf(front)) throw new ArgumentException("Active vertex outside panel.", nameof(activeVertices));
        var groups = selected.SelectMany(i => faces[i].Ids).Distinct().Order().GroupBy(Root)
            .Select(g => g.OrderByDescending(front.Contains).ToArray()).OrderBy(g => g[0]).ToArray();
        // A slit bank may own a back copy. That copy must never bridge the two banks.
        if (groups.Any(g => g.Any(open.Contains) && g.Count(front.Contains) > 1))
            throw new ArgumentException("Reverse copies connect across an opening.");
        int[] inverse = new int[rest.Length];
        Array.Fill(inverse, -1);
        for (int j = 0; j < groups.Length; ++j)
            foreach (int i in groups[j]) inverse[i] = j;

        var rim = conflicted.Select(i => inverse[i]).ToHashSet();
        var affected = new List<Face>();
        for (int i = 0; i < faces.Length; i++)
        {
            var f = faces[i];
            if (inverse[f.A] < 0 && inverse[f.B] < 0 && inverse[f.C] < 0) continue;
            affected.Add(f);
            if (!selected.Contains(i))
                foreach (int v in f.Ids)
                    if (inverse[v] >= 0) rim.Add(inverse[v]);
        }
        double Weight(int[] group)
        {
            if (group.Any(i => excluded.Contains(i) || (front.Contains(i) && !active.Contains(i)))) return 0;
            double distance = width;
            foreach (int j in rim)
                distance = Math.Min(distance, (rest[group[0]] - rest[groups[j][0]]).Length());
            double u = distance / width;
            return u * u * (3 - 2 * u);
        }
        Face Canonical(int index)
        {
            var (a, b, c) = faces[index];
            a = inverse[a];
            b = inverse[b];
            c = inverse[c];
            if (a > b) (a, b) = (b, a);
            if (b > c) (b, c) = (c, b);
            if (a > b) (a, b) = (b, a);
            return new(a, b, c);
        }
        var geometry = selected.Select(Canonical).Distinct().OrderBy(f => f.A).ThenBy(f => f.B).ThenBy(f => f.C);
        return new(groups, inverse, groups.Select(Weight).ToArray(), geometry.ToArray(), affected.ToArray(), excluded);
    }
}
