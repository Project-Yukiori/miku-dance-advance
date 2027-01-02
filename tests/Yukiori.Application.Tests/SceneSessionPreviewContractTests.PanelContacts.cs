// Copyright (c) 2027 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Reflection;
using System.Text.Json;
using Yukiori.Animation;
using Yukiori.Core;
using Yukiori.Formats;
using Yukiori.Formats.Pmx.Editing;
using Xunit;

namespace Yukiori.Application.Tests;

public sealed partial class SceneSessionPreviewContractTests
{
    private static readonly JsonSerializerOptions ContactJson = new() { IncludeFields = true };

    private static string ContactValues(PanelCorrectionStep step) => JsonSerializer.Serialize(step, ContactJson);

    private sealed class Reader : IPanelContactConsumer
    {
        public bool RequiresCpuVertices { get; set; }
        public List<PanelContactFrame> Frames { get; } = [];
        public List<SceneVertex[]> Skins { get; } = [];

        public void Consume(PanelContactFrame frame, ReadOnlySpan<SceneVertex> vertices)
        {
            Frames.Add(frame);
            Skins.Add(vertices.ToArray());
        }
    }

    private static SceneAnimationSession ContactScene(bool allow, bool shared, bool realtime,
        out Guid id, out PmxModel model, out TrackingSharedBackend backend)
    {
        var grid = PmxPanelRecognitionTests.Grid(allow: allow, seam: "sewn");
        var target = grid.Vertices.Select(v => new Vector3(v.Position.Z, v.Position.Y, -v.Position.X)).ToArray();
        target[^3] = new(-.57f, 5.9f, -.2f);
        target[^2] = new(-.70f, 5.5f, 0);
        target[^1] = new(-.70f, 5.9f, .2f);
        var bones = grid.Bones.Select((bone, i) => bone.Name.Length == 0
            ? PmxLimbAdapterTests.Bone($"link{i}", bone.Position, bone.ParentIndex) : bone).ToArray();
        model = PmxModelCloner.CloneWith(grid, bones: bones, morphs:
        [
            new() { Name = "contact", EnglishName = "", ControlPanel = 4, Type = PmxMorphType.Position,
                PositionOffsets = grid.Vertices.Select((v, i) => new PmxMorph.PositionOffset(i, target[i] - v.Position)).ToArray() },
            new() { Name = "release", EnglishName = "", ControlPanel = 4, Type = PmxMorphType.Position,
                PositionOffsets = Enumerable.Range(target.Length - 3, 3).Select(i => new PmxMorph.PositionOffset(i, 20 * Vector3.UnitY)).ToArray() },
            // Moving the support alone leaves the thigh capsule beside the sheet.
            // Separate the cloth from both the support and the swept volume.
            new() { Name = "clear", EnglishName = "", ControlPanel = 4, Type = PmxMorphType.Position,
                PositionOffsets = Enumerable.Range(0, target.Length - 3).Select(i => new PmxMorph.PositionOffset(i, 20 * Vector3.UnitZ)).ToArray() }
        ]);
        var motion = new VmdMotion { MorphKeyframes = [
            new() { MorphName = "contact", Weight = 1 }, new() { MorphName = "contact", Frame = 32, Weight = 1 },
            new() { MorphName = "release", Frame = 1 }, new() { MorphName = "release", Frame = 2, Weight = 1 },
            new() { MorphName = "release", Frame = 30, Weight = 1 }, new() { MorphName = "release", Frame = 31 },
            new() { MorphName = "clear", Frame = 9 }, new() { MorphName = "clear", Frame = 10, Weight = 1 },
            new() { MorphName = "clear", Frame = 30, Weight = 1 },
            new() { MorphName = "clear", Frame = 31 }] };
        var layout = new SceneCompositionEditor();
        id = layout.Add("sheet", "sheet.pmx", ModelRole.Character, SharedPhysicsFixture.Rest(model)).Id;
        var world = backend = new();
        return new(layout.Objects, [new(id, model, motion)], _ => world, cancellationToken: Token,
            sharedPhysicsFactory: shared ? () => world : null) { ContinueAfterMotionEnd = realtime };
    }

