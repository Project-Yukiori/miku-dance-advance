// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Xunit;
using Yukiori.Formats;

namespace Yukiori.Application.Tests;

public sealed class PmxLimbAdapterTests
{
    internal const int Arm = 4, Twist = 5, Partial = 6, Elbow = 7, Wrist = 8, Finger = 9;
    internal const int Leg = 10, Knee = 11, Copy = 12, CopyKnee = 13, Veil = 14;

    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    public void UnnamedTwistsNeedAWorkingFractionalGrantAndRealSkin(int scale)
    {
        var rig = new Fixture();
        rig.Patch(Partial);
        var result = PmxLimbAdapter.Analyze(rig.Model(scale: scale));
        Assert.Equal(8, result.Locations.Count);
        Assert.Equal(10 * scale, result.Scale.Height);
        var arm = result.Locations.Single(x => x.Part == LimbPart.UpperArm && x.Side == LimbSide.Right);
        Assert.Equal(LimbConfidence.High, arm.Confidence);
        var proof = Assert.IsType<LimbEvidence>(arm.Evidence);
        Assert.Equal([Arm, Twist, Elbow], proof.Chain);
        Assert.Equal(2 * scale, proof.Length);
        Assert.Equal(new Vector3(2, 8, 0) * scale, proof.Bind.End);
        Assert.NotEqual(proof.Bind.End, proof.Bend.End);
        Assert.InRange(proof.BendErrorOverHeight, 0, 1e-5);
        Assert.Equal([0], proof.SupportFaces);
        Assert.Equal([0, 1, 2], proof.SupportVertices);
        var helper = Assert.Single(proof.Influences, x => x.TwistErrorRadians != null);
        Assert.Equal((Partial, Twist, .5f, 3d), (helper.Bone, helper.RotationSource, helper.Ratio, helper.Weight));
        Assert.InRange(helper.TwistErrorRadians!.Value, 0, 1e-5);
        Assert.All(result.Locations.Where(x => x != arm), x => Assert.Equal(LimbConfidence.Unknown, x.Confidence));
    }

    [Theory]
    [InlineData(0, Twist, Arm)]
    [InlineData(1, Twist, Arm)]
    [InlineData(.5f, Elbow, Arm)]
    [InlineData(.5f, Twist, -1)]
    public void UnverifiedBranchesAreNotSkin(float weight, int source, int parent)
    {
        var rig = new Fixture();
        rig.Bones[Partial] = Bone("右腕捩１", new(1, 8, 0), parent, source, weight);
        rig.Patch(Partial);
        Assert.Null(rig.Locate().Evidence);
    }

    [Theory]
    [InlineData(Copy, Copy, CopyKnee)]
    [InlineData(Leg, Leg, Knee)]
    public void OnlyTheWeightedLegChainWins(int driver, int start, int end)
    {
        var rig = new Fixture();
        rig.Triangle(driver, new(0, 4, 0), new(0, 3, 0), new(.1f, 3, 0));
        var thigh = rig.Locate(LimbPart.Thigh);
        Assert.Equal((Leg, Knee), (thigh.ControlStart, thigh.ControlEnd));
        Assert.Equal(LimbConfidence.High, thigh.Confidence);
        Assert.Equal([start, end], thigh.Evidence!.Chain);
        Assert.Equal(3, thigh.Evidence.Length);
        Assert.Equal(3, Assert.Single(thigh.Evidence.Influences).Weight);
    }

    [Theory]
    [InlineData(Leg, .5f, 0)]
    [InlineData(Knee, 1, 0)]
    [InlineData(Leg, 1, .2f)]
    public void DLabelCannotSubstituteForMatchingGrantAndOrigin(int source, float ratio, float offset)
    {
        var rig = new Fixture();
        rig.Bones[Copy] = Bone("右足D", new(offset, 5, 0), -1, source, ratio);
        rig.Patch(Copy);
        Assert.Equal(LimbConfidence.Unknown, rig.Locate(LimbPart.Thigh).Confidence);
    }

    [Fact]
    public void ContradictoryBendRejectsANamedChain()
    {
        var rig = new Fixture();
        rig.Bones[Twist] = Bone("pivot", new(1, 8, 0), Arm, Arm, .5f);
        rig.Patch(Arm);
        Assert.Null(rig.Locate().Evidence);
    }

    [Theory]
    [InlineData(0, 0, LimbConfidence.Unknown)]
    [InlineData(.6f, .9f, LimbConfidence.Unknown)]
    [InlineData(.25f, .25f, LimbConfidence.High)]
    [InlineData(.5f, .5f, LimbConfidence.High)]
    public void RepeatedSlotsUsePlaybackWeightsWithoutInventingFallbackEvidence(float arm, float other,
        LimbConfidence expected)
    {
        var rig = new Fixture();
        rig.Patch(Arm);
        var model = rig.Model();
        foreach (var v in model.Vertices)
        {
            Array.Copy(new[] { Arm, Arm, Veil, -1 }, (int[])v.BoneIndices, 4);
            Array.Copy(new[] { arm / 2, arm / 2, other, 0 }, (float[])v.BoneWeights, 4);
        }
        var location = PmxLimbAdapter.Analyze(model).Locations.Single(x => x.Side == LimbSide.Right && x.Part == LimbPart.UpperArm);
        Assert.Equal(expected, location.Confidence);
        Assert.Equal(arm / 2, model.Vertices[0].BoneWeights[0]);
    }

