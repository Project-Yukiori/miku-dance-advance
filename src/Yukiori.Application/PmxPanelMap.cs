// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Yukiori.Formats;
using Yukiori.Physics.SurfaceContact;

namespace Yukiori.Application;

/// <summary>Opt-in mapping for a single panel in source index space. This does not
/// grant contact permission. Supply only the movable front vertices for this solve.</summary>
public static class PmxPanelMap
{
    private const double SeamDistance = 1e-4;
    private const double BackWeightTolerance = 1e-5;

    /// <summary>Only enable seam discovery for a confirmed continuous sheet. Mark slit banks
    /// in openVertices even when both banks have identical UVs and normals. Attribute splits
    /// are neither required nor sufficient. backFaces maps confirmed front triangles to their reversed copies.
    /// Require a unique reciprocal edge. Prefer exact matches, then gaps smaller than
    /// half the minimum altitude of both triangles. Ties within a class stay separate.
    /// If all three corner pairs are close, only an exact shared edge with distinct
    /// opposite corners qualifies. A junction exceeding the seam distance is pinned
    /// without welding its copies.
    /// The transition width is measured in bind-pose model units from shared attachments.</summary>
    public static PanelMap Bind(PmxModel model, ContactPanel panel, bool continuous = false,
        IReadOnlyCollection<int>? openVertices = null, IReadOnlyDictionary<int, int>? backFaces = null,
        double transitionWidth = 1)
    {
        var (topology, fixedSoft, compatible) = Prepare(model, panel, continuous, openVertices);
        if (backFaces != null) topology.AttachBack(backFaces, (i, j) => compatible(i, j, true));
        return topology.Build(panel.ActiveVertices, fixedSoft, transitionWidth);
    }

    /// <summary>Opt in only for two confirmed sides of one garment. Supply corresponding
    /// face IDs in matching list order, and independently authorized movable vertices on
    /// each side. Mark openings on the outer panel. Stature is in bind-pose model units.
    /// Returns null for uncertain correspondence. Never infer ownership from proximity,
    /// material names or shared bones. Use Bind separately for independent layers.</summary>
    public static LinedPanel? BindLining(PmxModel model, ContactPanel panel, ContactPanel confirmedLining,
        double stature, bool continuous = false, IReadOnlyCollection<int>? openVertices = null,
        double transitionWidth = 1)
    {
        ArgumentNullException.ThrowIfNull(confirmedLining);
        if (!double.IsFinite(stature) || stature <= 0) throw new ArgumentOutOfRangeException(nameof(stature));
        const double maxGapFraction = .015;
        var (topology, fixedSoft, compatible) = Prepare(model, panel, continuous, openVertices);
        return topology.BindLining(panel.Faces, panel.ActiveVertices, confirmedLining.Faces,
            confirmedLining.ActiveVertices, fixedSoft, transitionWidth, SeamDistance,
            maxGapFraction * stature, (i, j) => compatible(i, j, false));
    }

    private static (PanelTopology Topology, HashSet<int> FixedSoft, Func<int, int, bool, bool> Compatible)
        Prepare(PmxModel model, ContactPanel panel, bool continuous, IReadOnlyCollection<int>? openVertices)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(panel);
        var points = model.Vertices.Select(v => PmxLimbSkeleton.Point(v.Position)).ToArray();
        var faces = model.Faces.Select(f => new Face(f.A, f.B, f.C)).ToArray();
        var morphs = model.Morphs.SelectMany((m, channel) => m.PositionOffsets
            .Where(o => o.Position != default).Select(o => (o.VertexIndex, channel, o.Position)))
            .ToLookup(o => o.VertexIndex, o => (o.channel, o.Position));

        bool Compatible(int i, int j, bool back)
        {
            var a = model.Vertices[i];
            var b = model.Vertices[j];
            if (a.WeightType != b.WeightType || !Enum.IsDefined(a.WeightType) ||
                a.SdefC != b.SdefC || a.SdefR0 != b.SdefR0 || a.SdefR1 != b.SdefR1 ||
                !morphs[i].SequenceEqual(morphs[j])) return false;
            // A confirmed reverse copy may differ by PMX weight rounding. A seam candidate may not.
            var x = PmxCharacterRigAdapter.CreateBinding(a, model.Bones.Count, allowFallback: false);
            var y = PmxCharacterRigAdapter.CreateBinding(b, model.Bones.Count, allowFallback: false);
            bool weighted = false;
            for (int k = 0; k < 4; ++k)
            {
                float u = x.Weight(k), v = y.Weight(k);
                if (x.Bone(k) != y.Bone(k) || !float.IsFinite(u) || !float.IsFinite(v) || u < 0 || v < 0 ||
                    Math.Abs(u - v) > (back ? BackWeightTolerance : 0)) return false;
                if (u > 0 || v > 0)
                {
                    if ((uint)x.Bone(k) >= model.Bones.Count) return false;
                    weighted = true;
                }
            }
            return weighted;
        }

        var fixedSoft = model.SoftBodies.Count == 0 ? [] : PmxSoftBodyAdapter.Topology(model)
            .SelectMany(surface => surface.Vertices).ToHashSet();
        var topology = new PanelTopology(points, faces, panel.Faces, openVertices ?? []);
        if (continuous) topology.Stitch(SeamDistance, (i, j) => Compatible(i, j, back: false));
        return (topology, fixedSoft, Compatible);
    }
}
