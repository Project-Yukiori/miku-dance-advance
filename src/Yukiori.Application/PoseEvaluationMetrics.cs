// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.Diagnostics.Tracing;

namespace Yukiori.Application;

// Opt-in EventPipe diagnostics. Disabled sessions take only IsEnabled branches and allocate
// nothing. Warmup boundary samples aggregate on their owning thread and emit after all steps.
[EventSource(Name = "MDA-PoseEvaluation")]
internal sealed class PoseEvaluationEventSource : EventSource
{
    internal static readonly PoseEvaluationEventSource Log = new();

    [Event(1, Level = EventLevel.Informational)]
    public void Phase(string stage, string actor, long elapsedTicks, long allocatedBytes, int count)
        => WriteEvent(1, stage, actor, elapsedTicks, allocatedBytes, count);
}

internal static class PoseEvaluationMetrics
{
    [ThreadStatic] private static Aggregate? current;

    private static bool IsActive => PoseEvaluationEventSource.Log.IsEnabled() || InteractionDiagnostics.IsBridgingPoseEvaluation;

    internal static Aggregate? CaptureCurrentAggregate() => current;

    internal static Aggregate? SwapCurrentAggregate(Aggregate? next)
    {
        var previous = current;
        current = next;
        return previous;
    }

    internal static Scope Measure(string stage, Guid actor = default)
        => IsActive ? new(stage, actor, current) : default;

    internal static AggregateScope AggregateBoundaries()
    {
        if (!IsActive) return default;
        var previous = current;
        current = new();
        return new(current, previous);
    }

    internal readonly struct Scope : IDisposable
    {
        private readonly string? stage;
        private readonly Guid actor;
        private readonly Aggregate? aggregate;
        private readonly long startTicks, startBytes;

        internal Scope(string stage, Guid actor, Aggregate? aggregate)
        {
            this.stage = stage; this.actor = actor; this.aggregate = aggregate;
            startTicks = Stopwatch.GetTimestamp(); startBytes = GC.GetAllocatedBytesForCurrentThread();
        }

        public void Dispose()
        {
            if (stage is null) return;
            long ticks = Stopwatch.GetTimestamp() - startTicks;
            long bytes = GC.GetAllocatedBytesForCurrentThread() - startBytes;
            if (aggregate is { } target) target.Add(stage, actor, ticks, bytes);
            else EmitPhase(stage, actor, ticks, bytes, 1);
        }
    }

    private static void EmitPhase(string stage, Guid actor, long ticks, long bytes, int count)
    {
        if (PoseEvaluationEventSource.Log.IsEnabled())
            PoseEvaluationEventSource.Log.Phase(stage, actor == Guid.Empty ? "" : actor.ToString("D"), ticks, bytes, count);
        if (InteractionDiagnostics.IsBridgingPoseEvaluation)
            InteractionDiagnostics.RecordBridgedPoseEvaluation(stage, actor, ticks, bytes, count);
    }

    internal sealed class Aggregate
    {
        private readonly object gate = new();
        private readonly Dictionary<(string Stage, Guid Actor), (long Ticks, long Bytes, int Count)> values = [];

        internal void Add(string stage, Guid actor, long ticks, long bytes)
        {
            var key = (stage, actor);
            lock (gate)
            {
                values.TryGetValue(key, out var previous);
                values[key] = (previous.Ticks + ticks, previous.Bytes + bytes, previous.Count + 1);
            }
        }

        internal void Emit()
        {
            lock (gate)
            {
                foreach (var (key, value) in values)
                    EmitPhase(key.Stage, key.Actor, value.Ticks, value.Bytes, value.Count);
            }
        }
    }

    internal readonly struct AggregateScope(Aggregate? aggregate, Aggregate? previous) : IDisposable
    {
        public void Dispose()
        {
            if (aggregate is null) return;
            current = previous;
            aggregate.Emit();
        }
    }
}
