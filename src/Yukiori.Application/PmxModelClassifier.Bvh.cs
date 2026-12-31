// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Yukiori.Formats;

namespace Yukiori.Application;

public static partial class PmxModelClassifier
{
    private const int BvhMaxLeafSize = 8;
    private const int BvhMaxDepth = 36;
    private const float CeilingElevationSinThreshold = 0.6427876f; // sin(40 deg)

    private static readonly Vector3[] UpperHemisphereRays = CreateUpperHemisphereRays(64);
    private static readonly Vector3[] HorizontalRays = CreateHorizontalRays(16);

    private readonly record struct EnclosureProbeResult(
        bool HasFloor,
        float EstimatedFloorY,
        float UpperHemisphereHitRatio,
        float CeilingHitRatio,
        float WallHitRatio,
        bool FloorWasBackface,
        float BackfaceHitRatio);

    private readonly struct BvhNode
    {
        public readonly Vector3 Min;
        public readonly Vector3 Max;
        public readonly int Next;
        public readonly int Start;
        public readonly int Count;

        public BvhNode(Vector3 min, Vector3 max, int next, int start, int count)
        {
            Min = min;
            Max = max;
            Next = next;
            Start = start;
            Count = count;
        }
    }

    private sealed class CompactPmxBvh
    {
        private readonly IReadOnlyList<PmxVertex> _vertices;
        private readonly IReadOnlyList<PmxTriangle> _faces;
        private readonly uint[] _orderedFaces;
        private readonly BvhNode[] _nodes;

        public bool IsEmpty => _nodes.Length == 0;

        private CompactPmxBvh(
            IReadOnlyList<PmxVertex> vertices,
            IReadOnlyList<PmxTriangle> faces,
            uint[] orderedFaces,
            BvhNode[] nodes)
        {
            _vertices = vertices;
            _faces = faces;
            _orderedFaces = orderedFaces;
            _nodes = nodes;
        }

        public static CompactPmxBvh Build(PmxModel model, in GeometrySummary geometry)
        {
            IReadOnlyList<PmxVertex> vertices = model.Vertices ?? [];
            IReadOnlyList<PmxTriangle> faces = model.Faces ?? [];

            int estimatedCount = 0;
            for (int si = 0; si < geometry.Slices.Length; si++)
            {
                MaterialSlice slice = geometry.Slices[si];
                if (slice.IsExcludedSkybox || (geometry.HasOpaqueNonSkyboxTriangles && !slice.Opaque))
                    continue;
                estimatedCount += slice.FaceCount;
            }

            if (estimatedCount == 0)
                return new CompactPmxBvh(vertices, faces, [], []);

            var triMin = new Vector3[estimatedCount];
            var triMax = new Vector3[estimatedCount];
            var triCentroid = new Vector3[estimatedCount];
            var packedFaces = new uint[estimatedCount];
            int count = 0;

            for (int si = 0; si < geometry.Slices.Length; si++)
            {
                MaterialSlice slice = geometry.Slices[si];
                if (slice.IsExcludedSkybox || (geometry.HasOpaqueNonSkyboxTriangles && !slice.Opaque))
                    continue;

                uint bothBit = slice.BothFaces ? 0x8000_0000u : 0u;
                int endFace = slice.StartFace + slice.FaceCount;
                for (int fi = slice.StartFace; fi < endFace; fi++)
                {
                    if (!TryGetValidTriangle(vertices, faces[fi], out Vector3 a, out Vector3 b, out Vector3 c, out _, out _))
                        continue;

                    triMin[count] = Vector3.Min(a, Vector3.Min(b, c));
                    triMax[count] = Vector3.Max(a, Vector3.Max(b, c));
                    triCentroid[count] = SafeTriangleCenter(a, b, c);
                    packedFaces[count] = (uint)fi | bothBit;
                    count++;
                }
            }

            if (count == 0)
                return new CompactPmxBvh(vertices, faces, [], []);

            var perm = new int[count];
            for (int i = 0; i < count; i++)
                perm[i] = i;

            var nodeList = new List<BvhNode>(Math.Max(16, (count / BvhMaxLeafSize) * 2 + 1));
            BuildRecursive(perm, triMin, triMax, triCentroid, 0, count, depth: 0, nodeList);

            var orderedFaces = new uint[count];
            for (int i = 0; i < count; i++)
                orderedFaces[i] = packedFaces[perm[i]];

            return new CompactPmxBvh(vertices, faces, orderedFaces, nodeList.ToArray());
        }

