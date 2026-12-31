// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Yukiori.Core;
using Yukiori.ViewOutput;
using static Mda.App.EditorLocalization;

namespace Mda.App;

public sealed partial class OutputSettingsViewModel
{
    private static readonly int[] SpatialValues = [1, 2, 4, 8, 16, 32];
    private static readonly LightingMode[] GiValues = [LightingMode.Legacy, LightingMode.SoftwareRayTracing, LightingMode.HardwareRayTracing];
    private static readonly ViewTemporalUpscalingMode[] TemporalValues = [ViewTemporalUpscalingMode.Off, ViewTemporalUpscalingMode.Fsr, ViewTemporalUpscalingMode.XeSs];
    private static readonly FrameAntialiasing?[] AntialiasingValues =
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
    private static readonly int[] ShadowResolutionValues = [0, 512, 1024, 2048, 4096];
    private static readonly ShadowFilterMode[] ShadowFilterValues = [ShadowFilterMode.Linear, ShadowFilterMode.Point, ShadowFilterMode.PcfSoft];
    private static readonly int[] AnisotropicValues = [1, 2, 4, 8, 16];
    private static readonly int[] SsaoSampleCountValues = [4, 8, 16];
    private static readonly RenderPipelineMode[] PipelineModeValues = [RenderPipelineMode.ModernV2, RenderPipelineMode.PathTracing];
    private static readonly ModernV2ToneMappingMode[] ToneMappingValues =
    [
        ModernV2ToneMappingMode.GtUchimura,
        ModernV2ToneMappingMode.PbrNeutral,
        ModernV2ToneMappingMode.AgX,
        ModernV2ToneMappingMode.None
    ];
    private static readonly PathTracingShadingMode[] PtShadingModeValues =
    [
        PathTracingShadingMode.ToonHybrid,
        PathTracingShadingMode.Physical,
        PathTracingShadingMode.PhysicalWithStyledCharacters
    ];

    private int _selectedQualityCategoryIndex;
    private int _captureMemoryIndex;
    private int _antialiasingIndex, _smaaIndex, _spatialIndex, _surfaceOrderIndex;
    private int _upscalingIndex, _fsr1QualityIndex, _temporalIndex, _temporalQualityIndex;
    private int _shadowResolutionIndex, _shadowFilterIndex, _anisotropicFilteringIndex, _ssaoSampleCountIndex;
    private int _pipelineModeIndex, _v2ToneMappingIndex, _ptShadingModeIndex, _ptDenoiserIndex;
    private int _giIndex, _giCompositionIndex, _giDenoiserIndex, _giToonResponseIndex;

    private decimal? _renderScale = 1m;
    private decimal? _standaloneRcasSharpness = 0.2m;
    private decimal? _fsr1RcasSharpness = 0.2m;
    private decimal? _shadowSoftness = 1m;
    private decimal? _ssaoStrength = 0.4m, _ssaoRadius = 1m;
    private decimal? _outlineWidthScale = 1m;
    private decimal? _v2ExposureEv = 0m, _v2LightingFeedbackStrength = 1m;
    private decimal? _v2HairOnFaceShadowStrength = 0.85m, _v2EyeOverHairOpacity = 0.45m, _v2ContactShadowStrength = 0.48m;
    private decimal? _v2ChromaticAmbientTintStrength = 0.45m, _v2AmbientFloorConvergence = 0.65m, _v2DarkSceneAmbientFloor = 0.06m;
    private decimal? _v2RimStrength = 0.35m, _v2TerminatorWarmBandStrength = 0.18m, _v2ShadowHueShift = 0.08m;
    private decimal? _v2HairAnisotropicSpecularStrength = 0.35m, _v2MultiLightMaxContribution = 0.85m;
    private decimal? _ptSamplesPerFrame = 1m, _ptMaxBounces = 4m, _ptFireflyClamp = 10m;
    private decimal? _giStrength = 4m, _giSamples = 16m, _giOcclusionStrength = 0m, _giOcclusionRadius = 1m;
    private decimal? _giMaxRayDistance = 1000m, _giDirectScale = 1m, _giRayEpsilon = 0.002m, _giSeed = 1m;
    private decimal? _diffusionStrength = 0.7m, _diffusionExtent = 0.002m;
    private decimal? _bloomThreshold = 1.05m, _bloomIntensity = 0.25m, _bloomScatter = 0.65m;
    private decimal? _autoEmissiveIntensity = 1.5m, _autoEmissiveThreshold = 0.65m;

    private bool _standaloneRcasEnabled, _fsr1RcasEnabled;
    private bool _ssaoEnabled, _useEnvironmentMipmaps, _outlineEnabled = true;
    private bool _v2HairOnFaceShadow = true, _v2EyeOverHairStencil = true, _v2ContactShadow = true;
    private bool _v2PerCharacterShadow = true, _v2SceneCsm = true, _v2SphereNormalFace = true;
    private bool _v2SmoothNormalOutline = true, _v2CharacterMipmaps = true, _v2EnableToonMultiLightBanding = true;
    private bool _ptUseHardwareRayTracing = true;
    private bool _diffusionEnabled, _bloomEnabled, _autoEmissiveEnabled;

    private bool _hasExplicitShadow, _hasExplicitShadowFilter, _hasExplicitShadowSoftness;
    private bool _hasExplicitAnisotropicFiltering, _hasExplicitSharpening, _hasExplicitSsao;
    private bool _hasExplicitPathTracing, _hasExplicitModernV2, _hasExplicitBloom, _hasExplicitAutoEmissive;

    private ViewTemporalUpscalingOptions _loadedTemporalBaseline = ViewTemporalUpscalingOptions.Off;
    private IReadOnlyList<OutputSettingsChoice> _temporalQualities = [];
    private int[] _temporalQualityValues = [];
    private bool _temporalQualitiesAreXeSs;
    private bool _temporalQualitiesReplaced;
    private EditorPreviewCapabilities _giCapabilities = new();
    private bool _giCapabilitiesReady;
    private bool _pendingUltraGiFallback;

    private bool IsAutomaticAa => _automaticAntialiasing.HasValue && AntialiasingIndex == AntialiasingModes.Count - 1;

    private IReadOnlyList<OutputSettingsChoice> BuildAntialiasingChoices()
    {
        var aaModes = new List<OutputSettingsChoice>
        {
            new(() => Text("沿用场景")),
            new(() => Text("Mda.Text.Context.OptionOff")),
            new(() => "SMAA"),
            new(() => Text("Mda.Text.Preview.AaTaa")),
            new(() => Text("Mda.Text.Preview.AaFxaa")),
            new(() => Text("Mda.Text.Preview.AaMsaa2x")),
            new(() => Text("Mda.Text.Preview.AaMsaa4x")),
            new(() => Text("Mda.Text.Preview.AaMsaa8x"))
        };
        if (_automaticAntialiasing.HasValue)
            aaModes.Add(new(() => Text("自动")));
        return aaModes.AsReadOnly();
    }

    private void LoadQualityFromOptions(ViewQualityOptions options, bool disableAutomaticAa, bool resetCustomPresetSelection = true)
    {
        bool prevRefreshing = _refreshingLocalization;
        _refreshingLocalization = true;
        try
        {
            _sourceQuality = HasGiTransientState(options.Gi)
                ? options with { Gi = StripGiTransientState(options.Gi!) }
                : options;
            _loadedTemporalBaseline = options.EffectiveTemporalUpscaling;

            _hasExplicitShadow = options.Shadow is not null;
            _hasExplicitShadowFilter = options.ShadowFilter is not null;
            _hasExplicitShadowSoftness = options.ShadowSoftness is not null;
            _hasExplicitAnisotropicFiltering = options.AnisotropicFiltering is not null;
            _hasExplicitSharpening = options.Sharpening is not null;
            _hasExplicitSsao = options.ScreenSpaceAo is not null;
            _hasExplicitPathTracing = options.PathTracing is not null;
            _hasExplicitModernV2 = options.ModernV2 is not null;
            _hasExplicitBloom = options.Bloom is not null;
            _hasExplicitAutoEmissive = options.AutoEmissive is not null;

            bool useAutomatic = !disableAutomaticAa && _automaticAntialiasing.HasValue;
            if (useAutomatic)
            {
                _antialiasingIndex = AntialiasingModes.Count - 1;
            }
            else
            {
                int aaIdx = Array.IndexOf(AntialiasingValues, options.Antialiasing);
                _antialiasingIndex = aaIdx >= 0 ? aaIdx : 0;
            }

            _smaaIndex = options.SmaaQuality is { } smaa ? (int)smaa + 1 : 0;
            _surfaceOrderIndex = options.SurfaceOrder == SurfaceDrawOrder.OpaqueFirst ? 0 : 1;
            _spatialIndex = options.SpatialSamples is { } samples ? Array.IndexOf(SpatialValues, samples) + 1 : 0;
            _renderScale = (decimal)options.RenderScale;

            var sharpening = options.EffectiveSharpening;
            _standaloneRcasEnabled = sharpening.Enabled;
            _standaloneRcasSharpness = (decimal)sharpening.Sharpness;

            var upscaling = options.EffectiveUpscaling;
            _upscalingIndex = upscaling.Mode == ViewUpscalingMode.Fsr1 ? 1 : 0;
            _fsr1QualityIndex = (int)upscaling.QualityPreset;
            _fsr1RcasEnabled = upscaling.EnableRcas;
            _fsr1RcasSharpness = (decimal)upscaling.RcasSharpness;

            _temporalIndex = Math.Max(0, Array.IndexOf(TemporalValues, _loadedTemporalBaseline.Mode));
            int initialTemporalQualityValue = options.EffectiveTemporalUpscaling.Mode switch
            {
                ViewTemporalUpscalingMode.XeSs => (int)options.EffectiveTemporalUpscaling.XeSsQuality,
                _ => (int)options.EffectiveTemporalUpscaling.QualityPreset
            };
            SyncTemporalQualities(initialTemporalQualityValue, notify: false);

            var shadow = options.EffectiveShadow;
            _shadowResolutionIndex = Math.Max(0, Array.IndexOf(ShadowResolutionValues, shadow.Resolution));
            var resolvedShadowFilter = options.ShadowFilter
                ?? (shadow.Sampling == OriginalTextureSampling.PointClamp ? ShadowFilterMode.Point : ShadowFilterMode.Linear);
            _shadowFilterIndex = Math.Max(0, Array.IndexOf(ShadowFilterValues, resolvedShadowFilter));
            _shadowSoftness = (decimal)options.EffectiveShadowSoftness;
            _anisotropicFilteringIndex = Math.Max(0, Array.IndexOf(AnisotropicValues, options.EffectiveAnisotropicFiltering));

            var ssao = options.EffectiveScreenSpaceAo;
            _ssaoEnabled = ssao.Enabled;
            _ssaoStrength = (decimal)ssao.Strength;
            _ssaoRadius = (decimal)ssao.Radius;
            _ssaoSampleCountIndex = Math.Max(0, Array.IndexOf(SsaoSampleCountValues, ssao.SampleCount));

            _useEnvironmentMipmaps = options.UseEnvironmentMipmaps;
            _outlineEnabled = options.PreviewOutlineEnabled;
            _outlineWidthScale = (decimal)options.PreviewOutlineWidthScale;

            _pipelineModeIndex = Math.Max(0, Array.IndexOf(PipelineModeValues, options.PipelineMode));
            var pt = options.EffectivePathTracing;
            _ptShadingModeIndex = Math.Max(0, Array.IndexOf(PtShadingModeValues, pt.ShadingMode));
            _ptSamplesPerFrame = pt.SamplesPerFrame;
            _ptMaxBounces = pt.MaxBounces;
            _ptFireflyClamp = (decimal)pt.FireflyClamp;
            _ptDenoiserIndex = (int)pt.Denoiser;
            _ptUseHardwareRayTracing = pt.UseHardwareRayTracing;

            var v2 = options.EffectiveModernV2;
            _v2ToneMappingIndex = Math.Max(0, Array.IndexOf(ToneMappingValues, v2.ToneMapping));
            _v2ExposureEv = (decimal)v2.ExposureEv;
            _v2LightingFeedbackStrength = (decimal)v2.LightingFeedbackStrength;
            _v2HairOnFaceShadow = v2.HairOnFaceShadow;
            _v2HairOnFaceShadowStrength = (decimal)v2.HairOnFaceShadowStrength;
            _v2EyeOverHairStencil = v2.EyeOverHairStencil;
            _v2EyeOverHairOpacity = (decimal)v2.EyeOverHairOpacity;
            _v2ContactShadow = v2.ContactShadow;
            _v2ContactShadowStrength = (decimal)v2.ContactShadowStrength;
            _v2PerCharacterShadow = v2.PerCharacterShadow;
            _v2SceneCsm = v2.SceneCsm;
            _v2SphereNormalFace = v2.SphereNormalFace;
            _v2SmoothNormalOutline = v2.SmoothNormalOutline;
            _v2CharacterMipmaps = v2.CharacterMipmaps;
            _v2ChromaticAmbientTintStrength = (decimal)v2.ChromaticAmbientTintStrength;
            _v2AmbientFloorConvergence = (decimal)v2.AmbientFloorConvergence;
            _v2DarkSceneAmbientFloor = (decimal)v2.DarkSceneAmbientFloor;
            _v2RimStrength = (decimal)v2.RimStrength;
            _v2TerminatorWarmBandStrength = (decimal)v2.TerminatorWarmBandStrength;
            _v2ShadowHueShift = (decimal)v2.ShadowHueShift;
            _v2HairAnisotropicSpecularStrength = (decimal)v2.HairAnisotropicSpecularStrength;
            _v2EnableToonMultiLightBanding = v2.EnableToonMultiLightBanding;
            _v2MultiLightMaxContribution = (decimal)v2.MultiLightMaxContribution;

            var gi = options.EffectiveGi;
            _giIndex = Math.Max(0, Array.IndexOf(GiValues, gi.Mode));
            _giStrength = (decimal)gi.Strength;
            _giSamples = gi.SamplesPerPixel;
            _giCompositionIndex = (int)gi.Composition;
            _giDenoiserIndex = (int)gi.Denoiser;
            _giToonResponseIndex = (int)gi.ToonResponse;
            _giOcclusionStrength = (decimal)gi.OcclusionStrength;
            _giOcclusionRadius = (decimal)gi.OcclusionRadius;
            _giMaxRayDistance = (decimal)gi.MaxRayDistance;
            _giDirectScale = (decimal)gi.DirectScale;
            _giRayEpsilon = (decimal)gi.RayEpsilon;
            _giSeed = gi.Seed;

            var diffusion = options.EffectiveDiffusion;
            _diffusionEnabled = diffusion.Enabled;
            _diffusionStrength = (decimal)diffusion.Strength;
            _diffusionExtent = (decimal)diffusion.Extent;

            var bloom = options.EffectiveBloom;
            _bloomEnabled = bloom.Enabled;
            _bloomThreshold = (decimal)bloom.Threshold;
            _bloomIntensity = (decimal)bloom.Intensity;
            _bloomScatter = (decimal)bloom.Scatter;

            var autoEmissive = options.EffectiveAutoEmissive;
            _autoEmissiveEnabled = autoEmissive.Enabled;
            _autoEmissiveIntensity = (decimal)autoEmissive.Intensity;
            _autoEmissiveThreshold = (decimal)autoEmissive.Threshold;

            if (resetCustomPresetSelection)
            {
                bool prevSuppress = _suppressCustomPresetApply;
                _suppressCustomPresetApply = true;
                try
                {
                    _selectedCustomPresetIndex = -1;
                    _appliedCustomPresetQuality = null;
                }
                finally { _suppressCustomPresetApply = prevSuppress; }
            }
        }
        finally { _refreshingLocalization = prevRefreshing; }
    }

