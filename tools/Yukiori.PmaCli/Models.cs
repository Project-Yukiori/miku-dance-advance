// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Yukiori.Application;
using Yukiori.Core;
using Yukiori.Formats;

namespace Yukiori.PmaCli;

internal static class Models
{
    public static PmxModel Read(string path)
    {
        using var input = File.OpenRead(path);
        return PmxReader.Read(input);
    }

    public static SceneAnimationModelAsset Load(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var input = File.OpenRead(path);
        var model = Path.GetExtension(path).Equals(".pmd", StringComparison.OrdinalIgnoreCase)
            ? PmdPmxAdapter.Convert(PmdReader.Read(input), Path.GetDirectoryName(Path.GetFullPath(path)))
            : PmxReader.Read(input);
        return new(model, Rest(model));
    }

    public static OriginalFrameScene Rest(PmxModel model)
    {
        var (surface, outline) = PmxCharacterLoader.PrepareRestPose(model);
        return new(surface, outline, new(Vector4.One, Matrix4x4.Identity, new(0, 0, -10), 30, 1),
            materials: PmxOriginalFrameAdapter.FromMaterials(model));
    }

    public static object Describe(string path)
    {
        var m = Read(path);
        return new
        {
            m.Name, m.EnglishName, m.Header.Version, pose = Pose(m),
            bones = m.Bones.Select((b, index) => new { index, b.Name, b.EnglishName, b.ParentIndex,
                position = new[] { b.Position.X, b.Position.Y, b.Position.Z } }),
            ik = m.Bones.Select((b, index) => new { index, b.IkTargetBoneIndex, b.IkIterationCount,
                links = b.IkLinks.Select(l => l.BoneIndex) }).Where(b => b.IkTargetBoneIndex >= 0),
            morphs = m.Morphs.Select((v, index) => new { index, v.Name, v.EnglishName, v.Type }),
            m.Textures,
            materials = m.Materials.Select((v, index) => new { index, v.Name, v.EnglishName,
                v.TextureIndex, v.SphereTextureIndex, v.ToonMode, v.ToonTextureIndex }),
            rigidBodies = m.RigidBodies.Select((v, index) => new { index, v.Name, v.BoneIndex, v.Shape, v.Operation }),
            joints = m.Joints.Count,
            softBodies = m.SoftBodies.Select((v, index) => new { index, v.Name, v.Type, v.MaterialIndex })
        };
    }

    private static string Pose(PmxModel model)
    {
        string Arm(string side)
        {
            Vector3? Find(string name)
            {
                var hits = model.Bones.Where(b => b.Name == side + name).Take(2).ToArray();
                return hits.Length == 1 ? hits[0].Position : null;
            }
            if (Find("腕") is not { } arm || (Find("ひじ") ?? Find("肘")) is not { } elbow) return "unknown";
            var d = elbow - arm;
            if (Math.Abs(d.X) < 1e-6f || Math.Abs(d.Z) > Math.Abs(d.X)) return "unknown";
            float slope = -d.Y / Math.Abs(d.X);
            return Math.Abs(slope) <= .18f ? "T" : slope is >= .27f and <= 1.74f ? "A" : "unknown";
        }
        var left = Arm("左");
        return left == Arm("右") ? left : "unknown";
    }
}
