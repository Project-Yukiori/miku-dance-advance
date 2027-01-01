// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Xunit;
using Yukiori.Physics.SurfaceContact;

namespace Mda.Integration.Tests;

public sealed class SurfaceReboundTests
{
    private static readonly Point3 X = new(1, 0, 0), Y = new(0, 1, 0);
    private static readonly Face[] Triangle = [new(0, 1, 2)];
    private static readonly Surface Inside = new(Side.Inside, [new(3, 4, 5)]);
    private static readonly Surface Outside = new(Side.Outside, [new(3, 5, 4)]);

    private static Point3[] Pose(double a, double b, double c) =>
        [default, X, Y, new(0, 0, a), new(1, 0, b), new(0, 1, c)];

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void HoldingDoesNotAccumulateAndFullReleaseEndsOnStep32(int sign)
    {
        var solver = new SurfaceContactSolver(Triangle, [.08, .04, 0]);
        Point3[] pose = Pose(sign * .08, sign * .04, 0);
        Surface[] surfaces = [sign > 0 ? Inside : Outside];
        double[]? last = null;
        for (int step = 0; step < 120; step++)
        {
            var q = solver.SolveWithRebound(pose, X, Y, surfaces, last);
            Assert.Equal(new[] { sign * .08, sign * .04, 0 }, q.Offsets);
            last = q.Offsets;
        }
        // The geometric path and cold L1 calls never borrow another run's history.
        Assert.Equal(pose[..3], solver.Solve(pose, X, Y, [], last).Positions);
        Assert.Equal(pose[..3], solver.SolveWithRebound(pose, X, Y, []).Positions);
        for (int step = 1; step <= 35; step++)
        {
            var q = solver.SolveWithRebound(pose, X, Y, [], last);
            double ratio = Math.Pow(Math.Max(0, 32 - step) / 32d, 2);
            Assert.Equal(sign * .08 * ratio, q.Offsets[0], 14);
            Assert.Equal(sign * .04 * ratio, q.Offsets[1], 14);
            Assert.Equal(Y, q.Positions[2]);
            if (step >= 32) Assert.Equal(pose[..3], q.Positions);
            last = q.Offsets;
        }
    }

    [Fact]
    public void SlidingLoadLeavesOnlyALocalTailAndReversalTakesEffectImmediately()
    {
        var solver = new SurfaceContactSolver(Triangle, [.08, .08, .08]);
        var first = solver.SolveWithRebound(Pose(-.02, 0, 0), X, Y, [Outside]);
        var next = solver.SolveWithRebound(Pose(0, -.04, 0), X, Y, [Outside], first.Offsets);
        Assert.Equal(-.08 * 225 / 1024, next.Offsets[0], 14);
        Assert.Equal(new Point3(1, 0, -.04), next.Positions[1]);
        Assert.Equal(Y, next.Positions[2]);
        Assert.Equal(-.02, first.Offsets[0]);
        var reverse = solver.SolveWithRebound(Pose(.003, 0, 0), X, Y, [Inside], next.Offsets);
        Assert.Equal(.003, reverse.Offsets[0], 14);
        Assert.Equal(0, reverse.Offsets[1]); // Now blocked by the inside surface.
    }

    [Fact]
    public void ResidualUsesTheNewFrameAndFollowsTheUncorrectedPose()
    {
        var solver = new SurfaceContactSolver(Triangle, [.08, .08, 0]);
        var first = solver.SolveWithRebound(Pose(-.02, 0, 0), X, Y, [Outside]);
        var last = first.Offsets;
        for (int step = 1; step <= 16; step++)
        {
            double angle = step * Math.PI / 16;
            var tangent = new Point3(Math.Cos(angle), 0, Math.Sin(angle));
            var origin = new Point3(step, -step, step / 2d);
            Point3[] pose = [origin, origin + tangent, origin + Y];
            var q = solver.SolveWithRebound(pose, tangent, Y, [], last);
            double depth = -.08 * Math.Pow((16 - step) / 32d, 2);
            var delta = q.Positions[0] - origin;
            Assert.Equal(0, delta.Dot(tangent), 13);
            Assert.Equal(0, delta.Y);
            Assert.Equal(depth, delta.Dot(tangent.Cross(Y)), 13);
            Assert.Equal(pose[1..], q.Positions[1..]);
            last = q.Offsets;
        }
    }