    // Quality Categories (0..4)
    public IReadOnlyList<OutputSettingsChoice> QualityCategories { get; } =
    [
        new(() => Text("Mda.Text.Output.QualityCat.Overview")),
        new(() => Text("Mda.Text.Output.QualityCat.Antialiasing")),
        new(() => Text("Mda.Text.Output.QualityCat.Shadows")),
        new(() => Text("Mda.Text.Output.QualityCat.Pipeline")),
        new(() => Text("Mda.Text.Output.QualityCat.Post"))
    ];

    public int SelectedQualityCategoryIndex
    {
        get => _selectedQualityCategoryIndex;
        set
        {
            if (_refreshingLocalization) return;
            int clamped = Math.Clamp(value, 0, 4);
            if (_selectedQualityCategoryIndex == clamped) return;
            _selectedQualityCategoryIndex = clamped;
            Changed(nameof(SelectedQualityCategoryIndex));
            Changed(nameof(IsQualityCategoryOverview));
            Changed(nameof(IsQualityCategoryAntialiasing));
            Changed(nameof(IsQualityCategoryShadows));
            Changed(nameof(IsQualityCategoryPipeline));
            Changed(nameof(IsQualityCategoryPost));
        }
    }

    public bool IsQualityCategoryOverview => _selectedQualityCategoryIndex == 0;
    public bool IsQualityCategoryAntialiasing => _selectedQualityCategoryIndex == 1;
    public bool IsQualityCategoryShadows => _selectedQualityCategoryIndex == 2;
    public bool IsQualityCategoryPipeline => _selectedQualityCategoryIndex == 3;
    public bool IsQualityCategoryPost => _selectedQualityCategoryIndex == 4;
    public string QualityCategoryOverviewLabel => Text("Mda.Text.Output.QualityCat.Overview");
    public string QualityCategoryAntialiasingLabel => Text("Mda.Text.Output.QualityCat.Antialiasing");
    public string QualityCategoryShadowsLabel => Text("Mda.Text.Output.QualityCat.Shadows");
    public string QualityCategoryPipelineLabel => Text("Mda.Text.Output.QualityCat.Pipeline");
    public string QualityCategoryPostLabel => Text("Mda.Text.Output.QualityCat.Post");

    // Engine & Full Capabilities
    public bool SupportsCaptureMemory => _supportsCaptureMemory;
    public bool IsModernEngine => _supportsCaptureMemory;
    public bool IsClassicEngine => !_supportsCaptureMemory;
    public string ClassicQualityNotice => Text("Mda.Text.Output.ClassicQualityNotice");
    public string CaptureMemoryLabel => Text("Mda.Text.CaptureMemory.Label");
    public IReadOnlyList<EditorCaptureMemoryChoice> CaptureMemoryChoices { get; } = EditorCaptureMemoryChoice.Create();
    public string CaptureMemoryHint => Text(!SupportsCaptureMemory ? "Mda.Text.CaptureMemory.ModernOnly" : CaptureMemoryIndex switch
    {
        1 => "Mda.Text.CaptureMemory.SpeedHint",
        2 => "Mda.Text.CaptureMemory.LowMemoryHint",
        _ => "Mda.Text.CaptureMemory.AutoHint"
    });
    public int CaptureMemoryIndex { get => _captureMemoryIndex; set => Set(ref _captureMemoryIndex, value); }

    public bool CapabilitiesReady => _giCapabilitiesReady;
    public bool GiCapabilitiesReady => _giCapabilitiesReady;
    public bool NeedsCapabilitiesForApply => IsModernEngine && !_giCapabilitiesReady
        && (IsGiEnabled || IsPathTracing || _upscalingIndex == 1 || _temporalIndex > 0);
    public bool IsFsrAvailable => _giCapabilities.DeviceUnavailableReason is null && _giCapabilities.FsrAvailable;
    public bool IsXeSsAvailable => _giCapabilities.DeviceUnavailableReason is null && _giCapabilities.XeSsAvailable;
    public bool IsSpatialUpscalingAvailable => _giCapabilities.DeviceUnavailableReason is null && _giCapabilities.SpatialUpscalingAvailable;
    public bool IsHardwareRtAvailable => _giCapabilities.DeviceUnavailableReason is null && _giCapabilities.Gi?.HardwareAvailable == true;
    public bool IsSoftwareRtAvailable => _giCapabilities.PathTracingSoftwareAvailability == EditorCapabilityAvailability.Available;

    public string GiCapabilityStatus => !_giCapabilitiesReady ? Text("Mda.Text.OutputGi.Checking")
        : (_giCapabilities.DeviceUnavailableReason ?? _giCapabilities.GiUnavailableReason) is { } reason ? Text(reason)
        : _giCapabilities.Gi?.HardwareAvailable == true ? Text("Mda.Text.OutputGi.Ready")
        : Text(_giCapabilities.Gi?.SoftwareAvailable == true
            ? "硬件 GI：当前设备未通过 DXR 检查，可使用软件 GI。" : "GI：设备查询未完成，当前未开放。");

    public string FullCapabilityStatus
    {
        get
        {
            if (!_giCapabilitiesReady)
                return Text("Mda.Text.OutputGi.Checking");
            if (_giCapabilities.DeviceUnavailableReason is { } deviceReason)
                return Text(deviceReason);
            if (_giCapabilities.Reasons.Count > 0)
                return string.Join(Environment.NewLine, _giCapabilities.Reasons.Select(Text));
            return Text("Mda.Text.Output.CapabilitiesReadyFull");
        }
    }

    public string InheritedQualityStatus => Text(CurrentTemporalMode != ViewTemporalUpscalingMode.Off
        ? "已保留原配置的时域重建；本页暂不切换设备相关选项。"
        : _upscalingIndex == 1
            ? "已保留原配置的空间超分；本页暂不切换设备相关选项。"
            : "超分与时域重建暂不可用。");

    private void RefreshCapabilityChoicesOnly()
    {
        foreach (var choice in GiModes) choice.RefreshLabel();
        foreach (var choice in UpscalingModes) choice.RefreshLabel();
        foreach (var choice in TemporalModes) choice.RefreshLabel();
        foreach (var choice in _temporalQualities) choice.RefreshLabel();
    }

    public void BeginCapabilitiesProbe()
    {
        _giCapabilitiesReady = false;
        RefreshCapabilityChoicesOnly();
        Changed(nameof(CapabilitiesReady));
        Changed(nameof(GiCapabilitiesReady));
        Changed(nameof(GiCapabilityStatus));
        Changed(nameof(FullCapabilityStatus));
        NotifyDerived();
    }

    public void ApplyCapabilities(EditorPreviewCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        int[] priorQualities = _temporalQualityValues;
        int selectedTemporalQuality = _temporalQualityIndex >= 0 && _temporalQualityIndex < priorQualities.Length
            ? priorQualities[_temporalQualityIndex]
            : BaselineTemporalQuality;

        _giCapabilities = capabilities;
        _giCapabilitiesReady = true;

        bool giChanged = false;
        bool resetGiToOff = false;
        string? pendingNoticeKey = null;
        if (_pendingUltraGiFallback && CurrentGiMode == LightingMode.HardwareRayTracing && !IsHardwareRtAvailable)
        {
            if (IsSoftwareRtAvailable)
            {
                _giIndex = Array.IndexOf(GiValues, LightingMode.SoftwareRayTracing);
                pendingNoticeKey = "Mda.Text.Preview.Preset.UltraFallbackNotice";
            }
            else
            {
                _giIndex = 0;
                var off = RayGiOptions.Off;
                _sourceQuality = _sourceQuality with { Gi = _sourceQuality.Gi is null ? null : off };
                _giStrength = (decimal)off.Strength;
                _giSamples = off.SamplesPerPixel;
                _giCompositionIndex = (int)off.Composition;
                _giDenoiserIndex = (int)off.Denoiser;
                _giToonResponseIndex = (int)off.ToonResponse;
                _giOcclusionStrength = (decimal)off.OcclusionStrength;
                _giOcclusionRadius = (decimal)off.OcclusionRadius;
                _giMaxRayDistance = (decimal)off.MaxRayDistance;
                _giDirectScale = (decimal)off.DirectScale;
                _giRayEpsilon = (decimal)off.RayEpsilon;
                _giSeed = off.Seed;
                resetGiToOff = true;
                pendingNoticeKey = "Mda.Text.Preview.Preset.UltraUnavailableNotice";
            }
            giChanged = true;
        }
        _pendingUltraGiFallback = false;

        bool noticeChanged = pendingNoticeKey is not null && _presetStatusNoticeKey != pendingNoticeKey;
        if (noticeChanged)
            _presetStatusNoticeKey = pendingNoticeKey!;

        foreach (var choice in GiModes) choice.RefreshLabel();
        foreach (var choice in UpscalingModes) choice.RefreshLabel();
        foreach (var choice in TemporalModes) choice.RefreshLabel();

        SyncTemporalQualities(selectedTemporalQuality, notify: true);

        if (giChanged) Changed(nameof(GiIndex));
        if (resetGiToOff)
        {
            Changed(nameof(GiStrength));
            Changed(nameof(GiSamples));
            Changed(nameof(GiCompositionIndex));
            Changed(nameof(GiDenoiserIndex));
            Changed(nameof(GiToonResponseIndex));
            Changed(nameof(GiOcclusionStrength));
            Changed(nameof(GiOcclusionRadius));
            Changed(nameof(GiMaxRayDistance));
            Changed(nameof(GiDirectScale));
            Changed(nameof(GiRayEpsilon));
            Changed(nameof(GiSeed));
        }
        if (noticeChanged)
        {
            Changed(nameof(PresetStatusNotice));
            Changed(nameof(HasPresetStatusNotice));
        }
        Changed(nameof(GiCapabilityStatus));
        Changed(nameof(FullCapabilityStatus));
        Changed(nameof(GiCapabilitiesReady));
        Changed(nameof(CapabilitiesReady));
        Changed(nameof(IsFsrAvailable));
        Changed(nameof(IsXeSsAvailable));
        Changed(nameof(IsSpatialUpscalingAvailable));
        Changed(nameof(IsHardwareRtAvailable));
        Changed(nameof(IsSoftwareRtAvailable));
        NotifyDerived();
    }

