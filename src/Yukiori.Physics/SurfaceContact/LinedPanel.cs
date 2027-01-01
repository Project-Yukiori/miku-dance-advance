// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using static Yukiori.Physics.SurfaceContact.PanelMap;

namespace Yukiori.Physics.SurfaceContact;

/// <summary>One explicitly paired sheet. Share displacements, never positions or authored normals.
/// Both operations consume the current uncorrected skinned streams, once per output frame.</summary>
public sealed class LinedPanel
{
    private readonly PanelMap map;
    private readonly Panel mesh;
    private readonly LiningPair[] pairs, staged;
    private readonly int[] inside;
    private readonly Link[] links;

    private readonly record struct Link(int Outer, int Inner, int OuterSlot, int InnerSlot, double Gap)
    {
        public Point3 Current(ReadOnlySpan<Vector3> p) => Point(p[Outer]) - Point(p[Inner]);
        public Point3 Staged(ReadOnlySpan<Vector3> p) => Point(p[OuterSlot]) - Point(p[InnerSlot]);
    }

    public IReadOnlyList<int> SourceToNode => map.SourceToNode;
    public IReadOnlyList<IReadOnlyList<int>> NodeToSource => map.NodeToSource;
    public IReadOnlyList<double> Weights => map.Weights;

    internal static LinedPanel? Create(PanelMap map, LiningPair[] pairs, Point3[] rest)
    {
        var nodes = map.SourceToNode;
        var faces = pairs.Select(p => new Face(nodes[p.Outer.A], nodes[p.Outer.B], nodes[p.Outer.C])).ToArray();
        Panel mesh;
        try { mesh = new(faces); }
        catch (InvalidDataException) { return null; }
        return new(map, mesh, pairs, rest);
    }

    private LinedPanel(PanelMap map, Panel mesh, LiningPair[] pairs, Point3[] rest)
    {
        this.map = map;
        this.mesh = mesh;
        this.pairs = pairs;
        var slots = map.StagedSlots();
        staged = pairs.Select(p => p.Remap(slots)).ToArray();
        links = pairs.SelectMany(p => p.Outer.Ids.Zip(p.Inner.Ids)).Distinct()
            .Select(t => new Link(t.First, t.Second, slots[t.First], slots[t.Second],
                (rest[t.First] - rest[t.Second]).Length())).ToArray();
        inside = new int[mesh.Count];
        foreach (var link in links) inside[SourceToNode[link.Outer]] = link.Inner;
    }

    private bool ValidPose(ReadOnlySpan<Vector3> p)
    {
        if (p.Length != SourceToNode.Count) return false;
        foreach (var pair in pairs)
            if (!pair.Separated(p)) return false;
        foreach (var link in links)
            if (!Panel.AllowsLength(link.Current(p).Length() / link.Gap)) return false;
        return true;
    }

    private bool PreservesGap(ReadOnlySpan<Vector3> before, ReadOnlySpan<Vector3> after)
    {
        foreach (var pair in staged)
            if (!pair.Separated(after)) return false;
        // A large common translation can lose the entire gap in float writeback.
        const double relativeRoundingLimit = .001;
        foreach (var link in links)
        {
            var gap = link.Current(before);
            if ((gap - link.Staged(after)).Length() > relativeRoundingLimit * gap.Length()) return false;
        }
        return true;
    }

    /// <summary>Apply unweighted outer node offsets. Reject both streams together if the
    /// posed correspondence is lost or rounding changes a gap vector by more than 0.1%.</summary>
    public bool TryApply(Span<Vector3> positions, Span<Vector3> normals, ReadOnlySpan<Vector3> offsets) =>
        ValidPose(positions) && map.TryApply(positions, normals, offsets, PreservesGap);

    /// <summary>Resolve one authorized inside surface against the actual posed lining.
    /// Tangent cross up points outward. Supply outward-wound body triangles in the same
    /// frame and one displacement cap per node. The local patch must face outward.
    /// Split copies must coincide on each side to represent one position per node.
    /// A successful bounded correction may leave residual penetration at pinned nodes.</summary>
    public bool TryPushFromInside(Span<Vector3> positions, Span<Vector3> normals,
        ReadOnlySpan<(Vector3 A, Vector3 B, Vector3 C)> surface, Vector3 tangent, Vector3 up,
        ReadOnlySpan<double> limits)
    {
        if (limits.Length != mesh.Count) throw new ArgumentException("Expected one limit per node.", nameof(limits));
        if (!ValidPose(positions)) return false;
        // The solver and both shape checks need one unambiguous position per side.
        foreach (var link in links)
        {
            int node = SourceToNode[link.Outer];
            if (positions[link.Inner] != positions[inside[node]] ||
                positions[link.Outer] != positions[NodeToSource[node][0]]) return false;
        }
        var caps = new double[mesh.Count];
        var pose = new Point3[checked(mesh.Count + 3 * surface.Length)];
        for (int i = 0; i < mesh.Count; i++)
        {
            if (!double.IsFinite(limits[i]) || limits[i] < 0) throw new ArgumentOutOfRangeException(nameof(limits));
            caps[i] = limits[i] * Weights[i];
            pose[i] = Point(positions[inside[i]]);
        }
        var body = new Face[surface.Length];
        for (int i = 0; i < surface.Length; i++)
        {
            int j = mesh.Count + 3 * i;
            var (a, b, c) = surface[i];
            pose[j] = Point(a);
            pose[j + 1] = Point(b);
            pose[j + 2] = Point(c);
            body[i] = new(j, j + 1, j + 2);
        }
        var offsets = new Vector3[mesh.Count];
        try
        {
            var solver = new SurfaceContactSolver(mesh, caps);
            var correction = solver.Solve(pose, Point(tangent), Point(up), [new(Side.Inside, body)]);
            for (int i = 0; i < mesh.Count; i++)
            {
                if (Weights[i] == 0) continue;
                var d = (1 / Weights[i]) * (correction.Positions[i] - pose[i]);
                offsets[i] = new((float)d.X, (float)d.Y, (float)d.Z);
            }
        }
        catch (InvalidDataException) { return false; }
        return map.TryApply(positions, normals, offsets, AllowsContact);
    }

    // The solver limits deformation on the lining. Recheck both sides after rounding:
    // a tapered garment can have shorter edges or a sharper fold on the outside.
    private bool AllowsContact(ReadOnlySpan<Vector3> before, ReadOnlySpan<Vector3> after)
    {
        if (!PreservesGap(before, after)) return false;
        var p = new Point3[mesh.Count];
        var q = new Point3[mesh.Count];
        foreach (var link in links)
        {
            int node = SourceToNode[link.Outer];
            p[node] = Point(before[link.Outer]);
            q[node] = Point(after[link.OuterSlot]);
        }
        try
        {
            if (!new Panel.Snapshot(mesh, p).Allows(q)) return false;
            foreach (var link in links)
            {
                int node = SourceToNode[link.Outer];
                p[node] = Point(before[link.Inner]);
                q[node] = Point(after[link.InnerSlot]);
            }
            return new Panel.Snapshot(mesh, p).Allows(q);
        }
        catch (InvalidDataException) { return false; }
    }
}
