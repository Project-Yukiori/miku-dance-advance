// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using Yukiori.Application;
using Yukiori.Core;
using Yukiori.Plugins.Contracts;
using Yukiori.ViewOutput;
using Yukiori.ViewOutput.FFmpeg;
using static Mda.App.EditorLocalization;

namespace Mda.App;

public enum OutputMediaKind { PngImage, PngSequence, Video }

/// <summary>Optional plugin frame-processor and custom-sink configuration for an offline export run.</summary>
public sealed record EditorExportPluginOptions(
    string? SinkPluginId = null,
    string? SinkRegistrationId = null,
    StyleMaterialBindingData? SinkOptions = null,
    IReadOnlyList<string>? FrameProcessorRegistrationIds = null,
    IReadOnlyDictionary<string, StyleMaterialBindingData>? FrameProcessorParameters = null,
    IPluginExportSinkProvider? DirectSinkProvider = null,
    IReadOnlyList<IPluginExportFrameProcessor>? DirectFrameProcessors = null,
    bool HasAudio = false,
    int AudioSampleRate = 0,
    int AudioChannels = 0);

/// <summary>A detached host configuration. Applying it does not start an export or change the live scene.</summary>
public sealed record OutputSettingsDraft(ViewOutputPresetDefinition Preset, ExportRequest Request,
    OutputMediaKind MediaKind, string Destination, bool TransparentBackground, Vector4 BackgroundColor,
    FfmpegOutputOptions? VideoOptions, bool EndFrameFollowsAnimation = false,
    EditorExportPluginOptions? PluginOptions = null)
{
    // Keep automatic intent distinct from both an explicit Off and null (inherit the scene).
    internal bool AutomaticAntialiasing { get; init; }
    internal Yukiori.ViewOutput.Images.PngFrameReceipt? PreviewReceipt { get; init; }
    internal bool? PreviewPhysicsEnabled { get; init; }
    internal bool AllowPngOverwrite { get; init; } = true;
    public bool IncludeAudio { get; init; } = true;

    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(Preset);
        ArgumentNullException.ThrowIfNull(Request);
        Request.Validate();
        if (!Enum.IsDefined(MediaKind)) throw Error("请选择输出类型。");
        ArgumentException.ThrowIfNullOrWhiteSpace(Destination);
        _ = Path.GetFullPath(Destination);
        bool usesPluginSink = PluginOptions is not null
            && (PluginOptions.DirectSinkProvider is not null
                || !string.IsNullOrWhiteSpace(PluginOptions.SinkPluginId)
                || !string.IsNullOrWhiteSpace(PluginOptions.SinkRegistrationId));
        if (!usesPluginSink && MediaKind == OutputMediaKind.PngImage && Request.Plan.FrameCount != 1)
            throw Error("单张图片只能包含一帧。");
        if (!usesPluginSink && MediaKind == OutputMediaKind.PngImage && !Path.GetExtension(Destination).Equals(".png", StringComparison.OrdinalIgnoreCase))
            throw Error("图片路径需要以 .png 结尾。");
        if (!usesPluginSink && MediaKind == OutputMediaKind.Video)
        {
            if (TransparentBackground) throw Error("当前视频格式不保留透明度，请使用 PNG 图片或序列。");
            if (VideoOptions is null) throw Error("请设置视频编码参数。");
            if (!string.Equals(VideoOptions.OutputPath, Destination, StringComparison.Ordinal))
                throw Error("视频编码路径与输出路径不同。");
            VideoOptions.Validate(Request.Plan);
        }
        if (TransparentBackground && ((Request.Quality?.EffectiveUpscaling.Mode ?? ViewUpscalingMode.Off) != ViewUpscalingMode.Off
            || (Request.Quality?.EffectiveTemporalUpscaling.Mode ?? ViewTemporalUpscalingMode.Off) != ViewTemporalUpscalingMode.Off))
            throw Error("透明图片请关闭超分与时域重建；可使用 SMAA 和 SSAA。");
        if (TransparentBackground && Request.Quality?.Antialiasing == FrameAntialiasing.Taa)
            throw Error("Mda.Text.Output.TransparentRejectsTaa");
        OriginalFrameMath.Validate(new(OriginalAlphaBlendMode.Normal, true, false,
            BackgroundColor: BackgroundColor, AlphaOutput: FrameAlphaOutput.Straight));
        if (BackgroundColor.W != (TransparentBackground ? 0 : 1))
            throw Error("背景透明度与输出设置不一致。");
    }
}

public sealed class OutputPluginSinkChoice(
    string? pluginId,
    string? registrationId,
    ExportSinkMetadata? metadata,
    Func<string> labelProvider) : INotifyPropertyChanged
{
    public string? PluginId { get; } = pluginId;
    public string? RegistrationId { get; } = registrationId;
    public ExportSinkMetadata? Metadata { get; } = metadata;
    public bool IsBuiltIn => Metadata is null;
    public string Label => labelProvider();
    public event PropertyChangedEventHandler? PropertyChanged;
    internal void RefreshLabel() => PropertyChanged?.Invoke(this, new(nameof(Label)));
    public override string ToString() => Label;
}

public sealed class OutputFrameProcessorChoice(
    string pluginId,
    string registrationId,
    IPluginExportFrameProcessor processor,
    bool isEnabled,
    StyleMaterialBindingData? parametersData) : INotifyPropertyChanged
{
    private bool _isEnabled = isEnabled;
    private StyleMaterialBindingData? _parametersData = parametersData;

    public string PluginId { get; } = pluginId;
    public string RegistrationId { get; } = registrationId;
    public IPluginExportFrameProcessor Processor { get; } = processor;
    public string DisplayName => Processor.DisplayName.Resolve(CurrentLanguage) is { Length: > 0 } n ? n : Processor.ProcessorId;
    public int Order => Processor.Order;
    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled == value) return;
            _isEnabled = value;
            PropertyChanged?.Invoke(this, new(nameof(IsEnabled)));
        }
    }
    public StyleMaterialBindingData? ParametersData
    {
        get => _parametersData;
        set
        {
            _parametersData = value;
            PropertyChanged?.Invoke(this, new(nameof(ParametersData)));
        }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    internal void RefreshLabel() => PropertyChanged?.Invoke(this, new(nameof(DisplayName)));
}

