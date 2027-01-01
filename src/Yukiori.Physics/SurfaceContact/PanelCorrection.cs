// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Yukiori.Physics.SurfaceContact;

internal static class PanelCorrection
{
    private const double MinGain = 1e-12, ScaleResolution = 1e-8;
    private const int FoldPasses = 3;

    private static Point3[] Shift(Point3[] p, Point3 direction, double[] offsets, double scale)
    {
        var result = new Point3[p.Length];
        for (int i = 0; i < p.Length; i++)
            result[i] = offsets[i] == 0 ? p[i] : p[i] + (offsets[i] * scale) * direction;
        return result;
    }

    // Estimate the signed angle gradient only on vertices already displaced.
    // Stop halfway between the minimum retention and the original angle.
    private static void PreserveFolds(Panel mesh, Panel.Snapshot original, Point3[] p, Point3 direction, double[] amount, double[] caps)
    {
        double step = original.Median * 1e-6;
        Point3[] q = Shift(p, direction, amount, 1);
        for (int pass = 0; pass < FoldPasses; pass++)
        {
            bool changed = false;
            for (int k = 0; k < mesh.Hinges.Length; k++)
            {
                double before = original.Angles[k];
                if (Math.Abs(before) < Panel.Crease) continue;
                var hinge = mesh.Hinges[k];
                double current = hinge.Angle(q), target = (before * Panel.Retain + before) / 2;
                if (current / before >= target / before) continue;
                double gap = target - current;
                List<(int, double)> slopes = [];
                CompensatedSum norm = default;
                foreach (int v in hinge.Vertices)
                {
                    if (amount[v] <= 0 || amount[v] >= caps[v]) continue;
                    Point3 saved = q[v];
                    q[v] = saved + step * direction;
                    double slope = Math.IEEERemainder(hinge.Angle(q) - current, 360) / step;
                    q[v] = saved;
                    if (gap * slope > 0) { slopes.Add((v, slope)); norm.Add(slope * slope); }
                }
                foreach (var (v, slope) in slopes)
                {
                    amount[v] = Math.Min(caps[v], amount[v] + gap * slope / norm.Value);
                    q[v] = p[v] + amount[v] * direction;
                    changed = true;
                }
            }
            if (!changed) break;
        }
    }

    private static double[] Spread(Panel mesh, Panel.Snapshot original, Point3[] p, Point3 direction, List<Hit> hits, double[] caps)
    {
        double radius = 3 * original.Median;
        var amount = new double[p.Length];
        var weights = new double[p.Length];
        // Stable order for tied and repeated witnesses.
        foreach (var hit in hits.Where(h => h.Depth > ProjectedContacts.DepthTolerance).OrderByDescending(h => h.Depth)
            .ThenBy(h => mesh.Faces[h.Face].A).ThenBy(h => mesh.Faces[h.Face].B).ThenBy(h => mesh.Faces[h.Face].C)
            .ThenByDescending(h => h.Weights.X).ThenByDescending(h => h.Weights.Y).ThenByDescending(h => h.Weights.Z))
        {
            var face = mesh.Faces[hit.Face];
            double rest = hit.Depth - hit.Weights.Dot(face.Sample(amount));
            if (rest <= ProjectedContacts.DepthTolerance) continue;
            // A vertex witness has an exact local solution. Spreading it again would
            // overshoot a uniform gap and disturb vertices that already have clearance.
            if (hit.Weights.Max >= 1 - ProjectedContacts.ClipSlack)
            {
                int vertex = hit.Weights.X == hit.Weights.Max ? face.A :
                    hit.Weights.Y == hit.Weights.Max ? face.B : face.C;
                amount[vertex] = Math.Min(hit.Depth, caps[vertex]);
                continue;
            }
            Point3 center = face.Blend(p, hit.Weights);
            for (int i = 0; i < p.Length; i++)
            {
                double ratio = (p[i] - center).Length() / radius;
                weights[i] = caps[i] == 0 ? 0 : Math.Pow(Math.Max(0, 1 - Math.Pow(ratio, 2)), 2);
            }
            Distribute(hit, face, rest, weights, caps, amount);
        }
        PreserveFolds(mesh, original, p, direction, amount, caps);
        return amount;
    }

