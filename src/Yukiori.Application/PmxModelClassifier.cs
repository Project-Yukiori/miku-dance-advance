// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics.CodeAnalysis;
using System.Security;
using Yukiori.Formats;

namespace Yukiori.Application;

/// <summary>High-level structural classification of a PMX model.</summary>
public enum PmxModelKind
{
    /// <summary>Humanoid character, articulated puppet, or rigged creature.</summary>
    Character = 0,

    /// <summary>Enclosed indoor architectural stage or vehicle interior.</summary>
    IndoorEnvironment = 1,

    /// <summary>Open-sky outdoor stage, courtyard, or ground environment.</summary>
    OutdoorEnvironment = 2,

    /// <summary>Standalone large-scale radial sky dome, sphere, or horizon cylinder without an interior stage.</summary>
    Skydome = 3,

    /// <summary>Compact object, wearable/physics accessory, flat floor effect, or fallback non-character/non-stage asset.</summary>
    Prop = 4,
}

/// <summary>Coarse confidence band derived from <see cref="PmxModelClassification.Confidence"/>.</summary>
public enum PmxModelConfidenceLevel
{
    /// <summary>Confidence strictly below <c>0.55</c>; user review strongly recommended.</summary>
    Low = 0,

    /// <summary>Confidence in <c>[0.55, 0.80)</c>; plausible classification with moderate ambiguity.</summary>
    Medium = 1,

    /// <summary>Confidence in <c>[0.80, 1.00]</c>; strong corroborating structural evidence.</summary>
    High = 2,
}

/// <summary>
/// Structured, locale-neutral evidence identifier emitted by <see cref="PmxModelClassifier"/>.
/// UI callers map each code to localized prose and format <see cref="PmxModelClassificationReason.Metric"/>
/// according to the unit documented on each member.
/// </summary>
public enum PmxModelEvidenceCode
{
    /// <summary>Canonical named humanoid skeleton slots matched. Metric: matched core slot count (integer count).</summary>
    CoreHumanoidSkeleton = 0,

    /// <summary>Articulated non-standard creature, puppet, or name-independent skeleton detected. Metric: articulated bone count (integer count).</summary>
    ArticulatedCreatureSkeleton = 1,

    /// <summary>Kinematic bones exhibit bilateral left/right symmetry across the medial plane. Metric: symmetry ratio in <c>[0, 1]</c>.</summary>
    BilateralBoneSymmetry = 2,

    /// <summary>Multi-link inverse-kinematics limb or appendage chains detected. Metric: multi-link IK chain count (integer count).</summary>
    LimbIkChains = 3,

    /// <summary>Panel 1/2/3 position morphs cluster spatially in the upper head region. Metric: active facial morph count (integer count).</summary>
    FacialMorphCluster = 4,

    /// <summary>Static collision rigid bodies distributed across distinct skeletal bones. Metric: distinct static-RB bone count (integer count).</summary>
    CharacterRigidBodyRig = 5,

    /// <summary>Model height and horizontal aspect fall within typical character proportions. Metric: vertical height in PMX units.</summary>
    HumanoidScaleProportion = 6,

    /// <summary>Curved spherical, hemispherical, or cylindrical radial shell detected. Metric: best radial coefficient of variation (lower is more concentric, unitless).</summary>
    RadialDomeGeometry = 10,

    /// <summary>Shell faces predominantly orient inward toward the dome center. Metric: inward-facing area ratio in <c>[0, 1]</c>.</summary>
    InwardFacingShell = 11,

    /// <summary>Large sky-scale bounding span without a walkable interior floor. Metric: maximum bounding-box span in PMX units.</summary>
    LargeScaleNoWalkableFloor = 12,

    /// <summary>Embedded outer skybox or distant horizon backdrop materials were excluded before enclosure probing. Metric: excluded material count (integer count).</summary>
    EmbeddedSkyboxExcluded = 13,

    /// <summary>Walkable floor surface detected near stage origin or inner core. Metric: estimated floor Y coordinate in PMX units.</summary>
    OriginFloorDetected = 20,

    /// <summary>Large walkable horizontal footprint characteristic of an architectural or outdoor stage. Metric: inner maximum horizontal span in PMX units.</summary>
    LargeWalkableStageFootprint = 21,

    /// <summary>High-elevation overhead rays hit a ceiling within architectural height bounds. Metric: ceiling hit ratio in <c>[0, 1]</c>.</summary>
    CeilingEnclosureHigh = 22,

    /// <summary>Upper hemisphere rays are predominantly occluded by surrounding structure. Metric: upper-hemisphere hit ratio in <c>[0, 1]</c>.</summary>
    UpperHemisphereEnclosed = 23,