/// <summary>Editable presentation copy, validated by the existing ViewOutput and FFmpeg contracts.</summary>
public sealed partial class OutputSettingsViewModel : INotifyPropertyChanged
{
    private readonly EditorPluginService? _pluginService;
    private readonly EditorExportPluginOptions? _preservedPluginOptions;
    private int _selectedSinkIndex;
    private StyleMaterialBindingData? _sinkOptionsData;
    private readonly ViewOutputPresetDefinition _sourcePreset;
    private ViewQualityOptions _sourceQuality;
    private readonly FfmpegOutputOptions _sourceEncoding;
    private readonly Vector4 _sourceBackground;
    private readonly decimal _initialFramesPerSecond;
    private readonly uint _currentFrame;
    private readonly uint _lastKeyframe;
    private readonly bool _hasPaletteReceiver;
    private readonly bool _supportsCaptureMemory;
    private readonly bool _hasPhysicalStageMaterial;
    private readonly FrameAntialiasing? _inheritedAntialiasing;
    private readonly int? _inheritedSpatialSamples;
    private readonly FrameAntialiasing? _automaticAntialiasing;
    private readonly EditorSceneAudioSummary _audioSummary;
    private readonly EditorPreviewRuntimeInfo? _runtimeInfo;
    private readonly Func<ViewQualityOptions?>? _getPreviewQuality;
    private readonly string? _customPresetsPath;

    private bool _refreshingLocalization;
    private bool _syncingDimensions;
    private bool _syncingFrameRate;
    private bool _includeAudio = true;
    private int _mediaKindIndex = 2, _encoderIndex = 2, _rateControlIndex, _speedIndex = 1, _profileIndex, _levelIndex;
    private decimal? _width = 1920, _height = 1080, _framesPerSecond = 30;
    private decimal? _startFrame, _endFrame, _preRoll, _quality = 23, _threads = 2, _timeoutSeconds = 120;
    private bool _endFrameFollowsAnimation;
    private decimal? _targetBitrate = 12_000_000, _maximumBitrate = 20_000_000, _bufferSize = 40_000_000, _keyframeInterval = 60;
    private bool _transparentBackground, _limitBitrate, _customKeyframeInterval;
    private string _destination = Path.Combine(EditorUserDataPaths.DefaultOutputDirectory, "MDA-output.mp4");
    private string _validationMessage = string.Empty;
    private Exception? _validationError;

    private static readonly VideoEncoder[] EncoderValues =
    [
        VideoEncoder.RawVideo,
        VideoEncoder.H264Software,
        VideoEncoder.HevcSoftware,
        VideoEncoder.Av1AomSoftware,
        VideoEncoder.Av1SvtSoftware,
        VideoEncoder.H264Nvenc,
        VideoEncoder.HevcNvenc,
        VideoEncoder.Av1Nvenc
    ];

    public OutputSettingsViewModel(OutputSettingsDraft? current = null, uint currentFrame = 0, uint lastKeyframe = 0,
        bool hasPaletteReceiver = false, ViewQualityOptions? defaultQuality = null, bool supportsCaptureMemory = true)
        : this(current, currentFrame, lastKeyframe, hasPaletteReceiver, defaultQuality, supportsCaptureMemory, null)
    {
    }

