// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;
using System.Numerics;
using Yukiori.Core;

namespace Yukiori.Rendering.D3D12.ModernV2;

/// <summary>Conservative screen bounds and allocation proof for exact tiled fragment lists.</summary>
internal sealed class ModernV2TransparencyPlan(int width, int height, int sampleCount, ModernV2TransparencyPlan.Tile[] tiles)
{
    // The buffer is reused across tiles and SSAA samples. The cap bounds scratch per GPU recording slot,
    // regardless of the viewport dimensions or the number of near-overlapping transparent materials.
    internal const int MaximumBufferBytes = 32 * 1024 * 1024;
    internal const int NodeBytes = 28;
    internal readonly record struct Rect(int Left, int Top, int Right, int Bottom)
    {
        internal int Width => Right - Left;
        internal int Height => Bottom - Top;
        internal bool IsEmpty => Width <= 0 || Height <= 0;
        internal long Area => IsEmpty ? 0 : (long)Width * Height;
        internal Rect Intersect(Rect other) => new(Math.Max(Left, other.Left), Math.Max(Top, other.Top),
            Math.Min(Right, other.Right), Math.Min(Bottom, other.Bottom));
    }

    internal readonly record struct Bounds(Rect Rect, float MinDepth, float MaxDepth)
    {
        internal bool Overlaps(Bounds other)
            => MinDepth <= other.MaxDepth && MaxDepth >= other.MinDepth && !Rect.Intersect(other.Rect).IsEmpty;
    }

    internal readonly record struct PrimitiveCoverage(Rect Rect, int Count);
    internal readonly record struct Tile(Rect Rect, int MaxFragments)
    {
        internal int Bytes(int samples) => checked((int)(4 + 4L * samples * Rect.Area + (long)MaxFragments * NodeBytes));
    }

    internal int Width { get; } = width;
    internal int Height { get; } = height;
    internal int SampleCount { get; } = sampleCount;
    internal Tile[] Tiles { get; } = tiles;
    internal bool IsGpuDriven { get; init; }

    internal static ModernV2TransparencyPlan CreateGpuDriven(int width, int height, int sampleCount)
        => new(width, height, sampleCount, [new Tile(new Rect(0, 0, width, height), 0)]) { IsGpuDriven = true };

    private readonly record struct DrawCoverage(int MaterialIndex, Rect Bounds);
    private DrawCoverage[]? drawCoverage;

    // Each end is exclusive in the final coverage list, including repeated ends for
    // known empty draws. Never retain the analyzer's reusable lists or end offsets.
    internal ModernV2TransparencyPlan WithDrawCoverage(List<int> draws, List<PrimitiveCoverage> coverage, int[]? ends)
    {
        drawCoverage = null;
        if (Tiles.Length < 2 || ends is null || draws.Count == 0 || ends.Length < draws.Count
            || ends[draws.Count - 1] != coverage.Count)
            return this;

        var result = new DrawCoverage[draws.Count];
        int start = 0;
        for (int i = 0; i < draws.Count; i++)
        {
            int end = ends[i];
            if (end < start || end > coverage.Count) return this;
            Rect bounds = default;
            for (int j = start; j < end; j++)
            {
                var rect = coverage[j].Rect;
                if (rect.IsEmpty || coverage[j].Count <= 0) return this;
                bounds = j == start ? rect : new Rect(
                    Math.Min(bounds.Left, rect.Left), Math.Min(bounds.Top, rect.Top),
                    Math.Max(bounds.Right, rect.Right), Math.Max(bounds.Bottom, rect.Bottom));
                if (bounds == new Rect(0, 0, Width, Height)) break;
            }
            result[i] = new(draws[i], bounds);
            start = end;
        }
        drawCoverage = result;
        return this;
    }

