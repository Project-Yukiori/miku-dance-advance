// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using Yukiori.Formats;
using Xunit;

namespace Yukiori.Formats.Tests;

public sealed class PmxWriterTests
{
    // Independent PMX 2.0 literal: 17-byte header, four empty strings,
    // nine empty sections. No serializer or fixture builder supplies these bytes.
    private static byte[] EmptyLiteral => Convert.FromHexString(
        "504D582000000040080100010101010101" +
        "00000000000000000000000000000000" +
        "000000000000000000000000000000000000000000000000000000000000000000000000");

    [Fact]
    public void EmptyModelMatchesIndependentLiteralAndLeavesCallerStreamOpen()
    {
        PmxModel model = Read(EmptyLiteral);
        using var output = new MemoryStream();
        output.WriteByte(0xCC);
        PmxWriter.Write(output, model);
        Assert.Equal(new byte[] { 0xCC }.Concat(EmptyLiteral), output.ToArray());
        Assert.True(output.CanWrite);
        Assert.Equal(69, EmptyLiteral.Length);
    }

    [Fact]
    public void RichFixturePreservesAllRepresentedSectionsAndOriginalBytes()
    {
        byte[] original = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,
            "Fixtures", "rich-w1-uv4.pmx"));
        PmxModel model = Read(original);
        string before = JsonSerializer.Serialize(model);
        byte[] exported = PmxWriter.ToBytes(model);
        Assert.Equal(before, JsonSerializer.Serialize(Read(exported)));
        Assert.Equal(before, JsonSerializer.Serialize(model));
        Assert.Equal(original, exported);
        Assert.Contains(model.Vertices, x => x.WeightType == PmxVertexWeightType.Qdef);
        Assert.Equal(8, model.Morphs.Select(x => x.Type).Distinct().Count());
        Assert.NotEmpty(model.SoftBodies);
    }

    [Theory]
    [InlineData(PmxMorphType.AdditionalUv1)]
    [InlineData(PmxMorphType.AdditionalUv2)]
    [InlineData(PmxMorphType.AdditionalUv3)]
    [InlineData(PmxMorphType.AdditionalUv4)]
    public void EachAdditionalUvMorphChannelRetainsAllFourComponents(PmxMorphType type)
    {
        var rich = Read(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "rich-w1-uv4.pmx")));
        var model = Copy(rich, morphs: rich.Morphs.Append(new PmxMorph { Name = "channel", EnglishName = "", ControlPanel = 0, Type = type,
            UvOffsets = [new(0, new(.1f, -.2f, .3f, -.4f))] }).ToArray());
        var restored = Read(PmxWriter.ToBytes(model));
        Assert.Equal(type, restored.Morphs[^1].Type);
        Assert.Equal(model.Morphs[^1].UvOffsets, restored.Morphs[^1].UvOffsets);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void UnicodeNamesUseExplicitEncodingAndByteLengths(byte encoding)
    {
        PmxModel source = Read(EmptyLiteral);
        PmxModel model = Copy(source, header: Header(encoding: (PmxTextEncoding)encoding), name: "中😀");
        byte[] bytes = PmxWriter.ToBytes(model);
        Assert.Equal(encoding, bytes[9]);
        Assert.Equal("中😀", Read(bytes).Name);
        Assert.Equal(encoding == 0 ? 6 : 7, BitConverter.ToInt32(bytes, 17));
    }

    [Theory]
    [InlineData(1, 256, 255)]
    [InlineData(2, 65536, 65535)]
    [InlineData(4, 257, 256)]
    public void VertexIndexHighBitIsUnsigned(int width, int count, int index)
    {
        PmxModel empty = Read(EmptyLiteral);
        var vertices = Enumerable.Repeat(Vertex(), count).ToArray();
        var material = Material();
        PmxModel model = Copy(empty, header: Header(vertexWidth: width), vertices: vertices,
            faces: [new(0, 0, index)], materials: [material]);
        Assert.Equal(index, Read(PmxWriter.ToBytes(model)).Faces[0].C);
    }

    [Theory]
    [InlineData(1, 128)]
    [InlineData(2, 32768)]
    public void SignedReferenceOverflowCannotAliasSentinel(int width, int index)
    {
        PmxModel source = Read(EmptyLiteral);
        var bones = Enumerable.Repeat(Bone(), index + 1).ToArray();
        var vertex = Vertex(index);
        PmxModel model = Copy(source, header: Header(boneWidth: width), vertices: [vertex], bones: bones);
        Assert.Contains("boneIndices", Assert.Throws<PmxFormatException>(() => PmxWriter.ToBytes(model)).Field);
    }

    [Theory]
    [InlineData("version")]
    [InlineData("headerSize")]
    [InlineData("indexWidth")]
    [InlineData("encoding")]
    [InlineData("additionalUv")]
    [InlineData("nul")]
    [InlineData("surrogate")]
    [InlineData("nonFinite")]
    [InlineData("badIndex")]
    [InlineData("unusedWeight")]
    [InlineData("unusedMorph")]
    public void InvalidInputFailsBeforeTouchingCallerStream(string kind)
    {
        PmxModel empty = Read(EmptyLiteral);
        PmxModel model = kind switch
        {
            "version" => Copy(empty, header: Header(version: 3)),
            "headerSize" => Copy(empty, header: Header(headerSize: 9)),
            "indexWidth" => Copy(empty, header: Header(vertexWidth: 3)),
            "encoding" => Copy(empty, header: Header(encoding: (PmxTextEncoding)9)),
            "additionalUv" => Copy(empty, header: Header(additionalUv: 5)),
            "nul" => Copy(empty, name: "a\0b"),
            "surrogate" => Copy(empty, name: "\uD800"),
            "nonFinite" => Copy(empty, vertices: [Vertex(position: new(float.NaN, 0, 0))]),
            "badIndex" => Copy(empty, vertices: [Vertex(8)]),
            "unusedWeight" => Copy(empty, vertices: [Vertex(weights: [1, 1, 0, 0])]),
            "unusedMorph" => Copy(empty, morphs: [new PmxMorph
            {
                Name = "x", EnglishName = "", ControlPanel = 1, Type = PmxMorphType.Group,
                PositionOffsets = [new(0, Vector3.One)],
            }]),
            _ => throw new InvalidOperationException(),
        };
        using var output = new MemoryStream();
        output.Write([1, 2, 3]);
        output.Position = 1;
        Assert.Throws<PmxFormatException>(() => PmxWriter.Write(output, model));
        Assert.Equal(1, output.Position);
        Assert.Equal(new byte[] { 1, 2, 3 }, output.ToArray());
    }

    [Fact]
    public void Version20RefusesQdefFlipImpulseAndSoftBodyInsteadOfDroppingThem()
    {
        PmxModel rich = Read(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,
            "Fixtures", "rich-w1-uv4.pmx")));
        PmxModel downgraded = Copy(rich, header: Header());
        Assert.Throws<PmxFormatException>(() => PmxWriter.ToBytes(downgraded));
        var empty = Read(EmptyLiteral);
        foreach (PmxMorphType type in new[] { PmxMorphType.Flip, PmxMorphType.Impulse })
        {
            Assert.Throws<PmxFormatException>(() => PmxWriter.ToBytes(Copy(empty,
                morphs: [new() { Name = "", EnglishName = "", ControlPanel = 0, Type = type }])));
        }
        Assert.Throws<PmxFormatException>(() => PmxWriter.ToBytes(Copy(empty, softBodies: rich.SoftBodies)));
    }

    [Fact]
    public void MislabelledRichModelKeepsOffsetsAndRequiresVersion21OnResave()
    {
        var rich = Read(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "rich-w1-uv4.pmx")));
        var canonical = PmxWriter.ToBytes(Copy(rich, softBodies: []));
        var input = canonical[..^4]; // The original 2.0 layout ends after joints.
        BinaryPrimitives.WriteSingleLittleEndian(input.AsSpan(4), 2f);
        var original = input.ToArray();
        var loaded = Read(input);
        Assert.Equal(original, input);
        Assert.Equal(2.1f, loaded.Header.Version);
        Assert.Contains(loaded.Morphs, morph => morph.FlipOffsets.Count > 0);
        Assert.Equal(canonical, PmxWriter.ToBytes(loaded));
        Assert.Equal(canonical, PmxWriter.ToBytes(Read(canonical)));
    }

    [Fact]
    public void FlipAloneRequiresUpgradeWithoutRelaxingTheWriter()
    {
        var source = Copy(Read(EmptyLiteral), morphs: [
            new() { Name = "base", EnglishName = "", ControlPanel = 1, Type = PmxMorphType.Position },
            new() { Name = "flip", EnglishName = "", ControlPanel = 1, Type = PmxMorphType.Flip, FlipOffsets = [new(0, .25f)] }
        ]);
        Assert.Throws<PmxFormatException>(() => PmxWriter.ToBytes(source));
        var expected = PmxWriter.ToBytes(Copy(source, header: Header(2.1f)));
        var input = expected[..^4];
        BinaryPrimitives.WriteSingleLittleEndian(input.AsSpan(4), 2f);
        Assert.Equal(expected, PmxWriter.ToBytes(Read(input)));
    }

    [Fact]
    public void VersionTolerancePreservesLegacyEndButNeverAcceptsPartialSoftBodyCounts()
    {
        foreach (float version in new[] { float.BitDecrement(2.1f), 2.1f, float.BitIncrement(2.1f) })
        {
            var bytes = EmptyLiteral.Concat(new byte[4]).ToArray();
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(4), version);
            for (int missing = 1; missing <= 4; missing++)
            {
                if (version < 2.1f && missing == 4) continue;
                Assert.Throws<PmxFormatException>(() => Read(bytes[..^missing]));
            }
            var canonical = PmxWriter.ToBytes(Copy(Read(EmptyLiteral), header: Header(2.1f)));
            Assert.Equal(canonical, PmxWriter.ToBytes(Read(bytes)));
            if (version < 2.1f) Assert.Equal(canonical, PmxWriter.ToBytes(Read(bytes[..^4])));
        }
        foreach (float version in new[] { float.BitDecrement(2f), float.BitIncrement(2f) })
        {
            var bytes = EmptyLiteral;
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(4), version);
            Assert.Equal(EmptyLiteral, PmxWriter.ToBytes(Read(bytes)));
        }
    }

    [Theory]
    [InlineData("header.version", 4, 1)]
    [InlineData("vertices[0].position", 37, 3)]
    [InlineData("vertices[0].uv", 61, 2)]
    [InlineData("vertices[0].edgeScale", 71, 1)]
    [InlineData("materials[0].diffuse", 174, 4)]
    public void FloatFieldsRejectNonFiniteComponentsAfterReadingTheWholeField(string field, int start, int count)
    {
        var model = Copy(Read(EmptyLiteral), vertices: [Vertex(0), Vertex(0), Vertex(0)], faces: [new(0, 1, 2)],
            materials: [Material()], bones: [Bone()]);
        var bytes = PmxWriter.ToBytes(model);
        Assert.Equal(bytes, PmxWriter.ToBytes(Read(bytes)));
        for (int c = 0; c < count; c++)
        foreach (float value in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            var input = bytes.ToArray();
            int offset = start + c * sizeof(float);
            BinaryPrimitives.WriteSingleLittleEndian(input.AsSpan(offset), value);
            var error = Assert.Throws<PmxFormatException>(() => Read(input));
            Assert.Equal(field, error.Field);
            Assert.Equal(offset, error.Offset);
        }

        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(start), float.NaN);
        using var shortRead = new ShortFieldStream(bytes, start + count * sizeof(float) - 1);
        var truncated = Assert.Throws<PmxFormatException>(() => PmxReader.Read(shortRead));
        Assert.Equal(field, truncated.Field);
        Assert.Equal(start, truncated.Offset);
        Assert.IsType<EndOfStreamException>(truncated.InnerException);
    }

    private sealed class ShortFieldStream(byte[] bytes, int available)
        : MemoryStream(bytes, 0, available, writable: false)
    {
        public override long Length { get; } = bytes.Length;
    }

    private static PmxModel Read(byte[] bytes)
    {
        using var input = new MemoryStream(bytes, writable: false);
        return PmxReader.Read(input);
    }

    private static PmxHeader Header(float version = 2, int headerSize = 8,
        PmxTextEncoding encoding = PmxTextEncoding.Utf8, int additionalUv = 0,
        int vertexWidth = 1, int boneWidth = 1) => new()
    {
        Version = version, HeaderDataSize = headerSize, TextEncoding = encoding,
        AdditionalUvCount = additionalUv, VertexIndexSize = vertexWidth, BoneIndexSize = boneWidth,
        TextureIndexSize = 1, MaterialIndexSize = 1, MorphIndexSize = 1, RigidBodyIndexSize = 1,
    };

    private static PmxVertex Vertex(int bone = -1, Vector3 position = default, float[]? weights = null) => new()
    {
        Position = position, Normal = Vector3.UnitY, Uv = default, AdditionalUvs = [],
        WeightType = PmxVertexWeightType.Bdef1, BoneIndices = [bone, -1, -1, -1],
        BoneWeights = weights ?? [1, 0, 0, 0], EdgeScale = 1,
    };

    private static PmxBone Bone() => new()
    {
        Name = "", EnglishName = "", Position = default, ParentIndex = -1, DeformDepth = 0,
        Flags = PmxBoneFlags.None,
    };

    private static PmxMaterial Material() => new()
    {
        Name = "", EnglishName = "", Diffuse = Vector4.One, Specular = default,
        SpecularPower = 0, Ambient = default, DrawMode = default, EdgeColor = default,
        EdgeSize = 0, TextureIndex = -1, SphereTextureIndex = -1, SphereMode = default,
        ToonMode = default, ToonTextureIndex = -1, Memo = "", FaceVertexCount = 3,
    };

    private static PmxModel Copy(PmxModel x, PmxHeader? header = null, string? name = null,
        IReadOnlyList<PmxVertex>? vertices = null, IReadOnlyList<PmxTriangle>? faces = null,
        IReadOnlyList<PmxMaterial>? materials = null, IReadOnlyList<PmxBone>? bones = null,
        IReadOnlyList<PmxMorph>? morphs = null, IReadOnlyList<PmxSoftBody>? softBodies = null) => new()
    {
        Header = header ?? x.Header, Name = name ?? x.Name, EnglishName = x.EnglishName,
        Comment = x.Comment, EnglishComment = x.EnglishComment, Vertices = vertices ?? x.Vertices,
        Faces = faces ?? x.Faces, Textures = x.Textures, Materials = materials ?? x.Materials,
        Bones = bones ?? x.Bones, Morphs = morphs ?? x.Morphs, DisplayFrames = x.DisplayFrames,
        RigidBodies = x.RigidBodies, Joints = x.Joints, SoftBodies = softBodies ?? x.SoftBodies,
    };
}
