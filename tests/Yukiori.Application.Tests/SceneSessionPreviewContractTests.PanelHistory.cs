// Copyright (c) 2027 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Xunit;
using Yukiori.Animation;
using Yukiori.Core;
using Yukiori.Formats;

namespace Yukiori.Application.Tests;

public sealed partial class SceneSessionPreviewContractTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void StationaryReleaseInvalidatesOnlyTheOutputSkin(bool shared, bool deferred)
    {
        using var scene = ContactScene(true, shared, !shared, out var id, out _, out var world);
        world.Gravity = Vector3.Zero;
        scene.DeferVertexSkinningToRenderer = deferred;
        var reader = new Reader();
        scene.SetPanelContactPreview(id, ContactMode.Standard, [reader]);
        for (int i = 0; i < 8; i++) AdvancePreview(scene, 1d / TickRate);
        var first = scene.GetPanelPreviewHistory(id)!.Current;
        var skin = first.LocalFrame.Surface.Snapshot;
        var before = skin.Vertices.ToArray();
        var original = reader.Frames[^1];
        var bones = ControllerAt(scene, 0).BoneWorldMatrices.ToArray();
        var calls = ObserveSkin(scene);
        AdvancePreview(scene, 1d / TickRate);
        var history = scene.GetPanelPreviewHistory(id)!;
        Assert.Equal(bones, ControllerAt(scene, 0).BoneWorldMatrices);
        Assert.Same(first, history.Previous);
        Assert.Equal(first.Version + 1, history.Current.Version);
        var next = history.Current.LocalFrame.Surface.Snapshot;
        var current = reader.Frames[^1];
        Assert.True(Assert.Single(original.Right.Panels).Releasing);
        Assert.True(Assert.Single(current.Right.Panels).Releasing);
        Assert.NotEmpty(current.Right.Positions);
        Assert.NotSame(first.Corrections, history.Current.Corrections);
        Assert.NotEmpty(next.VertexRevision.GetChangedRanges(skin.VertexRevision));
        if (deferred)
        {
            Assert.Same(original.Deformation, current.Deformation);
            Assert.Same(first.Corrections, skin.WholeDeformation!.Corrections);
            Assert.Same(history.Current.Corrections, next.WholeDeformation!.Corrections);
            Assert.False(skin.WholeDeformation.HasSameInputs(next.WholeDeformation));
            Assert.Empty(calls);
        }
        else Assert.Equal(reader.Skins[^2], reader.Skins[^1]);
        var after = scene.Frame.Surface.Snapshot.Vertices.ToArray();
        Assert.NotEqual(before, after);
        Assert.Equal(next.Vertices.ToArray(), after);
        foreach (var (i, p) in original.Right.Positions) Assert.Equal(p, before[i].Position);
        foreach (var (i, p) in current.Right.Positions) Assert.Equal(p, after[i].Position);
        Assert.Equal(before, skin.Vertices.ToArray());
        scene.Advance(0, Token);
        Assert.Same(history, scene.GetPanelPreviewHistory(id));
        scene.MarkPanelContactTeleport(id);
        scene.Advance(1d / TickRate, Token);
        var cut = scene.GetPanelPreviewHistory(id)!;
        Assert.Null(cut.Previous);
        Assert.Null(cut.Current.Corrections);
        Assert.Equal(deferred ? current.Deformation!.CopyReferenceVertices() : reader.Skins[^1],
            scene.Frame.Surface.Snapshot.Vertices.ToArray());
        Assert.Equal(10, world.Steps);
    }

    [Theory]
    [InlineData(false, true, ContactMode.Standard)]
    [InlineData(true, false, ContactMode.Enhanced)]
    public void AlternatingPreviewDemandRetainsEveryTickAndBothDisplays(bool shared, bool allow, ContactMode mode)
    {
        using var scene = ContactScene(allow, shared, !shared, out var id, out var model, out var world);
        using var control = ContactScene(allow, shared, !shared, out var other, out _, out var reference);
        var sparse = new Reader();
        var full = new Reader();
        var second = new Reader();
        var expected = new Reader { RequiresCpuVertices = true };
        scene.SetPanelContactPreview(id, mode, [sparse, full, second]);
        control.SetPanelContactPreview(other, mode, [expected]);
        var calls = ObserveSkin(scene);
        var last = scene.GetPanelPreviewHistory(id)!.Current;
        var retained = new List<(SceneSnapshot Actual, SceneSnapshot Expected)>();
        for (int tick = 1; tick <= 124; tick++)
        {
            calls.Clear();
            scene.DeferVertexSkinningToRenderer = tick % 4 != 0;
            full.RequiresCpuVertices = tick % 4 is 2 or 3;
            second.RequiresCpuVertices = tick % 4 == 3;
            AdvancePreview(scene, 1d / TickRate);
            control.Advance(1d / TickRate, Token);
            var history = scene.GetPanelPreviewHistory(id)!;
            Assert.Same(last, history.Previous);
            last = history.Current;
            Assert.Equal(1L + tick, last.Version);
            Assert.Same(sparse.Frames[tick], second.Frames[tick]);
            var changes = expected.Frames[tick].Right.Positions;
            var actual = last.Corrections?.Changes.ToArray() ?? [];
            Assert.Equal(changes.Keys.Order(), actual.Select(e => e.Index));
            foreach (var item in actual) Assert.Equal(changes[item.Index], item.Position);

            if (tick % 4 == 1)
            {
                Assert.Empty(sparse.Skins[tick]);
                Assert.False(sparse.Frames[tick].Deformation!.IsMaterialized);
                Assert.All(calls, length => Assert.Equal(1, length));
                Assert.True(calls.Count < model.Vertices.Count);
                if (tick == 1) Assert.InRange(calls.Count, 35, model.Vertices.Count - 1);
                if (tick is > 72 and <= 120) Assert.Empty(calls);
            }
            else
            {
                Assert.Equal(expected.Skins[tick], full.Skins[tick]);
                Assert.Equal(expected.Skins[tick], second.Skins[tick]);
                Assert.Equal([model.Vertices.Count], calls);
            }
            retained.Add((scene.Frame.Surface.Snapshot, control.Frame.Surface.Snapshot));
        }
        Assert.Equal(124, world.Steps);
        Assert.Equal(reference.Steps, world.Steps);
        Assert.Equal(0, world.ImpulseCount);
        AssertContactTicks(expected, sparse);
        foreach (var pair in retained)
            Assert.Equal(pair.Expected.Vertices.ToArray(), pair.Actual.Vertices.ToArray());
    }

    [Fact]
    public void FractionalPreviewReprojectsReleaseWithoutReusingTheTickOrAgeingIt()
    {
        var (layout, actor) = ContactActor(false);
        var keys = actor.Motion.MorphKeyframes.Where(k => k.MorphName != "clear");
        var moving = actor with { Motion = new VmdMotion { MorphKeyframes = [
            .. keys, new() { MorphName = "clear", Frame = 1 },
            new() { MorphName = "clear", Frame = 2, Weight = .01f }] } };
        var world = new TrackingSharedBackend();
        using var scene = new SceneAnimationSession(layout.Objects, [moving], _ => world, cancellationToken: Token)
            { ContinueAfterMotionEnd = true, DeferVertexSkinningToRenderer = true };
        var reader = new Reader();
        scene.SetPanelContactPreview(actor.ObjectId, ContactMode.Enhanced, [reader]);
        scene.Advance(5d / TickRate, Token);
        var live = reader.Frames[^1];
        var prior = scene.GetPanelPreviewHistory(actor.ObjectId)!.Current;
        scene.Advance(.5 / TickRate, Token);
        var paused = scene.GetPanelPreviewHistory(actor.ObjectId)!;
        Assert.Same(live, reader.Frames[^1]);
        Assert.Same(prior, paused.Previous);
        var visible = scene.Frame.Surface.Snapshot.Vertices.ToArray();
        var edits = paused.Current.Corrections!.Changes.ToArray();
        Assert.NotEmpty(edits);
        foreach (var edit in edits)
        {
            Assert.NotEqual(live.Right.Positions[edit.Index].Z, edit.Position.Z);
            Assert.Equal(live.Right.Positions[edit.Index].X, edit.Position.X);
            Assert.Equal(edit.Position, visible[edit.Index].Position);
        }

        var draft = new Dictionary<int, BoneLocalTransform> { [4] = new(8 * Vector3.UnitY, Quaternion.Identity) };
        InvokeInternal(scene, "PreviewInteractiveBones", [actor.ObjectId, draft, 0d, Token]);
        var edited = scene.GetPanelPreviewHistory(actor.ObjectId)!;
        Assert.Null(edited.Current.Corrections);
        Assert.Same(paused.Current, edited.Previous);
        draft.Clear();
        InvokeInternal(scene, "PreviewInteractiveBones", [actor.ObjectId, draft, 0d, Token]);
        Assert.Same(edited.Current, scene.GetPanelPreviewHistory(actor.ObjectId)!.Previous);
        Assert.Equal(visible, scene.Frame.Surface.Snapshot.Vertices.ToArray());
        Assert.Equal(5, world.Steps);
    }

    [Fact]
    public void RebindingOneActorRetainsTheOtherActorsReleaseAndDeferredRange()
    {
        using var scene = ClockPair(false, out var a, out var b, out var world);
        scene.SetPanelContactPreview(a, ContactMode.Enhanced);
        scene.SetPanelContactPreview(b, ContactMode.Enhanced);
        scene.Advance(5d / TickRate, Token);
        var first = scene.GetPanelPreviewHistory(a)!;
        var sibling = scene.GetPanelPreviewHistory(b)!;
        Assert.NotNull(first.Current.Corrections);
        Assert.NotNull(sibling.Current.Corrections);
        Assert.NotSame(first.Current.Corrections, sibling.Current.Corrections);
        var bSkin = sibling.Current.LocalFrame.Surface.Snapshot.WholeDeformation!;
        Assert.False(bSkin.IsMaterialized);
        scene.SetPanelContactPreview(a, ContactMode.Standard);
        Assert.Same(sibling, scene.GetPanelPreviewHistory(b));
        var ranges = scene.Frame.Surface.Snapshot.DeformationRanges;
        Assert.Equal(2, ranges.Count);
        Assert.Null(ranges[0].Deformation.Corrections);
        Assert.Same(bSkin, ranges[1].Deformation);
        Assert.False(bSkin.IsMaterialized);
        scene.Advance(1d / TickRate, Token);
        Assert.Same(sibling.Current, scene.GetPanelPreviewHistory(b)!.Previous);
        Assert.Equal(6, world.Steps);
        Assert.Equal(0, world.ImpulseCount);
    }

    [Fact]
    public void DeferredCatchUpKeepsTheLastDisplayInsteadOfAnIntermediateTick()
    {
        SharedRigidPlaybackTests.WithPhysicalPreview(() =>
        {
            using var scene = ContactScene(false, true, false, out var id, out _, out var world);
            var reader = new Reader();
            scene.DeferVertexSkinningToRenderer = true;
            scene.SetPanelContactPreview(id, ContactMode.Enhanced, [reader]);
            var seed = scene.GetPanelPreviewHistory(id)!.Current;
            AdvancePreview(scene, 1d / 30);
            Assert.True(scene.HasPendingPreviewLeaves);
            var history = scene.GetPanelPreviewHistory(id)!;
            Assert.Same(seed, history.Previous);
            Assert.Equal(2, history.Current.Version);
            Assert.Equal(5, reader.Frames.Count);
            Assert.Equal(4, world.Steps);
            Assert.NotNull(history.Current.Corrections);
            Assert.Same(history, scene.GetPanelPreviewHistory(id));
            Assert.All(reader.Frames.Skip(1), f => Assert.False(f.Deformation!.IsMaterialized));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProjectPreviewDropsStaleDisplaysOnSeekAndModeChange(bool shared)
    {
        using var project = ContactProject(false, shared, out var id, 3);
        Assert.Null(project.GetPanelPreviewHistory(id));
        var raw = project.Frame.Surface.Snapshot.Vertices.ToArray();
        project.SetPanelContactPreview(id, ContactMode.Enhanced);
        var seed = project.GetPanelPreviewHistory(id)!;
        Assert.NotNull(seed.Current.Corrections);
        var corrected = project.Frame.Surface.Snapshot.Vertices.ToArray();
        Assert.NotEqual(raw, corrected);
        project.SetPanelContactPreview(id, ContactMode.Standard);
        Assert.Equal(raw, project.Frame.Surface.Snapshot.Vertices.ToArray());
        project.SetPanelContactPreview(id, ContactMode.Enhanced);
        Assert.Null(project.GetPanelPreviewHistory(id)!.Previous);
        project.Advance(5d / TickRate, Token);
        Assert.NotNull(project.GetPanelPreviewHistory(id)!.Previous);
        project.Seek(10, Token);
        var seek = project.GetPanelPreviewHistory(id)!;
        Assert.Null(seek.Previous);
        Assert.Null(seek.Current.Corrections);
        project.ReplayTo(0, Token);
        Assert.Null(project.GetPanelPreviewHistory(id)!.Previous);
        Assert.Equal(corrected, project.Frame.Surface.Snapshot.Vertices.ToArray());
        project.SetPanelContactPreview(id);
        Assert.Null(project.GetPanelPreviewHistory(id));
        Assert.Equal(raw, project.Frame.Surface.Snapshot.Vertices.ToArray());
        Assert.Equal(corrected, seed.Current.LocalFrame.Surface.Snapshot.Vertices.ToArray());
    }
}
