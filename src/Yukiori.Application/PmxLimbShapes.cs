// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json.Serialization;
using Yukiori.Formats;
using Yukiori.Physics;
using Yukiori.Physics.SurfaceContact;
using static Yukiori.Application.PmxLimbSkeleton;

namespace Yukiori.Application;

public enum LimbFinger { Index, Middle, Ring, Little }
public readonly record struct LimbKey(LimbSide Side, LimbPart Part, LimbFinger? Finger = null);
public sealed record LimbOverride(ReferenceCapsule? Capsule, IReadOnlyDictionary<string, bool> Contacts);
public sealed record LimbProfile(string ModelSha256, IReadOnlyDictionary<LimbKey, LimbOverride> Overrides);

/// <summary>RelatedBodies contains all associated source indices, even rejected or replaced ones.
/// Contacts are explicit per-target choices for the enhancement layer only. Neither the selected
/// reference nor a missing link grants collision permission.</summary>
public sealed record LimbShape(LimbKey Key, LimbLocation Location, IReadOnlyList<int> RelatedBodies,
    ShapeAnalysis Analysis, ShapeReference Reference, IReadOnlyDictionary<string, bool> Contacts)
{
    /// <summary>Present only for an enhanced retry. Analysis retains the standard result,
    /// including its rejection. Use Reference for the final geometry.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SectionEstimate? Enhancement { get; init; }

    internal bool HasVerifiedChain { get; init; }
}

/// <summary>Opt-in bind-space analysis. The four finger shafts on each hand run from the first
/// to third joints. No fingertip extrapolation, physics registration or playback mutation.</summary>
public static class PmxLimbShapes
{
    public static IReadOnlyList<LimbShape> Analyze(PmxModel model) => AnalyzeCore(model, null, false);

    /// <summary>Additionally consider partial arm sections corroborated by the adjacent
    /// segment's mesh. Does not change contact permissions or replace a usable reference.</summary>
    public static IReadOnlyList<LimbShape> AnalyzeEnhanced(PmxModel model) => AnalyzeCore(model, null, true);

    /// <summary>The caller supplies the SHA-256 of the original model bytes. Reuse the same
    /// profile on reanalysis. Automatic results and manual choices are kept separate.</summary>
    public static IReadOnlyList<LimbShape> Analyze(PmxModel model, string modelSha256, LimbProfile profile)
        => AnalyzeCore(model, Validate(modelSha256, profile), false);

    public static IReadOnlyList<LimbShape> AnalyzeEnhanced(PmxModel model, string modelSha256, LimbProfile profile)
        => AnalyzeCore(model, Validate(modelSha256, profile), true);

    internal static LimbProfile Validate(string modelSha256, LimbProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (modelSha256 is not { Length: 64 } || !modelSha256.All(char.IsAsciiHexDigit) ||
            !modelSha256.Equals(profile.ModelSha256, StringComparison.OrdinalIgnoreCase) || profile.Overrides == null)
            throw new ArgumentException("Invalid profile binding.", nameof(profile));
        return profile;
    }

    private static List<LimbShape> AnalyzeCore(PmxModel model, LimbProfile? profile, bool enhanced)
    {
        ArgumentNullException.ThrowIfNull(model);
        var skeleton = new PmxLimbSkeleton(model.Bones);
        return Analyze(model, skeleton, new PmxLimbSurface(model, skeleton.BodyBones()), profile, enhanced);
    }

    internal static List<LimbShape> Analyze(PmxModel model, PmxLimbSkeleton skeleton,
        PmxLimbSurface surface, LimbProfile? profile, bool enhanced)
    {
        var edits = profile?.Overrides.ToDictionary() ?? [];
        var result = new List<LimbShape>();
        foreach (var key in Keys())
        {
            var (location, reason, bones) = PmxLimbAdapter.Locate(skeleton, surface, key);
            var members = bones.ToHashSet();
            // A control anchor alone is not a verified chain. Keep this evidence independent
            // of the scale and skin checks that select automatic geometry.
            bool verified = members.Count != 0;
            if (location.ControlStart >= 0) members.Add(location.ControlStart);
            var links = Enumerable.Range(0, model.RigidBodies.Count)
                .Where(i => members.Contains(model.RigidBodies[i].BoneIndex)).ToArray();
            var analysis = reason == ShapeRejection.None
                ? Inspect(model, key, location, skeleton, surface, links) : ShapeAnalysis.Skip(reason);
            var contacts = new Dictionary<string, bool>(StringComparer.Ordinal);
            var reference = edits.Remove(key, out var edit)
                ? Apply(edit, contacts, analysis.Automatic) : analysis.Automatic;
            result.Add(new(key, location, links, analysis, reference, contacts) { HasVerifiedChain = verified });
        }
        if (edits.Count != 0) throw new ArgumentException("Unknown limb binding.", nameof(profile));
        if (enhanced) Enhance(result, surface);
        return result;
    }

