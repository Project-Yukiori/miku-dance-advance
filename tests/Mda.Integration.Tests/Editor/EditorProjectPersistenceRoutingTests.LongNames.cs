// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.IO.Compression;
using System.Numerics;
using Mda.App;
using Yukiori.Application;
using Yukiori.Formats;
using Yukiori.Formats.Pmx.Editing;
using Xunit;

namespace Mda.Integration.Tests;

public sealed partial class EditorProjectPersistenceRoutingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LongActorNamesSurviveRecoveryUndoAndResaveWithoutChangingVmdExport(bool classic)
    {
        using var files = new Fixture();
        string suffix = classic ? ".pmc" : ".pma";
        string source = files.Path("source" + suffix), copy = files.Path("copy" + suffix);
        string recovery = files.Path("recovery" + suffix);
        const string first = "abcdefghijklmno1", second = "abcdefghijklmno2", face = "表情🌸";
        var model = PmxModelCloner.CloneWith(EditorRecoveryPmaIntegrationTests.Model(),
            bones: [Bone(first), Bone(second)],
            morphs: [new() { Name = face, EnglishName = "", ControlPanel = 3, Type = PmxMorphType.Position,
                PositionOffsets = [new(0, Vector3.UnitY)] }]);
        var motion = new VmdMotion
        {
            ModelName = "recovery",
            BoneKeyframes =
            [
                new() { BoneName = first, Frame = 18, Translation = Vector3.UnitX, Interpolation = Enumerable.Repeat((byte)34, 64).ToArray() },
                new() { BoneName = second, Frame = 18, Translation = Vector3.UnitY }
            ],
            MorphKeyframes = [new() { MorphName = face, Frame = 19, Weight = 0.625f }]
        };
        byte[] original;
        using (var editor = Workspace())
        {
            var id = files.AddModel(editor, model, ModelRole.Character);
            editor.Save(source, Token);
            original = File.ReadAllBytes(source);
            editor.CommitMotion(id, motion);
            Assert.True(editor.Undo());
            Assert.Empty(Assert.Single(editor.Motions).Motion.BoneKeyframes);
            Assert.True(editor.Redo());
            using (var snapshot = editor.CaptureRecoverySnapshot(Token, true)) snapshot.Save(recovery, Token);
            editor.Save(copy, Token);
        }
        Assert.Equal(original, File.ReadAllBytes(source));
        foreach (var path in new[] { recovery, copy })
        {
            using var editor = Workspace();
            editor.Open(path, Token);
            var actor = Assert.Single(editor.Motions);
            Assert.Collection(actor.Motion.BoneKeyframes,
                a =>
                {
                    Assert.Equal(first, a.BoneName);
                    Assert.Equal(18u, a.Frame);
                    Assert.Equal(Vector3.UnitX, a.Translation);
                    Assert.All(a.Interpolation, value => Assert.Equal(34, value));
                },
                b => { Assert.Equal(second, b.BoneName); Assert.Equal(Vector3.UnitY, b.Translation); });
            var morph = Assert.Single(actor.Motion.MorphKeyframes);
            Assert.Equal(face, morph.MorphName);
            Assert.Equal(19u, morph.Frame);
            Assert.Equal(0.625f, morph.Weight);

            string external = files.Path("external.vmd");
            File.WriteAllText(external, "untouched");
            Assert.Throws<ArgumentException>(() => EditorProjectInterchange.ExportVmd(external, actor.Motion, token: Token));
            Assert.Equal("untouched", File.ReadAllText(external));
            editor.Save(path, Token);
            using var zip = ZipFile.OpenRead(path);
            var entry = zip.GetEntry("blobs/" + actor.Asset!.Sha256)!;
            using var stream = entry.Open();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            var bytes = buffer.ToArray();
            Assert.Throws<VmdFormatException>(() => SceneMotionAsset.FromBytes(bytes));
            Assert.Equal(first, SceneMotionAsset.FromActorBytes(model, bytes, "motion.vmd", new()).Motion.BoneKeyframes[0].BoneName);
            Assert.Throws<InvalidDataException>(() => SceneMotionAsset.FromActorBytes(
                EditorRecoveryPmaIntegrationTests.Model(), bytes, "motion.vmd", new()));
            var ambiguous = PmxModelCloner.CloneWith(model, bones: [Bone(first), Bone(first), Bone(second)]);
            Assert.Throws<InvalidDataException>(() => SceneMotionAsset.FromActorBytes(ambiguous, bytes, "motion.vmd", new()));
            byte[] future = bytes.ToArray();
            future["Yukiori.Motion\0"u8.Length]++;
            Assert.Throws<VmdFormatException>(() => SceneMotionAsset.FromActorBytes(model, future, "motion.vmd", new()));
            Assert.Throws<InvalidDataException>(() => SceneMotionAsset.FromActorBytes(model, bytes[..^1], "motion.vmd", new()));
        }

        EditorProjectWorkspace Workspace() => classic ? files.Workspace() :
            new EditorProjectWorkspace { PackageCacheDirectory = files.Path("cache") };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LongActorNamesRemainDetachedAcrossReplacementAndReopen(bool duplicate)
    {
        using var files = new Fixture();
        using var editor = new EditorProjectWorkspace { PackageCacheDirectory = files.Path("cache") };
        const string bone = "abcdefghijklmno1", face = "abcdefghijklmno2";
        var basis = EditorRecoveryPmaIntegrationTests.Model();
        PmxMorph Face() => new() { Name = face, EnglishName = "", ControlPanel = 3, Type = PmxMorphType.Position,
            PositionOffsets = [new(0, Vector3.UnitY)] };
        var model = PmxModelCloner.CloneWith(basis, bones: [Bone("root"), Bone(bone)], morphs: [Face()]);
        var replacement = duplicate
            ? PmxModelCloner.CloneWith(basis, bones: [Bone("root")], morphs: [Face(), Face()])
            : basis;
        var id = files.AddModel(editor, model, ModelRole.Character);
        var motion = new VmdMotion
        {
            ModelName = "recovery",
            BoneKeyframes = [new() { BoneName = "root" }, new() { BoneName = bone, Frame = 2, Translation = Vector3.UnitX }],
            MorphKeyframes = [new() { MorphName = face, Frame = 3, Weight = .625f }]
        };
        editor.CommitMotion(id, motion);
        string path = files.Path("replacement.pmx");
        // Duplicate bones are rejected by the rig independently of motion detachment.
        var invalid = PmxModelCloner.CloneWith(model, bones: [Bone("root"), Bone(bone), Bone(bone)]);
        File.WriteAllBytes(path, PmxWriter.ToBytes(invalid));
        var invalidPlan = editor.Session!.PrepareModelReplacement(id, path,
            EditorProjectWorkspace.CreateModelAsset(invalid, path, Token), Token);
        Assert.Throws<SceneActorAnimationException>(() => editor.ApplyModelReplacement(invalidPlan, false, false, Token));
        Assert.Null(Assert.Single(editor.Motions).Detachment);
        File.WriteAllBytes(path, PmxWriter.ToBytes(replacement));
        var asset = EditorProjectWorkspace.CreateModelAsset(replacement, path, Token);
        var plan = editor.Session!.PrepareModelReplacement(id, path, asset, Token);
        editor.ApplyModelReplacement(plan, false, false, Token);
        var detached = Assert.Single(editor.Motions);
        Assert.Contains(bone, detached.Detachment!.BoneNames);
        Assert.Contains(face, detached.Detachment.MorphNames);
        string project = files.Path("detached.pma");
        editor.Save(project, Token);
        using var reopened = new EditorProjectWorkspace { PackageCacheDirectory = files.Path("reopened") };
        reopened.Open(project, Token);
        var actor = Assert.Single(reopened.Motions);
        Assert.Equal(detached.Asset!.Sha256, actor.Asset!.Sha256);
        Assert.Contains(bone, actor.Detachment!.BoneNames);
        Assert.Contains(face, actor.Detachment.MorphNames);
        Assert.Equal(Vector3.UnitX, actor.Motion.BoneKeyframes.Single(key => key.BoneName == bone).Translation);
        Assert.Equal(.625f, Assert.Single(actor.Motion.MorphKeyframes).Weight);
        reopened.SetMotionHeader(actor.ObjectId, "detached");
        reopened.Save(files.Path("resaved.pma"), Token);
        var active = actor.Detachment.Filter(actor.Motion);
        Assert.Equal("root", Assert.Single(active.BoneKeyframes).BoneName);
        Assert.Empty(active.MorphKeyframes);
        Assert.Throws<ArgumentException>(() => SceneMotionAsset.FromActorMotion(replacement, motion, "motion.vmd", new()));
        Assert.Throws<ArgumentException>(() => SceneMotionAsset.FromActorMotion(replacement, motion, "motion.vmd", new(),
            new SceneMotionDetachment([bone], [], [], [])));
        Assert.Throws<ArgumentException>(() => SceneMotionAsset.FromActorMotion(replacement, motion, "motion.vmd", new(),
            new SceneMotionDetachment([], [face], [], [])));
        string original = files.Path("model.pmx");
        var restore = reopened.Session!.PrepareModelReplacement(actor.ObjectId, original,
            EditorProjectWorkspace.CreateModelAsset(model, original, Token), Token);
        reopened.ApplyModelReplacement(restore, true, false, Token);
        Assert.Null(Assert.Single(reopened.Motions).Detachment);
    }


    private static PmxBone Bone(string name) => new()
    {
        Name = name, EnglishName = "", Position = Vector3.Zero, DeformDepth = 0, ParentIndex = -1,
        Flags = PmxBoneFlags.AllowRotate | PmxBoneFlags.AllowTranslate
    };
}