        private static int BuildRecursive(
            int[] perm,
            Vector3[] triMin,
            Vector3[] triMax,
            Vector3[] triCentroid,
            int start,
            int count,
            int depth,
            List<BvhNode> nodes)
        {
            int nodeIndex = nodes.Count;
            nodes.Add(default);

            var bMin = new Vector3(float.PositiveInfinity);
            var bMax = new Vector3(float.NegativeInfinity);
            var cMin = new Vector3(float.PositiveInfinity);
            var cMax = new Vector3(float.NegativeInfinity);

            int end = start + count;
            for (int i = start; i < end; i++)
            {
                int id = perm[i];
                bMin = Vector3.Min(bMin, triMin[id]);
                bMax = Vector3.Max(bMax, triMax[id]);
                Vector3 c = triCentroid[id];
                cMin = Vector3.Min(cMin, c);
                cMax = Vector3.Max(cMax, c);
            }

            if (count <= BvhMaxLeafSize || depth >= BvhMaxDepth)
            {
                int nextIndex = nodeIndex + 1;
                nodes[nodeIndex] = new BvhNode(bMin, bMax, nextIndex, start, count);
                return nextIndex;
            }

            double dx = (double)cMax.X - cMin.X;
            double dy = (double)cMax.Y - cMin.Y;
            double dz = (double)cMax.Z - cMin.Z;
            int axis = dx >= dy && dx >= dz ? 0 : (dy >= dz ? 1 : 2);
            double extent = axis == 0 ? dx : axis == 1 ? dy : dz;

            int leftCount;
            if (!double.IsFinite(extent) || extent <= 1e-6)
            {
                leftCount = count / 2;
            }
            else
            {
                float mid = (float)(axis switch
                {
                    0 => 0.5 * ((double)cMin.X + cMax.X),
                    1 => 0.5 * ((double)cMin.Y + cMax.Y),
                    _ => 0.5 * ((double)cMin.Z + cMax.Z),
                });

                int split = start;
                if (axis == 0)
                {
                    for (int i = start; i < end; i++)
                    {
                        if (triCentroid[perm[i]].X < mid)
                        {
                            (perm[split], perm[i]) = (perm[i], perm[split]);
                            split++;
                        }
                    }
                }
                else if (axis == 1)
                {
                    for (int i = start; i < end; i++)
                    {
                        if (triCentroid[perm[i]].Y < mid)
                        {
                            (perm[split], perm[i]) = (perm[i], perm[split]);
                            split++;
                        }
                    }
                }
                else
                {
                    for (int i = start; i < end; i++)
                    {
                        if (triCentroid[perm[i]].Z < mid)
                        {
                            (perm[split], perm[i]) = (perm[i], perm[split]);
                            split++;
                        }
                    }
                }

                leftCount = split - start;
                if (leftCount == 0 || leftCount == count)
                    leftCount = count / 2;
            }

            BuildRecursive(perm, triMin, triMax, triCentroid, start, leftCount, depth + 1, nodes);
            int nextAfterSubtree = BuildRecursive(perm, triMin, triMax, triCentroid, start + leftCount, count - leftCount, depth + 1, nodes);
            nodes[nodeIndex] = new BvhNode(bMin, bMax, nextAfterSubtree, 0, 0);
            return nextAfterSubtree;
        }