    private static void Enhance(List<LimbShape> shapes, PmxLimbSurface surface)
    {
        for (int i = 0; i < shapes.Count; i++)
        {
            var shape = shapes[i];
            if (shape.Key.Part is not (LimbPart.UpperArm or LimbPart.Forearm) ||
                shape.Reference.Source != ShapeSource.Skip ||
                shape.Analysis.Fit is not (SurfaceFit.SparseSections or SurfaceFit.OneSided)) continue;

            var evidence = shape.Location.Evidence!;
            var axis = new Segment(Point(evidence.Bind.Start), Point(evidence.Bind.End));
            var bounds = new RadiusRange(shape.Analysis.MinimumRadius, shape.Analysis.MaximumRadius);
            var (points, faces) = surface.Geometry(evidence);
            var estimate = SegmentSections.Corroborate(axis, points, faces, bounds,
                Neighbor(start: true), Neighbor(start: false));
            var reference = estimate.Status == SectionStatus.Accepted &&
                SegmentShapes.Auxiliary(axis, bounds, estimate.LocalRadius!.Value) is { } capsule
                ? new ShapeReference(ShapeSource.LocalSections, [], capsule) : shape.Reference;
            shapes[i] = shape with { Enhancement = estimate, Reference = reference };

            // Only independently fitted meshes across the shared joint qualify.
            // Height cancels when comparing the two nominal radius proportions.
            double? Neighbor(bool start)
            {
                foreach (var other in shapes)
                {
                    if (other.Key.Side != shape.Key.Side || other.Key.Finger != null ||
                        other.Reference.Source != ShapeSource.Mesh) continue;
                    if (start ? other.Location.ControlEnd == shape.Location.ControlStart
                        : other.Location.ControlStart == shape.Location.ControlEnd)
                        return other.Reference.Capsule!.Value.Radius * Proportions(shape.Key).RadiusOverHeight
                            / Proportions(other.Key).RadiusOverHeight;
                }
                return null;
            }
        }
    }

    private static ShapeReference Apply(LimbOverride edit, Dictionary<string, bool> contacts, ShapeReference automatic)
    {
        if (edit?.Contacts == null) throw new ArgumentException("Invalid limb override.", nameof(edit));
        foreach (var (target, allow) in edit.Contacts)
        {
            if (string.IsNullOrWhiteSpace(target)) throw new ArgumentException("Empty contact target.", nameof(edit));
            contacts.Add(target, allow);
        }
        if (edit.Capsule is not { } capsule) return automatic;
        if (!Point(capsule.Start).IsFinite || !Point(capsule.End).IsFinite || capsule.Start == capsule.End ||
            !double.IsFinite(capsule.Radius) || capsule.Radius <= 0)
            throw new ArgumentException("Invalid reference capsule.", nameof(edit));
        return new(ShapeSource.Manual, [], capsule);
    }

    private static IEnumerable<LimbKey> Keys()
    {
        foreach (var side in Enum.GetValues<LimbSide>())
        {
            foreach (var part in Enum.GetValues<LimbPart>()) yield return new(side, part);
            foreach (var finger in Enum.GetValues<LimbFinger>()) yield return new(side, LimbPart.Palm, finger);
        }
    }

    private static ShapeAnalysis Inspect(PmxModel model, LimbKey key, LimbLocation location,
        PmxLimbSkeleton skeleton, PmxLimbSurface surface, int[] links)
    {
        var scale = skeleton.Scale;
        var evidence = location.Evidence!;
        var axis = new Segment(Point(evidence.Bind.Start), Point(evidence.Bind.End));
        double torso = (Point(model.Bones[scale.Head].Position) - Point(model.Bones[scale.Waist].Position)).Length();
        var (points, faces) = surface.Geometry(evidence);
        var across = key is { Part: LimbPart.Palm, Finger: null }
            ? skeleton.PalmWidth(key.Side, axis, location.ControlStart) : null;
        return SegmentShapes.Analyze(axis, scale.Height, torso, Proportions(key),
            links.Select(i => Body(i, model.RigidBodies[i])), points, faces, location.Confidence == LimbConfidence.High, across);
    }

    internal static SegmentBody Body(int index, PmxRigidBody body)
    {
        var transform = PhysicsMath.PmxBodyTransform(body.Translation, body.Rotation);
        return new(index, (PhysicsShapeKind)body.Shape, Point(body.ShapeSize), Point(body.Translation),
            new(transform.M11, transform.M12, transform.M13), new(transform.M21, transform.M22, transform.M23),
            new(transform.M31, transform.M32, transform.M33));
    }

    // Length interval relative to height, radius caps relative to length/height/torso,
    // then fallback radius relative to length/height. Finger shafts use slender arm caps.
    private static SegmentProportions Proportions(LimbKey key) => key.Part switch
    {
        LimbPart.UpperArm => new(.08, .28, .23, .037, .11, .145, .026),
        LimbPart.Forearm => new(.07, .26, .23, .037, .11, .135, .022),
        LimbPart.Palm when key.Finger != null => new(.012, .07, .23, .037, .11, .11, .006),
        LimbPart.Palm => new(.025, .115, .65, .042, .12, .31, .020),
        LimbPart.Thigh => new(.15, .45, .27, .082, .24, .16, .052),
        _ => throw new ArgumentOutOfRangeException(nameof(key))
    };
}
