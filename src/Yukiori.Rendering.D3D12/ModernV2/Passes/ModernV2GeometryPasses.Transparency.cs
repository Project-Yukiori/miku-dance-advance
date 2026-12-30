// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Runtime.InteropServices;
using Yukiori.Core;
using Vortice;
using Vortice.Direct3D;
using Vortice.Direct3D12;
using Vortice.DXGI;

namespace Yukiori.Rendering.D3D12.ModernV2.Passes;

internal sealed partial class ModernV2GeometryPasses
{
    private enum TranslucentPassMode { Sorted, Gather, StencilOnly }

    private readonly record struct OitDraw(
        SceneMaterial Material, ulong Constants, uint PrimitiveOrder, int MaterialIndex, bool HasPlugin,
        ID3D12PipelineState Gather, ID3D12PipelineState? Stencil, int StencilRef);

    // Must match MDA_OIT_NODE_STRIDE in TransparencyOitCommon.hlsli (depth:4 + order:4 + next:4 + half4 color:8).
    internal const int GpuOitNodeBytes = 20;
    private const long MinOitBufferBytes = 32L * 1024 * 1024;
    private const long DefaultMinAdaptiveBudgetBytes = 64L * 1024 * 1024;
    private const long DefaultMaxAdaptiveBudgetBytes = 512L * 1024 * 1024;
    private const int PredicatedFallbackMaxMaterials = 256;
    private const int MaxAdaptiveTileDimension = 64;

    /// <summary>Optional test hook to force a tiny GPU OIT buffer cap and deterministically exercise
    /// both GPU-predicated 2x2 fallback and exact multi-tile overflow recovery.</summary>
    internal static int? TestMaxOitBufferBytesOverride { get; set; }

    /// <summary>Last harvested GPU OIT telemetry for diagnostics and verification tests.</summary>
    internal readonly record struct GpuOitTelemetry(
        uint MaxPrimaryFragments,
        uint PrimaryOverflows,
        uint FallbackOverflows,
        uint MaxFallbackFragments,
        long BufferBytes,
        int TileCols,
        int TileRows);

    internal GpuOitTelemetry LastGpuOitTelemetry { get; private set; }

    private readonly List<OitDraw> oitDrawScratch = [];
    private ID3D12Resource? oitBuffer;
    private long oitBufferBytes;
    private ID3D12Resource? oitStatsBuffer;
    private ID3D12Resource? oitPredBuffer;
    private readonly ID3D12Resource?[] oitReadbackSlots = new ID3D12Resource?[D3D12SsaaGiMemoryBudget.MaximumInFlightFrames];
    private readonly bool[] oitSlotPending = new bool[D3D12SsaaGiMemoryBudget.MaximumInFlightFrames];
    private readonly int[] oitSlotTileCols = new int[D3D12SsaaGiMemoryBudget.MaximumInFlightFrames];
    private readonly int[] oitSlotTileRows = new int[D3D12SsaaGiMemoryBudget.MaximumInFlightFrames];
    private readonly int[] oitSlotWidth = new int[D3D12SsaaGiMemoryBudget.MaximumInFlightFrames];
    private readonly int[] oitSlotHeight = new int[D3D12SsaaGiMemoryBudget.MaximumInFlightFrames];
    private readonly int[] oitSlotSamples = new int[D3D12SsaaGiMemoryBudget.MaximumInFlightFrames];
    private readonly long[] oitSlotBufferBytes = new long[D3D12SsaaGiMemoryBudget.MaximumInFlightFrames];

    private GpuDescriptorHandle oitUavTable;
    private uint oitSrv;
    private long oitDescriptorFrame = -1;
    private long oitStatsClearedFrame = -1;
    private long cachedMaxOitBudgetBytes = -1;

    // Adaptive GPU feedback state across frames (never causes CPU stalls on interactive Present).
    private long oitHighWaterFragments;
    private int oitAdaptiveTileCols = 1;
    private int oitAdaptiveTileRows = 1;
    private int oitConsecutivePrimaryOverflows;
    private int oitConsecutiveRelaxableFrames;
    private (int Width, int Height, int Samples) oitLastViewport;

    private ID3D12PipelineState? oitClear;
    private ID3D12PipelineState? oitCheckOverflow;
    private ID3D12PipelineState? oitComposite;

    private void DisposeOitResources()
    {
        oitBuffer?.Dispose();
        oitBuffer = null;
        oitBufferBytes = 0;
        oitStatsBuffer?.Dispose();
        oitStatsBuffer = null;
        oitPredBuffer?.Dispose();
        oitPredBuffer = null;
        for (int i = 0; i < oitReadbackSlots.Length; i++)
        {
            oitReadbackSlots[i]?.Dispose();
            oitReadbackSlots[i] = null;
            oitSlotPending[i] = false;
        }
    }