        public bool Raycast(
            Vector3 origin,
            Vector3 direction,
            float tMin,
            float tMax,
            out float hitDistance,
            out Vector3 hitNormal,
            out bool hitBackface)
        {
            hitDistance = 0f;
            hitNormal = Vector3.Zero;
            hitBackface = false;
            if (_nodes.Length == 0)
                return false;

            float closest = tMax;
            bool found = false;
            Vector3 bestNormal = Vector3.Zero;
            bool bestBackface = false;

            for (int i = 0; i < _nodes.Length;)
            {
                ref readonly BvhNode node = ref _nodes[i];
                if (!IntersectsAabb(node.Min, node.Max, origin, direction, tMin, closest))
                {
                    i = node.Next;
                    continue;
                }

                if (node.Count > 0)
                {
                    int end = node.Start + node.Count;
                    for (int ti = node.Start; ti < end; ti++)
                    {
                        uint packed = _orderedFaces[ti];
                        bool bothFaces = (packed & 0x8000_0000u) != 0;
                        int faceIndex = (int)(packed & 0x7FFF_FFFFu);
                        PmxTriangle tri = _faces[faceIndex];
                        Vector3 a = _vertices[tri.A].Position;
                        Vector3 b = _vertices[tri.B].Position;
                        Vector3 c = _vertices[tri.C].Position;

                        if (IntersectTriangle(a, b, c, origin, direction, tMin, closest, bothFaces, out float t, out Vector3 n, out bool isBack))
                        {
                            closest = t;
                            bestNormal = n;
                            bestBackface = isBack;
                            found = true;
                        }
                    }
                }

                i++;
            }

            if (found)
            {
                hitDistance = closest;
                hitNormal = bestNormal;
                hitBackface = bestBackface;
            }
            return found;
        }

        private static bool IntersectsAabb(Vector3 min, Vector3 max, Vector3 origin, Vector3 dir, float tMin, float closest)
        {
            double lo = tMin;
            double hi = closest;

            if (!Slab(origin.X, dir.X, min.X, max.X, ref lo, ref hi)) return false;
            if (!Slab(origin.Y, dir.Y, min.Y, max.Y, ref lo, ref hi)) return false;
            if (!Slab(origin.Z, dir.Z, min.Z, max.Z, ref lo, ref hi)) return false;
            return lo <= hi;
        }

        private static bool Slab(double o, double d, double min, double max, ref double lo, ref double hi)
        {
            if (d == 0.0)
                return o >= min && o <= max;

            double invD = 1.0 / d;
            double t0 = (min - o) * invD;
            double t1 = (max - o) * invD;
            if (t0 > t1) (t0, t1) = (t1, t0);
            if (t0 > lo) lo = t0;
            if (t1 < hi) hi = t1;
            return lo <= hi;
        }

        private static bool IntersectTriangle(
            Vector3 a,
            Vector3 b,
            Vector3 c,
            Vector3 origin,
            Vector3 dir,
            float tMin,
            float closest,
            bool bothFaces,
            out float hitT,
            out Vector3 hitNormal,
            out bool isBackface)
        {
            hitT = 0f;
            hitNormal = Vector3.Zero;
            isBackface = false;

            // Double-precision Moller-Trumbore matching PMX left-handed front-face winding (det > 0 => front face).
            double e1x = (double)b.X - a.X, e1y = (double)b.Y - a.Y, e1z = (double)b.Z - a.Z;
            double e2x = (double)c.X - a.X, e2y = (double)c.Y - a.Y, e2z = (double)c.Z - a.Z;
            double px = dir.Y * e2z - dir.Z * e2y;
            double py = dir.Z * e2x - dir.X * e2z;
            double pz = dir.X * e2y - dir.Y * e2x;
            double det = e1x * px + e1y * py + e1z * pz;

            if (!double.IsFinite(det) || Math.Abs(det) <= 1e-12)
                return false;
            if (!bothFaces && det <= 0.0)
                return false;

            double invDet = 1.0 / det;
            double ox = (double)origin.X - a.X, oy = (double)origin.Y - a.Y, oz = (double)origin.Z - a.Z;
            double u = (ox * px + oy * py + oz * pz) * invDet;
            if (u < 0.0 || u > 1.0)
                return false;

            double qx = oy * e1z - oz * e1y;
            double qy = oz * e1x - ox * e1z;
            double qz = ox * e1y - oy * e1x;
            double v = (dir.X * qx + dir.Y * qy + dir.Z * qz) * invDet;
            if (v < 0.0 || u + v > 1.0)
                return false;

            double t = (e2x * qx + e2y * qy + e2z * qz) * invDet;
            if (!double.IsFinite(t) || t < tMin || t > closest)
                return false;

            double nx = e1y * e2z - e1z * e2y;
            double ny = e1z * e2x - e1x * e2z;
            double nz = e1x * e2y - e1y * e2x;
            double nLen = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            if (!double.IsFinite(nLen) || nLen <= 1e-12)
                return false;

            isBackface = det < 0.0;
            double sign = isBackface ? -1.0 / nLen : 1.0 / nLen;
            hitT = (float)t;
            hitNormal = new Vector3((float)(nx * sign), (float)(ny * sign), (float)(nz * sign));
            return true;
        }
    }

