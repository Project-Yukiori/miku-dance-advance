// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using Mda.App;
using Mda.ViewOutput.D3D9.Compatibility;
using Yukiori.Application;
using Yukiori.Formats;
using Yukiori.ViewOutput;
using Xunit;

namespace Mda.Integration.Tests;

public sealed partial class NotesProjectRoundTripTests
{
    [Theory]
    [InlineData(".pma")]
    [InlineData(".pmc")]
    public void EmptySceneTransitionKeepsPackageThroughRecoveryUndoAndSaveAs(string extension)
    {
        string original = SeedDocument(extension);
        byte[] bytes = File.ReadAllBytes(original);
        Guid project = ProjectId(original);
        using var editor = OpenForReplacement(original, extension);
        Guid old = Assert.Single(editor.Motions).ObjectId;
        editor.RemoveModel(old);
        Guid added = AddActor(editor);
        Assert.NotEqual(old, added);
        string recovery = Path.Combine(root, "checkpoint" + extension);
        using (var snapshot = editor.CaptureRecoverySnapshot(Token, true)) snapshot.Save(recovery, Token);
        string copy = Path.Combine(root, "copy" + extension);
        editor.Save(copy, Token);
        Assert.Equal(bytes, File.ReadAllBytes(original));
        Verify(recovery, added);
        Verify(copy, added);

        Assert.True(editor.Undo());
        Assert.Null(editor.Session);
        Assert.True(editor.Undo());
        editor.Save(copy, Token);
        Verify(copy, old);
        Assert.True(editor.Redo());
        Assert.True(editor.Redo());
        editor.Save(original, Token);
        Verify(original, added);

        using var held = editor.CaptureRecoverySnapshot(Token, true);
        editor.New();
        AddActor(editor);
        string fresh = Path.Combine(root, "fresh" + extension);
        editor.Save(fresh, Token);
        Assert.NotEqual(project, ProjectId(fresh));
        using var clean = Workspace(root, extension);
        clean.Open(fresh, Token);
        Assert.DoesNotContain(Resource, clean.RetainedResourcePaths);
        string delayed = Path.Combine(root, "delayed" + extension);
        held.Save(delayed, Token);
        Verify(delayed, added);

        void Verify(string path, Guid actor)
        {
            Assert.Equal(project, ProjectId(path));
            AssertPackage(path, extension);
            using var reopened = Workspace(root, extension);
            reopened.Open(path, Token);
            Assert.Equal(actor, Assert.Single(reopened.Motions).ObjectId);
        }
    }

    [Theory]
    [InlineData(".pma")]
    [InlineData(".pmc")]
    public void EmptySceneTransitionRejectsLaterWriterAndCanRetryElsewhere(string extension)
    {
        string path = SeedDocument(extension);
        Guid project = ProjectId(path);
        using var editor = OpenForReplacement(path, extension);
        editor.RemoveModel(Assert.Single(editor.Motions).ObjectId);
        Guid added = AddActor(editor);
        byte[] original = File.ReadAllBytes(path);
        Assert.ThrowsAny<OperationCanceledException>(() => editor.Save(path, new CancellationToken(canceled: true)));
        Assert.Equal(original, File.ReadAllBytes(path));
        using (var writer = Workspace(root, extension))
        {
            writer.Open(path, Token);
            writer.Edit(edit => edit.Settings = edit.Settings with { Width = 1536 });
            writer.Save(path, Token);
        }
        byte[] winner = File.ReadAllBytes(path);
        Assert.NotEqual(original, winner);
        Assert.Throws<SaveConcurrencyException>(() => editor.Save(path, Token));
        Assert.Equal(winner, File.ReadAllBytes(path));
        Assert.True(editor.IsDirty);
        string retry = Path.Combine(root, "retry" + extension);
        editor.Save(retry, Token);
        AssertPackage(retry, extension);
        Assert.Equal(project, ProjectId(retry));
        using var reopened = Workspace(root, extension);
        reopened.Open(retry, Token);
        Assert.Equal(added, Assert.Single(reopened.Motions).ObjectId);
    }

    private string SeedDocument(string extension) => CreateProject(root, extension, Token, new()
    {
        OptionalExtensions = new Dictionary<string, JsonElement>
        {
            [Key] = JsonSerializer.Deserialize<JsonElement>("""{"version":7,"text":"雪❄"}""")
        },
        AdditionalResources = new Dictionary<string, ReadOnlyMemory<byte>> { [Resource] = Expected }
    });

    private Guid AddActor(EditorProjectWorkspace editor)
    {
        string path = Path.Combine(root, "actor.pmx");
        return editor.AddModel(path, EditorProjectWorkspace.LoadModelAsset(path, Token), ModelRole.Character);
    }

    private static Guid ProjectId(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        using var manifest = JsonDocument.Parse(zip.GetEntry("manifest.json")!.Open());
        return manifest.RootElement.GetProperty("projectId").GetGuid();
    }

    private EditorProjectWorkspace OpenForReplacement(string path, string extension)
    {
        var editor = Workspace(root, extension, extension == ".pmc"
            ? DispatchProxy.Create<IClassicCompatRuntimeFactory, NoEffectsFactory>() : null);
        editor.Open(path, Token);
        return editor;
    }

    // Bypass only native effect discovery on first import. All package I/O uses the Classic factory.
    public class NoEffectsFactory : DispatchProxy
    {
        private readonly IClassicCompatRuntimeFactory factory = new D3D9ClassicCompatRuntimeFactory();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == nameof(IClassicCompatRuntimeFactory.CaptureEffects))
            {
                var plan = (EmmImportPlan)args![0]!;
                string path = Path.ChangeExtension(plan.LiveObjects.Single().SourcePath, ".emm");
                return new ClassicCompatEffectsCaptureResult(ClassicCompatEffectDependencyStatus.Complete,
                    factory.CreateUnassignedEffects(path, plan.LiveObjects, Token), []);
            }
            return targetMethod.Invoke(factory, args);
        }
    }
}
