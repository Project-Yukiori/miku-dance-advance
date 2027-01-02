// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Runtime.CompilerServices;
using Xunit;
using Yukiori.Core;
using Yukiori.Rendering.D3D12;
using Yukiori.Rendering.D3D12.ModernV2;

namespace Mda.Integration.Tests;

public sealed class ModernV2PlanPositionTests
{
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "PlanTransparency")]
    private static extern ModernV2TransparencyPlan? Plan(ModernV2SceneAnalyzer analyzer, SceneSnapshot scene,
        List<int> draws, Matrix4x4 projection, int width, int height, int samples, D3D12RecordingDiagnostics? diagnostics);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "PosedWorldPosition")]
    private static extern Vector3 Position(ModernV2SceneAnalyzer analyzer, int vertex, SceneSnapshot scene,
        SceneSnapshot staticView, in Matrix4x4 normalWorld);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "translucentPosedScratch")]
    private static extern ref Dictionary<int, Vector3> Positions(ModernV2SceneAnalyzer analyzer);

    private const int Count = 192;

    private static SceneSnapshot Scene(float offset)
    {
        Vector3[] triangle = [new(-.5f, -.5f, .5f), new(.5f, -.5f, .5f), new(0, .5f, .5f)];
        var vertices = Enumerable.Range(0, Count)
            .Select(i => new SceneVertex(triangle[i % 3], Vector3.UnitZ, Vector2.Zero)).ToArray();
        var first = Enumerable.Range(0, Count).Select(i => (uint)i).ToArray();
        var scene = new SceneSnapshot(vertices, first.Concat(first.Reverse()).ToArray(),
            Enumerable.Range(0, 2).Select(i => new SceneMaterial($"m{i}", i * Count, Count,
                new(1, 1, 1, .5f), Vector3.Zero, Vector3.Zero, 8f)).ToArray());
        var bindings = Enumerable.Repeat(
            new SceneSkinBinding(SceneSkinKind.Bdef1, 0, -1, -1, -1, new Vector4(1, 0, 0, 0)), Count).ToArray();
        var model = new SceneSkinningModel(vertices, bindings, [], boneCount: 1);
        return scene.WithDeferredDeformation(new SceneDeformation(model, [Matrix4x4.CreateTranslation(offset, 0, 0)],
            [], [], [], null, () => throw new InvalidOperationException("Unexpected CPU materialization.")));
    }

    [Fact]
    public void TransparencyUsesPlacedReplacementsForCoverageAndDepthWithoutReapplyingSkin()
    {
        var mesh = D3D12OriginalFrameTests.Alpha(false, 0, .25f).Surface.Snapshot;
        var binding = new SceneSkinBinding(SceneSkinKind.Bdef1, 0, -1, -1, -1, Vector4.UnitX);
        var model = new SceneSkinningModel(mesh.Vertices[4..], [binding, binding, binding, binding], [], 1);
        var raw = new SceneDeformation(model, [Matrix4x4.CreateTranslation(0, 0, 1)], [], [], [], null,
            () => throw new InvalidOperationException());
        var shift = Matrix4x4.CreateTranslation(0, 0, .5f);
        var analyzer = new ModernV2SceneAnalyzer(null!, null!);
        var replacement = new SceneVertexCorrections(4,
            [new(0, new(-1, -1, -4), -Vector3.UnitZ), new(2, new(1, 1, -4), -Vector3.UnitZ)]);
        var contact = new SceneDeformation(raw, replacement);
        foreach (var pose in new[] { raw, contact, raw })
        {
            var scene = mesh.WithDeferredRanges([new(4, pose, shift)]);
            var corrected = pose == contact;
            Plan(analyzer, scene, [0, 1], Matrix4x4.Identity, 64, 64, 1, null);
            var positions = Positions(analyzer);
            Assert.Equal(corrected ? -3.5f : 1.75f, positions[4].Z);
            Assert.Equal(1.75f, positions[5].Z);
            Assert.Equal(positions[4].Z, positions[6].Z);
            List<int> color = [0, 1];
            analyzer.BuildSortedTranslucentDraws(scene, mesh.Camera, color, out _, out _, out _, out _, editorDepth: false);
            Assert.Equal(corrected ? new[] { 0, 1 } : new[] { 1, 0 }, color);
            List<int> depth = [0, 1];
            analyzer.BuildSortedTranslucentDraws(scene, mesh.Camera, depth, out _, out _, out _, out _, editorDepth: true);
            Assert.Equal(color, depth);
            Assert.False(pose.IsMaterialized);
        }
    }

    [Fact]
    public void FailedFirstFillLeavesNoPlaceholderAndTheSameKeyCanRecover()
    {
        var analyzer = new ModernV2SceneAnalyzer(null!, null!);
        var scene = Scene(.125f).WithWorld(Matrix4x4.CreateTranslation(.375f, .5f, -.5f));
        var eager = scene.StaticVertexView;
        var cache = Positions(analyzer);
        var first = Position(analyzer, 0, scene, eager, Matrix4x4.Identity);
        Assert.Equal(Vector3.Zero, first);
        // Inject an invalid static-view lookup after reserving a previously absent key.
        var empty = SceneSnapshot.CreateEmpty();
        Assert.Throws<ArgumentOutOfRangeException>(() => Position(analyzer, 1, empty, empty, Matrix4x4.Identity));
        Assert.Single(cache);
        Assert.Equal(first, cache[0]);
        Assert.False(cache.ContainsKey(1));
        var second = Position(analyzer, 1, scene, eager, Matrix4x4.Identity);
        Assert.Equal(Vector3.UnitX, second);
        Assert.Equal(second, Position(analyzer, 1, scene, eager, Matrix4x4.Identity));
        Assert.Equal(2, cache.Count);
    }

    [Fact]
    public void RepeatedCornersSurviveGrowthPoseChangesAndDepthHandoff()
    {
        var analyzer = new ModernV2SceneAnalyzer(null!, null!);
        var cache = Positions(analyzer);
        Assert.Empty(cache);
        foreach (float offset in new float[] { 0, .125f, 0 })
        {
            var scene = Scene(offset);
            var diagnostics = D3D12RecordingDiagnostics.Create(true)!;
            var plan = Plan(analyzer, scene, [1, 0], Matrix4x4.Identity, 64, 64, 1, diagnostics);
            Assert.NotNull(plan);
            Assert.Equal(2 * Count, diagnostics.BoundsIndices);
            Assert.Equal(2 * Count / 3, diagnostics.ProjectedTriangles);
            Assert.Equal(diagnostics.ProjectedTriangles, diagnostics.Coverage);
            Assert.Single(plan.Tiles);
            Assert.Equal(Count, cache.Count);
            for (int i = 0; i < Count; i++)
                Assert.Equal(scene.StaticVertexView.GetVertex(i).Position + new Vector3(offset, 0, 0), cache[i]);

            var handoff = new TranslucentPositionHandoff();
            handoff.Publish(scene, cache);
            Assert.True(handoff.BeginPrepare(scene, cache, editorDepth: true));
            List<int> depth = [1, 0];
            Assert.Equal(2 * Count / 3, analyzer.BuildSortedTranslucentDraws(scene, scene.Camera, depth,
                out _, out _, out _, out _, editorDepth: true, reusePositions: true));
            Assert.False(handoff.BeginPrepare(scene, cache, editorDepth: true));
            List<int> full = [1, 0];
            analyzer.BuildSortedTranslucentDraws(scene, scene.Camera, full,
                out _, out _, out _, out _, editorDepth: false);
            Assert.Equal(full, depth);
            Assert.Equal(new[] { 1, 0 }, depth);
            Assert.False(scene.IsDeferredDeformationMaterialized);
            Assert.Null(Plan(analyzer, scene, [0], Matrix4x4.Identity, 64, 64, 1, null));
            Assert.Equal(Count, cache.Count);
            Assert.Null(Plan(analyzer, scene, [], Matrix4x4.Identity, 64, 64, 1, null));
            Assert.Empty(cache);
        }
    }
}
