// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Reflection;
using Yukiori.Core;
using Yukiori.Rendering.D3D12;
using Yukiori.Rendering.D3D12.ModernV2;
using Yukiori.Rendering.D3D12.ModernV2.Passes;
using Xunit;

namespace Mda.Integration.Tests;

/// <summary>
/// Pure CPU regression tests for:
/// 1) Per-material UV-island texture alpha classification on shared RGBA atlases
///    (opaque islands stay opaque without triggering CPU skinning materialization;
///    sheer, cutout, uniform subtle glass, interior holes, UV1 SubTexture, and UV morphs stay accurate).
/// 2) Prewarm coverage of the new MSAA SSAO / DepthRim shader variants.
/// </summary>
public sealed class ModernV2AtlasAlphaAndOitOrderTests
{
    private static SceneCamera DefaultCamera() =>
        new(new(0f, 0f, -5f), Vector3.Zero, Vector3.UnitY, 4f, 0.1f, 50f, VerticalFovDegrees: 42f, LeftHanded: true);

    private static SceneTexture CreateSplitHalfAtlas(byte leftAlpha = 255, byte rightAlpha = 128, int size = 64)
    {
        var rgba = new byte[size * size * 4];
        int half = size / 2;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                int o = (y * size + x) * 4;
                rgba[o + 0] = 220;
                rgba[o + 1] = 210;
                rgba[o + 2] = 200;
                rgba[o + 3] = x < half ? leftAlpha : rightAlpha;
            }
        }
        return new SceneTexture("shared-atlas", size, size, rgba);
    }

    private static void AppendQuad(
        List<SceneVertex> verts,
        List<uint> indices,
        float x0, float y0, float x1, float y1, float z,
        Vector2 uv00, Vector2 uv10, Vector2 uv11, Vector2 uv01)
    {
        uint b = (uint)verts.Count;
        verts.Add(new(new(x0, y0, z), -Vector3.UnitZ, uv00));
        verts.Add(new(new(x1, y0, z), -Vector3.UnitZ, uv10));
        verts.Add(new(new(x1, y1, z), -Vector3.UnitZ, uv11));
        verts.Add(new(new(x0, y1, z), -Vector3.UnitZ, uv01));
        indices.AddRange([b, b + 2, b + 1, b, b + 3, b + 2]);
    }

    [Fact]
    public void SharedAtlasOpaqueUvIslandStaysOpaqueEvenOnIslandSeamWhileSheerIslandRoutesToTranslucent()
    {
        // Shared RGBA atlas: left half [0..0.5) is 100% opaque (255), right half [0.5..1] is translucent (128).
        var atlas = CreateSplitHalfAtlas(leftAlpha: 255, rightAlpha: 128, size: 64);
        var verts = new List<SceneVertex>();
        var indices = new List<uint>();

        // Material 0 ("Body"): vertices touch the exact u = 0.5 shared atlas seam.
        AppendQuad(verts, indices, -1f, -1f, 0f, 1f, 0f, new(0f, 0f), new(0.5f, 0f), new(0.5f, 1f), new(0f, 1f));
        // Material 1 ("Ribbon"): sits on the right sheer UV island [0.5, 1.0].
        AppendQuad(verts, indices, 0f, -1f, 1f, 1f, 0f, new(0.5f, 0f), new(1f, 0f), new(1f, 1f), new(0.5f, 1f));

        var mats = new[]
        {
            new SceneMaterial("Body", 0, 6, Vector4.One, Vector3.Zero, Vector3.Zero, 8f, DiffuseTexture: 0, AlphaCutoff: 0f),
            new SceneMaterial("Ribbon", 6, 6, Vector4.One, Vector3.Zero, Vector3.Zero, 8f, DiffuseTexture: 0, AlphaCutoff: 0f),
        };
        var bindings = new[]
        {
            new OriginalStyleMaterialBinding(Vector3.One),
            new OriginalStyleMaterialBinding(Vector3.One),
        };
        var flags = new[]
        {
            new OriginalFrameMaterialFlags(false, false, false) { SemanticRole = MaterialSemanticRole.Body },
            new OriginalFrameMaterialFlags(false, false, false) { SemanticRole = MaterialSemanticRole.Cloth },
        };
        var snap = new SceneSnapshot(verts.ToArray(), indices.ToArray(), mats, [atlas], Matrix4x4.Identity, DefaultCamera(), -Vector3.UnitZ);
        var frame = new OriginalFrameScene(
            new OriginalStyleScene(snap, bindings, new OriginalStyleProfile(Vector3.One, Vector3.Zero, Matrix4x4.Identity, OriginalTextureSampling.LinearWrap)),
            null, null,
            new OriginalFrameOptions(OriginalAlphaBlendMode.Normal, true, true, PipelineMode: RenderPipelineMode.ModernV2),
            flags);

        Assert.Equal(new MaterialSurfaceClassification(IsTranslucent: false, IsAlphaTest: false),
            OriginalStyleHelpers.ClassifyMaterialSurface(frame, 0));
        Assert.Equal(new MaterialSurfaceClassification(IsTranslucent: true, IsAlphaTest: false),
            OriginalStyleHelpers.ClassifyMaterialSurface(frame, 1));
    }

    [Theory]
    [InlineData(1024, 0.5f, 0.5f, 100, 40, OriginalTextureSampling.LinearWrap, true)]
    [InlineData(1024, 0.5f, 0.5f, 101, 40, OriginalTextureSampling.LinearWrap, true)]
    [InlineData(1024, 0.5f, 0.5f, 650, 40, OriginalTextureSampling.LinearWrap, false)]
    [InlineData(2048, 0.5f, 0.5f, 129, 64, OriginalTextureSampling.LinearWrap, true)]
    [InlineData(512, 1f, 1f, 101, 40, OriginalTextureSampling.PointClamp, true)]
    [InlineData(1024, 0.5f, 1f, 101, 40, OriginalTextureSampling.LinearWrap, true)]
    [InlineData(1024, 0.5f, 1f, 384, 768, OriginalTextureSampling.LinearWrap, false)]
    [InlineData(1024, 1f, 0.5f, 768, 384, OriginalTextureSampling.PointWrap, false)]
    [InlineData(1024, 1f, 1f, 768, 768, OriginalTextureSampling.LinearWrap, false)]
    [InlineData(513, -1.25f, 0.5f, 101, 40, OriginalTextureSampling.LinearWrap, true)]
    [InlineData(513, -1.25f, 0.5f, 101, 180, OriginalTextureSampling.LinearWrap, false)]
    public void SharedAtlasClassifiesNarrowStripsByTriangleCoverage(
        int size, float u, float v, int x, int y, OriginalTextureSampling sampling, bool covered)
    {
        AssertAtlasCoverage(size, x, y, sampling, Vector2.Zero, new(u, 0), new(0, v), covered,
            stripWidth: 3, stripHeight: 120);
    }

    [Theory]
    [InlineData(OriginalTextureSampling.PointClamp, 1, 6, true)]
    [InlineData(OriginalTextureSampling.LinearClamp, 1, 6, true)]
    [InlineData(OriginalTextureSampling.LinearClamp, 1, 9, false)]
    [InlineData(OriginalTextureSampling.PointClamp, 1, 8, false)]
    [InlineData(OriginalTextureSampling.PointClamp, 0, 4, true)]
    [InlineData(OriginalTextureSampling.PointClamp, 9, 4, true)]
    public void ClampKeepsCoverageOfTheOriginalTriangle(OriginalTextureSampling sampling, int x, int y, bool covered)
    {
        AssertAtlasCoverage(10, x, y, sampling, new(-1, 0), new(2, 0), new(0.5f, 1), covered);
    }

    [Theory]
    [InlineData(-1f, -0.5f, 0)]
    [InlineData(2f, 1.5f, 9)]
    public void ClampProjectsOutsideTrianglesOntoTheEdgeRow(float baseV, float tipV, int y)
    {
        AssertAtlasCoverage(10, 2, y, OriginalTextureSampling.LinearClamp,
            new(0, baseV), new(1, baseV), new(0.5f, tipV), true);
    }

    [Theory]
    [InlineData(3, 2, true)]
    [InlineData(3, 3, false)]
    public void SubTexelTrianglesSampleTheCrossedRowAndColumn(int x, int y, bool covered)
    {
        AssertAtlasCoverage(10, x, y, OriginalTextureSampling.PointClamp,
            new(0.01f, 0.21f), new(0.99f, 0.21f), new(0.99f, 0.24f), covered);
        AssertAtlasCoverage(10, y, x, OriginalTextureSampling.PointWrap,
            new(0.21f, 0.01f), new(0.21f, 0.99f), new(0.24f, 0.99f), covered);
    }

    [Theory]
    [InlineData(OriginalTextureSampling.LinearClamp, true)]
    [InlineData(OriginalTextureSampling.LinearWrap, true)]
    [InlineData(OriginalTextureSampling.PointClamp, false)]
    [InlineData(OriginalTextureSampling.PointWrap, false)]
    public void SubTexelIslandIncludesOnlyNeighborsWithSamplingWeight(OriginalTextureSampling sampling, bool linear)
    {
        // At (0.203, 0.203) the linear sampler gives column 1 a weight of 0.47.
        Vector2 a = new(0.201f, 0.201f), b = new(0.209f, 0.201f), c = new(0.201f, 0.209f);
        AssertAtlasCoverage(10, 1, 0, sampling, a, b, c, linear, stripHeight: 10);
        AssertAtlasCoverage(10, 2, 1, sampling, a, b, c, linear);
        AssertAtlasCoverage(10, 1, 2, sampling, new(0.2f, 0.2f), new(0.3f, 0.2f), new(0.2f, 0.3f), linear);
        AssertAtlasCoverage(10, 1, 1, sampling, a, b, c, linear);
        AssertAtlasCoverage(10, 3, 2, sampling, a, b, c, false);
        AssertAtlasCoverage(10, 1, 2, sampling, new(0.25f, 0.25f), new(0.26f, 0.25f), new(0.25f, 0.26f), false);
    }

    [Theory]
    [InlineData(OriginalTextureSampling.LinearClamp, false)]
    [InlineData(OriginalTextureSampling.LinearWrap, true)]
    [InlineData(OriginalTextureSampling.PointWrap, false)]
    public void FilterNeighborsUseTheMaterialAddressMode(OriginalTextureSampling sampling, bool crossesEdge)
    {
        AssertAtlasCoverage(10, 9, 9, sampling, new(0.01f, 0.01f), new(0.02f, 0.01f), new(0.01f, 0.02f), crossesEdge);
        AssertAtlasCoverage(10, 0, 0, sampling, new(0.99f, 0.99f), new(0.98f, 0.99f), new(0.99f, 0.98f), crossesEdge);
    }

    [Theory]
    [InlineData(OriginalTextureSampling.PointClamp, 240, true)]
    [InlineData(OriginalTextureSampling.PointWrap, 240, true)]
    [InlineData(OriginalTextureSampling.PointClamp, 255, false)]
    [InlineData(OriginalTextureSampling.PointWrap, 255, false)]
    public void TransparentHoleDoesNotOverridePartialAlphaCoverage(
        OriginalTextureSampling sampling, byte background, bool translucent)
    {
        var rgba = new byte[10 * 10 * 4];
        Array.Fill(rgba, background);
        rgba[3] = 0;
        var verts = new List<SceneVertex>();
        var indices = new List<uint>();
        AppendQuad(verts, indices, -1, -1, 1, 1, 0, Vector2.Zero, Vector2.UnitX, Vector2.One, Vector2.UnitY);
        var material = new SceneMaterial("Cloth", 0, 6, Vector4.One, Vector3.Zero, Vector3.Zero, 8f,
            DiffuseTexture: 0, AlphaCutoff: 0f);
        var scene = new SceneSnapshot(verts.ToArray(), indices.ToArray(), [material],
            [new SceneTexture("hole", 10, 10, rgba)], Matrix4x4.Identity, DefaultCamera(), -Vector3.UnitZ);
        var profile = new OriginalStyleProfile(Vector3.One, Vector3.Zero, Matrix4x4.Identity, sampling);
        var frame = new OriginalFrameScene(new OriginalStyleScene(scene, [new OriginalStyleMaterialBinding(Vector3.One)], profile),
            null, null, new OriginalFrameOptions(OriginalAlphaBlendMode.Normal, true, true, PipelineMode: RenderPipelineMode.ModernV2));
        Assert.Equal(new MaterialSurfaceClassification(translucent, false), OriginalStyleHelpers.ClassifyMaterialSurface(frame, 0));
    }

    private static void AssertAtlasCoverage(int size, int x, int y,
        OriginalTextureSampling sampling, Vector2 a, Vector2 b, Vector2 c, bool covered,
        int stripWidth = 1, int stripHeight = 1)
    {
        var rgba = new byte[size * size * 4];
        Array.Fill(rgba, (byte)255);
        for (int row = y; row < y + stripHeight; row++)
            for (int col = x; col < x + stripWidth; col++)
                rgba[(row * size + col) * 4 + 3] = 128;

        // The second material always maps to the marked texel, even when the first misses it.
        Vector2 offset = new Vector2(x, y) / size;
        SceneVertex[] vertices =
        [
            new(Vector3.Zero, -Vector3.UnitZ, a),
            new(Vector3.UnitX, -Vector3.UnitZ, b),
            new(Vector3.UnitY, -Vector3.UnitZ, c),
            new(Vector3.Zero, -Vector3.UnitZ, offset),
            new(Vector3.UnitX, -Vector3.UnitZ, offset + Vector2.UnitX / size),
            new(Vector3.UnitY, -Vector3.UnitZ, offset + Vector2.UnitY / size),
        ];
        SceneMaterial[] materials =
        [
            new("Cloth", 0, 3, Vector4.One, Vector3.Zero, Vector3.Zero, 8f, DiffuseTexture: 0),
            new("Strip", 3, 3, Vector4.One, Vector3.Zero, Vector3.Zero, 8f, DiffuseTexture: 0),
        ];
        var atlas = new SceneTexture("stripes", size, size, rgba);
        var scene = new SceneSnapshot(vertices, [0, 1, 2, 3, 4, 5], materials, [atlas],
            Matrix4x4.Identity, DefaultCamera(), -Vector3.UnitZ);
        var bindings = Enumerable.Repeat(new OriginalStyleMaterialBinding(Vector3.One), materials.Length).ToArray();
        var profile = new OriginalStyleProfile(Vector3.One, Vector3.Zero, Matrix4x4.Identity, sampling);
        var frame = new OriginalFrameScene(new OriginalStyleScene(scene, bindings, profile), null, null,
            new OriginalFrameOptions(OriginalAlphaBlendMode.Normal, true, true, PipelineMode: RenderPipelineMode.ModernV2));

        Assert.Equal(new MaterialSurfaceClassification(covered, false), OriginalStyleHelpers.ClassifyMaterialSurface(frame, 0));
        Assert.Equal(new MaterialSurfaceClassification(true, false), OriginalStyleHelpers.ClassifyMaterialSurface(frame, 1));
        Assert.Equal(new MaterialSurfaceClassification(covered, false), OriginalStyleHelpers.ClassifyMaterialSurface(frame, 0));
    }

    [Fact]
    public void SharedAtlasRescuesSolidClothMinorFringeWhilePreservingGlassInteriorHolesAndBinaryCutouts()
    {
        const int size = 64;
        const int half = size / 2;
        var rgba = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                int o = (y * size + x) * 4;
                rgba[o + 0] = 255;
                rgba[o + 1] = 255;
                rgba[o + 2] = 255;

                bool right = x >= half;
                bool bottom = y >= half;
                if (!right && !bottom)
                {
                    // Q0 [0..0.5, 0..0.5]: Solid cloth — 1px fringe row (3.1%) at alpha=240, zero < 230 -> MUST stay Opaque.
                    rgba[o + 3] = (y == half - 1) ? (byte)240 : (byte)255;
                }
                else if (right && !bottom)
                {
                    // Q1 [0.5..1, 0..0.5]: Uniform subtle glass — 100% alpha=240 -> MUST stay Translucent.
                    rgba[o + 3] = 240;
                }
                else if (!right && bottom)
                {
                    // Q2 [0..0.5, 0.5..1]: Corners 100% opaque (255), small alpha=100 patch strictly inside interior -> Translucent.
                    bool interiorPatch = x >= 12 && x <= 18 && y >= half + 12 && y <= half + 18;
                    rgba[o + 3] = interiorPatch ? (byte)100 : (byte)255;
                }
                else
                {
                    // Q3 [0.5..1, 0.5..1]: Binary 0/255 cutout -> Translucent when AlphaCutoff==0 under LinearWrap, AlphaTest when cutoff>0.
                    rgba[o + 3] = (x >= half + 16) ? (byte)0 : (byte)255;
                }
            }
        }
        var atlas = new SceneTexture("four-quadrant-atlas", size, size, rgba);
        var verts = new List<SceneVertex>();
        var indices = new List<uint>();
        AppendQuad(verts, indices, -1f, -1f, 0f, 0f, 0f, new(0f, 0f), new(0.5f, 0f), new(0.5f, 0.5f), new(0f, 0.5f));
        AppendQuad(verts, indices, 0f, -1f, 1f, 0f, 0f, new(0.5f, 0f), new(1f, 0f), new(1f, 0.5f), new(0.5f, 0.5f));
        AppendQuad(verts, indices, -1f, 0f, 0f, 1f, 0f, new(0f, 0.5f), new(0.5f, 0.5f), new(0.5f, 1f), new(0f, 1f));
        AppendQuad(verts, indices, 0f, 0f, 1f, 1f, 0f, new(0.5f, 0.5f), new(1f, 0.5f), new(1f, 1f), new(0.5f, 1f));
        AppendQuad(verts, indices, 0f, 0f, 1f, 1f, 0f, new(0.5f, 0.5f), new(1f, 0.5f), new(1f, 1f), new(0.5f, 1f));

        var mats = new[]
        {
            new SceneMaterial("SolidClothFringe", 0, 6, Vector4.One, Vector3.Zero, Vector3.Zero, 8f, DiffuseTexture: 0, AlphaCutoff: 0f),
            new SceneMaterial("UniformGlass240", 6, 6, Vector4.One, Vector3.Zero, Vector3.Zero, 8f, DiffuseTexture: 0, AlphaCutoff: 0f),
            new SceneMaterial("InteriorHole", 12, 6, Vector4.One, Vector3.Zero, Vector3.Zero, 8f, DiffuseTexture: 0, AlphaCutoff: 0f),
            new SceneMaterial("CutoutLinear", 18, 6, Vector4.One, Vector3.Zero, Vector3.Zero, 8f, DiffuseTexture: 0, AlphaCutoff: 0f),
            new SceneMaterial("CutoutAlphaTest", 24, 6, Vector4.One, Vector3.Zero, Vector3.Zero, 8f, DiffuseTexture: 0, AlphaCutoff: 0.5f),
        };
        var bindings = Enumerable.Repeat(new OriginalStyleMaterialBinding(Vector3.One), mats.Length).ToArray();
        var snap = new SceneSnapshot(verts.ToArray(), indices.ToArray(), mats, [atlas], Matrix4x4.Identity, DefaultCamera(), -Vector3.UnitZ);
        var frame = new OriginalFrameScene(
            new OriginalStyleScene(snap, bindings, new OriginalStyleProfile(Vector3.One, Vector3.Zero, Matrix4x4.Identity, OriginalTextureSampling.LinearWrap)),
            null, null,
            new OriginalFrameOptions(OriginalAlphaBlendMode.Normal, true, true, PipelineMode: RenderPipelineMode.ModernV2));

        Assert.Equal(new MaterialSurfaceClassification(IsTranslucent: false, IsAlphaTest: false),
            OriginalStyleHelpers.ClassifyMaterialSurface(frame, 0));
        Assert.Equal(new MaterialSurfaceClassification(IsTranslucent: true, IsAlphaTest: false),
            OriginalStyleHelpers.ClassifyMaterialSurface(frame, 1));
        Assert.Equal(new MaterialSurfaceClassification(IsTranslucent: true, IsAlphaTest: false),
            OriginalStyleHelpers.ClassifyMaterialSurface(frame, 2));
        Assert.Equal(new MaterialSurfaceClassification(IsTranslucent: true, IsAlphaTest: false),
            OriginalStyleHelpers.ClassifyMaterialSurface(frame, 3));
        Assert.Equal(new MaterialSurfaceClassification(IsTranslucent: false, IsAlphaTest: true),
            OriginalStyleHelpers.ClassifyMaterialSurface(frame, 4));
    }

    [Fact]
    public void SharedAtlasSubTextureUv1AndDeferredUvMorphsClassifyAccuratelyWithoutCpuSkinningMaterialization()
    {
        var atlas = CreateSplitHalfAtlas(leftAlpha: 255, rightAlpha: 110, size: 32);
        var opaqueTex = new SceneTexture("opaque", 2, 2, Enumerable.Repeat((byte)255, 16).ToArray());

        var verts = new List<SceneVertex>();
        var indices = new List<uint>();
        // Material 0: diffuse atlas UV0 in opaque left half [0.05..0.45]; later morphed +0.5 in U into translucent half.
        AppendQuad(verts, indices, -1f, -1f, 0f, 1f, 0f, new(0.05f, 0.1f), new(0.45f, 0.1f), new(0.45f, 0.9f), new(0.05f, 0.9f));
        // Material 1: diffuse opaque, SubTexture Multiply sampling shared atlas via UV1 in opaque left half.
        AppendQuad(verts, indices, 0f, -1f, 1f, 1f, 0f, new(0f, 0f), new(1f, 0f), new(1f, 1f), new(0f, 1f));
        // Material 2: diffuse opaque, SubTexture Multiply sampling shared atlas via UV1 in translucent right half.
        AppendQuad(verts, indices, 0f, -1f, 1f, 1f, 0f, new(0f, 0f), new(1f, 0f), new(1f, 1f), new(0f, 1f));

        var addUvVerts = new SceneAdditionalUvVertex[verts.Count];
        for (int i = 0; i < 4; i++)
            addUvVerts[i] = new(new(0.25f, 0.5f, 0f, 0f), default, default, default);
        addUvVerts[4] = new(new(0.05f, 0.1f, 0f, 0f), default, default, default);
        addUvVerts[5] = new(new(0.45f, 0.1f, 0f, 0f), default, default, default);
        addUvVerts[6] = new(new(0.45f, 0.9f, 0f, 0f), default, default, default);
        addUvVerts[7] = new(new(0.05f, 0.9f, 0f, 0f), default, default, default);
        addUvVerts[8] = new(new(0.55f, 0.1f, 0f, 0f), default, default, default);
        addUvVerts[9] = new(new(0.95f, 0.1f, 0f, 0f), default, default, default);
        addUvVerts[10] = new(new(0.95f, 0.9f, 0f, 0f), default, default, default);
        addUvVerts[11] = new(new(0.55f, 0.9f, 0f, 0f), default, default, default);

        var mats = new[]
        {
            new SceneMaterial("MorphTarget", 0, 6, Vector4.One, Vector3.Zero, Vector3.Zero, 8f, DiffuseTexture: 0),
            new SceneMaterial("SubTexOpaqueIsland", 6, 6, Vector4.One, Vector3.Zero, Vector3.Zero, 8f, DiffuseTexture: 1),
            new SceneMaterial("SubTexSheerIsland", 12, 6, Vector4.One, Vector3.Zero, Vector3.Zero, 8f, DiffuseTexture: 1),
        };
        var bindings = new[]
        {
            new OriginalStyleMaterialBinding(Vector3.One),
            new OriginalStyleMaterialBinding(Vector3.One, SphereTexture: 0, SphereMode: OriginalSphereMode.SubTexture) { SubTextureAdditive = false },
            new OriginalStyleMaterialBinding(Vector3.One, SphereTexture: 0, SphereMode: OriginalSphereMode.SubTexture) { SubTextureAdditive = false },
        };

        var restVerts = verts.ToArray();
        var skinBindings = Enumerable.Repeat(new SceneSkinBinding(SceneSkinKind.Bdef1, 0, -1, -1, -1, Vector4.UnitX), restVerts.Length).ToArray();
        var skinModel = new SceneSkinningModel(restVerts, skinBindings, [], boneCount: 1);

        var baseSnap = new SceneSnapshot(restVerts, indices.ToArray(), mats, [atlas, opaqueTex],
            Matrix4x4.Identity, DefaultCamera(), -Vector3.UnitZ, additionalUvs: new SceneAdditionalUvs(1, addUvVerts));

        OriginalFrameScene Wrap(SceneSnapshot snap) => new(
            new OriginalStyleScene(snap, bindings, new OriginalStyleProfile(Vector3.One, Vector3.Zero, Matrix4x4.Identity, OriginalTextureSampling.LinearWrap)),
            null, null,
            new OriginalFrameOptions(OriginalAlphaBlendMode.Normal, true, true, PipelineMode: RenderPipelineMode.ModernV2));

        // 1. Deferred skinning with NO UV morph: must classify accurately and NEVER trigger CPU skinning materialization!
        var staticDeform = new SceneDeformation(skinModel, [Matrix4x4.Identity], [], [], [], morphs: null,
            cpuReference: () => throw new InvalidOperationException("ClassifyMaterialSurface must not materialize CPU skinning."));
        var deferredStatic = Wrap(baseSnap.WithDeferredDeformation(staticDeform));
        Assert.False(OriginalStyleHelpers.ClassifyMaterialSurface(deferredStatic, 0).IsTranslucent);
        Assert.False(OriginalStyleHelpers.ClassifyMaterialSurface(deferredStatic, 1).IsTranslucent);
        Assert.True(OriginalStyleHelpers.ClassifyMaterialSurface(deferredStatic, 2).IsTranslucent);
        Assert.False(staticDeform.IsMaterialized);

        // 2. Deferred skinning WITH a UV morph shifting Material 0 from [0.05..0.45] -> [0.55..0.95] (translucent half):
        // must flip Material 0 to translucent WITHOUT triggering CPU skinning materialization!
        var uvShiftMorph = new SceneMorphDeltas(
            restVerts.Length,
            [0, 1, 2, 3],
            [Vector3.Zero, Vector3.Zero, Vector3.Zero, Vector3.Zero],
            [new(0.5f, 0f), new(0.5f, 0f), new(0.5f, 0f), new(0.5f, 0f)]);
        var morphedDeform = new SceneDeformation(skinModel, [Matrix4x4.Identity], [], [], [], morphs: uvShiftMorph,
            cpuReference: () => throw new InvalidOperationException("UV morph classification must not materialize CPU skinning."));
        var deferredMorphed = Wrap(baseSnap.WithDeferredDeformation(morphedDeform));
        Assert.True(OriginalStyleHelpers.ClassifyMaterialSurface(deferredMorphed, 0).IsTranslucent);
        Assert.False(OriginalStyleHelpers.ClassifyMaterialSurface(deferredMorphed, 1).IsTranslucent);
        Assert.True(OriginalStyleHelpers.ClassifyMaterialSurface(deferredMorphed, 2).IsTranslucent);
        Assert.False(morphedDeform.IsMaterialized);
    }

    [Fact]
    public void CorePrewarmRequestsIncludeMsaaSsaoAndDepthRimShaders()
    {
        var requests = ModernV2ShaderLibrary.GetCorePrewarmRequests();
        Assert.Contains(requests, r =>
            r.SourceName == "ModernV2/PostSsaoGtao.hlsl"
            && r.EntryPoint == "PSSsaoRaw"
            && r.Defines is { } d && d.TryGetValue("MDA_V2_SSAO_MSAA", out var v) && v == "1");
        Assert.Contains(requests, r =>
            r.SourceName == "ModernV2/PostSsaoGtao.hlsl"
            && r.EntryPoint == "PSSsaoBilateralComposite"
            && r.Defines is { } d && d.TryGetValue("MDA_V2_SSAO_MSAA", out var v) && v == "1");
        Assert.Contains(requests, r =>
            r.SourceName == "ModernV2/PostDepthRim.hlsl"
            && r.EntryPoint == "PSDepthRim"
            && r.Defines is { } d && d.TryGetValue("MDA_V2_DEPTH_RIM_MSAA", out var v) && v == "1");
    }
}

