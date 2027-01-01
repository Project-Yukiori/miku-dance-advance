// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Text;
using Yukiori.Formats;
using Yukiori.Formats.Interchange;

namespace Yukiori.Application;

public static partial class PmxModelClassifier
{
    private static readonly string[] RigPrefixes =
    [
        "mixamorig_", "valvebiped_", "j_bip_c_", "j_bip_", "j_adj_",
        "bip001_", "bip002_", "bip01_", "bip02_", "bip_",
        "armature_", "def_", "skn_", "org_", "mch_", "bone_", "cc_base_",
    ];

    [Flags]
    private enum AnatomicalSlots : uint
    {
        None = 0,
        Pelvis = 1u << 0,
        Torso = 1u << 1,
        Neck = 1u << 2,
        Head = 1u << 3,

        LeftUpperArm = 1u << 4,
        LeftLowerArm = 1u << 5,
        LeftHand = 1u << 6,

        RightUpperArm = 1u << 7,
        RightLowerArm = 1u << 8,
        RightHand = 1u << 9,

        LeftUpperLeg = 1u << 10,
        LeftLowerLeg = 1u << 11,
        LeftFoot = 1u << 12,

        RightUpperLeg = 1u << 13,
        RightLowerLeg = 1u << 14,
        RightFoot = 1u << 15,

        LeftEye = 1u << 16,
        RightEye = 1u << 17,

        AxialMask = Pelvis | Torso | Neck | Head,
        ArmMask = LeftUpperArm | LeftLowerArm | LeftHand | RightUpperArm | RightLowerArm | RightHand,
        LegMask = LeftUpperLeg | LeftLowerLeg | LeftFoot | RightUpperLeg | RightLowerLeg | RightFoot,
        CoreMask = AxialMask | ArmMask | LegMask,
        EyeMask = LeftEye | RightEye,
    }

    private readonly record struct SkeletonSummary(
        int TotalBoneCount,
        int KinematicBoneCount,
        int CoreSlotCount,
        int AxialSlotCount,
        int ArmSlotCount,
        int LegSlotCount,
        int EyeSlotCount,
        bool HasHeadSlot,
        int MaxTreeDepth,
        int MaxKinematicTreeDepth,
        float BoneSpanY,
        float BoneVerticalCoverage,
        int BilateralPairCount,
        float BilateralSymmetryRatio,
        float BilateralVerticalSpan,
        int ValidIkCount,
        int MultiLinkIkCount,
        int TotalMultiLinkIkBones,
        int StaticRigidBodyCount,
        int DistinctStaticRigidBodyBones,
        int DynamicRigidBodyCount,
        int JointCount,
        bool IsPhysicsChainAccessory,
        int FacialMorphCount,
        bool HasUpperFacialCluster);

