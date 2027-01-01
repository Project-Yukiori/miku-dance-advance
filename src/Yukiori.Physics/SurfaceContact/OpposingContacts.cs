// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Yukiori.Physics.SurfaceContact;

internal static class OpposingContacts
{
    private const int MaxProjectionPasses = 64;

    // Conservative vertex intervals give a stable starting pose and a local
    // history fallback. They can conflict even when the actual contacts do not.
    public static double[] Resolve(Panel mesh, List<Hit> hits, double[] caps, double[]? previous)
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
        if (hits.Any(h => Residual(mesh, h, offsets) > ProjectedContacts.DepthTolerance))
            Refine(mesh, hits, caps, offsets);
        return offsets;
    }

    private static double Residual(Panel mesh, Hit hit, double[] offsets) =>
        hit.Depth - hit.Sign * hit.Weights.Dot(mesh.Faces[hit.Face].Sample(offsets));

    // Two nearby opposing witnesses have nearly opposite gradients. Their sum
    // directly constrains the height difference, avoiding slow alternating steps
    // that mainly translate the face and barely change its slope.
    private static void ProjectHeightDifference(Face face, Hit[] hits, double[] caps, double[] trial)
    {
        var sample = face.Sample(trial);
        double lower = double.NegativeInfinity, upper = double.NegativeInfinity;
        Point3 inside = default, outside = default;
        foreach (var hit in hits)
        {
            double gap = hit.Depth - hit.Sign * hit.Weights.Dot(sample);
            if (hit.Sign > 0 && gap > lower) (lower, inside) = (gap, hit.Weights);
            if (hit.Sign < 0 && gap > upper) (upper, outside) = (gap, hit.Weights);
        }
        if (lower + upper > ProjectedContacts.DepthTolerance)
            Project(face, inside - outside, lower + upper, caps, trial);
    }

    private static bool Project(Face face, Point3 gradient, double gap, double[] caps, double[] trial)
    {
        double Free(int i, double weight) =>
            Math.Abs(weight) > ProjectedContacts.ClipSlack && Math.Sign(weight) * trial[i] < caps[i] ? weight : 0;
        Point3 w = new(Free(face.A, gradient.X), Free(face.B, gradient.Y), Free(face.C, gradient.Z));
        double norm = w.Dot(w);
        if (norm == 0) return false;
        var delta = (gap / norm) * w;
        trial[face.A] = Math.Clamp(trial[face.A] + delta.X, -caps[face.A], caps[face.A]);
        trial[face.B] = Math.Clamp(trial[face.B] + delta.Y, -caps[face.B], caps[face.B]);
        trial[face.C] = Math.Clamp(trial[face.C] + delta.Z, -caps[face.C], caps[face.C]);
        return true;
    }

    // Project onto the actual barycentric half-spaces. Only accept a solution
    // once every witness in its connected contact region is satisfied. A true
    // pinch elsewhere on the panel must not discard this region's correction.
    private static void Refine(Panel mesh, List<Hit> hits, double[] caps, double[] offsets)
    {
        var parent = Enumerable.Range(0, mesh.Count).ToArray();
        int Root(int i)
        {
            while (parent[i] != i) i = parent[i] = parent[parent[i]];
            return i;
        }

        var active = hits.Where(h => h.Depth + h.Weights.Dot(mesh.Faces[h.Face].Sample(caps)) > 0).ToArray();
        foreach (var hit in active)
        {
            var face = mesh.Faces[hit.Face];
            parent[Root(face.B)] = Root(face.A);
            parent[Root(face.C)] = Root(face.A);
        }

        var trial = offsets.ToArray();
        foreach (var region in ProjectedContacts.Ordered(mesh, active).GroupBy(h => Root(mesh.Faces[h.Face].A)))
        {
            if (region.All(h => Residual(mesh, h, offsets) <= ProjectedContacts.DepthTolerance)) continue;
            var opposing = region.GroupBy(h => h.Face)
                .Where(group => group.Any(h => h.Sign > 0) && group.Any(h => h.Sign < 0))
                .Select(group => (Face: mesh.Faces[group.Key], Hits: group.ToArray())).ToArray();
            for (int pass = 0; pass < MaxProjectionPasses; pass++)
            {
                foreach (var pair in opposing)
                    ProjectHeightDifference(pair.Face, pair.Hits, caps, trial);
                bool changed = false;
                foreach (var hit in region)
                {
                    double gap = Residual(mesh, hit, trial);
                    if (gap <= ProjectedContacts.DepthTolerance) continue;
                    changed |= Project(mesh.Faces[hit.Face], hit.Sign * hit.Weights, gap, caps, trial);
                }
                if (!changed) break;
            }
            if (region.Any(h => Residual(mesh, h, trial) > ProjectedContacts.DepthTolerance)) continue;
            foreach (var hit in region)
            {
                var face = mesh.Faces[hit.Face];
                offsets[face.A] = trial[face.A];
                offsets[face.B] = trial[face.B];
                offsets[face.C] = trial[face.C];
            }
        }
    }
}
