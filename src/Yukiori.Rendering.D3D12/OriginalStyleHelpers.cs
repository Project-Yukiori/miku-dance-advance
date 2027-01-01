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
    // Solid opaque cloth on shared BC3/PNG atlases often has tiny 230..254 edge/compression alpha
    // quantization with zero transparent holes and >=90% pure 255 pixels. Treat only genuine
    // mid-alpha (< 230) or >10% near-opaque coverage as translucent, while preserving uniform
    // subtle-glass textures (e.g. all-240 alpha) and binary 0/255 cutouts.
    private const byte NearOpaqueAlphaThreshold = 230;
    private const int BlockShift = 4;
    private const int BlockSize = 1 << BlockShift;

    private sealed record TextureAlphaInfo(bool HasAnyTransparency, bool HasPartialAlpha, int BlocksX, bool[] NonOpaqueBlocks);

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
            var rgba = t.Rgba;
            int blocksX = (width + BlockSize - 1) >> BlockShift;
            bool[]? blocks = null;
            bool partial = false;
            for (int y = 0; y < height; y++)
            {
                int rowBlockOffset = (y >> BlockShift) * blocksX;
                int rowAlphaOffset = y * width * 4 + 3;
                for (int x = 0; x < width; x++)
                {
                    byte a = rgba[rowAlphaOffset + x * 4];
                    if (a == 255) continue;
                    partial |= a != 0;
                    blocks ??= new bool[blocksX * ((height + BlockSize - 1) >> BlockShift)];
                    blocks[rowBlockOffset + (x >> BlockShift)] = true;
                }
            }
            return new(blocks is not null, partial, blocksX, blocks ?? []);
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
        bool wrap = sampling is OriginalTextureSampling.PointWrap or OriginalTextureSampling.LinearWrap;
        int vertexCount = scene.VertexCount;

        long totalSamples = 0;
        long zeroCount = 0;
        long nearOpaqueCount = 0;

        bool RecordAlpha(byte alpha, int count)
        {
            if (alpha == 0) zeroCount += count;
            else if (alpha < NearOpaqueAlphaThreshold) return true;
            else if (alpha < 255) nearOpaqueCount += count;
            return false;
        }

        bool RecordPoint(ReadOnlySpan<byte> pixels, Vector2 point)
        {
            totalSamples++;
            int x = (int)MathF.Floor(point.X);
            int y = (int)MathF.Floor(point.Y);
            int ax = wrap ? WrapIndex(x, width) : Math.Clamp(x, 0, width - 1);
            int ay = wrap ? WrapIndex(y, height) : Math.Clamp(y, 0, height - 1);
            return RecordAlpha(pixels[(ay * width + ax) * 4 + 3], 1);
        }

        // Only wrap after clipping to the triangle. Repeated periods within a row see
        // the same texels, but still contribute their full weight to near-opaque coverage.
        bool RecordRow(ReadOnlySpan<byte> pixels, int y, int startX, int endX)
        {
            int ay = wrap ? WrapIndex(y, height) : y;
            int x = wrap ? WrapIndex(startX, width) : startX;
            int length = endX - startX + 1;
            totalSamples += length;
            int unique = Math.Min(length, width);
            int repeats = Math.DivRem(length, width, out int remainder);
            int rowBlockOffset = (ay >> BlockShift) * whole.BlocksX;
            for (int i = 0; i < unique;)
            {
                int next = Math.Min(width, ((x >> BlockShift) + 1) << BlockShift);
                int count = Math.Min(next - x, unique - i);
                if (whole.NonOpaqueBlocks[rowBlockOffset + (x >> BlockShift)])
                {
                    for (int j = 0; j < count; j++)
                    {
                        int weight = repeats + (i + j < remainder ? 1 : 0);
                        if (RecordAlpha(pixels[(ay * width + x + j) * 4 + 3], weight))
                            return true;
                    }
                }
                i += count;
                x = next == width ? 0 : next;
            }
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

            if (wrap)
            {
                Vector2 min = Vector2.Min(uv0, Vector2.Min(uv1, uv2));
                Vector2 origin = new(MathF.Floor(min.X), MathF.Floor(min.Y));
                uv0 -= origin;
                uv1 -= origin;
                uv2 -= origin;
            }

            Vector2 scale = new(width, height);
            Vector2 p0 = uv0 * scale;
            Vector2 p1 = uv1 * scale;
            Vector2 p2 = uv2 * scale;
            // Beyond this magnitude float UVs no longer resolve half-texel centers.
            // Avoid overflowing raster bounds on malformed or extreme tiling.
            const int MaxCenterCoordinate = 1 << 23;
            Vector2 max = Vector2.Max(Vector2.Abs(p0), Vector2.Max(Vector2.Abs(p1), Vector2.Abs(p2)));
            if (max.X >= MaxCenterCoordinate || max.Y >= MaxCenterCoordinate)
                return new(whole.HasAnyTransparency, whole.HasPartialAlpha);

            // Preserve subpixel and degenerate islands without sampling across a shared seam.
            Vector2 centroid = (p0 + p1 + p2) * (1f / 3f);
            if (RecordPoint(rgba, Vector2.Lerp(p0, centroid, 1e-3f))
                || RecordPoint(rgba, Vector2.Lerp(p1, centroid, 1e-3f))
                || RecordPoint(rgba, Vector2.Lerp(p2, centroid, 1e-3f))
                || RecordPoint(rgba, centroid))
                return new(true, true);

            // Intersect each row of texel centers with both sides of the triangle.
            // Sorting by Y makes the long edge common to the upper and lower halves.
            if (p0.Y > p1.Y) (p0, p1) = (p1, p0);
            if (p1.Y > p2.Y) (p1, p2) = (p2, p1);
            if (p0.Y > p1.Y) (p0, p1) = (p1, p0);
            float area = (p1.X - p0.X) * (p2.Y - p0.Y) - (p1.Y - p0.Y) * (p2.X - p0.X);
            if (MathF.Abs(area) <= 1e-5f)
                continue;

            int first = (int)MathF.Ceiling(p0.Y - 0.5f);
            int last = (int)MathF.Floor(p2.Y - 0.5f);
            if (!wrap)
            {
                first = Math.Clamp(first, 0, height - 1);
                last = Math.Clamp(last, 0, height - 1);
            }
            for (int y = first; y <= last; y++)
            {
                var (left, right) = CoveredColumns(p0, p1, p2, y, width, height, wrap);
                if (left <= right && RecordRow(rgba, y, left, right))
                    return new(true, true);
            }
        }

        if (totalSamples <= 0)
            return new(whole.HasAnyTransparency, whole.HasPartialAlpha);
        if (zeroCount > 0)
            return new(true, false);
        if (nearOpaqueCount > 0 && nearOpaqueCount * 10L > totalSamples)
            return new(true, true);
        return new(false, false);
    }

    private static (int Left, int Right) CoveredColumns(
        Vector2 p0, Vector2 p1, Vector2 p2, int y, int width, int height, bool wrap)
    {
        double center = Math.Clamp(y + 0.5, p0.Y, p2.Y);
        double a = EdgeX(p0, p2, center);
        double b = center < p1.Y || p1.Y == p2.Y
            ? EdgeX(p0, p1, center)
            : EdgeX(p1, p2, center);
        double minX = Math.Min(a, b);
        double maxX = Math.Max(a, b);
        // Clamp acts on interpolated coordinates. The first and last rows
        // also receive the projection of the triangle beyond their centers.
        if (!wrap && (y == 0 || y == height - 1))
        {
            IncludeClampedVertex(p0);
            IncludeClampedVertex(p1);
            IncludeClampedVertex(p2);

            void IncludeClampedVertex(Vector2 p)
            {
                if ((y == 0 && p.Y <= center) || (y == height - 1 && p.Y >= center))
                {
                    minX = Math.Min(minX, p.X);
                    maxX = Math.Max(maxX, p.X);
                }
            }
        }
        int left = (int)Math.Ceiling(minX - 0.5);
        int right = (int)Math.Floor(maxX - 0.5);
        if (!wrap)
        {
            left = Math.Clamp(left, 0, width - 1);
            right = Math.Clamp(right, 0, width - 1);
        }
        return (left, right);
    }

    private static double EdgeX(Vector2 a, Vector2 b, double y)
        => a.X + (y - a.Y) * ((double)b.X - a.X) / ((double)b.Y - a.Y);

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
