// Copyright (c) 2027 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Text.Json;
using Xunit;
using Yukiori.Formats;
using Yukiori.Physics.SurfaceContact;

namespace Yukiori.Application.Tests;

public sealed class PmxContactContinuityTests
{
    private const int Sheet = 35, Faces = 48, Hem = 31;
    private const float Entry = 1f / 64, Clear = -1f / 8, Gap = 1f / 32;
    private static readonly Vector3 Outward = -Vector3.UnitX;

    [Theory]
    [InlineData(ContactMode.Off, true, 1)]
    [InlineData(ContactMode.Off, true, -1)]
    [InlineData(ContactMode.Standard, true, 1)]
    [InlineData(ContactMode.Standard, true, -1)]
    [InlineData(ContactMode.Standard, false, 1)]
    [InlineData(ContactMode.Enhanced, false, 1)]
    [InlineData(ContactMode.Enhanced, false, -1)]
    public void PinchKeepsArrivalSideThroughTurnsUntilRelease(ContactMode mode, bool allow, int side)
    {
        var model = PmxPanelRecognitionTests.Grid(allow: allow, arm: true);
        var options = new JsonSerializerOptions { IncludeFields = true };
        var original = JsonSerializer.Serialize(model, options);
        var pass = PmxContacts.PrepareAutomatic(model, LimbSide.Right, mode);
        bool arm = mode != ContactMode.Off;
        bool leg = mode == ContactMode.Enhanced || (arm && allow);
        if (arm)
        {
            var contact = Assert.Single(pass.Mapping.Contacts, c => c.Shape.Key == new LimbKey(LimbSide.Right, LimbPart.Thigh));
            Assert.All(contact.Panels["0"], face =>
            {
                Assert.Equal(allow ? ContactPermission.Mutual : ContactPermission.Masked, face.Permission);
                Assert.Equal(leg, face.Targets.Count > 0);
            });
        }

        var lining = BindLining(model);
        var straight = PmxContacts.PrepareAutomatic(model, LimbSide.Right, mode);
        float[] Step(int turn, float thigh, float forearm)
        {
            var pose = Pose(thigh, forearm);
            var control = CheckedStep(straight, pose, model.Bones.Select(b => b.Position).ToArray());
            var travel = TurnStep(pass, model, lining, pose, turn, out var result);
            Assert.Equal(control.Positions.ToDictionary(k => k.Key, k => Rotate(k.Value, turn)), result.Positions);
            if (!arm) return travel;
            var panel = Assert.Single(result.Panels);
            Assert.False(panel.Skipped);
            Assert.Equal(leg && thigh > 0, panel.Witnesses.GetValueOrDefault(LimbPart.Thigh) > 0);
            Assert.Equal(forearm > 0, panel.Witnesses[LimbPart.Forearm] > 0);
            Assert.Equal(0, panel.Witnesses.GetValueOrDefault(LimbPart.Palm));
            Assert.Equal(thigh == Clear && forearm == Clear && result.Positions.Count != 0, panel.Releasing);
            Assert.All(result.Positions.Keys, v => Assert.True(v is 23 or 24 or Hem));
            return travel;
        }

        float[] Enter(int turn) => Step(turn, side > 0 ? Entry : Clear, side < 0 ? Entry : Clear);
        var arrival = Enter(0);
        Assert.Equal(leg ? side * Entry : 0, arrival[Hem]);
        // Alternate the pressure bias while the whole rig turns and reverses.
        // Both entry directions see exactly the same conflicting contacts.
        const float bias = 1f / 65536;
        var previous = arrival;
        for (int i = 0; i < 16; i++)
        {
            float delta = i % 2 == 0 ? bias : -bias;
            var held = Step(i < 8 ? i : 16 - i, 2 * Entry + delta, 2 * Entry - delta);
            if (leg)
            {
                Assert.Equal(side, Math.Sign(held[Hem]));
                // At 4/5 of the way from either base corner to the tip the
                // supports coincide. The cloth must pass through that line.
                // A fixed tip thus gives a 4:1 lever on each base corner.
                foreach (int v in new[] { 23, 24 })
                {
                    double residual = .2 * held[v] + .8 * (held[Hem] - delta);
                    Assert.InRange(Math.Abs(residual), 0, 1e-7);
                    if (i > 0) Assert.True(Math.Abs(held[v] - previous[v]) <= 8 * bias);
                }
                if (i > 0) Assert.True(Math.Abs(held[Hem] - previous[Hem]) <= 2 * bias);
            }
            else Assert.Equal(arm ? -(2 * Entry - delta) : 0, held[Hem]);
            previous = held;
        }

        for (int i = 1; i <= 32; i++)
        {
            var tail = Step(i, Clear, Clear);
            if (i == 1 && arm) Assert.True(tail[Hem] * previous[Hem] > 0);
            for (int v = 0; v < Sheet; v++)
            {
                // Square-root decay over 32 steps, at most one float rounding
                // interval of uncertainty between successive replacements.
                Assert.True(Math.Abs(tail[v] - previous[v]) <= .06 * (1 - 31d * 31 / 1024) + 1e-7);
                if (previous[v] == 0) Assert.Equal(0, tail[v]);
                else Assert.InRange(tail[v] / previous[v], 0, 1);
            }
            previous = tail;
        }
        Assert.All(previous, x => Assert.Equal(0, x));
        Assert.Equal(arrival, Enter(1));
        pass.Reset();
        straight.Reset();
        var cold = Step(2, 2 * Entry, 2 * Entry);
        if (arm && !leg) Assert.Equal(-2 * Entry, cold[Hem]);
        else Assert.All(cold, x => Assert.Equal(0, x));
        Assert.Equal(original, JsonSerializer.Serialize(model, options));
    }

