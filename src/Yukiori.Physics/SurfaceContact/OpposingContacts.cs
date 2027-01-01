// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Yukiori.Physics.SurfaceContact;

internal static class OpposingContacts
{
    private const int MaxProjectionPasses = 64;
    // Leave room for the search, the accepted projection and subsequent
    // projections to accumulate roundoff within the contact tolerance.
    private const double ProjectionTolerance = ProjectedContacts.DepthTolerance / 4;

    // Conservative vertex intervals give a stable starting pose and a local
    // history fallback. They can conflict even when the actual contacts do not.
    public static double[] Resolve(Panel mesh, List<Hit> hits, double[] caps, double[]? previous,
        bool retainNeighbors)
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

        // Vertex intervals can also conflict for disjoint footprints.
        // Reuse history only around an actual overlap, never merely because
        // an earlier frame supplied offsets.
        var active = hits.Where(h => h.Depth + h.Weights.Dot(mesh.Faces[h.Face].Sample(caps)) > 0).ToArray();
        var envelope = ProjectedContacts.Envelope(active).ToArray();
        var held = new bool[mesh.Count];
        if (previous != null)
        {
            foreach (var (first, opposite, _) in envelope)
            {
                if (opposite is not Hit other || first.Depth + other.Depth <= ProjectedContacts.DepthTolerance) continue;
                var face = mesh.Faces[first.Face];
                held[face.A] = held[face.B] = held[face.C] = true;
            }
            if (retainNeighbors)
            {
                // A pressure at the rim of the pinch shares its conflict budget.
                // Do not keep an unrelated free tail alive or propagate past one edge.
                var pinched = held.ToArray();
                foreach (var (i, j) in mesh.Edges)
                {
                    if (pinched[i] && (lower[j] > 0 || upper[j] < 0)) held[j] = true;
                    if (pinched[j] && (lower[i] > 0 || upper[i] < 0)) held[i] = true;
                }
            }
        }

