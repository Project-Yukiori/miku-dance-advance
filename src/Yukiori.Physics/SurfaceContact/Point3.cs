// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Yukiori.Physics.SurfaceContact;

// Keep sub-vertex gaps in double precision, including accumulated gains and squared lengths.
internal struct CompensatedSum
{
    private double high, low;
    public void Add(double value)
    {
        var s = high + value;
        low += Math.Abs(high) >= Math.Abs(value) ? (high - s) + value : (value - s) + high;
        high = s;
    }
    public readonly double Value => high + low;
    public void Square(double v)
    {
        double p = v * v;
        Add(p);
        low += Math.FusedMultiplyAdd(v, v, -p);
    }
}

internal readonly record struct Point3(double X, double Y, double Z)
{
    private const double MinMagnitude = 1e-14;

    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z);
    public static Point3 operator +(Point3 a, Point3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Point3 operator -(Point3 a, Point3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Point3 operator *(double d, Point3 a) => new(d * a.X, d * a.Y, d * a.Z);
    public double Dot(Point3 b) => X * b.X + Y * b.Y + Z * b.Z;
    public Point3 Cross(Point3 b) => new(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X);
    public double Length()
    {
        CompensatedSum squares = default;
        squares.Square(X);
        squares.Square(Y);
        squares.Square(Z);
        double root = Math.Sqrt(squares.Value);
        if (root == 0) return 0;
        double r2 = root * root;
        squares.Add(-r2);
        squares.Add(Math.FusedMultiplyAdd(-root, root, r2));
        return root + squares.Value / (2 * root);
    }
    public Point3 Unit()
    {
        double n = Length();
        if (!double.IsFinite(n) || n <= MinMagnitude) throw new InvalidDataException("degenerate geometry");
        return new(X / n, Y / n, Z / n);
    }
    public double Max => Math.Max(X, Math.Max(Y, Z));
    public double Min => Math.Min(X, Math.Min(Y, Z));
}
