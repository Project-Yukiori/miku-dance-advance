// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Runtime.CompilerServices;
using Xunit;
using Yukiori.Core;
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
