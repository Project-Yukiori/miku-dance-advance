// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using Yukiori.Core;
using Vortice.Direct3D12;

namespace Yukiori.Rendering.D3D12;

internal static class CharacterOutlineRasterization
{
    // Positive raster depth units place the extruded hull behind coplanar cloth in standard-Z,
    // and negated in Reverse-Z.
    internal const int DepthBias = 16;

    internal static RasterizerDescription Biased(RasterizerDescription raster)
    {
        raster.DepthBias = DepthBias;
        raster.SlopeScaledDepthBias = 0;
        return raster;
    }
}

internal readonly record struct MaterialSurfaceClassification(bool IsTranslucent, bool IsAlphaTest);

/// <summary>Pure helper queries and material/morph math shared across Modern V2, RayGI, and PathTracing.</summary>
internal static class OriginalStyleHelpers
{
    private const byte BlockHasZeroAlpha = 1 << 0;
    private const byte BlockHasMidPartialAlpha = 1 << 1;
    private const byte BlockHasNearOpaqueAlpha = 1 << 2;
    // Solid opaque cloth on shared BC3/PNG atlases often has tiny 230..254 edge/compression alpha
    // quantization with zero transparent holes and >=90% pure 255 pixels. Treat only genuine
    // mid-alpha (< 230) or >10% near-opaque coverage as translucent, while preserving uniform
    // subtle-glass textures (e.g. all-240 alpha) and binary 0/255 cutouts.
    private const byte NearOpaqueAlphaThreshold = 230;
    private const int BlockShift = 4;
    private const int BlockSize = 1 << BlockShift;
    private const int MaxRasterAxisSteps = 128;

    private sealed record TextureAlphaInfo(
        bool HasAnyTransparency,
        bool HasPartialAlpha,
        int ZeroCount,
        int MidPartialCount,
        int NearOpaqueCount,
        int TotalTexels,
        int BlocksX,
        int BlocksY,
        byte[]? BlockFlags);

    private readonly record struct RegionAlphaResult(bool HasAnyTransparency, bool HasPartialAlpha);
    private readonly record struct MaterialUvCacheKey(int Start, int End, OriginalTextureSampling Sampling, bool UseAdditionalUv);

    private static readonly ConditionalWeakTable<SceneTexture, TextureAlphaInfo> TextureAlphaCache = new();
    private static readonly ConditionalWeakTable<SceneTexture,
        ConditionalWeakTable<object, ConditionalWeakTable<object, ConcurrentDictionary<MaterialUvCacheKey, RegionAlphaResult>>>> MaterialTextureAlphaCache = new();
    private static readonly ConditionalWeakTable<SceneMorphDeltas, StrongBox<bool>> MorphHasNonZeroUvCache = new();
    private static readonly ConditionalWeakTable<SceneVertexColors,
        ConditionalWeakTable<object, ConcurrentDictionary<(int Start, int End), bool>>> VertexColorAlphaCache = new();

    internal static bool HasNativeLights(OriginalFrameScene frame) => frame.Lighting is { } lighting &&
        (lighting.Settings.EnvironmentStrength > 0 || lighting.EffectiveLights.Any(l => l.Enabled && l.Intensity > 0 && l.Color != Vector3.Zero));

    internal static bool HasPrimaryLight(OriginalStyleProfile profile) => profile.LightAmbient != Vector3.Zero;

    internal static bool HasSubTexture(OriginalFrameScene frame)
        => frame.Surface.Materials.Any(m => m.SphereMode == OriginalSphereMode.SubTexture);

    internal static void ValidateSubTexture(OriginalFrameScene? frame, RayGiOptions? gi, D3D12TemporalUpscalingOptions? temporal)
    {
        if (frame is null || !HasSubTexture(frame)) return;
        if (frame.Surface.Snapshot.AdditionalUvs is null)
            throw new ArgumentException("SubTexture requires an explicit UV1 stream.");
    }

