// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Yukiori.Formats;
using Yukiori.Physics.SurfaceContact;

namespace Yukiori.Application;

public enum LimbSide { Right, Left }
public enum LimbPart { UpperArm, Forearm, Palm, Thigh }
public enum LimbConfidence { Unknown, Limited, High }

/// <summary>Model units. Missing or ambiguous references use index -1. Without ankles the
/// estimate is 3.5 times the head-to-waist distance. A zero height means no usable scale.</summary>
public sealed record LimbScale(int Head, int Waist, int RightAnkle, int LeftAnkle, double Height, LimbConfidence Confidence);
public readonly record struct LimbAxis(Vector3 Start, Vector3 End);
public sealed record LimbInfluence(int Bone, int RotationSource, float Ratio, double Weight, double? TwistErrorRadians);

/// <summary>Zero-based source indices. Chain includes both joints. Influences exclude the distal joint
/// except on finger shafts, and include verified fractional rotation branches. Length uses authored
/// rest positions. The three axes retain measured translations without rescaling to match Length.</summary>
public sealed record LimbEvidence(IReadOnlyList<int> Chain, IReadOnlyList<LimbInfluence> Influences,
    double Length, double BendErrorOverHeight, LimbAxis Bind, LimbAxis Bend, LimbAxis Twist,
    IReadOnlyList<int> SupportFaces, IReadOnlyList<int> SupportVertices, double ConnectedSpan);

public sealed record LimbLocation(LimbSide Side, LimbPart Part, int ControlStart, int ControlEnd,
    LimbConfidence Confidence, LimbEvidence? Evidence);
public sealed record LimbAnalysis(LimbScale Scale, IReadOnlyList<LimbLocation> Locations);

/// <summary>Explicit bind-space analysis for PMX characters with standard Japanese joint anchors.
/// Evaluates a separate skeleton with IK off. Never advances playback or changes physics settings.</summary>
public static class PmxLimbAdapter
{
    private const double MinimumSpan = .25;

    /// <summary>Returns eight locations. Unknown means no coherent weighted axis. Limited means
    /// scale or connected surface evidence is weak. High does not imply complete skin coverage.
    /// Requires a valid rig hierarchy and a triangle mesh partitioned by material.</summary>
    public static LimbAnalysis Analyze(PmxModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var skeleton = new PmxLimbSkeleton(model.Bones);
        var surface = new PmxLimbSurface(model, skeleton.BodyBones());
        var locations = new List<LimbLocation>();
        foreach (var side in Enum.GetValues<LimbSide>())
        foreach (var part in Enum.GetValues<LimbPart>())
        {
            locations.Add(Locate(skeleton, surface, new(side, part)).Location);
        }
        return new(skeleton.Scale, locations);
    }

    internal static (LimbLocation Location, ShapeRejection Reason, IEnumerable<int> Bones) Locate(PmxLimbSkeleton skeleton,
        PmxLimbSurface surface, LimbKey key)
    {
        var (start, end) = key.Finger == null ? skeleton.Controls(key.Side, key.Part)
            : skeleton.FingerEnds(key.Side, key.Finger.Value);
        var candidates = (key.Finger == null ? skeleton.Candidates(key.Part, start, end)
            : skeleton.FingerCandidates(key.Side, key.Finger.Value, start, end)).ToArray();
        var best = candidates.Select(surface.Evaluate)
            .OfType<PmxLimbSurface.Match>()
            .OrderByDescending(result => result.SurfaceMass)
            .ThenByDescending(result => result.TotalWeight)
            .FirstOrDefault();

        var confidence = best == null ? LimbConfidence.Unknown
            : skeleton.Scale.Confidence == LimbConfidence.High && best.Evidence.ConnectedSpan >= MinimumSpan
                ? LimbConfidence.High : LimbConfidence.Limited;
        var reason = start < 0 || end < 0 ? ShapeRejection.MissingAnchor
            : skeleton.Scale.Confidence != LimbConfidence.High ? ShapeRejection.UnreliableScale
            : candidates.Length == 0 ? ShapeRejection.UnverifiedChain
            : best == null ? ShapeRejection.InsufficientWeight : ShapeRejection.None;
        // A failed weight test prevents automatic geometry. Retain verified bone
        // links for permission checks even when a manual capsule supplies the shape.
        var bones = best?.Evidence.Influences.Select(i => i.Bone) ?? candidates.SelectMany(c => c.Members);
        return (new(key.Side, key.Part, start, end, confidence, best?.Evidence), reason, bones);
    }
}

internal sealed record LimbCandidate(LimbPart Part, int[] Chain, Dictionary<int, double> Twists,
    Segment Axis, double Radius, double BendError, LimbAxis Bind, LimbAxis Bend, LimbAxis Twist, bool Finger = false)
{
    public IEnumerable<int> Members => Finger ? Chain : Chain.SkipLast(1).Concat(Twists.Keys);
}
