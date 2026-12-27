// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;
using Yukiori.Application;

namespace Yukiori.ViewOutput.FFmpeg;

/// <summary>Uses the same explicit FFmpeg toolchain as export. Source files are private copies of
/// immutable project bytes; decoding never revisits an original asset path. No codec is installed.</summary>
public sealed class FfmpegSceneVideoDecoder : ISceneVideoDecoder
{
    private readonly FfmpegToolchain tools;
    private readonly TimeSpan operationTimeout;
    private readonly int maxFrameBytes;

    public FfmpegSceneVideoDecoder(FfmpegToolchain tools, TimeSpan? operationTimeout = null,
        int maxFrameBytes = 256 * 1024 * 1024)
    {
        ArgumentNullException.ThrowIfNull(tools);
        this.tools = tools; this.operationTimeout = operationTimeout ?? TimeSpan.FromSeconds(30);
        if (this.operationTimeout <= TimeSpan.Zero || this.operationTimeout > TimeSpan.FromHours(1))
            throw new ArgumentOutOfRangeException(nameof(operationTimeout));
        if (maxFrameBytes < 4) throw new ArgumentOutOfRangeException(nameof(maxFrameBytes));
        this.maxFrameBytes = maxFrameBytes;
    }

    public async Task<ISceneVideoDecodeSession> OpenAsync(SceneMediaAsset asset, string absoluteScratchRoot,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asset);
        ArgumentException.ThrowIfNullOrWhiteSpace(absoluteScratchRoot);
        if (!Path.IsPathFullyQualified(absoluteScratchRoot))
            throw new ArgumentException("Media decoding requires an explicit absolute scratch directory.", nameof(absoluteScratchRoot));
        string directory = Path.Combine(Path.GetFullPath(absoluteScratchRoot), "media-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "source" + Path.GetExtension(asset.Name));
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(operationTimeout);
            await File.WriteAllBytesAsync(path, asset.CopyBytes(), timeout.Token).ConfigureAwait(false);
            string json = await FfmpegToolchain.RunTextAsync(tools.FfprobePath,
                ["-v", "error", "-select_streams", "v:0", "-show_entries", "stream=width,height,color_transfer,color_primaries,color_space",
                    "-of", "json", path], timeout.Token).ConfigureAwait(false);
            using var document = JsonDocument.Parse(json);
            var streams = document.RootElement.GetProperty("streams");
            if (streams.GetArrayLength() != 1) throw new FfmpegException("Captured media has no decodable video/image stream.", "");
            var stream = streams[0];
            int width = stream.GetProperty("width").GetInt32(), height = stream.GetProperty("height").GetInt32();
            if (width <= 0 || height <= 0 || width > 32768 || height > 32768 || (long)width * height * 4 > maxFrameBytes)
                throw new InvalidDataException("Decoded media dimensions exceed the configured frame budget.");
            static string? Metadata(JsonElement stream, string name)
                => stream.TryGetProperty(name, out var value) ? value.GetString() : null;
            return new Session(tools.FfmpegPath, directory, path, asset.Sha256, width, height, operationTimeout,
                Metadata(stream, "color_transfer"), Metadata(stream, "color_primaries"), Metadata(stream, "color_space"));
        }
        catch
        {
            File.Delete(path);
            Directory.Delete(directory);
            throw;
        }
    }

    private sealed class Session(string executable, string directory, string path, string sha256, int width, int height,
        TimeSpan operationTimeout, string? transfer, string? primaries, string? colorSpace) : ISceneVideoDecodeSession
    {
        private readonly SemaphoreSlim gate = new(1, 1);
        private FfmpegVideoDecodePipe? pipe;
        private FfmpegVideoCursor? cursor;
        private bool disposed;
        public string SourceSha256 => sha256;
        public int Width => width;
        public int Height => height;

        public async ValueTask<SceneVideoFrame> DecodeAsync(long mediaTicks, CancellationToken cancellationToken = default)
        {
            if (mediaTicks < 0) throw new ArgumentOutOfRangeException(nameof(mediaTicks));
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(operationTimeout);
                try
                {
                    if (cursor?.NeedsRestart(mediaTicks) == true) await ResetAsync().ConfigureAwait(false);
                    pipe ??= FfmpegVideoDecodePipe.Start(executable, path, width, height);
                    cursor ??= new FfmpegVideoCursor(pipe.ReadAsync, operationTimeout);
                    var frame = await cursor.AdvanceAsync(mediaTicks, timeout.Token).ConfigureAwait(false);
                    return new(width, height, frame.Pixels, frame.PresentationTicks, cursor.Ended, transfer, primaries, colorSpace);
                }
                catch (OperationCanceledException) when (timeout.IsCancellationRequested
                    && !cancellationToken.IsCancellationRequested && cursor?.CanResume == true)
                {
                    // The caller still gets its deadline. A forward retry can finish this same read,
                    // including partial pixels and their matching PTS, without replaying the prefix.
                    throw;
                }
                catch
                {
                    await ResetAsync().ConfigureAwait(false);
                    throw;
                }
            }
            finally { gate.Release(); }
        }

        private async ValueTask ResetAsync()
        {
            if (cursor is not null) { await cursor.DisposeAsync().ConfigureAwait(false); cursor = null; }
            if (pipe is not null) { await pipe.DisposeAsync().ConfigureAwait(false); pipe = null; }
        }

        public async ValueTask DisposeAsync()
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                disposed = true;
                await ResetAsync().ConfigureAwait(false);
                // Keep failed cleanup retryable. This removes only this session's generated file and directory.
                File.Delete(path);
                if (Directory.Exists(directory)) Directory.Delete(directory);
            }
            finally { gate.Release(); }
        }
    }
}

