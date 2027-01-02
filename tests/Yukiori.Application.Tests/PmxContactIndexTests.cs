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
    private static IEnumerable<BindContactCandidate> Scan(PmxModel model, bool leg, bool arm)
    {
        Vector3[] Corners(int i)
        {
            var (a, b, c) = model.Faces[i];
            return [model.Vertices[a].Position, model.Vertices[b].Position, model.Vertices[c].Position];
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
    }
}
