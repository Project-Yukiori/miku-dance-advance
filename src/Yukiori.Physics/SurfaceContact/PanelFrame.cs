// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Yukiori.Physics.SurfaceContact;

internal readonly record struct PanelBone(Point3 Position, int Parent, bool Driven, bool Dynamic);

// Bind-space reference for upright rigs. Distances are relative to vertical leg height.
// A competing bilateral skeleton is reason to abstain, even if one solution is taller.
internal sealed record PanelFrame(PanelBone[] Bones, int Pelvis, int Right, int Left,
    Point3 Center, double Width, double Height, HashSet<int> Torso, HashSet<int> Excluded)
{
    public double Stature => Height / .6;
    private readonly record struct Leg(int Hip, int End, double Drop, bool Bent);

    public static double Horizontal(Point3 d) => Math.Sqrt(d.X * d.X + d.Z * d.Z);
    private static double Sagittal(Point3 d) => Math.Sqrt(d.Y * d.Y + d.Z * d.Z);

    public static PanelFrame? Find(PanelBone[] bones)
    {
        var children = Enumerable.Range(0, bones.Length).ToLookup(i => bones[i].Parent);
        var legs = new List<Leg>();
        IEnumerable<(int Child, double Drop)> Drops(int i)
        {
            foreach (int j in children[i])
            {
                var d = bones[i].Position - bones[j].Position;
                if (!bones[j].Driven && !bones[j].Dynamic && d.Y > 0 && Horizontal(d) <= .40 * d.Y)
                    yield return (j, d.Y);
            }
        }

        for (int i = 0; i < bones.Length; i++)
        {
            if (bones[i].Driven || bones[i].Dynamic) continue;
            foreach (var (knee, thigh) in Drops(i))
            {
                legs.Add(new(i, knee, thigh, false));
                foreach (var (ankle, shin) in Drops(knee))
                    if (shin / thigh is > .5 and < 2) legs.Add(new(i, ankle, thigh + shin, true));
            }
        }
        if (legs.Count == 0) return null;
        double minimum = .55 * legs.Max(l => l.Drop);
        var candidates = legs.Where(l => l.Drop >= minimum).OrderBy(l => bones[l.Hip].Position.X).ToArray();
        foreach (bool bent in new[] { true, false })
        {
            PanelFrame? best = null;
            double runnerUp = 0;
            for (int i = 0; i < candidates.Length; i++)
            {
                var a = candidates[i];
                if (a.Bent != bent) continue;
                for (int j = i + 1; j < candidates.Length; j++)
                {
                    var b = candidates[j];
                    if (bones[b.Hip].Position.X - bones[a.Hip].Position.X > .5 * a.Drop) break;
                    if (b.Bent != bent || Match(bones, a, b) is not { } frame) continue;
                    if (best == null || frame.Height > best.Height)
                    {
                        runnerUp = best?.Height ?? 0;
                        best = frame;
                    }
                    else runnerUp = Math.Max(runnerUp, frame.Height);
                }
            }
            if (best != null) return runnerUp >= .95 * best.Height ? null : best;
        }
        return null;
    }

    // The caller supplies the validated parent forest of the rig.
    private static PanelFrame? Match(PanelBone[] bones, Leg right, Leg left)
    {
        double h = (right.Drop + left.Drop) / 2;
        var r = bones[right.Hip].Position;
        var l = bones[left.Hip].Position;
        double width = l.X - r.X;
        if (Math.Abs(right.Drop - left.Drop) > .12 * h || width <= .07 * h || width >= .40 * h ||
            Sagittal(r - l) > .07 * h || Sagittal(bones[right.End].Position - bones[left.End].Position) > .12 * h)
            return null;

        IEnumerable<int> Path(int i)
        {
            for (; i >= 0; i = bones[i].Parent) yield return i;
        }
        var other = Path(left.Hip).ToHashSet();
        int pelvis = Path(right.Hip).FirstOrDefault(other.Contains, -1);
        var center = .5 * (r + l);
        if (pelvis < 0 || pelvis == right.Hip || pelvis == left.Hip ||
            (bones[pelvis].Position - center).Length() > .32 * h ||
            Horizontal(bones[pelvis].Position - center) > .35 * width) return null;

        int Branch(int hip) => Path(hip).First(i => bones[i].Parent == pelvis);
        HashSet<int> excluded = [Branch(right.Hip), Branch(left.Hip)];
        var trunk = Path(pelvis).ToHashSet();
        bool upper = false;
        for (int i = 0; i < bones.Length; i++)
        {
            var d = bones[i].Position - center;
            if (bones[i].Dynamic || d.Y <= .42 * h || d.Y >= 1.25 * h || Horizontal(d) >= .19 * h ||
                !Path(i).Any(trunk.Contains) || Path(i).Any(excluded.Contains)) continue;
            upper = true;
            trunk.UnionWith(Path(i).Where(k => Horizontal(bones[k].Position - center) < .18 * h));
        }
        trunk.RemoveWhere(i =>
        {
            var d = bones[i].Position - center;
            return bones[i].Dynamic || d.Y <= -.18 * h || d.Y >= .62 * h || Horizontal(d) >= .20 * h;
        });
        return upper && trunk.Contains(pelvis)
            ? new(bones, pelvis, right.Hip, left.Hip, center, width, h, trunk, excluded) : null;
    }

    public bool[] Hanging()
    {
        var children = Enumerable.Range(0, Bones.Length).ToLookup(i => Bones[i].Parent);
        var result = new bool[Bones.Length];
        var pending = new Queue<int>(Torso);
        while (pending.TryDequeue(out int parent))
        {
            foreach (int i in children[parent])
            {
                if (Excluded.Contains(i) || Torso.Contains(i) || Bones[i].Driven) continue;
                double y = Bones[i].Position.Y;
                bool valid = Torso.Contains(parent)
                    ? y - Center.Y > -.20 * Height && y - Center.Y < .48 * Height
                    : y - Bones[parent].Position.Y <= .06 * Height;
                if (!valid) continue;
                result[i] = true;
                pending.Enqueue(i);
            }
        }
        return result;
    }

    public IEnumerable<int> Strand(int i)
    {
        for (; i >= 0 && !Torso.Contains(i); i = Bones[i].Parent) yield return i;
    }
}
