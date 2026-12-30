// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;

namespace Yukiori.Rendering.D3D12.ModernV2;

// Direct-mapped, per-analyzer scratch for repeated corners within one projection or depth sort.
// The original dictionary stays authoritative on misses, including slot collisions.
internal struct TranslucentDepthIndex
{
    // Bound retained entry storage to 80 KiB. Skip sparse scenes below 1/8 coverage.
    private const int MaxSlots = 4096;
    private const int CoverageDenominator = 8;

    private struct Entry
    {
        internal int Vertex;
        internal uint Generation;
        internal Vector3 Position;
    }

    private Entry[]? entries;
    private uint generation;
    private int mask;

    internal readonly int Capacity => entries?.Length ?? 0;

    internal bool TryBegin(int vertexCount, int knownPositions)
    {
        if (knownPositions == 0 || (long)knownPositions * CoverageDenominator < vertexCount)
            return false;

        int slots = 1 << BitOperations.Log2((uint)Math.Min(knownPositions, MaxSlots));
        if (Capacity < slots) entries = new Entry[slots];
        mask = slots - 1;
        generation = unchecked(generation + 1);
        if (generation == 0)
        {
            // A later sort can widen the mask again, so invalidate the entire backing array.
            Array.Clear(entries!);
            generation = 1;
        }
        return true;
    }

    internal readonly bool TryGetValue(int vertex, out Vector3 position)
    {
        ref readonly var entry = ref entries![vertex & mask];
        if (entry.Generation == generation && entry.Vertex == vertex)
        {
            position = entry.Position;
            return true;
        }
        position = default;
        return false;
    }

    internal readonly void Store(int vertex, Vector3 position)
        => entries![vertex & mask] = new Entry { Vertex = vertex, Generation = generation, Position = position };
}
