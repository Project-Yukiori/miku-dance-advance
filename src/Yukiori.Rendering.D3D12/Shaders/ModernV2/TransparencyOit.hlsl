// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#include "Common.hlsli"
#include "TransparencyOitCommon.hlsli"

static const uint MDA_OIT_LDS_THREADS = 32u;
static const uint MDA_OIT_LDS_MAX = 64u;

// Bank-conflict-free interleaved on-chip SRAM layout: index = slot * 32 + groupIndex (16 KB total -> 2x SM occupancy).
// Each thread owns its private lane slice so zero threadgroup barriers are required during sorting.
groupshared uint g_OitLdsDepth[MDA_OIT_LDS_MAX * MDA_OIT_LDS_THREADS];
groupshared uint g_OitLdsNode[MDA_OIT_LDS_MAX * MDA_OIT_LDS_THREADS];

FullscreenVSOut VSFullScreen(uint vertexId : SV_VertexID)
{
    return FullscreenVSMain(vertexId);
}

[numthreads(8, 8, 1)]
void CSOitClear(uint3 dispatchId : SV_DispatchThreadID)
{
    uint2 tilePixel = dispatchId.xy;
    if (all(tilePixel == 0u))
    {
        g_RwRawBuf[0].Store(MDA_OIT_COUNTER, 0u);
        if (g_RootU2.x != 0u)
        {
            // Reset per-frame GPU OIT stats: [maxPrimary, primaryOverflows, fallbackOverflows, maxFallback].
            g_RwRawBuf[1].Store4(0u, uint4(0u, 0u, 0u, 0u));
            // The primary check overwrites the predicate before every predicated draw.
        }
    }

    if (any(tilePixel >= g_RootU0.zw))
        return;

    uint head = MdaV2OitHeadAddress(tilePixel, 0u);
    if (g_RootU1.x == 1u)
        g_RwRawBuf[0].Store(head, MDA_OIT_END);
    else if (g_RootU1.x == 2u)
        g_RwRawBuf[0].Store2(head, MDA_OIT_END.xx);
    else
    {
        uint sampleIndex = 0u;
        for (; sampleIndex + 4u <= g_RootU1.x; sampleIndex += 4u)
            g_RwRawBuf[0].Store4(MdaV2OitHeadAddress(tilePixel, sampleIndex), MDA_OIT_END.xxxx);
        for (; sampleIndex < g_RootU1.x; ++sampleIndex)
            g_RwRawBuf[0].Store(MdaV2OitHeadAddress(tilePixel, sampleIndex), MDA_OIT_END);
    }
}

[numthreads(1, 1, 1)]
void CSOitCheckOverflow(uint3 dispatchId : SV_DispatchThreadID)
{
    uint counter = g_RwRawBuf[0].Load(MDA_OIT_COUNTER);
    uint capacity = g_RootU1.y;
    uint overflow = counter > capacity ? 1u : 0u;

    if (g_RootU2.y == 0u)
    {
        // Primary full-viewport pass: update primary stats and write 64-bit predication flag.
        uint ignored;
        g_RwRawBuf[1].InterlockedMax(0u, counter, ignored);
        if (overflow != 0u)
            g_RwRawBuf[1].InterlockedAdd(4u, 1u, ignored);
        g_RwRawBuf[2].Store2(0u, uint2(overflow, 0u));
    }
    else
    {
        // Multi-tile or predicated fallback pass: track worst-case tile count and any remaining overflow.
        uint ignored;
        g_RwRawBuf[1].InterlockedMax(12u, counter, ignored);
        if (overflow != 0u)
            g_RwRawBuf[1].InterlockedAdd(8u, 1u, ignored);
    }
}

uint MdaV2OitNext(uint node)
{
    return g_RwRawBuf[0].Load(MdaV2OitNodeAddress(node) + MDA_OIT_NODE_NEXT);
}

void MdaV2OitSetNext(uint node, uint next)
{
    g_RwRawBuf[0].Store(MdaV2OitNodeAddress(node) + MDA_OIT_NODE_NEXT, next);
}

bool MdaV2OitPrecedes(uint left, uint right)
{
    uint2 leftKey = g_RwRawBuf[0].Load2(MdaV2OitNodeAddress(left));
    uint2 rightKey = g_RwRawBuf[0].Load2(MdaV2OitNodeAddress(right));
    float leftDepth = asfloat(leftKey.x);
    float rightDepth = asfloat(rightKey.x);
    return leftDepth < rightDepth || (leftDepth == rightDepth && leftKey.y <= rightKey.y);
}

