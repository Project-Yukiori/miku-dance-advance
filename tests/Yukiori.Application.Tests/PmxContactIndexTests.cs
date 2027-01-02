// Copyright (c) 2027 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Xunit;
using Yukiori.Formats;
using Yukiori.Physics.SurfaceContact;

namespace Yukiori.Application.Tests;

public sealed class PmxContactIndexTests
{
    private const int Thigh = 48, Forearm = 49, Palm = 50;

    // The right hip points along -X. The sheet is edge-on at z = -.6.
    // Extend just one corner per support so the other two retain the joint span.
    private static PmxModel Model(bool allow, bool arm, int gap = 0, bool soft = false)
    {
        var model = PmxPanelRecognitionTests.Grid(allow: allow, arm: arm, soft: soft);
        var vertices = (List<PmxVertex>)model.Vertices;
        void Extend(int face, float y)
        {
            int i = model.Faces[face].C;
            var v = vertices[i];
            float z = gap switch { < 0 => MathF.BitDecrement(-.6f), > 0 => MathF.BitIncrement(-.6f), _ => -.6f };
            vertices[i] = new()
            {
                Position = new(v.Position.X, y, z), Normal = v.Normal, Uv = v.Uv, AdditionalUvs = [],
                WeightType = v.WeightType, BoneIndices = v.BoneIndices, BoneWeights = v.BoneWeights, EdgeScale = 1
            };
        }
        Extend(Thigh, 3.2f);
        if (arm)
        {
            Extend(Forearm, vertices[0].Position.Y);
            Extend(Palm, MathF.BitIncrement(vertices[0].Position.Y));
        }
        return model;
    }

    // Full Cartesian scan from source triangles. Expected permissions and
    // support ids come from the fixture, independently of the product mapping.
    private static IEnumerable<BindContactCandidate> Scan(PmxModel model, bool leg, bool arm,
        Vector3[]? pose = null)
    {
        pose ??= model.Vertices.Select(v => v.Position).ToArray();
        Vector3[] Corners(int i)
        {
            var (a, b, c) = model.Faces[i];
            return [pose[a], pose[b], pose[c]];
        }

        foreach (var (part, face) in new[] { (LimbPart.Forearm, Forearm), (LimbPart.Palm, Palm), (LimbPart.Thigh, Thigh) })
        {
            if (!(part == LimbPart.Thigh ? leg : arm)) continue;
            var body = Corners(face);
            for (int i = 0; i < Thigh; i++)
            {
                var sheet = Corners(i);
                if (body.All(p => sheet.All(q => p.Y < q.Y)) || body.All(p => sheet.All(q => p.Y > q.Y)) ||
                    body.All(p => sheet.All(q => p.Z < q.Z)) || body.All(p => sheet.All(q => p.Z > q.Z))) continue;
                yield return new(0, part, face, i);
            }
        }
    }

    [Theory]
    [InlineData(ContactMode.Off, true, false, false)]
    [InlineData(ContactMode.Standard, true, true, true)]
    [InlineData(ContactMode.Standard, false, false, true)]
    [InlineData(ContactMode.Enhanced, true, true, true)]
    [InlineData(ContactMode.Enhanced, false, true, true)]
    public void TreeMatchesFullScanAtClosedEdgesAndKeepsPermissionsSeparate(
        ContactMode mode, bool allow, bool leg, bool arm)
    {
        var model = Model(allow, arm: true);
        var pass = PmxContacts.PrepareAutomatic(model, LimbSide.Right, mode);
        var expected = Scan(model, leg, arm).ToArray();
        Assert.Equal(leg ? 12 : 0, expected.Count(c => c.Part == LimbPart.Thigh));
        Assert.Equal(arm ? 12 : 0, expected.Count(c => c.Part == LimbPart.Forearm));
        Assert.DoesNotContain(expected, c => c.Part == LimbPart.Palm);
        Assert.Equal(expected, pass.QueryBindCandidates());
        if (!arm) return;
        var thigh = Assert.Single(pass.Mapping.Contacts, c => c.Shape.Key == new LimbKey(LimbSide.Right, LimbPart.Thigh));
        Assert.All(thigh.Panels["0"], row =>
        {
            Assert.Equal(allow ? ContactPermission.Mutual : ContactPermission.Masked, row.Permission);
            Assert.Equal(leg, row.Targets.Count > 0);
        });
        // Changing the source list after import must not rebuild boxes or ids.
        ((List<PmxTriangle>)model.Faces).Clear();
        pass.Reset();
        Assert.Equal(expected, pass.QueryBindCandidates());
    }

