// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Yukiori.Physics.SurfaceContact;

internal static class PanelRebound
{
    private const int ReleaseSteps = 32;
    private const double ReleaseEndpoint = 1e-14;

    // Linear decay in square-root space reaches zero in at most ReleaseSteps.
    // The endpoint absorbs roundoff at the final subtraction.
    private static double Release(double previous, double cap)
    {
        double remaining = Math.Sqrt(Math.Abs(previous) / cap) - 1d / ReleaseSteps;
        return remaining <= ReleaseEndpoint ? 0 : Math.CopySign(cap * remaining * remaining, previous);
    }

    public static double[]? Target(Panel mesh, List<Hit> hits, double[] caps, double[] current, double[] previous)
    {
        double[]? target = null;
        for (int i = 0; i < current.Length; i++)
        {
            if (previous[i] == 0 || (current[i] != 0 && Math.Sign(previous[i]) != Math.Sign(current[i]))) continue;
            double residual = Release(previous[i], caps[i]);
            if (Math.Abs(residual) <= Math.Abs(current[i])) continue;
            target ??= current.ToArray();
            target[i] = residual;
        }
        if (target != null && hits.Count != 0) ReserveClearance(mesh, hits, current, target);
        return target;
    }

    internal static void ReserveClearance(Panel mesh, List<Hit> hits, double[] current, double[] target)
    {
        // Reserve clearance per witness, counting only changes toward its surface.
        // A later bound can remove a helpful contribution. Take minima against the
        // same proposal so neither traversal order nor a distant contact can win.
        var factors = Enumerable.Repeat(1d, mesh.Count).ToArray();
        foreach (var hit in hits)
        {
            var face = mesh.Faces[hit.Face];
            double Approach(int i, double weight) => weight <= ProjectedContacts.ClipSlack ? 0 :
                Math.Max(0, hit.Sign * weight * (current[i] - target[i]));
            double a = Approach(face.A, hit.Weights.X);
            double b = Approach(face.B, hit.Weights.Y);
            double c = Approach(face.C, hit.Weights.Z);
            double total = a + b + c;
            if (total == 0) continue;
            double clearance = hit.Sign * hit.Weights.Dot(face.Sample(current)) - hit.Depth;
            if (clearance >= total) continue;
            double scale = Math.Max(0, clearance) / total;
            if (a > 0) factors[face.A] = Math.Min(factors[face.A], scale);
            if (b > 0) factors[face.B] = Math.Min(factors[face.B], scale);
            if (c > 0) factors[face.C] = Math.Min(factors[face.C], scale);
        }
        for (int i = 0; i < target.Length; i++)
            if (factors[i] < 1) target[i] = current[i] + factors[i] * (target[i] - current[i]);
    }
}