// Bottom-up merge sort: each pixel/sample owns its chain and only relinks its own nodes.
// Adjacent sorted runs double in length per pass, without allocating per-pixel scratch.
uint MdaV2OitSortRuns(uint head, out uint second)
{
    uint runSize = 1u;
    while (true)
    {
        uint inputHead = head;
        uint sortedHead = MDA_OIT_END;
        uint tail = MDA_OIT_END;
        uint mergeCount = 0u;
        uint previousTail = MDA_OIT_END;

        while (inputHead != MDA_OIT_END)
        {
            previousTail = tail;
            ++mergeCount;
            uint left = inputHead;
            uint right = left;
            uint leftCount = 0u;
            while (leftCount < runSize && right != MDA_OIT_END)
            {
                right = MdaV2OitNext(right);
                ++leftCount;
            }

            uint rightCount = runSize;
            while (leftCount != 0u || (rightCount != 0u && right != MDA_OIT_END))
            {
                bool takeLeft = rightCount == 0u || right == MDA_OIT_END;
                if (leftCount == 0u)
                    takeLeft = false;
                else if (!takeLeft)
                    takeLeft = MdaV2OitPrecedes(left, right);

                uint node = takeLeft ? left : right;
                uint next = MdaV2OitNext(node);
                if (takeLeft)
                {
                    left = next;
                    --leftCount;
                }
                else
                {
                    right = next;
                    --rightCount;
                }

                if (tail == MDA_OIT_END)
                    sortedHead = node;
                else
                    MdaV2OitSetNext(tail, node);
                tail = node;
            }

            inputHead = right;
        }

        MdaV2OitSetNext(tail, MDA_OIT_END);
        if (mergeCount <= 2u)
        {
            // The last two runs are adjacent. Keep their boundary for the final merge.
            second = MDA_OIT_END;
            if (mergeCount == 2u)
                second = MdaV2OitNext(previousTail);
            return sortedHead;
        }

        head = sortedHead;
        runSize *= 2u;
    }
}

// Reverse-Z ascending is far to near.
uint MdaV2OitBlendNode(uint node, inout float4 accum)
{
    uint address = MdaV2OitNodeAddress(node);
    float4 color = MdaV2OitUnpackHalf4(g_RwRawBuf[0].Load2(address + MDA_OIT_NODE_COLOR));
    accum = float4(color.rgb * color.a, color.a) + accum * (1.0 - color.a);
    return g_RwRawBuf[0].Load(address + MDA_OIT_NODE_NEXT);
}

