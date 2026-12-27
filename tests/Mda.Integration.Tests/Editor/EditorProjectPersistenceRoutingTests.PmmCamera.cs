// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using Mda.App;
using Yukiori.Application;
using Xunit;

namespace Mda.Integration.Tests;

public sealed partial class EditorProjectPersistenceRoutingTests
{
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(180)]
    [InlineData(181)]
    [InlineData(.5f)]
    [InlineData(30)]
    [InlineData(179.5f)]
    [InlineData(179)]
    public async Task SavedCameraIsValidatedBeforePmmAdoption(float value) => await dispatcher.Dispatch(() =>
    {
        using var files = new Fixture();
        using var workspace = new EditorProjectWorkspace { PackageCacheDirectory = files.Path("cache") };
        files.AddModel(workspace);
        workspace.Session!.Edit(edit =>
        {
            edit.Settings = edit.Settings with { Physics = edit.Settings.Physics with { Backend = ProjectPhysicsBackend.Bullet } };
        }, Token);
        string path = files.Path("camera.pmm");
        EditorProjectInterchange.ExportPmm(path, workspace.Session, token: Token);
        var bytes = File.ReadAllBytes(path);
        // PMM v2 stores the draft FOV after the 30-byte header and three 32-bit dimensions.
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(42), value);
        File.WriteAllBytes(path, bytes);
        var before = workspace.Session;
        var previousId = workspace.DocumentId;
        var version = workspace.EditVersion;
        Assert.True(workspace.IsDirty);
        Assert.True(workspace.CanUndo);
        var plan = EditorProjectInterchange.PreparePmm(path, token: Token)
            .ConfirmRoles(new Dictionary<int, ModelPurpose> { [0] = new(ModelRole.Prop) });
        Assert.Equal(value, plan.Document.CameraFov);
        int loaded = 0;
        void Import()
        {
            using var candidate = EditorProjectInterchange.CreatePmmCandidate(plan, (prepared, token) =>
            {
                loaded++;
                return EditorProjectWorkspace.CreateModelAsset(prepared.Model, prepared.Path, token);
            }, workspace.PhysicsProviderFactory(), token: Token);
            workspace.Adopt(candidate);
            var inspector = new EditorSceneInspectorViewModel();
            inspector.SetCameraDraft(candidate.SavedCamera);
        }

        if (value is > 0 and < 180)
        {
            Import();
            Assert.NotSame(before, workspace.Session);
            Assert.NotEqual(previousId, workspace.DocumentId);
        }
        else
        {
            var error = Assert.Throws<InvalidDataException>(Import);
            Assert.Equal(EditorLocalization.Text("Mda.Text.Pmm.InvalidSavedCamera"), error.Message);
            Assert.IsAssignableFrom<ArgumentException>(error.InnerException);
            Assert.Equal(0, loaded);
            Assert.Same(before, workspace.Session);
            Assert.Equal(previousId, workspace.DocumentId);
            Assert.Equal(version, workspace.EditVersion);
            Assert.True(workspace.IsDirty);
            Assert.True(workspace.Undo());
            Assert.True(workspace.Redo());
        }
        Assert.Equal(bytes, File.ReadAllBytes(path));
        return true;
    }, Token);
}