    [Theory]
    [InlineData(ContactMode.Off)]
    [InlineData(ContactMode.Standard)]
    [InlineData(ContactMode.Enhanced)]
    public void TurningUnderLoadRespectsBothTravelLimits(ContactMode mode)
    {
        var model = PmxPanelRecognitionTests.Grid(arm: true);
        var pass = PmxContacts.PrepareAutomatic(model, LimbSide.Right, mode);
        var lining = BindLining(model);
        // Load two separate grid triangles beyond both travel budgets.
        var pose = Pose(.125f, Clear);
        pose[38] = pose[9] - Clear * Outward;
        pose[39] = pose[17] - Clear * Outward;
        pose[40] = pose[10] - .125f * Outward;
        for (int turn = 0; turn < 4; turn++)
        {
            var travel = TurnStep(pass, model, lining, pose, turn, out var result);
            if (mode == ContactMode.Off) continue;
            var panel = Assert.Single(result.Panels);
            Assert.False(panel.Skipped);
            Assert.True(panel.Witnesses[LimbPart.Thigh] > 0);
            Assert.True(panel.Witnesses[LimbPart.Forearm] > 0);
            Assert.InRange(travel[Hem], .0599999, .06);
            Assert.InRange(travel[10], -.03, -.0299999);
        }
    }

    [Theory]
    [InlineData(ContactMode.Standard)]
    [InlineData(ContactMode.Enhanced)]
    public void LimitedForearmHasNoTargetEvenWhenThePalmMovesTheHem(ContactMode mode)
    {
        var model = PmxPanelRecognitionTests.Grid(kind: "limitedArm", arm: true);
        var pass = PmxContacts.PrepareAutomatic(model, LimbSide.Right, mode);
        var arm = Assert.Single(pass.Mapping.Contacts, c => c.Shape.Key == new LimbKey(LimbSide.Right, LimbPart.Forearm));
        Assert.Equal(LimbConfidence.Limited, arm.Shape.Location.Confidence);
        Assert.All(arm.Panels["0"], f => Assert.Empty(f.Targets));

        var bones = model.Bones.Select(b => b.Position).ToArray();
        var pose = Pose(Clear, 2 * Entry);
        var full = PmxContacts.PrepareAutomatic(PmxPanelRecognitionTests.Grid(arm: true), LimbSide.Right, mode);
        Assert.Equal(pose[40], CheckedStep(full, pose, bones).Positions[Hem]);
        var alone = CheckedStep(pass, pose, bones);
        Assert.Empty(alone.Positions);
        Assert.DoesNotContain(LimbPart.Forearm, Assert.Single(alone.Panels).Witnesses.Keys);

        // The two tips project to the same hem vertex. The palm can clear
        // its own depth, leaving half the forearm penetration unresolved.
        pass.Reset();
        pose[41] = pose[38];
        pose[42] = pose[39];
        pose[43] = pose[Hem] - Entry * Outward;
        var together = CheckedStep(pass, pose, bones);
        var panel = Assert.Single(together.Panels);
        Assert.DoesNotContain(LimbPart.Forearm, panel.Witnesses.Keys);
        Assert.True(panel.Witnesses[LimbPart.Palm] > 0);
        Assert.Equal(pose[43], together.Positions[Hem]);
        Assert.Equal(Entry, pose[40].X - together.Positions[Hem].X);
    }

