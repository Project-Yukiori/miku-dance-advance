// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;

namespace Yukiori.Application;

public enum SceneMediaKind { Audio, Video, BackgroundImage }

/// <summary>Opaque immutable media bytes; only a decoder host can validate and play their actual format.</summary>
public sealed class SceneMediaAsset
{
    public const int MaxBytes = 256 * 1024 * 1024;
    private readonly byte[] bytes;
    public string Name { get; }
    public string Sha256 { get; }
    public int Length => bytes.Length;
    internal ReadOnlySpan<byte> Bytes => bytes;
    private SceneMediaAsset(byte[] bytes, string name)
    { this.bytes = bytes; Name = name; Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)); }
    internal SceneMediaAsset WithName(string name)
    { ValidateName(name); return new(bytes, name); }
    private static void ValidateName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name != Path.GetFileName(name) || name.Length > 255 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || string.IsNullOrWhiteSpace(Path.GetExtension(name)))
            throw new ArgumentException("Media requires a base file name with an extension.", nameof(name));
    }
    public static SceneMediaAsset FromBytes(ReadOnlySpan<byte> bytes, string name)
    {
        ValidateName(name);
        if (bytes.Length == 0 || bytes.Length > MaxBytes) throw new InvalidDataException("Media payload exceeds the supported bounded size.");
        return new(bytes.ToArray(), name);
    }
    public static SceneMediaAsset Load(string path, CancellationToken token = default)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("A fully qualified media path is required.", nameof(path));
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length is <= 0 or > MaxBytes) throw new InvalidDataException("Media payload exceeds the supported bounded size.");
        using var output = new MemoryStream(); byte[] buffer = new byte[64 * 1024];
        while (true)
        {
            token.ThrowIfCancellationRequested(); int count = input.Read(buffer, 0, Math.Min(buffer.Length, MaxBytes - (int)output.Length + 1));
            if (count == 0) break;
            if (output.Length + count > MaxBytes) throw new InvalidDataException("Media payload grew past the supported limit.");
            output.Write(buffer, 0, count);
        }
        token.ThrowIfCancellationRequested(); return FromBytes(output.ToArray(), Path.GetFileName(path));
    }
    /// <summary>A copy for the decoder host; callers cannot mutate the captured project resource.</summary>
    public byte[] CopyBytes() => bytes.ToArray();
}

/// <summary>RIFF integer PCM layout in a frozen media asset. Does not decode or play samples.</summary>
public readonly record struct PcmWaveInfo(int DataOffset, int DataLength, int SampleRate,
    int Channels, int BitsPerSample, int BlockAlign)
{
    public static PcmWaveInfo Read(SceneMediaAsset asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        ReadOnlySpan<byte> bytes = asset.Bytes;
        if (bytes.Length < 12 || !bytes[..4].SequenceEqual("RIFF"u8) || !bytes.Slice(8, 4).SequenceEqual("WAVE"u8))
            throw new InvalidDataException("Audio requires a bounded RIFF WAVE file; RF64 and other containers are unsupported.");
        long end = 8L + BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(4, 4));
        if (end != bytes.Length) throw new InvalidDataException("WAV RIFF length does not match the frozen payload.");
        int sampleRate = 0, channels = 0, bits = 0, blockAlign = 0, dataOffset = -1, dataLength = 0;
        bool haveFormat = false;
        for (long position = 12; position < end;)
        {
            if (end - position < 8) throw new InvalidDataException("WAV has a truncated chunk header.");
            int header = (int)position;
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(header + 4, 4));
            long body = position + 8, next = body + length + (length & 1);
            if (next > end) throw new InvalidDataException("WAV chunk data or word padding is truncated.");
            ReadOnlySpan<byte> id = bytes.Slice(header, 4);
            if (id.SequenceEqual("fmt "u8))
            {
                if (haveFormat || length < 16 || length == 17) throw new InvalidDataException("WAV requires one complete PCM format chunk.");
                ReadOnlySpan<byte> format = bytes.Slice((int)body, (int)length);
                ushort tag = BinaryPrimitives.ReadUInt16LittleEndian(format);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(format[2..]);
                uint rate = BinaryPrimitives.ReadUInt32LittleEndian(format[4..]);
                uint average = BinaryPrimitives.ReadUInt32LittleEndian(format[8..]);
                blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(format[12..]);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(format[14..]);
                if (tag != 1 || channels is not (1 or 2) || rate is < 8000 or > 192000 || bits is not (8 or 16 or 24 or 32))
                    throw new InvalidDataException("Supported audio is mono/stereo integer PCM WAV (8/16/24/32 bit, 8–192 kHz); float, extensible and compressed formats are unsupported.");
                if (blockAlign != channels * (bits / 8) || average != rate * blockAlign)
                    throw new InvalidDataException("WAV block alignment or average byte rate is inconsistent with PCM format.");
                if (length >= 18 && BinaryPrimitives.ReadUInt16LittleEndian(format[16..]) != length - 18)
                    throw new InvalidDataException("WAV extended format size does not match its chunk.");
                sampleRate = (int)rate; haveFormat = true;
            }
            else if (id.SequenceEqual("data"u8))
            {
                if (dataOffset >= 0) throw new InvalidDataException("Multiple WAV data chunks are unsupported.");
                dataOffset = (int)body; dataLength = (int)length;
            }
            position = next;
        }
        if (!haveFormat || dataOffset < 0 || dataLength % blockAlign != 0)
            throw new InvalidDataException("WAV requires a PCM format and a whole-frame data chunk.");
        return new(dataOffset, dataLength, sampleRate, channels, bits, blockAlign);
    }
}