    internal static Vector3 ResolveTextureMorphToon(OriginalStyleMaterialBinding binding)
    {
        var factor = binding.TextureFactors.Toon;
        if (factor.IsIdentity) return binding.ToonShadowColor;
        var color = binding.ToonShadowColor;
        return new(
            Add(Multiply(color.X, factor.Multiply.X), factor.Add.X),
            Add(Multiply(color.Y, factor.Multiply.Y), factor.Add.Y),
            Add(Multiply(color.Z, factor.Multiply.Z), factor.Add.Z));
    }

    [MethodImpl(MethodImplOptions.NoInlining)] private static float Multiply(float a, float b) => a * b;
    [MethodImpl(MethodImplOptions.NoInlining)] private static float Add(float a, float b) => a + b;

    internal static float SurfaceMode(OriginalStyleMaterialBinding binding)
        => binding.SphereMode == OriginalSphereMode.SubTexture && binding.SubTextureAdditive ? 4f : (float)binding.SphereMode;

    internal static Vector4 SurfaceToon(OriginalStyleMaterialBinding binding, bool useSceneLighting = false)
        => new(useSceneLighting ? Vector3.Zero : ResolveTextureMorphToon(binding),
            binding.SphereMode == OriginalSphereMode.SubTexture
                ? binding.TextureFactors.Toon.Multiply.W + binding.TextureFactors.Toon.Add.W
                : 1f);

    private static TextureAlphaInfo ClassifyTextureAlpha(SceneTexture texture)
        => TextureAlphaCache.GetValue(texture, static t =>
        {
            int width = t.Width;
            int height = t.Height;
            int total = width * height;
            var rgba = t.Rgba;
            int zeroCount = 0;
            int midPartialCount = 0;
            int nearOpaqueCount = 0;
            for (int i = 3; i < rgba.Length; i += 4)
            {
                byte a = rgba[i];
                if (a == 255) continue;
                if (a == 0) zeroCount++;
                else if (a < NearOpaqueAlphaThreshold) midPartialCount++;
                else nearOpaqueCount++;
            }

            bool anyTransparent = zeroCount > 0 || midPartialCount > 0 || nearOpaqueCount > 0;
            bool partialAlpha = midPartialCount > 0 || nearOpaqueCount > 0;
            if (!anyTransparent)
                return new(false, false, 0, 0, 0, total, 0, 0, null);

            int blocksX = (width + BlockSize - 1) >> BlockShift;
            int blocksY = (height + BlockSize - 1) >> BlockShift;
            var blockFlags = new byte[blocksX * blocksY];
            for (int y = 0; y < height; y++)
            {
                int rowBlockOffset = (y >> BlockShift) * blocksX;
                int rowAlphaOffset = y * width * 4 + 3;
                for (int x = 0; x < width; x++)
                {
                    byte a = rgba[rowAlphaOffset + x * 4];
                    if (a == 255) continue;
                    byte flag = a == 0
                        ? BlockHasZeroAlpha
                        : (a < NearOpaqueAlphaThreshold ? BlockHasMidPartialAlpha : BlockHasNearOpaqueAlpha);
                    blockFlags[rowBlockOffset + (x >> BlockShift)] |= flag;
                }
            }

            return new(true, partialAlpha, zeroCount, midPartialCount, nearOpaqueCount, total, blocksX, blocksY, blockFlags);
        });

    private static bool HasNonZeroUvMorphs(SceneSnapshot scene)
    {
        if (!scene.HasDeferredDeformation) return false;
        var ranges = scene.DeformationRanges;
        for (int r = 0; r < ranges.Count; r++)
        {
            if (ranges[r].Deformation.Morphs is not { } morphs) continue;
            var cached = MorphHasNonZeroUvCache.GetValue(morphs, static m =>
            {
                var uvs = m.Uvs;
                for (int i = 0; i < uvs.Length; i++)
                {
                    if (uvs[i] != Vector2.Zero)
                        return new StrongBox<bool>(true);
                }
                return new StrongBox<bool>(false);
            });
            if (cached.Value) return true;
        }
        return false;
    }

