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
        // Keep the one-ring history for a tangent neighbor of a pinched
        // vertex. An open interval at another vertex still needs correction.
        bool NeedsCorrection(Hit hit)
        {
            if (Residual(mesh, hit, offsets) <= ProjectedContacts.DepthTolerance) return false;
            if (!hit.IsVertex) return true;
            var face = mesh.Faces[hit.Face];
            int i = hit.Weights.X == hit.Weights.Max ? face.A : hit.Weights.Y == hit.Weights.Max ? face.B : face.C;
            return upper[i] - lower[i] > ProjectedContacts.DepthTolerance;
        }
        if (hits.Any(NeedsCorrection))
            Refine(mesh, hits, caps, offsets, previous, NeedsCorrection);
        return offsets;
    }

    private static double Residual(Panel mesh, Hit hit, double[] offsets) =>
        hit.Depth - hit.Sign * hit.Weights.Dot(mesh.Faces[hit.Face].Sample(offsets));

    // Nearby opposite contacts constrain slope. Add their signed gradients
    // in vertex space so terms at shared vertices cancel even across a seam.
    private static void ProjectHeightDifference(Panel mesh, Hit[] hits, double[] caps, double[] trial)
    {
        double lower = double.NegativeInfinity, upper = double.NegativeInfinity;
        Hit inside = default, outside = default;
        foreach (var hit in hits)
        {
            double gap = Residual(mesh, hit, trial);
            if (hit.Sign > 0 && gap > lower) (lower, inside) = (gap, hit);
            if (hit.Sign < 0 && gap > upper) (upper, outside) = (gap, hit);
        }
        if (lower + upper > ProjectedContacts.DepthTolerance)
            Project(mesh, inside, lower + upper, caps, trial, outside);
    }

    private static bool Project(Panel mesh, Hit hit, double gap, double[] caps, double[] trial, Hit? other = null)
    {
        Span<(int Vertex, double Weight)> terms = stackalloc (int, double)[6];
        int count = 0;
        void Append(Span<(int Vertex, double Weight)> buffer, Hit h)
        {
            var face = mesh.Faces[h.Face];
            var w = h.Sign * h.Weights;
            buffer[count++] = (face.A, w.X);
            buffer[count++] = (face.B, w.Y);
            buffer[count++] = (face.C, w.Z);
        }
        Append(terms, hit);
        if (other is Hit opposite) Append(terms, opposite);
        double norm = 0;
        for (int i = 0; i < count; i++)
        {
            ref var term = ref terms[i];
            for (int j = i + 1; j < count; j++)
                if (terms[j].Vertex == term.Vertex)
                {
                    term.Weight += terms[j].Weight;
                    terms[j].Weight = 0;
                }
            if (Math.Abs(term.Weight) <= ProjectedContacts.ClipSlack ||
                Math.Sign(term.Weight) * trial[term.Vertex] >= caps[term.Vertex])
                term.Weight = 0;
            norm += term.Weight * term.Weight;
        }
        if (norm == 0) return false;
        foreach (var (i, w) in terms[..count])
            trial[i] = Math.Clamp(trial[i] + (gap / norm) * w, -caps[i], caps[i]);
        return true;
    }

    private static bool TryProject(Panel mesh, Hit[] hits, double[] caps, double[] trial)
    {
        var opposing = hits.SelectMany(h => mesh.Faces[h.Face].Ids, (h, i) => (Hit: h, Vertex: i))
            .GroupBy(t => t.Vertex, t => t.Hit)
            .Where(group => group.Any(h => h.Sign > 0) && group.Any(h => h.Sign < 0))
            .Select(group => group.ToArray()).ToArray();
        for (int pass = 0; pass < MaxProjectionPasses; pass++)
        {
            // Try the individual half-spaces first. A single projection may
            // already clear both sides without moving a distant contact.
            if (pass > 0)
                foreach (var pair in opposing)
                    ProjectHeightDifference(mesh, pair, caps, trial);
            bool changed = false;
            foreach (var hit in hits)
            {
                double gap = Residual(mesh, hit, trial);
                if (gap <= ProjectedContacts.DepthTolerance) continue;
                changed |= Project(mesh, hit, gap, caps, trial);
            }
            if (!changed) break;
        }
        return hits.All(h => Residual(mesh, h, trial) <= ProjectedContacts.DepthTolerance);
    }

    // Relax only overlapping footprints in the neighborhood of an actual pinch. Vertex
    // bounds can overlap merely because two distant contacts share a triangle.
    // A separate one-sided patch keeps its depth, even on the pinched face itself.
    private static Hit[] LocalBounds(Panel mesh, Hit[] region, double[] caps, double[]? previous)
    {
        var overlap = new double[mesh.Count];
        var budget = new Dictionary<Face, double>();
        List<Hit> bounds = [];
        List<(int Face, Footprint Inner, Footprint Outer, Point3 Weights)> samples = [];
        void Include(Hit hit, double allowance = 0)
        {
            double reach = hit.Weights.Dot(mesh.Faces[hit.Face].Sample(caps));
            bounds.Add(hit with { Depth = Math.Min(hit.Depth - allowance, reach) });
        }
        void IncludePair(int face, Footprint inner, Footprint outer, Point3 w, double peak)
        {
            double lo = inner.Gaps.Dot(w), hi = -outer.Gaps.Dot(w);
            if (lo > hi)
            {
                (lo, hi) = (hi, lo);
                // Hold the deepest point of a sloped pinch on its arrival
                // side when the previous offset is still admissible.
                if (previous != null && peak > ProjectedContacts.DepthTolerance &&
                    hi - lo >= peak - ProjectedContacts.DepthTolerance)
                {
                    double held = w.Dot(mesh.Faces[face].Sample(previous));
                    if (held >= lo - ProjectedContacts.DepthTolerance && held <= hi + ProjectedContacts.DepthTolerance)
                        lo = hi = Math.Clamp(held, lo, hi);
                }
            }
            Include(new(face, w, 1, lo, inner));
            Include(new(face, w, -1, -hi, outer));
        }

        foreach (var group in region.GroupBy(h => h.Face))
        {
            var face = mesh.Faces[group.Key];
            var outside = group.Where(h => h.Sign < 0).Select(h => h.Patch).Distinct().ToArray();
            foreach (var inner in group.Where(h => h.Sign > 0).Select(h => h.Patch).Distinct())
                foreach (var outer in outside)
                {
                    var vertices = ProjectedContacts.CommonVertices(inner, outer);
                    if (vertices.Count == 0) continue;
                    var difference = inner.Gaps + outer.Gaps;
                    double gap = vertices.Max(w => difference.Dot(w));
                    foreach (var w in vertices)
                        samples.Add((group.Key, inner, outer, w));
                    if (gap <= ProjectedContacts.DepthTolerance) continue;
                    budget[inner.Body] = Math.Max(budget.GetValueOrDefault(inner.Body), gap);
                    budget[outer.Body] = Math.Max(budget.GetValueOrDefault(outer.Body), gap);
                    overlap[face.A] = Math.Max(overlap[face.A], gap);
                    overlap[face.B] = Math.Max(overlap[face.B], gap);
                    overlap[face.C] = Math.Max(overlap[face.C], gap);
                }
        }

        // Clipping a slope across several panel triangles creates extra
        // local extrema. Only the deepest shared contact can lock history.
        foreach (var (face, inner, outer, w) in samples)
        {
            var difference = inner.Gaps + outer.Gaps;
            double peak = difference.Max - difference.Min > ProjectedContacts.DepthTolerance
                ? Math.Max(budget.GetValueOrDefault(inner.Body), budget.GetValueOrDefault(outer.Body)) : 0;
            IncludePair(face, inner, outer, w, peak);
        }

        foreach (var hit in region)
        {
            var face = mesh.Faces[hit.Face];
            // Both the incident panel and the source triangle must belong
            // to the pinch. A separate, feasible pair keeps its original bounds.
            double allowance = Math.Min(budget.GetValueOrDefault(hit.Patch.Body), face.Sample(overlap).Max);
            Include(hit, allowance);
        }
        return ProjectedContacts.Ordered(mesh, bounds).ToArray();
    }

    private static void Refine(Panel mesh, List<Hit> hits, double[] caps, double[] offsets, double[]? previous,
        Func<Hit, bool> needsCorrection)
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
        foreach (var group in ProjectedContacts.Ordered(mesh, active).GroupBy(h => Root(mesh.Faces[h.Face].A)))
        {
            var region = group.ToArray();
            if (!region.Any(needsCorrection)) continue;
            if (!TryProject(mesh, region, caps, trial))
            {
                var bounds = LocalBounds(mesh, region, caps, previous);
                offsets.CopyTo(trial, 0);
                if (!TryProject(mesh, bounds, caps, trial)) continue;
            }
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
