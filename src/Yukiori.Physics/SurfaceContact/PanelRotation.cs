// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;

namespace Yukiori.Physics.SurfaceContact;

// Keep the tangent frame and area average in double precision until final writeback.
internal readonly record struct PanelRotation(double W, Point3 V)
{
    private readonly record struct Frame(Point3 X, Point3 Y, Point3 Z)
    {
        public static double Measure(Face face, Point3[] points, out Frame frame)
        {
            const double relativeAreaFloor = 1e-7;
            var x = points[face.B] - points[face.A];
            var y = points[face.C] - points[face.A];
            var z = x.Cross(y);
            double area = z.Length();
            if (area <= relativeAreaFloor * Math.Max(x.Dot(x), y.Dot(y)))
            {
                frame = default;
                return 0;
            }
            x = (1 / x.Length()) * x;
            z = (1 / area) * z;
            frame = new(x, z.Cross(x), z);
            return area;
        }

        public Frame Transpose() => new(new(X.X, Y.X, Z.X), new(X.Y, Y.Y, Z.Y), new(X.Z, Y.Z, Z.Z));
    }

    public static (PanelRotation Rotation, double Area) Measure(Face f, Point3[] before, Point3[] after)
    {
        double area = Frame.Measure(f, before, out var source);
        if (area == 0 || Frame.Measure(f, after, out var destination) == 0) return default;
        if (source == destination) return (new(1, default), area);

        // destination * transpose(source), using the largest diagonal for half turns.
        var (a, b, c) = destination.Transpose();
        var (x, y, z) = source.Transpose();
        double xx = a.Dot(x), xy = a.Dot(y), xz = a.Dot(z);
        double yx = b.Dot(x), yy = b.Dot(y), yz = b.Dot(z);
        double zx = c.Dot(x), zy = c.Dot(y), zz = c.Dot(z);
        double trace = xx + yy + zz;
        PanelRotation q = trace > 0 ? new(1 + trace, new(zy - yz, xz - zx, yx - xy))
            : xx >= Math.Max(yy, zz) ? new(zy - yz, new(1 + xx - yy - zz, xy + yx, xz + zx))
            : yy >= zz ? new(xz - zx, new(xy + yx, 1 + yy - xx - zz, yz + zy))
            : new(yx - xy, new(xz + zx, yz + zy, 1 + zz - xx - yy));
        double scale = 1 / Math.Sqrt(q.Dot(q));
        return (new(q.W * scale, scale * q.V), area);
    }

    private double Dot(PanelRotation q) => W * q.W + V.Dot(q.V);

    public static PanelRotation Average(int[] incident, (PanelRotation Rotation, double Area)[] turns)
    {
        int largest = incident[0];
        foreach (int i in incident)
            if (turns[i].Area > turns[largest].Area) largest = i;
        var (reference, scale) = turns[largest];
        if (scale == 0) return default;
        double w = 0;
        Point3 v = default;
        foreach (int i in incident)
        {
            var (q, area) = turns[i];
            area /= reference.Dot(q) < 0 ? -scale : scale;
            w += area * q.W;
            v += area * q.V;
        }
        return new(w, v);
    }

    public Vector3 Apply(Point3 normal)
    {
        // Normalize the rotated direction once. The common quaternion scale cancels.
        var rotated = (W * W - V.Dot(V)) * normal + (2 * V.Dot(normal)) * V + (2 * W) * V.Cross(normal);
        var n = (1 / rotated.Length()) * rotated;
        return new((float)n.X, (float)n.Y, (float)n.Z);
    }
}
