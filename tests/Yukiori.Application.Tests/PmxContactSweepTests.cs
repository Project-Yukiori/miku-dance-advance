// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Text.Json;
using Xunit;
using Yukiori.Formats;
using Yukiori.Physics.SurfaceContact;
using static Yukiori.Application.Tests.PmxPanelRecognitionTests;

namespace Yukiori.Application.Tests;

public sealed class PmxContactSweepTests
{
    private static (Vector3[] Skin, Vector3[] Bones) Pose(PmxModel model, float x)
    {
        var skin = model.Vertices.Select(v => v.Position).ToArray();
        for (int i = 0; i < 35; i++) skin[i] = new(x, skin[i].Y, -skin[i].X);
        return (skin, model.Bones.Select(b => b.Position).ToArray());
    }

    private static void CheckMotion(PanelCorrectionStep result, Vector3[] skin, LimbPart part)
    {
        var panel = Assert.Single(result.Panels);
        Assert.False(panel.Skipped);
        Assert.False(panel.Releasing);
        Assert.True(panel.Witnesses[part] > 0);
        Assert.NotEmpty(result.Positions);
        foreach (var (v, q) in result.Positions)
        {
            Assert.InRange(v, 7, 34);
            Assert.Equal(skin[v].Y, q.Y);
            Assert.Equal(skin[v].Z, q.Z);
            double travel = (double)q.X - skin[v].X;
            Assert.Equal(part == LimbPart.Thigh ? -1 : 1, Math.Sign(travel));
            Assert.True(Math.Abs(travel) <= (v < 14 ? .03 : .06));
        }
    }

    [Theory]
    [InlineData(ContactMode.Off, true, false)]
    [InlineData(ContactMode.Standard, false, false)]
    [InlineData(ContactMode.Standard, true, true)]
    [InlineData(ContactMode.Enhanced, false, true)]
    [InlineData(ContactMode.Enhanced, true, true)]
    public void KickingAcrossTheSheetUsesOnlyPermittedAuthorCapsules(ContactMode mode, bool allow, bool moves)
    {
        var model = Grid(allow: allow);
        var options = new JsonSerializerOptions { IncludeFields = true };
        var original = JsonSerializer.Serialize(model, options);
        var (skin, bones) = Pose(model, -1.8f);
        var pass = PmxContacts.PrepareAutomatic(model, LimbSide.Right, mode);
        if (mode != ContactMode.Off)
        {
            var row = pass.Mapping.Contacts.Single(c => c.Shape.Key == new LimbKey(LimbSide.Right, LimbPart.Thigh));
            Assert.Equal(ShapeSource.Author, row.Shape.Reference.Source);
            Assert.All(row.Panels["0"], face =>
            {
                Assert.Equal(allow ? ContactPermission.Mutual : ContactPermission.Masked, face.Permission);
                Assert.NotEmpty(face.Pairs);
                Assert.All(face.Pairs, pair => Assert.Equal(allow, pair.BodyAllows));
                Assert.Equal(moves, face.Targets.Count != 0);
            });
        }

        // Hip at x=-.5. At x=-1.8 the two rays miss the hem by over one unit in Z.
        // Halfway through the kick the shaft crosses at z=0, y=6.
        bones[5] = new(-2, 6, -MathF.Sqrt(6.75f));
        Assert.Empty(pass.Step(skin, bones).Positions);
        bones[5].Z *= -1; // deliberately reuse and overwrite caller buffers
        var before = bones.ToArray();
        var initial = skin.ToArray();
        var result = pass.Step(skin, bones);
        if (moves)
        {
            CheckMotion(result, skin, LimbPart.Thigh);
            var next = pass.Step(skin, bones);
            Assert.True(Assert.Single(next.Panels).Releasing);
            Assert.NotEmpty(next.Positions);
            for (int i = 1; i < 32; i++) next = pass.Step(skin, bones);
            Assert.Empty(next.Positions);
        }
        else Assert.Empty(result.Positions);
        pass.Reset();
        Assert.Empty(pass.Step(skin, bones).Positions);
        Assert.Equal(initial, skin);
        Assert.Equal(before, bones);
        Assert.Equal(original, JsonSerializer.Serialize(model, options));
    }

