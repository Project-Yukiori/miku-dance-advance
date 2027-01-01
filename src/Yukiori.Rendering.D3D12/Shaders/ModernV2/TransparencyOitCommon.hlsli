// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#ifndef MDA_MODERN_V2_TRANSPARENCY_OIT_COMMON_HLSLI
#define MDA_MODERN_V2_TRANSPARENCY_OIT_COMMON_HLSLI

#include "ShaderInterop.hlsli"

// g_RwRawBuf[0] (u0, space1): counter, pixel-major sample heads, then 20-byte nodes.
// g_RwRawBuf[1] (u1, space1): 16-byte per-frame GPU OIT stats [maxPrimary, primaryOverflows, fallbackOverflows, maxFallback].
// g_RwRawBuf[2] (u2, space1): 8-byte GPU predication flag [overflowLo, overflowHi].
// g_RootU0: tile origin.xy / extent.zw;
// g_RootU1: x=samples, y=capacity, z=draw order base, w=oitSrv;
// g_RootU2: x=clearFrameStats (0/1), y=isFallback (0/1), z=unused, w=unused.
static const uint MDA_OIT_COUNTER     = 0u;
static const uint MDA_OIT_HEADS       = 4u;
static const uint MDA_OIT_END         = 0xFFFFFFFFu;
static const uint MDA_OIT_NODE_STRIDE = 20u;
static const uint MDA_OIT_NODE_NEXT   = 8u;
static const uint MDA_OIT_NODE_COLOR  = 12u;

uint MdaV2OitHeadAddress(uint2 tilePixel, uint sampleIndex)
{
    uint pixelIndex = tilePixel.y * g_RootU0.z + tilePixel.x;
    return MDA_OIT_HEADS + 4u * (pixelIndex * g_RootU1.x + sampleIndex);
}

uint MdaV2OitNodeAddress(uint node)
{
    uint headCount = g_RootU0.z * g_RootU0.w * g_RootU1.x;
    return MDA_OIT_HEADS + 4u * headCount + MDA_OIT_NODE_STRIDE * node;
}

// ColorHdr (RT0) is R16G16B16A16_Float; packing node colors as IEEE FP16 preserves exact RT0 precision
// while cutting node footprint from 28 to 20 bytes (+40% node capacity, -29% memory traffic).
uint2 MdaV2OitPackHalf4(float4 color)
{
    float4 clamped = clamp(color, float4(-65504.0, -65504.0, -65504.0, 0.0), float4(65504.0, 65504.0, 65504.0, 1.0));
    uint4 h = f32tof16(clamped);
    return uint2(h.x | (h.y << 16u), h.z | (h.w << 16u));
}

float4 MdaV2OitUnpackHalf4(uint2 packed)
{
    uint4 h = uint4(packed.x & 0xFFFFu, packed.x >> 16u, packed.y & 0xFFFFu, packed.y >> 16u);
    return f16tof32(h);
}

void MdaV2OitAppend(uint2 tilePixel, uint sampleIndex, float depth, uint order, float4 color)
{
    // SM 6.0 wave-coalesced node allocation: 1 atomic per active wave instead of 1 per fragment (~32x less L2 contention).
    uint laneOffset = WavePrefixCountBits(true);
    uint waveCount = WaveActiveCountBits(true);
    uint waveBase = 0u;
    if (WaveIsFirstLane())
        g_RwRawBuf[0].InterlockedAdd(MDA_OIT_COUNTER, waveCount, waveBase);
    uint node = WaveReadLaneFirst(waveBase) + laneOffset;
    if (node >= g_RootU1.y)
        return;

    // Gather only exchanges heads; composite/resolve dereference nodes after the UAV barrier.
    uint next;
    g_RwRawBuf[0].InterlockedExchange(MdaV2OitHeadAddress(tilePixel, sampleIndex), node, next);
    uint address = MdaV2OitNodeAddress(node);
    g_RwRawBuf[0].Store3(address, uint3(asuint(depth), order, next));
    g_RwRawBuf[0].Store2(address + MDA_OIT_NODE_COLOR, MdaV2OitPackHalf4(color));
}

#endif