    private static SkeletonSummary AnalyzeSkeleton(PmxModel model, in GeometrySummary geometry)
    {
        IReadOnlyList<PmxBone> bones = model.Bones ?? [];
        IReadOnlyList<PmxRigidBody> rigidBodies = model.RigidBodies ?? [];
        IReadOnlyList<PmxJoint> joints = model.Joints ?? [];
        IReadOnlyList<PmxMorph> morphs = model.Morphs ?? [];
        IReadOnlyList<PmxVertex> vertices = model.Vertices ?? [];

        int boneCount = bones.Count;

        // 1. Rigid body summary & dynamic bone set.
        int staticRbCount = 0;
        int dynamicRbCount = 0;
        var staticRbBoneSet = new HashSet<int>();
        bool[] isDynamicBone = boneCount > 0 ? new bool[boneCount] : [];

        for (int i = 0; i < rigidBodies.Count; i++)
        {
            PmxRigidBody? rb = rigidBodies[i];
            if (rb is null) continue;
            if (rb.Operation == PmxRigidBodyOperation.Static)
            {
                staticRbCount++;
                if ((uint)rb.BoneIndex < (uint)boneCount)
                    staticRbBoneSet.Add(rb.BoneIndex);
            }
            else
            {
                dynamicRbCount++;
                if ((uint)rb.BoneIndex < (uint)boneCount)
                    isDynamicBone[rb.BoneIndex] = true;
            }
        }

        int distinctStaticRbBones = staticRbBoneSet.Count;

        // 2. Canonical anatomical slots & IK chains.
        AnatomicalSlots matchedSlots = AnatomicalSlots.None;
        int validIkCount = 0;
        int multiLinkIkCount = 0;
        int totalMultiLinkIkBones = 0;

        float boneMinY = float.PositiveInfinity;
        float boneMaxY = float.NegativeInfinity;
        var finiteBonePositions = new List<(int Index, Vector3 Pos, bool Kinematic)>(boneCount);

        // 3. Cycle-safe parent tree depth and dynamic-ancestor propagation.
        int[] depthAll = boneCount > 0 ? new int[boneCount] : [];
        byte[] visitState = boneCount > 0 ? new byte[boneCount] : [];
        bool[] hasDynamicAncestor = boneCount > 0 ? new bool[boneCount] : [];

        for (int i = 0; i < boneCount; i++)
        {
            if (visitState[i] == 0)
                ComputeBoneTreeState(bones, isDynamicBone, depthAll, hasDynamicAncestor, visitState, i);
        }

        int maxTreeDepth = 0;
        int maxKinematicTreeDepth = 0;
        int kinematicBoneCount = 0;

        for (int i = 0; i < boneCount; i++)
        {
            PmxBone? bone = bones[i];
            if (bone is null) continue;

            if (depthAll[i] > maxTreeDepth)
                maxTreeDepth = depthAll[i];

            bool kinematic = !hasDynamicAncestor[i];
            if (kinematic)
            {
                kinematicBoneCount++;
                if (depthAll[i] > maxKinematicTreeDepth)
                    maxKinematicTreeDepth = depthAll[i];
            }

            if (IsFinite(bone.Position))
            {
                if (bone.Position.Y < boneMinY) boneMinY = bone.Position.Y;
                if (bone.Position.Y > boneMaxY) boneMaxY = bone.Position.Y;
                finiteBonePositions.Add((i, bone.Position, kinematic));
            }

            matchedSlots |= ClassifyBoneSlot(bone.Name);
            matchedSlots |= ClassifyBoneSlot(bone.EnglishName);

            if ((bone.Flags & PmxBoneFlags.Ik) != 0
                && (uint)bone.IkTargetBoneIndex < (uint)boneCount
                && bone.IkLinks is { Count: > 0 })
            {
                var uniqueLinks = new HashSet<int>();
                for (int li = 0; li < bone.IkLinks.Count; li++)
                {
                    int linkIdx = bone.IkLinks[li].BoneIndex;
                    if ((uint)linkIdx < (uint)boneCount && linkIdx != i)
                        uniqueLinks.Add(linkIdx);
                }

                if (uniqueLinks.Count > 0)
                {
                    validIkCount++;
                    if (uniqueLinks.Count >= 2)
                    {
                        multiLinkIkCount++;
                        totalMultiLinkIkBones += uniqueLinks.Count;
                    }
                }
            }
        }

        float boneSpanY = float.IsFinite(boneMinY) && float.IsFinite(boneMaxY) && boneMaxY >= boneMinY
            ? SafeSpan(boneMaxY, boneMinY)
            : 0f;

        float boneVerticalCoverage = geometry.ValidTriangleCount > 0 && geometry.SpanY > 1e-4f
            ? Math.Clamp(boneSpanY / geometry.SpanY, 0f, 1.5f)
            : (boneSpanY > 1f ? 1f : 0f);

        // 4. Bilateral X-mirror symmetry over kinematic bones (falling back to all finite bones if no dynamic RBs).
        ComputeBilateralSymmetry(
            finiteBonePositions,
            dynamicRbCount > 0,
            geometry,
            out int bilateralPairCount,
            out float bilateralSymmetryRatio,
            out float bilateralVerticalSpan);

        // 5. Upper-head facial morph clustering.
        AnalyzeFacialMorphs(morphs, vertices, geometry, out int facialMorphCount, out bool hasUpperFacialCluster);

        int coreSlotCount = BitOperations.PopCount((uint)(matchedSlots & AnatomicalSlots.CoreMask));
        int axialSlotCount = BitOperations.PopCount((uint)(matchedSlots & AnatomicalSlots.AxialMask));
        int armSlotCount = BitOperations.PopCount((uint)(matchedSlots & AnatomicalSlots.ArmMask));
        int legSlotCount = BitOperations.PopCount((uint)(matchedSlots & AnatomicalSlots.LegMask));
        int eyeSlotCount = BitOperations.PopCount((uint)(matchedSlots & AnatomicalSlots.EyeMask));
        bool hasHeadSlot = (matchedSlots & AnatomicalSlots.Head) != 0;

        bool hasNamedHumanoidCore = coreSlotCount >= 6
            && axialSlotCount >= 2
            && (armSlotCount >= 4 || legSlotCount >= 4 || (armSlotCount >= 2 && legSlotCount >= 2));

        // Catch both zero-IK dangling chains and dynamic-RB-dominated wing/ribbon/cloak accessories
        // (Dynamic or DynamicAndBoneMerge) atop <= 2 static mount bones even with 1-2 pose/fold multi-link IK chains.
        bool isPhysicsChainAccessory = !hasNamedHumanoidCore
            && distinctStaticRbBones <= 2
            && ((dynamicRbCount >= 8 && multiLinkIkCount == 0)
                || (multiLinkIkCount <= 2
                    && ((dynamicRbCount >= 24
                            && dynamicRbCount >= kinematicBoneCount * 3
                            && totalMultiLinkIkBones * 3 <= dynamicRbCount)
                        || (dynamicRbCount >= 12
                            && kinematicBoneCount <= 12
                            && totalMultiLinkIkBones * 2 <= dynamicRbCount))));

        return new SkeletonSummary(
            TotalBoneCount: boneCount,
            KinematicBoneCount: kinematicBoneCount,
            CoreSlotCount: coreSlotCount,
            AxialSlotCount: axialSlotCount,
            ArmSlotCount: armSlotCount,
            LegSlotCount: legSlotCount,
            EyeSlotCount: eyeSlotCount,
            HasHeadSlot: hasHeadSlot,
            MaxTreeDepth: maxTreeDepth,
            MaxKinematicTreeDepth: maxKinematicTreeDepth,
            BoneSpanY: boneSpanY,
            BoneVerticalCoverage: boneVerticalCoverage,
            BilateralPairCount: bilateralPairCount,
            BilateralSymmetryRatio: bilateralSymmetryRatio,
            BilateralVerticalSpan: bilateralVerticalSpan,
            ValidIkCount: validIkCount,
            MultiLinkIkCount: multiLinkIkCount,
            TotalMultiLinkIkBones: totalMultiLinkIkBones,
            StaticRigidBodyCount: staticRbCount,
            DistinctStaticRigidBodyBones: distinctStaticRbBones,
            DynamicRigidBodyCount: dynamicRbCount,
            JointCount: joints.Count,
            IsPhysicsChainAccessory: isPhysicsChainAccessory,
            FacialMorphCount: facialMorphCount,
            HasUpperFacialCluster: hasUpperFacialCluster);
    }

