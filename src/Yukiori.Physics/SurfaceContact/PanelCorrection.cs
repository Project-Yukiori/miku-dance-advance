// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Yukiori.Physics.SurfaceContact;

// Separate surfaces do not participate in a pinch. Preserve their clearance
// from the original pose even when two active contacts are incompatible.
internal sealed record LocalWriteback(Panel Mesh, double[] Caps, List<Hit> Clearances, double[]? Demand)
{
    public bool TryRound(Point3[] p, Point3[] q, Point3 normal)
    {
        for (int i = 0; i < q.Length; i++)
        {
            q[i] = new((float)q[i].X, (float)q[i].Y, (float)q[i].Z);
            if (!q[i].IsFinite || (q[i] - p[i]).Length() > Caps[i]) return false;
        }
        foreach (var hit in Clearances)
        {
            var face = Mesh.Faces[hit.Face];
            var movement = new Point3((q[face.A] - p[face.A]).Dot(normal), (q[face.B] - p[face.B]).Dot(normal),
                (q[face.C] - p[face.C]).Dot(normal));
            if (hit.Sign * hit.Weights.Dot(movement) < hit.Depth) return false;
        }
        return true;
    }
}

internal static class PanelCorrection
{
    private const double MinGain = 1e-12, ScaleResolution = 1e-8;
    private const int FoldPasses = 3;

    private static Point3[] Shift(Point3[] p, Point3 direction, double[] offsets)
    {
        var result = new Point3[p.Length];
        for (int i = 0; i < p.Length; i++)
            result[i] = offsets[i] == 0 ? p[i] : p[i] + offsets[i] * direction;
        return result;
    }

