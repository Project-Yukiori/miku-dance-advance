// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Yukiori.Rendering.D3D12;
using Yukiori.Rendering.D3D12.ModernV2;
using Xunit;

namespace Mda.Integration.Tests;

public sealed class ModernV2TransparencyPlanTests
{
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
