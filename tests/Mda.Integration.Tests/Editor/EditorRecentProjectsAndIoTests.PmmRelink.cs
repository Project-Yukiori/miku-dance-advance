// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Mda.App;
using Yukiori.Core;
using Xunit;

namespace Mda.Integration.Tests;

public sealed partial class EditorRecentProjectsAndIoTests
{
    [Theory]
    [InlineData(1, "bad.pmx", "zh-CN")]
    [InlineData(1, "bad.pmd", "en")]
    [InlineData(1, "missing.pmd", "ja")]
    [InlineData(1, null, "en")]
    [InlineData(2, "bad.pmx", "ja")]
    [InlineData(2, "bad.pmd", "zh-CN")]
    [InlineData(2, "missing.pmx", "en")]
    [InlineData(2, null, "zh-CN")]
    public async Task PmmRelinkKeepsPlanAndAllowsRetry(int version, string? choice, string language)
        => await _session.Dispatch(async () =>
        {
            var (project, model) = version == 1 ? CreateLegacyRelinkProject()
                : CreateDiskPmmWithModel(_directory, _directory, "scene.pmm", "hero.pmx");
            byte[] original = File.ReadAllBytes(project);
            byte[] modelBytes = File.ReadAllBytes(model);
            string valid = Path.Combine(_directory, "replacement" + Path.GetExtension(model));
            File.WriteAllBytes(valid, modelBytes);
            string? failed = choice is null ? null : Path.Combine(_directory, choice);
            byte[] corrupt = "BAD!"u8.ToArray();
            bool disappears = choice?.StartsWith("missing", StringComparison.Ordinal) == true;
            if (failed is not null) File.WriteAllBytes(failed, disappears ? modelBytes : corrupt);

            var plan = EditorProjectInterchange.PreparePmm(project, token: Token);
            Assert.Equal(version, plan.Document.Version);
            Assert.True(plan.CanCommit);
            int index = Assert.Single(plan.Models).Source.Index;
            var dialog = new EditorPmmImportWindow(plan);
            var previous = EditorLocalization.CurrentLanguage;
            try
            {
                EditorLocalization.SetLanguage(language);
                dialog.Show();
                var rows = dialog.FindControl<StackPanel>("PmmModelRows")!;
                var message = dialog.FindControl<TextBlock>("PmmValidationMessage")!;
                ComboBox Role() => rows.GetVisualDescendants().OfType<ComboBox>().Single(b => b.Name == $"PmmRole_{index}");
                Role().SelectedIndex = 0;
                string? originalMessage = message.Text;

                async Task Choose(string? path)
                {
                    int opens = 0;
                    dialog.OpenFilePickerOverride = async _ =>
                    {
                        opens++;
                        if (path is null) return [];
                        var file = await dialog.StorageProvider.TryGetFileFromPathAsync(new Uri(path));
                        Assert.NotNull(file);
                        if (disappears && path == failed) File.Delete(path);
                        return [file];
                    };
                    var button = rows.GetVisualDescendants().OfType<Button>().Single(b => b.Name == $"PmmRepair_{index}");
                    Assert.True(button.IsEffectivelyEnabled);
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await UntilAsync(() => rows.IsEnabled);
                    await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                    Assert.Equal(1, opens);
                    Assert.Equal(0, Role().SelectedIndex);
                }

                await Choose(failed);
                Assert.Same(plan, dialog.Plan);
                Assert.Empty(dialog.ImportOptions.ModelPathOverrides);
                if (choice is null)
                    Assert.Equal(originalMessage, message.Text);
                else
                {
                    Assert.True(message.IsVisible);
                    Assert.Contains(EditorLocalization.Text("模型无法读取，请重新定位。"), message.Text);
                }

                await Choose(valid);
                Assert.Equal(valid, dialog.ImportOptions.ModelPathOverrides[index]);
                Assert.Equal(valid, Assert.Single(dialog.Plan.Models).Path);
                Assert.True(dialog.Plan.CanCommit);
                Assert.Equal(originalMessage, message.Text);
                // A failed second replacement must also keep the previously accepted override.
                if (failed is not null && !disappears)
                {
                    var accepted = dialog.Plan;
                    await Choose(failed);
                    Assert.Same(accepted, dialog.Plan);
                    Assert.Equal(valid, dialog.ImportOptions.ModelPathOverrides[index]);
                    Assert.Contains(EditorLocalization.Text("模型无法读取，请重新定位。"), message.Text);
                }
                Assert.Equal(original, File.ReadAllBytes(project));
                Assert.Equal(modelBytes, File.ReadAllBytes(model));
                Assert.Equal(modelBytes, File.ReadAllBytes(valid));
                if (disappears) Assert.False(File.Exists(failed));
                else if (failed is not null) Assert.Equal(corrupt, File.ReadAllBytes(failed));
            }
            finally
            {
                dialog.Close();
                Dispatcher.UIThread.RunJobs();
                EditorLocalization.SetLanguage(previous);
            }
            return true;
        }, Token).WaitAsync(Timeout, Token);

    private (string Project, string Model) CreateLegacyRelinkProject()
    {
        Directory.CreateDirectory(_directory);
        string project = Path.Combine(_directory, "scene.pmm");
        string model = Path.Combine(_directory, "character.pmd");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "pmm-v1-one-model.pmm"), project);
        // PMM 0001 derives track lengths from the original bone, base morph and IK records.
        var pmd = new PmdModel("actor",
            [new(Vector3.Zero, Vector3.UnitZ, Vector2.Zero, 0, 0, 1),
             new(Vector3.UnitX, Vector3.UnitZ, Vector2.Zero, 0, 0, 1),
             new(Vector3.UnitY, Vector3.UnitZ, Vector2.Zero, 0, 0, 1)],
            [0, 1, 2], [new(Vector4.One, Vector3.Zero, Vector3.Zero, 1, "", 0, 3)], [new("bone", -1, Vector3.Zero)], 0)
        {
            HasAnimationTail = true, BoneDisplayFrames = [new("センター", [])],
            Morphs = [new("morph", 0, [])], IkChains = [new(0, 0, 1, .5f, [0])]
        };
        File.WriteAllBytes(model, PmdWriter.ToBytes(pmd));
        return (project, model);
    }
}