    internal OutputSettingsViewModel(OutputSettingsDraft? current, uint currentFrame, uint lastKeyframe,
        bool hasPaletteReceiver, ViewQualityOptions? defaultQuality, bool supportsCaptureMemory,
        EditorPluginService? pluginService,
        bool hasPhysicalStageMaterial = false,
        FrameAntialiasing? inheritedAntialiasing = null,
        int? inheritedSpatialSamples = null,
        FrameAntialiasing? automaticAntialiasing = null,
        EditorSceneAudioSummary? audioSummary = null,
        EditorPreviewRuntimeInfo? runtimeInfo = null,
        Func<ViewQualityOptions?>? getPreviewQuality = null,
        string? customPresetsPath = null)
    {
        _pluginService = pluginService;
        _preservedPluginOptions = current?.PluginOptions;
        _currentFrame = currentFrame;
        _lastKeyframe = lastKeyframe;
        _hasPaletteReceiver = hasPaletteReceiver;
        _supportsCaptureMemory = supportsCaptureMemory;
        _hasPhysicalStageMaterial = hasPhysicalStageMaterial;
        _inheritedAntialiasing = inheritedAntialiasing;
        _inheritedSpatialSamples = inheritedSpatialSamples;
        _audioSummary = audioSummary ?? EditorSceneAudioSummary.None;
        _runtimeInfo = runtimeInfo;
        _getPreviewQuality = getPreviewQuality;
        _customPresetsPath = customPresetsPath;
        _includeAudio = current?.IncludeAudio ?? true;

        _sourcePreset = current?.Preset ?? new("local.editor-output", Text("编辑器输出"), new(1280, 720),
            new(1920, 1080, new(30), defaultQuality ?? new(Antialiasing: FrameAntialiasing.Off, SpatialSamples: 1)));
        _sourceQuality = _sourcePreset.Export.Quality ?? new();
        _sourceBackground = current?.BackgroundColor ?? Vector4.One;
        _sourceEncoding = current?.VideoOptions ?? (_sourcePreset.Encoding is { } encoding
            ? FfmpegEncodingPreset.ToOptions(encoding, EncodingValidationPath(encoding),
                _sourcePreset.Export.CreateRequest(0, 0).Plan)
            : new("MDA-output.mp4") { BackgroundRed = 255, BackgroundGreen = 255, BackgroundBlue = 255 });

        var export = _sourcePreset.Export;
        _captureMemoryIndex = supportsCaptureMemory ? (int)(current?.Request.CaptureMemory ?? export.CaptureMemory) : 0;
        _width = export.Width;
        _height = export.Height;
        decimal sourceFps = (decimal)export.FrameRate.Numerator / export.FrameRate.Denominator;
        _initialFramesPerSecond = decimal.Round(sourceFps, sourceFps < .001m ? 6 : 3);
        _framesPerSecond = _initialFramesPerSecond;

        // A new animation export covers its authored range, independently of the editor cursor.
        _startFrame = current?.Request.Plan.StartFrame ?? 0u;
        _endFrameFollowsAnimation = current?.EndFrameFollowsAnimation ?? true;
        _endFrame = _endFrameFollowsAnimation ? lastKeyframe : current!.Request.Plan.EndFrame;
        _preRoll = current?.Request.Plan.PhysicsPreRollFrames ?? 0;

        if (current is not null)
        {
            current.Validate();
            _mediaKindIndex = (int)current.MediaKind;
            _destination = current.Destination;
            _transparentBackground = current.TransparentBackground;
        }

        _encoderIndex = Array.IndexOf(EncoderValues, _sourceEncoding.Encoder);
        _rateControlIndex = (int)_sourceEncoding.RateControl;
        _speedIndex = (int)_sourceEncoding.Speed;
        _profileIndex = (int)_sourceEncoding.Profile;
        _levelIndex = (int)_sourceEncoding.Level;
        _quality = _sourceEncoding.Quality;
        _threads = _sourceEncoding.Threads;
        _timeoutSeconds = (decimal)_sourceEncoding.Timeout.TotalSeconds;
        _targetBitrate = _sourceEncoding.TargetBitrate ?? 12_000_000;
        _maximumBitrate = _sourceEncoding.MaximumBitrate ?? 20_000_000;
        _bufferSize = _sourceEncoding.BufferSize ?? 40_000_000;
        _limitBitrate = _sourceEncoding.MaximumBitrate.HasValue;
        _customKeyframeInterval = _sourceEncoding.KeyframeInterval.HasValue;
        _keyframeInterval = _sourceEncoding.KeyframeInterval ?? 60;
        if (current is null && _encoderIndex == 0) _destination = Path.ChangeExtension(_destination, ".avi");

        bool useAutomatic = automaticAntialiasing.HasValue && current is not { AutomaticAntialiasing: false };
        if (automaticAntialiasing is { } preferred)
            _automaticAntialiasing = hasPhysicalStageMaterial ? FrameAntialiasing.Off : preferred;

        AntialiasingModes = BuildAntialiasingChoices();
        GiModes = GiValues.Select(mode => new OutputSettingsChoice(() => GiModeChoiceLabel(mode))).ToArray();
        UpscalingModes =
        [
            new(() => Text("Mda.Text.Context.OptionOff")),
            new(() => UpscalingChoiceLabel(ViewUpscalingMode.Fsr1))
        ];
        TemporalModes =
        [
            new(() => Text("Mda.Text.Context.OptionOff")),
            new(() => TemporalModeChoiceLabel(ViewTemporalUpscalingMode.Fsr)),
            new(() => TemporalModeChoiceLabel(ViewTemporalUpscalingMode.XeSs))
        ];

        LoadQualityFromOptions(_sourceQuality, disableAutomaticAa: !useAutomatic, resetCustomPresetSelection: true);
        InitializePresetsState();

        var sinks = new List<OutputPluginSinkChoice>
        {
            new(null, null, null, () => Text("Mda.Text.Output.Sink.BuiltIn"))
        };
        if (_pluginService is not null)
        {
            foreach (var ext in _pluginService.ExportSinkProviders)
            {
                var meta = ext.Value.Metadata;
                sinks.Add(new OutputPluginSinkChoice(
                    ext.PluginId,
                    ext.RegistrationId,
                    meta,
                    () =>
                    {
                        string name = meta.DisplayName.Resolve(CurrentLanguage) is { Length: > 0 } n ? n : meta.SinkId;
                        string normExt = NormalizeSinkExtension(meta.FileExtension);
                        return string.IsNullOrEmpty(normExt) ? name : $"{name} ({normExt})";
                    }));
            }
        }
        ExportSinks = sinks.AsReadOnly();
        if (current?.PluginOptions is { } prevOpts)
        {
            int matched = sinks.FindIndex(s => !s.IsBuiltIn
                && (string.IsNullOrWhiteSpace(prevOpts.SinkPluginId) || string.Equals(s.PluginId, prevOpts.SinkPluginId, StringComparison.Ordinal))
                && (string.Equals(s.RegistrationId, prevOpts.SinkRegistrationId, StringComparison.Ordinal)
                    || string.Equals(s.Metadata?.SinkId, prevOpts.SinkRegistrationId, StringComparison.Ordinal)));
            _selectedSinkIndex = matched > 0 ? matched : 0;
            if (_selectedSinkIndex > 0)
                _sinkOptionsData = prevOpts.SinkOptions;
        }

        if (_pluginService is not null)
        {
            var prevIds = current?.PluginOptions?.FrameProcessorRegistrationIds;
            var prevOrder = new Dictionary<string, int>(StringComparer.Ordinal);
            if (prevIds is not null)
            {
                for (int i = 0; i < prevIds.Count; i++)
                    prevOrder.TryAdd(prevIds[i], i);
            }
            var prevParams = current?.PluginOptions?.FrameProcessorParameters;
            var orderedProcs = _pluginService.ExportFrameProcessors
                .OrderBy(ext => prevOrder.TryGetValue(ext.RegistrationId, out int idx)
                    ? idx
                    : (prevOrder.TryGetValue(ext.Value.ProcessorId, out int pidx) ? pidx : int.MaxValue))
                .ThenBy(static ext => ext.Value.Order)
                .ThenBy(static ext => ext.RegistrationId, StringComparer.Ordinal);

            foreach (var ext in orderedProcs)
            {
                bool enabled = prevOrder.ContainsKey(ext.RegistrationId) || prevOrder.ContainsKey(ext.Value.ProcessorId);
                StyleMaterialBindingData? paramData = null;
                prevParams?.TryGetValue(ext.Value.ProcessorId, out paramData);
                FrameProcessors.Add(new OutputFrameProcessorChoice(
                    ext.PluginId,
                    ext.RegistrationId,
                    ext.Value,
                    enabled,
                    paramData));
            }
        }

        Observe(this, static model => model.RefreshLocalization());
    }

    // Portable encoding data deliberately has no destination. Probe only its enum to choose the validation suffix.
    private static string EncodingValidationPath(ViewOutputEncodingPreset encoding)
    {
        using var json = System.Text.Json.JsonDocument.Parse(encoding.DataJson);
        return json.RootElement.TryGetProperty("encoder", out var encoder) && encoder.GetString() == nameof(VideoEncoder.RawVideo)
            ? "MDA-output.avi" : "MDA-output.mp4";
    }

