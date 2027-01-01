// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Reflection;
using Xunit;
using Yukiori.Core;
using Yukiori.Rendering.D3D12;
using Yukiori.Rendering.D3D12.ModernV2;
using Yukiori.Rendering.D3D12.ModernV2.Passes;

namespace Mda.Integration.Tests;

[Trait("Category", "Gpu")]
public sealed class ModernV2GpuOitTests(ITestOutputHelper output)
{
    private static ModernV2GeometryPasses.GpuOitTelemetry ReadTelemetry(D3D12FrameSession session)
    {
        var rendererField = typeof(D3D12FrameSession).GetField("renderer", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var frameRenderer = rendererField.GetValue(session)!;
        var tryGetV2 = frameRenderer.GetType().GetMethod("TryGetModernV2Renderer", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var v2 = (ModernV2Renderer)tryGetV2.Invoke(frameRenderer, null)!;
        return v2.LastGpuOitTelemetry;
    }

    private static OriginalFrameScene BuildCrossingLayersScene(
        int layers,
        FrameAntialiasing aa = FrameAntialiasing.Off,
        int spatialSamples = 1,
        byte borderAlpha = 255)
    {
        var cam = new SceneCamera(new(0, 0, -5f), Vector3.Zero, Vector3.UnitY, 4f, 0.1f, 50f, VerticalFovDegrees: 45f, LeftHanded: true);
        byte[] texBytes = new byte[16 * 16 * 4];
        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++)
            {
                bool inner = x >= 4 && x < 12 && y >= 4 && y < 12;
                int p = (y * 16 + x) * 4;
                texBytes[p + 0] = 255;
                texBytes[p + 1] = 255;
                texBytes[p + 2] = 255;
                texBytes[p + 3] = inner ? (byte)255 : borderAlpha;
            }
        var tex = new SceneTexture("layer", 16, 16, texBytes);
        var white = new SceneTexture("white", 1, 1, [255, 255, 255, 255]);

        var verts = new List<SceneVertex>();
        var indices = new List<uint>();
        var materials = new List<SceneMaterial>();
        var bindings = new List<OriginalStyleMaterialBinding>();
        var flags = new List<OriginalFrameMaterialFlags>();

        void AddQuad(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Vector4 diffuse, bool translucent, int texIdx)
        {
            uint s = (uint)verts.Count;
            verts.Add(new(p0, -Vector3.UnitZ, new(0, 1)));
            verts.Add(new(p1, -Vector3.UnitZ, new(1, 1)));
            verts.Add(new(p2, -Vector3.UnitZ, new(1, 0)));
            verts.Add(new(p3, -Vector3.UnitZ, new(0, 0)));
            int start = indices.Count;
            indices.AddRange([s, s + 2, s + 1, s, s + 3, s + 2]);
            materials.Add(new($"m{materials.Count}", start, 6, diffuse, Vector3.Zero, Vector3.Zero, 8f, DiffuseTexture: texIdx));
            bindings.Add(new(new(diffuse.X, diffuse.Y, diffuse.Z), DoubleSided: true));
            flags.Add(new(false, false, false) { SemanticRole = translucent ? MaterialSemanticRole.Translucent : MaterialSemanticRole.Stage });
        }

        // Opaque backdrop
        AddQuad(new(-3, -3, 3), new(3, -3, 3), new(3, 3, 3), new(-3, 3, 3), new(0.18f, 0.22f, 0.28f, 1f), false, 1);

        for (int i = 0; i < layers; i++)
        {
            float t = (float)i / Math.Max(1, layers - 1);
            float zLeft = (i % 2 == 0) ? -1.0f + t * 2.0f : 1.0f - t * 2.0f;
            float zRight = (i % 2 == 0) ? 1.0f - t * 2.0f : -1.0f + t * 2.0f;
            float r = 0.15f + 0.85f * ((i * 37 % 100) / 100f);
            float g = 0.15f + 0.85f * ((i * 73 % 100) / 100f);
            float b = 0.15f + 0.85f * ((i * 19 % 100) / 100f);
            float a = layers > 32 ? 0.08f : (0.20f + 0.14f * (i % 3));
            AddQuad(new(-2.0f, -2.0f, zLeft), new(2.0f, -2.0f, zRight), new(2.0f, 2.0f, zRight), new(-2.0f, 2.0f, zLeft),
                new(r, g, b, a), true, 0);
        }

        var snap = new SceneSnapshot(verts.ToArray(), indices.ToArray(), materials.ToArray(), [tex, white],
            Matrix4x4.Identity, cam, Vector3.Normalize(new(0.2f, 0.8f, -0.5f)));
        var opts = new OriginalFrameOptions(OriginalAlphaBlendMode.Normal, true, false,
            BackgroundColor: new(0.05f, 0.06f, 0.08f, 1f), Antialiasing: aa, SpatialSamples: spatialSamples,
            PipelineMode: RenderPipelineMode.ModernV2)
        {
            ModernV2 = new(ModernV2ToneMappingMode.GtUchimura,
                Shadow: new(EnableSceneCsm: false, EnablePerCharacterShadow: false, EnableContactShadow: false),
                Features: new(EnableSemanticMaskedSsao: false, EnableSemanticMaskedDepthRim: false)),
        };
        return new OriginalFrameScene(new(snap, bindings.ToArray()), null, null, opts, flags.ToArray());
    }

    [Theory]
    [InlineData(FrameAntialiasing.Off)]
    [InlineData(FrameAntialiasing.Msaa4X)]
    public void OverflowPredicated2x2AndCaptureRetryMatchUnconstrainedPixelsExactly(FrameAntialiasing aa)
    {
        const int W = 128, H = 128;
        int samples = OriginalFrameMath.MsaaSampleCount(aa);
        var scene = BuildCrossingLayersScene(layers: 10, aa: aa);

        byte[] referenceRgba;
        uint actualFragments;
        using (var refSession = new D3D12FrameSession())
        {
            var refFrame = refSession.Capture(scene, W, H);
            Assert.Empty(refSession.LastDebugMessages);
            referenceRgba = refFrame.Rgba;
            var tele = ReadTelemetry(refSession);
            actualFragments = tele.MaxPrimaryFragments;
            Assert.True(actualFragments > 0);
            Assert.Equal(0u, tele.PrimaryOverflows);
            Assert.Equal(0u, tele.FallbackOverflows);
            output.WriteLine($"[{aa}] Unconstrained: frags={actualFragments} buf={tele.BufferBytes}");
        }

        // 1. Force buffer capacity to ~40% of actualFragments -> primary overflows, GPU-predicated 2x2 fallback succeeds on Frame 0!
        long headFull = 4L + 4L * W * H * samples;
        int capFor2x2 = checked((int)(headFull + (long)(actualFragments * 0.42) * ModernV2GeometryPasses.GpuOitNodeBytes));
        try
        {
            ModernV2GeometryPasses.TestMaxOitBufferBytesOverride = capFor2x2;
            using var predSession = new D3D12FrameSession();
            var predFrame = predSession.Capture(scene, W, H);
            Assert.Empty(predSession.LastDebugMessages);
            var tele = ReadTelemetry(predSession);
            output.WriteLine($"[{aa}] Predicated2x2: cap={capFor2x2} tele={tele}");
            Assert.True(tele.PrimaryOverflows > 0u, $"Expected primary overflow under cap={capFor2x2}: {tele}");
            Assert.Equal(0u, tele.FallbackOverflows);
            Assert.True(tele.MaxFallbackFragments > 0u);
            Assert.Equal(referenceRgba, predFrame.Rgba);
        }
        finally
        {
            ModernV2GeometryPasses.TestMaxOitBufferBytesOverride = null;
        }

        // 2. Force buffer capacity to ~12% of actualFragments -> EVEN predicated 2x2 overflows, triggering exact Capture multi-tile retry!
        long headQuarter = 4L + 4L * (W / 2) * (H / 2) * samples;
        int capForRetry = checked((int)Math.Max(headQuarter * 2 + 4096, headQuarter + (long)(actualFragments * 0.10) * ModernV2GeometryPasses.GpuOitNodeBytes));
        try
        {
            ModernV2GeometryPasses.TestMaxOitBufferBytesOverride = capForRetry;
            using var retrySession = new D3D12FrameSession();
            var retryFrame = retrySession.Capture(scene, W, H);
            Assert.Empty(retrySession.LastDebugMessages);
            var tele = ReadTelemetry(retrySession);
            output.WriteLine($"[{aa}] CaptureMultiTileRetry: cap={capForRetry} tele={tele}");
            Assert.Equal(0u, tele.FallbackOverflows);
            Assert.True(tele.TileCols * tele.TileRows > 1, $"Expected multi-tile escalation under cap={capForRetry}: {tele}");
            Assert.Equal(referenceRgba, retryFrame.Rgba);
        }
        finally
        {
            ModernV2GeometryPasses.TestMaxOitBufferBytesOverride = null;
        }
    }

    [Theory]
    [InlineData(10, 96 * 1024)]
    [InlineData(257, 3 * 1024 * 1024)]
    public void FirstPreviewRecoversOverflowBeforeReturningGpuOutput(int layers, int budget)
    {
        var scene = BuildCrossingLayersScene(layers);
        using var reference = new D3D12FrameSession();
        var expected = reference.Capture(scene, 64, 64);
        try
        {
            ModernV2GeometryPasses.TestMaxOitBufferBytesOverride = budget;
            using var session = new D3D12FrameSession();
            using var preview = session.Render(scene, 64, 64);
            Assert.True(preview.Statistics.SubmissionCount > 1);
            var actual = ChunkedSceneUploadTests.ReadOutput(session.Runtime, preview);
            Assert.Equal(expected.Rgba, actual);
            var stats = ReadTelemetry(session);
            Assert.True(stats.TileCols * stats.TileRows > 1);
            Assert.Equal(0u, stats.FallbackOverflows);
        }
        finally { ModernV2GeometryPasses.TestMaxOitBufferBytesOverride = null; }
    }

    [Fact]
    public void StyledPathTracingCaptureRetriesWithoutAccumulatingTwice()
    {
        var source = BuildCrossingLayersScene(10);
        var scene = new OriginalFrameScene(source.Surface, options: source.Options! with
        {
            PipelineMode = RenderPipelineMode.PathTracing,
            PathTracing = new(PathTracingShadingMode.PhysicalWithStyledCharacters, SamplesPerFrame: 1, MaxBounces: 1,
                ProgressiveAccumulation: true, Denoiser: RayGiDenoiser.Off, UseHardwareRayTracing: false),
        }, materials: source.Materials);
        using var reference = new D3D12FrameSession();
        var expected = reference.Capture(scene, 64, 64);
        try
        {
            ModernV2GeometryPasses.TestMaxOitBufferBytesOverride = 96 * 1024;
            using var session = new D3D12FrameSession();
            var actual = session.Capture(scene, 64, 64);
            Assert.Equal(expected.Rgba, actual.Rgba);
            Assert.True(ReadTelemetry(session).TileCols > 1);
            Assert.Equal(1, session.PathTracingStatistics!.AccumulatedFrames);
        }
        finally { ModernV2GeometryPasses.TestMaxOitBufferBytesOverride = null; }
    }

    [Fact]
    public void OverflowRetryCommitsTemporalGiOncePerLogicalFrame()
    {
        var scene = BuildCrossingLayersScene(10);
        var gi = new RayGiOptions(LightingMode.SoftwareRayTracing, Strength: 1, SamplesPerPixel: 4, Seed: 17,
            MaxRayDistance: 50, RayEpsilon: .001f, DirectionalIrradiance: new(3),
            Composition: RayGiComposition.ToonPalette, Denoiser: RayGiDenoiser.TemporalSpatial);
        try
        {
            ModernV2GeometryPasses.TestMaxOitBufferBytesOverride = 96 * 1024;
            using var session = new D3D12FrameSession();
            session.Capture(scene, 64, 64, gi);
            Assert.True(ReadTelemetry(session).TileCols > 1);
            Assert.Equal(1UL, session.RayGiStatistics!.TemporalHistoryFrames);
            session.Capture(scene, 64, 64, gi);
            Assert.Equal(2UL, session.RayGiStatistics!.TemporalHistoryFrames);
        }
        finally { ModernV2GeometryPasses.TestMaxOitBufferBytesOverride = null; }
    }

    [Fact]
    public void LastRetryStillPublishesACompleteCapture()
    {
        var scene = BuildCrossingLayersScene(200);
        using var reference = new D3D12FrameSession();
        var expected = reference.Capture(scene, 128, 128);
        try
        {
            ModernV2GeometryPasses.TestMaxOitBufferBytesOverride = 64 * 1024;
            using var session = new D3D12FrameSession();
            var actual = session.Capture(scene, 128, 128);
            Assert.Equal(expected.Rgba, actual.Rgba);
            Assert.Equal(0u, ReadTelemetry(session).FallbackOverflows);
        }
        finally { ModernV2GeometryPasses.TestMaxOitBufferBytesOverride = null; }
    }

    [Fact]
    public void ExhaustedOverflowDoesNotPublishPartialCapture()
    {
        // Even the last 4x4 tiles need 4096 nodes at the center, beyond 64 KiB.
        var scene = BuildCrossingLayersScene(256);
        var destination = new byte[128 * 128 * 4];
        try
        {
            ModernV2GeometryPasses.TestMaxOitBufferBytesOverride = 64 * 1024;
            using var session = new D3D12FrameSession();
            var error = Assert.Throws<InvalidOperationException>(() => session.CaptureInto(destination, scene, 128, 128));
            Assert.Contains("OIT", error.Message);
            Assert.True(ReadTelemetry(session).FallbackOverflows > 0);
            Assert.Equal(new byte[destination.Length], destination);
        }
        finally { ModernV2GeometryPasses.TestMaxOitBufferBytesOverride = null; }
    }

    [Fact]
    public void DeepLayerStackBeyond64PreservesExactOrderingAndZeroDroppedLayers()
    {
        const int W = 96, H = 96;
        // 80 crossing layers exceed the 64-layer LDS fast sort, exercising exact unbounded merge sort fallback!
        var scene = BuildCrossingLayersScene(layers: 80);
        using var session = new D3D12FrameSession();
        var frame = session.Capture(scene, W, H);
        Assert.Empty(session.LastDebugMessages);
        var tele = ReadTelemetry(session);
        output.WriteLine($"Deep80: tele={tele}");
        Assert.Equal(0u, tele.PrimaryOverflows);
        Assert.Equal(0u, tele.FallbackOverflows);
        Assert.True(tele.MaxPrimaryFragments > 400_000u, $"Expected 80 layers across center pixels, got {tele.MaxPrimaryFragments}");

        // Compare left vs right side of center row: crossing layers reverse front-to-back order across X.
        int leftOff = (H / 2 * W + W / 3) * 4;
        int rightOff = (H / 2 * W + (2 * W) / 3) * 4;
        var leftRgb = (frame.Rgba[leftOff], frame.Rgba[leftOff + 1], frame.Rgba[leftOff + 2]);
        var rightRgb = (frame.Rgba[rightOff], frame.Rgba[rightOff + 1], frame.Rgba[rightOff + 2]);
        Assert.NotEqual(leftRgb, rightRgb);
    }

    [Fact]
    public void ZeroAlphaTexelsSkipOitNodesWithoutAlteringColor()
    {
        const int W = 128, H = 128;
        var fullAlphaScene = BuildCrossingLayersScene(layers: 6, borderAlpha: 255);
        var cutoutScene = BuildCrossingLayersScene(layers: 6, borderAlpha: 0);

        using var session = new D3D12FrameSession();
        var fullImg = session.Capture(fullAlphaScene, W, H);
        uint fullFrags = ReadTelemetry(session).MaxPrimaryFragments;
        var cutImg = session.Capture(cutoutScene, W, H);
        uint cutFrags = ReadTelemetry(session).MaxPrimaryFragments;
        output.WriteLine($"FullAlpha frags={fullFrags}, BorderAlphaZero frags={cutFrags}");

        // Inner 8x8 of 16x16 texture is 25% of quad area; skipping alpha==0 border must cut fragments by >50%!
        Assert.True(cutFrags < fullFrags / 2, $"Expected alpha==0 skipping to cut node count by >50% (full={fullFrags}, cut={cutFrags}).");

        // Center pixel (inside inner 8x8) must match identically between fullAlpha and cutout!
        int center = (H / 2 * W + W / 2) * 4;
        Assert.Equal(fullImg.Rgba[center + 0], cutImg.Rgba[center + 0]);
        Assert.Equal(fullImg.Rgba[center + 1], cutImg.Rgba[center + 1]);
        Assert.Equal(fullImg.Rgba[center + 2], cutImg.Rgba[center + 2]);
    }

    [Fact]
    public void DenseDeferredSdefSceneWithBehindCameraTrianglesUsesSingleGpuPassWithoutCpuMaterialization()
    {
        const int W = 640, H = 360;
        var rng = new Random(12345);
        var white = new SceneTexture("white", 1, 1, [255, 255, 255, 255]);
        const int matCount = 24;
        const int totalTris = 24_000;
        var verts = new SceneVertex[totalTris * 3];
        var indices = new uint[totalTris * 3];
        var mats = new SceneMaterial[matCount];
        var bindings = new OriginalStyleMaterialBinding[matCount];
        var flags = new OriginalFrameMaterialFlags[matCount];

        for (int t = 0; t < totalTris; t++)
        {
            bool behind = t < 6_000;
            Vector3 c = behind
                ? new((float)(rng.NextDouble() - 0.5) * 16f, (float)rng.NextDouble() * 10f, -22.5f + (float)rng.NextDouble() * 1.5f)
                : new((float)(rng.NextDouble() - 0.5) * 8f, (float)rng.NextDouble() * 10f, (float)(rng.NextDouble() - 0.5) * 6f);
            uint v0 = (uint)(t * 3);
            verts[v0 + 0] = new(c, -Vector3.UnitZ, new(0, 0));
            verts[v0 + 1] = new(c + new Vector3(0.3f, 0.05f, 0.1f), -Vector3.UnitZ, new(1, 0));
            verts[v0 + 2] = new(c + new Vector3(0.05f, 0.3f, -0.1f), -Vector3.UnitZ, new(0, 1));
            indices[t * 3 + 0] = v0;
            indices[t * 3 + 1] = v0 + 1;
            indices[t * 3 + 2] = v0 + 2;
        }
        int perMat = totalTris / matCount;
        for (int m = 0; m < matCount; m++)
        {
            mats[m] = new($"trans_{m}", m * perMat * 3, perMat * 3, new(0.8f, 0.5f, 0.6f, 0.4f), Vector3.Zero, Vector3.Zero, 8f, DiffuseTexture: 0);
            bindings[m] = new(Vector3.One, DoubleSided: true);
            flags[m] = new(false, false, false) { SemanticRole = MaterialSemanticRole.Translucent };
        }
        var skinBindings = Enumerable.Range(0, verts.Length)
            .Select(_ => new SceneSkinBinding(SceneSkinKind.Sdef, 0, 1, -1, -1, new(0.5f, 0.5f, 0, 0))).ToArray();
        var sdef = verts.Select(v => new SceneSdefBinding(v.Position, v.Position, v.Position)).ToArray();
        var skinModel = new SceneSkinningModel(verts, skinBindings, sdef, boneCount: 2);
        var cam = new SceneCamera(new(0, 5f, -22f), new(0, 5f, 0), Vector3.UnitY, 8f, 0.1f, 500f, VerticalFovDegrees: 35f, LeftHanded: true);
        var deform = new SceneDeformation(skinModel, [Matrix4x4.Identity, Matrix4x4.Identity],
            [Quaternion.Identity, Quaternion.Identity], [], [], null,
            () => throw new InvalidOperationException("GPU-driven OIT must never materialize deferred vertices on CPU."));
        var snap = new SceneSnapshot(verts, indices, mats, [white], Matrix4x4.Identity, cam, -Vector3.UnitZ)
            .WithDeferredDeformation(deform);
        var opts = new OriginalFrameOptions(OriginalAlphaBlendMode.Normal, true, false,
            CameraOverride: cam, PipelineMode: RenderPipelineMode.ModernV2)
        {
            ModernV2 = new(ModernV2ToneMappingMode.GtUchimura,
                Shadow: new(EnableSceneCsm: false, EnablePerCharacterShadow: false, EnableContactShadow: false),
                Features: new(EnableSemanticMaskedSsao: false, EnableSemanticMaskedDepthRim: false)),
        };
        var frame = new OriginalFrameScene(new(snap, bindings), null, null, opts, flags);

        using var session = new D3D12FrameSession();
        var img = session.Capture(frame, W, H);
        Assert.Empty(session.LastDebugMessages);
        Assert.False(snap.IsDeferredDeformationMaterialized);
        var tele = ReadTelemetry(session);
        output.WriteLine($"DeferredSdef: tele={tele} sceneDraws={session.Statistics!.SceneDrawCalls}");
        Assert.Equal(1, tele.TileCols);
        Assert.Equal(1, tele.TileRows);
        Assert.Equal(0u, tele.PrimaryOverflows);
        Assert.Equal(0u, tele.FallbackOverflows);
        Assert.Equal(matCount, session.Statistics.SceneDrawCalls);
        Assert.Contains(img.Rgba, b => b > 30);
    }

    [Fact]
    public void Ssaa4xWithCrossingTranslucentLayersRendersExactWithoutOverflow()
    {
        const int W = 128, H = 128;
        var scene = BuildCrossingLayersScene(layers: 8, aa: FrameAntialiasing.Off, spatialSamples: 4);
        using var session = new D3D12FrameSession();
        var img1 = session.Capture(scene, W, H);
        Assert.Empty(session.LastDebugMessages);
        var tele1 = ReadTelemetry(session);
        var img = session.Capture(scene, W, H);
        Assert.Empty(session.LastDebugMessages);
        var tele = ReadTelemetry(session);
        output.WriteLine($"SSAA4x: frame1={tele1} frame2={tele}");
        Assert.Equal(4, session.Statistics!.SpatialSamples);
        Assert.Equal(0u, tele1.PrimaryOverflows);
        Assert.Equal(0u, tele1.FallbackOverflows);
        Assert.True(tele1.MaxPrimaryFragments > 0u);
        Assert.Equal(0u, tele.PrimaryOverflows);
        Assert.Equal(0u, tele.FallbackOverflows);
        Assert.Equal(tele1.MaxPrimaryFragments, tele.MaxPrimaryFragments);
        Assert.Equal(img1.Rgba, img.Rgba);
        int leftOff = (H / 2 * W + W / 3) * 4;
        int rightOff = (H / 2 * W + (2 * W) / 3) * 4;
        Assert.NotEqual(
            (img.Rgba[leftOff], img.Rgba[leftOff + 1], img.Rgba[leftOff + 2]),
            (img.Rgba[rightOff], img.Rgba[rightOff + 1], img.Rgba[rightOff + 2]));
    }

    [Fact]
    public void SingleLargeDeferredTranslucentMaterialUsesGpuOitWithoutCpuSort()
    {
        const int W = 128, H = 128;
        const int triCount = 1500;
        var white = new SceneTexture("white", 1, 1, [255, 255, 255, 255]);
        var verts = new SceneVertex[triCount * 3];
        var indices = new uint[triCount * 3];
        var skinBindings = new SceneSkinBinding[verts.Length];
        var sdef = new SceneSdefBinding[verts.Length];
        for (int t = 0; t < triCount; t++)
        {
            float z = -3f + (t % 30) * 0.25f;
            float cx = ((t / 30) % 10 - 4.5f) * 0.6f;
            float cy = 5f + ((t / 300) - 2f) * 0.6f;
            int v = t * 3;
            verts[v] = new(new(cx - 0.5f, cy - 0.5f, z), -Vector3.UnitZ, new(0, 1));
            verts[v + 1] = new(new(cx + 0.5f, cy - 0.5f, z), -Vector3.UnitZ, new(1, 1));
            verts[v + 2] = new(new(cx, cy + 0.5f, z), -Vector3.UnitZ, new(0.5f, 0));
            for (int k = 0; k < 3; k++)
            {
                indices[v + k] = (uint)(v + k);
                skinBindings[v + k] = new(SceneSkinKind.Sdef, 0, 1, -1, -1, new(0.5f, 0.5f, 0f, 0f));
                sdef[v + k] = new(verts[v + k].Position, verts[v + k].Position, verts[v + k].Position);
            }
        }
        SceneMaterial[] mats = [new("SingleLargeDress", 0, indices.Length, new(0.4f, 0.7f, 0.95f, 0.35f), Vector3.Zero, Vector3.Zero, 8f, DiffuseTexture: 0)];
        OriginalStyleMaterialBinding[] bindings = [new(new(0.25f), DoubleSided: true)];
        OriginalFrameMaterialFlags[] flags = [new(false, false, false) { SemanticRole = MaterialSemanticRole.Translucent }];

        var skinModel = new SceneSkinningModel(verts, skinBindings, sdef, boneCount: 2);
        var cam = new SceneCamera(new(0, 5f, -18f), new(0, 5f, 0), Vector3.UnitY, 8f, 0.1f, 200f, VerticalFovDegrees: 35f, LeftHanded: true);
        var deform = new SceneDeformation(skinModel, [Matrix4x4.Identity, Matrix4x4.Identity],
            [Quaternion.Identity, Quaternion.Identity], [], [], null,
            () => throw new InvalidOperationException("Single large deferred translucent material must not materialize on CPU."));
        var snap = new SceneSnapshot(verts, indices, mats, [white], Matrix4x4.Identity, cam, -Vector3.UnitZ)
            .WithDeferredDeformation(deform);
        var opts = new OriginalFrameOptions(OriginalAlphaBlendMode.Normal, true, false,
            CameraOverride: cam, PipelineMode: RenderPipelineMode.ModernV2)
        {
            ModernV2 = new(ModernV2ToneMappingMode.GtUchimura,
                Shadow: new(EnableSceneCsm: false, EnablePerCharacterShadow: false, EnableContactShadow: false),
                Features: new(EnableSemanticMaskedSsao: false, EnableSemanticMaskedDepthRim: false)),
        };
        var frame = new OriginalFrameScene(new(snap, bindings), null, null, opts, flags);

        using var session = new D3D12FrameSession();
        var img = session.Capture(frame, W, H);
        Assert.Empty(session.LastDebugMessages);
        Assert.False(snap.IsDeferredDeformationMaterialized);
        var tele = ReadTelemetry(session);
        output.WriteLine($"SingleLargeDeferred: tele={tele}");
        Assert.Equal(1, tele.TileCols);
        Assert.Equal(1, tele.TileRows);
        Assert.Equal(0u, tele.PrimaryOverflows);
        Assert.Equal(0u, tele.FallbackOverflows);
        Assert.True(tele.MaxPrimaryFragments > 0u);
        Assert.Contains(img.Rgba, b => b > 30);
    }
}