    /// <summary>Horizontal wall rays are predominantly enclosed around the standing probe point. Metric: wall hit ratio in <c>[0, 1]</c>.</summary>
    SurroundingWallsEnclosed = 24,

    /// <summary>Upper hemisphere is predominantly open to the sky. Metric: open-sky ratio (<c>1 - UpperHemisphereHitRatio</c>) in <c>[0, 1]</c>.</summary>
    OpenSkyOverhead = 25,

    /// <summary>Space is partially enclosed (e.g., open-sided canopy, courtyard, or atrium). Metric: upper-hemisphere enclosure ratio in <c>[0, 1]</c>.</summary>
    SemiEnclosedSpace = 26,

    /// <summary>Compact object dimensions below typical navigable stage scale. Metric: maximum bounding-box span in PMX units.</summary>
    CompactObjectScale = 30,

    /// <summary>Low vertical height relative to horizontal spread (e.g., puddle, sheet, floor mat, or flat prop). Metric: vertical height in PMX units.</summary>
    LowVerticalProfile = 31,

    /// <summary>Mesh front faces predominantly orient outward as a solid exterior object. Metric: outward-facing area ratio in <c>[0, 1]</c>.</summary>
    OutwardClosedSurface = 32,

    /// <summary>No character or articulated creature skeleton detected. Metric: <see langword="null"/>.</summary>
    NoCharacterSkeleton = 33,

    /// <summary>Dynamic physics chains anchored to very few static mount bones without a character rig. Metric: dynamic rigid-body count (integer count).</summary>
    PhysicsChainAccessory = 34,

    /// <summary>Model contains no valid finite triangulated surface geometry. Metric: <see langword="null"/>.</summary>
    InsufficientGeometry = 35,
}

/// <summary>Single structured classification evidence entry with an optional finite numeric metric.</summary>
/// <param name="Code">Locale-neutral evidence code.</param>
/// <param name="Metric">Optional finite numeric metric whose unit and range are defined on <paramref name="Code"/>.</param>
public sealed record PmxModelClassificationReason(PmxModelEvidenceCode Code, float? Metric = null);

/// <summary>Deterministic, explainable classification result for a single PMX model.</summary>
/// <param name="Kind">Predicted structural category.</param>
/// <param name="SuggestedPurpose">Validated default <see cref="ModelPurpose"/> corresponding to <paramref name="Kind"/>.</param>
/// <param name="Confidence">Finite confidence score in <c>[0, 1]</c>.</param>
/// <param name="ConfidenceLevel">Coarse confidence band derived from <paramref name="Confidence"/>.</param>
/// <param name="Reasons">Ordered top 1–5 non-duplicate structured reasons supporting the prediction.</param>
/// <param name="EstimatedFloorY">Estimated walkable floor elevation in PMX units when environment BVH probing ran; otherwise <see langword="null"/>.</param>
/// <param name="UpperHemisphereHitRatio">Fraction of upper-hemisphere rays occluded in <c>[0, 1]</c> when environment BVH probing ran; otherwise <see langword="null"/>.</param>
/// <param name="CeilingHitRatio">Fraction of high-elevation ceiling rays occluded in <c>[0, 1]</c> when environment BVH probing ran; otherwise <see langword="null"/>.</param>
/// <param name="WallHitRatio">Fraction of horizontal wall rays occluded in <c>[0, 1]</c> when environment BVH probing ran; otherwise <see langword="null"/>.</param>
/// <param name="HasEmbeddedSkybox"><see langword="true"/> when outer skybox or distant backdrop materials were stripped prior to inner bounds and BVH evaluation.</param>
public sealed record PmxModelClassification(
    PmxModelKind Kind,
    ModelPurpose SuggestedPurpose,
    float Confidence,
    PmxModelConfidenceLevel ConfidenceLevel,
    IReadOnlyList<PmxModelClassificationReason> Reasons,
    float? EstimatedFloorY = null,
    float? UpperHemisphereHitRatio = null,
    float? CeilingHitRatio = null,
    float? WallHitRatio = null,
    bool HasEmbeddedSkybox = false);

/// <summary>
/// Deterministic, pure-CPU PMX model auto-classifier relying solely on geometry, topology,
/// skeleton, IK chains, morphs, rigid bodies, and material draw attributes.
/// Never inspects filenames, paths, or model titles.
/// </summary>
public static partial class PmxModelClassifier
{
    private const float HighConfidenceThreshold = 0.80f;
    private const float MediumConfidenceThreshold = 0.55f;