    public IReadOnlyList<OutputSettingsChoice> MediaKinds { get; } = [new(() => Text("PNG 图片")), new(() => Text("PNG 图片序列")), new(() => Text("视频"))];
    public IReadOnlyList<OutputSettingsChoice> Encoders { get; } = [new(() => Text("Raw · 无压缩")), new(() => Text("H.264 · 软件")), new(() => Text("HEVC · 软件")), new(() => Text("AV1 · AOM 软件")), new(() => Text("AV1 · SVT 软件")), new(() => "H.264 · NVENC"), new(() => "HEVC · NVENC"), new(() => "AV1 · NVENC")];
    public IReadOnlyList<OutputSettingsChoice> RateControls { get; } = [new(() => Text("恒定画质")), new(() => Text("目标码率"))];
    public IReadOnlyList<OutputSettingsChoice> Speeds { get; } = [new(() => Text("快速")), new(() => Text("均衡")), new(() => Text("慢速"))];
    public IReadOnlyList<OutputSettingsChoice> Profiles { get; } = [new(() => Text("自动")), new(() => "H.264 Main"), new(() => "H.264 High"), new(() => "HEVC Main"), new(() => "AV1 Main")];
    public IReadOnlyList<OutputSettingsChoice> Levels { get; } = [new(() => Text("自动")), new(() => "H.264 · 4.1")];

    public IReadOnlyList<OutputPluginSinkChoice> ExportSinks { get; }
    public ObservableCollection<OutputFrameProcessorChoice> FrameProcessors { get; } = [];
    public bool HasCustomPluginSinks => ExportSinks.Count > 1;
    public bool HasFrameProcessors => FrameProcessors.Count > 0;
    public bool HasPluginExportExtensions => HasCustomPluginSinks || HasFrameProcessors;
    public OutputPluginSinkChoice? SelectedPluginSink => _selectedSinkIndex > 0 && _selectedSinkIndex < ExportSinks.Count ? ExportSinks[_selectedSinkIndex] : null;
    public bool IsCustomPluginSink => SelectedPluginSink is not null;
    public bool IsBuiltInSink => !IsCustomPluginSink;

    public int SelectedSinkIndex
    {
        get => _selectedSinkIndex;
        set
        {
            if (_refreshingLocalization || value < 0 || value >= ExportSinks.Count) return;
            if (!Set(ref _selectedSinkIndex, value)) return;
            _sinkOptionsData = null;
            if (IsCustomPluginSink) TransparentBackground = false;
            UpdateDestinationExtension();
            Changed(nameof(SelectedPluginSink));
            Changed(nameof(IsCustomPluginSink));
            Changed(nameof(IsBuiltInSink));
            Changed(nameof(SinkOptionsData));
        }
    }

    public StyleMaterialBindingData? SinkOptionsData
    {
        get => _sinkOptionsData;
        set
        {
            _sinkOptionsData = value;
            Changed(nameof(SinkOptionsData));
        }
    }

    public void MoveFrameProcessor(int index, int delta)
    {
        int target = index + delta;
        if ((uint)index >= (uint)FrameProcessors.Count || (uint)target >= (uint)FrameProcessors.Count || delta == 0)
            return;
        FrameProcessors.Move(index, target);
    }

    private static string NormalizeSinkExtension(string? ext)
    {
        if (string.IsNullOrWhiteSpace(ext)) return ".out";
        string trimmed = ext.Trim();
        return trimmed.StartsWith('.') ? trimmed : "." + trimmed;
    }

    public int MediaKindIndex
    {
        get => _mediaKindIndex;
        set
        {
            if (!Set(ref _mediaKindIndex, value)) return;
            if (value == 2) TransparentBackground = false;
            UpdateDestinationExtension();
        }
    }
    public int EncoderIndex { get => _encoderIndex; set { if (Set(ref _encoderIndex, value)) UpdateDestinationExtension(); } }
    public int RateControlIndex { get => _rateControlIndex; set => Set(ref _rateControlIndex, value); }
    public int SpeedIndex { get => _speedIndex; set => Set(ref _speedIndex, value); }
    public int ProfileIndex { get => _profileIndex; set => Set(ref _profileIndex, value); }
    public int LevelIndex { get => _levelIndex; set => Set(ref _levelIndex, value); }

    public decimal? Width
    {
        get => _width;
        set
        {
            if (_refreshingLocalization || _width == value) return;
            _width = value;
            bool presetChanged = TrySyncResolutionPresetFromDimensions();
            Changed(nameof(Width));
            if (presetChanged)
            {
                _syncingDimensions = true;
                try { Changed(nameof(ResolutionPresetIndex)); }
                finally { _syncingDimensions = false; }
            }
            NotifyDerived();
        }
    }

    public decimal? Height
    {
        get => _height;
        set
        {
            if (_refreshingLocalization || _height == value) return;
            _height = value;
            bool presetChanged = TrySyncResolutionPresetFromDimensions();
            Changed(nameof(Height));
            if (presetChanged)
            {
                _syncingDimensions = true;
                try { Changed(nameof(ResolutionPresetIndex)); }
                finally { _syncingDimensions = false; }
            }
            NotifyDerived();
        }
    }

    public decimal? FramesPerSecond
    {
        get => _framesPerSecond;
        set
        {
            if (_refreshingLocalization || _framesPerSecond == value) return;
            _framesPerSecond = value;
            bool presetChanged = TrySyncFrameRatePresetFromValue();
            Changed(nameof(FramesPerSecond));
            if (presetChanged)
            {
                _syncingFrameRate = true;
                try { Changed(nameof(FrameRatePresetIndex)); }
                finally { _syncingFrameRate = false; }
            }
            NotifyDerived();
        }
    }

    public decimal? StartFrame { get => _startFrame; set => Set(ref _startFrame, value); }
    public decimal? EndFrame
    {
        get => _endFrame;
        set
        {
            if (_refreshingLocalization || _endFrame == value) return;
            _endFrame = value;
            _endFrameFollowsAnimation = false;
            Changed(nameof(EndFrame));
            NotifyDerived();
        }
    }
    public decimal? PreRoll { get => _preRoll; set => Set(ref _preRoll, value); }
    public decimal? Quality { get => _quality; set => Set(ref _quality, value); }
    public decimal? Threads { get => _threads; set => Set(ref _threads, value); }
    public decimal? TimeoutSeconds { get => _timeoutSeconds; set => Set(ref _timeoutSeconds, value); }
    public decimal? TargetBitrate { get => _targetBitrate; set => Set(ref _targetBitrate, value); }
    public decimal? MaximumBitrate { get => _maximumBitrate; set => Set(ref _maximumBitrate, value); }
    public decimal? BufferSize { get => _bufferSize; set => Set(ref _bufferSize, value); }
    public string MaximumBitrateHint => FormatBitrateHint(MaximumBitrate);
    public string BufferSizeHint => FormatBufferSizeHint(BufferSize);
    public decimal? KeyframeInterval { get => _keyframeInterval; set => Set(ref _keyframeInterval, value); }
    public bool TransparentBackground { get => _transparentBackground; set => Set(ref _transparentBackground, value); }
    public bool LimitBitrate { get => _limitBitrate; set => Set(ref _limitBitrate, value); }
    public bool CustomKeyframeInterval { get => _customKeyframeInterval; set => Set(ref _customKeyframeInterval, value); }
    public string Destination { get => _destination; set => Set(ref _destination, value); }

