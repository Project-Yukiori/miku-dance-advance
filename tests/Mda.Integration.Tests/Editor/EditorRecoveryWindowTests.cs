// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Mda.App;
using Mda.App.Controls;
using Yukiori.Formats;
using Xunit;

namespace Mda.Integration.Tests;

[Collection(QualityLoadingCollection.Name)]
public sealed class EditorRecoveryWindowTests : IAsyncDisposable
{
    private readonly HeadlessUnitTestSession session = HeadlessTestHost.Start(QualityLoadingAppBuilder.BuildAvaloniaApp);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task FileMenuFindsDeferredCopiesAndRequiresConfirmationToDismiss() => await session.Dispatch(async () =>
    {
        string directory = Path.Combine(Path.GetTempPath(), "mda-recovery-manual-" + Guid.NewGuid().ToString("N"));
        var preferences = new EditorPreferences { RecoveryDirectory = directory, AutoSaveEnabled = false };
        var store = new EditorRecoveryStore(directory);
        using var json = JsonDocument.Parse("{}");
        async Task<EditorRecoveryCheckpoint> Create(string name)
        {
            using var lease = await store.CreateSessionAsync(null, name, Token);
            return await store.WriteCheckpointAsync(lease, new(null, name, 1, json.RootElement),
                (path, token) => File.WriteAllTextAsync(path, name, token), Token);
        }
        var copy = await Create("deferred");
        await store.CompleteInactiveSessionStartupOfferAsync(copy.SessionId, Token);
        Assert.Empty((await EditorRecoveryDiscovery.ScanAsync(preferences, Token)).Sessions);
        var dismissed = await Create("dismissed");
        await store.MarkInactiveSessionCleanAsync(dismissed.SessionId, Token);
        using var live = await store.CreateSessionAsync(null, "live", Token);
        await store.WriteCheckpointAsync(live, new(null, "live", 1, json.RootElement),
            (path, token) => File.WriteAllTextAsync(path, "live", token), Token);
        using var shell = new EditorShellViewModel();
        var window = new EditorWindow(false, preferences) { DataContext = shell };
        var viewport = window.FindControl<EditorViewportHost>("SceneViewport")!;
        viewport.IsVisible = false;
        try
        {
            window.Show();
            var source = Path.Combine(directory, "unsaved.pmx");
            var model = EditorRecoveryPmaIntegrationTests.Model();
            File.WriteAllBytes(source, PmxWriter.ToBytes(model));
            shell.Workspace.AddModel(source, EditorProjectWorkspace.CreateModelAsset(model, source), Yukiori.Application.ModelRole.Prop);
            var document = shell.Workspace.DocumentId;
            Assert.True(shell.Workspace.IsDirty);
            Assert.False(await window.RestoreRecoveryCheckpointAsync(new EditorRecoveryCheckpoint(
                copy.SessionId, copy.CheckpointId, copy.CreatedUtc, copy.PackagePath, copy.PackageSizeBytes,
                copy.Sha256, copy.OriginalProjectPath, copy.DisplayName, copy.ContentRevision, copy.EditorState,
                copy.EditorStateSchemaVersion, EditorProjectFormat.Classic)));
            Assert.Equal(document, shell.Workspace.DocumentId);
            Assert.True(shell.Workspace.IsDirty);
            var menu = window.FindControl<MenuItem>("ReviewRecoveryMenuItem");
            Assert.NotNull(menu);
            menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var picker = Assert.IsType<EditorRecoveryWindow>(await NextDialog());
            Assert.Single(picker.GetVisualDescendants().OfType<ListBox>().Single().Items);
            Click(picker, "RestoreRecoveryButton");
            Answer(await NextDialog(), confirm: false);
            picker = Assert.IsType<EditorRecoveryWindow>(await NextDialog());
            Assert.Equal(document, shell.Workspace.DocumentId);
            Assert.True(shell.Workspace.IsDirty);
            Click(picker, "DismissRecoveryButton");
            Answer(await NextDialog(), confirm: false);
            picker = Assert.IsType<EditorRecoveryWindow>(await NextDialog());
            Assert.Single(await store.ListRecoverableAsync(Token));
            Click(picker, "DismissRecoveryButton");
            Answer(await NextDialog(), confirm: true);
            await WaitUntil(() => shell.OperationStatus == EditorLocalization.Text("Mda.Text.Recovery.Empty"));
            Assert.Empty(await store.ListRecoverableAsync(Token));
            Assert.Equal("deferred", File.ReadAllText(copy.PackagePath));
            var unseen = await Create("unseen");
            var review = window.ReviewRecoveryAsync(includeDeferred: true);
            Click(Assert.IsType<EditorRecoveryWindow>(await NextDialog()), "DeferRecoveryButton");
            await review;
            await window.CompleteRecoveryShutdownAsync();
            Assert.Equal(unseen.SessionId, Assert.Single((await EditorRecoveryDiscovery.ScanAsync(preferences, Token)).Sessions).SessionId);
            Assert.False(viewport.HasChildWindow);
        }
        finally
        {
            foreach (var child in window.OwnedWindows.ToArray()) child.Close();
            live.Dispose();
            window.DataContext = null; window.Close(); Dispatcher.UIThread.RunJobs();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
        return true;

        async Task WaitUntil(Func<bool> ready)
        {
            var limit = DateTime.UtcNow.AddSeconds(15);
            while (!ready() && DateTime.UtcNow < limit) { await Task.Delay(20, Token); Dispatcher.UIThread.RunJobs(); }
            Assert.True(ready());
        }
        async Task<Window> NextDialog()
        {
            await WaitUntil(() => window.OwnedWindows.Any(w => w.IsVisible));
            return window.OwnedWindows.Single(w => w.IsVisible);
        }
        static void Click(Window owner, string name) => owner.GetVisualDescendants().OfType<Button>()
            .Single(b => b.Name == name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static void Answer(Window owner, bool confirm) => owner.GetVisualDescendants().OfType<Button>()
            .Single(b => confirm ? b.IsDefault : b.IsCancel).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }, Token);

    [Fact]
    public async Task NormalCloseCompletesDeferredOffersWithoutResolvingInterruptedHistoryAndCanceledCloseKeepsOffers() => await session.Dispatch(async () =>
    {
        string directory = Path.Combine(Path.GetTempPath(), "mda-recovery-deferred-close-" + Guid.NewGuid().ToString("N"));
        var preferences = new EditorPreferences { RecoveryDirectory = Path.Combine(directory, "recovery"), AutoSaveEnabled = false };
        var store = new EditorRecoveryStore(preferences.RecoveryDirectory);
        using var json = JsonDocument.Parse("{}");
        async Task<EditorRecoveryCheckpoint> WriteInterruptedSessionAsync(string name)
        {
            using var lease = await store.CreateSessionAsync(null, name, Token);
            return await store.WriteCheckpointAsync(lease, new(null, name, 1, json.RootElement),
                (path, token) => File.WriteAllTextAsync(path, name, token), Token);
        }
        var offered = await WriteInterruptedSessionAsync("offered");
        var shell = new EditorShellViewModel();
        var window = new EditorWindow(false, preferences) { DataContext = shell };
        var viewport = window.FindControl<EditorViewportHost>("SceneViewport")!; viewport.IsSuspended = true; viewport.IsVisible = false;
        var operationRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            window.Show(); Task review = window.ReviewRecoveryAsync();
            var limit = DateTime.UtcNow.AddSeconds(15); Window? picker = null;
            while (picker is null && DateTime.UtcNow < limit)
            {
                await Task.Delay(20, Token); Dispatcher.UIThread.RunJobs();
                picker = window.OwnedWindows.SingleOrDefault(child => child is EditorRecoveryWindow);
            }
            Assert.NotNull(picker);
            picker.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "DeferRecoveryButton")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await review.WaitAsync(TimeSpan.FromSeconds(30), Token);
            Assert.Equal(offered.SessionId, Assert.Single(await store.ListRecoverableAsync(Token)).SessionId);
            // A close rejected by the editor must not acknowledge the earlier interrupted run.
            var operation = shell.RunOperationAsync("busy", () => operationRelease.Task);
            window.Close(); Assert.True(window.IsVisible);
            Assert.Equal(offered.SessionId, Assert.Single(await store.ListRecoverableAsync(Token)).SessionId);
            Assert.Equal(offered.SessionId, Assert.Single((await EditorRecoveryDiscovery.ScanAsync(preferences, Token)).Sessions).SessionId);
            operationRelease.SetResult(); await operation;
            // This session did not appear in the offer and belongs to another interrupted run.
            var unseen = await WriteInterruptedSessionAsync("unseen");
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.Closed += (_, _) => closed.TrySetResult();
            window.Close();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);
            Assert.Equal(2, (await store.ListRecoverableAsync(Token)).Count);
            Assert.Equal(offered.CheckpointId, (await store.GetLatestValidCheckpointAsync(offered.SessionId, Token))!.CheckpointId);
            Assert.Equal(unseen.SessionId, Assert.Single((await EditorRecoveryDiscovery.ScanAsync(preferences, Token)).Sessions).SessionId);
            using var metadata = JsonDocument.Parse(await File.ReadAllTextAsync(
                Path.Combine(Path.GetDirectoryName(offered.PackagePath)!, "session.json"), Token));
            Assert.False(metadata.RootElement.GetProperty("clean").GetBoolean());
            Assert.True(metadata.RootElement.GetProperty("startupOfferCompleted").GetBoolean());
            Assert.Equal("offered", await File.ReadAllTextAsync(offered.PackagePath, Token));
            Assert.Equal("unseen", await File.ReadAllTextAsync(unseen.PackagePath, Token));
        }
        finally
        {
            operationRelease.TrySetResult();
            foreach (var child in window.OwnedWindows.ToArray()) child.Close();
            window.DataContext = null; window.Close(); shell.Dispose(); Dispatcher.UIThread.RunJobs();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
        return true;
    }, Token);