    private long ResolveMaxOitBudgetBytes(D3D12GpuRuntime runtime)
    {
        if (TestMaxOitBufferBytesOverride is { } testOverride)
            return Math.Max(64L * 1024, testOverride);

        if (cachedMaxOitBudgetBytes > 0)
            return cachedMaxOitBudgetBytes;

        try
        {
            var budget = D3D12SsaaGiMemoryBudget.Query(runtime);
            // Allow up to 1/8 of available VRAM, bounded cleanly to [64 MB, 256 MB] (32 MB floor on tight devices/WARP).
            long eighth = (long)Math.Min(budget.AvailableBytes / 8UL, (ulong)DefaultMaxAdaptiveBudgetBytes);
            long minFloor = budget.AvailableBytes >= 512UL * 1024 * 1024
                ? DefaultMinAdaptiveBudgetBytes
                : 32L * 1024 * 1024;
            long resolved = Math.Clamp(eighth, minFloor, DefaultMaxAdaptiveBudgetBytes);
            // Align down to 16 MB boundary.
            resolved = Math.Max(32L * 1024 * 1024, (resolved / (16L * 1024 * 1024)) * (16L * 1024 * 1024));
            cachedMaxOitBudgetBytes = resolved;
            return resolved;
        }
        catch
        {
            cachedMaxOitBudgetBytes = DefaultMinAdaptiveBudgetBytes;
            return cachedMaxOitBudgetBytes;
        }
    }

    private static long RoundToOitBucket(long bytes, long maxBudget)
    {
        if (bytes >= maxBudget)
            return maxBudget;
        long[] buckets =
        [
            8L * 1024 * 1024,
            16L * 1024 * 1024,
            32L * 1024 * 1024,
            64L * 1024 * 1024,
            96L * 1024 * 1024,
            128L * 1024 * 1024,
            192L * 1024 * 1024,
            256L * 1024 * 1024,
            384L * 1024 * 1024,
            512L * 1024 * 1024,
        ];
        foreach (long bucket in buckets)
        {
            if (bucket >= bytes)
                return Math.Min(bucket, maxBudget);
        }
        return maxBudget;
    }

    private static long TileHeadBytes(int tileWidth, int tileHeight, int sampleCount)
        => 4L + 4L * tileWidth * tileHeight * sampleCount;

    private static int TileNodeCapacity(long bufferBytes, int tileWidth, int tileHeight, int sampleCount)
    {
        long heads = TileHeadBytes(tileWidth, tileHeight, sampleCount);
        if (bufferBytes <= heads)
            return 0;
        long nodes = (bufferBytes - heads) / GpuOitNodeBytes;
        return (int)Math.Min(nodes, int.MaxValue);
    }

    private static void EnsureMinimumTileGridForHeads(int width, int height, int sampleCount, long maxBudgetBytes, ref int cols, ref int rows)
    {
        // Guarantee every tile leaves at least half the buffer (or >= 1024 nodes on tiny test overrides) for fragment nodes.
        while (cols < MaxAdaptiveTileDimension || rows < MaxAdaptiveTileDimension)
        {
            int maxTileW = (width + cols - 1) / cols;
            int maxTileH = (height + rows - 1) / rows;
            long heads = TileHeadBytes(maxTileW, maxTileH, sampleCount);
            long remaining = maxBudgetBytes - heads;
            if (remaining >= Math.Max(maxBudgetBytes / 2, 1024L * GpuOitNodeBytes))
                break;
            if (maxTileW >= maxTileH && cols < MaxAdaptiveTileDimension && maxTileW > 1)
                cols = Math.Min(MaxAdaptiveTileDimension, cols * 2);
            else if (rows < MaxAdaptiveTileDimension && maxTileH > 1)
                rows = Math.Min(MaxAdaptiveTileDimension, rows * 2);
            else
                break;
        }
    }

    private void EscalateTileGrid(int width, int height)
    {
        if (oitAdaptiveTileCols == 1 && oitAdaptiveTileRows == 1)
        {
            oitAdaptiveTileCols = width > 1 ? 2 : 1;
            oitAdaptiveTileRows = height > 1 ? 2 : 1;
            return;
        }
        int tileW = (width + oitAdaptiveTileCols - 1) / oitAdaptiveTileCols;
        int tileH = (height + oitAdaptiveTileRows - 1) / oitAdaptiveTileRows;
        if (tileW >= tileH && oitAdaptiveTileCols < MaxAdaptiveTileDimension && tileW > 1)
            oitAdaptiveTileCols = Math.Min(MaxAdaptiveTileDimension, oitAdaptiveTileCols * 2);
        else if (oitAdaptiveTileRows < MaxAdaptiveTileDimension && tileH > 1)
            oitAdaptiveTileRows = Math.Min(MaxAdaptiveTileDimension, oitAdaptiveTileRows * 2);
        else if (oitAdaptiveTileCols < MaxAdaptiveTileDimension && tileW > 1)
            oitAdaptiveTileCols = Math.Min(MaxAdaptiveTileDimension, oitAdaptiveTileCols * 2);
    }

