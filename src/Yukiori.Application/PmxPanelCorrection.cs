// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using System.Numerics;
using Yukiori.Animation;
using Yukiori.Formats;
using Yukiori.Physics.SurfaceContact;
using static Yukiori.Application.PmxLimbSkeleton;

namespace Yukiori.Application;

/// <summary>Positive penetration witnesses before limiting. A witness alone does not imply movement.</summary>
public sealed record PanelContactStep(int FirstFace, IReadOnlyDictionary<LimbPart, int> Witnesses,
    double Scale, bool Releasing, bool Skipped);

/// <summary>Sparse replacement positions in the input model space, indexed by original vertex.</summary>
public sealed record PanelCorrectionStep(IReadOnlyDictionary<int, Vector3> Positions, IReadOnlyList<PanelContactStep> Panels);

/// <summary>A pair of bound faces with overlapping projections, using original model face indices.</summary>
public readonly record struct BindContactCandidate(int FirstFace, LimbPart Part, int SupportFace, int PanelFace);

/// <summary>Automatic local post-skin correction on the selected hip side. Uses the forearm,
/// palm and thigh support meshes. One instance per character and continuous fixed-step stream.
/// Selected capsules also test between-step contact against moving triangles.
/// Assumes a short swing about the proximal joint, no twist, and linear
/// cloth motion in the hip frame. Sweeps require separation at both ends
/// and a material witness that stays on this side. Boxes use only skinned support.
/// Outward triangles spanning the hip plane use the local part of the
/// intersection. Both sides read the original pose and leave the seam fixed.
/// Uniformly reversed, isolated sheets may be reoriented once in bind space.
/// Folds, conflicting normals and possible outer layers can prevent recovery.
/// No body, joint or animation data is written.</summary>
public sealed class PmxPanelCorrection
{
    private static readonly PanelCorrectionStep Empty = new(
        System.Collections.ObjectModel.ReadOnlyDictionary<int, Vector3>.Empty, []);
    private const double LimitOverThigh = .02;
    private sealed record Binding(LocalPanel Panel, LimbPart[] Parts, int[] Faces, int[][] Support);

    private readonly List<Binding> panels = [];
    private readonly int vertexCount, boneCount;
    private readonly int hip, otherHip, start, end;

    internal bool HasPanels => panels.Count != 0;
    public ContactMode Mode { get; }
    public AutomaticContacts Mapping { get; }

    internal PmxPanelCorrection(PmxModel model, LimbSide side, ContactMode mode, AutomaticContacts mapping)
    {
        vertexCount = model.Vertices.Count;
        boneCount = model.Bones.Count;
        Mode = mode;
        Mapping = mapping;
        if (mapping.Hips is not { } hips) return;
        (hip, otherHip) = side == LimbSide.Right ? hips : (hips.Left, hips.Right);
        var limbs = mapping.Contacts.Where(c => c.Shape.Key.Side == side && c.Shape.Key.Finger == null &&
            c.Shape.Key.Part is LimbPart.Thigh or LimbPart.Forearm or LimbPart.Palm).ToArray();
        var thigh = limbs.Single(c => c.Shape.Key.Part == LimbPart.Thigh).Shape.Location;
        if (thigh.Confidence != LimbConfidence.High || thigh.Evidence is not { } evidence) return;
        start = evidence.Chain[0];
        end = evidence.Chain[^1];
        var across = Point(model.Bones[hip].Position) - Point(model.Bones[otherHip].Position);
        var normal = new Point3(across.X, 0, across.Z).Unit();
        Face Triangle(int i)
        {
            var f = model.Faces[i];
            return new(f.A, f.B, f.C);
        }
        var center = .5 * (Point(model.Bones[hip].Position) + Point(model.Bones[otherHip].Position));
        var frame = new HipFrame(center, normal);
        IEnumerable<Face> Surroundings(PanelRegion region)
        {
            var excluded = region.Faces.ToHashSet();
            foreach (var limb in mapping.Contacts)
                if (limb.Shape.Location is { Confidence: LimbConfidence.High, Evidence: { } support })
                    excluded.UnionWith(support.SupportFaces);
            for (int i = 0; i < model.Faces.Count; i++)
                if (!excluded.Contains(i)) yield return Triangle(i);
        }

        foreach (var region in mapping.Regions)
        {
            if (region.Rejection != PanelRejection.None) continue;
            int first = region.Faces[0];
            string key = first.ToString(CultureInfo.InvariantCulture);
            List<LocalSurface> surfaces = [];
            List<LimbPart> parts = [];
            List<int[]> supportFaces = [];
            foreach (var limb in limbs)
            {
                var rows = limb.Panels[key];
                var allowed = Enumerable.Range(0, rows.Count).Where(i => rows[i].Targets.Count != 0).ToArray();
                if (allowed.Length == 0 || limb.Shape.Location.Evidence is not { } support) continue;
                var part = limb.Shape.Key.Part;
                surfaces.Add(new(part == LimbPart.Thigh ? Side.Inside : Side.Outside,
                    support.SupportFaces.Select(Triangle).ToArray(), allowed,
                    rows.SelectMany(row => row.Targets).Distinct().ToArray(),
                    BindSweep(model, limb.Shape.Reference, support, normal)));
                parts.Add(part);
                supportFaces.Add(support.SupportFaces.ToArray());
            }
            if (surfaces.Count == 0) continue;
            var sheet = ProjectedContacts.OrientSheet(region.Faces.Select(Triangle).ToArray(), center,
                i => Point(model.Vertices[i].Position), i => Point(model.Vertices[i].Normal), Surroundings(region));
            var sources = surfaces.ToArray();
            var panel = new LocalPanel(sheet, region.Transition, LimitOverThigh * evidence.Length, sources,
                i => frame.Project(Point(model.Vertices[i].Position)));
            panels.Add(new(panel, parts.ToArray(), region.Faces.ToArray(), supportFaces.ToArray()));
        }
    }

