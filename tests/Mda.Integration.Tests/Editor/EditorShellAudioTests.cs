// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Mda.App;
using Yukiori.Application;
using Yukiori.Core;
using Yukiori.Formats;
using Yukiori.ViewOutput;
using Xunit;

namespace Mda.Integration.Tests;

[Collection(QualityLoadingCollection.Name)]
public sealed class EditorShellAudioTests : IAsyncDisposable
{
    private readonly HeadlessUnitTestSession dispatcher = HeadlessTestHost.Start(QualityLoadingAppBuilder.BuildAvaloniaApp);
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public async Task ExistingSourceClockDrivesPlayShortSeekTickPauseAndResourceRelease()
        => await dispatcher.Dispatch(async () =>
    {
        var factory = new FakeFactory();
        using var shell = new EditorShellViewModel { AudioOutputFactory = factory };
        PrepareProject(shell);
        Assert.NotNull(shell.Workspace.Session);
        Assert.False(shell.IsPlaying);
        Assert.Equal(0, factory.Opens);
        Assert.False(shell.HasAudioPlaybackOwner);

        shell.PlayCommand.Execute(null);
        // Keep the test deterministic: invoke the existing UI tick directly below, with a real
        // monotonic elapsed delta. The fake audio device owns no timer or scene clock.
        ((DispatcherTimer)typeof(EditorShellViewModel).GetField("playbackTimer", Instance)!.GetValue(shell)!).Stop();
        var owner = (SceneAudioPlaybackOwner)typeof(EditorShellViewModel).GetField("audioPlayback", Instance)!.GetValue(shell)!;
        await owner.FlushAsync(Token);
        var first = Assert.Single(factory.Outputs);
        Assert.True(first.Playing);
        Assert.Equal(0, shell.Workspace.Session.CurrentFrame);

        shell.CurrentFrame = 1; // 33ms, below the device's 80ms drift correction threshold.
        await owner.FlushAsync(Token);
        // Media samples are authored on the existing integer-tick clock: 1/30 second
        // truncates to 333333 ticks before conversion to PCM, so no second rounding is added here.
        long shortSeekSample = Assert.Single(shell.Workspace.Session.SampleMedia(true)).MediaTicks * 48000 / TimeSpan.TicksPerSecond;
        Assert.Equal(shortSeekSample, first.LastSeek);
        Assert.Equal(1, shell.Workspace.Session.CurrentFrame);
        shell.CurrentFrame = 30;
        await owner.FlushAsync(Token);
        Assert.Equal(48000, first.LastSeek);

        // A late dispatcher callback must advance the same project and audio
        // clock by its whole delay, rather than dropping everything after 100 ms.
        const double delay = .25;
        long lateTickStart = Stopwatch.GetTimestamp() - (long)(Stopwatch.Frequency * delay);
        typeof(EditorShellViewModel).GetField("lastPlaybackTimestamp", Instance)!.SetValue(shell, lateTickStart);
        typeof(EditorShellViewModel).GetMethod("PlaybackTick", Instance)!.Invoke(shell, [null, EventArgs.Empty]);
        double elapsedUpperBound = Stopwatch.GetElapsedTime(lateTickStart).TotalSeconds;
        double sourceFrame = shell.Workspace.Session.CurrentFrame;
        var sample = Assert.Single(shell.Workspace.Session.SampleMedia(true));
        await owner.FlushAsync(Token);
        Assert.InRange(sourceFrame, 30 + delay * 30 - .001, 30 + elapsedUpperBound * 30 + .001);
        Assert.Equal(sample.MediaTicks * 48000 / TimeSpan.TicksPerSecond, first.LastSeek);
        Assert.Equal(sourceFrame, shell.Workspace.Session.CurrentFrame);

        shell.StopPlayback();
        await owner.FlushAsync(Token);
        Assert.False(first.Playing);
        Assert.Equal(sourceFrame, shell.Workspace.Session.CurrentFrame);
        await shell.ReleaseAudioPlaybackAsync(Token);
        Assert.Equal(1, first.Disposals);
        Assert.Single(shell.Workspace.Session.Media);
        Assert.Equal(sourceFrame, shell.Workspace.Session.CurrentFrame);

        shell.PlayCommand.Execute(null);
        ((DispatcherTimer)typeof(EditorShellViewModel).GetField("playbackTimer", Instance)!.GetValue(shell)!).Stop();
        await owner.FlushAsync(Token);
        Assert.Equal(2, factory.Opens);
        shell.Workspace.New();
        await owner.FlushAsync(Token);
        Assert.False(shell.IsPlaying);
        Assert.All(factory.Outputs, value => Assert.Equal(1, value.Disposals));
        return true;
    }, Token);