    /// <summary>Harvests the completed 16-byte GPU OIT readback for <paramref name="slot"/>.
    /// Caller must ensure the slot's fence has already completed (zero stall).</summary>
    internal bool HarvestCompletedOitSlot(int slot, bool isCaptureCheck, D3D12GpuRuntime runtime)
    {
        if ((uint)slot >= (uint)oitSlotPending.Length || !oitSlotPending[slot])
            return false;
        oitSlotPending[slot] = false;

        var rb = oitReadbackSlots[slot];
        if (rb is null)
            return false;

        uint maxPrimary, primaryOverflows, fallbackOverflows, maxFallback;
        var mapped = rb.Map<uint>(0, 4);
        try
        {
            maxPrimary = mapped[0];
            primaryOverflows = mapped[1];
            fallbackOverflows = mapped[2];
            maxFallback = mapped[3];
        }
        finally
        {
            rb.Unmap(0);
        }

        int slotCols = oitSlotTileCols[slot];
        int slotRows = oitSlotTileRows[slot];
        int slotW = oitSlotWidth[slot];
        int slotH = oitSlotHeight[slot];
        int slotSamples = oitSlotSamples[slot];
        long slotBufBytes = oitSlotBufferBytes[slot];
        long maxBudget = ResolveMaxOitBudgetBytes(runtime);

        LastGpuOitTelemetry = new(maxPrimary, primaryOverflows, fallbackOverflows, maxFallback, slotBufBytes, slotCols, slotRows);

        bool needsCaptureRetry = false;
        if (fallbackOverflows > 0u)
        {
            // Even the 2x2 predicated fallback or active multi-tile grid overflowed!
            // Grow buffer toward maxBudget FIRST; only escalate the tile grid if maxBudget alone cannot hold the scene.
            long peakFragments = Math.Max((long)maxPrimary, (long)maxFallback);
            oitHighWaterFragments = Math.Max(oitHighWaterFragments, (long)Math.Ceiling(peakFragments * 1.35));
            if (slotBufBytes < maxBudget)
            {
                int singlePassAtMax = TileNodeCapacity(maxBudget, slotW, slotH, slotSamples);
                if (maxPrimary > 0u && maxPrimary <= (uint)singlePassAtMax)
                {
                    // Growing the buffer to maxBudget resolves the overflow in 1 single pass — no tile split needed!
                }
                else
                {
                    EscalateTileGrid(slotW, slotH);
                }
            }
            else
            {
                if (slotCols == 1 && slotRows == 1)
                {
                    oitAdaptiveTileCols = slotW > 1 ? 2 : 1;
                    oitAdaptiveTileRows = slotH > 1 ? 2 : 1;
                }
                EscalateTileGrid(slotW, slotH);
            }
            oitConsecutiveRelaxableFrames = 0;
            needsCaptureRetry = isCaptureCheck;
        }
        else if (primaryOverflows > 0u)
        {
            // Primary single-pass overflowed; grow buffer up to maxBudget before ever escalating tiles.
            oitHighWaterFragments = Math.Max(oitHighWaterFragments, (long)Math.Ceiling(maxPrimary * 1.35));
            oitConsecutivePrimaryOverflows++;
            oitConsecutiveRelaxableFrames = 0;
            if (slotBufBytes >= maxBudget && oitConsecutivePrimaryOverflows >= 2 && slotCols == 1 && slotRows == 1)
            {
                EscalateTileGrid(slotW, slotH);
                oitConsecutivePrimaryOverflows = 0;
            }
            if (isCaptureCheck && maxFallback == 0u)
            {
                if (slotBufBytes >= maxBudget)
                    EscalateTileGrid(slotW, slotH);
                needsCaptureRetry = true;
            }
        }
        else
        {
            oitConsecutivePrimaryOverflows = 0;
            long observed = Math.Max(maxPrimary, maxFallback);
            if (observed > oitHighWaterFragments)
                oitHighWaterFragments = observed;
            else if (oitHighWaterFragments > 0)
                oitHighWaterFragments = (oitHighWaterFragments * 15 + observed) / 16;

            // Quickly relax back to single-pass 1x1 once scene overdraw comfortably fits in a single pass.
            if (slotCols * slotRows > 1)
            {
                long estimatedTotal = observed * slotCols * slotRows;
                int singlePassCap = TileNodeCapacity(slotBufBytes, slotW, slotH, slotSamples);
                if (singlePassCap > 0 && estimatedTotal < singlePassCap * 3L / 4L)
                {
                    if (++oitConsecutiveRelaxableFrames >= 4)
                    {
                        oitAdaptiveTileCols = 1;
                        oitAdaptiveTileRows = 1;
                        oitConsecutiveRelaxableFrames = 0;
                    }
                }
                else
                {
                    oitConsecutiveRelaxableFrames = 0;
                }
            }
        }

        return needsCaptureRetry;
    }