/// <summary>One serialized, forward-only RGBA/PTS stream. The session owns rewind and cancellation.</summary>
internal sealed class FfmpegVideoCursor(Func<CancellationToken, ValueTask<FfmpegDecodedVideoFrame?>> read,
    TimeSpan readTimeout) : IAsyncDisposable
{
    private FfmpegDecodedVideoFrame? current, next;
    private Task<FfmpegDecodedVideoFrame?>? pending;
    private readonly CancellationTokenSource lifetime = new();
    private bool progressed;
    internal bool Ended { get; private set; }
    internal bool NeedsRestart(long ticks) => pending is { IsCanceled: true }
        || (current is not null && ticks < current.PresentationTicks);
    internal bool CanResume => progressed && (pending is null or { IsCanceled: false, IsFaulted: false });

    internal async ValueTask<FfmpegDecodedVideoFrame> AdvanceAsync(long ticks, CancellationToken request)
    {
        progressed = false;
        current ??= await read(request).ConfigureAwait(false)
            ?? throw new FfmpegException("Captured media produced no image/video frames.", "");
        while (!Ended)
        {
            bool buffered = next is not null;
            next ??= await ReadNextAsync(request).ConfigureAwait(false);
            if (next is null) { Ended = true; break; }
            if (next.PresentationTicks < current.PresentationTicks)
                throw new FfmpegException("Decoded presentation timestamps are not monotonic.", "");
            if (next.PresentationTicks > ticks) break;
            // Advancing over an already buffered frame alone is not fresh progress.
            progressed |= !buffered && next.PresentationTicks > current.PresentationTicks;
            current = next;
            next = null;
        }
        return current;
    }

    private async ValueTask<FfmpegDecodedVideoFrame?> ReadNextAsync(CancellationToken request)
    {
        request.ThrowIfCancellationRequested();
        if (pending is null && !progressed) return await read(request).ConfigureAwait(false);

        // One in-flight read can span requests. Give it its own deadline even if nobody retries.
        pending ??= ReadBoundedAsync();
        var result = await pending.WaitAsync(request).ConfigureAwait(false);
        request.ThrowIfCancellationRequested();
        pending = null;
        return result;
    }

    private async Task<FfmpegDecodedVideoFrame?> ReadBoundedAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(readTimeout);
        return await read(timeout.Token).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (pending is not null)
        {
            lifetime.Cancel();
            await ((Task)pending).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        lifetime.Dispose();
    }
}
