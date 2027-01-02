// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Xunit;
using Yukiori.Formats;
using Yukiori.Physics.SurfaceContact;
using static Yukiori.Application.Tests.PmxLimbAdapterTests;

namespace Yukiori.Application.Tests;

public sealed class PmxPanelRecognitionTests
{
    private const int Columns = 7;
    private const int FaceCount = 8 * (Columns - 1);
    private const string Full = "1111111", Sparse = "1001001";

    [Theory]
    [InlineData(Full, 1, false)]
    [InlineData(Sparse, 1, false)]
    [InlineData("1000001", .1f, true)]
    [InlineData("1100011", 10, true)]
    public void AnonymousClothCrossesMaterialBoundaryAndKeepsSourceIndices(string anchors, float scale, bool anonymous)
    {
        var model = Grid(anchors, scale: scale, anonymous: anonymous);
        string before = JsonSerializer.Serialize(model);
        var result = PmxContacts.AnalyzeAutomatic(model);
        var panel = Assert.Single(result.Regions, r => r.Rejection == PanelRejection.None);
        Assert.Equal((4, 7), result.Hips);
        Assert.Equal(Enumerable.Range(0, FaceCount), panel.Faces);
        Assert.Equal(Enumerable.Range(0, Columns), panel.Fixed);
        Assert.Equal(Enumerable.Range(Columns, Columns), panel.Transition);
        Assert.Equal(Enumerable.Range(2 * Columns, 3 * Columns), panel.Free);
        Assert.Equal(anchors == Full ? RimEvidence.Direct : RimEvidence.Structural, panel.Evidence);
        Assert.Equal(Enumerable.Range(0, Columns).Where(i => anchors[i] == '0'), panel.Inferred);
        Assert.Equal(before, JsonSerializer.Serialize(model));
        if (anonymous) Assert.All(result.Contacts, c => Assert.Empty(c.Panels["0"].SelectMany(f => f.Targets)));
    }

    [Theory]
    [InlineData("0000000")]
    [InlineData("0001000")]
    [InlineData("1111000")]
    [InlineData("0011100")]
    public void ShortRunsCannotFreeTheRestOfTheWaist(string anchors)
    {
        var result = PmxContacts.AnalyzeAutomatic(Grid(anchors));
        Assert.Equal(PanelRejection.UncertainUpperBoundary, Assert.Single(result.Regions).Rejection);
        Assert.All(result.Contacts, row => Assert.Empty(row.Panels));
    }

    [Theory]
    [InlineData("pants")]
    [InlineData("plate")]
    [InlineData("ribbon")]
    [InlineData("remote")]
    [InlineData("shared")]
    [InlineData("winding")]
    [InlineData("flat")]
    [InlineData("grant")]
    [InlineData("missing")]
    [InlineData("invalidTotal")]
    [InlineData("interiorPin")]
    [InlineData("notch")]
    [InlineData("ambiguous")]
    public void UnsupportedMeshesHaveNoTargets(string kind)
    {
        string anchors = kind switch { "interiorPin" => "1111000", "notch" => "1110000", _ => Full };
        var result = PmxContacts.AnalyzeAutomatic(Grid(anchors, kind));
        if (kind == "ambiguous") Assert.Null(result.Hips);
        if (kind is "flat" or "winding") Assert.Equal(PanelRejection.InvalidTopology, Assert.Single(result.Regions).Rejection);
        if (kind is "interiorPin" or "notch")
            Assert.Equal(PanelRejection.UncertainUpperBoundary, Assert.Single(result.Regions).Rejection);
        Assert.All(result.Regions, r =>
        {
            Assert.NotEqual(PanelRejection.None, r.Rejection);
            Assert.Empty(r.Free);
            Assert.Empty(r.Transition);
        });
        Assert.All(result.Contacts, c => Assert.Empty(c.Panels));
    }

    [Theory]
    [InlineData("sewn", true)]
    [InlineData("absent", false)]
    [InlineData("reversed", false)]
    [InlineData("different", false)]
    [InlineData("duplicate", false)]
    [InlineData("detached", false)]
    [InlineData("offset", false)]
    public void WeakAttachmentNeedsUniqueContinuousOpposingEdges(string seam, bool accepted)
    {
        var result = PmxContacts.AnalyzeAutomatic(Grid(seam: seam));
        Assert.Equal(accepted ? 1 : 0, result.Regions.Count(p => p.Rejection == PanelRejection.None));
        if (accepted)
        {
            var region = Assert.Single(result.Regions);
            Assert.Equal(Enumerable.Range(0, FaceCount), region.Faces);
            Assert.Equal(Enumerable.Range(0, Columns), region.Inferred);
        }
    }

