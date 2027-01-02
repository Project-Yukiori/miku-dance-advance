// Copyright (c) 2027 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using static Yukiori.Physics.SurfaceContact.ProjectedContacts;

namespace Yukiori.Physics.SurfaceContact;

/// <summary>Conservative pairs in the uncorrected hip projection. A crossing elsewhere
/// on a support can activate a distant patch. Neither depth nor facing is a safe
/// rejection here. Keep touching boxes and apply permissions separately per source.</summary>
internal sealed class PanelContactIndex
{
    private readonly record struct Node(int Left, int Right, int Face);
    private sealed record Bounds(Box[] Panel, Box[][] Support);

    private readonly Face[] sheet;
    private readonly LocalSurface[] sources;
    private readonly bool[][] allowed;
    private readonly Node[] tree;
    private readonly Bounds? bind;
    private readonly Bounds current;
    private bool hasPose;

    public PanelContactIndex(Face[] sheet, LocalSurface[] surfaces, Point3[]? projected)
    {
        this.sheet = sheet;
        sources = surfaces;
        allowed = Array.ConvertAll(surfaces, surface =>
        {
            var mask = new bool[sheet.Length];
            foreach (int i in surface.AllowedFaces) mask[i] = true;
            return mask;
        });

        bool direct = projected == null || sheet.Length <= 1 || sources.Sum(s => s.Support.Length) <= 1;
        tree = direct ? [] : new Node[checked(2 * sheet.Length - 1)];
        Bounds Allocate() => new(new Box[direct ? sheet.Length : tree.Length],
            Array.ConvertAll(surfaces, s => new Box[s.Support.Length]));
        current = Allocate();
        if (projected == null) return;
        bind = Allocate();
        if (!direct) BuildTree(Array.ConvertAll(sheet, f => ProjectedBox(f, projected)));
        Refit(bind, f => ProjectedBox(f, projected));
    }

    private void BuildTree(Box[] boxes)
    {
        var order = Enumerable.Range(0, boxes.Length).ToArray();
        var byX = ByCenter(box => box.Left + box.Right);
        var byY = ByCenter(box => box.Bottom + box.Top);
        int next = 0;
        Build(0, boxes.Length);

        IComparer<int> ByCenter(Func<Box, double> key) => Comparer<int>.Create((a, b) =>
        {
            int comparison = key(boxes[a]).CompareTo(key(boxes[b]));
            return comparison != 0 ? comparison : a.CompareTo(b);
        });

        // Median split along the wider spread of box centers. Face order
        // breaks ties, including sheets seen edge-on. Parents follow children.
        int Build(int start, int count)
        {
            if (count == 1)
            {
                int face = order[start];
                tree[next] = new(-1, -1, face);
                return next++;
            }

            var range = Center(boxes[order[start]]);
            for (int i = start + 1; i < start + count; i++)
                range = range.Union(Center(boxes[order[i]]));
            bool horizontal = range.Right - range.Left >= range.Top - range.Bottom;
            Array.Sort(order, start, count, horizontal ? byX : byY);

            int half = count / 2;
            int left = Build(start, half), right = Build(start + half, count - half);
            tree[next] = new(left, right, -1);
            return next++;
        }
    }

    private static Box Center(Box box)
    {
        double x = (box.Left + box.Right) / 2, y = (box.Bottom + box.Top) / 2;
        return new(x, x, y, y);
    }

    private static Box ProjectedBox(Face f, Point3[] p) => new(p[f.A], p[f.B], p[f.C]);

    // Topology and permissions are fixed at import. Children precede their
    // parent, so a single forward pass replaces all bounds even after a jump.
    private void Refit(Bounds bounds, Func<Face, Box> box)
    {
        var panel = bounds.Panel;
        if (tree.Length == 0)
        {
            for (int i = 0; i < sheet.Length; i++) panel[i] = box(sheet[i]);
        }
        for (int i = 0; i < tree.Length; i++)
        {
            ref readonly var node = ref tree[i];
            panel[i] = node.Face >= 0 ? box(sheet[node.Face])
                : panel[node.Left].Union(panel[node.Right]);
        }
        for (int i = 0; i < sources.Length; i++)
        {
            var support = sources[i].Support;
            for (int j = 0; j < support.Length; j++)
                bounds.Support[i][j] = box(support[j]);
        }
    }

    public void Update(Point3[] projected)
    {
        Refit(current, f => ProjectedBox(f, projected));
        hasPose = true;
    }

    public void Update(PanelPose pose)
    {
        Refit(current, pose.Bounds);
        hasPose = true;
        bool any = false;
        foreach (var (source, support, face) in Candidates(current: true))
        {
            pose.Load(sources[source].Support[support]);
            pose.Load(sheet[face]);
            any = true;
        }
        // Every permitted overlap now has exact corners. Tightening boxes
        // cannot introduce pairs that were absent from the conservative pass.
        if (any) Refit(current, pose.Bounds);
    }

    public void Reset() => hasPose = false;

    public IEnumerable<(int Source, int Support, int Sheet)> Candidates(bool current)
    {
        for (int i = 0; i < sources.Length; i++)
            foreach (var (support, face) in Pairs(i, current))
                yield return (i, support, face);
    }

    public IEnumerable<(int Support, int Sheet)> Pairs(int source, bool current)
    {
        var bounds = current ? this.current : bind;
        if (bounds == null || (current && !hasPose)) yield break;
        // Scratch belongs to the enumeration. Queries can be nested or stopped early.
        List<int> matches = [];
        var support = bounds.Support[source];
        var mask = allowed[source];
        for (int j = 0; j < support.Length; j++)
        {
            var body = support[j];
            if (tree.Length == 0)
            {
                for (int k = 0; k < sheet.Length; k++)
                    if (mask[k] && body.Overlaps(bounds.Panel[k])) yield return (j, k);
                continue;
            }

            matches.Clear();
            Visit(tree.Length - 1, bounds.Panel, body, mask, matches);
            matches.Sort();
            foreach (int face in matches) yield return (j, face);
        }
    }

    private void Visit(int index, Box[] panel, in Box body, bool[] mask, List<int> matches)
    {
        ref readonly var node = ref tree[index];
        if (!body.Overlaps(panel[index])) return;
        if (node.Face >= 0)
        {
            if (mask[node.Face]) matches.Add(node.Face);
            return;
        }
        Visit(node.Left, panel, body, mask, matches);
        Visit(node.Right, panel, body, mask, matches);
    }
}
