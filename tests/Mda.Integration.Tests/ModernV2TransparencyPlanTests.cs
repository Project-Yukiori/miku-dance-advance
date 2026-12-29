// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Yukiori.Core;
using Yukiori.Rendering.D3D12.ModernV2;
using Xunit;

namespace Mda.Integration.Tests;

public sealed class ModernV2TransparencyPlanTests
{
    [Fact]
    public void EditorDepthKeepsFirstMaterialOrderWithoutReplacingColorBuffers()
    {
        var analyzer = new ModernV2SceneAnalyzer(null!, null!);
        var camera = new SceneCamera(Vector3.Zero, Vector3.UnitZ, Vector3.UnitY, 4, .1f, 50);
        var scene = new SceneSnapshot(
            new float[] { 1, 10, 8, 7, 10, 6, -2, -7 }
                .SelectMany(z => new[] { new Vector3(-1, -1, z), new Vector3(0, 1, z), new Vector3(1, -1, z) })
                .Select(p => new SceneVertex(p, Vector3.UnitZ, Vector2.Zero)).ToArray(),
            Enumerable.Range(0, 24).Select(i => (uint)i).ToArray(),
            Enumerable.Range(0, 4).Select(i => new SceneMaterial($"m{i}", i * 6, 6,
                new(1, 1, 1, .5f), Vector3.Zero, Vector3.Zero, 8f)).ToArray(), camera: camera);
        List<int> color = [0, 1];
        Assert.Equal(4, analyzer.BuildSortedTranslucentDraws(scene, camera, color,
            out var runs, out var indices, out var ids, out var custom, editorDepth: false));
        Assert.True(custom);
        Assert.Equal(new[] { 0, 1, 0 }, runs.Select(r => r.MaterialIndex));
        Assert.Equal(new uint[] { 1, 0, 1, 0 }, ids);

        List<int> depth = [3, 1, 2, 0];
        Assert.Equal(8, analyzer.BuildSortedTranslucentDraws(scene, camera, depth,
            out var depthRuns, out var depthIndices, out var depthIds, out custom, editorDepth: true));
        Assert.Equal(new[] { 2, 0, 1, 3 }, depth);
        Assert.Empty(depthRuns);
        Assert.Null(depthIndices);
        Assert.Null(depthIds);
        Assert.False(custom);

        analyzer.BuildSortedTranslucentDraws(scene, camera, color,
            out var again, out var againIndices, out var againIds, out custom, editorDepth: false);
        Assert.True(custom);
        Assert.Same(runs, again);
        Assert.Same(indices, againIndices);
        Assert.Same(ids, againIds);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void CrossingCoveragePartitionsIntoDisjointTilesWithoutDroppingFragments(int samples)
    {
        var viewport = new ModernV2TransparencyPlan.Rect(0, 0, 256, 128);
        const int overlappingTriangles = 64;
        var plan = ModernV2TransparencyPlan.Create(viewport.Width, viewport.Height, samples,
            [new(viewport, overlappingTriangles)], []);
        Assert.True(plan.Tiles.Length > 1);
        Assert.Equal(viewport.Area, plan.Tiles.Sum(tile => tile.Rect.Area));
        for (int i = 0; i < plan.Tiles.Length; i++)
        {
            var tile = plan.Tiles[i];
            Assert.Equal(tile.Rect, viewport.Intersect(tile.Rect));
            Assert.Equal(tile.Rect.Area * overlappingTriangles * samples, tile.MaxFragments);
            Assert.InRange(tile.Bytes(samples), 1, ModernV2TransparencyPlan.MaximumBufferBytes);
            for (int j = 0; j < i; j++)
                Assert.True(plan.Tiles[j].Rect.Intersect(tile.Rect).IsEmpty);
        }
    }
}
