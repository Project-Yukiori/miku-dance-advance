// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.Numerics;
using Yukiori.Core;
using Yukiori.Formats;
using Xunit;

namespace Yukiori.Application.Tests;

public sealed class PmxModelClassifierTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "pmx-classifier-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Theory]
    [InlineData(PmxModelKind.Character, ModelRole.Character, null, false)]
    [InlineData(PmxModelKind.IndoorEnvironment, ModelRole.Environment, true, false)]
    [InlineData(PmxModelKind.OutdoorEnvironment, ModelRole.Environment, false, false)]
    [InlineData(PmxModelKind.Skydome, ModelRole.Environment, false, false)]
    [InlineData(PmxModelKind.Prop, ModelRole.Prop, null, false)]
    public void ToSuggestedPurposeMatchesContractAndPassesShadingPolicyValidation(
        PmxModelKind kind,
        ModelRole expectedRole,
        bool? expectedIndoor,
        bool expectedPhysicalStage)
    {
        ModelPurpose purpose = PmxModelClassifier.ToSuggestedPurpose(kind);

        Assert.Equal(expectedRole, purpose.Role);
        Assert.Equal(expectedIndoor, purpose.EnvironmentIndoor);
        Assert.Equal(expectedPhysicalStage, purpose.PhysicalStage);

        // Must pass SceneModelShadingPolicy.ValidatePurpose via Apply without throwing.
        OriginalFrameScene frame = EditedMotionProjectTests.Rest(EditedMotionProjectTests.Model());
        OriginalFrameScene applied = SceneModelShadingPolicy.Apply(frame, purpose);
        Assert.NotNull(applied);
    }

    [Fact]
    public void ToSuggestedPurposeRejectsUndefinedKind()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PmxModelClassifier.ToSuggestedPurpose((PmxModelKind)999));
    }

    [Fact]
    public void ClassifyThrowsOnNullModel()
    {
        Assert.Throws<ArgumentNullException>(() => PmxModelClassifier.Classify(null!));
    }

    [Theory]
    [InlineData("mmd-jp")]
    [InlineData("vrm")]
    [InlineData("mixamo")]
    [InlineData("biped")]
    [InlineData("zh-cn")]
    [InlineData("unreal")]
    public void MultiConventionHumanoidSkeletonsClassifyAsHighConfidenceCharacter(string convention)
    {
        PmxModel model = BuildHumanoidModel(convention, includeIk: true, includeMorphs: true, includeRigidBodies: true);
        PmxModelClassification result = PmxModelClassifier.Classify(model);

        Assert.Equal(PmxModelKind.Character, result.Kind);
        Assert.Equal(new ModelPurpose(ModelRole.Character), result.SuggestedPurpose);
        Assert.Equal(PmxModelConfidenceLevel.High, result.ConfidenceLevel);
        Assert.InRange(result.Confidence, 0.85f, 1.0f);
        Assert.Contains(result.Reasons, r => r.Code == PmxModelEvidenceCode.CoreHumanoidSkeleton);
        Assert.Contains(result.Reasons, r => r.Code == PmxModelEvidenceCode.LimbIkChains);
        Assert.Contains(result.Reasons, r => r.Code == PmxModelEvidenceCode.FacialMorphCluster);
        AssertValidInvariants(result);
    }

    [Fact]
    public void ObfuscatedBoneNameHumanoidClassifiesViaNameIndependentTopology()
    {
        PmxModel withRig = BuildObfuscatedHumanoid(includeIkAndRb: true);
        PmxModelClassification resultWithRig = PmxModelClassifier.Classify(withRig);

        Assert.Equal(PmxModelKind.Character, resultWithRig.Kind);
        Assert.Equal(PmxModelConfidenceLevel.High, resultWithRig.ConfidenceLevel);
        Assert.Contains(resultWithRig.Reasons, r => r.Code == PmxModelEvidenceCode.BilateralBoneSymmetry);
        Assert.Contains(resultWithRig.Reasons, r => r.Code == PmxModelEvidenceCode.LimbIkChains);
        Assert.Contains(resultWithRig.Reasons, r => r.Code == PmxModelEvidenceCode.CharacterRigidBodyRig);
        AssertValidInvariants(resultWithRig);

        // Even with zero rigid bodies, zero IK, and zero morphs, a clean obfuscated humanoid skeleton is detected.
        PmxModel pureKinematic = BuildObfuscatedHumanoid(includeIkAndRb: false);
        PmxModelClassification resultKinematic = PmxModelClassifier.Classify(pureKinematic);

        Assert.Equal(PmxModelKind.Character, resultKinematic.Kind);
        Assert.Contains(resultKinematic.Reasons, r => r.Code == PmxModelEvidenceCode.BilateralBoneSymmetry);
        Assert.Contains(resultKinematic.Reasons, r => r.Code == PmxModelEvidenceCode.ArticulatedCreatureSkeleton);
        Assert.Contains(resultKinematic.Reasons, r => r.Code == PmxModelEvidenceCode.HumanoidScaleProportion);
        AssertValidInvariants(resultKinematic);
    }

    [Fact]
    public void ArticulatedNonHumanoidCreatureWithMultiLinkIkClassifiesAsCharacter()
    {
        // Mirrors a floating tentacled spirit/creature: 3 multi-link tentacle IK chains, 2 static RBs, 36 dynamic RBs.
        var mesh = new MeshBuilder();
        mesh.AddBox(new Vector3(-3f, 1f, -3f), new Vector3(3f, 13f, 3f), outward: true);

        var bones = new List<PmxBone>
        {
            Bone("Root", Vector3.Zero, -1),
            Bone("Center", new Vector3(0, 7, 0), 0),
            Bone("BodyTop", new Vector3(0, 11, 0), 1),
        };
        for (int t = 0; t < 3; t++)
        {
            float angle = t * (2f * MathF.PI / 3f);
            float dx = MathF.Cos(angle) * 2f;
            float dz = MathF.Sin(angle) * 2f;
            int parent = 1;
            var linkIndices = new List<int>();
            for (int seg = 0; seg < 7; seg++)
            {
                int idx = bones.Count;
                bones.Add(Bone($"Tentacle_{t}_{seg}", new Vector3(dx, 7f - seg * 1f, dz), parent));
                if (seg < 6) linkIndices.Add(idx);
                parent = idx;
            }
            linkIndices.Reverse();
            bones.Add(new PmxBone
            {
                Name = $"Tentacle_{t}_IK",
                EnglishName = "",
                Position = new Vector3(dx, 1f, dz),
                ParentIndex = 0,
                DeformDepth = 0,
                Flags = PmxBoneFlags.Ik | PmxBoneFlags.AllowTranslate,
                IkTargetBoneIndex = parent,
                IkIterationCount = 20,
                IkLimit = 1f,
                IkLinks = linkIndices.Select(li => new PmxIkLink(li, false, Vector3.Zero, Vector3.Zero)).ToArray(),
            });
        }

        // Add decorative dynamic fringe bones (mirroring jellyfish bells).
        var rbs = new List<PmxRigidBody>
        {
            RigidBody("RB_Center", 1, PmxRigidBodyOperation.Static),
            RigidBody("RB_Top", 2, PmxRigidBodyOperation.Static),
        };
        for (int i = 0; i < 24; i++)
        {
            int bIdx = bones.Count;
            bones.Add(Bone($"Fringe_{i}", new Vector3((i % 6) - 2.5f, 9f - (i / 6), 0), 2));
            rbs.Add(RigidBody($"RB_Fringe_{i}", bIdx, PmxRigidBodyOperation.Dynamic));
        }

        PmxModel model = mesh.BuildModel(bones: bones, rigidBodies: rbs);
        PmxModelClassification result = PmxModelClassifier.Classify(model);

        Assert.Equal(PmxModelKind.Character, result.Kind);
        Assert.Equal(PmxModelConfidenceLevel.High, result.ConfidenceLevel);
        Assert.Contains(result.Reasons, r => r.Code == PmxModelEvidenceCode.ArticulatedCreatureSkeleton);
        Assert.Contains(result.Reasons, r => r.Code == PmxModelEvidenceCode.LimbIkChains);
        AssertValidInvariants(result);
    }

    [Fact]
    public void UpperBodyPuppetWithoutIkAndQuadrupedCreatureBothClassifyAsCharacter()
    {
        // Upper-body puppet: head, neck, torso, pelvis + L/R arms/forearms/hands, zero IK.
        var puppetMesh = new MeshBuilder();
        puppetMesh.AddBox(new Vector3(-7f, 0f, -4f), new Vector3(7f, 22f, 4f), outward: true);
        var puppetBones = new List<PmxBone>
        {
            Bone("全ての親", Vector3.Zero, -1),
            Bone("下半身", new Vector3(0, 10, 0), 0),
            Bone("上半身", new Vector3(0, 13, 0), 1),
            Bone("首", new Vector3(0, 17, 0), 2),
            Bone("頭", new Vector3(0, 19, 0), 3),
            Bone("左腕", new Vector3(2, 16, 0), 2),
            Bone("左ひじ", new Vector3(5, 14, 0), 5),
            Bone("左手首", new Vector3(7, 12, 0), 6),
            Bone("右腕", new Vector3(-2, 16, 0), 2),
            Bone("右ひじ", new Vector3(-5, 14, 0), 8),
            Bone("右手首", new Vector3(-7, 12, 0), 9),
        };
        PmxModelClassification puppetResult = PmxModelClassifier.Classify(puppetMesh.BuildModel(bones: puppetBones));
        Assert.Equal(PmxModelKind.Character, puppetResult.Kind);
        Assert.Contains(puppetResult.Reasons, r => r.Code == PmxModelEvidenceCode.CoreHumanoidSkeleton);
        AssertValidInvariants(puppetResult);

        // Small quadruped cat: head, spine, pelvis + bilateral legs + leg IK + 12 static RBs, height 3.2.
        var catMesh = new MeshBuilder();
        catMesh.AddBox(new Vector3(-1f, 0f, -2.5f), new Vector3(1f, 3.2f, 2.5f), outward: true);
        var catBones = new List<PmxBone>
        {
            Bone("全ての親", Vector3.Zero, -1),
            Bone("下半身", new Vector3(0, 1.8f, 1.5f), 0),
            Bone("上半身", new Vector3(0, 2.0f, -1.0f), 1),
            Bone("頭", new Vector3(0, 2.7f, -2.0f), 2),
            Bone("左足", new Vector3(0.6f, 1.6f, 1.5f), 1),
            Bone("左ひざ", new Vector3(0.6f, 0.9f, 1.5f), 4),
            Bone("左足首", new Vector3(0.6f, 0.1f, 1.5f), 5),
            Bone("右足", new Vector3(-0.6f, 1.6f, 1.5f), 1),
            Bone("右ひざ", new Vector3(-0.6f, 0.9f, 1.5f), 7),
            Bone("右足首", new Vector3(-0.6f, 0.1f, 1.5f), 8),
            Bone("左前足", new Vector3(0.6f, 1.6f, -1.0f), 2),
            Bone("右前足", new Vector3(-0.6f, 1.6f, -1.0f), 2),
            new PmxBone
            {
                Name = "左足ＩＫ", EnglishName = "", Position = new Vector3(0.6f, 0.1f, 1.5f),
                ParentIndex = 0, DeformDepth = 0, Flags = PmxBoneFlags.Ik,
                IkTargetBoneIndex = 6, IkIterationCount = 40, IkLimit = 1f,
                IkLinks = [new PmxIkLink(5, false, Vector3.Zero, Vector3.Zero), new PmxIkLink(4, false, Vector3.Zero, Vector3.Zero)],
            },
            new PmxBone
            {
                Name = "右足ＩＫ", EnglishName = "", Position = new Vector3(-0.6f, 0.1f, 1.5f),
                ParentIndex = 0, DeformDepth = 0, Flags = PmxBoneFlags.Ik,
                IkTargetBoneIndex = 9, IkIterationCount = 40, IkLimit = 1f,
                IkLinks = [new PmxIkLink(8, false, Vector3.Zero, Vector3.Zero), new PmxIkLink(7, false, Vector3.Zero, Vector3.Zero)],
            },
        };
        var catRbs = Enumerable.Range(1, 10)
            .Select(bi => RigidBody($"CatRB_{bi}", bi, PmxRigidBodyOperation.Static))
            .ToList();
        PmxModelClassification catResult = PmxModelClassifier.Classify(catMesh.BuildModel(bones: catBones, rigidBodies: catRbs));
        Assert.Equal(PmxModelKind.Character, catResult.Kind);
        Assert.Equal(PmxModelConfidenceLevel.High, catResult.ConfidenceLevel);
        Assert.Contains(catResult.Reasons, r => r.Code == PmxModelEvidenceCode.CharacterRigidBodyRig);
        AssertValidInvariants(catResult);
    }

    [Fact]
    public void HighBoneCountPhysicsWingAccessoryTrapClassifiesAsProp()
    {
        // Mirrors Robin's wings: 170 bones, 156 dynamic RBs, 156 joints, 1 static RB, 0 IK, 1 material.
        var mesh = new MeshBuilder();
        mesh.AddBox(new Vector3(-14f, 11f, -1.5f), new Vector3(14f, 20f, 1.5f), outward: true);

        var bones = new List<PmxBone>
        {
            Bone("全ての親", Vector3.Zero, -1),
            Bone("センター", new Vector3(0, 12, 0), 0),
            Bone("腰", new Vector3(0, 13, 0), 1),
            Bone("上半身1", new Vector3(0, 15, 0), 2),
        };
        var rbs = new List<PmxRigidBody>
        {
            RigidBody("RB_Attach", 3, PmxRigidBodyOperation.Static),
        };
        var joints = new List<PmxJoint>();

        for (int side = -1; side <= 1; side += 2)
        {
            for (int feather = 0; feather < 6; feather++)
            {
                int parent = 3;
                int prevRb = 0;
                for (int seg = 0; seg < 13; seg++)
                {
                    int bIdx = bones.Count;
                    bones.Add(Bone($"Ctr_{(side < 0 ? "R" : "L")}_Wing_{feather}_{seg}",
                        new Vector3(side * (1.5f + seg * 1.0f), 16f - feather * 0.6f, 0f), parent));
                    int rbIdx = rbs.Count;
                    rbs.Add(RigidBody($"RB_Wing_{side}_{feather}_{seg}", bIdx, PmxRigidBodyOperation.Dynamic));
                    joints.Add(Joint($"J_{rbIdx}", prevRb, rbIdx));
                    parent = bIdx;
                    prevRb = rbIdx;
                }
                // Unbound tip bone at the end of the dynamic chain (must not inflate kinematic tree depth).
                bones.Add(Bone($"Ctr_{(side < 0 ? "R" : "L")}_Wing_{feather}_end",
                    new Vector3(side * 15f, 16f - feather * 0.6f, 0f), parent));
            }
        }

        PmxModel model = mesh.BuildModel(bones: bones, rigidBodies: rbs, joints: joints);
        PmxModelClassification result = PmxModelClassifier.Classify(model);

        Assert.Equal(PmxModelKind.Prop, result.Kind);
        Assert.Equal(new ModelPurpose(ModelRole.Prop), result.SuggestedPurpose);
        Assert.Equal(PmxModelConfidenceLevel.High, result.ConfidenceLevel);
        Assert.Contains(result.Reasons, r => r.Code == PmxModelEvidenceCode.PhysicsChainAccessory);
        AssertValidInvariants(result);
    }

    [Fact]
    public void PanelMorphPropAndSingleLinkStretchIkPropAndLimbAttachmentTrapsAllClassifyAsProp()
    {
        // Trap 1: 63 position morphs in ControlPanel 1/2/3 on a flat/compact prop with no character skeleton.
        var morphMesh = new MeshBuilder();
        morphMesh.AddBox(new Vector3(-6f, 0f, -6f), new Vector3(6f, 0.5f, 6f), outward: true);
        var morphs = new List<PmxMorph>();
        for (int i = 0; i < 63; i++)
        {
            morphs.Add(new PmxMorph
            {
                Name = $"Deform_{i}",
                EnglishName = "",
                ControlPanel = (byte)((i % 3) + 1),
                Type = PmxMorphType.Position,
                PositionOffsets = [new PmxMorph.PositionOffset(0, new Vector3(0.2f, 0.1f, 0f))],
            });
        }
        PmxModelClassification morphTrapResult = PmxModelClassifier.Classify(morphMesh.BuildModel(morphs: morphs));
        Assert.Equal(PmxModelKind.Prop, morphTrapResult.Kind);
        AssertValidInvariants(morphTrapResult);

        // Trap 2: 4-pack sticky wrap with 4 single-link stretch IKs, 33 morphs, 0 RBs, low height.
        var wrapMesh = new MeshBuilder();
        wrapMesh.AddBox(new Vector3(-7f, 0f, -7f), new Vector3(7f, 2.8f, 7f), outward: true);
        var wrapBones = new List<PmxBone> { Bone("全ての親", Vector3.Zero, -1) };
        for (int q = 0; q < 4; q++)
        {
            float ox = (q % 2 == 0 ? -4f : 4f);
            float oz = (q < 2 ? -4f : 4f);
            int c = wrapBones.Count;
            wrapBones.Add(Bone($"Center_{q}", new Vector3(ox, 0.5f, oz), 0));
            wrapBones.Add(Bone($"End_{q}", new Vector3(ox, 1.5f, oz), c));
            wrapBones.Add(Bone($"Tip_{q}", new Vector3(ox, 2.5f, oz), c + 1));
            wrapBones.Add(new PmxBone
            {
                Name = $"StretchIK_{q}", EnglishName = "", Position = new Vector3(ox, 2.5f, oz),
                ParentIndex = c, DeformDepth = 0, Flags = PmxBoneFlags.Ik,
                IkTargetBoneIndex = c + 2, IkIterationCount = 10, IkLimit = 1f,
                IkLinks = [new PmxIkLink(c + 1, false, Vector3.Zero, Vector3.Zero)],
            });
        }
        PmxModelClassification wrapResult = PmxModelClassifier.Classify(wrapMesh.BuildModel(bones: wrapBones, morphs: morphs.Take(33).ToList()));
        Assert.Equal(PmxModelKind.Prop, wrapResult.Kind);
        AssertValidInvariants(wrapResult);

        // Trap 3: Isolated hands/feet attachment bones with zero head/torso/pelvis.
        var handsMesh = new MeshBuilder();
        handsMesh.AddBox(new Vector3(-7f, 0f, -2f), new Vector3(7f, 4.5f, 2f), outward: true);
        var handsBones = new List<PmxBone>
        {
            Bone("全ての親", Vector3.Zero, -1),
            Bone("右手首", new Vector3(-5, 2, 0), 0),
            Bone("右ひじ", new Vector3(-7, 3, 0), 1),
            Bone("左手首", new Vector3(5, 2, 0), 0),
            Bone("左ひじ", new Vector3(7, 3, 0), 3),
        };
        PmxModelClassification handsResult = PmxModelClassifier.Classify(handsMesh.BuildModel(bones: handsBones));
        Assert.Equal(PmxModelKind.Prop, handsResult.Kind);
        AssertValidInvariants(handsResult);
    }

    [Fact]
    public void FlatFloorPuddleTrapClassifiesAsPropWithLowVerticalProfile()
    {
        // Mirrors SplashMucus: Span=(44, 5.1, 77), FloorA ~= 1700, single material, low vertical height.
        var mesh = new MeshBuilder();
        mesh.AddBox(new Vector3(-22f, 0.1f, -38.5f), new Vector3(22f, 5.2f, 38.5f), outward: true);
        PmxModel model = mesh.BuildModel(bones: [Bone("センター", Vector3.Zero, -1)]);

        PmxModelClassification result = PmxModelClassifier.Classify(model);
        Assert.Equal(PmxModelKind.Prop, result.Kind);
        Assert.Contains(result.Reasons, r => r.Code == PmxModelEvidenceCode.LowVerticalProfile);
        Assert.Contains(result.Reasons, r => r.Code == PmxModelEvidenceCode.NoCharacterSkeleton);
        AssertValidInvariants(result);
    }

    [Fact]
    public void CompactOutwardSolidPropClassifiesAsHighConfidenceProp()
    {
        var mesh = new MeshBuilder();
        mesh.AddBox(new Vector3(-4f, 0f, -4f), new Vector3(4f, 10f, 4f), outward: true);
        PmxModel model = mesh.BuildModel(bones: [Bone("センター", Vector3.Zero, -1)]);

        PmxModelClassification result = PmxModelClassifier.Classify(model);
        Assert.Equal(PmxModelKind.Prop, result.Kind);
        Assert.Equal(PmxModelConfidenceLevel.High, result.ConfidenceLevel);
        Assert.Contains(result.Reasons, r => r.Code == PmxModelEvidenceCode.CompactObjectScale);
        Assert.Contains(result.Reasons, r => r.Code == PmxModelEvidenceCode.OutwardClosedSurface);
        Assert.Contains(result.Reasons, r => r.Code == PmxModelEvidenceCode.NoCharacterSkeleton);
        AssertValidInvariants(result);
    }

    [Fact]
    public void StandaloneSphericalHemisphericalAndCylindricalSkydomesClassifyAsSkydome()
    {
        // 1. Inward-facing full UV sphere skydome.
        var sphereMesh = new MeshBuilder();
        sphereMesh.AddUvSphere(Vector3.Zero, radius: 400f, slices: 24, stacks: 12, inward: true);
        PmxModelClassification sphereResult = PmxModelClassifier.Classify(sphereMesh.BuildModel(bones: [Bone("センター", Vector3.Zero, -1)]));

        Assert.Equal(PmxModelKind.Skydome, sphereResult.Kind);
        Assert.Equal(new ModelPurpose(ModelRole.Environment, EnvironmentIndoor: false), sphereResult.SuggestedPurpose);
        Assert.Equal(PmxModelConfidenceLevel.High, sphereResult.ConfidenceLevel);
        Assert.Contains(sphereResult.Reasons, r => r.Code == PmxModelEvidenceCode.RadialDomeGeometry);
        Assert.Contains(sphereResult.Reasons, r => r.Code == PmxModelEvidenceCode.InwardFacingShell);
        Assert.Contains(sphereResult.Reasons, r => r.Code == PmxModelEvidenceCode.LargeScaleNoWalkableFloor);
        AssertValidInvariants(sphereResult);

        // 2. Open-bottom hemispherical dome (Y in [0, 300], inward-facing).
        var hemiMesh = new MeshBuilder();
        hemiMesh.AddHemisphere(Vector3.Zero, radius: 300f, slices: 24, stacks: 8, inward: true);
        PmxModelClassification hemiResult = PmxModelClassifier.Classify(hemiMesh.BuildModel());

        Assert.Equal(PmxModelKind.Skydome, hemiResult.Kind);
        Assert.Equal(PmxModelConfidenceLevel.High, hemiResult.ConfidenceLevel);
        Assert.Contains(hemiResult.Reasons, r => r.Code == PmxModelEvidenceCode.RadialDomeGeometry);
        Assert.Contains(hemiResult.Reasons, r => r.Code == PmxModelEvidenceCode.InwardFacingShell);
        AssertValidInvariants(hemiResult);

        // 3. Cylindrical BothFaces sky curtain (open top & bottom).
        var cylMesh = new MeshBuilder();
        cylMesh.AddOpenCylinder(Vector3.Zero, radius: 350f, minY: -50f, maxY: 300f, slices: 24, inward: false);
        PmxModelClassification cylResult = PmxModelClassifier.Classify(cylMesh.BuildModel(drawMode: PmxDrawModeFlags.BothFaces));

        Assert.Equal(PmxModelKind.Skydome, cylResult.Kind);
        Assert.Equal(PmxModelConfidenceLevel.High, cylResult.ConfidenceLevel);
        Assert.Contains(cylResult.Reasons, r => r.Code == PmxModelEvidenceCode.RadialDomeGeometry);
        Assert.Contains(cylResult.Reasons, r => r.Code == PmxModelEvidenceCode.LargeScaleNoWalkableFloor);
        AssertValidInvariants(cylResult);
    }

    [Fact]
    public void DomedIndoorArenaWithWalkableFloorClassifiesAsIndoorEnvironmentNotSkydome()
    {
        var mesh = new MeshBuilder();
        mesh.AddHemisphere(Vector3.Zero, radius: 100f, slices: 24, stacks: 8, inward: true);
        mesh.AddHorizontalQuad(-100f, 100f, -100f, 100f, y: 0f, faceUp: true);
        PmxModelClassification result = PmxModelClassifier.Classify(mesh.BuildModel());

        Assert.Equal(PmxModelKind.IndoorEnvironment, result.Kind);
        Assert.Equal(PmxModelConfidenceLevel.High, result.ConfidenceLevel);
        Assert.NotNull(result.EstimatedFloorY);
        Assert.InRange(result.EstimatedFloorY!.Value, -0.5f, 0.5f);
        AssertValidInvariants(result);
    }

    [Fact]
    public void EnclosedIndoorRoomWithEmbeddedSkyboxStripsSkyboxAndClassifiesIndoor()
    {
        var mesh = new MeshBuilder();
        mesh.BeginMaterial("mat_0", PmxDrawModeFlags.BothFaces, alpha: 1f);
        mesh.AddBox(new Vector3(-55f, 0f, -55f), new Vector3(55f, 40f, 55f), outward: false);

        mesh.BeginMaterial("mat_1", PmxDrawModeFlags.None, alpha: 1f);
        mesh.AddUvSphere(Vector3.Zero, radius: 600f, slices: 24, stacks: 12, inward: true);

        PmxModelClassification result = PmxModelClassifier.Classify(mesh.BuildMultiMaterialModel());

        Assert.Equal(PmxModelKind.IndoorEnvironment, result.Kind);
        Assert.Equal(new ModelPurpose(ModelRole.Environment, EnvironmentIndoor: true, PhysicalStage: false), result.SuggestedPurpose);
        Assert.Equal(PmxModelConfidenceLevel.High, result.ConfidenceLevel);
        Assert.True(result.HasEmbeddedSkybox);
        Assert.NotNull(result.EstimatedFloorY);
        Assert.InRange(result.EstimatedFloorY!.Value, -0.5f, 0.5f);
        Assert.InRange(result.CeilingHitRatio!.Value, 0.90f, 1.0f);
        Assert.InRange(result.UpperHemisphereHitRatio!.Value, 0.90f, 1.0f);
        Assert.InRange(result.WallHitRatio!.Value, 0.90f, 1.0f);
        Assert.Contains(result.Reasons, r => r.Code == PmxModelEvidenceCode.CeilingEnclosureHigh);
        Assert.Contains(result.Reasons, r => r.Code == PmxModelEvidenceCode.UpperHemisphereEnclosed);
        Assert.Contains(result.Reasons, r => r.Code == PmxModelEvidenceCode.SurroundingWallsEnclosed);
        Assert.Contains(result.Reasons, r => r.Code == PmxModelEvidenceCode.EmbeddedSkyboxExcluded);
        AssertValidInvariants(result);
    }

    [Fact]
    public void OutdoorStageWithEmbeddedSkyboxStripsSkyboxBeforeRaycastingAndClassifiesOutdoor()
    {
        var mesh = new MeshBuilder();
        mesh.BeginMaterial("mat_ground", PmxDrawModeFlags.BothFaces, alpha: 1f);
        mesh.AddHorizontalQuad(-80f, 80f, -80f, 80f, y: 0f, faceUp: true);
        // Add perimeter decorative blocks on one corner so height >= 20, leaving sky wide open.
        mesh.AddBox(new Vector3(55f, 0f, 55f), new Vector3(75f, 24f, 75f), outward: true);

        mesh.BeginMaterial("mat_sky", PmxDrawModeFlags.None, alpha: 1f);
        mesh.AddUvSphere(Vector3.Zero, radius: 600f, slices: 24, stacks: 12, inward: true);

        PmxModelClassification result = PmxModelClassifier.Classify(mesh.BuildMultiMaterialModel());

        Assert.Equal(PmxModelKind.OutdoorEnvironment, result.Kind);
        Assert.Equal(new ModelPurpose(ModelRole.Environment, EnvironmentIndoor: false), result.SuggestedPurpose);
        Assert.Equal(PmxModelConfidenceLevel.High, result.ConfidenceLevel);
        Assert.True(result.HasEmbeddedSkybox);
        Assert.InRange(result.UpperHemisphereHitRatio!.Value, 0f, 0.25f);
        Assert.Contains(result.Reasons, r => r.Code == PmxModelEvidenceCode.OpenSkyOverhead);
        Assert.Contains(result.Reasons, r => r.Code == PmxModelEvidenceCode.EmbeddedSkyboxExcluded);
        AssertValidInvariants(result);
    }

    [Fact]
    public void LongNarrowCorridorClassifiesAsHighConfidenceIndoorEnvironment()
    {
        // Mirrors train car / subway corridor: 36 x 35 x 700.
        var mesh = new MeshBuilder();
        mesh.AddBox(new Vector3(-18f, 0f, -350f), new Vector3(18f, 35f, 350f), outward: false);

        PmxModelClassification result = PmxModelClassifier.Classify(mesh.BuildModel(drawMode: PmxDrawModeFlags.BothFaces));

        Assert.Equal(PmxModelKind.IndoorEnvironment, result.Kind);
        Assert.Equal(PmxModelConfidenceLevel.High, result.ConfidenceLevel);
        Assert.InRange(result.CeilingHitRatio!.Value, 0.90f, 1.0f);
        Assert.InRange(result.UpperHemisphereHitRatio!.Value, 0.90f, 1.0f);
        AssertValidInvariants(result);
    }

    [Fact]
    public void NegativeFloorYRoomWithCentralPillarAtOriginFindsTrueFloorAndClassifiesIndoor()
    {
        var mesh = new MeshBuilder();
        // Enclosed room with floor at Y = -6 and ceiling at Y = 44.
        mesh.AddBox(new Vector3(-60f, -6f, -60f), new Vector3(60f, 44f, 60f), outward: false);
        // Solid central pillar right at (0, 0) obstructing the origin probe.
        mesh.AddBox(new Vector3(-2f, -6f, -2f), new Vector3(2f, 44f, 2f), outward: true);

        PmxModelClassification result = PmxModelClassifier.Classify(mesh.BuildModel(drawMode: PmxDrawModeFlags.BothFaces));

        Assert.Equal(PmxModelKind.IndoorEnvironment, result.Kind);
        Assert.Equal(PmxModelConfidenceLevel.High, result.ConfidenceLevel);
        Assert.NotNull(result.EstimatedFloorY);
        Assert.InRange(result.EstimatedFloorY!.Value, -6.5f, -5.5f);
        Assert.Contains(result.Reasons, r => r.Code == PmxModelEvidenceCode.OriginFloorDetected);
        AssertValidInvariants(result);
    }

    [Fact]
    public void OpenOutdoorStageAndVastFlatOutdoorGroundClassifyAsHighConfidenceOutdoorEnvironment()
    {
        // 1. Open outdoor stage with distant low buildings.
        var outdoorMesh = new MeshBuilder();
        outdoorMesh.AddHorizontalQuad(-90f, 90f, -90f, 90f, y: 0f, faceUp: true);
        outdoorMesh.AddBox(new Vector3(-85f, 0f, -85f), new Vector3(-65f, 28f, -65f), outward: true);
        outdoorMesh.AddBox(new Vector3(65f, 0f, 65f), new Vector3(85f, 25f, 85f), outward: true);
        PmxModelClassification outdoorResult = PmxModelClassifier.Classify(outdoorMesh.BuildModel());

        Assert.Equal(PmxModelKind.OutdoorEnvironment, outdoorResult.Kind);
        Assert.Equal(PmxModelConfidenceLevel.High, outdoorResult.ConfidenceLevel);
        Assert.InRange(outdoorResult.UpperHemisphereHitRatio!.Value, 0f, 0.25f);
        PmxModelClassificationReason openSkyReason = Assert.Single(outdoorResult.Reasons, r => r.Code == PmxModelEvidenceCode.OpenSkyOverhead);
        Assert.NotNull(openSkyReason.Metric);
        Assert.InRange(openSkyReason.Metric!.Value, 0.75f, 1.0f);
        Assert.Contains(outdoorResult.Reasons, r => r.Code == PmxModelEvidenceCode.LargeWalkableStageFootprint);
        AssertValidInvariants(outdoorResult);

        // 2. Vast flat outdoor ground slab (height 0.5 < 18, footprint 220 x 220, area > 40,000).
        var flatGround = new MeshBuilder();
        flatGround.AddBox(new Vector3(-110f, -0.5f, -110f), new Vector3(110f, 0f, 110f), outward: true);
        PmxModelClassification groundResult = PmxModelClassifier.Classify(flatGround.BuildModel());

        Assert.Equal(PmxModelKind.OutdoorEnvironment, groundResult.Kind);
        Assert.Equal(PmxModelConfidenceLevel.High, groundResult.ConfidenceLevel);
        Assert.Contains(groundResult.Reasons, r => r.Code == PmxModelEvidenceCode.LargeWalkableStageFootprint);
        PmxModelClassificationReason flatSkyReason = Assert.Single(groundResult.Reasons, r => r.Code == PmxModelEvidenceCode.OpenSkyOverhead);
        Assert.NotNull(flatSkyReason.Metric);
        Assert.InRange(flatSkyReason.Metric!.Value, 0.95f, 1.0f);
        AssertValidInvariants(groundResult);
    }

    [Fact]
    public void SemiEnclosedPavilionReportsSemiEnclosedSpaceWithNonHighConfidence()
    {
        // Open-sided pavilion: walkable floor + overhead canopy roof covering zenith, open sides.
        var mesh = new MeshBuilder();
        mesh.AddHorizontalQuad(-60f, 60f, -60f, 60f, y: 0f, faceUp: true);
        // Canopy directly overhead covering ~35-55% of upper hemisphere, completely open horizontally.
        mesh.AddHorizontalQuad(-22f, 22f, -22f, 22f, y: 24f, faceUp: false);
        mesh.AddBox(new Vector3(-22f, 0f, -22f), new Vector3(-20f, 24f, -20f), outward: true);
        mesh.AddBox(new Vector3(20f, 0f, -22f), new Vector3(22f, 24f, -20f), outward: true);
        mesh.AddBox(new Vector3(-22f, 0f, 20f), new Vector3(-20f, 24f, 22f), outward: true);
        mesh.AddBox(new Vector3(20f, 0f, 20f), new Vector3(22f, 24f, 22f), outward: true);

        PmxModelClassification result = PmxModelClassifier.Classify(mesh.BuildModel(drawMode: PmxDrawModeFlags.BothFaces));

        Assert.True(result.Kind is PmxModelKind.IndoorEnvironment or PmxModelKind.OutdoorEnvironment);
        Assert.NotEqual(PmxModelConfidenceLevel.High, result.ConfidenceLevel);
        Assert.Contains(result.Reasons, r => r.Code == PmxModelEvidenceCode.SemiEnclosedSpace);
        AssertValidInvariants(result);
    }

    [Fact]
    public void ClassificationIgnoresMisleadingModelNamesCompletely()
    {
        // Room named like a character must still classify as IndoorEnvironment.
        var roomMesh = new MeshBuilder();
        roomMesh.AddBox(new Vector3(-60f, 0f, -60f), new Vector3(60f, 45f, 60f), outward: false);
        PmxModel misleadingRoom = roomMesh.BuildModel(
            drawMode: PmxDrawModeFlags.BothFaces,
            name: "Hatsune Miku Character Girl",
            englishName: "character_miku.pmx");
        Assert.Equal(PmxModelKind.IndoorEnvironment, PmxModelClassifier.Classify(misleadingRoom).Kind);

        // Character named like a skydome/stage must still classify as Character.
        PmxModel misleadingChar = BuildHumanoidModel("mmd-jp", includeIk: true, includeMorphs: true, includeRigidBodies: true,
            name: "Hotel Room Outdoor Stage Skydome",
            englishName: "indoor_stage_skydome.pmx");
        Assert.Equal(PmxModelKind.Character, PmxModelClassifier.Classify(misleadingChar).Kind);
    }

    [Fact]
    public void MalformedEmptyNaNOutOfRangeAndCyclicBoneModelsNeverThrow()
    {
        // 1. Completely empty model.
        var empty = new PmxModel
        {
            Header = DefaultHeader(),
            Name = "", EnglishName = "", Comment = "", EnglishComment = "",
            Vertices = [], Faces = [], Textures = [], Materials = [],
            Bones = [], Morphs = [], DisplayFrames = [], RigidBodies = [], Joints = [], SoftBodies = [],
        };
        PmxModelClassification emptyResult = PmxModelClassifier.Classify(empty);
        Assert.Equal(PmxModelKind.Prop, emptyResult.Kind);
        Assert.Equal(PmxModelConfidenceLevel.Low, emptyResult.ConfidenceLevel);
        Assert.Contains(emptyResult.Reasons, r => r.Code == PmxModelEvidenceCode.InsufficientGeometry);
        AssertValidInvariants(emptyResult);

        // 2. Hostile corrupt model: NaN/Inf positions, degenerate faces, out-of-range indices,
        //    negative & mismatched FaceVertexCount, cyclic parent graph, bad IK & morph indices.
        var corrupt = new PmxModel
        {
            Header = DefaultHeader(),
            Name = "", EnglishName = "", Comment = "", EnglishComment = "",
            Vertices =
            [
                Vertex(new Vector3(float.NaN, 0f, 0f)),
                Vertex(new Vector3(float.PositiveInfinity, 1f, 2f)),
                Vertex(new Vector3(0f, 0f, 0f)),
                Vertex(new Vector3(0f, 0f, 0f)), // degenerate duplicate
            ],
            Faces =
            [
                new PmxTriangle(-1, 0, 1),
                new PmxTriangle(0, 1, 9999),
                new PmxTriangle(2, 2, 3),
                new PmxTriangle(2, 3, 2),
            ],
            Textures = [],
            Materials =
            [
                Material("bad1", faceVertexCount: -9, alpha: float.NaN),
                Material("bad2", faceVertexCount: 999999, alpha: 1f),
            ],
            Bones =
            [
                new PmxBone
                {
                    Name = "CycleA", EnglishName = "", Position = new Vector3(float.NaN, 0, 0),
                    ParentIndex = 2, DeformDepth = 0, Flags = PmxBoneFlags.Ik,
                    IkTargetBoneIndex = 999, IkIterationCount = 10, IkLimit = 1f,
                    IkLinks = [new PmxIkLink(-5, false, Vector3.Zero, Vector3.Zero), new PmxIkLink(0, false, Vector3.Zero, Vector3.Zero)],
                },
                Bone("CycleB", new Vector3(float.PositiveInfinity, 1, 0), parentIndex: 0),
                Bone("CycleC", new Vector3(0, 2, 0), parentIndex: 1),
                Bone("SelfLoop", new Vector3(0, 3, 0), parentIndex: 3),
            ],
            Morphs =
            [
                new PmxMorph
                {
                    Name = "BadMorph", EnglishName = "", ControlPanel = 2, Type = PmxMorphType.Position,
                    PositionOffsets =
                    [
                        new PmxMorph.PositionOffset(-1, Vector3.One),
                        new PmxMorph.PositionOffset(999, Vector3.One),
                        new PmxMorph.PositionOffset(2, new Vector3(float.NaN, 0, 0)),
                    ],
                },
            ],
            DisplayFrames = [],
            RigidBodies = [RigidBody("BadRB", boneIndex: -1, PmxRigidBodyOperation.Static)],
            Joints = [],
            SoftBodies = [],
        };

        PmxModelClassification corruptResult = PmxModelClassifier.Classify(corrupt);
        Assert.Equal(PmxModelKind.Prop, corruptResult.Kind);
        Assert.Equal(PmxModelConfidenceLevel.Low, corruptResult.ConfidenceLevel);
        Assert.Contains(corruptResult.Reasons, r => r.Code == PmxModelEvidenceCode.InsufficientGeometry);
        AssertValidInvariants(corruptResult);
    }

    [Fact]
    public void TryClassifyFileHandlesInvalidPathsAndValidFixturesCleanly()
    {
        Directory.CreateDirectory(_tempDir);

        Assert.False(PmxModelClassifier.TryClassifyFile(null, out PmxModelClassification? c0));
        Assert.Null(c0);
        Assert.False(PmxModelClassifier.TryClassifyFile("", out PmxModelClassification? c1));
        Assert.Null(c1);
        Assert.False(PmxModelClassifier.TryClassifyFile("   ", out PmxModelClassification? c2));
        Assert.Null(c2);
        Assert.False(PmxModelClassifier.TryClassifyFile(Path.Combine(_tempDir, "does-not-exist.pmx"), out PmxModelClassification? c3));
        Assert.Null(c3);
        Assert.False(PmxModelClassifier.TryClassifyFile(_tempDir, out PmxModelClassification? c4));
        Assert.Null(c4);
        Assert.False(PmxModelClassifier.TryClassifyFile("invalid\0path.pmx", out PmxModelClassification? c5));
        Assert.Null(c5);

        string corruptPath = Path.Combine(_tempDir, "corrupt.pmx");
        File.WriteAllBytes(corruptPath, [0x50, 0x4D, 0x58, 0x20, 0xFF, 0x00, 0x01]);
        Assert.False(PmxModelClassifier.TryClassifyFile(corruptPath, out PmxModelClassification? c6));
        Assert.Null(c6);

        string emptyPath = Path.Combine(_tempDir, "empty.pmx");
        File.WriteAllBytes(emptyPath, []);
        Assert.False(PmxModelClassifier.TryClassifyFile(emptyPath, out PmxModelClassification? c7));
        Assert.Null(c7);

        // Real repository fixture: fixtures/rich-w1-uv4.pmx.
        string fixturePath = Path.Combine(AppContext.BaseDirectory, "fixtures", "rich-w1-uv4.pmx");
        Assert.True(File.Exists(fixturePath));
        Assert.True(PmxModelClassifier.TryClassifyFile(fixturePath, out PmxModelClassification? fixtureClass));
        Assert.NotNull(fixtureClass);
        AssertValidInvariants(fixtureClass);
        PmxModelClassification directFixtureClass = PmxModelClassifier.Classify(PmxReader.Read(fixturePath));
        AssertEqualClassification(directFixtureClass, fixtureClass);

        // Round-trip a synthetic indoor room via PmxWriter -> TryClassifyFile.
        var roomMesh = new MeshBuilder();
        roomMesh.AddBox(new Vector3(-50f, 0f, -50f), new Vector3(50f, 40f, 50f), outward: false);
        PmxModel roomModel = roomMesh.BuildModel(drawMode: PmxDrawModeFlags.BothFaces);
        string roomPath = Path.Combine(_tempDir, "room.pmx");
        File.WriteAllBytes(roomPath, PmxWriter.ToBytes(roomModel));

        Assert.True(PmxModelClassifier.TryClassifyFile(roomPath, out PmxModelClassification? roomClass));
        Assert.NotNull(roomClass);
        Assert.Equal(PmxModelKind.IndoorEnvironment, roomClass.Kind);
        AssertEqualClassification(PmxModelClassifier.Classify(roomModel), roomClass);
    }

    [Fact]
    public void ClassificationIsDeterministicAndThreadSafe()
    {
        var mesh = new MeshBuilder();
        mesh.BeginMaterial("room", PmxDrawModeFlags.BothFaces, alpha: 1f);
        mesh.AddBox(new Vector3(-60f, 0f, -60f), new Vector3(60f, 42f, 60f), outward: false);
        mesh.BeginMaterial("sky", PmxDrawModeFlags.None, alpha: 1f);
        mesh.AddUvSphere(Vector3.Zero, radius: 500f, slices: 20, stacks: 10, inward: true);
        PmxModel model = mesh.BuildMultiMaterialModel();

        PmxModelClassification baseline = PmxModelClassifier.Classify(model);
        var results = new PmxModelClassification[16];
        Parallel.For(0, results.Length, i => results[i] = PmxModelClassifier.Classify(model));

        for (int i = 0; i < results.Length; i++)
            AssertEqualClassification(baseline, results[i]);
    }

    [Fact]
    public void LargeMeshClassificationCompletesWithinCpuPerformanceBudget()
    {
        // Build a 48,000-triangle subdivided indoor room (6 faces * 64x64 * 2 tris = 49,152 tris).
        var mesh = new MeshBuilder();
        mesh.AddSubdividedRoom(new Vector3(-80f, 0f, -80f), new Vector3(80f, 50f, 80f), subdivisions: 64);
        PmxModel model = mesh.BuildModel(drawMode: PmxDrawModeFlags.BothFaces);
        Assert.Equal(49_152, model.Faces.Count);

        // Warm up JIT once, then time a clean classification pass.
        _ = PmxModelClassifier.Classify(model);
        var sw = Stopwatch.StartNew();
        PmxModelClassification result = PmxModelClassifier.Classify(model);
        sw.Stop();

        Assert.Equal(PmxModelKind.IndoorEnvironment, result.Kind);
        Assert.Equal(PmxModelConfidenceLevel.High, result.ConfidenceLevel);
        Assert.True(sw.ElapsedMilliseconds < 2000, $"Expected < 2000ms for 49k-triangle room, took {sw.ElapsedMilliseconds}ms.");
        AssertValidInvariants(result);
    }

    [Fact]
    public void LargeOutwardSolidPropTransparentEffectCanopySkeletonOnlyAndExtremeCoordinatesAreHandledSafely()
    {
        // 1. Large outward-facing solid prop (50x30x50 boulder/crate) must NOT classify as OutdoorEnvironment.
        var bigPropMesh = new MeshBuilder();
        bigPropMesh.AddBox(new Vector3(-25f, 0f, -25f), new Vector3(25f, 30f, 25f), outward: true);
        PmxModelClassification bigProp = PmxModelClassifier.Classify(bigPropMesh.BuildModel());
        Assert.Equal(PmxModelKind.Prop, bigProp.Kind);
        AssertValidInvariants(bigProp);

        // 2. Open outdoor stage with a very transparent effect ceiling (Diffuse.W = 0.05 < 0.20) excludes effect from BVH.
        var fxStage = new MeshBuilder();
        fxStage.BeginMaterial("ground", PmxDrawModeFlags.BothFaces, alpha: 1f);
        fxStage.AddHorizontalQuad(-80f, 80f, -80f, 80f, y: 0f, faceUp: true);
        fxStage.AddBox(new Vector3(55f, 0f, 55f), new Vector3(75f, 24f, 75f), outward: true);
        fxStage.BeginMaterial("fx_fog_canopy", PmxDrawModeFlags.BothFaces, alpha: 0.05f);
        fxStage.AddHorizontalQuad(-80f, 80f, -80f, 80f, y: 24f, faceUp: false);
        PmxModelClassification fxResult = PmxModelClassifier.Classify(fxStage.BuildMultiMaterialModel());
        Assert.Equal(PmxModelKind.OutdoorEnvironment, fxResult.Kind);
        Assert.InRange(fxResult.UpperHemisphereHitRatio!.Value, 0f, 0.25f);
        AssertValidInvariants(fxResult);

        // 3. Skeleton-only humanoid (zero mesh triangles) still classifies as Character with capped medium confidence.
        PmxModel fullChar = BuildHumanoidModel("mmd-jp", includeIk: true, includeMorphs: false, includeRigidBodies: true);
        var skeletonOnly = new PmxModel
        {
            Header = fullChar.Header,
            Name = "", EnglishName = "", Comment = "", EnglishComment = "",
            Vertices = [], Faces = [], Textures = [], Materials = [],
            Bones = fullChar.Bones, Morphs = [], DisplayFrames = [],
            RigidBodies = fullChar.RigidBodies, Joints = [], SoftBodies = [],
        };
        PmxModelClassification skelResult = PmxModelClassifier.Classify(skeletonOnly);
        Assert.Equal(PmxModelKind.Character, skelResult.Kind);
        Assert.Equal(PmxModelConfidenceLevel.Medium, skelResult.ConfidenceLevel);
        AssertValidInvariants(skelResult);

        // 4. Extreme finite coordinates (1e35f) never overflow into NaN/Inf or throw.
        var hugeMesh = new MeshBuilder();
        hugeMesh.AddBox(new Vector3(1e35f, 0f, 1e35f), new Vector3(1.01e35f, 1e33f, 1.01e35f), outward: true);
        PmxModelClassification hugeResult = PmxModelClassifier.Classify(hugeMesh.BuildModel());
        AssertValidInvariants(hugeResult);
    }

    [Fact]
    public void AllDefinedEvidenceCodesAreReachableAndEmitted()
    {
        var emitted = new HashSet<PmxModelEvidenceCode>();
        void Collect(PmxModel model)
        {
            PmxModelClassification c = PmxModelClassifier.Classify(model);
            AssertValidInvariants(c);
            foreach (PmxModelClassificationReason r in c.Reasons)
                emitted.Add(r.Code);
        }

        // Humanoid character (CoreHumanoidSkeleton, LimbIkChains, FacialMorphCluster, CharacterRigidBodyRig)
        Collect(BuildHumanoidModel("mmd-jp", includeIk: true, includeMorphs: true, includeRigidBodies: true));
        // Pure kinematic obfuscated humanoid (BilateralBoneSymmetry, ArticulatedCreatureSkeleton, HumanoidScaleProportion)
        Collect(BuildObfuscatedHumanoid(includeIkAndRb: false));

        // Standalone inward spherical skydome (RadialDomeGeometry, InwardFacingShell, LargeScaleNoWalkableFloor, NoCharacterSkeleton)
        var sky = new MeshBuilder();
        sky.AddUvSphere(Vector3.Zero, 400f, 20, 10, inward: true);
        Collect(sky.BuildModel());

        // Indoor room + embedded skybox (CeilingEnclosureHigh, UpperHemisphereEnclosed, SurroundingWallsEnclosed, OriginFloorDetected, EmbeddedSkyboxExcluded)
        var roomSky = new MeshBuilder();
        roomSky.BeginMaterial("room", PmxDrawModeFlags.BothFaces, 1f);
        roomSky.AddBox(new Vector3(-55f, 0f, -55f), new Vector3(55f, 40f, 55f), outward: false);
        roomSky.BeginMaterial("sky", PmxDrawModeFlags.None, 1f);
        roomSky.AddUvSphere(Vector3.Zero, 500f, 20, 10, inward: true);
        Collect(roomSky.BuildMultiMaterialModel());

        // Outdoor stage (OpenSkyOverhead, LargeWalkableStageFootprint)
        var outdoor = new MeshBuilder();
        outdoor.AddBox(new Vector3(-110f, -0.5f, -110f), new Vector3(110f, 0f, 110f), outward: true);
        Collect(outdoor.BuildModel());

        // Semi-enclosed pavilion (SemiEnclosedSpace)
        var pavilion = new MeshBuilder();
        pavilion.AddHorizontalQuad(-60f, 60f, -60f, 60f, 0f, faceUp: true);
        pavilion.AddHorizontalQuad(-22f, 22f, -22f, 22f, 24f, faceUp: false);
        Collect(pavilion.BuildModel(drawMode: PmxDrawModeFlags.BothFaces));

        // Compact solid prop (CompactObjectScale, OutwardClosedSurface)
        var cube = new MeshBuilder();
        cube.AddBox(new Vector3(-4f, 0f, -4f), new Vector3(4f, 10f, 4f), outward: true);
        Collect(cube.BuildModel());

        // Flat puddle prop (LowVerticalProfile)
        var puddle = new MeshBuilder();
        puddle.AddBox(new Vector3(-22f, 0.1f, -38f), new Vector3(22f, 5.2f, 38f), outward: true);
        Collect(puddle.BuildModel());

        // Physics chain accessory (PhysicsChainAccessory)
        var wingMesh = new MeshBuilder();
        wingMesh.AddBox(new Vector3(-10f, 10f, -1f), new Vector3(10f, 18f, 1f), outward: true);
        var wingBones = new List<PmxBone> { Bone("Root", Vector3.Zero, -1) };
        var wingRbs = new List<PmxRigidBody> { RigidBody("Static0", 0, PmxRigidBodyOperation.Static) };
        for (int i = 0; i < 12; i++)
        {
            wingBones.Add(Bone($"Wing_{i}", new Vector3(i, 12f, 0f), i));
            wingRbs.Add(RigidBody($"Dyn_{i}", i + 1, PmxRigidBodyOperation.Dynamic));
        }
        Collect(wingMesh.BuildModel(bones: wingBones, rigidBodies: wingRbs));

        // Empty model (InsufficientGeometry)
        Collect(new PmxModel
        {
            Header = DefaultHeader(),
            Name = "", EnglishName = "", Comment = "", EnglishComment = "",
            Vertices = [], Faces = [], Textures = [], Materials = [],
            Bones = [], Morphs = [], DisplayFrames = [], RigidBodies = [], Joints = [], SoftBodies = [],
        });

        PmxModelEvidenceCode[] allCodes = Enum.GetValues<PmxModelEvidenceCode>();
        PmxModelEvidenceCode[] missing = allCodes.Where(code => !emitted.Contains(code)).ToArray();
        Assert.Empty(missing);
    }

    [Theory]
    [InlineData(-25f, 5f)]
    [InlineData(-15f, 10f)]
    [InlineData(-30f, 0f)]
    [InlineData(-50f, -20f)]
    [InlineData(26f, 48f)]
    [InlineData(55f, 85f)]
    [InlineData(120f, 150f)]
    public void SunkenAndElevatedBothFacesIndoorRoomsProbeInteriorFloorAndClassifyIndoor(float minY, float maxY)
    {
        var mesh = new MeshBuilder();
        mesh.AddBox(new Vector3(-50f, minY, -50f), new Vector3(50f, maxY, 50f), outward: false);

        PmxModelClassification result = PmxModelClassifier.Classify(mesh.BuildModel(drawMode: PmxDrawModeFlags.BothFaces));

        Assert.Equal(PmxModelKind.IndoorEnvironment, result.Kind);
        Assert.Equal(PmxModelConfidenceLevel.High, result.ConfidenceLevel);
        Assert.NotNull(result.EstimatedFloorY);
        Assert.InRange(result.EstimatedFloorY!.Value, minY - 0.5f, minY + 0.5f);
        Assert.InRange(result.CeilingHitRatio!.Value, 0.90f, 1.0f);
        AssertValidInvariants(result);
    }

    [Fact]
    public void ThickRoofedSingleSidedShiftedAtriumAndLowCeilingBunkerRoomsClassifyIndoor()
    {
        // 1. Thick-roofed room: floor at Y=0, inner ceiling at Y=24, thick roof slab Y in [24, 34].
        var thickRoof = new MeshBuilder();
        thickRoof.AddBox(new Vector3(-50f, 0f, -50f), new Vector3(50f, 24f, 50f), outward: false);
        thickRoof.AddBox(new Vector3(-52f, 24f, -52f), new Vector3(52f, 34f, 52f), outward: true);
        PmxModelClassification thickRes = PmxModelClassifier.Classify(thickRoof.BuildModel(drawMode: PmxDrawModeFlags.BothFaces));
        Assert.Equal(PmxModelKind.IndoorEnvironment, thickRes.Kind);
        Assert.InRange(thickRes.EstimatedFloorY!.Value, -0.5f, 0.5f);
        AssertValidInvariants(thickRes);

        // 2. Single-sided (PmxDrawModeFlags.None) inward-facing room.
        var singleSided = new MeshBuilder();
        singleSided.AddBox(new Vector3(-50f, 0f, -50f), new Vector3(50f, 35f, 50f), outward: false);
        PmxModelClassification singleRes = PmxModelClassifier.Classify(singleSided.BuildModel(drawMode: PmxDrawModeFlags.None));
        Assert.Equal(PmxModelKind.IndoorEnvironment, singleRes.Kind);
        Assert.Equal(PmxModelConfidenceLevel.High, singleRes.ConfidenceLevel);
        AssertValidInvariants(singleRes);

        // 3. Off-origin shifted indoor room centered at (200, 0, 200) with a central floor hole at (200, 0, 200).
        var shifted = new MeshBuilder();
        // Four perimeter floor strips leaving a 10x10 opening around (200, 200).
        shifted.AddHorizontalQuad(150f, 250f, 150f, 195f, y: 0f, faceUp: true);
        shifted.AddHorizontalQuad(150f, 250f, 205f, 250f, y: 0f, faceUp: true);
        shifted.AddHorizontalQuad(150f, 195f, 195f, 205f, y: 0f, faceUp: true);
        shifted.AddHorizontalQuad(205f, 250f, 195f, 205f, y: 0f, faceUp: true);
        // Ceiling and 4 walls.
        shifted.AddHorizontalQuad(150f, 250f, 150f, 250f, y: 36f, faceUp: false);
        shifted.AddQuad(new(150, 0, 150), new(250, 0, 150), new(250, 36, 150), new(150, 36, 150), Vector3.UnitZ);
        shifted.AddQuad(new(250, 0, 250), new(150, 0, 250), new(150, 36, 250), new(250, 36, 250), -Vector3.UnitZ);
        shifted.AddQuad(new(150, 0, 250), new(150, 0, 150), new(150, 36, 150), new(150, 36, 250), Vector3.UnitX);
        shifted.AddQuad(new(250, 0, 150), new(250, 0, 250), new(250, 36, 250), new(250, 36, 150), -Vector3.UnitX);
        PmxModelClassification shiftedRes = PmxModelClassifier.Classify(shifted.BuildModel(drawMode: PmxDrawModeFlags.BothFaces));
        Assert.Equal(PmxModelKind.IndoorEnvironment, shiftedRes.Kind);
        Assert.Equal(PmxModelConfidenceLevel.High, shiftedRes.ConfidenceLevel);
        AssertValidInvariants(shiftedRes);

        // 4. Wide low-ceiling enclosed indoor bunker (160 x 16 x 160, height < 18, floor area 25,600).
        var bunker = new MeshBuilder();
        bunker.AddBox(new Vector3(-80f, 0f, -80f), new Vector3(80f, 16f, 80f), outward: false);
        PmxModelClassification bunkerRes = PmxModelClassifier.Classify(bunker.BuildModel(drawMode: PmxDrawModeFlags.BothFaces));
        Assert.Equal(PmxModelKind.IndoorEnvironment, bunkerRes.Kind);
        Assert.Equal(PmxModelConfidenceLevel.High, bunkerRes.ConfidenceLevel);
        AssertValidInvariants(bunkerRes);
    }

    [Fact]
    public void OpenAirCourtyardsCircularStadiumAndStreetCanyonClassifyAsOutdoorEnvironment()
    {
        // 1. Tall-walled open-air courtyard (60 x 35 x 60, open top).
        var courtyard = new MeshBuilder();
        courtyard.AddHorizontalQuad(-30f, 30f, -30f, 30f, y: 0f, faceUp: true);
        courtyard.AddQuad(new(-30, 0, -30), new(30, 0, -30), new(30, 35, -30), new(-30, 35, -30), Vector3.UnitZ);
        courtyard.AddQuad(new(30, 0, 30), new(-30, 0, 30), new(-30, 35, 30), new(30, 35, 30), -Vector3.UnitZ);
        courtyard.AddQuad(new(-30, 0, 30), new(-30, 0, -30), new(-30, 35, -30), new(-30, 35, 30), Vector3.UnitX);
        courtyard.AddQuad(new(30, 0, -30), new(30, 0, 30), new(30, 35, 30), new(30, 35, -30), -Vector3.UnitX);
        PmxModelClassification courtRes = PmxModelClassifier.Classify(courtyard.BuildModel(drawMode: PmxDrawModeFlags.BothFaces));
        Assert.Equal(PmxModelKind.OutdoorEnvironment, courtRes.Kind);
        Assert.InRange(courtRes.CeilingHitRatio!.Value, 0f, 0.15f);
        AssertValidInvariants(courtRes);

        // 2. Circular open-air stadium (R = 50, H = 50, open top).
        var stadium = new MeshBuilder();
        stadium.AddHorizontalQuad(-50f, 50f, -50f, 50f, y: 0f, faceUp: true);
        stadium.AddOpenCylinder(Vector3.Zero, radius: 50f, minY: 0f, maxY: 50f, slices: 32, inward: true);
        PmxModelClassification stadRes = PmxModelClassifier.Classify(stadium.BuildModel(drawMode: PmxDrawModeFlags.BothFaces));
        Assert.Equal(PmxModelKind.OutdoorEnvironment, stadRes.Kind);
        Assert.InRange(stadRes.CeilingHitRatio!.Value, 0f, 0.15f);
        AssertValidInvariants(stadRes);

        // 3. Open street canyon (40 x 40 x 120, tall side walls, open sky).
        var canyon = new MeshBuilder();
        canyon.AddHorizontalQuad(-20f, 20f, -60f, 60f, y: 0f, faceUp: true);
        canyon.AddQuad(new(-20, 0, 60), new(-20, 0, -60), new(-20, 40, -60), new(-20, 40, 60), Vector3.UnitX);
        canyon.AddQuad(new(20, 0, -60), new(20, 0, 60), new(20, 40, 60), new(20, 40, -60), -Vector3.UnitX);
        PmxModelClassification canyonRes = PmxModelClassifier.Classify(canyon.BuildModel(drawMode: PmxDrawModeFlags.BothFaces));
        Assert.Equal(PmxModelKind.OutdoorEnvironment, canyonRes.Kind);
        AssertValidInvariants(canyonRes);
    }

    [Fact]
    public void PhysicsWingAccessoryWithTwoMultiLinkIkChainsStillClassifiesAsProp()
    {
        // 150 dynamic wing bones + 2 static mount bones + 2 multi-link wing-fold IK chains must still be Prop.
        var mesh = new MeshBuilder();
        mesh.AddBox(new Vector3(-16f, 10f, -2f), new Vector3(16f, 20f, 2f), outward: true);

        var bones = new List<PmxBone>
        {
            Bone("Root", Vector3.Zero, -1),
            Bone("Mount", new Vector3(0, 15, 0), 0),
        };
        var rbs = new List<PmxRigidBody> { RigidBody("StaticMount", 1, PmxRigidBodyOperation.Static) };

        for (int side = -1; side <= 1; side += 2)
        {
            // 1 multi-link IK chain (3 links) per wing fold
            int p = 1;
            var links = new List<int>();
            for (int seg = 0; seg < 4; seg++)
            {
                int bIdx = bones.Count;
                bones.Add(Bone($"WingFold_{side}_{seg}", new Vector3(side * (2f + seg * 3f), 16f, 0f), p));
                if (seg < 3) links.Add(bIdx);
                p = bIdx;
            }
            links.Reverse();
            bones.Add(new PmxBone
            {
                Name = $"WingIK_{side}", EnglishName = "", Position = new Vector3(side * 11f, 16f, 0f),
                ParentIndex = 1, DeformDepth = 0, Flags = PmxBoneFlags.Ik,
                IkTargetBoneIndex = p, IkIterationCount = 20, IkLimit = 1f,
                IkLinks = links.Select(li => new PmxIkLink(li, false, Vector3.Zero, Vector3.Zero)).ToArray(),
            });

            // 75 dynamic feather physics bones per side (150 total)
            for (int strand = 0; strand < 5; strand++)
            {
                int dp = 1;
                for (int seg = 0; seg < 15; seg++)
                {
                    int bIdx = bones.Count;
                    bones.Add(Bone($"Feather_{side}_{strand}_{seg}", new Vector3(side * (2f + seg), 14f - strand * 0.5f, 0f), dp));
                    rbs.Add(RigidBody($"RB_{bIdx}", bIdx, PmxRigidBodyOperation.Dynamic));
                    dp = bIdx;
                }
            }
        }

        PmxModelClassification result = PmxModelClassifier.Classify(mesh.BuildModel(bones: bones, rigidBodies: rbs));
        Assert.Equal(PmxModelKind.Prop, result.Kind);
        Assert.Contains(result.Reasons, r => r.Code == PmxModelEvidenceCode.PhysicsChainAccessory);
        AssertValidInvariants(result);
    }

    [Fact]
    public void SolidOutwardBothFacesPropsClassifyAsPropNotIndoorEnvironment()
    {
        // 1. Outward-wound BothFaces boulder (40 x 25 x 40 ellipsoid).
        var boulder = new MeshBuilder();
        boulder.AddEllipsoid(new Vector3(0f, 12.5f, 0f), rx: 20f, ry: 12.5f, rz: 20f, slices: 16, stacks: 10, inward: false);
        PmxModelClassification boulderRes = PmxModelClassifier.Classify(boulder.BuildModel(drawMode: PmxDrawModeFlags.BothFaces));
        Assert.Equal(PmxModelKind.Prop, boulderRes.Kind);
        Assert.Contains(boulderRes.Reasons, r => r.Code == PmxModelEvidenceCode.OutwardClosedSurface);
        AssertValidInvariants(boulderRes);

        // 2. Outward-wound BothFaces solid crates (36 x 20 x 36 and 60 x 25 x 60).
        foreach (var size in new[] { new Vector3(36f, 20f, 36f), new Vector3(60f, 25f, 60f), new Vector3(20f, 20f, 50f) })
        {
            var crate = new MeshBuilder();
            crate.AddBox(new Vector3(-size.X * 0.5f, 0f, -size.Z * 0.5f), new Vector3(size.X * 0.5f, size.Y, size.Z * 0.5f), outward: true);
            PmxModelClassification crateRes = PmxModelClassifier.Classify(crate.BuildModel(drawMode: PmxDrawModeFlags.BothFaces));
            Assert.Equal(PmxModelKind.Prop, crateRes.Kind);
            Assert.Contains(crateRes.Reasons, r => r.Code == PmxModelEvidenceCode.OutwardClosedSurface);
            AssertValidInvariants(crateRes);
        }
    }

    [Fact]
    public void EllipticalOblateAndFlatBottomCappedSkydomesClassifyAsSkydomeWhileGiantDomedArenaStaysIndoor()
    {
        // 1. Oblate hemisphere skydome (Rx = 800, Rz = 800, Ry = 399.95 & Ry = 320).
        foreach (float ry in new[] { 399.95f, 320f })
        {
            var hemi = new MeshBuilder();
            hemi.AddEllipsoidHemisphere(Vector3.Zero, rx: 800f, ry: ry, rz: 800f, slices: 24, stacks: 10, inward: true);
            PmxModelClassification res = PmxModelClassifier.Classify(hemi.BuildModel());
            Assert.Equal(PmxModelKind.Skydome, res.Kind);
            Assert.Equal(PmxModelConfidenceLevel.High, res.ConfidenceLevel);
            AssertValidInvariants(res);
        }

        // 2. Oblate full ellipsoid skydome (Rx = 800, Rz = 800, Ry = 410).
        var oblate = new MeshBuilder();
        oblate.AddEllipsoid(Vector3.Zero, rx: 800f, ry: 410f, rz: 800f, slices: 24, stacks: 12, inward: true);
        PmxModelClassification oblateRes = PmxModelClassifier.Classify(oblate.BuildModel());
        Assert.Equal(PmxModelKind.Skydome, oblateRes.Kind);
        Assert.Equal(PmxModelConfidenceLevel.High, oblateRes.ConfidenceLevel);
        AssertValidInvariants(oblateRes);

        // 3. Flat-bottom-capped hemisphere skydomes (R = 200 and R = 800).
        foreach (float radius in new[] { 200f, 800f })
        {
            var capped = new MeshBuilder();
            capped.AddHemisphere(Vector3.Zero, radius: radius, slices: 24, stacks: 8, inward: true);
            capped.AddHorizontalDisk(Vector3.Zero, radius: radius, slices: 24, faceUp: true);
            PmxModelClassification cappedRes = PmxModelClassifier.Classify(capped.BuildModel(drawMode: PmxDrawModeFlags.BothFaces));
            Assert.Equal(PmxModelKind.Skydome, cappedRes.Kind);
            Assert.Equal(PmxModelConfidenceLevel.High, cappedRes.ConfidenceLevel);
            AssertValidInvariants(cappedRes);
        }

        // 4. Counter-test: Giant R = 250 domed arena WITH interior pillars/stage remains IndoorEnvironment.
        var arena = new MeshBuilder();
        arena.AddHemisphere(Vector3.Zero, radius: 250f, slices: 24, stacks: 8, inward: true);
        arena.AddHorizontalDisk(Vector3.Zero, radius: 250f, slices: 24, faceUp: true);
        arena.AddBox(new Vector3(-60f, 0f, -60f), new Vector3(-45f, 80f, -45f), outward: true);
        arena.AddBox(new Vector3(45f, 0f, -60f), new Vector3(60f, 80f, -45f), outward: true);
        arena.AddBox(new Vector3(-60f, 0f, 45f), new Vector3(-45f, 80f, 60f), outward: true);
        arena.AddBox(new Vector3(45f, 0f, 45f), new Vector3(60f, 80f, 60f), outward: true);
        PmxModelClassification arenaRes = PmxModelClassifier.Classify(arena.BuildModel(drawMode: PmxDrawModeFlags.BothFaces));
        Assert.Equal(PmxModelKind.IndoorEnvironment, arenaRes.Kind);
        AssertValidInvariants(arenaRes);
    }

    [Fact]
    public void MinimalistSevenBoneChineseChibiClassifiesAsCharacterWhileSingleHeadBonePropStaysProp()
    {
        var chibiMesh = new MeshBuilder();
        chibiMesh.AddBox(new Vector3(-2.5f, 0f, -1.5f), new Vector3(2.5f, 9f, 1.5f), outward: true);
        var chibiBones = new List<PmxBone>
        {
            Bone("下半身", new Vector3(0, 4.0f, 0), -1),
            Bone("上半身", new Vector3(0, 5.5f, 0), 0),
            Bone("头", new Vector3(0, 7.5f, 0), 1),
            Bone("左臂", new Vector3(2.0f, 5.5f, 0), 1),
            Bone("右臂", new Vector3(-2.0f, 5.5f, 0), 1),
            Bone("左腿", new Vector3(0.8f, 2.0f, 0), 0),
            Bone("右腿", new Vector3(-0.8f, 2.0f, 0), 0),
        };
        PmxModelClassification chibiRes = PmxModelClassifier.Classify(chibiMesh.BuildModel(bones: chibiBones));
        Assert.Equal(PmxModelKind.Character, chibiRes.Kind);
        Assert.Contains(chibiRes.Reasons, r => r.Code == PmxModelEvidenceCode.CoreHumanoidSkeleton);
        AssertValidInvariants(chibiRes);

        // Counter-test: single "头" bone bust/mask prop remains Prop.
        PmxModelClassification bustRes = PmxModelClassifier.Classify(chibiMesh.BuildModel(bones: [Bone("头", new Vector3(0, 5f, 0), -1)]));
        Assert.Equal(PmxModelKind.Prop, bustRes.Kind);
        AssertValidInvariants(bustRes);
    }

    [Fact]
    public void ExtremeAsymmetricBonesCoincidentBvhTrailingFacesNullElementsAndNotSupportedPathHandledSafely()
    {
        // 1. Extreme 1e25f asymmetric bones must never falsely match via +Inf <= +Inf.
        var asymMesh = new MeshBuilder();
        asymMesh.AddBox(new Vector3(-4f, 0f, -2f), new Vector3(4f, 18f, 2f), outward: true);
        var asymBones = new List<PmxBone> { Bone("B0", Vector3.Zero, -1) };
        for (int i = 1; i < 24; i++)
        {
            float sign = (i % 2 == 0) ? 1f : -1f;
            // Completely asymmetric Y/Z positions at 1e25f scale.
            asymBones.Add(Bone($"B{i}", new Vector3(sign * (1e25f + i * 2e24f), i * 3e24f, sign * i * 5e24f), i - 1));
        }
        PmxModelClassification asymRes = PmxModelClassifier.Classify(asymMesh.BuildModel(bones: asymBones));
        Assert.Equal(PmxModelKind.Prop, asymRes.Kind);
        AssertValidInvariants(asymRes);

        // 2. Coincident-centroid BVH stress test (500 triangles sharing exact centroid).
        var coincidentVerts = new List<PmxVertex>();
        var coincidentFaces = new List<PmxTriangle>();
        for (int i = 0; i < 500; i++)
        {
            float ang = i * 0.01f;
            int idx = coincidentVerts.Count;
            Vector3 d1 = new(MathF.Cos(ang) * 20f, 0f, MathF.Sin(ang) * 20f);
            Vector3 d2 = new(-MathF.Sin(ang) * 20f, 20f, MathF.Cos(ang) * 20f);
            coincidentVerts.Add(Vertex(new Vector3(0, 20, 0) + d1));
            coincidentVerts.Add(Vertex(new Vector3(0, 20, 0) + d2));
            coincidentVerts.Add(Vertex(new Vector3(0, 20, 0) - d1 - d2));
            coincidentFaces.Add(new PmxTriangle(idx, idx + 1, idx + 2));
        }
        var coincidentModel = new PmxModel
        {
            Header = DefaultHeader(),
            Name = "", EnglishName = "", Comment = "", EnglishComment = "",
            Vertices = coincidentVerts, Faces = coincidentFaces, Textures = [],
            Materials = [Material("m0", coincidentFaces.Count * 3, drawMode: PmxDrawModeFlags.BothFaces)],
            Bones = [], Morphs = [], DisplayFrames = [], RigidBodies = [], Joints = [], SoftBodies = [],
        };
        PmxModelClassification coincidentRes = PmxModelClassifier.Classify(coincidentModel);
        AssertValidInvariants(coincidentRes);

        // 3. Trailing uncovered faces: material 0 declares only floor faces; walls + ceiling sit in trailing faces.
        var trailRoom = new MeshBuilder();
        trailRoom.AddBox(new Vector3(-50f, 0f, -50f), new Vector3(50f, 35f, 50f), outward: false);
        PmxModel baseRoom = trailRoom.BuildModel(drawMode: PmxDrawModeFlags.None);
        var trailingModel = new PmxModel
        {
            Header = baseRoom.Header,
            Name = "", EnglishName = "", Comment = "", EnglishComment = "",
            Vertices = baseRoom.Vertices, Faces = baseRoom.Faces, Textures = [],
            Materials = [Material("partial", faceVertexCount: 6, alpha: 1f, drawMode: PmxDrawModeFlags.None)],
            Bones = baseRoom.Bones, Morphs = [], DisplayFrames = [], RigidBodies = [], Joints = [], SoftBodies = [],
        };
        PmxModelClassification trailRes = PmxModelClassifier.Classify(trailingModel);
        Assert.Equal(PmxModelKind.IndoorEnvironment, trailRes.Kind);
        AssertValidInvariants(trailRes);

        // 4. Null list elements inside model collections never throw.
        var nullElemModel = new PmxModel
        {
            Header = DefaultHeader(),
            Name = "", EnglishName = "", Comment = "", EnglishComment = "",
            Vertices = [null!, Vertex(Vector3.Zero)],
            Faces = [new PmxTriangle(0, 1, 1)],
            Textures = [],
            Materials = [null!],
            Bones = [null!],
            Morphs = [null!],
            DisplayFrames = [],
            RigidBodies = [null!],
            Joints = [],
            SoftBodies = [],
        };
        PmxModelClassification nullElemRes = PmxModelClassifier.Classify(nullElemModel);
        Assert.Equal(PmxModelKind.Prop, nullElemRes.Kind);
        PmxModelClassificationReason insuffReason = Assert.Single(nullElemRes.Reasons, r => r.Code == PmxModelEvidenceCode.InsufficientGeometry);
        Assert.Null(insuffReason.Metric);
        AssertValidInvariants(nullElemRes);

        // 5. TryClassifyFile rejects NotSupportedException path syntax cleanly.
        Assert.False(PmxModelClassifier.TryClassifyFile("C::invalid\\path.pmx", out PmxModelClassification? badPath));
        Assert.Null(badPath);
    }

    [Fact]
    public void ThickOutwardBothFacesGroundSlabsAndThickPedestalOutdoorPlazaClassifyOutdoor()
    {
        // 1. Thick outward-wound BothFaces outdoor ground slabs (220x5x220 and 160x6x160, Y in [-h, 0]).
        foreach (var (halfSpan, thickness) in new[] { (110f, 5f), (80f, 6f) })
        {
            var slab = new MeshBuilder();
            slab.AddBox(new Vector3(-halfSpan, -thickness, -halfSpan), new Vector3(halfSpan, 0f, halfSpan), outward: true);
            PmxModelClassification res = PmxModelClassifier.Classify(slab.BuildModel(drawMode: PmxDrawModeFlags.BothFaces));
            Assert.Equal(PmxModelKind.OutdoorEnvironment, res.Kind);
            Assert.Equal(PmxModelConfidenceLevel.High, res.ConfidenceLevel);
            Assert.NotNull(res.EstimatedFloorY);
            Assert.InRange(res.EstimatedFloorY!.Value, -0.5f, 0.5f);
            AssertValidInvariants(res);
        }

        // 2. Outdoor plaza atop a thick [-8, 0] BothFaces ground pedestal with low corner buildings up to Y = 14 (220x22x220).
        var plaza = new MeshBuilder();
        plaza.AddBox(new Vector3(-110f, -8f, -110f), new Vector3(110f, 0f, 110f), outward: true);
        plaza.AddBox(new Vector3(-105f, 0f, -105f), new Vector3(-80f, 14f, -80f), outward: true);
        plaza.AddBox(new Vector3(80f, 0f, 80f), new Vector3(105f, 14f, 105f), outward: true);
        PmxModelClassification plazaRes = PmxModelClassifier.Classify(plaza.BuildModel(drawMode: PmxDrawModeFlags.BothFaces));
        Assert.Equal(PmxModelKind.OutdoorEnvironment, plazaRes.Kind);
        Assert.Equal(PmxModelConfidenceLevel.High, plazaRes.ConfidenceLevel);
        Assert.NotNull(plazaRes.EstimatedFloorY);
        Assert.InRange(plazaRes.EstimatedFloorY!.Value, -0.5f, 0.5f);
        AssertValidInvariants(plazaRes);
    }

    [Fact]
    public void InvertedFloorBothFacesRoomAndPierSupportedRoomClassifyIndoor()
    {
        // 1. Indoor room with inverted floor normal (-Y) rendered BothFaces, inward walls and ceiling.
        var invRoom = new MeshBuilder();
        invRoom.AddHorizontalQuad(-50f, 50f, -50f, 50f, y: 0f, faceUp: false);
        invRoom.AddHorizontalQuad(-50f, 50f, -50f, 50f, y: 36f, faceUp: false);
        invRoom.AddQuad(new(-50, 0, -50), new(50, 0, -50), new(50, 36, -50), new(-50, 36, -50), Vector3.UnitZ);
        invRoom.AddQuad(new(50, 0, 50), new(-50, 0, 50), new(-50, 36, 50), new(50, 36, 50), -Vector3.UnitZ);
        invRoom.AddQuad(new(-50, 0, 50), new(-50, 0, -50), new(-50, 36, -50), new(-50, 36, 50), Vector3.UnitX);
        invRoom.AddQuad(new(50, 0, -50), new(50, 0, 50), new(50, 36, 50), new(50, 36, -50), -Vector3.UnitX);
        PmxModelClassification invRes = PmxModelClassifier.Classify(invRoom.BuildModel(drawMode: PmxDrawModeFlags.BothFaces));
        Assert.Equal(PmxModelKind.IndoorEnvironment, invRes.Kind);
        Assert.Equal(PmxModelConfidenceLevel.High, invRes.ConfidenceLevel);
        Assert.InRange(invRes.EstimatedFloorY!.Value, -0.5f, 0.5f);
        AssertValidInvariants(invRes);

        // 2. Indoor room (Y in [0, 22]) supported on deep under-floor piers extending down to Y = -80.
        var pierRoom = new MeshBuilder();
        pierRoom.AddBox(new Vector3(-50f, 0f, -50f), new Vector3(50f, 22f, 50f), outward: false);
        pierRoom.AddBox(new Vector3(-48f, -80f, -48f), new Vector3(-42f, 0f, -42f), outward: true);
        pierRoom.AddBox(new Vector3(42f, -80f, -48f), new Vector3(48f, 0f, -42f), outward: true);
        pierRoom.AddBox(new Vector3(-48f, -80f, 42f), new Vector3(-42f, 0f, 48f), outward: true);
        pierRoom.AddBox(new Vector3(42f, -80f, 42f), new Vector3(48f, 0f, 48f), outward: true);
        PmxModelClassification pierRes = PmxModelClassifier.Classify(pierRoom.BuildModel(drawMode: PmxDrawModeFlags.BothFaces));
        Assert.Equal(PmxModelKind.IndoorEnvironment, pierRes.Kind);
        Assert.Equal(PmxModelConfidenceLevel.High, pierRes.ConfidenceLevel);
        Assert.InRange(pierRes.EstimatedFloorY!.Value, -0.5f, 0.5f);
        AssertValidInvariants(pierRes);
    }

    [Fact]
    public void MultiMaterialDomedIndoorArenaDoesNotStripRoofAsEmbeddedSkybox()
    {
        var arena = new MeshBuilder();
        arena.BeginMaterial("arena_floor", PmxDrawModeFlags.BothFaces, alpha: 1f);
        arena.AddHorizontalDisk(Vector3.Zero, radius: 250f, slices: 24, faceUp: true);

        arena.BeginMaterial("arena_dome_roof", PmxDrawModeFlags.BothFaces, alpha: 1f);
        arena.AddHemisphere(Vector3.Zero, radius: 250f, slices: 24, stacks: 8, inward: true);

        arena.BeginMaterial("arena_pillars", PmxDrawModeFlags.BothFaces, alpha: 1f);
        arena.AddBox(new Vector3(-60f, 0f, -60f), new Vector3(-45f, 80f, -45f), outward: true);
        arena.AddBox(new Vector3(45f, 0f, -60f), new Vector3(60f, 80f, -45f), outward: true);
        arena.AddBox(new Vector3(-60f, 0f, 45f), new Vector3(-45f, 80f, 60f), outward: true);
        arena.AddBox(new Vector3(45f, 0f, 45f), new Vector3(60f, 80f, 60f), outward: true);

        PmxModelClassification res = PmxModelClassifier.Classify(arena.BuildMultiMaterialModel());
        Assert.Equal(PmxModelKind.IndoorEnvironment, res.Kind);
        Assert.Equal(PmxModelConfidenceLevel.High, res.ConfidenceLevel);
        Assert.False(res.HasEmbeddedSkybox);
        Assert.InRange(res.CeilingHitRatio!.Value, 0.90f, 1.0f);
        AssertValidInvariants(res);
    }

    [Theory]
    [InlineData(PmxRigidBodyOperation.Dynamic, true)]
    [InlineData(PmxRigidBodyOperation.DynamicAndBoneMerge, false)]
    [InlineData(PmxRigidBodyOperation.DynamicAndBoneMerge, true)]
    public void FourMountBoneAndDynamicAndBoneMergeTwoIkWingAccessoriesClassifyAsProp(
        PmxRigidBodyOperation wingRbOp,
        bool fourMountBones)
    {
        var mesh = new MeshBuilder();
        mesh.AddBox(new Vector3(-16f, 10f, -2f), new Vector3(16f, 20f, 2f), outward: true);

        var bones = new List<PmxBone>
        {
            Bone("全ての親", Vector3.Zero, -1),
            Bone("センター", new Vector3(0, 12, 0), 0),
        };
        if (fourMountBones)
        {
            bones.Add(Bone("腰", new Vector3(0, 13, 0), 1));
            bones.Add(Bone("上半身1", new Vector3(0, 15, 0), 2));
        }
        int mountIdx = bones.Count - 1;
        var rbs = new List<PmxRigidBody> { RigidBody("StaticMount", mountIdx, PmxRigidBodyOperation.Static) };

        for (int side = -1; side <= 1; side += 2)
        {
            // 1 multi-link IK chain (3 links) per wing
            int p = mountIdx;
            var links = new List<int>();
            for (int seg = 0; seg < 4; seg++)
            {
                int bIdx = bones.Count;
                bones.Add(Bone($"WingFold_{side}_{seg}", new Vector3(side * (2f + seg * 3f), 16f, 0f), p));
                if (seg < 3) links.Add(bIdx);
                p = bIdx;
            }
            links.Reverse();
            bones.Add(new PmxBone
            {
                Name = $"WingIK_{side}", EnglishName = "", Position = new Vector3(side * 11f, 16f, 0f),
                ParentIndex = mountIdx, DeformDepth = 0, Flags = PmxBoneFlags.Ik,
                IkTargetBoneIndex = p, IkIterationCount = 20, IkLimit = 1f,
                IkLinks = links.Select(li => new PmxIkLink(li, false, Vector3.Zero, Vector3.Zero)).ToArray(),
            });

            // 75 physics feather bones per side (150 total)
            for (int strand = 0; strand < 5; strand++)
            {
                int dp = mountIdx;
                for (int seg = 0; seg < 15; seg++)
                {
                    int bIdx = bones.Count;
                    bones.Add(Bone($"Feather_{side}_{strand}_{seg}", new Vector3(side * (2f + seg), 14f - strand * 0.5f, 0f), dp));
                    rbs.Add(RigidBody($"RB_{bIdx}", bIdx, wingRbOp));
                    dp = bIdx;
                }
            }
        }

        PmxModelClassification result = PmxModelClassifier.Classify(mesh.BuildModel(bones: bones, rigidBodies: rbs));
        Assert.Equal(PmxModelKind.Prop, result.Kind);
        Assert.Contains(result.Reasons, r => r.Code == PmxModelEvidenceCode.PhysicsChainAccessory);
        AssertValidInvariants(result);
    }

    private static void AssertValidInvariants(PmxModelClassification c)
    {
        Assert.True(Enum.IsDefined(c.Kind));
        Assert.True(float.IsFinite(c.Confidence));
        Assert.InRange(c.Confidence, 0f, 1f);
        PmxModelConfidenceLevel expectedLevel = c.Confidence >= 0.80f
            ? PmxModelConfidenceLevel.High
            : c.Confidence >= 0.55f
                ? PmxModelConfidenceLevel.Medium
                : PmxModelConfidenceLevel.Low;
        Assert.Equal(expectedLevel, c.ConfidenceLevel);
        Assert.Equal(PmxModelClassifier.ToSuggestedPurpose(c.Kind), c.SuggestedPurpose);
        Assert.NotEmpty(c.Reasons);
        Assert.InRange(c.Reasons.Count, 1, 5);
        Assert.Equal(c.Reasons.Count, c.Reasons.Select(r => r.Code).Distinct().Count());
        foreach (PmxModelClassificationReason reason in c.Reasons)
        {
            Assert.True(Enum.IsDefined(reason.Code));
            if (reason.Metric is { } m)
                Assert.True(float.IsFinite(m));
        }

        if (c.EstimatedFloorY is { } fy) Assert.True(float.IsFinite(fy));
        if (c.UpperHemisphereHitRatio is { } u) Assert.InRange(u, 0f, 1f);
        if (c.CeilingHitRatio is { } ceil) Assert.InRange(ceil, 0f, 1f);
        if (c.WallHitRatio is { } w) Assert.InRange(w, 0f, 1f);
    }

    private static void AssertEqualClassification(PmxModelClassification expected, PmxModelClassification actual)
    {
        Assert.Equal(expected.Kind, actual.Kind);
        Assert.Equal(expected.SuggestedPurpose, actual.SuggestedPurpose);
        Assert.Equal(expected.Confidence, actual.Confidence);
        Assert.Equal(expected.ConfidenceLevel, actual.ConfidenceLevel);
        Assert.Equal(expected.EstimatedFloorY, actual.EstimatedFloorY);
        Assert.Equal(expected.UpperHemisphereHitRatio, actual.UpperHemisphereHitRatio);
        Assert.Equal(expected.CeilingHitRatio, actual.CeilingHitRatio);
        Assert.Equal(expected.WallHitRatio, actual.WallHitRatio);
        Assert.Equal(expected.HasEmbeddedSkybox, actual.HasEmbeddedSkybox);
        Assert.Equal(expected.Reasons, actual.Reasons);
    }

    private static PmxModel BuildHumanoidModel(
        string convention,
        bool includeIk,
        bool includeMorphs,
        bool includeRigidBodies,
        string name = "TestCharacter",
        string englishName = "TestCharacter")
    {
        var mesh = new MeshBuilder();
        mesh.AddBox(new Vector3(-4f, 0f, -2f), new Vector3(4f, 18f, 2f), outward: true);
        // Add dedicated head vertices in upper 20% for facial morph cluster.
        int headBase = mesh.AddBox(new Vector3(-1.2f, 15.2f, -1.2f), new Vector3(1.2f, 17.8f, 1.2f), outward: true);

        (string hips, string spine, string neck, string head, string eyeL, string eyeR,
            string uArmL, string lArmL, string handL, string uArmR, string lArmR, string handR,
            string uLegL, string lLegL, string footL, string uLegR, string lLegR, string footR) names = convention switch
        {
            "mmd-jp" => ("下半身", "上半身", "首", "頭", "左目", "右目",
                "左腕", "左ひじ", "左手首", "右腕", "右ひじ", "右手首",
                "左足", "左ひざ", "左足首", "右足", "右ひざ", "右足首"),
            "vrm" => ("J_Bip_C_Hips", "J_Bip_C_Spine", "J_Bip_C_Neck", "J_Bip_C_Head", "J_Adj_L_FaceEye", "J_Adj_R_FaceEye",
                "J_Bip_L_UpperArm", "J_Bip_L_LowerArm", "J_Bip_L_Hand", "J_Bip_R_UpperArm", "J_Bip_R_LowerArm", "J_Bip_R_Hand",
                "J_Bip_L_UpperLeg", "J_Bip_L_LowerLeg", "J_Bip_L_Foot", "J_Bip_R_UpperLeg", "J_Bip_R_LowerLeg", "J_Bip_R_Foot"),
            "mixamo" => ("mixamorig:Hips", "mixamorig:Spine", "mixamorig:Neck", "mixamorig:Head", "mixamorig:LeftEye", "mixamorig:RightEye",
                "mixamorig:LeftArm", "mixamorig:LeftForeArm", "mixamorig:LeftHand", "mixamorig:RightArm", "mixamorig:RightForeArm", "mixamorig:RightHand",
                "mixamorig:LeftUpLeg", "mixamorig:LeftLeg", "mixamorig:LeftFoot", "mixamorig:RightUpLeg", "mixamorig:RightLeg", "mixamorig:RightFoot"),
            "biped" => ("Bip001 Pelvis", "Bip001 Spine", "Bip001 Neck", "Bip001 Head", "Bip001 L Eye", "Bip001 R Eye",
                "Bip001 L UpperArm", "Bip001 L Forearm", "Bip001 L Hand", "Bip001 R UpperArm", "Bip001 R Forearm", "Bip001 R Hand",
                "Bip001 L Thigh", "Bip001 L Calf", "Bip001 L Foot", "Bip001 R Thigh", "Bip001 R Calf", "Bip001 R Foot"),
            "zh-cn" => ("骨盆", "胸", "颈", "头", "左眼", "右眼",
                "左大臂", "左小臂", "左手", "右大臂", "右小臂", "右手",
                "左大腿", "左小腿", "左脚", "右大腿", "右小腿", "右脚"),
            _ => ("pelvis", "spine_01", "neck_01", "head", "eye_l", "eye_r",
                "upperarm_l", "lowerarm_l", "hand_l", "upperarm_r", "lowerarm_r", "hand_r",
                "thigh_l", "calf_l", "foot_l", "thigh_r", "calf_r", "foot_r"),
        };

        var bones = new List<PmxBone>
        {
            Bone("Root", Vector3.Zero, -1),               // 0
            Bone(names.hips, new Vector3(0, 9.5f, 0), 0), // 1
            Bone(names.spine, new Vector3(0, 11.5f, 0), 1), // 2
            Bone(names.neck, new Vector3(0, 14.8f, 0), 2),  // 3
            Bone(names.head, new Vector3(0, 16.0f, 0), 3),  // 4
            Bone(names.eyeL, new Vector3(0.45f, 16.6f, -0.9f), 4),  // 5
            Bone(names.eyeR, new Vector3(-0.45f, 16.6f, -0.9f), 4), // 6
            Bone(names.uArmL, new Vector3(1.6f, 14.2f, 0), 2),  // 7
            Bone(names.lArmL, new Vector3(3.4f, 12.2f, 0), 7),  // 8
            Bone(names.handL, new Vector3(5.0f, 10.5f, 0), 8),  // 9
            Bone(names.uArmR, new Vector3(-1.6f, 14.2f, 0), 2), // 10
            Bone(names.lArmR, new Vector3(-3.4f, 12.2f, 0), 10),// 11
            Bone(names.handR, new Vector3(-5.0f, 10.5f, 0), 11),// 12
            Bone(names.uLegL, new Vector3(1.0f, 9.0f, 0), 1),   // 13
            Bone(names.lLegL, new Vector3(1.0f, 4.8f, 0), 13),  // 14
            Bone(names.footL, new Vector3(1.0f, 0.5f, 0), 14),  // 15
            Bone(names.uLegR, new Vector3(-1.0f, 9.0f, 0), 1),  // 16
            Bone(names.lLegR, new Vector3(-1.0f, 4.8f, 0), 16), // 17
            Bone(names.footR, new Vector3(-1.0f, 0.5f, 0), 17), // 18
        };

        if (includeIk)
        {
            bones.Add(new PmxBone
            {
                Name = "IK_L", EnglishName = "", Position = new Vector3(1.0f, 0.5f, 0),
                ParentIndex = 0, DeformDepth = 0, Flags = PmxBoneFlags.Ik,
                IkTargetBoneIndex = 15, IkIterationCount = 40, IkLimit = 1f,
                IkLinks = [new PmxIkLink(14, false, Vector3.Zero, Vector3.Zero), new PmxIkLink(13, false, Vector3.Zero, Vector3.Zero)],
            });
            bones.Add(new PmxBone
            {
                Name = "IK_R", EnglishName = "", Position = new Vector3(-1.0f, 0.5f, 0),
                ParentIndex = 0, DeformDepth = 0, Flags = PmxBoneFlags.Ik,
                IkTargetBoneIndex = 18, IkIterationCount = 40, IkLimit = 1f,
                IkLinks = [new PmxIkLink(17, false, Vector3.Zero, Vector3.Zero), new PmxIkLink(16, false, Vector3.Zero, Vector3.Zero)],
            });
        }

        var morphs = new List<PmxMorph>();
        if (includeMorphs)
        {
            for (int m = 0; m < 6; m++)
            {
                morphs.Add(new PmxMorph
                {
                    Name = $"Expr_{m}",
                    EnglishName = "",
                    ControlPanel = (byte)((m % 3) + 1),
                    Type = PmxMorphType.Position,
                    PositionOffsets =
                    [
                        new PmxMorph.PositionOffset(headBase, new Vector3(0f, -0.15f, 0f)),
                        new PmxMorph.PositionOffset(headBase + 1, new Vector3(0f, -0.12f, 0f)),
                    ],
                });
            }
        }

        var rbs = new List<PmxRigidBody>();
        if (includeRigidBodies)
        {
            int[] bodyBones = [1, 2, 3, 4, 7, 8, 9, 10, 11, 12, 13, 14, 16, 17];
            for (int i = 0; i < bodyBones.Length; i++)
                rbs.Add(RigidBody($"RB_{i}", bodyBones[i], PmxRigidBodyOperation.Static));
        }

        return mesh.BuildModel(bones: bones, morphs: morphs, rigidBodies: rbs, name: name, englishName: englishName);
    }

    private static PmxModel BuildObfuscatedHumanoid(bool includeIkAndRb)
    {
        var mesh = new MeshBuilder();
        mesh.AddBox(new Vector3(-4f, 0f, -2f), new Vector3(4f, 18f, 2f), outward: true);

        // Zero recognizable bone names: Bone_0 .. Bone_25 forming a 6-deep bilaterally symmetric skeleton.
        var bones = new List<PmxBone>
        {
            Bone("Bone_0", new Vector3(0, 0f, 0), -1),       // 0 root
            Bone("Bone_1", new Vector3(0, 9.5f, 0), 0),      // 1 hips
            Bone("Bone_2", new Vector3(0, 11.5f, 0), 1),     // 2 spine
            Bone("Bone_3", new Vector3(0, 13.5f, 0), 2),     // 3 chest
            Bone("Bone_4", new Vector3(0, 15.0f, 0), 3),     // 4 neck
            Bone("Bone_5", new Vector3(0, 16.5f, 0), 4),     // 5 head
            Bone("Bone_6", new Vector3(0.4f, 16.8f, -0.8f), 5),  // 6 eye L
            Bone("Bone_7", new Vector3(-0.4f, 16.8f, -0.8f), 5), // 7 eye R
            Bone("Bone_8", new Vector3(1.1f, 14.4f, 0), 3),      // 8 shoulder L
            Bone("Bone_9", new Vector3(2.0f, 14.0f, 0), 8),      // 9 upper arm L
            Bone("Bone_10", new Vector3(3.8f, 12.2f, 0), 9),     // 10 forearm L
            Bone("Bone_11", new Vector3(5.2f, 10.6f, 0), 10),    // 11 hand L
            Bone("Bone_12", new Vector3(5.8f, 10.2f, 0), 11),    // 12 finger L (depth 8)
            Bone("Bone_13", new Vector3(-1.1f, 14.4f, 0), 3),    // 13 shoulder R
            Bone("Bone_14", new Vector3(-2.0f, 14.0f, 0), 13),   // 14 upper arm R
            Bone("Bone_15", new Vector3(-3.8f, 12.2f, 0), 14),   // 15 forearm R
            Bone("Bone_16", new Vector3(-5.2f, 10.6f, 0), 15),   // 16 hand R
            Bone("Bone_17", new Vector3(-5.8f, 10.2f, 0), 16),   // 17 finger R
            Bone("Bone_18", new Vector3(1.0f, 9.0f, 0), 1),      // 18 thigh L
            Bone("Bone_19", new Vector3(1.0f, 4.8f, 0), 18),     // 19 knee L
            Bone("Bone_20", new Vector3(1.0f, 0.5f, 0), 19),     // 20 foot L
            Bone("Bone_21", new Vector3(1.0f, 0.1f, -0.8f), 20), // 21 toe L
            Bone("Bone_22", new Vector3(-1.0f, 9.0f, 0), 1),     // 22 thigh R
            Bone("Bone_23", new Vector3(-1.0f, 4.8f, 0), 22),    // 23 knee R
            Bone("Bone_24", new Vector3(-1.0f, 0.5f, 0), 23),    // 24 foot R
            Bone("Bone_25", new Vector3(-1.0f, 0.1f, -0.8f), 24),// 25 toe R
        };

        var rbs = new List<PmxRigidBody>();
        if (includeIkAndRb)
        {
            bones.Add(new PmxBone
            {
                Name = "Bone_26", EnglishName = "", Position = new Vector3(1.0f, 0.5f, 0),
                ParentIndex = 0, DeformDepth = 0, Flags = PmxBoneFlags.Ik,
                IkTargetBoneIndex = 20, IkIterationCount = 40, IkLimit = 1f,
                IkLinks = [new PmxIkLink(19, false, Vector3.Zero, Vector3.Zero), new PmxIkLink(18, false, Vector3.Zero, Vector3.Zero)],
            });
            bones.Add(new PmxBone
            {
                Name = "Bone_27", EnglishName = "", Position = new Vector3(-1.0f, 0.5f, 0),
                ParentIndex = 0, DeformDepth = 0, Flags = PmxBoneFlags.Ik,
                IkTargetBoneIndex = 24, IkIterationCount = 40, IkLimit = 1f,
                IkLinks = [new PmxIkLink(23, false, Vector3.Zero, Vector3.Zero), new PmxIkLink(22, false, Vector3.Zero, Vector3.Zero)],
            });

            int[] staticBones = [1, 2, 3, 5, 9, 10, 14, 15, 18, 19, 22, 23];
            for (int i = 0; i < staticBones.Length; i++)
                rbs.Add(RigidBody($"RB_{i}", staticBones[i], PmxRigidBodyOperation.Static));
        }

        return mesh.BuildModel(bones: bones, rigidBodies: rbs);
    }

    private static PmxHeader DefaultHeader() => new()
    {
        Version = 2.0f,
        HeaderDataSize = 8,
        TextEncoding = PmxTextEncoding.Utf16LittleEndian,
        AdditionalUvCount = 0,
        VertexIndexSize = 4,
        TextureIndexSize = 1,
        MaterialIndexSize = 1,
        BoneIndexSize = 2,
        MorphIndexSize = 2,
        RigidBodyIndexSize = 2,
    };

    private static PmxVertex Vertex(Vector3 position, Vector3? normal = null) => new()
    {
        Position = position,
        Normal = normal ?? Vector3.UnitY,
        Uv = Vector2.Zero,
        AdditionalUvs = Array.Empty<Vector4>(),
        WeightType = PmxVertexWeightType.Bdef1,
        BoneIndices = [0, -1, -1, -1],
        BoneWeights = [1f, 0f, 0f, 0f],
        EdgeScale = 1f,
    };

    private static PmxMaterial Material(string name, int faceVertexCount, float alpha = 1f, PmxDrawModeFlags drawMode = PmxDrawModeFlags.None) => new()
    {
        Name = name,
        EnglishName = name,
        Diffuse = new Vector4(0.8f, 0.8f, 0.8f, alpha),
        Specular = Vector3.Zero,
        SpecularPower = 1f,
        Ambient = new Vector3(0.4f),
        DrawMode = drawMode,
        EdgeColor = Vector4.Zero,
        EdgeSize = 0f,
        TextureIndex = -1,
        SphereTextureIndex = -1,
        SphereMode = PmxSphereMode.None,
        ToonMode = PmxToonMode.Common,
        ToonTextureIndex = 0,
        Memo = "",
        FaceVertexCount = faceVertexCount,
    };

    private static PmxBone Bone(string name, Vector3 position, int parentIndex, string englishName = "") => new()
    {
        Name = name,
        EnglishName = englishName,
        Position = position,
        ParentIndex = parentIndex,
        DeformDepth = 0,
        Flags = PmxBoneFlags.AllowRotate | PmxBoneFlags.Visible,
    };

    private static PmxRigidBody RigidBody(string name, int boneIndex, PmxRigidBodyOperation op) => new()
    {
        Name = name,
        EnglishName = "",
        BoneIndex = boneIndex,
        Group = 0,
        CollisionGroup = 0xFFFF,
        Shape = PmxRigidBodyShape.Capsule,
        ShapeSize = new Vector3(0.5f, 1.0f, 0.5f),
        Translation = Vector3.Zero,
        Rotation = Vector3.Zero,
        Mass = 1f,
        TranslationDamping = 0.5f,
        RotationDamping = 0.5f,
        Repulsion = 0f,
        Friction = 0.5f,
        Operation = op,
    };

    private static PmxJoint Joint(string name, int rbA, int rbB) => new()
    {
        Name = name,
        EnglishName = "",
        Type = PmxJointType.SpringDof6,
        RigidBodyAIndex = rbA,
        RigidBodyBIndex = rbB,
        Translation = Vector3.Zero,
        Rotation = Vector3.Zero,
        TranslationLowerLimit = Vector3.Zero,
        TranslationUpperLimit = Vector3.Zero,
        RotationLowerLimit = new Vector3(-0.5f),
        RotationUpperLimit = new Vector3(0.5f),
        SpringTranslationFactor = Vector3.Zero,
        SpringRotationFactor = new Vector3(10f),
    };

    private sealed class MeshBuilder
    {
        private readonly List<PmxVertex> _vertices = [];
        private readonly List<PmxTriangle> _faces = [];
        private readonly List<(string Name, PmxDrawModeFlags DrawMode, float Alpha, int StartFace)> _materialStarts = [];

        public void BeginMaterial(string name, PmxDrawModeFlags drawMode = PmxDrawModeFlags.None, float alpha = 1f)
            => _materialStarts.Add((name, drawMode, alpha, _faces.Count));

        // Adds quad with PMX left-handed front-face winding: Cross(b-a, c-a) points along desired normal.
        public void AddQuad(Vector3 v0, Vector3 v1, Vector3 v2, Vector3 v3, Vector3 desiredNormal)
        {
            int idx = _vertices.Count;
            Vector3 n = Vector3.Normalize(desiredNormal);
            _vertices.Add(Vertex(v0, n));
            _vertices.Add(Vertex(v1, n));
            _vertices.Add(Vertex(v2, n));
            _vertices.Add(Vertex(v3, n));

            Vector3 cross = Vector3.Cross(v1 - v0, v2 - v0);
            if (Vector3.Dot(cross, n) >= 0f)
            {
                _faces.Add(new PmxTriangle(idx, idx + 1, idx + 2));
                _faces.Add(new PmxTriangle(idx, idx + 2, idx + 3));
            }
            else
            {
                _faces.Add(new PmxTriangle(idx, idx + 2, idx + 1));
                _faces.Add(new PmxTriangle(idx, idx + 3, idx + 2));
            }
        }

        public void AddHorizontalQuad(float minX, float maxX, float minZ, float maxZ, float y, bool faceUp)
        {
            AddQuad(
                new Vector3(minX, y, minZ),
                new Vector3(minX, y, maxZ),
                new Vector3(maxX, y, maxZ),
                new Vector3(maxX, y, minZ),
                faceUp ? Vector3.UnitY : -Vector3.UnitY);
        }

        public int AddBox(Vector3 min, Vector3 max, bool outward)
        {
            int startVertex = _vertices.Count;
            float s = outward ? 1f : -1f;
            // Bottom (-Y outward, +Y inward)
            AddQuad(new(min.X, min.Y, min.Z), new(max.X, min.Y, min.Z), new(max.X, min.Y, max.Z), new(min.X, min.Y, max.Z), -Vector3.UnitY * s);
            // Top (+Y outward, -Y inward)
            AddQuad(new(min.X, max.Y, min.Z), new(min.X, max.Y, max.Z), new(max.X, max.Y, max.Z), new(max.X, max.Y, min.Z), Vector3.UnitY * s);
            // Front (-Z outward)
            AddQuad(new(min.X, min.Y, min.Z), new(min.X, max.Y, min.Z), new(max.X, max.Y, min.Z), new(max.X, min.Y, min.Z), -Vector3.UnitZ * s);
            // Back (+Z outward)
            AddQuad(new(max.X, min.Y, max.Z), new(max.X, max.Y, max.Z), new(min.X, max.Y, max.Z), new(min.X, min.Y, max.Z), Vector3.UnitZ * s);
            // Left (-X outward)
            AddQuad(new(min.X, min.Y, max.Z), new(min.X, max.Y, max.Z), new(min.X, max.Y, min.Z), new(min.X, min.Y, min.Z), -Vector3.UnitX * s);
            // Right (+X outward)
            AddQuad(new(max.X, min.Y, min.Z), new(max.X, max.Y, min.Z), new(max.X, max.Y, max.Z), new(max.X, min.Y, max.Z), Vector3.UnitX * s);
            return startVertex;
        }

        public void AddSubdividedRoom(Vector3 min, Vector3 max, int subdivisions)
        {
            void AddGrid(Vector3 origin, Vector3 uAxis, Vector3 vAxis, Vector3 normal)
            {
                int baseIdx = _vertices.Count;
                for (int iv = 0; iv <= subdivisions; iv++)
                {
                    float fv = (float)iv / subdivisions;
                    for (int iu = 0; iu <= subdivisions; iu++)
                    {
                        float fu = (float)iu / subdivisions;
                        _vertices.Add(Vertex(origin + uAxis * fu + vAxis * fv, normal));
                    }
                }

                int stride = subdivisions + 1;
                Vector3 sampleCross = Vector3.Cross(uAxis, vAxis);
                bool flip = Vector3.Dot(sampleCross, normal) < 0f;
                for (int iv = 0; iv < subdivisions; iv++)
                {
                    for (int iu = 0; iu < subdivisions; iu++)
                    {
                        int a = baseIdx + iv * stride + iu;
                        int b = a + 1;
                        int c = a + stride + 1;
                        int d = a + stride;
                        if (!flip)
                        {
                            _faces.Add(new PmxTriangle(a, b, c));
                            _faces.Add(new PmxTriangle(a, c, d));
                        }
                        else
                        {
                            _faces.Add(new PmxTriangle(a, c, b));
                            _faces.Add(new PmxTriangle(a, d, c));
                        }
                    }
                }
            }

            Vector3 dx = new(max.X - min.X, 0, 0);
            Vector3 dy = new(0, max.Y - min.Y, 0);
            Vector3 dz = new(0, 0, max.Z - min.Z);
            AddGrid(min, dx, dz, Vector3.UnitY);                         // Floor
            AddGrid(min + dy, dx, dz, -Vector3.UnitY);                   // Ceiling
            AddGrid(min, dx, dy, Vector3.UnitZ);                         // -Z wall
            AddGrid(min + dz, dx, dy, -Vector3.UnitZ);                   // +Z wall
            AddGrid(min, dz, dy, Vector3.UnitX);                         // -X wall
            AddGrid(min + dx, dz, dy, -Vector3.UnitX);                   // +X wall
        }

        public void AddUvSphere(Vector3 center, float radius, int slices, int stacks, bool inward)
        {
            AddEllipsoidBand(center, radius, radius, radius, slices, stacks, minPhi: 0f, maxPhi: MathF.PI, inward);
        }

        public void AddEllipsoid(Vector3 center, float rx, float ry, float rz, int slices, int stacks, bool inward)
        {
            AddEllipsoidBand(center, rx, ry, rz, slices, stacks, minPhi: 0f, maxPhi: MathF.PI, inward);
        }

        public void AddHemisphere(Vector3 baseCenter, float radius, int slices, int stacks, bool inward)
        {
            AddEllipsoidBand(baseCenter, radius, radius, radius, slices, stacks, minPhi: 0f, maxPhi: MathF.PI * 0.5f, inward);
        }

        public void AddEllipsoidHemisphere(Vector3 baseCenter, float rx, float ry, float rz, int slices, int stacks, bool inward)
        {
            AddEllipsoidBand(baseCenter, rx, ry, rz, slices, stacks, minPhi: 0f, maxPhi: MathF.PI * 0.5f, inward);
        }

        public void AddHorizontalDisk(Vector3 center, float radius, int slices, bool faceUp)
        {
            int centerIdx = _vertices.Count;
            Vector3 normal = faceUp ? Vector3.UnitY : -Vector3.UnitY;
            _vertices.Add(Vertex(center, normal));
            int ringBase = _vertices.Count;
            for (int i = 0; i <= slices; i++)
            {
                float theta = (2f * MathF.PI * i) / slices;
                _vertices.Add(Vertex(new Vector3(center.X + MathF.Cos(theta) * radius, center.Y, center.Z + MathF.Sin(theta) * radius), normal));
            }

            for (int i = 0; i < slices; i++)
            {
                int b = ringBase + i;
                int c = ringBase + i + 1;
                Vector3 cross = Vector3.Cross(_vertices[b].Position - center, _vertices[c].Position - center);
                if (Vector3.Dot(cross, normal) >= 0f)
                    _faces.Add(new PmxTriangle(centerIdx, b, c));
                else
                    _faces.Add(new PmxTriangle(centerIdx, c, b));
            }
        }

        private void AddEllipsoidBand(Vector3 center, float rx, float ry, float rz, int slices, int stacks, float minPhi, float maxPhi, bool inward)
        {
            int baseIdx = _vertices.Count;
            for (int iy = 0; iy <= stacks; iy++)
            {
                float phi = minPhi + (maxPhi - minPhi) * iy / stacks;
                float sinPhi = MathF.Sin(phi);
                float cosPhi = MathF.Cos(phi);
                for (int ix = 0; ix <= slices; ix++)
                {
                    float theta = (2f * MathF.PI * ix) / slices;
                    var unit = new Vector3(sinPhi * MathF.Cos(theta), cosPhi, sinPhi * MathF.Sin(theta));
                    Vector3 pos = new(center.X + unit.X * rx, center.Y + unit.Y * ry, center.Z + unit.Z * rz);
                    _vertices.Add(Vertex(pos, inward ? -unit : unit));
                }
            }

            int stride = slices + 1;
            for (int iy = 0; iy < stacks; iy++)
            {
                for (int ix = 0; ix < slices; ix++)
                {
                    int a = baseIdx + iy * stride + ix;
                    int b = a + 1;
                    int c = a + stride + 1;
                    int d = a + stride;
                    AddOrientedTriangle(a, b, c, center, inward);
                    AddOrientedTriangle(a, c, d, center, inward);
                }
            }
        }

        public void AddOpenCylinder(Vector3 center, float radius, float minY, float maxY, int slices, bool inward)
        {
            int baseIdx = _vertices.Count;
            for (int iy = 0; iy <= 1; iy++)
            {
                float y = iy == 0 ? minY : maxY;
                for (int ix = 0; ix <= slices; ix++)
                {
                    float theta = (2f * MathF.PI * ix) / slices;
                    var radial = new Vector3(MathF.Cos(theta), 0f, MathF.Sin(theta));
                    _vertices.Add(Vertex(new Vector3(center.X + radial.X * radius, y, center.Z + radial.Z * radius), inward ? -radial : radial));
                }
            }

            int stride = slices + 1;
            for (int ix = 0; ix < slices; ix++)
            {
                int a = baseIdx + ix;
                int b = a + 1;
                int c = a + stride + 1;
                int d = a + stride;
                var mid = new Vector3(center.X, 0.5f * (minY + maxY), center.Z);
                AddOrientedTriangle(a, b, c, mid, inward);
                AddOrientedTriangle(a, c, d, mid, inward);
            }
        }

        private void AddOrientedTriangle(int i0, int i1, int i2, Vector3 referenceCenter, bool inward)
        {
            Vector3 p0 = _vertices[i0].Position;
            Vector3 p1 = _vertices[i1].Position;
            Vector3 p2 = _vertices[i2].Position;
            Vector3 cross = Vector3.Cross(p1 - p0, p2 - p0);
            if (cross.LengthSquared() <= 1e-10f)
                return;
            Vector3 triCenter = (p0 + p1 + p2) / 3f;
            Vector3 towardCenter = referenceCenter - triCenter;
            bool pointsInward = Vector3.Dot(cross, towardCenter) > 0f;
            if (pointsInward == inward)
                _faces.Add(new PmxTriangle(i0, i1, i2));
            else
                _faces.Add(new PmxTriangle(i0, i2, i1));
        }

        public PmxModel BuildModel(
            PmxDrawModeFlags drawMode = PmxDrawModeFlags.None,
            IReadOnlyList<PmxBone>? bones = null,
            IReadOnlyList<PmxMorph>? morphs = null,
            IReadOnlyList<PmxRigidBody>? rigidBodies = null,
            IReadOnlyList<PmxJoint>? joints = null,
            string name = "Synthetic",
            string englishName = "Synthetic")
        {
            IReadOnlyList<PmxBone> finalBones = bones ?? [Bone("Root", Vector3.Zero, -1)];
            return new PmxModel
            {
                Header = DefaultHeader(),
                Name = name,
                EnglishName = englishName,
                Comment = "",
                EnglishComment = "",
                Vertices = _vertices,
                Faces = _faces,
                Textures = [],
                Materials = [Material("mat_0", _faces.Count * 3, alpha: 1f, drawMode: drawMode)],
                Bones = finalBones,
                Morphs = morphs ?? [],
                DisplayFrames = [],
                RigidBodies = rigidBodies ?? [],
                Joints = joints ?? [],
                SoftBodies = [],
            };
        }

        public PmxModel BuildMultiMaterialModel(IReadOnlyList<PmxBone>? bones = null)
        {
            var mats = new List<PmxMaterial>(_materialStarts.Count);
            for (int i = 0; i < _materialStarts.Count; i++)
            {
                int start = _materialStarts[i].StartFace;
                int end = i + 1 < _materialStarts.Count ? _materialStarts[i + 1].StartFace : _faces.Count;
                mats.Add(Material(_materialStarts[i].Name, (end - start) * 3, _materialStarts[i].Alpha, _materialStarts[i].DrawMode));
            }

            return new PmxModel
            {
                Header = DefaultHeader(),
                Name = "SyntheticMulti",
                EnglishName = "SyntheticMulti",
                Comment = "",
                EnglishComment = "",
                Vertices = _vertices,
                Faces = _faces,
                Textures = [],
                Materials = mats,
                Bones = bones ?? [Bone("Root", Vector3.Zero, -1)],
                Morphs = [],
                DisplayFrames = [],
                RigidBodies = [],
                Joints = [],
                SoftBodies = [],
            };
        }
    }
}