    internal void RequireGatherProof(Func<int, Rect, bool> provesBounds, int workers = 1)
    {
        if (drawCoverage is not { } entries) return;
        var viewport = new Rect(0, 0, Width, Height);
        if (workers > 1)
            Parallel.For(0, entries.Length, new ParallelOptions { MaxDegreeOfParallelism = workers }, Check);
        else
            for (int i = 0; i < entries.Length; i++) Check(i);

        void Check(int i)
        {
            var draw = entries[i];
            if (draw.Bounds != viewport && !provesBounds(draw.MaterialIndex, draw.Bounds))
                entries[i] = new(draw.MaterialIndex, viewport);
        }
    }

    internal bool NeedsGather(int ordinal, int materialIndex, Rect tile)
        => drawCoverage is null || (uint)ordinal >= (uint)drawCoverage.Length
            || drawCoverage[ordinal].MaterialIndex != materialIndex
            || !drawCoverage[ordinal].Bounds.Intersect(tile).IsEmpty;

    internal static Bounds Project(OriginalVisibilityBounds bounds, Matrix4x4 projection, int width, int height)
    {
        var (min, max) = bounds;
        Span<Vector3> corners = stackalloc Vector3[8];
        for (int i = 0; i < corners.Length; i++)
            corners[i] = new((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z);
        return Project(corners, projection, width, height);
    }

    internal static Bounds Project(ReadOnlySpan<Vector3> points, Matrix4x4 projection, int width, int height)
    {
        Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        foreach (var point in points)
        {
            Vector4 clip = Vector4.Transform(new Vector4(point, 1f), projection);
            if (clip.W <= 1e-5f || !float.IsFinite(clip.X) || !float.IsFinite(clip.Y) || !float.IsFinite(clip.Z) || !float.IsFinite(clip.W))
                return new(new(0, 0, width, height), 0f, 1f);
            Vector3 ndc = new Vector3(clip.X, clip.Y, clip.Z) / clip.W;
            min = Vector3.Min(min, ndc);
            max = Vector3.Max(max, ndc);
        }

        // Cover raster snapping, supported multisample patterns and arithmetic differences
        // between CPU projection and the GPU vertex shader, including boundary pixels.
        const float rasterMargin = 2f;
        static int X(float ndc, int extent, bool upper)
            => (int)Math.Clamp((ndc * 0.5f + 0.5f) * extent + (upper ? rasterMargin + 1f : -rasterMargin), 0f, extent);
        static int Y(float ndc, int extent, bool upper)
            => (int)Math.Clamp((0.5f - ndc * 0.5f) * extent + (upper ? rasterMargin + 1f : -rasterMargin), 0f, extent);
        return new(new(X(min.X, width, false), Y(max.Y, height, false), X(max.X, width, true), Y(min.Y, height, true)),
            min.Z - 1e-5f, max.Z + 1e-5f);
    }

    internal static double Norm(Matrix4x4 m)
    {
        var a = Vector4.Abs(new Vector4(m.M11, m.M12, m.M13, m.M14))
              + Vector4.Abs(new Vector4(m.M21, m.M22, m.M23, m.M24))
              + Vector4.Abs(new Vector4(m.M31, m.M32, m.M33, m.M34))
              + Vector4.Abs(new Vector4(m.M41, m.M42, m.M43, m.M44));
        return Math.Max(1, Math.Max(Math.Max(a.X, a.Y), Math.Max(a.Z, a.W)));
    }

    // Bound both FP32 paths from the same BDEF1 input, including cancellation.
    // For row vectors each coordinate is bounded by max(|input|,1) times the
    // largest absolute column sum. Never estimate error from the rounded output.
    internal static double ClipError(SceneSnapshot scene, Matrix4x4 viewProjection)
    {
        if (scene.World != Matrix4x4.Identity || !scene.HasDeferredDeformation)
            return double.PositiveInfinity;

        double scale = 1;
        int end = 0;
        foreach (var range in scene.DeformationRanges)
        {
            var deformation = range.Deformation;
            if (range.Start != end || deformation.Morphs is { Indices.Length: > 0 } || deformation.Corrections != null)
                return double.PositiveInfinity;
            end += range.Count;
            foreach (var b in deformation.Model.Bindings)
                if (b.Kind != SceneSkinKind.Bdef1 || b.Weights.X != 1)
                    return double.PositiveInfinity;
            double skin = 1;
            foreach (var matrix in deformation.SkinMatrices)
                skin = Math.Max(skin, Norm(matrix));
            double rest = 1;
            foreach (ref readonly var vertex in deformation.Model.RestVertices)
            {
                var p = Vector3.Abs(vertex.Position);
                rest = Math.Max(rest, Math.Max(p.X, Math.Max(p.Y, p.Z)));
            }
            scale = Math.Max(scale, rest * skin * Norm(range.World));
        }
        scale *= Norm(viewProjection);
        // Each path has three nontrivial four-term products, at most seven
        // rounded operations each. Allow 128 units of 2^-23 for both paths,
        // dot contraction, and rounding of the norms. Each factor is >= 1.
        // Cap the product at 2^32 so even flushed inputs, amplified through
        // the remaining stages, are below the absolute floor of this bound.
        return end == scene.VertexCount ? ClipErrorFromScale(scale) : double.PositiveInfinity;
    }

    internal static double ClipErrorFromScale(double scale)
        => scale <= 4294967296d ? scale / 65536d : double.PositiveInfinity;

    // A clipped triangle is a convex combination in homogeneous space. Only
    // reject a common outside plane, never a collection of unrelated outcodes.
    internal static Rect BoundTriangle(ReadOnlySpan<Vector3> points, Matrix4x4 projection,
        int width, int height, double error)
    {
        int common = 15;
        double minW = double.PositiveInfinity;
        foreach (var point in points)
        {
            Vector4 p = Vector4.Transform(new Vector4(point, 1), projection);
            double w = p.W;
            minW = Math.Min(minW, w);
            // Include two pixels beyond the viewport. Evaluate the most
            // favorable W and coordinate for each half-space.
            double x = (1 + 4d / width) * (w + error) + error;
            double y = (1 + 4d / height) * (w + error) + error;
            common &= (p.X < -x ? 1 : 0) | (p.X > x ? 2 : 0)
                    | (p.Y < -y ? 4 : 0) | (p.Y > y ? 8 : 0);
        }
        if (common != 0) return default;

        // On [-1,1] the clamped NDC change is at most 2*error/(minW-error).
        // Spend at most half a pixel of Project's existing two-pixel margin.
        return minW > (2d * Math.Max(width, height) + 1) * error
            ? Project(points, projection, width, height).Rect
            : new Rect(0, 0, width, height);
    }


    // The caller overwrites the active prefix. Never copy stale entries
    // or shrink when visibility changes by one primitive between frames.
    internal static void EnsureScratch<T>(ref T[] buffer, int count)
    {
        if (count <= buffer.Length) return;
        uint bucket = BitOperations.RoundUpToPowerOf2((uint)count);
        buffer = new T[(int)Math.Min(bucket, (uint)Array.MaxLength)];
    }

    private readonly record struct FullRun(int Start, int Length);

    // Only batch positive unit contributions. Other inputs retain the scalar arithmetic,
    // including its overflow behavior. Each run needs at least two entries.
    private static int FindFullRuns(Rect viewport, int samples, List<PrimitiveCoverage> coverage, ref FullRun[]? runs,
        out int directCost, out bool canIndex)
    {
        directCost = coverage.Count;
        canIndex = false;
        if (coverage.Count < 2 || samples <= 0 || viewport.Width <= 0 || viewport.Height <= 0 ||
            viewport.Area > long.MaxValue / 4 / samples)
            return 0;

        int count = 0;
        bool contained = true;
        for (int i = 0; i < coverage.Count;)
        {
            var first = coverage[i++];
            if (first.Count != 1) return 0;
            if (first.Rect != viewport)
            {
                // Reuse this pass. Only positive, contained rectangles allow skipping
                // nonintersecting items without changing the original arithmetic.
                var r = first.Rect;
                contained &= r.Left >= 0 && r.Top >= 0 && r.Right <= viewport.Right && r.Bottom <= viewport.Bottom
                    && r.Left < r.Right && r.Top < r.Bottom;
                continue;
            }
            int start = i - 1;
            while (i < coverage.Count && coverage[i].Rect == viewport && coverage[i].Count == 1)
                i++;
            if (i - start < 2) continue;
            runs ??= ArrayPool<FullRun>.Shared.Rent(coverage.Count / 2);
            runs[count++] = new(start, i - start);
            directCost -= i - start - 1;
        }
        canIndex = contained;
        return count;
    }

    // A depth-first traversal needs only one region at a given depth at a time.
    // Store partial overlaps from the front and fully covering source indices
    // from the back. A primitive can occupy at most one slot, regardless of area.
    private readonly record struct Entry(int Source, int FullBefore);

    private static int Partition(Rect region, List<PrimitiveCoverage> coverage, Entry[] entries, out int full)
    {
        int partial = 0;
        full = 0;
        for (int i = 0; i < coverage.Count; i++)
        {
            var overlap = region.Intersect(coverage[i].Rect);
            if (overlap == region)
            {
                full++;
                entries[^full] = new(i, 0);
            }
            else if (!overlap.IsEmpty)
                entries[partial++] = new(i, full);
        }
        return partial;
    }

    private static int Scan(Entry[] entries, int partial, int full, List<PrimitiveCoverage> coverage,
        Rect tile, int samples, long capacity, ref long fragments)
    {
        // All full hits cost the same, including those separated by empty gaps.
        // Between adjacent partial hits recover the first excess by its original
        // ordinal. The final gap includes every trailing full hit.
        long unit = tile.Area * samples;
        int counted = 0;
        for (int i = 0; ; i++)
        {
            int before = i == partial ? full : entries[i].FullBefore;
            if (before > counted)
            {
                long fit = (capacity - fragments) / unit;
                if (before - counted > fit)
                {
                    fragments += (fit + 1) * unit;
                    return entries[^(counted + (int)fit + 1)].Source + 1;
                }
                fragments += (before - counted) * unit;
                counted = before;
            }
            if (i == partial) return coverage.Count;
            int source = entries[i].Source;
            fragments += tile.Intersect(coverage[source].Rect).Area * samples;
            if (fragments > capacity) return source + 1;
        }
    }

    internal static ModernV2TransparencyPlan Create(int width, int height, int samples, List<PrimitiveCoverage> coverage, List<Tile> scratch,
        D3D12RecordingDiagnostics? diagnostics = null, ModernV2MortonCoverage.Frame? spatial = null)
    {
        scratch.Clear();
        var viewport = new Rect(0, 0, width, height);
        Entry[]? index = null;
        long scalarTests = 0;
        int deepestLeaf = 0, regionDepth = -1, partial = 0, full = 0;
        // Cap even the rounded pool bucket at one fragment buffer's worth of CPU storage.
        bool considerIndex, useMorton = false;
        int directCost, rejectedRegions = 0;
        FullRun[]? runs = null;
        try
        {
            int count = FindFullRuns(viewport, samples, coverage, ref runs, out directCost, out considerIndex);
            considerIndex &= coverage.Count <= MaximumBufferBytes / (2 * sizeof(int));
            Split(viewport, runs.AsSpan(0, count), 0, false);
        }
        finally
        {
            if (index is not null) ArrayPool<Entry>.Shared.Return(index);
            if (runs is not null) ArrayPool<FullRun>.Shared.Return(runs);
        }
        if (diagnostics is not null) diagnostics.Tiles += scratch.Count;
        return new(width, height, samples, scratch.ToArray());

        void Split(Rect rect, ReadOnlySpan<FullRun> fullRuns, int depth, bool filtered)
        {
            long maxFragments = 0;
            // A rasterized triangle contributes at most one fragment to each covered pixel/sample.
            long capacity = (MaximumBufferBytes - 4L - 4L * samples * rect.Area) / NodeBytes;
            int visited = 0;
            // After sustained subdivision, balance scans over regions and over
            // their descendants by bisecting the observed depth (roughly sqrt
            // as many regions as leaves). Do not index cheap full-run plans.
            const int minimumLeaves = 32;
            if (considerIndex && scratch.Count >= minimumLeaves && scalarTests >= 2L * coverage.Count)
            {
                considerIndex = false;
                // The next visit may have ascended several levels. Estimate
                // the whole tree from completed leaves, not that shallower node.
                regionDepth = (deepestLeaf + 1) / 2;
                // Refit only on sustained work with enough subdivision to
                // amortize the sqrt(N) source groups. No state crosses plans.
                useMorton = spatial is not null && (1L << Math.Min(31, 2 * deepestLeaf)) >= coverage.Count
                    && spatial.TryRefit(coverage, width, height, samples);
            }
            // Index the current subtree immediately, even partway through a region.
            if (!useMorton && (depth == regionDepth || (index is null && regionDepth >= 0 && depth > regionDepth)))
            {
                index ??= ArrayPool<Entry>.Shared.Rent(coverage.Count);
                partial = Partition(rect, coverage, index, out full);
                // Compare with run-compressed scans, not logical visits. Allow
                // one outlying region before abandoning the index for this plan.
                filtered = partial <= directCost / 2;
                rejectedRegions = filtered ? 0 : rejectedRegions + 1;
                if (rejectedRegions == 2) regionDepth = -1;
            }
            if (useMorton && capacity >= 0)
            {
                visited = spatial!.Sum(rect, samples, capacity, out maxFragments);
                if (spatial.Ineffective) useMorton = false;
            }
            else if (filtered && capacity >= 0)
                visited = Scan(index!, partial, full, coverage, rect, samples, capacity, ref maxFragments);
            else
            {
                var pending = capacity < 0 ? default : fullRuns;
                while (true)
                {
                    int end = pending.IsEmpty ? coverage.Count : pending[0].Start;
                    int first = visited;
                    while (visited < end)
                    {
                        var primitive = coverage[visited++];
                        maxFragments += rect.Intersect(primitive.Rect).Area * primitive.Count * samples;
                        if (maxFragments > capacity) break;
                    }
                    scalarTests += visited - first;
                    if (maxFragments > capacity || pending.IsEmpty) break;

                    // Each item covers this entire tile. Include the first excess visit, even
                    // when the preceding item exactly filled the budget.
                    long contribution = rect.Area * samples;
                    int take = (int)Math.Min(pending[0].Length, (capacity - maxFragments) / contribution + 1);
                    visited += take;
                    maxFragments += take * contribution;
                    if (maxFragments > capacity) break;
                    pending = pending[1..];
                }
            }
            if (diagnostics is not null)
            {
                diagnostics.TileVisits++;
                diagnostics.CoverageTests += visited;
            }
            if (maxFragments == 0 && capacity >= 0)
                return;
            if (maxFragments <= capacity)
            {
                deepestLeaf = Math.Max(deepestLeaf, depth);
                scratch.Add(new(rect, checked((int)maxFragments)));
                return;
            }
            if (rect.Width >= rect.Height && rect.Width > 1)
            {
                int mid = rect.Left + rect.Width / 2;
                Split(rect with { Right = mid }, fullRuns, depth + 1, filtered);
                Split(rect with { Left = mid }, fullRuns, depth + 1, filtered);
            }
            else if (rect.Height > 1)
            {
                int mid = rect.Top + rect.Height / 2;
                Split(rect with { Bottom = mid }, fullRuns, depth + 1, filtered);
                Split(rect with { Top = mid }, fullRuns, depth + 1, filtered);
            }
            else
            {
                throw new InvalidOperationException("Transparent crossing geometry exceeds the exact fragment budget for one pixel.");
            }
        }
    }
}
