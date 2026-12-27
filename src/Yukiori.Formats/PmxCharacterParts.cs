// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Runtime.CompilerServices;
using Yukiori.Core;

namespace Yukiori.Formats;

/// <summary>Aggregate only authored rest geometry. The cache owns neither textures nor vertex lists.</summary>
internal static class PmxCharacterParts
{
    private enum Bone : byte { Other, Head, Eye, Hair, Ornament, Chain, Leg, Foot, Upper }
    [Flags]
    private enum Motion : byte { None = 0, Blink = 1, Speech = 2, Brow = 4, Seen = 8, Close = 16 }

    internal readonly record struct Evidence(CharacterMaterialPart Part, MaterialSemanticRole? Role,
        int Vertices, int Blink, int Speech, int Brow, float Head, float Eye, float Hair, float Lower, float NearEye, float Chain, float Ornament, int Close, int NearBlink, int FarSpeech,
        bool FollowAlpha = false);

    private static readonly ConditionalWeakTable<PmxModel, Lazy<Evidence[]>> Cache = new();

    internal static Evidence[] Analyze(PmxModel model)
        => Cache.GetValue(model, static m => new(() => Build(m))).Value;

    private static Evidence[] Build(PmxModel model)
    {
        // Optional inference must never multiply vertices by materials or by morph count.
        // One byte per vertex, linear scratch per bone, and at most one compact result per material.
        if (model.Bones.Count == 0 || model.Faces.Count == 0 || model.Materials.Count == 0) return [];
        var bones = new Bone[model.Bones.Count];
        Vector3? head = null, left = null, right = null;
        for (int i = 0; i < bones.Length; i++)
        {
            var bone = model.Bones[i];
            var label = bone.Name.AsSpan().Trim();
            bones[i] = ClassifyBone(label);
            if (bones[i] == Bone.Other) bones[i] = ClassifyBone(bone.EnglishName.AsSpan().Trim());
            if (bones[i] == Bone.Head) head ??= bone.Position;
            if (label is "左目" or "左眼" || label.Equals("Eye_L", StringComparison.OrdinalIgnoreCase)) left ??= bone.Position;
            if (label is "右目" or "右眼" || label.Equals("Eye_R", StringComparison.OrdinalIgnoreCase)) right ??= bone.Position;
        }
        if (head is not { } pivot || left is not { } l || right is not { } r) return [];
        float span = Vector3.Distance(l, r);
        if (!float.IsFinite(span) || span <= 0 || !float.IsFinite(Vector3.Distance(pivot, l))) return [];

        // Inspect each parent edge at most once. Unknown head descendants can be
        // long articulated strands. Keep ornament descendants distinct from plain head chains.
        var roots = MarkHeadChains(model.Bones, bones);
        var motions = new Motion[model.Vertices.Count];
        foreach (var morph in model.Morphs)
        {
            if (morph.Type != PmxMorphType.Position) continue;
            Motion action = morph.ControlPanel switch
            {
                1 => Motion.Brow,
                2 => Motion.Blink,
                3 => Motion.Speech,
                _ => Motion.None,
            };
            if (action == Motion.None) continue;
            if (action == Motion.Blink && (morph.Name is "まばたき" or "眨眼" ||
                string.Equals(morph.Name, "blink", StringComparison.OrdinalIgnoreCase))) action |= Motion.Close;
            foreach (var offset in morph.PositionOffsets)
            {
                if ((uint)offset.VertexIndex >= (uint)motions.Length) return [];
                float length = offset.Position.Length();
                if (!float.IsFinite(length)) return [];
                // Ignore exporter roundoff relative to the character, independent of model units.
                if (length > span * 1e-5f) motions[offset.VertexIndex] |= action;
            }
        }

        var roleHints = PmxMaterialRoleHints.From(model);
        var results = new Evidence[model.Materials.Count];
        int start = 0;
        for (int i = 0; i < results.Length; i++)
        {
            var part = model.Materials[i];
            int count = part.FaceVertexCount / 3;
            if (part.FaceVertexCount < 0 || part.FaceVertexCount % 3 != 0 || count > model.Faces.Count - start) return [];
            var stats = new Coverage();
            for (int j = start; j < start + count; j++)
            {
                var face = model.Faces[j];
                if (!Visit(face.A) || !Visit(face.B) || !Visit(face.C)) return [];
            }
            // A seam vertex may belong to more than one material.
            for (int j = start; j < start + count; j++)
            {
                var face = model.Faces[j];
                motions[face.A] &= ~Motion.Seen;
                motions[face.B] &= ~Motion.Seen;
                motions[face.C] &= ~Motion.Seen;
            }
            start += count;
            if (stats.Count > 0) results[i] = stats.Resolve(part, model.Textures, span, roleHints);

            bool Visit(int index)
            {
                if ((uint)index >= (uint)motions.Length) return false;
                if ((motions[index] & Motion.Seen) != 0) return true;
                motions[index] |= Motion.Seen;
                var vertex = model.Vertices[index];
                float eyeDistance = Math.Min(Vector3.Distance(l, vertex.Position), Vector3.Distance(r, vertex.Position));
                if (!float.IsFinite(eyeDistance)) return false;
                return stats.Add(vertex, bones, roots, motions[index], eyeDistance <= span);
            }
        }
        return start == model.Faces.Count ? results : [];
    }

