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

public sealed class PmxPanelMapTests
{
    private static readonly Vector3 X = Vector3.UnitX, Y = Vector3.UnitY, Z = Vector3.UnitZ;
    private static readonly ContactPanel Pair = new("panel", [1, 0], [0, 1, 2, 3, 4, 5]);
    private static readonly ContactPanel Single = new("panel", [0], [0, 1, 2]);

    internal static PmxModel Mesh(Vector3[] points, PmxTriangle[] faces, PmxMorph[]? morphs = null,
        IReadOnlyList<PmxSoftBody>? softBodies = null, bool sameUv = false, Vector3[]? normals = null)
    {
        var fixture = new PmxLimbAdapterTests.Fixture();
        var model = fixture.Model();
        return new()
        {
            Header = new()
            {
                Version = 2.1f, HeaderDataSize = 8, TextEncoding = PmxTextEncoding.Utf8, AdditionalUvCount = 1,
                VertexIndexSize = 1, TextureIndexSize = 1, MaterialIndexSize = 1, BoneIndexSize = 1,
                MorphIndexSize = 1, RigidBodyIndexSize = 1
            },
            Name = "", EnglishName = "", Comment = "", EnglishComment = "",
            Bones = model.Bones, Morphs = morphs ?? [], Faces = faces, DisplayFrames = [],
            Joints = [], RigidBodies = [], SoftBodies = softBodies ?? [], Textures = ["sheet.png"],
            Materials = faces.Select((_, i) => fixture.Model($"part{i}", indexCount: 3).Materials[0]).ToArray(),
            Vertices = points.Select((p, i) => new PmxVertex
            {
                Position = p, Normal = normals?[i] ?? Z, Uv = sameUv ? default : new(i, i % 2), AdditionalUvs = [new(i, 1, 0, -0f)],
                WeightType = PmxVertexWeightType.Bdef1, BoneIndices = new[] { 0, -1, -1, -1 },
                BoneWeights = new[] { 1f, 0f, 0f, 0f }, EdgeScale = 1
            }).ToArray()
        };
    }

    private static PmxModel Sheet(PmxMorph[]? morphs = null) =>
        Mesh([default, X, Y, X, default, -Y], [new(0, 1, 2), new(3, 4, 5)], morphs);

