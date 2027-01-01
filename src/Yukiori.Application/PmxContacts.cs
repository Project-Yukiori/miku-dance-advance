// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using Yukiori.Formats;
using Yukiori.Physics.SurfaceContact;

namespace Yukiori.Application;

/// <summary>Local post-skin correction only. Never changes the underlying body filters.</summary>
public enum ContactMode { Off, Standard, Enhanced }

/// <summary>One selected panel. Supply original triangle indices and all transition and free
/// vertices. Fixed vertices must be omitted from ActiveVertices.</summary>
public sealed record ContactPanel(string Target, IReadOnlyList<int> Faces, IReadOnlyList<int> ActiveVertices);

/// <summary>Permission records the original relation even when the reference is unavailable.
/// Generate constraints only for faces with targets. Limit writeback to those vertices for
/// this limb. Do not combine the permissions of different limbs or neighboring faces.</summary>
public sealed record FaceContact(int Face, ContactPermission Permission, IReadOnlyList<ContactPair> Pairs,
    IReadOnlyList<int> SoftExcluded, IReadOnlyList<int> Targets);

public sealed record LimbContacts(LimbShape Shape, IReadOnlyDictionary<string, IReadOnlyList<FaceContact>> Panels);

/// <summary>Hip indices are absent for ambiguous rigs. Regions include rejected candidates.
/// Contacts are keyed by the invariant decimal index of the first face in each accepted region.</summary>
public sealed record AutomaticContacts((int Right, int Left)? Hips, IReadOnlyList<PanelRegion> Regions,
    IReadOnlyList<LimbContacts> Contacts);

/// <summary>Opt-in contact mapping at bind time. Does not modify the model or register bodies.</summary>
public static class PmxContacts
{
    /// <summary>Analyze once at import. Assumes a +Y upright bilateral rig and weighted
    /// hanging chains. Narrow, detached or rigid panels can be missed. Coats and segmented
    /// armor with similar joints can also qualify. Only per-face Targets may be moved.</summary>
    public static AutomaticContacts AnalyzeAutomatic(PmxModel model) => AnalyzeAutomatic(model, false);

    public static AutomaticContacts AnalyzeAutomaticEnhanced(PmxModel model) => AnalyzeAutomatic(model, true);

    /// <summary>Prepare a local pass for one side of a character. Off skips analysis entirely.
    /// Existing Analyze methods remain inspection APIs and never enable independent contacts.</summary>
    public static PmxPanelCorrection PrepareAutomatic(PmxModel model, LimbSide side, ContactMode mode = ContactMode.Off)
        => Prepare(model, side, mode, null);

    /// <summary>Use the model-bound profile, including exclusions by accepted region key.
    /// Explicit allows cannot relax automatic safety checks or enable masked contacts in Standard.</summary>
    public static PmxPanelCorrection PrepareAutomatic(PmxModel model, LimbSide side, ContactMode mode,
        string modelSha256, LimbProfile profile)
        => Prepare(model, side, mode, PmxLimbShapes.Validate(modelSha256, profile));