    [Theory]
    [InlineData(ContactMode.Standard, true)]
    [InlineData(ContactMode.Enhanced, true)]
    [InlineData(ContactMode.Standard, false)]
    [InlineData(ContactMode.Enhanced, false)]
    public void SheetGeometryLimitsForearmSeparationBeforeTravelRunsOut(ContactMode mode, bool stretch)
    {
        var model = PmxPanelRecognitionTests.Grid(arm: true);
        var pass = PmxContacts.PrepareAutomatic(model, LimbSide.Right, mode);
        var bones = model.Bones.Select(b => b.Position).ToArray();
        const float depth = 1f / 8;
        var pose = Pose(Clear, depth);
        var flat = CheckedStep(pass, pose, bones);
        Assert.InRange(flat.Positions[Hem].X - pose[Hem].X, .0599999, .06);

        // Shorten an adjacent edge while keeping the same tip and depth.
        // The tip still requests exactly the same translation along +X.
        int neighbor = stretch ? Hem + 1 : Hem - 1;
        pose[neighbor] = stretch
            ? pose[Hem] - new Vector3(.125f, 0, 1f / 32)
            : pose[Hem] + new Vector3(0, 0, .125f);
        if (!stretch)
        {
            // Keep the narrowed cell rectangular and its supports aligned.
            pose[23].Z = pose[35].Z = pose[39].Z = pose[neighbor].Z;
        }
        pass.Reset();
        var limited = CheckedStep(pass, pose, bones);
        var panel = Assert.Single(limited.Panels);
        Assert.True(panel.Witnesses[LimbPart.Forearm] > 0);
        Assert.DoesNotContain(neighbor, limited.Positions.Keys);

        Assert.Equal(pose[Hem].Y, limited.Positions[Hem].Y);
        Assert.Equal(pose[Hem].Z, limited.Positions[Hem].Z);
        double travel = limited.Positions[Hem].X - pose[Hem].X;
        double residual = pose[40].X - limited.Positions[Hem].X;
        Assert.InRange(Math.Abs(residual - (depth - .06 * panel.Scale)), 0, 1e-7);
        if (stretch)
        {
            // Independent bound from the original edge and the 15% stretch limit.
            const double dx = .125, dz = 1d / 32;
            double bound = Math.Sqrt(1.15 * 1.15 * (dx * dx + dz * dz) - dz * dz) - dx;
            Assert.InRange(residual, depth - bound, depth - bound + 1e-7);
        }
        else
        {
            // Across the diagonal (23, 31) only the tip moves. The normals
            // tilt in perpendicular directions over runs of .5 and .125.
            Assert.DoesNotContain(23, limited.Positions.Keys);
            Assert.DoesNotContain(24, limited.Positions.Keys);
            double slopeY = travel / .5, slopeZ = travel / .125;
            double cosine = 1 / Math.Sqrt((1 + slopeY * slopeY) * (1 + slopeZ * slopeZ));
            double turn = Math.Acos(cosine) * 180 / Math.PI;
            Assert.InRange(turn, 9.9999, 10);
        }
    }

    private static float[] TurnStep(PmxPanelCorrection pass, PmxModel model, LinedPanel lining,
        Vector3[] pose, int turn, out PanelCorrectionStep result)
    {
        var skin = Array.ConvertAll(pose, p => Rotate(p, turn));
        var bones = model.Bones.Select(b => Rotate(b.Position, turn)).ToArray();
        result = CheckedStep(pass, skin, bones);
        if (pass.Mode == ContactMode.Off)
        {
            Assert.Empty(result.Panels);
            Assert.Empty(result.Positions);
        }
        var axis = Rotate(Outward, turn);
        CheckLining(lining, model, skin, result, axis);
        var travel = new float[Sheet];
        foreach (var (v, point) in result.Positions)
        {
            travel[v] = Vector3.Dot(point - skin[v], axis);
            Assert.Equal(skin[v] + travel[v] * axis, point);
        }
        return travel;
    }

