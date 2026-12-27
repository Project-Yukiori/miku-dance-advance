// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;

namespace Yukiori.Application;

/// <summary>PMM references can be captured even when playback is disabled. Check the container
/// on the exact bytes to be retained. Codec and playback validation belong to the media host.</summary>
public static class PmmMediaImport
{
    public static bool SupportsPath(SceneMediaKind kind, string path) => HeaderCheck(kind, path) is not null;

    public static SceneMediaAsset? LoadIfSupported(SceneMediaKind kind, string path, CancellationToken token)
    {
        if (HeaderCheck(kind, path) is not { } check) return null;
        var asset = SceneMediaAsset.Load(path, token);
        return check(asset.Bytes) ? asset : null;
    }

    private delegate bool Check(ReadOnlySpan<byte> data);

    private static Check? HeaderCheck(SceneMediaKind kind, string path) =>
        (kind, Path.GetExtension(path).ToLowerInvariant()) switch
        {
            (SceneMediaKind.Audio, ".wav") => static data => IsRiff(data, "WAVE"u8),
            (SceneMediaKind.Video, ".avi") => IsAvi,
            (SceneMediaKind.Video, ".mp4" or ".mov") => IsMovie,
            (SceneMediaKind.Video, ".mkv" or ".webm") => IsMatroska,
            (SceneMediaKind.Video, ".wmv") => IsAsfVideo,
            (SceneMediaKind.Video, ".mpg" or ".mpeg") => IsMpegVideo,
            (SceneMediaKind.BackgroundImage, ".bmp") => static data =>
                data.Length >= 26 && data.StartsWith("BM"u8) &&
                BinaryPrimitives.ReadUInt32LittleEndian(data[10..]) is >= 26 and var offset && offset < data.Length,
            (SceneMediaKind.BackgroundImage, ".png") => static data => data.Length >= 33 &&
                data.StartsWith<byte>([0x89, 0x50, 0x4e, 0x47, 13, 10, 26, 10]) && data[12..].StartsWith("IHDR"u8),
            (SceneMediaKind.BackgroundImage, ".jpg" or ".jpeg") => static data =>
                data.Length > 4 && data.StartsWith<byte>([0xff, 0xd8, 0xff]),
            (SceneMediaKind.BackgroundImage, ".gif") => static data => data.Length > 13 &&
                (data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8)),
            (SceneMediaKind.BackgroundImage, ".tga") => IsTarga,
            _ => null
        };

    private static bool IsRiff(ReadOnlySpan<byte> data, ReadOnlySpan<byte> form) =>
        data.Length >= 20 && data.StartsWith("RIFF"u8) && data[8..].StartsWith(form);

    // Identify video stream descriptors without starting a decoder or consulting the original path.
    private static bool IsAvi(ReadOnlySpan<byte> data) =>
        IsRiff(data, "AVI "u8) && HasDescriptor(data, "strh"u8, 8, "vids"u8);

    private static bool IsMatroska(ReadOnlySpan<byte> data)
    {
        if (!data.StartsWith<byte>([0x1a, 0x45, 0xdf, 0xa3])) return false;
        // TrackEntry CodecID (0x86) uses the V_ namespace for video, A_ for audio.
        while (data.Length >= 2)
        {
            int start = data.IndexOf("V_"u8);
            if (start < 0) break;
            for (int width = 1; width <= 8 && width < start; width++)
            {
                if (data[start - width - 1] != 0x86) continue;
                var size = data.Slice(start - width, width);
                int marker = 0x80 >> (width - 1);
                if ((size[0] & ~(marker - 1)) != marker) continue;
                ulong length = (ulong)(size[0] - marker);
                foreach (byte part in size[1..]) length = (length << 8) | part;
                if (length > 2 && length <= (ulong)(data.Length - start)) return true;
            }
            data = data[(start + 2)..];
        }
        return false;
    }

    private static bool IsAsfVideo(ReadOnlySpan<byte> data) =>
        data.StartsWith<byte>([0x30, 0x26, 0xb2, 0x75, 0x8e, 0x66, 0xcf, 0x11, 0xa6, 0xd9, 0, 0xaa, 0, 0x62, 0xce, 0x6c])
        && data.IndexOf<byte>([0xc0, 0xef, 0x19, 0xbc, 0x4d, 0x5b, 0xcf, 0x11, 0xa8, 0xfd, 0, 0x80, 0x5f, 0x5c, 0x44, 0x2b]) >= 0;

    private static bool IsMpegVideo(ReadOnlySpan<byte> data)
    {
        // Elementary video sequence, program stream pack or synchronized TS/M2TS packets.
        if (data.Length < 12) return false;
        if (data.StartsWith<byte>([0, 0, 1, 0xb3])) return true;
        if (!data.StartsWith<byte>([0, 0, 1, 0xba]) &&
            !HasSync(data, 188) && !HasSync(data, 204) && !HasSync(data[4..], 192)) return false;
        // PES stream ids 0xe0 through 0xef denote video.
        while (data.Length >= 4)
        {
            int start = data.IndexOf<byte>([0, 0, 1]);
            if (start < 0 || start + 3 >= data.Length) break;
            if (data[start + 3] is >= 0xe0 and <= 0xef) return true;
            data = data[(start + 3)..];
        }
        return false;

        static bool HasSync(ReadOnlySpan<byte> bytes, int stride) =>
            bytes.Length > 2 * stride && bytes[0] == 0x47 && bytes[stride] == 0x47 && bytes[2 * stride] == 0x47;
    }

    private static bool HasDescriptor(ReadOnlySpan<byte> data, ReadOnlySpan<byte> tag, int offset, ReadOnlySpan<byte> kind)
    {
        while (data.Length >= offset + kind.Length)
        {
            int start = data.IndexOf(tag);
            if (start < 0 || start + offset + kind.Length > data.Length) return false;
            if (data[(start + offset)..].StartsWith(kind)) return true;
            data = data[(start + tag.Length)..];
        }
        return false;
    }

    private static bool IsMovie(ReadOnlySpan<byte> data)
    {
        // Older QuickTime files need not start with a file type box.
        while (data.Length >= 8)
        {
            ulong size = BinaryPrimitives.ReadUInt32BigEndian(data);
            int header = 8;
            if (size == 1)
            {
                header = 16;
                if (data.Length < header) return false;
                size = BinaryPrimitives.ReadUInt64BigEndian(data[8..]);
            }
            else if (size == 0) size = (ulong)data.Length;
            if (size < (ulong)header || size > (ulong)data.Length) return false;
            var type = data.Slice(4, 4);
            if (type.SequenceEqual("moov"u8))
                return HasDescriptor(data[header..(int)size], "hdlr"u8, 12, "vide"u8);
            data = data[(int)size..];
        }
        return false;
    }

    private static bool IsTarga(ReadOnlySpan<byte> data)
    {
        // TGA has no required signature. Check the image type, dimensions and pixel depth.
        return data.Length >= 18 && data.Length > 18 + data[0] && data[1] <= 1
            && data[2] is 1 or 2 or 3 or 9 or 10 or 11
            && BinaryPrimitives.ReadUInt16LittleEndian(data[12..]) != 0
            && BinaryPrimitives.ReadUInt16LittleEndian(data[14..]) != 0
            && data[16] is 8 or 15 or 16 or 24 or 32;
    }
}
