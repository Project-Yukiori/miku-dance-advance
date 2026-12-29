// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Mda.App;
using Yukiori.Application;
using Yukiori.Rendering.D3D12;
using Yukiori.Rendering.D3D12.ModernV2;
using Yukiori.ViewOutput.D3D12;
using Xunit;

namespace Mda.Integration.Tests;

[Collection(EditorFrameAgeDiagnosticsCollection.Name)]
public sealed class FrameRecordingDiagnosticsTests
{
    private static readonly D3D12FrameStatistics Frame = new(43, 1, 0, 17, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, "private", "private")
    {
        SceneRecordMilliseconds = 1000, SceneRecordAllocatedBytes = 123,
        GeometryCacheMilliseconds = 2000, EditorVisibilityCpuMilliseconds = 3000, EditorVisibilityAllocatedBytes = 789
    };

    private static EditorViewportFrameStatistics ConvertFrame(D3D12RecordingDiagnostics? recording)
    {
        var stats = new D3D12PresentationStatistics(1, 0, 0, 0, 64, 64, 2,
            Frame with { RecordingSamples = recording?.Snapshot(Frame) });
        return EditorViewportRenderer.ToPresentationStatistics(
            D3D12RealtimeViewRenderer.ToViewPresentationStatistics(stats)).Frame!;
    }

    [Fact]
    public void ProcessSwitchIsOptInAndMissingSamplesStayMissing()
    {
        Assert.Equal(Environment.GetEnvironmentVariable("MDA_RECORDING_DIAGNOSTICS") == "1",
            D3D12RecordingDiagnostics.Start() is not null);
        Assert.Null(ConvertFrame(D3D12RecordingDiagnostics.Create(false)).RecordingSamples);
    }

    [Fact]
    public void CountsEarlyBreakAndBothChildScansWithoutChangingTiles()
    {
        var recording = D3D12RecordingDiagnostics.Create(true)!;
        ModernV2TransparencyPlan.Rect rect = new(0, 0, 256, 128);
        List<ModernV2TransparencyPlan.PrimitiveCoverage> input = [new(rect, 40), new(rect, 1)];
        var original = ModernV2TransparencyPlan.Create(256, 128, 1, input, []);
        using (recording.Plan.Measure())
        {
            var measured = ModernV2TransparencyPlan.Create(256, 128, 1, input, [], recording);
            Assert.Equal(original.Tiles, measured.Tiles);
        }
        Assert.Equal(2, recording.Tiles);
        Assert.Equal(3, recording.TileVisits);
        Assert.Equal(5, recording.CoverageTests);
        Assert.Contains("calls=1;", recording.Snapshot(Frame).Single(s => s.Stage == "render.cpu.transparent-plan").Detail);
    }

    [Fact]
    public async Task FailedPlanAndConcurrentRecordingsDoNotCarryOver()
    {
        var failed = D3D12RecordingDiagnostics.Create(true)!;
        Assert.Throws<InvalidOperationException>(() =>
        {
            using var scope = failed.Plan.Measure();
            ModernV2TransparencyPlan.Create(1, 1, 1, [new(new(0, 0, 1, 1), int.MaxValue)], [], failed);
        });
        var reports = await Task.WhenAll(Enumerable.Range(1, 8).Select(i => Task.Run(() =>
        {
            var d = D3D12RecordingDiagnostics.Create(true)!;
            using (d.SceneSort.Measure()) d.SceneSort.Triangles = i;
            using (d.DepthSort.Measure()) d.DepthSort.Triangles = 100 + i;
            d.EndRecording();
            var samples = d.Snapshot(Frame);
            d.SceneSort.Triangles = -1;
            return samples;
        })));
        for (int i = 0; i < reports.Length; ++i)
        {
            var samples = reports[i];
            Assert.Equal(7, samples.Select(s => s.Stage).Distinct().Count());
            Assert.Equal($"calls=1;triangles={i + 1}", samples.Single(s => s.Stage == "render.cpu.transparent-sort").Detail);
            Assert.Equal($"calls=1;triangles={101 + i}", samples.Single(s => s.Stage == "render.cpu.editor-depth-sort").Detail);
            Assert.Contains("coverageTests=0;", samples.Single(s => s.Stage == "render.cpu.transparent-plan").Detail);
            Assert.All(samples, s => Assert.True(s.ElapsedTicks >= 0));
        }
    }

    [Fact]
    public void BothAdaptersPreserveFrameAssociationAndLostSamplesAreReported()
    {
        var d = D3D12RecordingDiagnostics.Create(true)!;
        d.GeometryBytes = 456;
        d.DepthRequested = true;
        d.DepthDraws = 9;
        d.EndRecording();
        var frame = ConvertFrame(d);
        try
        {
            InteractionDiagnostics.Start(new() { Capacity = 16, CaptureSlowWindows = false });
            var old = InteractionDiagnostics.SessionId;
            InteractionDiagnostics.Start(new() { Capacity = 16, CaptureSlowWindows = false });
            EditorViewportHost.RecordCpuSamples(frame, old, 5, 6);
            Assert.Empty(InteractionDiagnostics.Snapshot().Events);
            for (int work = 7; work <= 9; work++)
                EditorViewportHost.RecordCpuSamples(frame, InteractionDiagnostics.SessionId, 5, work);
            var snapshot = InteractionDiagnostics.Snapshot();
            Assert.Equal(5, snapshot.OverwrittenEvents);
            var latest = snapshot.Events.Where(e => e.RelatedId == 9).ToDictionary(e => e.Stage);
            Assert.Equal(7, latest.Count);
            Assert.All(latest.Values, e =>
            {
                Assert.Equal(43, e.Value);
                Assert.Equal(5, e.CorrelationId);
                Assert.DoesNotContain("private", e.Detail);
            });
            Assert.Equal(snapshot.TimestampFrequency, latest["render.cpu.scene"].ElapsedTicks);
            Assert.Equal(123, latest["render.cpu.scene"].AllocatedBytes);
            Assert.Equal(456, latest["render.cpu.geometry"].AllocatedBytes);
            Assert.Equal(789, latest["render.cpu.editor-depth"].AllocatedBytes);
            Assert.Equal("calls=1;draws=9", latest["render.cpu.editor-depth"].Detail);
            Assert.Equal(-1, latest["render.gc-pause"].AllocatedBytes);
        }
        finally { InteractionDiagnostics.Stop(); }
    }
}