    private static List<int> ObserveSkin(SceneAnimationSession session)
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var animator = typeof(CharacterAnimationController).GetField("animator", flags)!.GetValue(ControllerAt(session, 0));
        var lengths = new List<int>();
        Action<int, int, int> observe = (_, start, end) => lengths.Add(end - start);
        typeof(CharacterAnimator).GetField("skinningRangeObserverForTesting", flags)!.SetValue(animator, observe);
        return lengths;
    }

    [Theory]
    [InlineData(ContactMode.Off, true, false)]
    [InlineData(ContactMode.Standard, false, false)]
    [InlineData(ContactMode.Standard, true, true)]
    [InlineData(ContactMode.Enhanced, false, true)]
    public void ContactDemandIsResolvedOnceBeforeEitherSideAndTracksEveryPose(ContactMode mode, bool allow, bool enabled)
    {
        using var scene = ContactScene(allow, false, true, out var id, out var model, out var world);
        using var reference = ContactScene(allow, false, true, out _, out _, out _);
        var pass = PmxContacts.PrepareAutomatic(model, LimbSide.Right, mode);
        var sparse = new Reader(); var cpu = new Reader(); var second = new Reader();
        var calls = ObserveSkin(scene);
        scene.SetPanelContactConsumers(id, [sparse, cpu, second], mode);
        Assert.Empty(calls); // Already skinned at construction.
        Assert.Equal(reference.Frame.Surface.Snapshot.Vertices.ToArray(), cpu.Skins[0]);
        for (int tick = 0; tick <= 124; tick++)
        {
            calls.Clear();
            scene.DeferVertexSkinningToRenderer = tick % 7 != 0;
            cpu.RequiresCpuVertices = tick % 3 == 0;
            second.RequiresCpuVertices = tick % 6 == 0;
            if (tick > 0)
            {
                scene.Advance(1d / 120, Token);
                reference.Advance(1d / 120, Token);
            }
            var frame = sparse.Frames[tick];
            Assert.Equal(tick + 1L, frame.Version);
            Assert.Same(frame, cpu.Frames[tick]);
            Assert.Same(frame, second.Frames[tick]);
            var raw = reference.Frame.Surface.Snapshot.Vertices.ToArray();
            var expected = pass.Step(Array.ConvertAll(raw, v => v.Position),
                ControllerAt(reference, 0).BoneWorldMatrices.Select(m => m.Translation).ToArray());
            Assert.Equal(ContactValues(expected), ContactValues(frame.Right));
            Assert.Empty(frame.Left.Positions);
            if (tick == 1) Assert.Equal(enabled, frame.Right.Positions.Count != 0);
            if (tick == 5 && enabled) Assert.True(Assert.Single(frame.Right.Panels).Releasing);
            if (!scene.DeferVertexSkinningToRenderer || cpu.RequiresCpuVertices)
            {
                if (tick > 0) Assert.Equal([raw.Length], calls);
                Assert.Equal(raw, cpu.Skins[tick]);
                Assert.Equal(raw, second.Skins[tick]);
                Assert.Equal(raw, scene.Frame.Surface.Snapshot.Vertices.ToArray());
                if (tick > 0) Assert.Equal([raw.Length], calls);
            }
            else
            {
                Assert.Empty(sparse.Skins[tick]);
                Assert.False(frame.Deformation!.IsMaterialized);
                Assert.All(calls, length => Assert.Equal(1, length));
                // After the last possible capsule sweep (frame 10), allow the full
                // 32-step decay before checking every stationary, separated sample.
                if (!enabled || tick is > 72 and <= 120)
                {
                    Assert.Empty(expected.Positions);
                    Assert.Empty(pass.QueryCurrentCandidates());
                    Assert.Empty(calls);
                }
                if (tick == 1 && enabled) Assert.InRange(calls.Count, 35, raw.Length - 1);
            }
        }
        Assert.Equal(124, world.Steps);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void ContactCatchUpVisitsUnpublishedStepsButNotDisplayReflections(bool shared, bool realtime)
    {
        using var scene = ContactScene(true, shared, realtime, out var id, out _, out var backend);
        using var control = ContactScene(true, shared, realtime, out _, out _, out var baseline);
        scene.DeferVertexSkinningToRenderer = true;
        var reader = new Reader();
        scene.SetPanelContactConsumers(id, [reader], ContactMode.Standard);
        scene.StabilizePhysicsAtCurrentFrame(3, Token);
        control.StabilizePhysicsAtCurrentFrame(3, Token);
        foreach (double interval in new[] { .5, 4.5, 3.5, 1.5 })
        {
            AdvancePreview(scene, interval / 120);
            control.Advance(interval / 120, Token);
            Assert.Equal(backend.Steps + 1, reader.Frames.Count);
            Assert.Equal(baseline.Steps, backend.Steps);
            Assert.Equal(baseline.Bodies.Select(b => b.Transform), backend.Bodies.Select(b => b.Transform));
            Assert.Equal(ControllerAt(control, 0).BoneWorldMatrices, ControllerAt(scene, 0).BoneWorldMatrices);
        }
        Assert.Equal(13, backend.Steps);
        Assert.All(reader.Frames.Skip(1), f => Assert.False(f.Deformation!.IsMaterialized));
    }

    [Fact]
    public async Task SharedPreviewAndOfflineFramesMatchThroughContactAndRelease()
    {
        using var preview = ContactScene(false, true, false, out var a, out _, out _);
        using var export = ContactScene(false, true, false, out var b, out _, out _);
        var sparse = new Reader(); var full = new Reader { RequiresCpuVertices = true };
        preview.DeferVertexSkinningToRenderer = true;
        preview.SetPanelContactConsumers(a, [sparse], ContactMode.Enhanced);
        export.SetPanelContactConsumers(b, [full], ContactMode.Enhanced);
        full.Frames.Clear();
        var result = await OfflineFrameRunner.RunAsync(export, new(16, 16, new(30), 0, 31), (output, _) =>
        {
            if (full.Frames.Count > 1) AdvancePreview(preview, 1d / 30);
            Assert.Equal(full.Frames.Count, sparse.Frames.Count);
            Assert.Equal(output.Scene.Surface.Snapshot.Vertices.ToArray(), preview.Frame.Surface.Snapshot.Vertices.ToArray());
            return ValueTask.CompletedTask;
        }, cancellationToken: Token);
        Assert.Equal(result.SimulationTicks + 1, sparse.Frames.Count);
        Assert.Contains(sparse.Frames, f => f.Right.Panels.Any(p => p.Releasing));
        Assert.Equal(full.Frames.Select(f => ContactValues(f.Right)), sparse.Frames.Select(f => ContactValues(f.Right)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PhysicalPreviewLeafRetainsItsContactSampleUntilPublication(bool full)
    {
        SharedRigidPlaybackTests.WithPhysicalPreview(() =>
        {
            using var scene = ContactScene(true, true, false, out var id, out var model, out _);
            scene.DeferVertexSkinningToRenderer = true;
            var reader = new Reader { RequiresCpuVertices = full };
            scene.SetPanelContactConsumers(id, [reader], ContactMode.Standard);
            var calls = ObserveSkin(scene);
            AdvancePreview(scene, 1d / 30);
            Assert.True(scene.HasPendingPreviewLeaves);
            Assert.Equal(5, reader.Frames.Count);
            Assert.NotEmpty(reader.Frames[^1].Right.Positions);
            int count = calls.Sum();
            if (full) Assert.Equal(4 * model.Vertices.Count, count);
            else Assert.InRange(count, 1, 4 * model.Vertices.Count - 1);
            scene.FlushPendingPreviewLeaves(Token);
            Assert.Same(reader.Frames[^1].Deformation, scene.Frame.Surface.Snapshot.WholeDeformation);
            Assert.Equal(count, calls.Sum());
            Assert.Equal(5, reader.Frames.Count);
        });
    }

    [Fact]
    public void LateCpuReadOnlyFillsUnevaluatedRangesOfTheRetainedPose()
    {
        using var scene = ContactScene(true, false, true, out var id, out var model, out _);
        using var control = ContactScene(true, false, true, out _, out _, out _);
        scene.DeferVertexSkinningToRenderer = true;
        scene.SetPanelContactConsumers(id, [new Reader()], ContactMode.Standard);
        var calls = ObserveSkin(scene);
        var retained = scene.Advance(1d / 120, Token).Surface.Snapshot;
        Assert.InRange(calls.Sum(), 35, model.Vertices.Count - 1);
        var original = control.Advance(1d / 120, Token).Surface.Snapshot;
        Assert.Equal(original.Vertices.ToArray(), retained.Vertices.ToArray());
        Assert.Equal(model.Vertices.Count, calls.Sum());
    }
}
