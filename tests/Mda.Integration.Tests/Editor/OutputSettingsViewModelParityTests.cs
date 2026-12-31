// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Text.Json.Nodes;
using Mda.App;
using Yukiori.Application;
using Yukiori.Core;
using Yukiori.ViewOutput;
using Yukiori.ViewOutput.FFmpeg;
using Xunit;

namespace Mda.Integration.Tests;

[Collection(QualityLoadingCollection.Name)]
public sealed class OutputSettingsViewModelParityTests
{
    private static EditorPreviewCapabilities FullCapabilities(
        bool hardwareRt = true,
        bool softwareRt = true,
        bool spatialUpscaling = true,
        bool fsr = true,
        bool xess = true,
        string? adapterName = "Mock Parity GPU",
        ulong? vramBudgetBytes = 8UL * 1024 * 1024 * 1024) => new(
            Gi: new ViewRayGiCapabilitiesSnapshot(
                Compute: softwareRt || hardwareRt,
                ShaderModel: 66,
                CompilerAvailable: softwareRt || hardwareRt,
                SoftwareAvailable: softwareRt,
                HardwareAvailable: hardwareRt),
            SpatialUpscalingAvailable: spatialUpscaling,
            FsrStatus: fsr ? ViewFsrRuntimeStatus.ContextCreated : null,
            XeSs: xess
                ? new ViewTemporalUpscalerProbeResult(true,
                [
                    (int)ViewXeSsQuality.UltraPerformance,
                    (int)ViewXeSsQuality.Performance,
                    (int)ViewXeSsQuality.Balanced,
                    (int)ViewXeSsQuality.Quality,
                    (int)ViewXeSsQuality.UltraQuality,
                    (int)ViewXeSsQuality.NativeAa
                ])
                : null)
        {
            AdapterName = adapterName,
            LocalVideoMemoryBudgetBytes = vramBudgetBytes
        };