    public void ApplyGiCapabilities(EditorPreviewCapabilities capabilities) => ApplyCapabilities(capabilities);

    // Choice Lists
    public IReadOnlyList<OutputSettingsChoice> AntialiasingModes { get; }
    public IReadOnlyList<OutputSettingsChoice> SmaaQualities { get; } = [new(() => Text("沿用场景")), new(() => Text("低")), new(() => Text("中")), new(() => Text("高")), new(() => Text("超高"))];
    public string SurfaceOrderLabel => Text("Mda.Text.SurfaceOrder.Label");
    public IReadOnlyList<EditorSurfaceOrderChoice> SurfaceOrders { get; } = EditorSurfaceOrderChoice.Create();
    public IReadOnlyList<OutputSettingsChoice> SpatialSamples { get; } = [new(() => Text("沿用场景")), new(() => Text("1× · 关闭")), new(() => "2×"), new(() => "4×"), new(() => "8×"), new(() => "16×"), new(() => "32×")];
    public IReadOnlyList<OutputSettingsChoice> UpscalingModes { get; }
    public IReadOnlyList<OutputSettingsChoice> Fsr1Qualities { get; } = [new(() => Text("超画质")), new(() => Text("画质")), new(() => Text("均衡")), new(() => Text("性能"))];
    public IReadOnlyList<OutputSettingsChoice> TemporalModes { get; }
    public IReadOnlyList<OutputSettingsChoice> TemporalQualities => _temporalQualities;
    public IReadOnlyList<OutputSettingsChoice> ShadowResolutions { get; } =
    [
        new(() => Text("Mda.Text.Preview.ShadowResolutionOff")),
        new(() => "512 × 512"),
        new(() => "1024 × 1024"),
        new(() => "2048 × 2048"),
        new(() => "4096 × 4096")
    ];
    public IReadOnlyList<OutputSettingsChoice> ShadowFilters { get; } =
    [
        new(() => Text("Mda.Text.Preview.ShadowSamplingLinear")),
        new(() => Text("Mda.Text.Preview.ShadowSamplingPoint")),
        new(() => Text("Mda.Text.Preview.ShadowFilterPcfSoft"))
    ];
    public IReadOnlyList<OutputSettingsChoice> AnisotropicFilterings { get; } =
    [
        new(() => Text("Mda.Text.Preview.AnisoOff")),
        new(() => "2×"),
        new(() => "4×"),
        new(() => "8×"),
        new(() => "16×")
    ];
    public IReadOnlyList<OutputSettingsChoice> SsaoSampleCounts { get; } = [new(() => "4"), new(() => "8"), new(() => "16")];
    public IReadOnlyList<OutputSettingsChoice> PipelineModes { get; } =
    [
        new(() => Text("Mda.Text.Preview.PipelineModernV2")),
        new(() => Text("Mda.Text.Preview.PipelinePathTracing"))
    ];
    public IReadOnlyList<OutputSettingsChoice> V2ToneMappingModes { get; } =
    [
        new(() => Text("Mda.Text.Preview.V2ToneMappingGt")),
        new(() => Text("Mda.Text.Preview.V2ToneMappingPbrNeutral")),
        new(() => Text("Mda.Text.Preview.V2ToneMappingAgX")),
        new(() => Text("Mda.Text.Preview.V2ToneMappingNone"))
    ];
    public IReadOnlyList<OutputSettingsChoice> PtShadingModes { get; } =
    [
        new(() => Text("Mda.Text.Preview.PtShadingToonHybrid")),
        new(() => Text("Mda.Text.Preview.PtShadingPhysical")),
        new(() => Text("Mda.Text.Preview.PtShadingPhysicalWithStyledCharacters"))
    ];
    public IReadOnlyList<OutputSettingsChoice> PtDenoisers { get; } = [new(() => Text("Mda.Text.Context.OptionOff")), new(() => Text("空间降噪")), new(() => Text("时空降噪"))];
    public IReadOnlyList<OutputSettingsChoice> GiModes { get; }
    public IReadOnlyList<OutputSettingsChoice> GiCompositions { get; } = [new(() => Text("原色叠加")), new(() => Text("卡通色阶"))];
    public IReadOnlyList<OutputSettingsChoice> GiDenoisers { get; } = [new(() => Text("Mda.Text.Context.OptionOff")), new(() => Text("空间降噪")), new(() => Text("时空降噪"))];
    public IReadOnlyList<OutputSettingsChoice> GiToonResponses { get; } =
    [
        new(() => Text("Mda.Text.Preview.GiToonResponseContinuous")),
        new(() => Text("Mda.Text.Preview.GiToonResponsePreserve"))
    ];

    // GI & Outline Labels
    public string GiLabel => Text("一次间接光照（GI）");
    public string GiModeLabel => Text("模式");
    public string GiStrengthLabel => Text("强度");
    public string GiSamplesLabel => Text("Mda.Text.OutputGi.SamplesPerPixel");
    public string GiCompositionLabel => Text("受光方式");
    public string GiDenoiserLabel => Text("GI 降噪");
    public string GiHint => Text("Mda.Text.OutputGi.Independent");
    public string GiPaletteNotice => Text("Mda.Text.OutputGi.PaletteNotice");
    public string GiCompositionScope => Text("Mda.Text.OutputGi.CompositionScope");
    public string OutlineEnabledLabel => Text("Mda.Text.Output.OutlineEnabledLabel");
    public string OutlineWidthScaleLabel => Text("Mda.Text.Output.OutlineWidthScaleLabel");
    public string OutlineHint => Text("Mda.Text.Output.OutlineHint");
    public string PtOfflineNote => Text("Mda.Text.Output.PtOfflineNote");

    // AA, RenderScale, RCAS, FSR1, Temporal Properties
    public int AntialiasingIndex
    {
        get => _antialiasingIndex;
        set
        {
            if (_refreshingLocalization || _antialiasingIndex == value) return;
            _antialiasingIndex = value;
            bool clearedSpatial = false, clearedFsr1 = false, clearedTemporal = false;
            var selectedAa = !IsAutomaticAa && value >= 0 && value < AntialiasingValues.Length
                ? AntialiasingValues[value] : null;
            bool isExplicitTaaOrMsaa = selectedAa == FrameAntialiasing.Taa
                || (selectedAa is { } aa && OriginalFrameMath.IsMsaa(aa));
            if (isExplicitTaaOrMsaa)
            {
                if (CurrentSpatialSamples > 1)
                {
                    _spatialIndex = 1; // 1× Off
                    clearedSpatial = true;
                }
                if (_upscalingIndex == 1)
                {
                    _upscalingIndex = 0; // Off
                    clearedFsr1 = true;
                }
                if (_temporalIndex > 0)
                {
                    _temporalIndex = 0; // Off
                    clearedTemporal = true;
                }
            }
            if (clearedTemporal)
                SyncTemporalQualities(preferredQualityValue: null, notify: true);
            Changed(nameof(AntialiasingIndex));
            if (clearedSpatial) Changed(nameof(SpatialIndex));
            if (clearedFsr1) Changed(nameof(UpscalingIndex));
            if (clearedTemporal)
                Changed(nameof(TemporalIndex));
            NotifyDerived();
        }
    }

    public int SmaaIndex { get => _smaaIndex; set => Set(ref _smaaIndex, value); }
    public int SurfaceOrderIndex { get => _surfaceOrderIndex; set => Set(ref _surfaceOrderIndex, value); }

    public int SpatialIndex
    {
        get => _spatialIndex;
        set
        {
            if (_refreshingLocalization || _spatialIndex == value) return;
            _spatialIndex = value;
            bool resetScale = CurrentSpatialSamples > 1 && _renderScale != 1m;
            if (resetScale) _renderScale = 1m;
            Changed(nameof(SpatialIndex));
            if (resetScale) Changed(nameof(RenderScale));
            NotifyDerived();
        }
    }

    public decimal? RenderScale { get => _renderScale; set => Set(ref _renderScale, value); }
    public bool StandaloneRcasEnabled
    {
        get => _standaloneRcasEnabled;
        set => SetExplicit(ref _standaloneRcasEnabled, value, ref _hasExplicitSharpening);
    }
    public decimal? StandaloneRcasSharpness
    {
        get => _standaloneRcasSharpness;
        set => SetExplicit(ref _standaloneRcasSharpness, value, ref _hasExplicitSharpening);
    }

    public int UpscalingIndex
    {
        get => _upscalingIndex;
        set
        {
            if (_refreshingLocalization || _upscalingIndex == value) return;
            _upscalingIndex = value;
            bool resetScale = _upscalingIndex == 1 && _renderScale != 1m;
            if (resetScale) _renderScale = 1m;
            Changed(nameof(UpscalingIndex));
            if (resetScale) Changed(nameof(RenderScale));
            NotifyDerived();
        }
    }
    public int Fsr1QualityIndex { get => _fsr1QualityIndex; set => Set(ref _fsr1QualityIndex, value); }
    public bool Fsr1RcasEnabled { get => _fsr1RcasEnabled; set => Set(ref _fsr1RcasEnabled, value); }
    public decimal? Fsr1RcasSharpness { get => _fsr1RcasSharpness; set => Set(ref _fsr1RcasSharpness, value); }

    public int TemporalIndex
    {
        get => _temporalIndex;
        set
        {
            if (_refreshingLocalization || _temporalIndex == value) return;
            _temporalIndex = value;
            bool resetScale = IsTemporal && _renderScale != 1m;
            if (resetScale) _renderScale = 1m;
            SyncTemporalQualities(preferredQualityValue: null, notify: true);
            Changed(nameof(TemporalIndex));
            if (resetScale) Changed(nameof(RenderScale));
            NotifyDerived();
        }
    }
    public int TemporalQualityIndex
    {
        get => _temporalQualityIndex;
        set
        {
            if (_refreshingLocalization || value < 0 || value >= _temporalQualities.Count) return;
            Set(ref _temporalQualityIndex, value);
        }
    }

    // Shadows, Modern V2 Anime Shadows, SSAO, Detail & Outlines
    public int ShadowResolutionIndex
    {
        get => _shadowResolutionIndex;
        set => SetExplicit(ref _shadowResolutionIndex, value, ref _hasExplicitShadow);
    }
    public int ShadowFilterIndex
    {
        get => _shadowFilterIndex;
        set => SetExplicit(ref _shadowFilterIndex, value, ref _hasExplicitShadowFilter);
    }
    public decimal? ShadowSoftness
    {
        get => _shadowSoftness;
        set => SetExplicit(ref _shadowSoftness, value, ref _hasExplicitShadowSoftness);
    }

    public bool V2HairOnFaceShadow { get => _v2HairOnFaceShadow; set => SetExplicit(ref _v2HairOnFaceShadow, value, ref _hasExplicitModernV2); }
    public decimal? V2HairOnFaceShadowStrength { get => _v2HairOnFaceShadowStrength; set => SetExplicit(ref _v2HairOnFaceShadowStrength, value, ref _hasExplicitModernV2); }
    public bool V2EyeOverHairStencil { get => _v2EyeOverHairStencil; set => SetExplicit(ref _v2EyeOverHairStencil, value, ref _hasExplicitModernV2); }
    public decimal? V2EyeOverHairOpacity { get => _v2EyeOverHairOpacity; set => SetExplicit(ref _v2EyeOverHairOpacity, value, ref _hasExplicitModernV2); }
    public bool V2ContactShadow { get => _v2ContactShadow; set => SetExplicit(ref _v2ContactShadow, value, ref _hasExplicitModernV2); }
    public decimal? V2ContactShadowStrength { get => _v2ContactShadowStrength; set => SetExplicit(ref _v2ContactShadowStrength, value, ref _hasExplicitModernV2); }
    public bool V2PerCharacterShadow { get => _v2PerCharacterShadow; set => SetExplicit(ref _v2PerCharacterShadow, value, ref _hasExplicitModernV2); }
    public bool V2SceneCsm { get => _v2SceneCsm; set => SetExplicit(ref _v2SceneCsm, value, ref _hasExplicitModernV2); }
    public bool V2SphereNormalFace { get => _v2SphereNormalFace; set => SetExplicit(ref _v2SphereNormalFace, value, ref _hasExplicitModernV2); }
    public bool V2SmoothNormalOutline { get => _v2SmoothNormalOutline; set => SetExplicit(ref _v2SmoothNormalOutline, value, ref _hasExplicitModernV2); }
    public bool V2CharacterMipmaps { get => _v2CharacterMipmaps; set => SetExplicit(ref _v2CharacterMipmaps, value, ref _hasExplicitModernV2); }