    private void EnsureGpuOitResources(D3D12RecordingContext context, long targetBufferBytes)
    {
        var runtime = context.Runtime;
        var device = context.Device;
        int slot = runtime.SlotIndex;

        bool recreatedMain = false;
        if (oitBuffer is null || oitBufferBytes != targetBufferBytes)
        {
            var nextBuffer = device.CreateCommittedResource(
                HeapType.Default,
                ResourceDescription.Buffer((ulong)targetBufferBytes, ResourceFlags.AllowUnorderedAccess),
                ResourceStates.Common);
            if (oitBuffer is not null)
                runtime.RetireAfterFence(oitBuffer, runtime.SubmittedFence);
            oitBuffer = nextBuffer;
            oitBufferBytes = targetBufferBytes;
            recreatedMain = true;
        }

        if (oitStatsBuffer is null)
        {
            oitStatsBuffer = device.CreateCommittedResource(
                HeapType.Default,
                ResourceDescription.Buffer(16, ResourceFlags.AllowUnorderedAccess),
                ResourceStates.Common);
            recreatedMain = true;
        }

        if (oitPredBuffer is null)
        {
            oitPredBuffer = device.CreateCommittedResource(
                HeapType.Default,
                ResourceDescription.Buffer(16, ResourceFlags.AllowUnorderedAccess),
                ResourceStates.Common);
            recreatedMain = true;
        }

        if (oitReadbackSlots[slot] is null)
        {
            oitReadbackSlots[slot] = device.CreateCommittedResource(
                HeapType.Readback,
                ResourceDescription.Buffer(16),
                ResourceStates.CopyDest);
        }

        if (recreatedMain || oitDescriptorFrame != runtime.FrameId)
        {
            oitUavTable = bindless.AllocateRawBufferUavTable([oitBuffer, oitStatsBuffer, oitPredBuffer]);
            oitSrv = bindless.AllocateRawBufferSrv(oitBuffer, (ulong)oitBufferBytes);
            oitDescriptorFrame = runtime.FrameId;
        }
    }

