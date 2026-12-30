// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using Yukiori.Core;
using Plan = Yukiori.Rendering.D3D12.ModernV2.ModernV2TransparencyPlan;
using Rect = Yukiori.Rendering.D3D12.ModernV2.ModernV2TransparencyPlan.Rect;

namespace Yukiori.Rendering.D3D12.ModernV2;

/// <summary>Immutable per-material locality hints. Only current frame coverage can exclude a hit.</summary>
internal static class ModernV2MortonCoverage
{
    private const int LeafSize = 16;
    // Bound the largest build payload: a centroid, a sort key, one cached
    // ordinal and two temporary remaps per triangle. This cap is a power
    // of two, so rounding either temporary pool bucket up stays within it.
    private const int BuildBytesPerTriangle = 3 * sizeof(float) + sizeof(ulong) + 3 * sizeof(int);
    internal const int MaximumTriangles = Plan.MaximumBufferBytes / BuildBytesPerTriangle;
    private static readonly ConditionalWeakTable<object, Mesh> meshes = new();

    private sealed class Mesh(SceneVertexRevision revision, int count)
    {
        private sealed record Order(int Start, int[] Triangles);
        private readonly Order?[] orders = new Order[count];

        internal int[]? GetOrder(SceneSnapshot geometry, int index)
        {
            // Do not rebuild on each edit of a mesh that keeps its old index storage.
            if (!ReferenceEquals(geometry.VertexRevision, revision) || geometry.Materials.Count != orders.Length)
                return null;
            var material = geometry.Materials[index];
            var order = Volatile.Read(ref orders[index]);
            if (order is null)
            {
                lock (orders)
                    order = orders[index] ??= new(material.StartIndex, BuildOrder(geometry, material));
            }
            return order.Start == material.StartIndex && order.Triangles.Length == material.IndexCount / 3
                ? order.Triangles : null;
        }

        private static int[] BuildOrder(SceneSnapshot geometry, SceneMaterial material)
        {
            int count = material.IndexCount / 3;
            var keys = ArrayPool<ulong>.Shared.Rent(count);
            try
            {
                // The static centroid is used only for ordering. Original triangle numbers
                // break ties and map the sorted keys back to the untouched index buffer.
                var centroids = ArrayPool<Vector3>.Shared.Rent(count);
                try
                {
                    Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
                    var indices = geometry.Indices;
                    for (int i = 0; i < count; i++)
                    {
                        int j = material.StartIndex + 3 * i;
                        var center = (geometry.GetVertex((int)indices[j]).Position
                            + geometry.GetVertex((int)indices[j + 1]).Position
                            + geometry.GetVertex((int)indices[j + 2]).Position) / 3;
                        if (!PerCharacterShadowProjection.Finite(center)) return [];
                        centroids[i] = center;
                        min = Vector3.Min(min, center);
                        max = Vector3.Max(max, center);
                    }
                    for (int i = 0; i < count; i++)
                    {
                        var c = centroids[i];
                        uint code = Spread(c.X, min.X, max.X) | (Spread(c.Y, min.Y, max.Y) << 1)
                            | (Spread(c.Z, min.Z, max.Z) << 2);
                        keys[i] = ((ulong)code << 32) | (uint)i;
                    }
                }
                finally { ArrayPool<Vector3>.Shared.Return(centroids); }

                Array.Sort(keys, 0, count);
                var result = new int[count];
                for (int i = 0; i < count; i++) result[i] = unchecked((int)keys[i]);
                return result;
            }
            finally { ArrayPool<ulong>.Shared.Return(keys); }
        }

        // Interleave ten bits per coordinate, leaving two places between adjacent bits.
        private static uint Spread(float value, float min, float max)
        {
            uint x = max == min ? 0 : (uint)(((double)value - min) / ((double)max - min) * 1023);
            x = (x | (x << 16)) & 0x030000ff;
            x = (x | (x << 8)) & 0x0300f00f;
            x = (x | (x << 4)) & 0x030c30c3;
            return (x | (x << 2)) & 0x09249249;
        }
    }

    // Owned by one analyzer. Only the immutable order is shared between views and poses.
    internal sealed class Frame
    {
        private SceneSnapshot? scene;
        private List<int>? draws;
        private int[]? ends;
        private List<int>? omitted;
        private List<Plan.PrimitiveCoverage>? coverage;
        private int[] ranks = [], ordered = [], full = [];
        private Rect[] boxes = [];
        private long[] sums = [];
        private int groupSize, groups, leaves, localCount;
        private long leafTests, logicalVisits;
        private WeakReference<object>? previousStorage;
        internal bool Ineffective { get; private set; }

        internal void Bind(SceneSnapshot source, List<int> materials, int[] offsets, List<int> missing)
        {
            scene = source;
            draws = materials;
            ends = offsets;
            omitted = missing;
        }

        internal void Release()
        {
            scene = null;
            draws = null;
            ends = null;
            omitted = null;
            coverage = null;
        }

        private Mesh? GetMesh(SceneSnapshot source)
        {
            object key = source.IndexStorageIdentity;
            if (meshes.TryGetValue(key, out var mesh)) return mesh;

            // Only the planner's expensive-subdivision path gets here. A new
            // resource must reach it twice before we touch its static vertices.
            if (previousStorage is null)
                previousStorage = new(key);
            else if (previousStorage.TryGetTarget(out var previous) && ReferenceEquals(previous, key))
                return CreateMesh(key, source.StaticVertexView);
            else
                previousStorage.SetTarget(key);
            return null;
        }

        private static Mesh CreateMesh(object key, SceneSnapshot geometry)
            => meshes.GetValue(key, _ => new Mesh(geometry.VertexRevision, geometry.Materials.Count));

