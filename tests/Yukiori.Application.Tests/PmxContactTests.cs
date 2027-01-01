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
using static Yukiori.Application.Tests.PmxLimbAdapterTests;

namespace Yukiori.Application.Tests;

public sealed class PmxContactTests
{
    private static readonly LimbKey Upper = new(LimbSide.Right, LimbPart.UpperArm);
    private static readonly ContactPanel Panel = new("cloth", [1, 2], [3, 4, 5, 6, 7]);
    private static readonly string Hash = new('b', 64);
    private const int Other = 1;

    [Theory]
    [InlineData(true, true, ContactPermission.Mutual)]
    [InlineData(false, true, ContactPermission.Masked)]
    [InlineData(true, false, ContactPermission.Masked)]
    [InlineData(false, false, ContactPermission.Masked)]
    public void OnlyDirectBindingsDecideEachFace(bool body, bool cloth, ContactPermission expected)
    {
        var model = Model([Body(Arm, 0, body ? 6 : 4), Body(Veil, 1, cloth ? 1 : 0), Body(Other, 2, 1)]);
        var faces = Analyze(model);
        Assert.Equal(expected, faces[0].Permission);
        Assert.Equal(new ContactPair(0, 1, body, cloth), Assert.Single(faces[0].Pairs));
        Assert.Equal(body && cloth ? [3, 4, 5] : Array.Empty<int>(), faces[0].Targets);
        Assert.Equal(ContactPermission.Mutual, faces[1].Permission);
        Assert.Equal([6, 7], faces[1].Targets);
    }

    [Theory]
    [InlineData(.001f)]
    [InlineData(.5f)]
    [InlineData(.999f)]
    public void MixedWeightsDoNotVote(float weight)
    {
        var model = Model([Body(Arm, 0, 4), Body(Veil, 1, 1), Body(Other, 2, 1)]);
        var vertex = model.Vertices[3];
        ((int[])vertex.BoneIndices)[1] = Other;
        ((float[])vertex.BoneWeights)[0] = 1 - weight;
        ((float[])vertex.BoneWeights)[1] = weight;
        var faces = Analyze(model);
        Assert.Equal(ContactPermission.Ambiguous, faces[0].Permission);
        Assert.Equal(2, faces[0].Pairs.Count);
        Assert.Empty(faces[0].Targets);
        Assert.Equal([6, 7], faces[1].Targets);
    }

    [Fact]
    public void ASharedEdgeDoesNotAuthorizeTheOtherCorner()
    {
        var model = Model([Body(Arm, 0, 2), Body(Veil, 1, 1), Body(Other, 2, 1)]);
        ((PmxTriangle[])model.Faces)[2] = new(4, 3, 6);
        var panel = Panel with { ActiveVertices = [3, 4, 5, 6] };
        var faces = PmxContacts.Analyze(model, [panel]).Single(x => x.Shape.Key == Upper).Panels["cloth"];
        Assert.Equal([3, 4, 5], faces[0].Targets);
        Assert.Equal(ContactPermission.Ambiguous, faces[1].Permission);
        Assert.Empty(faces[1].Targets);
        Assert.Throws<ArgumentException>(() => PmxContacts.Analyze(model,
            [new("a", [1], [3, 4, 5]), new("b", [2], [6])]));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(Other)]
    [InlineData(Arm)]
    public void MissingOrSelfBindingCannotBorrowPermission(int bone)
    {
        var model = Model([Body(Arm, 0, 2), Body(Veil, 1, 1)]);
        var vertex = model.Vertices[3];
        ((int[])vertex.BoneIndices)[1] = bone;
        ((float[])vertex.BoneWeights)[0] = .99f;
        ((float[])vertex.BoneWeights)[1] = .01f;
        var face = Analyze(model)[0];
        Assert.Equal(ContactPermission.Unresolved, face.Permission);
        Assert.Empty(face.Targets);
    }

    [Fact]
    public void EvenUnusedShapesAndMultipleBodiesOnOneBoneCount()
    {
        var model = Model([Body(Arm, 0, 2), Body(Twist, 0, 0), Body(Veil, 1, 1), Body(Veil, 1, 0)]);
        var row = PmxContacts.Analyze(model, [Panel]).Single(x => x.Shape.Key == Upper);
        Assert.Equal([0], row.Shape.Reference.BodyIndices);
        var face = row.Panels["cloth"][0];
        Assert.Equal(ContactPermission.Ambiguous, face.Permission);
        Assert.Equal(4, face.Pairs.Count);
        Assert.Single(face.Pairs, p => p.BodyAllows && p.ClothAllows);
        Assert.Empty(face.Targets);
    }