    [Theory]
    [InlineData(1, 0, LimbConfidence.High)]
    [InlineData(2, 0, LimbConfidence.Limited)]
    [InlineData(0, 1, LimbConfidence.High)]
    [InlineData(0, 2, LimbConfidence.Limited)]
    public void ACloseCuffCannotVouchForAnEntireSkinLabeledSleeve(int wide, int offBody, LimbConfidence expected)
    {
        var rig = new Fixture();
        rig.Patch(Arm);
        for (int i = 0; i < wide; i++) rig.Patch(Arm, 1 + i);
        for (int i = 0; i < offBody; i++) rig.Patch(Veil, 2 + i);
        var location = rig.Locate();
        Assert.Equal(expected, location.Confidence);
        Assert.Equal(expected == LimbConfidence.High ? new[] { 0 } : [], location.Evidence!.SupportFaces);
    }

    [Fact]
    public void ALongVeilCannotSetScaleOrBridgeDisconnectedSkin()
    {
        var rig = new Fixture();
        rig.Triangle(Veil, new(0, -200, 0), new(0, 200, 0), new(1, 8, 0));
        rig.Triangle(Arm, new(0, 8, 0), new(.25f, 8, 0), new(0, 8, .1f));
        rig.Triangle(Arm, new(2, 8, 0), new(1.75f, 8, 0), new(2, 8, .1f));
        var analysis = PmxLimbAdapter.Analyze(rig.Model());
        Assert.Equal(10, analysis.Scale.Height);
        var arm = Assert.Single(analysis.Locations, x => x.Evidence != null);
        Assert.Equal(LimbConfidence.Limited, arm.Confidence);
        Assert.Equal([1, 2], arm.Evidence!.SupportFaces);
        Assert.Equal(.125, arm.Evidence.ConnectedSpan);
    }

    [Fact]
    public void PalmUsesUniqueNormalizedFingerAndGloveHint()
    {
        var rig = new Fixture();
        rig.Triangle(Wrist, new(4, 8, 0), new(5, 8, 0), new(4, 8, .1f));
        var palm = rig.Locate(LimbPart.Palm, "Gloves２");
        Assert.Equal(LimbConfidence.High, palm.Confidence);
        Assert.Equal([Wrist, Finger], palm.Evidence!.Chain);
        Assert.Equal(LimbConfidence.Limited, rig.Locate(LimbPart.Palm, "unknown").Confidence);
        rig.Bones.Add(Bone("右中指1", new(7, 8, 0), Wrist));
        Assert.Equal(LimbConfidence.Unknown, rig.Locate(LimbPart.Palm).Confidence);
    }

    [Fact]
    public void MissingAnchorsDegradeBothScaleAndLocation()
    {
        var rig = new Fixture();
        rig.Patch(Arm);
        rig.Bones[2] = Bone("a", default);
        Assert.Equal(LimbConfidence.Limited, rig.Locate().Confidence);
        rig.Bones[3] = Bone("b", default);
        var result = PmxLimbAdapter.Analyze(rig.Model());
        Assert.Equal(17.5, result.Scale.Height);
        Assert.Equal(LimbConfidence.Limited, result.Scale.Confidence);
        Assert.Equal(LimbConfidence.Limited, rig.Locate().Confidence);
        rig.Bones[0] = Bone("c", default);
        Assert.All(PmxLimbAdapter.Analyze(rig.Model()).Locations, x => Assert.Null(x.Evidence));
    }

    [Fact]
    public void EdgeConnectedSkinCanSupportASegmentAcrossSeveralShortFaces()
    {
        var rig = new Fixture();
        rig.Triangle(Arm, new(0, 8, 0), new(.25f, 8, 0), new(.25f, 8, .1f));
        rig.Triangle(Arm, new(.5f, 8, .1f), new(1, 8, .1f), new(1.5f, 8, .1f));
        var model = rig.Model();
        var faces = (PmxTriangle[])model.Faces;
        faces[1] = new(2, 1, 3);
        var arm = Assert.Single(PmxLimbAdapter.Analyze(model).Locations, x => x.Evidence != null);
        Assert.Equal(LimbConfidence.High, arm.Confidence);
        Assert.Equal(.25, arm.Evidence!.ConnectedSpan);
        Assert.Equal([0, 1, 2, 3], arm.Evidence.SupportVertices);
        Assert.Equal(4, arm.Evidence.Influences[0].Weight);
        faces[1] = new(2, 2, 5);
        var single = Assert.Single(PmxLimbAdapter.Analyze(model).Locations, x => x.Evidence != null);
        Assert.Equal(LimbConfidence.Limited, single.Confidence);
        Assert.Equal([0], single.Evidence!.SupportFaces);
    }

