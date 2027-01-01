// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;

namespace Yukiori.Physics.SurfaceContact;

public enum ShapeSource { Skip, Author, Mesh, Skeleton, Manual, LocalSections }
public enum BodySelection { NotChecked, Missing, Rejected, InsufficientCoverage, Reused }
public enum ShapeRejection
{
    None, MissingAnchor, UnverifiedChain, InsufficientWeight, UnreliableScale, ImplausibleLength,
    EstimateOutsideBounds
}

public readonly record struct ReferenceCapsule(Vector3 Start, Vector3 End, double Radius);
public sealed record ShapeReference(ShapeSource Source, IReadOnlyList<int> BodyIndices,
    ReferenceCapsule? Capsule = null);

/// <summary>Measurements include rejected candidates. Empty measurements on a skipped
/// axis do not imply that no bodies are bound. Coverage is the best continuous run.</summary>
public sealed record ShapeAnalysis(ShapeReference Automatic, ShapeRejection Rejection,
    IReadOnlyList<BodyMeasurement> Measurements, double Coverage, double MinimumRadius, double MaximumRadius,
    SurfaceFit Fit, double? EstimatedRadius)
{
    public BodySelection Selection => Automatic.Source == ShapeSource.Author ? BodySelection.Reused
        : Fit == SurfaceFit.NotAttempted ? BodySelection.NotChecked
        : Measurements.Count == 0 ? BodySelection.Missing
        : Coverage > 0 ? BodySelection.InsufficientCoverage : BodySelection.Rejected;

    internal static ShapeAnalysis Skip(ShapeRejection reason) =>
        new(new(ShapeSource.Skip, []), reason, [], 0, 0, 0, SurfaceFit.NotAttempted, null);
}

internal readonly record struct SegmentProportions(double MinLength, double MaxLength,
    double CapOverLength, double CapOverHeight, double CapOverTorso, double RadiusOverLength, double RadiusOverHeight);

internal static class SegmentShapes
{
    public static ShapeAnalysis Analyze(Segment axis, double height, double torso, SegmentProportions ratios,
        IEnumerable<SegmentBody> bodies, Dictionary<int, Point3> points, Face[] faces, bool reliable, Point3? across)
    {
        double length = (axis.End - axis.Start).Length();
        if (!(length > 0 && length >= ratios.MinLength * height && length <= ratios.MaxLength * height))
            return ShapeAnalysis.Skip(ShapeRejection.ImplausibleLength);

        double cap = Math.Min(ratios.CapOverLength * length,
            Math.Min(ratios.CapOverHeight * height, ratios.CapOverTorso * torso));
        var bounds = SegmentSections.Bounds(axis, points.Values, cap, reliable);
        var measurements = bodies.Select(b => SegmentBodies.Measure(axis, bounds, b)).ToArray();
        var (coverage, indices) = SegmentBodies.Select(measurements);
        ShapeAnalysis Result(ShapeReference reference, SurfaceFit status, double? estimate = null) =>
            new(reference, reference.Source == ShapeSource.Skip ? ShapeRejection.EstimateOutsideBounds : ShapeRejection.None,
                measurements, coverage, bounds.Minimum, bounds.Maximum, status, estimate);

        if (indices.Length != 0) return Result(new(ShapeSource.Author, indices), SurfaceFit.NotAttempted);
        var (fit, radius) = SegmentSections.Fit(axis, points, faces, reliable, across);
        if (fit == SurfaceFit.Accepted)
        {
            if (Auxiliary(axis, bounds, radius) is { } mesh) return Result(new(ShapeSource.Mesh, [], mesh), fit);
            fit = SurfaceFit.OutsideBounds;
        }
        double estimated = Math.Min(ratios.RadiusOverLength * length, ratios.RadiusOverHeight * height);
        return Result(Auxiliary(axis, bounds, estimated) is { } fallback
            ? new(ShapeSource.Skeleton, [], fallback) : new(ShapeSource.Skip, []), fit, estimated);
    }

    internal static ReferenceCapsule? Auxiliary(Segment axis, RadiusRange bounds, double r)
    {
        // Coaxial by construction. Insetting by at most the radius covers both
        // ends. The largest allowed radius (.65 L) keeps the span below 2.5 L.
        if (bounds.Check(r) != ShapeIssue.None) return null;
        var delta = axis.End - axis.Start;
        var inset = Math.Min(r / delta.Length(), .25) * delta;
        return new(ToVector(axis.Start + inset), ToVector(axis.End - inset), r);
    }

    private static Vector3 ToVector(Point3 p) => new((float)p.X, (float)p.Y, (float)p.Z);
}