    // Estimate the signed angle gradient only on vertices already displaced.
    // Stop halfway between the minimum retention and the original angle.
    private static void PreserveFolds(Panel mesh, Panel.Snapshot original, Point3[] p, Point3 direction, double[] amount, double[] caps)
    {
        double step = original.Median * 1e-6;
        Point3[] q = Shift(p, direction, amount);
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

    private static void Spread(Panel mesh, Panel.Snapshot original, Point3[] p, Point3 direction,
        List<Hit> hits, double[] caps, double[] amount)
    {
        double radius = 3 * original.Median;
        var weights = new double[p.Length];
        // Stable order for tied and repeated witnesses.
        foreach (var hit in ProjectedContacts.Ordered(mesh, hits.Where(h => h.Depth > ProjectedContacts.DepthTolerance)))
        {
            var face = mesh.Faces[hit.Face];
            // Only the three contributing corners can close this gap. Feeding
            // unreachable depth into the radial falloff bends distant edges
            // and the subsequent geometric limit shrinks the entire sheet.
            double depth = Math.Min(hit.Depth, hit.Weights.Dot(face.Sample(caps)));
            double rest = depth - hit.Weights.Dot(face.Sample(amount));
            if (rest <= ProjectedContacts.DepthTolerance) continue;
            // A vertex witness has an exact local solution. Spreading it again would
            // overshoot a uniform gap and disturb vertices that already have clearance.
            if (hit.IsVertex)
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
            // On mixed-resolution panels the median radius can miss some or all
            // of the actual support. Fall back to the local contact gradient there.
            bool Excluded(int i, double contribution) =>
                contribution > ProjectedContacts.ClipSlack && amount[i] < caps[i] && weights[i] <= MinGain;
            if (Excluded(face.A, hit.Weights.X) || Excluded(face.B, hit.Weights.Y) || Excluded(face.C, hit.Weights.Z))
            {
                Array.Clear(weights);
                weights[face.A] = Math.Max(0, hit.Weights.X);
                weights[face.B] = Math.Max(0, hit.Weights.Y);
                weights[face.C] = Math.Max(0, hit.Weights.Z);
            }
            Distribute(hit with { Depth = depth }, face, rest, weights, caps, amount);
        }
        PreserveFolds(mesh, original, p, direction, amount, caps);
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

    public static Correction Solve(Panel mesh, Point3[] p, Point3 normal, List<Hit> hits, double[] caps,
        double[]? previous, bool rebound, LocalWriteback? writeback = null, bool holdRelease = false)
    {
        int sign = hits.Find(h => h.Depth > ProjectedContacts.DepthTolerance).Sign;
        bool release = rebound && previous != null && previous.Any(d => d != 0);
        if (sign == 0 && !release) return new(p, new double[p.Length], 1);

        var original = new Panel.Snapshot(mesh, p);
        var current = sign == 0 ? new Correction(p, new double[p.Length], 1) :
            Contact(mesh, original, p, normal, hits, caps, previous, sign, rebound);
        if (release && PanelRebound.Target(mesh, hits, caps, current.Offsets, previous!, holdRelease) is { } target)
            current = Limit(original, p, normal, target, current);
        if (writeback == null) return current;
        bool changed = false;
        if (writeback.Demand is { } demand)
        {
            // An exactly blocked load has zero accepted motion. Remember
            // the demand separately without seeding release or pinch history.
            changed = PanelRebound.LimitRise(mesh, hits, caps, sign, demand, previous, current.Offsets);
            current.Offsets.CopyTo(demand, 0);
        }
        if (writeback.Clearances.Count != 0)
            changed |= PanelRebound.ReserveClearance(mesh, writeback.Clearances, new double[mesh.Count], current.Offsets);

        // Growth and clearance can change relative travel at a hinge.
        // Repair it in double precision before searching for a rounded result.
        if (changed && sign != 0 && CanRecover(hits, sign, current.Offsets))
        {
            var limited = LimitContact(mesh, original, p, normal, current.Offsets);
            current = limited with { Scale = limited.Scale * current.Scale };
        }

        var rounded = Limit(original, p, normal, current.Offsets, writeback: writeback);
        return rounded with { Scale = rounded.Scale * current.Scale };
    }

    private static Correction Contact(Panel mesh, Panel.Snapshot original, Point3[] p, Point3 normal,
        List<Hit> hits, double[] caps, double[]? previous, int sign, bool rebound)
    {
        double[] offsets;
        if (hits.Any(h => h.Sign != sign && h.Depth > ProjectedContacts.DepthTolerance))
            offsets = OpposingContacts.Resolve(mesh, hits, caps, previous, rebound);
        else
        {
            offsets = new double[p.Length];
            if (rebound) ProjectedContacts.SeedSupports(mesh, p, hits, caps, sign, offsets);
            Spread(mesh, original, p, sign * normal, hits, caps, offsets);
            // At tangency capture the shared bound before a pinch begins. Otherwise
            // the next step would inherit different offsets on the same contact face.
            bool ReachesOpposite(Hit hit)
            {
                if (hit.Sign == sign) return false;
                double movement = hit.Weights.Dot(mesh.Faces[hit.Face].Sample(offsets));
                return movement > 0 && hit.Depth + movement >= -ProjectedContacts.DepthTolerance;
            }
            if (hits.Any(ReachesOpposite))
                offsets = OpposingContacts.Resolve(mesh, hits, caps, previous, rebound);
            else if (sign < 0)
                for (int i = 0; i < offsets.Length; i++) offsets[i] = -offsets[i];
        }

        if (offsets.Any(d => !double.IsFinite(d))) throw new InvalidDataException("Invalid offset.");
        return CanRecover(hits, sign, offsets)
            ? LimitContact(mesh, original, p, normal, offsets)
            : Limit(original, p, normal, offsets);
    }

    // Preserve the coupled solution for pinches, sweeps and opposing tails.
    private static bool CanRecover(List<Hit> hits, int sign, double[] offsets) =>
        !hits.Any(h => h.IsSwept || h.Sign != sign) && !offsets.Any(d => sign * d < 0);

    private static Correction LimitContact(Panel mesh, Panel.Snapshot original, Point3[] p, Point3 normal,
        double[] offsets)
    {
        var accepted = Limit(original, p, normal, offsets);
        if (accepted.Scale == 1) return accepted;

        try
        {
            return RecoverContact(mesh, original, p, normal, offsets, accepted);
        }
        catch (InvalidDataException)
        {
            // The full proposal can collapse a hinge that the uniform search
            // never visited because an earlier edge already failed.
            return accepted;
        }
    }

    private static Correction RecoverContact(Panel mesh, Panel.Snapshot original, Point3[] p, Point3 normal,
        double[] offsets, Correction accepted)
    {
        var trial = Shift(p, normal, offsets);
        var target = offsets.ToArray();
        var next = new double[offsets.Length];

        // Rigid translation preserves lengths and angles. Keep the smallest
        // shared displacement and shrink only the differences from it.
        void Constrain(ReadOnlySpan<int> vertices, int index, Func<int, Point3[], bool> allows)
        {
            double anchor = target[vertices[0]];
            foreach (int v in vertices)
                if (Math.Abs(target[v]) < Math.Abs(anchor)) anchor = target[v];
            double Blend(int i, double scale) => anchor + (target[i] - anchor) * scale;
            double lo = 0, hi = 1;
            while (hi - lo > ScaleResolution)
            {
                double mid = (lo + hi) / 2;
                foreach (int i in vertices)
                    trial[i] = p[i] + Blend(i, mid) * normal;
                if (allows(index, trial)) lo = mid;
                else hi = mid;
            }
            foreach (int i in vertices)
            {
                trial[i] = p[i] + target[i] * normal;
                double bound = Blend(i, lo);
                if (Math.Abs(bound) < Math.Abs(accepted.Offsets[i])) bound = accepted.Offsets[i];
                if (Math.Abs(bound) < Math.Abs(next[i])) next[i] = bound;
            }
        }

        // Neighboring constraints can share a corner. Merge bounds against
        // the same proposal, then propagate at most one pass per moving point.
        int passes = offsets.Count(d => d != 0);
        for (int pass = 0; pass < passes; pass++)
        {
            target.CopyTo(next, 0);
            for (int k = 0; k < mesh.Edges.Length; k++)
            {
                var (a, b) = mesh.Edges[k];
                if (target[a] == target[b] || original.AllowsEdge(k, trial)) continue;
                Constrain([a, b], k, original.AllowsEdge);
            }
            for (int k = 0; k < mesh.Hinges.Length; k++)
            {
                if (original.AllowsHinge(k, trial)) continue;
                Constrain(mesh.Hinges[k].Vertices, k, original.AllowsHinge);
            }
            if (target.AsSpan().SequenceEqual(next)) break;
            (target, next) = (next, target);
            for (int i = 0; i < target.Length; i++) trial[i] = p[i] + target[i] * normal;
        }

        // Recheck all constraints, including face orientation. If the local
        // iterations did not converge, retain at least the uniform solution.
        return Limit(original, p, normal, target, accepted);
    }

    // Scale records the common contact factor before local recovery. Only
    // excess over the accepted solution may shrink during recovery or release.
    private static Correction Limit(Panel.Snapshot original, Point3[] p, Point3 normal,
        double[] target, Correction? contact = null, LocalWriteback? writeback = null)
    {
        bool Allows(Point3[] q) => (writeback == null || writeback.TryRound(p, q, normal)) && original.Allows(q);

        var full = Shift(p, normal, target);
        if (Allows(full)) return new(full, target, contact?.Scale ?? 1);

        var trial = new double[target.Length];
        void Interpolate(double scale)
        {
            for (int i = 0; i < trial.Length; i++)
            {
                double start = contact?.Offsets[i] ?? 0;
                trial[i] = start + scale * (target[i] - start);
            }
        }

        var accepted = contact?.Positions ?? p;
        double lo = 0, hi = 1;
        while (hi - lo > ScaleResolution)
        {
            double mid = (lo + hi) / 2;
            Interpolate(mid);
            var candidate = Shift(p, normal, trial);
            if (Allows(candidate))
            {
                lo = mid;
                accepted = candidate;
            }
            else hi = mid;
        }
        if (lo == 0 && contact != null) return contact;
        Interpolate(lo);
        return new(accepted, trial, contact?.Scale ?? lo);
    }
}
