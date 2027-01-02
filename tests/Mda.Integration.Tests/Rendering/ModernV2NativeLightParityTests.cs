// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Yukiori.Core;
using Yukiori.Rendering.D3D12;
using Yukiori.Rendering.D3D12.ModernV2;
using Xunit;

namespace Mda.Integration.Tests;

/// <summary>
/// Verifies PR #49 physical-stage and auto-placed native light parity in RenderPipelineMode.ModernV2:
/// - Contributing-light bit indexing matches SceneLightingSnapshot.ReceiverMask (skipping disabled/black lights).
/// - Area lights expand into 4 Gauss-quadrature samples normalized via SceneLightFalloff.RenderIntensity.
/// - Per-object ReceiverMask isolates character-specific fill lights while StageAndCharacters auto-lights
///   illuminate stylized characters cleanly without crossing exclusive character bounds.
/// </summary>
public sealed class ModernV2NativeLightParityTests
{
    [Fact]
    public void PackContributingNativeLightsMatchesReceiverMaskOrderAndAreaQuadrature()
    {
        var charAId = Guid.NewGuid();
        var stageId = Guid.NewGuid();
        var towardPosZ = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);

        var disabled = new NativeSceneLight(
            Guid.NewGuid(), "Disabled", SceneLightKind.Point, new(0f, 5f, 0f),
            Quaternion.Identity, Vector3.One, Intensity: 1.0f, Range: 10f, Enabled: false);
        var charAFill = new NativeSceneLight(
            Guid.NewGuid(), "CharAFill", SceneLightKind.Directional, Vector3.Zero,
            towardPosZ, new(1f, 0.5f, 0.3f), Intensity: 0.8f,
            Receivers: new SceneLightReceivers(SceneLightReceiverMode.Include, [charAId]));
        var stageArea = new NativeSceneLight(
            Guid.NewGuid(), "CeilingArea", SceneLightKind.Area, new(0f, 8f, -2f),
            towardPosZ, Vector3.One, Intensity: 3.2f, Range: 40f,
            Receivers: new SceneLightReceivers(SceneLightReceiverMode.StageAndCharacters, [stageId]),
            AreaSize: new Vector2(4f, 2f), AimDistance: 20f);

        var snapshot = new SceneLightingSnapshot([disabled, charAFill, stageArea]);
        var gpuLights = new List<ModernV2NativeLightGpu>();

        uint autoCharMask = ModernV2SceneAnalyzer.PackContributingNativeLights(snapshot, gpuLights);

        // 1 directional + 4 area quadrature samples = 5 entries (disabled light skipped).
        Assert.Equal(5, gpuLights.Count);
        // Logical bit 0 = charAFill, bit 1 = stageArea (StageAndCharacters).
        Assert.Equal(0b10u, autoCharMask);
        Assert.Equal(0b01u, snapshot.ReceiverMask(charAId));
        Assert.Equal(0b10u, snapshot.ReceiverMask(stageId));
        Assert.Equal(0u, snapshot.ReceiverMask(Guid.NewGuid()));

        Assert.Equal(0f, gpuLights[0].ConeAndFlags.Z);
        Assert.Equal(0f, gpuLights[0].ConeAndFlags.W);

