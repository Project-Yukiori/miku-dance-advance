// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Yukiori.Rendering.D3D12;
using System.Numerics;
using System.Runtime.CompilerServices;
using Yukiori.Core;
using Yukiori.Rendering.D3D12.ModernV2;
using Yukiori.Rendering.D3D12.ModernV2.Passes;
using Xunit;

namespace Mda.Integration.Tests;

public sealed class ModernV2TransparencyPlanTests
{
    [Theory]
    [InlineData(3840, 2160, 8)]
    [InlineData(3072, 3072, 4)]
    [InlineData(3839, 2159, 8)]
    public void ColdGridReservesNodeSpaceWithinTheAllocatedBuffer(int width, int height, int samples)
    {
        const long allocated = 128L * 1024 * 1024;
        int cols = 1, rows = 1;
        ModernV2GeometryPasses.EnsureMinimumTileGridForHeads(width, height, samples, allocated, ref cols, ref rows);
        long maxPixels = (long)((width + cols - 1) / cols) * ((height + rows - 1) / rows);
        Assert.True(sizeof(uint) * (1 + maxPixels * samples) <= allocated / 2);
    }

    [Fact]
    public void ClipEnvelopeAccountsForCancellationAndRejectsUnsupportedBindings()
    {
        var view = Matrix4x4.Identity;
        view.M11 = 4f / 9;
        view.M41 = -3728271.5f;
        Vector3[] points = [new(8388610, -.5f, .5f), new(8388610, .5f, .5f), new(8388611, 0, .5f)];
        var vertices = points.Select(p => new SceneVertex(p, Vector3.UnitZ, Vector2.Zero)).ToArray();
        var scene = new SceneSnapshot(vertices, [0, 1, 2],
            [new SceneMaterial("triangle", 0, 3, new(1, 1, 1, .5f), Vector3.Zero, Vector3.Zero, 8f)]);
        double Error(SceneSkinKind kind, float weight = 1, SceneMorphDeltas? morphs = null)
        {
            var binding = new SceneSkinBinding(kind, 0, 0, 0, 0, new(weight, 0, 0, 0));
            var model = new SceneSkinningModel(vertices, [binding, binding, binding], [], 1);
            var pose = new SceneDeformation(model, [Matrix4x4.Identity], [], [], [], morphs, () => throw new InvalidOperationException());
            return ModernV2TransparencyPlan.ClipError(scene.WithDeferredDeformation(pose), view);
        }

        Assert.True(double.IsPositiveInfinity(ModernV2TransparencyPlan.ClipError(scene, view)));
        Assert.True(double.IsPositiveInfinity(Error(SceneSkinKind.Bdef2)));
        Assert.True(double.IsPositiveInfinity(Error(SceneSkinKind.Bdef1, .5f)));
        Assert.True(double.IsPositiveInfinity(Error(SceneSkinKind.Bdef1, morphs: new(3, [1], [Vector3.One], [Vector2.Zero]))));
        // Rounding after multiplication puts the edge at 480, fused at 408.89.
        // Neither location permits reducing the budget of this unbounded input.
        Assert.True(double.IsPositiveInfinity(Error(SceneSkinKind.Bdef1)));
    }