void MdaV2OitComposite(uint headAddress, uint laneId)
{
    uint head = g_RwRawBuf[0].Load(headAddress);
    if (head == MDA_OIT_END)
        return;

    uint headNodeAddr = MdaV2OitNodeAddress(head);
    uint3 firstHeader = g_RwRawBuf[0].Load3(headNodeAddr);
    uint nextNode = firstHeader.z;

    // Fast path for single-layer transparent pixels (most common case): no sorting needed.
    if (nextNode == MDA_OIT_END)
    {
        float4 c = MdaV2OitUnpackHalf4(g_RwRawBuf[0].Load2(headNodeAddr + MDA_OIT_NODE_COLOR));
        float4 accum = float4(c.rgb * c.a, c.a);
        g_RwRawBuf[0].Store2(headNodeAddr + MDA_OIT_NODE_COLOR, MdaV2OitPackHalf4(accum));
        return;
    }

    // Collect up to 64 fragments into bank-conflict-free on-chip SRAM (16 KB/group, zero register spills, zero VRAM writes).
    g_OitLdsDepth[laneId] = firstHeader.x;
    g_OitLdsNode[laneId] = head;

    uint count = 1u;
    uint cur = nextNode;
    while (cur != MDA_OIT_END && count < MDA_OIT_LDS_MAX)
    {
        uint3 hdr = g_RwRawBuf[0].Load3(MdaV2OitNodeAddress(cur));
        uint idx = count * MDA_OIT_LDS_THREADS + laneId;
        g_OitLdsDepth[idx] = hdr.x;
        g_OitLdsNode[idx] = cur;
        ++count;
        cur = hdr.z;
    }

    if (cur == MDA_OIT_END)
    {
        // Ciura/Tokuda Shell sort ascending by strict total order (depth, order): Reverse-Z ascending = far to near.
        static const uint kGaps[4] = { 23u, 10u, 4u, 1u };
        [unroll]
        for (uint g = 0u; g < 4u; ++g)
        {
            uint gap = kGaps[g];
            if (gap >= count)
                continue;
            for (uint i = gap; i < count; ++i)
            {
                uint iIdx = i * MDA_OIT_LDS_THREADS + laneId;
                uint dBits = g_OitLdsDepth[iIdx];
                float d = asfloat(dBits);
                uint n = g_OitLdsNode[iIdx];
                uint j = i;
                while (j >= gap)
                {
                    uint prevIdx = (j - gap) * MDA_OIT_LDS_THREADS + laneId;
                    uint prevDBits = g_OitLdsDepth[prevIdx];
                    float prevD = asfloat(prevDBits);
                    uint prevNode = g_OitLdsNode[prevIdx];
                    bool precedes = prevD < d;
                    if (prevD == d)
                    {
                        uint prevOrder = g_RwRawBuf[0].Load(MdaV2OitNodeAddress(prevNode) + 4u);
                        uint curOrder = g_RwRawBuf[0].Load(MdaV2OitNodeAddress(n) + 4u);
                        precedes = prevOrder <= curOrder;
                    }
                    if (precedes)
                        break;
                    uint dstIdx = j * MDA_OIT_LDS_THREADS + laneId;
                    g_OitLdsDepth[dstIdx] = prevDBits;
                    g_OitLdsNode[dstIdx] = prevNode;
                    j -= gap;
                }
                uint finalIdx = j * MDA_OIT_LDS_THREADS + laneId;
                g_OitLdsDepth[finalIdx] = dBits;
                g_OitLdsNode[finalIdx] = n;
            }
        }

        float4 accum = 0.0;
        for (uint k = 0u; k < count; ++k)
        {
            uint node = g_OitLdsNode[k * MDA_OIT_LDS_THREADS + laneId];
            float4 c = MdaV2OitUnpackHalf4(g_RwRawBuf[0].Load2(MdaV2OitNodeAddress(node) + MDA_OIT_NODE_COLOR));
            accum = float4(c.rgb * c.a, c.a) + accum * (1.0 - c.a);
        }
        g_RwRawBuf[0].Store2(headNodeAddr + MDA_OIT_NODE_COLOR, MdaV2OitPackHalf4(accum));
        return;
    }

    // Exact unbounded fallback (>64 fragments at this pixel/sample): relink in-place via bottom-up merge sort.
    uint second = MDA_OIT_END;
    uint left = MdaV2OitSortRuns(head, second);

    float4 accum = 0.0;
    uint stop = MDA_OIT_END;
    if (second != MDA_OIT_END)
    {
        // Merge straight into the blend. The left run ends at the original
        // boundary, even when the right cursor has advanced past it.
        uint right = second;
        while (left != second && right != MDA_OIT_END)
        {
            bool takeLeft = MdaV2OitPrecedes(left, right);
            uint node = takeLeft ? left : right;
            uint next = MdaV2OitBlendNode(node, accum);
            if (takeLeft)
                left = next;
            else
                right = next;
        }
        if (left == second)
            left = right;
        else
            stop = second;
    }

    while (left != stop)
        left = MdaV2OitBlendNode(left, accum);

    // Resolve reads only the original head's color. This sample owns every
    // node in the chain, so reuse that color after the last traversal.
    g_RwRawBuf[0].Store2(headNodeAddr + MDA_OIT_NODE_COLOR, MdaV2OitPackHalf4(accum));
}

[numthreads(8, 4, 1)]
void CSOitComposite(uint3 dispatchId : SV_DispatchThreadID, uint groupIndex : SV_GroupIndex)
{
    uint2 tilePixel = dispatchId.xy;
    if (any(tilePixel >= g_RootU0.zw))
        return;
    for (uint sampleIndex = 0u; sampleIndex < g_RootU1.x; ++sampleIndex)
        MdaV2OitComposite(MdaV2OitHeadAddress(tilePixel, sampleIndex), groupIndex);
}

float4 PSOitResolve(float4 position : SV_Position
#ifdef MDA_V2_OIT_MSAA
    , uint sampleIndex : SV_SampleIndex
#endif
) : SV_Target0
{
#ifndef MDA_V2_OIT_MSAA
    uint sampleIndex = 0u;
#endif
    uint2 tilePixel = uint2(position.xy) - g_RootU0.xy;
    if (any(tilePixel >= g_RootU0.zw) || sampleIndex >= g_RootU1.x)
        discard;

    ByteAddressBuffer lists = g_RawBuf[g_RootU1.w];
    uint node = lists.Load(MdaV2OitHeadAddress(tilePixel, sampleIndex));
    if (node == MDA_OIT_END)
        discard;
    return MdaV2OitUnpackHalf4(lists.Load2(MdaV2OitNodeAddress(node) + MDA_OIT_NODE_COLOR));
}