    // Audio export toggle & scene audio track status
    public bool IncludeAudio { get => _includeAudio; set => Set(ref _includeAudio, value); }
    public bool IsAudioToggleEnabled => IsVideo;
    public bool HasEnabledAudioTrack => _audioSummary.HasEnabledTrack;
    public bool HasAudioTrackWarning => IsVideo && IncludeAudio && _audioSummary.HasMultipleEnabledTracks;
    public bool HasEffectiveVideoAudio => IsVideo && IncludeAudio && _audioSummary.HasEnabledTrack;
    public string IncludeAudioLabel => Text("Mda.Text.Output.IncludeAudioLabel");
    public string AudioTrackStatus
    {
        get
        {
            if (_audioSummary.HasMultipleEnabledTracks)
                return Format("Mda.Text.Output.AudioTrackMultipleWarning", _audioSummary.EnabledCount);
            if (_audioSummary.HasEnabledTrack)
            {
                string trackLabel = string.IsNullOrWhiteSpace(_audioSummary.TrackName) ? "PCM WAV" : _audioSummary.TrackName;
                return IncludeAudio
                    ? Format("Mda.Text.Output.AudioTrackActive", trackLabel)
                    : Format("Mda.Text.Output.AudioTrackDisabledByOption", trackLabel);
            }
            return Text("Mda.Text.Output.AudioTrackNone");
        }
    }

    public string ValidationMessage
    {
        get => Text(_validationError is { } error ? FriendlyError(error) : _validationMessage);
        private set
        {
            bool hadError = _validationError is not null;
            _validationError = null;
            if (!Set(ref _validationMessage, value) && hadError)
            {
                Changed(nameof(ValidationMessage));
                Changed(nameof(HasValidationMessage));
            }
        }
    }
    public bool HasValidationMessage => !string.IsNullOrEmpty(ValidationMessage);

    public bool IsVideo => !IsCustomPluginSink && MediaKindIndex == 2;
    public bool IsImage => !IsCustomPluginSink && !IsVideo;
    public bool IsSequence => !IsCustomPluginSink && MediaKindIndex == 1;
    public bool IsInterval => IsCustomPluginSink || MediaKindIndex != 0;
    public bool IsCompressed => IsVideo && EncoderIndex > 0;
    public bool IsConstantQuality => IsCompressed && RateControlIndex == 0;
    public bool IsTargetBitrate => IsCompressed && RateControlIndex == 1;
    public bool IsLimitedBitrate => IsCompressed && LimitBitrate;
    public bool IsCustomKeyframeInterval => IsCompressed && CustomKeyframeInterval;

    public string RequiredExtension => SelectedPluginSink is { Metadata: { } meta }
        ? NormalizeSinkExtension(meta.FileExtension)
        : IsVideo ? EncoderIndex == 0 ? ".avi" : ".mp4" : ".png";
    public string DestinationLabel => Text(IsSequence ? "新序列文件夹" : "输出文件");
    public string DestinationHint => SelectedPluginSink is { Metadata: { } meta }
        ? Format("Mda.Text.Output.Sink.DestinationHint", RequiredExtension,
            Text(meta.SupportsAudio ? "Mda.Text.Output.Sink.AudioSupported" : "Mda.Text.Output.Sink.AudioNone"))
        : IsSequence ? Text("每帧一个 PNG；使用新文件夹。")
        : IsVideo
            ? (HasEffectiveVideoAudio ? Format("Mda.Text.Output.DestinationHintWithAudio", RequiredExtension) : Format("{0} · 无音轨", RequiredExtension))
            : "PNG · sRGB";
    public string QualityHint => Text(EncoderIndex is 3 or 4 or 7 ? "0–63，数值越小画质越高。" : EncoderIndex is >= 5 ? "1–51，数值越小画质越高。" : "0–51，数值越小画质越高。");

    public string Summary
    {
        get
        {
            try
            {
                var plan = CreatePlan();
                decimal fps = FramesPerSecond!.Value;
                return Format("{0} × {1}  ·  {2:0.######} fps  ·  {3:N0} 帧", plan.Width, plan.Height, fps, plan.FrameCount);
            }
            catch (Exception error) when (error is ArgumentException or OverflowException) { return Text("调整尺寸、帧率与帧区间后查看输出摘要。"); }
        }
    }

    public void ClearValidation() => ValidationMessage = string.Empty;
    public void SetValidationMessage(string message) => ValidationMessage = message;

