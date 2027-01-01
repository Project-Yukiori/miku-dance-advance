// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Text;
using Yukiori.Formats;
using Yukiori.Physics.SurfaceContact;

namespace Yukiori.Application;

internal sealed class PmxLimbSurface
{
    private readonly PmxModel model;
    private readonly Point3[] points;
    private readonly Face[] faces;
    private readonly SurfaceRegion[] regions;
    private readonly List<(int Vertex, double Weight)>?[] weights;
    internal sealed record Match(LimbEvidence Evidence, double SurfaceMass, double TotalWeight);

    public PmxLimbSurface(PmxModel model, HashSet<int> body)
    {
        this.model = model;
        points = model.Vertices.Select(v => PmxLimbSkeleton.Point(v.Position)).ToArray();
        faces = model.Faces.Select(f => new Face(f.A, f.B, f.C)).ToArray();
        weights = new List<(int, double)>?[model.Bones.Count];
        regions = new SurfaceRegion[model.Materials.Count];
        var referenced = new bool[points.Length];
        var bodyWeights = new double[points.Length];
        int first = 0;
        for (int i = 0; i < regions.Length; i++)
        {
            int indices = model.Materials[i].FaceVertexCount;
            if (indices < 0 || indices % 3 != 0 || indices / 3 > faces.Length - first)
                throw new InvalidDataException("Invalid material range.");
            int end = first + indices / 3;
            var vertices = new HashSet<int>();
            for (int j = first; j < end; j++)
            {
                var f = faces[j];
                vertices.Add(f.A);
                vertices.Add(f.B);
                vertices.Add(f.C);
            }
            double share = 0;
            foreach (int v in vertices)
            {
                if ((uint)v >= points.Length || !points[v].IsFinite)
                    throw new InvalidDataException("Invalid mesh vertex.");
                if (!referenced[v])
                {
                    referenced[v] = true;
                    bodyWeights[v] = IndexWeights(v, body);
                }
                share += bodyWeights[v];
            }
            regions[i] = new(first, end - first, vertices.Count == 0 ? 0 : share / vertices.Count, false);
            first = end;
        }
        if (first != faces.Length) throw new InvalidDataException("Missing material range.");
    }

    // Use the same normalized bindings as playback, but never turn its unweighted
    // fallback into evidence. Repeated slots accumulate into the same vertex below.
    private double IndexWeights(int vertex, HashSet<int> body)
    {
        var binding = PmxCharacterRigAdapter.CreateBinding(model.Vertices[vertex], weights.Length, allowFallback: false);
        double share = 0;
        for (int i = 0; i < 4; i++)
        {
            int bone = binding.Bone(i);
            float weight = binding.Weight(i);
            if ((uint)bone >= weights.Length || !float.IsFinite(weight) || weight <= 0) continue;
            (weights[bone] ??= []).Add((vertex, weight));
            if (body.Contains(bone)) share += weight;
        }
        return share;
    }

    public PanelRegion[] IdentifyPanels(PanelFrame frame, Matrix4x4[][] probes)
    {
        var bindings = model.Vertices.Select(Influences).ToArray();
        var excluded = new HashSet<int>();
        for (int i = 0; i < regions.Length; i++)
            if (!IsSurface(model.Materials[i]))
                excluded.UnionWith(Enumerable.Range(regions[i].First, regions[i].Count));
        return new PanelRecognition(frame, points, faces, bindings, probes).Identify(excluded);
    }

    private Influence[] Influences(PmxVertex v)
    {
        int count = PmxCharacterRigAdapter.WeightSlots(v.WeightType);
        if (count == 0) return [];
        // Require original evidence. Playback normalization would hide invalid totals
        // or make unlike source weights appear identical on opposite seam edges.
        var result = new Dictionary<int, double>(count);
        for (int i = 0; i < 4; i++)
        {
            float weight = v.BoneWeights[i];
            if (weight == 0) continue;
            int bone = v.BoneIndices[i];
            if (i >= count || (uint)bone >= weights.Length || !float.IsFinite(weight) || weight < 0) return [];
            result[bone] = result.GetValueOrDefault(bone) + weight;
        }
        return result.OrderBy(p => p.Key).Select(p => new Influence(p.Key, p.Value)).ToArray();
    }

    private static bool IsSurface(PmxMaterial material) =>
        (material.DrawMode & (PmxDrawModeFlags.DrawPoint | PmxDrawModeFlags.DrawLine)) == 0;

    private static bool Confirmed(PmxMaterial material, LimbPart part)
    {
        if (!IsSurface(material)) return false;
        string key = material.Name.Normalize(NormalizationForm.FormKC).TrimEnd('+', '0', '1', '2', '3', '4', '5', '6', '7', '8', '9')
            .ToUpperInvariant();
        return key is "肌" or "皮肤" or "皮膚" or "體" or "体" or "SKIN" or "BODY"
            || part == LimbPart.Thigh && key is "腿" or "足" or "LEG"
            || part is LimbPart.Forearm or LimbPart.Palm && key is "手套" or "GLOVE" or "GLOVES";
    }

    public (Dictionary<int, Point3> Points, Face[] Faces) Geometry(LimbEvidence evidence)
    {
        var support = evidence.SupportVertices.ToDictionary(i => i, i => points[i]);
        var complete = evidence.SupportFaces.Select(i => faces[i])
            .Where(f => support.ContainsKey(f.A) && support.ContainsKey(f.B) && support.ContainsKey(f.C));
        return (support, complete.ToArray());
    }

    public Match? Evaluate(LimbCandidate candidate)
    {
        var influences = new List<LimbInfluence>();
        var mass = new double[points.Length];
        foreach (int i in candidate.Members)
        {
            var bone = model.Bones[i];
            double total = 0;
            if (weights[i] is { } slots)
                foreach (var (vertex, weight) in slots)
                {
                    mass[vertex] += weight;
                    total += weight;
                }
            if (candidate.Finger && total == 0) return null;
            bool grant = bone.Flags.HasFlag(PmxBoneFlags.AppendRotate) && bone.AppendBoneIndex >= 0 && bone.AppendBoneIndex != i;
            influences.Add(new(i, grant ? bone.AppendBoneIndex : -1, grant ? bone.AppendWeight : 0, total,
                candidate.Twists.TryGetValue(i, out double error) ? error : null));
        }
        if (!mass.Any(w => w >= SegmentSupport.Majority)) return null;
        var selected = regions.Select((region, i) => region with
        {
            Confirmed = Confirmed(model.Materials[i], candidate.Part)
        });
        var support = SegmentSupport.Measure(points, faces, selected, mass, candidate.Axis, candidate.Radius);
        var evidence = new LimbEvidence(candidate.Chain, influences, (candidate.Axis.End - candidate.Axis.Start).Length(),
            candidate.BendError, candidate.Bind, candidate.Bend, candidate.Twist, support.Faces, support.Vertices,
            support.ConnectedSpan);
        return new(evidence, support.Mass, influences.Sum(x => x.Weight));
    }
}