        internal bool TryRefit(List<Plan.PrimitiveCoverage> input, int width, int height, int samples)
        {
            if (scene is null || draws is null || ends is null || omitted is null ||
                draws.Count == 0 || draws.Count > ends.Length || ends[draws.Count - 1] != input.Count ||
                input.Count is 0 or > MaximumTriangles || width <= 0 || height <= 0 || samples <= 0 ||
                (long)width * height > long.MaxValue / samples / input.Count)
                return false;

            if (scene.Indices.Length / 3 > MaximumTriangles) return false;
            var mesh = GetMesh(scene);
            if (mesh is null) return false;

            // Balance original-order group totals against the final scalar prefix scan.
            groupSize = (int)Math.Sqrt(input.Count);
            groups = (input.Count - 1) / groupSize + 1;
            Ensure(ref sums, groups);
            Ensure(ref full, groups);
            Array.Clear(full, 0, groups);
            Ensure(ref ordered, input.Count);
            var viewport = new Rect(0, 0, width, height);
            var geometry = scene.StaticVertexView;

            int start = 0, skip = 0;
            localCount = 0;
            for (int d = 0; d < draws.Count; d++)
            {
                int end = ends[d], material = draws[d];
                if (end < start || end > input.Count || (uint)material >= (uint)geometry.Materials.Count) return false;
                int count = geometry.Materials[material].IndexCount / 3;
                int missing = count - (end - start);
                if (count > MaximumTriangles || missing < 0 || missing > omitted.Count - skip) return false;
                int stop = skip + missing;
                if (start == end)
                {
                    skip = stop;
                    continue;
                }

                // Projection compacts away empty rectangles. Reconstruct material-local
                // ordinals from the holes in the selected pass, never from a previous frame.
                Ensure(ref ranks, count);
                int rank = start;
                for (int i = 0; i < count; i++)
                {
                    ranks[i] = -1;
                    if (skip < stop && omitted[skip] == i)
                    {
                        skip++;
                        continue;
                    }
                    if (rank >= end) return false;
                    var item = input[rank];
                    if (item.Count != 1 || item.Rect.IsEmpty || item.Rect.Intersect(viewport) != item.Rect) return false;
                    if (item.Rect == viewport) full[rank / groupSize]++;
                    else ranks[i] = rank;
                    rank++;
                }
                if (skip != stop || rank != end) return false;
                var order = mesh.GetOrder(geometry, material);
                if (order is null) return false;
                foreach (int id in order)
                    if (ranks[id] >= 0) ordered[localCount++] = ranks[id];
                start = end;
            }
            if (skip != omitted.Count || localCount == 0) return false;
            coverage = input;
            Ineffective = false;
            leafTests = logicalVisits = 0;
            return RefitBoxes(viewport);
        }

        private bool RefitBoxes(Rect viewport)
        {
            int used = (localCount - 1) / LeafSize + 1;
            leaves = (int)BitOperations.RoundUpToPowerOf2((uint)used);
            Ensure(ref boxes, 2 * leaves);
            Array.Clear(boxes, leaves, leaves);
            for (int i = 0; i < localCount; i++)
            {
                int node = leaves + i / LeafSize;
                boxes[node] = Union(boxes[node], coverage![ordered[i]].Rect);
            }
            long area = 0;
            for (int i = leaves; i < leaves + used; i++) area += boxes[i].Area;
            // A dispersed pose can destroy locality. Prefer the normal partition
            // if even the leaf envelopes cover half the screen on average.
            if (area > (viewport.Area * used - 1) / 2) return false;
            for (int i = leaves - 1; i > 0; i--)
                boxes[i] = Union(boxes[2 * i], boxes[2 * i + 1]);
            return true;
        }

        private static Rect Union(Rect a, Rect b) => a.IsEmpty ? b : b.IsEmpty ? a :
            new(Math.Min(a.Left, b.Left), Math.Min(a.Top, b.Top), Math.Max(a.Right, b.Right), Math.Max(a.Bottom, b.Bottom));

        private static void Ensure<T>(ref T[] array, int count)
        {
            if (array.Length < count) array = new T[count];
        }

        internal int Sum(Rect tile, int samples, long capacity, out long fragments)
        {
            Array.Clear(sums, 0, groups);
            Walk(1, 0, leaves * LeafSize, tile);
            fragments = 0;
            var items = coverage!;
            for (int i = 0; i < groups; i++)
            {
                long delta = (sums[i] + full[i] * tile.Area) * samples;
                if (delta <= capacity - fragments)
                {
                    fragments += delta;
                    continue;
                }

                // All contributions are nonnegative. Only this group can contain
                // the first excess. The diagnostic includes that original visit.
                int end = Math.Min((i + 1) * groupSize, items.Count);
                for (int j = i * groupSize; j < end; j++)
                {
                    fragments += tile.Intersect(items[j].Rect).Area * samples;
                    if (fragments > capacity) return Account(j + 1);
                }
                throw new InvalidOperationException("Inconsistent transparency coverage totals.");
            }
            return Account(items.Count);
        }

        private int Account(int visited)
        {
            logicalVisits += visited;
            if (logicalVisits >= coverage!.Count && leafTests > logicalVisits / 2) Ineffective = true;
            return visited;
        }

        private void Walk(int node, int start, int length, Rect tile)
        {
            if (tile.Intersect(boxes[node]).IsEmpty) return;
            if (length > LeafSize)
            {
                int half = length / 2;
                Walk(2 * node, start, half, tile);
                Walk(2 * node + 1, start + half, half, tile);
                return;
            }
            int end = Math.Min(start + length, localCount);
            leafTests += end - start;
            for (int i = start; i < end; i++)
            {
                int rank = ordered[i];
                sums[rank / groupSize] += tile.Intersect(coverage![rank].Rect).Area;
            }
        }
    }
}