    [Fact]
    public void MissingClothOrLimbEvidenceCannotGrantAuxiliaryContact()
    {
        var model = Model([Body(Veil, 1, 1)]);
        var rows = PmxContacts.Analyze(model, [Panel]);
        var faces = rows.Single(x => x.Shape.Key == Upper).Panels["cloth"];
        Assert.Equal(ContactPermission.Auxiliary, faces[0].Permission);
        Assert.Equal([3, 4, 5], faces[0].Targets);
        Assert.Equal(ContactPermission.Unresolved, faces[1].Permission);
        Assert.Empty(faces[1].Targets);
        var unknown = rows.Single(x => x.Shape.Key == Upper with { Side = LimbSide.Left });
        Assert.Equal(ShapeSource.Skip, unknown.Shape.Reference.Source);
        Assert.All(unknown.Panels["cloth"], x => Assert.Empty(x.Targets));
        ((float[])model.Vertices[3].BoneWeights)[0] = 0;
        Assert.Equal(ContactPermission.Unresolved, Analyze(model)[0].Permission);
    }

    [Fact]
    public void ReplacingGeometryCannotChangeMasksAndOnlyExplicitChoicesOverrideThem()
    {
        var model = Model([Body(Arm, 0, 4), Body(Veil, 1, 1), Body(Other, 2, 1)]);
        string before = JsonSerializer.Serialize(model.RigidBodies);
        var automatic = Analyze(model);
        var choices = new Dictionary<string, bool>();
        var profile = new LimbProfile(Hash, new Dictionary<LimbKey, LimbOverride>
        {
            [Upper] = new(new ReferenceCapsule(Vector3.Zero, Vector3.UnitX, .2), choices)
        });
        var second = new ContactPanel("edge", [2], [6, 7]);
        LimbContacts Run() => PmxContacts.Analyze(model, [new("cloth", [1], [3, 4, 5]), second], Hash, profile)
            .Single(x => x.Shape.Key == Upper);
        var replaced = Run();
        Assert.Equal(ShapeSource.Manual, replaced.Shape.Reference.Source);
        Assert.Empty(replaced.Panels["cloth"][0].Targets);
        choices["cloth"] = true;
        choices["edge"] = false;
        var edited = Run();
        Assert.Equal([3, 4, 5], edited.Panels["cloth"][0].Targets);
        Assert.Empty(edited.Panels["edge"][0].Targets);
        Assert.Equal(automatic[0].Pairs, edited.Panels["cloth"][0].Pairs);
        Assert.Equal(ContactPermission.Masked, edited.Panels["cloth"][0].Permission);
        Assert.Equal(before, JsonSerializer.Serialize(model.RigidBodies));
        Assert.Empty(Analyze(model)[0].Targets);
        choices["missing"] = true;
        Assert.Throws<ArgumentException>(() => Run());
    }

    [Fact]
    public void SoftOwnershipSurvivesExplicitAllowance()
    {
        var model = Model([Body(Arm, 0, 2), Body(Veil, 1, 1)], soft: true);
        var profile = new LimbProfile(Hash, new Dictionary<LimbKey, LimbOverride>
        {
            [Upper] = new(null, new Dictionary<string, bool> { ["cloth"] = true })
        });
        var faces = PmxContacts.Analyze(model, [Panel], Hash, profile).Single(x => x.Shape.Key == Upper).Panels["cloth"];
        Assert.Equal([3, 4, 5], faces[0].SoftExcluded);
        Assert.Equal([6, 7], faces[1].SoftExcluded);
        Assert.All(faces, f => Assert.Empty(f.Targets));
    }

    [Fact]
    public void SoftOwnershipDoesNotRequireSimulatableRigidShapes()
    {
        var model = Model([Body(Arm, 0, 2, radius: 0), Body(Veil, 1, 1)], soft: true);
        Assert.Throws<ArgumentException>(() => PmxSoftBodyAdapter.Convert(model));
        var face = Analyze(model)[0];
        Assert.Equal([3, 4, 5], face.SoftExcluded);
        Assert.Empty(face.Targets);
    }

    [Theory]
    [InlineData(2, null, true)]
    [InlineData(0, null, false)]
    [InlineData(0, true, true)]
    [InlineData(2, false, false)]
    public void VerifiedChainRetainsMasksWhenOnlyTheSkinEvidenceIsMissing(int mask, bool? choice, bool enabled)
    {
        var model = Model([Body(Twist, 0, mask), Body(Veil, 1, 1)]);
        var choices = new Dictionary<string, bool>();
        if (choice.HasValue) choices["cloth"] = choice.Value;
        var cap = new ReferenceCapsule(Vector3.Zero, Vector3.UnitX, .2);
        var profile = new LimbProfile(Hash, new Dictionary<LimbKey, LimbOverride>
        {
            [Upper] = new(cap, choices),
            [Upper with { Side = LimbSide.Left }] = new(cap, new Dictionary<string, bool> { ["cloth"] = true })
        });
        foreach (var vertex in model.Vertices.Take(3)) ((int[])vertex.BoneIndices)[0] = Veil;
        Assert.Empty(Analyze(model)[0].Targets);
        var rows = PmxContacts.Analyze(model, [Panel], Hash, profile);
        var arm = rows.Single(x => x.Shape.Key == Upper);
        Assert.Equal(ShapeRejection.InsufficientWeight, arm.Shape.Analysis.Rejection);
        Assert.Equal(ShapeSource.Manual, arm.Shape.Reference.Source);
        var face = arm.Panels["cloth"][0];
        Assert.Equal(mask == 0 ? ContactPermission.Masked : ContactPermission.Mutual, face.Permission);
        Assert.Equal(enabled ? [3, 4, 5] : Array.Empty<int>(), face.Targets);
        var missing = rows.Single(x => x.Shape.Key == Upper with { Side = LimbSide.Left });
        Assert.Empty(missing.Panels["cloth"][0].Targets);
    }