    private static Vector3 Rotate(Vector3 p, int quarters) => (quarters % 4) switch
    {
        0 => p,
        1 => new(-p.Z, p.Y, p.X),
        2 => new(-p.X, p.Y, -p.Z),
        _ => new(p.Z, p.Y, -p.X)
    };

    // Both supports project onto triangle (23, 24, 31) with opposite winding.
    // Only the tip at the center of the hem can penetrate.
    private static Vector3[] Pose(float thigh, float forearm)
    {
        var p = new Vector3[Sheet + 9];
        for (int i = 0; i < Sheet; i++)
            p[i] = new(-.75f, 7.25f - .5f * (i / 7), .75f * (3 - i % 7));
        p[35] = p[23] + Clear * Outward;
        p[36] = p[24] + Clear * Outward;
        p[37] = p[Hem] + thigh * Outward;
        p[38] = p[24] - Clear * Outward;
        p[39] = p[23] - Clear * Outward;
        p[40] = p[Hem] - forearm * Outward;
        p[41] = p[38] + Vector3.UnitY * 4;
        p[42] = p[39] + Vector3.UnitY * 4;
        p[43] = p[40] + Vector3.UnitY * 4;
        return p;
    }

    private static PanelCorrectionStep CheckedStep(PmxPanelCorrection pass, Vector3[] skin, Vector3[] bones)
    {
        var initial = skin.ToArray();
        var joints = bones.ToArray();
        var step = pass.Step(skin, bones);
        Assert.Equal(initial, skin);
        Assert.Equal(joints, bones);
        foreach (var (v, q) in step.Positions)
        {
            Assert.InRange(v, 7, Sheet - 1);
            Assert.True(Vector3.Distance(q, skin[v]) <= (v < 14 ? .03 : .06));
        }
        return step;
    }

    // Pair a second copy explicitly. The automatic pass only reports sparse
    // positions for the outer grid. Never feed the lined output back into Step.
    private static LinedPanel BindLining(PmxModel model)
    {
        var outer = Pose(Clear, Clear)[..Sheet];
        var faces = model.Faces.Take(Faces).ToArray();
        var pair = PmxPanelMapTests.Mesh([.. outer, .. outer.Select(p => p - Gap * Outward)],
            [.. faces, .. faces.Select(f => new PmxTriangle(f.A + Sheet, f.C + Sheet, f.B + Sheet))]);
        ContactPanel Layer(string name, int face, int vertex) =>
            new(name, Enumerable.Range(face, Faces).ToArray(), Enumerable.Range(vertex + 7, Sheet - 7).ToArray());
        return Assert.IsType<LinedPanel>(PmxPanelMap.BindLining(pair, Layer("outer", 0, 0),
            Layer("inner", Faces, Sheet), 10, transitionWidth: .25));
    }

    private static void CheckLining(LinedPanel lining, PmxModel model, Vector3[] skin,
        PanelCorrectionStep result, Vector3 axis)
    {
        var offsets = new Vector3[lining.NodeToSource.Count];
        foreach (var (v, q) in result.Positions)
            offsets[lining.SourceToNode[v]] = q - skin[v];
        Vector3[] points = [.. skin.Take(Sheet), .. skin.Take(Sheet).Select(p => p - Gap * axis)];
        Vector3[] normals = [.. Enumerable.Repeat(axis, Sheet), .. Enumerable.Repeat(-axis, Sheet)];
        Assert.True(lining.TryApply(points, normals, offsets));
        for (int i = 0; i < Sheet; i++)
        {
            Assert.Equal(result.Positions.GetValueOrDefault(i, skin[i]), points[i]);
            Assert.Equal(Gap * axis, points[i] - points[i + Sheet]);
            Assert.True(Vector3.Dot(normals[i], axis) > 0);
            Assert.True(Vector3.Dot(normals[i + Sheet], axis) < 0);
        }
        // Identical gap vectors make the two layers congruent at this step.
        foreach (var (a, b, c) in model.Faces.Take(Faces))
        {
            var normal = Vector3.Cross(points[b] - points[a], points[c] - points[a]);
            Assert.True(Vector3.Dot(normal, axis) > 0);
            Edge(a, b);
            Edge(b, c);
            Edge(c, a);
        }
        void Edge(int a, int b) => Assert.InRange(
            Vector3.Distance(points[a], points[b]) / Vector3.Distance(skin[a], skin[b]), .85f, 1.15f);
    }
}