    private static RegionAlphaResult ClassifyMaterialTextureAlpha(
        SceneTexture texture,
        SceneSnapshot scene,
        SceneMaterial material,
        OriginalTextureSampling sampling,
        bool useAdditionalUv)
    {
        var whole = ClassifyTextureAlpha(texture);
        if (!whole.HasAnyTransparency)
            return new(false, false);

        var indices = scene.Indices;
        int start = Math.Max(material.StartIndex, 0);
        int end = Math.Min(start + material.IndexCount, indices.Length);
        int triEnd = start + ((end - start) / 3) * 3;
        if (triEnd <= start)
            return new(whole.HasAnyTransparency, whole.HasPartialAlpha);

        bool useDeferredUvMorph = false;
        SceneSnapshot? staticUvView = null;
        SceneAdditionalUvs? additionalUvs = null;
        object uvIdentity;
        if (useAdditionalUv)
        {
            additionalUvs = scene.AdditionalUvs;
            if (additionalUvs is null || !additionalUvs.HasChannel(1))
                return new(whole.HasAnyTransparency, whole.HasPartialAlpha);
            uvIdentity = additionalUvs;
        }
        else if (scene.HasDeferredDeformation)
        {
            useDeferredUvMorph = HasNonZeroUvMorphs(scene);
            staticUvView = scene.StaticVertexView;
            uvIdentity = useDeferredUvMorph ? scene.VertexRevision : staticUvView.VertexRevision;
        }
        else
        {
            staticUvView = scene;
            uvIdentity = scene.VertexRevision;
        }

        var key = new MaterialUvCacheKey(start, triEnd, sampling, useAdditionalUv);
        var cache = MaterialTextureAlphaCache
            .GetOrCreateValue(texture)
            .GetOrCreateValue(uvIdentity)
            .GetOrCreateValue(scene.IndexStorageIdentity);
        if (cache.TryGetValue(key, out var cached))
            return cached;

        var computed = EvaluateMaterialTextureAlpha(
            texture, whole, scene, staticUvView, additionalUvs, useDeferredUvMorph, indices, start, triEnd, sampling);
        cache[key] = computed;
        return computed;
    }

