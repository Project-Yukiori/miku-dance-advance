// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Yukiori.Core;
using Plan = Yukiori.Rendering.D3D12.ModernV2.ModernV2TransparencyPlan;

namespace Yukiori.Rendering.D3D12.ModernV2;

internal sealed partial class ModernV2SceneAnalyzer
{
    private Plan AttachGatherCoverage(Plan plan, List<int> draws, List<Plan.PrimitiveCoverage> coverage,
        int[]? ends, SceneSnapshot scene, Matrix4x4 viewProjection, OriginalVisibilityBounds[] localBounds,
        bool provenBounds)
    {
        if (plan.Tiles.Length < 2 || ends is null || scene.World != Matrix4x4.Identity) return plan;

        plan.WithDrawCoverage(draws, coverage, ends);
        if (provenBounds) return plan;

        // A projected rectangle alone cannot exclude GPU fragments under cancellation.
        // Check even triangles omitted from the final list. Uncertain draws stay on every tile.
        double projectionNorm = Plan.Norm(viewProjection);
        var staticView = scene.StaticVertexView;
        plan.RequireGatherProof(ProvesBounds);
        return plan;

        bool ProvesBounds(int materialIndex, Plan.Rect bounds)
        {
            var material = scene.Materials[materialIndex];
            bool posed = scene.HasDeferredDeformation && !PerCharacterShadowProjection.Finite(localBounds[materialIndex].Minimum);
            if (scene.HasDeferredDeformation && !posed) return false;
            Span<Vector3> corners = stackalloc Vector3[3];
            int end = material.StartIndex + material.IndexCount - 2;
            for (int j = material.StartIndex; j < end; j += 3)
            {
                double scale = 1;
                bool multi = false;
                for (int k = 0; k < corners.Length; k++)
                {
                    int vertex = (int)scene.Indices[j + k];
                    if (posed)
                    {
                        if (!translucentPosedScratch.TryGetValue(vertex, out corners[k])) return false;
                        scale = Math.Max(scale, VertexScale(vertex, scene.DeformationRanges, ref multi));
                    }
                    else
                    {
                        corners[k] = staticView.GetVertex(vertex).Position;
                        var p = Vector3.Abs(corners[k]);
                        scale = Math.Max(scale, Math.Max(p.X, Math.Max(p.Y, p.Z)));
                    }
                    if (!double.IsFinite(scale)) return false;
                }
                scale *= projectionNorm;
                if (!(scale <= 4294967296d)) return false;
                var conservative = Plan.BoundTriangle(corners, viewProjection, plan.Width, plan.Height, scale / 65536d);
                if (!conservative.IsEmpty && conservative.Intersect(bounds) != conservative) return false;
            }
            return true;
        }
    }
}
