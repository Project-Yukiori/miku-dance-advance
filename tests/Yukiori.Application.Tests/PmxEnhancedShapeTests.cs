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

public sealed class PmxEnhancedShapeTests
{
    private static readonly LimbKey Forearm = new(LimbSide.Right, LimbPart.Forearm);

    [Theory]
    [InlineData(1, true)]
    [InlineData(1, false)]
    [InlineData(4, false)]
    [InlineData(.5f, false)]
    public void LocalRadiusNeedsIndependentSupportAndKeepsStandardEvidence(float scale, bool oversized)
    {
        var rig = DistalPatch();
        var model = rig.Model(scale: scale, bodies: oversized ? [Body(Elbow, 1)] : []);
        var original = Standard(model);
        Assert.Equal(ShapeSource.Skip, original.Reference.Source);
        Assert.Null(original.Enhancement);
        Assert.Equal(ShapeRejection.EstimateOutsideBounds, original.Analysis.Rejection);
        Assert.Equal(SurfaceFit.SparseSections, original.Analysis.Fit);
        Assert.True(original.Analysis.EstimatedRadius > original.Analysis.MaximumRadius);
        if (oversized) Assert.Equal(ShapeIssue.TooWide, Assert.Single(original.Analysis.Measurements).Issues);

        var row = Enhanced(model);
        Assert.Equal(ShapeSource.LocalSections, row.Reference.Source);
        Assert.Empty(row.Reference.BodyIndices);
        Assert.Equal(original.RelatedBodies, row.RelatedBodies);
        Assert.Equal(JsonSerializer.Serialize(original.Analysis), JsonSerializer.Serialize(row.Analysis));
        var estimate = Assert.IsType<SectionEstimate>(row.Enhancement);
        Assert.Equal(SectionStatus.Accepted, estimate.Status);
        Assert.Equal(3, estimate.Count);
        Assert.True(estimate.NearEnd);
        Assert.Equal(.1375 * scale, estimate.NeighborRadius!.Value, 5);
        var capsule = row.Reference.Capsule!.Value;
        Assert.Equal(estimate.LocalRadius, capsule.Radius);
        Assert.Equal(.125 * scale, capsule.Radius, 5);
        Assert.Equal(2.125 * scale, capsule.Start.X, 5);
        Assert.Equal(3.875 * scale, capsule.End.X, 5);
        Assert.InRange(capsule.Radius, row.Analysis.MinimumRadius, row.Analysis.MaximumRadius);
        Assert.Equal(ShapeSource.Skip, Standard(model).Reference.Source);
        var automatic = PmxContacts.AnalyzeAutomaticEnhanced(model);
        Assert.Equal(capsule, automatic.Contacts.Single(r => r.Shape.Key == Forearm).Shape.Reference.Capsule);
        Assert.Equal(ShapeSource.Skip, PmxContacts.AnalyzeAutomatic(model)
            .Contacts.Single(r => r.Shape.Key == Forearm).Shape.Reference.Source);
    }

    [Theory]
    [InlineData(0, .125f, 0, 3.08f, SectionStatus.MissingNeighbor)]
    [InlineData(.25f, .125f, 0, 3.08f, SectionStatus.Disagreement)]
    [InlineData(.125f, .125f, 0, 3.24f, SectionStatus.Insufficient)]
    [InlineData(.125f, .0625f, 0, 3.08f, SectionStatus.OutsideBounds)]
    [InlineData(.125f, .10f, .05f, 3.08f, SectionStatus.Inconsistent)]
    public void NoClampingOrExtrapolatingFromWeakEvidence(float palm, float radius, float offset, float from,
        SectionStatus status)
    {
        var rig = DistalPatch(palm, radius, offset, from);
        // A well supported opposite end cannot vouch for a patch near the wrist.
        Tube(rig, Arm, 0, 2, .125f);
        var row = Enhanced(rig.Model());
        Assert.Equal(status, row.Enhancement!.Status);
        Assert.Equal(ShapeSource.Skip, row.Reference.Source);
        Assert.Null(row.Reference.Capsule);
    }

