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
    private readonly record struct MaterialSlice(
        int StartFace,
        int FaceCount,
        bool Opaque,
        bool BothFaces,
        bool IsExcludedSkybox);

    private readonly record struct GeometrySummary(
        int ValidTriangleCount,
        int ValidVertexCount,
        Vector3 GlobalMin,
        Vector3 GlobalMax,
        float SpanX,
        float SpanY,
        float SpanZ,
        float MaxSpan,
        float MaxHorizontalSpan,
        float WholeModelOutwardRatio,
        float WholeModelBothFacesRatio,
        float UpwardNearBottomFloorArea,
        float NearOriginFloorArea,
        float WholeModelRadialCv,
        float WholeModelDomeInwardRatio,
        bool IsStandaloneSkydome,
        Vector3 InnerMin,
        Vector3 InnerMax,
        float InnerSpanX,
        float InnerSpanY,
        float InnerSpanZ,
        float InnerMaxHorizontalSpan,
        float InnerMinHorizontalSpan,
        float InnerUpwardNearBottomFloorArea,
        float InnerOutwardAreaRatio,
        bool HasEmbeddedSkybox,
        int ExcludedSkyboxMaterialCount,
        MaterialSlice[] Slices,
        bool HasOpaqueNonSkyboxTriangles);

    private readonly record struct DomeMetrics(
        float BestRadialCv,
        float InwardRatio,
        float HollowVertexRatio,
        float CurvedAreaRatio,
        bool PassesDomeShape);

    private static GeometrySummary AnalyzeGeometry(PmxModel model)
    {
        IReadOnlyList<PmxVertex> vertices = model.Vertices ?? [];
        IReadOnlyList<PmxTriangle> faces = model.Faces ?? [];
        IReadOnlyList<PmxMaterial> materials = model.Materials ?? [];

        int vCount = vertices.Count;
        int fCount = faces.Count;

        // Build safe material face slices.
        MaterialSlice[] slices = BuildMaterialSlices(materials, fCount);

        // Pass 1: per-slice bounds and global valid triangle bounds.
        int sliceCount = slices.Length;
        var sliceMin = new Vector3[sliceCount];
        var sliceMax = new Vector3[sliceCount];
        var sliceMinDistOrigin = new float[sliceCount];
        var sliceValidTris = new int[sliceCount];
        var sliceTotalArea = new double[sliceCount];
        var sliceNearOriginFloorArea = new double[sliceCount];

        var globalMin = new Vector3(float.PositiveInfinity);
        var globalMax = new Vector3(float.NegativeInfinity);
        int totalValidTris = 0;
        double totalArea = 0;
        double totalBothFacesArea = 0;
        double totalNearOriginFloorArea = 0;

        bool[] usedVertex = vCount > 0 ? new bool[vCount] : [];
        int validVertexCount = 0;

        for (int si = 0; si < sliceCount; si++)
        {
            sliceMin[si] = new Vector3(float.PositiveInfinity);
            sliceMax[si] = new Vector3(float.NegativeInfinity);
            sliceMinDistOrigin[si] = float.PositiveInfinity;

            MaterialSlice slice = slices[si];
            int endFace = slice.StartFace + slice.FaceCount;
            for (int fi = slice.StartFace; fi < endFace; fi++)
            {
                if (!TryGetValidTriangle(vertices, faces[fi], out Vector3 a, out Vector3 b, out Vector3 c, out Vector3 normal, out double area))
                    continue;

                PmxTriangle tri = faces[fi];
                if (!usedVertex[tri.A]) { usedVertex[tri.A] = true; validVertexCount++; }
                if (!usedVertex[tri.B]) { usedVertex[tri.B] = true; validVertexCount++; }
                if (!usedVertex[tri.C]) { usedVertex[tri.C] = true; validVertexCount++; }

                totalValidTris++;
                sliceValidTris[si]++;
                totalArea += area;
                sliceTotalArea[si] += area;
                if (slice.BothFaces)
                    totalBothFacesArea += area;

                sliceMin[si] = Vector3.Min(sliceMin[si], Vector3.Min(a, Vector3.Min(b, c)));
                sliceMax[si] = Vector3.Max(sliceMax[si], Vector3.Max(a, Vector3.Max(b, c)));

                float dA = SafeLength(a), dB = SafeLength(b), dC = SafeLength(c);
                float minD = MathF.Min(dA, MathF.Min(dB, dC));
                if (minD < sliceMinDistOrigin[si])
                    sliceMinDistOrigin[si] = minD;

                double triCenterY = ((double)a.Y + b.Y + c.Y) / 3.0;
                bool walkableUp = slice.BothFaces ? MathF.Abs(normal.Y) >= 0.85f : normal.Y >= 0.85f;
                if (walkableUp && Math.Abs(triCenterY) <= 18.0)
                {
                    totalNearOriginFloorArea += area;
                    sliceNearOriginFloorArea[si] += area;
                }
            }

            if (sliceValidTris[si] > 0)
            {
                globalMin = Vector3.Min(globalMin, sliceMin[si]);
                globalMax = Vector3.Max(globalMax, sliceMax[si]);
            }
        }

        if (totalValidTris == 0 || !IsFinite(globalMin) || !IsFinite(globalMax))
        {
            return new GeometrySummary(
                ValidTriangleCount: 0,
                ValidVertexCount: 0,
                GlobalMin: Vector3.Zero,
                GlobalMax: Vector3.Zero,
                SpanX: 0f,
                SpanY: 0f,
                SpanZ: 0f,
                MaxSpan: 0f,
                MaxHorizontalSpan: 0f,
                WholeModelOutwardRatio: 0f,
                WholeModelBothFacesRatio: 0f,
                UpwardNearBottomFloorArea: 0f,
                NearOriginFloorArea: 0f,
                WholeModelRadialCv: 1f,
                WholeModelDomeInwardRatio: 0f,
                IsStandaloneSkydome: false,
                InnerMin: Vector3.Zero,
                InnerMax: Vector3.Zero,
                InnerSpanX: 0f,
                InnerSpanY: 0f,
                InnerSpanZ: 0f,
                InnerMaxHorizontalSpan: 0f,
                InnerMinHorizontalSpan: 0f,
                InnerUpwardNearBottomFloorArea: 0f,
                InnerOutwardAreaRatio: 0f,
                HasEmbeddedSkybox: false,
                ExcludedSkyboxMaterialCount: 0,
                Slices: slices,
                HasOpaqueNonSkyboxTriangles: false);
        }

        float spanX = SafeSpan(globalMax.X, globalMin.X);
        float spanY = SafeSpan(globalMax.Y, globalMin.Y);
        float spanZ = SafeSpan(globalMax.Z, globalMin.Z);
        float maxSpan = MathF.Max(spanX, MathF.Max(spanY, spanZ));
        float maxHorizSpan = MathF.Max(spanX, spanZ);
        var globalCenter = new Vector3(
            (float)(0.5 * ((double)globalMin.X + globalMax.X)),
            (float)(0.5 * ((double)globalMin.Y + globalMax.Y)),
            (float)(0.5 * ((double)globalMin.Z + globalMax.Z)));

        // Pass 2: whole-model outward normal ratio & near-bottom upward floor area.
        double outwardArea = 0;
        double upwardNearBottomArea = 0;
        float bottomFloorLimitY = globalMin.Y + MathF.Max(1.0f, spanY * 0.08f);

        for (int si = 0; si < sliceCount; si++)
        {
            MaterialSlice slice = slices[si];
            int endFace = slice.StartFace + slice.FaceCount;
            for (int fi = slice.StartFace; fi < endFace; fi++)
            {
                if (!TryGetValidTriangle(vertices, faces[fi], out Vector3 a, out Vector3 b, out Vector3 c, out Vector3 normal, out double area))
                    continue;

                Vector3 triCenter = SafeTriangleCenter(a, b, c);
                if (normal.X * ((double)triCenter.X - globalCenter.X)
                    + normal.Y * ((double)triCenter.Y - globalCenter.Y)
                    + normal.Z * ((double)triCenter.Z - globalCenter.Z) > 0.0)
                    outwardArea += area;

                bool walkableUp = slice.BothFaces ? MathF.Abs(normal.Y) >= 0.85f : normal.Y >= 0.85f;
                if (walkableUp && triCenter.Y <= bottomFloorLimitY)
                    upwardNearBottomArea += area;
            }
        }

        float wholeOutwardRatio = totalArea > 1e-6 ? Math.Clamp((float)(outwardArea / totalArea), 0f, 1f) : 0f;
        float wholeBothFacesRatio = totalArea > 1e-6 ? Math.Clamp((float)(totalBothFacesArea / totalArea), 0f, 1f) : 0f;

        // Reusable stamp array avoids per-material O(V) allocations during dome checks.
        int[] seenStamp = vCount > 0 ? new int[vCount] : [];
        int currentStamp = 0;

        // Evaluate standalone skydome geometry only when model is large enough.
        DomeMetrics wholeDome = new(1f, 0f, 0f, 0f, false);
        bool isStandaloneSkydome = false;
        if (maxSpan >= 150f && spanY >= 35f && validVertexCount >= 16 && totalValidTris >= 24)
        {
            wholeDome = EvaluateDomeMetrics(
                vertices, faces, slices, sliceFilter: -1, globalMin, globalMax, seenStamp, ref currentStamp, excludeFlatBottomCap: false);
            bool facingInwardOrThinBoth = wholeDome.InwardRatio >= 0.65f
                || (wholeBothFacesRatio >= 0.80f && wholeDome.BestRadialCv <= 0.14f && maxSpan >= 180f);
            isStandaloneSkydome = wholeDome.PassesDomeShape
                && facingInwardOrThinBoth
                && totalNearOriginFloorArea < 400.0;

            // Also detect large flat-bottom-capped standalone skydomes (e.g. R >= 175 hemisphere + flat bottom closing disk)
            // while ensuring domed indoor arenas (smaller scale, protruding floor slabs, or interior walls/pillars) stay IndoorEnvironment.
            if (!isStandaloneSkydome && maxSpan >= 350f)
            {
                int opaqueSliceCount = 0;
                for (int si = 0; si < sliceCount; si++)
                {
                    if (slices[si].Opaque && sliceValidTris[si] > 0)
                        opaqueSliceCount++;
                }

                if (opaqueSliceCount <= 2)
                {
                    DomeMetrics cappedDome = EvaluateDomeMetrics(
                        vertices, faces, slices, sliceFilter: -1, globalMin, globalMax, seenStamp, ref currentStamp, excludeFlatBottomCap: true);
                    bool cappedInwardOrBoth = cappedDome.InwardRatio >= 0.70f
                        || (wholeBothFacesRatio >= 0.80f && cappedDome.BestRadialCv <= 0.14f);
                    if (cappedDome.PassesDomeShape && cappedInwardOrBoth)
                    {
                        wholeDome = cappedDome;
                        isStandaloneSkydome = true;
                    }
                }
            }
        }

        // Embedded skybox / distant outer backdrop stripping for multi-material stages.
        int excludedSkyboxCount = 0;
        if (!isStandaloneSkydome && sliceCount >= 2 && maxSpan >= 180f)
        {
            var opaqueSpans = new List<float>(sliceCount);
            var sliceMaxSpan = new float[sliceCount];
            var sliceMaxHoriz = new float[sliceCount];
            var sliceSpanY = new float[sliceCount];
            var isDomeCandidate = new bool[sliceCount];

            for (int si = 0; si < sliceCount; si++)
            {
                MaterialSlice slice = slices[si];
                if (!slice.Opaque || sliceValidTris[si] == 0)
                    continue;

                float msX = SafeSpan(sliceMax[si].X, sliceMin[si].X);
                float msY = SafeSpan(sliceMax[si].Y, sliceMin[si].Y);
                float msZ = SafeSpan(sliceMax[si].Z, sliceMin[si].Z);
                float mh = MathF.Max(msX, msZ);
                float ms = MathF.Max(mh, msY);
                sliceMaxHoriz[si] = mh;
                sliceSpanY[si] = msY;
                sliceMaxSpan[si] = ms;
                opaqueSpans.Add(ms);

                if (ms >= 180f && msY >= 35f && sliceValidTris[si] >= 24 && sliceNearOriginFloorArea[si] < 200.0)
                {
                    DomeMetrics matDome = EvaluateDomeMetrics(vertices, faces, slices, sliceFilter: si, sliceMin[si], sliceMax[si], seenStamp, ref currentStamp);
                    bool matInwardOrThinBoth = matDome.InwardRatio >= 0.65f
                        || (slice.BothFaces && matDome.BestRadialCv <= 0.14f);
                    if (matDome.PassesDomeShape && matInwardOrThinBoth)
                        isDomeCandidate[si] = true;
                }
            }

            opaqueSpans.Sort();
            float medianOpaqueSpan = opaqueSpans.Count > 0 ? opaqueSpans[opaqueSpans.Count / 2] : 0f;

            // Identify Rule 2 distant outer backdrop slices first and compute the maximum horizontal span
            // of non-dome inner architectural slices so a domed indoor arena's own roof (matching its floor span)
            // is never mistaken for an outer embedded skybox.
            bool[] isDistantBackdrop = new bool[sliceCount];
            float maxNonDomeArchHorizSpan = 0f;
            for (int si = 0; si < sliceCount; si++)
            {
                MaterialSlice slice = slices[si];
                if (!slice.Opaque || sliceValidTris[si] == 0)
                    continue;

                float ms = sliceMaxSpan[si];
                float msY = sliceSpanY[si];
                if (opaqueSpans.Count >= 8
                    && medianOpaqueSpan > 0f
                    && medianOpaqueSpan <= 250f
                    && sliceNearOriginFloorArea[si] < 50.0)
                {
                    bool farBackdrop = ms >= MathF.Max(1000f, 5.0f * medianOpaqueSpan)
                        && sliceMinDistOrigin[si] >= MathF.Max(250f, 2.0f * medianOpaqueSpan);
                    bool hugeCosmosBackdrop = ms >= MathF.Max(1500f, 10.0f * medianOpaqueSpan)
                        && (sliceMinDistOrigin[si] >= 100f || (sliceMin[si].Y < -50f && msY >= 300f));
                    if (farBackdrop || hugeCosmosBackdrop)
                        isDistantBackdrop[si] = true;
                }

                if (!isDomeCandidate[si] && !isDistantBackdrop[si] && sliceMaxHoriz[si] > maxNonDomeArchHorizSpan)
                    maxNonDomeArchHorizSpan = sliceMaxHoriz[si];
            }

            bool[] candidateExclude = new bool[sliceCount];
            int remainingOpaqueTris = 0;

            for (int si = 0; si < sliceCount; si++)
            {
                MaterialSlice slice = slices[si];
                if (!slice.Opaque || sliceValidTris[si] == 0)
                    continue;

                // Rule 1: Embedded curved dome/sphere/cylinder skybox strictly wrapping outside the inner stage footprint.
                bool rule1EmbeddedDome = isDomeCandidate[si]
                    && maxNonDomeArchHorizSpan > 0f
                    && sliceMaxHoriz[si] >= MathF.Max(180f, maxNonDomeArchHorizSpan * 1.30f);

                bool exclude = rule1EmbeddedDome || isDistantBackdrop[si];
                candidateExclude[si] = exclude;
                if (!exclude)
                    remainingOpaqueTris += sliceValidTris[si];
            }

            // Only apply skybox stripping if substantial inner architectural geometry remains.
            if (remainingOpaqueTris >= 12)
            {
                for (int si = 0; si < sliceCount; si++)
                {
                    if (candidateExclude[si])
                    {
                        slices[si] = slices[si] with { IsExcludedSkybox = true };
                        excludedSkyboxCount++;
                    }
                }
            }
        }

        // Compute inner bounds from non-excluded opaque slices (falling back to all non-excluded slices if fully transparent).
        bool hasOpaqueNonSkybox = false;
        for (int si = 0; si < sliceCount; si++)
        {
            if (slices[si].Opaque && !slices[si].IsExcludedSkybox && sliceValidTris[si] > 0)
            {
                hasOpaqueNonSkybox = true;
                break;
            }
        }

        var innerMin = new Vector3(float.PositiveInfinity);
        var innerMax = new Vector3(float.NegativeInfinity);
        for (int si = 0; si < sliceCount; si++)
        {
            MaterialSlice slice = slices[si];
            if (slice.IsExcludedSkybox || sliceValidTris[si] == 0)
                continue;
            if (hasOpaqueNonSkybox && !slice.Opaque)
                continue;
            innerMin = Vector3.Min(innerMin, sliceMin[si]);
            innerMax = Vector3.Max(innerMax, sliceMax[si]);
        }

        if (!IsFinite(innerMin) || !IsFinite(innerMax))
        {
            innerMin = globalMin;
            innerMax = globalMax;
        }

        float innerSpanX = SafeSpan(innerMax.X, innerMin.X);
        float innerSpanY = SafeSpan(innerMax.Y, innerMin.Y);
        float innerSpanZ = SafeSpan(innerMax.Z, innerMin.Z);
        float innerMaxHoriz = MathF.Max(innerSpanX, innerSpanZ);
        float innerMinHoriz = MathF.Min(innerSpanX, innerSpanZ);

        double innerUpwardFloorArea = upwardNearBottomArea;
        float innerOutwardRatio = wholeOutwardRatio;

        if (excludedSkyboxCount > 0 || (hasOpaqueNonSkybox && slices.Any(s => !s.Opaque)))
        {
            var innerCenter = new Vector3(
                (float)(0.5 * ((double)innerMin.X + innerMax.X)),
                (float)(0.5 * ((double)innerMin.Y + innerMax.Y)),
                (float)(0.5 * ((double)innerMin.Z + innerMax.Z)));
            float innerBottomLimitY = innerMin.Y + MathF.Max(1.0f, innerSpanY * 0.10f);
            double inTotalArea = 0, inOutwardArea = 0, inFloorArea = 0;

            for (int si = 0; si < sliceCount; si++)
            {
                MaterialSlice slice = slices[si];
                if (slice.IsExcludedSkybox || (hasOpaqueNonSkybox && !slice.Opaque))
                    continue;
                int endFace = slice.StartFace + slice.FaceCount;
                for (int fi = slice.StartFace; fi < endFace; fi++)
                {
                    if (!TryGetValidTriangle(vertices, faces[fi], out Vector3 a, out Vector3 b, out Vector3 c, out Vector3 normal, out double area))
                        continue;

                    inTotalArea += area;
                    Vector3 triCenter = SafeTriangleCenter(a, b, c);
                    if (normal.X * ((double)triCenter.X - innerCenter.X)
                        + normal.Y * ((double)triCenter.Y - innerCenter.Y)
                        + normal.Z * ((double)triCenter.Z - innerCenter.Z) > 0.0)
                        inOutwardArea += area;

                    bool walkableUp = slice.BothFaces ? MathF.Abs(normal.Y) >= 0.85f : normal.Y >= 0.85f;
                    if (walkableUp && triCenter.Y <= innerBottomLimitY)
                        inFloorArea += area;
                }
            }

            innerUpwardFloorArea = inFloorArea;
            innerOutwardRatio = inTotalArea > 1e-6 ? Math.Clamp((float)(inOutwardArea / inTotalArea), 0f, 1f) : wholeOutwardRatio;
        }

        return new GeometrySummary(
            ValidTriangleCount: totalValidTris,
            ValidVertexCount: validVertexCount,
            GlobalMin: globalMin,
            GlobalMax: globalMax,
            SpanX: spanX,
            SpanY: spanY,
            SpanZ: spanZ,
            MaxSpan: maxSpan,
            MaxHorizontalSpan: maxHorizSpan,
            WholeModelOutwardRatio: wholeOutwardRatio,
            WholeModelBothFacesRatio: wholeBothFacesRatio,
            UpwardNearBottomFloorArea: (float)Math.Min(upwardNearBottomArea, 1e9),
            NearOriginFloorArea: (float)Math.Min(totalNearOriginFloorArea, 1e9),
            WholeModelRadialCv: wholeDome.BestRadialCv,
            WholeModelDomeInwardRatio: wholeDome.InwardRatio,
            IsStandaloneSkydome: isStandaloneSkydome,
            InnerMin: innerMin,
            InnerMax: innerMax,
            InnerSpanX: innerSpanX,
            InnerSpanY: innerSpanY,
            InnerSpanZ: innerSpanZ,
            InnerMaxHorizontalSpan: innerMaxHoriz,
            InnerMinHorizontalSpan: innerMinHoriz,
            InnerUpwardNearBottomFloorArea: (float)Math.Min(innerUpwardFloorArea, 1e9),
            InnerOutwardAreaRatio: innerOutwardRatio,
            HasEmbeddedSkybox: excludedSkyboxCount > 0,
            ExcludedSkyboxMaterialCount: excludedSkyboxCount,
            Slices: slices,
            HasOpaqueNonSkyboxTriangles: hasOpaqueNonSkybox);
    }

    private static MaterialSlice[] BuildMaterialSlices(IReadOnlyList<PmxMaterial> materials, int faceCount)
    {
        if (faceCount <= 0)
            return [];

        if (materials.Count == 0)
            return [new MaterialSlice(0, faceCount, Opaque: true, BothFaces: false, IsExcludedSkybox: false)];

        var list = new List<MaterialSlice>(materials.Count);
        int cursor = 0;

        for (int mi = 0; mi < materials.Count; mi++)
        {
            PmxMaterial? mat = materials[mi];
            if (mat is null)
                continue;

            int rawFaceCount = mat.FaceVertexCount > 0 ? mat.FaceVertexCount / 3 : 0;
            int clampedCount = Math.Min(rawFaceCount, Math.Max(0, faceCount - cursor));
            bool opaque = float.IsFinite(mat.Diffuse.W) && mat.Diffuse.W >= 0.20f;
            bool bothFaces = (mat.DrawMode & PmxDrawModeFlags.BothFaces) != 0;

            list.Add(new MaterialSlice(cursor, clampedCount, opaque, bothFaces, IsExcludedSkybox: false));
            cursor += clampedCount;
        }

        // If materials declared zero valid faces despite faces existing, fall back cleanly.
        if (cursor == 0 && faceCount > 0)
            return [new MaterialSlice(0, faceCount, Opaque: true, BothFaces: false, IsExcludedSkybox: false)];

        // Append any trailing faces left uncovered by malformed FaceVertexCount totals.
        if (cursor < faceCount)
            list.Add(new MaterialSlice(cursor, faceCount - cursor, Opaque: true, BothFaces: false, IsExcludedSkybox: false));

        return list.ToArray();
    }

    private static DomeMetrics EvaluateDomeMetrics(
        IReadOnlyList<PmxVertex> vertices,
        IReadOnlyList<PmxTriangle> faces,
        MaterialSlice[] slices,
        int sliceFilter,
        Vector3 min,
        Vector3 max,
        int[] seenStamp,
        ref int currentStamp,
        bool excludeFlatBottomCap = false)
    {
        float spanX = SafeSpan(max.X, min.X);
        float spanY = SafeSpan(max.Y, min.Y);
        float spanZ = SafeSpan(max.Z, min.Z);
        float maxHoriz = MathF.Max(spanX, spanZ);
        float minHoriz = MathF.Min(spanX, spanZ);

        if (maxHoriz < 1e-3f || spanY < 1e-3f || minHoriz / maxHoriz < 0.50f)
            return new DomeMetrics(1f, 0f, 0f, 0f, false);

        double cx = 0.5 * ((double)min.X + max.X);
        double cy = 0.5 * ((double)min.Y + max.Y);
        double cz = 0.5 * ((double)min.Z + max.Z);
        double rx = Math.Max(spanX * 0.5, 1e-4);
        double rz = Math.Max(spanZ * 0.5, 1e-4);
        double rySphere = Math.Max(spanY * 0.5, 1e-4);
        double ryDome = Math.Max(spanY, 1e-4);

        bool allowHemi = spanY >= 0.18f * maxHoriz && spanY <= 0.85f * maxHoriz;
        bool allowSphere = !excludeFlatBottomCap && spanY >= 0.35f * maxHoriz;

        double capMaxY = (double)min.Y + Math.Max(1.0, spanY * 0.03);
        double capArea = 0;
        bool capFitsInsideEllipse = true;

        // Collect unique vertices belonging to this slice (or whole model) using reusable stamp array.
        int stamp = ++currentStamp;
        var sampledPositions = new List<Vector3>();

        int startSlice = sliceFilter >= 0 ? sliceFilter : 0;
        int endSlice = sliceFilter >= 0 ? sliceFilter + 1 : slices.Length;

        double totalArea = 0;
        double curvedArea = 0;
        double inwardSphereArea = 0;
        double inwardDomeBaseArea = 0;
        double inwardCylinderArea = 0;

        for (int si = startSlice; si < endSlice; si++)
        {
            MaterialSlice slice = slices[si];
            int endFace = slice.StartFace + slice.FaceCount;
            for (int fi = slice.StartFace; fi < endFace; fi++)
            {
                if (!TryGetValidTriangle(vertices, faces[fi], out Vector3 a, out Vector3 b, out Vector3 c, out Vector3 normal, out double area))
                    continue;

                if (excludeFlatBottomCap
                    && MathF.Abs(normal.Y) >= 0.95f
                    && a.Y <= capMaxY && b.Y <= capMaxY && c.Y <= capMaxY)
                {
                    capArea += area;
                    if (capFitsInsideEllipse)
                    {
                        if (!FitsInEllipse(a, cx, cz, rx, rz)
                            || !FitsInEllipse(b, cx, cz, rx, rz)
                            || !FitsInEllipse(c, cx, cz, rx, rz))
                        {
                            capFitsInsideEllipse = false;
                        }
                    }
                    continue;
                }

                PmxTriangle tri = faces[fi];
                if (seenStamp[tri.A] != stamp) { seenStamp[tri.A] = stamp; sampledPositions.Add(a); }
                if (seenStamp[tri.B] != stamp) { seenStamp[tri.B] = stamp; sampledPositions.Add(b); }
                if (seenStamp[tri.C] != stamp) { seenStamp[tri.C] = stamp; sampledPositions.Add(c); }

                totalArea += area;

                // Axis-aligned rooms have max(|nx|,|ny|,|nz|) ~= 1; curved spheres/domes/cylinders have diverse normals.
                float maxAbsComp = MathF.Max(MathF.Abs(normal.X), MathF.Max(MathF.Abs(normal.Y), MathF.Abs(normal.Z)));
                if (maxAbsComp < 0.97f)
                    curvedArea += area;

                double tcx = ((double)a.X + b.X + c.X) / 3.0;
                double tcy = ((double)a.Y + b.Y + c.Y) / 3.0;
                double tcz = ((double)a.Z + b.Z + c.Z) / 3.0;

                if (normal.X * (cx - tcx) + normal.Y * (cy - tcy) + normal.Z * (cz - tcz) > 0.0)
                    inwardSphereArea += area;
                if (normal.X * (cx - tcx) + normal.Y * (min.Y - tcy) + normal.Z * (cz - tcz) > 0.0)
                    inwardDomeBaseArea += area;
                if (normal.X * (cx - tcx) + normal.Z * (cz - tcz) > 0.0)
                    inwardCylinderArea += area;
            }
        }

        if (excludeFlatBottomCap)
        {
            if (capArea <= 1e-6 || !capFitsInsideEllipse || totalArea < 0.35 * (totalArea + capArea))
                return new DomeMetrics(1f, 0f, 0f, 0f, false);
        }

        if (sampledPositions.Count < 16 || totalArea <= 1e-6)
            return new DomeMetrics(1f, 0f, 0f, 0f, false);

        float curvedRatio = Math.Clamp((float)(curvedArea / totalArea), 0f, 1f);
        float minCurvedRatio = excludeFlatBottomCap ? 0.65f : 0.40f;
        if (curvedRatio < minCurvedRatio)
            return new DomeMetrics(1f, 0f, 0f, curvedRatio, false);

        // Compute CV and hollowness for Sphere/Ellipsoid, Hemisphere (base at min.Y), and Cylinder.
        double sumS = 0, sumS2 = 0, sumH = 0, sumH2 = 0, sumC = 0, sumC2 = 0;
        int n = sampledPositions.Count;

        for (int i = 0; i < n; i++)
        {
            Vector3 p = sampledPositions[i];
            double dx = (p.X - cx) / rx;
            double dz = (p.Z - cz) / rz;
            double dyS = (p.Y - cy) / rySphere;
            double dyH = (p.Y - min.Y) / ryDome;

            double rS = Math.Sqrt(dx * dx + dyS * dyS + dz * dz);
            double rH = Math.Sqrt(dx * dx + dyH * dyH + dz * dz);
            double rC = Math.Sqrt(dx * dx + dz * dz);

            sumS += rS; sumS2 += rS * rS;
            sumH += rH; sumH2 += rH * rH;
            sumC += rC; sumC2 += rC * rC;
        }

        float cvSphere = allowSphere ? ComputeCv(sumS, sumS2, n) : 1f;
        float cvHemi = allowHemi ? ComputeCv(sumH, sumH2, n) : 1f;
        float cvCyl = excludeFlatBottomCap ? 1f : ComputeCv(sumC, sumC2, n);

        int bestKind; // 0 = sphere/ellipsoid, 1 = hemisphere, 2 = cylinder
        float bestCv;
        if (cvSphere <= cvHemi && cvSphere <= cvCyl)
        {
            bestKind = 0;
            bestCv = cvSphere;
        }
        else if (cvHemi <= cvCyl)
        {
            bestKind = 1;
            bestCv = cvHemi;
        }
        else
        {
            bestKind = 2;
            bestCv = cvCyl;
        }

        double meanChosen = bestKind == 0 ? sumS / n : bestKind == 1 ? sumH / n : sumC / n;
        int outerCount = 0;
        double hollowThreshold = meanChosen * 0.55;

        for (int i = 0; i < n; i++)
        {
            Vector3 p = sampledPositions[i];
            double dx = (p.X - cx) / rx;
            double dz = (p.Z - cz) / rz;
            double r = bestKind switch
            {
                0 => Math.Sqrt(dx * dx + ((p.Y - cy) / rySphere) * ((p.Y - cy) / rySphere) + dz * dz),
                1 => Math.Sqrt(dx * dx + ((p.Y - min.Y) / ryDome) * ((p.Y - min.Y) / ryDome) + dz * dz),
                _ => Math.Sqrt(dx * dx + dz * dz),
            };
            if (r >= hollowThreshold)
                outerCount++;
        }

        float hollowRatio = (float)outerCount / n;
        double chosenInwardArea = bestKind == 0 ? inwardSphereArea : bestKind == 1 ? inwardDomeBaseArea : inwardCylinderArea;
        float inwardRatio = Math.Clamp((float)(chosenInwardArea / totalArea), 0f, 1f);

        float maxCv = excludeFlatBottomCap ? 0.14f : 0.18f;
        float minHollow = excludeFlatBottomCap ? 0.90f : 0.85f;
        bool passes = bestCv <= maxCv && hollowRatio >= minHollow && curvedRatio >= minCurvedRatio;
        return new DomeMetrics(bestCv, inwardRatio, hollowRatio, curvedRatio, passes);
    }

    private static bool FitsInEllipse(Vector3 p, double cx, double cz, double rx, double rz)
    {
        double dx = (p.X - cx) / rx;
        double dz = (p.Z - cz) / rz;
        double r2 = dx * dx + dz * dz;
        return double.IsFinite(r2) && r2 <= 1.06 * 1.06;
    }

    private static float ComputeCv(double sum, double sumSq, int count)
    {
        if (count <= 1) return 1f;
        double mean = sum / count;
        if (!double.IsFinite(mean) || mean <= 1e-6) return 1f;
        double variance = Math.Max(0.0, (sumSq / count) - (mean * mean));
        double cv = Math.Sqrt(variance) / mean;
        return double.IsFinite(cv) ? (float)Math.Min(cv, 10.0) : 1f;
    }

    private static bool TryGetValidTriangle(
        IReadOnlyList<PmxVertex> vertices,
        PmxTriangle face,
        out Vector3 a,
        out Vector3 b,
        out Vector3 c,
        out Vector3 frontNormal,
        out double area)
    {
        a = b = c = frontNormal = Vector3.Zero;
        area = 0;

        int vCount = vertices.Count;
        if ((uint)face.A >= (uint)vCount || (uint)face.B >= (uint)vCount || (uint)face.C >= (uint)vCount)
            return false;
        if (face.A == face.B || face.B == face.C || face.A == face.C)
            return false;

        PmxVertex? va = vertices[face.A];
        PmxVertex? vb = vertices[face.B];
        PmxVertex? vc = vertices[face.C];
        if (va is null || vb is null || vc is null)
            return false;

        a = va.Position;
        b = vb.Position;
        c = vc.Position;
        if (!IsFinite(a) || !IsFinite(b) || !IsFinite(c))
            return false;

        // Compute cross product in double to avoid float overflow on large coordinates.
        // In PMX left-handed winding, Cross(b - a, c - a) points along the front face normal.
        double e1x = (double)b.X - a.X, e1y = (double)b.Y - a.Y, e1z = (double)b.Z - a.Z;
        double e2x = (double)c.X - a.X, e2y = (double)c.Y - a.Y, e2z = (double)c.Z - a.Z;
        double nx = e1y * e2z - e1z * e2y;
        double ny = e1z * e2x - e1x * e2z;
        double nz = e1x * e2y - e1y * e2x;
        double lenSq = nx * nx + ny * ny + nz * nz;
        if (!double.IsFinite(lenSq) || lenSq <= 1e-18)
            return false;

        double len = Math.Sqrt(lenSq);
        area = 0.5 * len;
        if (!double.IsFinite(area) || area <= 1e-9)
            return false;

        double invLen = 1.0 / len;
        frontNormal = new Vector3((float)(nx * invLen), (float)(ny * invLen), (float)(nz * invLen));
        return IsFinite(frontNormal);
    }

    private static bool IsFinite(Vector3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    private static float SafeSpan(float max, float min)
    {
        double diff = (double)max - min;
        if (!double.IsFinite(diff) || diff <= 0.0)
            return 0f;
        return diff > float.MaxValue ? float.MaxValue : (float)diff;
    }

    private static float SafeLength(Vector3 v)
    {
        double len = Math.Sqrt((double)v.X * v.X + (double)v.Y * v.Y + (double)v.Z * v.Z);
        if (!double.IsFinite(len))
            return float.MaxValue;
        return len > float.MaxValue ? float.MaxValue : (float)len;
    }

    private static Vector3 SafeTriangleCenter(Vector3 a, Vector3 b, Vector3 c) => new(
        (float)(((double)a.X + b.X + c.X) / 3.0),
        (float)(((double)a.Y + b.Y + c.Y) / 3.0),
        (float)(((double)a.Z + b.Z + c.Z) / 3.0));
}
