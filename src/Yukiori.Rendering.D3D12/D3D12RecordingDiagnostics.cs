// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;

namespace Yukiori.Rendering.D3D12;

/// <summary>Inclusive recording-thread measurements. Ticks use Stopwatch.Frequency.
/// A negative allocation count means not applicable. Child stages overlap their parents.</summary>
public sealed record D3D12RecordingSample(string Stage, long ElapsedTicks, long AllocatedBytes, string Detail);

// Owned by a single recording context. Failed recordings never publish their partial counters.
internal sealed class D3D12RecordingDiagnostics
{
    private static readonly bool Enabled = Environment.GetEnvironmentVariable("MDA_RECORDING_DIAGNOSTICS") == "1";
    internal static D3D12RecordingDiagnostics? Start() => Create(Enabled);
    internal static D3D12RecordingDiagnostics? Create(bool enabled) => enabled ? new() : null;

    private readonly TimeSpan pauseStart = GC.GetTotalPauseDuration();
    private long pauseTicks;
    internal readonly Stage Plan = new(), SceneSort = new(), DepthSort = new();
    internal long GeometryBytes, BoundsIndices, ProjectedTriangles, Coverage, TileVisits, CoverageTests;
    internal long Tiles, GatherDraws, StencilDraws, ResolveDraws, SortedDraws, DepthDraws;
    // First failing corner per full triangle on the local proof path.
    internal long InitialFull, SelectedFull, LocalFull, SdefRejected, QdefRejected, WeightRejected, RangeRejected, ScaleRejected;
    internal bool DepthRequested;

    internal sealed class Stage
    {
        private long ticks, bytes, calls;
        internal long Triangles;
        internal Scope Measure() => new(this);
        internal readonly struct Scope(Stage stage) : IDisposable
        {
            private readonly long start = Stopwatch.GetTimestamp();
            private readonly long allocated = GC.GetAllocatedBytesForCurrentThread();

            public void Dispose()
            {
                stage.ticks += Stopwatch.GetTimestamp() - start;
                stage.bytes += GC.GetAllocatedBytesForCurrentThread() - allocated;
                stage.calls++;
            }
        }

        internal D3D12RecordingSample Sample(string name, string counts)
            => new(name, ticks, bytes, FormattableString.Invariant($"calls={calls};{counts}"));
    }

    // From return of Begin (after the slot wait) to the record boundary, not submit/present.
    internal void EndRecording()
        => pauseTicks = Ticks((GC.GetTotalPauseDuration() - pauseStart).TotalMilliseconds);

    private static long Ticks(double milliseconds) => (long)(milliseconds * Stopwatch.Frequency / 1000d);

    internal IReadOnlyList<D3D12RecordingSample> Snapshot(D3D12FrameStatistics frame)
        => Array.AsReadOnly<D3D12RecordingSample>(
        [
            new("render.cpu.geometry", Ticks(frame.GeometryCacheMilliseconds), GeometryBytes, "scope=lookup"),
            new("render.cpu.scene", Ticks(frame.SceneRecordMilliseconds), frame.SceneRecordAllocatedBytes,
                FormattableString.Invariant($"sceneDraws={frame.SceneDrawCalls};sortedDraws={SortedDraws};gatherDraws={GatherDraws};stencilDraws={StencilDraws};resolveDraws={ResolveDraws}")),
            new("render.cpu.editor-depth", Ticks(frame.EditorVisibilityCpuMilliseconds), frame.EditorVisibilityAllocatedBytes,
                FormattableString.Invariant($"calls={(DepthRequested ? 1 : 0)};draws={DepthDraws}")),
            Plan.Sample("render.cpu.transparent-plan",
                FormattableString.Invariant($"boundsIndices={BoundsIndices};projectedTriangles={ProjectedTriangles};coverage={Coverage};tileVisits={TileVisits};coverageTests={CoverageTests};tiles={Tiles};initialFull={InitialFull};selectedFull={SelectedFull};localFull={LocalFull};sdefRejected={SdefRejected};qdefRejected={QdefRejected};weightRejected={WeightRejected};rangeRejected={RangeRejected};scaleRejected={ScaleRejected}")),
            SceneSort.Sample("render.cpu.transparent-sort", FormattableString.Invariant($"triangles={SceneSort.Triangles}")),
            DepthSort.Sample("render.cpu.editor-depth-sort", FormattableString.Invariant($"triangles={DepthSort.Triangles}")),
            new("render.gc-pause", pauseTicks, -1, "scope=process;gpuExecution=unknown")
        ]);
}