    private static string TempJsonPath(string prefix)
        => Path.Combine(Path.GetTempPath(), $"MDA-output-parity-{prefix}-{Guid.NewGuid():N}.json");

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
            File.Delete(path);
    }

    private static OutputSettingsDraft SaveAndReloadDraft(OutputSettingsDraft draft, string prefix)
    {
        string path = TempJsonPath(prefix);
        try
        {
            EditorPreferences.SaveOutputSettings(draft, path);
            var restored = EditorPreferences.LoadOutputSettings(out string? diagnostic, path);
            Assert.Null(diagnostic);
            Assert.NotNull(restored);
            return restored!;
        }
        finally
        {
            DeleteIfExists(path);
        }
    }

    // =========================================================================
    // 1. Full ViewQualityOptions Round-Trip Parity
    // =========================================================================

    [Fact]
    public void ModernV2AllColorLightingFeedbackAndAnimeShadowParamsRoundTripThroughPreferencesAndViewModel()
    {
        var vm = new OutputSettingsViewModel(
            defaultQuality: EditorRenderEngineOptions.DefaultExportQuality(EditorModernRenderEngine.Instance))
        {
            PipelineModeIndex = 0, // ModernV2
            V2ToneMappingIndex = 2, // AgX
            V2ExposureEv = 0.75m,
            V2LightingFeedbackStrength = 1.35m,
            // All 9 advanced lighting feedback parameters
            V2ChromaticAmbientTintStrength = 0.62m,
            V2AmbientFloorConvergence = 0.71m,
            V2DarkSceneAmbientFloor = 0.14m,
            V2RimStrength = 0.88m,
            V2TerminatorWarmBandStrength = 0.42m,
            V2ShadowHueShift = -0.15m,
            V2HairAnisotropicSpecularStrength = 0.91m,
            V2EnableToonMultiLightBanding = false,
            V2MultiLightMaxContribution = 1.75m,
            // All 11 anime shadow / detail parameters
            V2HairOnFaceShadow = true,
            V2HairOnFaceShadowStrength = 0.64m,
            V2EyeOverHairStencil = true,
            V2EyeOverHairOpacity = 0.37m,
            V2ContactShadow = true,
            V2ContactShadowStrength = 0.59m,
            V2PerCharacterShadow = false,
            V2SceneCsm = false,
            V2SphereNormalFace = false,
            V2SmoothNormalOutline = false,
            V2CharacterMipmaps = false
        };

        Assert.True(vm.TryCreate(out var draft), vm.ValidationMessage);
        Assert.NotNull(draft);
        var expectedV2 = new ViewModernV2Options(
            ToneMapping: ModernV2ToneMappingMode.AgX,
            ExposureEv: 0.75f,
            LightingFeedbackStrength: 1.35f,
            HairOnFaceShadow: true,
            HairOnFaceShadowStrength: 0.64f,
            EyeOverHairStencil: true,
            EyeOverHairOpacity: 0.37f,
            ContactShadow: true,
            ContactShadowStrength: 0.59f,
            PerCharacterShadow: false,
            SceneCsm: false,
            SphereNormalFace: false,
            SmoothNormalOutline: false,
            CharacterMipmaps: false,
            ChromaticAmbientTintStrength: 0.62f,
            AmbientFloorConvergence: 0.71f,
            DarkSceneAmbientFloor: 0.14f,
            RimStrength: 0.88f,
            TerminatorWarmBandStrength: 0.42f,
            ShadowHueShift: -0.15f,
            HairAnisotropicSpecularStrength: 0.91f,
            EnableToonMultiLightBanding: false,
            MultiLightMaxContribution: 1.75f);
        Assert.Equal(expectedV2, draft!.Request.Quality!.ModernV2);
        Assert.Equal(expectedV2, draft.Preset.Export.Quality!.ModernV2);

        var restored = SaveAndReloadDraft(draft, "v2-all");
        Assert.Equal(expectedV2, restored.Request.Quality!.ModernV2);

        var reloadedVm = new OutputSettingsViewModel(restored);
        Assert.Equal(2, reloadedVm.V2ToneMappingIndex);
        Assert.Equal(0.75m, reloadedVm.V2ExposureEv);
        Assert.Equal((decimal)1.35f, reloadedVm.V2LightingFeedbackStrength);
        Assert.Equal((decimal)0.62f, reloadedVm.V2ChromaticAmbientTintStrength);
        Assert.Equal((decimal)0.71f, reloadedVm.V2AmbientFloorConvergence);
        Assert.Equal((decimal)0.14f, reloadedVm.V2DarkSceneAmbientFloor);
        Assert.Equal((decimal)0.88f, reloadedVm.V2RimStrength);
        Assert.Equal((decimal)0.42f, reloadedVm.V2TerminatorWarmBandStrength);
        Assert.Equal((decimal)(-0.15f), reloadedVm.V2ShadowHueShift);
        Assert.Equal((decimal)0.91f, reloadedVm.V2HairAnisotropicSpecularStrength);
        Assert.False(reloadedVm.V2EnableToonMultiLightBanding);
        Assert.Equal(1.75m, reloadedVm.V2MultiLightMaxContribution);
        Assert.True(reloadedVm.V2HairOnFaceShadow);
        Assert.Equal((decimal)0.64f, reloadedVm.V2HairOnFaceShadowStrength);
        Assert.True(reloadedVm.V2EyeOverHairStencil);
        Assert.Equal((decimal)0.37f, reloadedVm.V2EyeOverHairOpacity);
        Assert.True(reloadedVm.V2ContactShadow);
        Assert.Equal((decimal)0.59f, reloadedVm.V2ContactShadowStrength);
        Assert.False(reloadedVm.V2PerCharacterShadow);
        Assert.False(reloadedVm.V2SceneCsm);
        Assert.False(reloadedVm.V2SphereNormalFace);
        Assert.False(reloadedVm.V2SmoothNormalOutline);
        Assert.False(reloadedVm.V2CharacterMipmaps);

        Assert.True(reloadedVm.TryCreate(out var secondDraft), reloadedVm.ValidationMessage);
        Assert.Equal(expectedV2, secondDraft!.Request.Quality!.ModernV2);
    }

    [Fact]
    public void ShadowsSsaoDetailOutlinesAndPostEffectsRoundTripExactly()
    {
        int[] expectedShadowResolutions = [0, 512, 1024, 2048, 4096];
        for (int i = 0; i < expectedShadowResolutions.Length; i++)
        {
            var shadowVm = new OutputSettingsViewModel { ShadowResolutionIndex = i };
            Assert.Equal(i > 0, shadowVm.IsShadowEnabled);
            Assert.True(shadowVm.TryCreate(out var resDraft), shadowVm.ValidationMessage);
            Assert.Equal(expectedShadowResolutions[i], resDraft!.Request.Quality!.EffectiveShadow.Resolution);
            var roundTripped = new OutputSettingsViewModel(resDraft);
            Assert.Equal(i, roundTripped.ShadowResolutionIndex);
        }

        var sceneWithShadow1024 = new OriginalFrameOptions(
            OriginalAlphaBlendMode.Normal,
            WriteDepth: true,
            Transp: false,
            SelfShadow: new OriginalSelfShadowOptions(
                Matrix4x4.Identity,
                1024,
                1024,
                Generate: true,
                PartialFar: false,
                OriginalTextureSampling.LinearClamp,
                OriginalDepthComparison.LessEqual));

        ShadowFilterMode[] expectedFilters = [ShadowFilterMode.Linear, ShadowFilterMode.Point, ShadowFilterMode.PcfSoft];
        for (int i = 0; i < expectedFilters.Length; i++)
        {
            var filterVm = new OutputSettingsViewModel
            {
                ShadowFilterIndex = i
            };
            Assert.Equal(i == 2, filterVm.IsShadowSoftnessEditable);
            Assert.True(filterVm.TryCreate(out var filterDraft), filterVm.ValidationMessage);
            // Changing ShadowFilterIndex alone must preserve Shadow == null so scene shadow resolution is never clobbered.
            Assert.Null(filterDraft!.Request.Quality!.Shadow);
            if (i == 0)
            {
                Assert.Null(filterDraft.Request.Quality.ShadowFilter);
                filterVm.ShadowFilterIndex = 1;
                filterVm.ShadowFilterIndex = 0;
                Assert.True(filterVm.TryCreate(out var explicitLinearDraft), filterVm.ValidationMessage);
                Assert.Null(explicitLinearDraft!.Request.Quality!.Shadow);
                Assert.Equal(ShadowFilterMode.Linear, explicitLinearDraft.Request.Quality.ShadowFilter);
            }
            else
            {
                Assert.Equal(expectedFilters[i], filterDraft.Request.Quality.ShadowFilter);
            }

            var applied = filterDraft.Request.Quality.ApplyTo(sceneWithShadow1024);
            Assert.NotNull(applied.SelfShadow);
            Assert.Equal(1024, applied.SelfShadow!.Width);
            Assert.Equal(
                i == 1 ? OriginalTextureSampling.PointClamp : OriginalTextureSampling.LinearClamp,
                applied.SelfShadow.Sampling);
            Assert.Equal(i, new OutputSettingsViewModel(filterDraft).ShadowFilterIndex);
        }

        // Explicit ShadowResolutionIndex (4096) + ShadowFilterIndex (Point) writes both resolution and sampling.
        var explicitShadowVm = new OutputSettingsViewModel
        {
            ShadowResolutionIndex = 4, // 4096
            ShadowFilterIndex = 1 // Point
        };
        Assert.True(explicitShadowVm.TryCreate(out var explicitShadowDraft), explicitShadowVm.ValidationMessage);
        Assert.Equal(new ViewShadowOptions(4096, OriginalTextureSampling.PointClamp), explicitShadowDraft!.Request.Quality!.Shadow);
        Assert.Equal(ShadowFilterMode.Point, explicitShadowDraft.Request.Quality.ShadowFilter);

        var vm = new OutputSettingsViewModel
        {
            ShadowResolutionIndex = 4, // 4096
            ShadowFilterIndex = 2, // PcfSoft
            ShadowSoftness = 2.25m,
            SsaoEnabled = true,
            SsaoStrength = 0.65m,
            SsaoRadius = 2.75m,
            SsaoSampleCountIndex = 2, // 16
            AnisotropicFilteringIndex = 4, // 16x
            UseEnvironmentMipmaps = true,
            OutlineEnabled = true,
            OutlineWidthScale = 2.75m,
            DiffusionEnabled = true,
            DiffusionStrength = 0.55m,
            DiffusionExtent = 0.004m,
            BloomEnabled = true,
            BloomThreshold = 1.4m,
            BloomIntensity = 0.85m,
            BloomScatter = 0.72m,
            AutoEmissiveEnabled = true,
            AutoEmissiveIntensity = 3.25m,
            AutoEmissiveThreshold = 0.45m
        };

        Assert.True(vm.TryCreate(out var draft), vm.ValidationMessage);
        var q = draft!.Request.Quality!;
        Assert.Equal(new ViewShadowOptions(4096, OriginalTextureSampling.LinearClamp), q.Shadow);
        Assert.Equal(ShadowFilterMode.PcfSoft, q.ShadowFilter);
        Assert.Equal(2.25f, q.ShadowSoftness);
        Assert.Equal(new ScreenSpaceAoOptions(true, 0.65f, 2.75f, 16), q.ScreenSpaceAo);
        Assert.Equal(16, q.AnisotropicFiltering);
        Assert.True(q.UseEnvironmentMipmaps);
        Assert.True(q.PreviewOutlineEnabled);
        Assert.Equal(2.75f, q.PreviewOutlineWidthScale);
        Assert.Equal(new ViewDiffusionOptions(true, 0.55f, 0.004f), q.Diffusion);
        Assert.Equal(new BloomOptions(true, 1.4f, 0.85f, 0.72f), q.Bloom);
        Assert.Equal(new AutoEmissiveOptions(true, 3.25f, 0.45f), q.AutoEmissive);

        var restored = SaveAndReloadDraft(draft, "shadows-ssao-detail");
        var reloaded = new OutputSettingsViewModel(restored);
        Assert.Equal(4, reloaded.ShadowResolutionIndex);
        Assert.Equal(2, reloaded.ShadowFilterIndex);
        Assert.Equal(2.25m, reloaded.ShadowSoftness);
        Assert.True(reloaded.SsaoEnabled);
        Assert.Equal((decimal)0.65f, reloaded.SsaoStrength);
        Assert.Equal(2.75m, reloaded.SsaoRadius);
        Assert.Equal(2, reloaded.SsaoSampleCountIndex);
        Assert.Equal(4, reloaded.AnisotropicFilteringIndex);
        Assert.True(reloaded.UseEnvironmentMipmaps);
        Assert.True(reloaded.OutlineEnabled);
        Assert.Equal(2.75m, reloaded.OutlineWidthScale);
        Assert.True(reloaded.TryCreate(out var roundTrippedDraft), reloaded.ValidationMessage);
        Assert.Equal(q, roundTrippedDraft!.Request.Quality);

        // Outline disabled maps to PreviewOutlineEnabled = false and disables OutlineWidthScale editability.
        reloaded.OutlineEnabled = false;
        Assert.False(reloaded.IsOutlineWidthScaleEditable);
        Assert.True(reloaded.TryCreate(out var noOutlineDraft), reloaded.ValidationMessage);
        Assert.False(noOutlineDraft!.Request.Quality!.PreviewOutlineEnabled);
        Assert.False(new OutputSettingsViewModel(noOutlineDraft).OutlineEnabled);
    }

    [Fact]
    public void AllAntialiasingModesRenderScaleStandaloneRcasFsr1AndTemporalRoundTrip()
    {
        FrameAntialiasing?[] expectedAa =
        [
            null,
            FrameAntialiasing.Off,
            FrameAntialiasing.Smaa1X,
            FrameAntialiasing.Taa,
            FrameAntialiasing.Fxaa,
            FrameAntialiasing.Msaa2X,
            FrameAntialiasing.Msaa4X,
            FrameAntialiasing.Msaa8X
        ];

        for (int i = 0; i < expectedAa.Length; i++)
        {
            var aaVm = new OutputSettingsViewModel { AntialiasingIndex = i };
            Assert.True(aaVm.TryCreate(out var aaDraft), aaVm.ValidationMessage);
            Assert.Equal(expectedAa[i], aaDraft!.Request.Quality!.Antialiasing);
            Assert.Equal(i, new OutputSettingsViewModel(aaDraft).AntialiasingIndex);
        }

        // RenderScale + Standalone RCAS round-trip
        var scaleRcasVm = new OutputSettingsViewModel
        {
            AntialiasingIndex = 2, // SMAA
            SmaaIndex = 4, // Ultra
            RenderScale = 0.75m,
            StandaloneRcasEnabled = true,
            StandaloneRcasSharpness = 0.65m
        };
        Assert.True(scaleRcasVm.TryCreate(out var scaleRcasDraft), scaleRcasVm.ValidationMessage);
        Assert.Equal(0.75f, scaleRcasDraft!.Request.Quality!.RenderScale);
        Assert.Equal(new ViewSharpeningOptions(true, 0.65f), scaleRcasDraft.Request.Quality.Sharpening);
        var restoredScaleRcas = SaveAndReloadDraft(scaleRcasDraft, "renderscale-rcas");
        var reloadedScaleRcas = new OutputSettingsViewModel(restoredScaleRcas);
        Assert.Equal(0.75m, reloadedScaleRcas.RenderScale);
        Assert.True(reloadedScaleRcas.StandaloneRcasEnabled);
        Assert.Equal((decimal)0.65f, reloadedScaleRcas.StandaloneRcasSharpness);

        // FSR 1 + built-in RCAS round-trip
        var fsr1Vm = new OutputSettingsViewModel
        {
            AntialiasingIndex = 1, // Off
            UpscalingIndex = 1, // FSR 1
            Fsr1QualityIndex = (int)ViewFsr1QualityPreset.Balanced,
            Fsr1RcasEnabled = true,
            Fsr1RcasSharpness = 0.45m
        };
        fsr1Vm.ApplyCapabilities(FullCapabilities());
        Assert.True(fsr1Vm.TryCreate(out var fsr1Draft), fsr1Vm.ValidationMessage);
        Assert.Equal(
            new ViewUpscalingOptions
            {
                Mode = ViewUpscalingMode.Fsr1,
                QualityPreset = ViewFsr1QualityPreset.Balanced,
                EnableRcas = true,
                RcasSharpness = 0.45f
            },
            fsr1Draft!.Request.Quality!.Upscaling);
        var restoredFsr1 = SaveAndReloadDraft(fsr1Draft, "fsr1");
        var reloadedFsr1 = new OutputSettingsViewModel(restoredFsr1);
        Assert.Equal(1, reloadedFsr1.UpscalingIndex);
        Assert.Equal((int)ViewFsr1QualityPreset.Balanced, reloadedFsr1.Fsr1QualityIndex);
        Assert.True(reloadedFsr1.Fsr1RcasEnabled);
        Assert.Equal((decimal)0.45f, reloadedFsr1.Fsr1RcasSharpness);

        // Temporal FSR round-trip
        var fsrTemporalVm = new OutputSettingsViewModel();
        fsrTemporalVm.ApplyCapabilities(FullCapabilities());
        fsrTemporalVm.TemporalIndex = 1; // FSR
        fsrTemporalVm.TemporalQualityIndex = (int)ViewTemporalQualityPreset.Balanced;
        Assert.True(fsrTemporalVm.TryCreate(out var fsrTemporalDraft), fsrTemporalVm.ValidationMessage);
        Assert.Equal(ViewTemporalUpscalingMode.Fsr, fsrTemporalDraft!.Request.Quality!.EffectiveTemporalUpscaling.Mode);
        Assert.Equal(ViewTemporalQualityPreset.Balanced, fsrTemporalDraft.Request.Quality.EffectiveTemporalUpscaling.QualityPreset);
        Assert.Equal(FrameAntialiasing.Off, fsrTemporalDraft.Request.Quality.Antialiasing);
        Assert.Equal(1, fsrTemporalDraft.Request.Quality.SpatialSamples);
        var restoredFsrTemporal = SaveAndReloadDraft(fsrTemporalDraft, "temporal-fsr");
        var reloadedFsrTemporal = new OutputSettingsViewModel(restoredFsrTemporal);
        reloadedFsrTemporal.ApplyCapabilities(FullCapabilities());
        Assert.Equal(1, reloadedFsrTemporal.TemporalIndex);
        Assert.True(reloadedFsrTemporal.TryCreate(out var fsrTemporalSecond), reloadedFsrTemporal.ValidationMessage);
        Assert.Equal(fsrTemporalDraft.Request.Quality.EffectiveTemporalUpscaling, fsrTemporalSecond!.Request.Quality!.EffectiveTemporalUpscaling);

        // Temporal XeSS round-trip
        var xessVm = new OutputSettingsViewModel();
        xessVm.ApplyCapabilities(FullCapabilities());
        xessVm.TemporalIndex = 2; // XeSS
        int xessQualityIdx = 3; // Quality (0=UltraPerf, 1=Perf, 2=Balanced, 3=Quality)
        xessVm.TemporalQualityIndex = xessQualityIdx;
        Assert.True(xessVm.TryCreate(out var xessDraft), xessVm.ValidationMessage);
        Assert.Equal(ViewTemporalUpscalingMode.XeSs, xessDraft!.Request.Quality!.EffectiveTemporalUpscaling.Mode);
        Assert.Equal(ViewXeSsQuality.Quality, xessDraft.Request.Quality.EffectiveTemporalUpscaling.XeSsQuality);
        var restoredXess = SaveAndReloadDraft(xessDraft, "temporal-xess");
        var reloadedXess = new OutputSettingsViewModel(restoredXess);
        reloadedXess.ApplyCapabilities(FullCapabilities());
        Assert.Equal(2, reloadedXess.TemporalIndex);
        Assert.True(reloadedXess.TryCreate(out var xessSecond), reloadedXess.ValidationMessage);
        Assert.Equal(ViewTemporalUpscalingMode.XeSs, xessSecond!.Request.Quality!.EffectiveTemporalUpscaling.Mode);
        Assert.Equal(ViewXeSsQuality.Quality, xessSecond.Request.Quality.EffectiveTemporalUpscaling.XeSsQuality);
    }

    [Fact]
    public void OfflinePathTracingRoundTripsStripsRuntimeStateCoercesRasterFeaturesAndEnforcesCapabilityGate()
    {
        var dirtySourceQuality = new ViewQualityOptions(
            Gi: new RayGiOptions(LightingMode.SoftwareRayTracing, OcclusionStrength: 0f) { PreviewAcceleration = true },
            Antialiasing: FrameAntialiasing.Smaa1X,
            SpatialSamples: 4,
            PipelineMode: RenderPipelineMode.ModernV2,
            PathTracing: new PathTracingOptions(
                ShadingMode: PathTracingShadingMode.ToonHybrid,
                SamplesPerFrame: 2,
                MaxBounces: 3,
                ProgressiveAccumulation: true,
                MaxAccumulatedFrames: 128,
                InteractiveSamplesPerFrame: 1,
                FireflyClamp: 12f,
                Denoiser: RayGiDenoiser.TemporalSpatial,
                UseHardwareRayTracing: true)
            {
                HistoryGeneration = 99,
                CameraCutKey = 42,
                ResetHistory = true,
                Interactive = true
            })
        {
            ScreenSpaceAo = new ScreenSpaceAoOptions(true, 0.5f, 1.2f, 8)
        };

        var vm = new OutputSettingsViewModel(defaultQuality: dirtySourceQuality)
        {
            PipelineModeIndex = 1, // PathTracing
            PtShadingModeIndex = 2, // PhysicalWithStyledCharacters
            PtSamplesPerFrame = 8,
            PtMaxBounces = 6,
            PtDenoiserIndex = (int)RayGiDenoiser.Spatial,
            PtFireflyClamp = 25m,
            PtUseHardwareRayTracing = true
        };

        // Capability gate rejects unavailable software RT.
        vm.ApplyCapabilities(FullCapabilities(hardwareRt: false, softwareRt: false));
        Assert.False(vm.TryCreate(out _));
        Assert.True(vm.HasValidationMessage);

        // Software RT available without hardware DXR shows fallback hint and succeeds.
        vm.ApplyCapabilities(FullCapabilities(hardwareRt: false, softwareRt: true));
        Assert.True(vm.ShowPtHardwareFallbackHint);

        vm.PtUseHardwareRayTracing = false;
        Assert.False(vm.ShowPtHardwareFallbackHint);
        Assert.True(vm.TryCreate(out var ptDraft), vm.ValidationMessage);

        var q = ptDraft!.Request.Quality!;
        Assert.Equal(RenderPipelineMode.PathTracing, q.PipelineMode);
        Assert.NotNull(q.PathTracing);
        var pt = q.PathTracing!;
        Assert.Equal(PathTracingShadingMode.PhysicalWithStyledCharacters, pt.ShadingMode);
        Assert.Equal(8, pt.SamplesPerFrame);
        Assert.Equal(6, pt.MaxBounces);
        Assert.Equal(RayGiDenoiser.Spatial, pt.Denoiser);
        Assert.Equal(25f, pt.FireflyClamp);
        Assert.False(pt.UseHardwareRayTracing);
        // Transient runtime state stripped for offline export.
        Assert.Equal(0L, pt.HistoryGeneration);
        Assert.Equal(0L, pt.CameraCutKey);
        Assert.False(pt.ResetHistory);
        Assert.False(pt.Interactive);
        // Raster-only features cleanly coerced off.
        Assert.Equal(FrameAntialiasing.Off, q.Antialiasing);
        Assert.Equal(1, q.SpatialSamples);
        Assert.Equal(ViewUpscalingMode.Off, q.EffectiveUpscaling.Mode);
        Assert.Equal(ViewTemporalUpscalingMode.Off, q.EffectiveTemporalUpscaling.Mode);
        Assert.Equal(1f, q.RenderScale);
        Assert.Equal(LightingMode.Legacy, q.EffectiveGi.Mode);
        Assert.False(q.EffectiveScreenSpaceAo.Enabled);

        var restored = SaveAndReloadDraft(ptDraft, "offline-pt");
        var reloaded = new OutputSettingsViewModel(restored);
        reloaded.ApplyCapabilities(FullCapabilities(hardwareRt: false, softwareRt: true));
        Assert.Equal(1, reloaded.PipelineModeIndex);
        Assert.Equal(2, reloaded.PtShadingModeIndex);
        Assert.Equal(8m, reloaded.PtSamplesPerFrame);
        Assert.Equal(6m, reloaded.PtMaxBounces);
        Assert.Equal((int)RayGiDenoiser.Spatial, reloaded.PtDenoiserIndex);
        Assert.Equal(25m, reloaded.PtFireflyClamp);
        Assert.False(reloaded.PtUseHardwareRayTracing);
        Assert.True(reloaded.TryCreate(out var ptSecond), reloaded.ValidationMessage);
        Assert.Equal(pt, ptSecond!.Request.Quality!.PathTracing);
    }

    [Fact]
    public void FullRayGiParametersRoundTripAndPreviewAccelerationIsAlwaysStripped()
    {
        var sourceWithPreviewAccel = new ViewQualityOptions(
            Gi: new RayGiOptions(
                Mode: LightingMode.HardwareRayTracing,
                Strength: 2.5f,
                SamplesPerPixel: 16,
                Seed: 5,
                MaxRayDistance: 200f,
                RayEpsilon: 0.002f,
                DirectScale: 1.0f,
                OcclusionStrength: 0.25f,
                OcclusionRadius: 1.25f,
                Composition: RayGiComposition.ToonPalette,
                Denoiser: RayGiDenoiser.Spatial)
            {
                ToonResponse = RayGiToonResponse.PreservePaletteBands,
                PreviewAcceleration = true
            });

        // Even without touching any GI controls, PreviewAcceleration must be stripped on export.
        var untouchedVm = new OutputSettingsViewModel(defaultQuality: sourceWithPreviewAccel);
        untouchedVm.ApplyCapabilities(FullCapabilities());
        Assert.True(untouchedVm.TryCreate(out var untouchedDraft), untouchedVm.ValidationMessage);
        Assert.NotNull(untouchedDraft!.Request.Quality!.Gi);
        Assert.False(untouchedDraft.Request.Quality.Gi!.PreviewAcceleration);
        Assert.Equal(LightingMode.HardwareRayTracing, untouchedDraft.Request.Quality.Gi.Mode);

        // Full edit of all 12 GI parameters round-trips cleanly with PreviewAcceleration == false.
        var editVm = new OutputSettingsViewModel(defaultQuality: sourceWithPreviewAccel)
        {
            GiIndex = 2, // HardwareRayTracing
            GiStrength = 3.5m,
            GiSamples = 48,
            GiCompositionIndex = (int)RayGiComposition.ToonPalette,
            GiDenoiserIndex = (int)RayGiDenoiser.TemporalSpatial,
            GiToonResponseIndex = (int)RayGiToonResponse.PreservePaletteBands,
            GiOcclusionStrength = 0.45m,
            GiOcclusionRadius = 1.75m,
            GiMaxRayDistance = 420m,
            GiDirectScale = 1.35m,
            GiRayEpsilon = 0.005m,
            GiSeed = 1337m
        };
        editVm.ApplyCapabilities(FullCapabilities());
        Assert.True(editVm.TryCreate(out var editedDraft), editVm.ValidationMessage);

        var gi = editedDraft!.Request.Quality!.Gi!;
        Assert.Equal(LightingMode.HardwareRayTracing, gi.Mode);
        Assert.Equal(3.5f, gi.Strength);
        Assert.Equal(48, gi.SamplesPerPixel);
        Assert.Equal(RayGiComposition.ToonPalette, gi.Composition);
        Assert.Equal(RayGiDenoiser.TemporalSpatial, gi.Denoiser);
        Assert.Equal(RayGiToonResponse.PreservePaletteBands, gi.ToonResponse);
        Assert.Equal(0.45f, gi.OcclusionStrength);
        Assert.Equal(1.75f, gi.OcclusionRadius);
        Assert.Equal(420f, gi.MaxRayDistance);
        Assert.Equal(1.35f, gi.DirectScale);
        Assert.Equal(0.005f, gi.RayEpsilon);
        Assert.Equal(1337u, gi.Seed);
        Assert.False(gi.PreviewAcceleration);

        var restored = SaveAndReloadDraft(editedDraft, "full-ray-gi");
        var reloaded = new OutputSettingsViewModel(restored);
        reloaded.ApplyCapabilities(FullCapabilities());
        Assert.Equal(2, reloaded.GiIndex);
        Assert.Equal(3.5m, reloaded.GiStrength);
        Assert.Equal(48m, reloaded.GiSamples);
        Assert.Equal((int)RayGiComposition.ToonPalette, reloaded.GiCompositionIndex);
        Assert.Equal((int)RayGiDenoiser.TemporalSpatial, reloaded.GiDenoiserIndex);
        Assert.Equal((int)RayGiToonResponse.PreservePaletteBands, reloaded.GiToonResponseIndex);
        Assert.Equal((decimal)0.45f, reloaded.GiOcclusionStrength);
        Assert.Equal(1.75m, reloaded.GiOcclusionRadius);
        Assert.Equal(420m, reloaded.GiMaxRayDistance);
        Assert.Equal((decimal)1.35f, reloaded.GiDirectScale);
        Assert.Equal((decimal)0.005f, reloaded.GiRayEpsilon);
        Assert.Equal(1337m, reloaded.GiSeed);
        Assert.True(reloaded.TryCreate(out var secondDraft), reloaded.ValidationMessage);
        Assert.Equal(gi, secondDraft!.Request.Quality!.Gi);
        Assert.False(secondDraft.Request.Quality.Gi!.PreviewAcceleration);
    }

    [Fact]
    public void UntouchedNullableQualityFieldsRemainNullWhenUnrelatedPropertiesChange()
    {
        var vm = new OutputSettingsViewModel(defaultQuality: new ViewQualityOptions())
        {
            Width = 1280,
            Height = 720,
            FramesPerSecond = 60,
            UseEnvironmentMipmaps = true,
            OutlineWidthScale = 1.5m
        };

        Assert.True(vm.TryCreate(out var draft), vm.ValidationMessage);
        var q = draft!.Request.Quality!;
        Assert.Null(q.Shadow);
        Assert.Null(q.ShadowFilter);
        Assert.Null(q.ShadowSoftness);
        Assert.Null(q.AnisotropicFiltering);
        Assert.Null(q.ModernV2);
        Assert.Null(q.Bloom);
        Assert.Null(q.AutoEmissive);
        Assert.Null(q.ScreenSpaceAo);
        Assert.Null(q.PathTracing);
        Assert.Null(q.Sharpening);
        Assert.Null(q.Upscaling);
        Assert.Null(q.TemporalUpscaling);
        Assert.Null(q.Gi);
        Assert.True(q.UseEnvironmentMipmaps);
        Assert.Equal(1.5f, q.PreviewOutlineWidthScale);
    }

    // =========================================================================
    // 2. Mutual Exclusions & Transparent PNG Guards
    // =========================================================================

    [Fact]
    public void TransparentPngRejectsTaaFsr1AndTemporalWhileAllowingSmaaFxaaMsaaAndAutomatic()
    {
        var vm = new OutputSettingsViewModel(
            current: null,
            currentFrame: 0,
            lastKeyframe: 0,
            hasPaletteReceiver: false,
            defaultQuality: null,
            supportsCaptureMemory: true,
            pluginService: null,
            automaticAntialiasing: FrameAntialiasing.Msaa4X);
        vm.ApplyCapabilities(FullCapabilities());
        vm.MediaKindIndex = (int)OutputMediaKind.PngImage;
        vm.TransparentBackground = true;

        // With no upscaling active, transparent PNG locks FSR1 and Temporal mode selection.
        Assert.False(vm.IsFsr1ModeEditable);
        Assert.False(vm.IsTemporalModeEditable);
        Assert.True(vm.HasUpscalingConflictHint);

        // TAA rejected on transparent PNG with exact localization key.
        vm.AntialiasingIndex = 3; // TAA
        Assert.True(vm.HasTransparentTaaConflict);
        Assert.True(vm.HasAntialiasingConflictHint);
        Assert.False(vm.TryCreate(out _));
        Assert.Equal(EditorLocalization.Text("Mda.Text.Output.TransparentRejectsTaa"), vm.ValidationMessage);

        // FSR1 rejected on transparent PNG.
        vm.AntialiasingIndex = 1; // Off
        vm.UpscalingIndex = 1; // FSR1
        Assert.False(vm.HasTransparentTaaConflict);
        Assert.True(vm.HasTransparentUpscalingConflict);
        Assert.False(vm.TryCreate(out _));

        // Temporal FSR rejected on transparent PNG.
        vm.UpscalingIndex = 0;
        vm.TemporalIndex = 1; // FSR
        Assert.True(vm.HasTransparentUpscalingConflict);
        Assert.False(vm.TryCreate(out _));

        // Temporal XeSS rejected on transparent PNG.
        vm.TemporalIndex = 2; // XeSS
        Assert.True(vm.HasTransparentUpscalingConflict);
        Assert.False(vm.TryCreate(out _));
        vm.TemporalIndex = 0;

        // Off, SMAA, FXAA, MSAA 2x/4x/8x, and Automatic (index 8) are all allowed with transparent PNG.
        int[] allowedIndices = [1, 2, 4, 5, 6, 7, vm.AntialiasingModes.Count - 1];
        foreach (int idx in allowedIndices)
        {
            vm.AntialiasingIndex = idx;
            Assert.False(vm.HasTransparentTaaConflict);
            Assert.False(vm.HasTransparentUpscalingConflict);
            Assert.True(vm.TryCreate(out var okDraft), $"AA index {idx} failed: {vm.ValidationMessage}");
            Assert.Equal(0f, okDraft!.BackgroundColor.W);
        }
    }

    [Fact]
    public void PathTracingAndTemporalLockMutuallyExclusiveControlsAndResetRenderScale()
    {
        var vm = new OutputSettingsViewModel();
        vm.ApplyCapabilities(FullCapabilities());

        // Switching to Path Tracing resets RenderScale and locks raster AA, SSAA, FSR1, Temporal, Shadows, SSAO, GI.
        vm.RenderScale = 0.75m;
        vm.PipelineModeIndex = 1; // PathTracing
        Assert.Equal(1m, vm.RenderScale);
        Assert.False(vm.IsSpatialAaEnabled);
        Assert.False(vm.IsSpatialSamplesEditable);
        Assert.False(vm.IsFsr1ModeEditable);
        Assert.False(vm.IsTemporalModeEditable);
        Assert.False(vm.IsRenderScaleEditable);
        Assert.False(vm.IsShadowResolutionEditable);
        Assert.False(vm.IsShadowEnabled);
        Assert.False(vm.IsSsaoToggleEnabled);
        Assert.False(vm.IsSsaoEditable);
        Assert.False(vm.IsGiSectionEnabled);
        Assert.False(vm.IsGiModeEditable);
        Assert.False(vm.IsGiEnabled);

        // Back to ModernV2, enabling Temporal locks AA, SSAA, FSR1, RenderScale and resets RenderScale to 1.
        vm.PipelineModeIndex = 0;
        vm.RenderScale = 0.75m;
        vm.TemporalIndex = 1; // FSR
        Assert.Equal(1m, vm.RenderScale);
        Assert.False(vm.IsSpatialAaEnabled);
        Assert.False(vm.IsSpatialSamplesEditable);
        Assert.False(vm.IsFsr1ModeEditable);
        Assert.False(vm.IsRenderScaleEditable);
        Assert.True(vm.IsShadowResolutionEditable);
        Assert.True(vm.IsGiSectionEnabled);
    }

    [Fact]
    public void ExplicitTaaOrMsaaAutoResetsSsaaFsr1TemporalWhileAutomaticAaSurvivesSpatialToggle()
    {
        var vm = new OutputSettingsViewModel(
            current: null,
            currentFrame: 0,
            lastKeyframe: 0,
            hasPaletteReceiver: false,
            defaultQuality: null,
            supportsCaptureMemory: true,
            pluginService: null,
            automaticAntialiasing: FrameAntialiasing.Msaa4X);
        vm.ApplyCapabilities(FullCapabilities());

        int automaticIdx = vm.AntialiasingModes.Count - 1;
        Assert.Equal(automaticIdx, vm.AntialiasingIndex);

        // Automatic AA survives SpatialIndex toggles without losing Automatic intent.
        vm.SpatialIndex = 3; // 4x SSAA
        Assert.Equal(automaticIdx, vm.AntialiasingIndex);
        Assert.True(vm.TryCreate(out var ssaaAutoDraft), vm.ValidationMessage);
        Assert.True(ssaaAutoDraft!.AutomaticAntialiasing);
        Assert.Equal(FrameAntialiasing.Off, ssaaAutoDraft.Request.Quality!.Antialiasing);
        Assert.Equal(4, ssaaAutoDraft.Request.Quality.SpatialSamples);

        vm.SpatialIndex = 1; // 1x Off
        Assert.Equal(automaticIdx, vm.AntialiasingIndex);
        Assert.True(vm.TryCreate(out var msaaAutoDraft), vm.ValidationMessage);
        Assert.True(msaaAutoDraft!.AutomaticAntialiasing);
        Assert.Equal(FrameAntialiasing.Msaa4X, msaaAutoDraft.Request.Quality!.Antialiasing);

        // Explicit TAA auto-resets SSAA > 1, FSR1, and Temporal.
        vm.AntialiasingIndex = 1; // Off
        vm.SpatialIndex = 3; // 4x
        vm.UpscalingIndex = 1; // FSR1
        vm.TemporalIndex = 1; // FSR
        vm.AntialiasingIndex = 3; // Explicit TAA
        Assert.Equal(1, vm.SpatialIndex);
        Assert.Equal(0, vm.UpscalingIndex);
        Assert.Equal(0, vm.TemporalIndex);

        // Explicit MSAA 4x auto-resets SSAA > 1, FSR1, and Temporal.
        vm.AntialiasingIndex = 1; // Off
        vm.SpatialIndex = 4; // 8x
        vm.UpscalingIndex = 1; // FSR1
        vm.TemporalIndex = 2; // XeSS
        vm.AntialiasingIndex = 6; // Explicit MSAA 4x
        Assert.Equal(1, vm.SpatialIndex);
        Assert.Equal(0, vm.UpscalingIndex);
        Assert.Equal(0, vm.TemporalIndex);
    }

    [Fact]
    public void DoubleSharpeningSsaoRayGiOcclusionAndRenderScaleConflictsAreDetectedAndGuarded()
    {
        var vm = new OutputSettingsViewModel();
        vm.ApplyCapabilities(FullCapabilities());

        // 1. FSR1 built-in RCAS + Standalone RCAS conflict.
        vm.UpscalingIndex = 1; // FSR1
        vm.Fsr1RcasEnabled = true;
        vm.StandaloneRcasEnabled = true;
        Assert.True(vm.HasDoubleSharpeningConflict);
        Assert.True(vm.HasSharpeningConflictHint);
        Assert.False(vm.TryCreate(out _));

        vm.StandaloneRcasEnabled = false;
        Assert.False(vm.HasDoubleSharpeningConflict);
        Assert.True(vm.TryCreate(out _), vm.ValidationMessage);
        vm.UpscalingIndex = 0;
        vm.Fsr1RcasEnabled = false;

        // 2. SSAO + Ray GI OcclusionStrength > 0 conflict & mutual editability locks.
        vm.GiIndex = 1; // SoftwareRayTracing
        vm.GiOcclusionStrength = 0.4m;
        Assert.True(vm.IsRayGiOcclusionActive);
        Assert.False(vm.IsSsaoToggleEnabled);
        Assert.False(vm.IsSsaoEditable);
        Assert.True(vm.HasSsaoConflictHint);

        vm.SsaoEnabled = true;
        Assert.False(vm.IsSsaoEditable);
        Assert.True(vm.HasGiConflictHint);
        Assert.False(vm.TryCreate(out _));

        vm.GiOcclusionStrength = 0m;
        Assert.False(vm.IsRayGiOcclusionActive);
        Assert.False(vm.IsGiOcclusionStrengthEditable);
        Assert.True(vm.IsSsaoEditable);
        Assert.True(vm.TryCreate(out _), vm.ValidationMessage);
        vm.SsaoEnabled = false;
        vm.GiIndex = 0;

        // 3. RenderScale != 1.0 conflicts with SSAA > 1 and FSR1, and auto-resets when enabling SSAA / FSR1 / Temporal.
        vm.RenderScale = 0.8m;
        vm.SpatialIndex = 3; // 4x -> auto-resets RenderScale to 1m
        Assert.Equal(1m, vm.RenderScale);
        vm.RenderScale = 0.8m;
        Assert.True(vm.HasRenderScaleConflictHint);
        Assert.False(vm.TryCreate(out _));
        vm.SpatialIndex = 1;

        vm.RenderScale = 0.8m;
        vm.UpscalingIndex = 1; // FSR1 -> auto-resets RenderScale to 1m
        Assert.Equal(1m, vm.RenderScale);
        vm.RenderScale = 0.8m;
        Assert.True(vm.HasRenderScaleConflictHint);
        Assert.False(vm.TryCreate(out _));
        vm.UpscalingIndex = 0;

        vm.RenderScale = 0.8m;
        vm.TemporalIndex = 1; // Temporal -> auto-resets RenderScale to 1m and locks editability
        Assert.Equal(1m, vm.RenderScale);
        Assert.False(vm.IsRenderScaleEditable);
        Assert.True(vm.HasRenderScaleConflictHint);
        vm.RenderScale = 0.8m;
        Assert.True(vm.HasRenderScaleConflictHint);
        Assert.True(vm.TryCreate(out var temporalDraft), vm.ValidationMessage);
        Assert.Equal(1f, temporalDraft!.Request.Quality!.RenderScale);
    }

    [Fact]
    public void ClassicEngineDisablesModernQualityControlsAndDisplaysClassicNotice()
    {
        var vm = new OutputSettingsViewModel(
            current: null,
            currentFrame: 0,
            lastKeyframe: 0,
            hasPaletteReceiver: false,
            defaultQuality: null,
            supportsCaptureMemory: false,
            pluginService: null,
            getPreviewQuality: () => ViewQualityPresets.Create(BuiltInPreviewPresetKind.High));

        Assert.True(vm.IsClassicEngine);
        Assert.False(vm.IsModernEngine);
        Assert.False(vm.SupportsCaptureMemory);
        Assert.Equal(EditorLocalization.Text("Mda.Text.Output.ClassicQualityNotice"), vm.ClassicQualityNotice);
        Assert.Equal(vm.ClassicQualityNotice, vm.QualityOverviewSummary);

        Assert.False(vm.IsModernV2Editable);
        Assert.False(vm.IsPathTracingEditable);
        Assert.False(vm.IsGiSectionEnabled);
        Assert.False(vm.IsGiModeEditable);
        Assert.False(vm.IsSpatialAaEnabled);
        Assert.False(vm.IsSpatialSamplesEditable);
        Assert.False(vm.IsFsr1ModeEditable);
        Assert.False(vm.IsTemporalModeEditable);
        Assert.False(vm.IsRenderScaleEditable);
        Assert.False(vm.IsShadowResolutionEditable);
        Assert.False(vm.IsSsaoToggleEnabled);
        Assert.False(vm.IsOutlineWidthScaleEditable);
        Assert.False(vm.IsDiffusionEditable);
        Assert.False(vm.IsBloomEditable);
        Assert.False(vm.IsAutoEmissiveEditable);
        Assert.False(vm.IsStandaloneRcasEditable);
        Assert.False(vm.CanLoadFromPreview);
        Assert.False(vm.LoadFromPreview());

        // Built-in preset application is a no-op under Classic engine.
        int aaBefore = vm.AntialiasingIndex;
        vm.ApplyBuiltInPreset(BuiltInPreviewPresetKind.High);
        Assert.Equal(aaBefore, vm.AntialiasingIndex);
    }

    // =========================================================================
    // 3. Built-in Presets, Custom Presets & LoadFromPreview
    // =========================================================================

    [Fact]
    public void BuiltInPresetsApplyStripPreviewAccelerationMatchActiveLabelAndFallbackUltraGi()
    {
        var vm = new OutputSettingsViewModel();
        vm.ApplyCapabilities(FullCapabilities(hardwareRt: true, softwareRt: true));

        vm.ApplyBuiltInPreset(BuiltInPreviewPresetKind.Performance);
        Assert.True(vm.IsPerformancePresetActive);
        Assert.Equal(vm.PresetPerformanceLabel, vm.ActivePresetLabel);
        Assert.True(vm.TryCreate(out var perfDraft), vm.ValidationMessage);
        Assert.Equal(FrameAntialiasing.Fxaa, perfDraft!.Request.Quality!.Antialiasing);

        vm.ApplyBuiltInPreset(BuiltInPreviewPresetKind.Balanced);
        Assert.True(vm.IsBalancedPresetActive);
        Assert.Equal(vm.PresetBalancedLabel, vm.ActivePresetLabel);
        Assert.True(vm.TryCreate(out var balDraft), vm.ValidationMessage);
        Assert.Equal(FrameAntialiasing.Smaa1X, balDraft!.Request.Quality!.Antialiasing);

        vm.ApplyBuiltInPreset(BuiltInPreviewPresetKind.High);
        Assert.True(vm.IsHighPresetActive);
        Assert.Equal(vm.PresetHighLabel, vm.ActivePresetLabel);
        Assert.True(vm.TryCreate(out var highDraft), vm.ValidationMessage);
        Assert.Equal(FrameAntialiasing.Taa, highDraft!.Request.Quality!.Antialiasing);

        // UltraRayTraced strips PreviewAcceleration = false AND still matches ActivePresetLabel cleanly.
        vm.ApplyBuiltInPreset(BuiltInPreviewPresetKind.UltraRayTraced);
        Assert.True(vm.IsUltraRayTracedPresetActive);
        Assert.Equal(vm.PresetUltraRayTracedLabel, vm.ActivePresetLabel);
        Assert.False(vm.HasPresetStatusNotice);
        Assert.True(vm.TryCreate(out var ultraHwDraft), vm.ValidationMessage);
        Assert.Equal(LightingMode.HardwareRayTracing, ultraHwDraft!.Request.Quality!.EffectiveGi.Mode);
        Assert.False(ultraHwDraft.Request.Quality.EffectiveGi.PreviewAcceleration);

        // Immediate fallback when HW GI unavailable, SW GI available.
        var swOnlyVm = new OutputSettingsViewModel();
        swOnlyVm.ApplyCapabilities(FullCapabilities(hardwareRt: false, softwareRt: true));
        swOnlyVm.ApplyBuiltInPreset(BuiltInPreviewPresetKind.UltraRayTraced);
        Assert.True(swOnlyVm.IsUltraRayTracedPresetActive);
        Assert.True(swOnlyVm.HasPresetStatusNotice);
        Assert.Equal(EditorLocalization.Text("Mda.Text.Preview.Preset.UltraFallbackNotice"), swOnlyVm.PresetStatusNotice);
        Assert.True(swOnlyVm.TryCreate(out var ultraSwDraft), swOnlyVm.ValidationMessage);
        Assert.Equal(LightingMode.SoftwareRayTracing, ultraSwDraft!.Request.Quality!.EffectiveGi.Mode);
        Assert.False(ultraSwDraft.Request.Quality.EffectiveGi.PreviewAcceleration);

        // Immediate fallback when neither HW nor SW GI available.
        var noGiVm = new OutputSettingsViewModel();
        noGiVm.ApplyCapabilities(FullCapabilities(hardwareRt: false, softwareRt: false));
        noGiVm.ApplyBuiltInPreset(BuiltInPreviewPresetKind.UltraRayTraced);
        Assert.True(noGiVm.IsUltraRayTracedPresetActive);
        Assert.True(noGiVm.HasPresetStatusNotice);
        Assert.Equal(EditorLocalization.Text("Mda.Text.Preview.Preset.UltraUnavailableNotice"), noGiVm.PresetStatusNotice);
        Assert.True(noGiVm.TryCreate(out var ultraOffDraft), noGiVm.ValidationMessage);
        Assert.Equal(LightingMode.Legacy, ultraOffDraft!.Request.Quality!.EffectiveGi.Mode);

        // Deferred fallback when UltraRayTraced is clicked BEFORE capabilities arrive.
        var deferredVm = new OutputSettingsViewModel();
        deferredVm.ApplyBuiltInPreset(BuiltInPreviewPresetKind.UltraRayTraced);
        Assert.Equal(2, deferredVm.GiIndex); // HardwareRayTracing pending probe
        deferredVm.ApplyCapabilities(FullCapabilities(hardwareRt: false, softwareRt: true));
        Assert.Equal(1, deferredVm.GiIndex); // SoftwareRayTracing fallback
        Assert.Equal(EditorLocalization.Text("Mda.Text.Preview.Preset.UltraFallbackNotice"), deferredVm.PresetStatusNotice);
        Assert.True(deferredVm.TryCreate(out var deferredDraft), deferredVm.ValidationMessage);
        Assert.Equal(LightingMode.SoftwareRayTracing, deferredDraft!.Request.Quality!.EffectiveGi.Mode);
    }

    [Fact]
    public void CustomPreviewPresetsLoadApplyStripPreviewAccelerationAndUpdateActivePresetLabel()
    {
        string presetsPath = TempJsonPath("custom-presets");
        try
        {
            var customQualityA = new ViewQualityOptions(
                Gi: new RayGiOptions(LightingMode.SoftwareRayTracing, Strength: 3.25f, SamplesPerPixel: 24)
                {
                    PreviewAcceleration = true
                },
                Antialiasing: FrameAntialiasing.Smaa1X,
                SmaaQuality: SmaaQuality.Ultra,
                SpatialSamples: 1,
                PipelineMode: RenderPipelineMode.ModernV2)
            {
                ModernV2 = ViewModernV2Options.Default with { ExposureEv = 1.25f },
                Shadow = new ViewShadowOptions(2048, OriginalTextureSampling.LinearClamp),
                AnisotropicFiltering = 16
            };
            var customQualityB = ViewQualityPresets.Create(BuiltInPreviewPresetKind.Balanced) with
            {
                RenderScale = 0.9f,
                PreviewOutlineWidthScale = 2.0f
            };

            var savedA = EditorPreferences.SaveCustomPreviewPreset("Anime Studio GI", customQualityA, path: presetsPath);
            var savedB = EditorPreferences.SaveCustomPreviewPreset("Crisp Outline 90%", customQualityB, path: presetsPath);

            var vm = new OutputSettingsViewModel(
                current: null,
                currentFrame: 0,
                lastKeyframe: 0,
                hasPaletteReceiver: false,
                defaultQuality: null,
                supportsCaptureMemory: true,
                pluginService: null,
                customPresetsPath: presetsPath);
            vm.ApplyCapabilities(FullCapabilities());

            Assert.True(vm.HasCustomPresets);
            Assert.Equal(2, vm.CustomPresets.Count);

            // Apply by index
            Assert.True(vm.ApplyCustomPreset(0));
            Assert.Equal(0, vm.SelectedCustomPresetIndex);
            Assert.Equal("Anime Studio GI", vm.ActivePresetLabel);
            Assert.True(vm.TryCreate(out var draftA), vm.ValidationMessage);
            Assert.Equal(LightingMode.SoftwareRayTracing, draftA!.Request.Quality!.EffectiveGi.Mode);
            Assert.False(draftA.Request.Quality.EffectiveGi.PreviewAcceleration);
            Assert.Equal(1.25f, draftA.Request.Quality.EffectiveModernV2.ExposureEv);

            // Apply by ID
            Assert.True(vm.ApplyCustomPreset(savedB.Id));
            Assert.Equal(1, vm.SelectedCustomPresetIndex);
            Assert.Equal("Crisp Outline 90%", vm.ActivePresetLabel);
            Assert.True(vm.TryCreate(out var draftB), vm.ValidationMessage);
            Assert.Equal(0.9f, draftB!.Request.Quality!.RenderScale);
            Assert.Equal(2.0f, draftB.Request.Quality.PreviewOutlineWidthScale);

            // Reload picks up newly saved custom preset and keeps selection by ID.
            _ = EditorPreferences.SaveCustomPreviewPreset("Extra Preset", customQualityB with { RenderScale = 0.8f }, path: presetsPath);
            vm.ReloadCustomPresets();
            Assert.Equal(3, vm.CustomPresets.Count);
            Assert.Equal(1, vm.SelectedCustomPresetIndex);
            Assert.Equal(savedA.Id, vm.CustomPresets[0].Id);
        }
        finally
        {
            DeleteIfExists(presetsPath);
        }
    }

    [Fact]
    public void LoadFromPreviewStripsPreviewOnlyFlagsExitsAutomaticAaAndRejectsNullOrClassic()
    {
        var previewQuality = new ViewQualityOptions(
            Gi: new RayGiOptions(LightingMode.HardwareRayTracing, Strength: 5.0f, SamplesPerPixel: 32)
            {
                PreviewAcceleration = true
            },
            Antialiasing: FrameAntialiasing.Smaa1X,
            SmaaQuality: SmaaQuality.Ultra,
            SpatialSamples: 1,
            PipelineMode: RenderPipelineMode.ModernV2,
            PathTracing: new PathTracingOptions(SamplesPerFrame: 4, MaxBounces: 5)
            {
                HistoryGeneration = 12,
                CameraCutKey = 9,
                ResetHistory = true,
                Interactive = true
            })
        {
            RenderScale = 0.85f,
            ModernV2 = ViewModernV2Options.Default with { ExposureEv = -0.5f }
        };

        var vm = new OutputSettingsViewModel(
            current: null,
            currentFrame: 0,
            lastKeyframe: 0,
            hasPaletteReceiver: false,
            defaultQuality: null,
            supportsCaptureMemory: true,
            pluginService: null,
            automaticAntialiasing: FrameAntialiasing.Msaa4X,
            getPreviewQuality: () => previewQuality);
        vm.ApplyCapabilities(FullCapabilities());

        Assert.True(vm.CanLoadFromPreview);
        Assert.Equal(vm.AntialiasingModes.Count - 1, vm.AntialiasingIndex); // Starts on Automatic

        Assert.True(vm.LoadFromPreview());
        Assert.Equal(2, vm.AntialiasingIndex); // Exited Automatic -> SMAA
        Assert.True(vm.HasPresetStatusNotice);
        Assert.Equal(EditorLocalization.Text("Mda.Text.Output.LoadFromPreviewDone"), vm.PresetStatusNotice);

        Assert.True(vm.TryCreate(out var draft), vm.ValidationMessage);
        Assert.False(draft!.AutomaticAntialiasing);
        var q = draft.Request.Quality!;
        Assert.Equal(FrameAntialiasing.Smaa1X, q.Antialiasing);
        Assert.Equal(SmaaQuality.Ultra, q.SmaaQuality);
        Assert.Equal(0.85f, q.RenderScale);
        Assert.Equal(-0.5f, q.EffectiveModernV2.ExposureEv);
        Assert.NotNull(q.Gi);
        Assert.False(q.Gi!.PreviewAcceleration);
        Assert.NotNull(q.PathTracing);
        Assert.Equal(0L, q.PathTracing!.HistoryGeneration);
        Assert.Equal(0L, q.PathTracing.CameraCutKey);
        Assert.False(q.PathTracing.ResetHistory);
        Assert.False(q.PathTracing.Interactive);

        // Null callback or callback returning null returns false.
        var noCallbackVm = new OutputSettingsViewModel();
        Assert.False(noCallbackVm.CanLoadFromPreview);
        Assert.False(noCallbackVm.LoadFromPreview());

        var nullResultVm = new OutputSettingsViewModel(
            current: null, currentFrame: 0, lastKeyframe: 0, hasPaletteReceiver: false,
            defaultQuality: null, supportsCaptureMemory: true, pluginService: null,
            getPreviewQuality: () => null);
        Assert.True(nullResultVm.CanLoadFromPreview);
        Assert.False(nullResultVm.LoadFromPreview());

        // Classic mode returns false even with non-null callback.
        var classicVm = new OutputSettingsViewModel(
            current: null, currentFrame: 0, lastKeyframe: 0, hasPaletteReceiver: false,
            defaultQuality: null, supportsCaptureMemory: false, pluginService: null,
            getPreviewQuality: () => previewQuality);
        Assert.False(classicVm.CanLoadFromPreview);
        Assert.False(classicVm.LoadFromPreview());
    }

    // =========================================================================
    // 4. Live Export Resolution VRAM & Load Estimation
    // =========================================================================

    [Fact]
    public void ResourceEstimateUpdatesWithExportResolutionQualityBudgetWarpAndClassicMode()
    {
        const ulong budget512MiB = 512UL * 1024 * 1024;
        var runtime = new EditorPreviewRuntimeInfo(
            AdapterName: "Mock RTX Adapter",
            IsWarp: false,
            Width: 1280,
            Height: 720,
            LocalVideoMemoryBudgetBytes: budget512MiB);

        var vm = new OutputSettingsViewModel(
            current: null,
            currentFrame: 0,
            lastKeyframe: 0,
            hasPaletteReceiver: false,
            defaultQuality: null,
            supportsCaptureMemory: true,
            pluginService: null,
            runtimeInfo: runtime);

        Assert.Equal("Mock RTX Adapter", vm.EstimateAdapterText);
        Assert.True(vm.EstimateHasBudget);
        Assert.Equal(budget512MiB, vm.ResourceEstimate.AdapterBudgetBytes);

        // Export resolution changes drive VRAM estimate dynamically (720p vs 4K UHD).
        vm.Width = 1280;
        vm.Height = 720;
        var est720 = vm.ResourceEstimate;
        Assert.Equal("1280 × 720", vm.EstimateExportResolutionText);

        vm.Width = 3840;
        vm.Height = 2160;
        var est4k = vm.ResourceEstimate;
        Assert.Equal("3840 × 2160", vm.EstimateExportResolutionText);
        Assert.True(est4k.EstimatedRenderBufferBytes > est720.EstimatedRenderBufferBytes);

        // Quality escalation (MSAA 8x / SSAA 4x / Path Tracing) updates estimate & triggers over-budget on 512 MiB.
        vm.AntialiasingIndex = 1; // Off
        var est4kOff = vm.ResourceEstimate;

        vm.AntialiasingIndex = 7; // MSAA 8x
        var est4kMsaa8 = vm.ResourceEstimate;
        Assert.True(est4kMsaa8.EstimatedRenderBufferBytes > est4kOff.EstimatedRenderBufferBytes);
        Assert.True(vm.EstimateIsOverBudget);

        vm.AntialiasingIndex = 1; // Off
        vm.SpatialIndex = 3; // SSAA 4x
        var est4kSsaa4 = vm.ResourceEstimate;
        Assert.True(est4kSsaa4.EstimatedRenderBufferBytes > est4kOff.EstimatedRenderBufferBytes);
        Assert.Equal(PreviewPerformanceLoadTier.Heavy, est4kSsaa4.LoadTier);

        vm.SpatialIndex = 1;
        vm.PipelineModeIndex = 1; // PathTracing
        vm.PtSamplesPerFrame = 8;
        var est4kPt = vm.ResourceEstimate;
        Assert.True(est4kPt.EstimatedRenderBufferBytes > est4kOff.EstimatedRenderBufferBytes);
        Assert.Equal(PreviewPerformanceLoadTier.Heavy, est4kPt.LoadTier);

        // WARP ignores LocalVideoMemoryBudgetBytes and marks adapter with WARP.
        var warpVm = new OutputSettingsViewModel(
            current: null, currentFrame: 0, lastKeyframe: 0, hasPaletteReceiver: false,
            defaultQuality: null, supportsCaptureMemory: true, pluginService: null,
            runtimeInfo: new EditorPreviewRuntimeInfo(
                "Microsoft Basic Render Driver",
                IsWarp: true,
                Width: 1280,
                Height: 720,
                LocalVideoMemoryBudgetBytes: 4096UL * 1024 * 1024));
        Assert.False(warpVm.EstimateHasBudget);
        Assert.Null(warpVm.ResourceEstimate.AdapterBudgetBytes);
        Assert.Contains("WARP", warpVm.EstimateAdapterText, StringComparison.Ordinal);

        // Classic engine uses classic estimate & displays ClassicQualityNotice.
        var classicVm = new OutputSettingsViewModel(
            current: null, currentFrame: 0, lastKeyframe: 0, hasPaletteReceiver: false,
            defaultQuality: null, supportsCaptureMemory: false, pluginService: null,
            runtimeInfo: runtime);
        Assert.True(classicVm.ResourceEstimate.IsClassicEngine);
        Assert.Equal(PreviewPerformanceLoadTier.Light, classicVm.EstimateLoadTier);
        Assert.False(classicVm.EstimateIsOverBudget);
        Assert.Equal(EditorLocalization.Text("Mda.Text.Output.ClassicQualityNotice"), classicVm.QualityOverviewSummary);
    }

    // =========================================================================
    // 5. Output & Video Enhancements, Audio, Capabilities & StripPreviewOnly
    // =========================================================================

    [Fact]
    public void ResolutionAndFrameRatePresetsSyncBidirectionallyAndPreserveExactRationalFps()
    {
        var vm = new OutputSettingsViewModel();

        // Resolution quick presets -> Width & Height
        (int Index, decimal Width, decimal Height)[] resCases =
        [
            (0, 1280m, 720m),
            (1, 1920m, 1080m),
            (2, 2560m, 1440m),
            (3, 3840m, 2160m),
            (4, 1080m, 1920m)
        ];
        foreach (var item in resCases)
        {
            vm.ResolutionPresetIndex = item.Index;
            Assert.Equal(item.Width, vm.Width);
            Assert.Equal(item.Height, vm.Height);
        }

        // Manual Width/Height -> Custom (5), then matching preset snaps back.
        vm.Width = 1600m;
        vm.Height = 900m;
        Assert.Equal(5, vm.ResolutionPresetIndex);
        vm.Width = 3840m;
        vm.Height = 2160m;
        Assert.Equal(3, vm.ResolutionPresetIndex);

        // Frame rate quick presets -> FramesPerSecond
        (int Index, decimal Fps)[] fpsCases =
        [
            (0, 24m),
            (1, 30m),
            (2, 60m),
            (3, 120m)
        ];
        foreach (var item in fpsCases)
        {
            vm.FrameRatePresetIndex = item.Index;
            Assert.Equal(item.Fps, vm.FramesPerSecond);
        }

        // Manual FPS -> Custom (4), then matching preset snaps back.
        vm.FramesPerSecond = 48m;
        Assert.Equal(4, vm.FrameRatePresetIndex);
        vm.FramesPerSecond = 60m;
        Assert.Equal(2, vm.FrameRatePresetIndex);

        // Exact rational 30000/1001 (29.97 NTSC) survives without rounding drift!
        var ntscRate = new OfflineFrameRate(30000, 1001);
        var ntscPreset = new ViewOutputPresetDefinition(
            "test.ntsc",
            "NTSC 29.97",
            new ViewRenderRequest(1280, 720),
            new ViewExportPreset(1920, 1080, ntscRate));
        var ntscRequest = ntscPreset.Export.CreateRequest(0, 60);
        string videoPath = Path.Combine(Path.GetTempPath(), "mda-ntsc-parity.mp4");
        var ntscDraft = new OutputSettingsDraft(
            ntscPreset,
            ntscRequest,
            OutputMediaKind.Video,
            videoPath,
            TransparentBackground: false,
            BackgroundColor: Vector4.One,
            VideoOptions: new FfmpegOutputOptions(videoPath, VideoEncoder.H264Software));

        var ntscVm = new OutputSettingsViewModel(ntscDraft);
        Assert.Equal(4, ntscVm.FrameRatePresetIndex); // Custom
        Assert.Equal(29.970m, ntscVm.FramesPerSecond);
        Assert.True(ntscVm.TryCreate(out var ntscRoundTrip), ntscVm.ValidationMessage);
        Assert.Equal(ntscRate, ntscRoundTrip!.Request.Plan.FrameRate);
    }

    [Fact]
    public void ApplyFullRangeAndApplyCurrentFrameUpdateFrameBoundsAndEndFrameFollowsAnimation()
    {
        var vm = new OutputSettingsViewModel(currentFrame: 45, lastKeyframe: 240);

        vm.ApplyCurrentFrame();
        Assert.Equal(45m, vm.StartFrame);
        Assert.Equal(45m, vm.EndFrame);
        Assert.True(vm.TryCreate(out var currentDraft), vm.ValidationMessage);
        Assert.False(currentDraft!.EndFrameFollowsAnimation);
        Assert.Equal(45u, currentDraft.Request.Plan.StartFrame);
        Assert.Equal(45u, currentDraft.Request.Plan.EndFrame);
        Assert.Equal(1L, currentDraft.Request.Plan.FrameCount);

        vm.ApplyFullRange();
        Assert.Equal(0m, vm.StartFrame);
        Assert.Equal(240m, vm.EndFrame);
        Assert.True(vm.TryCreate(out var fullDraft), vm.ValidationMessage);
        Assert.True(fullDraft!.EndFrameFollowsAnimation);
        Assert.Equal(0u, fullDraft.Request.Plan.StartFrame);
        Assert.Equal(240u, fullDraft.Request.Plan.EndFrame);
    }

    [Fact]
    public void IncludeAudioPersistsHandlesLegacyJsonAndDrivesAudioTrackStatusAndDestinationHint()
    {
        string path = TempJsonPath("include-audio");
        try
        {
            // Default IncludeAudio == true, toggles to false and persists cleanly.
            var vm = new OutputSettingsViewModel();
            Assert.True(vm.IncludeAudio);
            Assert.True(vm.IsAudioToggleEnabled);

            vm.IncludeAudio = false;
            Assert.True(vm.TryCreate(out var draftFalse), vm.ValidationMessage);
            Assert.False(draftFalse!.IncludeAudio);

            EditorPreferences.SaveOutputSettings(draftFalse, path);
            var storedFalseJson = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            Assert.False(storedFalseJson["includeAudio"]!.GetValue<bool>());

            var restoredFalse = EditorPreferences.LoadOutputSettings(out string? diag, path);
            Assert.Null(diag);
            Assert.NotNull(restoredFalse);
            Assert.False(restoredFalse!.IncludeAudio);
            Assert.False(new OutputSettingsViewModel(restoredFalse).IncludeAudio);

            // Legacy JSON without "includeAudio" loads as true.
            Assert.True(storedFalseJson.Remove("includeAudio"));
            File.WriteAllText(path, storedFalseJson.ToJsonString());
            var restoredLegacy = EditorPreferences.LoadOutputSettings(out diag, path);
            Assert.Null(diag);
            Assert.NotNull(restoredLegacy);
            Assert.True(restoredLegacy!.IncludeAudio);
            Assert.True(new OutputSettingsViewModel(restoredLegacy).IncludeAudio);

            // AudioTrackStatus & DestinationHint across None / Single Active / Single Disabled / Multiple Warning.
            var vmNone = new OutputSettingsViewModel(
                current: null, currentFrame: 0, lastKeyframe: 0, hasPaletteReceiver: false,
                defaultQuality: null, supportsCaptureMemory: true, pluginService: null,
                audioSummary: EditorSceneAudioSummary.None);
            Assert.False(vmNone.HasEnabledAudioTrack);
            Assert.False(vmNone.HasAudioTrackWarning);
            Assert.False(vmNone.HasEffectiveVideoAudio);
            Assert.Equal(EditorLocalization.Text("Mda.Text.Output.AudioTrackNone"), vmNone.AudioTrackStatus);
            Assert.Equal(EditorLocalization.Format("{0} · 无音轨", ".mp4"), vmNone.DestinationHint);

            var vmSingle = new OutputSettingsViewModel(
                current: null, currentFrame: 0, lastKeyframe: 0, hasPaletteReceiver: false,
                defaultQuality: null, supportsCaptureMemory: true, pluginService: null,
                audioSummary: new EditorSceneAudioSummary(1, "bgm.wav"));
            Assert.True(vmSingle.HasEnabledAudioTrack);
            Assert.False(vmSingle.HasAudioTrackWarning);
            Assert.True(vmSingle.HasEffectiveVideoAudio);
            Assert.Equal(EditorLocalization.Format("Mda.Text.Output.AudioTrackActive", "bgm.wav"), vmSingle.AudioTrackStatus);
            Assert.Equal(EditorLocalization.Format("Mda.Text.Output.DestinationHintWithAudio", ".mp4"), vmSingle.DestinationHint);

            vmSingle.IncludeAudio = false;
            Assert.False(vmSingle.HasEffectiveVideoAudio);
            Assert.Equal(EditorLocalization.Format("Mda.Text.Output.AudioTrackDisabledByOption", "bgm.wav"), vmSingle.AudioTrackStatus);
            Assert.Equal(EditorLocalization.Format("{0} · 无音轨", ".mp4"), vmSingle.DestinationHint);

            var vmMultiple = new OutputSettingsViewModel(
                current: null, currentFrame: 0, lastKeyframe: 0, hasPaletteReceiver: false,
                defaultQuality: null, supportsCaptureMemory: true, pluginService: null,
                audioSummary: new EditorSceneAudioSummary(3, "first.wav"));
            Assert.True(vmMultiple.HasAudioTrackWarning);
            Assert.Equal(EditorLocalization.Format("Mda.Text.Output.AudioTrackMultipleWarning", 3), vmMultiple.AudioTrackStatus);
            vmMultiple.IncludeAudio = false;
            Assert.False(vmMultiple.HasAudioTrackWarning);
        }
        finally
        {
            DeleteIfExists(path);
        }
    }

    [Fact]
    public void EditorSceneAudioInputsSummarizeHandlesNullEmptyDisabledNonAudioSingleAndMultipleTracks()
    {
        Assert.Equal(EditorSceneAudioSummary.None, EditorSceneAudioInputs.Summarize(null));
        Assert.Equal(EditorSceneAudioSummary.None, EditorSceneAudioInputs.Summarize([]));

        var disabledAudio = new SceneMediaTrack(
            Guid.NewGuid(),
            SceneMediaKind.Audio,
            SceneMediaAsset.FromBytes([1, 2, 3, 4], "disabled.wav"),
            OffsetTicks: 0,
            Enabled: false);
        var enabledVideo = new SceneMediaTrack(
            Guid.NewGuid(),
            SceneMediaKind.Video,
            SceneMediaAsset.FromBytes([1, 2, 3, 4], "bg.mp4"),
            OffsetTicks: 0,
            Enabled: true);
        var enabledImage = new SceneMediaTrack(
            Guid.NewGuid(),
            SceneMediaKind.BackgroundImage,
            SceneMediaAsset.FromBytes([1, 2, 3, 4], "bg.png"),
            OffsetTicks: 0,
            Enabled: true);

        Assert.Equal(EditorSceneAudioSummary.None, EditorSceneAudioInputs.Summarize([disabledAudio, enabledVideo, enabledImage]));

        var enabledAudio1 = new SceneMediaTrack(
            Guid.NewGuid(),
            SceneMediaKind.Audio,
            SceneMediaAsset.FromBytes([1, 2, 3, 4], "song-main.wav"),
            OffsetTicks: 0,
            Enabled: true);
        var singleSummary = EditorSceneAudioInputs.Summarize([disabledAudio, enabledVideo, enabledAudio1]);
        Assert.Equal(1, singleSummary.EnabledCount);
        Assert.True(singleSummary.HasEnabledTrack);
        Assert.False(singleSummary.HasMultipleEnabledTracks);
        Assert.Equal("song-main.wav", singleSummary.TrackName);

        var enabledAudio2 = new SceneMediaTrack(
            Guid.NewGuid(),
            SceneMediaKind.Audio,
            SceneMediaAsset.FromBytes([5, 6, 7, 8], "song-extra.wav"),
            OffsetTicks: 0,
            Enabled: true);
        // Summarize must NOT throw when >1 audio tracks are enabled.
        var multiSummary = EditorSceneAudioInputs.Summarize([enabledAudio1, enabledAudio2, disabledAudio]);
        Assert.Equal(2, multiSummary.EnabledCount);
        Assert.True(multiSummary.HasEnabledTrack);
        Assert.True(multiSummary.HasMultipleEnabledTracks);
        Assert.Equal("song-main.wav", multiSummary.TrackName);
    }

    [Fact]
    public void EditorOutputCapabilitiesClampingCacheLookupAndStripPreviewOnlyForExportWorkCorrectly()
    {
        EditorPreviewCapabilities.ClearCapabilityCache();
        try
        {
            var paths = EditorOptionalRuntimePaths.Resolve();
            const string adapter = "OutputCapTest-GPU";
            var caps4k = FullCapabilities(hardwareRt: true, softwareRt: true, adapterName: adapter);
            var caps1080 = FullCapabilities(hardwareRt: false, softwareRt: true, adapterName: adapter);

            EditorPreviewCapabilities.CacheObserved(paths, adapter, 4096, 4096, caps4k);
            EditorPreviewCapabilities.CacheObserved(paths, adapter, 1920, 1080, caps1080);

            // >4096 dimensions clamp to 4096x4096 for both TryGetCached and QueryInstalled.
            Assert.True(EditorOutputCapabilities.TryGetCached(8192, 8192, adapter, out var cachedClamped));
            Assert.Same(caps4k, cachedClamped);
            Assert.Same(caps4k, EditorOutputCapabilities.QueryInstalled(8192, 8192, adapter, forceRefresh: false, TestContext.Current.CancellationToken));

            // Non-positive dimensions fall back to 1920x1080.
            Assert.True(EditorOutputCapabilities.TryGetCached(0, -10, adapter, out var cachedFallback));
            Assert.Same(caps1080, cachedFallback);
            Assert.Same(caps1080, EditorOutputCapabilities.QueryInstalled(0, -10, adapter, forceRefresh: false, TestContext.Current.CancellationToken));

            // Uncached intermediate resolution falls back to resolution-agnostic MRU entry.
            Assert.True(EditorOutputCapabilities.TryGetCached(1280, 720, adapter, out var cachedMru));
            Assert.NotNull(cachedMru);

            // Canceled token throws before any hardware probe.
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Assert.Throws<OperationCanceledException>(() =>
                EditorOutputCapabilities.QueryInstalled(1920, 1080, "Uncached-Adapter", forceRefresh: true, cts.Token));
        }
        finally
        {
            EditorPreviewCapabilities.ClearCapabilityCache();
        }

        // EditorRenderEngineOptions.StripPreviewOnlyForExport strips PreviewAcceleration and PT runtime markers.
        var dirty = new ViewQualityOptions(
            Gi: new RayGiOptions(LightingMode.HardwareRayTracing, Strength: 6f) { PreviewAcceleration = true },
            PathTracing: new PathTracingOptions(SamplesPerFrame: 4, MaxBounces: 5)
            {
                HistoryGeneration = 77,
                CameraCutKey = 19,
                ResetHistory = true,
                Interactive = true
            });
        var stripped = EditorRenderEngineOptions.StripPreviewOnlyForExport(dirty);
        Assert.NotNull(stripped.Gi);
        Assert.False(stripped.Gi!.PreviewAcceleration);
        Assert.Equal(6f, stripped.Gi.Strength);
        Assert.NotNull(stripped.PathTracing);
        Assert.Equal(0L, stripped.PathTracing!.HistoryGeneration);
        Assert.Equal(0L, stripped.PathTracing.CameraCutKey);
        Assert.False(stripped.PathTracing.ResetHistory);
        Assert.False(stripped.PathTracing.Interactive);
        Assert.Equal(4, stripped.PathTracing.SamplesPerFrame);
        Assert.Equal(5, stripped.PathTracing.MaxBounces);

        var nullBoth = EditorRenderEngineOptions.StripPreviewOnlyForExport(new ViewQualityOptions());
        Assert.Null(nullBoth.Gi);
        Assert.Null(nullBoth.PathTracing);
    }

    // =========================================================================
    // 6. 3-Locale Parity & No Key Leakage
    // =========================================================================

    [Fact]
    public void SwitchingAllThreeLocalesHasNoKeyLeaksAndPreservesEverySelectedIndex()
    {
        string previousLanguage = EditorLocalization.CurrentLanguage;
        try
        {
            var vm = new OutputSettingsViewModel(
                current: null,
                currentFrame: 12,
                lastKeyframe: 180,
                hasPaletteReceiver: true,
                defaultQuality: EditorRenderEngineOptions.DefaultExportQuality(EditorModernRenderEngine.Instance),
                supportsCaptureMemory: true,
                pluginService: null,
                automaticAntialiasing: FrameAntialiasing.Msaa4X,
                audioSummary: new EditorSceneAudioSummary(1, "theme.wav"),
                runtimeInfo: new EditorPreviewRuntimeInfo("Test GPU", false, 1280, 720, LocalVideoMemoryBudgetBytes: 4UL * 1024 * 1024 * 1024),
                getPreviewQuality: () => ViewQualityPresets.Create(BuiltInPreviewPresetKind.High));
            vm.ApplyCapabilities(FullCapabilities());

            // Set non-zero indices (using SMAA so explicit TAA/MSAA auto-reset does not alter other indices).
            vm.MediaKindIndex = 2;
            vm.EncoderIndex = 3;
            vm.RateControlIndex = 1;
            vm.SpeedIndex = 2;
            vm.ProfileIndex = 2;
            vm.LevelIndex = 1;
            vm.ResolutionPresetIndex = 3; // 4K
            vm.FrameRatePresetIndex = 2; // 60 fps
            vm.SelectedQualityCategoryIndex = 3;
            vm.CaptureMemoryIndex = 1;
            vm.AntialiasingIndex = 2; // SMAA
            vm.SmaaIndex = 3;
            vm.SurfaceOrderIndex = 1;
            vm.SpatialIndex = 2; // 2x
            vm.UpscalingIndex = 1;
            vm.Fsr1QualityIndex = 2;
            vm.TemporalIndex = 1; // FSR
            vm.TemporalQualityIndex = 2;
            vm.ShadowResolutionIndex = 4;
            vm.ShadowFilterIndex = 2;
            vm.AnisotropicFilteringIndex = 3;
            vm.SsaoSampleCountIndex = 2;
            vm.PipelineModeIndex = 0;
            vm.V2ToneMappingIndex = 2;
            vm.PtShadingModeIndex = 2;
            vm.PtDenoiserIndex = 1;
            vm.GiIndex = 2;
            vm.GiCompositionIndex = 1;
            vm.GiDenoiserIndex = 2;
            vm.GiToonResponseIndex = 1;

            int[] SnapshotIndices() =>
            [
                vm.MediaKindIndex, vm.EncoderIndex, vm.RateControlIndex, vm.SpeedIndex,
                vm.ProfileIndex, vm.LevelIndex, vm.ResolutionPresetIndex, vm.FrameRatePresetIndex,
                vm.SelectedQualityCategoryIndex, vm.CaptureMemoryIndex, vm.AntialiasingIndex,
                vm.SmaaIndex, vm.SurfaceOrderIndex, vm.SpatialIndex, vm.UpscalingIndex,
                vm.Fsr1QualityIndex, vm.TemporalIndex, vm.TemporalQualityIndex,
                vm.ShadowResolutionIndex, vm.ShadowFilterIndex, vm.AnisotropicFilteringIndex,
                vm.SsaoSampleCountIndex, vm.PipelineModeIndex, vm.V2ToneMappingIndex,
                vm.PtShadingModeIndex, vm.PtDenoiserIndex, vm.GiIndex, vm.GiCompositionIndex,
                vm.GiDenoiserIndex, vm.GiToonResponseIndex
            ];

            int[] expectedIndices = SnapshotIndices();

            string[] newKeys =
            [
                "Mda.Text.Output.ResolutionPresetLabel",
                "Mda.Text.Output.ResolutionPreset.720p",
                "Mda.Text.Output.ResolutionPreset.1080p",
                "Mda.Text.Output.ResolutionPreset.1440p",
                "Mda.Text.Output.ResolutionPreset.4k",
                "Mda.Text.Output.ResolutionPreset.Vertical1080p",
                "Mda.Text.Output.ResolutionPreset.Custom",
                "Mda.Text.Output.FrameRatePresetLabel",
                "Mda.Text.Output.FrameRatePreset.Custom",
                "Mda.Text.Output.FrameRangeFullAction",
                "Mda.Text.Output.FrameRangeCurrentAction",
                "Mda.Text.Output.IncludeAudioLabel",
                "Mda.Text.Output.AudioTrackActive",
                "Mda.Text.Output.AudioTrackDisabledByOption",
                "Mda.Text.Output.AudioTrackNone",
                "Mda.Text.Output.AudioTrackMultipleWarning",
                "Mda.Text.Output.DestinationHintWithAudio",
                "Mda.Text.Output.QualityCat.Overview",
                "Mda.Text.Output.QualityCat.Antialiasing",
                "Mda.Text.Output.QualityCat.Shadows",
                "Mda.Text.Output.QualityCat.Pipeline",
                "Mda.Text.Output.QualityCat.Post",
                "Mda.Text.Output.LoadFromPreviewAction",
                "Mda.Text.Output.LoadFromPreviewDone",
                "Mda.Text.Output.CustomPresetPlaceholder",
                "Mda.Text.Output.CustomPresetNone",
                "Mda.Text.Output.OutlineEnabledLabel",
                "Mda.Text.Output.OutlineWidthScaleLabel",
                "Mda.Text.Output.OutlineHint",
                "Mda.Text.Output.TransparentLocksTaa",
                "Mda.Text.Output.TransparentLocksUpscaling",
                "Mda.Text.Output.EstimateResolutionLabel",
                "Mda.Text.Output.EstimateHeader",
                "Mda.Text.Output.EstimateDisclaimer",
                "Mda.Text.Output.ClassicQualityNotice",
                "Mda.Text.Output.CapabilitiesReadyFull",
                "Mda.Text.Output.PtOfflineNote"
            ];

            var resolutionPresetLabelByLang = new Dictionary<string, string>(StringComparer.Ordinal);
            string[] languages = ["zh-CN", "en", "ja"];

            foreach (string lang in languages)
            {
                EditorLocalization.SetLanguage(lang);

                // Every selected index must survive localization refresh unchanged.
                Assert.Equal(expectedIndices, SnapshotIndices());

                // Every new catalog key resolves to non-empty localized text without leaking Mda.Text.*.
                foreach (string key in newKeys)
                {
                    string resolved = EditorLocalization.Text(key);
                    Assert.False(string.IsNullOrWhiteSpace(resolved), $"Empty key {key} in {lang}");
                    Assert.DoesNotContain("Mda.Text.", resolved, StringComparison.Ordinal);
                }
                resolutionPresetLabelByLang[lang] = vm.ResolutionPresetLabel;

                string[] vmTexts =
                [
                    vm.ResolutionPresetLabel,
                    vm.FrameRatePresetLabel,
                    vm.FrameRangeFullLabel,
                    vm.FrameRangeCurrentLabel,
                    vm.IncludeAudioLabel,
                    vm.AudioTrackStatus,
                    vm.DestinationLabel,
                    vm.DestinationHint,
                    vm.Summary,
                    vm.QualityCategoryOverviewLabel,
                    vm.QualityCategoryAntialiasingLabel,
                    vm.QualityCategoryShadowsLabel,
                    vm.QualityCategoryPipelineLabel,
                    vm.QualityCategoryPostLabel,
                    vm.ClassicQualityNotice,
                    vm.FullCapabilityStatus,
                    vm.GiCapabilityStatus,
                    vm.OutlineEnabledLabel,
                    vm.OutlineWidthScaleLabel,
                    vm.OutlineHint,
                    vm.PtOfflineNote,
                    vm.LoadFromPreviewLabel,
                    vm.PresetPerformanceLabel,
                    vm.PresetBalancedLabel,
                    vm.PresetHighLabel,
                    vm.PresetUltraRayTracedLabel,
                    vm.CustomPresetPlaceholder,
                    vm.CustomPresetNoneLabel,
                    vm.ActivePresetLabel,
                    vm.QualityOverviewSummary,
                    vm.EstimateHeader,
                    vm.EstimateResolutionLabel,
                    vm.EstimateDisclaimer,
                    vm.EstimateAdapterText,
                    vm.EstimateExportResolutionText,
                    vm.EstimateInternalResolutionText,
                    vm.EstimateVramText,
                    vm.EstimateLoadTierText
                ];

                foreach (string text in vmTexts)
                {
                    Assert.False(string.IsNullOrWhiteSpace(text), $"Blank VM text in {lang}");
                    Assert.DoesNotContain("Mda.Text.", text, StringComparison.Ordinal);
                }

                IReadOnlyList<OutputSettingsChoice>[] choiceGroups =
                [
                    vm.MediaKinds,
                    vm.Encoders,
                    vm.RateControls,
                    vm.Speeds,
                    vm.Profiles,
                    vm.Levels,
                    vm.ResolutionPresets,
                    vm.FrameRatePresets,
                    vm.QualityCategories,
                    vm.AntialiasingModes,
                    vm.SmaaQualities,
                    vm.SpatialSamples,
                    vm.UpscalingModes,
                    vm.Fsr1Qualities,
                    vm.TemporalModes,
                    vm.TemporalQualities,
                    vm.ShadowResolutions,
                    vm.ShadowFilters,
                    vm.AnisotropicFilterings,
                    vm.SsaoSampleCounts,
                    vm.PipelineModes,
                    vm.V2ToneMappingModes,
                    vm.PtShadingModes,
                    vm.PtDenoisers,
                    vm.GiModes,
                    vm.GiCompositions,
                    vm.GiDenoisers,
                    vm.GiToonResponses
                ];

                foreach (var group in choiceGroups)
                {
                    Assert.NotEmpty(group);
                    foreach (var choice in group)
                    {
                        Assert.False(string.IsNullOrWhiteSpace(choice.Label), $"Blank choice label in {lang}");
                        Assert.DoesNotContain("Mda.Text.", choice.Label, StringComparison.Ordinal);
                    }
                }
            }

            // Confirm language switching actually translates between the 3 locales.
            Assert.Equal(3, resolutionPresetLabelByLang.Values.Distinct(StringComparer.Ordinal).Count());
        }
        finally
        {
            EditorLocalization.SetLanguage(previousLanguage);
        }
    }

    // =========================================================================
    // 7. Fix Round 1 Regression Tests (Critic & Challenger Findings)
    // =========================================================================

    [Fact]
    public void ResolvePhysicalStageConflict_WithTemporalPreservesNonConflictingSmaaAndFollowScene()
    {
        // Case 1: Explicit SMAA + Temporal FSR on a physical stage -> resolving disables Temporal only, keeps SMAA.
        var vmSmaa = new OutputSettingsViewModel(
            current: null,
            currentFrame: 0,
            lastKeyframe: 0,
            hasPaletteReceiver: false,
            defaultQuality: new ViewQualityOptions(Antialiasing: FrameAntialiasing.Smaa1X, SpatialSamples: 1),
            supportsCaptureMemory: true,
            pluginService: null,
            hasPhysicalStageMaterial: true);
        vmSmaa.ApplyCapabilities(FullCapabilities());
        vmSmaa.TemporalIndex = 1; // FSR
        Assert.Equal(2, vmSmaa.AntialiasingIndex); // SMAA
        Assert.True(vmSmaa.HasPhysicalStageConflict);
        Assert.True(vmSmaa.CanResolvePhysicalStageConflict);

        vmSmaa.ResolvePhysicalStageConflict();
        Assert.Equal(0, vmSmaa.TemporalIndex);
        Assert.Equal(2, vmSmaa.AntialiasingIndex); // SMAA preserved
        Assert.False(vmSmaa.HasPhysicalStageConflict);

        // Case 2: Follow-scene (null AA/Spatial) with inherited SMAA + 1x + Temporal FSR -> resolving keeps both at 0.
        var vmFollow = new OutputSettingsViewModel(
            current: null,
            currentFrame: 0,
            lastKeyframe: 0,
            hasPaletteReceiver: false,
            defaultQuality: new ViewQualityOptions(Antialiasing: null, SpatialSamples: null),
            supportsCaptureMemory: true,
            pluginService: null,
            hasPhysicalStageMaterial: true,
            inheritedAntialiasing: FrameAntialiasing.Smaa1X,
            inheritedSpatialSamples: 1);
        vmFollow.ApplyCapabilities(FullCapabilities());
        vmFollow.TemporalIndex = 1; // FSR
        Assert.Equal(0, vmFollow.AntialiasingIndex);
        Assert.Equal(0, vmFollow.SpatialIndex);
        Assert.True(vmFollow.HasPhysicalStageConflict);
        Assert.True(vmFollow.CanResolvePhysicalStageConflict);

        vmFollow.ResolvePhysicalStageConflict();
        Assert.Equal(0, vmFollow.TemporalIndex);
        Assert.Equal(0, vmFollow.AntialiasingIndex);
        Assert.Equal(0, vmFollow.SpatialIndex);
        Assert.False(vmFollow.HasPhysicalStageConflict);
    }

    [Fact]
    public void DeferredUltraRayTracedFallbackToLegacy_ResetsGiAndPreservesActivePreset()
    {
        var vm = new OutputSettingsViewModel();
        vm.ApplyBuiltInPreset(BuiltInPreviewPresetKind.UltraRayTraced);
        Assert.Equal(2, vm.GiIndex); // HardwareRayTracing while capabilities pending

        vm.ApplyCapabilities(FullCapabilities(hardwareRt: false, softwareRt: false));
        Assert.Equal(0, vm.GiIndex);
        Assert.True(vm.IsUltraRayTracedPresetActive);
        Assert.Equal(EditorLocalization.Text("Mda.Text.Preview.Preset.UltraRayTraced"), vm.ActivePresetLabel);
        Assert.Equal(EditorLocalization.Text("Mda.Text.Preview.Preset.UltraUnavailableNotice"), vm.PresetStatusNotice);

        Assert.True(vm.TryCreate(out var draft), vm.ValidationMessage);
        Assert.Equal(RayGiOptions.Off, draft!.Request.Quality!.EffectiveGi);
    }

    [Fact]
    public void RayGiTransientTemporalHistoryMarkers_StrippedOnLoadFromPreviewAndTryCreate()
    {
        var dirtyQuality = new ViewQualityOptions(
            Gi: new RayGiOptions(LightingMode.SoftwareRayTracing, Strength: 3.0f, SamplesPerPixel: 24)
            {
                PreviewAcceleration = true,
                TemporalHistoryGeneration = 55,
                TemporalCameraCutKey = 66,
                ResetTemporalHistory = true
            });

        // 1. Direct StripPreviewOnlyForExport clears all transient/preview GI markers.
        var stripped = EditorRenderEngineOptions.StripPreviewOnlyForExport(dirtyQuality);
        Assert.NotNull(stripped.Gi);
        Assert.False(stripped.Gi!.PreviewAcceleration);
        Assert.Equal(0L, stripped.Gi.TemporalHistoryGeneration);
        Assert.Equal(0L, stripped.Gi.TemporalCameraCutKey);
        Assert.False(stripped.Gi.ResetTemporalHistory);

        // 2. LoadFromPreview() + TryCreate strips markers and keeps Request.Quality == Preset.Export.Quality.
        var loadVm = new OutputSettingsViewModel(
            current: null,
            currentFrame: 0,
            lastKeyframe: 0,
            hasPaletteReceiver: false,
            defaultQuality: null,
            supportsCaptureMemory: true,
            pluginService: null,
            getPreviewQuality: () => dirtyQuality);
        loadVm.ApplyCapabilities(FullCapabilities());
        Assert.True(loadVm.LoadFromPreview());
        Assert.True(loadVm.TryCreate(out var loadedDraft), loadVm.ValidationMessage);
        Assert.Equal(loadedDraft!.Request.Quality, loadedDraft.Preset.Export.Quality);
        var loadedGi = loadedDraft.Request.Quality!.Gi;
        Assert.NotNull(loadedGi);
        Assert.False(loadedGi!.PreviewAcceleration);
        Assert.Equal(0L, loadedGi.TemporalHistoryGeneration);
        Assert.Equal(0L, loadedGi.TemporalCameraCutKey);
        Assert.False(loadedGi.ResetTemporalHistory);

        // 3. Direct constructor baseline with transient GI markers is also stripped cleanly on TryCreate.
        var directVm = new OutputSettingsViewModel(defaultQuality: dirtyQuality);
        directVm.ApplyCapabilities(FullCapabilities());
        Assert.True(directVm.TryCreate(out var directDraft), directVm.ValidationMessage);
        Assert.Equal(directDraft!.Request.Quality, directDraft.Preset.Export.Quality);
        var directGi = directDraft.Request.Quality!.Gi;
        Assert.NotNull(directGi);
        Assert.False(directGi!.PreviewAcceleration);
        Assert.Equal(0L, directGi.TemporalHistoryGeneration);
        Assert.Equal(0L, directGi.TemporalCameraCutKey);
        Assert.False(directGi.ResetTemporalHistory);
    }

    [Fact]
    public void NeedsCapabilitiesForApply_ReflectsReadyStateAndBeginCapabilitiesProbe()
    {
        // GI-enabled ViewModel
        var giVm = new OutputSettingsViewModel { GiIndex = 1 };
        Assert.False(giVm.CapabilitiesReady);
        Assert.True(giVm.NeedsCapabilitiesForApply);

        giVm.ApplyCapabilities(FullCapabilities());
        Assert.True(giVm.CapabilitiesReady);
        Assert.False(giVm.NeedsCapabilitiesForApply);

        giVm.BeginCapabilitiesProbe();
        Assert.False(giVm.CapabilitiesReady);
        Assert.True(giVm.NeedsCapabilitiesForApply);

        // Path-Tracing-enabled ViewModel
        var ptVm = new OutputSettingsViewModel { PipelineModeIndex = 1 };
        Assert.False(ptVm.CapabilitiesReady);
        Assert.True(ptVm.NeedsCapabilitiesForApply);

        ptVm.ApplyCapabilities(FullCapabilities());
        Assert.True(ptVm.CapabilitiesReady);
        Assert.False(ptVm.NeedsCapabilitiesForApply);

        ptVm.BeginCapabilitiesProbe();
        Assert.False(ptVm.CapabilitiesReady);
        Assert.True(ptVm.NeedsCapabilitiesForApply);
    }

    [Fact]
    public void ClassicEngine_RejectsUnsupportedModernQualityOptions()
    {
        string expectedNotice = EditorLocalization.Text("Mda.Text.Output.ClassicQualityNotice");
        var classicQuality = new ViewQualityOptions(
            Antialiasing: FrameAntialiasing.Off,
            SpatialSamples: 1,
            SurfaceOrder: SurfaceDrawOrder.Original);

        // Compatible Classic quality still succeeds.
        var okVm = new OutputSettingsViewModel(defaultQuality: classicQuality, supportsCaptureMemory: false);
        Assert.True(okVm.TryCreate(out _), okVm.ValidationMessage);

        // SMAA rejected
        var smaaVm = new OutputSettingsViewModel(defaultQuality: classicQuality, supportsCaptureMemory: false)
        {
            AntialiasingIndex = 2
        };
        smaaVm.ApplyCapabilities(FullCapabilities());
        Assert.False(smaaVm.TryCreate(out _));
        Assert.Equal(expectedNotice, smaaVm.ValidationMessage);

        // SSAA 2x rejected
        var ssaaVm = new OutputSettingsViewModel(defaultQuality: classicQuality, supportsCaptureMemory: false)
        {
            SpatialIndex = 2
        };
        ssaaVm.ApplyCapabilities(FullCapabilities());
        Assert.False(ssaaVm.TryCreate(out _));
        Assert.Equal(expectedNotice, ssaaVm.ValidationMessage);

        // Diffusion rejected
        var diffusionVm = new OutputSettingsViewModel(defaultQuality: classicQuality, supportsCaptureMemory: false)
        {
            DiffusionEnabled = true
        };
        diffusionVm.ApplyCapabilities(FullCapabilities());
        Assert.False(diffusionVm.TryCreate(out _));
        Assert.Equal(expectedNotice, diffusionVm.ValidationMessage);

        // Path Tracing rejected
        var ptVm = new OutputSettingsViewModel(defaultQuality: classicQuality, supportsCaptureMemory: false)
        {
            PipelineModeIndex = 1
        };
        ptVm.ApplyCapabilities(FullCapabilities());
        Assert.False(ptVm.TryCreate(out _));
        Assert.Equal(expectedNotice, ptVm.ValidationMessage);

        // Ray GI rejected
        var giVm = new OutputSettingsViewModel(defaultQuality: classicQuality, supportsCaptureMemory: false)
        {
            GiIndex = 1
        };
        giVm.ApplyCapabilities(FullCapabilities());
        Assert.False(giVm.TryCreate(out _));
        Assert.Equal(expectedNotice, giVm.ValidationMessage);
    }

    [Fact]
    public void MidKeystrokeNullInputs_DoNotDeadlockGiOcclusionOrRenderScale()
    {
        // GI occlusion strength cleared or negative mid-keystroke stays editable under SSAO until explicitly set to 0.
        var giVm = new OutputSettingsViewModel
        {
            GiIndex = 1,
            SsaoEnabled = true,
            GiOcclusionStrength = 0.5m
        };
        giVm.ApplyCapabilities(FullCapabilities());
        Assert.True(giVm.IsGiOcclusionStrengthEditable);

        giVm.GiOcclusionStrength = null;
        Assert.True(giVm.IsGiOcclusionStrengthEditable);

        giVm.GiOcclusionStrength = -0.1m;
        Assert.True(giVm.IsGiOcclusionStrengthEditable);

        giVm.GiOcclusionStrength = 0m;
        Assert.False(giVm.IsGiOcclusionStrengthEditable);
        Assert.True(giVm.IsSsaoEditable);
        Assert.True(giVm.TryCreate(out _), giVm.ValidationMessage);

        // RenderScale cleared mid-keystroke under SSAA 2x stays editable until explicitly set to 1.
        var ssaaVm = new OutputSettingsViewModel
        {
            SpatialIndex = 2,
            RenderScale = 0.75m
        };
        Assert.True(ssaaVm.IsRenderScaleEditable);

        ssaaVm.RenderScale = null;
        Assert.True(ssaaVm.IsRenderScaleEditable);

        ssaaVm.RenderScale = 1m;
        Assert.False(ssaaVm.IsRenderScaleEditable);
        Assert.True(ssaaVm.TryCreate(out _), ssaaVm.ValidationMessage);

        // RenderScale cleared mid-keystroke under FSR 1 stays editable until explicitly set to 1.
        var fsrVm = new OutputSettingsViewModel
        {
            UpscalingIndex = 1,
            RenderScale = 0.75m
        };
        fsrVm.ApplyCapabilities(FullCapabilities());
        Assert.True(fsrVm.IsRenderScaleEditable);

        fsrVm.RenderScale = null;
        Assert.True(fsrVm.IsRenderScaleEditable);

        fsrVm.RenderScale = 1m;
        Assert.False(fsrVm.IsRenderScaleEditable);
        Assert.True(fsrVm.TryCreate(out _), fsrVm.ValidationMessage);
    }

    [Fact]
    public void PropertyChanged_SeesUpdatedStateBeforeNotification()
    {
        // 1. V2ExposureEv = null on a ModernV2 == null baseline sets _hasExplicitModernV2 before firing PropertyChanged.
        var v2Vm = new OutputSettingsViewModel(defaultQuality: new ViewQualityOptions());
        bool v2Notified = false;
        bool? v2TryCreateInHandler = null;
        v2Vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(OutputSettingsViewModel.V2ExposureEv))
            {
                v2Notified = true;
                v2TryCreateInHandler = v2Vm.TryCreate(out OutputSettingsDraft? _);
            }
        };
        v2Vm.V2ExposureEv = null;
        Assert.True(v2Notified);
        Assert.False(v2TryCreateInHandler);

        // 2. TemporalIndex = 2 (XeSS) updates TemporalQualities and TemporalQualityIndex before notifying TemporalIndex.
        var temporalVm = new OutputSettingsViewModel();
        temporalVm.ApplyCapabilities(FullCapabilities());
        bool temporalNotified = false;
        int observedTemporalQualitiesCount = -1;
        int observedTemporalQualityIndex = -1;
        temporalVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(OutputSettingsViewModel.TemporalIndex))
            {
                temporalNotified = true;
                observedTemporalQualitiesCount = temporalVm.TemporalQualities.Count;
                observedTemporalQualityIndex = temporalVm.TemporalQualityIndex;
            }
        };
        temporalVm.TemporalIndex = 2; // XeSS (6 supported qualities in FullCapabilities, NativeAa at index 5)
        Assert.True(temporalNotified);
        Assert.Equal(6, observedTemporalQualitiesCount);
        Assert.Equal(5, observedTemporalQualityIndex);

        // 3. ResolutionPresetIndex = 3 (4K) updates Width & Height before notifying ResolutionPresetIndex.
        var resVm = new OutputSettingsViewModel();
        bool resNotified = false;
        decimal? observedW = null, observedH = null;
        resVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(OutputSettingsViewModel.ResolutionPresetIndex))
            {
                resNotified = true;
                observedW = resVm.Width;
                observedH = resVm.Height;
            }
        };
        resVm.ResolutionPresetIndex = 3; // 4K UHD
        Assert.True(resNotified);
        Assert.Equal(3840m, observedW);
        Assert.Equal(2160m, observedH);

        // 4. FrameRatePresetIndex = 2 (60 fps) updates FramesPerSecond before notifying FrameRatePresetIndex.
        var fpsVm = new OutputSettingsViewModel();
        bool fpsNotified = false;
        decimal? observedFps = null;
        fpsVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(OutputSettingsViewModel.FrameRatePresetIndex))
            {
                fpsNotified = true;
                observedFps = fpsVm.FramesPerSecond;
            }
        };
        fpsVm.FrameRatePresetIndex = 2; // 60 fps
        Assert.True(fpsNotified);
        Assert.Equal(60m, observedFps);

        // 5. EndFrame clears _endFrameFollowsAnimation before notifying EndFrame.
        var rangeVm = new OutputSettingsViewModel(currentFrame: 0, lastKeyframe: 100);
        bool endFrameNotified = false;
        bool? observedEndFrameFollows = null;
        rangeVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(OutputSettingsViewModel.EndFrame))
            {
                endFrameNotified = true;
                Assert.True(rangeVm.TryCreate(out var draft), rangeVm.ValidationMessage);
                observedEndFrameFollows = draft!.EndFrameFollowsAnimation;
            }
        };
        rangeVm.EndFrame = 50m;
        Assert.True(endFrameNotified);
        Assert.False(observedEndFrameFollows);
    }

    [Fact]
    public void TryCreate_CatchesPathTooLongDestinationCleanly()
    {
        var vm = new OutputSettingsViewModel
        {
            Destination = new string('a', 40_000) + ".mp4"
        };

        Assert.False(vm.TryCreate(out var draft));
        Assert.Null(draft);
        Assert.True(vm.HasValidationMessage);
        Assert.False(string.IsNullOrWhiteSpace(vm.ValidationMessage));
    }

    [Fact]
    public void BeginCapabilitiesProbe_PreservesXeSsQualitySelectionAcrossRefresh()
    {
        // Case A: FullCapabilities() omits UltraQualityPlus (5) -> [0,1,2,3,4,6], NativeAa at index 5.
        var vmA = new OutputSettingsViewModel();
        vmA.ApplyCapabilities(FullCapabilities());
        vmA.TemporalIndex = 2; // XeSS
        vmA.TemporalQualityIndex = 5; // NativeAa
        var estBeforeA = vmA.ResourceEstimate;

        vmA.BeginCapabilitiesProbe();
        Assert.Equal(6, vmA.TemporalQualities.Count);
        Assert.Equal(5, vmA.TemporalQualityIndex);
        Assert.Equal(estBeforeA.RenderWidth, vmA.ResourceEstimate.RenderWidth);
        Assert.Equal(estBeforeA.RenderHeight, vmA.ResourceEstimate.RenderHeight);

        vmA.ApplyCapabilities(FullCapabilities());
        Assert.Equal(6, vmA.TemporalQualities.Count);
        Assert.Equal(5, vmA.TemporalQualityIndex);
        Assert.True(vmA.TryCreate(out var draftA), vmA.ValidationMessage);
        Assert.Equal(ViewXeSsQuality.NativeAa, draftA!.Request.Quality!.EffectiveTemporalUpscaling.XeSsQuality);

        // Case B: Partial XeSS subset [Performance(1), Balanced(2), Quality(3)] -> Quality at index 2.
        var partialCaps = new EditorPreviewCapabilities(
            Gi: new ViewRayGiCapabilitiesSnapshot(true, 66, true, true, true),
            SpatialUpscalingAvailable: true,
            XeSs: new ViewTemporalUpscalerProbeResult(
                Available: true,
                SupportedQualities:
                [
                    (int)ViewXeSsQuality.Performance,
                    (int)ViewXeSsQuality.Balanced,
                    (int)ViewXeSsQuality.Quality
                ]))
        {
            AdapterName = "Partial XeSS GPU"
        };

        var vmB = new OutputSettingsViewModel();
        vmB.ApplyCapabilities(partialCaps);
        vmB.TemporalIndex = 2; // XeSS
        vmB.TemporalQualityIndex = 2; // Quality
        var estBeforeB = vmB.ResourceEstimate;

        vmB.BeginCapabilitiesProbe();
        Assert.Equal(3, vmB.TemporalQualities.Count);
        Assert.Equal(2, vmB.TemporalQualityIndex);
        Assert.Equal(estBeforeB.RenderWidth, vmB.ResourceEstimate.RenderWidth);
        Assert.Equal(estBeforeB.RenderHeight, vmB.ResourceEstimate.RenderHeight);

        vmB.ApplyCapabilities(partialCaps);
        Assert.Equal(3, vmB.TemporalQualities.Count);
        Assert.Equal(2, vmB.TemporalQualityIndex);
        Assert.True(vmB.TryCreate(out var draftB), vmB.ValidationMessage);
        Assert.Equal(ViewXeSsQuality.Quality, draftB!.Request.Quality!.EffectiveTemporalUpscaling.XeSsQuality);
    }

    [Fact]
    public void RuntimeInfoWithBlankAdapter_StillHonorsCapabilityIsWarp()
    {
        var vm = new OutputSettingsViewModel(
            current: null,
            currentFrame: 0,
            lastKeyframe: 0,
            hasPaletteReceiver: false,
            defaultQuality: null,
            supportsCaptureMemory: true,
            pluginService: null,
            runtimeInfo: new EditorPreviewRuntimeInfo(null, IsWarp: false, Width: 1280, Height: 720));

        vm.ApplyCapabilities(new EditorPreviewCapabilities
        {
            IsWarp = true,
            AdapterName = "Microsoft Basic Render Driver",
            LocalVideoMemoryBudgetBytes = 4UL << 30
        });

        Assert.Null(vm.ResourceEstimate.AdapterBudgetBytes);
        Assert.False(vm.EstimateHasBudget);
        Assert.Contains("WARP", vm.EstimateAdapterText, StringComparison.Ordinal);
    }
}