    private static void ComputeBoneTreeState(
        IReadOnlyList<PmxBone> bones,
        bool[] isDynamicBone,
        int[] depthAll,
        bool[] hasDynamicAncestor,
        byte[] visitState,
        int startIndex)
    {
        var path = new List<int>(16);
        int cur = startIndex;
        int baseDepth = 0;
        bool baseDynamic = false;

        while ((uint)cur < (uint)bones.Count)
        {
            if (visitState[cur] == 2)
            {
                baseDepth = depthAll[cur];
                baseDynamic = hasDynamicAncestor[cur];
                break;
            }

            if (visitState[cur] == 1)
            {
                baseDepth = 0;
                baseDynamic = false;
                break;
            }

            visitState[cur] = 1;
            path.Add(cur);

            PmxBone? bone = bones[cur];
            if (bone is null)
                break;

            int parent = bone.ParentIndex;
            if ((uint)parent >= (uint)bones.Count || parent == cur)
                break;

            cur = parent;
        }

        int d = baseDepth;
        bool dyn = baseDynamic;
        for (int i = path.Count - 1; i >= 0; i--)
        {
            int idx = path[i];
            d++;
            dyn |= isDynamicBone[idx];
            depthAll[idx] = d;
            hasDynamicAncestor[idx] = dyn;
            visitState[idx] = 2;
        }
    }