    [Theory]
    [InlineData(false, false)] [InlineData(true, false)]
    [InlineData(false, true)] [InlineData(true, true)]
    public async Task ControlledCloseAfterHandledFailureOrCancellationRetiresOnlyItsOwnCheckpoint(bool detachShell, bool cancelOperation)
        => await session.Dispatch(async () =>
    {
        string directory = Path.Combine(Path.GetTempPath(), "mda-recovery-controlled-close-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var preferences = new EditorPreferences { RecoveryDirectory = Path.Combine(directory, "recovery") };
        var store = new EditorRecoveryStore(preferences.RecoveryDirectory);
        var shell = new EditorShellViewModel(); shell.Workspace.PackageCacheDirectory = Path.Combine(directory, "cache");
        var window = new EditorWindow(false, preferences) { DataContext = shell };
        var viewport = window.FindControl<EditorViewportHost>("SceneViewport")!; viewport.IsSuspended = true; viewport.IsVisible = false;
        try
        {
            var model = EditorRecoveryPmaIntegrationTests.Model(); string source = Path.Combine(directory, "source.pmx");
            await File.WriteAllBytesAsync(source, PmxWriter.ToBytes(model), Token);
            Guid id = shell.Workspace.AddModel(source, EditorProjectWorkspace.CreateModelAsset(model, source), Yukiori.Application.ModelRole.Prop);
            shell.RefreshWorkspace(id);
            shell.Workspace.Save(Path.Combine(directory, "saved.pma"), Token);
            window.Show();
            var saved = await window.SaveRecoveryCheckpointAsync();
            var checkpoint = Assert.IsType<EditorRecoveryCheckpoint>(saved!.Checkpoint);
            byte[] package = await File.ReadAllBytesAsync(checkpoint.PackagePath, Token);
            if (cancelOperation)
                await shell.RunOperationAsync("cancelled", () => Task.FromException(new OperationCanceledException()));
            else
                await Assert.ThrowsAsync<InvalidOperationException>(() => shell.RunOperationAsync("failed",
                    () => Task.FromException(new InvalidOperationException("handled failure"))));
            Assert.False(shell.IsBusy);
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.Closed += (_, _) => closed.TrySetResult();
            // Startup/embedding cleanup can detach the shell before closing the managed window.
            if (detachShell) window.DataContext = null;
            window.Close(); await closed.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);
            Assert.Empty(await store.ListRecoverableAsync(Token));
            Assert.Empty((await EditorRecoveryDiscovery.ScanAsync(preferences, Token)).Sessions);
            Assert.Equal(package, await File.ReadAllBytesAsync(checkpoint.PackagePath, Token));
        }
        finally
        {
            window.DataContext = null; window.Close(); shell.Dispose(); Dispatcher.UIThread.RunJobs();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
        return true;
    }, Token);

    [Fact]
    public async Task NativeLightDraftsAreRestoredWithoutCommittingOrCreatingUndo() => await session.Dispatch(async () =>
    {
        string directory = Path.Combine(Path.GetTempPath(), "mda-recovery-native-light-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var preferences = new EditorPreferences { RecoveryDirectory = Path.Combine(directory, "recovery") };
        var shell = new EditorShellViewModel(); shell.Workspace.PackageCacheDirectory = Path.Combine(directory, "cache");
        var window = new EditorWindow(false, preferences) { DataContext = shell };
        var viewport = window.FindControl<EditorViewportHost>("SceneViewport")!; viewport.IsSuspended = true; viewport.IsVisible = false;
        try
        {
            var model = EditorRecoveryPmaIntegrationTests.Model(); string source = Path.Combine(directory, "source.pmx");
            await File.WriteAllBytesAsync(source, PmxWriter.ToBytes(model), Token);
            Guid id = shell.Workspace.AddModel(source, EditorProjectWorkspace.CreateModelAsset(model, source), Yukiori.Application.ModelRole.Prop);
            var light = EditorRecoveryNativeLightingTests.Light("recovery spot");
            shell.Workspace.EditLighting(new(new Yukiori.Core.SceneLightingSnapshot([light])));
            shell.RefreshWorkspace(id); window.Show(); shell.ShowInspectorPage(EditorInspectorPage.Lighting);
            window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            var inspector = window.FindControl<EditorLightInspector>("NativeLightInspector")!;
            Assert.Equal(light.Id, inspector.ViewModel!.SelectedLight!.Id);
            inspector.ViewModel.SelectedLight.PositionX = 23.5m;
            var hex = inspector.GetVisualDescendants().OfType<TextBox>().Single(input => input.Name == "LightHexColor");
            hex.Text = "unfinished hex";
            var saved = await window.SaveRecoveryCheckpointAsync();
            Assert.Equal(EditorAutoSaveStatus.Saved, saved!.Status);
            Assert.True(await window.RestoreRecoveryCheckpointAsync(saved.Checkpoint!).WaitAsync(TimeSpan.FromSeconds(30), Token));
            window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Assert.Equal(EditorInspectorPage.Lighting, shell.InspectorPage);
            Assert.Equal(light.Id, inspector.ViewModel!.SelectedLight!.Id);
            Assert.Equal(23.5m, inspector.ViewModel.SelectedLight.PositionX);
            Assert.Equal("unfinished hex", inspector.GetVisualDescendants().OfType<TextBox>().Single(input => input.Name == "LightHexColor").Text);
            Assert.Equal(light, Assert.Single(shell.Workspace.Session!.Lighting.Lights));
            Assert.False(shell.Workspace.CanUndo); Assert.Null(shell.Workspace.ProjectPath); Assert.True(shell.Workspace.IsDirty);
            Assert.False(inspector.TryCommit()); Assert.False(shell.Workspace.CanUndo);
            hex = inspector.GetVisualDescendants().OfType<TextBox>().Single(input => input.Name == "LightHexColor");
            hex.Text = "#FFFFFF"; Assert.True(inspector.TryCommit());
            shell.ShowInspectorPage(EditorInspectorPage.Animation); Dispatcher.UIThread.RunJobs();
            var passive = await window.SaveRecoveryCheckpointAsync();
            Assert.Equal(EditorAutoSaveStatus.Saved, passive!.Status);
            using var passiveJson = JsonDocument.Parse(passive.Checkpoint!.EditorState.GetRawText());
            var passiveState = EditorRecoverySessionState.FromJsonBytes(System.Text.Encoding.UTF8.GetBytes(passiveJson.RootElement.GetRawText()));
            Assert.Equal(light.Id, passiveState.NativeLighting!.SelectedLightId);
            Assert.Equal(light.Id, passiveState.NativeLighting.ActiveLightId);
            Assert.True(await window.RestoreRecoveryCheckpointAsync(passive.Checkpoint).WaitAsync(TimeSpan.FromSeconds(30), Token));
            var controller = typeof(EditorWindow).GetField("lightController", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(window)!;
            Assert.Equal(light.Id, controller.GetType().GetProperty("SelectedLightId")!.GetValue(controller));
            Assert.Equal(EditorInspectorPage.Style, shell.InspectorPage); Assert.False(shell.Workspace.CanUndo);
        }
        finally
        {
            await window.CompleteRecoveryShutdownAsync();
            window.DataContext = null; window.Close(); shell.Dispose(); Dispatcher.UIThread.RunJobs();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
        return true;
    }, Token);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecoveryReviewDistinguishesOccupiedHistoryFromMissingAndEmpty(bool manual) => await session.Dispatch(async () =>
    {
        string directory = Directory.CreateTempSubdirectory("mda-recovery-scan-").FullName;
        string history = Directory.CreateDirectory(Path.Combine(directory, "history")).FullName;
        var before = new EditorPreferences { RecoveryDirectory = history, AutoSaveEnabled = false };
        var preferences = (before with { RecoveryDirectory = Path.Combine(directory, "current") }).WithRecoveryDirectoryHistory(before);
        string settings = Path.Combine(directory, "preferences.json");
        preferences.Save(settings);
        preferences = EditorPreferences.Load(out var diagnostic, settings);
        Assert.Null(diagnostic);
        Assert.Equal(history, Assert.Single(preferences.RecoverySearchDirectories));
        Directory.Delete(history);
        File.WriteAllBytes(history, "keep"u8.ToArray());
        using var shell = new EditorShellViewModel();
        var window = new EditorWindow(false, preferences) { DataContext = shell };
        window.FindControl<EditorViewportHost>("SceneViewport")!.IsVisible = false;
        try
        {
            window.Show();
            await window.ReviewRecoveryAsync(includeDeferred: manual);
            Assert.Equal(EditorLocalization.Format("Mda.Text.Recovery.ScanFailed", 1), shell.OperationStatus);
            var failed = await EditorRecoveryDiscovery.ScanAsync(preferences, manual, Token);
            Assert.Empty(failed.Sessions);
            Assert.Equal(history, Assert.Single(failed.Errors).Data["Recovery.SearchDirectory"]);

            string moved = Path.Combine(directory, "moved");
            File.Move(history, moved);
            Assert.Empty((await EditorRecoveryDiscovery.ScanAsync(preferences, manual, Token)).Errors);
            Assert.False(Directory.Exists(history));
            Directory.CreateDirectory(history);
            Assert.Empty((await EditorRecoveryDiscovery.ScanAsync(preferences, manual, Token)).Errors);
            await window.ReviewRecoveryAsync(includeDeferred: true);
            Assert.Equal(EditorLocalization.Text("Mda.Text.Recovery.Empty"), shell.OperationStatus);
            Assert.Equal("keep"u8.ToArray(), File.ReadAllBytes(moved));
            Assert.Empty(Directory.EnumerateFileSystemEntries(history));
        }
        finally
        {
            await window.CompleteRecoveryShutdownAsync();
            window.DataContext = null; window.Close(); Dispatcher.UIThread.RunJobs();
            Directory.Delete(directory, true);
        }
        return true;
    }, Token);

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    public async Task RecoveryReviewFindsPreviousDirectoryAndPublishesReplacementInTheCurrentDirectory(
        bool manual, bool autoSave, bool occupiedHistory) => await session.Dispatch(async () =>
    {
        string directory = Path.Combine(Path.GetTempPath(), "mda-recovery-directory-change-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var before = new EditorPreferences { RecoveryDirectory = Path.Combine(directory, "before") };
        var preferences = (before with { AutoSaveEnabled = autoSave, RecoveryDirectory = Path.Combine(directory, "after") }).WithRecoveryDirectoryHistory(before);
        string blocked = Path.Combine(directory, "blocked");
        if (occupiedHistory)
        {
            Directory.CreateDirectory(blocked);
            preferences = preferences.WithRecoveryDirectoryHistory(before with { RecoveryDirectory = blocked });
        }
        string preferencePath = Path.Combine(directory, "preferences.json"); preferences.Save(preferencePath);
        preferences = EditorPreferences.Load(out var diagnostic, preferencePath); Assert.Null(diagnostic);
        if (occupiedHistory)
        {
            Directory.Delete(blocked);
            File.WriteAllBytes(blocked, "untouched"u8.ToArray());
        }
        var oldStore = new EditorRecoveryStore(before.RecoveryDirectory);
        EditorRecoveryCheckpoint checkpoint;
        using (var workspace = new EditorProjectWorkspace { PackageCacheDirectory = Path.Combine(directory, "writer-cache") })
        {
            var model = EditorRecoveryPmaIntegrationTests.Model(); string source = Path.Combine(directory, "source.pmx");
            await File.WriteAllBytesAsync(source, PmxWriter.ToBytes(model), Token);
            Guid id = workspace.AddModel(source, EditorProjectWorkspace.CreateModelAsset(model, source), Yukiori.Application.ModelRole.Prop);
            var animation = new EditorAnimationViewModel(); animation.SetActor(id, model, workspace.Motions[0].Motion);
            var state = EditorRecoverySessionState.Capture(animation, new(), workspace.Motions);
            using var json = JsonDocument.Parse(state.ToJsonBytes()); using var snapshot = workspace.CaptureRecoverySnapshot();
            using var lease = await oldStore.CreateSessionAsync(null, "previous location", Token);
            checkpoint = await oldStore.WriteCheckpointAsync(lease, new(null, "previous location", 1, json.RootElement),
                (path, token) => Task.Run(() => snapshot.Save(path, token), token), Token);
        }
        byte[]? original = occupiedHistory ? File.ReadAllBytes(checkpoint.PackagePath) : null;
        if (manual) await oldStore.CompleteInactiveSessionStartupOfferAsync(checkpoint.SessionId, Token);
        Assert.False(Directory.Exists(preferences.RecoveryDirectory)); // Crash before B's first checkpoint.
        var shell = new EditorShellViewModel(); shell.Workspace.PackageCacheDirectory = Path.Combine(directory, "reader-cache");
        var window = new EditorWindow(false, preferences) { DataContext = shell };
        var viewport = window.FindControl<EditorViewportHost>("SceneViewport")!; viewport.IsSuspended = true; viewport.IsVisible = false;
        try
        {
            window.Show(); Task review = window.ReviewRecoveryAsync(includeDeferred: manual);
            var limit = DateTime.UtcNow.AddSeconds(15); Window? picker = null;
            while (picker is null && DateTime.UtcNow < limit)
            {
                await Task.Delay(20, Token); Dispatcher.UIThread.RunJobs();
                picker = window.OwnedWindows.SingleOrDefault(child => child is EditorRecoveryWindow);
            }
            Assert.NotNull(picker);
            if (occupiedHistory)
                Assert.Equal(EditorLocalization.Format("Mda.Text.Recovery.ScanFailed", 1), shell.OperationStatus);
            picker.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "RestoreRecoveryButton")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await review.WaitAsync(TimeSpan.FromSeconds(30), Token);
            Assert.True(shell.HasProject); Assert.Null(shell.Workspace.ProjectPath); Assert.True(shell.Workspace.IsDirty);
            if (autoSave)
            {
                Assert.Empty(await oldStore.ListRecoverableAsync(Token));
                Assert.True(Directory.EnumerateFiles(preferences.RecoveryDirectory, "*.pma", SearchOption.AllDirectories).Any());
            }
            else Assert.Equal(checkpoint.SessionId, Assert.Single(await oldStore.ListRecoverableAsync(Token)).SessionId);
            Assert.True(File.Exists(checkpoint.PackagePath));
            if (occupiedHistory)
            {
                Assert.Equal("untouched"u8.ToArray(), File.ReadAllBytes(blocked));
                Assert.Equal(original, File.ReadAllBytes(checkpoint.PackagePath));
            }
        }
        finally
        {
            await window.CompleteRecoveryShutdownAsync();
            foreach (var child in window.OwnedWindows.ToArray()) child.Close();
            window.DataContext = null; window.Close(); shell.Dispose(); Dispatcher.UIThread.RunJobs();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
        return true;
    }, Token);

    [Fact]
    public async Task ActualDispatcherTimerWritesAnIndependentPackageAndDisablingItKeepsHistory() => await session.Dispatch(async () =>
    {
        string directory = Path.Combine(Path.GetTempPath(), "mda-recovery-timer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var preferences = new EditorPreferences { RecoveryDirectory = Path.Combine(directory, "recovery") };
        var shell = new EditorShellViewModel();
        shell.Workspace.PackageCacheDirectory = Path.Combine(directory, "cache");
        var window = new EditorWindow(false, preferences) { DataContext = shell };
        window.FindControl<EditorViewportHost>("SceneViewport")!.IsSuspended = true;
        try
        {
            var model = EditorRecoveryPmaIntegrationTests.Model(); string source = Path.Combine(directory, "source.pmx");
            byte[] original = PmxWriter.ToBytes(model); await File.WriteAllBytesAsync(source, original, Token);
            Guid id = shell.Workspace.AddModel(source, EditorProjectWorkspace.CreateModelAsset(model, source), Yukiori.Application.ModelRole.Prop);
            shell.RefreshWorkspace(id); shell.Browser.SelectedBoneIndex = 0; shell.Animation.PositionX = 3.5m;
            window.Show();
            var timer = (DispatcherTimer)typeof(EditorWindow).GetField("recoveryTimer",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(window)!;
            Assert.True(timer.IsEnabled); Assert.Equal(TimeSpan.FromMinutes(3), timer.Interval);
            timer.Interval = TimeSpan.FromMilliseconds(40); // Only this fixture's clock interval changes.
            var limit = DateTime.UtcNow.AddSeconds(10); string? metadata = null;
            while (metadata is null && DateTime.UtcNow < limit)
            {
                await Task.Delay(20, Token);
                if (Directory.Exists(preferences.RecoveryDirectory))
                    metadata = Directory.EnumerateFiles(preferences.RecoveryDirectory, "*.json", SearchOption.AllDirectories)
                        .FirstOrDefault(path => Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _));
            }
            Assert.NotNull(metadata);
            typeof(EditorWindow).GetMethod("ApplyPreferences", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(window, [preferences with { AutoSaveEnabled = false }]);
            Assert.False(timer.IsEnabled);
            using var saved = JsonDocument.Parse(await File.ReadAllTextAsync(metadata, Token));
            var state = EditorRecoverySessionState.FromJsonBytes(System.Text.Encoding.UTF8.GetBytes(saved.RootElement.GetProperty("editorState").GetRawText()));
            Assert.Equal(3.5m, Assert.Single(Assert.Single(state.Animation.Actors).Bones).X);
            Assert.True(File.Exists(Path.ChangeExtension(metadata, ".pma")));
            Assert.True(shell.Animation.HasAnyDraft); Assert.Null(shell.Workspace.ProjectPath);
            Assert.Equal(original, await File.ReadAllBytesAsync(source, Token));
            Assert.Empty(await new EditorRecoveryStore(preferences.RecoveryDirectory).ListRecoverableAsync(Token));
        }
        finally
        {
            await window.CompleteRecoveryShutdownAsync();
            window.DataContext = null; window.Close(); shell.Dispose(); Dispatcher.UIThread.RunJobs();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
        return true;
    }, Token);

    [Fact]
    public async Task RealWindowCheckpointAndRecoveryKeepDraftsKeysAndForceSaveAs() => await session.Dispatch(async () =>
    {
        string directory = Path.Combine(Path.GetTempPath(), "mda-recovery-window-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var preferences = new EditorPreferences { RecoveryDirectory = Path.Combine(directory, "recovery") };
        var shell = new EditorShellViewModel();
        shell.Workspace.PackageCacheDirectory = Path.Combine(directory, "cache");
        var window = new EditorWindow(false, preferences) { DataContext = shell };
        window.FindControl<EditorViewportHost>("SceneViewport")!.IsSuspended = true;
        try
        {
            window.Show();
            var model = EditorRecoveryPmaIntegrationTests.Model();
            string source = Path.Combine(directory, "source.pmx");
            byte[] original = PmxWriter.ToBytes(model); await File.WriteAllBytesAsync(source, original, Token);
            Guid id = shell.Workspace.AddModel(source, EditorProjectWorkspace.CreateModelAsset(model, source), Yukiori.Application.ModelRole.Prop);
            shell.Workspace.CommitMotion(id, new() { ModelName = "recovery", BoneKeyframes = [new() { BoneName = "root", Frame = 10 }] });
            shell.RefreshWorkspace(id); shell.Browser.SelectedBoneIndex = 0;
            shell.CurrentFrame = 7; shell.Animation.PositionX = 12.5m;
            shell.PixelsPerFrame = 12; shell.FirstVisibleFrame = 2;
            var result = await window.SaveRecoveryCheckpointAsync();
            Assert.NotNull(result); Assert.Equal(EditorAutoSaveStatus.Saved, result.Status);
            var checkpoint = Assert.IsType<EditorRecoveryCheckpoint>(result.Checkpoint);
            Assert.Equal(EditorAutoSaveStatus.Unchanged, (await window.SaveRecoveryCheckpointAsync())!.Status);
            Assert.True(shell.Animation.HasAnyDraft);
            Assert.Equal(10u, Assert.Single(shell.Workspace.Motions[0].Motion.BoneKeyframes).Frame);
            Assert.Empty(await new EditorRecoveryStore(preferences.RecoveryDirectory).ListRecoverableAsync(Token));
            // The real window restores through the production staged PMA loader and editor bindings.
            Assert.True(await window.RestoreRecoveryCheckpointAsync(checkpoint).WaitAsync(TimeSpan.FromSeconds(30), Token));
            Assert.True(shell.Workspace.IsDirty); Assert.Null(shell.Workspace.ProjectPath);
            Assert.Equal(7, shell.CurrentFrame); Assert.Equal(7, shell.Workspace.Session!.CurrentFrame);
            Assert.Equal(id, shell.Browser.SelectedModel!.ObjectId); Assert.Equal(0, shell.Browser.SelectedBoneIndex);
            Assert.Equal(12.5m, shell.Animation.PositionX); Assert.True(shell.Animation.HasAnyDraft);
            Assert.Equal(12, shell.PixelsPerFrame); Assert.Equal(2, shell.FirstVisibleFrame);
            Assert.Equal(10u, Assert.Single(shell.Workspace.Motions[0].Motion.BoneKeyframes).Frame);
            Assert.Equal(original, await File.ReadAllBytesAsync(source, Token));
            var position = window.FindControl<EditorAnimationInspector>("AnimationInspector")!
                .FindControl<EditorNumericUpDown>("BonePositionX")!;
            position.Text = "not a number";
            var unparsed = await window.SaveRecoveryCheckpointAsync();
            Assert.Equal(EditorAutoSaveStatus.Saved, unparsed!.Status);
            Assert.True(await window.RestoreRecoveryCheckpointAsync(unparsed.Checkpoint!).WaitAsync(TimeSpan.FromSeconds(30), Token));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("not a number", position.Text); Assert.False(position.IsInputValid);
            Assert.False(shell.Animation.CanRegister);
            position.Text = "12.5";
            // Real playback retains a fractional solver clock when paused; the integer UI must
            // not turn the otherwise valid saved copy into an unrecoverable checkpoint.
            shell.Animation.InvalidateDrafts();
            shell.Workspace.Session!.Advance(1d / 120, Token);
            double pausedFrame = shell.Workspace.Session.CurrentFrame;
            Assert.True(pausedFrame > 7 && pausedFrame < 8);
            var paused = await window.SaveRecoveryCheckpointAsync();
            Assert.Equal(EditorAutoSaveStatus.Saved, paused!.Status);
            Assert.True(await window.RestoreRecoveryCheckpointAsync(paused.Checkpoint!).WaitAsync(TimeSpan.FromSeconds(30), Token));
            Assert.Equal(pausedFrame, shell.Workspace.Session!.CurrentFrame);
            Assert.Equal(7, shell.CurrentFrame); Assert.False(shell.Animation.HasAnyDraft);
            // A confirmed New retires old recovery ownership without waiting for another timer tick.
            shell.Workspace.New(); Dispatcher.UIThread.RunJobs();
            await window.CompleteRecoveryShutdownAsync();
            Assert.Empty(await new EditorRecoveryStore(preferences.RecoveryDirectory).ListRecoverableAsync(Token));
        }
        finally
        {
            await window.CompleteRecoveryShutdownAsync();
            foreach (var child in window.OwnedWindows.ToArray()) child.Close();
            window.DataContext = null; window.Close(); shell.Dispose(); Dispatcher.UIThread.RunJobs();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
        return true;
    }, Token);

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en")]
    [InlineData("ja")]
    public async Task CollidingRowsKeepStableLabelsAndSelectTheOriginalCopy(string language) => await session.Dispatch(async () =>
    {
        EditorLocalization.SetLanguage(language);
        var owner = new Window();
        owner.Show();
        using var state = JsonDocument.Parse("{}");
        var time = new DateTimeOffset(2026, 6, 1, 12, 0, 10, TimeSpan.Zero);
        var first = new EditorRecoveryCheckpoint(Guid.NewGuid(), Guid.NewGuid(), time, "private-a", 100,
            new string('0', 64), "scene.pma", "scene.pma", 1, state.RootElement, 1);
        var second = first with { SessionId = Guid.NewGuid(), CheckpointId = Guid.NewGuid(), PackagePath = "private-b" };
        var later = first with { CheckpointId = Guid.NewGuid(), CreatedUtc = time.AddSeconds(5), PackagePath = "private-c" };
        var other = first with { SessionId = Guid.NewGuid(), OriginalProjectPath = "other/scene.pma", CheckpointId = Guid.NewGuid() };
        try
        {
            var labels = await Inspect([first, second, later, other], 1, first);
            var reversed = await Inspect([second, first, later, other], 1, second);
            Assert.Equal(labels[1], reversed[2]);
            Assert.Equal(labels[2], reversed[1]);
            Assert.Equal(labels, await Inspect([first, second, later, other], 2, null));
        }
        finally { owner.Close(); }
        return true;

        async Task<string[]> Inspect(EditorRecoveryCheckpoint[] input, int index, EditorRecoveryCheckpoint? expected)
        {
            var sessions = input.GroupBy(c => c.SessionId)
                .Select(g => new EditorRecoverySessionInfo(g.Key, time, null, "scene.pma", g.ToArray())).ToArray();
            var dialog = new EditorRecoveryWindow(owner, sessions) { Width = 520, Height = 400 };
            var result = dialog.ShowDialog<EditorRecoveryChoice?>(owner);
            dialog.UpdateLayout();
            var list = dialog.GetVisualDescendants().OfType<ListBox>().Single();
            var rows = list.Items.Cast<ListBoxItem>().Select(item =>
                ((StackPanel)item.Content!).Children.OfType<TextBlock>().Select(block => block.Text!).ToArray()).ToArray();
            Assert.All(rows, row => Assert.DoesNotContain("private-", string.Join(" ", row)));
            var labels = rows.Select(row => row[1]).ToArray();
            Assert.Equal(4, labels.Length);
            Assert.Contains(later.CreatedUtc.ToLocalTime().ToString("G"), labels[0]);
            Assert.Equal(3, labels.Take(3).Distinct().Count());
            Assert.Equal(EditorLocalization.Format("Mda.Text.Recovery.Checkpoint",
                time.ToLocalTime().ToString("g"), 0d.ToString("0.0")), labels[3]);
            list.SelectedIndex = index;
            var name = expected is null ? "DeferRecoveryButton" : "RestoreRecoveryButton";
            dialog.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Same(expected, (await result)?.Checkpoint);
            return labels;
        }
    }, Token);

    [Theory]
    [InlineData("zh-CN", false)] [InlineData("zh-CN", true)]
    [InlineData("en", false)] [InlineData("en", true)]
    [InlineData("ja", false)] [InlineData("ja", true)]
    public async Task PickerHasTranslatedActionsAtSmallestSizeAndDeferralKeepsCopies(string language, bool dark) => await session.Dispatch(async () =>
    {
        EditorLocalization.SetLanguage(language);
        var owner = new Window { Width = 800, Height = 600, RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
            Background = dark ? Brushes.Black : Brushes.White, Foreground = dark ? Brushes.White : Brushes.Black };
        owner.Show();
        using var state = JsonDocument.Parse("{}");
        var checkpoint = new EditorRecoveryCheckpoint(Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow,
            "D:/test/recovery.pma", 86_064_938, new string('0', 64), "D:/a very long folder/未命名工程.pma",
            "未命名工程.pma", 1, state.RootElement.Clone(), 1);
        var copies = new[] { new EditorRecoverySessionInfo(checkpoint.SessionId, checkpoint.CreatedUtc, checkpoint.OriginalProjectPath,
            checkpoint.DisplayName, new[] { checkpoint }) };
        var dialog = new EditorRecoveryWindow(owner, copies) { Width = 520, Height = 400 };
        try
        {
            var result = dialog.ShowDialog<EditorRecoveryChoice?>(owner); dialog.UpdateLayout();
            foreach (string name in new[] { "RestoreRecoveryButton", "DeferRecoveryButton", "DismissRecoveryButton" })
            {
                var button = dialog.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name);
                Assert.True(button.IsEnabled); Assert.DoesNotContain("Mda.Text.", button.Content!.ToString()!);
                var position = button.TranslatePoint(default, dialog)!.Value;
                Assert.True(position.X >= 0 && position.Y >= 0 && position.X + button.Bounds.Width <= dialog.Bounds.Width + .1
                    && position.Y + button.Bounds.Height <= dialog.Bounds.Height + .1, name + " spills beyond the window");
            }
            dialog.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "DeferRecoveryButton")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Null(await result);
        }
        finally { dialog.Close(); owner.Close(); }
        return true;
    }, Token);

    [Fact]
    public async Task RealWindowRecoveryRestoresUnregisteredSelfShadowDraftAndLightAngleText() => await session.Dispatch(async () =>
    {
        string directory = Path.Combine(Path.GetTempPath(), "mda-recovery-selfshadow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var preferences = new EditorPreferences { RecoveryDirectory = Path.Combine(directory, "recovery") };
        var shell = new EditorShellViewModel();
        shell.Workspace.PackageCacheDirectory = Path.Combine(directory, "cache");
        var window = new EditorWindow(false, preferences) { DataContext = shell };
        var viewport = window.FindControl<EditorViewportHost>("SceneViewport")!;
        viewport.IsSuspended = true;
        viewport.IsVisible = false;
        try
        {
            window.Show();
            var model = EditorRecoveryPmaIntegrationTests.Model();
            string source = Path.Combine(directory, "source.pmx");
            await File.WriteAllBytesAsync(source, PmxWriter.ToBytes(model), Token);
            Guid id = shell.Workspace.AddModel(source, EditorProjectWorkspace.CreateModelAsset(model, source), Yukiori.Application.ModelRole.Prop);
            shell.RefreshWorkspace(id);
            shell.CurrentFrame = 9;
            shell.ShowInspectorPage(EditorInspectorPage.Lighting);
            var mainLightSection = window.FindControl<Expander>("MainLightSection")!;
            mainLightSection.IsExpanded = true;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            foreach (var inner in mainLightSection.GetVisualDescendants().OfType<Expander>())
                inner.IsExpanded = true;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var initialShadow = new Yukiori.Application.VmdSelfShadowPose(2, 0.046f);
            shell.SceneInspector.SetSelfShadowDraft(initialShadow);
            Assert.Equal(initialShadow, viewport.ManualSelfShadowPose);
            var firstSaved = await window.SaveRecoveryCheckpointAsync();
            Assert.NotNull(firstSaved);
            Assert.Equal(EditorAutoSaveStatus.Saved, firstSaved!.Status);

            // Editing only the unregistered self-shadow draft must invalidate the auto-save fingerprint.
            var updatedShadow = new Yukiori.Application.VmdSelfShadowPose(1, 0.025f);
            shell.SceneInspector.SetSelfShadowDraft(updatedShadow);
            Assert.Equal(updatedShadow, viewport.ManualSelfShadowPose);
            var secondSaved = await window.SaveRecoveryCheckpointAsync();
            Assert.NotNull(secondSaved);
            Assert.Equal(EditorAutoSaveStatus.Saved, secondSaved!.Status);

            var azimuth = mainLightSection.GetVisualDescendants().OfType<EditorNumericUpDown>().Single(input => input.Name == "LightAzimuth");
            azimuth.Text = "bad-az";
            var thirdSaved = await window.SaveRecoveryCheckpointAsync();
            Assert.NotNull(thirdSaved);
            Assert.Equal(EditorAutoSaveStatus.Saved, thirdSaved!.Status);

            // Discard live drafts before recovering to prove restoration actually repopulates all observable surfaces.
            azimuth.Text = "0";
            shell.SceneInspector.DiscardAllDrafts();
            Assert.False(shell.SceneInspector.HasSelfShadowDraft);
            Assert.Null(viewport.ManualSelfShadowPose);
            Assert.Null(((IWorkspaceHostBridge)shell).CaptureSelfShadowDraft());

            Assert.True(await window.RestoreRecoveryCheckpointAsync(thirdSaved.Checkpoint!).WaitAsync(TimeSpan.FromSeconds(30), Token));
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(9, shell.CurrentFrame);
            Assert.True(shell.SceneInspector.HasSelfShadowDraft);
            Assert.Equal(updatedShadow, shell.SceneInspector.SelfShadowPose);
            Assert.Equal(updatedShadow, viewport.ManualSelfShadowPose);
            var bridgeShadow = ((IWorkspaceHostBridge)shell).CaptureSelfShadowDraft();
            Assert.NotNull(bridgeShadow);
            Assert.Equal((updatedShadow.Mode, updatedShadow.Distance), (bridgeShadow!.Mode, bridgeShadow.Distance));
            Assert.Equal("bad-az", azimuth.Text);
            Assert.False(azimuth.IsInputValid);

            // Fixing the invalid angle text allows registering the recovered self-shadow draft into real authored VMD keyframes.
            azimuth.Text = "0";
            Dispatcher.UIThread.RunJobs();
            var registerTask = window.CheckPoseDraftsAsync(preserveModelDrafts: true, includeSelfShadowDraft: true);
            var prompt = Assert.Single(window.OwnedWindows, child => child.IsVisible);
            Assert.Equal(EditorLocalization.Text("未登记姿态"), prompt.Title);
            prompt.Close(2);
            Assert.True(await registerTask.WaitAsync(TimeSpan.FromSeconds(15), Token));
            var authoredKey = Assert.Single(shell.Workspace.Session!.CaptureAuthoredContent().SceneMotion!.Motion.SelfShadowKeyframes);
            Assert.Equal((9u, updatedShadow.Mode, updatedShadow.Distance), (authoredKey.Frame, authoredKey.Mode, authoredKey.Distance));
            Assert.False(shell.SceneInspector.HasSelfShadowDraft);
            Assert.Null(viewport.ManualSelfShadowPose);
        }
        finally
        {
            await window.CompleteRecoveryShutdownAsync();
            foreach (var child in window.OwnedWindows.ToArray()) child.Close();
            window.DataContext = null; window.Close(); shell.Dispose(); Dispatcher.UIThread.RunJobs();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
        return true;
    }, Token);

    public async ValueTask DisposeAsync() => await Task.Run(session.Dispose).ConfigureAwait(false);
}