    private static RegionAlphaResult EvaluateMaterialTextureAlpha(
        SceneTexture texture,
        TextureAlphaInfo whole,
        SceneSnapshot scene,
        SceneSnapshot? staticUvView,
        SceneAdditionalUvs? additionalUvs,
        bool useDeferredUvMorph,
        ReadOnlySpan<uint> indices,
        int start,
        int triEnd,
        OriginalTextureSampling sampling)
    {
        int width = texture.Width;
        int height = texture.Height;
        var rgba = texture.Rgba;
        var blockFlags = whole.BlockFlags!;
        int blocksX = whole.BlocksX;
        int blocksY = whole.BlocksY;
        bool wrap = sampling is OriginalTextureSampling.PointWrap or OriginalTextureSampling.LinearWrap;
        int vertexCount = scene.VertexCount;

        long totalSamples = 0;
        long zeroCount = 0;
        long midPartialCount = 0;
        long nearOpaqueCount = 0;

        bool RecordTexel(ReadOnlySpan<byte> pixels, int tx, int ty)
        {
            int ax = wrap ? WrapIndex(tx, width) : Math.Clamp(tx, 0, width - 1);
            int ay = wrap ? WrapIndex(ty, height) : Math.Clamp(ty, 0, height - 1);
            byte a = pixels[(ay * width + ax) * 4 + 3];
            totalSamples++;
            if (a == 255) return false;
            if (a == 0)
            {
                zeroCount++;
                return false;
            }
            if (a < NearOpaqueAlphaThreshold)
            {
                midPartialCount++;
                return true;
            }
            nearOpaqueCount++;
            return false;
        }

        Vector2 ReadUv(int vertex)
        {
            if (additionalUvs is not null)
            {
                var uv1 = additionalUvs.Vertices[vertex].Uv1;
                return new(uv1.X, uv1.Y);
            }
            if (useDeferredUvMorph)
                return D3D12GpuSkinning.EffectiveUv(scene, vertex);
            return staticUvView!.GetVertex(vertex).Uv;
        }

        bool BlocksAreAllOpaque(int x0, int y0, int x1, int y1)
        {
            int spanX = x1 - x0 + 1;
            int spanY = y1 - y0 + 1;
            int bxStart, bxCount;
            if (wrap)
            {
                if (spanX >= width) { bxStart = 0; bxCount = blocksX; }
                else
                {
                    int ax0 = WrapIndex(x0, width);
                    int ax1 = WrapIndex(x1, width);
                    int b0 = ax0 >> BlockShift;
                    int b1 = ax1 >> BlockShift;
                    bxStart = b0;
                    bxCount = ax0 <= ax1 ? (b1 - b0 + 1) : ((blocksX - b0) + b1 + 1);
                }
            }
            else
            {
                int b0 = Math.Clamp(x0, 0, width - 1) >> BlockShift;
                int b1 = Math.Clamp(x1, 0, width - 1) >> BlockShift;
                bxStart = b0;
                bxCount = b1 - b0 + 1;
            }

            int byStart, byCount;
            if (wrap)
            {
                if (spanY >= height) { byStart = 0; byCount = blocksY; }
                else
                {
                    int ay0 = WrapIndex(y0, height);
                    int ay1 = WrapIndex(y1, height);
                    int b0 = ay0 >> BlockShift;
                    int b1 = ay1 >> BlockShift;
                    byStart = b0;
                    byCount = ay0 <= ay1 ? (b1 - b0 + 1) : ((blocksY - b0) + b1 + 1);
                }
            }
            else
            {
                int b0 = Math.Clamp(y0, 0, height - 1) >> BlockShift;
                int b1 = Math.Clamp(y1, 0, height - 1) >> BlockShift;
                byStart = b0;
                byCount = b1 - b0 + 1;
            }

            for (int dy = 0; dy < byCount; dy++)
            {
                int by = byStart + dy;
                if (by >= blocksY) by -= blocksY;
                int rowOffset = by * blocksX;
                for (int dx = 0; dx < bxCount; dx++)
                {
                    int bx = bxStart + dx;
                    if (bx >= blocksX) bx -= blocksX;
                    if (blockFlags[rowOffset + bx] != 0)
                        return false;
                }
            }
            return true;
        }

        for (int i = start; i < triEnd; i += 3)
        {
            uint i0 = indices[i];
            uint i1 = indices[i + 1];
            uint i2 = indices[i + 2];
            if (i0 >= (uint)vertexCount || i1 >= (uint)vertexCount || i2 >= (uint)vertexCount)
                continue;

            Vector2 uv0 = ReadUv((int)i0);
            Vector2 uv1 = ReadUv((int)i1);
            Vector2 uv2 = ReadUv((int)i2);
            if (!IsFiniteUv(uv0) || !IsFiniteUv(uv1) || !IsFiniteUv(uv2))
                continue;

            if (!wrap)
            {
                uv0 = Vector2.Clamp(uv0, Vector2.Zero, Vector2.One);
                uv1 = Vector2.Clamp(uv1, Vector2.Zero, Vector2.One);
                uv2 = Vector2.Clamp(uv2, Vector2.Zero, Vector2.One);
            }

            float minU = MathF.Min(uv0.X, MathF.Min(uv1.X, uv2.X));
            float maxU = MathF.Max(uv0.X, MathF.Max(uv1.X, uv2.X));
            float minV = MathF.Min(uv0.Y, MathF.Min(uv1.Y, uv2.Y));
            float maxV = MathF.Max(uv0.Y, MathF.Max(uv1.Y, uv2.Y));

            if (wrap)
            {
                bool fullU = maxU - minU >= 1f;
                bool fullV = maxV - minV >= 1f;
                if (fullU && fullV)
                {
                    if (whole.MidPartialCount > 0)
                        return new(true, true);
                    totalSamples += whole.TotalTexels;
                    zeroCount += whole.ZeroCount;
                    nearOpaqueCount += whole.NearOpaqueCount;
                    continue;
                }

                float baseU = MathF.Floor(minU);
                float baseV = MathF.Floor(minV);
                uv0 = new(uv0.X - baseU, uv0.Y - baseV);
                uv1 = new(uv1.X - baseU, uv1.Y - baseV);
                uv2 = new(uv2.X - baseU, uv2.Y - baseV);
                minU -= baseU;
                maxU -= baseU;
                minV -= baseV;
                maxV -= baseV;

                if (fullU || fullV)
                {
                    int rx0 = fullU ? 0 : (int)MathF.Floor(minU * width + 1e-4f);
                    int rx1 = fullU ? (width - 1) : Math.Min((int)MathF.Floor(maxU * width - 1e-4f), rx0 + width - 1);
                    int ry0 = fullV ? 0 : (int)MathF.Floor(minV * height + 1e-4f);
                    int ry1 = fullV ? (height - 1) : Math.Min((int)MathF.Floor(maxV * height - 1e-4f), ry0 + height - 1);
                    if (rx1 < rx0) rx1 = rx0;
                    if (ry1 < ry0) ry1 = ry0;
                    if (BlocksAreAllOpaque(rx0, ry0, rx1, ry1))
                    {
                        totalSamples += Math.Max(1L, (long)(rx1 - rx0 + 1) * (ry1 - ry0 + 1));
                        continue;
                    }
                    int sx = Math.Max(1, (rx1 - rx0 + 1) / MaxRasterAxisSteps);
                    int sy = Math.Max(1, (ry1 - ry0 + 1) / MaxRasterAxisSteps);
                    for (int ty = ry0; ty <= ry1; ty += sy)
                    {
                        for (int tx = rx0; tx <= rx1; tx += sx)
                        {
                            if (RecordTexel(rgba, tx, ty))
                                return new(true, true);
                        }
                    }
                    continue;
                }
            }

            Vector2 p0 = new(uv0.X * width, uv0.Y * height);
            Vector2 p1 = new(uv1.X * width, uv1.Y * height);
            Vector2 p2 = new(uv2.X * width, uv2.Y * height);
            Vector2 centroid = (p0 + p1 + p2) * (1f / 3f);

            int x0 = (int)MathF.Floor(minU * width + 1e-4f);
            int x1 = (int)MathF.Floor(maxU * width - 1e-4f);
            int y0 = (int)MathF.Floor(minV * height + 1e-4f);
            int y1 = (int)MathF.Floor(maxV * height - 1e-4f);
            if (x1 < x0) x0 = x1 = (int)MathF.Floor(centroid.X);
            if (y1 < y0) y0 = y1 = (int)MathF.Floor(centroid.Y);
            if (!wrap)
            {
                x0 = Math.Clamp(x0, 0, width - 1);
                x1 = Math.Clamp(x1, 0, width - 1);
                y0 = Math.Clamp(y0, 0, height - 1);
                y1 = Math.Clamp(y1, 0, height - 1);
            }
            else
            {
                x1 = Math.Min(x1, x0 + width - 1);
                y1 = Math.Min(y1, y0 + height - 1);
            }

            if (BlocksAreAllOpaque(x0, y0, x1, y1))
            {
                float triArea = 0.5f * MathF.Abs((p1.X - p0.X) * (p2.Y - p0.Y) - (p2.X - p0.X) * (p1.Y - p0.Y));
                totalSamples += Math.Max(1L, (long)MathF.Ceiling(triArea));
                continue;
            }

            // Pull vertices microscopically toward the triangle centroid so vertices sitting exactly on a
            // shared atlas island seam (e.g. u = 0.5) sample strictly inside this material's own UV island.
            Vector2 s0 = Vector2.Lerp(p0, centroid, 1e-3f);
            Vector2 s1 = Vector2.Lerp(p1, centroid, 1e-3f);
            Vector2 s2 = Vector2.Lerp(p2, centroid, 1e-3f);
            if (RecordTexel(rgba, (int)MathF.Floor(s0.X), (int)MathF.Floor(s0.Y))
                || RecordTexel(rgba, (int)MathF.Floor(s1.X), (int)MathF.Floor(s1.Y))
                || RecordTexel(rgba, (int)MathF.Floor(s2.X), (int)MathF.Floor(s2.Y))
                || RecordTexel(rgba, (int)MathF.Floor(centroid.X), (int)MathF.Floor(centroid.Y)))
                return new(true, true);

            float signedDoubleArea = (p1.X - p0.X) * (p2.Y - p0.Y) - (p1.Y - p0.Y) * (p2.X - p0.X);
            if (MathF.Abs(signedDoubleArea) <= 1e-5f)
                continue;

            int stride = Math.Max(1, Math.Max(x1 - x0 + 1, y1 - y0 + 1) / MaxRasterAxisSteps);
            float e0dx = p0.Y - p1.Y, e0dy = p1.X - p0.X;
            float e1dx = p1.Y - p2.Y, e1dy = p2.X - p1.X;
            float e2dx = p2.Y - p0.Y, e2dy = p0.X - p2.X;
            float sign = signedDoubleArea > 0f ? 1f : -1f;
            const float edgeEps = -1e-4f;

            for (int ty = y0; ty <= y1; ty += stride)
            {
                float py = ty + 0.5f;
                for (int tx = x0; tx <= x1; tx += stride)
                {
                    float px = tx + 0.5f;
                    float w0 = ((px - p0.X) * e0dx + (py - p0.Y) * e0dy) * sign;
                    if (w0 < edgeEps) continue;
                    float w1 = ((px - p1.X) * e1dx + (py - p1.Y) * e1dy) * sign;
                    if (w1 < edgeEps) continue;
                    float w2 = ((px - p2.X) * e2dx + (py - p2.Y) * e2dy) * sign;
                    if (w2 < edgeEps) continue;

                    if (RecordTexel(rgba, tx, ty))
                        return new(true, true);
                }
            }
        }

        if (totalSamples <= 0)
            return new(whole.HasAnyTransparency, whole.HasPartialAlpha);
        if (midPartialCount > 0)
            return new(true, true);
        if (zeroCount > 0)
            return new(true, false);
        if (nearOpaqueCount > 0 && nearOpaqueCount * 10L > totalSamples)
            return new(true, true);
        return new(false, false);
    }

