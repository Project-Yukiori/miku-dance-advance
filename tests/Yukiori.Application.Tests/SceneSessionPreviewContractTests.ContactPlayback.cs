// Copyright (c) 2027 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Xunit;
using Yukiori.Formats;

namespace Yukiori.Application.Tests;

public sealed partial class SceneSessionPreviewContractTests
{
    private const int TickRate = OfflineFramePlan.SimulationTicksPerSecond;

    [Theory]
    [InlineData(ContactMode.Off, true, false)]
    [InlineData(ContactMode.Standard, false, false)]
    [InlineData(ContactMode.Standard, true, true)]
    [InlineData(ContactMode.Enhanced, false, true)]
    public async Task PlacedActorsMatchTheirSoloTicksAcrossDisplayRates(ContactMode mode, bool allow, bool active)
    {
        var (layout, first) = ContactActor(allow);
        var other = layout.Add("second", "second.pmx", ModelRole.Character, SharedPhysicsFixture.Rest(first.Model));
        var offset = new Vector3(8, 0, -4);
        layout.SetTransform(other.Id, offset, new Quaternion(0, 1, 0, 0), 1);
        // Same model instance, different contact histories. The second thigh leaves two frames later.
        var second = first with { ObjectId = other.Id, Motion = new VmdMotion
        {
            MorphKeyframes = first.Motion.MorphKeyframes.Select(k => new VmdMorphKeyframe
            {
                MorphName = k.MorphName, Weight = k.Weight,
                Frame = k.MorphName == "release" ? k.Frame + 2 : k.Frame
            }).ToArray()
        } };

        foreach (bool shared in new[] { false, true })
        {
            var a = Assert.Single(await Play([first], shared, 30));
            var b = Assert.Single(await Play([second], shared, 60));
            // Up to frame one both motions agree. Shared bodies round-trip through
            // world space, so compare both corrections in the second actor's world.
            for (int tick = 0; tick <= 4; tick++)
            {
                var original = a.Frames[tick].Right;
                var transformed = b.Frames[tick].Right;
                Assert.Equal(ContactValues(Placed(original)), ContactValues(Placed(transformed)));
                if (!shared) Assert.Equal(ContactValues(original), ContactValues(transformed));
            }
            Assert.Equal(active, a.Frames[5].Right.Panels.Any(p => p.Releasing));
            Assert.Equal(active, b.Frames[5].Right.Positions.Count > 0);
            Assert.DoesNotContain(b.Frames[5].Right.Panels, p => p.Releasing);
            Assert.Equal(active, b.Frames[13].Right.Panels.Any(p => p.Releasing));
            foreach (int fps in new[] { 30, 60, TickRate })
            {
                var pair = await Play([first, second], shared, fps);
                AssertContactTicks(a, pair[0]);
                AssertContactTicks(b, pair[1]);
                Assert.Equal(a.Skins, pair[0].Skins);
                Assert.Equal(b.Skins, pair[1].Skins);
            }
        }

        PanelCorrectionStep Placed(PanelCorrectionStep step) => step with
        {
            Positions = step.Positions.ToDictionary(k => k.Key, k => Place(k.Value, offset))
        };

        Task<Reader[]> Play(SceneActorMotion[] actors, bool shared, int fps)
            => CompareContactPlayback(layout.Objects.Where(o => actors.Any(a => a.ObjectId == o.Id)).ToArray(),
                actors, shared, fps, mode, first.ObjectId, offset);
    }

    private static Vector3 Place(Vector3 p, Vector3 offset) => offset + new Vector3(-p.X, p.Y, -p.Z);

