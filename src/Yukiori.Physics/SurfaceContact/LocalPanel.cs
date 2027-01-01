// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;

namespace Yukiori.Physics.SurfaceContact;

internal sealed record LocalSurface(Side Side, Face[] Support, int[] AllowedFaces, int[] Targets);
internal sealed record LocalStep(int[] Witnesses, double Scale, bool Releasing, bool Skipped = false);

/// <summary>One side of an upright, already skinned sheet. All inputs use original indices
/// except AllowedFaces, which indexes the sheet. History belongs to one fixed-step stream.</summary>
internal sealed class LocalPanel
{
    private readonly Panel mesh;
    private readonly int[] vertices;
    private readonly double[] limits;
    private readonly double reach;
    private readonly LocalSurface[] surfaces;
    private double[]? previous;

    public LocalPanel(Face[] faces, IReadOnlyList<int> transition, double limit, LocalSurface[] sources)
    {
        var ids = faces.SelectMany(f => f.Ids).Distinct().Order().ToList();
        var indices = ids.Select((v, i) => (v, i)).ToDictionary(pair => pair.v, pair => pair.i);
        int Index(int v)
        {
            if (indices.TryGetValue(v, out int i)) return i;
            indices.Add(v, ids.Count);
            ids.Add(v);
            return ids.Count - 1;
        }
        Face Map(Face face) => new(Index(face.A), Index(face.B), Index(face.C));
        mesh = new(Array.ConvertAll(faces, Map));
        var half = transition.ToHashSet();
        reach = limit;
        limits = ids.Select(v => half.Contains(v) ? limit / 2 : limit).ToArray();
        surfaces = sources.Select(s => s with
        {
            Targets = Array.ConvertAll(s.Targets, v => indices[v]),
            Support = Array.ConvertAll(s.Support, Map)
        }).ToArray();
        vertices = ids.ToArray();
    }

    public void Reset() => previous = null;

    public LocalStep Step(ReadOnlySpan<Vector3> pose, Point3 center, Point3 outward, Segment inside,
        Dictionary<int, Vector3> updates)
    {
        try
        {
            return Correct(pose, center, outward, inside, updates);
        }
        catch (InvalidDataException)
        {
            // A valid bind mesh can collapse under skinning. Nothing has been
            // published for this sheet yet. Do not replay stale offsets on recovery.
            Reset();
            return new(new int[surfaces.Length], 0, false, Skipped: true);
        }
    }

    private LocalStep Correct(ReadOnlySpan<Vector3> pose, Point3 center, Point3 outward, Segment inside,
        Dictionary<int, Vector3> updates)
    {
        var tangent = new Point3(outward.Z, 0, -outward.X);
        Point3 Project(Point3 p) => new(tangent.Dot(p - center), p.Y, outward.Dot(p - center));
        var points = new Point3[mesh.Count];
        var projected = new Point3[vertices.Length];
        for (int i = 0; i < vertices.Length; i++)
        {
            var v = pose[vertices[i]];
            var p = new Point3(v.X, v.Y, v.Z);
            if (!p.IsFinite) throw new InvalidDataException("Nonfinite local pose.");
            if (i < mesh.Count) points[i] = p;
            projected[i] = Project(p);
        }

        var axis = new Segment(Project(inside.Start), Project(inside.End));
        var counts = new int[surfaces.Length];
        List<Hit> hits = [], clearances = [];
        HashSet<int>? common = null;
        for (int i = 0; i < surfaces.Length; i++)
        {
            var source = surfaces[i];
            var surface = new Surface(source.Side, source.Support, source.Side == Side.Inside ? axis : null);
            var local = ProjectedContacts.CollectLocal(mesh, projected, source.AllowedFaces, surface, reach, out bool crossing);
            if (!crossing)
            {
                clearances.AddRange(local);
                continue;
            }
            counts[i] = local.Count(h => h.Depth > ProjectedContacts.DepthTolerance);
            hits.AddRange(local);
            if (counts[i] == 0) continue;
            // Spread and fold preservation must never borrow a neighboring limb's permission.
            if (common == null) common = source.Targets.ToHashSet();
            else common.IntersectWith(source.Targets);
        }

        if (common == null && previous == null) return new(counts, 1, false);
        var caps = new double[mesh.Count];
        for (int i = 0; i < caps.Length; i++)
            if (common?.Contains(i) ?? (previous![i] != 0)) caps[i] = limits[i];
            else if (previous != null) previous[i] = 0;

        var result = PanelCorrection.Solve(mesh, points, outward, hits, caps, previous, rebound: true,
            writeback: new(mesh, caps, clearances));
        previous = result.Offsets.Any(x => x != 0) ? result.Offsets : null;
        for (int i = 0; i < mesh.Count; i++)
        {
            var p = result.Positions[i];
            var value = new Vector3((float)p.X, (float)p.Y, (float)p.Z);
            if (value != pose[vertices[i]]) updates.Add(vertices[i], value);
        }
        return new(counts, result.Scale, common == null && previous != null);
    }
}