    private static bool IsFiniteUv(Vector2 uv) => float.IsFinite(uv.X) && float.IsFinite(uv.Y);

    private static int WrapIndex(int value, int size)
    {
        int m = value % size;
        return m < 0 ? m + size : m;
    }

    private static bool HasTranslucentVertexColor(SceneSnapshot scene, SceneMaterial material)
    {
        if (!material.UseVertexColor || scene.VertexColors is not { } vertexColors || material.IndexCount <= 0)
            return false;

        var colors = vertexColors.Vertices;
        var indices = scene.Indices;
        int start = Math.Max(material.StartIndex, 0);
        int end = Math.Min(start + material.IndexCount, indices.Length);
        if (start >= end)
            return false;

        var cache = VertexColorAlphaCache.GetOrCreateValue(vertexColors).GetOrCreateValue(scene.IndexStorageIdentity);
        if (cache.TryGetValue((start, end), out bool cached))
            return cached;

        bool hasPartialAlpha = false;
        for (int i = start; i < end; i++)
        {
            uint vIdx = indices[i];
            if (vIdx < (uint)colors.Length)
            {
                float a = colors[(int)vIdx].W;
                if (!float.IsFinite(a) || a < 0.999f)
                {
                    hasPartialAlpha = true;
                    break;
                }
            }
        }
        cache[(start, end)] = hasPartialAlpha;
        return hasPartialAlpha;
    }