    private readonly record struct FloorCandidate(
        Vector2 HorizontalPos,
        float FloorY,
        float UpClearance,
        float MinHorizontalClearance,
        int RingTier, // 0 = origin, 1 = close local ring, 2 = outer/centroid fallback
        bool IsCleanlyWalkable,
        bool FloorWasBackface);

    private static EnclosureProbeResult ProbeEnclosure(PmxModel model, in GeometrySummary geometry)
    {
        CompactPmxBvh bvh = CompactPmxBvh.Build(model, geometry);
        if (bvh.IsEmpty)
            return new EnclosureProbeResult(false, 0f, 0f, 0f, 0f, false, 0f);

        float innerMinY = geometry.InnerMin.Y;
        float innerMaxY = geometry.InnerMax.Y;
        float innerHeight = geometry.InnerSpanY;
        float innerMinHoriz = geometry.InnerMinHorizontalSpan;
        float innerMaxHoriz = geometry.InnerMaxHorizontalSpan;
        float centerX = (float)(0.5 * ((double)geometry.InnerMin.X + geometry.InnerMax.X));
        float centerZ = (float)(0.5 * ((double)geometry.InnerMin.Z + geometry.InnerMax.Z));

        // Keep Ring 1 strictly local around origin so exterior decks cannot override an interior room origin.
        float r1 = Math.Clamp(innerMinHoriz * 0.10f, 5f, 12f);
        float r2 = Math.Clamp(innerMinHoriz * 0.25f, 14f, 35f);
        float diag = r2 * 0.70710678f;

        var probePoints = new List<(Vector2 Pos, int RingTier)>(15)
        {
            (Vector2.Zero, 0),
            (new Vector2(r1, 0f), 1),
            (new Vector2(-r1, 0f), 1),
            (new Vector2(0f, r1), 1),
            (new Vector2(0f, -r1), 1),
            (new Vector2(diag, diag), 2),
            (new Vector2(-diag, diag), 2),
            (new Vector2(diag, -diag), 2),
            (new Vector2(-diag, -diag), 2),
        };
        if (MathF.Abs(centerX) > 2f || MathF.Abs(centerZ) > 2f)
        {
            probePoints.Add((new Vector2(centerX, centerZ), 2));
            // Small local ring around the inner centroid handles off-origin shifted rooms with a central floor opening/atrium.
            float rCenter = Math.Clamp(innerMinHoriz * 0.14f, 5f, 15f);
            probePoints.Add((new Vector2(centerX + rCenter, centerZ), 2));
            probePoints.Add((new Vector2(centerX - rCenter, centerZ), 2));
            probePoints.Add((new Vector2(centerX, centerZ + rCenter), 2));
            probePoints.Add((new Vector2(centerX, centerZ - rCenter), 2));
        }

        // Build strictly interior probe heights first so sunken/elevated/thick-roofed BothFaces rooms
        // never fire from above their own ceiling and hit the roof top as a false floor.
        Span<float> candidateHeights = stackalloc float[11];
        int heightCount = BuildFloorProbeHeights(innerMinY, innerMaxY, innerHeight, geometry.InnerOutwardAreaRatio, candidateHeights);

        var candidates = new List<FloorCandidate>(probePoints.Count);
        float probeMaxDist = Math.Clamp(innerHeight + 200f, 250f, 100_000f);
        float upCheckMaxDist = Math.Clamp(innerHeight + 50f, 300f, 100_000f);

        for (int pi = 0; pi < probePoints.Count; pi++)
        {
            var (pos, ringTier) = probePoints[pi];
            if (!TryProbeFloorAt(bvh, pos.X, pos.Y, candidateHeights[..heightCount], probeMaxDist, out float floorY, out bool floorWasBackface))
                continue;

            float upClearance = upCheckMaxDist;
            bool hitCeilingDirectly = bvh.Raycast(new Vector3(pos.X, floorY + 0.5f, pos.Y), Vector3.UnitY, 0.05f, upCheckMaxDist, out float upHit, out _, out _);
            if (hitCeilingDirectly)
                upClearance = upHit;

            float checkY = floorY + Math.Clamp((hitCeilingDirectly ? upClearance : innerHeight) * 0.4f, 1.5f, 6.0f);
            float minHorizClear = 999f;
            for (int hi = 0; hi < 4; hi++)
            {
                Vector3 hDir = hi switch
                {
                    0 => Vector3.UnitX,
                    1 => -Vector3.UnitX,
                    2 => Vector3.UnitZ,
                    _ => -Vector3.UnitZ,
                };
                if (bvh.Raycast(new Vector3(pos.X, checkY, pos.Y), hDir, 0.05f, 50f, out float hDist, out _, out _))
                {
                    if (hDist < minHorizClear)
                        minHorizClear = hDist;
                }
            }

            bool cleanlyWalkable = (!hitCeilingDirectly || upClearance >= 6.0f) && minHorizClear >= 2.5f;
            candidates.Add(new FloorCandidate(pos, floorY, hitCeilingDirectly ? upClearance : 999f, minHorizClear, ringTier, cleanlyWalkable, floorWasBackface));
        }

        if (candidates.Count == 0)
            return new EnclosureProbeResult(false, 0f, 0f, 0f, 0f, false, 0f);

        FloorCandidate chosen = SelectBestFloorCandidate(candidates);

        // Elevate probe origin safely above floor and strictly below any immediate low ceiling (even when UpClearance < 2).
        float elevation = chosen.UpClearance < 990f
            ? (chosen.UpClearance < 2.0f
                ? Math.Clamp(chosen.UpClearance * 0.5f, 0.1f, chosen.UpClearance + 0.25f)
                : Math.Clamp(chosen.UpClearance * 0.45f, 1.5f, 10.0f))
            : Math.Clamp(innerHeight * 0.25f, 2.0f, 10.0f);
        var rayOrigin = new Vector3(chosen.HorizontalPos.X, chosen.FloorY + elevation, chosen.HorizontalPos.Y);

        float ceilingMaxDist = Math.Clamp(innerHeight * 1.35f, 150f, 400f);
        float upperMaxDist = Math.Clamp(innerMaxHoriz * 0.90f, 150f, 450f);
        float wallMaxDist = Math.Clamp(innerMaxHoriz * 0.90f, 150f, 450f);

        int upperHits = 0;
        int ceilingHits = 0;
        int ceilingTotal = 0;
        int totalRayHits = 0;
        int totalBackfaceHits = 0;

        for (int i = 0; i < UpperHemisphereRays.Length; i++)
        {
            Vector3 dir = UpperHemisphereRays[i];
            bool hit = bvh.Raycast(rayOrigin, dir, 0.10f, upperMaxDist, out float hitDist, out _, out bool isBack);
            if (hit)
            {
                upperHits++;
                totalRayHits++;
                if (isBack) totalBackfaceHits++;
            }

            if (dir.Y >= CeilingElevationSinThreshold)
            {
                ceilingTotal++;
                if (hit && hitDist <= ceilingMaxDist)
                    ceilingHits++;
            }
        }

        int wallHits = 0;
        for (int i = 0; i < HorizontalRays.Length; i++)
        {
            if (bvh.Raycast(rayOrigin, HorizontalRays[i], 0.10f, wallMaxDist, out _, out _, out bool isBack))
            {
                wallHits++;
                totalRayHits++;
                if (isBack) totalBackfaceHits++;
            }
        }

        float upperRatio = (float)upperHits / UpperHemisphereRays.Length;
        float ceilingRatio = ceilingTotal > 0 ? (float)ceilingHits / ceilingTotal : 0f;
        float wallRatio = (float)wallHits / HorizontalRays.Length;
        float backfaceHitRatio = totalRayHits > 0 ? (float)totalBackfaceHits / totalRayHits : 0f;

        return new EnclosureProbeResult(
            true,
            chosen.FloorY,
            upperRatio,
            ceilingRatio,
            wallRatio,
            chosen.FloorWasBackface,
            backfaceHitRatio);
    }