    public bool SsaoEnabled { get => _ssaoEnabled; set => SetExplicit(ref _ssaoEnabled, value, ref _hasExplicitSsao); }
    public decimal? SsaoStrength { get => _ssaoStrength; set => SetExplicit(ref _ssaoStrength, value, ref _hasExplicitSsao); }
    public decimal? SsaoRadius { get => _ssaoRadius; set => SetExplicit(ref _ssaoRadius, value, ref _hasExplicitSsao); }
    public int SsaoSampleCountIndex { get => _ssaoSampleCountIndex; set => SetExplicit(ref _ssaoSampleCountIndex, value, ref _hasExplicitSsao); }

    public int AnisotropicFilteringIndex
    {
        get => _anisotropicFilteringIndex;
        set => SetExplicit(ref _anisotropicFilteringIndex, value, ref _hasExplicitAnisotropicFiltering);
    }
    public bool UseEnvironmentMipmaps { get => _useEnvironmentMipmaps; set => Set(ref _useEnvironmentMipmaps, value); }
    public bool OutlineEnabled { get => _outlineEnabled; set => Set(ref _outlineEnabled, value); }
    public decimal? OutlineWidthScale { get => _outlineWidthScale; set => Set(ref _outlineWidthScale, value); }

    // Pipeline, Modern V2 Color & Lighting Feedback, Offline Path Tracing & Full Ray GI
    public int PipelineModeIndex
    {
        get => _pipelineModeIndex;
        set
        {
            if (_refreshingLocalization || _pipelineModeIndex == value) return;
            _pipelineModeIndex = value;
            bool resetScale = false;
            if (IsPathTracing)
            {
                _hasExplicitPathTracing = true;
                if (_renderScale != 1m)
                {
                    _renderScale = 1m;
                    resetScale = true;
                }
            }
            Changed(nameof(PipelineModeIndex));
            if (resetScale) Changed(nameof(RenderScale));
            NotifyDerived();
        }
    }

    public int V2ToneMappingIndex { get => _v2ToneMappingIndex; set => SetExplicit(ref _v2ToneMappingIndex, value, ref _hasExplicitModernV2); }
    public decimal? V2ExposureEv { get => _v2ExposureEv; set => SetExplicit(ref _v2ExposureEv, value, ref _hasExplicitModernV2); }
    public decimal? V2LightingFeedbackStrength { get => _v2LightingFeedbackStrength; set => SetExplicit(ref _v2LightingFeedbackStrength, value, ref _hasExplicitModernV2); }
    public decimal? V2ChromaticAmbientTintStrength { get => _v2ChromaticAmbientTintStrength; set => SetExplicit(ref _v2ChromaticAmbientTintStrength, value, ref _hasExplicitModernV2); }
    public decimal? V2AmbientFloorConvergence { get => _v2AmbientFloorConvergence; set => SetExplicit(ref _v2AmbientFloorConvergence, value, ref _hasExplicitModernV2); }
    public decimal? V2DarkSceneAmbientFloor { get => _v2DarkSceneAmbientFloor; set => SetExplicit(ref _v2DarkSceneAmbientFloor, value, ref _hasExplicitModernV2); }
    public decimal? V2RimStrength { get => _v2RimStrength; set => SetExplicit(ref _v2RimStrength, value, ref _hasExplicitModernV2); }
    public decimal? V2TerminatorWarmBandStrength { get => _v2TerminatorWarmBandStrength; set => SetExplicit(ref _v2TerminatorWarmBandStrength, value, ref _hasExplicitModernV2); }
    public decimal? V2ShadowHueShift { get => _v2ShadowHueShift; set => SetExplicit(ref _v2ShadowHueShift, value, ref _hasExplicitModernV2); }
    public decimal? V2HairAnisotropicSpecularStrength { get => _v2HairAnisotropicSpecularStrength; set => SetExplicit(ref _v2HairAnisotropicSpecularStrength, value, ref _hasExplicitModernV2); }
    public bool V2EnableToonMultiLightBanding { get => _v2EnableToonMultiLightBanding; set => SetExplicit(ref _v2EnableToonMultiLightBanding, value, ref _hasExplicitModernV2); }
    public decimal? V2MultiLightMaxContribution { get => _v2MultiLightMaxContribution; set => SetExplicit(ref _v2MultiLightMaxContribution, value, ref _hasExplicitModernV2); }

    public int PtShadingModeIndex { get => _ptShadingModeIndex; set => SetExplicit(ref _ptShadingModeIndex, value, ref _hasExplicitPathTracing); }
    public decimal? PtSamplesPerFrame { get => _ptSamplesPerFrame; set => SetExplicit(ref _ptSamplesPerFrame, value, ref _hasExplicitPathTracing); }
    public decimal? PtMaxBounces { get => _ptMaxBounces; set => SetExplicit(ref _ptMaxBounces, value, ref _hasExplicitPathTracing); }
    public int PtDenoiserIndex { get => _ptDenoiserIndex; set => SetExplicit(ref _ptDenoiserIndex, value, ref _hasExplicitPathTracing); }
    public decimal? PtFireflyClamp { get => _ptFireflyClamp; set => SetExplicit(ref _ptFireflyClamp, value, ref _hasExplicitPathTracing); }
    public bool PtUseHardwareRayTracing { get => _ptUseHardwareRayTracing; set => SetExplicit(ref _ptUseHardwareRayTracing, value, ref _hasExplicitPathTracing); }

    public int GiIndex
    {
        get => _giIndex;
        set
        {
            if (_refreshingLocalization || _giIndex == value) return;
            _giIndex = value;
            _pendingUltraGiFallback = false;
            Changed(nameof(GiIndex));
            NotifyDerived();
        }
    }
    public decimal? GiStrength { get => _giStrength; set => Set(ref _giStrength, value); }
    public decimal? GiSamples { get => _giSamples; set => Set(ref _giSamples, value); }
    public int GiCompositionIndex { get => _giCompositionIndex; set => Set(ref _giCompositionIndex, value); }
    public int GiDenoiserIndex { get => _giDenoiserIndex; set => Set(ref _giDenoiserIndex, value); }
    public int GiToonResponseIndex { get => _giToonResponseIndex; set => Set(ref _giToonResponseIndex, value); }
    public decimal? GiOcclusionStrength { get => _giOcclusionStrength; set => Set(ref _giOcclusionStrength, value); }
    public decimal? GiOcclusionRadius { get => _giOcclusionRadius; set => Set(ref _giOcclusionRadius, value); }
    public decimal? GiMaxRayDistance { get => _giMaxRayDistance; set => Set(ref _giMaxRayDistance, value); }
    public decimal? GiDirectScale { get => _giDirectScale; set => Set(ref _giDirectScale, value); }
    public decimal? GiRayEpsilon { get => _giRayEpsilon; set => Set(ref _giRayEpsilon, value); }
    public decimal? GiSeed { get => _giSeed; set => Set(ref _giSeed, value); }

    // Post-Processing
    public bool DiffusionEnabled { get => _diffusionEnabled; set => Set(ref _diffusionEnabled, value); }
    public decimal? DiffusionStrength { get => _diffusionStrength; set => Set(ref _diffusionStrength, value); }
    public decimal? DiffusionExtent { get => _diffusionExtent; set => Set(ref _diffusionExtent, value); }
    public bool BloomEnabled { get => _bloomEnabled; set => SetExplicit(ref _bloomEnabled, value, ref _hasExplicitBloom); }
    public decimal? BloomThreshold { get => _bloomThreshold; set => SetExplicit(ref _bloomThreshold, value, ref _hasExplicitBloom); }
    public decimal? BloomIntensity { get => _bloomIntensity; set => SetExplicit(ref _bloomIntensity, value, ref _hasExplicitBloom); }
    public decimal? BloomScatter { get => _bloomScatter; set => SetExplicit(ref _bloomScatter, value, ref _hasExplicitBloom); }
    public bool AutoEmissiveEnabled { get => _autoEmissiveEnabled; set => SetExplicit(ref _autoEmissiveEnabled, value, ref _hasExplicitAutoEmissive); }
    public decimal? AutoEmissiveIntensity { get => _autoEmissiveIntensity; set => SetExplicit(ref _autoEmissiveIntensity, value, ref _hasExplicitAutoEmissive); }
    public decimal? AutoEmissiveThreshold { get => _autoEmissiveThreshold; set => SetExplicit(ref _autoEmissiveThreshold, value, ref _hasExplicitAutoEmissive); }

    // Derived Editability & Conflict Flags
    public bool IsModernV2 => CurrentPipelineMode == RenderPipelineMode.ModernV2;
    public bool IsModernV2Editable => IsModernEngine && IsModernV2;
    public bool IsPathTracing => CurrentPipelineMode == RenderPipelineMode.PathTracing;
    public bool IsPathTracingEditable => IsModernEngine && IsPathTracing;
    public bool IsV2HairOnFaceEditable => IsModernV2Editable && V2HairOnFaceShadow;
    public bool IsV2EyeOverHairEditable => IsModernV2Editable && V2EyeOverHairStencil;
    public bool IsV2ContactShadowEditable => IsModernV2Editable && V2ContactShadow;
    public bool ShowPtHardwareFallbackHint => IsPathTracing && PtUseHardwareRayTracing && _giCapabilitiesReady && !IsHardwareRtAvailable;

    public bool IsGiSectionEnabled => IsModernEngine && !IsPathTracing;
    public bool IsGiModeEditable => IsGiSectionEnabled && _giCapabilitiesReady;
    public bool IsGiEnabled => IsGiSectionEnabled && _giIndex > 0 && _giIndex < GiValues.Length;
    public bool IsGiToonPaletteEnabled => IsGiEnabled && GiCompositionIndex == (int)RayGiComposition.ToonPalette;
    public bool IsGiDenoiserEnabled => IsGiToonPaletteEnabled;
    public bool IsGiOcclusionStrengthEditable => IsGiEnabled && (!SsaoEnabled || _giOcclusionStrength != 0m);
    public bool IsGiOcclusionRadiusEditable => IsGiEnabled && (_giOcclusionStrength ?? 0m) > 0m;
    public bool IsRayGiOcclusionActive => !IsPathTracing && CurrentGiMode != LightingMode.Legacy && (_giOcclusionStrength ?? 0m) > 0m;
    public bool ShowGiPaletteNotice => _hasPaletteReceiver && IsGiEnabled && GiStrength is > 0
        && GiCompositionIndex == (int)RayGiComposition.Additive;

    public bool IsTemporal => !IsPathTracing && CurrentTemporalMode != ViewTemporalUpscalingMode.Off;
    public bool IsTemporalModeEditable => IsModernEngine && !IsPathTracing && ((!TransparentBackground && !IsTaa && !IsMsaa) || _temporalIndex > 0);
    public bool IsTemporalQualityEditable => IsModernEngine && IsTemporal && _temporalQualities.Count > 0;
    public bool IsSpatialAaEnabled => IsModernEngine && !IsPathTracing && !IsTemporal;
    public bool IsSmaa => IsModernEngine && !IsPathTracing && !IsTemporal && !IsAutomaticAa && CurrentAntialiasing == FrameAntialiasing.Smaa1X;
    public bool IsTaa => !IsPathTracing && !IsTemporal && !IsAutomaticAa && CurrentAntialiasing == FrameAntialiasing.Taa;
    public bool IsMsaa => !IsPathTracing && !IsTemporal && !IsAutomaticAa && CurrentAntialiasing is { } aa && OriginalFrameMath.IsMsaa(aa);
    public bool IsSpatialSamplesEditable => IsModernEngine && !IsPathTracing && !IsTemporal && ((!IsTaa && !IsMsaa) || CurrentSpatialSamples > 1);
    public bool IsFsr1ModeEditable => IsModernEngine && !IsPathTracing && !IsTemporal && ((!TransparentBackground && !IsTaa && !IsMsaa) || _upscalingIndex == 1);
    public bool IsFsr1 => IsModernEngine && !IsPathTracing && !IsTemporal && _upscalingIndex == 1;
    public bool IsFsr1RcasEditable => IsFsr1 && Fsr1RcasEnabled;
    public bool IsStandaloneRcasEditable => IsModernEngine;
    public bool IsStandaloneRcasSharpnessEditable => IsModernEngine && StandaloneRcasEnabled;
    public bool HasDoubleSharpeningConflict => !IsPathTracing && IsFsr1 && Fsr1RcasEnabled && StandaloneRcasEnabled;
    public bool HasUpscalingOrSsaa => IsTemporal || IsFsr1 || CurrentSpatialSamples > 1;
    public bool IsRenderScaleEditable => IsModernEngine && !IsPathTracing && (!HasUpscalingOrSsaa || _renderScale != 1m);