    private static void ComputeBilateralSymmetry(
        List<(int Index, Vector3 Pos, bool Kinematic)> finiteBones,
        bool preferKinematicOnly,
        in GeometrySummary geometry,
        out int pairCount,
        out float symmetryRatio,
        out float pairVerticalSpan)
    {
        pairCount = 0;
        symmetryRatio = 0f;
        pairVerticalSpan = 0f;

        if (finiteBones.Count < 4)
            return;

        var candidates = new List<Vector3>(finiteBones.Count);
        for (int i = 0; i < finiteBones.Count; i++)
        {
            if (!preferKinematicOnly || finiteBones[i].Kinematic)
                candidates.Add(finiteBones[i].Pos);
        }

        if (candidates.Count < 4)
            return;

        // Perform all scale, tolerance, and mirror-distance arithmetic in double so extreme
        // float coordinates (e.g. 1e25f) never overflow symTolSq/DistanceSquared to +Infinity.
        var xs = new double[candidates.Count];
        double minX = double.PositiveInfinity, maxX = double.NegativeInfinity;
        double minY = double.PositiveInfinity, maxY = double.NegativeInfinity;
        double minZ = double.PositiveInfinity, maxZ = double.NegativeInfinity;
        for (int i = 0; i < candidates.Count; i++)
        {
            Vector3 p = candidates[i];
            double px = p.X, py = p.Y, pz = p.Z;
            xs[i] = px;
            if (px < minX) minX = px;
            if (px > maxX) maxX = px;
            if (py < minY) minY = py;
            if (py > maxY) maxY = py;
            if (pz < minZ) minZ = pz;
            if (pz > maxZ) maxZ = pz;
        }

        Array.Sort(xs);
        double medianX = xs[xs.Length / 2];
        double boneSpan = Math.Max(maxX - minX, Math.Max(maxY - minY, maxZ - minZ));
        double refScale = Math.Max(boneSpan, geometry.ValidTriangleCount > 0 ? geometry.MaxSpan : 1.0);
        if (!double.IsFinite(boneSpan) || !double.IsFinite(refScale) || refScale < 1e-4)
            return;

        double medialX = Math.Abs(medianX) <= Math.Max(0.25, 0.03 * refScale) ? 0.0 : medianX;
        double medialEps = Math.Max(0.05, 0.015 * boneSpan);
        double symTol = Math.Max(0.25, 0.045 * Math.Max(boneSpan, 1.0));
        double symTolSq = symTol * symTol;
        if (!double.IsFinite(symTolSq))
            return;

        var posSide = new List<Vector3>();
        var negSide = new List<Vector3>();
        for (int i = 0; i < candidates.Count; i++)
        {
            Vector3 p = candidates[i];
            double dx = (double)p.X - medialX;
            if (dx > medialEps) posSide.Add(p);
            else if (dx < -medialEps) negSide.Add(p);
        }

        int offCenterCount = posSide.Count + negSide.Count;
        if (posSide.Count == 0 || negSide.Count == 0 || offCenterCount < 4)
            return;

        bool[] negUsed = new bool[negSide.Count];
        double matchedMinY = double.PositiveInfinity;
        double matchedMaxY = double.NegativeInfinity;

        for (int i = 0; i < posSide.Count; i++)
        {
            Vector3 p = posSide[i];
            double mx = 2.0 * medialX - p.X;
            double my = p.Y;
            double mz = p.Z;
            int bestJ = -1;
            double bestDistSq = symTolSq;

            for (int j = 0; j < negSide.Count; j++)
            {
                if (negUsed[j]) continue;
                Vector3 q = negSide[j];
                double dx = mx - q.X;
                double dy = my - q.Y;
                double dz = mz - q.Z;
                double dSq = dx * dx + dy * dy + dz * dz;
                if (double.IsFinite(dSq) && dSq <= bestDistSq)
                {
                    bestDistSq = dSq;
                    bestJ = j;
                }
            }

            if (bestJ >= 0)
            {
                negUsed[bestJ] = true;
                pairCount++;
                double avgY = 0.5 * ((double)p.Y + negSide[bestJ].Y);
                if (avgY < matchedMinY) matchedMinY = avgY;
                if (avgY > matchedMaxY) matchedMaxY = avgY;
            }
        }

        symmetryRatio = Math.Clamp((2f * pairCount) / offCenterCount, 0f, 1f);
        if (pairCount >= 2 && double.IsFinite(matchedMinY) && double.IsFinite(matchedMaxY))
        {
            double span = matchedMaxY - matchedMinY;
            pairVerticalSpan = double.IsFinite(span) && span > 0.0
                ? (float)Math.Min(span, float.MaxValue)
                : 0f;
        }
    }