/// <summary>
/// GPU regression tests verifying:
/// 1) Shared atlas opaque UV island keeps SceneDepth, PreOutline, and ContactShadow while sheer UV island routes to GPU OIT.
/// 2) Foreground translucent layers occluding behind-character silhouettes / creases do NOT bleed DepthRim white lines or SSAO
///    in 1x, MSAA 4x, or split-external render graph paths.
/// </summary>
[Collection(RayGiTimingEnvironmentCollection.Name)]
[Trait("Category", "Gpu")]
public sealed class ModernV2AtlasAlphaAndOitOrderGpuTests
{
    private static ModernV2GeometryPasses.GpuOitTelemetry ReadTelemetry(D3D12FrameSession session)
    {
        var rendererField = typeof(D3D12FrameSession).GetField("renderer", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var frameRenderer = rendererField.GetValue(session)!;
        var tryGetV2 = frameRenderer.GetType().GetMethod("TryGetModernV2Renderer", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var v2 = (ModernV2Renderer)tryGetV2.Invoke(frameRenderer, null)!;
        return v2.LastGpuOitTelemetry;
    }

    private static SceneTexture CreateSplitAtlas(byte leftAlpha = 255, byte rightAlpha = 115, int size = 64)
    {
        var rgba = new byte[size * size * 4];
        int half = size / 2;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                int o = (y * size + x) * 4;
                rgba[o + 0] = x < half ? (byte)205 : (byte)90;
                rgba[o + 1] = x < half ? (byte)200 : (byte)150;
                rgba[o + 2] = x < half ? (byte)210 : (byte)230;
                rgba[o + 3] = x < half ? leftAlpha : rightAlpha;
            }
        }
        return new SceneTexture("shared-character-atlas", size, size, rgba);
    }

