// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Yukiori.Core;
using Yukiori.Rendering.D3D12.ModernV2;
using Plan = Yukiori.Rendering.D3D12.ModernV2.ModernV2TransparencyPlan;
using Xunit;

namespace Mda.Integration.Tests;

public sealed class ModernV2GatherTests
{
    private static readonly Plan.Rect Left = new(0, 0, 4, 5);
    private static readonly Plan.Rect Right = new(4, 0, 9, 5);

    private static Plan Split() => new(9, 5, 1, [new(Left, 80), new(Right, 100)]);

    [Fact]
    public void UsesOriginalOrdinalsIncludingEmptyDrawsAndSnapshotsScratch()
    {
        List<int> materials = [8, 1, 7, 8, 5, 3];
        List<Plan.PrimitiveCoverage> coverage =
            [new(Right, 1), new(Left, 1), new(Right, 1), new(Left, 1), new(Right, 1)];
        int[] ends = [1, 1, 3, 4, 4, 5, 29];
        var plan = Split().WithDrawCoverage(materials, coverage, ends);
        plan.RequireGatherProof((material, _) => material != 5);
        var original = materials.ToArray();
        materials.Reverse();
        coverage.Clear();
        Array.Clear(ends);
        int[] Gather(Plan.Rect tile) => Enumerable.Range(0, original.Length)
            .Where(i => plan.NeedsGather(i, original[i], tile)).ToArray();

        Assert.Equal(new[] { 2, 3, 4 }, Gather(Left));
        Assert.Equal(new[] { 0, 2, 4, 5 }, Gather(Right));
        Assert.True(plan.NeedsGather(0, 3, Left));
        Assert.True(plan.NeedsGather(6, 8, Left));
    }

    [Fact]
    public void MissingOrInconsistentOwnershipRetainsEveryDraw()
    {
        int[]?[] cases = [null, [], [1], [1, 1], [3, 2], [-1, 2]];
        foreach (var ends in cases)
        {
            var plan = Split().WithDrawCoverage([4, 6], [new(Right, 1), new(Left, 1)], ends);
            Assert.True(plan.NeedsGather(0, 4, Left));
            Assert.True(plan.NeedsGather(1, 6, Right));
        }
    }

    [Fact]
    public void UnboundedCancellationKeepsApparentlyEmptyDraw()
    {
        const float shift = 8_388_608;
        Vector3[] points = [new(shift - 1, -1, .5f), new(shift + 1, -1, .5f), new(shift, 1, .5f),
            new(shift + 2, 0, .5f), new(shift + 3, 0, .5f), new(shift + 2, 1, .5f)];
        var vertices = points.Select(p => new SceneVertex(p, Vector3.UnitZ, Vector2.Zero)).ToArray();
        var scene = new SceneSnapshot(vertices, [0, 1, 2, 0, 1, 2, 3, 4, 5],
            [new SceneMaterial("full", 0, 6, new(1, 1, 1, .5f), Vector3.Zero, Vector3.Zero, 8f),
             new SceneMaterial("uncertain", 6, 3, new(1, 1, 1, .5f), Vector3.Zero, Vector3.Zero, 8f)]);
        var view = Matrix4x4.CreateTranslation(-shift, 0, 0);
        Assert.True(Plan.Project(points.AsSpan(3), view, 1280, 720).Rect.IsEmpty);
        var analyzer = new ModernV2SceneAnalyzer(null!, null!);
        // Keep the uncertain draw at ordinal two and force enough overlapping
        // submissions to exercise the proof instead of the small-work fallback.
        List<int> draws = [0, 0, 1, .. Enumerable.Repeat(0, 64)];
        var plan = analyzer.PlanTransparency(scene, draws, view, 1280, 720, 1, null);
        Assert.NotNull(plan);
        Assert.True(plan.Tiles.Length > 1);
        // Under an equivalent well-conditioned transform the same workload
        // must actually cull the last material.
        var centered = new SceneSnapshot(points.Select(p => new SceneVertex(
            p - new Vector3(shift, 0, 0), Vector3.UnitZ, Vector2.Zero)).ToArray(),
            [0, 1, 2, 0, 1, 2, 3, 4, 5], scene.Materials.ToArray());
        var control = analyzer.PlanTransparency(centered, draws, Matrix4x4.Identity, 1280, 720, 1, null)!;
        Assert.Equal(plan.Tiles, control.Tiles);
        Assert.All(control.Tiles, tile => Assert.False(control.NeedsGather(2, 1, tile.Rect)));
        Assert.All(plan.Tiles, tile => Assert.True(plan.NeedsGather(2, 1, tile.Rect)));
    }