    private static void AnalyzeFacialMorphs(
        IReadOnlyList<PmxMorph> morphs,
        IReadOnlyList<PmxVertex> vertices,
        in GeometrySummary geometry,
        out int facialMorphCount,
        out bool hasUpperFacialCluster)
    {
        facialMorphCount = 0;
        hasUpperFacialCluster = false;

        if (morphs.Count == 0 || vertices.Count == 0)
            return;

        double morphMinY = double.PositiveInfinity;
        double morphMaxY = double.NegativeInfinity;
        double sumY = 0.0;
        int offsetVertCount = 0;

        for (int i = 0; i < morphs.Count; i++)
        {
            PmxMorph? morph = morphs[i];
            if (morph is null || morph.Type != PmxMorphType.Position || morph.ControlPanel is not (1 or 2 or 3))
                continue;
            if (morph.PositionOffsets is null || morph.PositionOffsets.Count == 0)
                continue;

            bool hasActiveOffset = false;
            var offsets = morph.PositionOffsets;
            int stride = offsets.Count > 2048 ? offsets.Count / 1024 : 1;
            for (int j = 0; j < offsets.Count; j += stride)
            {
                var off = offsets[j];
                if ((uint)off.VertexIndex >= (uint)vertices.Count)
                    continue;
                if (!IsFinite(off.Position))
                    continue;
                double offLenSq = (double)off.Position.X * off.Position.X
                    + (double)off.Position.Y * off.Position.Y
                    + (double)off.Position.Z * off.Position.Z;
                if (!double.IsFinite(offLenSq) || offLenSq <= 1e-10)
                    continue;

                PmxVertex? v = vertices[off.VertexIndex];
                if (v is null || !IsFinite(v.Position))
                    continue;

                hasActiveOffset = true;
                double y = v.Position.Y;
                if (y < morphMinY) morphMinY = y;
                if (y > morphMaxY) morphMaxY = y;
                sumY += y;
                offsetVertCount++;
            }

            if (hasActiveOffset)
                facialMorphCount++;
        }

        if (facialMorphCount >= 3 && offsetVertCount > 0 && geometry.ValidTriangleCount > 0 && geometry.SpanY >= 4.0f)
        {
            double spanY = geometry.SpanY;
            double clusterHeight = morphMaxY - morphMinY;
            double meanY = sumY / offsetVertCount;
            double relMeanY = (meanY - geometry.GlobalMin.Y) / spanY;
            double relMinY = (morphMinY - geometry.GlobalMin.Y) / spanY;

            if (double.IsFinite(clusterHeight) && double.IsFinite(relMeanY) && double.IsFinite(relMinY))
            {
                hasUpperFacialCluster = clusterHeight <= spanY * 0.45
                    && relMeanY >= 0.62
                    && relMinY >= 0.45;
            }
        }
    }

    private static AnatomicalSlots ClassifyBoneSlot(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
            return AnatomicalSlots.None;

        string trimmed = rawName.Trim();

        if (!IsGenericRootCenterName(trimmed))
        {
            if (HumanoidBoneRetargetMap.Default.TryFromMmdName(trimmed, out HumanoidBoneId mmdId))
                return MapHumanoidBoneId(mmdId);
            if (HumanoidBoneRetargetMap.Default.TryFromVrmName(trimmed, out HumanoidBoneId vrmId))
                return MapHumanoidBoneId(vrmId);
        }

        return ClassifyExtendedBoneName(trimmed);
    }

    private static bool IsGenericRootCenterName(string trimmed) =>
        trimmed is "センター" or "全ての親" or "操作中心" or "グルーブ"
        || trimmed.Equals("center", StringComparison.OrdinalIgnoreCase)
        || trimmed.Equals("root", StringComparison.OrdinalIgnoreCase)
        || trimmed.Equals("master", StringComparison.OrdinalIgnoreCase)
        || trimmed.Equals("groove", StringComparison.OrdinalIgnoreCase);