    public bool IsShadowResolutionEditable => IsModernEngine && !IsPathTracing;
    public bool IsShadowEnabled => IsModernEngine && !IsPathTracing && _shadowResolutionIndex > 0;
    public bool IsShadowSoftnessEditable => IsShadowEnabled && CurrentShadowFilter == ShadowFilterMode.PcfSoft;
    public bool IsSsaoToggleEnabled => IsModernEngine && !IsPathTracing && (!IsRayGiOcclusionActive || SsaoEnabled);
    public bool IsSsaoEditable => IsModernEngine && !IsPathTracing && SsaoEnabled && !IsRayGiOcclusionActive;
    public bool IsOutlineWidthScaleEditable => IsModernEngine && OutlineEnabled;
    public bool IsDiffusionEditable => IsModernEngine && DiffusionEnabled;
    public bool IsBloomEditable => IsModernEngine && BloomEnabled;
    public bool IsAutoEmissiveEditable => IsModernEngine && AutoEmissiveEnabled;

    public bool HasTransparentTaaConflict => TransparentBackground && !IsPathTracing && !IsTemporal && !IsAutomaticAa && CurrentAntialiasing == FrameAntialiasing.Taa;
    public bool HasTransparentUpscalingConflict => TransparentBackground && !IsPathTracing && (_upscalingIndex == 1 || _temporalIndex > 0);

    public bool HasAntialiasingConflictHint => !string.IsNullOrEmpty(AntialiasingConflictHint);
    public string AntialiasingConflictHint => IsPathTracing
        ? Text("Mda.Text.Preview.Hint.PathTracingLocksAa")
        : IsTemporal
            ? Text("Mda.Text.Preview.Hint.TemporalLocksSpatial")
            : HasTransparentTaaConflict
                ? Text("Mda.Text.Output.TransparentLocksTaa")
                : IsTaa
                    ? Text("Mda.Text.Preview.Hint.TaaLocksSpatial")
                    : IsMsaa
                        ? Text("Mda.Text.Preview.Hint.MsaaLocksSpatial")
                        : string.Empty;

    public bool HasUpscalingConflictHint => !string.IsNullOrEmpty(UpscalingConflictHint);
    public string UpscalingConflictHint => IsPathTracing
        ? Text("Mda.Text.Preview.Hint.PathTracingLocksTemporal")
        : TransparentBackground
            ? Text("Mda.Text.Output.TransparentLocksUpscaling")
            : IsTemporal
                ? Text("Mda.Text.Preview.Hint.TemporalLocksSpatial")
                : (IsTaa || IsMsaa)
                    ? Text("Mda.Text.Preview.Hint.AaLocksTemporal")
                    : string.Empty;

    public bool HasRenderScaleConflictHint => IsPathTracing || HasUpscalingOrSsaa;
    public string RenderScaleConflictHint => IsPathTracing
        ? Text("Mda.Text.Preview.Hint.PathTracingLocksRenderScale")
        : _renderScale is { } s && s != 1m && HasUpscalingOrSsaa
            ? Text(IsTemporal || IsFsr1 ? "Mda.Text.Preview.Conflict.RenderScaleWithUpscaling" : "Mda.Text.Preview.Conflict.RenderScaleWithSsaa")
            : HasUpscalingOrSsaa
                ? Text("Mda.Text.Preview.Hint.UpscalingLocksRenderScale")
                : string.Empty;

    public bool HasSharpeningConflictHint => !IsPathTracing && IsFsr1 && Fsr1RcasEnabled;
    public string SharpeningConflictHint => HasSharpeningConflictHint
        ? Text(StandaloneRcasEnabled ? "Mda.Text.Preview.Hint.DoubleSharpeningWarning" : "Mda.Text.Preview.Hint.StandaloneRcasVsFsr")
        : string.Empty;

    public bool HasShadowConflictHint => IsPathTracing || _shadowResolutionIndex == 0 || (IsShadowEnabled && CurrentShadowFilter != ShadowFilterMode.PcfSoft);
    public string ShadowConflictHint => IsPathTracing
        ? Text("Mda.Text.Preview.Hint.PathTracingLocksShadow")
        : _shadowResolutionIndex == 0
            ? Text("Mda.Text.Preview.ShadowDisabledHint")
            : CurrentShadowFilter != ShadowFilterMode.PcfSoft
                ? Text("Mda.Text.Preview.Hint.ShadowSoftnessRequiresPcf")
                : string.Empty;

    public bool HasSsaoConflictHint => IsPathTracing || IsRayGiOcclusionActive;
    public string SsaoConflictHint => IsPathTracing
        ? Text("Mda.Text.Preview.Hint.PathTracingLocksSsao")
        : IsRayGiOcclusionActive && SsaoEnabled
            ? Text("Mda.Text.Preview.Conflict.SsaoWithRayGiOcclusion")
            : IsRayGiOcclusionActive
                ? Text("Mda.Text.Preview.Hint.RayGiOcclusionLocksSsao")
                : string.Empty;

    public bool HasGiConflictHint => !string.IsNullOrEmpty(GiConflictHint);
    public string GiConflictHint => IsPathTracing
        ? Text("Mda.Text.Preview.Hint.PathTracingLocksGi")
        : IsGiEnabled && _giRayEpsilon is { } eps && _giMaxRayDistance is { } maxDist && eps >= maxDist
            ? Text("Mda.Text.Preview.Conflict.GiRayEpsilon")
            : IsGiEnabled && _giOcclusionStrength is > 0m && _giOcclusionRadius is { } r && _giRayEpsilon is { } e && r <= e
                ? Text("Mda.Text.Preview.Conflict.GiOcclusionRadius")
                : IsGiEnabled && SsaoEnabled
                    ? Text((_giOcclusionStrength ?? 0m) > 0m
                        ? "Mda.Text.Preview.Conflict.SsaoWithRayGiOcclusion"
                        : "Mda.Text.Preview.Hint.SsaoLocksRayGiOcclusion")
                    : IsGiEnabled && _giCompositionIndex != (int)RayGiComposition.ToonPalette
                        ? Text("Mda.Text.Preview.Hint.GiRequiresToonPalette")
                        : string.Empty;

    // Physical Stage Conflict
    public bool HasPhysicalStageConflict => EvaluateCurrentPhysicalStageConflict().HasConflict;
    public string PhysicalStageConflictMessage
    {
        get
        {
            var eval = EvaluateCurrentPhysicalStageConflict();
            return eval.HasConflict ? Text(eval.LocalizationKey ?? eval.DefaultMessage ?? string.Empty) : string.Empty;
        }
    }
    public bool CanResolvePhysicalStageConflict => EvaluateCurrentPhysicalStageConflict().CanAutoResolveByDisablingIncompatibleFeatures;
    public string PhysicalStageConflictFixLabel => Text("Mda.Text.Preview.PhysicalStageConflict.FixAction");

    public void ResolvePhysicalStageConflict()
    {
        var eval = EvaluateCurrentPhysicalStageConflict();
        if (!eval.HasConflict || !eval.CanAutoResolveByDisablingIncompatibleFeatures)
            return;
        var probe = BuildConflictProbeQuality();
        var resolved = eval.CreateResolvedQuality(probe);

        bool aaChanged = false, spatialChanged = false, upscalingChanged = false, temporalChanged = false;
        if (resolved.Antialiasing == FrameAntialiasing.Off && probe.Antialiasing != FrameAntialiasing.Off && !IsAutomaticAa && _antialiasingIndex != 1)
        {
            _antialiasingIndex = 1;
            aaChanged = true;
        }
        if (resolved.SpatialSamples == 1 && probe.SpatialSamples != 1 && _spatialIndex != 1)
        {
            _spatialIndex = 1;
            spatialChanged = true;
        }
        if (resolved.EffectiveUpscaling.Mode == ViewUpscalingMode.Off && _upscalingIndex != 0)
        {
            _upscalingIndex = 0;
            upscalingChanged = true;
        }
        if (resolved.EffectiveTemporalUpscaling.Mode == ViewTemporalUpscalingMode.Off && _temporalIndex != 0)
        {
            _temporalIndex = 0;
            temporalChanged = true;
        }

        _sourceQuality = _sourceQuality with
        {
            Antialiasing = aaChanged ? FrameAntialiasing.Off : _sourceQuality.Antialiasing,
            SpatialSamples = spatialChanged ? 1 : _sourceQuality.SpatialSamples,
            Upscaling = upscalingChanged ? ViewUpscalingOptions.Off : _sourceQuality.Upscaling,
            TemporalUpscaling = temporalChanged ? ViewTemporalUpscalingOptions.Off : _sourceQuality.TemporalUpscaling
        };

        if (temporalChanged)
        {
            SyncTemporalQualities(preferredQualityValue: null, notify: true);
            Changed(nameof(TemporalIndex));
        }
        if (aaChanged) Changed(nameof(AntialiasingIndex));
        if (spatialChanged) Changed(nameof(SpatialIndex));
        if (upscalingChanged) Changed(nameof(UpscalingIndex));
        Changed(nameof(InheritedQualityStatus));
        NotifyDerived();
    }

    private ViewQualityOptions BuildConflictProbeQuality()
    {
        bool pathTracing = CurrentPipelineMode == RenderPipelineMode.PathTracing;
        FrameAntialiasing? aa = AntialiasingIndex >= 0 && AntialiasingIndex < AntialiasingModes.Count
            ? CurrentAntialiasing
            : _sourceQuality.Antialiasing;
        int? spatialSamples = _spatialIndex == 0
            ? null
            : _spatialIndex > 0 && _spatialIndex <= SpatialValues.Length
                ? SpatialValues[_spatialIndex - 1]
                : _sourceQuality.SpatialSamples;
        var upscaling = _sourceQuality.EffectiveUpscaling with
        {
            Mode = _upscalingIndex == 1 ? ViewUpscalingMode.Fsr1 : ViewUpscalingMode.Off
        };
        var temporal = _sourceQuality.EffectiveTemporalUpscaling with
        {
            Mode = CurrentTemporalMode
        };
        var gi = pathTracing
            ? RayGiOptions.Off
            : StripGiTransientState(_sourceQuality.EffectiveGi) with { Mode = CurrentGiMode };
        var probe = _sourceQuality with
        {
            PipelineMode = CurrentPipelineMode,
            Antialiasing = aa,
            SpatialSamples = spatialSamples,
            Upscaling = upscaling == _sourceQuality.EffectiveUpscaling ? _sourceQuality.Upscaling : upscaling,
            TemporalUpscaling = temporal == _sourceQuality.EffectiveTemporalUpscaling ? _sourceQuality.TemporalUpscaling : temporal,
            Gi = gi == _sourceQuality.EffectiveGi && !HasGiTransientState(_sourceQuality.Gi) ? _sourceQuality.Gi : gi
        };
        if (IsAutomaticAa && _automaticAntialiasing is { } preferred)
            probe = EditorRenderEngineOptions.WithAutomaticExportAa(probe, preferred, CurrentCaptureMemory, _inheritedSpatialSamples);
        return probe;
    }

    private PhysicalStageConflictEvaluation EvaluateCurrentPhysicalStageConflict()
    {
        if (!_supportsCaptureMemory || !_hasPhysicalStageMaterial)
            return new(false, false, PhysicalStageConflictReasonKind.None, false);
        bool ptAvailable = _giCapabilities.PathTracingSoftwareAvailability != EditorCapabilityAvailability.Unavailable;
        return ViewQualityCompatibility.EvaluatePhysicalStageConflict(
            BuildConflictProbeQuality(),
            hasPhysicalStageMaterial: true,
            ptAvailable,
            _inheritedAntialiasing,
            _inheritedSpatialSamples);
    }

    // Quality Construction & Validation
    private ViewQualityOptions BuildValidatedQuality(ViewCaptureMemoryMode captureMemory)
        => BuildQualityCore(validate: true, captureMemory);

    private ViewQualityOptions BuildQualityForPreviewOrEstimate()
        => BuildQualityCore(validate: false, CurrentCaptureMemory);

