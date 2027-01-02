// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;

namespace Yukiori.Physics.SurfaceContact;

internal readonly record struct HipFrame(Point3 Center, Point3 Outward)
{
    public Point3 Project(Point3 p)
    {
        var relative = p - Center;
        return new(Outward.Z * relative.X - Outward.X * relative.Z, p.Y, Outward.Dot(relative));
    }
}

internal sealed record LocalSurface(Side Side, Face[] Support, int[] AllowedFaces, int[] Targets,
    SweepBinding? Sweep = null);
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
    private double[]? previous, previousDemand;
    private PanelPose? previousSheet;
    private double[]? heldRelease;
    private readonly Segment?[] previousAxes;
    private readonly HashSet<Wall>[] walls;
    private readonly PanelContactIndex contactIndex;

    public LocalPanel(Face[] faces, IReadOnlyList<int> transition, double limit, LocalSurface[] sources,
        Func<int, Point3>? bindProjection = null)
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
        contactIndex = new(mesh.Faces, surfaces,
            bindProjection == null ? null : Array.ConvertAll(vertices, i => bindProjection(i)));
        previousAxes = new Segment?[surfaces.Length];
        walls = Array.ConvertAll(surfaces, _ => new HashSet<Wall>());
    }

    public IEnumerable<(int Source, int Support, int Sheet)> Candidates(bool current) =>
        contactIndex.Candidates(current);

    // Only an already releasing sheet can lend its age to a display sample.
    // No sweep endpoints, contacts or mutable history are shared with the display.
    internal void HoldReleaseFrom(LocalPanel live)
        => heldRelease = live.previousDemand == null ? live.previous?.ToArray() : null;

    public void Reset()
    {
        contactIndex.Reset();
        previous = previousDemand = heldRelease = null;
        previousSheet = null;
        Array.Clear(previousAxes);
        foreach (var set in walls) set.Clear();
    }

    public LocalStep Step(ReadOnlySpan<Vector3> pose, Point3 center, Point3 outward, Segment inside,
        Dictionary<int, Vector3> updates, ReadOnlySpan<Vector3> bones = default, IPanelSkin? skin = null)
    {
        try
        {
            return Correct(pose, center, outward, inside, updates, bones, skin);
        }
        catch (InvalidDataException)
        {
            // A valid bind mesh can collapse under skinning. Nothing has been
            // published for this sheet yet. Do not replay stale offsets on recovery.
            Reset();
            return new(new int[surfaces.Length], 0, false, Skipped: true);
        }
    }

    private int AdvanceSweep(int i, HipFrame frame, ReadOnlySpan<Vector3> bones, PanelPose pose, List<Hit> hits)
    {
        var source = surfaces[i];
        if (source.Sweep is not { } sweep) return 0;
        Point3 Joint(Vector3 v) => frame.Project(new(v.X, v.Y, v.Z));
        var current = new Segment(Joint(bones[sweep.Start]), Joint(bones[sweep.End]));
        if (!current.Start.IsFinite || !current.End.IsFinite ||
            (current.End - current.Start).Length() <= ProjectedContacts.DepthTolerance)
        {
            previousAxes[i] = null;
            return 0;
        }

        int offset = hits.Count;
        if (previousSheet != null && previousAxes[i] is { } old)
        {
            CapsuleSweep.Collect(mesh, source, i, previousSheet, pose, old, current, hits);
            if (hits.Count != offset)
            {
                // The old sheet may have been entirely outside the last broad phase.
                // A collapsed endpoint cannot seed a sweep, but the new pose is valid.
                try { previousSheet.ValidateSheet(); }
                catch (InvalidDataException)
                {
                    hits.RemoveRange(offset, hits.Count - offset);
                    previousSheet = null;
                }
            }
        }
        previousAxes[i] = current;
        return hits.Count - offset;
    }

    private LocalStep Correct(ReadOnlySpan<Vector3> pose, Point3 center, Point3 outward, Segment inside,
        Dictionary<int, Vector3> updates, ReadOnlySpan<Vector3> bones, IPanelSkin? skin)
    {
        var frame = new HipFrame(center, outward);
        var current = new PanelPose(mesh, vertices, frame, pose, skin);
        var projected = current.Projected;
        if (skin == null) contactIndex.Update(projected);
        else contactIndex.Update(current);
        var axis = new Segment(frame.Project(inside.Start), frame.Project(inside.End));
        var counts = new int[surfaces.Length];
        List<Hit> hits = [], clearances = [];
        HashSet<int>? common = null;
        for (int i = 0; i < surfaces.Length; i++)
        {
            var source = surfaces[i];
            var surface = new Surface(source.Side, source.Support, source.Side == Side.Inside ? axis : null);
            var pairs = contactIndex.Pairs(i, current: true);
            var local = ProjectedContacts.CollectLocal(mesh, projected, pairs, surface, reach, clearances, walls[i]);
            counts[i] = local.Count(h => h.Depth > ProjectedContacts.DepthTolerance);
            hits.AddRange(local);

            // An empty endpoint projection cannot rule out a swing between steps.
            counts[i] += AdvanceSweep(i, frame, bones, current, hits);
            if (counts[i] == 0) continue;
            // Spread and fold preservation must never borrow a neighboring limb's permission.
            if (common == null) common = source.Targets.ToHashSet();
            else common.IntersectWith(source.Targets);
        }

        previousSheet = current;
        bool hold = common == null && heldRelease != null;
        if (hold) previous = heldRelease;
        heldRelease = null;
        if (common == null) previousDemand = null;
        else previousDemand ??= new double[mesh.Count];
        // Keep the entire constrained panel for spread, fold limits and release.
        if (common == null && previous == null)
        {
            if (walls.Any(set => set.Count != 0)) current.ValidateSheet();
            return new(counts, 1, false);
        }
        current.ValidateSheet();
        var points = current.Points;
        bool hasFarSide = false;
        var caps = new double[mesh.Count];
        // Both hip passes use the same original pose. Keep the center
        // seam fixed even during spread and release of previous offsets.
        for (int i = 0; i < caps.Length; i++)
        {
            hasFarSide |= projected[i].Z < 0;
            if (projected[i].Z > 0 && (common?.Contains(i) ?? (previous![i] != 0))) caps[i] = limits[i];
        }
        if (hasFarSide)
            mesh.LimitSeamTravel(points, projected, caps);
        if (previous != null)
            for (int i = 0; i < caps.Length; i++)
                previous[i] = Math.Clamp(previous[i], -caps[i], caps[i]);

        var writeback = new LocalWriteback(mesh, caps, clearances, previousDemand);
        var result = PanelCorrection.Solve(mesh, points, outward, hits, caps, previous, rebound: true, writeback, holdRelease: hold);
        previous = result.Offsets.Any(x => x != 0) ? result.Offsets : null;
        for (int i = 0; i < mesh.Count; i++)
        {
            var p = result.Positions[i];
            var value = new Vector3((float)p.X, (float)p.Y, (float)p.Z);
            var original = points[i];
            if (value != new Vector3((float)original.X, (float)original.Y, (float)original.Z))
                updates.Add(vertices[i], value);
        }
        return new(counts, result.Scale, common == null && previous != null);
    }
}