    private static AnatomicalSlots MapHumanoidBoneId(HumanoidBoneId id) => id switch
    {
        HumanoidBoneId.Hips => AnatomicalSlots.Pelvis,
        HumanoidBoneId.Spine or HumanoidBoneId.Chest or HumanoidBoneId.UpperChest => AnatomicalSlots.Torso,
        HumanoidBoneId.Neck => AnatomicalSlots.Neck,
        HumanoidBoneId.Head => AnatomicalSlots.Head,
        HumanoidBoneId.LeftEye => AnatomicalSlots.LeftEye,
        HumanoidBoneId.RightEye => AnatomicalSlots.RightEye,
        HumanoidBoneId.LeftUpperArm => AnatomicalSlots.LeftUpperArm,
        HumanoidBoneId.LeftLowerArm => AnatomicalSlots.LeftLowerArm,
        HumanoidBoneId.LeftHand => AnatomicalSlots.LeftHand,
        HumanoidBoneId.RightUpperArm => AnatomicalSlots.RightUpperArm,
        HumanoidBoneId.RightLowerArm => AnatomicalSlots.RightLowerArm,
        HumanoidBoneId.RightHand => AnatomicalSlots.RightHand,
        HumanoidBoneId.LeftUpperLeg => AnatomicalSlots.LeftUpperLeg,
        HumanoidBoneId.LeftLowerLeg => AnatomicalSlots.LeftLowerLeg,
        HumanoidBoneId.LeftFoot => AnatomicalSlots.LeftFoot,
        HumanoidBoneId.RightUpperLeg => AnatomicalSlots.RightUpperLeg,
        HumanoidBoneId.RightLowerLeg => AnatomicalSlots.RightLowerLeg,
        HumanoidBoneId.RightFoot => AnatomicalSlots.RightFoot,
        _ => AnatomicalSlots.None,
    };

    private static AnatomicalSlots ClassifyExtendedBoneName(string raw)
    {
        if (raw.Contains("接着", StringComparison.Ordinal)
            || raw.Contains("センター", StringComparison.Ordinal)
            || raw.Contains("開閉", StringComparison.Ordinal)
            || raw.Contains("調整", StringComparison.Ordinal))
            return AnatomicalSlots.None;

        // Simplified Chinese / JP variants not in HumanoidBoneRetargetMap.Default.
        switch (raw)
        {
            case "头" or "头部" or "頭部": return AnatomicalSlots.Head;
            case "颈" or "颈部" or "脖子" or "頸": return AnatomicalSlots.Neck;
            case "胸" or "胸部" or "脊柱" or "脊椎" or "上身" or "上半身1": return AnatomicalSlots.Torso;
            case "骨盆" or "盆骨" or "下身" or "腰部": return AnatomicalSlots.Pelvis;
            case "左眼" or "左眼球": return AnatomicalSlots.LeftEye;
            case "右眼" or "右眼球": return AnatomicalSlots.RightEye;
            case "左臂" or "左上臂" or "左大臂": return AnatomicalSlots.LeftUpperArm;
            case "左前臂" or "左小臂": return AnatomicalSlots.LeftLowerArm;
            case "左手" or "左手腕" or "左手掌": return AnatomicalSlots.LeftHand;
            case "右臂" or "右上臂" or "右大臂": return AnatomicalSlots.RightUpperArm;
            case "右前臂" or "右小臂": return AnatomicalSlots.RightLowerArm;
            case "右手" or "右手腕" or "右手掌": return AnatomicalSlots.RightHand;
            case "左大腿" or "左腿" or "左后腿": return AnatomicalSlots.LeftUpperLeg;
            case "左小腿": return AnatomicalSlots.LeftLowerLeg;
            case "左脚" or "左脚踝": return AnatomicalSlots.LeftFoot;
            case "右大腿" or "右腿" or "右后腿": return AnatomicalSlots.RightUpperLeg;
            case "右小腿": return AnatomicalSlots.RightLowerLeg;
            case "右脚" or "右脚踝": return AnatomicalSlots.RightFoot;
        }

        string norm = NormalizeAsciiBoneName(raw);
        if (norm.Length == 0)
            return AnatomicalSlots.None;

        norm = StripRigPrefixes(norm);
        if (norm.Length == 0)
            return AnatomicalSlots.None;

        if (ContainsToken(norm, "center")
            || ContainsToken(norm, "prop")
            || ContainsToken(norm, "weapon")
            || ContainsToken(norm, "wpn")
            || ContainsToken(norm, "wing")
            || ContainsToken(norm, "adjust")
            || ContainsToken(norm, "adj")
            || ContainsToken(norm, "end"))
            return AnatomicalSlots.None;

        int side = ExtractSideAndStrip(norm, out string part);
        if (part.Length == 0)
            return AnatomicalSlots.None;

        part = StripTrailingDigits(part);
        string compact = part.Replace("_", string.Empty, StringComparison.Ordinal);

        if (side == 0)
        {
            return compact switch
            {
                "hips" or "hip" or "pelvis" or "waist" or "lowerbody" => AnatomicalSlots.Pelvis,
                "spine" or "chest" or "upperchest" or "torso" or "upperbody" or "ribcage" => AnatomicalSlots.Torso,
                "neck" => AnatomicalSlots.Neck,
                "head" => AnatomicalSlots.Head,
                _ => AnatomicalSlots.None,
            };
        }

        bool isLeft = side < 0;
        return compact switch
        {
            "eye" or "faceeye" or "eyeball" => isLeft ? AnatomicalSlots.LeftEye : AnatomicalSlots.RightEye,
            "upperarm" or "arm" => isLeft ? AnatomicalSlots.LeftUpperArm : AnatomicalSlots.RightUpperArm,
            "lowerarm" or "forearm" or "elbow" => isLeft ? AnatomicalSlots.LeftLowerArm : AnatomicalSlots.RightLowerArm,
            "hand" or "wrist" => isLeft ? AnatomicalSlots.LeftHand : AnatomicalSlots.RightHand,
            "upperleg" or "upleg" or "thigh" or "leg" => isLeft ? AnatomicalSlots.LeftUpperLeg : AnatomicalSlots.RightUpperLeg,
            "lowerleg" or "calf" or "shin" or "knee" => isLeft ? AnatomicalSlots.LeftLowerLeg : AnatomicalSlots.RightLowerLeg,
            "foot" or "ankle" => isLeft ? AnatomicalSlots.LeftFoot : AnatomicalSlots.RightFoot,
            _ => AnatomicalSlots.None,
        };
    }

