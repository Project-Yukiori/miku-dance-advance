// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Mda.App;
using Mda.App.Controls;
using Yukiori.Application;
using Xunit;

namespace Mda.Integration.Tests;

public sealed partial class EditorProjectPersistenceRoutingTests
{
    [Fact]
    public async Task ClassicRecoveryRejectsChangedCopyAndLetsUserChooseEarlierEdit() => await Headless.Dispatch(async () =>
    {
        using var files = new Fixture();
        var preferences = new EditorPreferences { RecoveryDirectory = files.Path("recovery"), AutoSaveEnabled = true };
        var store = new EditorRecoveryStore(preferences.RecoveryDirectory);
        string original = files.Path("source.pmc");
        const string note = """{"revision":14,"unknown":[null,true]}""";
        EditorRecoveryCheckpoint earlier, latest, peer;
        Guid actorId;
        using (var source = files.Workspace())
        {
            actorId = files.AddModel(source);
            source.Save(original, Token);
            using var session = await store.CreateSessionAsync(original, "edits", Token);
            using var other = await store.CreateSessionAsync(original, "peer", Token);
            earlier = await Capture(session, "earlier.pmc", 14, note, Payload);
            latest = await Capture(session, "latest.pmc", 28, "28", [28]);
            peer = await Capture(other, "peer.pmc", 42, "42", [42]);

            async Task<EditorRecoveryCheckpoint> Capture(EditorRecoverySession owner, string name, int x,
                string metadata, byte[] resource)
            {
                source.CommitMotion(actorId, VersionMotion(x));
                await source.PluginStorageBackend.WriteOptionalExtensionJsonAsync(Note, metadata, Token);
                await source.PluginStorageBackend.WriteAdditionalResourceAsync(Standard, resource, Token);
                var actor = Assert.Single(source.Motions);
                var animation = new EditorAnimationViewModel { CurrentFrame = 7 };
                animation.SetActor(actorId, actor.Model, actor.Motion);
                animation.SelectBone(0);
                animation.PositionX = x + 0.5m;
                source.Session!.Seek(7, Token);
                var state = EditorRecoverySessionState.Capture(animation,
                    new EditorSceneInspectorViewModel { CurrentFrame = 7 }, source.Motions);
                using var json = JsonDocument.Parse(state.ToJsonBytes());
                using var snapshot = source.CaptureRecoverySnapshot(Token);
                return await store.WriteCheckpointAsync(owner,
                    new(original, name, x, json.RootElement, projectFormat: source.ProjectFormat),
                    (path, token) => Task.Run(() => snapshot.Save(path, token), token), Token);
            }
        }

        string[] paths = [original, earlier.PackagePath, peer.PackagePath,
            Path.ChangeExtension(latest.PackagePath, ".json"), Path.ChangeExtension(peer.PackagePath, ".json")];
        var preserved = paths.ToDictionary(path => path, File.ReadAllBytes);
        File.Delete(files.Path("model.pmx"));
        using var compatible = files.Workspace();
        using var shell = new EditorShellViewModel(new PmmCameraPose(new(0, 10, 0), default, -45, 30, true), compatible.RenderEngine);
        var workspace = shell.Workspace;
        workspace.PackageCacheDirectory = files.Path("restore-cache");
        var window = new EditorWindow(false, preferences) { DataContext = shell };
        var viewport = window.FindControl<EditorViewportHost>("SceneViewport")!;
        viewport.IsSuspended = true;
        viewport.IsVisible = false;
        try
        {
            window.Show();
            var document = workspace.DocumentId;
            var review = window.ReviewRecoveryAsync(includeDeferred: true);
            var picker = Assert.IsType<EditorRecoveryWindow>(await NextDialog());
            // Replace a listed file with another valid PMC. Its own metadata must not authorize the new bytes.
            File.Copy(peer.PackagePath, latest.PackagePath, overwrite: true);
            preserved.Add(latest.PackagePath, preserved[peer.PackagePath]);
            Restore(picker, "latest.pmc", "earlier.pmc", "peer.pmc");
            var error = await NextDialog();
            Assert.Equal(EditorLocalization.Text("操作失败"), error.Title);
            error.GetVisualDescendants().OfType<Expander>().Single().IsExpanded = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("Recovery package no longer matches its checkpoint.", error.GetVisualDescendants()
                .OfType<TextBox>().Single(control => control.Name == "OperationErrorDetails").Text);
            Assert.Equal(document, workspace.DocumentId);
            Assert.False(shell.HasProject);
            error.Close();

            var retry = Assert.IsType<EditorRecoveryWindow>(await NextDialog());
            Restore(retry, "earlier.pmc", "peer.pmc");
            await review.WaitAsync(TimeSpan.FromSeconds(15), Token);
            Assert.True(workspace.IsDirty);
            Assert.Null(workspace.ProjectPath);
            Assert.Equal(7, shell.CurrentFrame);
            Assert.Equal([7], shell.Animation.DraftFrames);
            Assert.Equal(14.5m, shell.Animation.PositionX);
            await CheckEdit(workspace);
            string saved = files.Path("recovered.pmc");
            workspace.SaveAsNew(saved, Token);
            using var reopened = files.Workspace();
            reopened.PackageCacheDirectory = files.Path("reopen-cache");
            reopened.Open(saved, Token);
            Assert.False(reopened.IsDirty);
            await CheckEdit(reopened);
            var remaining = Assert.Single(await store.ListRecoverableAsync(Token));
            Assert.Equal(peer.SessionId, remaining.SessionId);
            Assert.Equal(peer.CheckpointId, Assert.Single(remaining.Checkpoints).CheckpointId);
            Assert.False(viewport.HasChildWindow);
        }
        finally
        {
            foreach (var child in window.OwnedWindows.ToArray()) child.Close();
            await window.CompleteRecoveryShutdownAsync();
            window.DataContext = null;
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
        foreach (var (path, bytes) in preserved) Assert.Equal(bytes, File.ReadAllBytes(path));
        return true;

        async Task CheckEdit(EditorProjectWorkspace project)
        {
            var actor = Assert.Single(project.Motions);
            Assert.Equal(actorId, actor.ObjectId);
            var key = Assert.Single(actor.Motion.BoneKeyframes);
            Assert.Equal(10u, key.Frame);
            Assert.Equal(14, key.Translation.X);
            Assert.Equal(note, await project.PluginStorageBackend.ReadOptionalExtensionJsonAsync(Note, Token));
            Assert.Equal(Payload, await project.PluginStorageBackend.ReadAdditionalResourceAsync(Standard, Token));
        }

        async Task<Window> NextDialog()
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(Token);
            limit.CancelAfter(TimeSpan.FromSeconds(15));
            while (!window.OwnedWindows.Any(w => w.IsVisible)) await Task.Delay(20, limit.Token);
            return window.OwnedWindows.Single(w => w.IsVisible);
        }

        static void Restore(EditorRecoveryWindow picker, string name, params string[] others)
        {
            var list = picker.GetVisualDescendants().OfType<ListBox>().Single();
            var rows = list.Items.Cast<ListBoxItem>().ToDictionary(row =>
                Assert.IsType<StackPanel>(row.Content).Children.OfType<TextBlock>().First().Text!);
            Assert.Equal(others.Append(name).Order(StringComparer.Ordinal), rows.Keys.Order(StringComparer.Ordinal));
            list.SelectedItem = rows[name];
            picker.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "RestoreRecoveryButton")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
    }, Token);
}