    private ViewQualityOptions BuildQualityCore(bool validate, ViewCaptureMemoryMode captureMemory)
    {
        bool pathTracing = CurrentPipelineMode == RenderPipelineMode.PathTracing;
        bool isModernV2 = CurrentPipelineMode == RenderPipelineMode.ModernV2;

        if (validate)
        {
            if (IsClassicEngine && (pathTracing || CurrentGiMode != LightingMode.Legacy || CurrentTemporalMode != ViewTemporalUpscalingMode.Off || _upscalingIndex == 1))
                throw Error("Mda.Text.Output.ClassicQualityNotice");

            if (pathTracing)
            {
                if (!IsSoftwareRtAvailable)
                {
                    throw Error(_giCapabilities.DeviceUnavailableReason
                        ?? _giCapabilities.GiUnavailableReason
                        ?? "Mda.Text.Preview.PhysicalStageConflict.PathTracingUnavailable");
                }
            }
            else
            {
                if (TransparentBackground && (IsTemporal || _upscalingIndex == 1))
                    throw Error("透明图片请关闭超分与时域重建；可使用 SMAA 和 SSAA。");
                if (_giIndex < 0 || _giIndex >= GiValues.Length || !GiAvailable(GiValues[_giIndex]))
                    throw Error("请选择当前设备可用的 GI 模式。");
                if (_temporalIndex < 0 || _temporalIndex >= TemporalValues.Length || !TemporalAvailable(CurrentTemporalMode))
                    throw Error("请选择当前设备可用的时域重建模式。");
                if (!IsTemporal && (_upscalingIndex < 0 || _upscalingIndex > 1 || (_upscalingIndex == 1 && !IsSpatialUpscalingAvailable)))
                    throw Error("请选择当前设备可用的空间超分模式。");
            }
        }

        // One-Bounce Ray GI (PreviewAcceleration and transient temporal history markers are always stripped for offline export)
        var gi = pathTracing
            ? RayGiOptions.Off
            : StripGiTransientState(_sourceQuality.EffectiveGi) with { Mode = CurrentGiMode };
        if (!pathTracing && CurrentGiMode != LightingMode.Legacy)
        {
            if (validate)
            {
                var composition = Choice<RayGiComposition>(GiCompositionIndex, "受光方式");
                int samples = (int)Whole(GiSamples, 1, 1024, "每像素采样");
                uint seed = (uint)Whole(GiSeed, 0, uint.MaxValue, "Mda.Text.Preview.GiSeedLabel");
                float maxRay = FloatNumber(GiMaxRayDistance, 0.001m, 1000000m, "Mda.Text.Preview.GiMaxRayDistanceLabel", gi.MaxRayDistance);
                float rayEps = FloatNumber(GiRayEpsilon, 0.00001m, 1000m, "Mda.Text.Preview.GiRayEpsilonLabel", gi.RayEpsilon);
                float directScale = FloatNumber(GiDirectScale, 0m, 4m, "Mda.Text.Preview.GiDirectScaleLabel", gi.DirectScale);
                float occStrength = FloatNumber(GiOcclusionStrength, 0m, 1m, "Mda.Text.Preview.GiOcclusionStrengthLabel", gi.OcclusionStrength);
                float occRadius = occStrength > 0f
                    ? FloatNumber(GiOcclusionRadius, 0.0001m, 1000m, "Mda.Text.Preview.GiOcclusionRadiusLabel", gi.OcclusionRadius)
                    : RetainedFloat(GiOcclusionRadius, 0.0001m, 1000m, gi.OcclusionRadius);
                gi = StripGiTransientState(gi with
                {
                    Strength = FloatNumber(GiStrength, 0, 100, "GI 强度", gi.Strength),
                    SamplesPerPixel = samples,
                    Seed = seed,
                    MaxRayDistance = maxRay,
                    RayEpsilon = rayEps,
                    DirectScale = directScale,
                    OcclusionStrength = occStrength,
                    OcclusionRadius = occRadius,
                    Composition = composition,
                    Denoiser = composition == RayGiComposition.ToonPalette ? Choice<RayGiDenoiser>(GiDenoiserIndex, "GI 降噪") : RayGiDenoiser.Off,
                    ToonResponse = composition == RayGiComposition.ToonPalette ? Choice<RayGiToonResponse>(GiToonResponseIndex, "Mda.Text.Preview.GiToonResponseLabel") : RayGiToonResponse.Continuous
                });
            }
            else
            {
                var composition = Enum.IsDefined(typeof(RayGiComposition), GiCompositionIndex) ? (RayGiComposition)GiCompositionIndex : gi.Composition;
                gi = StripGiTransientState(gi with
                {
                    Strength = RetainedFloat(GiStrength, 0m, 100m, gi.Strength),
                    SamplesPerPixel = (int)RetainedNumber(GiSamples, 1m, 1024m, gi.SamplesPerPixel),
                    Seed = (uint)RetainedNumber(GiSeed, 0m, uint.MaxValue, gi.Seed),
                    MaxRayDistance = RetainedFloat(GiMaxRayDistance, 0.001m, 1000000m, gi.MaxRayDistance),
                    RayEpsilon = RetainedFloat(GiRayEpsilon, 0.00001m, 1000m, gi.RayEpsilon),
                    DirectScale = RetainedFloat(GiDirectScale, 0m, 4m, gi.DirectScale),
                    OcclusionStrength = RetainedFloat(GiOcclusionStrength, 0m, 1m, gi.OcclusionStrength),
                    OcclusionRadius = RetainedFloat(GiOcclusionRadius, 0.0001m, 1000m, gi.OcclusionRadius),
                    Composition = composition,
                    Denoiser = composition == RayGiComposition.ToonPalette && Enum.IsDefined(typeof(RayGiDenoiser), GiDenoiserIndex) ? (RayGiDenoiser)GiDenoiserIndex : RayGiDenoiser.Off,
                    ToonResponse = composition == RayGiComposition.ToonPalette && Enum.IsDefined(typeof(RayGiToonResponse), GiToonResponseIndex) ? (RayGiToonResponse)GiToonResponseIndex : RayGiToonResponse.Continuous
                });
            }
        }

        // Temporal Reconstruction
        var temporal = pathTracing
            ? ViewTemporalUpscalingOptions.Off
            : _sourceQuality.EffectiveTemporalUpscaling with { Mode = CurrentTemporalMode };
        if (!pathTracing && IsTemporal)
        {
            int[] values = _temporalQualityValues;
            if (validate && (_temporalQualityIndex < 0 || _temporalQualityIndex >= values.Length
                || !TemporalQualityAvailable(CurrentTemporalMode, values[_temporalQualityIndex])))
            {
                throw Error("请选择当前设备可用的重建画质。");
            }
            int value = _temporalQualityIndex >= 0 && _temporalQualityIndex < values.Length
                ? values[_temporalQualityIndex]
                : BaselineTemporalQuality;
            temporal = CurrentTemporalMode switch
            {
                ViewTemporalUpscalingMode.XeSs => temporal with { XeSsQuality = (ViewXeSsQuality)value },
                _ => temporal with { QualityPreset = (ViewTemporalQualityPreset)value }
            };
        }

        // Spatial Upscaling (FSR 1)
        var upscaling = pathTracing || IsTemporal
            ? ViewUpscalingOptions.Off
            : _sourceQuality.EffectiveUpscaling with { Mode = _upscalingIndex == 1 ? ViewUpscalingMode.Fsr1 : ViewUpscalingMode.Off };
        if (!pathTracing && !IsTemporal && _upscalingIndex == 1)
        {
            upscaling = upscaling with
            {
                QualityPreset = validate ? Choice<ViewFsr1QualityPreset>(_fsr1QualityIndex, "画质") : (ViewFsr1QualityPreset)Math.Clamp(_fsr1QualityIndex, 0, 3),
                EnableRcas = Fsr1RcasEnabled,
                RcasSharpness = Fsr1RcasEnabled && validate
                    ? FloatNumber(Fsr1RcasSharpness, 0m, 2m, "锐化衰减", upscaling.RcasSharpness)
                    : RetainedFloat(Fsr1RcasSharpness, 0m, 2m, upscaling.RcasSharpness)
            };
        }

        // Standalone RCAS Sharpening
        var sharpening = _sourceQuality.EffectiveSharpening with
        {
            Enabled = StandaloneRcasEnabled,
            Sharpness = StandaloneRcasEnabled && validate
                ? FloatNumber(StandaloneRcasSharpness, 0m, 2m, "Mda.Text.Preview.StandaloneSharpeningAmount", _sourceQuality.EffectiveSharpening.Sharpness)
                : RetainedFloat(StandaloneRcasSharpness, 0m, 2m, _sourceQuality.EffectiveSharpening.Sharpness)
        };

        // Shadows
        int shadowRes = _shadowResolutionIndex >= 0 && _shadowResolutionIndex < ShadowResolutionValues.Length
            ? ShadowResolutionValues[_shadowResolutionIndex]
            : 2048;
        var shadowFilter = CurrentShadowFilter;
        var shadowSampling = shadowFilter == ShadowFilterMode.Point
            ? OriginalTextureSampling.PointClamp
            : OriginalTextureSampling.LinearClamp;
        var shadow = new ViewShadowOptions(shadowRes, shadowSampling);
        float resolvedShadowSoftness = validate && !pathTracing && shadowRes > 0 && shadowFilter == ShadowFilterMode.PcfSoft
            ? FloatNumber(ShadowSoftness, 0m, 4m, "Mda.Text.Preview.ShadowSoftnessLabel", _sourceQuality.EffectiveShadowSoftness)
            : RetainedFloat(ShadowSoftness, 0m, 4m, _sourceQuality.EffectiveShadowSoftness);

        // SSAO
        var ssao = pathTracing
            ? ScreenSpaceAoOptions.Off
            : _sourceQuality.EffectiveScreenSpaceAo with
            {
                Enabled = SsaoEnabled,
                Strength = SsaoEnabled && validate
                    ? FloatNumber(SsaoStrength, 0m, 1m, "Mda.Text.Preview.SsaoStrengthLabel", _sourceQuality.EffectiveScreenSpaceAo.Strength)
                    : RetainedFloat(SsaoStrength, 0m, 1m, _sourceQuality.EffectiveScreenSpaceAo.Strength),
                Radius = SsaoEnabled && validate
                    ? FloatNumber(SsaoRadius, 0.1m, 8m, "Mda.Text.Preview.SsaoRadiusLabel", _sourceQuality.EffectiveScreenSpaceAo.Radius)
                    : RetainedFloat(SsaoRadius, 0.1m, 8m, _sourceQuality.EffectiveScreenSpaceAo.Radius),
                SampleCount = CurrentSsaoSampleCount
            };

        // Offline Path Tracing (preserve ProgressiveAccumulation/MaxAccumulatedFrames/InteractiveSamplesPerFrame untouched and strip runtime state)
        var pathTracingOptions = _sourceQuality.EffectivePathTracing;
        if (pathTracing || _hasExplicitPathTracing)
        {
            int spp = validate && pathTracing
                ? (int)Whole(PtSamplesPerFrame, 1, 64, "Mda.Text.Preview.PtSamplesPerFrameLabel")
                : (int)RetainedNumber(PtSamplesPerFrame, 1m, 64m, pathTracingOptions.SamplesPerFrame);
            int bounces = validate && pathTracing
                ? (int)Whole(PtMaxBounces, 1, 8, "Mda.Text.Preview.PtMaxBouncesLabel")
                : (int)RetainedNumber(PtMaxBounces, 1m, 8m, pathTracingOptions.MaxBounces);
            float firefly = validate && pathTracing
                ? FloatNumber(PtFireflyClamp, 1m, 1000m, "Mda.Text.Preview.PtFireflyClampLabel", pathTracingOptions.FireflyClamp)
                : RetainedFloat(PtFireflyClamp, 1m, 1000m, pathTracingOptions.FireflyClamp);
            var denoiser = validate && pathTracing
                ? Choice<RayGiDenoiser>(_ptDenoiserIndex, "Mda.Text.Preview.PtDenoiserLabel")
                : (Enum.IsDefined(typeof(RayGiDenoiser), _ptDenoiserIndex) ? (RayGiDenoiser)_ptDenoiserIndex : pathTracingOptions.Denoiser);
            pathTracingOptions = (pathTracingOptions with
            {
                ShadingMode = CurrentPtShadingMode,
                SamplesPerFrame = spp,
                MaxBounces = bounces,
                FireflyClamp = firefly,
                Denoiser = denoiser,
                UseHardwareRayTracing = PtUseHardwareRayTracing
            }).StripRuntimeState();
        }
        else
        {
            pathTracingOptions = pathTracingOptions.StripRuntimeState();
        }

        // Modern V2 Options
        var modernV2Options = _sourceQuality.EffectiveModernV2;
        if (isModernV2 || _hasExplicitModernV2)
        {
            bool validateV2 = validate && isModernV2 && IsModernEngine && _hasExplicitModernV2;
            modernV2Options = modernV2Options with
            {
                ToneMapping = CurrentV2ToneMapping,
                ExposureEv = validateV2
                    ? FloatNumber(V2ExposureEv, -8m, 8m, "Mda.Text.Preview.V2ExposureEvLabel", modernV2Options.ExposureEv)
                    : RetainedFloat(V2ExposureEv, -8m, 8m, modernV2Options.ExposureEv),
                LightingFeedbackStrength = validateV2
                    ? FloatNumber(V2LightingFeedbackStrength, 0m, 2m, "Mda.Text.Preview.V2LightingFeedbackLabel", modernV2Options.LightingFeedbackStrength)
                    : RetainedFloat(V2LightingFeedbackStrength, 0m, 2m, modernV2Options.LightingFeedbackStrength),
                HairOnFaceShadow = V2HairOnFaceShadow,
                HairOnFaceShadowStrength = validateV2 && V2HairOnFaceShadow
                    ? FloatNumber(V2HairOnFaceShadowStrength, 0m, 1m, "Mda.Text.Preview.V2HairOnFaceStrengthLabel", modernV2Options.HairOnFaceShadowStrength)
                    : RetainedFloat(V2HairOnFaceShadowStrength, 0m, 1m, modernV2Options.HairOnFaceShadowStrength),
                EyeOverHairStencil = V2EyeOverHairStencil,
                EyeOverHairOpacity = validateV2 && V2EyeOverHairStencil
                    ? FloatNumber(V2EyeOverHairOpacity, 0m, 1m, "Mda.Text.Preview.V2EyeOverHairOpacityLabel", modernV2Options.EyeOverHairOpacity)
                    : RetainedFloat(V2EyeOverHairOpacity, 0m, 1m, modernV2Options.EyeOverHairOpacity),
                ContactShadow = V2ContactShadow,
                ContactShadowStrength = validateV2 && V2ContactShadow
                    ? FloatNumber(V2ContactShadowStrength, 0m, 1m, "Mda.Text.Preview.V2ContactShadowStrengthLabel", modernV2Options.ContactShadowStrength)
                    : RetainedFloat(V2ContactShadowStrength, 0m, 1m, modernV2Options.ContactShadowStrength),
                PerCharacterShadow = V2PerCharacterShadow,
                SceneCsm = V2SceneCsm,
                SphereNormalFace = V2SphereNormalFace,
                SmoothNormalOutline = V2SmoothNormalOutline,
                CharacterMipmaps = V2CharacterMipmaps,
                ChromaticAmbientTintStrength = validateV2
                    ? FloatNumber(V2ChromaticAmbientTintStrength, 0m, 1m, "Mda.Text.Preview.V2ChromaticAmbientTintLabel", modernV2Options.ChromaticAmbientTintStrength)
                    : RetainedFloat(V2ChromaticAmbientTintStrength, 0m, 1m, modernV2Options.ChromaticAmbientTintStrength),
                AmbientFloorConvergence = validateV2
                    ? FloatNumber(V2AmbientFloorConvergence, 0m, 1m, "Mda.Text.Preview.V2AmbientFloorConvergenceLabel", modernV2Options.AmbientFloorConvergence)
                    : RetainedFloat(V2AmbientFloorConvergence, 0m, 1m, modernV2Options.AmbientFloorConvergence),
                DarkSceneAmbientFloor = validateV2
                    ? FloatNumber(V2DarkSceneAmbientFloor, 0m, 0.5m, "Mda.Text.Preview.V2DarkSceneAmbientFloorLabel", modernV2Options.DarkSceneAmbientFloor)
                    : RetainedFloat(V2DarkSceneAmbientFloor, 0m, 0.5m, modernV2Options.DarkSceneAmbientFloor),
                RimStrength = validateV2
                    ? FloatNumber(V2RimStrength, 0m, 2m, "Mda.Text.Preview.V2RimStrengthLabel", modernV2Options.RimStrength)
                    : RetainedFloat(V2RimStrength, 0m, 2m, modernV2Options.RimStrength),
                TerminatorWarmBandStrength = validateV2
                    ? FloatNumber(V2TerminatorWarmBandStrength, 0m, 1m, "Mda.Text.Preview.V2TerminatorWarmBandLabel", modernV2Options.TerminatorWarmBandStrength)
                    : RetainedFloat(V2TerminatorWarmBandStrength, 0m, 1m, modernV2Options.TerminatorWarmBandStrength),
                ShadowHueShift = validateV2
                    ? FloatNumber(V2ShadowHueShift, -0.5m, 0.5m, "Mda.Text.Preview.V2ShadowHueShiftLabel", modernV2Options.ShadowHueShift)
                    : RetainedFloat(V2ShadowHueShift, -0.5m, 0.5m, modernV2Options.ShadowHueShift),
                HairAnisotropicSpecularStrength = validateV2
                    ? FloatNumber(V2HairAnisotropicSpecularStrength, 0m, 2m, "Mda.Text.Preview.V2HairAnisotropicSpecularLabel", modernV2Options.HairAnisotropicSpecularStrength)
                    : RetainedFloat(V2HairAnisotropicSpecularStrength, 0m, 2m, modernV2Options.HairAnisotropicSpecularStrength),
                EnableToonMultiLightBanding = V2EnableToonMultiLightBanding,
                MultiLightMaxContribution = validateV2
                    ? FloatNumber(V2MultiLightMaxContribution, 0m, 4m, "Mda.Text.Preview.V2MultiLightMaxContributionLabel", modernV2Options.MultiLightMaxContribution)
                    : RetainedFloat(V2MultiLightMaxContribution, 0m, 4m, modernV2Options.MultiLightMaxContribution)
            };
        }

        // Post-Processing: Diffusion, Bloom, AutoEmissive
        var diffusion = new ViewDiffusionOptions(
            DiffusionEnabled,
            validate && DiffusionEnabled
                ? FloatNumber(DiffusionStrength, 0m, 1m, "柔光强度", _sourceQuality.EffectiveDiffusion.Strength)
                : RetainedFloat(DiffusionStrength, 0m, 1m, _sourceQuality.EffectiveDiffusion.Strength),
            validate && DiffusionEnabled
                ? FloatNumber(DiffusionExtent, 0m, .01m, "柔光范围", _sourceQuality.EffectiveDiffusion.Extent)
                : RetainedFloat(DiffusionExtent, 0m, .01m, _sourceQuality.EffectiveDiffusion.Extent));

        var bloom = new BloomOptions(
            BloomEnabled,
            validate && BloomEnabled
                ? FloatNumber(BloomThreshold, 0.01m, 20m, "Mda.Text.Preview.BloomThresholdLabel", _sourceQuality.EffectiveBloom.Threshold)
                : RetainedFloat(BloomThreshold, 0.01m, 20m, _sourceQuality.EffectiveBloom.Threshold),
            validate && BloomEnabled
                ? FloatNumber(BloomIntensity, 0m, 4m, "Mda.Text.Preview.BloomIntensityLabel", _sourceQuality.EffectiveBloom.Intensity)
                : RetainedFloat(BloomIntensity, 0m, 4m, _sourceQuality.EffectiveBloom.Intensity),
            validate && BloomEnabled
                ? FloatNumber(BloomScatter, 0m, 1m, "Mda.Text.Preview.BloomScatterLabel", _sourceQuality.EffectiveBloom.Scatter)
                : RetainedFloat(BloomScatter, 0m, 1m, _sourceQuality.EffectiveBloom.Scatter));

        var autoEmissive = new AutoEmissiveOptions(
            AutoEmissiveEnabled,
            validate && AutoEmissiveEnabled
                ? FloatNumber(AutoEmissiveIntensity, 0m, 20m, "Mda.Text.Preview.AutoEmissiveIntensityLabel", _sourceQuality.EffectiveAutoEmissive.Intensity)
                : RetainedFloat(AutoEmissiveIntensity, 0m, 20m, _sourceQuality.EffectiveAutoEmissive.Intensity),
            validate && AutoEmissiveEnabled
                ? FloatNumber(AutoEmissiveThreshold, 0.05m, 1m, "Mda.Text.Preview.AutoEmissiveThresholdLabel", _sourceQuality.EffectiveAutoEmissive.Threshold)
                : RetainedFloat(AutoEmissiveThreshold, 0.05m, 1m, _sourceQuality.EffectiveAutoEmissive.Threshold));

        // AA, SSAA, SMAA, SurfaceOrder, RenderScale, Outline
        FrameAntialiasing? resolvedAa = pathTracing || IsTemporal
            ? FrameAntialiasing.Off
            : validate
                ? SelectedAntialiasing
                : CurrentAntialiasing;

        int? resolvedSpatial = pathTracing || IsTemporal
            ? 1
            : _spatialIndex == 0
                ? null
                : _spatialIndex > 0 && _spatialIndex <= SpatialValues.Length
                    ? SpatialValues[_spatialIndex - 1]
                    : validate ? throw Error("请选择 SSAA 采样数。") : _sourceQuality.SpatialSamples;

        SmaaQuality? resolvedSmaa = _smaaIndex == 0
            ? null
            : validate
                ? Choice<SmaaQuality>(_smaaIndex - 1, "SMAA 质量")
                : Enum.IsDefined(typeof(SmaaQuality), _smaaIndex - 1) ? (SmaaQuality)(_smaaIndex - 1) : _sourceQuality.SmaaQuality;

        SurfaceDrawOrder resolvedSurfaceOrder = _surfaceOrderIndex switch
        {
            0 => SurfaceDrawOrder.OpaqueFirst,
            1 => SurfaceDrawOrder.Original,
            _ => validate ? throw Error("Mda.Text.SurfaceOrder.Invalid") : _sourceQuality.SurfaceOrder
        };

        float resolvedRenderScale = pathTracing || IsTemporal
            ? 1f
            : validate
                ? FloatNumber(RenderScale, 0.5m, 1.5m, "Mda.Text.Preview.RenderScaleLabel", _sourceQuality.RenderScale)
                : RetainedFloat(RenderScale, 0.5m, 1.5m, _sourceQuality.RenderScale);

        float resolvedOutlineScale = validate && OutlineEnabled
            ? FloatNumber(OutlineWidthScale, 0m, 4m, "Mda.Text.Output.OutlineWidthScaleLabel", _sourceQuality.PreviewOutlineWidthScale)
            : RetainedFloat(OutlineWidthScale, 0m, 4m, _sourceQuality.PreviewOutlineWidthScale);

        bool sourceGiHasTransientState = HasGiTransientState(_sourceQuality.Gi);

        ViewQualityOptions quality = _sourceQuality with
        {
            Gi = gi == _sourceQuality.EffectiveGi && !sourceGiHasTransientState ? _sourceQuality.Gi : gi,
            TemporalUpscaling = temporal == _sourceQuality.EffectiveTemporalUpscaling ? _sourceQuality.TemporalUpscaling : temporal,
            Upscaling = upscaling == _sourceQuality.EffectiveUpscaling ? _sourceQuality.Upscaling : upscaling,
            Antialiasing = resolvedAa,
            SmaaQuality = resolvedSmaa,
            SpatialSamples = resolvedSpatial,
            SurfaceOrder = resolvedSurfaceOrder,
            PipelineMode = CurrentPipelineMode,
            PathTracing = (_hasExplicitPathTracing || pathTracing) && pathTracingOptions != _sourceQuality.EffectivePathTracing
                ? pathTracingOptions
                : (pathTracing && _sourceQuality.PathTracing is null ? pathTracingOptions : _sourceQuality.PathTracing?.StripRuntimeState()),
            ModernV2 = (_hasExplicitModernV2 || modernV2Options != _sourceQuality.EffectiveModernV2)
                ? modernV2Options
                : _sourceQuality.ModernV2,
            Diffusion = diffusion == _sourceQuality.EffectiveDiffusion ? _sourceQuality.Diffusion : diffusion,
            Bloom = (_hasExplicitBloom || bloom != _sourceQuality.EffectiveBloom) ? bloom : _sourceQuality.Bloom,
            AutoEmissive = (_hasExplicitAutoEmissive || autoEmissive != _sourceQuality.EffectiveAutoEmissive) ? autoEmissive : _sourceQuality.AutoEmissive,
            Sharpening = (_hasExplicitSharpening || sharpening != _sourceQuality.EffectiveSharpening) ? sharpening : _sourceQuality.Sharpening,
            AnisotropicFiltering = (_hasExplicitAnisotropicFiltering || CurrentAnisotropicFiltering != _sourceQuality.EffectiveAnisotropicFiltering)
                ? CurrentAnisotropicFiltering
                : _sourceQuality.AnisotropicFiltering,
            Shadow = (_hasExplicitShadow || shadowRes != _sourceQuality.EffectiveShadow.Resolution) ? shadow : _sourceQuality.Shadow,
            ShadowFilter = (_hasExplicitShadowFilter || (_sourceQuality.ShadowFilter is { } bsf && bsf != shadowFilter) || shadowFilter == ShadowFilterMode.PcfSoft)
                ? shadowFilter
                : _sourceQuality.ShadowFilter,
            ShadowSoftness = (_hasExplicitShadowSoftness || resolvedShadowSoftness != _sourceQuality.EffectiveShadowSoftness)
                ? resolvedShadowSoftness
                : _sourceQuality.ShadowSoftness,
            ScreenSpaceAo = pathTracing
                ? (ssao == _sourceQuality.EffectiveScreenSpaceAo ? _sourceQuality.ScreenSpaceAo : ssao)
                : ((_hasExplicitSsao || ssao != _sourceQuality.EffectiveScreenSpaceAo) ? ssao : _sourceQuality.ScreenSpaceAo),
            UseEnvironmentMipmaps = UseEnvironmentMipmaps,
            RenderScale = resolvedRenderScale,
            PreviewOutlineEnabled = OutlineEnabled,
            PreviewOutlineWidthScale = resolvedOutlineScale
        };

        if (IsAutomaticAa && _automaticAntialiasing is { } preferred)
            quality = EditorRenderEngineOptions.WithAutomaticExportAa(quality, preferred, captureMemory, _inheritedSpatialSamples);

        if (validate)
        {
            var report = ViewQualityCompatibility.Evaluate(quality);
            if (!report.IsValid)
                throw Error(report.Issues[0].LocalizationKey);
            if (IsClassicEngine && (!EditorRenderEngineOptions.SupportsClassicPreview(quality) || quality.PipelineMode == RenderPipelineMode.PathTracing))
                throw Error("Mda.Text.Output.ClassicQualityNotice");
            quality.Validate();
        }

        return quality;
    }