    private static void AddQuad(
        List<SceneVertex> verts,
        List<uint> indices,
        Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3,
        Vector3 normal,
        Vector2 uv0, Vector2 uv1, Vector2 uv2, Vector2 uv3)
    {
        uint b = (uint)verts.Count;
        verts.Add(new(p0, normal, uv0));
        verts.Add(new(p1, normal, uv1));
        verts.Add(new(p2, normal, uv2));
        verts.Add(new(p3, normal, uv3));
        indices.AddRange([b, b + 2, b + 1, b, b + 3, b + 2]);
    }

    private static void AddBox(
        List<SceneVertex> verts,
        List<uint> indices,
        float x0, float y0, float z0,
        float x1, float y1, float z1,
        Vector2 uvMin, Vector2 uvMax)
    {
        // 8 shared vertices with smooth outward diagonal normals so SmoothNormalPreOutline expands cleanly around all 4 silhouette edges.
        uint b = (uint)verts.Count;
        Vector2 uv00 = new(uvMin.X, uvMax.Y);
        Vector2 uv10 = new(uvMax.X, uvMax.Y);
        Vector2 uv11 = new(uvMax.X, uvMin.Y);
        Vector2 uv01 = new(uvMin.X, uvMin.Y);
        verts.Add(new(new(x0, y0, z0), Vector3.Normalize(new(-1f, -1f, -1f)), uv00)); // 0: LBF
        verts.Add(new(new(x1, y0, z0), Vector3.Normalize(new( 1f, -1f, -1f)), uv10)); // 1: RBF
        verts.Add(new(new(x1, y1, z0), Vector3.Normalize(new( 1f,  1f, -1f)), uv11)); // 2: RTF
        verts.Add(new(new(x0, y1, z0), Vector3.Normalize(new(-1f,  1f, -1f)), uv01)); // 3: LTF
        verts.Add(new(new(x0, y0, z1), Vector3.Normalize(new(-1f, -1f,  1f)), uv00)); // 4: LBB
        verts.Add(new(new(x1, y0, z1), Vector3.Normalize(new( 1f, -1f,  1f)), uv10)); // 5: RBB
        verts.Add(new(new(x1, y1, z1), Vector3.Normalize(new( 1f,  1f,  1f)), uv11)); // 6: RTB
        verts.Add(new(new(x0, y1, z1), Vector3.Normalize(new(-1f,  1f,  1f)), uv01)); // 7: LTB

        void Face(uint i0, uint i1, uint i2, uint i3) => indices.AddRange([b + i0, b + i2, b + i1, b + i0, b + i3, b + i2]);
        Face(0, 1, 2, 3); // Front (-Z)
        Face(5, 4, 7, 6); // Back (+Z)
        Face(4, 0, 3, 7); // Left (-X)
        Face(1, 5, 6, 2); // Right (+X)
        Face(3, 2, 6, 7); // Top (+Y)
        Face(4, 5, 1, 0); // Bottom (-Y)
    }

