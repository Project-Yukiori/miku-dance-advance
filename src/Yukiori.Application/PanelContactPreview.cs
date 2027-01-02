// Copyright (c) 2027 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Yukiori.Animation;
using Yukiori.Core;
using Yukiori.Formats;
using Yukiori.Physics.SurfaceContact;

namespace Yukiori.Application;

public sealed partial class SceneAnimationSession
{
    /// <summary>Replace this rigid actor's binding and publish post-skin corrections on the
    /// current graph. Optional observers still receive the original skin at physics boundaries.
    /// Off restores the original pose immediately. Change CPU demand without rebinding.</summary>
    public void SetPanelContactPreview(Guid objectId, ContactMode mode = ContactMode.Off,
        IEnumerable<IPanelContactConsumer>? consumers = null, string? modelSha256 = null, LimbProfile? profile = null)
        => SetContacts(objectId, consumers ?? [], mode, modelSha256, profile, writePreview: true);

    private static PanelNormals PrepareNormals(PmxModel model, AutomaticContacts mapping)
        => new(mapping.Regions.Where(region => region.Rejection == PanelRejection.None)
            .SelectMany(region => region.Faces).Select(index =>
            {
                var face = model.Faces[index];
                return new Face(face.A, face.B, face.C);
            }));

    private void BindContacts(int index, PanelContactPlayback? playback)
    {
        var entry = entries[index];
        var controller = entry.Controller!;
        controller.BindPanelContacts(playback);
        if (entry.PanelFrame == null && playback?.WritesPreview != true) return;

        // Rebind from the unmodified actor sample, even when the new mode has no targets.
        var next = (Entry[])entries.Clone();
        next[index] = entry with { LocalFrame = SharedLocalFrame(entry, controller.CurrentSample), PanelFrame = null };
        try
        {
            published = Compose(next, published);
            entries = next;
        }
        catch (Exception error)
        {
            MarkFault(error);
            throw;
        }
    }

    // Compose only completed displays. Catch-up ticks and deferred leaves never
    // spend time rebuilding normals or replacing chunks on an unpublished pose.
    private static void ApplyPanelPreviews(Entry[] input)
    {
        for (int i = 0; i < input.Length; i++)
        {
            var entry = input[i];
            if (entry.Controller?.PanelContacts is not { WritesPreview: true } playback ||
                ReferenceEquals(entry.PanelFrame, entry.LocalFrame)) continue;
            var local = playback.Apply(entry.Motion!.Model, entry.Controller.PanelDisplayPose, entry.LocalFrame);
            input[i] = entry with { LocalFrame = local, PanelFrame = local };
        }
    }
}

public sealed partial class CharacterAnimationController
{
    internal CharacterSample PanelDisplayPose => MatchDisplayedSkin(sampledPose!);
}

internal sealed partial class PanelContactPlayback
{
    private (CharacterSample Pose, PanelCorrectionStep Right, PanelCorrectionStep Left) visible;
    internal bool WritesPreview => normals != null;

    internal OriginalFrameScene Apply(PmxModel model, CharacterSample pose, OriginalFrameScene raw)
    {
        // Fractional playback can have a new display palette without a physics callback.
        // Evaluate that pose statically, holding the current release age without advancing it.
        var (a, b) = SameInputs(pose, visible.Pose.BoneWorldMatrices, visible.Pose.SkinMorphs)
            ? (visible.Right, visible.Left)
            : EvaluateDisplay(model, pose, null, ResolveVertices(pose));
        if (a.Positions.Count == 0 && b.Positions.Count == 0) return raw;

        // Both sides own disjoint original indices. Never widen the solver's permissions.
        var positions = a.Positions.Concat(b.Positions).ToDictionary();
        SceneVertex Read(int i) => pose.LocalSkin?.Read(i) ?? pose.Vertices[i];
        var rotated = normals!.Rotate(positions, i => Read(i).Position, i => Read(i).Normal);
        var snapshot = raw.Surface.Snapshot;
        var edits = positions.Keys.Order().Select(i => new SceneVertexCorrection(i, positions[i], rotated[i])).ToArray();
        var corrections = new SceneVertexCorrections(snapshot.VertexCount, edits);
        OriginalOutlineData? outline;
        if (snapshot.WholeDeformation is { } deferred)
        {
            snapshot = snapshot.WithDeferredDeformation(new(deferred, corrections));
            outline = raw.Outline?.WithDeferredSurface(snapshot);
        }
        else
        {
            var ranges = Array.ConvertAll(edits, edit => (edit.Index, 1));
            snapshot = snapshot.WithComposedVertexChunks(ranges,
                (slot, _, destination) => destination[0] = corrections.Apply(slot, destination[0]));
            outline = raw.Outline?.WithSurfaceVertexChunks(snapshot, ranges, raw.Outline.Materials, 1);
        }
        return new(new(snapshot, raw.Surface.Materials, raw.Surface.Profile), outline,
            raw.OutlineOptions, raw.Options, raw.Materials, raw.Lighting, raw.EditorOverlay);
    }
}