    private static RayGiOptions StripGiTransientState(RayGiOptions gi) => gi with
    {
        PreviewAcceleration = false,
        TemporalHistoryGeneration = 0,
        TemporalCameraCutKey = 0,
        ResetTemporalHistory = false
    };

    private static bool HasGiTransientState(RayGiOptions? gi) => gi is
        { PreviewAcceleration: true }
        or { TemporalHistoryGeneration: not 0 }
        or { TemporalCameraCutKey: not 0 }
        or { ResetTemporalHistory: true };

    // Internal Quality Helpers
    private FrameAntialiasing? SelectedAntialiasing => IsAutomaticAa
        ? _automaticAntialiasing
        : AntialiasingIndex >= 0 && AntialiasingIndex < AntialiasingValues.Length
            ? AntialiasingValues[AntialiasingIndex]
            : throw Error("请选择抗锯齿模式。");

    private FrameAntialiasing? CurrentAntialiasing => IsAutomaticAa
        ? _automaticAntialiasing
        : AntialiasingIndex >= 0 && AntialiasingIndex < AntialiasingValues.Length
            ? AntialiasingValues[AntialiasingIndex]
            : null;

    private int CurrentSpatialSamples => _spatialIndex > 0 && _spatialIndex <= SpatialValues.Length
        ? SpatialValues[_spatialIndex - 1]
        : 1;