    [Theory]
    [InlineData(OriginalTextureSampling.LinearClamp)]
    [InlineData(OriginalTextureSampling.LinearWrap)]
    public void MinifiedStageAtlasKeepsOpaqueAlphaAndFilteredColor(OriginalTextureSampling sampling)
    {
        // The vertical footprint spans several rows per pixel. At u=30/64 the base
        // sample is solid, but coarser mips blend in the right island's color and alpha.
        var atlas = CreateSplitAtlas(rightAlpha: 128);
        var verts = new List<SceneVertex>();
        var indices = new List<uint>();
        void Island(float x, float u) => AddQuad(verts, indices,
            new(x - 0.2f, -0.2f, 0), new(x + 0.2f, -0.2f, 0),
            new(x + 0.2f, 0.2f, 0), new(x - 0.2f, 0.2f, 0), -Vector3.UnitZ,
            new(u, 1), new(u, 1), new(u, 0), new(u, 0));
        Island(-0.5f, 30f / 64);
        Island(0.5f, 0.75f);
        var wall = new SceneMaterial("Wall", 0, 6, Vector4.One, Vector3.Zero, Vector3.Zero, 8f,
            DiffuseTexture: 0, AlphaCutoff: 0);
        var camera = new SceneCamera(new(0, 0, -5), Vector3.Zero, Vector3.UnitY, 4, 0.1f, 50, LeftHanded: true);
        var scene = new SceneSnapshot(verts.ToArray(), indices.ToArray(), [wall, wall with { StartIndex = 6 }],
            [atlas], Matrix4x4.Identity, camera, -Vector3.UnitZ);
        var binding = new OriginalStyleMaterialBinding(Vector3.One, DoubleSided: true);
        var surface = new OriginalStyleScene(scene, [binding, binding],
            new OriginalStyleProfile(Vector3.One, Vector3.Zero, Matrix4x4.Identity, sampling));
        OriginalFrameScene Frame(bool mips)
        {
            var flags = new OriginalFrameMaterialFlags(false, false, false)
                { SemanticRole = MaterialSemanticRole.Stage, UseMipmaps = mips };
            return new(surface, null, null,
                new OriginalFrameOptions(OriginalAlphaBlendMode.Normal, true, true, BackgroundColor: Vector4.Zero,
                    PipelineMode: RenderPipelineMode.ModernV2), [flags, flags]);
        }

        using var session = new D3D12FrameSession();
        var original = session.Capture(Frame(false), 64, 64);
        var minified = session.Capture(Frame(true), 64, 64);
        Assert.Empty(session.LastDebugMessages);
        const int left = (32 * 64 + 24) * 4;
        const int right = (32 * 64 + 40) * 4;
        Assert.Equal(255, original.Rgba[left + 3]);
        Assert.Equal(128, minified.Rgba[right + 3]);
        Assert.True(minified.Rgba[left] < original.Rgba[left], "Mipmapped red must still include the darker neighbor.");
        Assert.Equal(255, minified.Rgba[left + 3]);
    }

