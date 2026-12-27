// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Xunit;

namespace Yukiori.ViewOutput.FFmpeg.Tests;

public sealed class FfmpegVideoCursorTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ExpiredForwardScanResumesTheSamePendingFrame()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var third = new TaskCompletionSource<FfmpegDecodedVideoFrame?>(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads = 0;
        ValueTask<FfmpegDecodedVideoFrame?> Read(CancellationToken token) => ++reads switch
        {
            1 => new(new FfmpegDecodedVideoFrame([1], 0)),
            2 => new(new FfmpegDecodedVideoFrame([2], 7)),
            3 => new(third.Task.WaitAsync(token)),
            4 => new(new FfmpegDecodedVideoFrame([4], 20)),
            _ => throw new InvalidOperationException("Read past the lookahead.")
        };
        await using var cursor = new FfmpegVideoCursor(Read, TimeSpan.FromSeconds(30));
        var scan = cursor.AdvanceAsync(15, deadline.Token).AsTask();
        Assert.Equal(3, reads);
        deadline.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scan);
        Assert.True(cursor.CanResume);
        Assert.True(cursor.NeedsRestart(6));
        Assert.False(cursor.NeedsRestart(7));

        third.SetResult(new([3], 15));
        var retry = await cursor.AdvanceAsync(15, Token);
        Assert.Equal(15, retry.PresentationTicks);
        Assert.Equal(3, retry.Pixels[0]);
        Assert.Equal(4, reads);
        Assert.False(cursor.Ended);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyFreshProgressKeepsReadAliveUntilClose(bool alreadyBuffered)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Token);
        int reads = 0;
        CancellationToken pending = default;
        async ValueTask<FfmpegDecodedVideoFrame?> Read(CancellationToken token)
        {
            if (++reads <= 2) return new([1], reads - 1);
            pending = token;
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return null;
        }
        await using (var cursor = new FfmpegVideoCursor(Read, TimeSpan.FromSeconds(30)))
        {
            if (alreadyBuffered)
                Assert.Equal(0, (await cursor.AdvanceAsync(0, Token)).PresentationTicks);
            var scan = cursor.AdvanceAsync(2, deadline.Token).AsTask();
            deadline.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scan);
            Assert.Equal(!alreadyBuffered, cursor.CanResume);
            Assert.Equal(alreadyBuffered, pending.IsCancellationRequested);
        }
        Assert.True(pending.IsCancellationRequested);
        Assert.Equal(3, reads);
    }
}