    public bool TryCreate(out OutputSettingsDraft? result)
    {
        result = null;
        try
        {
            var kind = (OutputMediaKind)MediaKindIndex;
            var plan = CreatePlan();
            if (TransparentBackground && IsVideo) throw Error("视频不保留透明度，请选择 PNG 图片或序列。");

            var captureMemory = Choice<ViewCaptureMemoryMode>(CaptureMemoryIndex, "Mda.Text.CaptureMemory.Label");
            if (!SupportsCaptureMemory && captureMemory != ViewCaptureMemoryMode.Auto)
                throw Error("Mda.Text.CaptureMemory.ModernOnly");

            var quality = BuildValidatedQuality(captureMemory);
            var request = new ExportRequest(plan, quality, captureMemory);
            request.Validate();

            var destination = Destination.Trim();
            if (string.IsNullOrWhiteSpace(destination)) throw Error("请选择输出文件或新序列文件夹。");

            FfmpegOutputOptions? video = null;
            if (IsVideo)
            {
                if (EncoderIndex < 0 || EncoderIndex >= EncoderValues.Length) throw Error("请选择编码器。");
                video = _sourceEncoding with
                {
                    OutputPath = destination,
                    Encoder = EncoderValues[EncoderIndex],
                    RateControl = EncoderIndex == 0 ? VideoRateControl.ConstantQuality : Choice<VideoRateControl>(RateControlIndex, "码率模式"),
                    Speed = IsCompressed ? Choice<VideoSpeed>(SpeedIndex, "编码速度") : _sourceEncoding.Speed,
                    Quality = EncoderIndex == 0 ? 23 : IsConstantQuality
                        ? (int)Whole(Quality, int.MinValue, int.MaxValue, "恒定画质") : _sourceEncoding.Quality,
                    TargetBitrate = IsTargetBitrate ? Whole(TargetBitrate, 1000, 2_000_000_000, "目标码率") : null,
                    MaximumBitrate = IsLimitedBitrate ? Whole(MaximumBitrate, 1000, 2_000_000_000, "最大码率") : null,
                    BufferSize = IsLimitedBitrate ? Whole(BufferSize, 1000, 2_000_000_000, "缓冲大小") : null,
                    KeyframeInterval = IsCustomKeyframeInterval ? (int)Whole(KeyframeInterval, 1, 10000, "关键帧间隔") : null,
                    Profile = EncoderIndex == 0 ? VideoProfile.Automatic : Choice<VideoProfile>(ProfileIndex, "Mda.Text.ed7970f0e1c4"),
                    Level = EncoderIndex == 0 ? VideoLevel.Automatic : Choice<VideoLevel>(LevelIndex, "Mda.Text.205e474810d6"),
                    Threads = (int)Whole(Threads, 1, 64, "软件编码线程"),
                    Timeout = TimeSpan.FromSeconds((double)Number(TimeoutSeconds, .001m, 86400, "编码等待时间"))
                };
                video.Validate(plan);
            }

            var export = new ViewExportPreset(plan.Width, plan.Height, plan.FrameRate, quality, captureMemory);
            export.Validate();
            // Preview is kept exactly as supplied; the preset constructor also detaches mutable runtime history markers.
            var preset = new ViewOutputPresetDefinition(_sourcePreset.StableId, _sourcePreset.Name, _sourcePreset.Preview,
                export, video is null ? _sourcePreset.Encoding : FfmpegEncodingPreset.FromOptions(video));

            EditorExportPluginOptions pluginOptions;
            if (_pluginService is not null)
            {
                string[] enabledProcessorIds = FrameProcessors
                    .Where(static p => p.IsEnabled)
                    .Select(static p => p.RegistrationId)
                    .ToArray(); // Explicit [] when none checked so BuildExportRunHooks never treats null as "run all".
                Dictionary<string, StyleMaterialBindingData>? procParams = null;
                foreach (var proc in FrameProcessors)
                {
                    if (proc.IsEnabled && proc.ParametersData is { } pdata)
                    {
                        procParams ??= new Dictionary<string, StyleMaterialBindingData>(StringComparer.Ordinal);
                        procParams[proc.Processor.ProcessorId] = pdata;
                    }
                }
                var sink = SelectedPluginSink;
                pluginOptions = new EditorExportPluginOptions(
                    SinkPluginId: sink?.PluginId,
                    SinkRegistrationId: sink?.RegistrationId,
                    SinkOptions: sink is not null ? _sinkOptionsData : null,
                    FrameProcessorRegistrationIds: enabledProcessorIds,
                    FrameProcessorParameters: procParams);
            }
            else if (_preservedPluginOptions is not null)
            {
                pluginOptions = _preservedPluginOptions.FrameProcessorRegistrationIds is null
                    && (_preservedPluginOptions.DirectFrameProcessors is null or { Count: 0 })
                    ? _preservedPluginOptions with { FrameProcessorRegistrationIds = [] }
                    : _preservedPluginOptions;
            }
            else
            {
                pluginOptions = new EditorExportPluginOptions(FrameProcessorRegistrationIds: []);
            }

            // A hidden background must round-trip exactly, without quantizing the source RGB to codec bytes.
            var draft = new OutputSettingsDraft(preset, request, kind, destination, TransparentBackground,
                new(_sourceBackground.X, _sourceBackground.Y, _sourceBackground.Z, TransparentBackground ? 0 : 1), video,
                _endFrameFollowsAnimation, pluginOptions)
            {
                AutomaticAntialiasing = IsAutomaticAa,
                IncludeAudio = IncludeAudio
            };
            draft.Validate();
            result = draft;
            ValidationMessage = string.Empty;
            return true;
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or OverflowException or PathTooLongException)
        {
            _validationError = error;
            Changed(nameof(ValidationMessage));
            Changed(nameof(HasValidationMessage));
            return false;
        }
    }

    private OfflineFramePlan CreatePlan()
    {
        int width = (int)Whole(Width, 1, 32768, "宽度"), height = (int)Whole(Height, 1, 32768, "高度");
        var frameRate = CreateFrameRate();
        uint start = (uint)Whole(StartFrame, 0, uint.MaxValue, "起始帧");
        uint end = IsInterval ? (uint)Whole(EndFrame, 0, uint.MaxValue, "结束帧") : start;
        uint preRoll = (uint)Whole(PreRoll, 0, uint.MaxValue, "物理预滚帧数");
        if (end < start) throw Error("结束帧不能早于起始帧。");
        if (preRoll > start) throw Error("物理预滚不能越过第 0 帧，请减少预滚或提高起始帧。");
        return new(width, height, frameRate, start, end, preRoll, includeEndFrame: !IsInterval || end == start);
    }

    private OfflineFrameRate CreateFrameRate()
    {
        decimal fps = Number(FramesPerSecond, .000001m, 1_000_000, "帧率");
        // Displaying a rounded fps value must not change an existing exact timing ratio.
        if (fps == _initialFramesPerSecond) return _sourcePreset.Export.FrameRate;
        decimal scaled = fps * 1_000_000;
        if (scaled != decimal.Truncate(scaled)) throw Error("帧率最多保留 6 位小数。");
        long numerator = (long)scaled, denominator = 1_000_000;
        long divisor = (long)BigInteger.GreatestCommonDivisor(numerator, denominator);
        numerator /= divisor; denominator /= divisor;
        if (numerator > 1_000_000) throw Error("当前帧率超出支持范围，请使用常见整数或小数帧率。");
        return new((int)numerator, (int)denominator);
    }

    private void UpdateDestinationExtension()
    {
        if (string.IsNullOrWhiteSpace(Destination)) return;
        try
        {
            if (IsSequence)
                Destination = Path.Combine(Path.GetDirectoryName(Destination) ?? string.Empty, "MDA-frames");
            else Destination = Path.ChangeExtension(Destination, RequiredExtension);
        }
        catch (ArgumentException) { /* Keep incomplete user input editable; Apply reports the invalid path. */ }
    }