    private static int[] MarkHeadChains(IReadOnlyList<PmxBone> source, Bone[] bones)
    {
        var path = new int[bones.Length];
        var roots = new int[bones.Length];
        for (int i = 0; i < bones.Length; i++)
        {
            if (bones[i] is not (Bone.Other or Bone.Ornament) || roots[i] != 0) continue;
            int node = i, depth = 0;
            while ((uint)node < (uint)bones.Length && bones[node] is Bone.Other or Bone.Ornament && roots[node] == 0)
            {
                roots[node] = -1;
                path[depth++] = node;
                node = source[node].ParentIndex;
            }
            if ((uint)node < (uint)bones.Length && (bones[node] == Bone.Head || roots[node] > 0))
            {
                int root = bones[node] == Bone.Head ? path[depth - 1] + 1 : roots[node];
                bool accessory = bones[node] == Bone.Ornament;
                while (depth > 0)
                {
                    int id = path[--depth];
                    accessory |= bones[id] == Bone.Ornament;
                    bones[id] = accessory ? Bone.Ornament : Bone.Chain;
                    roots[id] = root;
                }
            }
        }
        return roots;
    }

    private static Bone ClassifyBone(ReadOnlySpan<char> name)
    {
        if (name is "頭" or "头" || name.Equals("head", StringComparison.OrdinalIgnoreCase)) return Bone.Head;
        if (name is "左目" or "右目" or "左目先" or "右目先" or "左眼" or "右眼" ||
            name.Equals("Eye_L", StringComparison.OrdinalIgnoreCase) || name.Equals("Eye_R", StringComparison.OrdinalIgnoreCase))
            return Bone.Eye;
        if (IsOrnament(name)) return Bone.Ornament;
        if (name.ContainsAny('髪', '髮', '发') || name.Contains("hair", StringComparison.OrdinalIgnoreCase)
            || name.Contains("馬尾", StringComparison.Ordinal)) return Bone.Hair;
        if (name.Contains("足首", StringComparison.Ordinal) || name.Contains("足先", StringComparison.Ordinal)
            || name.Contains("ankle", StringComparison.OrdinalIgnoreCase)) return Bone.Foot;
        if (name.Contains('足') || name.Contains("ひざ", StringComparison.Ordinal) || name.Contains('膝')) return Bone.Leg;
        if (name.Contains("上半身", StringComparison.Ordinal) || name.ContainsAny('腕', '指', '手')) return Bone.Upper;
        return Bone.Other;
    }

