// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using Mda.App;
using Yukiori.Application;
using Yukiori.Core;
using Yukiori.Formats;
using Yukiori.Formats.Pmx.Editing;
using Yukiori.Physics;
using Xunit;

namespace Mda.Integration.Tests;

public sealed partial class EditorClassicToonPackageTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    public void MissingCommonToonUsesDefaultSlotAndWritesCanonicalSeparateIndex(int width)
    {
        byte[] Encode(PmxToonMode mode, int index, bool flip = false)
        {
            var model = Model([Material(mode, index), Material(PmxToonMode.Common, 4), Material(PmxToonMode.Separate, 0)]);
            var header = new PmxHeader
            {
                Version = flip ? 2.1f : 2f, HeaderDataSize = 8, TextEncoding = PmxTextEncoding.Utf8, AdditionalUvCount = 0,
                VertexIndexSize = 1, TextureIndexSize = width, MaterialIndexSize = 1, BoneIndexSize = 1,
                MorphIndexSize = 1, RigidBodyIndexSize = 1
            };
            return PmxWriter.ToBytes(PmxModelCloner.CloneWith(model, header: header, morphs: flip
                ? [new PmxMorph { Name = "flip", EnglishName = "", ControlPanel = 1, Type = PmxMorphType.Flip }]
                : null));
        }

        var bytes = Encode(PmxToonMode.Common, 0);
        var last = Encode(PmxToonMode.Common, 9);
        int offset = Assert.Single(Enumerable.Range(0, bytes.Length), i => bytes[i] != last[i]);
        Assert.Equal(0, bytes[offset]);
        Assert.Equal(9, last[offset]);
        foreach (int code in new[] { 0, 9, 10, 254 })
        {
            bytes[offset] = (byte)code;
            var control = PmxReader.Read(new MemoryStream(bytes));
            Assert.Equal(code, control.Materials[0].ToonTextureIndex);
            if (code <= 9) Assert.Equal(bytes, PmxWriter.ToBytes(control));
            else
            {
                Assert.Throws<ArgumentException>(() => PmxOriginalStyleAdapter.FromRestPose(control));
                Assert.Throws<PmxFormatException>(() => PmxWriter.ToBytes(control));
            }
        }

        // A 2.0 layout can contain both a missing common toon and a 2.1 morph.
        var mixed = Encode(PmxToonMode.Common, 0, flip: true)[..^4];
        System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(mixed.AsSpan(4), 2f);
        mixed[offset] = 0xff;
        var upgraded = PmxReader.Read(new MemoryStream(mixed));
        Assert.Equal(Encode(PmxToonMode.Separate, -1, flip: true), PmxWriter.ToBytes(upgraded));

        bytes[offset] = 0xff;
        string directory = Path.Combine(MdaWorkRoot.Path("tests/toon-default"), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "model.pmx");
            File.WriteAllBytes(path, bytes);
            var model = PmxReader.Read(path);
            Assert.Equal(PmxToonMode.Separate, model.Materials[0].ToonMode);
            Assert.Equal(-1, model.Materials[0].ToonTextureIndex);
            Assert.Equal(3, model.Materials[0].FaceVertexCount);
            Assert.Equal("root", Assert.Single(model.Bones).Name);
            var calls = new List<int>();
            PmxOriginalStyleAdapter.FromRestPose(model, loadCommonToon: slot => { calls.Add(slot); return null; });
            Assert.Equal(new[] { 4 }, calls); // Only the second material requests a common toon.
            var canonical = PmxWriter.ToBytes(model);
            Assert.Equal(Encode(PmxToonMode.Separate, -1), canonical);
            Assert.Equal(-1, PmxReader.Read(new MemoryStream(canonical)).Materials[0].ToonTextureIndex);

            File.WriteAllBytes(Path.Combine(directory, "authored.bmp"), Bitmap());
            var asset = EditorProjectWorkspace.LoadModelAsset(path, Token);
            var id = Guid.NewGuid();
            var package = EditorClassicToonPackage.ReadPackage(new Resources(id, Bitmap()), Token)!;
            package.Apply(id, asset, path, Token); // Validates slots 0 and 5 against the authored model.
            Assert.Equal(bytes, File.ReadAllBytes(path));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void UsedOriginalImagesFreezeBeforeHostLoadAndSurviveMovedOriginalsAndDetachedResave()
    {
        string directory = Path.Combine(MdaWorkRoot.Path("compat/20261110/toon-package598"), "tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var model = Model();
            string sourcePath = Path.Combine(directory, "original.pmx");
            File.WriteAllBytes(sourcePath, PmxWriter.ToBytes(model));
            File.WriteAllBytes(Path.Combine(directory, "authored.bmp"), Bitmap());
            var composition = new SceneCompositionEditor();
            var asset = Load(sourcePath, Token);
            byte[] encoded = Bitmap();
            Guid id = Guid.NewGuid();
            var seed = EditorClassicToonPackage.ReadPackage(new Resources(id, encoded), Token)!;
            asset = seed.Apply(id, asset, sourcePath, Token);
            id = composition.Add("actor", sourcePath, ModelRole.Character, asset.Source).Id;
            seed = EditorClassicToonPackage.ReadPackage(new Resources(id, encoded), Token)!;
            var motion = SceneMotionAsset.FromMotion(new VmdMotion { ModelName = asset.Model.Name }, "motion.vmd");
            using var project = new SceneProjectSession(composition, new(),
                [new(id, asset.Model, motion.Motion, PhysicsEnabled: false, Asset: motion)], new NoPhysics());
            var toons = EditorClassicToonPackage.Capture(project, null, seed, Token);
            string first = Path.Combine(directory, "first.pmc"), second = Path.Combine(directory, "second.pmc");
            PmcProjectStore.Save(first, project, toons.CreateSaveOptions(project, new() { CacheDirectory = Path.Combine(directory, "save-cache") }, Token), Token);
            File.Delete(sourcePath); File.Delete(Path.Combine(directory, "authored.bmp"));
            EditorClassicToonPackage? frozen = null; int hostCalls = 0; string? currentPath = null;
            using var loaded = PmcProjectStore.Load(first, Path.Combine(directory, "cache"), (path, token) =>
            {
                Assert.NotNull(frozen); hostCalls++; currentPath = path; return Load(path, token);
            }, new NoPhysics(), new()
            {
                PackagePreflight = (context, token) => frozen = EditorClassicToonPackage.ReadPackage(context, token),
                ModelAssetTransform = (context, value) => frozen!.Apply(context.ObjectId, value,
                    currentPath!, Token)
            }, Token);
            Assert.Equal(1, hostCalls); frozen!.Validate(loaded.Session);
            Assert.Equal(new byte[] { 17, 34, 51, 255 }, loaded.Session.Objects[0].Source.Surface.Snapshot.Textures[
                loaded.Session.Objects[0].Source.Surface.Snapshot.Materials[0].ToonTexture].Rgba.ToArray());
            Assert.All(loaded.Session.Objects[0].Source.Surface.Snapshot.Materials, material =>
                Assert.Equal(new byte[] { 17, 34, 51, 255 }, loaded.Session.Objects[0].Source.Surface.Snapshot.Textures[material.ToonTexture].Rgba.ToArray()));
            using var snapshot = PmcProjectStore.CaptureSnapshot(loaded.Session,
                frozen.CreateSaveOptions(loaded.Session, new() { CacheDirectory = Path.Combine(directory, "save-cache") }, Token), Token);
            loaded.Dispose(); snapshot.Save(second, Token);
            using var reopened = PmcProjectStore.Load(second, Path.Combine(directory, "cache2"),
                (path, token) => { currentPath = path; return Load(path, token); }, new NoPhysics(), new()
            {
                PackagePreflight = (context, token) =>
                {
                    frozen = EditorClassicToonPackage.ReadPackage(context, token); Assert.NotNull(frozen);
                    Assert.Equal(encoded, context.ReadResource(Assert.Single(context.ResourcePaths)));
                },
                ModelAssetTransform = (context, value) => frozen!.Apply(context.ObjectId, value,
                    currentPath!, Token)
            }, Token);
            frozen!.Validate(reopened.Session);
            var broken = new Resources(id, encoded, schema: 99);
            Assert.Throws<InvalidDataException>(() => EditorClassicToonPackage.ReadPackage(broken, Token));
            Assert.Throws<InvalidDataException>(() => EditorClassicToonPackage.ReadPackage(new Resources(id, [1, 2, 3]), Token));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static SceneAnimationModelAsset Load(string path, CancellationToken token)
    {
        using var stream = File.OpenRead(path);
        return EditorProjectWorkspace.CreateModelAsset(PmxReader.Read(stream), path, token);
    }
    internal static byte[] Bitmap()
    {
        byte[] bytes = new byte[58];
        using var stream = new MemoryStream(bytes, writable: true); using var writer = new BinaryWriter(stream);
        writer.Write((byte)'B'); writer.Write((byte)'M'); writer.Write(58); writer.Write(0); writer.Write(54);
        writer.Write(40); writer.Write(1); writer.Write(1); writer.Write((short)1); writer.Write((short)24);
        writer.Write(0); writer.Write(4); writer.Write(0); writer.Write(0); writer.Write(0); writer.Write(0);
        writer.Write(new byte[] { 51, 34, 17, 0 }); return bytes;
    }
    internal static PmxModel Model(IReadOnlyList<PmxMaterial>? materials = null)
    {
        var template = EditorRecoveryPmaIntegrationTests.Model();
        return new()
        {
            Header = template.Header, Name = "portable toons", EnglishName = "", Comment = "", EnglishComment = "",
            Vertices = template.Vertices, Faces = [new(0, 1, 2), new(0, 1, 2), new(0, 1, 2)], Textures = ["authored.bmp"],
            Materials = materials ?? [Material(PmxToonMode.Separate, -1), Material(PmxToonMode.Common, 4), Material(PmxToonMode.Separate, 0)],
            Bones = template.Bones, Morphs = [], DisplayFrames = [], RigidBodies = [], Joints = [], SoftBodies = []
        };
    }
    private static PmxMaterial Material(PmxToonMode mode, int index) => new()
    {
        Name = "toon material", EnglishName = "", Diffuse = Vector4.One, Specular = Vector3.Zero,
        SpecularPower = 1, Ambient = Vector3.Zero, DrawMode = 0, EdgeColor = Vector4.One, EdgeSize = 0,
        TextureIndex = -1, SphereTextureIndex = -1, SphereMode = PmxSphereMode.None, ToonMode = mode,
        ToonTextureIndex = index, Memo = "", FaceVertexCount = 3
    };
    private sealed class Resources : IPmaPackageResources
    {
        private readonly byte[] bytes;
        public Resources(Guid id, byte[] bytes, int schema = 1, bool extraCommon = false)
        {
            this.bytes = bytes;
            string sha = Convert.ToHexString(SHA256.HashData(bytes));
            string path = EditorClassicToonPackage.ResourcePrefix + sha.ToLowerInvariant() + ".bin";
            ResourcePaths = [path];
            OptionalExtensions = new Dictionary<string, JsonElement>
            {
                [EditorClassicToonPackage.ExtensionName] = JsonSerializer.SerializeToElement(new
                {
                    schemaVersion = schema,
                    models = new[] { new { objectId = id, materials = new[]
                    { new { materialIndex = 0, slot = 0, imageSha256 = sha }, new { materialIndex = 1, slot = 5, imageSha256 = sha } }
                    .Concat(extraCommon ? [new { materialIndex = 2, slot = 5, imageSha256 = sha }] : []).ToArray() } },
                    images = new[] { new { sha256 = sha, authoredToken = "toon00.bmp", resourcePath = path } }
                })
            };
        }
        public string Format => PmcProjectStore.Format;
        public Guid ProjectId => Guid.Empty;
        public IReadOnlyDictionary<string, JsonElement> OptionalExtensions { get; }
        public IReadOnlyList<string> ResourcePaths { get; }
        public byte[] ReadResource(string path, long maxBytes = long.MaxValue) => bytes.ToArray();
    }
    private sealed class NoPhysics : IProjectPhysicsBackendProvider
    {
        public ICharacterPhysicsBackend CreateIndependent(ProjectPhysicsSettings settings, EditableSceneObject actor) => throw new InvalidOperationException();
        public ICharacterPhysicsMutableBackend CreateShared(ProjectPhysicsSettings settings) => throw new InvalidOperationException();
    }
}