    private static long Whole(decimal? value, long minimum, long maximum, string label)
    {
        decimal number = Number(value, minimum, maximum, label);
        if (decimal.Truncate(number) != number) throw Error("{0}需要整数。", Label(label));
        return (long)number;
    }

    private static decimal Number(decimal? value, decimal minimum, decimal maximum, string label)
    {
        if (value is null || value < minimum || value > maximum) throw Error("{0}应为 {1}–{2}。", Label(label), minimum, maximum);
        return value.Value;
    }

    private static float FloatNumber(decimal? value, decimal minimum, decimal maximum, string label, float original)
    {
        decimal number = Number(value, minimum, maximum, label);
        return number == (decimal)original ? original : (float)number;
    }

    // Disabled fields retain valid typed values or their original settings; incomplete edits are not applied.
    private static decimal RetainedNumber(decimal? value, decimal minimum, decimal maximum, decimal original)
        => value is { } number && number >= minimum && number <= maximum ? number : original;

    private static float RetainedFloat(decimal? value, decimal minimum, decimal maximum, float original)
    {
        decimal retained = RetainedNumber(value, minimum, maximum, (decimal)original);
        return retained == (decimal)original ? original : (float)retained;
    }

    private static T Choice<T>(int index, string label) where T : struct, Enum => Enum.IsDefined(typeof(T), index)
        ? (T)Enum.ToObject(typeof(T), index) : throw Error("请选择{0}。", Label(label));

