// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Yukiori.Physics.SurfaceContact;

internal readonly record struct Face(int A, int B, int C)
{
    public int[] Ids => [A, B, C];
    public Point3 Sample(double[] values) => new(values[A], values[B], values[C]);
    public Point3 Normal(Point3[] p) => (p[B] - p[A]).Cross(p[C] - p[A]).Unit();
    public Point3 Blend(Point3[] p, Point3 w) => w.X * p[A] + w.Y * p[B] + w.Z * p[C];
}

internal sealed class Panel
{
    public const double Crease = 15, Retain = .75;
    private const double Turn = 10, Stretch = .15;
    internal static bool AllowsLength(double ratio) => ratio is >= 1 - Stretch and <= 1 + Stretch;

    public readonly Face[] Faces;
    public readonly (int I, int J)[] Edges;
    public readonly Hinge[] Hinges;
    public readonly int Count;

    public sealed record Hinge(int I, int J, Face Front, Face Back)
    {
        public int[] Vertices { get; } = Front.Ids.Concat(Back.Ids).Distinct().Order().ToArray();
        public double Angle(Point3[] points)
        {
            Point3 a = Front.Normal(points), b = Back.Normal(points);
            return Math.Atan2((points[J] - points[I]).Unit().Dot(a.Cross(b)), a.Dot(b)) * (180 / Math.PI);
        }
    }
    public Panel(Face[] faces)
    {
        if (faces.Length == 0) throw new ArgumentException("Empty panel.", nameof(faces));
        Faces = faces.ToArray();
        var graph = new Dictionary<(int, int), List<(Face Face, bool Forward)>>();
        foreach (var f in Faces)
        {
            int[] ids = f.Ids;
            if (f.A == f.B || f.B == f.C || f.C == f.A) throw new InvalidDataException("Repeated vertex.");
            for (int i = 0; i < 3; i++)
            {
                int a = ids[i], b = ids[(i + 2) % 3];
                var edge = a < b ? (a, b) : (b, a);
                if (!graph.TryGetValue(edge, out var links)) graph[edge] = links = [];
                links.Add((f, b < a));
            }
        }
        Edges = graph.Keys.Order().ToArray();
        var vertices = Faces.SelectMany(f => f.Ids).Distinct().Order().ToArray();
        Count = vertices.Length;
        if (!vertices.SequenceEqual(Enumerable.Range(0, Count))) throw new InvalidDataException("Panel indices must be dense and start at zero.");
        List<Hinge> hinges = [];
        foreach (var e in Edges)
        {
            var links = graph[e];
            if (links.Count == 1) continue;
            if (links.Count != 2 || links[0].Forward == links[1].Forward) throw new InvalidDataException("Non-manifold or inconsistently wound edge.");
            hinges.Add(new(e.I, e.J, links.First(x => x.Forward).Face, links.First(x => !x.Forward).Face));
        }
        Hinges = hinges.ToArray();
    }

    // Independent hip passes cannot each spend the full length and turn
    // allowance of a shared feature. Bound travel in the original pose so
    // the same limits hold after combining the two sparse updates.
    internal void LimitSeamTravel(Point3[] p, Point3[] projected, double[] caps)
    {
        double Height(int i) => projected[i].Z;
        void Bound(Face f, double fraction)
        {
            var ab = p[f.B] - p[f.A];
            var ac = p[f.C] - p[f.A];
            double longest = Math.Max(ab.Length(), Math.Max(ac.Length(), (ac - ab).Length()));
            double altitude = ab.Cross(ac).Length() / longest;
            // A triangle's minimum width is its shortest altitude. Along
            // the new normal the original corners span at most twice their
            // travel, hence sin(normal turn) <= 2 * travel / altitude.
            double limit = altitude * fraction / 2;
            caps[f.A] = Math.Min(caps[f.A], limit);
            caps[f.B] = Math.Min(caps[f.B], limit);
            caps[f.C] = Math.Min(caps[f.C], limit);
        }

        foreach (var f in Faces)
        {
            var z = new Point3(Height(f.A), Height(f.B), Height(f.C));
            if (z.Min < 0 && z.Max > 0) Bound(f, Stretch);
        }
        foreach (var hinge in Hinges)
        {
            bool near = false, far = false;
            foreach (int i in hinge.Vertices)
            {
                near |= Height(i) > 0;
                far |= Height(i) < 0;
            }
            if (!near || !far) continue;

            // A folded seam can sit off center. Neither side owns the
            // common edge between two oppositely facing wings.
            if (ProjectedContacts.OppositeFacing(hinge.Front, hinge.Back, projected))
                caps[hinge.I] = caps[hinge.J] = 0;

            double angle = Math.Abs(hinge.Angle(p));
            double budget = Turn;
            if (angle >= Crease)
                budget = Math.Min(budget, Math.Min(angle * (1 - Retain), 180 - angle));
            double fraction = Math.Sin(.5 * budget * Math.PI / 180);
            Bound(hinge.Front, fraction);
            Bound(hinge.Back, fraction);
        }
    }

    internal double[] OneRingMaximum(double[] values)
    {
        var result = values.ToArray();
        foreach (var (i, j) in Edges)
        {
            result[i] = Math.Max(result[i], values[j]);
            result[j] = Math.Max(result[j], values[i]);
        }
        return result;
    }

    public sealed class Snapshot
    {
        private readonly Panel mesh;
        private readonly double[] lengths;
        private readonly Point3[] normals;
        public readonly double[] Angles;
        public readonly double Median;
        public Snapshot(Panel mesh, Point3[] p)
        {
            this.mesh = mesh;
            lengths = mesh.Edges.Select(e => (p[e.I] - p[e.J]).Length()).ToArray();
            normals = mesh.Faces.Select(f => f.Normal(p)).ToArray();
            Angles = mesh.Hinges.Select(h => h.Angle(p)).ToArray();
            var sorted = lengths.Order().ToArray();
            Median = (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
        }
        public bool AllowsEdge(int k, Point3[] q)
        {
            var (i, j) = mesh.Edges[k];
            return AllowsLength((q[i] - q[j]).Length() / lengths[k]);
        }

        public bool AllowsHinge(int k, Point3[] q)
        {
            double angle = mesh.Hinges[k].Angle(q), before = Angles[k];
            return Math.Abs(Math.IEEERemainder(angle - before, 360)) <= Turn &&
                (Math.Abs(before) < Crease || angle / before >= Retain);
        }

        public bool Allows(Point3[] q)
        {
            for (int k = 0; k < lengths.Length; k++)
                if (!AllowsEdge(k, q)) return false;
            for (int k = 0; k < normals.Length; k++)
                if (normals[k].Dot(mesh.Faces[k].Normal(q)) <= 0) return false;
            for (int k = 0; k < Angles.Length; k++)
                if (!AllowsHinge(k, q)) return false;
            return true;
        }
    }
}
