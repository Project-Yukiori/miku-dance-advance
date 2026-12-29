// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Yukiori.Rendering.D3D12;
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
    [InlineData(0, 898779, 786432)]
    [InlineData(293, 898560, 786651)]
    public void FullViewportRunsKeepTheFirstOverBudgetVisitAndChildIntersections(int x, int left, int right)
    {
        ModernV2TransparencyPlan.PrimitiveCoverage full = new(new(0, 0, 512, 512), 1);
        var recording = D3D12RecordingDiagnostics.Create(true)!;
        // Item six exactly fills the root (1,160,923 fragments). Item seven splits it.
        var plan = ModernV2TransparencyPlan.Create(512, 512, 1,
            [full, full, new(new(0, 0, 219, 512), 1), new(new(x, 0, x + 219, 1), 1),
             full, full, full, full], [], recording);

        Assert.Equal(3, recording.TileVisits);
        Assert.Equal(7 + 2 * 8, recording.CoverageTests);
        Assert.Collection(plan.Tiles,
            tile => Assert.Equal(new ModernV2TransparencyPlan.Tile(new(0, 0, 256, 512), left), tile),
            tile => Assert.Equal(new ModernV2TransparencyPlan.Tile(new(256, 0, 512, 512), right), tile));
    }

    [Fact]
    public void EqualAreaOutsideTheViewportDoesNotCountAsFullCoverage()
    {
        var plan = ModernV2TransparencyPlan.Create(8, 4, 4,
            [new(new(0, 0, 8, 4), 2), new(new(4, 0, 12, 4), 3), new(new(8, 0, 16, 4), 1)], []);
        Assert.Equal((32 * 2 + 16 * 3) * 4, Assert.Single(plan.Tiles).MaxFragments);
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