    private static int BuildFloorProbeHeights(
        float innerMinY,
        float innerMaxY,
        float innerHeight,
        float innerOutwardAreaRatio,
        Span<float> dst)
    {
        int count = 0;

        // Very thin flat outdoor ground slabs and thick outward-wound solid ground slabs (< 18 tall)
        // sit right at innerMaxY; probe directly from above instead of firing inside the solid slab.
        if (innerHeight < 4.0f || (innerHeight < 18.0f && innerOutwardAreaRatio >= 0.80f))
        {
            dst[count++] = innerMaxY + 2.0f;
            return count;
        }

        float margin = MathF.Min(0.5f, innerHeight * 0.05f);
        float lo = innerMinY + margin;
        float hi = innerMaxY - margin;

        // Standard MMD stages centered around Y = 0 try origin-relative interior heights first (kept safely in the
        // lower portion of the stage height so thick roof slabs are never probed from inside) before inner-relative heights.
        bool spansOriginStandard = innerMinY <= 2.0f && innerMaxY >= 15.0f;
        if (spansOriginStandard)
        {
            float safeOriginHi = MathF.Min(hi, innerMinY + innerHeight * 0.65f);
            // Keep origin probes reachable for rooms sitting on deep under-floor piers (e.g. Y in [0, 22] on piers down to -80).
            if (innerMinY < 0f)
                safeOriginHi = MathF.Max(safeOriginHi, MathF.Min(hi, innerMaxY * 0.55f));
            TryAddInteriorHeight(dst, ref count, MathF.Min(12f, innerHeight * 0.35f), lo, safeOriginHi);
            TryAddInteriorHeight(dst, ref count, 12f, lo, safeOriginHi);
            TryAddInteriorHeight(dst, ref count, 5f, lo, safeOriginHi);
            TryAddInteriorHeight(dst, ref count, 25f, lo, safeOriginHi);
            TryAddInteriorHeight(dst, ref count, 50f, lo, safeOriginHi);
            TryAddInteriorHeight(dst, ref count, 100f, lo, safeOriginHi);
        }

        // Inner-relative interior heights handle sunken rooms (Y in [-50, -20] / [-25, +5]),
        // elevated rooms (Y in [26, 48] / [120, 150]), and thick-roofed rooms without ever firing above innerMaxY.
        TryAddInteriorHeight(dst, ref count, innerMinY + MathF.Min(12f, innerHeight * 0.35f), lo, hi);
        TryAddInteriorHeight(dst, ref count, innerMinY + innerHeight * 0.25f, lo, hi);
        TryAddInteriorHeight(dst, ref count, innerMinY + innerHeight * 0.50f, lo, hi);
        TryAddInteriorHeight(dst, ref count, innerMinY + innerHeight * 0.75f, lo, hi);

        // Final fallback from above innerMaxY for open outdoor stages whose walkable surface is near innerMaxY.
        dst[count++] = innerMaxY + 2.0f;
        return count;
    }

