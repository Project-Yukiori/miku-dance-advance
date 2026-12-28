// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Mda.App;
using Mda.App.Controls;
using Yukiori.Application;
using Yukiori.Application.MotionEditing;
using Yukiori.Formats;
using Xunit;

namespace Mda.Integration.Tests;

[Collection(QualityLoadingCollection.Name)]
public sealed class TimelineBatchToolTests : IAsyncDisposable
{
    private readonly HeadlessUnitTestSession session = HeadlessTestHost.Start(QualityLoadingAppBuilder.BuildAvaloniaApp);
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly string[] ToolNames = ["TimelineRangeStartInput", "TimelineRangeEndInput", "SelectTimelineRangeButton",
        "ClearTimelineSelectionButton", "CopyTimelineKeysButton", "PasteTimelineKeysButton", "DeleteTimelineKeysButton"];

    [Theory]
    [InlineData("paste")]
    [InlineData("move")]
    [InlineData("register")]
    public async Task CommittedKeysStaySelectedWithoutNavigating(string operation) => await session.Dispatch(() =>
    {
        var (window, shell, viewport, actor) = CreateEditor();
        try
        {
            var animation = shell.Animation;
            var timeline = window.FindControl<EditorTimeline>("FrameTimeline")!;
            shell.Browser.SelectedBoneIndex = 0;
            shell.CurrentFrame = 7;
            Enter(window, "TimelineRangeStartInput", "10"); Enter(window, "TimelineRangeEndInput", "20");
            Click(window, "SelectTimelineRangeButton");
            Assert.Equal(3, animation.SelectedKeyframes.Count);
            if (operation == "paste")
            {
                Click(window, "CopyTimelineKeysButton");
                shell.CurrentFrame = 50;
            }
            else if (operation == "move") animation.MoveTargetFrame = 50;
            else
            {
                animation.SelectBone(1);
                animation.PositionX = 2m;
                animation.SelectBone(0);
            }
            Dispatcher.UIThread.RunJobs();
            int frame = shell.CurrentFrame;
            bool guarded = false;
            animation.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName != nameof(animation.IsBusy) || !animation.IsBusy) return;
                var previous = animation.SelectedKeyframes.ToArray();
                animation.SelectTrackKeys([]);
                guarded = previous.Length != 0 && previous.SequenceEqual(animation.SelectedKeyframes);
            };
            if (operation == "paste") Click(window, "PasteTimelineKeysButton");
            else if (operation == "move") animation.MoveKeyframesCommand.Execute(null);
            else animation.RegisterKeyframeCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(guarded);
            KeyframeAddress[] expected = operation == "register"
                ? [KeyframeAddress.Bone("hand", 7)]
                : [KeyframeAddress.Bone("root", 50), KeyframeAddress.Bone("hand", 55), KeyframeAddress.Morph("smile", 60)];
            Assert.Equal(expected, animation.SelectedKeyframes);
            Assert.Equal(expected, timeline.SelectedKeyframes);
            Check(true);
            shell.UndoCommand.Execute(null);
            Check(false);
            shell.RedoCommand.Execute(null);
            Check(true);

            void Check(bool applied)
            {
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(frame, shell.CurrentFrame);
                Assert.Equal(frame, shell.Workspace.Session!.CurrentFrame);
                Assert.Equal(0, animation.SelectedBoneIndex);
                Assert.Equal(0, shell.Browser.SelectedBoneIndex);
                Assert.False(viewport.HasChildWindow);
                var motion = shell.Workspace.Motions.Single(value => value.ObjectId == actor).Motion;
                if (operation == "register")
                    Assert.Equal(applied, motion.BoneKeyframes.Any(key => key.BoneName == "hand" && key.Frame == 7));
                else
                {
                    Assert.Equal(applied, motion.BoneKeyframes.Any(key => key.BoneName == "hand" && key.Frame == 55));
                    Assert.Equal(applied, motion.MorphKeyframes.Any(key => key.MorphName == "smile" && key.Frame == 60));
                    Assert.Equal(!applied || operation == "paste", motion.BoneKeyframes.Any(key => key.BoneName == "root" && key.Frame == 10));
                }
            }
        }
        finally { Close(window, shell); }
        return true;
    }, Token);

    [Fact]
    public async Task ExplicitNavigationCanReuseAnAlreadyBoundSelection() => await session.Dispatch(() =>
    {
        var (window, shell, _, _) = CreateEditor();
        try
        {
            shell.Browser.SelectedBoneIndex = 0;
            shell.CurrentFrame = 7;
            var key = KeyframeAddress.Bone("hand", 15);
            shell.Animation.SelectedKeyframes = [key];
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(7, shell.CurrentFrame);
            Assert.Equal(0, shell.Animation.SelectedBoneIndex);
            shell.Animation.SelectTimelineKeys([key]);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(15, shell.CurrentFrame);
            Assert.Equal(15, shell.Workspace.Session!.CurrentFrame);
            Assert.Equal(1, shell.Browser.SelectedBoneIndex);
            Assert.Equal(1, shell.Animation.SelectedBoneIndex);
        }
        finally { Close(window, shell); }
        return true;
    }, Token);

    [Fact]
    public async Task RegisteringActiveMorphDoesNotFollowTheBrowsersPreviousBone() => await session.Dispatch(async () =>
    {
        var (window, shell, _, actor) = CreateEditor();
        try
        {
            shell.Browser.SelectedBoneIndex = 0;
            shell.CurrentFrame = 7;
            shell.Animation.SelectMorph(0);
            shell.Animation.MorphWeight = .75m;
            await shell.Animation.RegisterKeyframeAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(7, shell.CurrentFrame);
            Assert.Equal(0, shell.Animation.SelectedMorphIndex);
            Assert.Null(shell.Animation.SelectedBoneIndex);
            Assert.Equal(KeyframeAddress.Morph("smile", 7), Assert.Single(shell.Animation.SelectedKeyframes));
            var motion = shell.Workspace.Motions.Single(value => value.ObjectId == actor).Motion;
            Assert.Equal(.75f, Assert.Single(motion.MorphKeyframes, key => key.Frame == 7).Weight);
            Assert.DoesNotContain(motion.BoneKeyframes, key => key.Frame == 7);
        }
        finally { Close(window, shell); }
        return true;
    }, Token);

    [Fact]
    public async Task PointerKeySelectionStillNavigatesToItsTrackAndFrame() => await session.Dispatch(() =>
    {
        var (window, shell, _, _) = CreateEditor();
        try
        {
            shell.Browser.SelectedBoneIndex = 0;
            shell.CurrentFrame = 7;
            var timeline = window.FindControl<EditorTimeline>("FrameTimeline")!;
            shell.Animation.SetTimelineTrackMode(EditorTimelineTrackMode.AllTracks);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var key = KeyframeAddress.Bone("hand", 15);
            int row = timeline.DisplayRows.Select((item, index) => (item, index)).First(pair => pair.item.ContainsChannel(key)).index;
            var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
            Point position = new(timeline.TrackHeaderWidth + (15 - timeline.FirstVisibleFrame) * timeline.PixelsPerFrame,
                EditorTimeline.RulerHeight + (row - timeline.FirstVisibleTrack + .5) * EditorTimeline.TrackRowHeight);
            PressTimeline(window, timeline, pointer, position);
            ReleaseTimeline(window, timeline, pointer, position);
            Assert.Equal(15, shell.CurrentFrame);
            Assert.Equal(1, shell.Animation.SelectedBoneIndex);
            Assert.Equal(key, Assert.Single(shell.Animation.SelectedKeyframes));
        }
        finally { Close(window, shell); }
        return true;
    }, Token);

    [Fact]
    public async Task TypedClosedRangeSelectsCurrentActorsKeysWithoutMovingPlayheadOrBone() => await session.Dispatch(() =>
    {
        var (window, shell, viewport, actor) = CreateEditor();
        try
        {
            shell.Browser.SelectedBoneIndex = 0;
            shell.CurrentFrame = 7;
            shell.Animation.SetTimelineTrackMode(EditorTimelineTrackMode.FollowSelection);
            var source = shell.Workspace.Motions.Single(value => value.ObjectId == actor).Motion;
            Enter(window, "TimelineRangeStartInput", "10"); Enter(window, "TimelineRangeEndInput", "20");
            Assert.Equal("10", shell.Animation.TimelineRangeStartText); Assert.Equal("20", shell.Animation.TimelineRangeEndText);
            Click(window, "SelectTimelineRangeButton");
            var expected = new[] { KeyframeAddress.Bone("root", 10), KeyframeAddress.Bone("hand", 15), KeyframeAddress.Morph("smile", 20) };
            Assert.Equal(expected, shell.Animation.SelectedKeyframes);
            Assert.Equal(expected, window.FindControl<EditorTimeline>("FrameTimeline")!.SelectedKeyframes);
            Assert.Equal(EditorTimelineTrackMode.AllTracks, shell.Animation.TimelineTrackMode);
            Assert.Equal(7, shell.CurrentFrame); Assert.Equal(7, shell.Workspace.Session!.CurrentFrame);
            Assert.Equal(0, shell.Browser.SelectedBoneIndex); Assert.Equal(0, shell.Animation.SelectedBoneIndex);
            Assert.Same(source, shell.Workspace.Motions.Single(value => value.ObjectId == actor).Motion);
            Assert.Empty(shell.Animation.TimelineRangeValidationMessage);
            Click(window, "ClearTimelineSelectionButton");
            Assert.Empty(shell.Animation.SelectedKeyframes);
            Assert.Empty(window.FindControl<EditorTimeline>("FrameTimeline")!.SelectedKeyframes);
            Assert.Equal(7, shell.CurrentFrame); Assert.Equal(0, shell.Browser.SelectedBoneIndex);
            Assert.False(viewport.HasChildWindow);
        }
        finally { Close(window, shell); }
        return true;
    }, Token);

    [Theory]
    [InlineData("oops", "20")]
    [InlineData("", "20")]
    [InlineData("-1", "20")]
    [InlineData("20", "10")]
    [InlineData("0", "2147483648")]
    public async Task InvalidTypedRangeKeepsSelectionAndShowsFeedback(string start, string end) => await session.Dispatch(() =>
    {
        var (window, shell, _, _) = CreateEditor();
        try
        {
            shell.Browser.SelectedBoneIndex = 0; shell.CurrentFrame = 7;
            Enter(window, "TimelineRangeStartInput", "10"); Enter(window, "TimelineRangeEndInput", "10"); Click(window, "SelectTimelineRangeButton");
            var before = shell.Animation.SelectedKeyframes.ToArray();
            Enter(window, "TimelineRangeStartInput", start); Enter(window, "TimelineRangeEndInput", end);
            Click(window, "SelectTimelineRangeButton");
            Assert.Equal(before, shell.Animation.SelectedKeyframes);
            Assert.False(string.IsNullOrWhiteSpace(shell.Animation.TimelineRangeValidationMessage));
            Assert.DoesNotContain("Mda.Text.", shell.Animation.TimelineRangeValidationMessage);
            Assert.Equal(start, window.FindControl<TextBox>("TimelineRangeStartInput")!.Text);
            Assert.Equal(end, window.FindControl<TextBox>("TimelineRangeEndInput")!.Text);
            Assert.Equal(7, shell.CurrentFrame); Assert.Equal(0, shell.Browser.SelectedBoneIndex);
        }
        finally { Close(window, shell); }
        return true;
    }, Token);

    [Fact]
    public async Task ActorSwitchClearsOldSelectionAndRangeNeverTouchesOtherActors() => await session.Dispatch(() =>
    {
        var (window, shell, _, first) = CreateEditor();
        try
        {
            Guid second = AddActor(shell, "second", new VmdMotion { ModelName = "second", BoneKeyframes = [new() { BoneName = "root", Frame = 12 }] });
            shell.RefreshWorkspace(first);
            Enter(window, "TimelineRangeStartInput", "10"); Enter(window, "TimelineRangeEndInput", "20"); Click(window, "SelectTimelineRangeButton");
            Assert.Equal(3, shell.Animation.SelectedKeyframes.Count);
            shell.Browser.SelectedModel = shell.Browser.Models.Single(value => value.ObjectId == second);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(shell.Animation.SelectedKeyframes); Assert.Equal(second, shell.Animation.ObjectId);
            Assert.Equal("0", window.FindControl<TextBox>("TimelineRangeStartInput")!.Text);
            Assert.Equal("12", window.FindControl<TextBox>("TimelineRangeEndInput")!.Text);
            Enter(window, "TimelineRangeStartInput", "10"); Enter(window, "TimelineRangeEndInput", "20"); Click(window, "SelectTimelineRangeButton");
            Assert.Equal(KeyframeAddress.Bone("root", 12), Assert.Single(shell.Animation.SelectedKeyframes));
            Assert.Equal(3, shell.Workspace.Motions.Single(value => value.ObjectId == first).Motion.BoneKeyframes.Count);
            Assert.Single(shell.Workspace.Motions.Single(value => value.ObjectId == second).Motion.BoneKeyframes);
        }
        finally { Close(window, shell); }
        return true;
    }, Token);

    [Fact]
    public async Task TimelineButtonsUseProductionCopyPasteDeleteAndWorkspaceUndo() => await session.Dispatch(() =>
    {
        var (window, shell, _, actor) = CreateEditor();
        try
        {
            Assert.Same(shell.Animation.CopyKeyframesCommand, window.FindControl<Button>("CopyTimelineKeysButton")!.Command);
            Assert.Same(shell.Animation.PasteKeyframesCommand, window.FindControl<Button>("PasteTimelineKeysButton")!.Command);
            Assert.Same(shell.Animation.DeleteKeyframesCommand, window.FindControl<Button>("DeleteTimelineKeysButton")!.Command);
            Enter(window, "TimelineRangeStartInput", "10"); Enter(window, "TimelineRangeEndInput", "20"); Click(window, "SelectTimelineRangeButton");
            Click(window, "CopyTimelineKeysButton"); Assert.True(shell.Animation.CanPaste);
            shell.CurrentFrame = 50; Dispatcher.UIThread.RunJobs(); Click(window, "PasteTimelineKeysButton");
            var pasted = shell.Workspace.Motions.Single(value => value.ObjectId == actor).Motion;
            Assert.Contains(pasted.BoneKeyframes, key => key.BoneName == "root" && key.Frame == 50);
            Assert.Contains(pasted.BoneKeyframes, key => key.BoneName == "hand" && key.Frame == 55);
            Assert.Contains(pasted.MorphKeyframes, key => key.MorphName == "smile" && key.Frame == 60);
            Enter(window, "TimelineRangeStartInput", "50"); Enter(window, "TimelineRangeEndInput", "60"); Click(window, "SelectTimelineRangeButton");
            Assert.Equal(3, shell.Animation.SelectedKeyframes.Count);
            Assert.Equal(0, shell.Animation.HiddenSelectedKeyframeCount);
            Click(window, "DeleteTimelineKeysButton");
            var deleted = shell.Workspace.Motions.Single(value => value.ObjectId == actor).Motion;
            Assert.DoesNotContain(deleted.BoneKeyframes, key => key.Frame >= 50);
            Assert.DoesNotContain(deleted.MorphKeyframes, key => key.Frame >= 50);
            shell.UndoCommand.Execute(null);
            Assert.Contains(shell.Workspace.Motions.Single(value => value.ObjectId == actor).Motion.BoneKeyframes, key => key.Frame == 50);
            shell.UndoCommand.Execute(null);
            Assert.DoesNotContain(shell.Workspace.Motions.Single(value => value.ObjectId == actor).Motion.BoneKeyframes, key => key.Frame >= 50);
        }
        finally { Close(window, shell); }
        return true;
    }, Token);

    [Theory]
    [InlineData(.5)] [InlineData(3)] [InlineData(8)] [InlineData(12)] [InlineData(64)]
    public void PannedNarrowRulerKeepsRegularNumberedTicksAtEachZoom(double zoom)
    {
        const double width = 160, startFrame = 731.25;
        var ticks = EditorTimeline.BuildVisibleTicks(width, startFrame, zoom).Where(tick => tick.IsMajor).ToArray();
        Assert.True(ticks.Length >= 2);
        int interval = ticks[1].Frame - ticks[0].Frame;
        Assert.True(interval > 0);
        Assert.All(ticks, tick => Assert.InRange(tick.X, 0, width));
        Assert.All(ticks.Zip(ticks.Skip(1)), pair => Assert.Equal(interval, pair.Second.Frame - pair.First.Frame));
    }

    [Theory]
    [InlineData("zh-CN", 1100, 720)] [InlineData("zh-CN", 1480, 960)]
    [InlineData("en", 1100, 720)] [InlineData("en", 1480, 960)]
    [InlineData("ja", 1100, 720)] [InlineData("ja", 1480, 960)]
    public async Task ThreeLanguageToolControlsStayInsideTimelineAndWindow(string language, int width, int height) => await session.Dispatch(() =>
    {
        string previous = EditorLocalization.CurrentLanguage;
        var (window, shell, viewport, _) = CreateEditor(width, height);
        try
        {
            EditorLocalization.SetLanguage(language); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            var tools = window.FindControl<Border>("TimelineBatchTools")!;
            Assert.True(tools.Bounds.Width > 0);
            Assert.InRange(tools.Bounds.Height, 1, 80);
            var timeline = window.FindControl<EditorTimeline>("FrameTimeline")!;
            double rulerWidth = timeline.Bounds.Width - timeline.TrackHeaderWidth;
            Assert.InRange(timeline.TrackHeaderWidth, 130, 168);
            Assert.True(rulerWidth / timeline.PixelsPerFrame >= 50);
            Assert.True(EditorTimeline.BuildVisibleTicks(rulerWidth, 0, timeline.PixelsPerFrame).Count(tick => tick.IsMajor) >= 3);
            foreach (string name in ToolNames)
            {
                var control = window.FindControl<Control>(name)!;
                Assert.True(control.IsVisible); Assert.True(control.Bounds.Width > 0); Assert.True(control.Bounds.Height > 0);
                AssertInside(control, tools); AssertInside(control, window);
                if (control is Button button) Assert.DoesNotContain("Mda.Text.", button.Content?.ToString() ?? "");
            }
            shell.PixelsPerFrame = 12;
            window.Width = width == 1100 ? 1480 : 1100;
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Assert.Equal(12, timeline.PixelsPerFrame);
            Assert.Same(shell.Animation.SelectTimelineRangeCommand, window.FindControl<Button>("SelectTimelineRangeButton")!.Command);
            Assert.Same(shell.Animation.ClearTimelineSelectionCommand, window.FindControl<Button>("ClearTimelineSelectionButton")!.Command);
            Assert.False(viewport.HasChildWindow);
        }
        finally { EditorLocalization.SetLanguage(previous); Close(window, shell); }
        return true;
    }, Token);

    [Theory]
    [InlineData("label", 22)]
    [InlineData("reorder", 21)]
    [InlineData("key", 0)]
    [InlineData("scroll", 18)]
    public async Task GroupRefreshDuringResizeUsesChannelIdentity(string change, int first) => await session.Dispatch(() =>
    {
        var tracks = Enumerable.Range(0, 30).Select(i => new EditorTimelineTrack(KeyframeTrackKind.Bone, $"b{i}", [12u])).ToArray();
        var timeline = new EditorTimeline
        {
            HasTracks = true, Tracks = tracks, FullTracks = tracks, TrackHeaderWidth = 120, PixelsPerFrame = 4,
            Groups = [new("actor/bones", "Bones", tracks)], Drafts = [KeyframeAddress.Bone("b29", 30)]
        };
        var window = new Window { Width = 500, Height = 291, Content = timeline };
        try
        {
            window.Show();
            timeline.SetGroupExpanded("actor/bones", true);
            LayoutTimeline(window);
            timeline.FirstVisibleTrack = 21;
            var point = new Point(200, 93);
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.Height = 272;
            LayoutTimeline(window);
            if (change == "scroll") timeline.FirstVisibleTrack = 18;
            var refreshed = tracks.Select(t => new EditorTimelineTrack(t.Kind, t.Name, t.Frames)).ToArray();
            if (change == "reorder") Array.Reverse(refreshed);
            timeline.Groups = [new(change == "key" ? "other/bones" : "actor/bones", "骨骼", refreshed)];
            window.MouseUp(point, MouseButton.Left);
            LayoutTimeline(window);
            Assert.Equal(first, timeline.FirstVisibleTrack);
            if (change == "label")
            {
                EditorTimelineTrack? invoked = null;
                timeline.TrackHeaderInvoked += (_, args) => invoked = args.Track;
                var draft = new Point(240, 256);
                window.MouseMove(draft);
                window.MouseDown(draft, MouseButton.Left);
                window.MouseUp(draft, MouseButton.Left);
                Assert.Same(refreshed[29], invoked);
                Assert.Equal(30, timeline.CurrentFrame);
            }
            return true;
        }
        finally { window.Close(); }
    }, Token);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShorterTracksWhileMovingKeyRespectAuthoredSource(bool full) => await session.Dispatch(() =>
    {
        var tracks = Enumerable.Range(0, 8).Select(i => new EditorTimelineTrack(KeyframeTrackKind.Bone, $"b{i}", [12u])).ToArray();
        var timeline = new EditorTimeline
        {
            HasTracks = true, Tracks = tracks, FullTracks = full ? tracks : [], TrackHeaderWidth = 120, PixelsPerFrame = 4,
            SelectedKeyframes = [KeyframeAddress.Bone("b4", 12)]
        };
        var moves = new List<TimelineKeysMoveRequestedEventArgs>();
        timeline.KeysMoveRequested += (_, e) => moves.Add(e);
        var window = new Window { Width = 500, Height = 132, Content = timeline };
        try
        {
            window.Show();
            LayoutTimeline(window);
            timeline.FirstVisibleTrack = 4;
            IPointer? pointer = null;
            window.AddHandler(InputElement.PointerPressedEvent, (_, e) => pointer = e.Pointer, RoutingStrategies.Tunnel);
            var end = new Point(188, 41);
            void Drag()
            {
                var start = new Point(168, 41);
                window.MouseMove(start);
                window.MouseDown(start, MouseButton.Left);
                window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            }
            Drag();
            Assert.Same(timeline, pointer!.Captured);
            window.Height = 80;
            LayoutTimeline(window);
            timeline.Tracks = tracks[..2];
            Assert.Equal(full, pointer.Captured == timeline);
            window.MouseUp(end, MouseButton.Left);
            Assert.Equal(0, timeline.FirstVisibleTrack);
            if (full) Assert.Equal(KeyframeAddress.Bone("b4", 12), Assert.Single(Assert.Single(moves).Selection));
            else { Assert.Empty(moves); Assert.Empty(timeline.SelectedKeyframes); }
            Drag();
            window.MouseUp(end, MouseButton.Left);
            Assert.Equal(full ? 2 : 1, moves.Count);
            Assert.Equal(KeyframeAddress.Bone("b0", 12), Assert.Single(moves[^1].Selection));
            Assert.All(moves, move => Assert.Equal(5, move.FrameDelta));
            return true;
        }
        finally { window.Close(); }
    }, Token);

    [Fact]
    public async Task RemovingEmptyTrackKeepsBoxSelectionOnFrozenRow() => await session.Dispatch(() =>
    {
        var tracks = Enumerable.Range(0, 6).Select(i => new EditorTimelineTrack(KeyframeTrackKind.Bone, $"b{i}", i == 5 ? [] : [12u])).ToArray();
        var timeline = new EditorTimeline { HasTracks = true, Tracks = tracks, TrackHeaderWidth = 120, PixelsPerFrame = 4 };
        var window = new Window { Width = 500, Height = 80, Content = timeline };
        try
        {
            window.Show();
            LayoutTimeline(window);
            timeline.FirstVisibleTrack = 4;
            var start = new Point(148, 36);
            var end = new Point(184, 47);
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            var selected = KeyframeAddress.Bone("b4", 12);
            Assert.Equal(selected, Assert.Single(timeline.SelectedKeyframes));
            timeline.Tracks = tracks[..5];
            Assert.Equal(4, timeline.FirstVisibleTrack);
            window.MouseUp(end, MouseButton.Left);
            Assert.Equal(3, timeline.FirstVisibleTrack);
            Assert.Equal(selected, Assert.Single(timeline.SelectedKeyframes));
            return true;
        }
        finally { window.Close(); }
    }, Token);

    private static void LayoutTimeline(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    }

    [Theory]
    [InlineData("ruler", 6)]
    [InlineData("box", 6)]
    [InlineData("lost", 6)]
    [InlineData("scroll", 2)]
    [InlineData("focus", 1)]
    [InlineData("projection", 0)]
    [InlineData("reorder", 4)]
    [InlineData("middle", 2)]
    [InlineData("restore", 4)]
    public async Task ResizeDuringCaptureRespectsTrackNavigation(string action, int expectedFirst) => await session.Dispatch(() =>
    {
        var tracks = Enumerable.Range(0, 8).Select(i => new EditorTimelineTrack(KeyframeTrackKind.Bone, $"bone{i}", [12u])).ToArray();
        var timeline = new EditorTimeline { Tracks = tracks, HasTracks = true, TrackHeaderWidth = 120, PixelsPerFrame = 4 };
        var window = new Window { Width = 500, Height = 132, Content = timeline };
        try
        {
            window.Show();
            LayoutTimeline(window);
            timeline.FocusRow = action == "reorder" ? -1 : 0;
            int first = action == "middle" ? 2 : 4;
            timeline.FirstVisibleTrack = first;
            var point = new Point(200, action is "box" or "lost" ? 40 : 12);
            IPointer? pointer = null;
            window.AddHandler(InputElement.PointerPressedEvent, (_, e) => pointer = e.Pointer, RoutingStrategies.Tunnel);
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            Assert.Same(timeline, pointer!.Captured);
            window.Height = 106;
            LayoutTimeline(window);
            window.Height = 80;
            LayoutTimeline(window);
            Assert.Equal(first, timeline.FirstVisibleTrack);
            switch (action)
            {
                case "lost": pointer.Capture(null); break;
                case "scroll": timeline.FirstVisibleTrack = 2; break;
                case "focus": timeline.FocusRow = 1; break;
                case "reorder": timeline.Tracks = tracks.Reverse().ToArray(); break;
                case "projection": timeline.Tracks = tracks[..5]; break;
                case "restore": window.Height = 132; LayoutTimeline(window); break;
            }
            window.MouseUp(point, MouseButton.Left);
            LayoutTimeline(window);
            Assert.Equal(expectedFirst, timeline.FirstVisibleTrack);
            return true;
        }
        finally { window.Close(); }
    }, Token);

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(10)]
    [InlineData(25)]
    public async Task ScrollAndFocusRevealLastTrackKeyAndDraft(int extraHeight) => await session.Dispatch(() =>
    {
        var tracks = Enumerable.Range(0, 8).Select(i => new EditorTimelineTrack(KeyframeTrackKind.Bone, $"bone{i}", [12u])).ToArray();
        var timeline = new EditorTimeline
        {
            Tracks = tracks, HasTracks = true, TrackHeaderWidth = 120, PixelsPerFrame = 4,
            Drafts = [KeyframeAddress.Bone("bone7", 30)]
        };
        double height = EditorTimeline.RulerHeight + 3 * EditorTimeline.TrackRowHeight + extraHeight;
        var window = new Window { Width = 500, Height = height, Content = timeline };
        try
        {
            window.Show();
            LayoutTimeline(window);
            var point = new Point(30, EditorTimeline.RulerHeight + 5);
            window.MouseMove(point);
            window.MouseWheel(point, new Avalonia.Vector(0, -10), RawInputModifiers.Shift);
            LayoutTimeline(window);
            Assert.Equal(5, timeline.FirstVisibleTrack);

            timeline.FirstVisibleTrack = 0;
            timeline.FocusRow = 7;
            Assert.Equal(5, timeline.FirstVisibleTrack);
            window.Height = height + EditorTimeline.TrackRowHeight;
            LayoutTimeline(window);
            Assert.Equal(4, timeline.FirstVisibleTrack);
            window.Height = height;
            LayoutTimeline(window);
            Assert.Equal(5, timeline.FirstVisibleTrack);

            double y = EditorTimeline.RulerHeight + 2.5 * EditorTimeline.TrackRowHeight;
            void ClickAt(int frame, double center)
            {
                var target = new Point(timeline.TrackHeaderWidth + frame * timeline.PixelsPerFrame, center);
                window.MouseMove(target);
                window.MouseDown(target, MouseButton.Left);
                window.MouseUp(target, MouseButton.Left);
                LayoutTimeline(window);
            }
            ClickAt(12, y);
            Assert.Equal(KeyframeAddress.Bone("bone7", 12), Assert.Single(timeline.SelectedKeyframes));
            EditorTimelineTrack? invoked = null;
            timeline.TrackHeaderInvoked += (_, args) => invoked = args.Track;
            ClickAt(30, y + 7);
            Assert.Equal(30, timeline.CurrentFrame);
            Assert.Same(tracks[7], invoked);

            timeline.FocusRow = -1;
            timeline.Tracks = tracks[..2];
            window.MouseWheel(point, new Avalonia.Vector(0, -10), RawInputModifiers.Shift);
            Assert.Equal(0, timeline.FirstVisibleTrack);
            return true;
        }
        finally { window.Close(); }
    }, Token);

    [Fact]
    public async Task ClickingDraftMarkerUsesPixelToleranceAcrossZoomLevels() => await session.Dispatch(() =>
    {
        var (window, shell, _, _) = CreateEditor();
        try
        {
            var timeline = window.FindControl<EditorTimeline>("FrameTimeline")!;
            shell.CurrentFrame = 25;
            shell.Animation.SelectBone(0);
            shell.Animation.PositionX = 2m;
            Assert.Equal([25], shell.Animation.DraftFrames);

            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            int row = timeline.DisplayRows
                .Select((item, index) => (item, index))
                .First(pair => pair.item.ContainsChannel(KeyframeAddress.Bone("root", 0))).index;
            var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
            double y = EditorTimeline.RulerHeight + (row - timeline.FirstVisibleTrack + .5) * EditorTimeline.TrackRowHeight + 7;

            shell.CurrentFrame = 0;
            shell.PixelsPerFrame = 64;
            timeline.FirstVisibleFrame = 20;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(64, timeline.PixelsPerFrame);

            double highZoomX = timeline.TrackHeaderWidth + (25 - timeline.FirstVisibleFrame) * timeline.PixelsPerFrame;
            PressTimeline(window, timeline, pointer, new(highZoomX + 16, y));
            Assert.Equal(0, shell.CurrentFrame);
            MoveTimeline(window, timeline, pointer, new(highZoomX + 32, y));
            ReleaseTimeline(window, timeline, pointer, new(highZoomX + 32, y));
            Assert.Equal(0, shell.CurrentFrame);

            PressTimeline(window, timeline, pointer, new(highZoomX + 2, y));
            Assert.Equal(25, shell.CurrentFrame);
            ReleaseTimeline(window, timeline, pointer, new(highZoomX + 2, y));
            Assert.Equal(25, shell.CurrentFrame);

            shell.CurrentFrame = 0;
            shell.PixelsPerFrame = 0.5;
            timeline.FirstVisibleFrame = 0;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0.5, timeline.PixelsPerFrame);

            double lowZoomX = timeline.TrackHeaderWidth + (25 - timeline.FirstVisibleFrame) * timeline.PixelsPerFrame;
            PressTimeline(window, timeline, pointer, new(lowZoomX + 6, y));
            Assert.Equal(0, shell.CurrentFrame);
            ReleaseTimeline(window, timeline, pointer, new(lowZoomX + 6, y));
            Assert.NotEqual(25, shell.CurrentFrame);

            shell.CurrentFrame = 0;
            Dispatcher.UIThread.RunJobs();
            var draftTarget = timeline.PrepareContextTarget(new Point(lowZoomX + 2, y));
            Assert.Equal(25u, draftTarget?.Frame);
            Assert.Equal(TimelineContextArea.Blank, draftTarget?.Area);
            PressTimeline(window, timeline, pointer, new(lowZoomX + 2, y));
            Assert.Equal(25, shell.CurrentFrame);
            ReleaseTimeline(window, timeline, pointer, new(lowZoomX + 2, y));
            Assert.Equal(25, shell.CurrentFrame);
            return true;
        }
        finally { Close(window, shell); }
    }, Token);

    [Fact]
    public async Task RightClickTargetsKeysKeepsMultiselectionAndPastesAtTheClickedFrame() => await session.Dispatch(() =>
    {
        var (window, shell, _, actor) = CreateEditor();
        try
        {
            var timeline = window.FindControl<EditorTimeline>("FrameTimeline")!;
            var root = KeyframeAddress.Bone("root", 10);
            var hand = KeyframeAddress.Bone("hand", 15);
            var groupMenu = RightClick(window, timeline, new Point(4, EditorTimeline.RulerHeight + EditorTimeline.TrackRowHeight / 2));
            InvokeItem(groupMenu, "Mda.Text.Menu.ExpandAll");
            int Row(KeyframeAddress key) => timeline.DisplayRows.Select((row, index) => (row, index))
                .First(pair => !pair.row.IsGroup && pair.row.ContainsChannel(key)).index;
            Point At(int row, int frame) => new(timeline.TrackHeaderWidth + (frame - timeline.FirstVisibleFrame) * timeline.PixelsPerFrame,
                EditorTimeline.RulerHeight + (row - timeline.FirstVisibleTrack + .5) * EditorTimeline.TrackRowHeight);

            var keyMenu = RightClick(window, timeline, At(Row(root), 10));
            Assert.Equal(root, Assert.Single(shell.Animation.SelectedKeyframes));
            Assert.Equal(10, shell.CurrentFrame);
            Assert.False(MenuEntry(keyMenu, "Mda.Text.c2449cd74350").IsEffectivelyEnabled);
            keyMenu.Close();
            shell.Animation.TimelineRangeStartText = "10"; shell.Animation.TimelineRangeEndText = "15";
            shell.Animation.SelectTimelineRangeCommand.Execute(null);
            keyMenu = RightClick(window, timeline, At(Row(root), 10));
            Assert.Equal(new[] { root, hand }, shell.Animation.SelectedKeyframes);
            InvokeItem(keyMenu, "Mda.Text.c61bade89d5a");
            Assert.True(shell.Animation.CanPaste);

            var emptyMenu = RightClick(window, timeline, At(Row(root), 40));
            Assert.Equal(new[] { root, hand }, shell.Animation.SelectedKeyframes);
            Assert.True(MenuEntry(emptyMenu, "Mda.Text.c2449cd74350").IsEffectivelyEnabled);
            Assert.DoesNotContain(emptyMenu.Items.OfType<MenuItem>(), item => item.Command == shell.Animation.DeleteKeyframesCommand);
            InvokeItem(emptyMenu, "Mda.Text.c2449cd74350");
            var motion = shell.Workspace.Motions.Single(m => m.ObjectId == actor).Motion;
            Assert.Contains(motion.BoneKeyframes, key => key.BoneName == "root" && key.Frame == 40);
            Assert.Contains(motion.BoneKeyframes, key => key.BoneName == "hand" && key.Frame == 45);

            var header = At(Row(hand), 0).WithX(4);
            var headerMenu = RightClick(window, timeline, header);
            Assert.Equal("hand", shell.Animation.SelectionName);
            InvokeItem(headerMenu, "Mda.Text.Menu.SelectTrackKeys");
            Assert.Equal(new[] { hand, KeyframeAddress.Bone("hand", 45) }, shell.Animation.SelectedKeyframes);
            timeline.Focus();
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(shell.Animation.SelectedKeyframes);
            Assert.False(window.FindControl<Button>("ClearTimelineSelectionButton")!.IsEffectivelyEnabled);

            shell.SceneSelectionIndex = 1;
            var scene = window.FindControl<EditorTimeline>("SceneFrameTimeline")!;
            var cameraMenu = RightClick(window, scene, new Point(scene.TrackHeaderWidth + 20 * scene.PixelsPerFrame,
                EditorTimeline.RulerHeight + EditorTimeline.TrackRowHeight / 2));
            Assert.True(MenuEntry(cameraMenu, "Mda.Text.a619bd96a115").IsEffectivelyEnabled);
            Assert.DoesNotContain(cameraMenu.Items.OfType<MenuItem>(), item => Equals(item.Header, EditorLocalization.Text("Mda.Text.e4b84a93325e")));
            InvokeItem(cameraMenu, "Mda.Text.Menu.JumpToFrame");
            Assert.Equal(20, shell.CurrentFrame);
        }
        finally { Close(window, shell); }
        return true;
    }, Token);

    [Fact]
    public async Task GroupKeyInterpolationMenuIsDisabledDuringPlayback() => await session.Dispatch(() =>
    {
        var (window, shell, _, _) = CreateEditor();
        try
        {
            var timeline = window.FindControl<EditorTimeline>("FrameTimeline")!;
            var root = KeyframeAddress.Bone("root", 10);
            int row = timeline.DisplayRows.Select((track, index) => (track, index))
                .Single(pair => pair.track.IsGroup && pair.track.ContainsChannel(root)).index;
            var keyPoint = new Point(timeline.TrackHeaderWidth + 10 * timeline.PixelsPerFrame,
                EditorTimeline.RulerHeight + (row - timeline.FirstVisibleTrack + .5) * EditorTimeline.TrackRowHeight);
            var menu = RightClick(window, timeline, keyPoint);
            Assert.True(MenuEntry(menu, "Mda.Text.d20383c88bb0").IsEffectivelyEnabled);
            menu.Close();

            shell.PlaybackClock = () => 0;
            shell.PlayCommand.Execute(null);
            menu = RightClick(window, timeline, keyPoint);
            Assert.True(shell.IsPlaying);
            Assert.False(MenuEntry(menu, "Mda.Text.d20383c88bb0").IsEffectivelyEnabled);
            menu.Close();
        }
        finally { Close(window, shell); }
        return true;
    }, Token);

    [Fact]
    public async Task TimelineZoomButtonsFollowBothLimits() => await session.Dispatch(() =>
    {
        var (window, shell, _, _) = CreateEditor();
        try
        {
            var zoomIn = window.FindControl<Button>("TimelineZoomInButton")!;
            var zoomOut = window.FindControl<Button>("TimelineZoomOutButton")!;
            shell.PixelsPerFrame = EditorTimeline.MaximumPixelsPerFrame;
            Assert.False(zoomIn.IsEffectivelyEnabled); Assert.True(zoomOut.IsEffectivelyEnabled);
            shell.PixelsPerFrame = EditorTimeline.MinimumPixelsPerFrame;
            Assert.True(zoomIn.IsEffectivelyEnabled); Assert.False(zoomOut.IsEffectivelyEnabled);
            Click(window, "TimelineZoomInButton");
            Assert.True(zoomIn.IsEffectivelyEnabled); Assert.True(zoomOut.IsEffectivelyEnabled);
        }
        finally { Close(window, shell); }
        return true;
    }, Token);

    private static ContextMenu RightClick(EditorWindow window, EditorTimeline timeline, Point position)
    {
        ContextMenu? opened = null;
        using var subscription = ContextMenu.OpenedEvent.AddClassHandler<ContextMenu>((menu, _) => opened = menu);
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        var location = timeline.TranslatePoint(position, window)!.Value;
        window.MouseMove(location);
        window.MouseDown(location, MouseButton.Right);
        window.MouseUp(location, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        return Assert.IsType<ContextMenu>(opened);
    }

    private static MenuItem MenuEntry(ContextMenu menu, string key) =>
        menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, EditorLocalization.Text(key)));

    private static void InvokeItem(ContextMenu menu, string key)
    {
        var item = MenuEntry(menu, key);
        Assert.True(item.IsEffectivelyEnabled);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
        Dispatcher.UIThread.RunJobs();
    }

    private static void PressTimeline(EditorWindow window, EditorTimeline timeline, Pointer pointer, Point position)
    {
        var windowPoint = timeline.TranslatePoint(position, window)!.Value;
        timeline.RaiseEvent(new PointerPressedEventArgs(timeline, pointer, window, windowPoint, 1,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None));
        Dispatcher.UIThread.RunJobs();
    }

    private static void MoveTimeline(EditorWindow window, EditorTimeline timeline, Pointer pointer, Point position)
    {
        var windowPoint = timeline.TranslatePoint(position, window)!.Value;
        timeline.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, timeline, pointer, window, windowPoint, 2,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), KeyModifiers.None));
        Dispatcher.UIThread.RunJobs();
    }

    private static void ReleaseTimeline(EditorWindow window, EditorTimeline timeline, Pointer pointer, Point position)
    {
        var windowPoint = timeline.TranslatePoint(position, window)!.Value;
        timeline.RaiseEvent(new PointerReleasedEventArgs(timeline, pointer, window, windowPoint, 3,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public async Task BoneKeyHistoryKeepsModernBindingButStillInvalidatesTemporalHistory() => await session.Dispatch(() =>
    {
        var (window, shell, viewport, actor) = CreateEditor();
        try
        {
            var workspace = shell.Workspace;
            var project = workspace.Session;
            Assert.Same(EditorModernRenderEngine.Instance, workspace.RenderEngine);
            shell.Browser.SelectedBoneIndex = 0;
            shell.CurrentFrame = 7;
            shell.Animation.PositionX = 2m;
            Dispatcher.UIThread.RunJobs();
            object Field(string name) => typeof(EditorViewportHost).GetField(name,
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(viewport)!;
            var binding = Field("renderBinding");
            long revision = (long)Field("revision"), generation = (long)Field("historyGeneration");
            long content = shell.ContentRevision, bindings = shell.RenderBindingRevision;
            shell.Animation.RegisterKeyframeCommand.Execute(null);
            Check(true, false);
            Assert.True(workspace.SetGuessMaterialRoles(false));
            Check(true, true);
            shell.UndoCommand.Execute(null);
            Check(true, true);
            shell.UndoCommand.Execute(null);
            Check(false, false);
            shell.RedoCommand.Execute(null);
            Check(true, false);
            shell.RedoCommand.Execute(null);
            Check(true, true);
            long pluginRevision = workspace.PluginRenderRevision;
            workspace.SetStyleGlobalParameters("test.style", new("test.style", "global"));
            Check(true, false);
            Assert.True(workspace.PluginRenderRevision > pluginRevision);
            Assert.Equal(workspace.PluginRenderRevision, ((EditorModernPluginRenderState)Field("pluginRenderState")).Revision);
            var second = AddActor(shell, "second", new VmdMotion { ModelName = "second", BoneKeyframes = [new() { BoneName = "root" }] });
            Check(true, true);
            workspace.RemoveModel(second);
            Check(true, true);

            void Check(bool registered, bool reset)
            {
                Dispatcher.UIThread.RunJobs();
                Assert.Same(project, workspace.Session);
                Assert.False(viewport.HasChildWindow);
                Assert.True(shell.ContentRevision > content);
                Assert.True((long)Field("historyGeneration") > generation);
                Assert.Equal(reset, shell.RenderBindingRevision != bindings);
                Assert.Equal(reset, !ReferenceEquals(binding, Field("renderBinding")));
                Assert.Equal(reset, revision != (long)Field("revision"));
                var keys = workspace.Motions.Single(item => item.ObjectId == actor).Motion.BoneKeyframes;
                Assert.Equal(registered, keys.Any(key => key.Frame == 7 && key.BoneName == "root" && key.Translation.X == 2));
                content = shell.ContentRevision;
                bindings = shell.RenderBindingRevision;
                binding = Field("renderBinding");
                revision = (long)Field("revision");
                generation = (long)Field("historyGeneration");
            }
        }
        finally { Close(window, shell); }
        return true;
    }, Token);

    [Fact]
    public async Task ModernReusesBindingsAcrossActorTrackChanges() => await session.Dispatch(() =>
    {
        using var shell = new EditorShellViewModel();
        var id = AddActor(shell, "tracks", new VmdMotion { ModelName = "tracks", BoneKeyframes = [new() { BoneName = "root" }] });
        shell.RefreshWorkspace(id);
        var workspace = shell.Workspace;
        var project = workspace.Session;
        foreach (var motion in new VmdMotion[]
        {
            new() { ModelName = "tracks", MorphKeyframes = [new() { MorphName = "smile", Frame = 8, Weight = .5f }] },
            new() { ModelName = "tracks", BoneKeyframes = [new() { BoneName = "hand", Frame = 12 }],
                IkKeyframes = [new() { Frame = 3 }], CameraKeyframes = [new() { Frame = 4 }],
                LightKeyframes = [new() { Frame = 5 }], SelfShadowKeyframes = [new() { Frame = 6 }] }
        })
        {
            long content = shell.ContentRevision, bindings = shell.RenderBindingRevision;
            workspace.CommitMotion(id, motion);
            Assert.Same(project, workspace.Session);
            Assert.True(shell.ContentRevision > content);
            Assert.Equal(bindings, shell.RenderBindingRevision);
        }
        return true;
    }, Token);

    private static (EditorWindow Window, EditorShellViewModel Shell, EditorViewportHost Viewport, Guid Actor) CreateEditor(int width = 1480, int height = 960)
    {
        var window = new EditorWindow(false) { Width = width, Height = height };
        var viewport = window.FindControl<EditorViewportHost>("SceneViewport")!;
        viewport.IsVisible = false; // Formal UI and workspace only: no native child window or GPU renderer.
        var shell = new EditorShellViewModel();
        Guid actor = AddActor(shell, "batch", new VmdMotion
        {
            ModelName = "batch", BoneKeyframes = [new() { BoneName = "root" }, new() { BoneName = "root", Frame = 10 }, new() { BoneName = "hand", Frame = 15 }],
            MorphKeyframes = [new() { MorphName = "smile", Frame = 20, Weight = .5f }], IkKeyframes = [new() { Frame = 30 }],
            CameraKeyframes = [new() { Frame = 15 }], LightKeyframes = [new() { Frame = 15 }]
        });
        shell.RefreshWorkspace(actor); window.DataContext = shell; window.Show(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        return (window, shell, viewport, actor);
    }

    private static Guid AddActor(EditorShellViewModel shell, string name, VmdMotion motion)
    {
        var basis = MorphApplicationTests.Model([MorphApplicationTests.Position("smile", Vector3.UnitY)]);
        var model = new PmxModel
        {
            Header = basis.Header, Name = name, EnglishName = "", Comment = "", EnglishComment = "", Vertices = basis.Vertices,
            Faces = basis.Faces, Textures = [], Materials = basis.Materials, Morphs = basis.Morphs, RigidBodies = [], Joints = [], SoftBodies = [],
            Bones = [basis.Bones[0], new() { Name = "hand", EnglishName = "", Position = Vector3.UnitY, ParentIndex = 0,
                DeformDepth = 0, Flags = PmxBoneFlags.AllowRotate | PmxBoneFlags.AllowTranslate }], DisplayFrames = []
        };
        string path = Path.Combine(Path.GetTempPath(), "mda-timeline-batch-fixture", name + ".pmx");
        Guid id = shell.Workspace.AddModel(path, EditorProjectWorkspace.CreateModelAsset(model, path, Token), ModelRole.Prop);
        shell.Workspace.CommitMotion(id, motion); return id;
    }

    private static void Enter(EditorWindow window, string name, string text)
    {
        var box = window.FindControl<TextBox>(name)!;
        Assert.True(box.Focus()); box.SelectAll();
        if (text.Length == 0)
        {
            window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.None, null);
            window.KeyRelease(Key.Back, RawInputModifiers.None, PhysicalKey.None, null);
        }
        else window.KeyTextInput(text);
        Dispatcher.UIThread.RunJobs(); Assert.Equal(text, box.Text);
    }

    private static void Click(EditorWindow window, string name)
    {
        // Hit-test the geometry displayed by the headless compositor after the range controls reflow.
        window.UpdateLayout(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs();
        var button = window.FindControl<Button>(name)!;
        Assert.True(button.IsEnabled, name + " must be enabled");
        Point point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseMove(point);
        Dispatcher.UIThread.RunJobs();
        window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); Dispatcher.UIThread.RunJobs();
    }

    private static void AssertInside(Control child, Control parent)
    {
        Point point = child.TranslatePoint(default, parent)!.Value;
        Assert.True(point.X >= -.1 && point.Y >= -.1 && point.X + child.Bounds.Width <= parent.Bounds.Width + .1
            && point.Y + child.Bounds.Height <= parent.Bounds.Height + .1,
            $"{child.Name} at {point} size {child.Bounds.Size} spills outside {parent.Name} size {parent.Bounds.Size}");
    }

    private static void Close(EditorWindow window, EditorShellViewModel shell)
    {
        window.DataContext = null; window.Close(); shell.Dispose(); Dispatcher.UIThread.RunJobs();
    }

    public async ValueTask DisposeAsync() => await Task.Run(session.Dispose).ConfigureAwait(false);
}