    [Theory]
    [InlineData(3.69f, .14f, SectionStatus.Inconsistent)]
    [InlineData(3.78f, .145f, SectionStatus.OutsideBounds)]
    public void AStrongTaperCannotBeHiddenByTheMedian(float end, float radius, SectionStatus expected)
    {
        var rig = new Fixture();
        Tube(rig, Elbow, 3.08f, end, .06f, endRadius: radius);
        Tube(rig, Wrist, 4, 5, .1f);
        var row = Enhanced(rig.Model());
        Assert.Equal(expected, row.Enhancement!.Status);
        Assert.Equal(ShapeSource.Skip, row.Reference.Source);
    }

    [Fact]
    public void OtherSideAndSkeletonAloneCannotCorroborate()
    {
        var rig = DistalPatch(palm: 0);
        int wrist = rig.Bones.Count;
        rig.Bones.Add(Bone("左手首", new(4, 8, 0)));
        rig.Bones.Add(Bone("左中指１", new(5, 8, 0), wrist));
        Tube(rig, wrist, 4, 5, .125f);
        rig.Triangle(Wrist, new(4, 8, .2f), new(5, 8, .2f), new(4, 8.2f, 0));
        var rows = PmxLimbShapes.AnalyzeEnhanced(rig.Model());
        Assert.Equal(ShapeSource.Mesh, rows.Single(r => r.Key == new LimbKey(LimbSide.Left, LimbPart.Palm)).Reference.Source);
        Assert.Equal(ShapeSource.Skeleton, rows.Single(r => r.Key == new LimbKey(LimbSide.Right, LimbPart.Palm)).Reference.Source);
        var row = rows.Single(r => r.Key == Forearm);
        Assert.Equal(SectionStatus.MissingNeighbor, row.Enhancement!.Status);
        Assert.Equal(ShapeSource.Skip, row.Reference.Source);
    }

    [Fact]
    public void ProximalPatchUsesUpperArmAndDistalUpperArmUsesForearm()
    {
        var rig = new Fixture();
        Tube(rig, Elbow, 2.25f, 2.9f, .125f);
        Tube(rig, Arm, 0, 2, .15f);
        var result = Enhanced(rig.Model());
        Assert.False(result.Enhancement!.NearEnd);
        Assert.Equal(.125, result.Reference.Capsule!.Value.Radius, 5);

        rig = new Fixture();
        Tube(rig, Arm, 1.08f, 1.74f, .15f);
        Tube(rig, Elbow, 2, 4, .125f);
        var arm = PmxLimbShapes.AnalyzeEnhanced(rig.Model()).Single(r => r.Key == Forearm with { Part = LimbPart.UpperArm });
        Assert.True(arm.Enhancement!.NearEnd);
        Assert.Equal(.15, arm.Reference.Capsule!.Value.Radius, 5);
    }