    [Fact]
    public void OnlyExcessOverCurrentPressureIsReducedWhenThePoseShrinks()
    {
        var solver = new SurfaceContactSolver(Triangle, [.08, .08, .08]);
        var first = solver.SolveWithRebound(Pose(.08, 0, 0), X, Y, [Inside]);
        Point3[] pose = [default, .02 * X, Y, new(0, 0, .004), .02 * X, Y];
        var q = solver.SolveWithRebound(pose, X, Y, [Inside], first.Offsets);
        Assert.InRange(q.Offsets[0], .004, .02 * Math.Sqrt(1.15 * 1.15 - 1));
        Assert.True(q.Offsets[0] > .004);
        Assert.Equal(pose[1..3], q.Positions[1..]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void InteriorClearanceClipsOnlyTheContributingTail(int sign)
    {
        var solver = new SurfaceContactSolver(Triangle, [.08, .08, .08]);
        // A small stop at the midpoint of AB, extending towards B and away from C.
        double z = sign * .005;
        Point3[] pose = [default, X, Y, new(.5, 0, z), new(.5, -.01, z), new(.51, 0, z)];
        var q = solver.SolveWithRebound(pose, X, Y, [sign > 0 ? Outside : Inside],
            [sign * .02, 0, sign * .02]);
        Assert.Equal(z, q.Offsets[0] / 2, 14);
        Assert.Equal(0, q.Offsets[1]);
        Assert.Equal(sign * .08 * 225 / 1024, q.Offsets[2], 14);
    }

    [Fact]
    public void OneBoundCannotSpendClearanceProvidedByAnOffsetAnotherBoundRemoves()
    {
        var solver = new SurfaceContactSolver(Triangle, [.08, .08, .08]);
        Point3[] pose = [default, X, Y, new(.5, 0, 0), new(.51, 0, 0), new(.5, .01, 0),
            X, new(.99, 0, 0), new(.99, .01, 0)];
        Surface stop = new(Side.Inside, [new(6, 8, 7)]);
        var a = solver.SolveWithRebound(pose, X, Y, [Outside, stop], [.02, -.02, 0]);
        var b = solver.SolveWithRebound(pose, X, Y, [stop, Outside], [.02, -.02, 0]);
        Assert.Equal(pose[..3], a.Positions);
        Assert.Equal(a.Offsets, b.Offsets);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(-1, true)]
    [InlineData(1, false)]
    [InlineData(-1, false)]
    public void ClearOppositeMovingAcrossTheLimitDoesNotSwitchTheWholePanel(int sign, bool sideways)
    {
        var solver = new SurfaceContactSolver([new(0, 1, 2), new(2, 1, 3)], [.08, .08, .08, .08]);
        static Point3[] Patch(double z, double x) => [new(x, .2, z), new(x + .1, .2, z), new(x, .3, z)];
        Surface At(int i, int direction) => direction > 0 ? new(Side.Inside, [new(i, i + 1, i + 2)]) :
            new(Side.Outside, [new(i, i + 2, i + 1)]);
        double[]? last = null;
        for (int step = 0; step < 8; step++)
        {
            double delta = step % 2 == 0 ? -1e-6 : 1e-6;
            var stop = sideways ? Patch(sign * .047, .3 + delta) : Patch(sign * (.08 + delta), .2);
            Point3[] p = [default, X, Y, X + Y, .. Patch(sign * .032, .2), .. stop];
            var q = solver.SolveWithRebound(p, X, Y, [At(4, sign), At(7, -sign)], last);
            if (last != null)
                for (int i = 0; i < 4; i++) Assert.InRange(Math.Abs(q.Offsets[i] - last[i]), 0, .000002);
            last = q.Offsets;
        }
    }

    [Fact]
    public void RotatingACoincidentGridPreservesTheSlidingPressureProfile()
    {
        const int width = 17, count = width * 7;
        var faces = Enumerable.Range(0, count - width).Where(i => i % width != width - 1)
            .SelectMany(i => new[] { new Face(i, i + 1, i + width + 1), new Face(i, i + width + 1, i + width) })
            .ToArray();
        var solver = new SurfaceContactSolver(faces, Enumerable.Repeat(.08, count).ToArray());
        var surface = new Surface(Side.Inside, Array.ConvertAll(faces, f => new Face(count + f.A, count + f.B, count + f.C)));
        double[]? last = null;
        for (int t = 145; t <= 168; t++)
        {
            double angle = Math.PI * (t - 144) / 48;
            var tangent = new Point3(Math.Cos(angle), 0, Math.Sin(angle));
            var origin = new Point3(t / 20d, t / 40d, -t / 30d);
            var pose = new Point3[2 * count];
            double Depth(int i, int step)
            {
                double dx = i % width - 4 - (step - 120) / 6d, dy = i / width - 3;
                return .06 * Math.Pow(Math.Max(0, 1 - (dx * dx + dy * dy) / 9), 2);
            }
            for (int i = 0; i < count; i++)
            {
                pose[i] = origin + (i % width) * tangent + (i / width) * Y;
                pose[i + count] = pose[i] + Depth(i, t) * tangent.Cross(Y);
            }
            var q = solver.SolveWithRebound(pose, tangent, Y, [surface], last);
            for (int i = 0; i < count; i++)
            {
                double expected = 0;
                for (int step = 145; step <= t; step++)
                {
                    double root = Math.Sqrt(Depth(i, step) / .08) - (t - step) / 32d;
                    expected = Math.Max(expected, .08 * Math.Pow(Math.Max(0, root), 2));
                }
                Assert.Equal(expected, q.Offsets[i], 10);
            }
            last = q.Offsets;
        }
    }

    [Fact]
    public void RejectsInvalidHistoryEvenWithoutContact()
    {
        var solver = new SurfaceContactSolver(Triangle, [0, .04, .08]);
        foreach (double[] invalid in new double[][] { [], [.01, 0, 0], [0, .041, 0], [0, 0, double.NaN] })
            Assert.Throws<ArgumentException>(() => solver.SolveWithRebound([default, X, Y], X, Y, [], invalid));
    }

    [Theory]
    [InlineData(3, 3, .096)]
    [InlineData(3.5, 3.5, .096)]
    [InlineData(3 + 2d / 3, 3 + 1d / 3, .096)]
    [InlineData(3.25, 3.125, .024)]
    public void OpposingPyramidsHoldArrivalSideAcrossVerticesEdgesAndFaces(double x, double y, double slope)
    {
        var flat = Enumerable.Range(0, 49).Select(i => new Point3(i % 7, i / 7, 0)).ToArray();
        var faces = Enumerable.Range(0, 42).Where(i => i % 7 != 6)
            .SelectMany(i => new[] { new Face(i, i + 1, i + 8), new Face(i, i + 8, i + 7) }).ToArray();
        var limits = Enumerable.Range(0, 49).Select(i => i < 42 ? .08 : 0).ToArray();
        var solver = new SurfaceContactSolver(faces, limits);

        foreach (int lead in new[] { -1, 1 })
        {
            double[] last = new double[49], closed = [];
            for (int step = 0; step <= 100; step++)
            {
                var points = flat.ToList();
                var surfaces = Press(points, x, y, slope, step, lead);
                var q = solver.SolveWithRebound(points.ToArray(), X, Y, surfaces, last);
                Array.Reverse(surfaces);
                var reverse = solver.SolveWithRebound(points.ToArray(), X, Y, surfaces, last);
                Assert.Equal(q.Offsets, reverse.Offsets);
                Assert.Equal(q.Positions, reverse.Positions);
                Assert.Equal(flat[42..], q.Positions[42..]);
                for (int i = 0; i < last.Length; i++)
                {
                    Assert.Equal(flat[i] with { Z = q.Offsets[i] }, q.Positions[i]);
                    Assert.InRange(Math.Abs(q.Offsets[i] - last[i]), 0, .005);
                    if (step >= 68 && last[i] != 0) Assert.True(Math.Abs(q.Offsets[i]) < Math.Abs(last[i]));
                }
                // The apex is in the triangle with indices 24, 25, 32.
                double height = (4 - x) * q.Offsets[24] + (x - y) * q.Offsets[25] + (y - 3) * q.Offsets[32];
                if (step < 68) Assert.Equal(lead * .002 * Math.Min(8, step), height, 10);
                if (step == 16) closed = q.Offsets;
                if (step is >= 17 and <= 58)
                    for (int i = 0; i < last.Length; i++) Assert.Equal(closed[i], q.Offsets[i], 10);
                if (step == 68) Assert.Equal(lead * .01384205702250021, height, 12);
                if (step >= 82) Assert.Equal(flat, q.Positions);
                last = q.Offsets;
            }
        }
    }

    private static Surface[] Press(List<Point3> points, double x, double y, double slope, int step, int lead)
    {
        if (step >= 68) return [];
        int t = step <= 25 ? step : 75 - step;
        double upper = -.002 * Math.Min(8, t), lower = (-48 + 4 * Math.Max(0, t - 8)) / 1000d;
        if (lead > 0) (upper, lower) = (-lower, -upper);
        // Identical input for both histories, swapping the deeper side on every step.
        if (step is >= 26 and <= 49)
            (upper, lower) = step % 2 == 0 ? (-.016, .020) : (-.020, .016);

        Surface Pyramid(double z, Side side)
        {
            int i = points.Count;
            points.Add(new(x, y, z));
            foreach (var (a, b) in new[] { (-2, -2), (2, -2), (2, 2), (-2, 2) })
                points.Add(new(x + a, y + b, z - (int)side * 2 * slope));
            var faces = Enumerable.Range(0, 4)
                .Select(j => new Face(i, i + 1 + (j + 4 - (int)side) % 4, i + 1 + j)).ToArray();
            return new(side, faces);
        }

        return [Pyramid(upper, Side.Outside), Pyramid(lower, Side.Inside)];
    }
}