public sealed record SceneMediaTrack(Guid Id, SceneMediaKind Kind, SceneMediaAsset Asset, long OffsetTicks, bool Enabled)
{
    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(Asset);
        if (Id == Guid.Empty || !Enum.IsDefined(Kind) || OffsetTicks == long.MinValue)
            throw new ArgumentException("Media requires a stable ID, known kind and representable signed offset.");
    }
}

public sealed record SceneMediaSample(Guid TrackId, SceneMediaKind Kind, string Sha256, bool Active, long MediaTicks, bool Playing);

/// <summary>Deterministic requested media time, not a decoder or proof of audio/video playback. Host supplies monotonic elapsed deltas.</summary>
public sealed class SceneMediaClock
{
    private OfflineFrameTime seconds = new(0, 1);
    public OfflineFrameRate OutputFrameRate { get; private set; }
    public bool IsPlaying { get; private set; }
    public OfflineFrameTime SourceFrame => new(seconds.Numerator * 30, seconds.Denominator);
    public SceneMediaClock(OfflineFrameRate frameRate) => SetOutputFrameRate(frameRate);
    public void SetOutputFrameRate(OfflineFrameRate frameRate)
    {
        if (frameRate.Numerator <= 0 || frameRate.Denominator <= 0) throw new ArgumentException("Initialized output FPS required.", nameof(frameRate));
        OutputFrameRate = frameRate;
    }
    public void Play() => IsPlaying = true;
    public void Pause() => IsPlaying = false;
    public void Seek(OfflineFrameTime sourceFrame)
    {
        if (sourceFrame.Denominator <= 0 || sourceFrame.Numerator > (BigInteger)uint.MaxValue * sourceFrame.Denominator) throw new ArgumentOutOfRangeException(nameof(sourceFrame));
        seconds = new(sourceFrame.Numerator, sourceFrame.Denominator * 30);
    }
    public void SeekOutputFrame(long index)
    {
        if (index < 0) throw new ArgumentOutOfRangeException(nameof(index));
        Seek(new((BigInteger)index * OutputFrameRate.Denominator * 30, OutputFrameRate.Numerator));
    }
    public void Advance(TimeSpan elapsed)
    {
        if (elapsed.Ticks < 0) throw new ArgumentOutOfRangeException(nameof(elapsed));
        if (!IsPlaying) return;
        var next = new OfflineFrameTime(seconds.Numerator * TimeSpan.TicksPerSecond + (BigInteger)elapsed.Ticks * seconds.Denominator,
            seconds.Denominator * TimeSpan.TicksPerSecond);
        Seek(new(next.Numerator * 30, next.Denominator));
    }
    public SceneMediaSample Sample(SceneMediaTrack track)
    {
        ArgumentNullException.ThrowIfNull(track); track.Validate();
        // Video PTS use nearest 100 ns, with ties rounded up. Check the signed offset before
        // rounding so an instant just before a track starts cannot activate it early.
        BigInteger requested = BigInteger.DivRem(seconds.Numerator * TimeSpan.TicksPerSecond,
            seconds.Denominator, out var remainder) - track.OffsetTicks;
        if (track.Kind == SceneMediaKind.Video && requested >= 0 && remainder * 2 >= seconds.Denominator)
            requested++;
        if (requested > long.MaxValue) throw new OverflowException("Media time cannot be represented by the decoder's tick contract.");
        return new(track.Id, track.Kind, track.Asset.Sha256, track.Enabled && requested >= 0, requested < 0 ? 0 : (long)requested, IsPlaying);
    }
}
