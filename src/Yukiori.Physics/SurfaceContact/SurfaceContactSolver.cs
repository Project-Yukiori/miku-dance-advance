// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Yukiori.Physics.SurfaceContact;

internal sealed record Correction(Point3[] Positions, double[] Offsets, double Scale);

/// <summary>
/// A local, outward-facing panel. Face indices refer to one pose, with the dense panel
/// vertices first. Surface faces use outward winding on their respective solids.
/// A zero displacement limit pins a vertex to the current pose.
/// </summary>
internal sealed class SurfaceContactSolver
{
    private readonly Panel panel;
    private readonly double[] limits;

    public SurfaceContactSolver(Face[] faces, double[] limits) : this(new Panel(faces), limits) { }

    internal SurfaceContactSolver(Panel panel, double[] limits)
    {
        this.panel = panel;
        if (limits.Length != panel.Count || limits.Any(c => !double.IsFinite(c) || c < 0))
            throw new ArgumentException("Expected one nonnegative finite limit per panel vertex.", nameof(limits));
        this.limits = limits.ToArray();
    }

    /// <summary>
    /// Tangent cross up points outward. Each optional segment clips a surface between
    /// the planes through its endpoints perpendicular to the segment. Output contains
    /// only panel vertices. Previous signed offsets break ties during a pinch only.
    /// </summary>
    public Correction Solve(Point3[] pose, Point3 tangent, Point3 up, Surface[] surfaces, double[]? previous = null) =>
        SolveCore(pose, tangent, up, surfaces, previous, rebound: false);

    /// <summary>
    /// L1, once per fixed physics step. Pass the last accepted Offsets for this panel,
    /// or null on start or discontinuity. Their sign carries the arrival side.
    /// Always supply the current uncorrected pose and frame, including during release.
    /// </summary>
    public Correction SolveWithRebound(Point3[] pose, Point3 tangent, Point3 up, Surface[] surfaces,
        double[]? previous = null) => SolveCore(pose, tangent, up, surfaces, previous, rebound: true);

    private Correction SolveCore(Point3[] pose, Point3 tangent, Point3 up, Surface[] surfaces,
        double[]? previous, bool rebound)
    {
        if (pose.Length < panel.Count || pose.Any(p => !p.IsFinite))
            throw new ArgumentException("Incomplete or nonfinite pose.", nameof(pose));
        if (previous != null)
        {
            if (previous.Length != panel.Count) throw new ArgumentException("Incomplete offsets.", nameof(previous));
            for (int i = 0; i < previous.Length; i++)
                if (!double.IsFinite(previous[i]) || Math.Abs(previous[i]) > limits[i])
                    throw new ArgumentException("Invalid previous offset.", nameof(previous));
        }

        var x = tangent.Unit();
        var y = x.Cross(up.Unit()).Cross(x).Unit();
        var outward = x.Cross(y);
        Point3 Project(Point3 p) => new(p.Dot(x), p.Dot(y), p.Dot(outward));
        Surface ProjectSurface(Surface surface) => surface.Axis is Segment axis
            ? surface with { Axis = new Segment(Project(axis.Start), Project(axis.End)) }
            : surface;

        var contacts = ProjectedContacts.Collect(panel, Array.ConvertAll(pose, Project),
            Array.ConvertAll(surfaces, ProjectSurface));
        return PanelCorrection.Solve(panel, pose[..panel.Count], outward.Unit(), contacts, limits, previous, rebound);
    }
}