    [Fact]
    public void OnlyACommonOutsidePlaneCanExcludeAnEyeCrossing()
    {
        var projection = Matrix4x4.Identity;
        projection.M34 = 1;
        projection.M44 = 0;
        Vector3[] points = [new(-2, 0, -1), new(-3, -1, 1), new(-2, 1, 1)];
        var screen = new ModernV2TransparencyPlan.Rect(0, 0, 1280, 720);
        ModernV2TransparencyPlan.Rect Bound() =>
            ModernV2TransparencyPlan.BoundTriangle(points, projection, screen.Width, screen.Height, 1d / 1024);
        Assert.True(Bound().IsEmpty);
        points[2] = new(2, 1, 1);
        Assert.Equal(screen, Bound());
        points[2] = new(-1.00001f, 0, 1);
        Assert.Equal(screen, Bound());
        projection.M41 = 1;
        points[2] = new(-2, 0, 1);
        Assert.Equal(screen, Bound());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void DeferredBudgetBoundsSparseBdefAndRetainsUncertainCrossings(int samples)
    {
        var analyzer = new ModernV2SceneAnalyzer(null!, null!);
        Vector3[] points = [new(3, 0, -1), new(4, 1, 1), new(4, -1, 1),
            new(-.125f, -.125f, 1), new(.125f, -.125f, 1), new(0, .125f, 1)];
        var vertices = points.Select(p => new SceneVertex(p, Vector3.UnitZ, Vector2.Zero)).ToArray();
        var mesh = new SceneSnapshot(vertices, [0, 1, 2, 0, 1, 2, 3, 4, 5],
            [new SceneMaterial("cross", 0, 6, new(1, 1, 1, .5f), Vector3.Zero, Vector3.Zero, 8f),
             new SceneMaterial("visible", 6, 3, new(1, 1, 1, .5f), Vector3.Zero, Vector3.Zero, 8f)]);
        Matrix4x4 projection = Matrix4x4.Identity;
        projection.M34 = 1;
        projection.M44 = 0;
        ModernV2TransparencyPlan Plan(SceneSkinKind kind, SceneMorphDeltas? morph = null)
        {
            var bindings = Enumerable.Repeat(new SceneSkinBinding(SceneSkinKind.Bdef1, 0, -1, -1, -1, Vector4.UnitX), 6).ToArray();
            bindings[0] = bindings[0] with { Kind = kind };
            var model = new SceneSkinningModel(vertices, bindings, [], 1);
            var pose = new SceneDeformation(model, [Matrix4x4.Identity], [], [], [], morph, () => throw new InvalidOperationException());
            return analyzer.PlanTransparency(mesh.WithDeferredDeformation(pose), [0, 1], projection, 1280, 720, samples, null)!;
        }

        var bounded = Plan(SceneSkinKind.Bdef1);
        var tile = Assert.Single(bounded.Tiles);
        Assert.Equal(new ModernV2TransparencyPlan.Rect(0, 0, 1280, 720), tile.Rect);
        // Projected width 160 and height 90 plus the existing 2/3-pixel margins.
        Assert.Equal(165 * 95 * samples, tile.MaxFragments);
        Assert.Equal(bounded.Tiles, Plan(SceneSkinKind.Bdef2).Tiles);
        foreach (var kind in new[] { SceneSkinKind.Bdef1, SceneSkinKind.Bdef2, SceneSkinKind.Bdef4 })
        {
            // The same listed corner may move, change only UVs, or cross to
            // the opposite side. Re-evaluate the current pose on every call.
            foreach (var delta in new[] { Vector3.UnitY, Vector3.Zero })
                Assert.Equal(bounded.Tiles, Plan(kind, new(6, [0], [delta], [Vector2.One])).Tiles);

            foreach (var delta in new[] { new Vector3(-7, 0, 0), new Vector3(1e10f, 0, 0) })
            {
                var fallback = Plan(kind, new(6, [0], [delta], [Vector2.Zero]));
                Assert.True(fallback.Tiles.Length > 1);
                Assert.Equal(2 * 1280 * 720 * samples + tile.MaxFragments, fallback.Tiles.Sum(t => t.MaxFragments));
            }
        }
        Assert.Equal(bounded.Tiles, Plan(SceneSkinKind.Bdef1).Tiles);
    }

    [Theory]
    [InlineData(SceneSkinKind.Sdef)]
    [InlineData(SceneSkinKind.Qdef)]
    [InlineData(SceneSkinKind.Bdef1)]
    public void UnsupportedCornerRetainsBothFullProjections(SceneSkinKind kind)
    {
        Vector3[] points = [new(3, 0, -1), new(4, 1, 1), new(4, -1, 1)];
        var vertices = points.Select(p => new SceneVertex(p, Vector3.UnitZ, Vector2.Zero)).ToArray();
        var mesh = new SceneSnapshot(vertices, [0, 1, 2, 0, 1, 2],
            [new SceneMaterial("a", 0, 3, new(1, 1, 1, .5f), Vector3.Zero, Vector3.Zero, 8f),
             new SceneMaterial("b", 3, 3, new(1, 1, 1, .5f), Vector3.Zero, Vector3.Zero, 8f)]);
        var single = new SceneSkinBinding(SceneSkinKind.Bdef1, 0, -1, -1, -1, Vector4.UnitX);
        var first = new SceneSkinBinding(kind, 0, 0, -1, -1, new(.5f, .5f, 0, 0));
        var model = new SceneSkinningModel(vertices, [first, single, single],
            kind == SceneSkinKind.Sdef ? new SceneSdefBinding[3] : [], 1);
        var pose = new SceneDeformation(model, [Matrix4x4.Identity], model.HasSdef ? [Quaternion.Identity] : [],
            model.HasQdef ? [Quaternion.Identity] : [], model.HasQdef ? [default] : [],
            new SceneMorphDeltas(3, [0], [Vector3.Zero], [Vector2.One]), () => throw new InvalidOperationException());
        var projection = Matrix4x4.Identity;
        projection.M34 = 1;
        projection.M44 = 0;
        var diagnostics = D3D12RecordingDiagnostics.Create(true)!;
        var analyzer = new ModernV2SceneAnalyzer(null!, null!);
        var plan = analyzer.PlanTransparency(mesh.WithDeferredDeformation(pose), [0, 1], projection, 1024, 768, 1, diagnostics)!;
        Assert.Equal(2, diagnostics.InitialFull);
        Assert.Equal(2, diagnostics.SelectedFull);
        Assert.Equal(2, diagnostics.LocalFull);
        Assert.Equal(kind == SceneSkinKind.Sdef ? 2 : 0, diagnostics.SdefRejected);
        Assert.Equal(kind == SceneSkinKind.Qdef ? 2 : 0, diagnostics.QdefRejected);
        Assert.Equal(kind == SceneSkinKind.Bdef1 ? 2 : 0, diagnostics.WeightRejected);
        Assert.Equal(2 * 1024 * 768, plan.Tiles.Sum(t => t.MaxFragments));
    }

    [Fact]
    public void SparseCornerCanExcludeAWholeDrawButNotItsVisibleNeighbor()
    {
        Vector3[] points = [new(3, 0, -1), new(4, 1, 1), new(4, -1, 1),
            new(-1, -1, 1), new(1, -1, 1), new(0, 1, 1)];
        var vertices = points.Select(p => new SceneVertex(p, Vector3.UnitZ, Vector2.Zero)).ToArray();
        // Enough draws for the gather proof even after only two tiles remain.
        const int copies = 1024;
        var indices = Enumerable.Range(0, copies * 3).Select(i => (uint)(i % 3)).ToArray();
        uint[] visible = [3, 4, 5, 3, 4, 5];
        var materials = Enumerable.Range(0, copies).Select(i =>
            new SceneMaterial("cross", i * 3, 3, new(1, 1, 1, .5f), Vector3.Zero, Vector3.Zero, 8f)).ToList();
        materials.Add(new SceneMaterial("visible", indices.Length, visible.Length, new(1, 1, 1, .5f), Vector3.Zero, Vector3.Zero, 8f));
        var mesh = new SceneSnapshot(vertices, [.. indices, .. visible], materials.ToArray());
        var binding = new SceneSkinBinding(SceneSkinKind.Bdef4, 0, 1, 2, 3, new Vector4(.25f));
        var model = new SceneSkinningModel(vertices, Enumerable.Repeat(binding, vertices.Length).ToArray(), [], 4);
        var pose = new SceneDeformation(model, Enumerable.Repeat(Matrix4x4.Identity, 4).ToArray(), [], [], [],
            new SceneMorphDeltas(6, [0, 2, 5], [Vector3.UnitY, Vector3.Zero, Vector3.Zero], new Vector2[3]),
            () => throw new InvalidOperationException());
        var projection = Matrix4x4.Identity;
        projection.M34 = 1;
        projection.M44 = 0;
        var analyzer = new ModernV2SceneAnalyzer(null!, null!);
        var diagnostics = D3D12RecordingDiagnostics.Create(true)!;
        var draws = Enumerable.Range(0, materials.Count).ToList();
        var plan = analyzer.PlanTransparency(mesh.WithDeferredDeformation(pose), draws, projection, 1024, 768, 1, diagnostics)!;
        Assert.Equal(copies + 2, diagnostics.InitialFull);
        Assert.Equal(2, diagnostics.SelectedFull);
        Assert.Equal(2, diagnostics.Coverage);
        Assert.Equal(2, plan.Tiles.Length);
        Assert.Equal(2 * 1024 * 768, plan.Tiles.Sum(t => t.MaxFragments));
        foreach (var tile in plan.Tiles)
        {
            for (int i = 0; i < copies; i++)
                Assert.False(plan.NeedsGather(i, i, tile.Rect));
            Assert.True(plan.NeedsGather(copies, copies, tile.Rect));
            Assert.True(plan.NeedsGather(0, copies, tile.Rect));
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void EmptyClippedCoverageRetainsNonemptyStencilBudget(int samples)
    {
        // Each eye crossing lies outside a single side plane. Only the last
        // corner of each marked triangle needs multiple influences.
        Vector3[] points = [new(3, 0, -1), new(4, 1, 1), new(4, -1, 1),
            new(-3, 0, -1), new(-4, 1, 1), new(-4, -1, 1),
            new(-5, 0, -1), new(-6, 1, 1), new(-6, -1, 1)];
        var vertices = points.Select(p => new SceneVertex(p, Vector3.UnitZ, Vector2.Zero)).ToArray();
        var mesh = new SceneSnapshot(vertices, [0, 1, 2, 3, 4, 5, 6, 7, 8],
            [new SceneMaterial("right", 0, 3, new(1, 1, 1, .5f), Vector3.Zero, Vector3.Zero, 8f),
             new SceneMaterial("left", 3, 6, new(1, 1, 1, .5f), Vector3.Zero, Vector3.Zero, 8f)]);
        SceneSnapshot Pose(int multi)
        {
            var bindings = Enumerable.Repeat(new SceneSkinBinding(SceneSkinKind.Bdef1, 0, -1, -1, -1, Vector4.UnitX), 9).ToArray();
            for (int i = 0; i < multi; i++)
                bindings[3 * i + 2] = i == 0
                    ? new(SceneSkinKind.Bdef4, 0, 1, 2, 3, new Vector4(.25f))
                    : new(SceneSkinKind.Bdef2, 0, 1, -1, -1, new(.5f, .5f, 0, 0));
            var model = new SceneSkinningModel(vertices, bindings, [], 4);
            var pose = new SceneDeformation(model, Enumerable.Repeat(Matrix4x4.Identity, 4).ToArray(),
                [], [], [], null, () => throw new InvalidOperationException());
            return mesh.WithDeferredDeformation(pose);
        }

        var projection = Matrix4x4.Identity;
        projection.M34 = 1;
        projection.M44 = 0;
        var analyzer = new ModernV2SceneAnalyzer(null!, null!);
        void Check(SceneSnapshot scene, int width, int height, int expected)
        {
            var plan = analyzer.PlanTransparency(scene, [0, 1], projection, width, height, samples, null)!;
            Assert.Equal(expected * width * height * samples, plan.Tiles.Sum(t => t.MaxFragments));
            Assert.All(plan.Tiles, t => Assert.True(t.Bytes(samples) <= ModernV2TransparencyPlan.MaximumBufferBytes));

            // Removing a coverage estimate must not remove a draw from editor depth.
            var camera = new SceneCamera(Vector3.Zero, Vector3.UnitZ, Vector3.UnitY, 4, .1f, 50);
            List<int> depth = [1, 0];
            Assert.Equal(3, analyzer.BuildSortedTranslucentDraws(scene, camera, depth,
                out _, out _, out _, out _, editorDepth: true, reusePositions: true));
            List<int> cold = [1, 0];
            analyzer.BuildSortedTranslucentDraws(scene, camera, cold,
                out _, out _, out _, out _, editorDepth: true);
            Assert.Equal(cold, depth);
        }

        // Switch directly between two nonempty fallback tables on the same analyzer.
        var two = Pose(2);
        Check(two, 1024, 640, 2);
        Check(Pose(1), 1024, 640, 1);
        Check(two, 1024, 640, 2);
        Check(Pose(0), 1024, 640, 3);
        Check(Pose(3), 1024, 640, 3);
        Check(two, 128, 128, 3); // All original projections fit, even at four samples.
    }

    [Fact]
    public void EditorDepthKeepsFirstMaterialOrderWithoutReplacingColorBuffers()
    {
        var analyzer = new ModernV2SceneAnalyzer(null!, null!);
        var camera = new SceneCamera(Vector3.Zero, Vector3.UnitZ, Vector3.UnitY, 4, .1f, 50);
        var scene = new SceneSnapshot(
            new float[] { 1, 10, 8, 7, 10, 6, -2, -7 }
                .SelectMany(z => new[] { new Vector3(-1, -1, z), new Vector3(0, 1, z), new Vector3(1, -1, z) })
                .Select(p => new SceneVertex(p, Vector3.UnitZ, Vector2.Zero)).ToArray(),
            Enumerable.Range(0, 24).Select(i => (uint)i).ToArray(),
            Enumerable.Range(0, 4).Select(i => new SceneMaterial($"m{i}", i * 6, 6,
                new(1, 1, 1, .5f), Vector3.Zero, Vector3.Zero, 8f)).ToArray(), camera: camera);
        List<int> color = [0, 1];
        Assert.Equal(4, analyzer.BuildSortedTranslucentDraws(scene, camera, color,
            out var runs, out var indices, out var ids, out var custom, editorDepth: false));
        Assert.True(custom);
        Assert.Equal(new[] { 0, 1, 0 }, runs.Select(r => r.MaterialIndex));
        Assert.Equal(new uint[] { 1, 0, 1, 0 }, ids);

        List<int> depth = [3, 1, 2, 0];
        Assert.Equal(8, analyzer.BuildSortedTranslucentDraws(scene, camera, depth,
            out var depthRuns, out var depthIndices, out var depthIds, out custom, editorDepth: true));
        Assert.Equal(new[] { 2, 0, 1, 3 }, depth);
        Assert.Empty(depthRuns);
        Assert.Null(depthIndices);
        Assert.Null(depthIds);
        Assert.False(custom);

        analyzer.BuildSortedTranslucentDraws(scene, camera, color,
            out var again, out var againIndices, out var againIds, out custom, editorDepth: false);
        Assert.True(custom);
        Assert.Same(runs, again);
        Assert.Same(indices, againIndices);
        Assert.Same(ids, againIds);
    }

    [Theory]
    [InlineData(0, 898779, 786432)]
    [InlineData(293, 898560, 786651)]
    public void FullViewportRunsKeepTheFirstOverBudgetVisitAndChildIntersections(int x, int left, int right)
    {
        ModernV2TransparencyPlan.PrimitiveCoverage full = new(new(0, 0, 512, 512), 1);
        var recording = D3D12RecordingDiagnostics.Create(true)!;
        // Item six exactly fills the root (1,160,923 fragments). Item seven splits it.
        var plan = ModernV2TransparencyPlan.Create(512, 512, 1,
            [full, full, new(new(0, 0, 219, 512), 1), new(new(x, 0, x + 219, 1), 1),
             full, full, full, full], [], recording);

        Assert.Equal(3, recording.TileVisits);
        Assert.Equal(7 + 2 * 8, recording.CoverageTests);
        Assert.Collection(plan.Tiles,
            tile => Assert.Equal(new ModernV2TransparencyPlan.Tile(new(0, 0, 256, 512), left), tile),
            tile => Assert.Equal(new ModernV2TransparencyPlan.Tile(new(256, 0, 512, 512), right), tile));
    }

    [Fact]
    public void EqualAreaOutsideTheViewportDoesNotCountAsFullCoverage()
    {
        var plan = ModernV2TransparencyPlan.Create(8, 4, 4,
            [new(new(0, 0, 8, 4), 2), new(new(4, 0, 12, 4), 3), new(new(8, 0, 16, 4), 1)], []);
        Assert.Equal((32 * 2 + 16 * 3) * 4, Assert.Single(plan.Tiles).MaxFragments);
    }

    [Theory]
    [InlineData(513, 511, 1)]
    [InlineData(513, 511, 4)]
    [InlineData(2048, 1024, 4)] // Zero root capacity after truncation.
    [InlineData(2049, 1024, 4)] // Negative root capacity.
    public void FullRunsMatchScalarTraversalAtEveryCut(int width, int height, int samples)
    {
        ModernV2TransparencyPlan.Rect viewport = new(0, 0, width, height);
        ModernV2TransparencyPlan.PrimitiveCoverage full = new(viewport, 1);
        ModernV2TransparencyPlan.PrimitiveCoverage local = new(new(111, 42, 340, 500), 1);
        if (width == 513) Check([]);
        Check([local, local, local]);
        Check([full, full, local, full, full, new(viewport, 0), new(viewport, 3)]);
        for (int length = 1; length <= 17; length++)
        {
            var run = Enumerable.Repeat(full, length);
            Check([.. run]);
            Check([local, .. run, local, full, full, local]);
        }

        // Mixed full and disjoint projections, odd tail and both child orders.
        var mixed = Enumerable.Range(0, 1027).Select(i => i % 11 == 0 ? full :
            new ModernV2TransparencyPlan.PrimitiveCoverage(i < 513 ? new(10, 15, 63, 60) : new(400, 350, 511, 510), 1)).ToList();
        Check(mixed);
        mixed.Reverse();
        Check(mixed);
        // Alternating distant rectangles defeat the ordered envelopes. A return
        // to scalar traversal must still include every suffix and first excess.
        Check(Enumerable.Range(0, 2049).Select(i => i % 5 == 0 ? full :
            new ModernV2TransparencyPlan.PrimitiveCoverage(i % 2 == 0
                ? new(0, 0, 2, 2) : new(width - 2, height - 2, width, height), 1)).ToList());
        // Full hits separated by gaps, partial overlaps and off-region tails.
        // The selected region changes at each sibling boundary.
        var scattered = new List<ModernV2TransparencyPlan.PrimitiveCoverage>();
        for (int i = 0; i < 1537; i++)
        {
            int x = i * 107 % (width - 11), y = i * 53 % (height - 17);
            scattered.Add(i % 3 == 0 ? full : new(new(x, y, x + 11, y + 17), 1));
        }
        Check(scattered);
        scattered.Reverse();
        Check(scattered);
        if (width == 513)
        {
            // Batches with many partial hits should fall back without losing
            // later regions. The long run also changes the cost of a direct scan.
            var stripe = new ModernV2TransparencyPlan.PrimitiveCoverage(new(0, 1, width, height - 1), 1);
            var stripes = Enumerable.Repeat(stripe, 512).ToList();
            Check(stripes);
            stripes.AddRange(Enumerable.Repeat(full, 256));
            Check(stripes);
            // The only invalid index candidate appears past many early exits.
            stripes.Add(new(new(-1, 2, width, 4), 1));
            Check(stripes);
            stripes.Reverse();
            Check(stripes);
        }
        mixed.Add(new(viewport, 2));
        Check(mixed);

        void Check(List<ModernV2TransparencyPlan.PrimitiveCoverage> input)
        {
            var original = input.ToArray();
            var expected = new List<ModernV2TransparencyPlan.Tile>();
            int visits = 0, tests = 0;
            Visit(viewport);
            var recording = D3D12RecordingDiagnostics.Create(true)!;
            var plan = ModernV2TransparencyPlan.Create(viewport.Width, viewport.Height, samples, input, [], recording);
            Assert.Equal(original, input);
            Assert.Equal(expected, plan.Tiles);
            Assert.Equal(visits, recording.TileVisits);
            Assert.Equal(tests, recording.CoverageTests);
            Assert.Equal(expected.Count, recording.Tiles);

            void Visit(ModernV2TransparencyPlan.Rect rect)
            {
                visits++;
                long capacity = (ModernV2TransparencyPlan.MaximumBufferBytes - 4 - 4 * rect.Area * samples) / ModernV2TransparencyPlan.NodeBytes;
                long fragments = 0;
                foreach (var item in original)
                {
                    tests++;
                    fragments += rect.Intersect(item.Rect).Area * item.Count * samples;
                    if (fragments <= capacity)
                        continue;
                    if (rect.Width >= rect.Height)
                    {
                        int x = rect.Left + rect.Width / 2;
                        Visit(rect with { Right = x });
                        Visit(rect with { Left = x });
                    }
                    else
                    {
                        int y = rect.Top + rect.Height / 2;
                        Visit(rect with { Bottom = y });
                        Visit(rect with { Top = y });
                    }
                    return;
                }
                if (fragments > 0) expected.Add(new(rect, checked((int)fragments)));
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void CrossingCoveragePartitionsIntoDisjointTilesWithoutDroppingFragments(int samples)
    {
        var viewport = new ModernV2TransparencyPlan.Rect(0, 0, 256, 128);
        const int overlappingTriangles = 64;
        var plan = ModernV2TransparencyPlan.Create(viewport.Width, viewport.Height, samples,
            [new(viewport, overlappingTriangles)], []);
        Assert.True(plan.Tiles.Length > 1);
        Assert.Equal(viewport.Area, plan.Tiles.Sum(tile => tile.Rect.Area));
        for (int i = 0; i < plan.Tiles.Length; i++)
        {
            var tile = plan.Tiles[i];
            Assert.Equal(tile.Rect, viewport.Intersect(tile.Rect));
            Assert.Equal(tile.Rect.Area * overlappingTriangles * samples, tile.MaxFragments);
            Assert.InRange(tile.Bytes(samples), 1, ModernV2TransparencyPlan.MaximumBufferBytes);
            for (int j = 0; j < i; j++)
                Assert.True(plan.Tiles[j].Rect.Intersect(tile.Rect).IsEmpty);
        }
    }

    [Fact]
    public void GrowingCoverageReusesOneBucketAcrossVisibilityChanges()
    {
        int[] scratch = [];
        ModernV2TransparencyPlan.EnsureScratch(ref scratch, 32768);
        Assert.Equal(32768, scratch.Length);
        ModernV2TransparencyPlan.EnsureScratch(ref scratch, 32769);
        Assert.Equal(65536, scratch.Length);
        int[] grown = scratch;
        for (int count = 32770; count <= 32800; count++)
            ModernV2TransparencyPlan.EnsureScratch(ref scratch, count);
        ModernV2TransparencyPlan.EnsureScratch(ref scratch, 0);
        Assert.Same(grown, scratch);
    }

    [Fact]
    public void ProjectionConcurrencyRequiresWorkAndAvailableProcessors()
    {
        Assert.Equal(1, ModernV2SceneAnalyzer.ProjectionWorkers(2, 16));
        Assert.Equal(1, ModernV2SceneAnalyzer.ProjectionWorkers(16_383, 8));
        Assert.Equal(2, ModernV2SceneAnalyzer.ProjectionWorkers(16_384, 8));
        Assert.Equal(2, ModernV2SceneAnalyzer.ProjectionWorkers(24_575, 8));
        Assert.Equal(3, ModernV2SceneAnalyzer.ProjectionWorkers(24_576, 8));
        Assert.Equal(1, ModernV2SceneAnalyzer.ProjectionWorkers(100_000, 1));
        Assert.Equal(3, ModernV2SceneAnalyzer.ProjectionWorkers(100_000, 3));
        Assert.Equal(1, ModernV2SceneAnalyzer.ProjectionWorkers((long)Array.MaxLength + 1, 4));
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "translucentCoverageScratch")]
    private static extern ref List<ModernV2TransparencyPlan.PrimitiveCoverage> Coverage(ModernV2SceneAnalyzer analyzer);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "coverageEnds")]
    private static extern ref int[] Ends(ModernV2SceneAnalyzer analyzer);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "TryProjectParallel")]
    private static extern bool TryProject(ModernV2SceneAnalyzer analyzer, SceneSnapshot scene,
        SceneSnapshot staticView, List<int> draws, OriginalVisibilityBounds[] bounds, Matrix4x4 projection,
        Matrix4x4 viewProjection, int width, int height, int triangles, int workers, out int full);

    [Theory]
    [InlineData(3073)]
    [InlineData(8193)]
    public void LargeProjectionMatchesOrderedCoverageAcrossPoseAndCameraChanges(int repeats)
    {
        Vector3[] points = [new(-.5f, -.25f, 1), new(.5f, -.25f, 1), new(0, .25f, 1),
            new(3, 0, 1), new(4, 0, 1), new(4, 1, 1)];
        var vertices = points.Select(p => new SceneVertex(p, Vector3.UnitZ, Vector2.Zero)).ToArray();
        var indices = Enumerable.Repeat(new uint[] { 0, 1, 2, 3, 4, 5 }, repeats)
            .SelectMany(group => group).Concat(new uint[] { 0, 1, 1 }).ToArray();
        var mesh = new SceneSnapshot(vertices, indices,
            [new SceneMaterial("mixed", 0, indices.Length - 3, new(1, 1, 1, .5f), Vector3.Zero, Vector3.Zero, 8f),
             new SceneMaterial("shared", indices.Length - 3, 3, new(1, 1, 1, .5f), Vector3.Zero, Vector3.Zero, 8f)]);
        var bindings = Enumerable.Repeat(new SceneSkinBinding(SceneSkinKind.Bdef1, 0, -1, -1, -1, Vector4.UnitX), vertices.Length).ToArray();
        var model = new SceneSkinningModel(vertices, bindings, [], 1);
        var analyzer = new ModernV2SceneAnalyzer(null!, null!);
        foreach (float shift in new[] { 0f, .25f, -.5f, 0f })
        {
            var pose = Matrix4x4.CreateTranslation(shift, 0, 0);
            var scene = shift == 0 ? mesh : mesh.WithDeferredDeformation(new SceneDeformation(
                model, [pose], [], [], [], null, () => throw new InvalidOperationException()));
            var camera = Matrix4x4.CreateTranslation(0, shift, 0);
            if (shift == .25f)
            {
                // Simulate a missing pose after a static block. A failed batch must
                // leave the previous output intact until the serial retry clears it.
                var previous = Coverage(analyzer).ToArray();
                OriginalVisibilityBounds unknown = new(new(float.NaN), new(float.NaN));
                Assert.False(TryProject(analyzer, scene, mesh, [1, 0], [unknown, default],
                    camera, camera, 96, 64, 2 * repeats + 1, 2, out _));
                Assert.Equal(previous, Coverage(analyzer));
            }
            var diagnostics = D3D12RecordingDiagnostics.Create(true)!;
            var plan = analyzer.PlanTransparency(scene, [1, 0], camera, 96, 64, 1, diagnostics)!;
            var visible = points.Take(3).Select(p => Vector3.Transform(p, pose)).ToArray();
            var rect = ModernV2TransparencyPlan.Project(visible, camera, 96, 64).Rect;
            var first = ModernV2TransparencyPlan.Project([visible[0], visible[1], visible[1]], camera, 96, 64).Rect;
            var expected = ModernV2TransparencyPlan.Create(96, 64, 1, [new(first, 1), new(rect, repeats)], []);
            Assert.Equal(expected.Tiles, plan.Tiles);
            Assert.Equal(2 * repeats + 1, diagnostics.ProjectedTriangles);
            Assert.Equal(repeats + 1, diagnostics.Coverage);
            Assert.Equal(1, Ends(analyzer)[0]);
            Assert.Equal(repeats + 1, Ends(analyzer)[1]);
            Assert.Equal(first, Coverage(analyzer)[0].Rect);
            Assert.All(Coverage(analyzer).Skip(1), item => Assert.Equal(rect, item.Rect));
        }
    }
}