    [Theory]
    [InlineData(0, ContactPermission.Masked)]
    [InlineData(1, ContactPermission.Mutual)]
    public void RejectedBodyStillControlsEveryTarget(int mask, ContactPermission permission)
    {
        var rig = DistalPatch();
        rig.Patch(Veil);
        var model = rig.Model(bodies: [Body(Elbow, mask), Body(Veil, 1)]);
        var options = new JsonSerializerOptions { IncludeFields = true };
        string before = JsonSerializer.Serialize(model.RigidBodies, options);
        var face = model.Faces[^1];
        int[] vertices = [face.A, face.B, face.C];
        ContactPanel[] panels = [new("cloth", [model.Faces.Count - 1], vertices)];
        var old = PmxContacts.Analyze(model, panels).Single(x => x.Shape.Key == Forearm).Panels["cloth"].Single();
        var row = PmxContacts.AnalyzeEnhanced(model, panels).Single(x => x.Shape.Key == Forearm);
        var current = row.Panels["cloth"].Single();
        Assert.Equal([0], row.Shape.RelatedBodies);
        Assert.Equal(ShapeSource.LocalSections, row.Shape.Reference.Source);
        Assert.Equal(permission, current.Permission);
        Assert.Equal(old.Permission, current.Permission);
        Assert.Equal(old.Pairs, current.Pairs);
        Assert.Empty(old.Targets);
        Assert.Equal(mask == 0 ? [] : vertices, current.Targets);
        Assert.Equal(before, JsonSerializer.Serialize(model.RigidBodies, options));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OverridesAreRetainedAndCannotSupplyMeshEvidence(bool manualTarget)
    {
        var key = manualTarget ? Forearm : Forearm with { Part = LimbPart.Palm };
        var capsule = new ReferenceCapsule(Vector3.Zero, Vector3.UnitY, .125);
        var edit = new LimbOverride(capsule, new Dictionary<string, bool> { ["cloth"] = false });
        var profile = new LimbProfile(new string('b', 64), new Dictionary<LimbKey, LimbOverride> { [key] = edit });
        var model = DistalPatch().Model();
        var shapes = PmxLimbShapes.AnalyzeEnhanced(model, profile.ModelSha256, profile);
        var edited = shapes.Single(x => x.Key == key);
        Assert.Equal(ShapeSource.Manual, edited.Reference.Source);
        Assert.Equal(capsule, edited.Reference.Capsule);
        Assert.False(edited.Contacts["cloth"]);
        Assert.Null(edited.Enhancement);
        if (!manualTarget)
            Assert.Equal(SectionStatus.MissingNeighbor, shapes.Single(x => x.Key == Forearm).Enhancement!.Status);
        Assert.Throws<ArgumentException>(() => PmxLimbShapes.AnalyzeEnhanced(model, new string('c', 64), profile));
    }

    [Theory]
    [InlineData(.125f, ShapeSource.Author)]
    [InlineData(.2f, ShapeSource.Skeleton)]
    public void ExistingReferencesAreNeverReplaced(float radius, ShapeSource expected)
    {
        var model = DistalPatch(radius: radius).Model(bodies: expected == ShapeSource.Author ? [Body(Elbow, 1, radius)] : []);
        var row = Enhanced(model);
        Assert.Equal(expected, row.Reference.Source);
        Assert.Null(row.Enhancement);
        Assert.Equal(Standard(model).Reference.Capsule, row.Reference.Capsule);
        var palm = PmxLimbShapes.AnalyzeEnhanced(model).Single(x => x.Key == Forearm with { Part = LimbPart.Palm });
        Assert.Equal(ShapeSource.Mesh, palm.Reference.Source);
        Assert.Null(palm.Enhancement);
    }

    private static LimbShape Standard(PmxModel model) => PmxLimbShapes.Analyze(model).Single(r => r.Key == Forearm);
    private static LimbShape Enhanced(PmxModel model) => PmxLimbShapes.AnalyzeEnhanced(model).Single(r => r.Key == Forearm);

    private static Fixture DistalPatch(float palm = .125f, float radius = .125f, float offset = 0, float from = 3.08f)
    {
        var rig = new Fixture();
        Tube(rig, Elbow, from, 3.78f, radius, offset);
        if (palm > 0) Tube(rig, Wrist, 4, 5, palm);
        return rig;
    }

    private static void Tube(Fixture rig, int bone, float from, float to, float radius, float offset = 0,
        float? endRadius = null)
    {
        Vector3 Ring(float x, int i)
        {
            float r = x == to ? endRadius ?? radius : radius;
            return new(x, 8 + r * MathF.Cos(i * MathF.PI / 8), offset + r * MathF.Sin(i * MathF.PI / 8));
        }
        for (int i = 0; i < 16; i++)
        {
            rig.Triangle(bone, Ring(from, i), Ring(to, i), Ring(to, i + 1));
            rig.Triangle(bone, Ring(from, i), Ring(to, i + 1), Ring(from, i + 1));
        }
    }

    private static PmxRigidBody Body(int bone, int mask, float radius = .6f) => new()
    {
        Name = "", EnglishName = "", BoneIndex = bone, Group = 0, CollisionGroup = (ushort)mask,
        Shape = PmxRigidBodyShape.Capsule, ShapeSize = new(radius, 1.5f, 0),
        Translation = new(3, 8, 0), Rotation = new(0, 0, MathF.PI / 2), Mass = 1,
        TranslationDamping = 0, RotationDamping = 0, Repulsion = 0, Friction = 0,
        Operation = PmxRigidBodyOperation.Static
    };
}