    private ShadowFilterMode CurrentShadowFilter => _shadowFilterIndex >= 0 && _shadowFilterIndex < ShadowFilterValues.Length
        ? ShadowFilterValues[_shadowFilterIndex]
        : ShadowFilterMode.Linear;

    private int CurrentAnisotropicFiltering => _anisotropicFilteringIndex >= 0 && _anisotropicFilteringIndex < AnisotropicValues.Length
        ? AnisotropicValues[_anisotropicFilteringIndex]
        : 1;

    private int CurrentSsaoSampleCount => _ssaoSampleCountIndex >= 0 && _ssaoSampleCountIndex < SsaoSampleCountValues.Length
        ? SsaoSampleCountValues[_ssaoSampleCountIndex]
        : 8;

    private RenderPipelineMode CurrentPipelineMode => _pipelineModeIndex >= 0 && _pipelineModeIndex < PipelineModeValues.Length
        ? PipelineModeValues[_pipelineModeIndex]
        : RenderPipelineMode.ModernV2;

    private ModernV2ToneMappingMode CurrentV2ToneMapping => _v2ToneMappingIndex >= 0 && _v2ToneMappingIndex < ToneMappingValues.Length
        ? ToneMappingValues[_v2ToneMappingIndex]
        : ModernV2ToneMappingMode.GtUchimura;

    private PathTracingShadingMode CurrentPtShadingMode => _ptShadingModeIndex >= 0 && _ptShadingModeIndex < PtShadingModeValues.Length
        ? PtShadingModeValues[_ptShadingModeIndex]
        : PathTracingShadingMode.ToonHybrid;

    private LightingMode CurrentGiMode => _giIndex >= 0 && _giIndex < GiValues.Length
        ? GiValues[_giIndex]
        : LightingMode.Legacy;

    private ViewTemporalUpscalingMode CurrentTemporalMode => _temporalIndex >= 0 && _temporalIndex < TemporalValues.Length
        ? TemporalValues[_temporalIndex]
        : ViewTemporalUpscalingMode.Off;

    private ViewCaptureMemoryMode CurrentCaptureMemory => Enum.IsDefined(typeof(ViewCaptureMemoryMode), _captureMemoryIndex)
        ? (ViewCaptureMemoryMode)_captureMemoryIndex
        : ViewCaptureMemoryMode.Auto;

    private bool GiAvailable(LightingMode mode) => mode switch
    {
        LightingMode.Legacy => true,
        LightingMode.SoftwareRayTracing => IsSoftwareRtAvailable,
        _ => IsHardwareRtAvailable
    };

    private bool TemporalAvailable(ViewTemporalUpscalingMode mode) => mode switch
    {
        ViewTemporalUpscalingMode.Off => true,
        ViewTemporalUpscalingMode.Fsr => IsFsrAvailable,
        ViewTemporalUpscalingMode.XeSs => IsXeSsAvailable,
        _ => false
    };

    private bool TemporalQualityAvailable(ViewTemporalUpscalingMode mode, int value) => mode switch
    {
        ViewTemporalUpscalingMode.XeSs => _giCapabilities.DeviceUnavailableReason is null
            && _giCapabilities.XeSs is { Available: true } xess
            && xess.SupportedQualities.Contains(value),
        _ => true
    };

    private int[] ComputeTemporalQualityValues()
    {
        var mode = CurrentTemporalMode;
        IEnumerable<int> values = mode switch
        {
            ViewTemporalUpscalingMode.XeSs => _giCapabilitiesReady && _giCapabilities.XeSs is { Available: true, SupportedQualities.Count: > 0 } xess
                ? xess.SupportedQualities
                : Enum.GetValues<ViewXeSsQuality>().Select(static value => (int)value),
            _ => Enum.GetValues<ViewTemporalQualityPreset>().Select(static value => (int)value)
        };
        var result = values.Distinct().Order().ToList();
        int baselineValue = BaselineTemporalQuality;
        if (mode == _loadedTemporalBaseline.Mode && !result.Contains(baselineValue))
            result.Add(baselineValue);
        return result.ToArray();
    }

    private int BaselineTemporalQuality => CurrentTemporalMode switch
    {
        ViewTemporalUpscalingMode.XeSs => (int)_loadedTemporalBaseline.XeSsQuality,
        _ => (int)_loadedTemporalBaseline.QualityPreset
    };

    private static bool SequenceEquals(int[] a, int[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] != b[i]) return false;
        }
        return true;
    }

    private void SyncTemporalQualities(int? preferredQualityValue, bool notify)
    {
        var mode = CurrentTemporalMode;
        bool isXeSs = mode == ViewTemporalUpscalingMode.XeSs;
        int[] newValues = ComputeTemporalQualityValues();
        int targetIndex = preferredQualityValue is { } preferred && Array.IndexOf(newValues, preferred) is int match && match >= 0
            ? match
            : Math.Max(0, Array.IndexOf(newValues, BaselineTemporalQuality));

        bool sameList = _temporalQualities.Count == newValues.Length
            && _temporalQualitiesAreXeSs == isXeSs
            && SequenceEquals(_temporalQualityValues, newValues);

        if (sameList)
        {
            foreach (var choice in _temporalQualities)
                choice.RefreshLabel();
            bool indexChanged = _temporalQualityIndex != targetIndex;
            _temporalQualityIndex = targetIndex;
            if (notify && indexChanged)
                Changed(nameof(TemporalQualityIndex));
            return;
        }

        bool hadExistingChoices = _temporalQualities.Count > 0;
        var labelMode = isXeSs ? ViewTemporalUpscalingMode.XeSs : ViewTemporalUpscalingMode.Fsr;
        _temporalQualityValues = newValues;
        _temporalQualitiesAreXeSs = isXeSs;
        _temporalQualities = newValues.Select(value =>
            new OutputSettingsChoice(() => TemporalQualityChoiceLabel(labelMode, value))).ToArray();

        if (!notify)
        {
            _temporalQualityIndex = targetIndex;
            if (hadExistingChoices)
                _temporalQualitiesReplaced = true;
            return;
        }

        _temporalQualitiesReplaced = false;
        bool prevSuppress = _refreshingLocalization;
        _refreshingLocalization = true;
        try
        {
            // Pulse -1 -> targetIndex so Avalonia 11.3 ComboBox cannot deduplicate SelectedIndex after ItemsSource reset.
            _temporalQualityIndex = -1;
            Changed(nameof(TemporalQualities));
            Changed(nameof(TemporalQualityIndex));
            _temporalQualityIndex = targetIndex;
            Changed(nameof(TemporalQualityIndex));
        }
        finally
        {
            _refreshingLocalization = prevSuppress;
        }
    }

    private string GiModeChoiceLabel(LightingMode mode)
    {
        string label = mode switch
        {
            LightingMode.Legacy => Text("Mda.Text.Context.OptionOff"),
            LightingMode.SoftwareRayTracing => Text("软件一次 GI"),
            _ => Text("硬件一次 GI")
        };
        return mode == LightingMode.Legacy || !_giCapabilitiesReady || GiAvailable(mode)
            ? label
            : Format("{0}（不可用）", label);
    }

    private string UpscalingChoiceLabel(ViewUpscalingMode mode)
    {
        string label = mode == ViewUpscalingMode.Fsr1 ? "FSR 1" : Text("Mda.Text.Context.OptionOff");
        return mode == ViewUpscalingMode.Off || !_giCapabilitiesReady || IsSpatialUpscalingAvailable
            ? label
            : Format("{0}（不可用）", label);
    }

    private string TemporalModeChoiceLabel(ViewTemporalUpscalingMode mode)
    {
        string label = mode switch
        {
            ViewTemporalUpscalingMode.Fsr => "FSR",
            ViewTemporalUpscalingMode.XeSs => "XeSS",
            _ => Text("Mda.Text.Context.OptionOff")
        };
        return mode == ViewTemporalUpscalingMode.Off || !_giCapabilitiesReady || TemporalAvailable(mode)
            ? label
            : Format("{0}（不可用）", label);
    }

    private string TemporalQualityChoiceLabel(ViewTemporalUpscalingMode mode, int value)
    {
        string label = mode switch
        {
            ViewTemporalUpscalingMode.XeSs => Text(((ViewXeSsQuality)value) switch
            {
                ViewXeSsQuality.UltraPerformance => "极限性能",
                ViewXeSsQuality.Performance => "性能",
                ViewXeSsQuality.Balanced => "均衡",
                ViewXeSsQuality.Quality => "画质",
                ViewXeSsQuality.UltraQuality => "超画质",
                ViewXeSsQuality.UltraQualityPlus => "超画质+",
                _ => "原生抗锯齿"
            }),
            _ => Text(((ViewTemporalQualityPreset)value) switch
            {
                ViewTemporalQualityPreset.UltraPerformance => "极限性能",
                ViewTemporalQualityPreset.Performance => "性能",
                ViewTemporalQualityPreset.Balanced => "均衡",
                ViewTemporalQualityPreset.Quality => "画质",
                _ => "原生抗锯齿"
            })
        };
        return !_giCapabilitiesReady || TemporalQualityAvailable(mode, value)
            ? label
            : Format("{0}（不可用）", label);
    }
}