    private int RecordExactTransparency(
        D3D12RecordingContext context, OriginalFrameScene frame, ModernV2PreparedScene prepared,
        ID3D12Resource vertexBuffer, ID3D12Resource prevVertexBuffer, ID3D12Resource indexBuffer,
        CpuDescriptorHandle[] rtvs, CpuDescriptorHandle depth, int width, int height,
        ulong frameCbv, ModernV2Options options, Matrix4x4 prevWorld, int sampleCount, ModernV2TransparencyPlan plan)
    {
        if (plan.Width != width || plan.Height != height || plan.SampleCount != sampleCount)
            throw new InvalidOperationException("The transparency plan must match its raster viewport and sample count.");
        if (plan.Tiles.Length == 0)
            return 0;

        var runtime = context.Runtime;
        int slot = runtime.SlotIndex;
        bool isFirstCallInFrame = oitStatsClearedFrame != runtime.FrameId;
        oitStatsClearedFrame = runtime.FrameId;

        // Harvest any completed previous readback on this fence-retired slot (zero stall).
        // Guard by isFirstCallInFrame so SSAA multi-sample sub-passes never read the unsubmitted current slot.
        if (isFirstCallInFrame)
            HarvestCompletedOitSlot(slot, isCaptureCheck: false, runtime);

        var viewportKey = (width, height, sampleCount);
        if (oitLastViewport != viewportKey)
        {
            oitLastViewport = viewportKey;
            oitAdaptiveTileCols = 1;
            oitAdaptiveTileRows = 1;
            oitConsecutivePrimaryOverflows = 0;
            oitConsecutiveRelaxableFrames = 0;
        }

        var commands = context.Commands;
        var scene = frame.Surface.Snapshot;
        bool fcc = D3D12RasterWinding.FrontCounterClockwise(frame);
        bool hasExtras = prepared.VertexExtrasBuffer is not null;
        uint order = 0;
        long totalTranslucentTriangles = 0;
        oitDrawScratch.Clear();
        foreach (int i in prepared.TranslucentDraws)
        {
            var material = prepared.Materials[i];
            var gather = GetTranslucentPso(material.IsDoubleSided, fcc, hasExtras, sampleCount: sampleCount,
                pluginSpec: material.PluginSurfaceShader, passMode: TranslucentPassMode.Gather);
            bool hair = MaterialSemanticClassifier.CastsHairOnFaceShadow(material.CoreRole) && material.CharacterStencilId != 0;
            var stencil = hair ? GetTranslucentPso(material.IsDoubleSided, fcc, hasExtras, writeHairStencil: true,
                sampleCount: sampleCount, pluginSpec: material.PluginSurfaceShader, passMode: TranslucentPassMode.StencilOnly) : null;
            int stencilRef = ModernV2StencilBits.HairMaskBit | (material.CharacterStencilId << ModernV2StencilBits.CharacterStencilIdShift);
            var draw = BuildDrawConstants(frame, material, options, prevWorld, prepared.AdditionalUvBufferSrv);
            uint triCount = (uint)(material.Material.IndexCount / 3);
            totalTranslucentTriangles += triCount;
            // Use the original IB here: SV_PrimitiveID already indexes the material-local Mikk records.
            oitDrawScratch.Add(new(material.Material, context.UploadConstants(draw), order, i,
                material.PluginSurfaceShader is not null, gather, stencil, stencilRef));
            order = checked(order + triCount);
        }

        if (oitDrawScratch.Count == 0)
            return 0;

        long maxBudget = ResolveMaxOitBudgetBytes(runtime);
        int tileCols = oitAdaptiveTileCols;
        int tileRows = oitAdaptiveTileRows;
        EnsureMinimumTileGridForHeads(width, height, sampleCount, maxBudget, ref tileCols, ref tileRows);

        int maxTileW = (width + tileCols - 1) / tileCols;
        int maxTileH = (height + tileRows - 1) / tileRows;
        long headBytes = TileHeadBytes(maxTileW, maxTileH, sampleCount);
        long desiredNodes = Math.Max(1_048_576L, (long)maxTileW * maxTileH * sampleCount * 8L);
        if (oitHighWaterFragments > 0)
            desiredNodes = Math.Max(desiredNodes, (long)Math.Ceiling(oitHighWaterFragments * 1.35));

        // Start conservative (6x pixels, capped at 128 MB before any high-water growth) so simple scenes stay light.
        long initialCap = Math.Min(maxBudget, 128L * 1024 * 1024);
        long rawDesiredBytes = headBytes + desiredNodes * GpuOitNodeBytes;
        long effectiveCap = oitHighWaterFragments > 0 ? maxBudget : initialCap;
        long targetBytes = TestMaxOitBufferBytesOverride is not null
            ? maxBudget
            : RoundToOitBucket(Math.Max(MinOitBufferBytes, rawDesiredBytes), effectiveCap);
        // Never shrink mid-frame during SSAA multi-sample recording; grow only if needed.
        if (oitDescriptorFrame == runtime.FrameId && oitBuffer is not null && targetBytes < oitBufferBytes)
            targetBytes = oitBufferBytes;
        // Avoid pointless thrashing when existing buffer already covers the target within 2x.
        if (oitBuffer is not null && oitBufferBytes >= targetBytes && oitBufferBytes <= maxBudget && oitBufferBytes <= targetBytes * 2)
            targetBytes = oitBufferBytes;

        EnsureGpuOitResources(context, targetBytes);

        var clear = oitClear ??= shaders.GetOrCreateComputePso("v2:oit:clear",
            shaders.CompileCompute("TransparencyOit.hlsl", "CSOitClear"));
        var checkOverflow = oitCheckOverflow ??= shaders.GetOrCreateComputePso("v2:oit:check-overflow",
            shaders.CompileCompute("TransparencyOit.hlsl", "CSOitCheckOverflow"));
        var composite = oitComposite ??= shaders.GetOrCreateComputePso("v2:oit:composite",
            shaders.CompileCompute("TransparencyOit.hlsl", "CSOitComposite"));
        var resolve = GetOitResolvePso(sampleCount);

        commands.ResourceBarrierTransition(oitBuffer!, ResourceStates.Common, ResourceStates.UnorderedAccess);
        commands.ResourceBarrierTransition(oitStatsBuffer!, ResourceStates.Common, ResourceStates.UnorderedAccess);
        commands.ResourceBarrierTransition(oitPredBuffer!, ResourceStates.Common, ResourceStates.UnorderedAccess);

        commands.RSSetViewport(0, 0, width, height, 0, 1);
        commands.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        BindVertexAndIndexBuffers(commands, scene, vertexBuffer, prevVertexBuffer, indexBuffer, prepared.VertexExtrasBuffer, scene.Indices.Length);
        bindless.BindCompute(commands, frameCbv);
        bindless.BindGraphics(commands, frameCbv);
        commands.SetComputeRootDescriptorTable(ModernV2Bindless.RootParamUavTable, oitUavTable);
        commands.SetGraphicsRootDescriptorTable(ModernV2Bindless.RootParamUavTable, oitUavTable);
        commands.SetComputeRoot32BitConstant(ModernV2Bindless.RootParamConstants, (uint)sampleCount, 4);
        commands.SetGraphicsRoot32BitConstant(ModernV2Bindless.RootParamConstants, (uint)sampleCount, 4);
        commands.SetGraphicsRoot32BitConstant(ModernV2Bindless.RootParamConstants, oitSrv, 7);

        int primaryGatherDraws = 0;
        int primaryResolveDraws = 0;

        void RecordTileGather(ModernV2TransparencyPlan.Rect tileRect, int tileCapacity, bool clearStats, bool countForDiagnostics)
        {
            commands.SetComputeRoot32BitConstant(ModernV2Bindless.RootParamConstants, (uint)tileRect.Width, 2);
            commands.SetComputeRoot32BitConstant(ModernV2Bindless.RootParamConstants, (uint)tileRect.Height, 3);
            commands.SetComputeRoot32BitConstant(ModernV2Bindless.RootParamConstants, (uint)tileCapacity, 5);
            commands.SetComputeRoot32BitConstant(ModernV2Bindless.RootParamConstants, clearStats ? 1u : 0u, 8);
            commands.SetPipelineState(clear);
            commands.Dispatch((tileRect.Width + 7) / 8, (tileRect.Height + 7) / 8, 1);
            commands.ResourceBarrierUnorderedAccessView(oitBuffer!);
            if (clearStats)
            {
                commands.ResourceBarrierUnorderedAccessView(oitStatsBuffer!);
                commands.ResourceBarrierUnorderedAccessView(oitPredBuffer!);
            }

            commands.SetGraphicsRoot32BitConstant(ModernV2Bindless.RootParamConstants, (uint)tileRect.Left, 0);
            commands.SetGraphicsRoot32BitConstant(ModernV2Bindless.RootParamConstants, (uint)tileRect.Top, 1);
            commands.SetGraphicsRoot32BitConstant(ModernV2Bindless.RootParamConstants, (uint)tileRect.Width, 2);
            commands.SetGraphicsRoot32BitConstant(ModernV2Bindless.RootParamConstants, (uint)tileRect.Height, 3);
            commands.SetGraphicsRoot32BitConstant(ModernV2Bindless.RootParamConstants, (uint)tileCapacity, 5);
            commands.RSSetScissorRect(new RawRect(tileRect.Left, tileRect.Top, tileRect.Right, tileRect.Bottom));
            commands.OMSetRenderTargets(rtvs, depth);
            ID3D12PipelineState? current = null;
            for (int i = 0; i < oitDrawScratch.Count; i++)
            {
                var draw = oitDrawScratch[i];
                if (!plan.IsGpuDriven && !draw.HasPlugin && !plan.NeedsGather(i, draw.MaterialIndex, tileRect))
                    continue;
                if (!ReferenceEquals(current, draw.Gather))
                {
                    current = draw.Gather;
                    commands.SetPipelineState(current);
                }
                commands.SetGraphicsRoot32BitConstant(ModernV2Bindless.RootParamConstants, draw.PrimitiveOrder, 6);
                commands.SetGraphicsRootConstantBufferView(ModernV2Bindless.RootParamPassCbv, draw.Constants);
                commands.DrawIndexedInstanced(draw.Material.IndexCount, 1, draw.Material.StartIndex, 0, 0);
                if (countForDiagnostics)
                    primaryGatherDraws++;
            }
            commands.UnsetRenderTargets();
            commands.ResourceBarrierUnorderedAccessView(oitBuffer!);
        }

        void RecordTileCompositeAndResolve(ModernV2TransparencyPlan.Rect tileRect, bool countForDiagnostics)
        {
            commands.SetComputeRoot32BitConstant(ModernV2Bindless.RootParamConstants, (uint)tileRect.Width, 2);
            commands.SetComputeRoot32BitConstant(ModernV2Bindless.RootParamConstants, (uint)tileRect.Height, 3);
            commands.SetPipelineState(composite);
            commands.Dispatch((tileRect.Width + 7) / 8, (tileRect.Height + 3) / 4, 1);
            commands.ResourceBarrierTransition(oitBuffer!, ResourceStates.UnorderedAccess, ResourceStates.PixelShaderResource);
            commands.OMSetRenderTargets(rtvs[0]);
            commands.RSSetScissorRect(new RawRect(tileRect.Left, tileRect.Top, tileRect.Right, tileRect.Bottom));
            commands.SetPipelineState(resolve);
            commands.DrawInstanced(3, 1, 0, 0);
            commands.UnsetRenderTargets();
            commands.ResourceBarrierTransition(oitBuffer!, ResourceStates.PixelShaderResource, ResourceStates.UnorderedAccess);
            if (countForDiagnostics)
                primaryResolveDraws++;
        }

        if (tileCols == 1 && tileRows == 1)
        {
            var fullRect = new ModernV2TransparencyPlan.Rect(0, 0, width, height);
            int fullCapacity = TileNodeCapacity(oitBufferBytes, width, height, sampleCount);
            long pixelSamples = (long)width * height * sampleCount;
            bool canOverflow = fullCapacity <= 0 || totalTranslucentTriangles > fullCapacity / Math.Max(1L, pixelSamples);
            bool enablePredicated2x2 = canOverflow && oitDrawScratch.Count <= PredicatedFallbackMaxMaterials && width >= 2 && height >= 2;

            // Primary single-pass full-viewport gather (1 clear, M draws, 0 CPU triangle projection!).
            RecordTileGather(fullRect, fullCapacity, clearStats: isFirstCallInFrame, countForDiagnostics: true);

            // Check actual GPU fragment count against buffer capacity (1 thread dispatch).
            commands.SetComputeRoot32BitConstant(ModernV2Bindless.RootParamConstants, (uint)fullCapacity, 5);
            commands.SetComputeRoot32BitConstant(ModernV2Bindless.RootParamConstants, 0u, 9); // isFallback = 0
            commands.SetPipelineState(checkOverflow);
            commands.Dispatch(1, 1, 1);

            if (enablePredicated2x2)
            {
                commands.ResourceBarrierTransition(oitPredBuffer!, ResourceStates.UnorderedAccess, ResourceStates.Predication);

                // Execute primary composite + resolve ONLY when predOverflow == 0 (skip when != 0).
                commands.SetPredication(oitPredBuffer!, 0, PredicationOp.NotEqualZero);
                RecordTileCompositeAndResolve(fullRect, countForDiagnostics: true);

                // Execute 2x2 exact tiled fallback ONLY when predOverflow != 0 (skip when == 0).
                // Note: RT3 (ReactiveMask) uses BlendOp.Max which is idempotent across re-gather; RT0 was skipped above.
                commands.SetPredication(oitPredBuffer!, 0, PredicationOp.EqualZero);
                int midX = width / 2;
                int midY = height / 2;
                ReadOnlySpan<ModernV2TransparencyPlan.Rect> subTiles =
                [
                    new(0, 0, midX, midY),
                    new(midX, 0, width, midY),
                    new(0, midY, midX, height),
                    new(midX, midY, width, height),
                ];
                foreach (var subTile in subTiles)
                {
                    int subCap = TileNodeCapacity(oitBufferBytes, subTile.Width, subTile.Height, sampleCount);
                    RecordTileGather(subTile, subCap, clearStats: false, countForDiagnostics: false);
                    commands.SetComputeRoot32BitConstant(ModernV2Bindless.RootParamConstants, (uint)subCap, 5);
                    commands.SetComputeRoot32BitConstant(ModernV2Bindless.RootParamConstants, 1u, 9); // isFallback = 1
                    commands.SetPipelineState(checkOverflow);
                    commands.Dispatch(1, 1, 1);
                    commands.ResourceBarrierUnorderedAccessView(oitStatsBuffer!);
                    RecordTileCompositeAndResolve(subTile, countForDiagnostics: false);
                }

                commands.SetPredication(null, 0, PredicationOp.EqualZero);
                commands.ResourceBarrierTransition(oitPredBuffer!, ResourceStates.Predication, ResourceStates.Common);
            }
            else
            {
                commands.ResourceBarrierTransition(oitPredBuffer!, ResourceStates.UnorderedAccess, ResourceStates.Common);
                RecordTileCompositeAndResolve(fullRect, countForDiagnostics: true);
            }
        }
        else
        {
            // Adaptive or capture-retry multi-tile grid (only reached under extreme >26M-52M visible overdraw or test cap).
            commands.ResourceBarrierTransition(oitPredBuffer!, ResourceStates.UnorderedAccess, ResourceStates.Common);
            bool cleared = !isFirstCallInFrame;
            for (int r = 0; r < tileRows; r++)
            {
                int top = r * height / tileRows;
                int bottom = (r + 1) * height / tileRows;
                if (bottom <= top) continue;
                for (int c = 0; c < tileCols; c++)
                {
                    int left = c * width / tileCols;
                    int right = (c + 1) * width / tileCols;
                    if (right <= left) continue;
                    var tileRect = new ModernV2TransparencyPlan.Rect(left, top, right, bottom);
                    int tileCap = TileNodeCapacity(oitBufferBytes, tileRect.Width, tileRect.Height, sampleCount);
                    RecordTileGather(tileRect, tileCap, clearStats: !cleared, countForDiagnostics: true);
                    cleared = true;
                    commands.SetComputeRoot32BitConstant(ModernV2Bindless.RootParamConstants, (uint)tileCap, 5);
                    commands.SetComputeRoot32BitConstant(ModernV2Bindless.RootParamConstants, 1u, 9); // isFallback = 1
                    commands.SetPipelineState(checkOverflow);
                    commands.Dispatch(1, 1, 1);
                    commands.ResourceBarrierUnorderedAccessView(oitStatsBuffer!);
                    RecordTileCompositeAndResolve(tileRect, countForDiagnostics: true);
                }
            }
        }

        // Copy 16-byte GPU OIT stats to the current slot's readback buffer (asynchronous, zero stall on Present).
        commands.ResourceBarrierTransition(oitStatsBuffer!, ResourceStates.UnorderedAccess, ResourceStates.CopySource);
        commands.CopyBufferRegion(oitReadbackSlots[slot]!, 0, oitStatsBuffer!, 0, 16);
        commands.ResourceBarrierTransition(oitStatsBuffer!, ResourceStates.CopySource, ResourceStates.Common);
        commands.ResourceBarrierTransition(oitBuffer!, ResourceStates.UnorderedAccess, ResourceStates.Common);

        oitSlotPending[slot] = true;
        oitSlotTileCols[slot] = tileCols;
        oitSlotTileRows[slot] = tileRows;
        oitSlotWidth[slot] = width;
        oitSlotHeight[slot] = height;
        oitSlotSamples[slot] = sampleCount;
        oitSlotBufferBytes[slot] = oitBufferBytes;
        if (isFirstCallInFrame)
        {
            int capturedSlot = slot;
            runtime.OnAbort(() => oitSlotPending[capturedSlot] = false);
        }

        int stencilDraws = 0;
        // The gather shader uses early depth tests for UAV writes, so it must not write stencil.
        // Preserve the discard-aware hair/eye stencil contract through the original surface PS.
        commands.RSSetScissorRect(new RawRect(0, 0, width, height));
        commands.OMSetRenderTargets(rtvs, depth);
        foreach (var draw in oitDrawScratch)
        {
            if (draw.Stencil is not { } stencil) continue;
            commands.SetPipelineState(stencil);
            commands.OMSetStencilRef(draw.StencilRef);
            commands.SetGraphicsRootConstantBufferView(ModernV2Bindless.RootParamPassCbv, draw.Constants);
            commands.DrawIndexedInstanced(draw.Material.IndexCount, 1, draw.Material.StartIndex, 0, 0);
            stencilDraws++;
        }
        commands.UnsetRenderTargets();

        if (context.Diagnostics is { } diagnostics)
        {
            diagnostics.GatherDraws += primaryGatherDraws;
            diagnostics.StencilDraws += stencilDraws;
            diagnostics.ResolveDraws += primaryResolveDraws;
            if (tileCols * tileRows > 1)
                diagnostics.Tiles += tileCols * tileRows - 1;
        }
        return primaryGatherDraws + stencilDraws;
    }