    private static SweepBinding? BindSweep(PmxModel model, ShapeReference reference, LimbEvidence evidence,
        Point3 normal)
    {
        var frame = new HipFrame(default, normal);
        Segment Spine(Point3 a, Point3 b) => new(frame.Project(a), frame.Project(b));
        List<Capsule> capsules = [];
        if (reference.Capsule is { } c)
            capsules.Add(new(Spine(Point(c.Start), Point(c.End)), c.Radius));
        foreach (int i in reference.BodyIndices)
        {
            var body = PmxLimbShapes.Body(i, model.RigidBodies[i]);
            if (body.Kind == Physics.PhysicsShapeKind.Box) continue;
            var half = body.Kind == Physics.PhysicsShapeKind.Capsule ? (.5 * body.Size.Y) * body.Y : default;
            capsules.Add(new(Spine(body.Center - half, body.Center + half), body.Size.X));
        }

        return capsules.Count == 0 ? null : new(evidence.Chain[0], evidence.Chain[^1],
            Spine(Point(evidence.Bind.Start), Point(evidence.Bind.End)), capsules.ToArray());
    }

    /// <summary>Enumerate permitted support and panel pairs whose closed bounds overlap
    /// in the bind hip projection. Includes clearances and back faces. These are neither
    /// contact witnesses nor a filter for later poses or capsule sweeps.</summary>
    public IEnumerable<BindContactCandidate> QueryBindCandidates() => Candidates(current: false);

    /// <summary>Snapshot of permitted closed overlaps in the most recent uncorrected
    /// step, excluding skipped panels. Empty before the first step and after Reset.
    /// Does not include between-step sweeps or rebound history.</summary>
    public IReadOnlyList<BindContactCandidate> QueryCurrentCandidates() => Candidates(current: true).ToArray();

    private IEnumerable<BindContactCandidate> Candidates(bool current)
    {
        foreach (var item in panels)
            foreach (var (source, support, sheet) in item.Panel.Candidates(current))
                yield return new(item.Faces[0], item.Parts[source], item.Support[source][support], item.Faces[sheet]);
    }

    // The preview pair and the live pair share one immutable mapping and panel order.
    internal void HoldReleaseFrom(PmxPanelCorrection live)
    {
        for (int i = 0; i < panels.Count; i++)
            panels[i].Panel.HoldReleaseFrom(live.panels[i].Panel);
    }

    public void Reset()
    {
        foreach (var item in panels) item.Panel.Reset();
    }

    /// <summary>Advance once with a completed sample of the bound character. Pass the same
    /// unmodified sample to both sides. A deferred sample evaluates only conservative
    /// candidates, sweep endpoints and the sheet needed for constraints or release.
    /// SDEF and QDEF faces bypass linear box rejection. Existing CPU results
    /// are reused. Geometry outside this set is not inspected
    /// for collapse until needed. Call Reset on discontinuities.</summary>
    public PanelCorrectionStep Step(CharacterSample sample)
    {
        if (panels.Count == 0) return Empty;
        ArgumentNullException.ThrowIfNull(sample);
        var deformation = sample.Deformation;
        if (sample.BoneWorldMatrices.Length != boneCount ||
            (deformation?.Model.VertexCount ?? sample.Vertices.Length) != vertexCount)
            throw new ArgumentException("Pose dimensions must match the bound character.", nameof(sample));
        var bones = Array.ConvertAll(sample.BoneWorldMatrices, m => m.Translation);
        if (deformation is { IsMaterialized: false })
            return Advance(default, bones, new PanelSkin(deformation, sample.LocalSkin!));
        var full = deformation?.Materialize() ?? sample.Vertices;
        return Step(Array.ConvertAll(full, v => v.Position), bones);
    }

    /// <summary>Supply uncorrected skinned positions and bone origins in the same upright,
    /// +Y model space, once per fixed step. Call Reset on discontinuities. Off reads neither span.</summary>
    public PanelCorrectionStep Step(ReadOnlySpan<Vector3> positions, ReadOnlySpan<Vector3> bones)
        => Advance(positions, bones, null);

    private PanelCorrectionStep Advance(ReadOnlySpan<Vector3> positions, ReadOnlySpan<Vector3> bones, IPanelSkin? skin)
    {
        if (panels.Count == 0) return Empty;
        var a = Point(bones[hip]);
        var b = Point(bones[otherHip]);
        var outward = new Point3(a.X - b.X, 0, a.Z - b.Z);
        var axis = new Segment(Point(bones[start]), Point(bones[end]));
        if (!a.IsFinite || !b.IsFinite || !axis.Start.IsFinite || !axis.End.IsFinite ||
            outward.Length() <= ProjectedContacts.DepthTolerance ||
            (axis.End - axis.Start).Length() <= ProjectedContacts.DepthTolerance)
        {
            Reset();
            return Empty;
        }
        Dictionary<int, Vector3> updates = [];
        List<PanelContactStep> diagnostics = [];
        var normal = outward.Unit();
        foreach (var item in panels)
        {
            var step = item.Panel.Step(positions, .5 * (a + b), normal, axis, updates, bones, skin);
            diagnostics.Add(new(item.Faces[0], item.Parts.Zip(step.Witnesses).ToDictionary().AsReadOnly(),
                step.Scale, step.Releasing, step.Skipped));
        }
        return new(updates.AsReadOnly(), diagnostics.AsReadOnly());
    }
}