    private static void TryAddInteriorHeight(Span<float> dst, ref int count, float y, float lo, float hi)
    {
        if (!float.IsFinite(y) || y <= lo || y >= hi || count >= dst.Length - 1)
            return;
        for (int i = 0; i < count; i++)
        {
            if (MathF.Abs(dst[i] - y) < 0.25f)
                return;
        }
        dst[count++] = y;
    }

    private static bool TryProbeFloorAt(
        CompactPmxBvh bvh,
        float x,
        float z,
        ReadOnlySpan<float> heights,
        float maxDist,
        out float floorY,
        out bool floorWasBackface)
    {
        floorY = 0f;
        floorWasBackface = false;

        int interiorCount = heights.Length > 1 ? heights.Length - 1 : 0;
        bool hasInteriorBackface = false;
        float interiorBackfaceFloorY = 0f;

        // Across strictly interior heights, prefer the first true front-face (!isBack) walkable surface
        // so outdoor plazas sitting atop thick BothFaces pedestals don't get trapped on the underside backface.
        for (int i = 0; i < interiorCount; i++)
        {
            float probeY = heights[i];
            if (bvh.Raycast(new Vector3(x, probeY, z), -Vector3.UnitY, 0.01f, maxDist, out float dist, out Vector3 normal, out bool isBack))
            {
                if (normal.Y >= 0.70f)
                {
                    if (!isBack)
                    {
                        floorY = probeY - dist;
                        floorWasBackface = false;
                        return true;
                    }

                    if (!hasInteriorBackface)
                    {
                        hasInteriorBackface = true;
                        interiorBackfaceFloorY = probeY - dist;
                    }
                }
            }
        }

        if (hasInteriorBackface)
        {
            floorY = interiorBackfaceFloorY;
            floorWasBackface = true;
            return true;
        }

        // Only escalate to the final above-innerMaxY fallback when no interior height found a floor.
        if (heights.Length > 0)
        {
            float fallbackY = heights[^1];
            if (bvh.Raycast(new Vector3(x, fallbackY, z), -Vector3.UnitY, 0.01f, maxDist, out float dist, out Vector3 normal, out bool isBack)
                && normal.Y >= 0.70f)
            {
                floorY = fallbackY - dist;
                floorWasBackface = isBack;
                return true;
            }
        }

        return false;
    }