    private static PmxPanelCorrection Prepare(PmxModel model, LimbSide side, ContactMode mode, LimbProfile? profile)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        if (!Enum.IsDefined(side)) throw new ArgumentOutOfRangeException(nameof(side));
        AutomaticContacts mapping = mode == ContactMode.Off ? new(null, [], []) :
            AnalyzeAutomatic(model, mode == ContactMode.Enhanced, mode, profile);
        return new(model, side, mode, mapping);
    }

    private static AutomaticContacts AnalyzeAutomatic(PmxModel model, bool enhanced,
        ContactMode? mode = null, LimbProfile? profile = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        var skeleton = new PmxLimbSkeleton(model.Bones);
        var surface = new PmxLimbSurface(model, skeleton.BodyBones());
        var frame = skeleton.PanelReference(model.RigidBodies.Where(b => b.Operation != PmxRigidBodyOperation.Static)
            .Select(b => b.BoneIndex).ToHashSet());
        var regions = frame == null ? [] : surface.IdentifyPanels(frame, skeleton.Probes);
        var panels = regions.Where(p => p.Rejection == PanelRejection.None).Select(p =>
            new ContactPanel(p.Faces[0].ToString(CultureInfo.InvariantCulture), p.Faces,
                p.Transition.Concat(p.Free).ToArray()));
        var shapes = PmxLimbShapes.Analyze(model, skeleton, surface, profile, enhanced);
        return new(frame == null ? null : (frame.Right, frame.Left), regions, Bind(model, panels, shapes, mode));
    }

    public static IReadOnlyList<LimbContacts> Analyze(PmxModel model, IEnumerable<ContactPanel> panels) =>
        Bind(model, panels, PmxLimbShapes.Analyze(model));

    public static IReadOnlyList<LimbContacts> Analyze(PmxModel model, IEnumerable<ContactPanel> panels,
        string modelSha256, LimbProfile profile) =>
        Bind(model, panels, PmxLimbShapes.Analyze(model, modelSha256, profile));

    public static IReadOnlyList<LimbContacts> AnalyzeEnhanced(PmxModel model, IEnumerable<ContactPanel> panels) =>
        Bind(model, panels, PmxLimbShapes.AnalyzeEnhanced(model));

    public static IReadOnlyList<LimbContacts> AnalyzeEnhanced(PmxModel model, IEnumerable<ContactPanel> panels,
        string modelSha256, LimbProfile profile) =>
        Bind(model, panels, PmxLimbShapes.AnalyzeEnhanced(model, modelSha256, profile));

    private sealed record Region(int Face, int[] Active, int[] Soft, int[] Bodies, bool Complete);

    private static IReadOnlyList<LimbContacts> Bind(PmxModel model, IEnumerable<ContactPanel> panels,
        IReadOnlyList<LimbShape> shapes, ContactMode? mode = null)
    {
        ArgumentNullException.ThrowIfNull(panels);
        var filters = model.RigidBodies.Select(b => b.Group <= 15
            ? new ContactFilter(b.Group, b.CollisionGroup)
            : throw new InvalidDataException("Invalid collision group.")).ToArray();
        var regions = MapRegions(model, panels);
        var results = new List<LimbContacts>();
        foreach (var shape in shapes)
        {
            if (shape.Contacts.Keys.Any(key => !regions.ContainsKey(key)))
                throw new ArgumentException("Unknown contact target.", nameof(panels));
            var contacts = new Dictionary<string, IReadOnlyList<FaceContact>>(StringComparer.Ordinal);
            foreach (var (key, faces) in regions)
            {
                bool? choice = shape.Contacts.TryGetValue(key, out bool allow) ? allow : null;
                contacts.Add(key, faces.Select(face => Resolve(filters, shape, face, choice, mode)).ToArray());
            }
            results.Add(new(shape, contacts));
        }
        return results;
    }

    private static FaceContact Resolve(ContactFilter[] filters, LimbShape shape, Region face, bool? choice, ContactMode? mode)
    {
        var (permission, pairs) = ContactFilter.Resolve(filters, shape.RelatedBodies, face.Bodies,
            face.Complete && shape.HasVerifiedChain);
        bool ordinary = permission is ContactPermission.Mutual or ContactPermission.Auxiliary;
        bool enabled = shape.Reference.Source != ShapeSource.Skip && permission != ContactPermission.Unresolved;
        if (mode == null)
            enabled &= choice ?? ordinary;
        else
            enabled &= choice != false && shape.Location.Confidence == LimbConfidence.High &&
                (ordinary || (mode == ContactMode.Enhanced && permission == ContactPermission.Masked));
        return new(face.Face, permission, pairs, face.Soft, enabled ? face.Active : []);
    }

    private static Dictionary<string, Region[]> MapRegions(PmxModel model, IEnumerable<ContactPanel> panels)
    {
        var bodies = Enumerable.Range(0, model.RigidBodies.Count).ToLookup(i => model.RigidBodies[i].BoneIndex);
        HashSet<int> soft = model.SoftBodies.Count == 0 ? [] : PmxSoftBodyAdapter.Topology(model)
            .SelectMany(surface => surface.Vertices).ToHashSet();
        var seen = new HashSet<int>();
        var fixedVertices = new HashSet<int>();
        var claimed = new HashSet<int>();
        var result = new Dictionary<string, Region[]>(StringComparer.Ordinal);
        foreach (var panel in panels)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(panel.Target);
            var active = panel.ActiveVertices.ToHashSet();
            var used = new HashSet<int>();
            var regions = new List<Region>();
            foreach (int i in panel.Faces)
            {
                if ((uint)i >= model.Faces.Count || !seen.Add(i))
                    throw new ArgumentException("Invalid or duplicate panel face.", nameof(panels));
                var triangle = model.Faces[i];
                int[] ids = new Face(triangle.A, triangle.B, triangle.C).Ids.Distinct().ToArray();
                fixedVertices.UnionWith(ids.Where(v => !active.Contains(v)));
                var local = ids.Where(active.Contains).ToArray();
                used.UnionWith(local);
                int[] movable = local.Where(v => !soft.Contains(v)).ToArray();
                var links = new HashSet<int>();
                bool complete = ids.Length == 3;
                foreach (int v in movable)
                    complete &= Collect(model, v, bodies, links);
                regions.Add(new(i, movable, local.Where(soft.Contains).ToArray(), links.Order().ToArray(), complete));
            }
            if (regions.Count == 0 || !used.SetEquals(active))
                throw new ArgumentException("Invalid panel membership.", nameof(panels));
            if (claimed.Overlaps(active))
                throw new ArgumentException("Shared active vertex.", nameof(panels));
            claimed.UnionWith(active);
            result.Add(panel.Target, regions.ToArray());
        }
        if (claimed.Overlaps(fixedVertices))
            throw new ArgumentException("Active vertex fixed by another panel.", nameof(panels));
        return result;
    }

    // Never promote a dominant weight or the playback fallback to sole owner.
    private static bool Collect(PmxModel model, int vertex, ILookup<int, int> bodies, HashSet<int> links)
    {
        var source = model.Vertices[vertex];
        var binding = PmxCharacterRigAdapter.CreateBinding(source, model.Bones.Count, allowFallback: false);
        bool found = false;
        bool complete = Enum.IsDefined(source.WeightType);
        for (int i = 0; i < 4; i++)
        {
            if (source.BoneWeights[i] > 0 && (uint)source.BoneIndices[i] >= model.Bones.Count) complete = false;
            int bone = binding.Bone(i);
            float weight = binding.Weight(i);
            if (!float.IsFinite(weight) || weight < 0) complete = false;
            if (weight <= 0) continue;
            found = true;
            if ((uint)bone >= model.Bones.Count || !bodies.Contains(bone)) complete = false;
            else links.UnionWith(bodies[bone]);
        }
        return found && complete;
    }
}