    private static string FriendlyError(Exception error)
    {
        if (error is EditorLocalizedArgumentException) return error.Message;
        string text = error.Message;
        if (text.StartsWith("YUV 4:2:0", StringComparison.Ordinal)) return "当前压缩视频要求宽度和高度都是偶数，请调整尺寸。";
        if (text.Contains("explicit constant quality", StringComparison.Ordinal)) return "当前编码器的画质数值超出范围，请按画质下方提示调整。";
        if (text.Contains("Target bitrate must not exceed", StringComparison.Ordinal)) return "目标码率不能高于最大码率。";
        if (text.Contains("profile is incompatible", StringComparison.Ordinal)) return "Mda.Text.ab16f43c2f65";
        if (text.Contains("profiles are verified", StringComparison.Ordinal)) return "Mda.Text.acc377910f55";
        if (text.Contains("does not support the requested lossless", StringComparison.Ordinal)) return "Mda.Text.26523b7bc38b";
        if (text.Contains("H.264 level 4.1 limits", StringComparison.Ordinal)) return "Mda.Text.fed09537e6d7";
        if (text.Contains("requires an explicit", StringComparison.Ordinal)) return "输出文件扩展名与编码格式不一致，请检查 .mp4 或 .avi。";
        if (text.Contains("Temporal reconstruction", StringComparison.Ordinal)) return "时域重建需要关闭 SMAA、SSAA 和空间超分。";
        if (text.Contains("bounded frame allocation", StringComparison.Ordinal)) return "尺寸或总像素超过输出范围，请降低分辨率。";
        if (text.Contains("budget exceeded", StringComparison.Ordinal)) return "输出帧数或物理模拟区间过长，请缩短帧区间。";
        if (text.Any(c => c is >= '\u4e00' and <= '\u9fff')) return text;
        return "配置未通过检查，请检查数值、路径及编码格式的组合。";
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (_refreshingLocalization || EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Changed(name);
        NotifyDerived();
        return true;
    }

    private bool SetExplicit<T>(ref T field, T value, ref bool explicitFlag, [CallerMemberName] string? name = null)
    {
        if (_refreshingLocalization || EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        explicitFlag = true;
        Changed(name);
        NotifyDerived();
        return true;
    }

    private void Changed(string? name) => PropertyChanged?.Invoke(this, new(name));

    private void NotifyDerived()
    {
        SyncSelectedCustomPresetAfterEdit();
        foreach (string derived in DerivedProperties) Changed(derived);
    }

    private void NotifyAllQualityChanged()
    {
        bool pulseTemporalQuality = _temporalQualitiesReplaced;
        _temporalQualitiesReplaced = false;
        bool prev = _refreshingLocalization;
        _refreshingLocalization = true;
        try
        {
            Changed(null);
            if (pulseTemporalQuality)
            {
                int targetTemporalQualityIndex = _temporalQualityIndex;
                _temporalQualityIndex = -1;
                Changed(nameof(TemporalQualityIndex));
                _temporalQualityIndex = targetTemporalQualityIndex;
            }
        }
        finally { _refreshingLocalization = prev; }
        foreach (string name in IndexProperties) Changed(name);
    }

    private static readonly string[] IndexProperties =
    [
        nameof(SelectedSinkIndex),
        nameof(MediaKindIndex),
        nameof(EncoderIndex),
        nameof(RateControlIndex),
        nameof(SpeedIndex),
        nameof(ProfileIndex),
        nameof(LevelIndex),
        nameof(ResolutionPresetIndex),
        nameof(FrameRatePresetIndex),
        nameof(SelectedQualityCategoryIndex),
        nameof(SelectedCustomPresetIndex),
        nameof(CaptureMemoryIndex),
        nameof(AntialiasingIndex),
        nameof(SmaaIndex),
        nameof(SurfaceOrderIndex),
        nameof(SpatialIndex),
        nameof(UpscalingIndex),
        nameof(Fsr1QualityIndex),
        nameof(TemporalIndex),
        nameof(TemporalQualityIndex),
        nameof(ShadowResolutionIndex),
        nameof(ShadowFilterIndex),
        nameof(AnisotropicFilteringIndex),
        nameof(SsaoSampleCountIndex),
        nameof(PipelineModeIndex),
        nameof(V2ToneMappingIndex),
        nameof(PtShadingModeIndex),
        nameof(PtDenoiserIndex),
        nameof(GiIndex),
        nameof(GiCompositionIndex),
        nameof(GiDenoiserIndex),
        nameof(GiToonResponseIndex)
    ];

    private static readonly string[] DerivedProperties =
    [
        nameof(IsVideo), nameof(IsImage), nameof(IsSequence), nameof(IsInterval),
        nameof(IsCompressed), nameof(IsConstantQuality), nameof(IsTargetBitrate), nameof(IsLimitedBitrate), nameof(IsCustomKeyframeInterval),
        nameof(IsAudioToggleEnabled), nameof(HasAudioTrackWarning), nameof(HasEffectiveVideoAudio), nameof(AudioTrackStatus),
        nameof(RequiredExtension), nameof(DestinationLabel), nameof(DestinationHint),
        nameof(QualityHint), nameof(MaximumBitrateHint), nameof(BufferSizeHint), nameof(CaptureMemoryHint), nameof(Summary), nameof(HasValidationMessage),
        nameof(IsModernV2), nameof(IsModernV2Editable), nameof(IsPathTracing), nameof(IsPathTracingEditable),
        nameof(IsV2HairOnFaceEditable), nameof(IsV2EyeOverHairEditable), nameof(IsV2ContactShadowEditable),
        nameof(IsGiSectionEnabled), nameof(IsGiModeEditable), nameof(IsGiEnabled), nameof(IsGiToonPaletteEnabled), nameof(IsGiDenoiserEnabled),
        nameof(IsGiOcclusionStrengthEditable), nameof(IsGiOcclusionRadiusEditable), nameof(IsRayGiOcclusionActive), nameof(ShowGiPaletteNotice),
        nameof(IsTemporal), nameof(IsTemporalModeEditable), nameof(IsTemporalQualityEditable),
        nameof(IsSpatialAaEnabled), nameof(IsSpatialSamplesEditable), nameof(IsSmaa), nameof(IsTaa), nameof(IsMsaa),
        nameof(IsFsr1ModeEditable), nameof(IsFsr1), nameof(IsFsr1RcasEditable),
        nameof(IsStandaloneRcasEditable), nameof(IsStandaloneRcasSharpnessEditable), nameof(HasDoubleSharpeningConflict),
        nameof(HasUpscalingOrSsaa), nameof(IsRenderScaleEditable),
        nameof(IsShadowResolutionEditable), nameof(IsShadowEnabled), nameof(IsShadowSoftnessEditable),
        nameof(IsSsaoToggleEnabled), nameof(IsSsaoEditable),
        nameof(IsOutlineWidthScaleEditable), nameof(ShowPtHardwareFallbackHint),
        nameof(IsDiffusionEditable), nameof(IsBloomEditable), nameof(IsAutoEmissiveEditable),
        nameof(NeedsCapabilitiesForApply), nameof(InheritedQualityStatus),
        nameof(HasTransparentTaaConflict), nameof(HasTransparentUpscalingConflict),
        nameof(HasAntialiasingConflictHint), nameof(AntialiasingConflictHint),
        nameof(HasUpscalingConflictHint), nameof(UpscalingConflictHint),
        nameof(HasRenderScaleConflictHint), nameof(RenderScaleConflictHint),
        nameof(HasSharpeningConflictHint), nameof(SharpeningConflictHint),
        nameof(HasShadowConflictHint), nameof(ShadowConflictHint),
        nameof(HasSsaoConflictHint), nameof(SsaoConflictHint),
        nameof(HasGiConflictHint), nameof(GiConflictHint),
        nameof(HasPhysicalStageConflict), nameof(PhysicalStageConflictMessage), nameof(CanResolvePhysicalStageConflict),
        nameof(ActivePresetLabel), nameof(IsPerformancePresetActive), nameof(IsBalancedPresetActive),
        nameof(IsHighPresetActive), nameof(IsUltraRayTracedPresetActive), nameof(QualityOverviewSummary),
        nameof(ResourceEstimate), nameof(EstimateAdapterText), nameof(EstimateExportResolutionText),
        nameof(EstimateInternalResolutionText), nameof(EstimateVramText), nameof(EstimateVramProgressPercent),
        nameof(EstimateIsOverBudget), nameof(EstimateHasBudget), nameof(EstimateLoadTier), nameof(EstimateLoadTierText),
        nameof(IsLoadLight), nameof(IsLoadModerate), nameof(IsLoadHigh), nameof(IsLoadHeavy)
    ];

    public event PropertyChangedEventHandler? PropertyChanged;

    private static string FormatBitrateHint(decimal? bitsPerSecond)
    {
        if (bitsPerSecond is not { } value || value <= 0) return string.Empty;
        var culture = CultureInfo.GetCultureInfo(CurrentLanguage);
        if (value >= 1_000_000m) return string.Concat("≈ ", (value / 1_000_000m).ToString("0.0#", culture), " Mbps");
        if (value >= 1_000m) return string.Concat("≈ ", (value / 1_000m).ToString("0.0#", culture), " kbps");
        return string.Concat("≈ ", value.ToString("0", culture), " bps");
    }

    private static string FormatBufferSizeHint(decimal? bits)
    {
        if (bits is not { } value || value <= 0) return string.Empty;
        var culture = CultureInfo.GetCultureInfo(CurrentLanguage);
        decimal bytes = value / 8m;
        if (bytes >= 1_000_000m) return string.Concat("≈ ", (bytes / 1_000_000m).ToString("0.0#", culture), " MB");
        if (bytes >= 1_000m) return string.Concat("≈ ", (bytes / 1_000m).ToString("0.0#", culture), " KB");
        return string.Concat("≈ ", bytes.ToString("0.#", culture), " B");
    }

    private void RefreshLocalization()
    {
        foreach (var choice in SurfaceOrders) choice.RefreshLocalization();
        foreach (var choice in CaptureMemoryChoices) choice.RefreshLocalization();
        foreach (var sink in ExportSinks) sink.RefreshLabel();
        foreach (var proc in FrameProcessors) proc.RefreshLabel();

        IReadOnlyList<OutputSettingsChoice>[] choiceLists =
        [
            MediaKinds, Encoders, RateControls, Speeds, Profiles, Levels,
            AntialiasingModes, SmaaQualities, SpatialSamples,
            UpscalingModes, Fsr1Qualities, TemporalModes, _temporalQualities,
            ShadowResolutions, ShadowFilters, AnisotropicFilterings, SsaoSampleCounts,
            PipelineModes, V2ToneMappingModes, PtShadingModes, PtDenoisers,
            GiModes, GiCompositions, GiDenoisers, GiToonResponses,
            ResolutionPresets, FrameRatePresets, QualityCategories
        ];
        foreach (var choices in choiceLists)
            foreach (var choice in choices)
                choice.RefreshLabel();

        bool prev = _refreshingLocalization;
        _refreshingLocalization = true;
        try { Changed(null); }
        finally { _refreshingLocalization = prev; }
        foreach (string name in IndexProperties) Changed(name);
    }
}