        var offsets = new double[mesh.Count];
        for (int i = 0; i < offsets.Length; i++)
        {
            if (caps[i] == 0) continue;
            double lo = lower[i], hi = upper[i];
            double target = 0;
            if (budget[i] > 0 && double.IsFinite(lo) && double.IsFinite(hi))
            {
                if (held[i]) target = previous![i];
                lo -= budget[i];
                hi += budget[i];
            }
            double goal = Math.Clamp(target, lo, hi);
            if (Math.Abs(goal) > ProjectedContacts.DepthTolerance)
                offsets[i] = Math.Clamp(goal, -caps[i], caps[i]);
        }
        // Both source polygons may fully cover the panel. Their original
        // vertices alone cannot witness a missed interior crossing.
        var missed = new HashSet<int>();
        foreach (var (first, opposite, _) in envelope)
        {
            if (first.IsVertex || opposite is not Hit other ||
                first.Depth + other.Depth > ProjectedContacts.DepthTolerance) continue;
            if (Math.Max(Residual(mesh, first, offsets), Residual(mesh, other, offsets)) > ProjectedContacts.DepthTolerance)
                missed.Add(first.Face);
        }
        // Keep the one-ring history for a tangent neighbor of a pinched
        // vertex. An open interval at another vertex still needs correction.
        bool NeedsCorrection(Hit hit)
        {
            if (missed.Contains(hit.Face)) return true;
            if (Residual(mesh, hit, offsets) <= ProjectedContacts.DepthTolerance) return false;
            if (!hit.IsVertex) return true;
            var face = mesh.Faces[hit.Face];
            int i = hit.Weights.X == hit.Weights.Max ? face.A : hit.Weights.Y == hit.Weights.Max ? face.B : face.C;
            return upper[i] - lower[i] > ProjectedContacts.DepthTolerance;
        }
        if (active.Any(NeedsCorrection))
            Refine(mesh, active, envelope, caps, offsets, previous, NeedsCorrection);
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
        if (lower + upper > ProjectionTolerance)
        {
            Project(mesh, inside, lower + upper, caps, trial, outside);
            if (inside.Face != outside.Face) return;
            // Eliminate one shared vertex at a time. A saturated corner can
            // otherwise leave two almost parallel constraints on the free edge.
            void Eliminate(double a, double b)
            {
                if (Math.Min(a, b) <= ProjectedContacts.ClipSlack) return;
                double gap = b * Residual(mesh, inside, trial) + a * Residual(mesh, outside, trial);
                if (gap > (a + b) * ProjectionTolerance)
                    Project(mesh, inside with { Weights = b * inside.Weights - a * outside.Weights }, gap, caps, trial);
            }
            Eliminate(inside.Weights.X, outside.Weights.X);
            Eliminate(inside.Weights.Y, outside.Weights.Y);
            Eliminate(inside.Weights.Z, outside.Weights.Z);
        }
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
                if (gap <= ProjectionTolerance) continue;
                changed |= Project(mesh, hit, gap, caps, trial);
            }
            if (!changed) break;
        }
        return hits.All(h => Residual(mesh, h, trial) <= ProjectionTolerance);
    }

    // Rebuild each interval at its own position. Retain single-sided
    // witnesses outside a pinch, even on the very same source triangle.
    private sealed record Constraints(Hit[] Local, Hit[]? Fallback, Hit[] Requests, bool HoldsPeak);

    private static Constraints LocalBounds(Panel mesh, Witness[] samples, double[] caps, double[]? previous,
        bool holdSlopes = true)
    {
        var budget = new Dictionary<Face, double>();
        var overlap = new double[mesh.Count];
        bool holdsPeak = false;
        foreach (var (first, opposite, _) in samples)
        {
            if (opposite is not Hit other) continue;
            double gap = first.Depth + other.Depth;
            if (gap <= ProjectedContacts.DepthTolerance) continue;
            budget[first.Patch.Body] = Math.Max(budget.GetValueOrDefault(first.Patch.Body), gap);
            budget[other.Patch.Body] = Math.Max(budget.GetValueOrDefault(other.Patch.Body), gap);
            foreach (int i in mesh.Faces[first.Face].Ids) overlap[i] = Math.Max(overlap[i], gap);
        }

        List<Hit> bounds = [], relaxed = [];
        List<Hit> requests = [];
        void Include(Hit hit, double allowance = 0)
        {
            double reach = hit.Weights.Dot(mesh.Faces[hit.Face].Sample(caps));
            bounds.Add(hit with { Depth = Math.Min(hit.Depth, reach) });
            relaxed.Add(hit with { Depth = Math.Min(hit.Depth - allowance, reach) });
            if (allowance > 0) requests.Add(bounds[^1]);
        }
        foreach (var (first, opposite, crease) in samples)
        {
            var face = mesh.Faces[first.Face];
            if (opposite is not Hit other)
            {
                // Offset footprints can require incompatible slopes immediately
                // outside a pinch. Only retry with an allowance if exact bounds fail.
                Include(first, Math.Min(budget.GetValueOrDefault(first.Patch.Body), face.Sample(overlap).Max));
                continue;
            }

            double lo = first.Depth, hi = -other.Depth;
            if (lo > hi)
            {
                (lo, hi) = (hi, lo);
                // A clipped slope may have several local peaks. Hold the
                // arrival side only at the deepest shared contact.
                var difference = first.Patch.Gaps + other.Patch.Gaps;
                double peak = Math.Max(budget.GetValueOrDefault(first.Patch.Body), budget.GetValueOrDefault(other.Patch.Body));
                if (previous != null && (crease || (holdSlopes && difference.Max - difference.Min > ProjectedContacts.DepthTolerance)) &&
                    hi - lo >= peak - ProjectedContacts.DepthTolerance)
                {
                    double held = first.Weights.Dot(face.Sample(previous));
                    // Zero carries no arrival side on first contact.
                    if (Math.Abs(held) > ProjectedContacts.DepthTolerance &&
                        held >= lo - ProjectedContacts.DepthTolerance && held <= hi + ProjectedContacts.DepthTolerance)
                    {
                        lo = hi = Math.Clamp(held, lo, hi);
                        holdsPeak = true;
                    }
                }
            }
            Include(first with { Depth = lo });
            Include(other with { Depth = -hi });
        }
        // Start with the witnesses that can move most independently
        // of the pinched area under the actual per-vertex caps.
        double Freedom(Hit hit)
        {
            var limits = mesh.Faces[hit.Face].Sample(caps);
            double freedom = double.PositiveInfinity;
            foreach (var (first, opposite, _) in samples)
                if (first.Face == hit.Face && opposite is Hit other && first.Depth + other.Depth > 0)
                    freedom = Math.Min(freedom, Range(hit.Weights - first.Weights, limits));
            return freedom;
        }
        return new(ProjectedContacts.Ordered(mesh, bounds).ToArray(),
            requests.Count > 0 ? ProjectedContacts.Ordered(mesh, relaxed).ToArray() : null,
            ProjectedContacts.Ordered(mesh, requests).OrderByDescending(Freedom).ToArray(), holdsPeak);
    }

    private static double Range(Point3 d, Point3 limits) =>
        Math.Abs(d.X) * limits.X + Math.Abs(d.Y) * limits.Y + Math.Abs(d.Z) * limits.Z;

    private static bool Incompatible(Hit hit, Hit other, Point3 limits)
    {
        return other.Sign != hit.Sign && other.Face == hit.Face &&
            hit.Depth + other.Depth > Range(hit.Weights - other.Weights, limits) + ProjectedContacts.DepthTolerance;
    }

    // A single tight cap can make the full set infeasible. Recover each
    // remaining pressure independently, without giving back accepted depth.
    private static void Recover(Panel mesh, Hit[] requests, Hit[] fallback, double[] caps, double[] trial)
    {
        var candidate = trial.ToArray();
        var constraints = new Hit[fallback.Length + requests.Length];
        fallback.CopyTo(constraints, 0);
        for (int i = 0; i < requests.Length; i++)
        {
            var hit = requests[i];
            double achieved = hit.Depth - Math.Max(0, Residual(mesh, hit, trial));
            constraints[fallback.Length + i] = hit with { Depth = achieved };
        }
        for (int i = 0; i < requests.Length; i++)
        {
            var hit = requests[i];
            if (Residual(mesh, hit, trial) <= ProjectionTolerance) continue;
            var limits = mesh.Faces[hit.Face].Sample(caps);
            // Almost coincident opposing edges can require a slope outside
            // the caps. Do not choose a winner based on traversal order.
            if (requests.Any(other => Incompatible(hit, other, limits))) continue;
            int index = fallback.Length + i;
            double lo = constraints[index].Depth, hi = hit.Depth;
            double goal = hi;
            while (hi - lo > ProjectionTolerance)
            {
                trial.CopyTo(candidate, 0);
                constraints[index] = hit with { Depth = goal };
                if (TryProject(mesh, constraints, caps, candidate))
                {
                    candidate.CopyTo(trial, 0);
                    lo = goal;
                }
                else hi = goal;
                goal = lo / 2 + hi / 2;
                if (goal <= lo || goal >= hi) break;
            }
            // Bisection accepts a goal within the projection tolerance.
            // Preserve the depth actually attained, not a larger trial goal.
            double attained = hit.Sign * hit.Weights.Dot(mesh.Faces[hit.Face].Sample(trial));
            constraints[index] = hit with { Depth = Math.Min(lo, attained) };
        }
    }

    private static bool RetryLocal(Panel mesh, Witness[] samples, double[] caps, double[]? previous,
        double[] offsets, double[] trial)
    {
        bool Retry(Hit[] constraints)
        {
            offsets.CopyTo(trial, 0);
            return TryProject(mesh, constraints, caps, trial);
        }

        var constraints = LocalBounds(mesh, samples, caps, previous);
        if (Retry(constraints.Local)) return true;
        if (constraints.HoldsPeak)
        {
            // Prefer a feasible layer over independent planar history locks.
            // Keep sharp creases anchored regardless of the displacement caps.
            constraints = LocalBounds(mesh, samples, caps, previous, holdSlopes: false);
            if (Retry(constraints.Local)) return true;
        }
        if (constraints.Fallback != null && Retry(constraints.Fallback))
        {
            Recover(mesh, constraints.Requests, constraints.Fallback, caps, trial);
            return true;
        }
        if (constraints.HoldsPeak) return false;
        offsets.CopyTo(trial, 0);
        Recover(mesh, constraints.Local, [], caps, trial);
        return true;
    }

    private static void Refine(Panel mesh, Hit[] active, Witness[] envelope, double[] caps, double[] offsets,
        double[]? previous, Func<Hit, bool> needsCorrection)
    {
        var parent = Enumerable.Range(0, mesh.Count).ToArray();
        int Root(int i)
        {
            while (parent[i] != i) i = parent[i] = parent[parent[i]];
            return i;
        }

        foreach (var hit in active)
        {
            var face = mesh.Faces[hit.Face];
            parent[Root(face.B)] = Root(face.A);
            parent[Root(face.C)] = Root(face.A);
        }

        int Region(Hit h) => Root(mesh.Faces[h.Face].A);
        var witnesses = envelope.ToLookup(w => Region(w.First));
        var trial = offsets.ToArray();
        foreach (var group in ProjectedContacts.Ordered(mesh, active).GroupBy(Region))
        {
            var region = group.ToArray();
            if (!region.Any(needsCorrection)) continue;
            if (!TryProject(mesh, region, caps, trial) &&
                !RetryLocal(mesh, witnesses[group.Key].ToArray(), caps, previous, offsets, trial)) continue;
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
