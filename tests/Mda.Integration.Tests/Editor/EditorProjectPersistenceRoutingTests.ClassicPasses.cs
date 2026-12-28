// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Mda.App;
using Mda.ViewOutput.D3D9.Compatibility;
using Xunit;
using Yukiori.Application;
using Yukiori.Formats;

namespace Mda.Integration.Tests;

public sealed partial class EditorProjectPersistenceRoutingTests
{
    private static OfflineFrame CapturePassFrame(SceneProjectSession session, IReadOnlyDictionary<Guid, PmxModel> models)
    {
        var snapshot = session.CaptureRenderSnapshot(models.Select(pair => new SceneObjectRenderRequest(pair.Key,
            Enumerable.Range(0, pair.Value.Bones.Count), includeSourceGeometry: true)));
        return new OfflineFrame(new OfflineFramePlan(2, 2, new(30), 0, 0).GetSample(0), 2, 2,
            snapshot.Scene, snapshot.Camera, snapshot.Light, snapshot.SelfShadow)
        {
            SceneInputs = snapshot.SceneInputs, ResolvedCamera = snapshot.ResolvedCamera,
            CameraParentTransform = snapshot.CameraParentTransform
        };
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public void GroundProjectionUsesOutgoingLightWithOrWithoutAnAuthoredTrack(bool explicitLight, bool enabled)
    {
        using var files = new Fixture();
        using var workspace = new EditorProjectWorkspace { PackageCacheDirectory = files.Path("cache") };
        files.AddModel(workspace);
        var session = workspace.Session!;
        session.Edit(edit => edit.Settings = edit.Settings with { GroundShadowEnabled = enabled }, Token);
        var models = workspace.Motions.ToDictionary(m => m.ObjectId, m => m.Model);
        var sample = CapturePassFrame(session, models);
        Assert.Null(sample.Light);
        var incoming = sample.Scene.Surface.Snapshot.LightDirection;
        Assert.True(incoming.Y > 0);
        PmmLightPose? track = explicitLight ? new(System.Numerics.Vector3.One, new(1, -2, 3)) : null;
        var frame = sample with { Light = track };
        var result = EditorClassicPassInputs.Capture(session, models).Resolve(frame, new D3D9ClassicCompatRuntimeFactory());
        Assert.Equal(track?.Direction ?? -incoming, result.GroundShadow.ProjectionDirection);
        Assert.Equal(enabled, result.GroundShadow.Enabled);
        Assert.Equal(session.Settings.SelfShadowEnabled, result.GlobalSelfShadowEnabled);
    }

    [Fact]
    public void ClassicPassesUseSourceOutlineForModelsAddedAfterPmmImport()
    {
        using var files = new Fixture();
        using var workspace = new EditorProjectWorkspace { PackageCacheDirectory = files.Path("cache") };
        files.AddModel(workspace);
        workspace.Session!.Edit(edit => edit.Settings = edit.Settings with
        {
            Physics = edit.Settings.Physics with { Backend = ProjectPhysicsBackend.Bullet }
        }, Token);
        string path = files.Path("base.pmm");
        EditorProjectInterchange.ExportPmm(path, workspace.Session, token: Token);
        byte[] source = File.ReadAllBytes(path);
        var plan = EditorProjectInterchange.PreparePmm(path, token: Token)
            .ConfirmRoles(new Dictionary<int, ModelPurpose> { [0] = new(ModelRole.Prop) });
        using var candidate = EditorProjectInterchange.CreatePmmCandidate(plan,
            (m, ct) => EditorProjectWorkspace.CreateModelAsset(m.Model, m.Path, ct), workspace.PhysicsProviderFactory(), token: Token);
        workspace.Adopt(candidate);
        var session = workspace.Session!;
        var original = Assert.Single(session.Objects).Id;
        var controls = session.PmmControls!;
        var stored = Assert.Single(controls.ExportDocument().Models);
        var model = EditorRecoveryPmaIntegrationTests.Model();
        string extra = files.Path("extra.pmx");
        File.WriteAllBytes(extra, PmxWriter.ToBytes(model));
        var added = workspace.AddModel(extra, EditorProjectWorkspace.CreateModelAsset(model, extra, Token), ModelRole.Character);
        Assert.False(controls.ModelIndices.ContainsKey(added));
        var models = workspace.Motions.ToDictionary(m => m.ObjectId, m => m.Model);
        var passes = EditorClassicPassInputs.Capture(session, models);
        var frame = CapturePassFrame(session, models);
        var resolved = passes.Resolve(frame, new D3D9ClassicCompatRuntimeFactory());
        Assert.Equal(frame.Light?.Direction ?? -frame.Scene.Surface.Snapshot.LightDirection, resolved.GroundShadow.ProjectionDirection);
        var withoutTrack = passes.Resolve(frame with { Light = null, SelfShadow = null }, new D3D9ClassicCompatRuntimeFactory());
        Assert.Equal(-frame.Scene.Surface.Snapshot.LightDirection, withoutTrack.GroundShadow.ProjectionDirection);
        var bound = resolved.Models.Single(m => m.ObjectId == original);
        var local = resolved.Models.Single(m => m.ObjectId == added);
        Assert.Equal(stored.BlendEnabled, bound.AdditiveBlend);
        Assert.Equal(stored.EdgeWidth, bound.OutlineOptions!.ModelWidth);
        Assert.False(local.AdditiveBlend);
        Assert.Equal(frame.SceneInputs[added].SourceOutlineOptions!.ModelWidth, local.OutlineOptions!.ModelWidth);
        models.Remove(original);
        Assert.Throws<InvalidDataException>(() => EditorClassicPassInputs.Capture(session, models));
        Assert.Throws<InvalidDataException>(() => workspace.RemoveModel(original));
        Assert.Throws<InvalidDataException>(() =>
            EditorProjectInterchange.ExportPmm(files.Path("unmapped.pmm"), session, token: Token));
        workspace.RemoveModel(added);
        EditorProjectInterchange.ExportPmm(files.Path("restored.pmm"), session, token: Token);
        Assert.Equal(original, Assert.Single(session.Objects).Id);
        Assert.Equal(source, File.ReadAllBytes(path));
    }
}
