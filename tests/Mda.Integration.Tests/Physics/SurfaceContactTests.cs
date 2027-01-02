// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Xunit;
using Yukiori.Physics.SurfaceContact;

namespace Mda.Integration.Tests;

public sealed class SurfaceContactTests
{
    private static readonly Point3 X = new(1, 0, 0), Y = new(0, 1, 0);
    private static readonly Face[] Triangle = [new(0, 1, 2)];
    private static readonly Surface Inside = new(Side.Inside, [new(3, 4, 5)]);
    private static readonly Surface Outside = new(Side.Outside, [new(3, 5, 4)]);

    private static Point3[] Pose(double z, double height = 0) =>
    [
        new(0, 0, height), new(1, 0, height), new(0, 1, height),
        new(0, 0, z), new(1, 0, z), new(0, 1, z)
    ];

    [Theory]
    [InlineData(1, false)]
    [InlineData(-1, false)]
    [InlineData(1, true)]
    [InlineData(-1, true)]
    public void MirroredSheetUsesBindOrientationAndKeepsSupportDirection(int sign, bool reverse)
    {
        var outward = new Point3(0, 0, sign);
        var bind = Pose(0, sign * .05);
        var cloth = (sign > 0) != reverse ? new Face(0, 1, 2) : new Face(0, 2, 1);
        var body = sign > 0 ? new Face(3, 4, 5) : new Face(3, 5, 4);
        Face[] sheet = ProjectedContacts.OrientSheet([cloth], default, i => bind[i], _ => outward, []);
        System.Numerics.Vector3[] pose =
        [
            new(0, 0, sign * .05f), new(1, 0, sign * .05f), new(0, 1, sign * .05f),
            new(0, 0, sign * .20f), new(1, 0, sign * -.10f), new(0, 1, sign * -.10f)
        ];
        Dictionary<int, System.Numerics.Vector3> changes = [];
        int Crossings(Face support)
        {
            var panel = new LocalPanel(sheet, [], .125, [new(Side.Inside, [support], [0], [0, 1, 2])]);
            var step = panel.Step(pose, default, outward, new(new(0, -1, 0), new(0, 2, 0)), changes);
            Assert.False(step.Skipped);
            return step.Witnesses[0];
        }
        Assert.Equal(0, Crossings(new(body.A, body.C, body.B)));
        Assert.Empty(changes);
        Assert.Equal(4, Crossings(body));
        Assert.Single(changes);
        Assert.InRange(sign * changes[0].Z, MathF.BitIncrement(.05f), .175f);
        changes.Clear();
        pose[2].Z = sign * -.02f;
        Assert.Equal(0, Crossings(new(body.A, body.C, body.B)));
        Assert.Empty(changes);
        Assert.Equal(4, Crossings(body));
        Assert.Single(changes);
        Assert.InRange(sign * changes[0].Z, MathF.BitIncrement(.05f), .175f);
    }

    [Theory]
    [InlineData(.025f, true)]
    [InlineData(0f, false)]
    [InlineData(-.07f, false)]
    public void MixedSheetRequiresAPositiveLengthIntersectionOnThisSide(float height, bool expected)
    {
        // Cloth height is .05 - .20 y. Both triangles straddle the other
        // plane even when the actual intersection lies wholly beyond the hip.
        System.Numerics.Vector3[] points =
        [
            new(0, 0, .05f), new(1, 0, .05f), new(0, 1, -.15f),
            new(.02f, 0, height), new(.20f, 0, height), new(.02f, .9f, height)
        ];
        var panel = new LocalPanel(Triangle, [], .125, [new(Side.Inside, [new(3, 4, 5)], [0], [0, 1, 2])]);
        Dictionary<int, System.Numerics.Vector3> updates = [];
        var axis = new Segment(-1 * Y, 2 * Y);
        var step = panel.Step(points, default, new(0, 0, 1), axis, updates);
        Assert.False(step.Skipped);
        Assert.Equal(expected, step.Witnesses[0] > 0);
        Assert.Equal(expected, updates.Count > 0);
        Assert.DoesNotContain(2, updates.Keys);
        if (!expected) return;

        // Move the previously displaced corners across the hip during release.
        foreach (int i in updates.Keys) points[i].Z = -.01f;
        updates.Clear();
        Assert.False(panel.Step(points, default, new(0, 0, 1), axis, updates).Skipped);
        Assert.Empty(updates);
    }

    [Theory]
    [InlineData(.20f, true)]
    [InlineData(.30f, false)]
    public void OnlyTheSharedPartOfThePlaneCutsCounts(float start, bool expected)
    {
        // The infinite intersection x=.1 spans both sides of y=.25 on the
        // cloth. The support truncates that line at y=start.
        Point3 Body(double x, double y) => new(x, y, .05 - .2 * y + .1 * (x - .1));
        Point3[] points =
        [
            new(0, 0, .05), new(1, 0, .05), new(0, 1, -.15),
            Body(0, start), Body(.5, start), Body(0, .8)
        ];
        var hits = ProjectedContacts.CollectLocal(new(Triangle), points, [(0, 0)], Inside, .125, []);
        Assert.Equal(expected, hits.Any(h => h.Depth > ProjectedContacts.DepthTolerance));
        Assert.All(hits, h => Assert.True(h.Weights.Z <= .25 + ProjectedContacts.ClipSlack));
    }

