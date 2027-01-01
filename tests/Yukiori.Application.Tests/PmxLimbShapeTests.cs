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

public sealed class PmxLimbShapeTests
{
    private static readonly LimbKey Upper = new(LimbSide.Right, LimbPart.UpperArm);
    private static readonly string ModelId = new('a', 64);

    [Theory]
    [InlineData(.25, 0, ShapeSource.Author, ShapeIssue.None)]
    [InlineData(.70, 0, ShapeSource.Mesh, ShapeIssue.TooWide)]
    [InlineData(.25, .2, ShapeSource.Mesh, ShapeIssue.OffAxis)]
    [InlineData(null, 0, ShapeSource.Mesh, null)]
    public void OnlyTheAffectedSegmentChanges(double? radius, double offset, ShapeSource source, ShapeIssue? issue)
    {
        var rig = Tube();
        rig.Triangle(Elbow, new(2, 8, 0), new(4, 8, 0), new(2, 8, .1f));
        var adjacent = Body(Elbow, center: 3);
        var model = rig.Model(bodies: radius == null ? [adjacent] : [adjacent, Body(Arm, (float)radius, (float)offset)]);
        string before = Snapshot(model);
        var rows = PmxLimbShapes.Analyze(model);
        var upper = rows.Single(r => r.Key == Upper);
        Assert.Equal(source, upper.Reference.Source);
        if (issue == null) Assert.Empty(upper.RelatedBodies);
        else
        {
            Assert.Equal([1], upper.RelatedBodies);
            var measurement = Assert.Single(upper.Analysis.Measurements);
            Assert.Equal(issue, measurement.Issues);
            Assert.Equal(offset, measurement.Offset, 6);
            Assert.Equal(radius!.Value, measurement.Radius, 6);
        }
        if (source == ShapeSource.Author) Assert.Equal([1], upper.Reference.BodyIndices);
        else
        {
            var capsule = upper.Reference.Capsule!.Value;
            Assert.Equal(.25, capsule.Radius, 6);
            Assert.Equal(.25, capsule.Start.X, 6);
            Assert.Equal(1.75, capsule.End.X, 6);
            Assert.Empty(upper.Reference.BodyIndices);
        }
        var forearm = rows.Single(r => r.Key == new LimbKey(LimbSide.Right, LimbPart.Forearm));
        Assert.Equal(ShapeSource.Author, forearm.Reference.Source);
        Assert.Equal([0], forearm.Reference.BodyIndices);
        Assert.Equal(before, Snapshot(model));
    }

    [Theory]
    [InlineData(.02, 1.5, 90, 1, ShapeIssue.TooNarrow)]
    [InlineData(.25, 1.5, 45, 1, ShapeIssue.Misaligned)]
    [InlineData(.25, 5, 90, 1, ShapeIssue.TooLong)]
    [InlineData(.25, 1.5, 90, 4, ShapeIssue.Outside)]
    [InlineData(0, 1.5, 90, 1, ShapeIssue.Invalid)]
    [InlineData(float.NaN, 1.5, 90, 1, ShapeIssue.Invalid)]
    public void RejectionIsMeasuredOnTheSolid(float radius, float height, float degrees, float center, ShapeIssue issue)
    {
        var row = Select(Tube().Model(bodies: [Body(Arm, radius, height: height, degrees: degrees, center: center)]));
        var measurement = Assert.Single(row.Analysis.Measurements);
        Assert.Equal(issue, measurement.Issues);
        if (issue == ShapeIssue.Misaligned) Assert.Equal(45, measurement.Angle!.Value, 4);
        Assert.Equal(ShapeSource.Mesh, row.Reference.Source);
    }