    private static Vector3[] Positions(PmxModel model) => model.Vertices.Select(v => v.Position).ToArray();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SlitSeparatesOnlyBelowItsSewnTipAndPreservesSourceData(bool slit)
    {
        var model = Sheet();
        var options = new JsonSerializerOptions { IncludeFields = true };
        var original = JsonSerializer.Serialize(model, options);
        var map = PmxPanelMap.Bind(model, Pair, continuous: true, openVertices: slit ? [3] : []);
        Assert.Equal(slit ? 5 : 4, map.NodeToSource.Count);
        Assert.Equal([0, 4], map.NodeToSource[0]);
        var delta = new Vector3[map.Weights.Count];
        delta[map.SourceToNode[1]] = Z / 8;
        var p = Positions(model);
        Assert.True(map.TryApply(p, Enumerable.Repeat(Z, 6).ToArray(), delta));
        Assert.Equal([default, X + Z / 8, Y, slit ? X : X + Z / 8, default, -Y], p);
        Assert.Equal(original, JsonSerializer.Serialize(model, options));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SameUvHardEdgeKeepsDistinctNormalsButSharesDisplacement(bool rightAngle)
    {
        Vector3[] points = [default, X, Y, X, default, rightAngle ? Z : -Y];
        var side = rightAngle ? Y : Vector3.Normalize(Z + Y);
        Vector3[] normals = [Z, Z, Z, side, side, side];
        var model = Mesh(points, [new(0, 1, 2), new(3, 4, 5)], sameUv: true, normals: normals);
        var map = PmxPanelMap.Bind(model, Pair, true);
        Assert.Equal(4, map.Weights.Count);
        var p = Positions(model);
        var n = model.Vertices.Select(v => v.Normal).ToArray();
        var offsets = new Vector3[map.Weights.Count];
        offsets[map.SourceToNode[1]] = Z / 8;
        Assert.True(map.TryApply(p, n, offsets));
        Assert.Equal(X + Z / 8, p[1]);
        Assert.Equal(p[1], p[3]);
        Assert.True(Math.Abs(Vector3.Dot(n[1], n[3]) - Vector3.Dot(Z, side)) < 1e-6f);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConfirmedContinuitySurvivesIdenticalAttributesAndAcuteFolds(bool folded)
    {
        var far = folded ? .5f * Y + MathF.Sqrt(.75f) * Z : -Y;
        var side = Vector3.Normalize(Vector3.Cross(-X, far));
        Vector3[] n = [Z, Z, Z, side, side, side];
        var model = Mesh([default, X, Y, X, default, far], [new(0, 1, 2), new(3, 4, 5)],
            sameUv: !folded, normals: n.ToArray());
        Assert.Equal(6, PmxPanelMap.Bind(model, Pair).NodeToSource.Count);
        var map = PmxPanelMap.Bind(model, Pair, continuous: true);
        Assert.Equal(4, map.Weights.Count);
        var p = Positions(model);
        Assert.True(map.TryApply(p, n, [default, Z / 8, default, default]));
        Assert.Equal(X + Z / 8, p[1]);
        Assert.Equal(p[1], p[3]);
        Assert.True(Math.Abs(Vector3.Dot(n[1], n[3]) - Vector3.Dot(Z, side)) < 1e-6f);
        var cut = PmxPanelMap.Bind(model, Pair, true, [1]);
        Assert.NotEqual(cut.SourceToNode[1], cut.SourceToNode[3]);
    }

    [Fact]
    public void ThreeIslandsShareTheJunctionThroughIndependentEdgeMatches()
    {
        var model = Mesh([default, X, Y, default, Y, -X, default, -X, -Y],
            [new(0, 1, 2), new(3, 4, 5), new(6, 7, 8)]);
        var panel = new ContactPanel("fan", [2, 0, 1], Enumerable.Range(0, 9).ToArray());
        var map = PmxPanelMap.Bind(model, panel, continuous: true);
        Assert.Equal([0, 3, 6], map.NodeToSource[0]);
        var p = Positions(model);
        Assert.True(map.TryApply(p, Enumerable.Repeat(Z, 9).ToArray(), [Z / 8, default, default, default, default]));
        Assert.Equal(Z / 8, p[0]);
        Assert.Equal(p[0], p[3]);
        Assert.Equal(p[0], p[6]);

        var slit = PmxPanelMap.Bind(model, panel, true, [6]);
        Assert.Equal([0, 3], slit.NodeToSource[0]);
        Assert.NotEqual(slit.SourceToNode[0], slit.SourceToNode[6]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExactSeamsSurviveCrowdedSearchCells(bool fan)
    {
        var x = X / 16384;
        var y = Y / 16384;
        Vector3[] points = fan
            ? [default, x, Y, default, Y, -x, default, -x, -Y]
            : [default, x, y, x, x + y, y, x, 2 * x, x + y];
        var model = Mesh(points, [new(0, 1, 2), new(3, 4, 5), new(6, 7, 8)]);
        var panel = new ContactPanel("strip", [0, 1, 2], Enumerable.Range(0, 9).ToArray());
        var map = PmxPanelMap.Bind(model, panel, true);
        int tip = fan ? 0 : 1;
        var p = Positions(model);
        var delta = new Vector3[map.Weights.Count];
        int node = map.SourceToNode[tip];
        var n = Enumerable.Repeat(Z, 9).ToArray();
        delta[node] = Z / 8;
        if (fan)
        {
            // Lifting the junction by 2048 radial edges turns the averaged normal
            // away from one incident face. Reject the entire update, never tear.
            Assert.False(map.TryApply(p, n, delta));
            Assert.Equal(points, p);
            Assert.All(n, normal => Assert.Equal(Z, normal));
            delta[node] = Z / 131072;
        }
        Assert.True(map.TryApply(p, n, delta));
        Assert.Equal(points[tip] + delta[node], p[tip]);
        Assert.Equal(p[tip], p[3]);
        Assert.Equal(p[tip], p[6]);
        Assert.Equal(5, map.Weights.Count);
        Assert.Equal(map.SourceToNode[2], map.SourceToNode[fan ? 4 : 5]);
        Assert.Equal(map.SourceToNode[fan ? 5 : 4], map.SourceToNode[fan ? 7 : 8]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CrowdedSeamsWithSmallGapsMoveTogetherWithoutSnapping(bool fan)
    {
        var x = X / 16384;
        var gap = Z * 1e-6f;
        Vector3[] points = fan
            ? [default, x, Y, default, Y, -x, default, -x, -Y]
            : [default, x, Y, x, x + Y, Y, x, 2 * x, x + Y];
        for (int i = 0; i < points.Length; i++) points[i] += (i / 3) * gap;
        var model = Mesh(points, [new(0, 1, 2), new(3, 4, 5), new(6, 7, 8)]);
        int tip = fan ? 0 : 1;
        foreach (int[] order in new int[][] { [0, 1, 2], [2, 1, 0] })
        {
            var map = PmxPanelMap.Bind(model, new("strip", order, Enumerable.Range(0, 9).ToArray()), true);
            var p = Positions(model);
            var delta = new Vector3[map.Weights.Count];
            var n = Enumerable.Repeat(Z, 9).ToArray();
            int node = map.SourceToNode[tip];
            if (!fan)
            {
                delta[node] = Z / 8;
                Assert.False(map.TryApply(p, n, delta));
                Assert.Equal(points, p);
                Assert.All(n, normal => Assert.Equal(Z, normal));
            }
            var lift = Z / 131072;
            delta[node] = lift;
            Assert.True(map.TryApply(p, n, delta));
            for (int i = 0; i < p.Length; i++)
                Assert.Equal(i == tip || i is 3 or 6 ? points[i] + lift : points[i], p[i]);
            Assert.Equal(5, map.Weights.Count);
        }
    }

    [Fact]
    public void TinyQuadKeepsItsOuterEdgesSeparate()
    {
        var x = X * .00008f;
        var y = Y * .00008f;
        var model = Mesh([default, x, y, x, x + y, y], [new(0, 1, 2), new(3, 4, 5)]);
        var map = PmxPanelMap.Bind(model, Pair, true);
        Assert.Equal(4, map.Weights.Count);
        Assert.Equal([1, 3], map.NodeToSource[1]);
        Assert.Equal([2, 5], map.NodeToSource[2]);
        var p = Positions(model);
        Assert.True(map.TryApply(p, Enumerable.Repeat(Z, 6).ToArray(), [default, Z / 8, default, default]));
        Assert.Equal(x + Z / 8, p[1]);
        Assert.Equal(p[1], p[3]);
        Assert.Equal(x + y, p[4]);
    }

    [Fact]
    public void EdgeChainsCannotWeldAcrossMoreThanTheSeamDistance()
    {
        var step = Z / 16384;
        var model = Mesh([default, X, Y, step, Y, -X, 2 * step, -X, -Y],
            [new(0, 1, 2), new(3, 4, 5), new(6, 7, 8)]);
        var map = PmxPanelMap.Bind(model, new("fan", [0, 1, 2], Enumerable.Range(0, 9).ToArray()), true);
        foreach (int i in new[] { 0, 3, 6 }) Assert.Single(map.NodeToSource[map.SourceToNode[i]]);
        Assert.Equal(map.SourceToNode[2], map.SourceToNode[4]);
        Assert.Equal(map.SourceToNode[5], map.SourceToNode[7]);

        var delta = new Vector3[map.Weights.Count];
        delta[map.SourceToNode[0]] = Z / 8;
        delta[map.SourceToNode[2]] = Z / 16;
        var p = Positions(model);
        Assert.True(map.TryApply(p, Enumerable.Repeat(Z, 9).ToArray(), delta));
        Assert.Equal(default, p[0]);
        Assert.Equal(step, p[3]);
        Assert.Equal(2 * step, p[6]);
        Assert.Equal(Y + Z / 16, p[2]);
        Assert.Equal(p[2], p[4]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SearchRadiusDoesNotEraseShortSeamsOrWeldThinTriangles(bool shortEdge)
    {
        var a = shortEdge ? -X / 16384 : default;
        var b = shortEdge ? default : X;
        var height = shortEdge ? Y : Y / 32768;
        var model = Mesh([a, b, a + height, b, a, -height], [new(0, 1, 2), new(3, 4, 5)]);
        var map = PmxPanelMap.Bind(model, Pair, true);
        int tip = shortEdge ? 1 : 0;
        var delta = new Vector3[map.Weights.Count];
        delta[map.SourceToNode[tip]] = Z / 8;
        var p = Positions(model);
        Assert.True(map.TryApply(p, Enumerable.Repeat(Z, 6).ToArray(), delta));
        Assert.Equal(Z / 8, p[tip]);
        Assert.Equal(p[1], p[3]);
        Assert.Equal(p[0], p[4]);
        Assert.Single(map.NodeToSource[map.SourceToNode[2]]);
        Assert.Single(map.NodeToSource[map.SourceToNode[5]]);
    }

    [Fact]
    public void SameDirectionShortEdgesCannotCrossPairTheirEndpoints()
    {
        var tip = X / 32768;
        var model = Mesh([default, tip, Y, default, tip, -Y], [new(0, 1, 2), new(3, 4, 5)]);
        var map = PmxPanelMap.Bind(model, Pair, true);
        var p = Positions(model);
        var delta = new Vector3[map.Weights.Count];
        delta[map.SourceToNode[0]] = Z / 131072;
        Assert.True(map.TryApply(p, [Z, Z, Z, -Z, -Z, -Z], delta));
        Assert.Equal([Z / 131072, tip, Y, default, tip, -Y], p);
        Assert.Equal(6, map.Weights.Count);
    }

    [Fact]
    public void SeamDiscoveryDoesNotClaimAnUnpairedReverseFace()
    {
        var offset = Z / 32768;
        foreach (var gap in new[] { Vector3.Zero, offset })
        {
            var model = Mesh([default, X, Y, X + gap, gap, Y + gap], [new(0, 1, 2), new(3, 4, 5)]);
            Assert.Equal(6, PmxPanelMap.Bind(model, Pair, true).NodeToSource.Count);
        }
    }

    [Fact]
    public void DoubleSidedSlitKeepsEachBankWithItsOwnReverseCopy()
    {
        var model = Mesh([default, X, Y, X, default, -Y, default, X, Y, X, -Y],
            [new(0, 1, 2), new(3, 4, 5), new(6, 8, 7), new(9, 10, 6)]);
        var backs = new Dictionary<int, int> { [0] = 2, [1] = 3 };
        var map = PmxPanelMap.Bind(model, Pair, true, [1], backs);
        Assert.Equal([0, 4, 6], map.NodeToSource[0]);
        var p = Positions(model);
        var n = Enumerable.Range(0, p.Length).Select(i => i < 6 ? Z : -Z).ToArray();
        var delta = new Vector3[map.Weights.Count];
        delta[map.SourceToNode[1]] = Z / 8;
        Assert.True(map.TryApply(p, n, delta));
        Assert.Equal(X + Z / 8, p[1]);
        Assert.Equal(p[1], p[7]);
        Assert.Equal(X, p[3]);
        Assert.Equal(p[3], p[9]);
        Assert.Equal(-n[1], n[7]);

        // A shared reverse vertex across the actual opening would silently sew it shut.
        ((PmxTriangle[])model.Faces)[3] = new(7, 10, 6);
        Assert.Throws<ArgumentException>(() => PmxPanelMap.Bind(model, Pair, true, [1], backs));
    }

    [Fact]
    public void NoJoinForUnconfirmedAmbiguousOrDifferentlyAnimatedEdges()
    {
        var model = Sheet();
        Assert.Equal(6, PmxPanelMap.Bind(model, Pair).NodeToSource.Count);
        ((int[])model.Vertices[3].BoneIndices)[0] = 1;
        Assert.Equal(6, PmxPanelMap.Bind(model, Pair, true).NodeToSource.Count);
        var morph = new PmxMorph
        {
            Name = "", EnglishName = "", ControlPanel = 0, Type = PmxMorphType.Position,
            PositionOffsets = [new(4, Y)]
        };
        Assert.Equal(6, PmxPanelMap.Bind(Sheet([morph]), Pair, true).NodeToSource.Count);
        var three = Mesh([default, X, Y, X, default, -Y, X, default, -2 * Y],
            [new(0, 1, 2), new(3, 4, 5), new(6, 7, 8)]);
        var all = Pair with { Faces = [0, 1, 2] };
        Assert.Equal(9, PmxPanelMap.Bind(three, all, true).NodeToSource.Count);
        var gap = Z / 32768;
        var nearby = Mesh([default, X, Y, X + gap, gap, -Y, X + 2 * gap, 2 * gap, -2 * Y],
            [new(0, 1, 2), new(3, 4, 5), new(6, 7, 8)]);
        Assert.Equal(9, PmxPanelMap.Bind(nearby, all, true).NodeToSource.Count);
    }

    [Fact]
    public void OneFixedCopyPinsTheNodeAndSubpixelGapsAreNotSnapped()
    {
        var model = Mesh([default, X, Y, X + Z / 32768, default, -Y], [new(0, 1, 2), new(3, 4, 5)]);
        var map = PmxPanelMap.Bind(model, Pair with { ActiveVertices = [0, 1, 2, 3, 5] }, true);
        var p = Positions(model);
        Assert.True(map.TryApply(p, Enumerable.Repeat(Z, 6).ToArray(), [Z, Z / 8, default, default]));
        Assert.Equal(default, p[0]);
        Assert.Equal(p[0], p[4]);
        Assert.Equal(Z / 32768, p[3] - p[1]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void ReversedFaceUsesItsOwnSkinnedNormals(int sign)
    {
        var model = Mesh([default, X, Y, default, X, Y], [new(0, 1, 2), new(4, 3, 5)]);
        var map = PmxPanelMap.Bind(model, Single, backFaces: new Dictionary<int, int> { [0] = 1 });
        var p = Positions(model);
        var tilted = Vector3.Normalize(Z + X);
        Vector3[] n = [tilted, Z, Z, sign * tilted, sign * Z, sign * Z];
        Assert.True(map.TryApply(p, n, [default, default, .8f * Y + .6f * Z - Y]));
        Assert.Equal(p[..3], p[3..]);
        Assert.True(Vector3.Distance(n[0], Vector3.Normalize(X - .6f * Y + .8f * Z)) < 1e-6f);
        for (int i = 0; i < 3; i++) Assert.Equal(sign * n[i], n[i + 3]);
        Assert.True(Vector3.Distance(-.6f * Y + .8f * Z, n[1]) < 1e-6f);
    }

    [Fact]
    public void SharedNodePreservesRightAngleAndDuplicateFacesDoNotBiasTheBend()
    {
        var root = Vector3.Normalize(Z + Y);
        var side = Vector3.Normalize(Z - Y);
        Vector3[] Run(bool reverse)
        {
            var model = Mesh([default, X, Y, X, default, -Y, default, X, Y],
                reverse ? [new(0, 1, 2), new(3, 4, 5), new(6, 8, 7)] : [new(0, 1, 2), new(3, 4, 5)]);
            var map = PmxPanelMap.Bind(model, Pair, true,
                backFaces: reverse ? new Dictionary<int, int> { [0] = 2 } : null);
            Vector3[] n = [root, root, Z, side, side, Z, -root, -root, -Z];
            Assert.True(map.TryApply(Positions(model), n, [default, default, Z / 2, default]));
            Assert.True(Math.Abs(Vector3.Dot(n[0], n[4])) < 1e-6f);
            var expected = Vector3.Transform(root, Quaternion.CreateFromAxisAngle(X, MathF.Atan(.5f) / 2));
            Assert.True(Vector3.Distance(expected, n[0]) < 1e-6f);
            return n[..6];
        }
        Assert.Equal(Run(false), Run(true));
    }

    [Fact]
    public void DegenerateFacesRetainValidNormalsOrFollowTheirValidNeighbor()
    {
        var model = Mesh([default, X, Y, X * 2], [new(0, 1, 2), new(0, 1, 3), new(1, 1, 1)]);
        var map = PmxPanelMap.Bind(model, new("sheet", [0, 1, 2], [2, 3]));
        Vector3[] n = [Z, Z, Z, X];
        Assert.True(map.TryApply(Positions(model), n, [default, default, Z / 2, X]));
        Assert.Equal(X, n[3]);
        Assert.All(n[..3], v => Assert.True(Vector3.Distance(v, Vector3.Normalize(Z - Y / 2)) < 1e-6f));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(-1, false)]
    public void ReopenedFaceMustAgreeWithItsRetainedNormals(int direction, bool accepted)
    {
        var model = Mesh([default, X, 2 * X], [new(0, 1, 2)]);
        var map = PmxPanelMap.Bind(model, Single);
        var p = Positions(model);
        Vector3[] n = [Z, Z, Z];
        var offset = direction == 0 ? X / 8 : direction * Y / 8;
        Assert.Equal(accepted, map.TryApply(p, n, [default, default, offset]));
        Assert.Equal([default, X, accepted ? 2 * X + offset : 2 * X], p);
        Assert.Equal([Z, Z, Z], n);
    }

    [Fact]
    public void SoftBodyOwnershipPinsSharedVerticesAndPreservesTheirNormals()
    {
        var fixture = PmxSoftBodyTests.MaterialFixture();
        var model = Mesh(Positions(fixture), [new(4, 5, 2), new(4, 5, 6)], softBodies: fixture.SoftBodies);
        var map = PmxPanelMap.Bind(model, new("sheet", [0, 1], [2, 4, 5, 6]));
        var p = Positions(model);
        var n = Enumerable.Repeat(-Z, p.Length).ToArray();
        var original = p.ToArray();
        Assert.True(map.TryApply(p, n, [Z / 8, Z, Z, Z]));
        Assert.Equal(original[2] + Z / 8, p[2]);
        Assert.NotEqual(-Z, n[2]);
        Assert.Equal(original[4..], p[4..]);
        Assert.Equal([-Z, -Z, -Z], n[4..]);
    }

    [Fact]
    public void AttachedEdgeIsFixedAndTransitionUsesBindDistance()
    {
        var model = Mesh([default, X, Y / 4, -Y], [new(0, 1, 2), new(1, 0, 3)]);
        var map = PmxPanelMap.Bind(model, Single);
        Assert.Equal([0d, 0d, .15625], map.Weights);
        Assert.Equal(-1, map.SourceToNode[3]);
        var p = Positions(model);
        p[2] = Y;
        Vector3[] n = [Z, Z, Z, Z];
        Assert.True(map.TryApply(p, n, [X, X, Z]));
        Assert.Equal([default, X, Y + .15625f * Z, -Y], p);
        Assert.Equal(Z, n[3]);
    }

    [Fact]
    public void UnsafeAdjacentLightingRejectsTheWholeUpdate()
    {
        var model = Mesh([default, X, Y, -X, Z], [new(0, 1, 2), new(0, 3, 4)]);
        var map = PmxPanelMap.Bind(model, Single);
        var p = Positions(model);
        // The opposite neighbor is lit by a grazing authored normal at the shared vertex.
        var grazing = Vector3.Normalize(Z + Y / 8);
        Vector3[] n = [grazing, Z, Z, Y, Y];
        Assert.False(map.TryApply(p, n, [default, default, Z / 2]));
        Assert.Equal(Positions(model), p);
        Assert.Equal(grazing, n[0]);
    }

    [Fact]
    public void RigidPatchRotationWouldFlipItsNeighborAndWholeMeshRotationWouldDarkenATinyFace()
    {
        float u = MathF.BitIncrement(1) - 1;
        var model = Mesh([default, X, Y, new(.9375f, .5f, 0), new(1, 1, 0),
            new(1 + u, 1 + 4 * u, 0), new(1 + u, 1 + 5 * u, 0)],
            [new(0, 1, 2), new(1, 0, 3), new(4, 5, 6)]);
        static Vector3 Turn(Vector3 p) => new((float)(.6 * p.X - .8 * p.Y), (float)(.8 * p.X + .6 * p.Y), 0);
        static float Area(Vector3 a, Vector3 b, Vector3 c) => Vector3.Cross(b - a, c - a).Z;
        var p = Positions(model);
        Assert.True(Area(X, default, p[3]) * Area(Turn(X), default, p[3]) < 0);
        Assert.True(Area(p[4], p[5], p[6]) > 0);
        Assert.True(Area(Turn(p[4]), Turn(p[5]), Turn(p[6])) < 0);

        var map = PmxPanelMap.Bind(model, Single);
        var n = Enumerable.Repeat(Z, p.Length).ToArray();
        n[3] = -Z;
        Assert.True(map.TryApply(p, n, [default, Turn(X) - X, Turn(Y) - Y]));
        Assert.Equal(X, p[1]);
        Assert.Equal(Turn(Y), p[2]);
        Assert.Equal(Positions(model)[3..], p[3..]);
        Assert.Equal([-Z, Z, Z, Z], n[3..]);
    }

    [Fact]
    public void InvalidInputsNeverLeavePartialCorrections()
    {
        var model = Sheet();
        Assert.Throws<ArgumentException>(() => PmxPanelMap.Bind(model, Single, openVertices: [3]));
        Assert.Throws<ArgumentException>(() => PmxPanelMap.Bind(model, Single, backFaces: new Dictionary<int, int> { [0] = 1 }));
        var map = PmxPanelMap.Bind(model, Single);
        var p = Positions(model);
        var n = Enumerable.Repeat(Z, 6).ToArray();
        Assert.Throws<ArgumentException>(() => map.TryApply(p, n, []));
        Assert.Throws<ArgumentException>(() => map.TryApply(p, p, new Vector3[3]));
        Assert.False(map.TryApply(p, n, [Z, default, new(float.NaN)]));
        Assert.False(map.TryApply(p, n, [default, default, -2 * Y]));
        Assert.False(map.TryApply(p, n, [default, default, -Y]));
        Assert.Equal(Positions(model), p);
        Assert.All(n, v => Assert.Equal(Z, v));
    }
}
