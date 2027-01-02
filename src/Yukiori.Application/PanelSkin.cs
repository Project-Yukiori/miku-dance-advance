// Copyright (c) 2027 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Yukiori.Animation;
using Yukiori.Core;
using Yukiori.Physics.SurfaceContact;
using static Yukiori.Physics.SurfaceContact.ProjectedContacts;

namespace Yukiori.Application;

internal sealed class PanelSkin(SceneDeformation pose, CharacterAnimator.SparseSkin skin) : IPanelSkin
{
    private static readonly Box Unbounded = new(double.NegativeInfinity, double.PositiveInfinity,
        double.NegativeInfinity, double.PositiveInfinity);

    public Vector3 Position(int vertex) =>
        (pose.IsMaterialized ? pose.Materialize()[vertex] : skin.Read(vertex)).Position;

    private Vector3 BindPosition(int vertex)
    {
        var p = pose.Model.RestVertices[vertex].Position;
        if (pose.Morphs is not { } morphs) return p;
        int index = morphs.Indices.BinarySearch(vertex);
        return index >= 0 ? p + morphs.Positions[index] : p;
    }

    // BDEF is a convex blend of points inside the morphed bind box transformed
    // by each influencing bone. Nonlinear blends cannot use this rejection.
    public Box ProjectBounds(Face face, HipFrame frame)
    {
        var a = BindPosition(face.A);
        var b = BindPosition(face.B);
        var c = BindPosition(face.C);
        var min = Vector3.Min(a, Vector3.Min(b, c));
        var max = Vector3.Max(a, Vector3.Max(b, c));
        var mid = .5 * (Point(min) + Point(max));
        var half = .5 * (Point(max) - Point(min));
        var extent = Point(Vector3.Max(Vector3.Abs(min), Vector3.Abs(max)));
        var normal = frame.Outward;
        double left = double.PositiveInfinity, right = double.NegativeInfinity, bottom = left, top = right;
        double scale = Math.Max(1, Math.Max(Math.Abs(frame.Center.X), Math.Abs(frame.Center.Z)));
        Span<int> bones = stackalloc int[12];
        int count = 0;
        foreach (int index in (ReadOnlySpan<int>)[face.A, face.B, face.C])
        {
            ref readonly var binding = ref pose.Model.Bindings[index];
            if (binding.Kind is SceneSkinKind.Sdef or SceneSkinKind.Qdef) return Unbounded;
            ReadOnlySpan<int> ids = [binding.Bone0, binding.Bone1, binding.Bone2, binding.Bone3];
            for (int i = 0; i < ids.Length; i++)
                if (binding.Weights[i] != 0 && !bones[..count].Contains(ids[i])) bones[count++] = ids[i];
        }
        foreach (int bone in bones[..count])
        {
            ref readonly var m = ref pose.SkinMatrices[bone];
            Point3 x = new(m.M11, m.M21, m.M31), y = new(m.M12, m.M22, m.M32), z = new(m.M13, m.M23, m.M33);
            scale = Math.Max(scale, Math.Max(extent.Dot(Abs(x)) + Math.Abs(m.M41),
                Math.Max(extent.Dot(Abs(y)) + Math.Abs(m.M42), extent.Dot(Abs(z)) + Math.Abs(m.M43))));
            var center = frame.Project(new(mid.Dot(x) + m.M41, mid.Dot(y) + m.M42, mid.Dot(z) + m.M43));
            double width = half.Dot(Abs(normal.Z * x - normal.X * z));
            double height = half.Dot(Abs(y));
            left = Math.Min(left, center.X - width);
            right = Math.Max(right, center.X + width);
            bottom = Math.Min(bottom, center.Y - height);
            top = Math.Max(top, center.Y + height);
        }
        // Cover float weight normalization, affine products, four additions
        // and both horizontal terms of the hip projection. Never cull overflow.
        if (!(scale < float.MaxValue / 2)) return Unbounded;
        double pad = 64d / (1 << 24) * scale;
        return new(left - pad, right + pad, bottom - pad, top + pad);

        static Point3 Point(Vector3 p) => new(p.X, p.Y, p.Z);
        static Point3 Abs(Point3 p) => new(Math.Abs(p.X), Math.Abs(p.Y), Math.Abs(p.Z));
    }
}
