// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Yukiori.Application;

namespace Yukiori.ViewOutput;

/// <summary>Validated, frozen integer PCM WAV data. A sample is one complete interleaved channel frame.
/// RIFF traversal and whole-frame alignment follow the Microsoft WAVEFORMATEX contract; no decoder,
/// resampling, channel mixing or scene clock is owned here.</summary>
public sealed class ScenePcmAudio
{
    private readonly byte[] source;
    private readonly int dataOffset;
    private readonly int dataLength;
    public int SampleRate { get; }
    public int Channels { get; }
    public int BitsPerSample { get; }
    public int BlockAlign { get; }
    public long SampleCount => dataLength / BlockAlign;
    public string AssetSha256 { get; }
    internal ReadOnlyMemory<byte> PcmData => source.AsMemory(dataOffset, dataLength);

    private ScenePcmAudio(byte[] source, int dataOffset, int dataLength, int sampleRate,
        int channels, int bitsPerSample, int blockAlign, string sha256)
    {
        this.source = source; this.dataOffset = dataOffset; this.dataLength = dataLength;
        SampleRate = sampleRate; Channels = channels; BitsPerSample = bitsPerSample;
        BlockAlign = blockAlign; AssetSha256 = sha256;
    }

    public static ScenePcmAudio FromAsset(SceneMediaAsset asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        var info = PcmWaveInfo.Read(asset);
        return new(asset.CopyBytes(), info.DataOffset, info.DataLength, info.SampleRate,
            info.Channels, info.BitsPerSample, info.BlockAlign, asset.Sha256);
    }

    /// <summary>Returns an independent copy; project bytes cannot be changed through this API.</summary>
    public byte[] CopyData() => PcmData.ToArray();

    public byte[] CopyFrames(long start, long count)
    {
        if (start < 0 || count < 0 || start > SampleCount || count > SampleCount - start)
            throw new ArgumentOutOfRangeException(nameof(start), "PCM frame range lies outside the captured audio.");
        return PcmData.Slice(checked((int)(start * BlockAlign)), checked((int)(count * BlockAlign))).ToArray();
    }

    internal long FrameAtTicks(long ticks)
    {
        if (ticks < 0) throw new ArgumentOutOfRangeException(nameof(ticks));
        long frames = (long)((UInt128)(ulong)ticks * (uint)SampleRate / (uint)TimeSpan.TicksPerSecond);
        return Math.Min(frames, SampleCount);
    }
}
