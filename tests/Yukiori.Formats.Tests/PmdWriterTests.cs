// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Text.Json;
using Yukiori.Core;
using Xunit;

namespace Yukiori.Formats.Tests;

public sealed class PmdWriterTests
{
    [Theory]
    [InlineData("name", 20)]
    [InlineData("comment", 256)]
    [InlineData("bones[0].name", 20)]
    [InlineData("materials[0].texture", 20)]
    public void FixedTextRejectsTruncationAndRetainsOnlyUnchangedAliases(string field, int width)
    {
        string marker = new('A', width);
        var model = new PmdModel(field == "name" ? marker : "header", [], [],
            [new(Vector4.One, default, default, 0, field.StartsWith("materials") ? marker : "image", 0, 0)],
            [new(field.StartsWith("bones") ? marker : "bone", -1, default)], 0)
        { Comment = field == "comment" ? marker : "" };
        var bytes = PmdWriter.ToBytes(model);
        int offset = bytes.AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes(marker));
        Assert.True(offset >= 0);
        bytes[offset + width - 1] = 0x82;
        var error = Assert.Throws<InvalidDataException>(() => PmdReader.Read(new MemoryStream(bytes)));
        Assert.Contains(field, error.Message);
        Assert.IsType<System.Text.DecoderFallbackException>(error.InnerException);