    [Theory]
    [InlineData(false, -1)]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(true, -1)]
    [InlineData(true, 1)]
    public void SingleSupportAndTreeAgreeWithFullScanAcrossOneUlp(bool arm, int gap)
    {
        var model = Model(true, arm, gap);
        var pass = PmxContacts.PrepareAutomatic(model, LimbSide.Right, ContactMode.Standard);
        var expected = Scan(model, true, arm).ToArray();
        Assert.Equal(gap > 0, expected.Length == 0);
        Assert.Equal(expected, pass.QueryBindCandidates());
    }

    [Fact]
    public void EnhancedStillExcludesSoftOwnershipAndManualDenial()
    {
        var soft = PmxContacts.PrepareAutomatic(Model(false, true, soft: true), LimbSide.Right, ContactMode.Enhanced);
        Assert.Empty(soft.QueryBindCandidates());
        string hash = new('a', 64);
        var profile = new LimbProfile(hash, new Dictionary<LimbKey, LimbOverride>
        {
            [new(LimbSide.Right, LimbPart.Thigh)] = new(null, new Dictionary<string, bool> { ["0"] = false })
        });
        var model = Model(false, true);
        var pass = PmxContacts.PrepareAutomatic(model, LimbSide.Right, ContactMode.Enhanced, hash, profile);
        Assert.Equal(Scan(model, false, true), pass.QueryBindCandidates());
        var pose = model.Vertices.Select(v => v.Position).ToArray();
        var bones = model.Bones.Select(b => b.Position).ToArray();
        soft.Step(pose, bones);
        Assert.Empty(soft.QueryCurrentCandidates());
        pass.Step(pose, bones);
        Assert.Equal(Scan(model, false, true), pass.QueryCurrentCandidates());
    }

    [Theory]
    [InlineData(ContactMode.Off, false, true)]
    [InlineData(ContactMode.Standard, false, true)]
    [InlineData(ContactMode.Standard, true, true)]
    [InlineData(ContactMode.Enhanced, false, true)]
    [InlineData(ContactMode.Standard, true, false)]
    [InlineData(ContactMode.Enhanced, false, false)]
    public void CurrentPairsFollowBothMeshesAcrossRegionsAndReset(ContactMode mode, bool allow, bool arm)
    {
        var model = Model(allow, arm);
        var pass = PmxContacts.PrepareAutomatic(model, LimbSide.Right, mode);
        bool enabled = mode != ContactMode.Off;
        bool leg = enabled && (allow || mode == ContactMode.Enhanced);
        var bind = Scan(model, leg, enabled && arm).ToArray();
        var pose = model.Vertices.Select(v => v.Position).ToArray();
        var bones = model.Bones.Select(b => b.Position).ToArray();
        Assert.Empty(pass.QueryCurrentCandidates());

        // Rotate the hip frame with the meshes. The independent scan still
        // uses the original YZ plane. Translation is along the depth axis.
        static Vector3 Turn(Vector3 p) => new(p.Z, p.Y, 4 - p.X);
        IReadOnlyList<BindContactCandidate> Check(bool turn = false)
        {
            var step = pass.Step(turn ? Array.ConvertAll(pose, Turn) : pose, turn ? Array.ConvertAll(bones, Turn) : bones);
            Assert.Equal(enabled ? 1 : 0, step.Panels.Count);
            Assert.All(step.Panels, p => Assert.False(p.Skipped));
            var actual = pass.QueryCurrentCandidates();
            Assert.Equal(Scan(model, leg, enabled && arm, pose), actual);
            Assert.Equal(bind, pass.QueryBindCandidates());
            return actual;
        }

        var first = Check();
        int corner = model.Faces[Thigh].C;
        pose[corner].Z = MathF.BitIncrement(-.6f);
        Assert.DoesNotContain(Check(), c => c.Part == LimbPart.Thigh);
        pose[corner].Z = -.6f;
        Assert.Equal(leg, Check().Any(c => c.Part == LimbPart.Thigh));
        for (int i = 0; i < model.Faces[Thigh].A; i++) pose[i].Z -= 8;
        Assert.Empty(Check());
        // Move a single sheet vertex back across the support boundary.
        pose[31].Z = -.6f;
        Assert.Equal(leg, Check(true).Count != 0);
        pose[corner].Z = -9;
        if (arm) pose[model.Faces[Palm].C] = new(4, 5, -10);
        var moved = Check(true);
        Assert.Equal(enabled, moved.Count != 0);
        Assert.Equal(enabled && arm, moved.Any(c => c.Part == LimbPart.Palm));
        Assert.Equal(bind, first);

        pass.Reset();
        Assert.Empty(pass.QueryCurrentCandidates());
        Assert.Equal(bind, pass.QueryBindCandidates());
        Assert.Equal(moved, Check());
        Assert.Equal(moved, Check(true));

        // Move all faces clear of the bind root, retaining their relative overlap.
        for (int i = 0; i < pose.Length; i++) pose[i].Y += 16;
        Assert.Equal(enabled, Check().Count != 0);
    }

    [Fact]
    public void InvalidPoseOrSkippedPanelDropsOldPairsAndCanRecover()
    {
        var model = Model(false, true);
        var pass = PmxContacts.PrepareAutomatic(model, LimbSide.Right, ContactMode.Enhanced);
        var pose = model.Vertices.Select(v => v.Position).ToArray();
        var bones = model.Bones.Select(b => b.Position).ToArray();
        var expected = Scan(model, true, true, pose).ToArray();
        void Recover()
        {
            Assert.Empty(pass.QueryCurrentCandidates());
            pass.Step(pose, bones);
            Assert.Equal(expected, pass.QueryCurrentCandidates());
        }

        Recover();
        pass.Step(pose, new Vector3[bones.Length]);
        Recover();
        var invalid = pose.ToArray();
        invalid[0] = invalid[1];
        Assert.True(Assert.Single(pass.Step(invalid, bones).Panels).Skipped);
        Recover();
        invalid = pose.ToArray();
        invalid[model.Faces[Thigh].B].X = float.NaN;
        Assert.True(Assert.Single(pass.Step(invalid, bones).Panels).Skipped);
        Recover();
    }
}
