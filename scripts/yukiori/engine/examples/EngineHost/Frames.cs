// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Yukiori.Application;
using Yukiori.Core;
using Yukiori.Rendering.D3D12;
using Yukiori.ViewOutput;
using Yukiori.ViewOutput.FFmpeg;

internal static class Frames
{
    private const int Size = 128;
    private const int Last = 4;

    private static OriginalFrameScene Scene(OriginalStyleScene pose)
    {
        Vector3 focus = new(.25f, 8.25f, 0);
        var mesh = new SceneSnapshot(pose.Snapshot.Vertices, [0, 2, 1],
            [new("red", 0, 3, new(1, 0, 0, 1), Vector3.Zero, Vector3.Zero, 1)],
            camera: new(focus - 5 * Vector3.UnitZ, focus, Vector3.UnitY, 4, .1f, 20),
            lightDirection: -Vector3.UnitZ);
        var surface = new OriginalStyleScene(mesh, [new(Vector3.One)],
            new(Vector3.One, Vector3.Zero, Matrix4x4.Identity, OriginalTextureSampling.PointClamp));
        return new(surface, options: new(OriginalAlphaBlendMode.Normal, true, false,
            PipelineMode: RenderPipelineMode.ModernV2));
    }

    private static string Name(string directory, int frame) => Path.Combine(directory, $"{frame}.rgba");

    public static void Render(string directory)
    {
        using var actor = Ball.Load();
        using var session = new D3D12FrameSession();
        Directory.CreateDirectory(directory);
        for (int i = 0; i <= Last; i++)
        {
            actor.SampleAt(i);
            var rgba = session.Capture(Scene(actor.CurrentSample.Surface), Size, Size).Rgba;
            if (session.IsWarp || session.ModernV2Statistics is null || rgba.Length != Size * Size * 4)
                throw new InvalidOperationException("Expected hardware Modern V2 RGBA.");
            var center = rgba.AsSpan((Size * Size / 2 + Size / 2) * 4, 4);
            if ((i == 0 && center[0] <= Math.Max(center[1], center[2])) ||
                (i == Last && !center.SequenceEqual(rgba.AsSpan(0, 4))))
                throw new InvalidOperationException($"Unexpected coverage at frame {i}.");
            using var file = new FileStream(Name(directory, i), FileMode.CreateNew, FileAccess.Write);
            file.Write(rgba);
            Console.WriteLine($"frame={i} center={Convert.ToHexString(center)}");
        }
    }

    public static async Task EncodeAsync(string directory, string ffmpeg, string ffprobe)
    {
        string output = Path.GetFullPath(Path.Combine(directory, "motion.mp4"));
        if (File.Exists(output)) throw new IOException("Use a new output directory.");
        var plan = new OfflineFramePlan(Size, Size, new(30), 0, Last, includeEndFrame: true);
        await using var sink = new FfmpegFrameSink(new(ffmpeg, ffprobe), new(output, VideoEncoder.H264Software));
        await sink.BeginAsync(new(plan));
        for (int i = 0; i <= Last; i++)
        {
            using var input = File.OpenRead(Name(directory, i));
            byte[] pixels = new byte[Size * Size * 4];
            if (input.Length != pixels.Length) throw new InvalidDataException($"Invalid frame {i}.");
            input.ReadExactly(pixels);
            using var frame = new FrameBufferLease(Size, Size, Size * 4, pixels);
            await sink.WriteAsync(plan.GetSample(i), frame);
        }
        await sink.CompleteAsync();
        if (sink.Validation is not { Decoded: true, Frames: Last + 1 })
            throw new InvalidOperationException("Video did not decode completely.");
        Console.WriteLine(sink.Validation);
    }
}