    [Fact]
    public void SharedAtlasOpaqueUvIslandPreservesOutlineSceneDepthAndContactShadowWhileSheerIslandUsesOit()
    {
        var cam = new SceneCamera(new(0f, 0.35f, -5.0f), new(0f, 0f, 0f), Vector3.UnitY, 4f, 0.1f, 40f, VerticalFovDegrees: 40f, LeftHanded: true);
        // Light from upper-right-front so an opaque boot/pillar in front of the wall casts a clear contact shadow onto the wall to its left.
        var lightDir = Vector3.Normalize(new Vector3(0.55f, 0.25f, -0.79f));
        var atlas = CreateSplitAtlas(leftAlpha: 255, rightAlpha: 115, size: 64);

        var verts = new List<SceneVertex>();
        var indices = new List<uint>();

        // 0: Closed 3D Opaque Character Boot/Body box on shared atlas LEFT (opaque) UV island [0.02..0.48].
        //    Placed at z in [-0.30..-0.14] in front of ReceiverWall (z = 0.0) so SmoothNormalPreOutline expands cleanly
        //    in front of the wall AND its solid SceneDepth casts a crisp ContactShadow onto the wall!
        int bootStart = indices.Count;
        AddBox(verts, indices, -0.45f, -0.75f, -0.30f, 0.15f, 0.75f, -0.14f, new(0.02f, 0.02f), new(0.48f, 0.98f));
        int bootCount = indices.Count - bootStart;

        // 1 & 2: Two crossing Sheer Ribbons on shared atlas RIGHT (translucent) UV island [0.52..0.98] so exact GPU OIT activates,
        //        offset to the right so OpaqueBoot + ContactShadow + Outline + Sheer OIT are all cleanly inspectable.
        int sheerAStart = indices.Count;
        AddQuad(verts, indices,
            new(0.55f, -0.75f, -0.15f), new(1.15f, -0.75f, -0.35f),
            new(1.15f,  0.75f, -0.35f), new(0.55f,  0.75f, -0.15f),
            -Vector3.UnitZ,
            new(0.52f, 0.98f), new(0.98f, 0.98f), new(0.98f, 0.02f), new(0.52f, 0.02f));
        int sheerBStart = indices.Count;
        AddQuad(verts, indices,
            new(0.55f, -0.75f, -0.35f), new(1.15f, -0.75f, -0.15f),
            new(1.15f,  0.75f, -0.15f), new(0.55f,  0.75f, -0.35f),
            -Vector3.UnitZ,
            new(0.52f, 0.98f), new(0.98f, 0.98f), new(0.98f, 0.02f), new(0.52f, 0.02f));

        // 3: Opaque Receiver Wall/Floor right behind the boot (z = 0.0) — receives ContactShadow ONLY if boot writes SceneDepth!
        int wallStart = indices.Count;
        AddQuad(verts, indices,
            new(-2.2f, -1.6f, 0.0f), new(2.2f, -1.6f, 0.0f),
            new(2.2f,  1.6f, 0.0f), new(-2.2f,  1.6f, 0.0f),
            -Vector3.UnitZ,
            new(0.05f, 0.95f), new(0.45f, 0.95f), new(0.45f, 0.05f), new(0.05f, 0.05f));

        var mats = new[]
        {
            new SceneMaterial("OpaqueBoot", bootStart, bootCount, Vector4.One, Vector3.Zero, new(0.15f), 8f, DiffuseTexture: 0, AlphaCutoff: 0f),
            new SceneMaterial("SheerRibbonA", sheerAStart, 6, Vector4.One, Vector3.Zero, new(0.15f), 8f, DiffuseTexture: 0, AlphaCutoff: 0f),
            new SceneMaterial("SheerRibbonB", sheerBStart, 6, Vector4.One, Vector3.Zero, new(0.15f), 8f, DiffuseTexture: 0, AlphaCutoff: 0f),
            new SceneMaterial("ReceiverWall", wallStart, 6, new(0.85f, 0.85f, 0.85f, 1f), Vector3.Zero, new(0.15f), 8f, DiffuseTexture: 0, AlphaCutoff: 0f),
        };
        var bindings = new[]
        {
            new OriginalStyleMaterialBinding(new(0.75f, 0.72f, 0.76f), DoubleSided: false),
            new OriginalStyleMaterialBinding(new(0.45f, 0.70f, 0.95f), DoubleSided: true),
            new OriginalStyleMaterialBinding(new(0.95f, 0.55f, 0.70f), DoubleSided: true),
            new OriginalStyleMaterialBinding(new(0.82f, 0.82f, 0.82f), DoubleSided: true),
        };
        var flags = new[]
        {
            new OriginalFrameMaterialFlags(false, false, false)
            {
                SemanticRole = MaterialSemanticRole.Cloth,
                OutlineWidthScale = 1f,
                CharacterOutlineStyle = new CharacterOutlineStyle(0.18f, new Vector4(0.02f, 0.02f, 0.05f, 1f), true),
            },
            new OriginalFrameMaterialFlags(false, false, false)
            {
                SemanticRole = MaterialSemanticRole.Cloth,
                OutlineWidthScale = 1f,
                CharacterOutlineStyle = new CharacterOutlineStyle(0.18f, new Vector4(0.02f, 0.02f, 0.05f, 1f), true),
            },
            new OriginalFrameMaterialFlags(false, false, false)
            {
                SemanticRole = MaterialSemanticRole.Cloth,
                OutlineWidthScale = 1f,
                CharacterOutlineStyle = new CharacterOutlineStyle(0.18f, new Vector4(0.02f, 0.02f, 0.05f, 1f), true),
            },
            new OriginalFrameMaterialFlags(false, false, false) { SemanticRole = MaterialSemanticRole.Stage, OutlineWidthScale = 0f },
        };

        var vertsArr = verts.ToArray();
        var indicesArr = indices.ToArray();
        var oVerts = vertsArr.Select(v => new OriginalOutlineVertex(v.Position, v.Normal, OriginalOutlineVertexMode.Expand, 1f, 0)).ToArray();
        var oMats = new[]
        {
            new OriginalOutlineMaterial(2.2f, new(0.02f, 0.02f, 0.02f, 1f), DrawEnabled: true),
            new OriginalOutlineMaterial(2.2f, new(0.02f, 0.02f, 0.02f, 1f), DrawEnabled: true),
            new OriginalOutlineMaterial(2.2f, new(0.02f, 0.02f, 0.02f, 1f), DrawEnabled: true),
            new OriginalOutlineMaterial(0f, new(0f, 0f, 0f, 0f), DrawEnabled: false),
        };
        var outlineData = new OriginalOutlineData(oVerts, oMats);
        var outlineOpts = new OriginalOutlineOptions(new(0f, 0f, 0f, 1f), Matrix4x4.Identity, cam.Eye, 40f, 1.5f, Eligible: true);
        var snap = new SceneSnapshot(vertsArr, indicesArr, mats, [atlas], Matrix4x4.Identity, cam, lightDir)
            .WithSmoothNormals(SmoothNormalBaker.Bake(vertsArr, indicesArr));

        OriginalFrameScene BuildFrame(bool enableOutline, bool enableContactShadow) => new(
            new OriginalStyleScene(snap, bindings, new OriginalStyleProfile(Vector3.One, Vector3.Zero, Matrix4x4.Identity, OriginalTextureSampling.LinearWrap)),
            enableOutline ? outlineData : null,
            enableOutline ? outlineOpts : null,
            new OriginalFrameOptions(OriginalAlphaBlendMode.Normal, true, false,
                BackgroundColor: new(0.05f, 0.05f, 0.06f, 1f),
                Antialiasing: FrameAntialiasing.Off,
                PipelineMode: RenderPipelineMode.ModernV2)
            {
                ModernV2 = new ModernV2Options(
                    ModernV2ToneMappingMode.None,
                    Shadow: new ModernV2ShadowOptions(
                        EnablePerCharacterShadow: false, EnableSceneCsm: false,
                        EnableContactShadow: enableContactShadow,
                        ContactShadowStrength: 0.85f, ContactShadowLength: 0.65f),
                    Features: new ModernV2FeatureOptions(
                        EnableSmoothNormalOutline: enableOutline,
                        EnableSemanticMaskedSsao: false,
                        EnableSemanticMaskedDepthRim: false)),
            }, flags);

        // 1. Verify SceneAnalyzer routes OpaqueBoot to OpaqueDraws + OutlineDraws, and ONLY SheerRibbon to TranslucentDraws.
        using (var runtime = new D3D12GpuRuntime())
        using (var cache = new D3D12GpuCache(runtime))
        using (var bindless = new ModernV2Bindless(runtime))
        using (var textures = new ModernV2TextureManager(runtime))
        {
            var analyzer = new ModernV2SceneAnalyzer(cache, textures);
            var ctx = runtime.Begin();
            try
            {
                bindless.BeginFrame();
                var f = BuildFrame(enableOutline: true, enableContactShadow: true);
                var prepared = analyzer.Prepare(ctx, f, f.Options!.ModernV2!, bindless, 160, 120, null, null, null);
                Assert.Contains(0, prepared.OpaqueDraws);
                Assert.Contains(3, prepared.OpaqueDraws);
                Assert.DoesNotContain(0, prepared.TranslucentDraws);
                Assert.Contains(1, prepared.TranslucentDraws);
                Assert.Contains(2, prepared.TranslucentDraws);
                Assert.Contains(0, prepared.OutlineDraws);
                Assert.DoesNotContain(1, prepared.OutlineDraws);
                Assert.DoesNotContain(2, prepared.OutlineDraws);
            }
            finally { runtime.Abort(); }
        }

        // 2. Render on GPU and verify: (a) SheerRibbon uses OIT while OpaqueBoot does NOT; (b) OpaqueBoot renders outline;
        //    (c) OpaqueBoot writes SceneDepth and casts a measurable ContactShadow onto the receiver wall!
        const int W = 160, H = 120;
        using var session = new D3D12FrameSession();
        var baseImg = session.Capture(BuildFrame(enableOutline: false, enableContactShadow: false), W, H);
        Assert.Empty(session.LastDebugMessages);
        var oitTele = ReadTelemetry(session);
        Assert.True(oitTele.MaxPrimaryFragments > 0u, "SheerRibbon on translucent atlas island must still execute GPU OIT.");
        // SheerRibbonA + SheerRibbonB occupy ~2 * 10% of 160x120 (~4000 frags); if OpaqueBoot + ReceiverWall leaked into OIT it would exceed ~15000.
        Assert.True(oitTele.MaxPrimaryFragments < 9000u,
            $"Opaque atlas materials must not flood GPU OIT (fragments={oitTele.MaxPrimaryFragments}).");

        var outlineImg = session.Capture(BuildFrame(enableOutline: true, enableContactShadow: false), W, H);
        Assert.Empty(session.LastDebugMessages);
        int outlineDiffPixels = 0;
        for (int y = 10; y < H - 10; y++)
        {
            for (int x = 20; x < 105; x++)
            {
                int o = (y * W + x) * 4;
                if (baseImg.Rgba[o] - outlineImg.Rgba[o] >= 20)
                    outlineDiffPixels++;
            }
        }
        Assert.True(outlineDiffPixels >= 20,
            $"Expected visible dark PreOutline pixels around OpaqueBoot (count={outlineDiffPixels}).");

        var contactImg = session.Capture(BuildFrame(enableOutline: false, enableContactShadow: true), W, H);
        Assert.Empty(session.LastDebugMessages);
        int maxContactDarkening = 0;
        for (int y = 30; y < H - 30; y++)
        {
            for (int x = 15; x < 105; x++)
            {
                int o = (y * W + x) * 4;
                int drop = baseImg.Rgba[o] - contactImg.Rgba[o];
                if (drop > maxContactDarkening)
                    maxContactDarkening = drop;
            }
        }
        Assert.True(maxContactDarkening >= 15,
            $"Expected OpaqueBoot to write SceneDepth and cast ContactShadow onto receiver wall (maxDrop={maxContactDarkening}).");
    }