    [Theory]
    [InlineData(true, ContactPermission.Mutual)]
    [InlineData(false, ContactPermission.Unresolved)]
    public void LimitedScaleDoesNotHideChainVerification(bool connected, ContactPermission expected)
    {
        var rig = new Fixture();
        rig.Bones[2] = Bone("heel", rig.Bones[2].Position);
        if (!connected) rig.Bones[Elbow] = Bone("右ひじ", rig.Bones[Elbow].Position);
        rig.Patch(Veil);
        var model = rig.Model(bodies: [Body(Arm, 0, 2), Body(Veil, 1, 1)]);
        var cap = new ReferenceCapsule(Vector3.Zero, Vector3.UnitX, .2);
        var profile = new LimbProfile(Hash, new Dictionary<LimbKey, LimbOverride>
        {
            [Upper] = new(cap, new Dictionary<string, bool> { ["cloth"] = true })
        });
        var rows = PmxContacts.Analyze(model, [new("cloth", [0], [0, 1, 2])], Hash, profile);
        var arm = rows.Single(x => x.Shape.Key == Upper);
        Assert.Equal(ShapeRejection.UnreliableScale, arm.Shape.Analysis.Rejection);
        Assert.Equal([0], arm.Shape.RelatedBodies);
        var face = arm.Panels["cloth"][0];
        Assert.Equal(expected, face.Permission);
        Assert.Equal(connected ? [0, 1, 2] : Array.Empty<int>(), face.Targets);
    }

    [Fact]
    public void ARepeatedCornerCannotGenerateAContact()
    {
        var model = Model([Body(Arm, 0, 2), Body(Veil, 1, 1)]);
        ((PmxTriangle[])model.Faces)[1] = new(3, 3, 4);
        var panel = Panel with { ActiveVertices = [3, 4, 6, 7] };
        var faces = PmxContacts.Analyze(model, [panel]).Single(x => x.Shape.Key == Upper).Panels["cloth"];
        Assert.Empty(faces[0].Targets);
    }

    [Fact]
    public void RejectStaleMembershipAndInvalidGroups()
    {
        var model = Model([]);
        Assert.Throws<ArgumentException>(() => PmxContacts.Analyze(model, [Panel, Panel]));
        Assert.Throws<ArgumentException>(() => PmxContacts.Analyze(model, [Panel with { ActiveVertices = [0] }]));
        Assert.Throws<InvalidDataException>(() => Analyze(Model([Body(Veil, 16, 1)])));
    }

    private static IReadOnlyList<FaceContact> Analyze(PmxModel model) =>
        PmxContacts.Analyze(model, [Panel]).Single(x => x.Shape.Key == Upper).Panels["cloth"];

    private static PmxModel Model(PmxRigidBody[] bodies, bool soft = false)
    {
        var rig = new Fixture();
        rig.Patch(Arm);
        rig.Patch(Veil, 1);
        rig.Patch(Other, 2);
        return rig.Model(bodies: bodies, softBodies: soft ? [new()
        {
            Name = "cloth", EnglishName = "", Type = PmxSoftBodyType.TriMesh, MaterialIndex = 0,
            Group = 1, CollisionGroup = ushort.MaxValue, Flags = 0, BLinkLength = 2, ClusterCount = 0,
            TotalMass = 1, CollisionMargin = .02f, AeroModel = 0,
            Config = new(1, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1), ClusterConfig = new(1, 1, 1, 0, 0, 0),
            Iterations = new(0, 4, 0, 4), MaterialConfig = new(1, 1, 1), Anchors = [], PinVertexIndices = []
        }] : []);
    }

    private static PmxRigidBody Body(int bone, byte group, int mask, float radius = .25f) => new()
    {
        Name = "", EnglishName = "", BoneIndex = bone, Group = group, CollisionGroup = (ushort)mask,
        Shape = PmxRigidBodyShape.Capsule, ShapeSize = new(radius, 1.5f, 0),
        Translation = new(1, 8, 0), Rotation = new(0, 0, MathF.PI / 2), Mass = 1,
        TranslationDamping = 0, RotationDamping = 0, Repulsion = 0, Friction = 0,
        Operation = PmxRigidBodyOperation.Static
    };
}