    [Fact]
    public void LeftForearmExcludesTheDistalWristAndDoesNotAliasTheRight()
    {
        var rig = new Fixture();
        int left = rig.Bones.Count;
        rig.Bones.Add(Bone("左ひじ", new(-2, 8, 0)));
        rig.Bones.Add(Bone("左手首", new(-4, 8, 0), left));
        rig.Triangle(left, new(-2, 8, 0), new(-3, 8, 0), new(-2, 8, .1f));
        rig.Triangle(left + 1, new(-3, 8, 0), new(-4, 8, 0), new(-4, 8, .1f));
        var forearm = Assert.Single(PmxLimbAdapter.Analyze(rig.Model()).Locations, x => x.Evidence != null);
        Assert.Equal((LimbSide.Left, LimbPart.Forearm, LimbConfidence.High),
            (forearm.Side, forearm.Part, forearm.Confidence));
        Assert.Equal([0], forearm.Evidence!.SupportFaces);
    }

    [Fact]
    public void InvalidMaterialPartitionIsRejected()
    {
        var rig = new Fixture();
        rig.Patch(Arm);
        Assert.Throws<InvalidDataException>(() => PmxLimbAdapter.Analyze(rig.Model(indexCount: 2)));
    }

    internal static PmxBone Bone(string name, Vector3 position, int parent = -1, int source = -1, float ratio = 0) => new()
    {
        Name = name, EnglishName = "", Position = position, ParentIndex = parent, DeformDepth = source < 0 ? 0 : 1,
        Flags = source < 0 ? PmxBoneFlags.None : PmxBoneFlags.AppendRotate, AppendBoneIndex = source, AppendWeight = ratio
    };

    internal sealed class Fixture
    {
        public readonly List<PmxBone> Bones =
        [
            Bone("頭", new(0, 10, 0)), Bone("腰", new(0, 5, 0)), Bone("左足首", new(-1, 0, 0)), Bone("右足首", Vector3.UnitX),
            Bone("右腕", new(0, 8, 0)), Bone("pivot", new(1, 8, 0), Arm), Bone("branch", new(1, 8, 0), Arm, Twist, .5f),
            Bone("右ひじ", new(2, 8, 0), Twist), Bone("右手首", new(4, 8, 0), Elbow), Bone("右中指１", new(5, 8, 0), Wrist),
            Bone("右足", new(0, 5, 0)), Bone("右ひざ", new(0, 2, 0), Leg),
            Bone("copy", new(0, 5, 0), -1, Leg, 1), Bone("tip", new(0, 2, 0), Copy, Knee, 1), Bone("veil", default, 0)
        ];
        private readonly List<(int Bone, Vector3 Position)> vertices = [];

        public void Patch(int bone, float offset = 0) =>
            Triangle(bone, new(.25f, 8, offset), new(1.75f, 8, offset), new(.25f, 8, offset + .1f));

        public void Triangle(int bone, Vector3 a, Vector3 b, Vector3 c) =>
            vertices.AddRange([(bone, a), (bone, b), (bone, c)]);

        public LimbLocation Locate(LimbPart part = LimbPart.UpperArm, string name = "Skin") =>
            PmxLimbAdapter.Analyze(Model(name)).Locations.Single(x => x.Side == LimbSide.Right && x.Part == part);

        public PmxModel Model(string name = "Skin", float scale = 1, int? indexCount = null,
            PmxRigidBody[]? bodies = null, PmxSoftBody[]? softBodies = null) => new()
        {
            Header = EditedMotionProjectTests.Model().Header,
            Name = "", EnglishName = "", Comment = "", EnglishComment = "", Textures = [],
            Bones = Bones.Select(b => Bone(b.Name, scale * b.Position, b.ParentIndex, b.AppendBoneIndex, b.AppendWeight)).ToArray(),
            Vertices = vertices.Select(v => new PmxVertex
            {
                Position = scale * v.Position, Normal = Vector3.UnitZ, Uv = default, AdditionalUvs = [],
                WeightType = PmxVertexWeightType.Bdef4, BoneIndices = new[] { v.Bone, -1, -1, -1 },
                BoneWeights = new[] { 1f, 0, 0, 0 }, EdgeScale = 1
            }).ToArray(),
            Faces = Enumerable.Range(0, vertices.Count / 3).Select(i => new PmxTriangle(i * 3, i * 3 + 1, i * 3 + 2)).ToArray(),
            Materials = [new()
            {
                Name = name, EnglishName = "", Diffuse = Vector4.One, Specular = default, SpecularPower = 1,
                Ambient = default, DrawMode = PmxDrawModeFlags.None, EdgeColor = default, EdgeSize = 0, TextureIndex = -1,
                SphereTextureIndex = -1, SphereMode = PmxSphereMode.None, ToonMode = PmxToonMode.Separate,
                ToonTextureIndex = -1, Memo = "", FaceVertexCount = indexCount ?? vertices.Count
            }],
            Morphs = [], DisplayFrames = [], Joints = [], RigidBodies = bodies ?? [], SoftBodies = softBodies ?? []
        };
    }
}
