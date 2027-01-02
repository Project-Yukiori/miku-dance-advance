// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Yukiori.Core;

namespace Yukiori.Rendering.D3D12;

/// <summary>Individual model-space samples for raster analysis and ray acceleration rebuild decisions.
/// Apply the same post-skin replacements as the GPU without requesting the CPU mesh.</summary>
internal static class D3D12DeferredVertex
{
    private readonly record struct CorrectionIndex(int Index) : IComparable<SceneVertexCorrection>
    {
        public int CompareTo(SceneVertexCorrection other) => Index.CompareTo(other.Index);
    }

    internal static bool TryGetCorrection(SceneDeformation pose, int index, out SceneVertexCorrection value)
    {
        if (pose.Corrections is { } corrections)
        {
            int slot = corrections.Changes.BinarySearch(new CorrectionIndex(index));
            if (slot >= 0)
            {
                value = corrections.Changes[slot];
                return true;
            }
        }
        value = default;
        return false;
    }

    internal static (Vector3 Position, Vector3 Normal) EvaluateLocal(SceneDeformation pose, int localIdx)
    {
        // Match the absolute replacement used by the surface and outline shaders.
        if (TryGetCorrection(pose, localIdx, out var change))
            return (change.Position, change.Normal);

        var model = pose.Model;
        var restV = model.RestVertices[localIdx];
        Vector3 localPos = restV.Position;
        if (pose.Morphs is { } morphs)
        {
            int slot = morphs.Indices.BinarySearch(localIdx);
            if (slot >= 0) localPos += morphs.Positions[slot];
        }

        var bind = model.Bindings[localIdx];
        var skin = pose.SkinMatrices;
        Vector3 skinnedPos = Vector3.Zero;
        Vector3 skinnedNormal = Vector3.Zero;
        if (bind.Kind == SceneSkinKind.Qdef)
        {
            var qdefReal = pose.QdefReal;
            var qdefDual = pose.QdefDual;
            Quaternion refQ = default, bReal = default, bDual = default;
            bool hasRef = false;
            for (int s = 0; s < 4; s++)
            {
                float w = s switch { 0 => bind.Weights.X, 1 => bind.Weights.Y, 2 => bind.Weights.Z, _ => bind.Weights.W };
                int bone = s switch { 0 => bind.Bone0, 1 => bind.Bone1, 2 => bind.Bone2, _ => bind.Bone3 };
                if (w == 0f || (uint)bone >= (uint)qdefReal.Length || (uint)bone >= (uint)qdefDual.Length)
                    continue;
                var qr = qdefReal[bone];
                var qd = qdefDual[bone];
                if (!hasRef)
                {
                    refQ = qr;
                    hasRef = true;
                }
                if (Quaternion.Dot(refQ, qr) < 0f)
                    w = -w;
                bReal += qr * w;
                bDual += qd * w;
            }
            float normSq = bReal.LengthSquared();
            if (normSq > 1e-12f)
            {
                float inv = 1f / MathF.Sqrt(normSq);
                bReal *= inv;
                bDual *= inv;
                bDual -= bReal * Quaternion.Dot(bReal, bDual);
                var tq = (bDual * Quaternion.Conjugate(bReal)) * 2f;
                skinnedPos = Vector3.Transform(localPos, bReal) + new Vector3(tq.X, tq.Y, tq.Z);
                skinnedNormal = Vector3.Transform(restV.Normal, bReal);
            }
            else
            {
                skinnedPos = localPos;
                skinnedNormal = restV.Normal;
            }
        }
        else if (bind.Kind == SceneSkinKind.Sdef)
        {
            var sdefRots = pose.SdefRotations;
            var sdefList = model.Sdef;
            int b0 = bind.Weights.X > 0f ? bind.Bone0 : bind.Bone1;
            int b1 = bind.Weights.Y > 0f ? bind.Bone1 : bind.Bone0;
            if ((uint)localIdx < (uint)sdefList.Length
                && (uint)b0 < (uint)sdefRots.Length && (uint)b1 < (uint)sdefRots.Length
                && (uint)b0 < (uint)skin.Length && (uint)b1 < (uint)skin.Length)
            {
                var rot = Quaternion.Normalize(Quaternion.Slerp(sdefRots[b0], sdefRots[b1], bind.Weights.Y));
                var sdef = sdefList[localIdx];
                var offset = Vector3.Transform(sdef.Anchor0, skin[b0]) * bind.Weights.X
                    + Vector3.Transform(sdef.Anchor1, skin[b1]) * bind.Weights.Y;
                skinnedPos = Vector3.Transform(localPos - sdef.C, rot) + offset;
                skinnedNormal = Vector3.Transform(restV.Normal, rot);
            }
            else
            {
                skinnedPos = localPos;
                skinnedNormal = restV.Normal;
            }
        }
        else
        {
            static void Accum(
                ReadOnlySpan<Matrix4x4> skinMatrices,
                int bone,
                float w,
                Vector3 p,
                Vector3 n,
                ref Vector3 posSum,
                ref Vector3 normSum)
            {
                if (w == 0f || (uint)bone >= (uint)skinMatrices.Length) return;
                var m = skinMatrices[bone];
                posSum += Vector3.Transform(p, m) * w;
                normSum += Vector3.TransformNormal(n, m) * w;
            }

            Accum(skin, bind.Bone0, bind.Weights.X, localPos, restV.Normal, ref skinnedPos, ref skinnedNormal);
            if (bind.Kind != SceneSkinKind.Bdef1) Accum(skin, bind.Bone1, bind.Weights.Y, localPos, restV.Normal, ref skinnedPos, ref skinnedNormal);
            if (bind.Kind == SceneSkinKind.Bdef4)
            {
                Accum(skin, bind.Bone2, bind.Weights.Z, localPos, restV.Normal, ref skinnedPos, ref skinnedNormal);
                Accum(skin, bind.Bone3, bind.Weights.W, localPos, restV.Normal, ref skinnedPos, ref skinnedNormal);
            }
        }
        if (skinnedNormal.LengthSquared() <= 1e-12f)
            skinnedNormal = restV.Normal;

        return (skinnedPos, skinnedNormal);
    }
}