    private static bool IsOrnament(ReadOnlySpan<char> name) =>
        name.ContainsAny('飾', '饰', '環') || name.ContainsAny('环', '結', '结') || name.ContainsAny('纱', '紗') ||
        name.Contains("リボン", StringComparison.Ordinal) || name.Contains("ribbon", StringComparison.OrdinalIgnoreCase) || name.Contains("buckle", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("hairpin", StringComparison.OrdinalIgnoreCase) || name.Contains("accessory", StringComparison.OrdinalIgnoreCase);

    private struct Coverage
    {
        public int Count;
        private int blink, speech, brow, near, mixed, close, nearBlink, farSpeech;
        private float low, high;
        private double head, eye, hair, chain, ornament, leg, foot, upper;
        private int firstStrand, secondStrand, chainRoot;
        private bool strandGroup;

        public bool Add(PmxVertex vertex, Bone[] bones, int[] roots, Motion motion, bool nearEye)
        {
            var ids = vertex.BoneIndices;
            var weights = vertex.BoneWeights;
            if (weights.Count != ids.Count || weights.Count is < 1 or > 4) return false;
            float sum = 0;
            for (int i = 0; i < weights.Count; i++)
            {
                if (!float.IsFinite(weights[i]) || weights[i] < 0) return false;
                sum += weights[i];
            }
            if (!float.IsFinite(sum) || sum <= 0) return false;
            for (int i = 0; i < weights.Count; i++)
            {
                if (weights[i] == 0) continue;
                int id = ids[i];
                if ((uint)id >= (uint)bones.Length) return false;
                float weight = weights[i] / sum;
                switch (bones[id])
                {
                    case Bone.Head: head += weight; break;
                    case Bone.Eye: eye += weight; break;
                    case Bone.Leg: leg += weight; break;
                    case Bone.Foot: foot += weight; break;
                    case Bone.Upper: upper += weight; break;
                    case Bone.Ornament:
                        if (roots[id] > 0) ornament += weight;
                        break;
                    case Bone.Chain:
                    case Bone.Hair:
                        if (bones[id] == Bone.Hair) hair += weight;
                        else
                        {
                            chain += weight;
                            if (chainRoot == 0) chainRoot = roots[id];
                            else if (chainRoot != roots[id]) chainRoot = -1;
                        }
                        if (weight < .5f) break;
                        if (firstStrand == 0) firstStrand = id + 1;
                        else if (firstStrand != id + 1)
                        {
                            if (secondStrand == 0) secondStrand = id + 1;
                            else if (secondStrand != id + 1) strandGroup = true;
                        }
                        break;
                }
            }
            low = Count == 0 ? vertex.Position.Y : Math.Min(vertex.Position.Y, low);
            high = Count == 0 ? vertex.Position.Y : Math.Max(vertex.Position.Y, high);
            Count++;
            if ((motion & Motion.Close) != 0) close++;
            if (nearEye && (motion & (Motion.Blink | Motion.Speech)) == Motion.Blink) nearBlink++;
            if (!nearEye && (motion & (Motion.Blink | Motion.Speech)) == Motion.Speech) farSpeech++;
            if (nearEye) near++;
            if ((motion & Motion.Blink) != 0) blink++;
            if ((motion & Motion.Speech) != 0) speech++;
            if ((motion & (Motion.Blink | Motion.Speech)) == (Motion.Blink | Motion.Speech)) mixed++;
            if ((motion & Motion.Brow) != 0) brow++;
            return true;
        }

        public readonly Evidence Resolve(PmxMaterial material, IReadOnlyList<string> textures, float span,
            PmxMaterialRoleHints roleHints)
        {
            var stats = new Evidence(CharacterMaterialPart.Unknown, null, Count, blink, speech, brow,
                (float)(head / Count), (float)(eye / Count), (float)(hair / Count),
                (float)((leg + foot) / Count), (float)near / Count,
                (float)(chain / Count), (float)(ornament / Count), close, nearBlink, farSpeech);
            if (material.Name is null or { Length: > 1024 } || material.EnglishName is { Length: > 1024 }) return stats;
            var texture = (uint)material.TextureIndex < (uint)textures.Count ? textures[material.TextureIndex] : "";
            if (texture is null or { Length: > 1024 }) return stats;
            var stem = texture.AsSpan()[(texture.AsSpan().LastIndexOfAny('/', '\\') + 1)..];
            int dot = stem.LastIndexOf('.');
            if (dot >= 0) stem = stem[..dot];
            var named = MaterialSemanticClassifier.Guess(material.Name);
            var image = MaterialSemanticClassifier.Guess(stem.ToString());
            // Store only the opaque interpretation. Material morphs can change alpha every frame.
            Evidence AlphaDependent(CharacterMaterialPart part, MaterialSemanticRole opaqueRole) =>
                stats with { Part = part, Role = opaqueRole, FollowAlpha = true };
            bool generic = named == MaterialSemanticRole.Body;
            // Geometry can refine an opaque label, but it must not suppress the
            // existing transparent priority of anonymous draws and eye surrounds.
            Evidence Result(CharacterMaterialPart part, MaterialSemanticRole role) =>
                MaterialSemanticClassifier.Guess(material.Name, isTransparent: true) == MaterialSemanticRole.Translucent
                    ? AlphaDependent(part, role)
                    : stats with { Part = part, Role = role };

            // Majority support prevents a small shared seam from naming a whole draw.
            if (eye > Count / 2d && near > Count / 2d && (generic || named == MaterialSemanticRole.Eye))
                return Result(CharacterMaterialPart.Eye, MaterialSemanticRole.Eye);
            if (head > Count / 2d)
            {
                bool fringe = named is MaterialSemanticRole.Eyebrow or MaterialSemanticRole.Eyelash;
                // Two independently articulated regions, not one sheet moved by both panels.
                bool separateRegions = nearBlink >= Count / 20d && farSpeech >= Count / 20d;
                if (separateRegions && speech + blink - mixed >= Count / 4d
                    && (generic || named == MaterialSemanticRole.Face || named == MaterialSemanticRole.Skin))
                    return Result(CharacterMaterialPart.Face, MaterialSemanticRole.Face);
                if (near > Count / 2d && blink > Count / 2d && speech == mixed)
                {
                    if (fringe || (generic && brow >= Count / 20d && speech < blink))
                        return Result(CharacterMaterialPart.BrowOrLash,
                            named == MaterialSemanticRole.Eyelash ? named : MaterialSemanticRole.Eyebrow);
                    if (named == MaterialSemanticRole.Eye)
                        return Result(material.Name.Contains("白") || material.Name.Contains("white", StringComparison.OrdinalIgnoreCase)
                            ? CharacterMaterialPart.EyeWhite : CharacterMaterialPart.EyeDetail, named);
                    if (speech == 0 && named == MaterialSemanticRole.Face)
                        return Result(close == 0 ? CharacterMaterialPart.Expression : CharacterMaterialPart.Eyelid,
                            MaterialSemanticRole.Face);
                    if (generic && close > 0 && speech == 0)
                        return Result(CharacterMaterialPart.EyeDetail, MaterialSemanticRole.Eye);
                }
                if (speech > Count / 2d && blink == 0 && named == MaterialSemanticRole.Face)
                    return Result(CharacterMaterialPart.Mouth, MaterialSemanticRole.Face);
                if (speech == 0 && blink == 0 && near > 0
                    && (image == MaterialSemanticRole.Face || material.Name.Contains("face", StringComparison.OrdinalIgnoreCase))
                    && material.Name.Contains("mask", StringComparison.OrdinalIgnoreCase))
                    return AlphaDependent(CharacterMaterialPart.HeadOverlay, MaterialSemanticRole.Body);
            }
            // A shared hair atlas or a rigid ornament parent is insufficient. Require
            // distributed dominant weights and vertical extent beyond one eye spacing.
            if (hair + chain + ornament + head > Count / 2d && hair + chain + ornament > 0)
            {
                if (IsOrnament(material.Name) || IsOrnament(material.EnglishName) || (ornament > hair && ornament >= chain))
                    return named == MaterialSemanticRole.Hair
                        ? AlphaDependent(CharacterMaterialPart.HeadAccessory, MaterialSemanticRole.Body)
                        : stats with { Part = CharacterMaterialPart.HeadAccessory };
                bool supportedStrands = strandGroup && ((hair > Count / 4d || hair > 0 && near > 0)
                    || (chainRoot > 0 && chain > Count * .75 && high - low > span * 4));
                if (secondStrand != 0 && high - low > span && (named == MaterialSemanticRole.Hair ||
                    (generic && supportedStrands && speech == 0 && blink == 0)))
                    return Result(CharacterMaterialPart.Hair, MaterialSemanticRole.Hair);
            }
            if (leg + foot > Count / 2d && upper == 0 && (generic || named == MaterialSemanticRole.Skin))
            {
                bool bare = material.Name is "体" or "體" || stem.Contains("裸足", StringComparison.Ordinal)
                    || stem.Contains("barefoot", StringComparison.OrdinalIgnoreCase);
                var region = foot > Count / 8d ? CharacterMaterialPart.Foot : CharacterMaterialPart.Leg;
                // Use the original sphere/toon pair both for generic body skin and for
                // the clothing veto. A later fade-in cannot create an authored pair.
                var opaque = bare && region == CharacterMaterialPart.Foot && generic
                    ? MaterialSemanticRole.Skin : roleHints.For(material) ?? named;
                return AlphaDependent(region, opaque);
            }
            if (upper > Count / 2d && generic)
                return AlphaDependent(CharacterMaterialPart.UpperBody, roleHints.For(material) ?? named);
            return stats;
        }
    }
}
