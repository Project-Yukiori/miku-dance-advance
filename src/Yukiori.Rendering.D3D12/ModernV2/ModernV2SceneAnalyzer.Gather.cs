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

        // Do not scan coverage and replay geometry to save less than one
        // projection block of candidate commands. Certified bounds need no replay.
        long candidates = (long)draws.Count * plan.Tiles.Length;
        if (!provenBounds && candidates < ProjectionBlockSize) return plan;
        plan.WithDrawCoverage(draws, coverage, ends);
        if (!provenBounds)
            VerifyGatherBounds(plan, draws, scene, viewProjection, localBounds, candidates);
        return plan;
    }

    private void VerifyGatherBounds(Plan plan, List<int> draws, SceneSnapshot scene,
        Matrix4x4 viewProjection, OriginalVisibilityBounds[] localBounds, long candidates)
    {
        // A projected rectangle alone cannot exclude GPU fragments under cancellation.
        // Check even triangles omitted from the final list. Uncertain draws stay on every tile.
        double projectionNorm = Plan.Norm(viewProjection);
        var staticView = scene.StaticVertexView;
        long triangles = 0;
        foreach (int index in draws) triangles += scene.Materials[index].IndexCount / 3;
        // Independent proof reads only the completed pose cache. Recording stays serial.
        int workers = ProjectionWorkers(Math.Min(triangles, candidates), Environment.ProcessorCount);
        plan.RequireGatherProof(ProvesBounds, Math.Min(draws.Count, workers));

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
                double error = Plan.ClipErrorFromScale(scale * projectionNorm);
                if (!double.IsFinite(error)) return false;
                var conservative = Plan.BoundTriangle(corners, viewProjection, plan.Width, plan.Height, error);
                if (!conservative.IsEmpty && conservative.Intersect(bounds) != conservative) return false;
            }
            return true;
        }
    }
}