    /// <summary>Maps a classified <see cref="PmxModelKind"/> to a validated default <see cref="ModelPurpose"/>.</summary>
    public static ModelPurpose ToSuggestedPurpose(PmxModelKind kind)
    {
        ModelPurpose purpose = kind switch
        {
            PmxModelKind.Character => new ModelPurpose(ModelRole.Character),
            PmxModelKind.IndoorEnvironment => new ModelPurpose(ModelRole.Environment, EnvironmentIndoor: true),
            PmxModelKind.OutdoorEnvironment => new ModelPurpose(ModelRole.Environment, EnvironmentIndoor: false),
            PmxModelKind.Skydome => new ModelPurpose(ModelRole.Environment, EnvironmentIndoor: false),
            PmxModelKind.Prop => new ModelPurpose(ModelRole.Prop),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported PMX model kind."),
        };

        SceneModelShadingPolicy.ValidatePurpose("suggested-purpose", purpose.Role, purpose.EnvironmentIndoor, purpose.PhysicalStage);
        return purpose;
    }

    /// <summary>
    /// Classifies an in-memory <see cref="PmxModel"/> deterministically on the CPU.
    /// Tolerates malformed indices, non-finite coordinates, degenerate triangles, and cyclic bone graphs.
    /// </summary>
    public static PmxModelClassification Classify(PmxModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        GeometrySummary geometry = AnalyzeGeometry(model);
        SkeletonSummary skeleton = AnalyzeSkeleton(model, geometry);

        if (TryClassifyCharacter(skeleton, geometry, out PmxModelClassification? characterResult))
            return characterResult;

        if (geometry.ValidTriangleCount == 0)
        {
            return BuildResult(
                PmxModelKind.Prop,
                confidence: 0.20f,
                [
                    new PmxModelClassificationReason(PmxModelEvidenceCode.InsufficientGeometry),
                    new PmxModelClassificationReason(PmxModelEvidenceCode.NoCharacterSkeleton),
                ]);
        }

        if (TryClassifyStandaloneSkydome(skeleton, geometry, out PmxModelClassification? skydomeResult))
            return skydomeResult;

        if (TryClassifyEnvironment(model, skeleton, geometry, out PmxModelClassification? envResult))
            return envResult;

        return ClassifyProp(skeleton, geometry);
    }

    /// <summary>
    /// Reads and classifies a PMX file on the CPU without throwing on missing, unreadable,
    /// directory, invalid-path, or corrupt PMX inputs.
    /// </summary>
    public static bool TryClassifyFile(string? pmxPath, [NotNullWhen(true)] out PmxModelClassification? classification)
    {
        classification = null;
        if (string.IsNullOrWhiteSpace(pmxPath))
            return false;

        try
        {
            if (!File.Exists(pmxPath))
                return false;

            PmxModel model = PmxReader.Read(pmxPath);
            classification = Classify(model);
            return true;
        }
        catch (Exception ex) when (ex is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or ArgumentException
            or InvalidDataException
            or PmxFormatException
            or SecurityException)
        {
            classification = null;
            return false;
        }
    }

