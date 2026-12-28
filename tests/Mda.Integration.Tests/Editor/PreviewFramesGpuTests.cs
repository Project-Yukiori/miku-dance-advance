// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Mda.App;
using Xunit;
using Yukiori.Application;
using Yukiori.Core;
using Yukiori.Formats;
using Yukiori.ViewOutput;

namespace Mda.Integration.Tests;

[Trait("Category", "Gpu")]
public sealed class PreviewFramesGpuTests
{
    [Fact]
    public async Task DetachedPmaPreviewMatchesSingleImageExports()
    {
        var token = TestContext.Current.CancellationToken;
        string root = Directory.CreateTempSubdirectory("mda-preview-").FullName;
        try
        {
            string package = Path.Combine(root, "scene.pma");
            CreateProject(package, root, token);
            byte[] original = File.ReadAllBytes(package);
            using var workspace = new EditorProjectWorkspace { PackageCacheDirectory = Path.Combine(root, "opened") };
            workspace.Open(package, token);
            var project = workspace.Session!;
            var request = new PreviewFramesRequest([0, 15, 30], 128, 96, "preroll", 5, "poses");
            Task<ExportResult> Render(OutputSettingsDraft draft, CancellationToken ct) =>
                EditorExportService.ExportAsync(workspace, draft, null, null, token: ct);
            await PreviewFrames.RunAsync(request, root, project.DurationFrames, Vector4.One, Render, token);
            string sequence = Path.Combine(root, "preview-poses");
            Assert.Equal(3, Directory.GetFiles(sequence).Length);
            var rate = new OfflineFrameRate(30);
            var preset = new ViewOutputPresetDefinition("reference", "Reference", new(128, 96), new(128, 96, rate));
            foreach (uint frame in request.Frames)
            {
                string path = Path.Combine(root, $"reference-{frame}.png");
                var plan = new OfflineFramePlan(128, 96, rate, frame, frame, frame == 0 ? 0u : 5u);
                var draft = new OutputSettingsDraft(preset, new ExportRequest(plan), OutputMediaKind.PngImage, path,
                    false, Vector4.One, null);
                var result = await Render(draft, token);
                Assert.Equal("d3d12-hardware", result.BackendId);
                byte[] pixels = Read(Path.Combine(sequence, $"frame-{frame:D8}.png"));
                Assert.Contains(Enumerable.Range(1, pixels.Length / 4 - 1), i => pixels[i * 4] != pixels[0]);
                Assert.Equal(Read(path), pixels);
            }
            Assert.NotEqual(Read(Path.Combine(root, "reference-0.png")), Read(Path.Combine(root, "reference-30.png")));
            var off = request with { Frames = [30], PhysicsMode = "off", PreRollFrames = 0, Destination = "off" };
            await PreviewFrames.RunAsync(off, root, project.DurationFrames, Vector4.One, Render, token);
            byte[] offFrame = Read(Path.Combine(root, "preview-off", "frame-00000030.png"));
            Assert.NotEqual(Read(Path.Combine(root, "reference-30.png")), offFrame);
            await PreviewFrames.RunAsync(off with { Destination = "repeat" }, root, project.DurationFrames, Vector4.One, Render, token);
            Assert.Equal(offFrame, Read(Path.Combine(root, "preview-repeat", "frame-00000030.png")));
            Assert.True(Assert.Single(project.CaptureAuthoredContent().Motions).PhysicsEnabled);
            Assert.Equal(original, File.ReadAllBytes(package));
        }
        finally { Directory.Delete(root, recursive: true); }

        static byte[] Read(string path) =>
            EditorExportPaletteGpuIntegrationTests.ReadPng(File.ReadAllBytes(path), 128, 96);
    }

    private static void CreateProject(string package, string root, CancellationToken token)
    {
        using var editor = new EditorProjectWorkspace { PackageCacheDirectory = Path.Combine(root, "cache") };
        string path = Path.Combine(root, "actor.pmx");
        var body = new PmxRigidBody
        {
            Name = "fall", EnglishName = "", BoneIndex = 0, Group = 0, CollisionGroup = 0,
            Shape = PmxRigidBodyShape.Sphere, ShapeSize = new(.2f), Translation = new(0, 1, 0),
            Rotation = Vector3.Zero, Mass = 1, TranslationDamping = 0, RotationDamping = 0,
            Repulsion = 0, Friction = 0, Operation = PmxRigidBodyOperation.Dynamic
        };
        using (var output = File.Create(path)) PmxWriter.Write(output, EditorExportPaletteGpuIntegrationTests.Model([body]));
        var id = editor.AddModel(path, EditorProjectWorkspace.LoadModelAsset(path, token), ModelRole.Character);
        // Keep the falling triangle inside the frustum during pose initialization and pre-roll.
        editor.Session!.Edit(edit => edit.Settings = edit.Settings with
        {
            Physics = edit.Settings.Physics with { SharedWorld = true, GravityY = -2, GroundEnabled = false }
        }, token);
        editor.CommitMotion(id, new VmdMotion
        {
            ModelName = "fixture",
            BoneKeyframes = [new() { BoneName = "root" }, new() { BoneName = "root", Frame = 30, Translation = new(3, 0, 0) }]
        });
        editor.CommitSceneMotion(new VmdMotion
        {
            CameraKeyframes = [
                new() { Interest = new(0, 10, 0), Distance = -35, ViewAngle = 30, Perspective = true },
                new() { Frame = 30, Interest = new(0, 10, 0), Distance = -28, ViewAngle = 30, Perspective = true }]
        });
        editor.EditLighting(new(new([
            new NativeSceneLight(Guid.NewGuid(), "key", SceneLightKind.Spot, new(0, 10, -5),
                Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI), Vector3.One),
            new NativeSceneLight(Guid.NewGuid(), "fill", SceneLightKind.Point, new(1, 11, -3), Quaternion.Identity, Vector3.One)
        ])));
        editor.Save(package, token);
        File.Delete(path);
    }
}
