// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia.Controls;
using Avalonia.Threading;
using Mda.App;
using Xunit;
using Yukiori.Application;

namespace Mda.Integration.Tests;

public sealed partial class EditorProjectPersistenceRoutingTests
{
    [Theory]
    [InlineData("zh-CN", "新建工程")]
    [InlineData("en", "new project")]
    [InlineData("ja", "新しいプロジェクト")]
    public async Task RemovePmmModelExplainsBindingWithoutBlockingAnAddedModel(string language, string guidance)
        => await Headless.Dispatch(() =>
        {
            using var files = new Fixture();
            using var shell = new EditorShellViewModel(new(new(0, 10, 0), default, -45, 30, true), EditorModernRenderEngine.Instance);
            var workspace = shell.Workspace;
            workspace.PackageCacheDirectory = files.Path("cache");
            files.AddModel(workspace);
            workspace.Session!.Edit(edit => edit.Settings = edit.Settings with
            {
                Physics = edit.Settings.Physics with { Backend = ProjectPhysicsBackend.Bullet }
            }, Token);
            var path = files.Path("base.pmm");
            EditorProjectInterchange.ExportPmm(path, workspace.Session, token: Token);
            var plan = EditorProjectInterchange.PreparePmm(path, token: Token)
                .ConfirmRoles(new Dictionary<int, ModelPurpose> { [0] = new(ModelRole.Prop) });
            using var candidate = EditorProjectInterchange.CreatePmmCandidate(plan,
                (m, ct) => EditorProjectWorkspace.CreateModelAsset(m.Model, m.Path, ct), workspace.PhysicsProviderFactory(), token: Token);
            workspace.Adopt(candidate);
            var session = workspace.Session!;
            var original = Assert.Single(session.Objects).Id;
            var added = files.AddModel(workspace);

            var previous = EditorLocalization.CurrentLanguage;
            var window = new EditorWindow(false, new EditorPreferences { RecoveryDirectory = files.Path("recovery") })
                { DataContext = shell };
            try
            {
                window.FindControl<EditorViewportHost>("SceneViewport")!.IsSuspended = true;
                window.Show();
                EditorLocalization.SetLanguage(language);
                void Remove(Guid id)
                {
                    var browser = shell.Browser;
                    browser.SelectedModel = browser.Models.Single(m => m.ObjectId == id);
                    var command = browser.RemoveModelCommand!;
                    Assert.True(command.CanExecute(browser.SelectedModel));
                    command.Execute(browser.SelectedModel);
                    Dispatcher.UIThread.RunJobs();
                }

                Remove(original);
                Assert.Equal(2, session.Objects.Count);
                Assert.Contains("PMM", shell.ActivityFailureSummary);
                Assert.Contains(guidance, shell.ActivityFailureSummary);
                Assert.Contains(shell.ActivityFailureSummary, window.FindControl<TextBlock>("OperationStatusText")!.Text!);
                Assert.Contains("complete original actor set", shell.ActivityDetails);
                Remove(added);
                Assert.Equal(original, Assert.Single(session.Objects).Id);
                Remove(original);
                Assert.Null(workspace.Session);
                Assert.True(workspace.Undo());
                Assert.Equal(original, Assert.Single(workspace.Session!.Objects).Id);
            }
            finally
            {
                window.DataContext = null;
                window.Close();
                EditorLocalization.SetLanguage(previous);
            }
            return Task.FromResult(true);
        }, Token);
}
