// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Mda.App;
using Mda.Integration.Tests.Support;
using Xunit;
using Yukiori.Core;

namespace Mda.Integration.Tests;

public sealed class SceneTextureLoaderTests : IDisposable
{
    private readonly string directory;
    public SceneTextureLoaderTests()
    {
        string cache = Environment.GetEnvironmentVariable("MMD_TEXTURE_TEST_ROOT")
            ?? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "texture-test-inputs"));
        directory = Path.Combine(cache, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedFilesChargeOnceAndDistinctFilesRequireTheirOwnPixels(bool prefetch)
    {
        var token = TestContext.Current.CancellationToken;
        var bytes = EditorClassicToonPackageTests.Bitmap();
        foreach (string name in new[] { "a.bmp", "b.bmp" })
            File.WriteAllBytes(Path.Combine(directory, name), bytes);

        foreach (long limit in new[] { 8L, 7L })
        {
            using var scope = EditorAssetPrefetch.Begin(1, limit);
            if (prefetch)
                scope.Textures.Prefetch(Path.Combine(directory, "a.bmp"), "a.bmp",
                    ct => EditorTextureLoader.Load(directory, "a.bmp", ct, scope.Batch.Budget), token);
            var first = EditorAssetPrefetch.LoadTexture(directory, "a.bmp", token);
            Assert.NotNull(first);
            Assert.Same(first, EditorAssetPrefetch.LoadTexture(directory, "a.bmp", token));
            Assert.Equal("112233FF", Convert.ToHexString(first.Rgba));
            if (limit == 8)
                Assert.NotSame(first, Assert.IsType<Yukiori.Core.SceneTexture>(EditorAssetPrefetch.LoadTexture(directory, "b.bmp", token)));
            else
                Assert.Throws<InvalidDataException>(() => EditorAssetPrefetch.LoadTexture(directory, "b.bmp", token));
            Assert.Equal(2, scope.Textures.DecodeCount);
        }
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(directory, "a.bmp")));
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(directory, "b.bmp")));
    }

    [Theory]
    [InlineData("one.tga")]
    [InlineData("one.dds")]
    [InlineData("one.sph")]
    public void PfimPixelsAreReservedBeforeDecodeAndKeptOnSuccess(string name)
    {
        byte[] data = name.EndsWith(".tga", StringComparison.Ordinal)
            ? [0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 1, 0, 24, 0, 0x33, 0x22, 0x11]
            : DdsPixel();
        var token = TestContext.Current.CancellationToken;
        var budget = new EditorTextureBudget(4);
        Assert.Throws<InvalidDataException>(() => EditorTextureLoader.Decode(new MemoryStream(data), name, token, new(3)));
        var image = EditorTextureLoader.Decode(new MemoryStream(data), name, token, budget);
        Assert.Equal("112233FF", Convert.ToHexString(image.Rgba));
        Assert.Throws<InvalidDataException>(() => EditorTextureLoader.Decode(new MemoryStream(data), name, token, budget));

        static byte[] DdsPixel()
        {
            var bytes = new byte[132];
            void Put(int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset), value);
            "DDS "u8.CopyTo(bytes);
            Put(4, 124); Put(8, 0x100f); Put(12, 1); Put(16, 1); Put(20, 4);
            Put(76, 32); Put(80, 0x41); Put(88, 32);
            Put(92, 0xff0000); Put(96, 0xff00); Put(100, 0xff); Put(104, unchecked((int)0xff000000));
            Put(108, 0x1000); Put(128, unchecked((int)0xff112233));
            return bytes;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Bc1RequiresCompleteMipChainAndDecodesTopLevelWithStraightAlpha(bool dx10)
    {
        byte[] source = Bc1MipChain(dx10);
        var budget = new EditorTextureBudget(8 * 4 * 4);
        var token = TestContext.Current.CancellationToken;
        var error = Assert.Throws<InvalidDataException>(() => Decode(source[..^1]));
        Assert.IsType<EndOfStreamException>(error.InnerException);

        var image = Decode(source);
        Assert.Equal(8, image.Width);
        Assert.Equal(4, image.Height);
        const string red = "FF0000FF", green = "00FF00FF", blue = "0000FFFF", clear = "00000000";
        const string even = red + green + red + green + blue + clear + blue + clear;
        const string odd = green + red + green + red + clear + blue + clear + blue;
        Assert.Equal(even + odd + even + odd, Convert.ToHexString(image.Rgba));
        Assert.Throws<InvalidDataException>(() => Decode(source));

        SceneTexture Decode(byte[] data)
        {
            using var stream = new MemoryStream(data, writable: false);
            return EditorTextureLoader.Decode(stream, "blocks.dds", token, budget);
        }
    }

    private static byte[] Bc1MipChain(bool dx10)
    {
        // 8x4 has two blocks. Each smaller level (4x2, 2x1, 1x1) still needs one full block.
        int start = dx10 ? 148 : 128;
        var bytes = new byte[start + 5 * 8];
        void Put(int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset), value);
        "DDS "u8.CopyTo(bytes);
        Put(4, 124); Put(8, 0xA1007); Put(12, 4); Put(16, 8); Put(20, 16); Put(28, 4);
        Put(76, 32); Put(80, 4); Put(108, 0x401008);
        (dx10 ? "DX10"u8 : "DXT1"u8).CopyTo(bytes.AsSpan(84));
        if (dx10)
        {
            Put(128, 71); // BC1_UNORM
            Put(132, 3); // Texture2D
            Put(140, 1); // One slice
            Put(144, 1); // Straight alpha
        }
        // RGB565 red > green, selectors 0/1. Blue < white, selectors 0/3 (transparent).
        ReadOnlySpan<byte> blocks = [
            0x00, 0xF8, 0xE0, 0x07, 0x44, 0x11, 0x44, 0x11,
            0x1F, 0x00, 0xFF, 0xFF, 0xCC, 0x33, 0xCC, 0x33];
        blocks.CopyTo(bytes.AsSpan(start));
        return bytes;
    }

    [Fact]
    public async Task InFlightPixelsCountAgainstConcurrentDecodesAndReturnOnFailureOrCancellation()
    {
        var token = TestContext.Current.CancellationToken;
        var bytes = EditorClassicToonPackageTests.Bitmap();
        var budget = new EditorTextureBudget(4);
        using (var pending = new EditorTextureBudget.Reservation(budget))
        {
            pending.Reserve(1, 1);
            await Task.Run(() => Assert.Throws<InvalidDataException>(() =>
                EditorTextureLoader.Decode(new MemoryStream(bytes), "a.bmp", token, budget)), token);
        }
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            EditorTextureLoader.Decode(new MemoryStream(bytes), "a.bmp", cancelled.Token, budget));
        Assert.Throws<InvalidDataException>(() =>
            EditorTextureLoader.Decode(new MemoryStream(bytes[..^3]), "short.bmp", token, budget));
        Assert.Equal("112233FF", Convert.ToHexString(EditorTextureLoader.Decode(new MemoryStream(bytes), "a.bmp", token, budget).Rgba));
    }

    [Fact]
    public void ModelTextureLimitRoundTripsIndependentlyOfModelFileLimit()
    {
        var path = Path.Combine(directory, "settings.json");
        var preferences = new EditorPreferences { ModelTextureMaxBytes = 7, PmxMaxBytes = 123 };
        preferences.Save(path);
        var saved = EditorPreferences.Load(out var diagnostic, path);
        Assert.Null(diagnostic);
        Assert.Equal(7, saved.ModelTextureMaxBytes);
        Assert.Equal(123, saved.PmxMaxBytes);
        Assert.Throws<ArgumentException>(() => (preferences with { ModelTextureMaxBytes = 0 }).Validate());
    }

    [Fact]
    public void PngDecodesExactRgbaAndKeepsUnpremultipliedAlpha()
    {
        Directory.CreateDirectory(Path.Combine(directory, "贴图"));
        byte[] rgba = [240, 32, 16, 128, 5, 160, 220, 255];
        File.WriteAllBytes(Path.Combine(directory, "贴图", "角色.png"), Png(2, 1, rgba));
        var texture = SceneTextureLoader.Load(directory, ".\\贴图\\角色.png");
        Assert.NotNull(texture);
        Assert.Equal(2, texture.Width); Assert.Equal(1, texture.Height);
        Assert.Equal(rgba, texture.Rgba.ToArray());
    }

    [Fact]
    public void BmpDecodesBottomUpBgrRowsIncludingPadding()
    {
        var bmp = new byte[62];
        bmp[0] = (byte)'B'; bmp[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(2), bmp.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(10), 54);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(18), 1);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(22), 2);
        BinaryPrimitives.WriteInt16LittleEndian(bmp.AsSpan(26), 1);
        BinaryPrimitives.WriteInt16LittleEndian(bmp.AsSpan(28), 24);
        bmp[54] = 255; bmp[60] = 255; // Bottom blue, top red (BGR).
        File.WriteAllBytes(Path.Combine(directory, "rows.bmp"), bmp);
        var texture = SceneTextureLoader.Load(directory, "rows.bmp");
        Assert.NotNull(texture);
        Assert.Equal(new byte[] {255,0,0,255, 0,0,255,255}, texture.Rgba.ToArray());
    }

    [Theory]
    [InlineData("../outside.png")]
    [InlineData("..\\outside.png")]
    [InlineData("C:\\outside.png")]
    public void AssetMustBeRelativeAndInsideModelDirectory(string path) =>
        Assert.Throws<InvalidDataException>(() => SceneTextureLoader.Load(directory, path));

    [Fact]
    public void MissingAndUnsupportedAssetsAreExplicitlyUnavailable()
    {
        Assert.Null(SceneTextureLoader.Load(directory, "missing.png"));
        File.WriteAllText(Path.Combine(directory, "data.fx"), "not an image");
        Assert.Null(SceneTextureLoader.Load(directory, "data.fx"));
    }

    [Fact]
    public void CorruptAndTruncatedImagesAreRejected()
    {
        File.WriteAllBytes(Path.Combine(directory, "bad.png"), [1, 2, 3, 4]);
        Assert.Throws<InvalidDataException>(() => SceneTextureLoader.Load(directory, "bad.png"));
        byte[] full = Png(1, 1, [100, 50, 25, 255]);
        File.WriteAllBytes(Path.Combine(directory, "short.png"), full[..35]);
        Assert.Throws<InvalidDataException>(() => SceneTextureLoader.Load(directory, "short.png"));
    }

    [Fact]
    public void OversizeHeaderIsRejectedBeforeLargePixelAllocation()
    {
        File.WriteAllBytes(Path.Combine(directory, "large.png"), Png(4097, 1, []));
        Assert.Throws<InvalidDataException>(() => SceneTextureLoader.Load(directory, "large.png"));
    }

    // Independent tiny PNG writer: decoder under test does not generate its own fixtures.
    private static byte[] Png(int width, int height, byte[] rgba)
    {
        using var output = new MemoryStream();
        output.Write(new byte[] {137,80,78,71,13,10,26,10});
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8; header[9] = 6;
        Chunk(output, "IHDR", header);
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            if (rgba.Length != 0) for (int row = 0; row < height; row++)
            { zlib.WriteByte(0); zlib.Write(rgba.AsSpan(row * width * 4, width * 4)); }
        }
        Chunk(output, "IDAT", compressed.ToArray()); Chunk(output, "IEND", []);
        return output.ToArray();
    }
    private static void Chunk(Stream output, string kind, byte[] data)
    {
        byte[] bytes = [.. Encoding.ASCII.GetBytes(kind), .. data];
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length); output.Write(number); output.Write(bytes);
        uint crc = uint.MaxValue;
        foreach (byte value in bytes)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u);
        }
        BinaryPrimitives.WriteUInt32BigEndian(number, ~crc); output.Write(number);
    }
    public void Dispose()
    {
        // Keep independently generated inputs in the test artifact tree for inspection.
    }
}