    [Theory]
    [InlineData(FrameAntialiasing.Off, 1.0f)]
    [InlineData(FrameAntialiasing.Msaa4X, 1.0f)]
    [InlineData(FrameAntialiasing.Off, 0.75f)]
    public void ForegroundTranslucentLayerDoesNotBleedBehindCharacterDepthRim(FrameAntialiasing aa, float renderScale)
    {
        const int W = 160, H = 120;
        var cam = new SceneCamera(new(0f, 0f, -6f), Vector3.Zero, Vector3.UnitY, 4f, 0.1f, 40f, VerticalFovDegrees: 40f, LeftHanded: true);
        var lightDir = Vector3.Normalize(new Vector3(0.4f, 0.3f, -0.85f));

        var verts = new List<SceneVertex>();
        var indices = new List<uint>();

        // 0: Background Opaque Character (Hair/Body) covering x in [-1.2, 0.0], y in [-1.6, 1.6] at z = +0.5.
        //    Its right silhouette edge sits vertically down screen center x = W/2 against empty sky!
        AddQuad(verts, indices,
            new(-1.2f, -1.6f, 0.5f), new(0.0f, -1.6f, 0.5f),
            new(0.0f,   1.6f, 0.5f), new(-1.2f, 1.6f, 0.5f),
            -Vector3.UnitZ,
            new(0, 1), new(1, 1), new(1, 0), new(0, 0));

        // 1: Foreground Translucent Veil (alpha = 0.90, dark neutral) covering the BOTTOM half y in [-1.6, 0.0]
        //    across x in [-1.8, 1.8] at z = -0.8 (strictly in front of the background character!).
        AddQuad(verts, indices,
            new(-1.8f, -1.6f, -0.8f), new(1.8f, -1.6f, -0.8f),
            new(1.8f,   0.0f, -0.8f), new(-1.8f, 0.0f, -0.8f),
            -Vector3.UnitZ,
            new(0, 1), new(1, 1), new(1, 0), new(0, 0));

        var mats = new[]
        {
            new SceneMaterial("BackHair", 0, 6, new(0.22f, 0.24f, 0.28f, 1.0f), Vector3.Zero, new(0.12f), 8f),
            new SceneMaterial("FrontVeil", 6, 6, new(0.08f, 0.09f, 0.11f, 0.90f), Vector3.Zero, new(0.05f), 8f),
        };
        var bindings = new[]
        {
            new OriginalStyleMaterialBinding(new(0.22f, 0.24f, 0.28f), DoubleSided: true),
            new OriginalStyleMaterialBinding(new(0.08f, 0.09f, 0.11f), DoubleSided: true),
        };
        var flags = new[]
        {
            new OriginalFrameMaterialFlags(false, false, false) { SemanticRole = MaterialSemanticRole.Hair },
            new OriginalFrameMaterialFlags(false, false, false) { SemanticRole = MaterialSemanticRole.Translucent },
        };
        var snap = new SceneSnapshot(verts.ToArray(), indices.ToArray(), mats, [], Matrix4x4.Identity, cam, lightDir);

        OriginalFrameScene BuildFrame(bool enableDepthRim) => new(
            new OriginalStyleScene(snap, bindings), null, null,
            new OriginalFrameOptions(OriginalAlphaBlendMode.Normal, true, false,
                BackgroundColor: new(0.02f, 0.02f, 0.03f, 1f),
                Antialiasing: aa,
                RenderScale: renderScale,
                PipelineMode: RenderPipelineMode.ModernV2)
            {
                ModernV2 = new ModernV2Options(
                    ModernV2ToneMappingMode.None,
                    Shadow: new ModernV2ShadowOptions(EnablePerCharacterShadow: false, EnableSceneCsm: false, EnableContactShadow: false),
                    Features: new ModernV2FeatureOptions(
                        EnableSmoothNormalOutline: false,
                        EnableSemanticMaskedSsao: false,
                        EnableSemanticMaskedDepthRim: enableDepthRim)),
            }, flags);

        using var renderer = new D3D12FrameRenderer();
        var rimOff = renderer.Render(BuildFrame(enableDepthRim: false), W, H);
        Assert.Empty(renderer.LastDebugMessages);

        var rimOn = renderer.Render(BuildFrame(enableDepthRim: true), W, H, new D3D12FrameRenderOptions
        {
            DepthRim = new D3D12DepthRimOptions(Enabled: true, Strength: 1.0f, WidthPixels: 2.5f, DepthThreshold: 0.15f, LightBias: 0.0f, Color: Vector3.One),
        });
        Assert.Empty(renderer.LastDebugMessages);
        Assert.True(renderer.ModernV2Statistics?.SemanticDepthRimActive == true);

        // Scan horizontal slice across silhouette x in [W/2 - 10 .. W/2 + 4] on UNCOVERED top half (y = H/4)
        // vs COVERED bottom half (y = 3*H/4).
        int MaxRowRimDelta(int y)
        {
            int maxDelta = 0;
            for (int x = W / 2 - 10; x <= W / 2 + 4; x++)
            {
                int o = (y * W + x) * 4;
                int dR = rimOn.Rgba[o + 0] - rimOff.Rgba[o + 0];
                int dG = rimOn.Rgba[o + 1] - rimOff.Rgba[o + 1];
                int dB = rimOn.Rgba[o + 2] - rimOff.Rgba[o + 2];
                maxDelta = Math.Max(maxDelta, Math.Max(dR, Math.Max(dG, dB)));
            }
            return maxDelta;
        }

        int uncoveredTopDelta = MaxRowRimDelta(H / 4);
        int coveredBottomDelta = MaxRowRimDelta(3 * H / 4);

        Assert.True(uncoveredTopDelta >= 45,
            $"[{aa}, scale={renderScale}] Expected strong DepthRim on uncovered top silhouette (delta={uncoveredTopDelta}).");
        // With DepthRim BEFORE TranslucentNoDepthWrite, the alpha=0.90 foreground veil attenuates behind-layer rim by (1 - 0.90) = 0.10.
        // If DepthRim ran AFTER OIT, it would stamp the full unattenuated white rim (+90..+180) straight on top of the veil!
        Assert.True(coveredBottomDelta <= 22 && coveredBottomDelta * 3 < uncoveredTopDelta,
            $"[{aa}, scale={renderScale}] Background DepthRim leaked over alpha=0.90 foreground translucent veil: topDelta={uncoveredTopDelta}, bottomDelta={coveredBottomDelta}.");
    }