    private static async Task<Reader[]> CompareContactPlayback(EditableSceneObject[] objects,
        SceneActorMotion[] actors, bool shared, int fps, ContactMode mode, Guid first, Vector3 offset)
    {
        var worlds = new List<TrackingSharedBackend>();
        TrackingSharedBackend CreateWorld()
        {
            var world = new TrackingSharedBackend();
            worlds.Add(world);
            return world;
        }
        SceneAnimationSession Open(bool preview) => new(objects, actors, _ => CreateWorld(),
            cancellationToken: Token, sharedPhysicsFactory: shared ? CreateWorld : null)
        {
            // Independent realtime samples each tick. Independent editor batches are tested separately.
            ContinueAfterMotionEnd = preview && !shared,
            DeferVertexSkinningToRenderer = preview
        };
        using var offline = Open(false);
        using var playback = Open(true);
        var full = new Reader[actors.Length];
        var sparse = new Reader[actors.Length];
        for (int i = 0; i < actors.Length; i++)
        {
            full[i] = new() { RequiresCpuVertices = true };
            sparse[i] = new();
            offline.SetPanelContactConsumers(actors[i].ObjectId, [full[i]], mode);
            playback.SetPanelContactConsumers(actors[i].ObjectId, [sparse[i]], mode);
        }
        // Match RunAsync's explicit seek. Initial binding alone does not reset the solver.
        foreach (var reader in full.Concat(sparse))
        {
            reader.Frames.Clear();
            reader.Skins.Clear();
        }
        playback.Seek(0, Token);

        const int endFrame = 20;
        int ticksPerDisplay = TickRate / fps;
        var result = await OfflineFrameRunner.RunAsync(offline, new(16, 16, new(fps), 0, endFrame), (output, _) =>
        {
            if (output.Sample.Index > 0) AdvancePreview(playback, 1d / fps);
            playback.FlushPendingPreviewLeaves(Token);
            var world = output.Scene.Surface.Snapshot.Vertices.ToArray();
            Assert.Equal(world, playback.Frame.Surface.Snapshot.Vertices.ToArray());
            int tick = checked((int)output.Sample.Index * ticksPerDisplay);
            int start = 0;
            for (int i = 0; i < actors.Length; i++)
            {
                Assert.Equal(tick + 1, full[i].Frames.Count);
                Assert.Equal(tick + 1, sparse[i].Frames.Count);
                foreach (var vertex in full[i].Skins[tick])
                {
                    var p = vertex.Position;
                    var expected = actors[i].ObjectId == first ? p : Place(p, offset);
                    Assert.Equal(expected, world[start++].Position);
                }
            }
            Assert.Equal(world.Length, start);
            return ValueTask.CompletedTask;
        }, cancellationToken: Token);
        Assert.Equal(endFrame * TickRate / OfflineFramePlan.SourceFramesPerSecond, result.SimulationTicks);
        for (int i = 0; i < actors.Length; i++)
        {
            AssertContactTicks(full[i], sparse[i]);
            Assert.Empty(full[i].Frames[^1].Right.Positions);
        }
        Assert.Equal(shared ? 2 : 2 * actors.Length, worlds.Count);
        Assert.All(worlds, world =>
        {
            Assert.Equal(result.SimulationTicks, world.Steps);
            Assert.Equal(0, world.ImpulseCount);
        });
        return full;
    }

