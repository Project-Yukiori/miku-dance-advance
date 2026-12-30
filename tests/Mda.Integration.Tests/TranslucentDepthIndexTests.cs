// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Runtime.CompilerServices;
using Xunit;
using Yukiori.Core;
using Yukiori.Rendering.D3D12;
using Yukiori.Rendering.D3D12.ModernV2;

namespace Mda.Integration.Tests;

public sealed class TranslucentDepthIndexTests
{
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "generation")]
    private static extern ref uint Generation(ref TranslucentDepthIndex index);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "depthIndex")]
    private static extern ref TranslucentDepthIndex DepthIndex(ModernV2SceneAnalyzer analyzer);

    [Fact]
    public void SparseScenesBypassStorageAndGrowthIsBoundedByKnownKeys()
    {
        var index = new TranslucentDepthIndex();
        Assert.False(index.TryBegin(0, 0));
        Assert.False(index.TryBegin(int.MaxValue, 1));
        Assert.False(index.TryBegin(65, 8));
        Assert.Equal(0, index.Capacity);
        Assert.True(index.TryBegin(64, 8));
        Assert.Equal(8, index.Capacity);
        Assert.True(index.TryBegin(80, 10));
        Assert.Equal(8, index.Capacity);
        Assert.True(index.TryBegin(int.MaxValue, int.MaxValue));
        Assert.Equal(4096, index.Capacity);
        index.Store(int.MaxValue - 1, Vector3.UnitY);
        Assert.True(index.TryGetValue(int.MaxValue - 1, out var high));
        Assert.Equal(Vector3.UnitY, high);
        Assert.False(index.TryGetValue(int.MaxValue - 1 - 4096, out _));
        Assert.False(index.TryBegin(int.MaxValue, 1));
        Assert.True(index.TryBegin(8, 1));
        Assert.Equal(4096, index.Capacity);
    }

    [Fact]
    public void WrapWithNarrowMaskClearsEntriesOutsideTheActiveRange()
    {
        var index = new TranslucentDepthIndex();
        Assert.True(index.TryBegin(64, 8));
        index.Store(7, Vector3.UnitX);
        Assert.True(index.TryBegin(64, 8));
        index.Store(6, Vector3.UnitY);
        Generation(ref index) = uint.MaxValue;
        Assert.True(index.TryBegin(1, 1));
        Assert.Equal(1u, Generation(ref index));
        Assert.False(index.TryGetValue(0, out _));
        Assert.True(index.TryBegin(64, 8));
        // This entry carried generation 2 before wrap.
        Assert.False(index.TryGetValue(6, out _));
    }

    [Theory]
    [InlineData(0, 4, 0, 4, 0)]
    [InlineData(0, 0, 4, 4, 2)]
    public void CollisionRequiresFullKeyAndCancelledPassCannotLeak(int a, int b, int c, int d, int expectedHits)
    {
        var index = new TranslucentDepthIndex();
        Assert.True(index.TryBegin(5, 4));
        int hits = 0;
        foreach (int key in new[] { a, b, c, d, 1, 2 })
        {
            var expected = new Vector3(key, -key, 1);
            if (index.TryGetValue(key, out var value))
            {
                hits++;
                Assert.Equal(expected, value);
            }
            else index.Store(key, expected);
        }
        Assert.Equal(expectedHits, hits);
        // Abandon the pass without an end callback and reuse the same analyzer storage.
        Assert.True(index.TryBegin(5, 4));
        Assert.False(index.TryGetValue(2, out _));
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "PlanTransparency")]
    private static extern ModernV2TransparencyPlan? Plan(ModernV2SceneAnalyzer analyzer, SceneSnapshot scene,
        List<int> draws, Matrix4x4 projection, int width, int height, int samples, D3D12RecordingDiagnostics? diagnostics);

    [Fact]
    public void ProjectionAndDepthReuseStorageButNotPositionsFromOtherPasses()
    {
        var analyzer = new ModernV2SceneAnalyzer(null!, null!);
        var camera = new SceneCamera(Vector3.Zero, Vector3.UnitZ, Vector3.UnitY, 4, .1f, 50);
        ref var index = ref DepthIndex(analyzer);
        // Three keys activate two slots up to 24 vertices. Keys 0 and 2 collide.
        foreach (var (count, scale) in new[] { (25, 1f), (24, 1f), (24, .5f), (24, 1f), (25, .5f), (24, 1f) })
        {
            Vector3[] points = [new(-.5f, -.5f, .5f), new(.5f, -.5f, .5f), new(0, .5f, .5f)];
            var vertices = Enumerable.Range(0, count)
                .Select(i => new SceneVertex(points[i % 3], Vector3.UnitZ, Vector2.Zero)).ToArray();
            var mesh = new SceneSnapshot(vertices, [0, 1, 2, 2, 1, 0],
                [new SceneMaterial("front", 0, 3, new(1, 1, 1, .5f), Vector3.Zero, Vector3.Zero, 8f),
                 new SceneMaterial("back", 3, 3, new(1, 1, 1, .5f), Vector3.Zero, Vector3.Zero, 8f)]);
            var bindings = Enumerable.Repeat(new SceneSkinBinding(SceneSkinKind.Bdef1, 0, -1, -1, -1, Vector4.UnitX), count).ToArray();
            var model = new SceneSkinningModel(vertices, bindings, [], 1);
            var scene = mesh.WithDeferredDeformation(new SceneDeformation(model, [Matrix4x4.CreateScale(scale)],
                [], [], [], null, () => throw new InvalidOperationException()));

            uint before = Generation(ref index);
            Assert.Null(Plan(analyzer, scene, [0], Matrix4x4.Identity, 64, 64, 1, null));
            Assert.NotNull(Plan(analyzer, mesh, [0, 1], Matrix4x4.Identity, 64, 64, 1, null));
            Assert.Equal(before, Generation(ref index));

            bool wrap = count == 24 && scale == .5f;
            if (wrap) Generation(ref index) = uint.MaxValue;
            var diag = D3D12RecordingDiagnostics.Create(true)!;
            var plan = Plan(analyzer, scene, [0, 1], Matrix4x4.Identity, 64, 64, 1, diag);
            Assert.NotNull(plan);
            int side = scale == 1 ? 37 : 21;
            Assert.Equal(2 * side * side, Assert.Single(plan.Tiles).MaxFragments);
            Assert.Equal(6, diag.BoundsIndices);
            Assert.Equal(2, diag.ProjectedTriangles);
            uint step = count == 24 ? 1u : 0u;
            Assert.Equal(wrap ? 1u : before + step, Generation(ref index));
            if (step != 0)
            {
                Assert.True(index.TryGetValue(0, out var last));
                Assert.Equal(points[0] * scale, last);
                Assert.False(index.TryGetValue(2, out _));
                index.Store(1, new Vector3(100));
                // Abandon this pass after rollover. The next color projection must
                // ignore the stale position even with no intervening depth pass.
                if (wrap) continue;
            }

            List<int> order = [1, 0];
            Assert.Equal(2, analyzer.BuildSortedTranslucentDraws(scene, camera, order,
                out _, out _, out _, out _, editorDepth: true, reusePositions: true));
            Assert.Equal(before + 2 * step, Generation(ref index));
            Assert.Equal(new[] { 1, 0 }, order);
            if (step != 0)
            {
                Assert.True(index.TryGetValue(1, out var current));
                Assert.Equal(points[1] * scale, current);
            }
        }
    }

    [Fact]
    public void DepthOrderMatchesFullSortAcrossCollisionsMissingKeysAndPoseChanges()
    {
        var camera = new SceneCamera(Vector3.Zero, Vector3.UnitZ, Vector3.UnitY, 4, .1f, 50);
        var scene = new SceneSnapshot(
            new float[] { 1, 2, 3, 4, 9 }.Select((z, i) =>
                new SceneVertex(new Vector3(i, 0, z), Vector3.UnitZ, Vector2.Zero)).ToArray(),
            new uint[] { 0, 4, 0, 4, 1, 2, 4, 0, 4, 3, 1, 2, 4, 0, 4, 4, 4, 0 },
            Enumerable.Range(0, 3).Select(i => new SceneMaterial($"m{i}", i * 6, 6,
                new(1, 1, 1, .5f), Vector3.Zero, Vector3.Zero, 8f)).ToArray(), camera: camera);
        var bindings = Enumerable.Repeat(
            new SceneSkinBinding(SceneSkinKind.Bdef1, 0, -1, -1, -1, new Vector4(1, 0, 0, 0)), 5).ToArray();
        var model = new SceneSkinningModel(scene.Vertices, bindings, [], boneCount: 1);
        var analyzer = new ModernV2SceneAnalyzer(null!, null!);
        foreach (float scale in new float[] { 1, -1, 1 })
        {
            var posed = scene.WithDeferredDeformation(new SceneDeformation(model, [Matrix4x4.CreateScale(1, 1, scale)],
                [], [], [], null, () => throw new InvalidOperationException()));
            // Omitting material 1 leaves vertex 3 absent from the color dictionary.
            List<int> color = [0, 2];
            uint before = Generation(ref DepthIndex(analyzer));
            Assert.Equal(4, analyzer.BuildSortedTranslucentDraws(posed, camera, color,
                out _, out _, out _, out _, editorDepth: false));
            Assert.Equal(before, Generation(ref DepthIndex(analyzer)));
            List<int> depth = [0, 2, 1];
            Assert.Equal(6, analyzer.BuildSortedTranslucentDraws(posed, camera, depth,
                out var runs, out var indices, out var ids, out bool custom, editorDepth: true, reusePositions: true));
            Assert.Equal(before + 1, Generation(ref DepthIndex(analyzer)));
            Assert.Equal(4, DepthIndex(analyzer).Capacity);
            Assert.Empty(runs);
            Assert.Null(indices);
            Assert.Null(ids);
            Assert.False(custom);
            Assert.Equal(scale > 0 ? new[] { 2, 1, 0 } : new[] { 1, 0, 2 }, depth);
            List<int> full = [0, 2, 1];
            analyzer.BuildSortedTranslucentDraws(posed, camera, full, out _, out _, out _, out _, editorDepth: false);
            Assert.Equal(full, depth);
            List<int> cold = [0, 2, 1];
            analyzer.BuildSortedTranslucentDraws(posed, camera, cold, out _, out _, out _, out _, editorDepth: true);
            Assert.Equal(full, cold);
            Assert.Equal(before + 1, Generation(ref DepthIndex(analyzer)));
        }
    }
}