    private static string NormalizeAsciiBoneName(string raw)
    {
        var sb = new StringBuilder(raw.Length + 8);
        bool prevSep = true;
        bool prevLower = false;

        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (c is >= '\uFF01' and <= '\uFF5E')
                c = (char)(c - 0xFEE0);

            if (c is >= 'A' and <= 'Z')
            {
                if (prevLower && !prevSep)
                    sb.Append('_');
                sb.Append((char)(c + 32));
                prevSep = false;
                prevLower = false;
            }
            else if (c is >= 'a' and <= 'z')
            {
                sb.Append(c);
                prevSep = false;
                prevLower = true;
            }
            else if (c is >= '0' and <= '9')
            {
                sb.Append(c);
                prevSep = false;
                prevLower = true;
            }
            else if (c is '_' or '-' or ' ' or '.' or ':' or '/' or '\\' or '\u3000')
            {
                if (!prevSep)
                {
                    sb.Append('_');
                    prevSep = true;
                }
                prevLower = false;
            }
            else
            {
                return string.Empty;
            }
        }

        while (sb.Length > 0 && sb[^1] == '_')
            sb.Length--;

        return sb.ToString();
    }

    private static bool ContainsToken(string normalized, string token)
    {
        int start = 0;
        while (start < normalized.Length)
        {
            int sep = normalized.IndexOf('_', start);
            int end = sep < 0 ? normalized.Length : sep;
            if (end - start == token.Length && normalized.AsSpan(start, end - start).SequenceEqual(token.AsSpan()))
                return true;
            if (sep < 0) break;
            start = sep + 1;
        }
        return false;
    }

    private static string StripRigPrefixes(string norm)
    {
        string s = norm;
        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int i = 0; i < RigPrefixes.Length; i++)
            {
                if (s.StartsWith(RigPrefixes[i], StringComparison.Ordinal))
                {
                    s = s[RigPrefixes[i].Length..];
                    changed = true;
                    break;
                }
            }
        }
        return s;
    }

    private static int ExtractSideAndStrip(string norm, out string stripped)
    {
        string[] tokens = norm.Split('_', StringSplitOptions.RemoveEmptyEntries);
        int side = 0;
        var kept = new List<string>(tokens.Length);

        for (int i = 0; i < tokens.Length; i++)
        {
            string t = tokens[i];
            if (t is "l" or "left")
            {
                if (side == 0) side = -1;
                continue;
            }
            if (t is "r" or "right")
            {
                if (side == 0) side = 1;
                continue;
            }
            if (t == "c" && i == 0)
                continue;
            kept.Add(t);
        }

        stripped = kept.Count > 0 ? string.Join('_', kept) : string.Empty;
        return side;
    }

    private static string StripTrailingDigits(string s)
    {
        int end = s.Length;
        while (end > 0 && ((s[end - 1] is >= '0' and <= '9') || s[end - 1] == '_'))
            end--;
        return end > 0 ? s[..end] : s;
    }
}