    [Fact]
    public void CertifiedBoundsStillCullSmallWorkWithoutReplayingGeometry()
    {
        Vector3[] points = [new(-1, -1, 1), new(1, -1, 1), new(0, 1, 1),
            new(3, 0, -1), new(4, 1, 1), new(4, -1, 1)];
        var vertices = points.Select(p => new SceneVertex(p, Vector3.UnitZ, Vector2.Zero)).ToArray();
        var scene = new SceneSnapshot(vertices, [0, 1, 2, 0, 1, 2, 3, 4, 5],
            [new SceneMaterial("full", 0, 6, new(1, 1, 1, .5f), Vector3.Zero, Vector3.Zero, 8f),
             new SceneMaterial("outside", 6, 3, new(1, 1, 1, .5f), Vector3.Zero, Vector3.Zero, 8f)]);
        var bindings = Enumerable.Repeat(new SceneSkinBinding(SceneSkinKind.Bdef1, 0, -1, -1, -1, Vector4.UnitX), 6).ToArray();
        var model = new SceneSkinningModel(vertices, bindings, [], 1);
        var pose = new SceneDeformation(model, [Matrix4x4.Identity], [], [], [], null, () => throw new InvalidOperationException());
        var view = Matrix4x4.Identity;
        view.M34 = 1;
        view.M44 = 0;
        var analyzer = new ModernV2SceneAnalyzer(null!, null!);
        var plan = analyzer.PlanTransparency(scene.WithDeferredDeformation(pose), [0, 1], view, 1280, 720, 1, null)!;
        Assert.True(plan.Tiles.Length > 1);
        Assert.All(plan.Tiles, tile =>
        {
            Assert.True(plan.NeedsGather(0, 0, tile.Rect));
            Assert.False(plan.NeedsGather(1, 1, tile.Rect));
        });
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void PlanPreservesFullDrawsAndRejectsOnlyProvenDisjointTiles(int samples)
    {
        Vector3[] points = [new(-1, -1, .5f), new(1, -1, .5f), new(0, 1, .5f),
            new(.6f, -.1f, .5f), new(.8f, -.1f, .5f), new(.7f, .1f, .5f),
            new(2, 0, .5f), new(3, 0, .5f), new(2, 1, .5f)];
        var vertices = points.Select(p => new SceneVertex(p, Vector3.UnitZ, Vector2.Zero)).ToArray();
        var scene = new SceneSnapshot(vertices, [0, 1, 2, 0, 1, 2, 3, 4, 5, 6, 7, 8],
            [new SceneMaterial("full", 0, 6, new(1, 1, 1, .5f), Vector3.Zero, Vector3.Zero, 8f),
             new SceneMaterial("right", 6, 3, new(1, 1, 1, .5f), Vector3.Zero, Vector3.Zero, 8f),
             new SceneMaterial("outside", 9, 3, new(1, 1, 1, .5f), Vector3.Zero, Vector3.Zero, 8f)]);
        var analyzer = new ModernV2SceneAnalyzer(null!, null!);
        var small = analyzer.PlanTransparency(scene, [2, 1, 0], Matrix4x4.Identity, 1280, 720, samples, null)!;
        Assert.True(small.Tiles.Length > 1);
        Assert.All(small.Tiles, tile => Assert.True(small.NeedsGather(0, 2, tile.Rect)));

        // Empty submissions change only the number of candidate commands.
        // Check both sides of one 32 KiB block of four-int rectangles.
        const int block = 32 * 1024 / (4 * sizeof(int));
        Assert.Equal(0, block % small.Tiles.Length);
        List<int> draws = [2, 1, 0, .. Enumerable.Repeat(2, block / small.Tiles.Length - 4)];
        var below = analyzer.PlanTransparency(scene, draws, Matrix4x4.Identity, 1280, 720, samples, null)!;
        Assert.Equal(small.Tiles, below.Tiles);
        Assert.All(below.Tiles, tile => Assert.True(below.NeedsGather(0, 2, tile.Rect)));
        draws.Add(2);
        var plan = analyzer.PlanTransparency(scene, draws, Matrix4x4.Identity, 1280, 720, samples, null)!;
        Assert.Contains(plan.Tiles, t => t.Rect.Right <= 640);
        foreach (var tile in plan.Tiles)
        {
            Assert.False(plan.NeedsGather(0, 2, tile.Rect));
            Assert.True(plan.NeedsGather(2, 0, tile.Rect));
            if (tile.Rect.Right <= 640) Assert.False(plan.NeedsGather(1, 1, tile.Rect));
            if (tile.Rect.Intersect(new(1040, 340, 1100, 380)).Area > 0)
                Assert.True(plan.NeedsGather(1, 1, tile.Rect));
        }
    }
}