    private static void PrepareProject(EditorShellViewModel shell)
    {
        var model = MorphApplicationTests.Model([]);
        string path = Path.Combine(Path.GetTempPath(), "mda-shell-audio-fixture.pmx");
        var id = shell.Workspace.AddModel(path, EditorProjectWorkspace.CreateModelAsset(model, path, Token), ModelRole.Prop);
        shell.Workspace.CommitMotion(id, new VmdMotion
        {
            ModelName = model.Name,
            BoneKeyframes = [new() { BoneName = "root" }, new() { BoneName = "root", Frame = 120 }]
        });
        var track = new SceneMediaTrack(Guid.NewGuid(), SceneMediaKind.Audio,
            SceneMediaAsset.FromBytes(PcmWav(), "clock.wav"), 0, true);
        EditorSceneAudioInputs.Validate([track]);
        shell.Workspace.Session!.Edit(edit => edit.Media.Add(track), Token);
        shell.RefreshWorkspace();
    }

    public enum RetryCase { Success, Pause, NewFailure, OtherActivity, Release }

    [Theory]
    [InlineData(RetryCase.Success, "zh-CN")]
    [InlineData(RetryCase.Success, "en")]
    [InlineData(RetryCase.Success, "ja")]
    [InlineData(RetryCase.Pause, "zh-CN")]
    [InlineData(RetryCase.NewFailure, "en")]
    [InlineData(RetryCase.OtherActivity, "ja")]
    [InlineData(RetryCase.Release, "zh-CN")]
    public async Task SuccessfulAudioRetryRetiresOnlyItsOwnVisibleFailure(RetryCase scenario, string language)
        => await dispatcher.Dispatch(async () =>
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        int attempt = 0;
        var factory = new FakeFactory
        {
            BeforePlay = () =>
            {
                if (++attempt == 1) throw new IOException("first audio failure");
                entered.TrySetResult();
                resume.Wait(timeout.Token);
                if (attempt == 2 && scenario == RetryCase.NewFailure) throw new IOException("second audio failure");
            }
        };
        using var shell = new EditorShellViewModel { AudioOutputFactory = factory };
        PrepareProject(shell);
        var previous = EditorLocalization.CurrentLanguage;
        var window = new EditorWindow(false) { DataContext = shell };
        window.FindControl<EditorViewportHost>("SceneViewport")!.IsSuspended = true;
        window.Show();
        var status = window.FindControl<TextBlock>("OperationStatusText")!;
        var details = window.FindControl<Button>("OperationDetailsButton")!;
        void Play()
        {
            shell.PlayCommand.Execute(null);
            ((DispatcherTimer)typeof(EditorShellViewModel).GetField("playbackTimer", Instance)!.GetValue(shell)!).Stop();
        }
        async Task DrainAsync()
        {
            var owner = (SceneAudioPlaybackOwner)typeof(EditorShellViewModel).GetField("audioPlayback", Instance)!.GetValue(shell)!;
            await owner.FlushAsync(timeout.Token);
            while ((bool)typeof(EditorShellViewModel).GetField("observingAudio", Instance)!.GetValue(shell)!)
            {
                timeout.Token.ThrowIfCancellationRequested();
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            }
            window.UpdateLayout();
        }
        try
        {
            EditorLocalization.SetLanguage(language);
            Play();
            await DrainAsync();
            Assert.False(shell.IsPlaying);
            Assert.Contains("first audio failure", shell.ActivityDetails);
            string failed = status.Text!;
            Assert.True(details.IsVisible);
            Play();
            await entered.Task.WaitAsync(timeout.Token);
            Assert.Equal(failed, status.Text);
            Assert.True(details.IsVisible);
            Task release = Task.CompletedTask;
            if (scenario == RetryCase.Pause) shell.StopPlayback();
            if (scenario == RetryCase.Release) release = shell.ReleaseAudioPlaybackAsync(timeout.Token);
            if (scenario == RetryCase.OtherActivity) shell.ReportActivityFailure(new IOException("unrelated failure"));
            resume.Set();
            await release;
            await DrainAsync();
            if (scenario == RetryCase.OtherActivity)
            {
                Assert.True(factory.Outputs.Last().Playing);
                Assert.Contains("unrelated failure", shell.ActivityDetails);
                Assert.True(details.IsVisible);
                return true;
            }
            if (scenario != RetryCase.Success)
            {
                Assert.False(shell.IsPlaying);
                Assert.False(factory.Outputs.Last().Playing);
                Assert.Contains(scenario == RetryCase.NewFailure ? "second audio failure" : "first audio failure", shell.ActivityDetails);
                Assert.True(details.IsVisible);
                Play();
                await DrainAsync();
            }
            Assert.True(shell.IsPlaying);
            Assert.True(factory.Outputs.Last().Playing);
            Assert.False(details.IsVisible);
            Assert.Empty(shell.ActivityDetails);
            Assert.NotEqual(failed, status.Text);
            Assert.Equal(EditorLocalization.Text("正在准备预览…"), status.Text);
            shell.SetPreviewLoading(false);
            Assert.Equal(EditorLocalization.Text("就绪"), status.Text);
            Assert.Equal(status.Text, ToolTip.GetTip(status));
            shell.CurrentFrame = 30;
            await DrainAsync();
            Assert.Equal(48000, factory.Outputs.Last().LastSeek);
            Assert.False(details.IsVisible);
        }
        finally
        {
            resume.Set();
            window.DataContext = null;
            window.Close();
            EditorLocalization.SetLanguage(previous);
        }
        return true;
    }, Token);

    private static byte[] PcmWav()
    {
        byte[] bytes = new byte[44 + 48000 * 2 * 5];
        "RIFF"u8.CopyTo(bytes); BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length - 8);
        "WAVEfmt "u8.CopyTo(bytes.AsSpan(8)); BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(24), 48000);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(28), 96000);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(32), 2);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(34), 16);
        "data"u8.CopyTo(bytes.AsSpan(36)); BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(40), bytes.Length - 44);
        return bytes;
    }

    private sealed class FakeFactory : ISceneAudioOutputFactory
    {
        public Action? BeforePlay { get; init; }
        public int Opens => Outputs.Count;
        public List<FakeOutput> Outputs { get; } = [];
        public ISceneAudioOutput Open(ScenePcmAudio audio)
        {
            var output = new FakeOutput(BeforePlay); Outputs.Add(output); return output;
        }
    }

    private sealed class FakeOutput(Action? beforePlay) : ISceneAudioOutput
    {
        public long PositionFrames => LastSeek;
        public long LastSeek { get; private set; }
        public bool Playing { get; private set; }
        public int Disposals { get; private set; }
        public void Seek(long frame) => LastSeek = frame;
        public void Play() { beforePlay?.Invoke(); Playing = true; }
        public void Pause() => Playing = false;
        public void Dispose() { Playing = false; Disposals++; }
    }

    public async ValueTask DisposeAsync() => await Task.Run(dispatcher.Dispose).ConfigureAwait(false);
}
