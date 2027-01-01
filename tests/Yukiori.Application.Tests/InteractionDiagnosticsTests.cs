// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Numerics;
using System.Text.Json;
using Yukiori.Core;
using Yukiori.Formats;
using Yukiori.Physics;
using Xunit;

namespace Yukiori.Application.Tests;

[CollectionDefinition("Interaction diagnostics", DisableParallelization = true)]
public sealed class InteractionDiagnosticsCollection;

[Collection("Interaction diagnostics")]
public sealed class InteractionDiagnosticsTests : IDisposable
{
    public InteractionDiagnosticsTests() => InteractionDiagnostics.Stop();
    public void Dispose() => InteractionDiagnostics.Stop();

    [Fact]
    public void DisabledRecordingAllocatesNothingAndDoesNotCreateASession()
    {
        var previous = InteractionDiagnostics.Snapshot();
        InteractionDiagnostics.Record("warmup");
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10_000; ++i) InteractionDiagnostics.Record("disabled", i);
        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
        Assert.False(InteractionDiagnostics.IsEnabled);
        Assert.Equal(previous.Events.Length, InteractionDiagnostics.Snapshot().Events.Length);
    }

    [Fact]
    public void RingRetainsNewestEventsAndReportsOverwritesAndCorrelation()
    {
        InteractionDiagnostics.Start(new() { Capacity = 16, CaptureSlowWindows = false });
        for (int i = 0; i < 40; ++i) InteractionDiagnostics.Record("input", i, i - 1, i);
        var report = InteractionDiagnostics.Snapshot();
        Assert.Equal(16, report.Events.Length);
        Assert.Equal(24, report.OverwrittenEvents);
        Assert.Equal(24, report.Events[0].CorrelationId);
        Assert.Equal(39, report.Events[^1].CorrelationId);
        Assert.Equal(38, report.Events[^1].RelatedId);
        Assert.True(report.Events[^1].NativeThreadId > 0);
        Assert.True(report.Events[^1].Timestamp >= report.Events[0].Timestamp);
        Assert.Equal(Stopwatch.Frequency, report.TimestampFrequency);
    }

    [Fact]
    public void ScopeCapturesDurationAllocationAndExplicitSlowTrigger()
    {
        InteractionDiagnostics.Start(new() { Capacity = 32, SlowThreshold = TimeSpan.Zero, CaptureSlowWindows = false });
        using (InteractionDiagnostics.Measure("pose", 71, 70)) { GC.KeepAlive(new byte[1024]); }
        var entry = Assert.Single(InteractionDiagnostics.Snapshot().Events);
        Assert.Equal("pose", entry.Stage);
        Assert.Equal(71, entry.CorrelationId);
        Assert.True(entry.ElapsedTicks >= 0);
        Assert.True(entry.AllocatedBytes >= 1024);
        Assert.True(entry.Slow);
    }

    [Fact]
    public void StoppingRetainsPendingSlowWindowAndReportsMissingAfterWindow()
    {
        InteractionDiagnostics.Start(new() { Capacity = 16, SlowThreshold = TimeSpan.FromMilliseconds(50), AfterSlowWindow = TimeSpan.FromSeconds(10) });
        InteractionDiagnostics.Record("before", 1);
        InteractionDiagnostics.Record("slow", 2, elapsedTicks: Stopwatch.Frequency / 10);
        InteractionDiagnostics.Record("after", 3);
        InteractionDiagnostics.Stop();
        var report = InteractionDiagnostics.Snapshot();
        var window = Assert.Single(report.SlowWindows);
        Assert.Equal(["before", "slow", "after"], window.Events.Select(e => e.Stage).ToArray());
        Assert.True(window.AfterTruncated);
        Assert.False(report.Recording);
    }

    [Fact]
    public void EnabledDirectRecordingHasNoPerEventManagedAllocation()
    {
        InteractionDiagnostics.Start(new() { Capacity = 16, CaptureSlowWindows = false });
        InteractionDiagnostics.Record("warmup", 1);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10_000; ++i) InteractionDiagnostics.Record("input", i);
        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
    }

    [Fact]
    public void ParallelWritersRemainBoundedAndAccountForEveryAttempt()
    {
        InteractionDiagnostics.Start(new() { Capacity = 32, CaptureSlowWindows = false });
        Parallel.For(0, 4_000, i => InteractionDiagnostics.Record("parallel", i));
        var report = InteractionDiagnostics.Snapshot();
        Assert.InRange(report.Events.Length, 1, 32);
        Assert.Equal(4_000, report.Events.Length + report.OverwrittenEvents + report.ContendedEvents);
        Assert.Equal(report.Events.Length, report.Events.Select(e => e.Sequence).Distinct().Count());
    }

    [Fact]
    public async Task ExportFreezesSessionAndKeepsMetadataWithoutRequiringRecordingToStop()
    {
        string path = Path.Combine(Path.GetTempPath(), "mda-diagnostics-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            InteractionDiagnostics.Start(new() { Capacity = 16, CaptureSlowWindows = false }, new Dictionary<string, string> { ["quality"] = "SMAA High" });
            InteractionDiagnostics.Record("present", 5);
            await InteractionDiagnostics.ExportAsync(path, TestContext.Current.CancellationToken);
            using var json = JsonDocument.Parse(await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
            Assert.Equal("SMAA High", json.RootElement.GetProperty("Metadata").GetProperty("quality").GetString());
            Assert.Equal("present", json.RootElement.GetProperty("Events")[0].GetProperty("Stage").GetString());
            Assert.True(InteractionDiagnostics.IsEnabled);
            InteractionDiagnostics.Record("next", 6);
            Assert.Equal(2, InteractionDiagnostics.Snapshot().Events.Length);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void BridgePoseEventSourcesPreservesParallelMultiActorExecutionAndCapturesPhases()
    {
        var baseModel = SharedPhysicsFixture.Model();
        var model = new PmxModel
        {
            Header = baseModel.Header,
            Name = baseModel.Name,
            EnglishName = baseModel.EnglishName,
            Comment = baseModel.Comment,
            EnglishComment = baseModel.EnglishComment,
            Vertices = baseModel.Vertices.ToArray(),
            Faces = baseModel.Faces.ToArray(),
            Textures = baseModel.Textures.ToArray(),
            Materials = baseModel.Materials.ToArray(),
            Bones = baseModel.Bones.ToArray(),
            Morphs = baseModel.Morphs.ToArray(),
            DisplayFrames = baseModel.DisplayFrames.ToArray(),
            RigidBodies = baseModel.RigidBodies.ToArray(),
            Joints = baseModel.Joints.ToArray(),
            SoftBodies = baseModel.SoftBodies.ToArray(),
        };
        var rest = SharedPhysicsFixture.Rest(model);
        var layout = new SceneCompositionEditor();
        var actors = Enumerable.Range(0, 6).Select(i =>
        {
            var obj = layout.Add("diag" + i, $"diag{i}.pmx", ModelRole.Character, rest);
            layout.SetTransform(obj.Id, new(i * 4f, 0, 0), Quaternion.Identity, 1);
            return layout.Objects[^1];
        }).ToArray();
        var motions = actors.Select((a, i) => new SceneActorMotion(
            a.Id, model, SharedPhysicsFixture.Motion(30, new(0.2f * (i + 1), 0, 0)), PhysicsEnabled: true)).ToArray();

        InteractionDiagnostics.Start(new() { Capacity = 4096, CaptureSlowWindows = false, BridgePoseEventSources = true });
        static bool IsPoseEventSourceEnabled() =>
            EventSource.GetSources().SingleOrDefault(s => s.Name == "MDA-PoseEvaluation")?.IsEnabled() == true;
        Assert.False(IsPoseEventSourceEnabled());

        var threads = new ConcurrentBag<int>();
        int active = 0, peak = 0;
        using var overlap = new ManualResetEventSlim();
        using var parallel = new SceneAnimationSession(
            layout.Objects, motions,
            _ => new ParallelProbeBackend(threads, () =>
            {
                int now = Interlocked.Increment(ref active);
                int old;
                do { old = peak; if (old >= now) break; } while (Interlocked.CompareExchange(ref peak, now, old) != old);
                if (now >= 2) overlap.Set();
                if (Environment.ProcessorCount >= 2) overlap.Wait(TimeSpan.FromMilliseconds(200));
                Interlocked.Decrement(ref active);
            }),
            cancellationToken: CancellationToken.None);

        var pInit = parallel.StabilizePhysicsAtCurrentFrame(4, CancellationToken.None);
        var pAdv = parallel.Advance(1.0 / 30, CancellationToken.None);
        var report = InteractionDiagnostics.Snapshot();

        Assert.False(IsPoseEventSourceEnabled());
        Assert.Contains(report.Events, e => e.Stage == "initialization.compose");
        if (Environment.ProcessorCount >= 2)
            Assert.True(peak >= 2 || threads.Distinct().Count() >= 2, $"Expected parallel workers under BridgePoseEventSources, peak={peak} threads={threads.Distinct().Count()}");

        using var cts = new CancellationTokenSource();
        using var oracle = new SceneAnimationSession(
            layout.Objects, motions,
            _ => new ParallelProbeBackend([], null),
            cancellationToken: cts.Token);
        var sInit = oracle.StabilizePhysicsAtCurrentFrame(4, cts.Token);
        var sAdv = oracle.Advance(1.0 / 30, cts.Token);
        Assert.Equal(sInit.Surface.Snapshot.Vertices.ToArray(), pInit.Surface.Snapshot.Vertices.ToArray());
        Assert.Equal(sAdv.Surface.Snapshot.Vertices.ToArray(), pAdv.Surface.Snapshot.Vertices.ToArray());
    }

    private sealed class ParallelProbeBackend(ConcurrentBag<int> threads, Action? onStep) : ICharacterPhysicsBackend
    {
        private Matrix4x4[] bodies = [];
        public string Name => "parallel-probe";
        public IReadOnlyList<string> Diagnostics => Array.Empty<string>();
        public bool SupportsConcurrentIndependentWorlds => true;
        public void Initialize(CharacterPhysicsDefinition definition, ReadOnlySpan<Matrix4x4> bodyWorldTransforms) => bodies = bodyWorldTransforms.ToArray();
        public void SetKinematicTarget(int bodyIndex, Matrix4x4 worldTransform, float stepSeconds) => bodies[bodyIndex] = worldTransform;
        public Matrix4x4 GetBodyWorldTransform(int bodyIndex) => bodies[bodyIndex];
        public void Step(float stepSeconds) { threads.Add(Environment.CurrentManagedThreadId); onStep?.Invoke(); }
        public void Dispose() { }
    }
}
