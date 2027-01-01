// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Mda.App;
using Mda.App.Controls;
using Yukiori.Application;
using Yukiori.Core;
using Yukiori.Formats;
using Yukiori.Plugins.Contracts;
using Yukiori.ViewOutput;
using Xunit;

namespace Mda.Integration.Tests;

[Collection(QualityLoadingCollection.Name)]
public sealed class OutputSettingsParityUiTests : IAsyncDisposable
{
    private readonly HeadlessUnitTestSession session = HeadlessTestHost.Start(QualityLoadingAppBuilder.BuildAvaloniaApp);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync() => await Task.Run(session.Dispose).ConfigureAwait(false);

    private Task<bool> RunInSession(Func<bool> body, int timeoutSeconds = 20) => session.Dispatch(() =>
    {
        EditorLocalization.SetLanguage(EditorLocalization.CurrentLanguage);
        return body();
    }, Token).WaitAsync(TimeSpan.FromSeconds(timeoutSeconds), Token);

    private Task<bool> RunInSessionAsync(Func<Task<bool>> body, int timeoutSeconds = 30) => session.Dispatch(async () =>
    {
        EditorLocalization.SetLanguage(EditorLocalization.CurrentLanguage);
        return await body();
    }, Token).WaitAsync(TimeSpan.FromSeconds(timeoutSeconds), Token);