    [Fact]
    public void OverlapAndGapsDoNotAddCoverageAndOneWholeBodyWins()
    {
        var first = Body(Arm, center: .5f, height: .5f);
        var last = Body(Twist, center: 1.5f, height: .5f);
        var gap = Body(Partial, center: 1.75f, height: .5f);
        var rig = Tube();
        var broken = Select(rig.Model(bodies: [first, first, gap]));
        Assert.Equal(ShapeSource.Mesh, broken.Reference.Source);
        Assert.Equal(BodySelection.InsufficientCoverage, broken.Analysis.Selection);
        Assert.Equal(.5, broken.Analysis.Coverage, 6);
        var joined = Select(rig.Model(bodies: [first, last]));
        Assert.Equal([0, 1], joined.Reference.BodyIndices);
        Assert.Equal(1, joined.Analysis.Coverage, 6);
        var whole = Select(rig.Model(bodies: [first, last, Body(Arm, shape: PmxRigidBodyShape.Box, height: 1)]));
        Assert.Equal([2], whole.Reference.BodyIndices);
        Assert.Equal([0, 1, 2], whole.RelatedBodies);
    }

    [Fact]
    public void DistalIsExcludedButControlAndWeightedCopyAreBothKept()
    {
        var rig = new Fixture();
        rig.Triangle(Copy, new(0, 5, 0), new(0, 2, 0), new(0, 5, .1f));
        var model = rig.Model(bodies: [Body(Knee), Body(Leg), Body(Copy), Body(CopyKnee)]);
        var thigh = PmxLimbShapes.Analyze(model).Single(r => r.Key == new LimbKey(LimbSide.Right, LimbPart.Thigh));
        Assert.Equal([Copy, CopyKnee], thigh.Location.Evidence!.Chain);
        Assert.Equal([1, 2], thigh.RelatedBodies);
    }

    [Fact]
    public void MissingSurfaceUsesProportionsButSparseNarrowSurfaceCanVetoEstimate()
    {
        var rig = Tube();
        var fallback = Select(rig.Model("Sleeve"));
        Assert.Equal(ShapeSource.Skeleton, fallback.Reference.Source);
        Assert.Equal(.26, fallback.Reference.Capsule!.Value.Radius, 10);
        Assert.Equal(SurfaceFit.NoTriangles, fallback.Analysis.Fit);

        var sparse = new Fixture();
        sparse.Triangle(Arm, new(.5f, 8, .1f), new(1.5f, 8, .1f), new(1, 8.1f, 0));
        var rejected = Select(sparse.Model(bodies: [Body(Arm)]));
        Assert.Equal(ShapeSource.Skip, rejected.Reference.Source);
        Assert.Null(rejected.Reference.Capsule);
        Assert.Equal(ShapeRejection.EstimateOutsideBounds, rejected.Analysis.Rejection);
        Assert.Equal(SurfaceFit.SparseSections, rejected.Analysis.Fit);
        Assert.Equal(.15, rejected.Analysis.MaximumRadius, 5);
        Assert.Equal(.26, rejected.Analysis.EstimatedRadius);
        Assert.Equal(ShapeIssue.TooWide, Assert.Single(rejected.Analysis.Measurements).Issues);
    }

    [Fact]
    public void OffChainTwistWithNoGrantCannotSupplyMajorityWeightByName()
    {
        var rig = new Fixture();
        rig.Bones[Twist] = Bone("右腕捩", new(1, 8, 0), Arm);
        rig.Bones[Elbow] = Bone("右ひじ", new(2, 8, 0), Arm);
        rig.Patch(Twist);
        var row = Select(rig.Model(bodies: [Body(Arm), Body(Twist)]));
        Assert.Equal(ShapeRejection.InsufficientWeight, row.Analysis.Rejection);
        Assert.Equal(ShapeSource.Skip, row.Reference.Source);
        Assert.Equal([0], row.RelatedBodies);
        Assert.Empty(row.Analysis.Measurements);
    }