        bytes[offset + width - 2] = 0x87;
        bytes[offset + width - 1] = 0x90;
        var parsed = PmdReader.Read(new MemoryStream(bytes));
        Assert.Equal(bytes, PmdWriter.ToBytes(parsed with { }));
        var changed = parsed with
        {
            Name = "new", Comment = "new", Bones = [parsed.Bones[0] with { Name = "new" }],
            Materials = [parsed.Materials[0] with { Texture = "new" }]
        };
        Assert.Equal("new"u8.ToArray(), PmdWriter.ToBytes(changed).AsSpan(offset, 3).ToArray());
        bytes[offset] = 0;
        bytes[offset + 1] = 0x82;
        Assert.Equal(0, PmdWriter.ToBytes(PmdReader.Read(new MemoryStream(bytes)))[offset]);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(27)]
    public void ModelEqualityIgnoresAliasSpellingAndPreservesArrayIdentity(int offset)
    {
        byte[] bytes = PmdWriter.ToBytes(Rich() with { Name = "≒", Comment = "≒" });
        var canonical = PmdReader.Read(new MemoryStream(bytes));
        bytes[offset] = 0x87;
        bytes[offset + 1] = 0x90;
        var alias = PmdReader.Read(new MemoryStream(bytes));
        var shared = alias with
        {
            Vertices = canonical.Vertices, Indices = canonical.Indices, Materials = canonical.Materials,
            Bones = canonical.Bones, IkChains = canonical.IkChains, Morphs = canonical.Morphs,
            MorphDisplay = canonical.MorphDisplay, BoneDisplayFrames = canonical.BoneDisplayFrames,
            ToonTextures = canonical.ToonTextures, RigidBodies = canonical.RigidBodies, Joints = canonical.Joints,
            UnknownTailData = canonical.UnknownTailData
        };
        Assert.Equal(canonical, shared);
        Assert.Equal(canonical.GetHashCode(), shared.GetHashCode());
        Assert.Contains(shared, new HashSet<PmdModel> { canonical });
        Assert.Equal(canonical with { Name = "a", Comment = "b" }, shared with { Name = "a", Comment = "b" });
        Assert.NotEqual(canonical, alias);
        Assert.NotEqual(canonical, shared with { Bones = [.. shared.Bones] });
        Assert.NotEqual(canonical, shared with { Comment = "new" });
        Assert.Equal(bytes, PmdWriter.ToBytes(shared));
    }

    [Fact]
    public void OriginalSpellingsFollowBoneAndMaterialWhenReordered()
    {
        ModelMaterial material = new(Vector4.One, default, default, 0, "≒", 0, 0);
        var model = new PmdModel("header", [], [], [material, material],
            [new("≒", -1, default), new("≒", -1, default)], 0);
        byte[] bytes = PmdWriter.ToBytes(model);
        // Fixed layout with no geometry. Material records are 70 bytes, bones 39.
        const int texture = 345, bone = 437;
        foreach (int index in new[] { texture, bone })
        {
            Assert.Equal(new byte[] { 0x81, 0xe0 }, bytes.AsSpan(index, 2).ToArray());
            bytes[index] = 0x87;
            bytes[index + 1] = 0x90;
        }
        var read = PmdReader.Read(new MemoryStream(bytes));
        var again = PmdReader.Read(new MemoryStream(bytes));
        Assert.Equal(again.Materials[0].GetHashCode(), read.Materials[0].GetHashCode());
        Assert.Equal(again.Bones[0].GetHashCode(), read.Bones[0].GetHashCode());
        Assert.Contains(again.Materials[0], new HashSet<ModelMaterial> { read.Materials[0] });
        Assert.Contains(again.Bones[0], new HashSet<ModelBone> { read.Bones[0] });
        Assert.Equal(read.Materials[0], read.Materials[1]);
        Assert.Equal(read.Bones[0], read.Bones[1]);
        Assert.Equal(read.Materials[0] with { Texture = "edited" }, read.Materials[1] with { Texture = "edited" });
        Assert.Equal(read.Bones[0] with { Name = "edited" }, read.Bones[1] with { Name = "edited" });
        Assert.NotEqual(read.Materials[0], read.Materials[1] with { Texture = "edited" });
        Assert.NotEqual(read.Bones[0], read.Bones[1] with { Name = "edited" });
        var reordered = read with { Materials = [read.Materials[1], read.Materials[0]], Bones = [read.Bones[1], read.Bones[0]] };
        var encoded = PmdWriter.ToBytes(reordered);
        Assert.Equal(0x81, encoded[texture]);
        Assert.Equal(0x87, encoded[texture + 70]);
        Assert.Equal(0x81, encoded[bone]);
        Assert.Equal(0x87, encoded[bone + 39]);
    }

    [Fact]
    public void FullModelRetainsAllRepresentedFieldsAndUnknownTrailer()
    {
        var model = Rich();
        byte[] bytes = PmdWriter.ToBytes(model);
        var read = PmdReader.Read(new MemoryStream(bytes));
        Assert.Equal(Json(model), Json(read));
        Assert.Equal(bytes, PmdWriter.ToBytes(read));
        Assert.Equal(new byte[] { 0x91, 0x82 }, read.UnknownTailData);
        Assert.Equal(new Vector3(-1, -2, -3), read.Vertices[0].Position);
        Assert.Equal(.37f, read.Vertices[0].Weight0);
    }

    [Fact]
    public void PrefixOnlyModelDoesNotInventAnimationOrExtensions()
    {
        var model = Prefix();
        var read = PmdReader.Read(new MemoryStream(PmdWriter.ToBytes(model)));
        Assert.False(read.HasAnimationTail); Assert.False(read.HasEnglishExtension);
        Assert.False(read.HasToonExtension); Assert.False(read.HasPhysicsExtension);
        Assert.Equal(Json(model), Json(read));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void OptionalExtensionBoundariesRemainReadable(int extension)
    {
        var model = Rich() with { HasEnglishExtension = extension >= 1, HasToonExtension = extension >= 2,
            HasPhysicsExtension = false, RigidBodies = [], Joints = [], UnknownTailData = [], UnparsedTailBytes = 0,
            EnglishName = extension >= 1 ? "English" : "", EnglishComment = extension >= 1 ? "comment-en" : "" };
        if (extension == 0) model = model with { Bones = model.Bones.Select(b => b with { EnglishName = "" }).ToArray(),
            Morphs = model.Morphs.Select(m => m with { EnglishName = "" }).ToArray(),
            BoneDisplayFrames = model.BoneDisplayFrames.Select(f => f with { EnglishName = "" }).ToArray() };
        var read = PmdReader.Read(new MemoryStream(PmdWriter.ToBytes(model)));
        Assert.Equal(Json(model), Json(read));
    }

    [Theory]
    [InlineData("123456789012345678901")]
    [InlineData("🙂")]
    [InlineData("bad\0name")]
    public void OverlongUnencodableAndEmbeddedNulNamesRejectWithoutTouchingOutput(string name)
    {
        using var output = new MemoryStream(); output.Write([1, 2, 3]); output.Position = 1;
        Assert.Throws<InvalidDataException>(() => PmdWriter.Write(output, Prefix() with { Name = name }));
        Assert.Equal(new byte[] { 1, 2, 3 }, output.ToArray()); Assert.Equal(1, output.Position);
    }

    [Fact]
    public void WritesAtCurrentPositionAndLeavesCallerStreamOpen()
    {
        using var output = new MemoryStream(); output.WriteByte(0xCC);
        byte[] expected = PmdWriter.ToBytes(Prefix()); PmdWriter.Write(output, Prefix());
        Assert.True(output.CanWrite); Assert.Equal(new byte[] { 0xCC }.Concat(expected), output.ToArray());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void InvalidOrUnrepresentedValuesRejectInsteadOfLosingData(int mode)
    {
        var model = Rich();
        model = mode switch
        {
            0 => model with { Vertices = [model.Vertices[0] with { Position = new(float.NaN, 0, 0) }, model.Vertices[1], model.Vertices[2]] },
            1 => model with { Vertices = [model.Vertices[0] with { Weight0 = .123f }, model.Vertices[1], model.Vertices[2]] },
            2 => model with { Materials = [model.Materials[0] with { StartIndex = 1 }] },
            3 => model with { HasPhysicsExtension = false },
            _ => model with { UnparsedTailBytes = 7 }
        };
        Assert.Throws<InvalidDataException>(() => PmdWriter.ToBytes(model));
    }

    [Fact]
    public void OmittedEnglishExtensionCannotDiscardEnglishMetadata()
        => Assert.Throws<InvalidDataException>(() => PmdWriter.ToBytes(Rich() with { HasEnglishExtension = false }));

    [Fact]
    public void OmittedAnimationTailCannotDiscardIkOrMorphData()
        => Assert.Throws<InvalidDataException>(() => PmdWriter.ToBytes(Rich() with { HasAnimationTail = false }));

    private static string Json(PmdModel model) => JsonSerializer.Serialize(model, new JsonSerializerOptions { IncludeFields = true });
    private static PmdModel Prefix() => new("モデル", [new(new(-1, -2, -3), Vector3.UnitY, new(.2f, .4f), 0, 1, .37f),
        new(Vector3.UnitX, Vector3.UnitY, Vector2.Zero, 0, 1, .5f), new(Vector3.UnitZ, Vector3.UnitY, Vector2.One, 0, 1, 1)],
        [0, 1, 2], [new(Vector4.One, Vector3.One, Vector3.Zero, 5, "tex.png", 0, 3) { EdgeFlag = 1, ToonIndex = 2 }],
        [new("センター", -1, Vector3.Zero) { TailIndex = 1, Type = 1 }, new("骨", 0, Vector3.UnitY) { Type = 0 }], 0)
        { Comment = "comment" };

    private static PmdModel Rich()
    {
        var model = Prefix();
        return model with { HasAnimationTail = true, HasEnglishExtension = true, HasToonExtension = true, HasPhysicsExtension = true,
            EnglishName = "English", EnglishComment = "comment-en",
            Bones = [model.Bones[0] with { EnglishName = "root-en" }, model.Bones[1] with { EnglishName = "bone-en" }],
            IkChains = [new(0, 1, 40, .3f, [1])],
            Morphs = [new("base", 0, [new(2, Vector3.UnitZ)]), new("笑い", 3, [new(0, new(-.2f, .3f, .4f))]) { EnglishName = "smile" }],
            MorphDisplay = [1], BoneDisplayFrames = [new("センター", [0]), new("body", [1]) { EnglishName = "body-en" }],
            RigidBodies = [new("body", -1, 3, 0x1234, 1, Vector3.One, new(-1, -2, -3), new(.1f, .2f, .3f), 1, .1f, .2f, .3f, .4f, 2)],
            Joints = [new("joint", 0, -1, Vector3.UnitY, Vector3.Zero, -Vector3.One, Vector3.One,
                -Vector3.One, Vector3.One, new(1, 2, 3), new(3, 2, 1))], UnknownTailData = [0x91, 0x82], UnparsedTailBytes = 2 };
    }
}
