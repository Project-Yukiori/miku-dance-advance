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
    private readonly record struct Node(Box Bounds, int Left, int Right, int Face);
    private readonly record struct Source(Box[] Support, bool[] Allowed);
    private readonly Source[] sources;
    private readonly Node[] tree;
    private readonly Box[] direct;

    public PanelContactIndex(Face[] sheet, LocalSurface[] surfaces, Func<int, Point3> project)
    {
        Box Bounds(Face f) => new(project(f.A), project(f.B), project(f.C));
        sources = Array.ConvertAll(surfaces, surface =>
        {
            var allowed = new bool[sheet.Length];
            foreach (int i in surface.AllowedFaces) allowed[i] = true;
            return new Source(Array.ConvertAll(surface.Support, Bounds), allowed);
        });

        var boxes = Array.ConvertAll(sheet, Bounds);
        if (sheet.Length <= 1 || sources.Sum(s => s.Support.Length) <= 1)
        {
            direct = boxes;
            tree = [];
            return;
        }

        direct = [];
        tree = new Node[checked(2 * boxes.Length - 1)];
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
                tree[next] = new(boxes[face], -1, -1, face);
                return next++;
            }

            var range = Center(boxes[order[start]]);
            for (int i = start + 1; i < start + count; i++)
                range = range.Union(Center(boxes[order[i]]));
            bool horizontal = range.Right - range.Left >= range.Top - range.Bottom;
            Array.Sort(order, start, count, horizontal ? byX : byY);

            int half = count / 2;
            int left = Build(start, half), right = Build(start + half, count - half);
            tree[next] = new(tree[left].Bounds.Union(tree[right].Bounds), left, right, -1);
            return next++;
        }
    }

    private static Box Center(Box box)
    {
        double x = (box.Left + box.Right) / 2, y = (box.Bottom + box.Top) / 2;
        return new(x, x, y, y);
    }

    public IEnumerable<(int Source, int Support, int Sheet)> Query()
    {
        // Scratch belongs to the enumeration. Queries can be nested or stopped early.
        List<int> matches = [];
        for (int i = 0; i < sources.Length; i++)
        {
            var source = sources[i];
            for (int j = 0; j < source.Support.Length; j++)
            {
                var body = source.Support[j];
                if (tree.Length == 0)
                {
                    for (int k = 0; k < direct.Length; k++)
                        if (source.Allowed[k] && body.Overlaps(direct[k])) yield return (i, j, k);
                    continue;
                }

                matches.Clear();
                Visit(tree.Length - 1, body, source.Allowed, matches);
                matches.Sort();
                foreach (int face in matches) yield return (i, j, face);
            }
        }
    }

    private void Visit(int index, in Box body, bool[] allowed, List<int> matches)
    {
        ref readonly var node = ref tree[index];
        if (!body.Overlaps(node.Bounds)) return;
        if (node.Face >= 0)
        {
            if (allowed[node.Face]) matches.Add(node.Face);
            return;
        }
        Visit(node.Left, body, allowed, matches);
        Visit(node.Right, body, allowed, matches);
    }
}
