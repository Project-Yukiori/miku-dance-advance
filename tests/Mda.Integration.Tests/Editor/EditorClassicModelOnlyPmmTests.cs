// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Reflection;
using Mda.App;
using Yukiori.Application;
using Yukiori.Formats;
using Yukiori.ViewOutput;
using Xunit;

namespace Mda.Integration.Tests;

public sealed partial class EditorClassicToonPackageTests
{
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(17)]
    [InlineData(-2)]
    public void ClassicPmmWithoutAccessoriesKeepsModelAndValidatesCut(int cut)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            string source = root.CreateSubdirectory("source").FullName;
            var toon = Material(PmxToonMode.Separate, 0);
            File.WriteAllBytes(Path.Combine(source, "actor.pmx"), PmxWriter.ToBytes(Model([toon, toon, toon])));
            File.WriteAllBytes(Path.Combine(source, "authored.bmp"), Bitmap());
            string path = Path.Combine(source, "scene.pmm");
            File.WriteAllBytes(path, PmmWriter.ToBytes(ModelOnlyDocument(cut)));
            var plan = PmmProjectReader.Prepare(path, cancellationToken: Token)
                .ConfirmRoles(new Dictionary<int, ModelPurpose> { [0] = new(ModelRole.Character) });
            Assert.Empty(EditorProjectInterchange.InspectClassicPmmSupport(plan));

            string Identity(string file)
            {
                string name = Path.Combine(root.FullName, file);
                File.WriteAllBytes(name, [1]);
                return name;
            }
            var runtime = new EditorCompatibilityRuntimeSource(Identity("Mda.D3D9.Compatibility.dll"),
                Identity("d3dx9_43.dll"), Identity("d3dcompiler_43.dll"));
            var factory = DispatchProxy.Create<IClassicCompatRuntimeFactory, NotesProjectRoundTripTests.NoEffectsFactory>();
            var engine = new EditorClassicRenderEngine(runtime, root.FullName, compatFactory: factory);
            EditorPmmCandidate Import() => EditorProjectInterchange.CreateClassicPmmCandidate(plan,
                (m, token) => EditorProjectWorkspace.CreateModelAsset(m.Model, m.Path, token), new NoPhysics(), engine, token: Token);
            if (cut < -1)
            {
                Assert.Contains("accessory cut", Assert.Throws<NotSupportedException>(Import).Message);
                return;
            }

            void Check(EditorProjectWorkspace workspace)
            {
                Assert.Null(Assert.IsType<EditorClassicDocumentState>(workspace.ProjectMetadata).AccessoryAssets);
                var session = workspace.Session!;
                Assert.Empty(session.Accessories);
                var snapshot = session.CaptureRenderSnapshot();
                Assert.Equal(cut, snapshot.AccessoryIndexAfterModels);
                Assert.Equal(Assert.Single(session.Objects).Id, Assert.Single(snapshot.MixedDrawOrder).ObjectId);
            }
            string target = Path.Combine(root.FullName, "scene.pmc");
            using (var candidate = Import())
            using (var editor = new EditorProjectWorkspace(engine) { PackageCacheDirectory = Path.Combine(root.FullName, "first") })
            {
                editor.Adopt(candidate);
                Check(editor);
                editor.Save(target, Token);
            }
            Directory.Move(source, Path.Combine(root.FullName, "offline"));
            using var reader = new EditorProjectWorkspace(engine) { PackageCacheDirectory = Path.Combine(root.FullName, "second") };
            reader.Open(target, Token);
            Check(reader);
        }
        finally { root.Delete(recursive: true); }
    }

    private static PmmDocument ModelOnlyDocument(int cut) => new()
    {
        AnsiCodePage = 932, PanelStates = new byte[7], OutputWidth = 640, OutputHeight = 480, CameraFov = 30,
        Models = [new()
        {
            Name = new(0, "actor", []), Path = new(0, "actor.pmx", []), BoneNames = [new(0, "root", [])],
            SelectedMorphIndices = [-1, -1, -1, -1], Visible = true,
            InitialBoneKeyframes = [new() { Rotation = Quaternion.Identity, Interpolation = new byte[16] }],
            InitialModelKeyframe = new() { Visible = true },
            BoneStates = [new(0, Vector3.Zero, Quaternion.Identity, false, false, 0)]
        }],
        Camera = new() { Position = new(0, 0, -10), Perspective = true,
            InitialKeyframe = new() { Distance = -10, Perspective = true, Interpolation = new byte[24], Fov = 30,
                ParentModelIndex = -1, ParentBoneIndex = -1 } },
        Light = new() { Color = Vector3.One, Direction = -Vector3.UnitY,
            InitialKeyframe = new() { Color = Vector3.One, Direction = -Vector3.UnitY } },
        Settings = new() { CameraLookAtModelIndex = -1, EdgeColorRgb = new int[3], UnknownMatrix = new byte[64],
            PreferredFps = 30, AccessoryIndexAfterModels = cut },
        Gravity = new() { InitialKeyframe = new() { Acceleration = 1, Direction = -Vector3.UnitY } }
    };
}