        float expectedTotal = SceneLightFalloff.RenderIntensity(stageArea);
        float expectedPerSample = expectedTotal / 4f;
        for (int s = 1; s < 5; s++)
        {
            Assert.Equal(3f, gpuLights[s].PositionAndKind.W);
            Assert.Equal(1f, gpuLights[s].ConeAndFlags.Z);
            Assert.Equal(1f, gpuLights[s].ConeAndFlags.W);
            Assert.InRange(MathF.Abs(gpuLights[s].ColorAndIntensity.W - expectedPerSample), 0f, 1e-4f);
        }
    }

    [Fact]
    [Trait("Category", "Gpu")]
    public void ModernV2RespectsPerObjectReceiverMasksAndStageAndCharactersAreaLights()
    {
        using var renderer = new D3D12FrameRenderer();
        var cam = new SceneCamera(new(0f, 0f, -6f), Vector3.Zero, Vector3.UnitY, 5f, 0.1f, 40f, VerticalFovDegrees: 40f, LeftHanded: true);

        var verts = new SceneVertex[]
        {
            new(new(-1.8f, -1.0f, 0f), -Vector3.UnitZ, new(0, 1)),
            new(new(-0.2f, -1.0f, 0f), -Vector3.UnitZ, new(1, 1)),
            new(new(-0.2f,  1.0f, 0f), -Vector3.UnitZ, new(1, 0)),
            new(new(-1.8f,  1.0f, 0f), -Vector3.UnitZ, new(0, 0)),

            new(new( 0.2f, -1.0f, 0f), -Vector3.UnitZ, new(0, 1)),
            new(new( 1.8f, -1.0f, 0f), -Vector3.UnitZ, new(1, 1)),
            new(new( 1.8f,  1.0f, 0f), -Vector3.UnitZ, new(1, 0)),
            new(new( 0.2f,  1.0f, 0f), -Vector3.UnitZ, new(0, 0)),
        };
        uint[] idx = [0, 2, 1, 0, 3, 2, 4, 6, 5, 4, 7, 6];

        var charAId = Guid.NewGuid();
        var charBId = Guid.NewGuid();
        var stageId = Guid.NewGuid();

        var mats = new[]
        {
            new SceneMaterial("CharA_Body", 0, 6, Vector4.One, Vector3.Zero, new(0.2f), 8f),
            new SceneMaterial("CharB_Body", 6, 6, Vector4.One, Vector3.Zero, new(0.2f), 8f),
        };
        var bindings = new[]
        {
            new OriginalStyleMaterialBinding(Vector3.One),
            new OriginalStyleMaterialBinding(Vector3.One),
        };
        var flags = new[]
        {
            new OriginalFrameMaterialFlags(false, false, false) { SemanticRole = MaterialSemanticRole.Cloth, LightReceiverObjectId = charAId },
            new OriginalFrameMaterialFlags(false, false, false) { SemanticRole = MaterialSemanticRole.Cloth, LightReceiverObjectId = charBId },
        };

        var darkBackLight = Vector3.Normalize(new Vector3(0f, 0.1f, 1f));
        var snap = new SceneSnapshot(verts, idx, mats, [], Matrix4x4.Identity, cam, darkBackLight);
        var darkProfile = new OriginalStyleProfile(new(0.02f), new(0.02f), Matrix4x4.Identity);
        var v2Opts = new ModernV2Options(
            ModernV2ToneMappingMode.GtUchimura,
            Shadow: new ModernV2ShadowOptions(EnablePerCharacterShadow: false, EnableSceneCsm: false, EnableContactShadow: false),
            LightingFeedback: new ModernV2LightingFeedbackOptions(DarkSceneAmbientFloor: 0.03f, EnableToonMultiLightBanding: false),
            Features: new ModernV2FeatureOptions(EnableSemanticMaskedDepthRim: false));
        var frameOpts = new OriginalFrameOptions(OriginalAlphaBlendMode.Normal, true, false, PipelineMode: RenderPipelineMode.ModernV2)
        {
            ModernV2 = v2Opts,
        };

        var towardPosZ = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);
        var charAFill = new NativeSceneLight(
            Guid.NewGuid(), "CharAFill", SceneLightKind.Directional, Vector3.Zero,
            towardPosZ, new(1.0f, 0.25f, 0.25f), Intensity: 1.4f,
            Receivers: new SceneLightReceivers(SceneLightReceiverMode.Include, [charAId]));
        var stageArea = new NativeSceneLight(
            Guid.NewGuid(), "StageArea", SceneLightKind.Area, new(1.0f, 0f, -4.0f),
            towardPosZ, new(0.35f, 1.0f, 0.45f), Intensity: 2.0f, Range: 40f,
            Receivers: new SceneLightReceivers(SceneLightReceiverMode.StageAndCharacters, [stageId]),
            AreaSize: new Vector2(2f, 2f), AimDistance: 20f);

        var imgBaseline = renderer.Render(
            new OriginalFrameScene(new OriginalStyleScene(snap, bindings, darkProfile), null, null, frameOpts, flags,
                new SceneLightingSnapshot([], settings: new SceneLightingSettings(EnvironmentStrength: 0.03f))), 160, 120);
        var imgFillOnly = renderer.Render(
            new OriginalFrameScene(new OriginalStyleScene(snap, bindings, darkProfile), null, null, frameOpts, flags,
                new SceneLightingSnapshot([charAFill], settings: new SceneLightingSettings(EnvironmentStrength: 0.03f))), 160, 120);
        var imgFillAndArea = renderer.Render(
            new OriginalFrameScene(new OriginalStyleScene(snap, bindings, darkProfile), null, null, frameOpts, flags,
                new SceneLightingSnapshot([charAFill, stageArea], settings: new SceneLightingSettings(EnvironmentStrength: 0.03f))), 160, 120);
        Assert.Empty(renderer.LastDebugMessages);

        int offA = (60 * 160 + 48) * 4;
        int offB = (60 * 160 + 112) * 4;

        // CharA receives its exclusive directional fill; CharB stays dark with ZERO bleed.
        Assert.True(imgFillOnly.Rgba[offA] > imgBaseline.Rgba[offA] + 50,
            $"CharA must receive its exclusive directional fill (base={imgBaseline.Rgba[offA]}, fill={imgFillOnly.Rgba[offA]}).");
        Assert.InRange(Math.Abs(imgFillOnly.Rgba[offB] - imgBaseline.Rgba[offB]), 0, 2);

        // StageAndCharacters Area light with AimDistance=20, Range=40 illuminates CharB cleanly at calibrated strength.
        Assert.True(imgFillAndArea.Rgba[offB + 1] > imgFillOnly.Rgba[offB + 1] + 25,
            $"CharB must receive StageAndCharacters Area ceiling light (beforeG={imgFillOnly.Rgba[offB + 1]}, afterG={imgFillAndArea.Rgba[offB + 1]}).");
    }

    [Fact]
    public void PackContributingNativeLightsHandlesNullEmptyAnd32LightLimit()
    {
        var gpuLights = new List<ModernV2NativeLightGpu>();

        Assert.Equal(0u, ModernV2SceneAnalyzer.PackContributingNativeLights(null, gpuLights));
        Assert.Empty(gpuLights);

        Assert.Equal(0u, ModernV2SceneAnalyzer.PackContributingNativeLights(SceneLightingSnapshot.Empty, gpuLights));
        Assert.Empty(gpuLights);

        // 32 contributing StageAndCharacters lights + 1 disabled light: bit 31 must be packed without aliasing.
        var lights = new List<NativeSceneLight>(33)
        {
            new(Guid.NewGuid(), "DisabledFirst", SceneLightKind.Point, Vector3.Zero, Quaternion.Identity, Vector3.One,
                Intensity: 1f, Range: 10f, Enabled: false),
        };
        for (int i = 0; i < SceneLightingSnapshot.MaxActiveLights; i++)
        {
            lights.Add(new(
                Guid.NewGuid(),
                $"Auto{i}",
                SceneLightKind.Point,
                new(i, 2f, 0f),
                Quaternion.Identity,
                Vector3.One,
                Intensity: 1f,
                Range: 10f,
                Receivers: new SceneLightReceivers(SceneLightReceiverMode.StageAndCharacters, [])));
        }

        var snapshot = new SceneLightingSnapshot(lights);
        uint autoMask = ModernV2SceneAnalyzer.PackContributingNativeLights(snapshot, gpuLights);

        Assert.Equal(SceneLightingSnapshot.MaxActiveLights, gpuLights.Count);
        Assert.Equal(uint.MaxValue, autoMask);
        Assert.Equal(31f, gpuLights[31].ConeAndFlags.Z);
    }

    [Fact]
    public void PackContributingNativeLightsPreservesSmallRangesAndSpotConesAndSanitizesInputs()
    {
        var spot = new NativeSceneLight(
            Guid.NewGuid(),
            "TightSpot",
            SceneLightKind.Spot,
            new(1f, 2f, 3f),
            Quaternion.Identity,
            new(0.5f, 0.25f, 0.1f),
            Intensity: 1f,
            Range: 0.05f,
            InnerConeRadians: 0.499f,
            OuterConeRadians: 0.5f);

        var gpuLights = new List<ModernV2NativeLightGpu>();
        var snapshot = new SceneLightingSnapshot([spot]);
        ModernV2SceneAnalyzer.PackContributingNativeLights(snapshot, gpuLights);

        Assert.Single(gpuLights);
        Assert.Equal(2f, gpuLights[0].PositionAndKind.W);
        Assert.Equal(0.05f, gpuLights[0].DirectionAndRange.W, 5);
        Assert.True(gpuLights[0].ConeAndFlags.X > gpuLights[0].ConeAndFlags.Y);
        Assert.True(gpuLights[0].ConeAndFlags.Y > 0f);

        // Verify SrgbToLinear and SanitizeFiniteNonNegative never leak NaN/Inf/negative values.
        var sanitizedVec4 = D3D12ColorSpace.SrgbToLinear(new Vector4(float.NaN, float.PositiveInfinity, -0.5f, float.NaN));
        Assert.Equal(0f, sanitizedVec4.X);
        Assert.Equal(0f, sanitizedVec4.Y);
        Assert.Equal(0f, sanitizedVec4.Z);
        Assert.Equal(0f, sanitizedVec4.W);

        var sanitizedVec3 = ModernV2SceneAnalyzer.SanitizeFiniteNonNegative(new Vector3(float.NaN, -2f, float.PositiveInfinity));
        Assert.Equal(Vector3.Zero, sanitizedVec3);

        // Verify UseSceneLighting / PhysicalStage resolution isolates materials to Stage role.
        var mat = new SceneMaterial("CharBody", 0, 3, Vector4.One, Vector3.Zero, Vector3.Zero, 4f);
        var stageFlags = new OriginalFrameMaterialFlags(true, true, false) { UseSceneLighting = true };
        var physicalFlags = new OriginalFrameMaterialFlags(true, true, false) { PhysicalStage = true };
        Assert.Equal(MaterialSemanticRole.Stage, ModernV2SceneAnalyzer.ResolveSemanticRole(mat, stageFlags, null, 0));
        Assert.Equal(MaterialSemanticRole.Stage, ModernV2SceneAnalyzer.ResolveSemanticRole(mat, physicalFlags, null, 0));
    }

    [Fact]
    public void PackContributingNativeLightsPreservesLinearAndHdrColorsAndSanitizesNonFinite()
    {
        var hdrDir = new NativeSceneLight(
            Guid.NewGuid(),
            "HdrLinearDir",
            SceneLightKind.Directional,
            Vector3.Zero,
            Quaternion.Identity,
            new Vector3(2.5f, 0.25f, 0.5f),
            Intensity: 1f);
        var hdrArea = new NativeSceneLight(
            Guid.NewGuid(),
            "HdrLinearArea",
            SceneLightKind.Area,
            new(0f, 4f, 0f),
            Quaternion.Identity,
            new Vector3(1.75f, 0.125f, 0.75f),
            Intensity: 2f,
            Range: 20f,
            AreaSize: new Vector2(2f, 2f),
            AimDistance: 10f);

        var gpuLights = new List<ModernV2NativeLightGpu>();
        var snapshot = new SceneLightingSnapshot([hdrDir, hdrArea]);
        ModernV2SceneAnalyzer.PackContributingNativeLights(snapshot, gpuLights);

        Assert.Equal(5, gpuLights.Count);

        // NativeSceneLight.Color is already linear RGB: preserve 0.25f without sRGB decoding (~0.0508f)
        // and preserve HDR channels > 1.0f without clamping to 1.0f.
        Assert.Equal(2.5f, gpuLights[0].ColorAndIntensity.X);
        Assert.Equal(0.25f, gpuLights[0].ColorAndIntensity.Y);
        Assert.Equal(0.5f, gpuLights[0].ColorAndIntensity.Z);

        for (int s = 1; s < 5; s++)
        {
            Assert.Equal(1.75f, gpuLights[s].ColorAndIntensity.X);
            Assert.Equal(0.125f, gpuLights[s].ColorAndIntensity.Y);
            Assert.Equal(0.75f, gpuLights[s].ColorAndIntensity.Z);
        }

        // SanitizeFiniteNonNegative preserves HDR (>1.0f) and linear values while clamping NaN/Inf/negative to 0f.
        Assert.Equal(
            new Vector3(2.5f, 0.25f, 0f),
            ModernV2SceneAnalyzer.SanitizeFiniteNonNegative(new Vector3(2.5f, 0.25f, float.NaN)));
        Assert.Equal(
            Vector3.Zero,
            ModernV2SceneAnalyzer.SanitizeFiniteNonNegative(new Vector3(-0.5f, float.PositiveInfinity, float.NegativeInfinity)));
    }

    [Fact]
    public void ResolvePhysicalStageCompatibilityMatchesModernV2AntialiasingRules()
    {
        var verts = new SceneVertex[]
        {
            new(new(-1f, -1f, 0f), -Vector3.UnitZ, Vector2.Zero),
            new(new( 1f, -1f, 0f), -Vector3.UnitZ, Vector2.UnitX),
            new(new( 0f,  1f, 0f), -Vector3.UnitZ, Vector2.UnitY),
        };
        var cam = new SceneCamera(new(0f, 0f, -4f), Vector3.Zero, Vector3.UnitY, 4f, 0.1f, 20f, VerticalFovDegrees: 45f, LeftHanded: true);
        var snap = new SceneSnapshot(verts, [0, 1, 2], [new SceneMaterial("Stage", 0, 3, Vector4.One, Vector3.Zero, Vector3.Zero, 4f)],
            [], Matrix4x4.Identity, cam, -Vector3.UnitZ);
        var style = new OriginalStyleScene(snap, [new OriginalStyleMaterialBinding(Vector3.One)],
            new OriginalStyleProfile(Vector3.One, Vector3.One, Matrix4x4.Identity));
        var stageScene = new OriginalFrameScene(style,
            materials: [new OriginalFrameMaterialFlags(true, true, false) { PhysicalStage = true }]);
        var caps = new D3D12RayGiCapabilities(false, true, 60, 0, false, false, true, true, false, null);

        // ModernV2 + SMAA / FXAA promotes PhysicalStage scenes to PathTracing(PhysicalWithStyledCharacters).
        var balancedV2 = new global::Yukiori.ViewOutput.ViewQualityOptions(Antialiasing: FrameAntialiasing.Smaa1X, PipelineMode: RenderPipelineMode.ModernV2);
        var promotedSmaa = global::Yukiori.ViewOutput.D3D12.D3D12ViewQuality.ResolvePhysicalStage(balancedV2, stageScene, () => caps);
        Assert.Equal(RenderPipelineMode.PathTracing, promotedSmaa.PipelineMode);
        Assert.Equal(PathTracingShadingMode.PhysicalWithStyledCharacters, promotedSmaa.EffectivePathTracing.ShadingMode);
        Assert.Equal(FrameAntialiasing.Off, promotedSmaa.Antialiasing);

        var perfV2 = new global::Yukiori.ViewOutput.ViewQualityOptions(Antialiasing: FrameAntialiasing.Fxaa, PipelineMode: RenderPipelineMode.ModernV2);
        var promotedFxaa = global::Yukiori.ViewOutput.D3D12.D3D12ViewQuality.ResolvePhysicalStage(perfV2, stageScene, () => caps);
        Assert.Equal(RenderPipelineMode.PathTracing, promotedFxaa.PipelineMode);

        // ModernV2 + TAA / MSAA / SSAA keeps ModernV2 intact without promoting.
        foreach (var kept in new[]
        {
            balancedV2 with { Antialiasing = FrameAntialiasing.Taa },
            balancedV2 with { Antialiasing = FrameAntialiasing.Msaa4X },
            balancedV2 with { SpatialSamples = 4 },
        })
        {
            Assert.Same(kept, global::Yukiori.ViewOutput.D3D12.D3D12ViewQuality.ResolvePhysicalStage(kept, stageScene, () => throw new InvalidOperationException()));
        }
    }

    [Fact]
    public void PackedSpotViewportsMatchShaderAddressesAfterSkippingInactiveAndUnshadowedLights()
    {
        var scene = D3D12NativeLightTests.Fixture().Surface.Snapshot;
        var spot = D3D12NativeLightTests.Light(SceneLightKind.Spot);
        var lights = new SceneLightingSnapshot([spot with { Id = Guid.NewGuid(), Enabled = false },
            spot with { Id = Guid.NewGuid(), CastShadows = false }, D3D12NativeLightTests.Light(SceneLightKind.Directional),
            spot, spot with { Id = Guid.NewGuid() }, spot with { Id = Guid.NewGuid() }]);
        var gpu = new List<ModernV2NativeLightGpu>();
        var faces = new List<ModernV2NativeShadowFace>();
        ModernV2SceneAnalyzer.PackContributingNativeLights(lights, scene, gpu, [], faces);
        Assert.Equal(4, faces.Count);
        Assert.Equal(-1, gpu[0].ShadowMeta.X);
        int[] cells = [2, 0, 5, 6];
        for (int i = 0; i < faces.Count; i++)
        {
            var meta = gpu[i + 1].ShadowMeta;
            Assert.Equal(i, meta.X);
            Assert.Equal(cells[i], meta.Y);
            Assert.Equal(i == 1 ? 1024 : 512, meta.W);
            Assert.Equal((cells[i] % 3 * 512, cells[i] / 3 * 512, (int)meta.W),
                (faces[i].X, faces[i].Y, faces[i].Size));
        }
    }

    [Fact]
    public void PackContributingNativeLightsBuildsShadowAtlasProjectionsAndTilesWhenCastShadowsEnabled()
    {
        var verts = new SceneVertex[]
        {
            new(new(-2f, -2f, 2f), -Vector3.UnitZ, Vector2.Zero),
            new(new( 2f, -2f, 2f), -Vector3.UnitZ, Vector2.UnitX),
            new(new( 0f,  2f, 2f), -Vector3.UnitZ, Vector2.UnitY),
        };
        var cam = new SceneCamera(new(0f, 0f, -5f), Vector3.Zero, Vector3.UnitY, 5f, 0.1f, 30f, VerticalFovDegrees: 45f, LeftHanded: true);
        var scene = new SceneSnapshot(verts, [0, 1, 2], [new SceneMaterial("Stage", 0, 3, Vector4.One, Vector3.Zero, Vector3.Zero, 4f)],
            [], Matrix4x4.Identity, cam, -Vector3.UnitZ);

        var lights = new[]
        {
            new NativeSceneLight(Guid.NewGuid(), "Unshadowed", SceneLightKind.Point, new(0f, 2f, -2f), Quaternion.Identity, Vector3.One, 1f, 10f, CastShadows: false),
            new NativeSceneLight(Guid.NewGuid(), "SpotShadow", SceneLightKind.Spot, new(1f, 2f, -3f), Quaternion.Identity, Vector3.One, 2f, 12f, OuterConeRadians: 0.6f, CastShadows: true),
            new NativeSceneLight(Guid.NewGuid(), "PointShadow", SceneLightKind.Point, new(0f, 1f, -2f), Quaternion.Identity, Vector3.One, 2f, 15f, CastShadows: true),
            new NativeSceneLight(Guid.NewGuid(), "AreaShadow", SceneLightKind.Area, new(0f, 3f, -2f), Quaternion.Identity, Vector3.One, 2f, 15f, CastShadows: true, AreaSize: new Vector2(1.5f, 1.5f)),
        };

        var gpuLights = new List<ModernV2NativeLightGpu>();
        var shadowMatrices = new List<Matrix4x4>();
        var shadowFaces = new List<ModernV2NativeShadowFace>();
        ModernV2SceneAnalyzer.PackContributingNativeLights(new SceneLightingSnapshot(lights), scene, gpuLights, shadowMatrices, shadowFaces);

        // 1 unshadowed + 1 spot + 1 point + 4 area samples = 7 GPU entries;
        // 1 spot face + 6 point faces + 24 area sample faces = 31 shadow matrices/faces.
        Assert.Equal(7, gpuLights.Count);
        Assert.Equal(31, shadowMatrices.Count);
        Assert.Equal(31, shadowFaces.Count);

        Assert.Equal(-1f, gpuLights[0].ShadowMeta.X);
        Assert.Equal(0f, gpuLights[1].ShadowMeta.X);
        Assert.Equal(0f, gpuLights[1].ShadowMeta.Y);
        Assert.Equal(1f, gpuLights[2].ShadowMeta.X);
        Assert.Equal(1f, gpuLights[2].ShadowMeta.Y);

        for (int s = 0; s < 4; s++)
        {
            var areaMeta = gpuLights[3 + s].ShadowMeta;
            Assert.Equal(7 + s * 6, areaMeta.X);
            Assert.Equal(7f, areaMeta.Y);
            Assert.Equal(s, areaMeta.W);
        }

        // Verify Area quadrants use 256x256 half-tiles whereas Spot/Point use 512x512 tiles.
        Assert.Equal(NativeLightShadowAtlasLayout.TileSize, shadowFaces[0].Size);
        Assert.Equal(NativeLightShadowAtlasLayout.TileSize, shadowFaces[1].Size);
        Assert.Equal(NativeLightShadowAtlasLayout.TileSize / 2, shadowFaces[7].Size);
    }

    [Fact]
    [Trait("Category", "Gpu")]
    public void ModernV2IndoorStageUsesSmoothLambertCeilingBounceAndPbrSpecular()
    {
        using var renderer = new D3D12FrameRenderer();
        var cam = new SceneCamera(new(0f, 1.5f, -7.5f), new(0f, 0f, 0f), Vector3.UnitY, 6f, 0.1f, 50f,
            VerticalFovDegrees: 42f, LeftHanded: true);

        // 4 side-by-side indoor stage quads (UseSceneLighting=true, PhysicalStage=false) at identical distance from
        // an overhead downward Area lamp directly above their centers:
        // 0: Directly facing lamp (N = +Y toward light, glossy floor Shininess=80)
        // 1: Oblique 65° surface (N·L ~ 0.42; must stay visibly dimmer than face-on instead of 3x-clamped flat!)
        // 2: Ceiling surface (N = -Y facing away from downward lamp; receives soft indirect bounce instead of pitch black)
        // 3: Matte comparison surface at the exact specular reflection angle of Quad 0 (Shininess=1 vs Shininess=80)
        // Mirror-symmetric reflection-aligned normals for glossy (-2.5,0,0) and matte (+2.5,0,0) quads so both share
        // identical N·L, N·V, distance, and N·H ≈ 1.0 against cam (0, 1.5, -7.5) and overhead lamp (0, 5.0, 2.0).
        var nGlossy = Vector3.Normalize(new Vector3(0.52f, 0.74f, -0.42f));
        var nMatte = Vector3.Normalize(new Vector3(-0.52f, 0.74f, -0.42f));
        // Tilted away from the overhead lamp so N·L ~ 0.30 (under the old 3x clamp it would saturate to ~0.90!).
        var nOblique = Vector3.Normalize(new Vector3(-0.88f, 0.475f, 0f));
        var nCeiling = -Vector3.UnitY;

        static SceneVertex[] MakeQuad(float x0, float x1, float y0, float y1, Vector3 normal) =>
        [
            new(new(x0, y0, 0f), normal, new(0, 1)),
            new(new(x1, y0, 0f), normal, new(1, 1)),
            new(new(x1, y1, 0f), normal, new(1, 0)),
            new(new(x0, y1, 0f), normal, new(0, 0)),
        ];

        var verts = new List<SceneVertex>();
        var idx = new List<uint>();
        void AddQuad(float x0, float x1, Vector3 n)
        {
            uint b = (uint)verts.Count;
            verts.AddRange(MakeQuad(x0, x1, -1.2f, 1.2f, n));
            idx.AddRange([b, b + 2, b + 1, b, b + 3, b + 2]);
        }
        AddQuad(-3.2f, -1.8f, nGlossy);  // 0: Glossy face-on (Shininess=80), center x=-2.5
        AddQuad(-1.5f, -0.2f, nOblique); // 1: Oblique ~65 deg (Shininess=1), center x=-0.85
        AddQuad( 0.2f,  1.5f, nCeiling); // 2: Downward-facing ceiling (Shininess=1), center x=+0.85
        AddQuad( 1.8f,  3.2f, nMatte);   // 3: Matte face-on (Shininess=1), center x=+2.5 (mirror-symmetric to 0)

        var stageId = Guid.NewGuid();
        var mats = new[]
        {
            new SceneMaterial("Stage_Glossy", 0, 6, new(0.55f, 0.55f, 0.55f, 1f), new(0.5f), Vector3.Zero, 80f),
            new SceneMaterial("Stage_Oblique", 6, 6, new(0.55f, 0.55f, 0.55f, 1f), Vector3.Zero, Vector3.Zero, 1f),
            new SceneMaterial("Stage_Ceiling", 12, 6, new(0.75f, 0.75f, 0.75f, 1f), Vector3.Zero, Vector3.Zero, 1f),
            new SceneMaterial("Stage_Matte", 18, 6, new(0.55f, 0.55f, 0.55f, 1f), Vector3.Zero, Vector3.Zero, 1f),
        };
        var bindings = Enumerable.Repeat(new OriginalStyleMaterialBinding(Vector3.One, DoubleSided: true), mats.Length).ToArray();
        var flags = Enumerable.Range(0, mats.Length).Select(_ => new OriginalFrameMaterialFlags(false, false, false)
        {
            SemanticRole = MaterialSemanticRole.Stage,
            UseSceneLighting = true,
            PhysicalStage = false,
            LightReceiverObjectId = stageId,
        }).ToArray();

        var darkBackLight = Vector3.Normalize(new Vector3(0f, -1f, 0f));
        var snap = new SceneSnapshot(verts.ToArray(), idx.ToArray(), mats, [], Matrix4x4.Identity, cam, darkBackLight);
        var darkProfile = new OriginalStyleProfile(Vector3.Zero, Vector3.Zero, Matrix4x4.Identity);
        var v2Opts = new ModernV2Options(
            ModernV2ToneMappingMode.GtUchimura,
            Shadow: new ModernV2ShadowOptions(EnablePerCharacterShadow: false, EnableSceneCsm: false, EnableContactShadow: false),
            LightingFeedback: new ModernV2LightingFeedbackOptions(DarkSceneAmbientFloor: 0f, EnableToonMultiLightBanding: false),
            Features: new ModernV2FeatureOptions(EnableSemanticMaskedSsao: false, EnableSemanticMaskedDepthRim: false));
        var frameOpts = new OriginalFrameOptions(OriginalAlphaBlendMode.Normal, true, false, PipelineMode: RenderPipelineMode.ModernV2)
        {
            ModernV2 = v2Opts,
        };

        var downward = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2f);
        var areaLamp = new NativeSceneLight(
            Guid.NewGuid(), "IndoorOverhead", SceneLightKind.Area, new(0f, 5.0f, 2.0f),
            downward, new(1.0f, 0.94f, 0.85f), Intensity: 3.2f, Range: 32f,
            CastShadows: false,
            Receivers: new SceneLightReceivers(SceneLightReceiverMode.StageAndCharacters, [stageId]),
            AreaSize: new Vector2(3.5f, 3.5f), AimDistance: 8f);

        const int W = 320, H = 160;
        var img = renderer.Render(
            new OriginalFrameScene(new OriginalStyleScene(snap, bindings, darkProfile), null, null, frameOpts, flags,
                new SceneLightingSnapshot([areaLamp], settings: new SceneLightingSettings(EnvironmentStrength: 0f))),
            W, H);
        Assert.Empty(renderer.LastDebugMessages);

        double SampleLumaAtWorld(Vector3 worldPos)
        {
            var clip = Vector4.Transform(new Vector4(worldPos, 1f), cam.ViewProjection(W, H));
            int x = Math.Clamp((int)((0.5f + 0.5f * clip.X / clip.W) * W), 1, W - 2);
            int y = Math.Clamp((int)((0.5f - 0.5f * clip.Y / clip.W) * H), 1, H - 2);
            int off = (y * W + x) * 4;
            return 0.2126 * img.Rgba[off] + 0.7152 * img.Rgba[off + 1] + 0.0722 * img.Rgba[off + 2];
        }

        double glossyLuma = SampleLumaAtWorld(new(-2.5f, 0f, 0f));
        double obliqueLuma = SampleLumaAtWorld(new(-0.85f, 0f, 0f));
        double ceilingLuma = SampleLumaAtWorld(new(0.85f, 0f, 0f));
        double matteLuma = SampleLumaAtWorld(new(2.5f, 0f, 0f));

        // 1. Smooth Lambertian shading: oblique ~65° surface must be clearly dimmer than face-on (not 3x-clamped flat!).
        Assert.True(matteLuma > obliqueLuma + 20.0,
            $"Indoor stage oblique surface must show smooth Lambert falloff rather than 3x clamping (matteFace={matteLuma:F1}, oblique={obliqueLuma:F1}).");
        // 2. Highlight calibration: face-on stage under 3.2f area softbox must stay well-exposed without clipping to 255 white.
        Assert.InRange(matteLuma, 80.0, 240.0);
        // 3. Ceiling indirect room bounce: downward-facing ceiling receives gentle bounce instead of dead pitch black.
        Assert.InRange(ceilingLuma, 12.0, matteLuma * 0.85);
        // 4. Stage PBR specular under native lights: glossy stage surface catches extra specular sheen over matte surface.
        Assert.True(glossyLuma > matteLuma + 2.5,
            $"Glossy stage surface (Shininess=80) must exhibit native-light PBR specular above matte stage (glossy={glossyLuma:F1}, matte={matteLuma:F1}).");
    }
}