    [Theory]
    [InlineData(ContactMode.Off)]
    [InlineData(ContactMode.Standard)]
    [InlineData(ContactMode.Enhanced)]
    public void ElbowArcReachesBeyondTheWristChord(ContactMode mode)
    {
        var model = Grid(arm: true);
        var (skin, bones) = Pose(model, -2.32f);
        var pass = PmxContacts.PrepareAutomatic(model, LimbSide.Right, mode);
        // The straight wrist chord has x=-1.4 throughout. Even the chord plus
        // radius (.22) cannot reach the sheet. The distal cap swings to x=-2.4.
        bones[^3] = new(-.4f, 5.7f, 0);
        bones[^2] = new(-1.4f, 5.7f, -MathF.Sqrt(3));
        bones[^1] = bones[^2] + Vector3.UnitY;
        Assert.Empty(pass.Step(skin, bones).Positions);
        bones[^2].Z *= -1;
        bones[^1] = bones[^2] + Vector3.UnitY;
        var result = pass.Step(skin, bones);
        if (mode == ContactMode.Off) Assert.Empty(result.Positions);
        else CheckMotion(result, skin, LimbPart.Forearm);
        pass.Reset();
        Assert.Empty(pass.Step(skin, bones).Positions);
    }

    [Theory]
    [InlineData("manual")]
    [InlineData("soft")]
    [InlineData("limited")]
    [InlineData("pants")]
    [InlineData("reset")]
    [InlineData("collapsed")]
    [InlineData("invalid")]
    public void DisabledAndBrokenStreamsCannotCarryAKickAcrossTheGap(string reason)
    {
        var model = Grid(kind: reason, allow: false, soft: reason == "soft");
        var (skin, bones) = Pose(model, -1.8f);
        var hash = new string('a', 64);
        var pass = reason == "pants"
            ? PmxContacts.PrepareAutomatic(model, LimbSide.Right, ContactMode.Enhanced)
            : PmxContacts.PrepareAutomatic(model, LimbSide.Right, ContactMode.Enhanced, hash,
                new(hash, new Dictionary<LimbKey, LimbOverride>
                {
                    [new(LimbSide.Right, LimbPart.Thigh)] = new(null,
                        new Dictionary<string, bool> { ["0"] = reason != "manual" })
                }));
        bones[5] = new(-2, 6, -MathF.Sqrt(6.75f));
        Assert.Empty(pass.Step(skin, bones).Positions);
        if (reason == "reset") pass.Reset();
        if (reason == "collapsed")
        {
            var bad = skin.ToArray();
            bad[0] = bad[1];
            Assert.True(Assert.Single(pass.Step(bad, bones).Panels).Skipped);
        }
        if (reason == "invalid")
        {
            var bad = bones.ToArray();
            bad[4] = bad[7];
            Assert.Empty(pass.Step(skin, bad).Positions);
        }
        bones[5].Z *= -1;
        Assert.Empty(pass.Step(skin, bones).Positions);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyRelativeMotionCanCrossAFaceInterior(bool together)
    {
        var model = Grid();
        var (skin, bones) = Pose(model, -1.4f);
        var hash = new string('c', 64);
        var key = new LimbKey(LimbSide.Right, LimbPart.Thigh);
        // A short manual capsule at y=5.50..5.55, z=.18 lies strictly
        // between grid columns and rows. No vertex is within its radius.
        var capsule = new ReferenceCapsule(new(-.5f, 5.55f, .18f), new(-.5f, 5.50f, .18f), .01);
        var pass = PmxContacts.PrepareAutomatic(model, LimbSide.Right, ContactMode.Standard, hash,
            new(hash, new Dictionary<LimbKey, LimbOverride> { [key] = new(capsule, new Dictionary<string, bool>()) }));
        Assert.Empty(pass.Step(skin, bones).Positions);
        // Rotate and translate the whole rig. Optionally move only the cloth
        // across the stationary capsule in the rig frame.
        static Vector3 Turn(Vector3 v) => new(5 - v.Z, 2 + v.Y, v.X);
        for (int i = 0; i < bones.Length; i++) bones[i] = Turn(bones[i]);
        for (int i = 0; i < skin.Length; i++)
        {
            if (!together && i < 35) skin[i].X = -.32f;
            skin[i] = Turn(skin[i]);
        }
        var result = pass.Step(skin, bones);
        if (together) Assert.Empty(result.Positions);
        else
        {
            Assert.True(Assert.Single(result.Panels).Witnesses[LimbPart.Thigh] > 0);
            Assert.NotEmpty(result.Positions);
            Assert.All(result.Positions, pair => Assert.True(pair.Value.Z < skin[pair.Key].Z));
        }
    }

    [Theory]
    [InlineData(true, 5.35f, true)]
    [InlineData(false, 5.35f, false)]
    [InlineData(true, 5.25f, false)]
    public void ProximalCapAloneCanReachTheHem(bool sweep, float wristHeight, bool expected)
    {
        var model = Grid(arm: true);
        var (skin, bones) = Pose(model, -1.5f);
        var hash = new string('b', 64);
        var pass = PmxContacts.PrepareAutomatic(model, LimbSide.Right, ContactMode.Standard, hash,
            new(hash, new Dictionary<LimbKey, LimbOverride>
            {
                [new(LimbSide.Right, LimbPart.Forearm)] = new(null, new Dictionary<string, bool> { ["0"] = false })
            }));
        // Hem y=5.30. The proximal palm cap extends .20 above its center,
        // the line segment and distal cap stay entirely below the hem.
        void Place(float x)
        {
            bones[^2] = new(x, wristHeight, .12f);
            bones[^1] = bones[^2] - Vector3.UnitY;
            bones[^3] = bones[^2] - 2 * Vector3.UnitZ;
        }
        Place(-2.5f);
        Assert.Empty(pass.Step(skin, bones).Positions);
        if (!sweep) pass.Reset();
        Place(-.5f);
        var step = pass.Step(skin, bones);
        Assert.Equal(expected, Assert.Single(step.Panels).Witnesses[LimbPart.Palm] > 0);
        if (expected) CheckMotion(step, skin, LimbPart.Palm);
        else Assert.Empty(step.Positions);
    }

    [Theory]
    [InlineData(1f, 1f, true)]
    [InlineData(2f, .5f, true)]
    [InlineData(10f, .1f, false)]
    public void OnlyTheValidPartOfASweepCanPush(float vertical, float horizontal, bool expected)
    {
        var model = Grid();
        var pass = PmxContacts.PrepareAutomatic(model, LimbSide.Right, ContactMode.Standard);
        var (skin, bones) = Pose(model, -1.1f);
        for (int i = 0; i < 35; i++)
            skin[i] = new(-1.1f, 5.5f + (2 - i / 7) * .25f, (3 - i % 7) * .25f);
        Assert.Empty(pass.Step(skin, bones).Positions);
        // Both projected axes reverse. At t=.75 the center is at x=-.35,
        // inside the .25 radius around x=-.5. The first two cases have
        // recovered positive area. In the last case the whole contact
        // interval (.35, .85) lies between the zeros 1/11 and 10/11.
        for (int i = 0; i < 35; i++)
            skin[i] = new(-.1f, 5.5f - vertical * (skin[i].Y - 5.5f), -horizontal * skin[i].Z);
        var result = pass.Step(skin, bones);
        if (expected) CheckMotion(result, skin, LimbPart.Thigh);
        else
        {
            Assert.Equal(0, Assert.Single(result.Panels).Witnesses[LimbPart.Thigh]);
            Assert.Empty(result.Positions);
        }
        pass.Reset();
        Assert.Empty(pass.Step(skin, bones).Positions);
    }

    [Theory]
    [InlineData(ContactMode.Off, 0)]
    [InlineData(ContactMode.Standard, 0)]
    [InlineData(ContactMode.Enhanced, 0)]
    [InlineData(ContactMode.Enhanced, 1.05f)]
    [InlineData(ContactMode.Enhanced, 1.15f)]
    public void FastPalmGrazesTheBoundaryOrMisses(ContactMode mode, float z)
    {
        var model = Grid(arm: true);
        var (skin, bones) = Pose(model, -1.63f);
        var pass = PmxContacts.PrepareAutomatic(model, LimbSide.Right, mode);
        // The palm spans y=6.65..7.65. Edge at z=.9, radius .20.
        // The arm stays above the sheet. The crossing is far from mid-step.
        void Place(float x)
        {
            bones[^2] = new(x, 7.65f, z);
            bones[^1] = bones[^2] - Vector3.UnitY;
            bones[^3] = bones[^2] + 2 * Vector3.UnitY;
        }
        Place(-17);
        Assert.Empty(pass.Step(skin, bones).Positions);
        Place(-.4f);
        var result = pass.Step(skin, bones);
        if (mode == ContactMode.Off || z > 1.1f) Assert.Empty(result.Positions);
        else CheckMotion(result, skin, LimbPart.Palm);
        pass.Reset();
        Assert.Empty(pass.Step(skin, bones).Positions);
    }
}
