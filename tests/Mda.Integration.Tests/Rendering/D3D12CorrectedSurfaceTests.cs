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

    private static SceneDeformation Bind(ReadOnlySpan<SceneVertex> rest)
    {
        var binding = new SceneSkinBinding(SceneSkinKind.Bdef1, 0, -1, -1, -1, Vector4.UnitX);
        var model = new SceneSkinningModel(rest, Enumerable.Repeat(binding, rest.Length).ToArray(), [], 1);
        return new(model, [Matrix4x4.Identity], [], [], [], null,
            () => throw new InvalidOperationException("Rendering requested a full CPU skin."));
    }

    private static SceneDeformation Replace(SceneDeformation raw, ReadOnlySpan<SceneVertex> local, int[] indices)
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
