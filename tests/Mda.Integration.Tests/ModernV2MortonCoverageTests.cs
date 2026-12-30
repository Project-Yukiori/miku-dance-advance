// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Yukiori.Core;
using Yukiori.Rendering.D3D12;
using Yukiori.Rendering.D3D12.ModernV2;
using Plan = Yukiori.Rendering.D3D12.ModernV2.ModernV2TransparencyPlan;
using Xunit;

namespace Mda.Integration.Tests;

public sealed class ModernV2MortonCoverageTests
{
    private static SceneSnapshot Mesh(int count)
    {
        var vertices = new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY, -Vector3.UnitX }
            .Select(p => new SceneVertex(p, Vector3.UnitZ, Vector2.Zero)).ToArray();
        var indices = Enumerable.Range(0, 2 * count)
            .SelectMany(i => new uint[] { 0, i % 2 == 0 ? 1u : 3u, 2 }).ToArray();
        return new SceneSnapshot(vertices, indices,
            [new SceneMaterial("first", 0, 3 * count, Vector4.One, Vector3.Zero, Vector3.Zero, 8),
             new SceneMaterial("second", 3 * count, 3 * count, Vector4.One, Vector3.Zero, Vector3.Zero, 8)]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void EveryBudgetCutMatchesOriginalOrderDespiteCompactionAndFullHits(int samples)
    {
        const int count = 67;
        var mesh = Mesh(count);
        uint[] original = mesh.Indices.ToArray();
        List<Plan.PrimitiveCoverage> coverage = [];
        List<int> holes = [];
        int[] ends = new int[3];
        for (int d = 0; d < ends.Length; d++)
        {
            for (int i = 0; i < count; i++)
            {
                if (d == 1 || i % 7 == d) holes.Add(i);
                else coverage.Add(new(i % 11 == 0 ? new(0, 0, 512, 513) :
                    new(i, d, i + 3, d + 5), 1));
            }
            ends[d] = coverage.Count;
        }
        var frame = new ModernV2MortonCoverage.Frame();
        frame.Bind(mesh, [1, 0, 1], ends, holes);
        Assert.False(frame.TryRefit(coverage, 512, 513, samples));
        Assert.True(frame.TryRefit(coverage, 512, 513, samples));
        Assert.Equal(original, mesh.Indices.ToArray());
        foreach (var tile in new Plan.Rect[] { new(0, 0, 1, 1), new(9, 2, 32, 7), new(256, 256, 512, 513) })
        {
            long cut = 0;
            foreach (var item in coverage)
            {
                cut += tile.Intersect(item.Rect).Area * samples;
                foreach (long capacity in new[] { Math.Max(0, cut - 1), cut, cut + 1 })
                {
                    long total = 0;
                    int visited = 0;
                    foreach (var primitive in coverage)
                    {
                        visited++;
                        total += tile.Intersect(primitive.Rect).Area * samples;
                        if (total > capacity) break;
                    }
                    Assert.Equal(visited, frame.Sum(tile, samples, capacity, out long fragments));
                    Assert.Equal(total, fragments);
                }
            }
        }
        frame.Release();
        Assert.False(frame.TryRefit(coverage, 512, 513, samples));
    }

    [Fact]
    public void SharedGeometryUsesIndependentCurrentBoundsAndRejectsStaleTopology()
    {
        var mesh = Mesh(32);
        var first = new ModernV2MortonCoverage.Frame();
        var second = new ModernV2MortonCoverage.Frame();
        Plan.Rect left = new(0, 0, 4, 4), right = new(12, 0, 16, 4);
        List<Plan.PrimitiveCoverage> Hits(Plan.Rect r) => Enumerable.Repeat(new Plan.PrimitiveCoverage(r, 1), 32).ToList();
        first.Bind(mesh, [0], [32], []);
        second.Bind(mesh.WithWorld(Matrix4x4.CreateTranslation(1, 0, 0)), [0], [32], []);
        Assert.False(first.TryRefit(Hits(left), 16, 16, 1));
        Assert.True(first.TryRefit(Hits(left), 16, 16, 1));
        Assert.True(second.TryRefit(Hits(right), 16, 16, 1));
        Assert.Equal(32, first.Sum(left, 1, 512, out long covered));
        Assert.Equal(512, covered);
        Assert.True(first.Ineffective);
        Assert.Equal(32, second.Sum(left, 1, 512, out long empty));
        Assert.Equal(0, empty);
        Assert.False(second.Ineffective);

        var changed = mesh.WithMaterials(
            [new SceneMaterial("first", 0, 3, Vector4.One, Vector3.Zero, Vector3.Zero, 8),
             new SceneMaterial("second", 3, 189, Vector4.One, Vector3.Zero, Vector3.Zero, 8)]);
        first.Bind(changed, [0], [1], []);
        Assert.False(first.TryRefit([new(left, 1)], 16, 16, 1));
        var vertices = new SceneVertex[mesh.VertexCount];
        mesh.CopyVertices(0, vertices);
        first.Bind(mesh.WithDeformedVertices(vertices), [0], [32], []);
        Assert.False(first.TryRefit(Hits(left), 16, 16, 1));
        first.Bind(Mesh(32), [0], [32], []);
        Assert.False(first.TryRefit(Hits(right), 16, 16, 1));
        Assert.True(first.TryRefit(Hits(right), 16, 16, 1));
        Assert.False(first.Ineffective);
        Assert.False(first.TryRefit(Hits(right), int.MaxValue, int.MaxValue, 4));
        Assert.False(first.TryRefit(Hits(new(0, 0, 15, 16)), 16, 16, 1));
    }

    [Fact]
    public void GrowingVisiblePrefixReusesScratchAfterCrossingBucketBoundary()
    {
        const int count = 32800;
        var mesh = Mesh(count);
        var frame = new ModernV2MortonCoverage.Frame();
        var item = new Plan.PrimitiveCoverage(new(0, 0, 2, 2), 1);
        var coverage = new List<Plan.PrimitiveCoverage>(count);
        var holes = new List<int>(32);
        int[] ends = [0];
        frame.Bind(mesh, [0], ends, holes);

        bool Refit(int visible)
        {
            ends[0] = visible;
            while (coverage.Count < visible) coverage.Add(item);
            holes.Clear();
            for (int i = visible; i < count; i++) holes.Add(i);
            return frame.TryRefit(coverage, 64, 64, 1);
        }

        Assert.False(Refit(32768));
        Assert.True(Refit(32768));
        Assert.True(Refit(32769));
        bool fitted = true;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 32770; i <= count; i++) fitted &= Refit(i);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(fitted);
        Assert.Equal(0, allocated);
        Assert.Equal(count, frame.Sum(new(0, 0, 2, 2), 1, 4 * count, out long fragments));
        Assert.Equal(4 * count, fragments);
    }