    [Theory]
    [InlineData(FrameAntialiasing.Off)]
    [InlineData(FrameAntialiasing.Msaa4X)]
    public void ForegroundTranslucentLayerDoesNotReceiveBehindOpaqueCreaseSsao(FrameAntialiasing aa)
    {
        const int W = 160, H = 120;
        var cam = new SceneCamera(new(0f, 0f, -5.5f), Vector3.Zero, Vector3.UnitY, 4f, 0.1f, 40f, VerticalFovDegrees: 42f, LeftHanded: true);
        var lightDir = Vector3.Normalize(new Vector3(0.25f, 0.35f, -0.90f));

        var verts = new List<SceneVertex>();
        var indices = new List<uint>();

        // 0: Background Opaque Recessed Alcove: flat back wall at z=+0.5 flanked by two protruding opaque vertical pillars
        //    (x in [-0.75..-0.14] and [+0.14..+0.75], front face z=-0.35) so screen-space horizon GTAO strongly darkens the
        //    narrow recessed center strip x in [-0.14..+0.14] along the full vertical height y in [-1.5..+1.5].
        AddQuad(verts, indices,
            new(-1.8f, -1.5f, 0.5f), new(1.8f, -1.5f, 0.5f),
            new(1.8f,   1.5f, 0.5f), new(-1.8f, 1.5f, 0.5f),
            -Vector3.UnitZ,
            new(0, 1), new(1, 1), new(1, 0), new(0, 0));
        AddQuad(verts, indices,
            new(-0.75f, -1.5f, -0.35f), new(-0.14f, -1.5f, -0.35f),
            new(-0.14f,  1.5f, -0.35f), new(-0.75f,  1.5f, -0.35f),
            -Vector3.UnitZ,
            new(0, 1), new(1, 1), new(1, 0), new(0, 0));
        AddQuad(verts, indices,
            new(0.14f, -1.5f, -0.35f), new(0.75f, -1.5f, -0.35f),
            new(0.75f,  1.5f, -0.35f), new(0.14f,  1.5f, -0.35f),
            -Vector3.UnitZ,
            new(0, 1), new(1, 1), new(1, 0), new(0, 0));

        // 1: Bright Foreground Translucent Veil (alpha = 0.90) covering ONLY the bottom half y in [-1.5, 0.0] at z = -0.9.
        AddQuad(verts, indices,
            new(-1.9f, -1.5f, -0.9f), new(1.9f, -1.5f, -0.9f),
            new(1.9f,   0.0f, -0.9f), new(-1.9f, 0.0f, -0.9f),
            -Vector3.UnitZ,
            new(0, 1), new(1, 1), new(1, 0), new(0, 0));

        var mats = new[]
        {
            new SceneMaterial("CreaseWall", 0, 18, new(0.60f, 0.60f, 0.62f, 1.0f), Vector3.Zero, new(0.12f), 8f),
            new SceneMaterial("BrightVeil", 18, 6, new(0.62f, 0.62f, 0.65f, 0.90f), Vector3.Zero, new(0.12f), 8f),
        };
        var bindings = new[]
        {
            new OriginalStyleMaterialBinding(new(0.60f, 0.60f, 0.62f), DoubleSided: true),
            new OriginalStyleMaterialBinding(new(0.62f, 0.62f, 0.65f), DoubleSided: true),
        };
        var flags = new[]
        {
            new OriginalFrameMaterialFlags(false, false, false) { SemanticRole = MaterialSemanticRole.Cloth },
            new OriginalFrameMaterialFlags(false, false, false) { SemanticRole = MaterialSemanticRole.Translucent },
        };
        var snap = new SceneSnapshot(verts.ToArray(), indices.ToArray(), mats, [], Matrix4x4.Identity, cam, lightDir);

        OriginalFrameScene BuildFrame(bool enableSsao) => new(
            new OriginalStyleScene(snap, bindings), null, null,
            new OriginalFrameOptions(OriginalAlphaBlendMode.Normal, true, false,
                BackgroundColor: new(0.05f, 0.05f, 0.06f, 1f),
                Antialiasing: aa,
                PipelineMode: RenderPipelineMode.ModernV2)
            {
                ScreenSpaceAo = enableSsao ? new ScreenSpaceAoOptions(Enabled: true, Strength: 0.95f, Radius: 1.4f, SampleCount: 16) : null,
                ModernV2 = new ModernV2Options(
                    ModernV2ToneMappingMode.None,
                    Shadow: new ModernV2ShadowOptions(EnablePerCharacterShadow: false, EnableSceneCsm: false, EnableContactShadow: false),
                    Features: new ModernV2FeatureOptions(
                        EnableSmoothNormalOutline: false,
                        EnableSemanticMaskedSsao: enableSsao,
                        EnableSemanticMaskedDepthRim: false)),
            }, flags);

        using var renderer = new D3D12FrameRenderer();
        var ssaoOff = renderer.Render(BuildFrame(enableSsao: false), W, H);
        Assert.Empty(renderer.LastDebugMessages);

        var ssaoOn = renderer.Render(BuildFrame(enableSsao: true), W, H);
        Assert.Empty(renderer.LastDebugMessages);
        Assert.True(renderer.ModernV2Statistics?.SemanticSsaoActive == true);

        int MaxRowDarkening(int y)
        {
            int maxDrop = 0;
            for (int x = W / 2 - 40; x <= W / 2 + 40; x++)
            {
                int o = (y * W + x) * 4;
                int drop = ssaoOff.Rgba[o] - ssaoOn.Rgba[o];
                if (drop > maxDrop) maxDrop = drop;
            }
            return maxDrop;
        }

        int uncoveredTopDrop = MaxRowDarkening(H / 4);
        int coveredBottomDrop = MaxRowDarkening(3 * H / 4);

        Assert.True(uncoveredTopDrop >= 20,
            $"[{aa}] Expected measurable SSAO crease darkening on uncovered top half (drop={uncoveredTopDrop}).");
        // With SSAO BEFORE TranslucentNoDepthWrite, the alpha=0.90 bright foreground veil attenuates background AO darkening by 0.10.
        Assert.True(coveredBottomDrop <= 14 && coveredBottomDrop * 3 < uncoveredTopDrop,
            $"[{aa}] Background crease SSAO bled over alpha=0.90 foreground translucent veil: topDrop={uncoveredTopDrop}, bottomDrop={coveredBottomDrop}.");
    }
}