    private static EditorPreviewCapabilities FullCapabilities(
        bool hardwareRt = true,
        bool softwareRt = true,
        bool spatialUpscaling = true,
        bool fsr = true,
        bool xess = true,
        string? adapterName = "Mock Output GPU",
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

    private static void Pump(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static void SetNumeric(EditorNumericUpDown box, decimal value)
    {
        box.Text = value.ToString(box.NumberFormat ?? CultureInfo.CurrentCulture.NumberFormat);
        Dispatcher.UIThread.RunJobs();
        Assert.True(box.IsInputValid, $"Expected '{box.Name}' to accept numeric value {value}.");
    }

    private static void AssertLocalizedTextClean(string? text, string context)
    {
        Assert.False(string.IsNullOrWhiteSpace(text), $"Expected non-empty localized text for {context}.");
        Assert.DoesNotContain("Mda.Text.", text, StringComparison.Ordinal);
    }

    private static string? GetButtonText(Button button) => button.Content switch
    {
        TextBlock tb => tb.Text,
        string s => s,
        { } other => other.ToString(),
        null => null
    };

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (int i = 0; i < 60 && !condition(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition()) return;
            await Task.Delay(15, Token);
        }
        Dispatcher.UIThread.RunJobs();
        Assert.True(condition());
    }

    private static async Task<TWindow> WaitForOwnedDialogAsync<TWindow>(Window owner) where TWindow : Window
    {
        for (int i = 0; i < 100; i++)
        {
            Dispatcher.UIThread.RunJobs();
            if (owner.OwnedWindows.OfType<TWindow>().FirstOrDefault(window => window.IsVisible) is { } dialog)
                return dialog;
            await Task.Delay(15, Token);
        }
        Dispatcher.UIThread.RunJobs();
        return Assert.Single(owner.OwnedWindows.OfType<TWindow>());
    }

    private static void AssertSkiaRenderSucceeds(Window window)
    {
        Pump(window);
        int width = Math.Max(1, (int)Math.Ceiling(window.Bounds.Width > 0 ? window.Bounds.Width : window.Width));
        int height = Math.Max(1, (int)Math.Ceiling(window.Bounds.Height > 0 ? window.Bounds.Height : window.Height));
        using var bitmap = new RenderTargetBitmap(new Avalonia.PixelSize(width, height), new Avalonia.Vector(96, 96));
        bitmap.Render(window);
        Assert.True(bitmap.PixelSize.Width > 0 && bitmap.PixelSize.Height > 0);
    }

    private static byte[] MinimalPcmWav(int sampleRate = 48000, int durationSeconds = 1)
    {
        int dataBytes = sampleRate * 2 * durationSeconds;
        byte[] bytes = new byte[44 + dataBytes];
        "RIFF"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length - 8);
        "WAVEfmt "u8.CopyTo(bytes.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(20), 1); // PCM
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(22), 1); // Mono
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(24), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(28), sampleRate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(32), 2);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(34), 16);
        "data"u8.CopyTo(bytes.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(40), dataBytes);
        return bytes;
    }

    private static void SafeDeleteTempDirectory(string directory, string expectedPrefix)
    {
        if (!Directory.Exists(directory))
            return;
        string cleanup = Path.GetFullPath(directory);
        string temporaryRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!cleanup.StartsWith(temporaryRoot, StringComparison.OrdinalIgnoreCase)
            || !Path.GetFileName(cleanup).StartsWith(expectedPrefix, StringComparison.Ordinal)
            || (File.GetAttributes(cleanup) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException($"Unexpected temp directory cleanup path: {cleanup}");
        Directory.Delete(cleanup, recursive: true);
    }

    // =========================================================================
    // 1. Tab 0 Output Enhancements (Resolution/FPS Presets, Quick Range, Audio)
    // =========================================================================

    [Fact]
    public async Task Tab0OutputPresetsQuickRangeAndAudioToggleBindBidirectionallyAndApply() => await RunInSession(() =>
    {
        var owner = new Window();
        owner.Show();
        try
        {
            var singleTrackVm = new OutputSettingsViewModel(
                current: null,
                currentFrame: 42,
                lastKeyframe: 240,
                hasPaletteReceiver: false,
                defaultQuality: EditorRenderEngineOptions.DefaultExportQuality(EditorModernRenderEngine.Instance),
                supportsCaptureMemory: true,
                pluginService: null,
                audioSummary: new EditorSceneAudioSummary(1, "bgm.wav"));
            var dialog = new OutputSettingsWindow(singleTrackVm, canExport: true,
                queryCapabilities: (_, _) => Task.FromResult(FullCapabilities()));
            var dialogResult = dialog.ShowDialog<OutputSettingsDraft?>(owner);
            Pump(dialog);

            var mediaKindBox = dialog.FindControl<ComboBox>("MediaKindBox")!;
            var resPresetBox = dialog.FindControl<ComboBox>("ResolutionPresetBox")!;
            var widthBox = dialog.FindControl<EditorNumericUpDown>("OutputWidthBox")!;
            var heightBox = dialog.FindControl<EditorNumericUpDown>("OutputHeightBox")!;
            var fpsPresetBox = dialog.FindControl<ComboBox>("FrameRatePresetBox")!;
            var fpsBox = dialog.FindControl<EditorNumericUpDown>("FrameRateBox")!;
            var startFrameBox = dialog.FindControl<EditorNumericUpDown>("StartFrameBox")!;
            var endFrameBox = dialog.FindControl<EditorNumericUpDown>("EndFrameBox")!;
            var fullRangeButton = dialog.FindControl<Button>("FrameRangeFullButton")!;
            var currentRangeButton = dialog.FindControl<Button>("FrameRangeCurrentButton")!;
            var includeAudioBox = dialog.FindControl<CheckBox>("IncludeAudioBox")!;
            var audioStatusText = dialog.FindControl<TextBlock>("AudioTrackStatusText")!;

            // 1. ResolutionPresetBox <-> OutputWidthBox / OutputHeightBox bidirectional sync.
            Assert.Equal(1, resPresetBox.SelectedIndex); // 1080p default
            Assert.Equal(1920m, widthBox.Value);
            Assert.Equal(1080m, heightBox.Value);

            resPresetBox.SelectedIndex = 3; // 4K
            Pump(dialog);
            Assert.Equal(3840m, widthBox.Value);
            Assert.Equal(2160m, heightBox.Value);
            Assert.Equal(3840m, singleTrackVm.Width);
            Assert.Equal(2160m, singleTrackVm.Height);

            SetNumeric(widthBox, 1600m);
            SetNumeric(heightBox, 900m);
            Pump(dialog);
            Assert.Equal(5, resPresetBox.SelectedIndex); // Custom
            Assert.Equal(5, singleTrackVm.ResolutionPresetIndex);

            SetNumeric(widthBox, 1280m);
            SetNumeric(heightBox, 720m);
            Pump(dialog);
            Assert.Equal(0, resPresetBox.SelectedIndex); // 720p

            // 2. FrameRatePresetBox <-> FrameRateBox bidirectional sync.
            Assert.Equal(1, fpsPresetBox.SelectedIndex); // 30 fps default
            fpsPresetBox.SelectedIndex = 2; // 60 fps
            Pump(dialog);
            Assert.Equal(60m, fpsBox.Value);
            Assert.Equal(60m, singleTrackVm.FramesPerSecond);

            SetNumeric(fpsBox, 48m);
            Pump(dialog);
            Assert.Equal(4, fpsPresetBox.SelectedIndex); // Custom
            Assert.Equal(4, singleTrackVm.FrameRatePresetIndex);

            SetNumeric(fpsBox, 24m);
            Pump(dialog);
            Assert.Equal(0, fpsPresetBox.SelectedIndex); // 24 fps

            // 3. Quick Frame Range buttons.
            Click(currentRangeButton);
            Pump(dialog);
            Assert.Equal(42m, startFrameBox.Value);
            Assert.Equal(42m, endFrameBox.Value);
            Assert.Equal(42m, singleTrackVm.StartFrame);
            Assert.Equal(42m, singleTrackVm.EndFrame);

            Click(fullRangeButton);
            Pump(dialog);
            Assert.Equal(0m, startFrameBox.Value);
            Assert.Equal(240m, endFrameBox.Value);
            Assert.Equal(0m, singleTrackVm.StartFrame);
            Assert.Equal(240m, singleTrackVm.EndFrame);

            // 4. IncludeAudioBox enabled in Video, disabled in PNG Image/Sequence; AudioTrackStatusText updates.
            Assert.Equal(2, mediaKindBox.SelectedIndex);
            Assert.True(includeAudioBox.IsEnabled);
            Assert.Equal(true, includeAudioBox.IsChecked);
            Assert.Equal(EditorLocalization.Format("Mda.Text.Output.AudioTrackActive", "bgm.wav"), audioStatusText.Text);
            Assert.DoesNotContain("hintWarn", audioStatusText.Classes);

            mediaKindBox.SelectedIndex = (int)OutputMediaKind.PngImage;
            Pump(dialog);
            Assert.False(includeAudioBox.IsEnabled);

            mediaKindBox.SelectedIndex = (int)OutputMediaKind.PngSequence;
            Pump(dialog);
            Assert.False(includeAudioBox.IsEnabled);

            mediaKindBox.SelectedIndex = (int)OutputMediaKind.Video;
            Pump(dialog);
            Assert.True(includeAudioBox.IsEnabled);

            includeAudioBox.IsChecked = false;
            Pump(dialog);
            Assert.False(singleTrackVm.IncludeAudio);
            Assert.Equal(EditorLocalization.Format("Mda.Text.Output.AudioTrackDisabledByOption", "bgm.wav"), audioStatusText.Text);

            Click(dialog.FindControl<Button>("ApplyOutputSettingsButton")!);
            Pump(dialog);
            Assert.True(dialogResult.IsCompletedSuccessfully);
            Assert.NotNull(dialogResult.Result);
            Assert.False(dialogResult.Result!.IncludeAudio);
            Assert.Equal(1280, dialogResult.Result.Request.Plan.Width);
            Assert.Equal(720, dialogResult.Result.Request.Plan.Height);
            Assert.Equal(0u, dialogResult.Result.Request.Plan.StartFrame);
            Assert.Equal(240u, dialogResult.Result.Request.Plan.EndFrame);

            // 5. Multiple enabled tracks show warning + .hintWarn class; unchecking removes .hintWarn.
            var multiTrackVm = new OutputSettingsViewModel(
                current: null, currentFrame: 0, lastKeyframe: 60, hasPaletteReceiver: false,
                defaultQuality: null, supportsCaptureMemory: true, pluginService: null,
                audioSummary: new EditorSceneAudioSummary(2, "track1.wav"));
            var multiDialog = new OutputSettingsWindow(multiTrackVm);
            multiDialog.Show();
            try
            {
                Pump(multiDialog);
                var multiStatus = multiDialog.FindControl<TextBlock>("AudioTrackStatusText")!;
                var multiAudioBox = multiDialog.FindControl<CheckBox>("IncludeAudioBox")!;
                Assert.Equal(EditorLocalization.Format("Mda.Text.Output.AudioTrackMultipleWarning", 2), multiStatus.Text);
                Assert.Contains("hintWarn", multiStatus.Classes);

                multiAudioBox.IsChecked = false;
                Pump(multiDialog);
                Assert.DoesNotContain("hintWarn", multiStatus.Classes);
            }
            finally
            {
                multiDialog.Close();
                Dispatcher.UIThread.RunJobs();
            }

            // 6. No audio track displays AudioTrackNone without warning class.
            var noTrackVm = new OutputSettingsViewModel(
                current: null, currentFrame: 0, lastKeyframe: 60, hasPaletteReceiver: false,
                defaultQuality: null, supportsCaptureMemory: true, pluginService: null,
                audioSummary: EditorSceneAudioSummary.None);
            var noTrackDialog = new OutputSettingsWindow(noTrackVm);
            noTrackDialog.Show();
            try
            {
                Pump(noTrackDialog);
                var noTrackStatus = noTrackDialog.FindControl<TextBlock>("AudioTrackStatusText")!;
                Assert.Equal(EditorLocalization.Text("Mda.Text.Output.AudioTrackNone"), noTrackStatus.Text);
                Assert.DoesNotContain("hintWarn", noTrackStatus.Classes);
            }
            finally
            {
                noTrackDialog.Close();
                Dispatcher.UIThread.RunJobs();
            }

            return true;
        }
        finally
        {
            foreach (var child in owner.OwnedWindows.ToArray()) child.Close(null);
            owner.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });

    // =========================================================================
    // 2. End-to-End Export Service Audio Toggle Verification (No D3D12 Needed)
    // =========================================================================

    [Fact]
    public async Task ExportServiceIncludeAudioToggleSkipsOrInvokesSceneAudioCaptureEndToEnd() => await RunInSessionAsync(async () =>
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mda-export-audio-toggle-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            // Existing placeholder paths satisfy FfmpegToolchain path checks while DirectSinkProvider handles frame output cleanly.
            string dummyFfmpeg = Path.Combine(tempDir, "ffmpeg.exe");
            string dummyFfprobe = Path.Combine(tempDir, "ffprobe.exe");
            File.WriteAllBytes(dummyFfmpeg, [0]);
            File.WriteAllBytes(dummyFfprobe, [0]);

            var engine = new AudioTestRecordingEngine();
            using var workspace = new EditorProjectWorkspace(engine);
            string modelPath = Path.Combine(tempDir, "fixture.pmx");
            var model = MorphApplicationTests.Model([]);
            Guid modelId = workspace.AddModel(modelPath, EditorProjectWorkspace.CreateModelAsset(model, modelPath, Token), ModelRole.Character);
            workspace.CommitMotion(modelId, new VmdMotion
            {
                ModelName = model.Name,
                BoneKeyframes = [new() { BoneName = "root" }, new() { BoneName = "root", Frame = 6 }]
            });
            Assert.NotNull(workspace.Session);

            OutputSettingsDraft BuildVideoDraft(bool includeAudio, InMemoryVideoSinkProvider sinkProvider, string fileName)
            {
                var vm = new OutputSettingsViewModel
                {
                    MediaKindIndex = (int)OutputMediaKind.Video,
                    Width = 64,
                    Height = 64,
                    FramesPerSecond = 30,
                    StartFrame = 0,
                    EndFrame = 0,
                    Destination = Path.Combine(tempDir, fileName),
                    IncludeAudio = includeAudio
                };
                Assert.True(vm.TryCreate(out var draft), vm.ValidationMessage);
                return draft! with
                {
                    PluginOptions = new EditorExportPluginOptions(DirectSinkProvider: sinkProvider)
                };
            }

            // Case A: Single enabled audio track with corrupt/non-WAV bytes.
            // IncludeAudio == true invokes CaptureEnabled + SceneAudioExportInput and throws InvalidDataException;
            // IncludeAudio == false skips audio capture entirely and completes cleanly.
            var corruptTrack = new SceneMediaTrack(
                Guid.NewGuid(),
                SceneMediaKind.Audio,
                SceneMediaAsset.FromBytes([1, 2, 3, 4], "broken.wav"),
                OffsetTicks: 0,
                Enabled: true);
            workspace.Session!.Edit(edit =>
            {
                edit.Media.Clear();
                edit.Media.Add(corruptTrack);
            }, Token);

            var sinkCorruptOn = new InMemoryVideoSinkProvider();
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                EditorExportService.ExportAsync(
                    workspace,
                    BuildVideoDraft(includeAudio: true, sinkCorruptOn, "corrupt-on.mp4"),
                    dummyFfmpeg,
                    dummyFfprobe,
                    token: Token));
            Assert.Equal(0, sinkCorruptOn.FramesWritten);

            var sinkCorruptOff = new InMemoryVideoSinkProvider();
            var resultCorruptOff = await EditorExportService.ExportAsync(
                workspace,
                BuildVideoDraft(includeAudio: false, sinkCorruptOff, "corrupt-off.mp4"),
                dummyFfmpeg,
                dummyFfprobe,
                token: Token);
            Assert.Equal(1, resultCorruptOff.CompletedFrames);
            Assert.Equal(1, sinkCorruptOff.FramesWritten);
            Assert.Equal(1, sinkCorruptOff.CompleteCalls);

            // Case B: Two enabled valid PCM WAV tracks.
            // IncludeAudio == true invokes CaptureEnabled and throws NotSupportedException (multi-track conflict);
            // IncludeAudio == false skips CaptureEnabled and completes cleanly.
            byte[] validWav = MinimalPcmWav();
            var validTrack1 = new SceneMediaTrack(Guid.NewGuid(), SceneMediaKind.Audio, SceneMediaAsset.FromBytes(validWav, "bgm1.wav"), 0, Enabled: true);
            var validTrack2 = new SceneMediaTrack(Guid.NewGuid(), SceneMediaKind.Audio, SceneMediaAsset.FromBytes(validWav, "bgm2.wav"), 0, Enabled: true);
            workspace.Session.Edit(edit =>
            {
                edit.Media.Clear();
                edit.Media.Add(validTrack1);
                edit.Media.Add(validTrack2);
            }, Token);

            var sinkMultiOn = new InMemoryVideoSinkProvider();
            await Assert.ThrowsAsync<NotSupportedException>(() =>
                EditorExportService.ExportAsync(
                    workspace,
                    BuildVideoDraft(includeAudio: true, sinkMultiOn, "multi-on.mp4"),
                    dummyFfmpeg,
                    dummyFfprobe,
                    token: Token));
            Assert.Equal(0, sinkMultiOn.FramesWritten);

            var sinkMultiOff = new InMemoryVideoSinkProvider();
            var resultMultiOff = await EditorExportService.ExportAsync(
                workspace,
                BuildVideoDraft(includeAudio: false, sinkMultiOff, "multi-off.mp4"),
                dummyFfmpeg,
                dummyFfprobe,
                token: Token);
            Assert.Equal(1, resultMultiOff.CompletedFrames);
            Assert.Equal(1, sinkMultiOff.FramesWritten);

            // Case C: PNG Image with IncludeAudio == true STILL skips audio capture even with 2 enabled tracks.
            string pngPath = Path.Combine(tempDir, "frame.png");
            var pngVm = new OutputSettingsViewModel
            {
                MediaKindIndex = (int)OutputMediaKind.PngImage,
                Width = 64,
                Height = 64,
                StartFrame = 0,
                EndFrame = 0,
                Destination = pngPath,
                IncludeAudio = true
            };
            Assert.True(pngVm.TryCreate(out var pngDraft), pngVm.ValidationMessage);
            var pngResult = await EditorExportService.ExportAsync(workspace, pngDraft!, null, null, token: Token);
            Assert.Equal(1, pngResult.CompletedFrames);
            Assert.True(File.Exists(pngPath));

            // Case D: Single enabled valid PCM WAV track with IncludeAudio == true captures & parses PCM WAV cleanly.
            workspace.Session.Edit(edit =>
            {
                edit.Media.Clear();
                edit.Media.Add(validTrack1);
            }, Token);
            var sinkValidOn = new InMemoryVideoSinkProvider();
            var resultValidOn = await EditorExportService.ExportAsync(
                workspace,
                BuildVideoDraft(includeAudio: true, sinkValidOn, "valid-on.mp4"),
                dummyFfmpeg,
                dummyFfprobe,
                token: Token);
            Assert.Equal(1, resultValidOn.CompletedFrames);
            Assert.Equal(1, sinkValidOn.FramesWritten);
            Assert.Equal(1, sinkValidOn.CompleteCalls);

            return true;
        }
        finally
        {
            SafeDeleteTempDirectory(tempDir, "mda-export-audio-toggle-");
        }
    }, timeoutSeconds: 30);

    // =========================================================================
    // 3. Tab 1 Quality 5-Category Navigation & Full Modern Parity Round-Trip
    // =========================================================================

    [Fact]
    public async Task QualityFiveCategoryNavigationAndFullModernParityRoundTripThroughApply() => await RunInSession(() =>
    {
        var owner = new Window();
        owner.Show();
        try
        {
            // Round-Trip A: 5-category navigation + Modern V2 + MSAA 4x + RenderScale + Standalone RCAS
            // + Shadows + All 11 V2 Anime Shadows + SSAO + Aniso + EnvMipmaps + Outline + All 12 V2 Color/Feedback + Post.
            var vmA = new OutputSettingsViewModel(
                defaultQuality: EditorRenderEngineOptions.DefaultExportQuality(EditorModernRenderEngine.Instance));
            var dialogA = new OutputSettingsWindow(vmA, canExport: true,
                queryCapabilities: (_, _) => Task.FromResult(FullCapabilities()));
            var resultA = dialogA.ShowDialog<OutputSettingsDraft?>(owner);
            Pump(dialogA);

            var tabsA = dialogA.FindControl<TabControl>("OutputTabs")!;
            tabsA.SelectedIndex = 1;
            Pump(dialogA);

            var catListA = dialogA.FindControl<ListBox>("OutputQualityCategoryList")!;
            var sidebarA = dialogA.FindControl<Control>("OutputResourceEstimateSidebar")!;
            Control[] catPanelsA =
            [
                dialogA.FindControl<Control>("OutputCategoryOverviewPanel")!,
                dialogA.FindControl<Control>("OutputCategoryAntialiasingPanel")!,
                dialogA.FindControl<Control>("OutputCategoryShadowsPanel")!,
                dialogA.FindControl<Control>("OutputCategoryPipelinePanel")!,
                dialogA.FindControl<Control>("OutputCategoryPostPanel")!
            ];

            for (int cat = 0; cat < catPanelsA.Length; cat++)
            {
                catListA.SelectedIndex = cat;
                Pump(dialogA);
                for (int i = 0; i < catPanelsA.Length; i++)
                    Assert.Equal(i == cat, catPanelsA[i].IsVisible);
                Assert.True(sidebarA.IsVisible);
                Assert.True(sidebarA.IsEffectivelyVisible);
            }

            // Critic P1 #1 regression: Category 0 must not render the obsolete InheritedQualityStatus string.
            catListA.SelectedIndex = 0;
            Pump(dialogA);
            string obsoleteStatus = vmA.InheritedQualityStatus;
            Assert.False(string.IsNullOrWhiteSpace(obsoleteStatus));
            foreach (var textBlock in catPanelsA[0].GetLogicalDescendants().OfType<TextBlock>()
                .Concat(catPanelsA[0].GetVisualDescendants().OfType<TextBlock>()))
            {
                if (!textBlock.IsEffectivelyVisible || string.IsNullOrEmpty(textBlock.Text))
                    continue;
                Assert.DoesNotContain(obsoleteStatus, textBlock.Text, StringComparison.Ordinal);
            }

            // Category 1: MSAA 4x, RenderScale, Standalone RCAS, SurfaceOrder inside OutputAdvancedSamplingExpander.
            catListA.SelectedIndex = 1;
            Pump(dialogA);
            dialogA.FindControl<ComboBox>("AntialiasingBox")!.SelectedIndex = 6; // MSAA 4x
            SetNumeric(dialogA.FindControl<EditorNumericUpDown>("OutputRenderScaleBox")!, 0.85m);
            dialogA.FindControl<CheckBox>("OutputStandaloneRcasBox")!.IsChecked = true;
            Pump(dialogA);
            SetNumeric(dialogA.FindControl<EditorNumericUpDown>("OutputStandaloneRcasSharpnessBox")!, 0.40m);
            var advSamplingA = dialogA.FindControl<Expander>("OutputAdvancedSamplingExpander")!;
            advSamplingA.IsExpanded = true;
            Pump(dialogA);
            dialogA.FindControl<ComboBox>("OutputSurfaceOrderBox")!.SelectedIndex = 0; // OpaqueFirst

            // Category 2: Shadows, V2 Anime Shadows, SSAO + SampleCount, Aniso, EnvMipmaps, Outline, 5 V2 advanced toggles.
            catListA.SelectedIndex = 2;
            Pump(dialogA);
            dialogA.FindControl<ComboBox>("OutputShadowResolutionBox")!.SelectedIndex = 4; // 4096
            dialogA.FindControl<ComboBox>("OutputShadowFilterBox")!.SelectedIndex = 2; // PcfSoft
            Pump(dialogA);
            SetNumeric(dialogA.FindControl<EditorNumericUpDown>("OutputShadowSoftnessBox")!, 2.25m);

            dialogA.FindControl<CheckBox>("OutputV2HairOnFaceBox")!.IsChecked = true;
            SetNumeric(dialogA.FindControl<EditorNumericUpDown>("OutputV2HairOnFaceStrengthBox")!, 0.64m);
            dialogA.FindControl<CheckBox>("OutputV2EyeOverHairBox")!.IsChecked = true;
            SetNumeric(dialogA.FindControl<EditorNumericUpDown>("OutputV2EyeOverHairOpacityBox")!, 0.37m);
            dialogA.FindControl<CheckBox>("OutputV2ContactShadowBox")!.IsChecked = true;
            SetNumeric(dialogA.FindControl<EditorNumericUpDown>("OutputV2ContactShadowStrengthBox")!, 0.59m);

            dialogA.FindControl<CheckBox>("OutputSsaoEnabledBox")!.IsChecked = true;
            Pump(dialogA);
            SetNumeric(dialogA.FindControl<EditorNumericUpDown>("OutputSsaoStrengthBox")!, 0.55m);
            SetNumeric(dialogA.FindControl<EditorNumericUpDown>("OutputSsaoRadiusBox")!, 2.4m);

            dialogA.FindControl<ComboBox>("OutputAnisotropicFilteringBox")!.SelectedIndex = 4; // 16x
            dialogA.FindControl<CheckBox>("OutputEnvironmentMipmapsBox")!.IsChecked = true;
            dialogA.FindControl<CheckBox>("OutputOutlineEnabledBox")!.IsChecked = true;
            SetNumeric(dialogA.FindControl<EditorNumericUpDown>("OutputOutlineWidthScaleBox")!, 1.75m);

            var advShadowsA = dialogA.FindControl<Expander>("OutputAdvancedShadowsExpander")!;
            advShadowsA.IsExpanded = true;
            Pump(dialogA);
            dialogA.FindControl<ComboBox>("OutputSsaoSampleCountBox")!.SelectedIndex = 2; // 16
            dialogA.FindControl<CheckBox>("OutputV2PerCharacterShadowBox")!.IsChecked = false;
            dialogA.FindControl<CheckBox>("OutputV2SceneCsmBox")!.IsChecked = false;
            dialogA.FindControl<CheckBox>("OutputV2SphereNormalFaceBox")!.IsChecked = false;
            dialogA.FindControl<CheckBox>("OutputV2SmoothNormalOutlineBox")!.IsChecked = false;
            dialogA.FindControl<CheckBox>("OutputV2CharacterMipmapsBox")!.IsChecked = false;

            // Category 3: Modern V2 ToneMapping, ExposureEv, LightingFeedback + all 9 controls inside OutputV2LightingFeedbackExpander.
            catListA.SelectedIndex = 3;
            Pump(dialogA);
            dialogA.FindControl<ComboBox>("OutputPipelineModeBox")!.SelectedIndex = 0; // ModernV2
            dialogA.FindControl<ComboBox>("OutputV2ToneMappingBox")!.SelectedIndex = 2; // AgX
            SetNumeric(dialogA.FindControl<EditorNumericUpDown>("OutputV2ExposureEvBox")!, 0.75m);
            SetNumeric(dialogA.FindControl<EditorNumericUpDown>("OutputV2LightingFeedbackStrengthBox")!, 1.35m);

            var v2FeedbackExpanderA = dialogA.FindControl<Expander>("OutputV2LightingFeedbackExpander")!;
            v2FeedbackExpanderA.IsExpanded = true;
            Pump(dialogA);
            SetNumeric(dialogA.FindControl<EditorNumericUpDown>("OutputV2ChromaticAmbientTintBox")!, 0.62m);
            SetNumeric(dialogA.FindControl<EditorNumericUpDown>("OutputV2AmbientFloorConvergenceBox")!, 0.71m);
            SetNumeric(dialogA.FindControl<EditorNumericUpDown>("OutputV2DarkSceneAmbientFloorBox")!, 0.14m);
            SetNumeric(dialogA.FindControl<EditorNumericUpDown>("OutputV2RimStrengthBox")!, 0.88m);
            SetNumeric(dialogA.FindControl<EditorNumericUpDown>("OutputV2TerminatorWarmBandBox")!, 0.42m);
            SetNumeric(dialogA.FindControl<EditorNumericUpDown>("OutputV2ShadowHueShiftBox")!, -0.15m);
            SetNumeric(dialogA.FindControl<EditorNumericUpDown>("OutputV2HairAnisotropicSpecularBox")!, 0.91m);
            dialogA.FindControl<CheckBox>("OutputV2EnableToonMultiLightBandingBox")!.IsChecked = false;
            SetNumeric(dialogA.FindControl<EditorNumericUpDown>("OutputV2MultiLightMaxContributionBox")!, 1.75m);

            // Category 4: Diffusion, Bloom, AutoEmissive.
            catListA.SelectedIndex = 4;
            Pump(dialogA);
            dialogA.FindControl<CheckBox>("DiffusionBox")!.IsChecked = true;
            vmA.DiffusionStrength = 0.45m;
            vmA.DiffusionExtent = 0.003m;
            dialogA.FindControl<CheckBox>("OutputBloomBox")!.IsChecked = true;
            Pump(dialogA);
            SetNumeric(dialogA.FindControl<EditorNumericUpDown>("OutputBloomThresholdBox")!, 1.4m);
            SetNumeric(dialogA.FindControl<EditorNumericUpDown>("OutputBloomIntensityBox")!, 0.85m);
            SetNumeric(dialogA.FindControl<EditorNumericUpDown>("OutputBloomScatterBox")!, 0.72m);
            dialogA.FindControl<CheckBox>("OutputAutoEmissiveBox")!.IsChecked = true;
            Pump(dialogA);
            SetNumeric(dialogA.FindControl<EditorNumericUpDown>("OutputAutoEmissiveIntensityBox")!, 3.25m);
            SetNumeric(dialogA.FindControl<EditorNumericUpDown>("OutputAutoEmissiveThresholdBox")!, 0.45m);

            Click(dialogA.FindControl<Button>("ApplyOutputSettingsButton")!);
            Pump(dialogA);
            Assert.True(resultA.IsCompletedSuccessfully, vmA.ValidationMessage);
            var qA = resultA.Result!.Request.Quality!;
            Assert.Equal(RenderPipelineMode.ModernV2, qA.PipelineMode);
            Assert.Equal(FrameAntialiasing.Msaa4X, qA.Antialiasing);
            Assert.Equal(0.85f, qA.RenderScale);
            Assert.Equal(new ViewSharpeningOptions(true, 0.40f), qA.EffectiveSharpening);
            Assert.Equal(SurfaceDrawOrder.OpaqueFirst, qA.SurfaceOrder);
            Assert.Equal(new ViewShadowOptions(4096, OriginalTextureSampling.LinearClamp), qA.EffectiveShadow);
            Assert.Equal(ShadowFilterMode.PcfSoft, qA.ShadowFilter);
            Assert.Equal(2.25f, qA.ShadowSoftness);
            Assert.Equal(new ScreenSpaceAoOptions(true, 0.55f, 2.4f, 16), qA.EffectiveScreenSpaceAo);
            Assert.Equal(16, qA.AnisotropicFiltering);
            Assert.True(qA.UseEnvironmentMipmaps);
            Assert.True(qA.PreviewOutlineEnabled);
            Assert.Equal(1.75f, qA.PreviewOutlineWidthScale);
            Assert.Equal(new ViewModernV2Options(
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
                MultiLightMaxContribution: 1.75f), qA.EffectiveModernV2);
            Assert.Equal(new ViewDiffusionOptions(true, 0.45f, 0.003f), qA.EffectiveDiffusion);
            Assert.Equal(new BloomOptions(true, 1.4f, 0.85f, 0.72f), qA.EffectiveBloom);
            Assert.Equal(new AutoEmissiveOptions(true, 3.25f, 0.45f), qA.EffectiveAutoEmissive);

            // Round-Trip B: FXAA + FSR 1 (inside OutputAdvancedSamplingExpander) + Full Ray GI (with ToonResponse, Occlusion & 4 expert fields inside QualityAdvancedExpander).
            var vmB = new OutputSettingsViewModel(
                defaultQuality: EditorRenderEngineOptions.DefaultExportQuality(EditorModernRenderEngine.Instance));
            var dialogB = new OutputSettingsWindow(vmB, canExport: true,
                queryCapabilities: (_, _) => Task.FromResult(FullCapabilities()));
            var resultB = dialogB.ShowDialog<OutputSettingsDraft?>(owner);
            Pump(dialogB);

            dialogB.FindControl<TabControl>("OutputTabs")!.SelectedIndex = 1;
            Pump(dialogB);
            var catListB = dialogB.FindControl<ListBox>("OutputQualityCategoryList")!;

            catListB.SelectedIndex = 1;
            Pump(dialogB);
            dialogB.FindControl<ComboBox>("AntialiasingBox")!.SelectedIndex = 4; // FXAA
            var advSamplingB = dialogB.FindControl<Expander>("OutputAdvancedSamplingExpander")!;
            advSamplingB.IsExpanded = true;
            Pump(dialogB);
            dialogB.FindControl<ComboBox>("OutputUpscalingModeBox")!.SelectedIndex = 1; // FSR 1
            Pump(dialogB);
            dialogB.FindControl<ComboBox>("OutputFsr1QualityBox")!.SelectedIndex = (int)ViewFsr1QualityPreset.Balanced;
            dialogB.FindControl<CheckBox>("OutputFsr1RcasBox")!.IsChecked = true;
            Pump(dialogB);
            SetNumeric(dialogB.FindControl<EditorNumericUpDown>("OutputFsr1RcasSharpnessBox")!, 0.35m);

            catListB.SelectedIndex = 3;
            Pump(dialogB);
            dialogB.FindControl<ComboBox>("OutputGiModeBox")!.SelectedIndex = 2; // HardwareRayTracing
            Pump(dialogB);
            SetNumeric(dialogB.FindControl<EditorNumericUpDown>("OutputGiStrengthBox")!, 3.5m);
            SetNumeric(dialogB.FindControl<EditorNumericUpDown>("OutputGiSamplesBox")!, 48m);
            dialogB.FindControl<ComboBox>("OutputGiCompositionBox")!.SelectedIndex = (int)RayGiComposition.ToonPalette;
            Pump(dialogB);
            dialogB.FindControl<ComboBox>("OutputGiToonResponseBox")!.SelectedIndex = (int)RayGiToonResponse.PreservePaletteBands;
            dialogB.FindControl<ComboBox>("OutputGiDenoiserBox")!.SelectedIndex = (int)RayGiDenoiser.TemporalSpatial;
            SetNumeric(dialogB.FindControl<EditorNumericUpDown>("OutputGiOcclusionStrengthBox")!, 0.45m);
            Pump(dialogB);
            SetNumeric(dialogB.FindControl<EditorNumericUpDown>("OutputGiOcclusionRadiusBox")!, 1.75m);

            var giAdvancedB = dialogB.FindControl<Expander>("QualityAdvancedExpander")!;
            giAdvancedB.IsExpanded = true;
            Pump(dialogB);
            SetNumeric(dialogB.FindControl<EditorNumericUpDown>("OutputGiMaxRayDistanceBox")!, 420m);
            SetNumeric(dialogB.FindControl<EditorNumericUpDown>("OutputGiDirectScaleBox")!, 1.35m);
            SetNumeric(dialogB.FindControl<EditorNumericUpDown>("OutputGiRayEpsilonBox")!, 0.005m);
            SetNumeric(dialogB.FindControl<EditorNumericUpDown>("OutputGiSeedBox")!, 1337m);

            Click(dialogB.FindControl<Button>("ApplyOutputSettingsButton")!);
            Pump(dialogB);
            Assert.True(resultB.IsCompletedSuccessfully, vmB.ValidationMessage);
            var qB = resultB.Result!.Request.Quality!;
            Assert.Equal(FrameAntialiasing.Fxaa, qB.Antialiasing);
            Assert.Equal(new ViewUpscalingOptions
            {
                Mode = ViewUpscalingMode.Fsr1,
                QualityPreset = ViewFsr1QualityPreset.Balanced,
                EnableRcas = true,
                RcasSharpness = 0.35f
            }, qB.EffectiveUpscaling);
            var giB = qB.EffectiveGi;
            Assert.Equal(LightingMode.HardwareRayTracing, giB.Mode);
            Assert.Equal(3.5f, giB.Strength);
            Assert.Equal(48, giB.SamplesPerPixel);
            Assert.Equal(RayGiComposition.ToonPalette, giB.Composition);
            Assert.Equal(RayGiToonResponse.PreservePaletteBands, giB.ToonResponse);
            Assert.Equal(RayGiDenoiser.TemporalSpatial, giB.Denoiser);
            Assert.Equal(0.45f, giB.OcclusionStrength);
            Assert.Equal(1.75f, giB.OcclusionRadius);
            Assert.Equal(420f, giB.MaxRayDistance);
            Assert.Equal(1.35f, giB.DirectScale);
            Assert.Equal(0.005f, giB.RayEpsilon);
            Assert.Equal(1337u, giB.Seed);
            Assert.False(giB.PreviewAcceleration);

            // Round-Trip C: Temporal FSR & Temporal XeSS with injected capabilities + Physical stage conflict banner resolution.
            var vmC = new OutputSettingsViewModel(
                current: null, currentFrame: 0, lastKeyframe: 0, hasPaletteReceiver: false,
                defaultQuality: EditorRenderEngineOptions.DefaultExportQuality(EditorModernRenderEngine.Instance),
                supportsCaptureMemory: true, pluginService: null, hasPhysicalStageMaterial: true);
            var dialogC = new OutputSettingsWindow(vmC, canExport: true,
                queryCapabilities: (_, _) => Task.FromResult(FullCapabilities()));
            var resultC = dialogC.ShowDialog<OutputSettingsDraft?>(owner);
            Pump(dialogC);

            dialogC.FindControl<TabControl>("OutputTabs")!.SelectedIndex = 1;
            Pump(dialogC);
            var catListC = dialogC.FindControl<ListBox>("OutputQualityCategoryList")!;
            catListC.SelectedIndex = 1;
            Pump(dialogC);

            // Verify PhysicalStageConflictBanner appears on MSAA 4x and resolves via button.
            dialogC.FindControl<ComboBox>("AntialiasingBox")!.SelectedIndex = 6; // MSAA 4x
            Pump(dialogC);
            var conflictBanner = dialogC.FindControl<Border>("OutputPhysicalStageConflictBanner")!;
            var conflictText = dialogC.FindControl<TextBlock>("OutputPhysicalStageConflictMessageText")!;
            var resolveButton = dialogC.FindControl<Button>("ResolveOutputPhysicalStageConflictButton")!;
            Assert.True(conflictBanner.IsVisible);
            AssertLocalizedTextClean(conflictText.Text, "OutputPhysicalStageConflictMessageText");
            Assert.True(resolveButton.IsVisible);
            Click(resolveButton);
            Pump(dialogC);
            Assert.False(conflictBanner.IsVisible);
            Assert.Equal(1, vmC.AntialiasingIndex); // Off

            // Temporal FSR / XeSS -> verify ComboBox never goes blank (SelectedIndex >= 0 & SelectionBoxItem != null),
            // locks spatial controls, and round-trips cleanly.
            var temporalModeBox = dialogC.FindControl<ComboBox>("OutputTemporalModeBox")!;
            var temporalQualityBox = dialogC.FindControl<ComboBox>("OutputTemporalQualityBox")!;
            Assert.True(temporalQualityBox.SelectedIndex >= 0);

            temporalModeBox.SelectedIndex = 1; // Off -> FSR
            Pump(dialogC);
            Assert.True(temporalQualityBox.SelectedIndex >= 0);
            Assert.NotNull(temporalQualityBox.SelectionBoxItem);
            temporalQualityBox.SelectedIndex = (int)ViewTemporalQualityPreset.Balanced;
            Pump(dialogC);
            Assert.False(dialogC.FindControl<ComboBox>("AntialiasingBox")!.IsEnabled);
            Assert.False(dialogC.FindControl<ComboBox>("SpatialSamplesBox")!.IsEnabled);
            Assert.False(dialogC.FindControl<EditorNumericUpDown>("OutputRenderScaleBox")!.IsEnabled);
            Assert.True(vmC.TryCreate(out var fsrDraft), vmC.ValidationMessage);
            Assert.Equal(ViewTemporalUpscalingMode.Fsr, fsrDraft!.Request.Quality!.EffectiveTemporalUpscaling.Mode);
            Assert.Equal(ViewTemporalQualityPreset.Balanced, fsrDraft.Request.Quality.EffectiveTemporalUpscaling.QualityPreset);

            temporalModeBox.SelectedIndex = 2; // FSR -> XeSS
            Pump(dialogC);
            Assert.True(temporalQualityBox.SelectedIndex >= 0);
            Assert.NotNull(temporalQualityBox.SelectionBoxItem);

            temporalModeBox.SelectedIndex = 1; // XeSS -> FSR
            Pump(dialogC);
            Assert.True(temporalQualityBox.SelectedIndex >= 0);
            Assert.NotNull(temporalQualityBox.SelectionBoxItem);

            temporalModeBox.SelectedIndex = 2; // FSR -> XeSS
            Pump(dialogC);
            Assert.True(temporalQualityBox.SelectedIndex >= 0);
            Assert.NotNull(temporalQualityBox.SelectionBoxItem);
            temporalQualityBox.SelectedIndex = 3; // ViewXeSsQuality.Quality
            Pump(dialogC);
            Click(dialogC.FindControl<Button>("ApplyOutputSettingsButton")!);
            Pump(dialogC);
            Assert.True(resultC.IsCompletedSuccessfully, vmC.ValidationMessage);
            var qC = resultC.Result!.Request.Quality!;
            Assert.Equal(ViewTemporalUpscalingMode.XeSs, qC.EffectiveTemporalUpscaling.Mode);
            Assert.Equal(ViewXeSsQuality.Quality, qC.EffectiveTemporalUpscaling.XeSsQuality);
            Assert.Equal(FrameAntialiasing.Off, qC.Antialiasing);
            Assert.Equal(1, qC.SpatialSamples);

            return true;
        }
        finally
        {
            foreach (var child in owner.OwnedWindows.ToArray()) child.Close(null);
            owner.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }, timeoutSeconds: 25);

    // =========================================================================
    // 4. Offline Path Tracing & Ray GI Preview-Only Isolation
    // =========================================================================

    [Fact]
    public async Task OfflinePathTracingRoundTripAndPreviewOnlyControlIsolation() => await RunInSession(() =>
    {
        var owner = new Window();
        owner.Show();
        try
        {
            var dirtySource = new ViewQualityOptions(
                Gi: new RayGiOptions(LightingMode.SoftwareRayTracing, Strength: 2.5f)
                {
                    PreviewAcceleration = true,
                    TemporalHistoryGeneration = 7,
                    TemporalCameraCutKey = 11,
                    ResetTemporalHistory = true
                },
                Antialiasing: FrameAntialiasing.Smaa1X,
                SpatialSamples: 4,
                PipelineMode: RenderPipelineMode.ModernV2,
                PathTracing: new PathTracingOptions(
                    ShadingMode: PathTracingShadingMode.ToonHybrid,
                    SamplesPerFrame: 2,
                    MaxBounces: 3,
                    ProgressiveAccumulation: true,
                    MaxAccumulatedFrames: 128,
                    InteractiveSamplesPerFrame: 2,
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
                ScreenSpaceAo = new ScreenSpaceAoOptions(true, 0.5f, 1.5f, 8)
            };

            var vm = new OutputSettingsViewModel(defaultQuality: dirtySource);
            var dialog = new OutputSettingsWindow(vm, canExport: true,
                queryCapabilities: (_, _) => Task.FromResult(FullCapabilities(hardwareRt: false, softwareRt: true)));
            var result = dialog.ShowDialog<OutputSettingsDraft?>(owner);
            Pump(dialog);

            dialog.FindControl<TabControl>("OutputTabs")!.SelectedIndex = 1;
            Pump(dialog);
            var catList = dialog.FindControl<ListBox>("OutputQualityCategoryList")!;

            // Verify ModernV2 panels start visible and PathTracing panel starts hidden.
            catList.SelectedIndex = 3;
            Pump(dialog);
            var v2ColorPanel = dialog.FindControl<Control>("OutputModernV2ColorPanel")!;
            var ptPanel = dialog.FindControl<Control>("OutputPathTracingPanel")!;
            var v2AnimeShadowsPanel = dialog.FindControl<Control>("OutputModernV2AnimeShadowsPanel")!;
            var ptFallbackHint = dialog.FindControl<TextBlock>("OutputPtHardwareFallbackHintText")!;
            var ptOfflineNote = dialog.FindControl<TextBlock>("OutputPtOfflineNoteText")!;
            Assert.True(v2ColorPanel.IsVisible);
            Assert.False(ptPanel.IsVisible);

            // Switch to Path Tracing -> hides V2 panels, shows PT panel + offline note + HW fallback hint.
            dialog.FindControl<ComboBox>("OutputPipelineModeBox")!.SelectedIndex = 1; // PathTracing
            Pump(dialog);
            Assert.False(v2ColorPanel.IsVisible);
            Assert.True(ptPanel.IsVisible);
            Assert.False(v2AnimeShadowsPanel.IsVisible);
            Assert.True(ptOfflineNote.IsVisible);
            AssertLocalizedTextClean(ptOfflineNote.Text, "OutputPtOfflineNoteText");
            Assert.True(ptFallbackHint.IsVisible);
            AssertLocalizedTextClean(ptFallbackHint.Text, "OutputPtHardwareFallbackHintText");

            // Edit offline PT controls.
            dialog.FindControl<ComboBox>("OutputPtShadingModeBox")!.SelectedIndex = 2; // PhysicalWithStyledCharacters
            SetNumeric(dialog.FindControl<EditorNumericUpDown>("OutputPtSamplesPerFrameBox")!, 8m);
            SetNumeric(dialog.FindControl<EditorNumericUpDown>("OutputPtMaxBouncesBox")!, 6m);
            dialog.FindControl<ComboBox>("OutputPtDenoiserBox")!.SelectedIndex = (int)RayGiDenoiser.Spatial;
            SetNumeric(dialog.FindControl<EditorNumericUpDown>("OutputPtFireflyClampBox")!, 25m);
            dialog.FindControl<CheckBox>("OutputPtUseHardwareRtBox")!.IsChecked = false;
            Pump(dialog);
            Assert.False(ptFallbackHint.IsVisible);

            // Verify zero preview-only PT/GI/AdaptiveVram controls exist in logical or visual tree,
            // and OutputSettingsViewModel exposes no preview-only properties.
            string[] forbiddenNameTokens = ["Progressive", "MaxAccum", "Interactive", "PreviewAccel", "AdaptiveVram"];
            var allControls = dialog.GetLogicalDescendants().OfType<Control>()
                .Concat(dialog.GetVisualDescendants().OfType<Control>());
            foreach (var control in allControls)
            {
                if (string.IsNullOrEmpty(control.Name))
                    continue;
                foreach (string token in forbiddenNameTokens)
                    Assert.DoesNotContain(token, control.Name, StringComparison.OrdinalIgnoreCase);
            }

            PropertyInfo[] vmProps = typeof(OutputSettingsViewModel).GetProperties(BindingFlags.Instance | BindingFlags.Public);
            foreach (var prop in vmProps)
            {
                foreach (string token in forbiddenNameTokens)
                    Assert.DoesNotContain(token, prop.Name, StringComparison.OrdinalIgnoreCase);
            }

            // Apply and verify offline PT round-trip + stripped runtime state + coerced raster features.
            Click(dialog.FindControl<Button>("ApplyOutputSettingsButton")!);
            Pump(dialog);
            Assert.True(result.IsCompletedSuccessfully, vm.ValidationMessage);
            var q = result.Result!.Request.Quality!;
            Assert.Equal(RenderPipelineMode.PathTracing, q.PipelineMode);
            Assert.NotNull(q.PathTracing);
            var pt = q.PathTracing!;
            Assert.Equal(PathTracingShadingMode.PhysicalWithStyledCharacters, pt.ShadingMode);
            Assert.Equal(8, pt.SamplesPerFrame);
            Assert.Equal(6, pt.MaxBounces);
            Assert.Equal(RayGiDenoiser.Spatial, pt.Denoiser);
            Assert.Equal(25f, pt.FireflyClamp);
            Assert.False(pt.UseHardwareRayTracing);

            // Transient runtime markers are stripped; portable progressive fields remain intact & valid.
            Assert.Equal(0L, pt.HistoryGeneration);
            Assert.Equal(0L, pt.CameraCutKey);
            Assert.False(pt.ResetHistory);
            Assert.False(pt.Interactive);
            Assert.True(pt.ProgressiveAccumulation);
            Assert.Equal(128, pt.MaxAccumulatedFrames);
            Assert.Equal(2, pt.InteractiveSamplesPerFrame);

            Assert.Equal(FrameAntialiasing.Off, q.Antialiasing);
            Assert.Equal(1, q.SpatialSamples);
            Assert.Equal(LightingMode.Legacy, q.EffectiveGi.Mode);
            Assert.False(q.EffectiveGi.PreviewAcceleration);
            Assert.False(q.EffectiveScreenSpaceAo.Enabled);

            return true;
        }
        finally
        {
            foreach (var child in owner.OwnedWindows.ToArray()) child.Close(null);
            owner.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });

    // =========================================================================
    // 5. Transparent PNG Mutual Exclusions & Category 0 Notice
    // =========================================================================

    [Fact]
    public async Task TransparentPngShowsCategory0NoticeLocksUpscalingAndAllowsSmaaFxaaMsaaSsaa() => await RunInSession(() =>
    {
        var vm = new OutputSettingsViewModel(
            defaultQuality: EditorRenderEngineOptions.DefaultExportQuality(EditorModernRenderEngine.Instance));
        var dialog = new OutputSettingsWindow(vm, canExport: true,
            queryCapabilities: (_, _) => Task.FromResult(FullCapabilities()));
        dialog.Show();
        try
        {
            Pump(dialog);
            var tabs = dialog.FindControl<TabControl>("OutputTabs")!;
            var mediaKindBox = dialog.FindControl<ComboBox>("MediaKindBox")!;
            var transparentBox = dialog.FindControl<CheckBox>("TransparentBackgroundBox")!;

            mediaKindBox.SelectedIndex = (int)OutputMediaKind.PngImage;
            Pump(dialog);
            Assert.True(transparentBox.IsEnabled);
            transparentBox.IsChecked = true;
            Pump(dialog);

            tabs.SelectedIndex = 1;
            Pump(dialog);
            var catList = dialog.FindControl<ListBox>("OutputQualityCategoryList")!;
            catList.SelectedIndex = 0;
            Pump(dialog);

            var noticeBanner = dialog.FindControl<Border>("OutputTransparentQualityNoticeBanner")!;
            var noticeText = dialog.FindControl<TextBlock>("OutputTransparentQualityNoticeText")!;
            Assert.True(noticeBanner.IsVisible);
            AssertLocalizedTextClean(noticeText.Text, "OutputTransparentQualityNoticeText");

            // Category 1: Temporal & FSR1 disabled with conflict hint; SMAA/FXAA/MSAA/SSAA usable.
            catList.SelectedIndex = 1;
            Pump(dialog);
            var aaBox = dialog.FindControl<ComboBox>("AntialiasingBox")!;
            var smaaBox = dialog.FindControl<ComboBox>("SmaaQualityBox")!;
            var ssaaBox = dialog.FindControl<ComboBox>("SpatialSamplesBox")!;
            var temporalBox = dialog.FindControl<ComboBox>("OutputTemporalModeBox")!;
            var upscalingHint = dialog.FindControl<TextBlock>("OutputUpscalingConflictHintText")!;
            var aaHint = dialog.FindControl<TextBlock>("OutputAntialiasingConflictHintText")!;
            var advSampling = dialog.FindControl<Expander>("OutputAdvancedSamplingExpander")!;
            advSampling.IsExpanded = true;
            Pump(dialog);
            var fsr1Box = dialog.FindControl<ComboBox>("OutputUpscalingModeBox")!;

            Assert.False(temporalBox.IsEnabled);
            Assert.False(fsr1Box.IsEnabled);
            Assert.True(upscalingHint.IsVisible);
            Assert.True(aaBox.IsEnabled);
            Assert.True(ssaaBox.IsEnabled);

            // TAA shows AA conflict hint and is rejected.
            aaBox.SelectedIndex = 3; // TAA
            Pump(dialog);
            Assert.True(aaHint.IsVisible);
            Assert.False(vm.TryCreate(out _));
            Assert.Equal(EditorLocalization.Text("Mda.Text.Output.TransparentRejectsTaa"), vm.ValidationMessage);

            // SMAA, FXAA, MSAA 4x, and SSAA 4x all succeed cleanly with transparent PNG.
            aaBox.SelectedIndex = 2; // SMAA
            Pump(dialog);
            Assert.True(smaaBox.IsEnabled);
            Assert.True(vm.TryCreate(out var smaaDraft), vm.ValidationMessage);
            Assert.Equal(0f, smaaDraft!.BackgroundColor.W);

            aaBox.SelectedIndex = 4; // FXAA
            Pump(dialog);
            Assert.True(vm.TryCreate(out var fxaaDraft), vm.ValidationMessage);
            Assert.Equal(FrameAntialiasing.Fxaa, fxaaDraft!.Request.Quality!.Antialiasing);

            aaBox.SelectedIndex = 6; // MSAA 4x
            Pump(dialog);
            Assert.True(vm.TryCreate(out var msaaDraft), vm.ValidationMessage);
            Assert.Equal(FrameAntialiasing.Msaa4X, msaaDraft!.Request.Quality!.Antialiasing);

            aaBox.SelectedIndex = 1; // Off
            ssaaBox.SelectedIndex = 3; // 4x SSAA
            Pump(dialog);
            Assert.True(vm.TryCreate(out var ssaaDraft), vm.ValidationMessage);
            Assert.Equal(4, ssaaDraft!.Request.Quality!.SpatialSamples);

            // Unchecking TransparentBackground hides the Category 0 notice banner.
            tabs.SelectedIndex = 0;
            Pump(dialog);
            transparentBox.IsChecked = false;
            Pump(dialog);
            tabs.SelectedIndex = 1;
            catList.SelectedIndex = 0;
            Pump(dialog);
            Assert.False(noticeBanner.IsVisible);

            return true;
        }
        finally
        {
            dialog.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });

    // =========================================================================
    // 6. Top Bar Built-in Presets, Custom Preview Presets & LoadFromPreview
    // =========================================================================

    [Fact]
    public async Task TopBarBuiltInPresetsCustomPresetsAndLoadFromPreviewWorkCleanly() => await RunInSession(() =>
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mda-output-presets-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string customPresetsPath = Path.Combine(tempDir, "custom-preview-presets.json");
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
                PipelineMode: RenderPipelineMode.ModernV2,
                PathTracing: new PathTracingOptions(SamplesPerFrame: 4, MaxBounces: 5)
                {
                    HistoryGeneration = 15,
                    CameraCutKey = 7,
                    ResetHistory = true,
                    Interactive = true
                })
            {
                ModernV2 = ViewModernV2Options.Default with { ExposureEv = 1.25f },
                Bloom = new BloomOptions(Enabled: true, Threshold: 1.1f, Intensity: 0.4f, Scatter: 0.6f),
                AnisotropicFiltering = 16
            };
            var customQualityB = ViewQualityPresets.Create(BuiltInPreviewPresetKind.Balanced) with { RenderScale = 0.9f };
            EditorPreferences.SaveCustomPreviewPreset("Studio GI", customQualityA, path: customPresetsPath);
            EditorPreferences.SaveCustomPreviewPreset("Crisp 90%", customQualityB, path: customPresetsPath);

            var vm = new OutputSettingsViewModel(
                current: null, currentFrame: 0, lastKeyframe: 0, hasPaletteReceiver: false,
                defaultQuality: EditorRenderEngineOptions.DefaultExportQuality(EditorModernRenderEngine.Instance),
                supportsCaptureMemory: true, pluginService: null,
                customPresetsPath: customPresetsPath);
            var dialog = new OutputSettingsWindow(vm, canExport: true,
                queryCapabilities: (_, _) => Task.FromResult(FullCapabilities()));
            dialog.Show();
            try
            {
                Pump(dialog);
                dialog.FindControl<TabControl>("OutputTabs")!.SelectedIndex = 1;
                Pump(dialog);

                var perfBtn = dialog.FindControl<Button>("OutputPresetPerformanceButton")!;
                var balBtn = dialog.FindControl<Button>("OutputPresetBalancedButton")!;
                var highBtn = dialog.FindControl<Button>("OutputPresetHighButton")!;
                var ultraBtn = dialog.FindControl<Button>("OutputPresetUltraRayTracedButton")!;
                var customBox = dialog.FindControl<ComboBox>("OutputCustomPresetBox")!;

                Click(perfBtn);
                Pump(dialog);
                Assert.Contains("presetActive", perfBtn.Classes);
                Assert.DoesNotContain("presetActive", balBtn.Classes);
                Assert.DoesNotContain("presetActive", highBtn.Classes);
                Assert.DoesNotContain("presetActive", ultraBtn.Classes);
                Assert.Equal(4, vm.AntialiasingIndex); // FXAA

                Click(balBtn);
                Pump(dialog);
                Assert.Contains("presetActive", balBtn.Classes);
                Assert.DoesNotContain("presetActive", perfBtn.Classes);
                Assert.Equal(2, vm.AntialiasingIndex); // SMAA
                Assert.Equal(0.48m, vm.V2ContactShadowStrength);

                // Challenger P2 #1 regression: OutputV2ContactShadowStrengthBox slider ResetToDefault preserves exact 0.48 and Balanced preset.
                var catList = dialog.FindControl<ListBox>("OutputQualityCategoryList")!;
                catList.SelectedIndex = 2;
                Pump(dialog);
                var contactShadowBox = dialog.FindControl<EditorNumericUpDown>("OutputV2ContactShadowStrengthBox")!;
                var contactSlider = (contactShadowBox.Parent as Grid)?.Children.OfType<EditorValueSlider>().SingleOrDefault();
                Assert.NotNull(contactSlider);
                Assert.Equal(0.01d, contactSlider!.Step);
                SetNumeric(contactShadowBox, 0.75m);
                Pump(dialog);
                Assert.False(vm.IsBalancedPresetActive);
                contactSlider.ResetToDefault();
                Pump(dialog);
                Assert.Equal(0.48m, vm.V2ContactShadowStrength);
                Assert.Equal(0.48m, contactSlider.Number);
                Assert.True(vm.IsBalancedPresetActive);
                Assert.Contains("presetActive", balBtn.Classes);

                Click(highBtn);
                Pump(dialog);
                Assert.Contains("presetActive", highBtn.Classes);
                Assert.DoesNotContain("presetActive", balBtn.Classes);
                Assert.Equal(3, vm.AntialiasingIndex); // TAA

                Click(ultraBtn);
                Pump(dialog);
                Assert.Contains("presetActive", ultraBtn.Classes);
                Assert.DoesNotContain("presetActive", highBtn.Classes);
                Assert.Equal(2, vm.GiIndex); // HardwareRayTracing
                Assert.True(vm.TryCreate(out var ultraDraft), vm.ValidationMessage);
                Assert.False(ultraDraft!.Request.Quality!.EffectiveGi.PreviewAcceleration);

                // Selecting a custom preview preset applies its stripped-for-export quality.
                Assert.Equal(2, customBox.ItemCount);
                customBox.SelectedIndex = 0;
                Pump(dialog);
                Assert.Equal(0, vm.SelectedCustomPresetIndex);
                Assert.Equal(0, customBox.SelectedIndex);
                Assert.True(vm.BloomEnabled);
                Assert.DoesNotContain("presetActive", ultraBtn.Classes);
                Assert.True(vm.TryCreate(out var customDraft), vm.ValidationMessage);
                Assert.Equal(LightingMode.SoftwareRayTracing, customDraft!.Request.Quality!.EffectiveGi.Mode);
                Assert.False(customDraft.Request.Quality.EffectiveGi.PreviewAcceleration);
                Assert.Equal(1.25f, customDraft.Request.Quality.EffectiveModernV2.ExposureEv);
                Assert.Equal(0L, customDraft.Request.Quality.PathTracing!.HistoryGeneration);
                Assert.False(customDraft.Request.Quality.PathTracing.Interactive);

                // Challenger P2 #2 regression: manually editing a quality setting clears stale custom preset selection
                // so the user can immediately re-select index 0 to re-apply it.
                catList.SelectedIndex = 4;
                Pump(dialog);
                dialog.FindControl<CheckBox>("OutputBloomBox")!.IsChecked = false;
                Pump(dialog);
                Assert.False(vm.BloomEnabled);
                Assert.Equal(-1, vm.SelectedCustomPresetIndex);
                Assert.Equal(-1, customBox.SelectedIndex);

                customBox.SelectedIndex = 0;
                Pump(dialog);
                Assert.Equal(0, vm.SelectedCustomPresetIndex);
                Assert.Equal(0, customBox.SelectedIndex);
                Assert.True(vm.BloomEnabled);
            }
            finally
            {
                dialog.Close();
                Dispatcher.UIThread.RunJobs();
            }

            // OutputLoadFromPreviewButton pulls from getPreviewQuality, strips preview-only/transient state,
            // shows OutputPresetStatusNoticeText, and disables AutomaticAntialiasing.
            var previewQuality = new ViewQualityOptions(
                Gi: new RayGiOptions(LightingMode.HardwareRayTracing, Strength: 4.5f, SamplesPerPixel: 32)
                {
                    PreviewAcceleration = true,
                    ResetTemporalHistory = true
                },
                Antialiasing: FrameAntialiasing.Smaa1X,
                SmaaQuality: SmaaQuality.Ultra,
                SpatialSamples: 1,
                PipelineMode: RenderPipelineMode.ModernV2,
                PathTracing: new PathTracingOptions(SamplesPerFrame: 4, MaxBounces: 5)
                {
                    HistoryGeneration = 22,
                    CameraCutKey = 13,
                    ResetHistory = true,
                    Interactive = true
                })
            {
                RenderScale = 0.85f,
                ModernV2 = ViewModernV2Options.Default with { ExposureEv = -0.5f }
            };

            var loadVm = new OutputSettingsViewModel(
                current: null, currentFrame: 0, lastKeyframe: 0, hasPaletteReceiver: false,
                defaultQuality: EditorRenderEngineOptions.DefaultExportQuality(EditorModernRenderEngine.Instance),
                supportsCaptureMemory: true, pluginService: null,
                automaticAntialiasing: FrameAntialiasing.Msaa4X,
                getPreviewQuality: () => previewQuality);
            var loadDialog = new OutputSettingsWindow(loadVm, canExport: true,
                queryCapabilities: (_, _) => Task.FromResult(FullCapabilities()));
            loadDialog.Show();
            try
            {
                Pump(loadDialog);
                loadDialog.FindControl<TabControl>("OutputTabs")!.SelectedIndex = 1;
                Pump(loadDialog);

                Assert.Equal(loadVm.AntialiasingModes.Count - 1, loadVm.AntialiasingIndex); // Automatic
                var loadBtn = loadDialog.FindControl<Button>("OutputLoadFromPreviewButton")!;
                var noticeText = loadDialog.FindControl<TextBlock>("OutputPresetStatusNoticeText")!;
                Assert.True(loadBtn.IsEnabled);

                Click(loadBtn);
                Pump(loadDialog);

                Assert.True(noticeText.IsVisible);
                Assert.Equal(EditorLocalization.Text("Mda.Text.Output.LoadFromPreviewDone"), noticeText.Text);
                Assert.True(loadVm.TryCreate(out var loadedDraft), loadVm.ValidationMessage);
                Assert.False(loadedDraft!.AutomaticAntialiasing);
                var q = loadedDraft.Request.Quality!;
                Assert.Equal(FrameAntialiasing.Smaa1X, q.Antialiasing);
                Assert.Equal(SmaaQuality.Ultra, q.SmaaQuality);
                Assert.Equal(0.85f, q.RenderScale);
                Assert.Equal(-0.5f, q.EffectiveModernV2.ExposureEv);
                Assert.NotNull(q.Gi);
                Assert.False(q.Gi!.PreviewAcceleration);
                Assert.False(q.Gi.ResetTemporalHistory);
                Assert.NotNull(q.PathTracing);
                Assert.Equal(0L, q.PathTracing!.HistoryGeneration);
                Assert.Equal(0L, q.PathTracing.CameraCutKey);
                Assert.False(q.PathTracing.ResetHistory);
                Assert.False(q.PathTracing.Interactive);
            }
            finally
            {
                loadDialog.Close();
                Dispatcher.UIThread.RunJobs();
            }

            return true;
        }
        finally
        {
            SafeDeleteTempDirectory(tempDir, "mda-output-presets-ui-");
        }
    });

    // =========================================================================
    // 7. Live Export VRAM & Load Estimate Sidebar
    // =========================================================================

    [Fact]
    public async Task LiveResourceEstimateSidebarUpdatesWithExportResolutionQualityBudgetAndLoadTier() => await RunInSession(() =>
    {
        var tightRuntime = new EditorPreviewRuntimeInfo(
            AdapterName: "Mock Tight 512M GPU",
            IsWarp: false,
            Width: 1280,
            Height: 720,
            LocalVideoMemoryBudgetBytes: 512UL * 1024 * 1024);

        var vm = new OutputSettingsViewModel(
            current: null, currentFrame: 0, lastKeyframe: 0, hasPaletteReceiver: false,
            defaultQuality: EditorRenderEngineOptions.DefaultExportQuality(EditorModernRenderEngine.Instance),
            supportsCaptureMemory: true, pluginService: null,
            runtimeInfo: tightRuntime)
        {
            Width = 1280,
            Height = 720,
            AntialiasingIndex = 1, // Off
            SpatialIndex = 1, // 1x
            RenderScale = 0.5m
        };

        var dialog = new OutputSettingsWindow(vm, canExport: true,
            queryCapabilities: (_, _) => Task.FromResult(FullCapabilities()));
        dialog.Show();
        try
        {
            Pump(dialog);
            var tabs = dialog.FindControl<TabControl>("OutputTabs")!;
            tabs.SelectedIndex = 1;
            Pump(dialog);

            var adapterText = dialog.FindControl<TextBlock>("EstimateAdapterText")!;
            var exportResText = dialog.FindControl<TextBlock>("EstimateExportResolutionText")!;
            var internalResText = dialog.FindControl<TextBlock>("EstimateInternalResolutionText")!;
            var vramText = dialog.FindControl<TextBlock>("EstimateVramText")!;
            var vramBar = dialog.FindControl<ProgressBar>("OutputVramProgressBar")!;
            var overBudgetText = dialog.FindControl<TextBlock>("OutputOverBudgetWarningText")!;
            var loadBadge = dialog.FindControl<Border>("OutputLoadTierBadge")!;
            var loadTierText = dialog.FindControl<TextBlock>("OutputLoadTierText")!;

            Assert.Equal("Mock Tight 512M GPU", adapterText.Text);
            Assert.Equal("1280 × 720", exportResText.Text);
            Assert.Equal("640 × 360 (50%)", internalResText.Text);
            Assert.Contains("loadLight", loadBadge.Classes);
            Assert.Equal(vm.EstimateLoadTierText, loadTierText.Text);
            Assert.DoesNotContain("overBudget", vramBar.Classes);
            Assert.False(overBudgetText.IsVisible);
            double vram720 = vramBar.Value;
            string vramText720 = vramText.Text!;

            // Switch to Tab 0 and change export resolution to 4K UHD (3840x2160).
            tabs.SelectedIndex = 0;
            Pump(dialog);
            SetNumeric(dialog.FindControl<EditorNumericUpDown>("OutputWidthBox")!, 3840m);
            SetNumeric(dialog.FindControl<EditorNumericUpDown>("OutputHeightBox")!, 2160m);
            Pump(dialog);

            tabs.SelectedIndex = 1;
            var catList = dialog.FindControl<ListBox>("OutputQualityCategoryList")!;
            catList.SelectedIndex = 1;
            Pump(dialog);
            SetNumeric(dialog.FindControl<EditorNumericUpDown>("OutputRenderScaleBox")!, 1.0m);
            Pump(dialog);

            Assert.Equal("3840 × 2160", exportResText.Text);
            Assert.Equal("3840 × 2160 (100%)", internalResText.Text);
            Assert.True(vramBar.Value > vram720);
            Assert.NotEqual(vramText720, vramText.Text);

            // Escalate to 4K + SSAA 4x -> exceeds 512 MiB budget and reaches Heavy load tier.
            dialog.FindControl<ComboBox>("SpatialSamplesBox")!.SelectedIndex = 3; // 4x SSAA
            Pump(dialog);
            Assert.True(vm.EstimateIsOverBudget);
            Assert.Contains("overBudget", vramBar.Classes);
            Assert.True(overBudgetText.IsVisible);
            AssertLocalizedTextClean(overBudgetText.Text, "OutputOverBudgetWarningText");
            Assert.Contains("loadHeavy", loadBadge.Classes);
            Assert.Equal(vm.EstimateLoadTierText, loadTierText.Text);

            // Switch to 4K + Path Tracing (8 SPP) -> stays Heavy & over budget.
            catList.SelectedIndex = 3;
            Pump(dialog);
            dialog.FindControl<ComboBox>("OutputPipelineModeBox")!.SelectedIndex = 1; // PathTracing
            Pump(dialog);
            SetNumeric(dialog.FindControl<EditorNumericUpDown>("OutputPtSamplesPerFrameBox")!, 8m);
            Pump(dialog);
            Assert.Contains("loadHeavy", loadBadge.Classes);
            Assert.Contains("overBudget", vramBar.Classes);
            Assert.True(overBudgetText.IsVisible);

            return true;
        }
        finally
        {
            dialog.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });

    // =========================================================================
    // 8. Cross-Tab & Cross-Category Invalid Input Reveal
    // =========================================================================

    [Fact]
    public async Task CrossTabAndCrossCategoryInvalidInputsRevealAndFocusAcrossExpanders() => await RunInSession(() =>
    {
        var owner = new Window();
        owner.Show();
        try
        {
            var vm = new OutputSettingsViewModel(
                defaultQuality: EditorRenderEngineOptions.DefaultExportQuality(EditorModernRenderEngine.Instance))
            {
                BloomEnabled = true
            };
            var dialog = new OutputSettingsWindow(vm, canExport: true,
                queryCapabilities: (_, _) => Task.FromResult(FullCapabilities()));
            var result = dialog.ShowDialog<OutputSettingsDraft?>(owner);
            Pump(dialog);

            var tabs = dialog.FindControl<TabControl>("OutputTabs")!;
            var catList = dialog.FindControl<ListBox>("OutputQualityCategoryList")!;
            var applyButton = dialog.FindControl<Button>("ApplyOutputSettingsButton")!;
            var validationText = dialog.FindControl<TextBlock>("OutputValidationMessage")!;

            // Case 1: Invalid text in OutputBloomThresholdBox (Category 4) while viewing Tab 0 (Category 0).
            tabs.SelectedIndex = 1;
            catList.SelectedIndex = 4;
            Pump(dialog);
            var bloomThresholdBox = dialog.FindControl<EditorNumericUpDown>("OutputBloomThresholdBox")!;
            bloomThresholdBox.Text = "invalid-bloom";
            Dispatcher.UIThread.RunJobs();
            Assert.False(bloomThresholdBox.IsInputValid);

            catList.SelectedIndex = 0;
            tabs.SelectedIndex = 0;
            Pump(dialog);

            Click(applyButton);
            Pump(dialog);
            Assert.False(result.IsCompleted);
            Assert.Equal(1, tabs.SelectedIndex);
            Assert.Equal(4, vm.SelectedQualityCategoryIndex);
            Assert.True(dialog.FindControl<Control>("OutputCategoryPostPanel")!.IsVisible);
            Assert.True(vm.HasValidationMessage);
            Assert.True(validationText.IsVisible);
            Assert.True(bloomThresholdBox.IsKeyboardFocusWithin || bloomThresholdBox.IsFocused);

            SetNumeric(bloomThresholdBox, 1.05m);
            Pump(dialog);

            // Case 2: Invalid text in OutputV2ExposureEvBox (Category 3) while viewing Tab 0 (Category 0).
            catList.SelectedIndex = 3;
            Pump(dialog);
            var exposureBox = dialog.FindControl<EditorNumericUpDown>("OutputV2ExposureEvBox")!;
            exposureBox.Text = "bad-ev";
            Dispatcher.UIThread.RunJobs();
            Assert.False(exposureBox.IsInputValid);

            catList.SelectedIndex = 0;
            tabs.SelectedIndex = 0;
            Pump(dialog);

            Click(applyButton);
            Pump(dialog);
            Assert.False(result.IsCompleted);
            Assert.Equal(1, tabs.SelectedIndex);
            Assert.Equal(3, vm.SelectedQualityCategoryIndex);
            Assert.True(dialog.FindControl<Control>("OutputCategoryPipelinePanel")!.IsVisible);
            Assert.True(vm.HasValidationMessage);
            Assert.True(exposureBox.IsKeyboardFocusWithin || exposureBox.IsFocused);

            SetNumeric(exposureBox, 0m);
            Pump(dialog);

            // Case 3: Invalid text in OutputV2RimStrengthBox inside collapsed OutputV2LightingFeedbackExpander (Category 3) from Tab 0.
            var feedbackExpander = dialog.FindControl<Expander>("OutputV2LightingFeedbackExpander")!;
            feedbackExpander.IsExpanded = true;
            Pump(dialog);
            var rimBox = dialog.FindControl<EditorNumericUpDown>("OutputV2RimStrengthBox")!;
            rimBox.Text = "bad-rim";
            Dispatcher.UIThread.RunJobs();
            Assert.False(rimBox.IsInputValid);

            feedbackExpander.IsExpanded = false;
            catList.SelectedIndex = 0;
            tabs.SelectedIndex = 0;
            Pump(dialog);

            Click(applyButton);
            Pump(dialog);
            Assert.False(result.IsCompleted);
            Assert.Equal(1, tabs.SelectedIndex);
            Assert.Equal(3, vm.SelectedQualityCategoryIndex);
            Assert.True(feedbackExpander.IsExpanded);
            Assert.True(rimBox.IsKeyboardFocusWithin || rimBox.IsFocused);

            // Fix and verify Apply succeeds.
            SetNumeric(rimBox, 0.35m);
            Pump(dialog);
            Click(applyButton);
            Pump(dialog);
            Assert.True(result.IsCompletedSuccessfully, vm.ValidationMessage);
            Assert.NotNull(result.Result);

            return true;
        }
        finally
        {
            foreach (var child in owner.OwnedWindows.ToArray()) child.Close(null);
            owner.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });

    // =========================================================================
    // 9. Capability Probing, Refresh Button, NeedsCapabilitiesForApply & Cancel
    // =========================================================================

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PendingActionWaitsForCapabilitiesAtEditedDimensions(bool export) => await RunInSessionAsync(async () =>
    {
        var vm = new OutputSettingsViewModel(defaultQuality: new ViewQualityOptions(
            Antialiasing: FrameAntialiasing.Off, SpatialSamples: 1,
            Upscaling: new ViewUpscalingOptions { Mode = ViewUpscalingMode.Fsr1, QualityPreset = ViewFsr1QualityPreset.Quality }));
        var initial = new TaskCompletionSource<EditorPreviewCapabilities>(TaskCreationOptions.RunContinuationsAsynchronously);
        var edited = new TaskCompletionSource<EditorPreviewCapabilities>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sizes = new List<(decimal? Width, decimal? Height)>();
        var dialog = new OutputSettingsWindow(vm, canExport: true, queryCapabilities: (_, _) =>
        {
            sizes.Add((vm.Width, vm.Height));
            return sizes.Count == 1 ? initial.Task : edited.Task;
        });
        var owner = new Window();
        owner.Show();
        try
        {
            var result = dialog.ShowDialog<OutputSettingsDraft?>(owner);
            Pump(dialog);
            Click(dialog.FindControl<Button>(export ? "StartExportButton" : "ApplyOutputSettingsButton")!);
            Assert.Equal((1920m, 1080m), Assert.Single(sizes));

            vm.Width = 2560;
            vm.Height = 1440;
            initial.SetResult(FullCapabilities(spatialUpscaling: export));
            await UntilAsync(() => sizes.Count > 1 || result.IsCompleted || vm.CapabilitiesReady);
            Assert.False(result.IsCompleted);
            Assert.False(vm.CapabilitiesReady);
            Assert.Equal(2, sizes.Count);
            Assert.Equal((2560m, 1440m), sizes[1]);

            edited.SetResult(FullCapabilities());
            await UntilAsync(() => result.IsCompleted);
            var draft = Assert.IsType<OutputSettingsDraft>(await result);
            Assert.Equal((2560, 1440), (draft.Request.Plan.Width, draft.Request.Plan.Height));
            Assert.Equal(ViewUpscalingMode.Fsr1, draft.Request.Quality!.EffectiveUpscaling.Mode);
            Assert.Equal(export, dialog.ExportRequested);
            return true;
        }
        finally
        {
            initial.TrySetCanceled();
            edited.TrySetCanceled();
            dialog.Close();
            owner.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public async Task CapabilityProbingRefreshNeedsCapabilitiesGateAndCloseCancellationWork() => await RunInSessionAsync(async () =>
    {
        var owner = new Window();
        owner.Show();
        try
        {
            // Part 1: Opening Tab 0 does not probe; Tab 1 probes with forceRefresh == false;
            // clicking OutputRefreshCapabilitiesButton calls BeginCapabilitiesProbe() and probes with forceRefresh == true,
            // updating OutputFullCapabilityStatusText and unlocking Temporal FSR & XeSS.
            var probeCalls = new List<(bool ForceRefresh, CancellationToken Token)>();
            var firstProbeTcs = new TaskCompletionSource<EditorPreviewCapabilities>(TaskCreationOptions.RunContinuationsAsynchronously);
            var refreshProbeTcs = new TaskCompletionSource<EditorPreviewCapabilities>(TaskCreationOptions.RunContinuationsAsynchronously);

            var vm = new OutputSettingsViewModel(
                defaultQuality: EditorRenderEngineOptions.DefaultExportQuality(EditorModernRenderEngine.Instance));
            var dialog = new OutputSettingsWindow(vm, canExport: true, queryCapabilities: (forceRefresh, ct) =>
            {
                probeCalls.Add((forceRefresh, ct));
                return probeCalls.Count == 1 ? firstProbeTcs.Task : refreshProbeTcs.Task;
            });
            dialog.Show();
            try
            {
                Pump(dialog);
                Assert.Empty(probeCalls);
                Assert.False(vm.CapabilitiesReady);

                var tabs = dialog.FindControl<TabControl>("OutputTabs")!;
                tabs.SelectedIndex = 1;
                Pump(dialog);

                Assert.Single(probeCalls);
                Assert.False(probeCalls[0].ForceRefresh);
                var fullCapStatus = dialog.FindControl<TextBlock>("OutputFullCapabilityStatusText")!;
                var giCapStatus = dialog.FindControl<TextBlock>("OutputGiCapabilityStatusText")!;
                var refreshButton = dialog.FindControl<Button>("OutputRefreshCapabilitiesButton")!;
                Assert.Equal(EditorLocalization.Text("Mda.Text.OutputGi.Checking"), fullCapStatus.Text);
                Assert.Equal(EditorLocalization.Text("Mda.Text.OutputGi.Checking"), giCapStatus.Text);

                // First probe reports no FSR/XeSS.
                firstProbeTcs.SetResult(FullCapabilities(hardwareRt: false, softwareRt: true, spatialUpscaling: true, fsr: false, xess: false));
                await UntilAsync(() => vm.CapabilitiesReady);
                Pump(dialog);
                Assert.False(vm.IsFsrAvailable);
                Assert.False(vm.IsXeSsAvailable);
                Assert.True(refreshButton.IsEnabled);

                // Click Refresh -> BeginCapabilitiesProbe() + forceRefresh == true.
                Click(refreshButton);
                Pump(dialog);
                Assert.Equal(2, probeCalls.Count);
                Assert.True(probeCalls[1].ForceRefresh);
                Assert.False(vm.CapabilitiesReady);
                Assert.Equal(EditorLocalization.Text("Mda.Text.OutputGi.Checking"), fullCapStatus.Text);

                // Refresh completes with full capabilities -> unlocks FSR & XeSS.
                refreshProbeTcs.SetResult(FullCapabilities(hardwareRt: true, softwareRt: true, spatialUpscaling: true, fsr: true, xess: true));
                await UntilAsync(() => vm.CapabilitiesReady);
                Pump(dialog);
                Assert.True(vm.IsFsrAvailable);
                Assert.True(vm.IsXeSsAvailable);
                Assert.Equal(EditorLocalization.Text("Mda.Text.Output.CapabilitiesReadyFull"), fullCapStatus.Text);
                Assert.Equal(EditorLocalization.Text("Mda.Text.OutputGi.Ready"), giCapStatus.Text);

                var catList = dialog.FindControl<ListBox>("OutputQualityCategoryList")!;
                catList.SelectedIndex = 1;
                Pump(dialog);
                var temporalBox = dialog.FindControl<ComboBox>("OutputTemporalModeBox")!;
                var temporalQualityBox = dialog.FindControl<ComboBox>("OutputTemporalQualityBox")!;
                Assert.True(temporalQualityBox.SelectedIndex >= 0);

                temporalBox.SelectedIndex = 1; // FSR
                Pump(dialog);
                Assert.True(temporalQualityBox.SelectedIndex >= 0);
                Assert.NotNull(temporalQualityBox.SelectionBoxItem);
                Assert.True(vm.TryCreate(out var fsrDraft), vm.ValidationMessage);
                Assert.Equal(ViewTemporalUpscalingMode.Fsr, fsrDraft!.Request.Quality!.EffectiveTemporalUpscaling.Mode);

                temporalBox.SelectedIndex = 2; // XeSS
                Pump(dialog);
                Assert.True(temporalQualityBox.SelectedIndex >= 0);
                Assert.NotNull(temporalQualityBox.SelectionBoxItem);
                Assert.True(vm.TryCreate(out var xessDraft), vm.ValidationMessage);
                Assert.Equal(ViewTemporalUpscalingMode.XeSs, xessDraft!.Request.Quality!.EffectiveTemporalUpscaling.Mode);
            }
            finally
            {
                firstProbeTcs.TrySetCanceled();
                refreshProbeTcs.TrySetCanceled();
                dialog.Close();
                Dispatcher.UIThread.RunJobs();
            }

            // Part 2: NeedsCapabilitiesForApply gate awaits probe when Apply is clicked on Tab 0.
            int gateProbeCalls = 0;
            var gateProbeTcs = new TaskCompletionSource<EditorPreviewCapabilities>(TaskCreationOptions.RunContinuationsAsynchronously);
            var gatedVm = new OutputSettingsViewModel(
                defaultQuality: new ViewQualityOptions(
                    Antialiasing: FrameAntialiasing.Off,
                    SpatialSamples: 1,
                    Upscaling: new ViewUpscalingOptions { Mode = ViewUpscalingMode.Fsr1, QualityPreset = ViewFsr1QualityPreset.Quality }));
            Assert.True(gatedVm.NeedsCapabilitiesForApply);
            var gatedDialog = new OutputSettingsWindow(gatedVm, canExport: true, queryCapabilities: (forceRefresh, _) =>
            {
                gateProbeCalls++;
                Assert.False(forceRefresh);
                return gateProbeTcs.Task;
            });
            try
            {
                var gatedResult = gatedDialog.ShowDialog<OutputSettingsDraft?>(owner);
                Pump(gatedDialog);
                Assert.Equal(0, gateProbeCalls);

                Click(gatedDialog.FindControl<Button>("ApplyOutputSettingsButton")!);
                Pump(gatedDialog);
                Assert.Equal(1, gateProbeCalls);
                Assert.False(gatedResult.IsCompleted);

                gateProbeTcs.SetResult(FullCapabilities());
                await UntilAsync(() => gatedResult.IsCompleted);
                var appliedDraft = await gatedResult.WaitAsync(TimeSpan.FromSeconds(5), Token);
                Assert.NotNull(appliedDraft);
                Assert.Equal(ViewUpscalingMode.Fsr1, appliedDraft!.Request.Quality!.EffectiveUpscaling.Mode);
            }
            finally
            {
                gateProbeTcs.TrySetCanceled();
                gatedDialog.Close();
                Dispatcher.UIThread.RunJobs();
            }

            // Part 3: Closing dialog while refresh probe is in-flight cancels token and ignores late result.
            CancellationToken cancelProbeToken = default;
            var initialDone = Task.FromResult(FullCapabilities());
            var inFlightRefreshTcs = new TaskCompletionSource<EditorPreviewCapabilities>(TaskCreationOptions.RunContinuationsAsynchronously);
            int cancelCalls = 0;
            var cancelVm = new OutputSettingsViewModel();
            var cancelDialog = new OutputSettingsWindow(cancelVm, canExport: true, queryCapabilities: (_, ct) =>
            {
                cancelCalls++;
                if (cancelCalls == 1) return initialDone;
                cancelProbeToken = ct;
                return inFlightRefreshTcs.Task;
            });
            cancelDialog.Show();
            try
            {
                Pump(cancelDialog);
                cancelDialog.FindControl<TabControl>("OutputTabs")!.SelectedIndex = 1;
                await UntilAsync(() => cancelVm.CapabilitiesReady);
                Pump(cancelDialog);

                Click(cancelDialog.FindControl<Button>("OutputRefreshCapabilitiesButton")!);
                Pump(cancelDialog);
                Assert.Equal(2, cancelCalls);
                Assert.False(cancelVm.CapabilitiesReady);

                cancelDialog.Close();
                Dispatcher.UIThread.RunJobs();
                Assert.True(cancelProbeToken.IsCancellationRequested);

                inFlightRefreshTcs.SetResult(FullCapabilities());
                await Task.Delay(50, Token);
                Dispatcher.UIThread.RunJobs();
                Assert.False(cancelVm.CapabilitiesReady);
            }
            finally
            {
                inFlightRefreshTcs.TrySetCanceled();
                cancelDialog.Close();
                Dispatcher.UIThread.RunJobs();
            }

            return true;
        }
        finally
        {
            foreach (var child in owner.OwnedWindows.ToArray()) child.Close(null);
            owner.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }, timeoutSeconds: 25);

    // =========================================================================
    // 10. Classic Engine Mode, 3-Locale Live Switching & Dark/Light Skia Render
    // =========================================================================

    [Fact]
    public async Task ClassicModeThreeLocalesAndDarkLightSkiaRenderAcrossAllCategories() => await RunInSession(() =>
    {
        string langBefore = EditorLocalization.CurrentLanguage;
        try
        {
            // Part 1: Classic engine mode performs zero capability probes, hides support controls & CaptureMemory,
            // disables modern/preset controls, renders cleanly, and applies without probing.
            var classicOwner = new Window();
            classicOwner.Show();
            try
            {
                int classicProbeCalls = 0;
                var classicVm = new OutputSettingsViewModel(
                    current: null, currentFrame: 0, lastKeyframe: 0, hasPaletteReceiver: false,
                    defaultQuality: new ViewQualityOptions(Antialiasing: FrameAntialiasing.Off, SpatialSamples: 1, SurfaceOrder: SurfaceDrawOrder.Original),
                    supportsCaptureMemory: false, pluginService: null,
                    getPreviewQuality: () => ViewQualityPresets.Create(BuiltInPreviewPresetKind.High));
                var classicDialog = new OutputSettingsWindow(classicVm, canExport: true,
                    queryCapabilities: (_, _) =>
                    {
                        classicProbeCalls++;
                        return Task.FromResult(FullCapabilities());
                    });
                var classicResult = classicDialog.ShowDialog<OutputSettingsDraft?>(classicOwner);
                Pump(classicDialog);
                classicDialog.FindControl<TabControl>("OutputTabs")!.SelectedIndex = 1;
                Pump(classicDialog);

                Assert.Equal(0, classicProbeCalls);
                Assert.True(classicDialog.FindControl<Border>("OutputClassicNoticeBanner")!.IsVisible);
                Assert.False(classicDialog.FindControl<ComboBox>("OutputCaptureMemoryBox")!.IsEffectivelyVisible);
                Assert.False(classicDialog.FindControl<TextBlock>("OutputFullCapabilityStatusText")!.IsEffectivelyVisible);
                Assert.False(classicDialog.FindControl<TextBlock>("OutputGiCapabilityStatusText")!.IsEffectivelyVisible);
                Assert.False(classicDialog.FindControl<Button>("OutputRefreshCapabilitiesButton")!.IsEffectivelyVisible);
                Assert.False(classicDialog.FindControl<ComboBox>("OutputCustomPresetBox")!.IsEnabled);
                Assert.False(classicDialog.FindControl<Button>("OutputPresetPerformanceButton")!.IsEnabled);
                Assert.False(classicDialog.FindControl<Button>("OutputPresetBalancedButton")!.IsEnabled);
                Assert.False(classicDialog.FindControl<Button>("OutputPresetHighButton")!.IsEnabled);
                Assert.False(classicDialog.FindControl<Button>("OutputPresetUltraRayTracedButton")!.IsEnabled);
                Assert.False(classicDialog.FindControl<Button>("OutputLoadFromPreviewButton")!.IsEnabled);

                var classicCatList = classicDialog.FindControl<ListBox>("OutputQualityCategoryList")!;
                classicCatList.SelectedIndex = 1;
                Pump(classicDialog);
                Assert.False(classicDialog.FindControl<ComboBox>("AntialiasingBox")!.IsEnabled);
                Assert.False(classicDialog.FindControl<ComboBox>("SpatialSamplesBox")!.IsEnabled);
                Assert.False(classicDialog.FindControl<EditorNumericUpDown>("OutputRenderScaleBox")!.IsEnabled);

                classicCatList.SelectedIndex = 2;
                Pump(classicDialog);
                Assert.False(classicDialog.FindControl<ComboBox>("OutputShadowResolutionBox")!.IsEnabled);
                Assert.False(classicDialog.FindControl<CheckBox>("OutputSsaoEnabledBox")!.IsEnabled);

                classicCatList.SelectedIndex = 3;
                Pump(classicDialog);
                Assert.False(classicDialog.FindControl<ComboBox>("OutputPipelineModeBox")!.IsEnabled);
                Assert.False(classicDialog.FindControl<ComboBox>("OutputGiModeBox")!.IsEnabled);

                classicCatList.SelectedIndex = 4;
                Pump(classicDialog);
                Assert.False(classicDialog.FindControl<CheckBox>("DiffusionBox")!.IsEnabled);
                Assert.False(classicDialog.FindControl<CheckBox>("OutputBloomBox")!.IsEnabled);
                Assert.False(classicDialog.FindControl<CheckBox>("OutputAutoEmissiveBox")!.IsEnabled);

                AssertSkiaRenderSucceeds(classicDialog);

                Click(classicDialog.FindControl<Button>("ApplyOutputSettingsButton")!);
                Pump(classicDialog);
                Assert.True(classicResult.IsCompletedSuccessfully, classicVm.ValidationMessage);
                Assert.NotNull(classicResult.Result);
                Assert.Equal(0, classicProbeCalls);
            }
            finally
            {
                foreach (var child in classicOwner.OwnedWindows.ToArray()) child.Close(null);
                classicOwner.Close();
                Dispatcher.UIThread.RunJobs();
            }

            // Part 2: Live 3-locale switching + Dark/Light Skia RenderTargetBitmap across all 5 categories.
            var vm = new OutputSettingsViewModel(
                current: null, currentFrame: 12, lastKeyframe: 120, hasPaletteReceiver: true,
                defaultQuality: EditorRenderEngineOptions.DefaultExportQuality(EditorModernRenderEngine.Instance),
                supportsCaptureMemory: true, pluginService: null,
                audioSummary: new EditorSceneAudioSummary(1, "theme.wav"),
                runtimeInfo: new EditorPreviewRuntimeInfo("Render GPU", false, 1920, 1080, LocalVideoMemoryBudgetBytes: 4096UL * 1024 * 1024),
                getPreviewQuality: () => ViewQualityPresets.Create(BuiltInPreviewPresetKind.High));
            var dialog = new OutputSettingsWindow(vm, canExport: true,
                queryCapabilities: (_, _) => Task.FromResult(FullCapabilities()));
            dialog.Show();
            try
            {
                Pump(dialog);
                var tabs = dialog.FindControl<TabControl>("OutputTabs")!;
                var catList = dialog.FindControl<ListBox>("OutputQualityCategoryList")!;
                var resPresetBox = dialog.FindControl<ComboBox>("ResolutionPresetBox")!;
                var fpsPresetBox = dialog.FindControl<ComboBox>("FrameRatePresetBox")!;
                var aaBox = dialog.FindControl<ComboBox>("AntialiasingBox")!;
                var shadowResBox = dialog.FindControl<ComboBox>("OutputShadowResolutionBox")!;
                var toneMappingBox = dialog.FindControl<ComboBox>("OutputV2ToneMappingBox")!;

                // Establish non-default selections across tabs and categories before live locale switches.
                resPresetBox.SelectedIndex = 3; // 4K
                fpsPresetBox.SelectedIndex = 2; // 60 fps
                tabs.SelectedIndex = 1;
                Pump(dialog);
                catList.SelectedIndex = 1;
                Pump(dialog);
                aaBox.SelectedIndex = 2; // SMAA
                catList.SelectedIndex = 2;
                Pump(dialog);
                shadowResBox.SelectedIndex = 4; // 4096
                catList.SelectedIndex = 3;
                Pump(dialog);
                toneMappingBox.SelectedIndex = 2; // AgX
                Pump(dialog);

                var loadFromPreviewLabels = new Dictionary<string, string>(StringComparer.Ordinal);
                var cat1Labels = new Dictionary<string, string>(StringComparer.Ordinal);
                string[] languages = ["en", "ja", "zh-CN"];
                foreach (string lang in languages)
                {
                    EditorLocalization.SetLanguage(lang);
                    Pump(dialog);

                    // Selected category and ComboBox indices survive live locale switches.
                    Assert.Equal(3, catList.SelectedIndex);
                    Assert.Equal(3, vm.SelectedQualityCategoryIndex);
                    Assert.Equal(3, resPresetBox.SelectedIndex);
                    Assert.Equal(2, fpsPresetBox.SelectedIndex);
                    Assert.Equal(2, aaBox.SelectedIndex);
                    Assert.Equal(4, shadowResBox.SelectedIndex);
                    Assert.Equal(2, toneMappingBox.SelectedIndex);

                    foreach (var category in vm.QualityCategories)
                        AssertLocalizedTextClean(category.Label, $"{lang}:category");

                    string? loadLabel = GetButtonText(dialog.FindControl<Button>("OutputLoadFromPreviewButton")!);
                    AssertLocalizedTextClean(loadLabel, $"{lang}:OutputLoadFromPreviewButton");
                    AssertLocalizedTextClean(GetButtonText(dialog.FindControl<Button>("OutputPresetPerformanceButton")!), $"{lang}:Perf");
                    AssertLocalizedTextClean(GetButtonText(dialog.FindControl<Button>("OutputPresetBalancedButton")!), $"{lang}:Bal");
                    AssertLocalizedTextClean(GetButtonText(dialog.FindControl<Button>("OutputPresetHighButton")!), $"{lang}:High");
                    AssertLocalizedTextClean(GetButtonText(dialog.FindControl<Button>("OutputPresetUltraRayTracedButton")!), $"{lang}:Ultra");
                    AssertLocalizedTextClean(GetButtonText(dialog.FindControl<Button>("FrameRangeFullButton")!), $"{lang}:RangeFull");
                    AssertLocalizedTextClean(GetButtonText(dialog.FindControl<Button>("FrameRangeCurrentButton")!), $"{lang}:RangeCurrent");
                    AssertLocalizedTextClean(dialog.FindControl<TextBlock>("OutputLoadTierText")!.Text, $"{lang}:LoadTier");
                    AssertLocalizedTextClean(dialog.FindControl<TextBlock>("EstimateVramText")!.Text, $"{lang}:EstimateVram");
                    AssertLocalizedTextClean(dialog.FindControl<TextBlock>("OutputOverviewSummaryText")!.Text, $"{lang}:OverviewSummary");

                    loadFromPreviewLabels[lang] = loadLabel!;
                    cat1Labels[lang] = vm.QualityCategories[1].Label;
                }

                Assert.NotEqual(loadFromPreviewLabels["en"], loadFromPreviewLabels["zh-CN"]);
                Assert.NotEqual(loadFromPreviewLabels["en"], loadFromPreviewLabels["ja"]);
                Assert.NotEqual(cat1Labels["en"], cat1Labels["zh-CN"]);
                Assert.NotEqual(cat1Labels["en"], cat1Labels["ja"]);

                // Dark & Light theme switching + real Skia RenderTargetBitmap across Tab 0 and all 5 Quality categories.
                ThemeVariant[] themes = [ThemeVariant.Dark, ThemeVariant.Light];
                foreach (var theme in themes)
                {
                    dialog.RequestedThemeVariant = theme;
                    tabs.SelectedIndex = 0;
                    AssertSkiaRenderSucceeds(dialog);

                    tabs.SelectedIndex = 1;
                    for (int cat = 0; cat < 5; cat++)
                    {
                        catList.SelectedIndex = cat;
                        AssertSkiaRenderSucceeds(dialog);
                    }
                }
            }
            finally
            {
                dialog.Close();
                Dispatcher.UIThread.RunJobs();
            }

            return true;
        }
        finally
        {
            EditorLocalization.SetLanguage(langBefore);
        }
    }, timeoutSeconds: 30);

    // =========================================================================
    // 11. Critic P1 #2: Dimension-Change Re-Probe & Preview Cache Isolation
    // =========================================================================

    [Fact]
    public async Task OutputCapabilitiesReprobeOnDimensionChangeAndIsolateFromPreviewCache() => await RunInSessionAsync(async () =>
    {
        // Part A: Changing Width/Height on Tab 0 does NOT probe while on Tab 0,
        // re-probes on returning to Tab 1, and triggers a fresh probe on Apply when NeedsCapabilitiesForApply == true.
        var owner = new Window();
        owner.Show();
        try
        {
            var probes = new List<(bool ForceRefresh, decimal? Width, decimal? Height)>();
            var vm = new OutputSettingsViewModel(
                defaultQuality: EditorRenderEngineOptions.DefaultExportQuality(EditorModernRenderEngine.Instance));
            var dialog = new OutputSettingsWindow(vm, canExport: true, queryCapabilities: (forceRefresh, _) =>
            {
                probes.Add((forceRefresh, vm.Width, vm.Height));
                return Task.FromResult(FullCapabilities());
            });
            var result = dialog.ShowDialog<OutputSettingsDraft?>(owner);
            Pump(dialog);

            var tabs = dialog.FindControl<TabControl>("OutputTabs")!;
            var widthBox = dialog.FindControl<EditorNumericUpDown>("OutputWidthBox")!;
            var heightBox = dialog.FindControl<EditorNumericUpDown>("OutputHeightBox")!;

            Assert.Empty(probes);

            // 1. First Tab 1 visit probes at 1920x1080.
            tabs.SelectedIndex = 1;
            await UntilAsync(() => vm.CapabilitiesReady);
            Pump(dialog);
            Assert.Single(probes);
            Assert.Equal((false, 1920m, 1080m), probes[0]);

            // 2. Return to Tab 0 and change to 3840x2160 -> 0 probes fire while on Tab 0.
            tabs.SelectedIndex = 0;
            Pump(dialog);
            SetNumeric(widthBox, 3840m);
            SetNumeric(heightBox, 2160m);
            Pump(dialog);
            Assert.Single(probes);

            // 3. Return to Tab 1 -> probe #2 fires with forceRefresh == false at 3840x2160.
            tabs.SelectedIndex = 1;
            await UntilAsync(() => vm.CapabilitiesReady);
            Pump(dialog);
            Assert.Equal(2, probes.Count);
            Assert.Equal((false, 3840m, 2160m), probes[1]);

            // 4. Enable capability-dependent FSR1, return to Tab 0, change to 2560x1440,
            //    verify 0 probes on Tab 0, then clicking Apply triggers a fresh probe for 2560x1440.
            vm.UpscalingIndex = 1; // FSR1
            tabs.SelectedIndex = 0;
            Pump(dialog);
            SetNumeric(widthBox, 2560m);
            SetNumeric(heightBox, 1440m);
            Pump(dialog);
            Assert.Equal(2, probes.Count);

            Click(dialog.FindControl<Button>("ApplyOutputSettingsButton")!);
            await UntilAsync(() => result.IsCompleted);
            var applied = await result.WaitAsync(TimeSpan.FromSeconds(5), Token);
            Assert.NotNull(applied);
            Assert.Equal(3, probes.Count);
            Assert.Equal((false, 2560m, 1440m), probes[2]);
            Assert.Equal((2560, 1440), (applied!.Request.Plan.Width, applied.Request.Plan.Height));
        }
        finally
        {
            foreach (var child in owner.OwnedWindows.ToArray()) child.Close(null);
            owner.Close();
            Dispatcher.UIThread.RunJobs();
        }

        // Part B: Headless EditorWindow.OpenOutputSettings isolates 1920x1080 export capabilities
        // from a 640x360 preview cache snapshot (e.g. XeSS unavailable at 640x360, available at 1920x1080).
        EditorWindow? editorWindow = null;
        using var shell = new EditorShellViewModel();
        try
        {
            EditorPreviewCapabilities.ClearCapabilityCache();
            var queriedSizes = new List<(int Width, int Height, bool ForceRefresh)>();
            editorWindow = new EditorWindow(persistPreferences: false)
            {
                Width = 960,
                Height = 600,
                PreviewCapabilitiesQueryOverride = (runtime, forceRefresh, _) =>
                {
                    queriedSizes.Add((runtime.Width, runtime.Height, forceRefresh));
                    bool xessReady = runtime.Width >= 1000;
                    return Task.FromResult(FullCapabilities(
                        xess: xessReady,
                        adapterName: runtime.AdapterName ?? "Headless-Mock-GPU"));
                }
            };
            var viewport = editorWindow.FindControl<EditorViewportHost>("SceneViewport")!;
            viewport.IsSuspended = true;
            viewport.Width = 640;
            viewport.Height = 360;
            editorWindow.DataContext = shell;
            editorWindow.Show();
            Pump(editorWindow);

            // 1. Open Preview Settings at 640x360 -> caches 640x360 (XeSS unavailable).
            Click(editorWindow.FindControl<Button>("ViewportQualityButton")!);
            var previewDialog = await WaitForOwnedDialogAsync<EditorPreviewSettingsWindow>(editorWindow);
            try
            {
                await UntilAsync(() => previewDialog.ViewModel.CapabilitiesReady);
                Assert.Single(queriedSizes);
                Assert.Equal((640, 360, false), queriedSizes[0]);
            }
            finally
            {
                previewDialog.Close();
                await UntilAsync(() => !editorWindow.OwnedWindows.Contains(previewDialog));
            }

            // 2. Open Output Settings (default 1920x1080) -> must NOT seed CapabilitiesReady from 640x360 preview cache.
            Click(editorWindow.FindControl<Button>("OutputSettingsButton")!);
            var outputDialog = await WaitForOwnedDialogAsync<OutputSettingsWindow>(editorWindow);
            try
            {
                Pump(outputDialog);
                Assert.Equal(1920m, outputDialog.ViewModel.Width);
                Assert.Equal(1080m, outputDialog.ViewModel.Height);
                Assert.False(outputDialog.ViewModel.CapabilitiesReady);
                Assert.Single(queriedSizes); // Still only the 640x360 preview probe while on Tab 0.

                // Switching to Tab 1 lazily probes 1920x1080 and gets XeSS available.
                outputDialog.FindControl<TabControl>("OutputTabs")!.SelectedIndex = 1;
                await UntilAsync(() => outputDialog.ViewModel.CapabilitiesReady);
                Pump(outputDialog);
                Assert.Equal(2, queriedSizes.Count);
                Assert.Equal((1920, 1080, false), queriedSizes[1]);
                Assert.True(outputDialog.ViewModel.IsXeSsAvailable);
            }
            finally
            {
                outputDialog.Close();
                await UntilAsync(() => !editorWindow.OwnedWindows.Contains(outputDialog));
            }
        }
        finally
        {
            if (editorWindow is not null)
            {
                foreach (var child in editorWindow.OwnedWindows.ToArray()) child.Close();
                editorWindow.DataContext = null;
                editorWindow.Close();
                Dispatcher.UIThread.RunJobs();
            }
            EditorPreviewCapabilities.ClearCapabilityCache();
        }

        return true;
    }, timeoutSeconds: 30);

    // =========================================================================
    // Test Doubles for Offline Export Service Verification (No D3D12 Required)
    // =========================================================================

    private sealed class AudioTestRecordingEngine : IEditorRenderEngine
    {
        private readonly AudioTestRecordingBinding binding;

        internal AudioTestRecordingEngine() => binding = new AudioTestRecordingBinding(this);

        public string Id => "test.audio-toggle-engine";
        public IEditorProjectPersistence Persistence => new EditorModernProjectPersistence(this);
        public IEditorRenderBinding EmptyBinding => throw new InvalidOperationException("Export must bind the project.");
        public IEditorRenderBinding Bind(EditorProjectWorkspace workspace) => binding;
    }

    private sealed class AudioTestRecordingBinding(AudioTestRecordingEngine owner) : IEditorRenderBinding
    {
        public IEditorRenderEngine Engine => owner;
        public IEditorViewportRenderer CreatePreview(nint window, ViewRenderRequest request)
            => throw new InvalidOperationException("Export cannot borrow a preview renderer.");
        public ExportRequest PrepareExport(ExportRequest request) => request;
        public IViewRenderer CreateCapture(ViewRenderRequest request, Vector4 background) => new AudioTestRecordingRenderer();
    }

    private sealed class AudioTestRecordingRenderer : IViewRenderer
    {
        public ViewRendererCapabilities Capabilities => new("test.audio-toggle-engine", 4096, 4096, true, false);
        public ValueTask<FrameBufferLease> CaptureAsync(OfflineFrame frame, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte[] pixels = new byte[frame.Width * frame.Height * 4];
            return ValueTask.FromResult(new FrameBufferLease(frame.Width, frame.Height, frame.Width * 4, pixels, static () => { }));
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class InMemoryVideoSinkProvider : IPluginExportSinkProvider
    {
        public int FramesWritten { get; private set; }
        public int CompleteCalls { get; private set; }

        public ExportSinkMetadata Metadata { get; } = new(
            SinkId: "test.in-memory-video-sink",
            DisplayName: new LocalizedText("InMemoryTestSink"),
            FileExtension: ".mp4",
            SupportsAudio: true);

        public IPluginExportSink CreateSink(ExportSinkCreateContext context) => new Sink(this);

        private sealed class Sink(InMemoryVideoSinkProvider owner) : IPluginExportSink
        {
            public Task BeginAsync(ExportSinkBeginContext context, CancellationToken cancellationToken = default) => Task.CompletedTask;
            public Task WriteFrameAsync(ExportSinkFrame frame, CancellationToken cancellationToken = default)
            {
                owner.FramesWritten++;
                return Task.CompletedTask;
            }
            public Task CompleteAsync(CancellationToken cancellationToken = default)
            {
                owner.CompleteCalls++;
                return Task.CompletedTask;
            }
            public Task AbortAsync(Exception? error, CancellationToken cancellationToken = default) => Task.CompletedTask;
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