    internal static MaterialSurfaceClassification ClassifyMaterialSurface(
        OriginalFrameScene frame,
        int index,
        MaterialSemanticRole? semanticRole = null)
    {
        var scene = frame.Surface.Snapshot;
        var material = scene.Materials[index];
        var binding = frame.Surface.Materials[index];
        var sampling = frame.Surface.Profile.TextureSampling;

        bool hasDiffuseTex = material.DiffuseTexture >= 0 && material.DiffuseTexture < scene.Textures.Count;
        RegionAlphaResult? diffuseInfo = hasDiffuseTex
            ? ClassifyMaterialTextureAlpha(scene.Textures[material.DiffuseTexture], scene, material, sampling, useAdditionalUv: false)
            : null;

        bool hasSubTextureStream = binding.SphereMode == OriginalSphereMode.SubTexture
            && binding.SphereTexture >= 0
            && binding.SphereTexture < scene.Textures.Count
            && scene.AdditionalUvs is not null;
        bool isSubTexMultiply = hasSubTextureStream && !(binding.SubTextureAdditive && hasDiffuseTex);
        RegionAlphaResult? subTexInfo = isSubTexMultiply
            ? ClassifyMaterialTextureAlpha(scene.Textures[binding.SphereTexture], scene, material, sampling, useAdditionalUv: true)
            : null;

        bool hasPartialVertexColorAlpha = HasTranslucentVertexColor(scene, material);

        float toonAlpha = hasSubTextureStream && hasDiffuseTex
            ? binding.TextureFactors.Toon.Multiply.W + binding.TextureFactors.Toon.Add.W
            : 1f;
        bool hasSubTexToonAlpha = hasSubTextureStream
            && hasDiffuseTex
            && (!float.IsFinite(toonAlpha) || toonAlpha < 0.999f);

        bool hasAlphaTestSource = hasDiffuseTex || isSubTexMultiply || hasPartialVertexColorAlpha || hasSubTexToonAlpha;
        bool hasCutoutThreshold = hasAlphaTestSource && material.AlphaCutoff > 0.01f;

        bool isLinearSampling = sampling is OriginalTextureSampling.LinearClamp or OriginalTextureSampling.LinearWrap;

        bool hasPartialAlpha =
            (diffuseInfo is { } d && (d.HasPartialAlpha || (d.HasAnyTransparency && isLinearSampling)))
            || hasPartialVertexColorAlpha
            || (subTexInfo is { } s && (s.HasPartialAlpha || (s.HasAnyTransparency && isLinearSampling)))
            || hasSubTexToonAlpha;

        bool isTranslucent = !float.IsFinite(material.Diffuse.W)
            || material.Diffuse.W < 0.999f
            || (!hasCutoutThreshold && (semanticRole == MaterialSemanticRole.Translucent || hasPartialAlpha));
        bool isAlphaTest = !isTranslucent && hasCutoutThreshold;
        return new(isTranslucent, isAlphaTest);
    }

    internal static bool IsTranslucentMaterial(OriginalFrameScene frame, int index)
        => ClassifyMaterialSurface(frame, index).IsTranslucent;

    internal static int[]? ComputePluginTextureTableSlots(
        D3D12SurfaceStyleMap? surfaceStyles,
        int pluginBaseSlot,
        out int totalPluginDescriptors)
    {
        if (surfaceStyles is null || !surfaceStyles.HasPluginStyles)
        {
            totalPluginDescriptors = 0;
            return null;
        }
        int dummySlot = pluginBaseSlot;
        int nextSlot = checked(pluginBaseSlot + D3D12PluginResourceLimits.MaxTextureSlots);
        var slots = new int[surfaceStyles.Count];
        for (int i = 0; i < surfaceStyles.Count; i++)
        {
            if (surfaceStyles.GetPluginDraw(i)?.TextureBindings is { Count: > 0 })
            {
                slots[i] = nextSlot;
                nextSlot = checked(nextSlot + D3D12PluginResourceLimits.MaxTextureSlots);
            }
            else
            {
                slots[i] = dummySlot;
            }
        }
        totalPluginDescriptors = nextSlot - pluginBaseSlot;
        return slots;
    }
}
