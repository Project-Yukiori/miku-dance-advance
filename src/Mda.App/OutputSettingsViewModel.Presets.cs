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
    private static readonly (decimal Width, decimal Height)[] ResolutionPresetDimensions =
    [
        (1280m, 720m),
        (1920m, 1080m),
        (2560m, 1440m),
        (3840m, 2160m),
        (1080m, 1920m)
    ];

    private static readonly decimal[] FrameRatePresetValues = [24m, 30m, 60m, 120m];

    private int _resolutionPresetIndex = 1;
    private int _frameRatePresetIndex = 1;
    private int _selectedCustomPresetIndex = -1;
    private ViewQualityOptions? _appliedCustomPresetQuality;
    private bool _suppressCustomPresetApply;
    private string _presetStatusNoticeKey = string.Empty;

    private void InitializePresetsState()
    {
        _resolutionPresetIndex = MatchResolutionPreset(_width, _height);
        _frameRatePresetIndex = MatchFrameRatePreset(_framesPerSecond);
        CustomPresets = EditorPreferences.LoadCustomPreviewPresets(out _, _customPresetsPath);
        _selectedCustomPresetIndex = -1;
        _appliedCustomPresetQuality = null;
    }

    // 1. Resolution Quick Presets
    public string ResolutionPresetLabel => Text("Mda.Text.Output.ResolutionPresetLabel");
    public IReadOnlyList<OutputSettingsChoice> ResolutionPresets { get; } =
    [
        new(() => Text("Mda.Text.Output.ResolutionPreset.720p")),
        new(() => Text("Mda.Text.Output.ResolutionPreset.1080p")),
        new(() => Text("Mda.Text.Output.ResolutionPreset.1440p")),
        new(() => Text("Mda.Text.Output.ResolutionPreset.4k")),
        new(() => Text("Mda.Text.Output.ResolutionPreset.Vertical1080p")),
        new(() => Text("Mda.Text.Output.ResolutionPreset.Custom"))
    ];

    public int ResolutionPresetIndex
    {
        get => _resolutionPresetIndex;
        set
        {
            if (_refreshingLocalization || _syncingDimensions) return;
            if (value < 0 || value >= ResolutionPresets.Count) return;
            if (_resolutionPresetIndex == value) return;
            _resolutionPresetIndex = value;
            bool wChanged = false, hChanged = false;
            if (value < ResolutionPresetDimensions.Length)
            {
                var (w, h) = ResolutionPresetDimensions[value];
                wChanged = _width != w;
                hChanged = _height != h;
                _width = w;
                _height = h;
            }
            _syncingDimensions = true;
            try
            {
                Changed(nameof(ResolutionPresetIndex));
                if (wChanged) Changed(nameof(Width));
                if (hChanged) Changed(nameof(Height));
            }
            finally { _syncingDimensions = false; }
            if (wChanged || hChanged) NotifyDerived();
        }
    }

    private static int MatchResolutionPreset(decimal? width, decimal? height)
    {
        if (width is { } w && height is { } h)
        {
            for (int i = 0; i < ResolutionPresetDimensions.Length; i++)
            {
                if (ResolutionPresetDimensions[i].Width == w && ResolutionPresetDimensions[i].Height == h)
                    return i;
            }
        }
        return ResolutionPresetDimensions.Length; // Custom
    }

    private bool TrySyncResolutionPresetFromDimensions()
    {
        if (_syncingDimensions) return false;
        int matched = MatchResolutionPreset(_width, _height);
        if (_resolutionPresetIndex == matched) return false;
        _resolutionPresetIndex = matched;
        return true;
    }

    // 2. Frame Rate Quick Presets
    public string FrameRatePresetLabel => Text("Mda.Text.Output.FrameRatePresetLabel");
    public IReadOnlyList<OutputSettingsChoice> FrameRatePresets { get; } =
    [
        new(() => "24 fps"),
        new(() => "30 fps"),
        new(() => "60 fps"),
        new(() => "120 fps"),
        new(() => Text("Mda.Text.Output.FrameRatePreset.Custom"))
    ];

    public int FrameRatePresetIndex
    {
        get => _frameRatePresetIndex;
        set
        {
            if (_refreshingLocalization || _syncingFrameRate) return;
            if (value < 0 || value >= FrameRatePresets.Count) return;
            if (_frameRatePresetIndex == value) return;
            _frameRatePresetIndex = value;
            bool fpsChanged = false;
            if (value < FrameRatePresetValues.Length)
            {
                decimal target = FrameRatePresetValues[value];
                fpsChanged = _framesPerSecond != target;
                _framesPerSecond = target;
            }
            _syncingFrameRate = true;
            try
            {
                Changed(nameof(FrameRatePresetIndex));
                if (fpsChanged) Changed(nameof(FramesPerSecond));
            }
            finally { _syncingFrameRate = false; }
            if (fpsChanged) NotifyDerived();
        }
    }

    private static int MatchFrameRatePreset(decimal? fps)
    {
        if (fps is { } v)
        {
            for (int i = 0; i < FrameRatePresetValues.Length; i++)
            {
                if (FrameRatePresetValues[i] == v)
                    return i;
            }
        }
        return FrameRatePresetValues.Length; // Custom
    }

    private bool TrySyncFrameRatePresetFromValue()
    {
        if (_syncingFrameRate) return false;
        int matched = MatchFrameRatePreset(_framesPerSecond);
        if (_frameRatePresetIndex == matched) return false;
        _frameRatePresetIndex = matched;
        return true;
    }

    // 3. Quick Frame Range Actions
    public uint CurrentEditorFrame => _currentFrame;
    public uint LastEditorKeyframe => _lastKeyframe;
    public string FrameRangeFullLabel => Text("Mda.Text.Output.FrameRangeFullAction");
    public string FrameRangeCurrentLabel => Text("Mda.Text.Output.FrameRangeCurrentAction");

    public void ApplyFullRange()
    {
        bool startChanged = _startFrame != 0m;
        bool endChanged = _endFrame != _lastKeyframe;
        _startFrame = 0m;
        _endFrame = _lastKeyframe;
        _endFrameFollowsAnimation = true;
        if (startChanged) Changed(nameof(StartFrame));
        if (endChanged) Changed(nameof(EndFrame));
        NotifyDerived();
    }

    public void ApplyCurrentFrame()
    {
        bool startChanged = _startFrame != _currentFrame;
        bool endChanged = _endFrame != _currentFrame;
        _startFrame = _currentFrame;
        _endFrame = _currentFrame;
        _endFrameFollowsAnimation = false;
        if (startChanged) Changed(nameof(StartFrame));
        if (endChanged) Changed(nameof(EndFrame));
        NotifyDerived();
    }

    // 4. Built-in & Custom Quality Presets + LoadFromPreview
    public string PresetPerformanceLabel => Text("Mda.Text.Preview.Preset.Performance");
    public string PresetBalancedLabel => Text("Mda.Text.Preview.Preset.Balanced");
    public string PresetHighLabel => Text("Mda.Text.Preview.Preset.High");
    public string PresetUltraRayTracedLabel => Text("Mda.Text.Preview.Preset.UltraRayTraced");
    public string CustomPresetPlaceholder => Text("Mda.Text.Output.CustomPresetPlaceholder");
    public string CustomPresetNoneLabel => Text("Mda.Text.Output.CustomPresetNone");

    public string PresetStatusNotice
    {
        get => string.IsNullOrEmpty(_presetStatusNoticeKey) ? string.Empty : Text(_presetStatusNoticeKey);
        private set
        {
            if (_presetStatusNoticeKey == value) return;
            _presetStatusNoticeKey = value;
            Changed(nameof(PresetStatusNotice));
            Changed(nameof(HasPresetStatusNotice));
        }
    }
    public bool HasPresetStatusNotice => !string.IsNullOrEmpty(PresetStatusNotice);

    public IReadOnlyList<EditorPreviewCustomPreset> CustomPresets { get; private set; } = [];
    public bool HasCustomPresets => CustomPresets.Count > 0;

    public int SelectedCustomPresetIndex
    {
        get => _selectedCustomPresetIndex;
        set
        {
            if (_refreshingLocalization || _suppressCustomPresetApply) return;
            if (value < -1 || value >= CustomPresets.Count) return;
            if (_selectedCustomPresetIndex == value) return;
            if (value >= 0)
            {
                ApplyCustomPreset(value);
                return;
            }
            _selectedCustomPresetIndex = -1;
            _appliedCustomPresetQuality = null;
            Changed(nameof(SelectedCustomPresetIndex));
            Changed(nameof(ActivePresetLabel));
        }
    }

    public bool IsPerformancePresetActive => TryGetMatchedBuiltInExportPreset(out var kind) && kind == BuiltInPreviewPresetKind.Performance;
    public bool IsBalancedPresetActive => TryGetMatchedBuiltInExportPreset(out var kind) && kind == BuiltInPreviewPresetKind.Balanced;
    public bool IsHighPresetActive => TryGetMatchedBuiltInExportPreset(out var kind) && kind == BuiltInPreviewPresetKind.High;
    public bool IsUltraRayTracedPresetActive => TryGetMatchedBuiltInExportPreset(out var kind) && kind == BuiltInPreviewPresetKind.UltraRayTraced;

    public string ActivePresetLabel
    {
        get
        {
            var current = BuildQualityForPreviewOrEstimate();
            var normalizedCurrent = NormalizeForExportPresetMatch(current);
            if (TryMatchBuiltInExportPreset(normalizedCurrent, out var kind))
            {
                return kind switch
                {
                    BuiltInPreviewPresetKind.Performance => PresetPerformanceLabel,
                    BuiltInPreviewPresetKind.Balanced => PresetBalancedLabel,
                    BuiltInPreviewPresetKind.High => PresetHighLabel,
                    BuiltInPreviewPresetKind.UltraRayTraced => PresetUltraRayTracedLabel,
                    _ => Text("Mda.Text.Preview.Preset.CustomActive")
                };
            }
            if (_selectedCustomPresetIndex >= 0 && _selectedCustomPresetIndex < CustomPresets.Count)
            {
                var selected = CustomPresets[_selectedCustomPresetIndex];
                if ((_appliedCustomPresetQuality is { } applied && ViewQualityPresets.AreEquivalent(normalizedCurrent, applied))
                    || ViewQualityPresets.AreEquivalent(normalizedCurrent, NormalizeForExportPresetMatch(selected.Quality)))
                    return selected.Name;
            }
            foreach (var preset in CustomPresets)
            {
                if (ViewQualityPresets.AreEquivalent(normalizedCurrent, NormalizeForExportPresetMatch(preset.Quality)))
                    return preset.Name;
            }
            return Text("Mda.Text.Preview.Preset.CustomActive");
        }
    }

    private static ViewQualityOptions NormalizeForExportPresetMatch(ViewQualityOptions quality)
        => EditorRenderEngineOptions.StripPreviewOnlyForExport(quality) with { AdaptiveVramSampling = true };

    private bool TryGetMatchedBuiltInExportPreset(out BuiltInPreviewPresetKind kind)
        => TryMatchBuiltInExportPreset(NormalizeForExportPresetMatch(BuildQualityForPreviewOrEstimate()), out kind);

    private static bool TryMatchBuiltInExportPreset(ViewQualityOptions normalizedCurrent, out BuiltInPreviewPresetKind kind)
    {
        BuiltInPreviewPresetKind[] standardKinds =
        [
            BuiltInPreviewPresetKind.Performance,
            BuiltInPreviewPresetKind.Balanced,
            BuiltInPreviewPresetKind.High
        ];
        foreach (var candidate in standardKinds)
        {
            if (ViewQualityPresets.AreEquivalent(normalizedCurrent, NormalizeForExportPresetMatch(ViewQualityPresets.Create(candidate))))
            {
                kind = candidate;
                return true;
            }
        }
        if (ViewQualityPresets.AreEquivalent(normalizedCurrent, NormalizeForExportPresetMatch(ViewQualityPresets.Create(BuiltInPreviewPresetKind.UltraRayTraced, hardwareGiAvailable: true, softwareGiAvailable: true)))
            || ViewQualityPresets.AreEquivalent(normalizedCurrent, NormalizeForExportPresetMatch(ViewQualityPresets.Create(BuiltInPreviewPresetKind.UltraRayTraced, hardwareGiAvailable: false, softwareGiAvailable: true)))
            || ViewQualityPresets.AreEquivalent(normalizedCurrent, NormalizeForExportPresetMatch(ViewQualityPresets.Create(BuiltInPreviewPresetKind.UltraRayTraced, hardwareGiAvailable: false, softwareGiAvailable: false))))
        {
            kind = BuiltInPreviewPresetKind.UltraRayTraced;
            return true;
        }
        kind = default;
        return false;
    }

    public void ApplyBuiltInPreset(BuiltInPreviewPresetKind kind)
    {
        if (IsClassicEngine) return;
        ValidationMessage = string.Empty;
        if (kind == BuiltInPreviewPresetKind.UltraRayTraced)
        {
            bool hwGi = _giCapabilitiesReady ? IsHardwareRtAvailable : true;
            bool swGi = _giCapabilitiesReady ? IsSoftwareRtAvailable : true;
            _pendingUltraGiFallback = !_giCapabilitiesReady;
            var raw = ViewQualityPresets.Create(kind, hwGi, swGi);
            var stripped = EditorRenderEngineOptions.StripPreviewOnlyForExport(raw);
            LoadQualityFromOptions(stripped, disableAutomaticAa: true, resetCustomPresetSelection: true);
            if (_giCapabilitiesReady)
            {
                if (!hwGi && swGi)
                    PresetStatusNotice = "Mda.Text.Preview.Preset.UltraFallbackNotice";
                else if (!hwGi && !swGi)
                    PresetStatusNotice = "Mda.Text.Preview.Preset.UltraUnavailableNotice";
                else
                    PresetStatusNotice = string.Empty;
            }
            else
            {
                PresetStatusNotice = string.Empty;
            }
            NotifyAllQualityChanged();
            return;
        }

        _pendingUltraGiFallback = false;
        var rawPreset = ViewQualityPresets.Create(kind);
        var strippedPreset = EditorRenderEngineOptions.StripPreviewOnlyForExport(rawPreset);
        LoadQualityFromOptions(strippedPreset, disableAutomaticAa: true, resetCustomPresetSelection: true);
        PresetStatusNotice = string.Empty;
        NotifyAllQualityChanged();
    }

    private void SyncSelectedCustomPresetAfterEdit()
    {
        if (_refreshingLocalization || _suppressCustomPresetApply)
            return;
        if (_selectedCustomPresetIndex < 0 || _selectedCustomPresetIndex >= CustomPresets.Count)
            return;

        var currentNormalized = NormalizeForExportPresetMatch(BuildQualityForPreviewOrEstimate());
        var expected = _appliedCustomPresetQuality
            ?? NormalizeForExportPresetMatch(CustomPresets[_selectedCustomPresetIndex].Quality);
        if (ViewQualityPresets.AreEquivalent(currentNormalized, expected))
            return;

        bool prevSuppress = _suppressCustomPresetApply;
        _suppressCustomPresetApply = true;
        try
        {
            _selectedCustomPresetIndex = -1;
            _appliedCustomPresetQuality = null;
            Changed(nameof(SelectedCustomPresetIndex));
        }
        finally
        {
            _suppressCustomPresetApply = prevSuppress;
        }
    }

    public bool ApplyCustomPreset(int index)
    {
        if (IsClassicEngine || index < 0 || index >= CustomPresets.Count)
            return false;
        var chosen = CustomPresets[index];
        _pendingUltraGiFallback = false;
        ValidationMessage = string.Empty;
        var stripped = EditorRenderEngineOptions.StripPreviewOnlyForExport(chosen.Quality);
        bool prevSuppress = _suppressCustomPresetApply;
        _suppressCustomPresetApply = true;
        try
        {
            _selectedCustomPresetIndex = index;
            LoadQualityFromOptions(stripped, disableAutomaticAa: true, resetCustomPresetSelection: false);
            _appliedCustomPresetQuality = NormalizeForExportPresetMatch(BuildQualityForPreviewOrEstimate());
        }
        finally { _suppressCustomPresetApply = prevSuppress; }
        PresetStatusNotice = string.Empty;
        NotifyAllQualityChanged();
        return true;
    }

    public bool ApplyCustomPreset(string presetId)
    {
        if (IsClassicEngine || string.IsNullOrWhiteSpace(presetId))
            return false;
        for (int i = 0; i < CustomPresets.Count; i++)
        {
            if (StringComparer.Ordinal.Equals(CustomPresets[i].Id, presetId))
                return ApplyCustomPreset(i);
        }
        return false;
    }

    public void ReloadCustomPresets()
    {
        string? previousId = _selectedCustomPresetIndex >= 0 && _selectedCustomPresetIndex < CustomPresets.Count
            ? CustomPresets[_selectedCustomPresetIndex].Id
            : null;
        CustomPresets = EditorPreferences.LoadCustomPreviewPresets(out _, _customPresetsPath);
        int matched = -1;
        if (previousId is not null)
        {
            for (int i = 0; i < CustomPresets.Count; i++)
            {
                if (StringComparer.Ordinal.Equals(CustomPresets[i].Id, previousId))
                {
                    matched = i;
                    break;
                }
            }
        }
        if (matched < 0)
            _appliedCustomPresetQuality = null;
        bool prevSuppress = _suppressCustomPresetApply;
        _suppressCustomPresetApply = true;
        try
        {
            _selectedCustomPresetIndex = -1;
            Changed(nameof(CustomPresets));
            Changed(nameof(HasCustomPresets));
            Changed(nameof(SelectedCustomPresetIndex));
            if (matched >= 0)
            {
                _selectedCustomPresetIndex = matched;
                Changed(nameof(SelectedCustomPresetIndex));
            }
        }
        finally { _suppressCustomPresetApply = prevSuppress; }
        Changed(nameof(ActivePresetLabel));
    }

    public bool CanLoadFromPreview => IsModernEngine && _getPreviewQuality is not null;
    public string LoadFromPreviewLabel => Text("Mda.Text.Output.LoadFromPreviewAction");

    public bool LoadFromPreview()
    {
        if (!CanLoadFromPreview || _getPreviewQuality is null)
            return false;
        var previewQuality = _getPreviewQuality();
        if (previewQuality is null)
            return false;
        _pendingUltraGiFallback = false;
        ValidationMessage = string.Empty;
        var stripped = EditorRenderEngineOptions.StripPreviewOnlyForExport(previewQuality);
        LoadQualityFromOptions(stripped, disableAutomaticAa: true, resetCustomPresetSelection: true);
        PresetStatusNotice = "Mda.Text.Output.LoadFromPreviewDone";
        NotifyAllQualityChanged();
        return true;
    }

    // 5. Live Export Resolution VRAM & Load Estimate
    private int ResolveEstimateWidth()
        => _width is { } w && w >= 1m && w <= 32768m ? (int)decimal.Truncate(w) : _sourcePreset.Export.Width;

    private int ResolveEstimateHeight()
        => _height is { } h && h >= 1m && h <= 32768m ? (int)decimal.Truncate(h) : _sourcePreset.Export.Height;

    private ulong? ResolveVramBudgetBytes()
    {
        bool useRuntimeAdapter = !string.IsNullOrWhiteSpace(_runtimeInfo?.AdapterName);
        bool isWarp = useRuntimeAdapter ? _runtimeInfo!.IsWarp : (_runtimeInfo?.IsWarp == true || _giCapabilities.IsWarp);
        if (isWarp)
            return null;
        bool capabilitiesMatchDisplayedAdapter = !useRuntimeAdapter
            || (!string.IsNullOrWhiteSpace(_giCapabilities.AdapterName)
                && string.Equals(_runtimeInfo!.AdapterName!.Trim(), _giCapabilities.AdapterName.Trim(), StringComparison.OrdinalIgnoreCase));
        return useRuntimeAdapter
            ? _runtimeInfo!.LocalVideoMemoryBudgetBytes
                ?? (capabilitiesMatchDisplayedAdapter ? _giCapabilities.LocalVideoMemoryBudgetBytes : null)
            : _giCapabilities.LocalVideoMemoryBudgetBytes;
    }

    public PreviewQualityResourceEstimate ResourceEstimate => PreviewQualityResourceEstimator.Estimate(
        BuildQualityForPreviewOrEstimate(),
        ResolveEstimateWidth(),
        ResolveEstimateHeight(),
        ResolveVramBudgetBytes(),
        isClassicEngine: IsClassicEngine);

    public string EstimateHeader => Text("Mda.Text.Output.EstimateHeader");
    public string EstimateResolutionLabel => Text("Mda.Text.Output.EstimateResolutionLabel");
    public string EstimateDisclaimer => Text("Mda.Text.Output.EstimateDisclaimer");

    public string EstimateAdapterText
    {
        get
        {
            bool useRuntimeAdapter = !string.IsNullOrWhiteSpace(_runtimeInfo?.AdapterName);
            string? name = useRuntimeAdapter ? _runtimeInfo!.AdapterName : _giCapabilities.AdapterName;
            if (string.IsNullOrWhiteSpace(name))
                return Text("Mda.Text.Preview.Estimate.AdapterUnavailable");
            bool isWarp = useRuntimeAdapter ? _runtimeInfo!.IsWarp : (_runtimeInfo?.IsWarp == true || _giCapabilities.IsWarp);
            return isWarp ? Format("{0} (WARP)", name) : name;
        }
    }

    public string EstimateExportResolutionText
    {
        get
        {
            var est = ResourceEstimate;
            return $"{est.ViewportWidth} × {est.ViewportHeight}";
        }
    }

    public string EstimateInternalResolutionText
    {
        get
        {
            var est = ResourceEstimate;
            if (IsClassicEngine)
                return $"{est.RenderWidth} × {est.RenderHeight}";
            int scalePct = (int)Math.Round(est.RenderWidth * 100.0 / Math.Max(1, est.ViewportWidth));
            return $"{est.RenderWidth} × {est.RenderHeight} ({scalePct}%)";
        }
    }

    public string EstimateVramText
    {
        get
        {
            var est = ResourceEstimate;
            if (est.AdapterBudgetMiB is { } budgetMiB && budgetMiB > 0)
            {
                double pct = Math.Min(999.9, (est.BudgetUsageRatio ?? 0) * 100.0);
                return Format("Mda.Text.Preview.Estimate.VramWithBudget", est.EstimatedRenderBufferMiB, budgetMiB, pct);
            }
            return Format("Mda.Text.Preview.Estimate.VramOnly", est.EstimatedRenderBufferMiB);
        }
    }

    public double EstimateVramProgressPercent
    {
        get
        {
            var est = ResourceEstimate;
            double ratio = est.BudgetUsageRatio ?? (est.EstimatedRenderBufferMiB / 2048.0);
            return Math.Clamp(ratio * 100.0, 0.0, 100.0);
        }
    }

    public bool EstimateIsOverBudget => !IsClassicEngine && ResourceEstimate.IsOverBudget;
    public bool EstimateHasBudget => ResourceEstimate.AdapterBudgetMiB is > 0;

    public PreviewPerformanceLoadTier EstimateLoadTier => ResourceEstimate.LoadTier;
    public string EstimateLoadTierText => EstimateLoadTier switch
    {
        PreviewPerformanceLoadTier.Light => Text("Mda.Text.Preview.Estimate.LoadLight"),
        PreviewPerformanceLoadTier.Moderate => Text("Mda.Text.Preview.Estimate.LoadModerate"),
        PreviewPerformanceLoadTier.High => Text("Mda.Text.Preview.Estimate.LoadHigh"),
        _ => Text("Mda.Text.Preview.Estimate.LoadHeavy")
    };
    public bool IsLoadLight => EstimateLoadTier == PreviewPerformanceLoadTier.Light;
    public bool IsLoadModerate => EstimateLoadTier == PreviewPerformanceLoadTier.Moderate;
    public bool IsLoadHigh => EstimateLoadTier == PreviewPerformanceLoadTier.High;
    public bool IsLoadHeavy => EstimateLoadTier == PreviewPerformanceLoadTier.Heavy;

    public string QualityOverviewSummary
    {
        get
        {
            if (IsClassicEngine)
                return Text("Mda.Text.Output.ClassicQualityNotice");
            string pipeline = PipelineModes[Math.Clamp(_pipelineModeIndex, 0, PipelineModes.Count - 1)].Label;
            if (IsPathTracing)
            {
                string ptStyle = PtShadingModes[Math.Clamp(_ptShadingModeIndex, 0, PtShadingModes.Count - 1)].Label;
                string ptDenoise = PtDenoisers[Math.Clamp(_ptDenoiserIndex, 0, PtDenoisers.Count - 1)].Label;
                string ptBounces = Format("Mda.Text.Preview.OverviewPtBounces", _ptMaxBounces ?? 4);
                return $"{pipeline} · {ptStyle} · {_ptSamplesPerFrame ?? 1} SPP · {ptBounces} · {ptDenoise}";
            }
            string aa = CurrentTemporalMode != ViewTemporalUpscalingMode.Off
                ? TemporalModes[Math.Clamp(_temporalIndex, 0, TemporalModes.Count - 1)].Label
                : IsFsr1
                    ? "FSR 1"
                    : !IsAutomaticAa && CurrentAntialiasing == FrameAntialiasing.Smaa1X
                        ? $"SMAA ({SmaaQualities[Math.Clamp(_smaaIndex, 0, SmaaQualities.Count - 1)].Label})"
                        : AntialiasingModes[Math.Clamp(_antialiasingIndex, 0, AntialiasingModes.Count - 1)].Label;
            string ssaa = SpatialSamples[Math.Clamp(_spatialIndex, 0, SpatialSamples.Count - 1)].Label;
            int shadowRes = _shadowResolutionIndex >= 0 && _shadowResolutionIndex < ShadowResolutionValues.Length
                ? ShadowResolutionValues[_shadowResolutionIndex]
                : 2048;
            string shadow = shadowRes > 0
                ? $"{shadowRes}×{shadowRes} ({ShadowFilters[Math.Clamp(_shadowFilterIndex, 0, ShadowFilters.Count - 1)].Label})"
                : Text("Mda.Text.Context.OptionOff");
            string gi = GiModes[Math.Clamp(_giIndex, 0, GiModes.Count - 1)].Label;
            string ssao = SsaoEnabled ? $"SSAO {_ssaoStrength ?? 0.4m:0.##}" : $"SSAO {Text("Mda.Text.Context.OptionOff")}";
            string diff = DiffusionEnabled ? Text("Mda.Text.1251a1baefb5") : Text("Mda.Text.Context.OptionOff");
            string tm = V2ToneMappingModes[Math.Clamp(_v2ToneMappingIndex, 0, V2ToneMappingModes.Count - 1)].Label;
            return $"{pipeline} ({tm}) · {aa} · SSAA {ssaa} · {Text("Mda.Text.Preview.RenderScaleLabel")} {(_renderScale ?? 1m):0.##}× · {Text("Mda.Text.Preview.ShadowResolutionLabel")} {shadow} · {ssao} · GI {gi} · {Text("柔光")} {diff}";
        }
    }
}