    [Theory]
    [InlineData("still", RimEvidence.Structural)]
    [InlineData("coherent", RimEvidence.Correlated)]
    [InlineData("opposed", RimEvidence.Conflict)]
    public void ProbeDirectionsCanVetoButCannotReplaceMissingSupport(string kind, RimEvidence expected)
    {
        var region = Assert.Single(PmxContacts.AnalyzeAutomatic(Grid(Sparse, kind)).Regions);
        Assert.Equal(expected, region.Evidence);
        Assert.Equal(expected == RimEvidence.Conflict ? PanelRejection.InconsistentMotion : PanelRejection.None,
            region.Rejection);
        Assert.All(PmxContacts.AnalyzeAutomatic(Grid("0001000", kind)).Contacts, c => Assert.Empty(c.Panels));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void AutomaticZonesRespectAuthorMasksAndExistingSoftBodies(bool allow, bool soft)
    {
        var result = PmxContacts.AnalyzeAutomatic(Grid(Sparse, allow: allow, soft: soft));
        var thigh = Assert.Single(result.Contacts, c => c.Shape.Key == new LimbKey(LimbSide.Right, LimbPart.Thigh));
        Assert.NotEqual(ShapeSource.Skip, thigh.Shape.Reference.Source);
        var faces = thigh.Panels["0"];
        Assert.Equal(FaceCount, faces.Count);
        Assert.All(faces, f => Assert.DoesNotContain(f.Targets, v => v < Columns));
        if (!soft) Assert.All(faces, f => Assert.Equal(allow ? ContactPermission.Mutual : ContactPermission.Masked, f.Permission));
        if (soft) Assert.Contains(Columns, faces.SelectMany(f => f.SoftExcluded));
        var targets = faces.SelectMany(f => f.Targets).Distinct().Order().ToArray();
        if (allow && !soft) Assert.Equal(Enumerable.Range(Columns, 4 * Columns), targets);
        else Assert.Empty(targets);
    }

    // Five rows, four joints per column and an independent thigh triangle.
    internal static PmxModel Grid(string anchors = Full, string kind = "still", float scale = 1,
        bool anonymous = false, string? seam = null, bool allow = true, bool soft = false, bool arm = false,
        Vector3? sheetNormal = null, bool reverseSheet = false)
    {
        var bones = new List<PmxBone>();
        int Joint(string name, Vector3 p, int parent = -1, int source = -1)
        {
            bones.Add(Bone(anonymous ? "" : name, scale * p, parent, source, source < 0 ? 0 : 1));
            return bones.Count - 1;
        }
        int waist = Joint("腰", new(0, 6.3f, 0));
        int pelvis = Joint("", new(0, 6.4f, 0), waist);
        int torso = Joint("", new(0, 7, 0), waist);
        Joint("頭", new(0, 10, 0), torso);
        foreach (string side in kind == "ambiguous" ? new[] { "右", "左", "別" } : ["右", "左"])
        {
            float x = side == "左" ? .5f : -.5f;
            int hip = Joint(side + "足", new(x, 6, 0), pelvis);
            int knee = Joint(side + "ひざ", new(x, 3, 0), hip);
            Joint(side + "足首", new(x, 0, 0), knee);
        }
        var vertices = new List<PmxVertex>();
        var faces = new List<PmxTriangle>();
        var bodies = new List<PmxRigidBody> { Body(4, 0, allow ? 2 : 0) };
        float[] drops = [0, .24f, .7f, 1.21f, 2.05f];
        if (kind == "notch") drops[1] = .45f;
        Vector3 Position(int row, int col) => new((col - 3) * (kind == "ribbon" ? .035f : .3f),
            7.35f - drops[row] - (kind == "notch" && row == 0 && col == 3 ? .33f : 0), kind == "remote" ? -3 : -.6f);
        int[,] joints = new int[drops.Length, Columns];
        for (int col = 0; col < Columns; col++)
        {
            int parent = pelvis;
            if (kind is "coherent" or "opposed")
            {
                var axis = kind == "opposed" && col >= 3 ? -Vector3.UnitZ : Vector3.UnitZ;
                bones.Add(new()
                {
                    Name = col == 2 ? "右腕" : col == 3 ? "左腕" : "", EnglishName = "", ParentIndex = pelvis,
                    Position = Position(0, col) + .5f * Vector3.UnitY, DeformDepth = 0,
                    Flags = PmxBoneFlags.FixedAxis, FixedAxis = axis
                });
                parent = bones.Count - 1;
            }
            for (int row = 1; row < drops.Length; row++)
            {
                parent = Joint("", Position(row, col), parent, kind == "grant" ? waist : -1);
                joints[row, col] = parent;
                bodies.Add(Body(parent, 1, 1));
            }
        }
        void Vertex(Vector3 p, int bone, float share = 0, Vector3? normal = null) => vertices.Add(new()
        {
            Position = scale * p, Normal = normal ?? Vector3.UnitZ, Uv = default, AdditionalUvs = [],
            WeightType = PmxVertexWeightType.Bdef4, BoneIndices = new[] { bone, torso, -1, -1 },
            BoneWeights = new[] { 1 - share, share, 0, 0 }, EdgeScale = 1
        });
        for (int row = 0; row < drops.Length; row++)
        for (int col = 0; col < Columns; col++)
        {
            int bone = joints[kind == "plate" ? 1 : Math.Max(row, 1), col];
            if (kind == "pants") bone = col < 3 ? 4 : 7;
            if (kind == "missing") bone = -1;
            int i = vertices.Count;
            Vertex(Position(row, col), bone,
                row == 0 && anchors[col] == '1' ? seam == null ? .65f : .15f : 0, sheetNormal);
            if (kind == "invalidTotal") ((float[])vertices[i].BoneWeights)[0] *= .99f;
            if (kind == "interiorPin" && row == 1 && col == 1)
            {
                var weights = (float[])vertices[i].BoneWeights;
                weights[0] = .4f;
                weights[1] = .6f;
            }
            if (row == 0 || col == 0) continue;
            faces.Add(new(i - Columns - 1, i - Columns, i));
            faces.Add(new(i - Columns - 1, i, i - 1));
        }
        if (reverseSheet)
            for (int i = 0; i < faces.Count; i++)
            {
                var (a, b, c) = faces[i];
                faces[i] = new(a, c, b);
            }
        if (kind == "shared") faces.Add(new(34, 0, 3));
        if (kind == "winding") faces[0] = new(0, 8, 1);
        if (kind == "flat") vertices[8] = vertices[1];
        if (seam != null && seam != "absent") AddYoke(seam);
        int last = vertices.Count;
        Vertex(new(-.25f, 5.8f, 0), 4);
        float y = kind == "limited" ? 5.4f : 3.2f;
        Vertex(new(-.25f, y, 0), 4);
        Vertex(new(-.5f, y, .25f), 4);
        faces.Add(new(last, last + 1, last + 2));
        if (arm)
        {
            int elbow = Joint("右ひじ", new(2, 8, 0), torso);
            int wrist = Joint("右手首", new(4, 8, 0), elbow);
            Joint("右中指1", new(5, 8, 0), wrist);
            foreach (int bone in new[] { elbow, wrist })
            {
                int first = vertices.Count;
                var p = bones[bone].Position / scale;
                Vertex(p, bone);
                float span = bone == wrist ? 1 : kind == "limitedArm" ? .25f : 2;
                Vertex(p + span * Vector3.UnitX, bone);
                Vertex(p + .1f * Vector3.UnitZ, bone);
                faces.Add(new(first, first + 1, first + 2));
            }
        }
        return Assemble(bones, vertices, faces, bodies, soft, arm ? 3 : 1);

        void AddYoke(string variant)
        {
            for (int copy = 0; copy < (variant == "duplicate" ? 2 : 1); copy++)
            {
                int start = vertices.Count;
                for (int c = 0; c < Columns; c++)
                    Vertex(Position(0, c) + (variant == "offset" ? .01f * Vector3.UnitZ : Vector3.Zero),
                        joints[1, c], variant == "different" ? .12f : .15f);
                for (int c = 0; c < Columns; c++)
                {
                    int i = start + c, j = vertices.Count;
                    Vertex(Position(0, c) + .45f * Vector3.UnitY, torso);
                    if (c == 0) continue;
                    faces.Add(variant == "reversed" ? new(i - 1, i, j) : new(i, i - 1, j));
                    if (seam != "detached") faces.Add(new(j, i - 1, j - 1));
                }
            }
        }
    }

    private static PmxModel Assemble(List<PmxBone> bones, List<PmxVertex> vertices, List<PmxTriangle> faces,
        List<PmxRigidBody> bodies, bool soft, int skin)
    {
        var fixture = new Fixture();
        PmxMaterial Material(int n, string name = "") => fixture.Model(name, indexCount: n * 3).Materials[0];
        return new()
        {
            Header = fixture.Model().Header, Name = "", EnglishName = "", Comment = "", EnglishComment = "",
            Bones = bones, Vertices = vertices, Faces = faces, RigidBodies = bodies, Textures = [],
            Materials = soft ? [Material(faces.Count - skin), Material(skin, "Skin")] :
                [Material(12), Material(faces.Count - 12 - skin), Material(skin, "Skin")],
            SoftBodies = soft ? [new()
            {
                Name = "", EnglishName = "", Type = PmxSoftBodyType.TriMesh, MaterialIndex = 0,
                Group = 1, CollisionGroup = ushort.MaxValue, Flags = 0, BLinkLength = 2, ClusterCount = 0,
                TotalMass = 1, CollisionMargin = .02f, AeroModel = 0,
                Config = new(1, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1), ClusterConfig = new(1, 1, 1, 0, 0, 0),
                Iterations = new(0, 4, 0, 4), MaterialConfig = new(1, 1, 1), Anchors = [], PinVertexIndices = []
            }] : [], Morphs = [], DisplayFrames = [], Joints = []
        };
    }

    private static PmxRigidBody Body(int bone, byte group, int mask) => new()
    {
        Name = "", EnglishName = "", BoneIndex = bone, Group = group, CollisionGroup = (ushort)mask,
        Shape = PmxRigidBodyShape.Capsule, ShapeSize = new(.25f, 2.5f, 0),
        Translation = new(-.5f, 4.5f, 0), Rotation = default, Mass = 1,
        TranslationDamping = 0, RotationDamping = 0, Repulsion = 0, Friction = 0,
        Operation = group == 0 ? PmxRigidBodyOperation.Static : PmxRigidBodyOperation.Dynamic
    };
}
