// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using static Yukiori.Physics.SurfaceContact.PanelMap;

namespace Yukiori.Physics.SurfaceContact;

// Both faces are stored in OUTER order. Inner has been reversed and cyclically aligned.
internal readonly record struct LiningPair(Face Outer, Face Inner)
{
    public static LiningPair? Match(Face outer, Face inner, Point3[] rest, double seam, double maxGap)
    {
        int[] a = outer.Ids, b = inner.Ids;
        // Reject ties and crossed correspondences even for explicitly paired faces.
        int Nearest(int i, int[] candidates)
        {
            int result = -1;
            double best = double.PositiveInfinity;
            foreach (int j in candidates)
            {
                var d = rest[i] - rest[j];
                double squared = d.Dot(d);
                if (squared == best) result = -1;
                if (squared >= best) continue;
                best = squared;
                result = j;
            }
            return best > seam * seam && best <= maxGap * maxGap ? result : -1;
        }
        int start = Array.IndexOf(b, Nearest(a[0], b));
        if (start < 0) return null;
        for (int k = 0; k < 3; k++)
        {
            int i = a[k], j = b[(start + 3 - k) % 3];
            if (Nearest(i, b) != j || Nearest(j, a) != i) return null;
        }
        Face aligned = new(b[start], b[(start + 2) % 3], b[(start + 1) % 3]);
        return Separated(rest[a[0]], rest[a[1]], rest[a[2]], rest[aligned.A], rest[aligned.B], rest[aligned.C])
            ? new(outer, aligned) : null;
    }

    // Each connector must point through both surfaces, predominantly along their
    // normals. Reject tangential neighbors, folds through the lining and collapsed faces.
    private static bool Separated(Point3 a, Point3 b, Point3 c, Point3 x, Point3 y, Point3 z)
    {
        static bool Across(Point3 d, Point3 n)
        {
            double projection = d.Dot(n);
            return projection > 0 && 2 * projection * projection > d.Dot(d) * n.Dot(n);
        }
        var front = (b - a).Cross(c - a);
        var back = (y - x).Cross(z - x);
        bool Valid(Point3 d) => Across(d, front) && Across(d, back);
        return Across(front, back) && Valid(a - x) && Valid(b - y) && Valid(c - z);
    }

    public bool Separated(ReadOnlySpan<Vector3> p) =>
        Separated(Point(p[Outer.A]), Point(p[Outer.B]), Point(p[Outer.C]),
            Point(p[Inner.A]), Point(p[Inner.B]), Point(p[Inner.C]));

    public LiningPair Remap(IReadOnlyDictionary<int, int> slots)
    {
        Face Map(Face f) => new(slots[f.A], slots[f.B], slots[f.C]);
        return new(Map(Outer), Map(Inner));
    }
}