    private static FloorCandidate SelectBestFloorCandidate(List<FloorCandidate> candidates)
    {
        FloorCandidate? origin = null;
        var closeRingYs = new List<float>(4);
        for (int i = 0; i < candidates.Count; i++)
        {
            FloorCandidate c = candidates[i];
            if (c.RingTier == 0)
                origin = c;
            else if (c.RingTier == 1 && c.IsCleanlyWalkable)
                closeRingYs.Add(c.FloorY);
        }

        if (origin is { IsCleanlyWalkable: true } validOrigin)
        {
            bool perchedOnCentralObstacle = false;
            if (closeRingYs.Count >= 2)
            {
                closeRingYs.Sort();
                float localFloorMedian = closeRingYs[closeRingYs.Count / 2];
                if (validOrigin.FloorY > localFloorMedian + 5.0f)
                    perchedOnCentralObstacle = true;
            }

            if (!perchedOnCentralObstacle)
                return validOrigin;
        }

        for (int tier = 1; tier <= 2; tier++)
        {
            FloorCandidate? bestInTier = null;
            for (int i = 0; i < candidates.Count; i++)
            {
                FloorCandidate c = candidates[i];
                if (c.RingTier != tier || !c.IsCleanlyWalkable)
                    continue;
                if (bestInTier is not { } cur)
                {
                    bestInTier = c;
                    continue;
                }

                if (c.FloorY < cur.FloorY - 2.0f
                    || (MathF.Abs(c.FloorY - cur.FloorY) <= 2.0f && c.MinHorizontalClearance > cur.MinHorizontalClearance + 1.0f))
                {
                    bestInTier = c;
                }
            }

            if (bestInTier is { } found)
                return found;
        }

        if (origin is { } fallbackOrigin)
            return fallbackOrigin;

        FloorCandidate fallback = candidates[0];
        for (int i = 1; i < candidates.Count; i++)
        {
            if (candidates[i].FloorY < fallback.FloorY - 2.0f)
                fallback = candidates[i];
        }
        return fallback;
    }

    private static Vector3[] CreateUpperHemisphereRays(int count)
    {
        var rays = new Vector3[count];
        float goldenAngle = MathF.PI * (3f - MathF.Sqrt(5f));
        for (int i = 0; i < count; i++)
        {
            float y = (i + 0.5f) / count;
            float r = MathF.Sqrt(MathF.Max(0f, 1f - y * y));
            float theta = goldenAngle * i;
            rays[i] = Vector3.Normalize(new Vector3(MathF.Cos(theta) * r, y, MathF.Sin(theta) * r));
        }
        return rays;
    }

    private static Vector3[] CreateHorizontalRays(int count)
    {
        var rays = new Vector3[count];
        float step = (2f * MathF.PI) / count;
        for (int i = 0; i < count; i++)
        {
            float angle = i * step;
            rays[i] = new Vector3(MathF.Cos(angle), 0f, MathF.Sin(angle));
        }
        return rays;
    }
}