    [Fact]
    public void ManualChoicesSurviveReanalysisAndNeverRewriteMasks()
    {
        var cap = new ReferenceCapsule(new(0, 8, 0), new(2, 8, 0), .19);
        var contacts = new Dictionary<string, bool> { ["front"] = false, ["back"] = true };
        var profile = new LimbProfile(ModelId, new Dictionary<LimbKey, LimbOverride> { [Upper] = new(cap, contacts) });
        var rig = Tube();
        var original = rig.Model(bodies: [Body(Arm)]);
        var mesh = rig.Model();
        var skeleton = rig.Model("Cloth");
        rig.Bones[Arm] = Bone("unknown", new(0, 8, 0));
        foreach (var (model, expected) in new[] { (original, ShapeSource.Author), (mesh, ShapeSource.Mesh),
            (skeleton, ShapeSource.Skeleton), (rig.Model(), ShapeSource.Skip), (original, ShapeSource.Author) })
        {
            string before = Snapshot(model);
            var row = PmxLimbShapes.Analyze(model, ModelId, profile).Single(r => r.Key == Upper);
            Assert.Equal(expected, row.Analysis.Automatic.Source);
            Assert.Equal(ShapeSource.Manual, row.Reference.Source);
            Assert.Equal(cap, row.Reference.Capsule);
            Assert.NotSame(contacts, row.Contacts);
            Assert.True(row.Contacts["back"]);
            Assert.False(row.Contacts["front"]);
            Assert.Equal(before, Snapshot(model));
            Assert.Equal(expected, Select(model).Reference.Source);
        }
    }

    [Theory]
    [InlineData(.25f, .001f, ShapeIssue.TooNarrow)]
    [InlineData(.001f, .25f, ShapeIssue.TooNarrow)]
    [InlineData(.5f, .001f, ShapeIssue.TooWide | ShapeIssue.TooNarrow)]
    [InlineData(.25f, .125f, ShapeIssue.None)]
    public void BoxRequiresBothTransverseHalfExtentsInRange(float width, float depth, ShapeIssue issues)
    {
        var box = Body(Arm, width, height: 1, shape: PmxRigidBodyShape.Box, depth: depth);
        var row = Select(Tube().Model(bodies: [box]));
        var measurement = Assert.Single(row.Analysis.Measurements);
        Assert.Equal(1, measurement.Coverage, 6);
        Assert.Equal(issues, measurement.Issues);
        Assert.Equal(issues == ShapeIssue.None ? ShapeSource.Author : ShapeSource.Mesh, row.Reference.Source);
        Assert.Equal([0], row.RelatedBodies);
    }

    [Fact]
    public void SphereHasNoDirectionAndIgnoresUnusedHeight()
    {
        var model = Tube().Model(bodies: [Body(Arm, height: 10, shape: PmxRigidBodyShape.Sphere)]);
        var row = Select(model);
        var sphere = Assert.Single(row.Analysis.Measurements);
        Assert.Null(sphere.Angle);
        Assert.Equal(.25, sphere.Coverage);
        Assert.Equal(ShapeIssue.None, sphere.Issues);
        Assert.Equal(BodySelection.InsufficientCoverage, row.Analysis.Selection);
    }

    [Fact]
    public void FlattenedPalmUsesBothSpansAndFingerRequiresEveryJoint()
    {
        var rig = new Fixture();
        rig.Bones.Add(Bone("右人指1", new(5, 8, .2f), Wrist));
        rig.Bones.Add(Bone("右小指1", new(5, 8, -.2f), Wrist));
        int second = rig.Bones.Count;
        rig.Bones.Add(Bone("右中指2", new(5.2f, 8, 0), Finger));
        rig.Bones.Add(Bone("右中指3", new(5.4f, 8, 0), second));
        for (int i = 0; i < 4; i++)
        {
            float y = i < 2 ? 7.9f : 8.1f;
            float z = i % 2 == 0 ? -.2f : .2f;
            for (int j = 0; j < 2; j++)
                rig.Triangle(Wrist, new(4.25f, y, z), new(4.5f, y, -z), new(4.75f, y, z));
        }
        void Weight(int joint) => rig.Triangle(joint, new(5, 8, 0), new(5.4f, 8, 0), new(5, 8, .03f));
        Weight(Finger);
        Weight(second);
        var key = new LimbKey(LimbSide.Right, LimbPart.Palm, LimbFinger.Middle);
        var rows = PmxLimbShapes.Analyze(rig.Model());
        var palm = rows.Single(r => r.Key == key with { Finger = null });
        Assert.Equal(ShapeSource.Mesh, palm.Reference.Source);
        Assert.Equal(Math.Sqrt(.4 * .2) / 2, palm.Reference.Capsule!.Value.Radius, 6);
        Assert.Equal(ShapeRejection.InsufficientWeight, rows.Single(r => r.Key == key).Analysis.Rejection);
        Weight(second + 1);
        var shaft = PmxLimbShapes.Analyze(rig.Model("Cloth")).Single(r => r.Key == key);
        Assert.Equal(ShapeSource.Skeleton, shaft.Reference.Source);
        Assert.Equal(.044, shaft.Reference.Capsule!.Value.Radius, 6);
        Assert.Equal([Finger, second, second + 1], shaft.Location.Evidence!.Chain);
    }

