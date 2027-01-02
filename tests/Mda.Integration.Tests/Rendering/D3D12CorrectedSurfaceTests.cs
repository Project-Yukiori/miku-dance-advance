// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Xunit;
using Yukiori.Core;
using Yukiori.Rendering.D3D12;

namespace Mda.Integration.Tests;

[Trait("Category", "Gpu")]
public sealed class D3D12CorrectedSurfaceTests
{
    [Theory]
    [InlineData("surface")]
    [InlineData("caster")]
    [InlineData("ground")]
    public void CorrectedContourAndProjectedShadowsFollowTheSameRange(string pass)
    {
        var source = pass == "ground"
            ? D3D12OriginalFrameTests.Ground(true)
            : D3D12OriginalFrameTests.Shadow(true);
        var flags = source.Materials.ToArray();
        if (pass == "surface")
        {
            flags[0] = new(false, false, false, SurfaceEnabled: false);
            flags[1] = new(false, false, false);
        }
        if (pass == "ground") flags[0] = flags[0] with { CastGroundShadow = false };
        var frame = new OriginalFrameScene(source.Surface, source.Outline, source.OutlineOptions, source.Options, flags);
        var mesh = frame.Surface.Snapshot;
        var raw = Bind(mesh.Vertices[4..]);
        var world = Matrix4x4.CreateScale(.875f, 1, 1) * Matrix4x4.CreateTranslation(.125f, 0, 0);
        using var session = new D3D12FrameSession();
        byte[] Render(float shift)
        {
            // Move one edge of the second quad. Neither the palette nor the first quad changes.
            var vertices = mesh.Vertices.ToArray();
            foreach (int i in new[] { 4, 7 })
                vertices[i] = vertices[i] with { Position = vertices[i].Position + shift * Vector3.UnitX };
            var pose = shift == 0 ? raw : Replace(raw, vertices.AsSpan(4), [0, 3]);
            var deferred = mesh.WithDeferredRanges([new(4, pose, world)]);
            for (int i = 4; i < vertices.Length; i++)
                vertices[i] = vertices[i] with { Position = Vector3.Transform(vertices[i].Position, world) };
            var bounds = ModernDirectionalShadowProjection.ComputeFullSceneWorldBounds(deferred);
            Assert.True(bounds.Min.X <= vertices[4].Position.X);
            return Compare(session, frame, mesh.WithDeformedVertices(vertices), deferred);
        }

        var off = Render(0);
        var contact = Render(.75f);
        Assert.NotEqual(off, contact);
        Assert.NotEqual(contact, Render(.375f));
        Assert.Equal(off, Render(0));
        Assert.Equal(contact, Render(.75f));
        Assert.NotEqual(off, Render(-.5f));
    }