    [Theory]
    [InlineData(.05f, .025f, 0f)]
    [InlineData(.375f, .12f, 0f)]
    [InlineData(.375f, .12f, .025f)]
    [InlineData(.375f, .12f, -.025f)]
    public void BothHipPassesRespectTheSharedSeamAndWriteDisjointCorners(float width, float height, float shift)
    {
        Face[] faces = [new(0, 1, 2), new(0, 2, 3)];
        System.Numerics.Vector3[] pose =
        [
            new(0, 0, 0), new(1, 0, width), new(0, 1, 0), new(1, 0, -width),
            new(.2f, .1f, height), new(.7f, .1f, height), new(.2f, .6f, height),
            new(.2f, .1f, -height), new(.7f, .1f, -height), new(.2f, .6f, -height)
        ];
        for (int i = 0; i < pose.Length; i++) pose[i].Z += shift;
        Dictionary<int, System.Numerics.Vector3> updates = [];
        foreach (int sign in new[] { 1, -1 })
        {
            Face body = sign > 0 ? new(4, 5, 6) : new(7, 9, 8);
            var panel = new LocalPanel(faces, [], .125, [new(Side.Inside, [body], [0, 1], [0, 1, 2, 3])]);
            var step = panel.Step(pose, default, new(0, 0, sign), new(-1 * Y, 2 * Y), updates);
            Assert.True(step.Witnesses[0] > 0);
            Assert.True(sign * (updates[sign > 0 ? 1 : 3].Z - shift) > width);
        }
        // Even off center the shared ridge belongs to both wings.
        // Letting either pass move it would drag the opposite wing along.
        Assert.Equal(2, updates.Count);
        Assert.DoesNotContain(0, updates.Keys);
        Assert.DoesNotContain(2, updates.Keys);
        if (shift == 0) Assert.Equal(updates[1].Z, -updates[3].Z);
        var mesh = new Panel(faces);
        Point3 Point(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
        var snapshot = new Panel.Snapshot(mesh, pose.Select(Point).ToArray());
        Assert.True(snapshot.Allows(pose.Select((p, i) => Point(updates.GetValueOrDefault(i, p))).ToArray()));
    }

    [Theory]
    [InlineData(.125f, true)]
    [InlineData(.28f, true)] // Nearest point is across the hip, but the ball spans it.
    [InlineData(.375f, false)]
    public void SweepUsesTheMaterialPointOnAMixedFace(float y, bool expected) =>
        CheckMixedSweep(new(.1f, y, -.5f), new(.1f, y, .5f), expected);

    [Theory]
    [InlineData(false, -.30f, .22f, true)]
    [InlineData(true, -.30f, .22f, true)]
    [InlineData(false, -.55f, .22f, true)]
    [InlineData(true, -.55f, .22f, true)]
    [InlineData(false, -.30f, .12f, false)]
    [InlineData(true, -.30f, .12f, false)]
    public void OnlyLocalEndpointOverlapSuppressesASweep(bool reverse, float far, float near, bool expected)
    {
        // The far endpoint at z=-.30 overlaps the opposite half only.
        // At t=.7 the forward path to z=.22 is within .07 of the near half.
        System.Numerics.Vector3 start = new(.02f, .70f, far), end = new(.1f, .02f, near);
        if (reverse) (start, end) = (end, start);
        CheckMixedSweep(start, end, expected);
    }

    private static void CheckMixedSweep(System.Numerics.Vector3 start, System.Numerics.Vector3 end, bool expected)
    {
        var axis = new Segment(default, Y);
        var sweep = new SweepBinding(0, 1, axis, [new(new(default, default), .07)]);
        var panel = new LocalPanel(Triangle, [], .125, [new(Side.Inside, [], [0], [0, 1, 2], sweep)]);
        System.Numerics.Vector3[] pose = [new(0, 0, .125f), new(1, 0, .125f), new(0, 1, -.375f)];
        Dictionary<int, System.Numerics.Vector3> updates = [];
        LocalStep Step(System.Numerics.Vector3 point) => panel.Step(pose, default, new(0, 0, 1), axis, updates,
            [point, point + System.Numerics.Vector3.UnitY]);
        Assert.Equal(0, Step(start).Witnesses[0]);
        Assert.Empty(updates);
        Assert.Equal(expected ? 1 : 0, Step(end).Witnesses[0]);
        Assert.Equal(expected, updates.Count > 0);
        Assert.DoesNotContain(2, updates.Keys);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void ReversedInnerOrAmbiguousSheetKeepsItsWinding(int sign)
    {
        var outward = new Point3(0, 0, sign);
        Face[] sheet = [sign > 0 ? new(0, 2, 1) : new(0, 1, 2)];
        var bind = Pose(sign * .1, sign * .05);
        Face[] Orient(Point3 normal, params Face[] other) =>
            ProjectedContacts.OrientSheet(sheet, default, i => bind[i], _ => normal, other);
        Assert.Equal(sheet, Orient(outward, new Face(3, 4, 5)));
        bind = Pose(sign * .05, sign * .05);
        Assert.Equal(sheet, Orient(outward, new Face(3, 5, 4)));
        Assert.Equal(sheet, Orient(-1 * outward));
        Assert.Equal(sheet, Orient(X));
        Assert.Equal(sheet, Orient(default));
    }

    [Theory]
    [InlineData(1, false, false)]
    [InlineData(-1, false, false)]
    [InlineData(1, false, true)]
    [InlineData(-1, false, true)]
    [InlineData(1, true, true)]
    [InlineData(-1, true, true)]
    public void LocalClearanceBoundsBothContactAndRelease(int sign, bool release, bool history) =>
        CheckClearance(sign, release, history, behind: false);

    [Theory]
    [InlineData(1, false, false)]
    [InlineData(-1, false, false)]
    [InlineData(1, true, true)]
    [InlineData(-1, true, true)]
    public void SeparatedLimbBehindTheSheetStillBoundsTravel(int sign, bool release, bool history) =>
        CheckClearance(sign, release, history, behind: true);

    private static void CheckClearance(int sign, bool release, bool history, bool behind)
    {
        var axis = new Segment(new(0, -1, 0), new(0, 2, 0));
        LocalSurface Surface(int direction, int i) => new((Side)direction,
            [direction > 0 ? new(i, i + 1, i + 2) : new(i, i + 2, i + 1)], [0], [0, 1, 2]);
        // A second limb may already be behind the sheet. Its far side
        // cannot trigger pressure, but the near wall still blocks travel.
        var blocker = Surface(-sign, 6);
        if (behind) blocker = blocker with { Side = (Side)sign };
        var panel = new LocalPanel(Triangle, [], .25, [Surface(sign, 3), blocker]);
        System.Numerics.Vector3[] pose =
        [
            new(0, 0, 1), new(1, 0, 1), new(0, 1, 1),
            new(0, 0, 1 + sign * .125f), new(1, 0, 1 - sign * .125f), new(0, 1, 1 - sign * .125f),
            new(0, 0, 1 + sign), new(1, 0, 1 + sign), new(0, 1, 1 + sign)
        ];
        Dictionary<int, System.Numerics.Vector3> updates = [];
        LocalStep Step() => panel.Step(pose, default, new(0, 0, 1), axis, updates);
        Assert.True(Step().Witnesses[0] > 0);
        Assert.True(sign * (updates[0].Z - 1) > .03125f);
        updates.Clear();
        if (release) pose[3].Z = pose[4].Z;
        if (!history) panel.Reset();
        for (int i = 6; i < 9; i++) pose[i].Z = 1 + sign * .03125f;
        var step = Step();
        Assert.False(step.Skipped);
        Assert.Equal(release, step.Releasing);
        Assert.Equal(0, step.Witnesses[1]);
        Assert.All(updates.Values, p => Assert.InRange(sign * (p.Z - 1), 0, .03125f));
        Assert.Equal(1 + sign * .03125f, updates[0].Z);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void OnlyResidualDepthMovesAlongTheLocalOutwardAxis(int sign)
    {
        var solver = new SurfaceContactSolver(Triangle, [1, 1, 1]);
        var surface = sign == 1 ? Inside : Outside;
        // Rotate the entire fixture: outward is now +X. Only half the original gap remains.
        static Point3 Rotate(Point3 p) => new(p.Z + 4, p.X - 1, p.Y + 2);
        var pose = Array.ConvertAll(Pose(sign * .125, sign * .0625), Rotate);
        var original = pose.ToArray();
        var result = solver.Solve(pose, Y, new(0, 0, 1), [surface]);
        Assert.Equal(original, pose);
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(sign * .0625, result.Offsets[i], 12);
            Assert.Equal(pose[i + 3], result.Positions[i]);
        }
        foreach (double height in new[] { .125, .25 })
        {
            var clear = Pose(sign * .125, sign * height);
            Assert.Equal(clear[..3], solver.Solve(clear, X, Y, [surface]).Positions);
        }
    }

    [Fact]
    public void BackFacesThresholdAndFiniteSegmentDoNotCreateContacts()
    {
        var solver = new SurfaceContactSolver(Triangle, [1, 1, 1]);
        var p = Pose(.125);
        var reversed = Inside with { Faces = Outside.Faces };
        Assert.Equal(p[..3], solver.Solve(p, X, Y, [reversed]).Positions);
        Assert.Equal(p[..3], solver.Solve(Pose(1e-7), X, Y, [Inside]).Positions);
        Assert.All(solver.Solve(Pose(Math.BitIncrement(1e-7)), X, Y, [Inside]).Offsets, d => Assert.True(d > 0));
        var clipped = Inside with { Axis = new Segment(new(0, 0, 1), new(0, 0, 2)) };
        Assert.Equal(p[..3], solver.Solve(p, X, Y, [clipped]).Positions);
        var included = Inside with { Axis = new Segment(default, new(0, 0, .125)) };
        Assert.Equal(p[3..], solver.Solve(p, X, Y, [included]).Positions);
    }

    [Theory]
    [InlineData(.5, 0)]
    [InlineData(1.0 / 3, 1.0 / 3)]
    [InlineData(.21, .13)]
    public void FindsSmallOverlapWithoutAnyCoveredPanelVertex(double u, double v)
    {
        // Apex lies on an edge, at the centroid, or away from every standard sample.
        Point3[] pose = [default, X, Y, new(u, v, .05), new(u + .02, v, 0), new(u, v + .02, 0)];
        var result = new SurfaceContactSolver(Triangle, [1, 1, 1]).Solve(pose, X, Y, [Inside]);
        var q = result.Positions;
        Assert.Equal(.05, (1 - u - v) * q[0].Z + u * q[1].Z + v * q[2].Z, 12);
    }

    [Fact]
    public void EdgeCrossingsConstrainEvenWhenNeitherTriangleContainsAVertexOfTheOther()
    {
        // Horizontal strip across the panel. Its sloping top edge intersects x=0 at y=.25.
        Point3[] pose = [default, X, Y, new(-1, .125, 0), new(2, .125, 0), new(-1, .3125, .075)];
        var result = new SurfaceContactSolver(Triangle, [1, 1, 1]).Solve(pose, X, Y, [Inside]);
        Assert.Equal(.05, .75 * result.Positions[0].Z + .25 * result.Positions[2].Z, 12);
    }

    [Theory]
    [InlineData(1.2, 1.2, 1)]
    [InlineData(2, 0, -1)]
    public void SmallEdgesCannotExcludeTheContactFaceFromItsOwnCorrection(double u, double v, int sign)
    {
        Point3[] p = [default, new(4, 0, 0), new(0, 4, 0),
            new(5, 0, 0), new(5.1, 0, 0), new(5, .1, 0), new(5.1, .1, 0),
            new(u, v, sign * .05), new(u + .01, v, 0), new(u, v + .01, 0)];
        var solver = new SurfaceContactSolver([new(0, 1, 2), new(3, 4, 5), new(5, 4, 6)],
            [1, 1, 1, 1, 1, 1, 1]);
        Surface patch = sign > 0 ? new(Side.Inside, [new(7, 8, 9)]) : new(Side.Outside, [new(7, 9, 8)]);
        var q = solver.Solve(p, X, Y, [patch]).Positions;
        double height = (1 - (u + v) / 4) * q[0].Z + u / 4 * q[1].Z + v / 4 * q[2].Z;
        Assert.Equal(sign * .05, height, 12);
        Assert.Equal(p[3..7], q[3..7]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void SustainedOverloadResumesWithoutASnapWhenClearanceOpens(int sign)
    {
        var axis = new Segment(new(0, -1, 0), new(0, 2, 0));
        Face Oriented(int i) => sign > 0 ? new(i, i + 1, i + 2) : new(i, i + 2, i + 1);
        var blocker = Oriented(6);
        var panel = new LocalPanel(Triangle, [], .125,
            [new((Side)sign, [Oriented(3)], [0], [0, 1, 2]),
             new((Side)sign, [new(blocker.A, blocker.C, blocker.B)], [0], [0, 1, 2])]);
        System.Numerics.Vector3[] pose =
        [
            new(0, 0, 1), new(1, 0, 1), new(0, 1, 1),
            new(0, 0, 1 + sign * .5f), new(1, 0, 1 - sign * .125f), new(0, 1, 1 - sign * .125f),
            new(0, 0, 1), new(1, 0, 1), new(0, 1, 1)
        ];
        float Step(float gap, bool tilt = false)
        {
            for (int i = 6; i < 9; i++) pose[i].Z = 1 + sign * gap;
            if (tilt) pose[6].Z = 1 - sign * gap;
            Dictionary<int, System.Numerics.Vector3> changes = [];
            var step = panel.Step(pose, default, new(0, 0, 1), axis, changes);
            Assert.True(step.Witnesses[0] > 0);
            Assert.Equal(0, step.Witnesses[1]);
            return sign * (changes.GetValueOrDefault(0, pose[0]).Z - 1);
        }
        // A non-driving wall passing to either side of the sheet by
        // one representable gap must not switch on a full-budget push.
        const float tiny = 1f / 65536;
        // Starting on the departing side is not a prior obstruction.
        // A near but receding surface must leave full travel available.
        Assert.Equal(.125f, Step(-tiny));
        panel.Reset();
        for (int i = 0; i < 8; i++)
            Assert.InRange(Step(i % 2 == 0 ? tiny : -tiny), 0, tiny);
        // Tilting one corner across the cloth creates a strict crossing,
        // but the back wall still cannot supply a driving witness.
        for (int i = 0; i < 8; i++)
            Assert.InRange(Step(tiny, tilt: i % 2 != 0), 0, tiny);
        Assert.Equal(0, Step(0));
        Assert.InRange(Step(1), MathF.BitIncrement(0), MathF.BitDecrement(.125f));

        panel.Reset();
        Assert.Equal(.03125f, Step(.03125f));
        float next = Step(1);
        Assert.InRange(next, MathF.BitIncrement(.03125f), MathF.BitDecrement(.125f));
        for (int i = 0; i < 4; i++)
        {
            float prior = next;
            next = Step(1);
            Assert.InRange(next, prior, .125f);
        }
        Assert.Equal(.125f, next);
        Assert.Equal(.125f, Step(-tiny));
        panel.Reset();
        Assert.Equal(.125f, Step(1));

        // With both triangles on a single driving limb the back wall
        // must not block the pressure from its own forward face.
        panel = new LocalPanel(Triangle, [], .125,
            [new((Side)sign, [Oriented(3), new(blocker.A, blocker.C, blocker.B)], [0], [0, 1, 2])]);
        for (int i = 6; i < 9; i++) pose[i].Z = 1 - sign * tiny;
        Dictionary<int, System.Numerics.Vector3> changes = [];
        var combined = panel.Step(pose, default, new(0, 0, 1), axis, changes);
        Assert.True(Assert.Single(combined.Witnesses) > 0);
        Assert.Equal(.125f, sign * (changes[0].Z - 1));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void SaturatedEdgeDoesNotBendItsNeighborsAtTheExpenseOfContact(int sign)
    {
        // The load is at the midpoint of a shared edge. Both endpoints
        // can travel .03 without bending either wing by ten degrees.
        Point3[] p = [default, X, Y, new(0, -1, 0), new(.5, 0, sign * .5), new(.6, .1, 0), new(.4, .1, 0)];
        var sheet = new Panel([new(0, 1, 2), new(1, 0, 3)]);
        var solver = new SurfaceContactSolver(sheet, [.03, .03, .3, .3]);
        var body = sign > 0 ? new Face(4, 5, 6) : new Face(4, 6, 5);
        var result = solver.Solve(p, X, Y, [new((Side)sign, [body])]);
        double depth = sign * (p[4].Z - (result.Positions[0].Z + result.Positions[1].Z) / 2);
        Assert.Equal(.47, depth, 12);
        Assert.True(new Panel.Snapshot(sheet, p).Allows(result.Positions));
    }

    [Fact]
    public void MidpointContactRedistributesTheGapAfterOneVertexHitsItsLimit()
    {
        Point3[] p = [default, X, Y, new(.5, 0, .05), new(.51, 0, 0), new(.5, .01, 0)];
        var solver = new SurfaceContactSolver(Triangle, [.02, .1, 0]);
        var q = solver.Solve(p, X, Y, [Inside]).Positions;
        Assert.Equal(.02, q[0].Z, 12);
        Assert.Equal(.08, q[1].Z, 12);
        Assert.Equal(Y, q[2]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void CompressedEdgeDoesNotScaleDownTheThirdCorner(int sign)
    {
        // The short edge rises toward its pinned end. The other two edges
        // have room for the full correction at the opposite corner.
        const double width = .125, rise = .25, depth = .125;
        Point3[] pose = [default, new(width, 0, sign * rise), Y,
            new(0, 0, sign * depth), new(width, 0, sign * depth), new(0, 1, sign * depth)];
        var solver = new SurfaceContactSolver(Triangle, [depth, 0, depth]);
        var q = solver.SolveWithRebound(pose, X, Y, [sign > 0 ? Inside : Outside]);
        double limit = rise - Math.Sqrt(.85 * .85 * (width * width + rise * rise) - width * width);
        Assert.InRange(sign * q.Offsets[0], limit - 1e-8, limit);
        Assert.Equal(pose[1], q.Positions[1]);
        Assert.Equal(pose[5], q.Positions[2]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void ShortHingeLeavesIndependentPressureIntactAfterWriteback(int sign)
    {
        // Two wings hinge on perpendicular edges of a pinned triangle.
        // Only the short wing would turn by more than ten degrees.
        Face[] sheet = [new(0, 1, 2), new(1, 0, 3), new(3, 0, 4)];
        Face[] support = sign > 0 ? [new(5, 6, 7), new(8, 5, 9)] : [new(5, 7, 6), new(8, 9, 5)];
        const float span = .25f, depth = .125f;
        float tip = 1 + sign * depth, clear = 1 - sign * depth;
        System.Numerics.Vector3[] pose =
        [
            new(0, 0, 1), new(1, 0, 1), new(0, span, 1), new(0, -1, 1), new(-2, 0, 1),
            new(0, 0, clear), new(1, 0, clear), new(0, span, tip), new(0, -1, clear), new(-2, 0, tip)
        ];
        var surface = new LocalSurface(sign > 0 ? Side.Inside : Side.Outside, support, [0, 1, 2], [2, 4]);
        var panel = new LocalPanel(sheet, [], depth, [surface]);
        Dictionary<int, System.Numerics.Vector3> changes = [];
        for (int step = 0; step < 2; step++)
        {
            changes.Clear();
            var result = panel.Step(pose, default, new(0, 0, 1), new(new(0, -2, 0), new(0, 2, 0)), changes);
            Assert.False(result.Skipped);
            Assert.Equal(2, changes.Count);
            double bound = span * Math.Tan(10 * Math.PI / 180);
            Assert.InRange(sign * (changes[2].Z - 1), bound - 2e-7, bound);
            Assert.InRange(sign * (changes[4].Z - 1), depth - 1e-6, depth);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void AdjacentCompressionLimitsDoNotPulseTheFreeEnd(int sign)
    {
        // Two short sloping cells meet a long flat one at the fixed column.
        // Perturb the shared load across the tie between the two short edges.
        Face[] sheet = [new(0, 2, 1), new(1, 2, 3), new(2, 4, 3), new(3, 4, 5), new(4, 6, 5), new(5, 6, 7)];
        var support = sheet.Select(f => sign > 0 ? new Face(f.A + 8, f.B + 8, f.C + 8) :
            new Face(f.A + 8, f.C + 8, f.B + 8)).ToArray();
        var surface = new LocalSurface(sign > 0 ? Side.Inside : Side.Outside, support,
            [0, 1, 2, 3, 4, 5], [0, 1, 2, 3, 6, 7]);
        var panel = new LocalPanel(sheet, [], .125, [surface]);
        var pose = new System.Numerics.Vector3[16];
        const float far = .09375f, epsilon = 1f / 1048576;
        for (int step = 0; step < 8; step++)
        {
            float middle = .0625f + (step % 2 == 0 ? -epsilon : epsilon);
            for (int i = 0; i < 8; i++)
            {
                int col = i / 2;
                float load = col switch { 0 => .125f, 1 => middle, 2 => -.0625f, _ => far };
                pose[i] = new(col == 3 ? 3 : col * .125f, i % 2, 2 + sign * .25f * Math.Min(col, 2));
                pose[i + 8] = pose[i] with { Z = pose[i].Z + sign * load };
            }
            Dictionary<int, System.Numerics.Vector3> changes = [];
            var result = panel.Step(pose, default, new(0, 0, 1), new(new(0, -1, 0), new(0, 2, 0)), changes);
            Assert.False(result.Skipped);
            Assert.Equal(6, changes.Count);
            Assert.DoesNotContain(4, changes.Keys);
            Assert.DoesNotContain(5, changes.Keys);
            foreach (int i in new[] { 6, 7 })
                Assert.InRange(sign * (changes[i].Z - pose[i].Z), far - epsilon, far);
        }
    }

    [Fact]
    public void WaistAndTransitionFollowCurrentPoseAndExcessStretchScalesBack()
    {
        var p = Pose(3, 2);
        var limited = new SurfaceContactSolver(Triangle, [.1, .05, 0]).Solve(p, X, Y, [Inside]);
        Assert.Equal(new double[] { .1, .05, 0 }, limited.Offsets);
        Assert.Equal(p[2], limited.Positions[2]);

        var constrained = new SurfaceContactSolver(Triangle, [1, 0, 0]).Solve(p, X, Y, [Inside]);
        Assert.InRange(constrained.Scale, .56, .57);
        double z = constrained.Positions[0].Z - 2;
        Assert.InRange(Math.Sqrt(1 + z * z), 1.15 - 1e-8, 1.15);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(20, 5)]
    public void BendAndCreaseLimitsAreRelativeToThisPose(double degrees, double maxChange)
    {
        double radians = degrees * Math.PI / 180;
        Point3[] p = [default, X, Y, new(0, -Math.Cos(radians), Math.Sin(radians)),
            new(0, -1, -1), new(-.1, -.9, -1), new(.1, -.9, -1)];
        var solver = new SurfaceContactSolver([new(0, 1, 2), new(1, 0, 3)], [0, 0, 0, 2]);
        var q = solver.Solve(p, X, Y, [new(Side.Outside, [new(4, 5, 6)])]).Positions;
        double angle = Math.Atan2(q[3].Z, -q[3].Y) * 180 / Math.PI;
        Assert.InRange(degrees - angle, maxChange - .00001, maxChange);
    }

    [Theory]
    [InlineData(.016)]
    [InlineData(-.016)]
    [InlineData(0)]
    public void IncompatibleBoundsKeepTheArrivalSideRegardlessOfOrder(double previous)
    {
        var solver = new SurfaceContactSolver(Triangle, [.1, .1, .1]);
        var top = new Surface(Side.Outside, [new(6, 8, 7)]);
        var history = new[] { previous, previous, previous };
        for (int i = 0; i < 8; i++)
        {
            var lower = i % 2 == 0 ? .016 : .020;
            Point3[] pose = [.. Pose(lower), .. Pose(lower - .036)[3..]];
            var first = solver.Solve(pose, X, Y, [Inside, top], history);
            var second = solver.Solve(pose, X, Y, [top, Inside], history);
            Assert.Equal(first.Positions, second.Positions);
            Assert.Equal(first.Offsets, second.Offsets);
            Assert.All(first.Offsets, d => Assert.Equal(previous, d, 12));
            history = first.Offsets;
        }
        Assert.Equal(Pose(0)[..3], solver.Solve(Pose(0), X, Y, [], history).Positions);
    }

    [Theory]
    [InlineData(.016)]
    [InlineData(-.016)]
    public void InteriorPinchCarriesTheJustClosedGapThroughAlternatingPressure(double entry)
    {
        var solver = new SurfaceContactSolver(Triangle, [.08, .08, .08]);
        var outside = new Surface(Side.Outside, [new(6, 8, 7)]);
        static Point3[] Tip(double z) => [new(.25, .125, z), new(.5, .125, z), new(.25, .375, z)];
        Point3[] closed = [default, X, Y, .. Tip(entry), .. Tip(entry)];
        var history = solver.Solve(closed, X, Y, [Inside, outside]).Offsets;
        for (int step = 0; step < 4; step++)
        {
            double lower = step % 2 == 0 ? .016 : .020;
            Point3[] pose = [default, X, Y, .. Tip(lower), .. Tip(lower - .036)];
            var result = solver.Solve(pose, X, Y, [outside, Inside], history);
            var reverse = solver.Solve(pose, X, Y, [Inside, outside], history);
            Assert.Equal(result.Positions, reverse.Positions);
            Assert.All(result.Offsets, d => Assert.Equal(entry, d, 12));
            history = result.Offsets;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OppositePatchesOnOneFaceCanBothClearEvenWithAnUnrelatedPinch(bool pinch)
    {
        // z = .015 - .04x is one feasible plane over both small triangles.
        Point3[] pose = [default, X, Y, new(2, 0, 0), new(3, 0, 0), new(2, 1, 0),
            new(.1, .1, .01), new(.11, .1, .01), new(.1, .11, .01),
            new(.7, .1, -.01), new(.71, .1, -.01), new(.7, .11, -.01),
            new(2, 0, .01), new(3, 0, .01), new(2, 1, .01),
            new(2, 0, -.01), new(3, 0, -.01), new(2, 1, -.01)];
        Face[] inner = [new(6, 7, 8), new(12, 13, 14)];
        Face[] outer = [new(9, 11, 10), new(15, 17, 16)];
        var inside = new Surface(Side.Inside, pinch ? inner : inner[..1]);
        var outside = new Surface(Side.Outside, pinch ? outer : outer[..1]);
        var solver = new SurfaceContactSolver([new(0, 1, 2), new(3, 4, 5)], [.1, .1, .1, .1, .1, .1]);
        var result = solver.Solve(pose, X, Y, [inside, outside]);
        Assert.Equal(result.Offsets, solver.Solve(pose, X, Y, [outside, inside]).Offsets);
        var q = result.Positions;
        AssertClear(q, pose[6..12]);
        Assert.Equal(pose[3..6], q[3..6]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void CloseOpposingContactsConstrainSlopeAsWellAsHeight(int sign)
    {
        const double depth = .002;
        static Point3[] Patch(double x, double z) => [new(x, .15, z), new(x + .01, .15, z), new(x, .16, z)];
        Point3[] pose = [default, X, Y, .. Patch(.4 - sign * .05, depth), .. Patch(.4 + sign * .05, -depth)];
        var solver = new SurfaceContactSolver(Triangle, [.1, .1, .1]);
        var q = solver.Solve(pose, X, Y, [Inside, new(Side.Outside, [new(6, 8, 7)])]).Positions;
        AssertClear(q, pose[3..]);
    }

    private static void AssertClear(Point3[] q, Point3[] points)
    {
        foreach (var point in points)
        {
            double height = (1 - point.X - point.Y) * q[0].Z + point.X * q[1].Z + point.Y * q[2].Z;
            Assert.True(Math.Sign(point.Z) * (point.Z - height) <= 1e-7);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    [InlineData(0)]
    public void PinchOnAdjacentFaceDoesNotCancelFeasibleCorrectionsAcrossSharedEdge(int sign)
    {
        Point3[] p = [default, X, Y, X + Y,
            new(.1, .1, .01), new(.11, .1, .01), new(.1, .11, .01),
            new(.7, .1, -.01), new(.71, .1, -.01), new(.7, .11, -.01),
            new(1, 1, .01), new(.99, 1, .01), new(1, .99, .01),
            new(1, 1, -.01), new(.99, 1, -.01), new(1, .99, -.01)];
        Face[] faces = [new(0, 1, 2), new(1, 3, 2)];
        Surface inside = new(Side.Inside, [new(4, 5, 6), new(10, 11, 12)]);
        Surface outside = new(Side.Outside, [new(7, 9, 8), new(13, 15, 14)]);
        double[] caps = [.1, .1, .1, .1];
        double[] previous = [0, 0, 0, sign * .004];
        var q = new SurfaceContactSolver(faces, caps).Solve(p, X, Y, [inside, outside], previous);
        var reverse = new SurfaceContactSolver([faces[1], faces[0]], caps).Solve(p, X, Y, [outside, inside], previous);
        Assert.Equal(q.Positions, reverse.Positions);
        AssertClear(q.Positions, p[4..10]);
        Assert.Equal(previous[3], q.Offsets[3]);
    }

    [Theory]
    [InlineData(.2, .2, .05, 0)]
    [InlineData(.2, .2, .05, 1e-8)]
    [InlineData(.2, .2, .05, 1e-10)]
    [InlineData(.5, .5, .04, 0)]
    [InlineData(.2, .2, -.05, 0)]
    [InlineData(.5, .5, -.04, 0)]
    public void OneSidedContactNextToAPinchKeepsItsDepth(double u, double v, double depth, double shift)
    {
        Point3[] pose = [default, X, Y, X + Y,
            new(u, v, depth), new(u - .01, v, 0), new(u, v - .01, 0),
            new(1, 1, .01), new(.99, 1, .01), new(1, .99, .01),
            new(1 - shift, 1, -.01), new(.99 - shift, 1, -.01), new(1 - shift, .99, -.01)];
        Surface patch = depth > 0 ? new(Side.Inside, [new(4, 5, 6)]) : new(Side.Outside, [new(4, 6, 5)]);
        var solver = new SurfaceContactSolver([new(0, 1, 2), new(1, 3, 2)], [.1, .1, .1, .1]);
        var result = solver.Solve(pose, X, Y, [patch, new(Side.Inside, [new(7, 8, 9)]),
            new(Side.Outside, [new(10, 12, 11)])]);
        var q = result.Positions;
        Assert.Equal(depth, (1 - u - v) * q[0].Z + u * q[1].Z + v * q[2].Z, 12);
        Assert.Equal(0, q[3].Z);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void OffsetOverlappingPatchesDoNotSuppressASeparateContactOnTheSameFace(int sign)
    {
        static Point3[] Patch(double u, double v, double z) =>
            [new(u, v, z), new(u + .02, v, z), new(u, v + .02, z)];
        Point3[] p = [default, X, Y, .. Patch(.7, .1, .01), .. Patch(.705, .105, -.01),
            .. Patch(.1, .1, sign * .02)];
        var solver = new SurfaceContactSolver(Triangle, [.1, .1, .1]);
        Surface outside = new(Side.Outside, [new(6, 8, 7)]);
        Surface patch = sign > 0 ? new(Side.Inside, [new(9, 10, 11)]) : new(Side.Outside, [new(9, 11, 10)]);
        var q = solver.Solve(p, X, Y, [Inside, outside, patch]);
        Assert.Equal(q.Offsets, solver.Solve(p, X, Y, [patch, outside, Inside]).Offsets);
        AssertClear(q.Positions, p[9..]);
        foreach (var point in p[3..9])
        {
            double z = (1 - point.X - point.Y) * q.Offsets[0] + point.X * q.Offsets[1] + point.Y * q.Offsets[2];
            Assert.InRange(z, -.01 - 1e-7, .01 + 1e-7);
        }
    }

    [Fact]
    public void FeasibleLayerOnTheSameFaceDoesNotInheritAnUnrelatedPinchAllowance()
    {
        static Point3[] Patch(double u, double z) =>
            [new(u, .15, z), new(u + .01, .15, z), new(u, .16, z)];
        Point3[] p = [default, X, Y, .. Patch(.15, .01), .. Patch(.15, -.01),
            .. Patch(.7, .005), .. Patch(.7, .02)];
        Surface inside = new(Side.Inside, [new(3, 4, 5), new(9, 10, 11)]);
        Surface outside = new(Side.Outside, [new(6, 8, 7), new(12, 14, 13)]);
        var solver = new SurfaceContactSolver(Triangle, [.1, .1, .1]);
        var q = solver.Solve(p, X, Y, [inside, outside]).Positions;
        foreach (var point in p[9..12])
        {
            double z = (1 - point.X - point.Y) * q[0].Z + point.X * q[1].Z + point.Y * q[2].Z;
            Assert.InRange(z, .005 - 1e-7, .02 + 1e-7);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void LargeSurfaceSpanningAPinchStillBoundsTheClearLayer(int sign)
    {
        double height = sign > 0 ? .01 : .02;
        double limit = sign > 0 ? .02 : .005;
        double pinch = sign > 0 ? -.01 : .03;
        Point3[] p = [default, X, Y,
            new(.05, .05, height), new(.85, .05, height), new(.05, .85, height),
            new(.15, .15, pinch),
            new(.16, .15, pinch), new(.15, .16, pinch),
            new(.7, .15, limit), new(.71, .15, limit), new(.7, .16, limit)];
        Surface large = sign > 0 ? Inside : Outside;
        Surface small = sign > 0 ? new(Side.Outside, [new(6, 8, 7), new(9, 11, 10)]) :
            new(Side.Inside, [new(6, 7, 8), new(9, 10, 11)]);
        var solver = new SurfaceContactSolver(Triangle, [.1, .1, .1]);
        var q = solver.Solve(p, X, Y, [large, small]).Positions;
        Assert.Equal(q, solver.Solve(p, X, Y, [small, large]).Positions);
        foreach (var point in p[9..])
        {
            double z = (1 - point.X - point.Y) * q[0].Z + point.X * q[1].Z + point.Y * q[2].Z;
            Assert.InRange(z, Math.Min(height, limit) - 1e-7, Math.Max(height, limit) + 1e-7);
        }
    }

    [Theory]
    [InlineData(false, 1, false)]
    [InlineData(false, -1, false)]
    [InlineData(true, 1, false)]
    [InlineData(true, -1, false)]
    [InlineData(false, 1, true)]
    [InlineData(true, 1, true)]
    public void CrossingSurfacesBoundBothSidesOfTheIntersection(bool adjacent, int sign, bool clipped)
    {
        double slope = adjacent ? .05 : .06;
        Point3[] points = adjacent ? [default, X, Y, X + Y] : [default, X, Y];
        Face[] faces = adjacent ? [new(0, 1, 2), new(1, 3, 2)] : Triangle;
        int n = points.Length;
        double end = adjacent ? 1.55 : .85;
        Point3[] sheet = clipped ? [new(.05, .05, 0), new(end, .05, 0), new(.05, end, 0)] :
            [new(-1, -1, 0), new(4, -1, 0), new(-1, 4, 0)];
        Point3[] pose = [.. points, .. sheet.Select(p => p + new Point3(0, 0, sign * .01)),
            .. sheet.Select(p => p + new Point3(0, 0, sign * (-.02 + slope * p.X)))];
        Surface At(int i, int side) => side > 0 ? new(Side.Inside, [new(i, i + 1, i + 2)]) :
            new(Side.Outside, [new(i, i + 2, i + 1)]);
        var solver = new SurfaceContactSolver(faces, Enumerable.Repeat(.1, n).ToArray());
        Surface[] surfaces = [At(n, sign), At(n + 3, -sign)];
        var q = solver.Solve(pose, X, Y, surfaces).Positions;
        void Check(double u, double v)
        {
            double z = u + v <= 1 ? (1 - u - v) * q[0].Z + u * q[1].Z + v * q[2].Z :
                (1 - v) * q[1].Z + (1 - u) * q[2].Z + (u + v - 1) * q[3].Z;
            double limit = -.02 + slope * u;
            Assert.InRange(sign * z, Math.Min(.01, limit) - 1e-7, Math.Max(.01, limit) + 1e-7);
        }
        void CheckLayer()
        {
            Check(.70, .15);
            Check(.03 / slope, .1);
            if (adjacent)
            {
                Check(.75, .4);
                Check(.03 / slope, .8);
            }
        }
        CheckLayer();
        q = solver.Solve(pose, X, Y, surfaces, new double[n]).Positions;
        CheckLayer();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void SegmentClippingDoesNotCreateAnotherHistoryAnchor(int sign)
    {
        Point3[] p = [default, X, Y, X + Y,
            new(0, 0, sign * .01), new(2, 0, sign * .01), new(0, 2, sign * .01),
            new(0, 0, sign * -.02), new(2, 0, sign * -.02), new(0, 2, sign * .10)];
        Segment strip = new(new(.125, 0, 0), new(.875, 0, 0));
        Surface At(int i, int side) => side > 0 ? new(Side.Inside, [new(i, i + 1, i + 2)], strip) :
            new(Side.Outside, [new(i, i + 2, i + 1)], strip);
        var solver = new SurfaceContactSolver([new(0, 1, 2), new(2, 1, 3)], [.1, .1, .1, .1]);
        var q = solver.Solve(p, X, Y, [At(4, sign), At(7, -sign)], new double[4]).Positions;
        // z = .02y (before reflection) satisfies both sides and holds y = 0.
        foreach (double u in new[] { .125, .875 })
        {
            double z = u < .5 ? (.5 - u) * q[0].Z + u * q[1].Z + .5 * q[2].Z :
                .5 * q[1].Z + (1 - u) * q[2].Z + (u - .5) * q[3].Z;
            Assert.InRange(sign * z, .01 - 1e-7, .01 + 1e-7);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void OccludedSurfaceDoesNotDislodgeTheArrivalSide(int sign)
    {
        Point3[] Patch(double z) => [new(.25, .125, sign * z), new(.5, .125, sign * z), new(.25, .375, sign * z)];
        Point3[] p = [default, X, Y, .. Patch(.02), .. Patch(.01), .. Patch(-.01)];
        Surface At(int i, int side) => side > 0 ? new(Side.Inside, [new(i, i + 1, i + 2)]) :
            new(Side.Outside, [new(i, i + 2, i + 1)]);
        var solver = new SurfaceContactSolver(Triangle, [.1, .1, .1]);
        double[] previous = [sign * .015, sign * .015, sign * .015];
        Surface deep = At(3, sign), hidden = At(6, sign), other = At(9, -sign);
        Assert.Equal(previous, solver.Solve(p, X, Y, [deep, other], previous).Offsets);
        Assert.Equal(previous, solver.Solve(p, X, Y, [hidden, other, deep], previous).Offsets);
        Assert.Equal(previous, solver.Solve(p, X, Y, [deep, other, hidden], previous).Offsets);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void LocalPinchKeepsTheSurroundingOneSidedSurface(int sign)
    {
        double z = sign * .01;
        Point3[] p = [default, X, Y,
            new(.05, .05, z), new(.85, .05, z), new(.05, .85, z),
            new(.15, .15, -z), new(.16, .15, -z), new(.15, .16, -z)];
        Surface large = sign > 0 ? Inside : Outside;
        Surface small = sign > 0 ? new(Side.Outside, [new(6, 8, 7)]) : new(Side.Inside, [new(6, 7, 8)]);
        var solver = new SurfaceContactSolver(Triangle, [.1, .1, .1]);
        var q = solver.Solve(p, X, Y, [large, small]).Positions;
        AssertClear(q, p[3..6]);
        Assert.Equal(q, solver.Solve(p, X, Y, [small, large]).Positions);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(-1, 0)]
    [InlineData(1, 1)]
    [InlineData(-1, 1)]
    public void TightLimitAtOneCornerDoesNotDiscardDistantPressure(int sign, int limited)
    {
        double z = sign * .01;
        Point3[] p = [default, X, Y,
            new(.05, .05, z), new(.85, .05, z), new(.05, .85, z),
            new(.15, .15, -z), new(.16, .15, -z), new(.15, .16, -z)];
        Surface large = sign > 0 ? Inside : Outside;
        Surface small = sign > 0 ? new(Side.Outside, [new(6, 8, 7)]) : new(Side.Inside, [new(6, 7, 8)]);
        double[] caps = [.1, .1, .1];
        caps[limited] = .005;
        var solver = new SurfaceContactSolver(Triangle, caps);
        var q = solver.Solve(p, X, Y, [large, small]).Positions;
        Assert.Equal(q, solver.Solve(p, X, Y, [small, large]).Positions);
        double Height(double u, double v) => sign * ((1 - u - v) * q[0].Z + u * q[1].Z + v * q[2].Z);
        for (int i = 0; i < 3; i++) Assert.InRange(Math.Abs(q[i].Z), 0, caps[i]);
        foreach (var corner in p[6..])
            Assert.InRange(Height(corner.X, corner.Y), -.01 - 1e-7, .01 + 1e-7);
        Assert.True(Height(.70, .15) >= .01 - 1e-7, $"Heights {q[0].Z}, {q[1].Z}, {q[2].Z}");
        Assert.True(Height(.05, .85) >= .01 - 1e-7);
        // With B limited, (0, .005, .045) clears the interior witness but
        // gives .0065 at this corner. Even the maximum is below .01:
        // .69 A + .15 B + .16 C <= .01, B <= .005, C <= .1.
        double reachable = limited == 0 ? .01 : .0065;
        Assert.True(Height(.85, .05) >= reachable - 1e-7);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(-1, false)]
    [InlineData(1, true)]
    [InlineData(-1, true)]
    public void TightLimitStillAllowsPartialCorrectionOfACrossingLayer(int sign, bool adjacent)
    {
        Point3[] cloth = adjacent ? [default, X, Y, X + Y] : [default, X, Y];
        int n = cloth.Length;
        Point3[] p = [.. cloth,
            new(0, 0, sign * .01), new(2, 0, sign * .01), new(0, 2, sign * .01),
            new(0, 0, sign * -.02), new(2, 0, sign * .10), new(0, 2, sign * -.02)];
        Surface At(int i, int side) => side > 0 ? new(Side.Inside, [new(i, i + 1, i + 2)]) :
            new(Side.Outside, [new(i, i + 2, i + 1)]);
        Face[] faces = adjacent ? [new(0, 1, 2), new(2, 1, 3)] : Triangle;
        double[] limits = adjacent ? [.1, .005, .1, .1] : [.1, .005, .1];
        var solver = new SurfaceContactSolver(faces, limits);
        Surface first = At(n, sign), second = At(n + 3, -sign);
        var q = solver.Solve(p, X, Y, [first, second]).Positions;
        Assert.Equal(q, solver.Solve(p, X, Y, [second, first]).Positions);
        // At A and C the inverted interval ends at .01. At B the cap
        // is .005. These three upper bounds can all be reached together.
        Assert.InRange(sign * q[0].Z, .01 - 1e-7, .01 + 1e-7);
        Assert.InRange(sign * q[1].Z, .005 - 1e-7, .005);
        Assert.InRange(sign * q[2].Z, .01 - 1e-7, .01 + 1e-7);
        if (adjacent) Assert.InRange(sign * q[3].Z, .01 - 1e-7, .04 + 1e-7);
        var initial = solver.Solve(p, X, Y, [first, second], new double[n]);
        Assert.Equal(q, initial.Positions);
        foreach (double entry in new[] { .001, 1.1e-7, 8e-7 })
        {
            var prior = Enumerable.Repeat(sign * entry, n).ToArray();
            var sameSide = solver.Solve(p, X, Y, [first, second], prior);
            for (int i = 0; i < 3; i++)
                Assert.InRange(Math.Abs(q[i].Z - sameSide.Positions[i].Z), 0, 1e-7);
        }
        var held = solver.Solve(p, X, Y, [first, second], q.Select(point => point.Z).ToArray());
        for (int i = 0; i < 3; i++)
            Assert.InRange(Math.Abs(q[i].Z - held.Positions[i].Z), 0, 1e-7);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void HistoryDoesNotSuppressSeparateOpposingContactsAtATightCap(int sign)
    {
        double depth = sign * .01;
        Point3[] p = [default, X, Y,
            new(.1, .1, depth), new(.11, .1, depth), new(.1, .11, depth),
            new(.7, .1, -depth), new(.71, .1, -depth), new(.7, .11, -depth)];
        Surface first = sign > 0 ? Inside : Outside;
        Surface second = sign > 0 ? new(Side.Outside, [new(6, 8, 7)]) : new(Side.Inside, [new(6, 7, 8)]);
        var solver = new SurfaceContactSolver(Triangle, [.1, .005, .1]);
        var q = solver.Solve(p, X, Y, [first, second]).Positions;
        Assert.Equal(q, solver.Solve(p, X, Y, [second, first], [0, 0, 0]).Positions);
        Assert.Equal(q, solver.Solve(p, X, Y, [first, second], [.003, -.002, .004]).Positions);
        double Height(double x) => sign * ((.9 - x) * q[0].Z + x * q[1].Z + .1 * q[2].Z);
        Assert.True(Height(.1) > 0);
        Assert.True(Height(.7) < 0);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void CrossingBetweenSatisfiedCornersStillConstrainsTheLayer(int sign)
    {
        Point3[] p = [default, X, Y,
            new(0, 0, -.01 * sign), new(1, 0, .03 * sign), new(0, 1, -.01 * sign),
            default, X, Y];
        Surface slope = sign > 0 ? Inside : Outside;
        Surface level = sign > 0 ? new(Side.Outside, [new(6, 8, 7)]) : new(Side.Inside, [new(6, 7, 8)]);
        double h = sign * .005;
        double[] previous = [-h, h, -h];
        var solver = new SurfaceContactSolver(Triangle, [.1, .1, .1]);
        var q = solver.Solve(p, X, Y, [slope, level], previous).Positions;
        Assert.Equal(q, solver.Solve(p, X, Y, [level, slope], previous).Positions);
        Assert.InRange(Math.Abs(q[1].Z - h), 0, 1e-7);
        foreach (int i in new[] { 0, 2 })
        {
            Assert.InRange(sign * (.8 * q[i].Z + .2 * q[1].Z), -.002 - 1e-7, 1e-7);
            Assert.InRange(Math.Abs(.75 * q[i].Z + .25 * q[1].Z), 0, 1e-7);
        }
    }

    [Theory]
    [InlineData(1, 0, -1)]
    [InlineData(-1, 0, -1)]
    [InlineData(1, .003, -1)]
    [InlineData(-1, .003, -1)]
    [InlineData(1, 0, 1)]
    [InlineData(-1, 0, 1)]
    [InlineData(1, 0, 0)]
    [InlineData(-1, 0, 2)]
    public void IntersectingSeamsBoundAFeasibleInteriorIsland(int sign, double level, int limited)
    {
        Point3[] p = [default, X, Y, .. Enumerable.Range(0, 4).SelectMany(i =>
            new[] { default(Point3), X, Y }.Select((v, j) =>
                v + new Point3(0, 0, sign * (level + (i == 3 ? 0 : i == j ? .035 : -.025)))))];
        Surface Patch(int i, int side) => side > 0 ? new(Side.Inside, [new(i, i + 1, i + 2)]) :
            new(Side.Outside, [new(i, i + 2, i + 1)]);
        Surface[] surfaces = [Patch(3, sign), Patch(6, sign), Patch(9, sign), Patch(12, -sign)];
        double[] caps = [.1, .1, .1];
        if (limited >= 0) caps[limited] = .005;
        var solver = new SurfaceContactSolver(Triangle, caps);
        double[] previous = Enumerable.Repeat(sign * (level + .005), 3).ToArray();
        var q = solver.Solve(p, X, Y, surfaces, previous).Positions;
        Assert.Equal(q, solver.Solve(p, X, Y, surfaces.Reverse().ToArray(), previous).Positions);
        // The three equal-height corners have barycentrics (5, 5, 2) / 12
        // and permutations thereof. The entire interior must remain clear.
        double sum = q.Sum(v => v.Z);
        Assert.InRange(sign * sum / 3, level - .005 - 1e-7, level + 1e-7);
        foreach (var v in q)
            Assert.InRange(Math.Abs(sign * (5 * sum - 3 * v.Z) / 12 - level), 0, 1e-7);
    }

    [Fact]
    public void TiltedPinchUsesTheHeightAtEachCorner()
    {
        static double Floor(double x) => -.01 + .004 * x;
        Point3[] p = [default, X, Y,
            new(.04, .04, Floor(.04)), new(.87, .04, Floor(.87)), new(.04, .87, Floor(.04)),
            new(.11, .13, -.027), new(.14, .13, -.027), new(.11, .17, -.027),
            new(.65, .12, .002), new(.70, .12, .002), new(.65, .15, .002)];
        Surface outside = new(Side.Outside, [new(6, 8, 7), new(9, 11, 10)]);
        var solver = new SurfaceContactSolver(Triangle, [.1, .1, .1]);
        var q = solver.Solve(p, X, Y, [Inside, outside]).Positions;
        foreach (var point in p[6..])
        {
            double z = (1 - point.X - point.Y) * q[0].Z + point.X * q[1].Z + point.Y * q[2].Z;
            double floor = Floor(point.X);
            Assert.InRange(z, Math.Min(floor, point.Z) - 1e-7, Math.Max(floor, point.Z) + 1e-7);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void CloseOppositeContactsAcrossAnEdgeUseBothFaces(int sign)
    {
        Point3[] p = [default, X, Y, X + Y,
            new(.45, .45, sign * .01), new(.44, .45, sign * .01), new(.45, .44, sign * .01),
            new(.55, .55, -sign * .01), new(.56, .55, -sign * .01), new(.55, .56, -sign * .01)];
        Surface first = sign > 0 ? new(Side.Inside, [new(4, 5, 6)]) : new(Side.Outside, [new(4, 6, 5)]);
        Surface second = sign > 0 ? new(Side.Outside, [new(7, 9, 8)]) : new(Side.Inside, [new(7, 8, 9)]);
        var solver = new SurfaceContactSolver([new(0, 1, 2), new(1, 3, 2)], [.1, .1, .1, .1]);
        var q = solver.Solve(p, X, Y, [first, second]).Positions;
        var reverse = new SurfaceContactSolver([new(1, 3, 2), new(0, 1, 2)], [.1, .1, .1, .1]);
        Assert.Equal(q, reverse.Solve(p, X, Y, [second, first]).Positions);
        AssertClear(q, p[4..7]);
        foreach (var point in p[7..])
        {
            double z = (1 - point.Y) * q[1].Z + (1 - point.X) * q[2].Z + (point.X + point.Y - 1) * q[3].Z;
            Assert.True(Math.Sign(point.Z) * (point.Z - z) <= 1e-7);
        }
    }

    [Fact]
    public void InitiallyClearOppositeSurfaceCanBlockTheProposedMove()
    {
        var solver = new SurfaceContactSolver(Triangle, [1, 1, 1]);
        Point3[] pose = [.. Pose(.1), .. Pose(.04)[3..]];
        var result = solver.Solve(pose, X, Y, [Inside, new(Side.Outside, [new(6, 8, 7)])]);
        Assert.All(result.Offsets, d => Assert.Equal(.04, d, 12));
    }

    [Fact]
    public void PinchAllowanceStopsAtTheFirstRingOfNeighbors()
    {
        // Vertex 0 is squeezed. Its neighbor 1 is tangent on both sides, while
        // vertex 3 across the diagonal has an independent feasible contact.
        Face[] faces = [new(0, 1, 2), new(2, 1, 3)];
        var solver = new SurfaceContactSolver(faces, [.08, .08, .08, .08]);
        var lower = new Surface(Side.Inside, [new(4, 5, 6), new(6, 5, 7)]);
        var upper = new Surface(Side.Outside, [new(8, 10, 9), new(10, 11, 9)]);
        foreach (double side in new[] { -.002, .002 })
        {
            Point3[] p = [default, X, Y, X + Y,
                new(0, 0, .02), new(1, 0, side), new(0, 1, 0), new(1, 1, .01),
                new(0, 0, -.02), new(1, 0, side), new(0, 1, 0), new(1, 1, .04)];
            var q = solver.Solve(p, X, Y, [lower, upper], [.016, 0, 0, 0]);
            Assert.Equal(.016, q.Offsets[0], 12);
            Assert.Equal(0, q.Offsets[1]);
            Assert.Equal(.01, q.Offsets[3], 12);
        }
    }

    [Fact]
    public void InvalidGeometryAndOffsetsAreRejectedEvenOnClearSteps()
    {
        Assert.Throws<ArgumentException>(() => new SurfaceContactSolver(Triangle, [0, double.NaN, 0]));
        Assert.Throws<InvalidDataException>(() => new SurfaceContactSolver([new(0, 1, 2), new(0, 1, 3)], [1, 1, 1, 1]));
        var solver = new SurfaceContactSolver(Triangle, [0, 1, 1]);
        var pose = Pose(0);
        Assert.Throws<ArgumentException>(() => solver.Solve(pose, X, Y, [], [.5, 0, 0]));
        Assert.Throws<ArgumentException>(() => solver.Solve(Pose(double.NaN), X, Y, []));
        Assert.Throws<InvalidDataException>(() => solver.Solve(pose, X, X, []));
        Assert.Throws<InvalidDataException>(() => solver.Solve(pose, Y, X, []));
        Assert.Throws<InvalidDataException>(() => solver.Solve(pose, X, Y, [Inside with { Side = 0 }]));
        Assert.Throws<InvalidDataException>(() => solver.Solve(pose, X, Y, [Inside with { Axis = new Segment() }]));
    }
}