    private static void AssertContactTicks(Reader expected, Reader actual)
    {
        Assert.Equal(expected.Frames.Count, actual.Frames.Count);
        for (int tick = 0; tick < expected.Frames.Count; tick++)
        {
            var a = expected.Frames[tick];
            var b = actual.Frames[tick];
            Assert.False(a.IsPreview);
            Assert.False(b.IsPreview);
            Assert.Equal(tick, a.Version - expected.Frames[0].Version);
            Assert.Equal(tick, b.Version - actual.Frames[0].Version);
            Assert.Equal(ContactValues(a.Right), ContactValues(b.Right));
            Assert.Equal(ContactValues(a.Left), ContactValues(b.Left));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TeleportAndRebindCannotClearTheOtherActorsRelease(bool shared)
    {
        var (layout, first) = ContactActor(false);
        var second = layout.Add("other", "other.pmx", ModelRole.Character, SharedPhysicsFixture.Rest(first.Model));
        using var pair = new SceneAnimationSession(layout.Objects, [first, first with { ObjectId = second.Id }],
            _ => new TrackingSharedBackend(), cancellationToken: Token,
            sharedPhysicsFactory: shared ? () => new TrackingSharedBackend() : null);
        using var solo = ContactScene(false, shared, false, out var id, out _, out _);
        var edited = new Reader();
        var sibling = new Reader();
        var control = new Reader();
        pair.SetPanelContactConsumers(first.ObjectId, [edited], ContactMode.Enhanced);
        pair.SetPanelContactConsumers(second.Id, [sibling], ContactMode.Enhanced);
        solo.SetPanelContactConsumers(id, [control], ContactMode.Enhanced);
        for (int tick = 1; tick <= 40; tick++)
        {
            pair.Advance(1d / TickRate, Token);
            solo.Advance(1d / TickRate, Token);
            if (tick == 5)
            {
                Assert.True(Assert.Single(edited.Frames[^1].Right.Panels).Releasing);
                pair.MarkPanelContactTeleport(first.ObjectId);
            }
            if (tick == 6)
            {
                Assert.Empty(edited.Frames[^1].Right.Positions);
                Assert.NotEmpty(sibling.Frames[^1].Right.Positions);
                pair.SetPanelContactConsumers(first.ObjectId, [edited]);
                Assert.Empty(edited.Frames[^1].Right.Panels);
            }
        }
        AssertContactTicks(control, sibling);
    }

    [Theory]
    [InlineData(ContactMode.Off, true, false)]
    [InlineData(ContactMode.Standard, false, false)]
    [InlineData(ContactMode.Standard, true, true)]
    [InlineData(ContactMode.Enhanced, false, true)]
    public void IndependentEditorCatchUpUsesTheLastAuthoredInputForIntermediateTicks(
        ContactMode mode, bool allow, bool active)
    {
        using var editor = ContactScene(allow, false, false, out var id, out _, out var batch);
        using var single = ContactScene(allow, false, false, out var other, out _, out var steps);
        var grouped = new Reader { RequiresCpuVertices = true };
        var reference = new Reader { RequiresCpuVertices = true };
        editor.SetPanelContactConsumers(id, [grouped], mode);
        single.SetPanelContactConsumers(other, [reference], mode);
        editor.Advance(3d / TickRate, Token);
        editor.Advance(2d / TickRate, Token);
        for (int tick = 0; tick < 5; tick++) single.Advance(1d / TickRate, Token);

        Assert.Equal(5, batch.Steps);
        Assert.Equal(5, steps.Steps);
        Assert.Equal(6, grouped.Frames.Count);
        Assert.Equal(6, reference.Frames.Count);
        Assert.Equal(steps.Bodies.Select(b => (b.Transform, b.Velocity)), batch.Bodies.Select(b => (b.Transform, b.Velocity)));
        // Only the last three vertices belong to the moving support. Tick 4 in the
        // second batch already sees tick 5's release morph, before the single-step path.
        Assert.Equal(reference.Skins[3], grouped.Skins[3]);
        Assert.NotEqual(reference.Skins[4][^1].Position, grouped.Skins[4][^1].Position);
        Assert.Equal(reference.Skins[5][^1].Position, grouped.Skins[4][^1].Position);
        Assert.Equal(reference.Skins[5], grouped.Skins[5]);
        Assert.Equal(active, reference.Frames[4].Right.Positions.Count > 0);
        Assert.Equal(active, grouped.Frames[4].Right.Panels.Any(p => p.Releasing));
        if (active)
        {
            int Witnesses(Reader reader) => Assert.Single(reader.Frames[4].Right.Panels).Witnesses[LimbPart.Thigh];
            Assert.Equal((13, 0), (Witnesses(reference), Witnesses(grouped)));
        }
        else Assert.Equal(ContactValues(reference.Frames[4].Right), ContactValues(grouped.Frames[4].Right));
    }
}