    private static Dictionary<string, string?> OitDefines(int samples)
        => samples > 1 ? new() { ["MDA_V2_OIT_MSAA"] = "1" } : new();

    private byte[] CompileOitGather(ModernV2PluginSurfaceShaderSpec? plugin, bool hasExtras, int samples)
    {
        var defines = OitDefines(samples);
        if (plugin is not null)
        {
            if (plugin.ExtraDefines is not null)
                foreach (var pair in plugin.ExtraDefines)
                    defines.TryAdd(pair.Key, pair.Value);
            defines["MDA_V2_OIT_GATHER"] = "1";
            return shaders.CompilePluginPixel(plugin with { ExtraDefines = defines }, hasExtras, "PSOitGather");
        }
        if (hasExtras) defines["MDA_V2_HAS_VERTEX_EXTRAS"] = "1";
        defines["MDA_V2_OIT_GATHER"] = "1";
        return shaders.CompilePixel("BasePass.hlsl", "PSOitGather", defines);
    }

    private ID3D12PipelineState GetOitResolvePso(int samples)
        => shaders.GetOrCreateGraphicsPso($"v2:oit:resolve:ms={samples}", () =>
        {
            var blend = new BlendDescription { IndependentBlendEnable = true };
            blend.RenderTarget[0] = new RenderTargetBlendDescription
            {
                BlendEnable = true,
                SrcBlend = Blend.One,
                DestBlend = Blend.InverseSourceAlpha,
                BlendOp = BlendOperation.Add,
                SrcBlendAlpha = Blend.One,
                DestBlendAlpha = Blend.InverseSourceAlpha,
                BlendOpAlpha = BlendOperation.Add,
                RenderTargetWriteMask = ColorWriteEnable.All,
            };
            return new GraphicsPipelineStateDescription
            {
                VertexShader = shaders.CompileVertex("TransparencyOit.hlsl", "VSFullScreen"),
                PixelShader = shaders.CompilePixel("TransparencyOit.hlsl", "PSOitResolve", OitDefines(samples)),
                BlendState = blend,
                SampleMask = uint.MaxValue,
                RasterizerState = RasterizerDescription.CullNone,
                DepthStencilState = DepthStencilDescription.None,
                PrimitiveTopologyType = PrimitiveTopologyType.Triangle,
                RenderTargetFormats = [BaseMrtFormats[0]],
                SampleDescription = new(samples, 0),
            };
        });
}
