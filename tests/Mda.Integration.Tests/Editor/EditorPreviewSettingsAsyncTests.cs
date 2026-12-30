// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Mda.App;
using Yukiori.Core;
using Yukiori.Rendering.D3D12;
using Yukiori.ViewOutput;
using Xunit;

namespace Mda.Integration.Tests;

[Collection(QualityLoadingCollection.Name)]
public sealed class EditorPreviewSettingsAsyncTests : IAsyncDisposable
{
    private readonly HeadlessUnitTestSession session = HeadlessTestHost.Start(QualityLoadingAppBuilder.BuildAvaloniaApp);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("direct", false)]
    [InlineData("locked", true)]
    [InlineData("locked", false)]
    [InlineData("invalid", true)]
    [InlineData("missing", false)]
    [InlineData("valid", true)]
    public async Task ImplicitPreferenceChangesRespectTheInitialRead(string state, bool theme)
    {
        if (state is "locked" or "direct" && !OperatingSystem.IsWindows())
        {
            Assert.Skip("Requires Windows file sharing semantics.");
            return;
        }

        await session.Dispatch(async () =>
        {
            Mda.Testing.EditorTestHost.RequireWorkerDirectory(
                Environment.GetEnvironmentVariable("ModernCacheRoot"), EditorPreferences.DirectoryPath);
            string path = EditorPreferences.DefaultPath;
            byte[]? previous = File.Exists(path) ? File.ReadAllBytes(path) : null;
            string language = EditorLocalization.CurrentLanguage;
            var custom = new EditorPreferences
            {
                InvertCameraZoom = true,
                RecoveryDirectory = Path.Combine(EditorPreferences.DirectoryPath, "custom"),
                RecoverySearchDirectories = [Path.Combine(EditorPreferences.DirectoryPath, "earlier")]
            };
            using var shell = new EditorShellViewModel();
            EditorWindow? window = null;
            try
            {
                custom.Save();
                if (state == "missing") File.Delete(path);
                if (state == "invalid") File.WriteAllText(path, "{");
                byte[]? original = File.Exists(path) ? File.ReadAllBytes(path) : null;
                bool failed = state is "locked" or "invalid" or "direct";
                (EditorPreferences Preferences, bool ReadFailed) loaded;
                using (var blocker = state is "locked" or "direct" ? File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None) : null)
                {
                    _ = EditorPreferences.Load(out var diagnostic);
                    Assert.Equal(failed, diagnostic is not null);
                    loaded = await Task.Run(EditorPreferences.LoadForEditor, Token);
                    Assert.Equal(failed, loaded.ReadFailed);
                    if (failed) Assert.Equal(new EditorPreferences(), loaded.Preferences);
                    if (state == "direct") window = new EditorWindow(true);
                }

                window ??= new EditorWindow(true, loaded);
                window.DataContext = shell;
                var viewport = window.FindControl<EditorViewportHost>("SceneViewport")!;
                viewport.IsVisible = false;
                viewport.IsSuspended = true;
                window.Show();
                if (theme) shell.SelectedThemeIndex = 1;
                else shell.ShowWorldGuides = false;
                Assert.Equal(theme ? 1 : 0, shell.SelectedThemeIndex);
                Assert.Equal(theme, shell.ShowWorldGuides);

                if (failed)
                {
                    Assert.Equal(original, File.ReadAllBytes(path));
                    async Task<EditorPreferencesWindow> OpenSettings()
                    {
                        window.FindControl<Button>("SettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        await UntilAsync(() => window.OwnedWindows.OfType<EditorPreferencesWindow>().Any());
                        return Assert.Single(window.OwnedWindows.OfType<EditorPreferencesWindow>());
                    }

                    var dialog = await OpenSettings();
                    dialog.Close();
                    await UntilAsync(() => !window.OwnedWindows.Contains(dialog));
                    shell.ShowWorldGuides = !shell.ShowWorldGuides;
                    Assert.Equal(original, File.ReadAllBytes(path));

                    if (state == "direct")
                    {
                        var rejected = await OpenSettings();
                        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                        {
                            rejected.FindControl<Button>("ApplyPreferencesButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            await UntilAsync(() => window.OwnedWindows.Any(child => child is not EditorPreferencesWindow));
                            Assert.Single(window.OwnedWindows).Close();
                        }
                        shell.SelectedThemeIndex = 1;
                        Assert.Equal(original, File.ReadAllBytes(path));
                    }

                    var apply = await OpenSettings();
                    apply.FindControl<TextBox>("RecoveryDirectoryBox")!.Text = custom.RecoveryDirectory;
                    apply.FindControl<Button>("ApplyPreferencesButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await UntilAsync(() => !window.OwnedWindows.Contains(apply));
                    Assert.NotEqual(original, File.ReadAllBytes(path));
                    shell.ShowWorldGuides = !shell.ShowWorldGuides;
                }

                var saved = EditorPreferences.Load(out var error);
                Assert.Null(error);
                Assert.Equal(shell.SelectedThemeIndex, saved.ThemeIndex);
                Assert.Equal(shell.ShowWorldGuides, saved.ShowWorldGuides);
                if (failed) Assert.Equal(custom.RecoveryDirectory, saved.RecoveryDirectory);
                if (state == "valid")
                {
                    Assert.True(saved.InvertCameraZoom);
                    Assert.Equal(custom.RecoveryDirectory, saved.RecoveryDirectory);
                    Assert.Equal(custom.RecoverySearchDirectories.ToArray(), saved.RecoverySearchDirectories.ToArray());
                }
            }
            finally
            {
                if (window is not null)
                {
                    foreach (var child in window.OwnedWindows.ToArray()) child.Close();
                    window.DataContext = null;
                    window.Close();
                }
                EditorLocalization.SetLanguage(language);
                if (previous is null) File.Delete(path);
                else File.WriteAllBytes(path, previous);
            }
            return true;
        }, Token);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReadOnlyPreferenceReportsFailureAndAllowsTheNextChange(bool theme)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("This test requires Windows read-only file replacement semantics.");
            return;
        }

        await session.Dispatch(() =>
        {
            Mda.Testing.EditorTestHost.RequireWorkerDirectory(
                Environment.GetEnvironmentVariable("ModernCacheRoot"), EditorPreferences.DirectoryPath);
            string path = EditorPreferences.DefaultPath;
            byte[]? previous = File.Exists(path) ? File.ReadAllBytes(path) : null;
            using var shell = new EditorShellViewModel();
            var preferences = new EditorPreferences();
            var window = new EditorWindow(true, preferences) { DataContext = shell };
            var viewport = window.FindControl<EditorViewportHost>("SceneViewport")!;
            viewport.IsSuspended = true;
            viewport.IsVisible = false;
            try
            {
                window.Show();
                preferences.Save();
                var original = File.ReadAllBytes(path);
                var attributes = File.GetAttributes(path);
                void Toggle()
                {
                    if (theme) shell.SelectedThemeIndex = 1 - shell.SelectedThemeIndex;
                    else shell.ShowWorldGuides = !shell.ShowWorldGuides;
                }

                File.SetAttributes(path, attributes | FileAttributes.ReadOnly);
                try { Toggle(); }
                finally { File.SetAttributes(path, attributes); }

                Assert.Equal(original, File.ReadAllBytes(path));
                Assert.Equal(EditorActivityState.Failed, shell.ActivityState);
                Assert.Contains(nameof(UnauthorizedAccessException), shell.ActivityDetails);
                Toggle();
                Toggle();
                var loaded = EditorPreferences.Load();
                Assert.Equal(shell.SelectedThemeIndex, loaded.ThemeIndex);
                Assert.Equal(shell.ShowWorldGuides, loaded.ShowWorldGuides);
                Assert.NotEqual(original, File.ReadAllBytes(path));
            }
            finally
            {
                window.DataContext = null;
                window.Close();
                if (previous is null) File.Delete(path);
                else File.WriteAllBytes(path, previous);
            }
            return true;
        }, Token);
    }

    [Fact]
    public async Task OpensImmediatelyWhileProbingAndAppliesNonCapabilityChangesWithoutWaiting() => await session.Dispatch(() =>
    {
        var gate = new TaskCompletionSource<EditorPreviewCapabilities>(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = new EditorPreviewSettingsViewModel(EditorPreferences.DefaultPreviewQuality, capabilities: null, runtime: null, capabilitiesPending: true);
        var dialog = new EditorPreviewSettingsWindow(vm, (_, _) => gate.Task);
        object? closedResult = null;
        dialog.Closed += (_, _) => closedResult = true;
        bool applyClicked = false;

        dialog.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.True(vm.IsProbingCapabilities);
            Assert.False(vm.CapabilitiesReady);
            Assert.False(vm.NeedsCapabilitiesForApply);
            Assert.True(dialog.FindControl<TextBlock>("PreviewCapabilityProbingNotice")!.IsVisible);

            vm.SurfaceOrderIndex = 1;
            vm.DiffusionEnabled = !vm.DiffusionEnabled;
            Assert.False(vm.NeedsCapabilitiesForApply);
            Assert.True(vm.TryCreate(out var immediate), vm.ValidationMessage);
            Assert.Equal(SurfaceDrawOrder.Original, immediate!.SurfaceOrder);

            var apply = dialog.FindControl<Button>("ApplyPreviewSettingsButton")!;
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            applyClicked = closedResult is true;
            Assert.True(applyClicked);
        }
        finally
        {
            gate.TrySetCanceled();
            dialog.Close();
            Dispatcher.UIThread.RunJobs();
        }
        return true;
    }, Token).WaitAsync(TimeSpan.FromSeconds(15), Token);

    [Fact]
    public async Task BackgroundProbeAndRefreshPopulateCapabilitiesWhilePreservingEdits() => await session.Dispatch(async () =>
    {
        var initialGate = new TaskCompletionSource<EditorPreviewCapabilities>(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshGate = new TaskCompletionSource<EditorPreviewCapabilities>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new List<bool>();
        var vm = new EditorPreviewSettingsViewModel(EditorPreferences.DefaultPreviewQuality, capabilities: null, runtime: null, capabilitiesPending: true);
        var dialog = new EditorPreviewSettingsWindow(vm, (forceRefresh, _) =>
        {
            calls.Add(forceRefresh);
            return calls.Count == 1 ? initialGate.Task : refreshGate.Task;
        });

        dialog.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.Equal([false], calls);
            var refreshButton = dialog.FindControl<Button>("RefreshCapabilitiesButton")!;
            Assert.False(refreshButton.IsEnabled);

            bool editedDiffusion = !vm.DiffusionEnabled;
            vm.DiffusionEnabled = editedDiffusion;
            vm.SurfaceOrderIndex = 1;

            initialGate.SetResult(new EditorPreviewCapabilities(
                Gi: new(true, 65, true, true, true),
                SpatialUpscalingAvailable: true,
                FsrStatus: ViewFsrRuntimeStatus.ContextCreated));

            await UntilAsync(() => vm.CapabilitiesReady);
            Assert.True(refreshButton.IsEnabled);
            Assert.Equal(editedDiffusion, vm.DiffusionEnabled);
            Assert.Equal(1, vm.SurfaceOrderIndex);
            Assert.True(vm.GiModes.Count >= 3);
            Assert.Contains(vm.TemporalModes, mode => mode.Contains("FSR", StringComparison.Ordinal));

            refreshButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal([false, true], calls);
            Assert.True(vm.IsProbingCapabilities);
            Assert.False(refreshButton.IsEnabled);

            refreshGate.SetResult(new EditorPreviewCapabilities(
                Gi: new(true, 65, true, true, false),
                SpatialUpscalingAvailable: true));

            await UntilAsync(() => vm.CapabilitiesReady);
            Assert.True(refreshButton.IsEnabled);
            Assert.Equal(2, vm.GiModes.Count);
        }
        finally
        {
            initialGate.TrySetCanceled();
            refreshGate.TrySetCanceled();
            dialog.Close();
            Dispatcher.UIThread.RunJobs();
        }
        return true;
    }, Token).WaitAsync(TimeSpan.FromSeconds(15), Token);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ObservedCapabilityFailureSurvivesClosingPreviewAndReachesOutput(bool faultedTask) => await session.Dispatch(async () =>
    {
        var adapter = $"probe-fixture-{Guid.NewGuid():N}";
        var runtime = new EditorPreviewRuntimeInfo(adapter, false, 96, 64);
        var paths = EditorOptionalRuntimePaths.Resolve();
        Assert.False(EditorPreviewCapabilities.TryGetCached(paths, adapter, out _));
        var quality = EditorPreferences.DefaultPreviewQuality with { Antialiasing = FrameAntialiasing.Taa };
        var vm = new EditorPreviewSettingsViewModel(quality, runtime: runtime,
            capabilitiesPending: true, hasPhysicalStageMaterial: true);
        var dialog = new EditorPreviewSettingsWindow(vm, (_, _) => faultedTask
            ? Task.FromException<EditorPreviewCapabilities>(new InvalidOperationException("Probe fixture failure"))
            : Task.FromResult(new EditorPreviewCapabilities { DeviceUnavailableReason = "Probe fixture failure" }));
        dialog.Show();
        try
        {
            await UntilAsync(() => vm.CapabilitiesReady);
            Assert.True(vm.HasPhysicalStageConflict);
            Assert.False(vm.CanResolvePhysicalStageConflict);
        }
        finally
        {
            dialog.Close();
            Dispatcher.UIThread.RunJobs();
        }

        Assert.True(EditorPreviewCapabilities.TryGetCached(paths, adapter, out var observed));
        Assert.NotNull(observed?.DeviceUnavailableReason);
        Assert.Equal(EditorCapabilityAvailability.Unavailable, observed!.PathTracingSoftwareAvailability);
        var output = new OutputSettingsViewModel(null, 0, 0, false, quality, true, null,
            hasPhysicalStageMaterial: true);
        output.ApplyGiCapabilities(observed);
        Assert.True(output.GiCapabilitiesReady);
        Assert.True(output.HasPhysicalStageConflict);
        Assert.False(output.CanResolvePhysicalStageConflict);
        return true;
    }, Token).WaitAsync(TimeSpan.FromSeconds(15), Token);

    [Fact]
    public async Task ClosingBeforeProbeCompletionDoesNotPublishANewCapabilityState() => await session.Dispatch(async () =>
    {
        var adapter = $"probe-fixture-{Guid.NewGuid():N}";
        var runtime = new EditorPreviewRuntimeInfo(adapter, false, 96, 64);
        var gate = new TaskCompletionSource<EditorPreviewCapabilities>(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = new EditorPreviewSettingsViewModel(EditorPreferences.DefaultPreviewQuality,
            runtime: runtime, capabilitiesPending: true);
        var dialog = new EditorPreviewSettingsWindow(vm, (_, _) => gate.Task);
        dialog.Show();
        Dispatcher.UIThread.RunJobs();
        dialog.Close();
        gate.SetResult(new EditorPreviewCapabilities { DeviceUnavailableReason = "Late stale failure" });
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.False(EditorPreviewCapabilities.TryGetCached(EditorOptionalRuntimePaths.Resolve(), adapter, out _));
        Assert.Equal(EditorCapabilityAvailability.Unknown, new EditorPreviewCapabilities().PathTracingSoftwareAvailability);
        Assert.Equal(EditorCapabilityAvailability.Available,
            new EditorPreviewCapabilities(Gi: new(true, 65, true, true, false)).PathTracingSoftwareAvailability);
        return true;
    }, Token).WaitAsync(TimeSpan.FromSeconds(15), Token);

    [Fact]
    public async Task TemporalModesOmitDlssAndRetiredDlssMigrationShowsLocalizedFallbackNotice() => await session.Dispatch(() =>
    {
        string priorLanguage = EditorLocalization.CurrentLanguage;
        try
        {
            var bothCaps = new EditorPreviewCapabilities(
                SpatialUpscalingAvailable: true,
                FsrStatus: ViewFsrRuntimeStatus.ContextCreated,
                XeSs: new ViewTemporalUpscalerProbeResult(true, [(int)ViewXeSsQuality.Quality, (int)ViewXeSsQuality.NativeAa]));
            var noneCaps = new EditorPreviewCapabilities(
                SpatialUpscalingAvailable: true,
                FsrStatus: ViewFsrRuntimeStatus.NotInstalled,
                XeSs: new ViewTemporalUpscalerProbeResult(false, []));
            var migration = new ViewOutputPresetMigrationInfo(
                RetiredDlssInPreview: true,
                LegacyPreviewDlssQuality: "Quality",
                StrippedLegacyDlssFields: true);
            var baseQuality = new ViewQualityOptions(
                Antialiasing: FrameAntialiasing.Off,
                SpatialSamples: 1,
                TemporalUpscaling: ViewTemporalUpscalingOptions.Off);

            var vmFallback = new EditorPreviewSettingsViewModel(
                baseQuality,
                capabilities: null,
                capabilitiesPending: true,
                persistCustomPresets: false,
                previewMigration: migration);
            vmFallback.ApplyCapabilities(bothCaps);

            Assert.Equal(3, vmFallback.TemporalModes.Count);
            Assert.DoesNotContain(vmFallback.TemporalModes, mode => mode.Contains("DLSS", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(vmFallback.TemporalModes, mode => mode.Contains("FSR", StringComparison.Ordinal));
            Assert.Contains(vmFallback.TemporalModes, mode => mode.Contains("XeSS", StringComparison.Ordinal));
            Assert.True(vmFallback.HasStatusMessage);
            Assert.True(vmFallback.TryCreate(out var fallbackQuality), vmFallback.ValidationMessage);
            Assert.Equal(ViewTemporalUpscalingMode.Fsr, fallbackQuality!.EffectiveTemporalUpscaling.Mode);
            Assert.Equal(ViewTemporalQualityPreset.Quality, fallbackQuality.EffectiveTemporalUpscaling.QualityPreset);

            var vmOff = new EditorPreviewSettingsViewModel(
                baseQuality,
                capabilities: null,
                capabilitiesPending: true,
                persistCustomPresets: false,
                previewMigration: migration);
            vmOff.ApplyCapabilities(noneCaps);
            Assert.True(vmOff.HasStatusMessage);
            Assert.True(vmOff.TryCreate(out var offQuality), vmOff.ValidationMessage);
            Assert.Equal(ViewTemporalUpscalingMode.Off, offQuality!.EffectiveTemporalUpscaling.Mode);

            foreach (string lang in new[] { "zh-CN", "en", "ja" })
            {
                EditorLocalization.SetLanguage(lang);
                Assert.False(string.IsNullOrWhiteSpace(vmFallback.StatusMessage));
                Assert.DoesNotContain("Mda.Text.", vmFallback.StatusMessage, StringComparison.Ordinal);
                Assert.Contains("FSR", vmFallback.StatusMessage, StringComparison.Ordinal);
                Assert.False(string.IsNullOrWhiteSpace(vmOff.StatusMessage));
                Assert.DoesNotContain("Mda.Text.", vmOff.StatusMessage, StringComparison.Ordinal);
            }

            vmFallback.SelectHelpTopic("temporal.mode");
            Assert.DoesNotContain("Dlss", vmFallback.ActiveHelpTopicId, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            EditorLocalization.SetLanguage(priorLanguage);
        }
        return true;
    }, Token).WaitAsync(TimeSpan.FromSeconds(15), Token);

    [Fact]
    public async Task RetiredDlssPathTracingShowsPathTracingNoticeInsteadOfUnavailableUpscalerNotice() => await session.Dispatch(() =>
    {
        string priorLanguage = EditorLocalization.CurrentLanguage;
        try
        {
            var bothCaps = new EditorPreviewCapabilities(
                SpatialUpscalingAvailable: true,
                FsrStatus: ViewFsrRuntimeStatus.ContextCreated,
                XeSs: new ViewTemporalUpscalerProbeResult(true, [(int)ViewXeSsQuality.Quality]));
            var migration = new ViewOutputPresetMigrationInfo(
                RetiredDlssInPreview: true,
                LegacyPreviewDlssQuality: "Quality",
                StrippedLegacyDlssFields: true);
            var ptQuality = new ViewQualityOptions(
                Antialiasing: FrameAntialiasing.Off,
                SpatialSamples: 1,
                TemporalUpscaling: ViewTemporalUpscalingOptions.Off,
                PipelineMode: RenderPipelineMode.PathTracing);

            var vm = new EditorPreviewSettingsViewModel(
                ptQuality,
                capabilities: bothCaps,
                capabilitiesPending: false,
                persistCustomPresets: false,
                previewMigration: migration);

            Assert.True(vm.IsPathTracing);
            Assert.True(vm.HasStatusMessage);
            Assert.True(vm.TryCreate(out var result), vm.ValidationMessage);
            Assert.Equal(RenderPipelineMode.PathTracing, result!.PipelineMode);
            Assert.Equal(ViewTemporalUpscalingMode.Off, result.EffectiveTemporalUpscaling.Mode);

            foreach (string lang in new[] { "zh-CN", "en", "ja" })
            {
                EditorLocalization.SetLanguage(lang);
                Assert.Equal(EditorLocalization.Text("Mda.Text.Preview.Notice.DlssRetiredPathTracing"), vm.StatusMessage);
                Assert.NotEqual(EditorLocalization.Text("Mda.Text.Preview.Notice.DlssRetiredOff"), vm.StatusMessage);
                Assert.DoesNotContain("Mda.Text.", vm.StatusMessage, StringComparison.Ordinal);
            }
        }
        finally
        {
            EditorLocalization.SetLanguage(priorLanguage);
        }
        return true;
    }, Token).WaitAsync(TimeSpan.FromSeconds(15), Token);

    [Fact]
    public async Task ApplyCapabilitiesPreservesUserEditsToFsr1PipelineAndTemporalWhileProbing() => await session.Dispatch(() =>
    {
        var bothCaps = new EditorPreviewCapabilities(
            SpatialUpscalingAvailable: true,
            FsrStatus: ViewFsrRuntimeStatus.ContextCreated,
            XeSs: new ViewTemporalUpscalerProbeResult(true, [(int)ViewXeSsQuality.Quality]));
        var migration = new ViewOutputPresetMigrationInfo(
            RetiredDlssInPreview: true,
            LegacyPreviewDlssQuality: "Balanced",
            StrippedLegacyDlssFields: true);
        var baseQuality = new ViewQualityOptions(
            Antialiasing: FrameAntialiasing.Off,
            SpatialSamples: 1,
            TemporalUpscaling: ViewTemporalUpscalingOptions.Off);

        // 1. User enables FSR 1 during async probe -> ApplyCapabilities must not overwrite with FSR temporal.
        var vmFsr1 = new EditorPreviewSettingsViewModel(
            baseQuality,
            capabilities: null,
            capabilitiesPending: true,
            persistCustomPresets: false,
            previewMigration: migration);
        vmFsr1.UpscalingIndex = 1;
        vmFsr1.Fsr1QualityIndex = (int)ViewFsr1QualityPreset.Balanced;
        vmFsr1.ApplyCapabilities(bothCaps);
        Assert.True(vmFsr1.IsFsr1);
        Assert.False(vmFsr1.IsTemporal);
        Assert.False(vmFsr1.HasStatusMessage);
        Assert.True(vmFsr1.TryCreate(out var fsr1Result), vmFsr1.ValidationMessage);
        Assert.Equal(ViewUpscalingMode.Fsr1, fsr1Result!.EffectiveUpscaling.Mode);
        Assert.Equal(ViewFsr1QualityPreset.Balanced, fsr1Result.EffectiveUpscaling.QualityPreset);
        Assert.Equal(ViewTemporalUpscalingMode.Off, fsr1Result.EffectiveTemporalUpscaling.Mode);

        // 2. User switches pipeline to PathTracing during async probe -> ApplyCapabilities must not overwrite.
        var vmPt = new EditorPreviewSettingsViewModel(
            baseQuality,
            capabilities: null,
            capabilitiesPending: true,
            persistCustomPresets: false,
            previewMigration: migration);
        vmPt.PipelineModeIndex = 1; // PathTracing
        vmPt.ApplyCapabilities(bothCaps);
        Assert.True(vmPt.IsPathTracing);
        Assert.False(vmPt.IsTemporal);
        Assert.False(vmPt.HasStatusMessage);
        Assert.True(vmPt.TryCreate(out var ptResult), vmPt.ValidationMessage);
        Assert.Equal(RenderPipelineMode.PathTracing, ptResult!.PipelineMode);
        Assert.Equal(ViewTemporalUpscalingMode.Off, ptResult.EffectiveTemporalUpscaling.Mode);

        // 3. User switches temporal mode back to Off during async probe -> ApplyCapabilities must not re-enable temporal.
        var preFallbackQuality = baseQuality with
        {
            TemporalUpscaling = new ViewTemporalUpscalingOptions
            {
                Mode = ViewTemporalUpscalingMode.Fsr,
                QualityPreset = ViewTemporalQualityPreset.Balanced
            }
        };
        var vmTemporalEdit = new EditorPreviewSettingsViewModel(
            preFallbackQuality,
            capabilities: null,
            capabilitiesPending: true,
            persistCustomPresets: false,
            previewMigration: migration);
        vmTemporalEdit.TemporalIndex = 0; // Off
        vmTemporalEdit.ApplyCapabilities(bothCaps);
        Assert.False(vmTemporalEdit.IsTemporal);
        Assert.False(vmTemporalEdit.HasStatusMessage);
        Assert.True(vmTemporalEdit.TryCreate(out var offResult), vmTemporalEdit.ValidationMessage);
        Assert.Equal(ViewTemporalUpscalingMode.Off, offResult!.EffectiveTemporalUpscaling.Mode);

        // 4. Unrelated edit (DiffusionEnabled) with conflicting baseline AA (TAA) still falls back cleanly and validates.
        var taaQuality = baseQuality with { Antialiasing = FrameAntialiasing.Taa, RenderScale = 0.75f };
        var vmUnrelated = new EditorPreviewSettingsViewModel(
            taaQuality,
            capabilities: null,
            capabilitiesPending: true,
            persistCustomPresets: false,
            previewMigration: migration);
        vmUnrelated.DiffusionEnabled = true;
        vmUnrelated.ApplyCapabilities(bothCaps);
        Assert.True(vmUnrelated.IsTemporal);
        Assert.True(vmUnrelated.DiffusionEnabled);
        Assert.True(vmUnrelated.HasStatusMessage);
        Assert.True(vmUnrelated.TryCreate(out var fallbackResult), vmUnrelated.ValidationMessage);
        Assert.Equal(ViewTemporalUpscalingMode.Fsr, fallbackResult!.EffectiveTemporalUpscaling.Mode);
        Assert.Equal(FrameAntialiasing.Off, fallbackResult.Antialiasing);
        Assert.Equal(1f, fallbackResult.RenderScale);
        Assert.True(fallbackResult.EffectiveDiffusion.Enabled);
        return true;
    }, Token).WaitAsync(TimeSpan.FromSeconds(15), Token);

    [Theory]
    [InlineData("locked", "zh-CN")]
    [InlineData("invalid", "en")]
    [InlineData("invalid", "ja")]
    [InlineData("missing", "en")]
    [InlineData("valid", "zh-CN")]
    public async Task PreviewReadFailureIsVisibleUntilExplicitApply(string state, string language)
    {
        if (state == "locked" && !OperatingSystem.IsWindows())
        {
            Assert.Skip("Requires Windows file sharing semantics.");
            return;
        }
        await session.Dispatch(async () =>
        {
            Mda.Testing.EditorTestHost.RequireWorkerDirectory(
                Environment.GetEnvironmentVariable("ModernCacheRoot"), EditorPreferences.DirectoryPath);
            string path = Path.Combine(EditorPreferences.DirectoryPath, "editor-preview.json");
            byte[]? previous = File.Exists(path) ? File.ReadAllBytes(path) : null;
            string output = EditorPreferences.DefaultOutputPath;
            byte[]? previousOutput = File.Exists(output) ? File.ReadAllBytes(output) : null;
            bool invalidOutput = language == "en";
            string originalLanguage = EditorLocalization.CurrentLanguage;
            using var shell = new EditorShellViewModel();
            var window = new EditorWindow(true, new EditorPreferences { Language = language })
            {
                PreviewCapabilitiesQueryOverride = (_, _, _) => Task.FromResult(new EditorPreviewCapabilities(
                    SpatialUpscalingAvailable: true, FsrStatus: ViewFsrRuntimeStatus.ContextCreated))
            };
            var viewport = window.FindControl<EditorViewportHost>("SceneViewport")!;
            viewport.IsVisible = false;
            viewport.IsSuspended = true;
            try
            {
                Directory.CreateDirectory(EditorPreferences.DirectoryPath);
                if (invalidOutput) File.WriteAllText(output, "{");
                else File.Delete(output);
                var defaults = EditorPreferences.DefaultPreviewQuality;
                var custom = defaults with { ModernV2 = defaults.EffectiveModernV2 with { ExposureEv = 0.75f } };
                EditorPreferences.SavePreviewQuality(custom);
                if (state == "missing") File.Delete(path);
                if (state == "invalid") File.WriteAllText(path, "{");
                byte[]? before = File.Exists(path) ? File.ReadAllBytes(path) : null;
                using (state == "locked" ? File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None) : null)
                    window.DataContext = shell;
                window.Show();
                Dispatcher.UIThread.RunJobs();
                if (state == "valid") Assert.Equal(0.75f, viewport.Quality.EffectiveModernV2.ExposureEv);
                else Assert.Equal(defaults, viewport.Quality);

                var eval = ViewQualityCompatibility.EvaluatePhysicalStageConflict(
                    defaults, true, true, FrameAntialiasing.Taa, 4);
                Assert.False(eval.HasConflict);
                window.FindControl<Button>("PhysicalStageConflictFixButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(before, File.Exists(path) ? File.ReadAllBytes(path) : null);

                if (invalidOutput)
                {
                    Assert.Null(EditorPreferences.LoadOutputSettings(out var diagnostic));
                    Assert.NotNull(diagnostic);
                    Assert.Equal(diagnostic, shell.OperationStatus);
                }
                var notice = window.FindControl<TextBlock>("PreviewReadFailureText");
                if (state is "valid" or "missing")
                {
                    Assert.False(notice?.IsVisible ?? false);
                    return true;
                }
                Assert.NotNull(notice);
                Assert.True(notice.IsEffectivelyVisible);
                Assert.True(notice.Bounds.Height > 0);
                Assert.False(string.IsNullOrWhiteSpace(notice.Text));
                Assert.Equal(EditorLocalization.Text("Mda.Text.Preview.ReadFailed"), notice.Text);
                Assert.DoesNotContain("Mda.Text.", notice.Text!, StringComparison.Ordinal);
                Assert.DoesNotContain(path, notice.Text!, StringComparison.OrdinalIgnoreCase);

                async Task<EditorPreviewSettingsWindow> OpenQuality()
                {
                    window.FindControl<Button>("ViewportQualityButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var dialog = await WaitForOwnedDialogAsync<EditorPreviewSettingsWindow>(window);
                    await UntilAsync(() => dialog.ViewModel.CapabilitiesReady);
                    return dialog;
                }
                var cancelled = await OpenQuality();
                cancelled.Close();
                await UntilAsync(() => !window.OwnedWindows.Contains(cancelled));
                Assert.True(notice.IsEffectivelyVisible);
                Assert.Equal(before, File.ReadAllBytes(path));
                var apply = await OpenQuality();
                apply.FindControl<Button>("ApplyPreviewSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await UntilAsync(() => !window.OwnedWindows.Contains(apply));
                Dispatcher.UIThread.RunJobs();
                Assert.False(notice.IsVisible);
                Assert.NotEqual(before, File.ReadAllBytes(path));
                Assert.Equal(viewport.Quality.EffectiveModernV2.ExposureEv,
                    EditorPreferences.LoadPreviewQuality().EffectiveModernV2.ExposureEv);
                return true;
            }
            finally
            {
                foreach (var child in window.OwnedWindows.ToArray()) child.Close();
                window.DataContext = null;
                window.Close();
                EditorLocalization.SetLanguage(originalLanguage);
                if (previous is null) File.Delete(path);
                else File.WriteAllBytes(path, previous);
                if (previousOutput is null) File.Delete(output);
                else File.WriteAllBytes(output, previousOutput);
            }
        }, Token);
    }

    [Fact]
    public async Task EditorWindowHostStartupFallbackSettingsPromptAndPostSaveClearWorkEndToEnd() => await session.Dispatch(async () =>
    {
        string previewPath = Path.Combine(EditorPreferences.DirectoryPath, "editor-preview.json");
        byte[]? previousBytes = File.Exists(previewPath) ? File.ReadAllBytes(previewPath) : null;
        EditorWindow? window = null;
        try
        {
            EditorPreviewCapabilities.ClearCapabilityCache();
            byte[] legacyBytes = CreateLegacyDlssPreviewJsonBytes("Balanced", exposureEv: 0.75f, bloomEnabled: true);
            Directory.CreateDirectory(Path.GetDirectoryName(previewPath)!);
            File.WriteAllBytes(previewPath, legacyBytes);

            var startupProbeGate = new TaskCompletionSource<EditorPreviewCapabilities>(TaskCreationOptions.RunContinuationsAsynchronously);
            window = new EditorWindow(persistPreferences: true)
            {
                PreviewCapabilitiesQueryOverride = (_, _, _) => startupProbeGate.Task
            };
            var viewport = window.FindControl<EditorViewportHost>("SceneViewport")!;
            viewport.IsVisible = false;
            var shell = new EditorShellViewModel();
            window.DataContext = shell;
            window.Show();
            Dispatcher.UIThread.RunJobs();

            // 1. Immediately after startup load: legacy DLSS migrated to Off in memory, other settings preserved, file untouched.
            Assert.Equal(0.75f, viewport.Quality.EffectiveModernV2.ExposureEv);
            Assert.True(viewport.Quality.EffectiveBloom.Enabled);
            Assert.Equal(ViewTemporalUpscalingMode.Off, viewport.Quality.EffectiveTemporalUpscaling.Mode);
            Assert.Equal(legacyBytes, File.ReadAllBytes(previewPath));

            // 2. Startup capability probe completes -> read-only smooth fallback to FSR in memory; disk file still untouched.
            var fsrAndXessCaps = new EditorPreviewCapabilities(
                SpatialUpscalingAvailable: true,
                FsrStatus: ViewFsrRuntimeStatus.ContextCreated,
                XeSs: new ViewTemporalUpscalerProbeResult(true, [(int)ViewXeSsQuality.Quality, (int)ViewXeSsQuality.Balanced]));
            startupProbeGate.SetResult(fsrAndXessCaps);
            await window.StartupPreviewMigrationTask.WaitAsync(TimeSpan.FromSeconds(5), Token);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(ViewTemporalUpscalingMode.Fsr, viewport.Quality.EffectiveTemporalUpscaling.Mode);
            Assert.Equal(ViewTemporalQualityPreset.Balanced, viewport.Quality.EffectiveTemporalUpscaling.QualityPreset);
            Assert.Equal(legacyBytes, File.ReadAllBytes(previewPath));

            // 3. Open preview settings through real UI button -> notice is propagated, FSR Balanced selected; Cancel keeps disk untouched.
            var qualityButton = window.FindControl<Button>("ViewportQualityButton")!;
            qualityButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var dialog1 = await WaitForOwnedDialogAsync<EditorPreviewSettingsWindow>(window);
            try
            {
                Dispatcher.UIThread.RunJobs();
                Assert.True(dialog1.ViewModel.CapabilitiesReady);
                Assert.True(dialog1.ViewModel.HasStatusMessage);
                Assert.Contains("FSR", dialog1.ViewModel.StatusMessage, StringComparison.Ordinal);
                Assert.DoesNotContain("Mda.Text.", dialog1.ViewModel.StatusMessage, StringComparison.Ordinal);
                Assert.True(dialog1.ViewModel.TryCreate(out var draft1), dialog1.ViewModel.ValidationMessage);
                Assert.Equal(ViewTemporalUpscalingMode.Fsr, draft1!.EffectiveTemporalUpscaling.Mode);
                Assert.Equal(ViewTemporalQualityPreset.Balanced, draft1.EffectiveTemporalUpscaling.QualityPreset);
            }
            finally
            {
                dialog1.Close();
                await UntilAsync(() => !window.OwnedWindows.Contains(dialog1));
            }
            Assert.Equal(legacyBytes, File.ReadAllBytes(previewPath));

            // 4. Re-open preview settings after Cancel -> notice still appears; click Apply to persist and clear migration state.
            qualityButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var dialog2 = await WaitForOwnedDialogAsync<EditorPreviewSettingsWindow>(window);
            Dispatcher.UIThread.RunJobs();
            Assert.True(dialog2.ViewModel.HasStatusMessage);
            var applyButton = dialog2.FindControl<Button>("ApplyPreviewSettingsButton")!;
            applyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(() => !window.OwnedWindows.Contains(dialog2));
            Dispatcher.UIThread.RunJobs();

            var reloaded = EditorPreferences.LoadPreviewQuality(out var afterSaveMigration, previewPath);
            Assert.False(afterSaveMigration.RetiredDlssInPreview);
            Assert.False(afterSaveMigration.StrippedLegacyDlssFields);
            Assert.Equal(ViewTemporalUpscalingMode.Fsr, reloaded.EffectiveTemporalUpscaling.Mode);
            Assert.Equal(ViewTemporalQualityPreset.Balanced, reloaded.EffectiveTemporalUpscaling.QualityPreset);
            string savedText = File.ReadAllText(previewPath);
            Assert.DoesNotContain("Dlss", savedText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("dlssQuality", savedText, StringComparison.Ordinal);

            // 5. Re-open preview settings after successful Apply/Save -> no repeated DLSS retired notice.
            qualityButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var dialog3 = await WaitForOwnedDialogAsync<EditorPreviewSettingsWindow>(window);
            try
            {
                Dispatcher.UIThread.RunJobs();
                Assert.False(dialog3.ViewModel.HasStatusMessage);
                Assert.True(dialog3.ViewModel.TryCreate(out var draft3), dialog3.ViewModel.ValidationMessage);
                Assert.Equal(ViewTemporalUpscalingMode.Fsr, draft3!.EffectiveTemporalUpscaling.Mode);
            }
            finally
            {
                dialog3.Close();
                await UntilAsync(() => !window.OwnedWindows.Contains(dialog3));
            }
        }
        finally
        {
            if (window is not null)
            {
                foreach (var owned in window.OwnedWindows.ToArray()) owned.Close();
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
            EditorPreviewCapabilities.ClearCapabilityCache();
            if (previousBytes is null)
            {
                if (File.Exists(previewPath)) File.Delete(previewPath);
            }
            else
            {
                File.WriteAllBytes(previewPath, previousBytes);
            }
        }
        return true;
    }, Token).WaitAsync(TimeSpan.FromSeconds(20), Token);

    [Fact]
    public async Task EditorWindowHostPendingProbeFallsBackToXeSsInDialogWithoutWritingLegacyFile() => await session.Dispatch(async () =>
    {
        string previewPath = Path.Combine(EditorPreferences.DirectoryPath, "editor-preview.json");
        byte[]? previousBytes = File.Exists(previewPath) ? File.ReadAllBytes(previewPath) : null;
        EditorWindow? window = null;
        try
        {
            EditorPreviewCapabilities.ClearCapabilityCache();
            byte[] legacyBytes = CreateLegacyDlssPreviewJsonBytes("UltraQuality", exposureEv: 0.25f, bloomEnabled: false);
            Directory.CreateDirectory(Path.GetDirectoryName(previewPath)!);
            File.WriteAllBytes(previewPath, legacyBytes);

            var probeGate = new TaskCompletionSource<EditorPreviewCapabilities>(TaskCreationOptions.RunContinuationsAsynchronously);
            window = new EditorWindow(persistPreferences: true)
            {
                PreviewCapabilitiesQueryOverride = (_, _, _) => probeGate.Task
            };
            var viewport = window.FindControl<EditorViewportHost>("SceneViewport")!;
            viewport.IsVisible = false;
            window.DataContext = new EditorShellViewModel();
            window.Show();
            Dispatcher.UIThread.RunJobs();

            // Open preview settings while startup probe is still pending.
            var qualityButton = window.FindControl<Button>("ViewportQualityButton")!;
            qualityButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var dialog = await WaitForOwnedDialogAsync<EditorPreviewSettingsWindow>(window);
            try
            {
                Dispatcher.UIThread.RunJobs();
                Assert.True(dialog.ViewModel.IsProbingCapabilities);

                probeGate.SetResult(new EditorPreviewCapabilities(
                    SpatialUpscalingAvailable: true,
                    FsrStatus: ViewFsrRuntimeStatus.NotInstalled,
                    XeSs: new ViewTemporalUpscalerProbeResult(true, [(int)ViewXeSsQuality.Quality])));

                await UntilAsync(() => dialog.ViewModel.CapabilitiesReady);
                await window.StartupPreviewMigrationTask.WaitAsync(TimeSpan.FromSeconds(5), Token);
                Dispatcher.UIThread.RunJobs();

                Assert.True(dialog.ViewModel.HasStatusMessage);
                Assert.Contains("XeSS", dialog.ViewModel.StatusMessage, StringComparison.Ordinal);
                Assert.True(dialog.ViewModel.TryCreate(out var draft), dialog.ViewModel.ValidationMessage);
                Assert.Equal(ViewTemporalUpscalingMode.XeSs, draft!.EffectiveTemporalUpscaling.Mode);
                Assert.Equal(ViewXeSsQuality.Quality, draft.EffectiveTemporalUpscaling.XeSsQuality);
                Assert.Equal(ViewTemporalUpscalingMode.XeSs, viewport.Quality.EffectiveTemporalUpscaling.Mode);
                Assert.Equal(legacyBytes, File.ReadAllBytes(previewPath));
            }
            finally
            {
                dialog.Close();
                await UntilAsync(() => !window.OwnedWindows.Contains(dialog));
            }
        }
        finally
        {
            if (window is not null)
            {
                foreach (var owned in window.OwnedWindows.ToArray()) owned.Close();
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
            EditorPreviewCapabilities.ClearCapabilityCache();
            if (previousBytes is null)
            {
                if (File.Exists(previewPath)) File.Delete(previewPath);
            }
            else
            {
                File.WriteAllBytes(previewPath, previousBytes);
            }
        }
        return true;
    }, Token).WaitAsync(TimeSpan.FromSeconds(20), Token);

    private static byte[] CreateLegacyDlssPreviewJsonBytes(string dlssQuality, float exposureEv, bool bloomEnabled)
    {
        var seed = new ViewQualityOptions(
            Antialiasing: FrameAntialiasing.Off,
            SpatialSamples: 1,
            TemporalUpscaling: ViewTemporalUpscalingOptions.Off)
        {
            ModernV2 = ViewModernV2Options.Default with { ExposureEv = exposureEv },
            Bloom = BloomOptions.Default with { Enabled = bloomEnabled }
        };
        var preset = new ViewOutputPresetDefinition(
            "local.editor-preview",
            "Editor preview",
            new ViewRenderRequest(1280, 720, seed),
            new(1920, 1080, new(30, 1)));
        var root = System.Text.Json.Nodes.JsonNode.Parse(ViewOutputPresetJson.Serialize(preset))!.AsObject();
        var temporal = root["preview"]!["quality"]!["temporalUpscaling"]!.AsObject();
        temporal["mode"] = "Dlss";
        temporal["dlssQuality"] = dlssQuality;
        return System.Text.Encoding.UTF8.GetBytes(root.ToJsonString());
    }

    private static async Task<TWindow> WaitForOwnedDialogAsync<TWindow>(EditorWindow owner) where TWindow : Window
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

    public async ValueTask DisposeAsync() => await Task.Run(session.Dispose).ConfigureAwait(false);
}