    // Each pass either meets the gap or saturates at least one of the three
    // contributors. Recompute the gain using only the remaining free vertices.
    private static void Distribute(Hit hit, Face face, double rest, double[] weights, double[] caps, double[] amount)
    {
        for (int pass = 0; pass < 3 && rest > ProjectedContacts.DepthTolerance; pass++)
        {
            CompensatedSum gain = default;
            void Add(int i, double w) { if (amount[i] < caps[i]) gain.Add(w * weights[i]); }
            Add(face.A, hit.Weights.X);
            Add(face.B, hit.Weights.Y);
            Add(face.C, hit.Weights.Z);
            if (gain.Value <= MinGain) return;
            for (int i = 0; i < amount.Length; i++)
                if (weights[i] != 0) amount[i] = Math.Min(amount[i] + weights[i] * rest / gain.Value, caps[i]);
            rest = hit.Depth - hit.Weights.Dot(face.Sample(amount));
        }
    }

    // Merge constraints before choosing a direction. Each nonzero contributor
    // inherits the same bound so shared edges use a single signed displacement.
    private static double[] ResolvePinch(Panel mesh, List<Hit> hits, double[] caps, double[]? previous)
    {
        var lower = Enumerable.Repeat(double.NegativeInfinity, mesh.Count).ToArray();
        var upper = Enumerable.Repeat(double.PositiveInfinity, mesh.Count).ToArray();
        foreach (var hit in hits)
        {
            var face = mesh.Faces[hit.Face];
            void Include(int i, double weight)
            {
                if (weight <= ProjectedContacts.ClipSlack) return;
                if (hit.Sign > 0) lower[i] = Math.Max(lower[i], hit.Depth);
                else upper[i] = Math.Min(upper[i], -hit.Depth);
            }
            Include(face.A, hit.Weights.X);
            Include(face.B, hit.Weights.Y);
            Include(face.C, hit.Weights.Z);
        }

        // Limit the allowance for incompatible bounds to incident triangles.
        // Propagating it further would suppress independent nearby contacts.
        var overlap = new double[mesh.Count];
        for (int i = 0; i < mesh.Count; i++)
            overlap[i] = Math.Max(0, lower[i] - upper[i]);
        var budget = overlap.ToArray();
        foreach (var (i, j) in mesh.Edges)
        {
            budget[i] = Math.Max(budget[i], overlap[j]);
            budget[j] = Math.Max(budget[j], overlap[i]);
        }

        var offsets = new double[mesh.Count];
        for (int i = 0; i < offsets.Length; i++)
        {
            if (caps[i] == 0) continue;
            double lo = lower[i], hi = upper[i];
            double target = 0;
            if (budget[i] > 0 && double.IsFinite(lo) && double.IsFinite(hi))
            {
                target = previous?[i] ?? 0;
                lo -= budget[i];
                hi += budget[i];
            }
            double goal = Math.Clamp(target, lo, hi);
            if (Math.Abs(goal) > ProjectedContacts.DepthTolerance)
                offsets[i] = Math.Clamp(goal, -caps[i], caps[i]);
        }
        return offsets;
    }

    public static Correction Solve(Panel mesh, Point3[] p, Point3 normal, List<Hit> hits, double[] caps, double[]? previous)
    {
        int sign = hits.Find(h => h.Depth > ProjectedContacts.DepthTolerance).Sign;
        if (sign == 0) return new(p, new double[p.Length], 1);

        var original = new Panel.Snapshot(mesh, p);
        double[] offsets;
        if (hits.Any(h => h.Sign != sign && h.Depth > ProjectedContacts.DepthTolerance))
            offsets = ResolvePinch(mesh, hits, caps, previous);
        else
        {
            offsets = Spread(mesh, original, p, sign * normal, hits, caps);
            // At tangency capture the shared bound before a pinch begins. Otherwise
            // the next step would inherit different offsets on the same contact face.
            bool ReachesOpposite(Hit hit)
            {
                if (hit.Sign == sign) return false;
                double movement = hit.Weights.Dot(mesh.Faces[hit.Face].Sample(offsets));
                return movement > 0 && hit.Depth + movement >= -ProjectedContacts.DepthTolerance;
            }
            if (hits.Any(ReachesOpposite))
                offsets = ResolvePinch(mesh, hits, caps, previous);
            else if (sign < 0)
                for (int i = 0; i < offsets.Length; i++) offsets[i] = -offsets[i];
        }

        if (offsets.Any(d => !double.IsFinite(d))) throw new InvalidDataException("Invalid offset.");
        var full = Shift(p, normal, offsets, 1);
        if (original.Allows(full)) return new(full, offsets, 1);

        // Always shrink toward this pose. Previous offsets may belong to a different pose.
        double lo = 0, hi = 1;
        while (hi - lo > ScaleResolution)
        {
            double mid = (lo + hi) / 2;
            if (original.Allows(Shift(p, normal, offsets, mid))) lo = mid;
            else hi = mid;
        }
        for (int i = 0; i < offsets.Length; i++) offsets[i] *= lo;
        return new(Shift(p, normal, offsets, 1), offsets, lo);
    }
}