    [Fact]
    public void IndependentViewsCanInitializeTheSameResourceConcurrently()
    {
        var mesh = Mesh(97);
        var views = new[] { new ModernV2MortonCoverage.Frame(), new ModernV2MortonCoverage.Frame() };
        var input = Enumerable.Repeat(new Plan.PrimitiveCoverage(new(0, 0, 2, 2), 1), 97).ToList();
        foreach (var view in views)
        {
            view.Bind(mesh, [1], [97], []);
            Assert.False(view.TryRefit(input, 64, 64, 1));
        }

        Parallel.ForEach(views, view =>
        {
            Assert.True(view.TryRefit(input, 64, 64, 1));
            Assert.Equal(51, view.Sum(new(0, 0, 2, 2), 1, 200, out long total));
            Assert.Equal(204, total);
            view.Release();
        });
    }

    [Fact]
    public void DensePartitionKeepsExactLeavesAndDiagnosticPrefixes()
    {
        const int count = 2048;
        var mesh = Mesh(count);
        var frame = new ModernV2MortonCoverage.Frame();
        frame.Bind(mesh, [1, 0], [count, 2 * count], []);
        var random = new Random(741);
        List<Plan.PrimitiveCoverage> coverage = [];
        for (int i = 0; i < count * 2; i++)
        {
            int x = random.Next(16);
            coverage.Add(new(i % 8 == 0 ? new(0, 0, 513, 511) : new(x, 0, x + 1, 2), 1));
        }
        var scalar = D3D12RecordingDiagnostics.Create(true)!;
        var recording = D3D12RecordingDiagnostics.Create(true)!;
        var expected = Plan.Create(513, 511, 1, coverage, [], scalar);
        Assert.False(frame.TryRefit(coverage, 513, 511, 1));
        var actual = Plan.Create(513, 511, 1, coverage, [], recording, frame);
        Assert.True(expected.Tiles.Length > 64);
        Assert.Equal(expected.Tiles, actual.Tiles);
        Assert.Equal(scalar.CoverageTests, recording.CoverageTests);
        Assert.Equal(scalar.TileVisits, recording.TileVisits);
    }
}