    [Fact]
    public void ClosedOutlineTracksMovingEdgesAndRevertsWithTheSurface()
    {
        var box = D3D12OriginalOutlineTests.Box();
        var source = new OriginalFrameScene(box.Surface, box.Outline, box.OutlineOptions,
            D3D12OriginalFrameTests.Options());
        var mesh = box.Surface.Snapshot;
        var raw = Bind(mesh.Vertices);
        using var session = new D3D12FrameSession();
        byte[] Render(float shift, bool outline)
        {
            var vertices = mesh.Vertices.ToArray();
            int[] edge = [1, 2, 5, 6];
            foreach (int i in edge)
                vertices[i] = vertices[i] with { Position = vertices[i].Position + shift * Vector3.UnitX };
            var pose = shift == 0 ? raw : Replace(raw, vertices, edge);
            var frame = outline ? source : new OriginalFrameScene(source.Surface, options: source.Options);
            return Compare(session, frame, mesh.WithDeformedVertices(vertices), mesh.WithDeferredDeformation(pose));
        }

        var off = Render(0, true);
        var moved = Render(.5f, true);
        var plain = Render(.5f, false);
        Assert.NotEqual(off, moved);
        Assert.NotEqual(plain, moved);
        // The right-handed camera projects positive model X toward screen left.
        int LeftEdge(byte[] image, byte[] surface) => Enumerable.Range(0, 257).First(x =>
            !image.AsSpan((95 * 257 + x) * 4, 4).SequenceEqual(surface.AsSpan((95 * 257 + x) * 4, 4)));
        Assert.True(LeftEdge(moved, plain) < LeftEdge(off, Render(0, false)));
        Assert.Equal(off, Render(0, true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TranslucentLayersExchangeDepthAndRestoreTheirOriginalOrder(bool singleMaterial)
    {
        var source = D3D12OriginalFrameTests.Alpha(false, 0, .25f);
        var mesh = source.Surface.Snapshot;
        if (singleMaterial)
        {
            // One small translucent draw takes the CPU triangle-sort path. Two draws use GPU OIT.
            var vertices = mesh.Vertices.ToArray();
            for (int i = 4; i < vertices.Length; i++) vertices[i] = vertices[i] with { Uv = new(.75f, 0) };
            var print = new SceneTexture("layers", 2, 1, [255, 0, 0, 255, 0, 0, 255, 255]);
            mesh = new(vertices, mesh.Indices,
                [new("fabric", 0, 12, new(1, 1, 1, .5f), Vector3.Zero, Vector3.Zero, 1, DiffuseTexture: 0)],
                [print], camera: mesh.Camera, lightDirection: mesh.LightDirection);
            source = new(new(mesh, [new(Vector3.One)], source.Surface.Profile), options: source.Options);
        }

        var raw = Bind(mesh.Vertices[4..]);
        using var session = new D3D12FrameSession();
        byte[] Render(float z)
        {
            var vertices = mesh.Vertices.ToArray();
            for (int i = 4; i < vertices.Length; i++)
                vertices[i] = vertices[i] with { Position = vertices[i].Position with { Z = z } };
            var pose = z == .25f ? raw : Replace(raw, vertices.AsSpan(4), [0, 1, 2, 3]);
            var deferred = mesh.WithDeferredRanges([new(4, pose, Matrix4x4.Identity)]);
            return Compare(session, source, mesh.WithDeformedVertices(vertices), deferred);
        }

        const int center = (95 * 257 + 128) * 4;
        var off = Render(.25f);
        var front = Render(-.25f);
        Assert.True(off[center] > off[center + 2]);
        Assert.True(front[center] < front[center + 2]);
        Assert.Equal(off, Render(.25f));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void MovingOnlyTheHiddenBounceWallUpdatesRayGeometry(bool hardware, bool pathTracing)
    {
        using var cpu = new D3D12FrameSession();
        using var gpu = new D3D12FrameSession();
        var source = D3D12RayGiTests.Bounce();
        var mesh = source.Surface.Snapshot;
        var rest = mesh.Vertices[4..].ToArray();
        int evaluations = 0;
        var raw = Bind(rest, () => { evaluations++; return rest.ToArray(); });
        // Software BVH construction is a full CPU consumer. Declare it before the display.
        if (!hardware) _ = raw.CopyReferenceVertices();
        var mode = hardware ? LightingMode.HardwareRayTracing : LightingMode.SoftwareRayTracing;
        var gi = pathTracing ? null : new RayGiOptions(mode, Strength: 2, SamplesPerPixel: 16,
            Seed: 42, Denoiser: RayGiDenoiser.Off);
        var options = pathTracing ? source.Options! with
        {
            PipelineMode = RenderPipelineMode.PathTracing,
            PathTracing = new(SamplesPerFrame: 4, ProgressiveAccumulation: false,
                Denoiser: RayGiDenoiser.Off, UseHardwareRayTracing: hardware)
        } : source.Options;

        OriginalFrameScene Frame(SceneSnapshot snapshot) => new(
            new(snapshot, source.Surface.Materials, source.Surface.Profile), options: options, materials: source.Materials);

        byte[] Render(float x)
        {
            var vertices = mesh.Vertices.ToArray();
            for (int i = 4; i < vertices.Length; i++)
                vertices[i] = vertices[i] with { Position = vertices[i].Position + x * Vector3.UnitX };
            var pose = x == 0 ? raw : Replace(raw, vertices.AsSpan(4), [0, 1, 2, 3]);
            var deferred = mesh.WithDeferredRanges([new(4, pose, Matrix4x4.Identity)]);
            var expected = cpu.Capture(Frame(mesh.WithDeformedVertices(vertices)), 96, 72, gi);
            var actual = gpu.Capture(Frame(deferred), 96, 72, gi);
            Assert.Equal(expected.Rgba, actual.Rgba);
            Assert.Equal(hardware ? 0 : 1, evaluations);
            Assert.Equal(!hardware, deferred.IsDeferredDeformationMaterialized);
            Assert.Empty(gpu.LastDebugMessages);
            if (pathTracing)
                Assert.Equal(hardware, gpu.PathTracingStatistics!.UsedHardwareRayTracing);
            else if (hardware)
            {
                Assert.Equal(cpu.RayGiStatistics!.AccelerationBuilds, gpu.RayGiStatistics!.AccelerationBuilds);
                Assert.Equal(cpu.RayGiStatistics.AccelerationUpdates, gpu.RayGiStatistics.AccelerationUpdates);
            }
            return actual.Rgba;
        }

        var off = Render(0);
        var displaced = Render(32);
        Assert.NotEqual(off, displaced);
        Assert.NotEqual(displaced, Render(16));
        Assert.Equal(off, Render(0));
    }

    internal static SceneDeformation Bind(ReadOnlySpan<SceneVertex> rest, Func<SceneVertex[]>? reference = null)
    {
        var binding = new SceneSkinBinding(SceneSkinKind.Bdef1, 0, -1, -1, -1, Vector4.UnitX);
        var model = new SceneSkinningModel(rest, Enumerable.Repeat(binding, rest.Length).ToArray(), [], 1);
        return new(model, [Matrix4x4.Identity], [], [], [], null,
            reference ?? (() => throw new InvalidOperationException("Rendering requested a full CPU skin.")));
    }

    internal static SceneDeformation Replace(SceneDeformation raw, ReadOnlySpan<SceneVertex> local, int[] indices)
    {
        var changes = new SceneVertexCorrection[indices.Length];
        for (int i = 0; i < indices.Length; i++)
        {
            int index = indices[i];
            changes[i] = new(index, local[index].Position, local[index].Normal);
        }
        return new(raw, new SceneVertexCorrections(local.Length, changes));
    }

    private static byte[] Compare(D3D12FrameSession session, OriginalFrameScene source,
        SceneSnapshot cpu, SceneSnapshot gpu)
    {
        byte[] Capture(SceneSnapshot mesh)
        {
            var outline = source.Outline;
            if (outline != null)
                outline = mesh.HasDeferredDeformation
                    ? outline.WithDeferredSurface(mesh)
                    : outline.WithSurfaceVertexChunks(mesh, [(0, mesh.VertexCount)], outline.Materials, 1);
            var frame = new OriginalFrameScene(new(mesh, source.Surface.Materials, source.Surface.Profile),
                outline, source.OutlineOptions, source.Options, source.Materials);
            return session.Capture(frame, 257, 191).Rgba;
        }

        var expected = Capture(cpu);
        var actual = Capture(gpu);
        Assert.False(gpu.IsDeferredDeformationMaterialized);
        Assert.True(session.GpuSkinningStatistics!.SkinDispatches > 0);
        Assert.Empty(session.LastDebugMessages);
        Assert.Equal(expected, actual);
        return actual;
    }
}