    private static bool TryClassifyCharacter(
        in SkeletonSummary skeleton,
        in GeometrySummary geometry,
        [NotNullWhen(true)] out PmxModelClassification? result)
    {
        result = null;

        // Guard against a vast stage accidentally carrying stray rig bones.
        bool clearlyHugeStageFloor = geometry.ValidTriangleCount > 0
            && geometry.MaxHorizontalSpan >= 160f
            && geometry.UpwardNearBottomFloorArea >= 4000f;
        if (clearlyHugeStageFloor && skeleton.CoreSlotCount < 10)
            return false;

        bool hasBalancedLimbPair = skeleton.ArmSlotCount >= 2 && skeleton.LegSlotCount >= 2;

        bool namedFullHumanoid = skeleton.CoreSlotCount >= 8
            && skeleton.AxialSlotCount >= 2
            && (skeleton.ArmSlotCount >= 4 || skeleton.LegSlotCount >= 4 || hasBalancedLimbPair);

        bool namedPartialHumanoidOrCreature = skeleton.CoreSlotCount >= 6
            && skeleton.AxialSlotCount >= 2
            && (skeleton.HasHeadSlot || skeleton.AxialSlotCount >= 3)
            && (skeleton.ArmSlotCount >= 4 || skeleton.LegSlotCount >= 4 || hasBalancedLimbPair);

        bool hasCharacterScale = geometry.ValidTriangleCount == 0
            || (geometry.SpanY >= 6.0f
                && geometry.SpanY <= 44.0f
                && geometry.MaxHorizontalSpan <= MathF.Max(geometry.SpanY * 2.6f, 24f)
                && geometry.UpwardNearBottomFloorArea < 400f);

        float referenceHeight = geometry.ValidTriangleCount > 0 ? geometry.SpanY : skeleton.BoneSpanY;
        bool hasBilateralSkeleton = skeleton.BilateralPairCount >= 4
            && skeleton.BilateralSymmetryRatio >= 0.40f
            && skeleton.BilateralVerticalSpan >= MathF.Max(1.5f, 0.30f * MathF.Max(referenceHeight, 4f));

        // Name-independent humanoid / creature fallback (e.g. mojibake or obfuscated Bone_0..N).
        bool obfuscatedHumanoid = !skeleton.IsPhysicsChainAccessory
            && skeleton.KinematicBoneCount >= 14
            && skeleton.MaxKinematicTreeDepth >= 5
            && referenceHeight >= 4.0f
            && hasBilateralSkeleton
            && (skeleton.MultiLinkIkCount >= 2
                || skeleton.DistinctStaticRigidBodyBones >= 8
                || (skeleton.HasUpperFacialCluster && skeleton.FacialMorphCount >= 4 && hasCharacterScale)
                || (skeleton.BilateralPairCount >= 8
                    && skeleton.MaxKinematicTreeDepth >= 6
                    && skeleton.BoneVerticalCoverage >= 0.60f
                    && hasCharacterScale));

        // Articulated non-humanoid creature: require kinematic rig structure or >= 3 deep IK appendages,
        // preventing dynamic-RB-dominated wing/cloak accessories with 1-2 fold IK chains from masquerading as creatures.
        bool articulatedCreature = !skeleton.IsPhysicsChainAccessory
            && (geometry.ValidTriangleCount == 0 || geometry.MaxHorizontalSpan < 90f)
            && referenceHeight >= 2.0f
            && ((skeleton.MultiLinkIkCount >= 2
                    && skeleton.TotalMultiLinkIkBones >= 4
                    && ((skeleton.KinematicBoneCount >= 12 && skeleton.MaxKinematicTreeDepth >= 5)
                        || (skeleton.MultiLinkIkCount >= 3 && skeleton.TotalMultiLinkIkBones >= 10 && skeleton.MaxTreeDepth >= 5)))
                || (skeleton.DistinctStaticRigidBodyBones >= 8
                    && skeleton.KinematicBoneCount >= 14
                    && skeleton.MaxKinematicTreeDepth >= 5));

        if (!namedFullHumanoid && !namedPartialHumanoidOrCreature && !obfuscatedHumanoid && !articulatedCreature)
            return false;

        var reasons = new List<PmxModelClassificationReason>(6);
        float confidence;

        if (namedFullHumanoid)
        {
            confidence = 0.72f;
            if (skeleton.CoreSlotCount >= 12) confidence += 0.10f;
            if (skeleton.EyeSlotCount >= 2) confidence += 0.03f;
            if (skeleton.MultiLinkIkCount >= 2) confidence += 0.06f;
            if (skeleton.HasUpperFacialCluster) confidence += 0.05f;
            if (skeleton.DistinctStaticRigidBodyBones >= 8) confidence += 0.05f;
            if (hasBilateralSkeleton) confidence += 0.03f;
            if (hasCharacterScale && geometry.ValidTriangleCount > 0) confidence += 0.03f;

            reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.CoreHumanoidSkeleton, skeleton.CoreSlotCount));
            if (skeleton.ArmSlotCount < 2 || skeleton.LegSlotCount < 2)
                reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.ArticulatedCreatureSkeleton, skeleton.TotalBoneCount));
            if (skeleton.MultiLinkIkCount >= 2)
                reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.LimbIkChains, skeleton.MultiLinkIkCount));
            if (skeleton.HasUpperFacialCluster)
                reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.FacialMorphCluster, skeleton.FacialMorphCount));
            if (skeleton.DistinctStaticRigidBodyBones >= 8)
                reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.CharacterRigidBodyRig, skeleton.DistinctStaticRigidBodyBones));
            if (hasBilateralSkeleton)
                reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.BilateralBoneSymmetry, skeleton.BilateralSymmetryRatio));
            if (hasCharacterScale && geometry.ValidTriangleCount > 0)
                reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.HumanoidScaleProportion, geometry.SpanY));
        }
        else if (namedPartialHumanoidOrCreature)
        {
            confidence = 0.66f;
            if (skeleton.MultiLinkIkCount >= 2) confidence += 0.10f;
            if (skeleton.DistinctStaticRigidBodyBones >= 8) confidence += 0.10f;
            if (skeleton.HasUpperFacialCluster) confidence += 0.06f;
            if (hasBilateralSkeleton) confidence += 0.06f;
            if (hasCharacterScale && geometry.ValidTriangleCount > 0) confidence += 0.04f;

            reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.CoreHumanoidSkeleton, skeleton.CoreSlotCount));
            reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.ArticulatedCreatureSkeleton, skeleton.TotalBoneCount));
            if (skeleton.MultiLinkIkCount >= 2)
                reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.LimbIkChains, skeleton.MultiLinkIkCount));
            if (skeleton.DistinctStaticRigidBodyBones >= 8)
                reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.CharacterRigidBodyRig, skeleton.DistinctStaticRigidBodyBones));
            if (hasBilateralSkeleton)
                reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.BilateralBoneSymmetry, skeleton.BilateralSymmetryRatio));
            if (skeleton.HasUpperFacialCluster)
                reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.FacialMorphCluster, skeleton.FacialMorphCount));
            if (hasCharacterScale && geometry.ValidTriangleCount > 0)
                reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.HumanoidScaleProportion, geometry.SpanY));
        }
        else if (obfuscatedHumanoid)
        {
            confidence = 0.62f;
            if (skeleton.MultiLinkIkCount >= 2) confidence += 0.12f;
            if (skeleton.DistinctStaticRigidBodyBones >= 8) confidence += 0.10f;
            if (skeleton.HasUpperFacialCluster) confidence += 0.10f;
            if (skeleton.BilateralSymmetryRatio >= 0.60f) confidence += 0.05f;
            if (hasCharacterScale && geometry.ValidTriangleCount > 0) confidence += 0.04f;

            reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.BilateralBoneSymmetry, skeleton.BilateralSymmetryRatio));
            if (skeleton.MultiLinkIkCount >= 2)
                reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.LimbIkChains, skeleton.MultiLinkIkCount));
            if (skeleton.HasUpperFacialCluster)
                reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.FacialMorphCluster, skeleton.FacialMorphCount));
            if (skeleton.DistinctStaticRigidBodyBones >= 8)
                reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.CharacterRigidBodyRig, skeleton.DistinctStaticRigidBodyBones));
            reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.ArticulatedCreatureSkeleton, skeleton.KinematicBoneCount));
            if (hasCharacterScale && geometry.ValidTriangleCount > 0)
                reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.HumanoidScaleProportion, geometry.SpanY));
        }
        else
        {
            confidence = 0.64f;
            if (skeleton.MultiLinkIkCount >= 2) confidence += 0.10f;
            if (skeleton.TotalMultiLinkIkBones >= 8) confidence += 0.06f;
            if (skeleton.DistinctStaticRigidBodyBones >= 8) confidence += 0.10f;
            if (hasBilateralSkeleton) confidence += 0.06f;
            if (skeleton.HasUpperFacialCluster) confidence += 0.05f;
            if (hasCharacterScale && geometry.ValidTriangleCount > 0) confidence += 0.03f;

            reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.ArticulatedCreatureSkeleton, skeleton.TotalBoneCount));
            if (skeleton.MultiLinkIkCount >= 2)
                reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.LimbIkChains, skeleton.MultiLinkIkCount));
            if (skeleton.DistinctStaticRigidBodyBones >= 8)
                reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.CharacterRigidBodyRig, skeleton.DistinctStaticRigidBodyBones));
            if (hasBilateralSkeleton)
                reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.BilateralBoneSymmetry, skeleton.BilateralSymmetryRatio));
            if (hasCharacterScale && geometry.ValidTriangleCount > 0)
                reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.HumanoidScaleProportion, geometry.SpanY));
        }

        if (geometry.ValidTriangleCount == 0)
            confidence = MathF.Min(confidence, 0.72f);

        result = BuildResult(PmxModelKind.Character, MathF.Min(confidence, 0.99f), FinalizeReasons(reasons));
        return true;
    }

    private static bool TryClassifyStandaloneSkydome(
        in SkeletonSummary skeleton,
        in GeometrySummary geometry,
        [NotNullWhen(true)] out PmxModelClassification? result)
    {
        result = null;

        if (skeleton.TotalBoneCount > 12 || skeleton.MultiLinkIkCount > 0 || skeleton.DistinctStaticRigidBodyBones > 1)
            return false;

        if (!geometry.IsStandaloneSkydome)
            return false;

        float confidence = 0.80f;
        if (geometry.WholeModelRadialCv <= 0.10f) confidence += 0.08f;
        if (geometry.WholeModelDomeInwardRatio >= 0.80f) confidence += 0.08f;
        else if (geometry.WholeModelBothFacesRatio >= 0.80f && geometry.WholeModelRadialCv <= 0.12f) confidence += 0.04f;
        if (geometry.MaxSpan >= 400f) confidence += 0.03f;

        var reasons = new List<PmxModelClassificationReason>(4)
        {
            new(PmxModelEvidenceCode.RadialDomeGeometry, geometry.WholeModelRadialCv),
        };
        if (geometry.WholeModelDomeInwardRatio >= 0.55f)
            reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.InwardFacingShell, geometry.WholeModelDomeInwardRatio));
        reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.LargeScaleNoWalkableFloor, geometry.MaxSpan));
        reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.NoCharacterSkeleton));

        result = BuildResult(PmxModelKind.Skydome, MathF.Min(confidence, 0.99f), FinalizeReasons(reasons));
        return true;
    }

    private static bool TryClassifyEnvironment(
        PmxModel model,
        in SkeletonSummary skeleton,
        in GeometrySummary geometry,
        [NotNullWhen(true)] out PmxModelClassification? result)
    {
        result = null;

        float innerMaxHoriz = geometry.InnerMaxHorizontalSpan;
        float innerMinHoriz = geometry.InnerMinHorizontalSpan;
        float innerHeight = geometry.InnerSpanY;

        // Compact objects cannot be environments.
        if (innerMaxHoriz < 32f || innerMinHoriz < 12f)
            return false;

        // Wide flat surfaces (puddles, sheets, mousetraps) must NOT become stages unless genuinely vast outdoor ground.
        bool isVastFlatGround = innerHeight < 18f
            && innerMaxHoriz >= 120f
            && innerMinHoriz >= 80f
            && geometry.InnerUpwardNearBottomFloorArea >= 4000f;

        bool is3DStageCandidate = innerHeight >= 18f
            && innerMaxHoriz >= 35f
            && innerMinHoriz >= 12f;

        if (!isVastFlatGround && !is3DStageCandidate)
            return false;

        // Build compact preorder BVH over valid opaque non-skybox triangles and probe enclosure.
        EnclosureProbeResult probe = ProbeEnclosure(model, geometry);
        if (!probe.HasFloor)
            return false;

        float floorY = probe.EstimatedFloorY;
        float upRatio = probe.UpperHemisphereHitRatio;
        float ceilRatio = probe.CeilingHitRatio;
        float wallRatio = probe.WallHitRatio;
        float openSkyRatio = Math.Clamp(1f - upRatio, 0f, 1f);

        // Reject solid outward-facing BothFaces 3D props (e.g. boulders, crates, buses) where interior rays
        // only hit the backsides of outward-wound exterior shells.
        bool solidOutwardPropShell = (geometry.InnerOutwardAreaRatio >= 0.82f
                && probe.FloorWasBackface
                && probe.BackfaceHitRatio >= 0.80f
                && innerMaxHoriz < 150f)
            || (geometry.InnerOutwardAreaRatio >= 0.90f
                && probe.BackfaceHitRatio >= 0.85f
                && innerMaxHoriz < 200f);
        if (solidOutwardPropShell)
            return false;

        // Reject compact outward-facing closed props where the probe landed on the exterior top roof.
        bool floorNearRoof = innerHeight >= 18f
            && floorY > geometry.InnerMin.Y + MathF.Max(15f, innerHeight * 0.65f)
            && upRatio < 0.20f
            && wallRatio < 0.20f;
        if (floorNearRoof && geometry.InnerOutwardAreaRatio >= 0.70f && innerMaxHoriz < 90f)
            return false;

        // 1. Clear Enclosed Indoor Environment (evaluated BEFORE isVastFlatGround so wide low-ceiling bunkers classify indoor).
        bool strongIndoor = (ceilRatio >= 0.58f && upRatio >= 0.68f)
            || (ceilRatio >= 0.72f && wallRatio >= 0.50f && upRatio >= 0.55f);

        if (strongIndoor)
        {
            float conf = 0.76f;
            if (ceilRatio >= 0.75f) conf += 0.08f;
            if (upRatio >= 0.80f) conf += 0.06f;
            if (wallRatio >= 0.65f) conf += 0.05f;
            if (innerMaxHoriz >= 80f) conf += 0.02f;
            if (geometry.HasEmbeddedSkybox) conf += 0.01f;

            var reasons = new List<PmxModelClassificationReason>(5);
            if (ceilRatio >= 0.58f)
                reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.CeilingEnclosureHigh, ceilRatio));
            if (upRatio >= 0.68f)
                reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.UpperHemisphereEnclosed, upRatio));
            if (wallRatio >= 0.55f)
                reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.SurroundingWallsEnclosed, wallRatio));
            reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.OriginFloorDetected, floorY));
            if (geometry.HasEmbeddedSkybox)
                reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.EmbeddedSkyboxExcluded, geometry.ExcludedSkyboxMaterialCount));
            else
                reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.LargeWalkableStageFootprint, innerMaxHoriz));

            result = BuildResult(
                PmxModelKind.IndoorEnvironment,
                MathF.Min(conf, 0.98f),
                FinalizeReasons(reasons),
                estimatedFloorY: floorY,
                upperHemisphereHitRatio: upRatio,
                ceilingHitRatio: ceilRatio,
                wallHitRatio: wallRatio,
                hasEmbeddedSkybox: geometry.HasEmbeddedSkybox);
            return true;
        }

        // 2. Vast flat outdoor ground (open field / desert / plaza plane) when sky overhead is genuinely open.
        if (isVastFlatGround && upRatio <= 0.50f && ceilRatio <= 0.50f)
        {
            float conf = upRatio <= 0.25f ? 0.90f : 0.72f;
            var reasons = new List<PmxModelClassificationReason>(5)
            {
                new(PmxModelEvidenceCode.LargeWalkableStageFootprint, innerMaxHoriz),
                new(PmxModelEvidenceCode.OriginFloorDetected, floorY),
                upRatio <= 0.30f
                    ? new(PmxModelEvidenceCode.OpenSkyOverhead, openSkyRatio)
                    : new(PmxModelEvidenceCode.SemiEnclosedSpace, upRatio),
            };
            if (geometry.HasEmbeddedSkybox)
                reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.EmbeddedSkyboxExcluded, geometry.ExcludedSkyboxMaterialCount));

            result = BuildResult(
                PmxModelKind.OutdoorEnvironment,
                conf,
                FinalizeReasons(reasons),
                estimatedFloorY: floorY,
                upperHemisphereHitRatio: upRatio,
                ceilingHitRatio: ceilRatio,
                wallHitRatio: wallRatio,
                hasEmbeddedSkybox: geometry.HasEmbeddedSkybox);
            return true;
        }

        // Verify navigable stage footprint before classifying as Outdoor or Semi-Enclosed.
        bool hasStageFootprint = (innerMaxHoriz >= 55f && geometry.InnerUpwardNearBottomFloorArea >= 600f)
            || geometry.InnerUpwardNearBottomFloorArea >= 1200f
            || (innerMaxHoriz >= 70f && !floorNearRoof && geometry.InnerOutwardAreaRatio < 0.72f);

        if (!hasStageFootprint)
            return false;

        // 3. Clear Open-Sky Outdoor Environment.
        if (upRatio <= 0.30f && ceilRatio <= 0.25f)
        {
            float conf = 0.76f;
            if (upRatio <= 0.18f) conf += 0.08f;
            if (ceilRatio <= 0.10f) conf += 0.05f;
            if (innerMaxHoriz >= 90f || geometry.InnerUpwardNearBottomFloorArea >= 2500f) conf += 0.05f;

            var reasons = new List<PmxModelClassificationReason>(5)
            {
                new(PmxModelEvidenceCode.OpenSkyOverhead, openSkyRatio),
                new(PmxModelEvidenceCode.LargeWalkableStageFootprint, innerMaxHoriz),
                new(PmxModelEvidenceCode.OriginFloorDetected, floorY),
            };
            if (geometry.HasEmbeddedSkybox)
                reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.EmbeddedSkyboxExcluded, geometry.ExcludedSkyboxMaterialCount));

            result = BuildResult(
                PmxModelKind.OutdoorEnvironment,
                MathF.Min(conf, 0.95f),
                FinalizeReasons(reasons),
                estimatedFloorY: floorY,
                upperHemisphereHitRatio: upRatio,
                ceilingHitRatio: ceilRatio,
                wallHitRatio: wallRatio,
                hasEmbeddedSkybox: geometry.HasEmbeddedSkybox);
            return true;
        }

        // 4. Semi-Enclosed Space (open-sided pavilion, atrium, courtyard, stadium, street canyon).
        // Require genuine overhead ceiling coverage before labeling IndoorEnvironment so open-sky courtyards,
        // stadiums, and street canyons classify cleanly as OutdoorEnvironment.
        PmxModelKind semiKind = (ceilRatio >= 0.55f || (upRatio >= 0.55f && ceilRatio >= 0.38f))
            ? PmxModelKind.IndoorEnvironment
            : PmxModelKind.OutdoorEnvironment;

        float marginFromCenter = MathF.Abs(upRatio - 0.50f);
        float semiConfidence = Math.Clamp(0.56f + marginFromCenter * 0.55f, 0.50f, 0.74f);

        var semiReasons = new List<PmxModelClassificationReason>(5)
        {
            new(PmxModelEvidenceCode.SemiEnclosedSpace, upRatio),
            new(PmxModelEvidenceCode.OriginFloorDetected, floorY),
            new(PmxModelEvidenceCode.LargeWalkableStageFootprint, innerMaxHoriz),
        };
        if (ceilRatio >= 0.58f)
            semiReasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.CeilingEnclosureHigh, ceilRatio));
        if (wallRatio >= 0.55f)
            semiReasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.SurroundingWallsEnclosed, wallRatio));
        if (geometry.HasEmbeddedSkybox)
            semiReasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.EmbeddedSkyboxExcluded, geometry.ExcludedSkyboxMaterialCount));

        result = BuildResult(
            semiKind,
            semiConfidence,
            FinalizeReasons(semiReasons),
            estimatedFloorY: floorY,
            upperHemisphereHitRatio: upRatio,
            ceilingHitRatio: ceilRatio,
            wallHitRatio: wallRatio,
            hasEmbeddedSkybox: geometry.HasEmbeddedSkybox);
        return true;
    }

    private static PmxModelClassification ClassifyProp(in SkeletonSummary skeleton, in GeometrySummary geometry)
    {
        var reasons = new List<PmxModelClassificationReason>(5);
        float confidence = 0.76f;

        if (skeleton.IsPhysicsChainAccessory)
        {
            reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.PhysicsChainAccessory, skeleton.DynamicRigidBodyCount));
            confidence += 0.14f;
        }

        bool lowVerticalProfile = geometry.SpanY < 18f
            && (geometry.MaxHorizontalSpan >= 18f || (geometry.MaxHorizontalSpan > 1f && geometry.SpanY / geometry.MaxHorizontalSpan < 0.25f));

        if (lowVerticalProfile)
        {
            reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.LowVerticalProfile, geometry.SpanY));
            confidence += 0.06f;
        }

        if (geometry.MaxSpan < 35f)
        {
            reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.CompactObjectScale, geometry.MaxSpan));
            confidence += 0.08f;
        }

        if (geometry.WholeModelOutwardRatio >= 0.65f)
        {
            reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.OutwardClosedSurface, geometry.WholeModelOutwardRatio));
            confidence += 0.05f;
        }

        reasons.Add(new PmxModelClassificationReason(PmxModelEvidenceCode.NoCharacterSkeleton));

        // Mildly lower confidence for ambiguous medium-large objects without strong prop cues.
        if (geometry.MaxSpan >= 45f && !lowVerticalProfile && !skeleton.IsPhysicsChainAccessory && geometry.WholeModelOutwardRatio < 0.65f)
            confidence = MathF.Min(confidence, 0.68f);

        return BuildResult(PmxModelKind.Prop, Math.Clamp(confidence, 0.50f, 0.96f), FinalizeReasons(reasons));
    }

    private static PmxModelClassification BuildResult(
        PmxModelKind kind,
        float confidence,
        IReadOnlyList<PmxModelClassificationReason> reasons,
        float? estimatedFloorY = null,
        float? upperHemisphereHitRatio = null,
        float? ceilingHitRatio = null,
        float? wallHitRatio = null,
        bool hasEmbeddedSkybox = false)
    {
        float safeConfidence = float.IsFinite(confidence) ? Math.Clamp(confidence, 0f, 1f) : 0f;
        PmxModelConfidenceLevel level = safeConfidence switch
        {
            >= HighConfidenceThreshold => PmxModelConfidenceLevel.High,
            >= MediumConfidenceThreshold => PmxModelConfidenceLevel.Medium,
            _ => PmxModelConfidenceLevel.Low,
        };

        return new PmxModelClassification(
            kind,
            ToSuggestedPurpose(kind),
            safeConfidence,
            level,
            reasons,
            SanitizeMetric(estimatedFloorY),
            SanitizeMetric(upperHemisphereHitRatio),
            SanitizeMetric(ceilingHitRatio),
            SanitizeMetric(wallHitRatio),
            hasEmbeddedSkybox);
    }

    private static IReadOnlyList<PmxModelClassificationReason> FinalizeReasons(List<PmxModelClassificationReason> raw)
    {
        var output = new List<PmxModelClassificationReason>(Math.Min(raw.Count, 5));
        var seen = new HashSet<PmxModelEvidenceCode>();
        foreach (var reason in raw)
        {
            if (output.Count >= 5)
                break;
            if (!seen.Add(reason.Code))
                continue;
            output.Add(new PmxModelClassificationReason(reason.Code, SanitizeMetric(reason.Metric)));
        }

        return output.AsReadOnly();
    }

    private static float? SanitizeMetric(float? value) =>
        value is { } v && float.IsFinite(v) ? v : null;
}