    [Fact]
    public void FailedWeightCheckKeepsVerifiedTwistLinksForManualCapsule()
    {
        var rig = new Fixture();
        rig.Patch(Veil);
        var cap = new ReferenceCapsule(new(0, 8, 0), new(2, 8, 0), .19);
        var edit = new LimbOverride(cap, new Dictionary<string, bool>());
        var profile = new LimbProfile(ModelId, new Dictionary<LimbKey, LimbOverride> { [Upper] = edit });
        var model = rig.Model(bodies: [Body(Arm), Body(Twist), Body(Partial), Body(Elbow)]);
        var row = PmxLimbShapes.Analyze(model, ModelId, profile).Single(r => r.Key == Upper);
        Assert.Equal(ShapeRejection.InsufficientWeight, row.Analysis.Rejection);
        Assert.Equal(ShapeSource.Manual, row.Reference.Source);
        Assert.Equal([0, 1, 2], row.RelatedBodies);
    }

    [Fact]
    public void InvalidProfileCannotBind()
    {
        var model = Tube().Model();
        var edits = new Dictionary<LimbKey, LimbOverride>();
        var profile = new LimbProfile(ModelId, edits);
        Assert.Throws<ArgumentException>(() => PmxLimbShapes.Analyze(model, new string('b', 64), profile));
        edits[Upper] = new(new(Vector3.Zero, Vector3.One, double.NaN), new Dictionary<string, bool>());
        Assert.Throws<ArgumentException>(() => PmxLimbShapes.Analyze(model, ModelId, profile));
        edits.Clear();
        edits[Upper with { Finger = LimbFinger.Index }] = new(null, new Dictionary<string, bool>());
        Assert.Throws<ArgumentException>(() => PmxLimbShapes.Analyze(model, ModelId, profile));
    }

    private static LimbShape Select(PmxModel model) => PmxLimbShapes.Analyze(model).Single(r => r.Key == Upper);

    private static string Snapshot(PmxModel model) => JsonSerializer.Serialize(model.RigidBodies,
        new JsonSerializerOptions { IncludeFields = true });

    private static Fixture Tube()
    {
        var rig = new Fixture();
        static Vector3 Ring(float x, int i) =>
            new(x, 8 + .25f * MathF.Cos(i * MathF.PI / 8), .25f * MathF.Sin(i * MathF.PI / 8));
        for (int i = 0; i < 16; i++)
        {
            rig.Triangle(Arm, Ring(0, i), Ring(2, i), Ring(2, i + 1));
            rig.Triangle(Arm, Ring(0, i), Ring(2, i + 1), Ring(0, i + 1));
        }
        return rig;
    }

    private static PmxRigidBody Body(int bone, float radius = .25f, float offset = 0, float height = 1.5f,
        float degrees = 90, float center = 1, PmxRigidBodyShape shape = PmxRigidBodyShape.Capsule,
        float? depth = null) => new()
    {
        Name = "", EnglishName = "", BoneIndex = bone, Shape = shape, Group = 3, CollisionGroup = 0xFFBF,
        ShapeSize = new(radius, height, shape == PmxRigidBodyShape.Box ? depth ?? radius : 0),
        Translation = new(center, 8, offset), Rotation = new(0, 0, degrees * MathF.PI / 180),
        Mass = 2, TranslationDamping = .4f, RotationDamping = .6f, Repulsion = .1f, Friction = .8f,
        Operation = PmxRigidBodyOperation.Static
    };
}
