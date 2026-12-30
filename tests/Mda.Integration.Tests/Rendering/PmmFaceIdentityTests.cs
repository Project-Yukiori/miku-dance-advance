// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Xunit;
using Yukiori.Application;
using Yukiori.Core;
using Yukiori.Formats;
using Yukiori.Rendering.D3D12.ModernV2;

namespace Mda.Integration.Tests;

public sealed class PmmFaceIdentityTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SharedModelKeepsSeparateFacesAndOriginalLightMasks(bool bind, bool share)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var plan = Prepare(dir);
            var id = Guid.NewGuid();
            var receivers = new Dictionary<int, Guid?> { [7] = bind ? id : null, [42] = bind ? share ? id : Guid.NewGuid() : null };
            var lighting = new SceneLightingSnapshot([new NativeSceneLight(Guid.NewGuid(), "fill", SceneLightKind.Point,
                Vector3.One, Quaternion.Identity, Vector3.One, Receivers: new(SceneLightReceiverMode.Include, [id]))]);
            var rest = plan.Models.ToDictionary(m => (int)m.Source.Index, m => new OriginalFrameScene(
                PmxOriginalStyleAdapter.FromRestPose(m.Model).Scene, PmxOriginalOutlineAdapter.FromRestPose(m.Model),
                new(Vector4.Zero, Matrix4x4.Identity, new(0, 0, 10), 30, 1),
                materials: PmxOriginalFrameAdapter.FromMaterials(m.Model).Select(f => f with
                    { LightReceiverObjectId = receivers[m.Source.Index] })));
            using var player = new PmmProjectPlayback(plan, rest, (_, _) => throw new InvalidOperationException());
            var keys = new Dictionary<int, (int, Guid)>();
            Check(7, 42);
            player.Seek(0);
            Check(7, 42);
            player.Seek(5);
            Check(42);
            player.Seek(0);
            Check(7, 42);

            var result = await OfflineFrameRunner.RunPmmAsync(player, new(96, 72, new(6), 0, 5), (frame, _) =>
            {
                Assert.Same(player.Frame, frame.Scene);
                Check(player.CurrentFrame == 0 ? [7, 42] : [42]);
                return ValueTask.CompletedTask;
            }, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(2, result.CompletedFrames);

            void Check(params int[] order)
            {
                var items = player.SampleDrawPlan().Items;
                Assert.Equal(order, items.Where(item => item.Visible).Select(item => item.StoredIndex));
                var frame = player.Frame;
                var scene = frame.Surface.Snapshot;
                Assert.Equal(order.Length, frame.Materials.Count);
                foreach (var item in items)
                {
                    var local = item.Frame.Surface.Snapshot;
                    var flags = Assert.Single(item.Frame.Materials);
                    Assert.Equal(receivers[item.StoredIndex], flags.LightReceiverObjectId);
                    var key = ModernV2SceneAnalyzer.CharacterGroup(local, local.Materials[0], flags);
                    if (!keys.TryAdd(item.StoredIndex, key)) Assert.Equal(keys[item.StoredIndex], key);
                    if (!item.Visible) continue;
                    int index = Array.IndexOf(order, item.StoredIndex);
                    Assert.Equal(key, ModernV2SceneAnalyzer.CharacterGroup(scene, scene.Materials[index], frame.Materials[index]));
                    Assert.Equal(flags.LightReceiverObjectId, frame.Materials[index].LightReceiverObjectId);
                    Assert.Equal(receivers[item.StoredIndex] == id ? 1u : 0u, lighting.ReceiverMask(frame.Materials[index].LightReceiverObjectId));
                    var basis = ModernV2SceneAnalyzer.ComputeFaceBasisWorld(scene, [index]);
                    Assert.Equal(ModernV2SceneAnalyzer.ComputeFaceBasisWorld(local, [0]), basis);
                    float offset = item.StoredIndex == 7 ? -3 : 3;
                    Assert.Equal(.5f + (player.IsSavedPose ? -offset : offset), basis.Center.X, 4);
                }
                Assert.NotEqual(keys[7], keys[42]);
            }
        }
        finally { dir.Delete(true); }
    }

    internal static PmmProjectImportPlan Prepare(DirectoryInfo dir)
    {
        var path = Path.Combine(dir.FullName, "scene.pmm");
        var modelPath = Path.Combine(dir.FullName, "actor.pmx");
        File.WriteAllBytes(modelPath, PmxWriter.ToBytes(Model()));
        File.WriteAllBytes(path, PmmWriter.ToBytes(Document()));
        var plan = PmmProjectReader.Prepare(path, new()
        {
            ModelPathOverrides = new Dictionary<int, string> { [7] = modelPath, [42] = modelPath }
        }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(plan.CanCommit);
        Assert.Same(plan.Models[0].Model, plan.Models[1].Model);
        return plan.ConfirmRoles(plan.Models.ToDictionary(item => (int)item.Source.Index, _ => new ModelPurpose(ModelRole.Character)));
    }

    private static PmxModel Model()
    {
        var source = BepuWorkflowFixture.Model();
        return new()
        {
            Name = "actor", EnglishName = "", Comment = "", EnglishComment = "", Header = source.Header,
            Bones = [source.Bones[0]], Vertices = source.Vertices.Select(v => new PmxVertex
            {
                Position = new(v.Position.X, v.Position.Z, 0), Normal = -Vector3.UnitZ,
                Uv = v.Uv, AdditionalUvs = [], WeightType = v.WeightType, BoneIndices = v.BoneIndices,
                BoneWeights = v.BoneWeights, EdgeScale = 1
            }).ToArray(), Faces = source.Faces, Textures = [],
            Materials = [new() { Name = "face", EnglishName = "", Diffuse = Vector4.One, Specular = Vector3.Zero,
                SpecularPower = 1, Ambient = Vector3.Zero, DrawMode = PmxDrawModeFlags.BothFaces, EdgeColor = Vector4.Zero,
                EdgeSize = 0, TextureIndex = -1, SphereTextureIndex = -1, SphereMode = PmxSphereMode.None,
                ToonMode = PmxToonMode.Separate, ToonTextureIndex = -1, Memo = "", FaceVertexCount = 3 }],
            RigidBodies = [], Joints = [], SoftBodies = [], DisplayFrames = [], Morphs = []
        };
    }

    private static PmmDocument Document() => new()
    {
        AnsiCodePage = 932, PanelStates = new byte[7], OutputWidth = 640, OutputHeight = 480, CameraFov = 30,
        Models = [Actor(42, 1, 3), Actor(7, 0, -3)],
        Camera = new() { Position = new(0, 0, -10), Perspective = true, InitialKeyframe = new()
            { Distance = -10, Perspective = true, Interpolation = new byte[24], Fov = 30, ParentModelIndex = -1, ParentBoneIndex = -1 } },
        Settings = new() { PhysicsSimulationMode = 0, PreferredFps = 30, EdgeColorRgb = [0, 0, 0], UnknownMatrix = new byte[64],
            SelectionTrailerFlag = 0, CameraLookAtModelIndex = -1, CameraLookAtBoneIndex = -1 },
        Light = new() { Color = Vector3.One, Direction = -Vector3.UnitY, InitialKeyframe = new() { Color = Vector3.One, Direction = -Vector3.UnitY } }
    };

    private static PmmModel Actor(byte index, byte order, float x) => new()
    {
        Index = index, DrawOrderIndex = order, Visible = true, LastFrame = 10, Name = new(0, "actor", []),
        Path = new(0, "actor.pmx", []), SelectedMorphIndices = [-1, -1, -1, -1], BoneNames = [new(0, "root", [])],
        InitialBoneKeyframes = [new() { Rotation = Quaternion.Identity, Translation = new(x, 0, 0), Interpolation = new byte[16] }],
        BoneStates = [new(0, new(-x, 0, 0), Quaternion.Identity, false, false, 0)],
        InitialModelKeyframe = new() { Visible = true, NextIndex = index == 7 ? 1 : 0 },
        ModelKeyframes = index == 7 ? [new() { RecordIndex = 1, ObjectIndex = 1, Frame = 5, Visible = false }] : []
    };
}
