// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Text.Json;
using Xunit;
using Yukiori.Formats;
using Yukiori.Physics.SurfaceContact;

namespace Yukiori.Application.Tests;

public sealed class PmxPanelLiningTests
{
    private static readonly Vector3 X = Vector3.UnitX, Y = Vector3.UnitY, Z = Vector3.UnitZ;
    private static readonly ContactPanel Outer = new("outer", [0], [0, 1, 2]);
    private static readonly ContactPanel Inner = new("inner", [1], [3, 4, 5]);
    private const float Gap = 1f / 16;

    private static PmxModel Layers(float gap = Gap, PmxTriangle? lining = null, PmxMorph[]? morphs = null) =>
        PmxPanelMapTests.Mesh([default, X, Y, -gap * Z, X - gap * Z, Y - gap * Z],
            [new(0, 1, 2), lining ?? new(4, 3, 5)], morphs, normals: [Z, Z, Z, -Z, -Z, -Z]);

    private static (Vector3[] P, Vector3[] N) Pose(PmxModel m) =>
        (m.Vertices.Select(v => v.Position).ToArray(), m.Vertices.Select(v => v.Normal).ToArray());

    [Theory]
    [InlineData(-.125f, 0f)]
    [InlineData(-Gap, 0f)]
    [InlineData(-Gap / 2, Gap / 2)]
    [InlineData(Gap / 2, 1.5f * Gap)]
    [InlineData(.25f, .125f)]
    public void ThighPushUsesPosedInnerSurfaceAndHonorsLimit(float body, float displacement)
    {
        var model = Layers();
        var panel = Assert.IsType<LinedPanel>(PmxPanelMap.BindLining(model, Outer, Inner, 10));
        var (p, n) = Pose(model);
        // Rotate the local frame, including the gap, away from its bind direction.
        Vector3 Turn(Vector3 v) => new(v.Z, v.X, v.Y);
        p = Array.ConvertAll(p, Turn);
        n = Array.ConvertAll(n, Turn);
        var original = p.ToArray();
        var t = X * body;
        Assert.True(panel.TryPushFromInside(p, n, [(t, t + Y, t + Z)], Y, Z, [.125, .125, .125]));
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(original[i] + displacement * X, p[i]);
            Assert.Equal(Gap * X, p[i] - p[i + 3]);
            Assert.Equal(X, n[i]);
            Assert.Equal(-X, n[i + 3]);
        }
    }

    [Fact]
    public void PosedGapVariesAcrossOneTriangle()
    {
        var m = Layers();
        var panel = PmxPanelMap.BindLining(m, Outer, Inner, 10)!;
        var (p, n) = Pose(m);
        p[4] -= Z / 256;
        p[5] += Z / 256;
        Assert.True(panel.TryPushFromInside(p, n, [(default, X, Y)], X, Y, [1, 1, 1]));
        Assert.Equal([Gap * Z, X + (Gap + 1f / 256) * Z, Y + (Gap - 1f / 256) * Z, default, X, Y], p);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FixedOnEitherSidePinsBothAndRetainsAuthoredNormalSplit(bool pinOuter)
    {
        var m = Layers();
        var panel = PmxPanelMap.BindLining(m, pinOuter ? Outer with { ActiveVertices = [1, 2] } : Outer,
            pinOuter ? Inner : Inner with { ActiveVertices = [4, 5] }, 10)!;
        var (p, n) = Pose(m);
        Assert.Equal([0d, 1, 1], panel.Weights);
        Assert.True(panel.TryApply(p, n, [Z, Z / 8, default]));
        Assert.Equal([default, X + Z / 8, Y, -Gap * Z, X + Gap * Z, Y - Gap * Z], p);
        Assert.True(n[1].X < 0);
        for (int i = 0; i < 3; i++) Assert.Equal(-n[i], n[i + 3]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void IndependentSkirtsRemainSeparateEvenWithIdenticalSkinning(bool reversed)
    {
        var m = Layers(lining: reversed ? new(4, 3, 5) : new(3, 4, 5));
        var (p, n) = Pose(m);
        var a = PmxPanelMap.Bind(m, Outer, continuous: true);
        var b = PmxPanelMap.Bind(m, Inner, continuous: true);
        Assert.True(a.TryApply(p, n, [Z, Z, Z]));
        Assert.Equal(-Gap * Z, p[3]);
        Assert.True(b.TryApply(p, n, [-Z, -Z, -Z]));
        Assert.Equal(Z, p[0]);
        Assert.Equal(-(1 + Gap) * Z, p[3]);
        if (!reversed) Assert.Null(PmxPanelMap.BindLining(m, Outer, Inner, 10));
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(.00005f)]
    [InlineData(-Gap)]
    [InlineData(.151f)]
    public void RejectsCoincidentOutwardAndDistantSheets(float gap) =>
        Assert.Null(PmxPanelMap.BindLining(Layers(gap), Outer, Inner, 10));

    [Fact]
    public void MatchingPositionsCannotOverrideDifferentResponsesOrSoftBodyOwnership()
    {
        var model = Layers();
        ((int[])model.Vertices[4].BoneIndices)[0] = 1;
        Assert.Null(PmxPanelMap.BindLining(model, Outer, Inner, 10));
        var morph = new PmxMorph
        {
            Name = "", EnglishName = "", ControlPanel = 0, Type = PmxMorphType.Position,
            PositionOffsets = [new(3, Y)]
        };
        Assert.Null(PmxPanelMap.BindLining(Layers(morphs: [morph]), Outer, Inner, 10));
        var soft = PmxPanelMapTests.Mesh([default, X, Y, default, -Gap * Z, X - Gap * Z, Y - Gap * Z],
            [new(0, 1, 2), new(4, 6, 5)], softBodies: PmxSoftBodyTests.MaterialFixture().SoftBodies);
        Assert.Null(PmxPanelMap.BindLining(soft, Outer, Inner with { ActiveVertices = [4, 5, 6] }, 10));
    }

    private static (PmxModel, LinedPanel) Split(bool slit)
    {
        Vector3[] front = [default, X, Y, X, default, -Y];
        var m = PmxPanelMapTests.Mesh([.. front, .. front.Select(p => p - Gap * Z)],
            [new(0, 1, 2), new(3, 4, 5), new(6, 8, 7), new(9, 11, 10)]);
        var panel = PmxPanelMap.BindLining(m, new("a", [0, 1], [0, 1, 2, 3, 4, 5]),
            new("b", [2, 3], [6, 7, 8, 9, 10, 11]), 10, true, slit ? [3] : []);
        return (m, Assert.IsType<LinedPanel>(panel));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SplitSheetFollowsOnlyItsOwnBank(bool slit)
    {
        var (m, panel) = Split(slit);
        var options = new JsonSerializerOptions { IncludeFields = true };
        var original = JsonSerializer.Serialize(m, options);
        var (p, n) = Pose(m);
        var changes = new Vector3[panel.NodeToSource.Count];
        changes[panel.SourceToNode[1]] = Z / 8;
        Assert.True(panel.TryApply(p, n, changes));
        Assert.Equal(X + Z / 8, p[1]);
        Assert.Equal(slit ? X : p[1], p[3]);
        for (int i = 0; i < 6; i++) Assert.Equal(Gap * Z, p[i] - p[6 + i]);
        Assert.Equal(original, JsonSerializer.Serialize(m, options));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    public void ContactRequiresAUniquePosedPositionPerSideAtEachSeam(int driftingCopy)
    {
        var (m, panel) = Split(false);
        var (p, n) = Pose(m);
        p[driftingCopy] += Z / 256;
        var original = p.ToArray();
        Assert.False(panel.TryPushFromInside(p, n, [(default, X, Y)], X, Y, [1, 1, 1, 1]));
        Assert.Equal(original, p);
        Assert.Equal(Pose(m).N, n);
    }

    [Fact]
    public void SharedLiningCannotBridgeASlitOrPartlyMatch()
    {
        Vector3[] front = [default, X, Y, X, default, -Y];
        var m = PmxPanelMapTests.Mesh([.. front, -Gap * Z, X - Gap * Z, Y - Gap * Z, -Y - Gap * Z],
            [new(0, 1, 2), new(3, 4, 5), new(6, 8, 7), new(7, 9, 6)]);
        ContactPanel a = new("a", [0, 1], [0, 1, 2, 3, 4, 5]), b = new("b", [2, 3], [6, 7, 8, 9]);
        Assert.NotNull(PmxPanelMap.BindLining(m, a, b, 10, true));
        Assert.Null(PmxPanelMap.BindLining(m, a, b, 10, true, [3]));
        Assert.Null(PmxPanelMap.BindLining(m, a, b with { Faces = [2] }, 10, true));
        Assert.Null(PmxPanelMap.BindLining(m, a, b with { Faces = [2, 2] }, 10, true));
        Assert.Null(PmxPanelMap.BindLining(m, a, b with { Faces = [3, 2] }, 10, true));
    }

    [Fact]
    public void ASecondLiningDepthAtOneNodeIsAmbiguous()
    {
        var m = PmxPanelMapTests.Mesh([default, X, Y, -Y, -Gap * Z, X - Gap * Z, Y - Gap * Z,
            -2 * Gap * Z, X - 2 * Gap * Z, -Y - 2 * Gap * Z],
            [new(0, 1, 2), new(1, 0, 3), new(4, 6, 5), new(8, 9, 7)]);
        Assert.Null(PmxPanelMap.BindLining(m, new("outer", [0, 1], [0, 1, 2, 3]),
            new("inner", [2, 3], [4, 5, 6, 7, 8, 9]), 10));
    }

    [Fact]
    public void PushChecksShorterOuterEdgesBeforeWriteback()
    {
        var model = PmxPanelMapTests.Mesh([default, X / 8, Y, -Gap * Z, X * .17f - Gap * Z, Y - Gap * Z],
            [new(0, 1, 2), new(3, 5, 4)]);
        var panel = PmxPanelMap.BindLining(model, Outer, Inner, 10)!;
        var (p, n) = Pose(model);
        var original = p.ToArray();
        // Raising one corner by .08 stretches the inner edge 10.5% and the outer edge 18.7%.
        Assert.False(panel.TryPushFromInside(p, n, [(p[3], p[4] + Z * .08f, p[5])], X, Y, [0, .1, 0]));
        Assert.Equal(original, p);
        Assert.Equal(Pose(model).N, n);
        Assert.True(panel.TryPushFromInside(p, n, [(p[3], p[4] + Z * .06f, p[5])], X, Y, [0, .1, 0]));
        Assert.Equal(.06f, p[1].Z, 6);
    }

    [Fact]
    public void UncertainCornerOrTangentialNeighborDoesNotBind()
    {
        foreach (var shift in new[] { X / 2, X / 8 })
        {
            var d = shift - Gap * Z;
            var m = PmxPanelMapTests.Mesh([default, X, Y, d, X + d, Y + d],
                [new(0, 1, 2), new(3, 5, 4)]);
            Assert.Null(PmxPanelMap.BindLining(m, Outer, Inner, 50));
        }
    }

    [Theory]
    [InlineData("flip")]
    [InlineData("drift")]
    [InlineData("collapse")]
    [InlineData("normal")]
    public void RejectsLostCorrespondenceWithoutPartialWrite(string reason)
    {
        var m = Layers();
        var panel = PmxPanelMap.BindLining(m, Outer, Inner, 10)!;
        var (p, n) = Pose(m);
        var offsets = new[] { Z, Z, Z };
        if (reason == "flip") offsets[1] = -2 * X;
        if (reason == "drift") p[3] += 2 * Gap * Z;
        if (reason == "collapse") Array.Fill(offsets, 1e8f * Z);
        if (reason == "normal") n[5] = default;
        var before = (p.ToArray(), n.ToArray());
        Assert.False(panel.TryApply(p, n, offsets));
        Assert.Equal(before.Item1, p);
        Assert.Equal(before.Item2, n);
    }
}
