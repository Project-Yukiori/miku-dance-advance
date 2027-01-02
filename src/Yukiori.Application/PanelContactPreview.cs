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

/// <summary>One completed actor-local display before placement. Version counts output samples
/// within a binding, independently of solver ticks. A null correction keeps the raw skin.</summary>
public sealed record PanelPreviewFrame(long Version, OriginalFrameScene LocalFrame, SceneVertexCorrections? Corrections);

/// <summary>At most two published displays. No previous sample survives a cut or a new binding.</summary>
public sealed record PanelPreviewHistory(PanelPreviewFrame Current, PanelPreviewFrame? Previous);

public sealed partial class SceneAnimationSession
{
    /// <summary>Complete pending preview leaves and return this actor's immutable display pair.
    /// Off, observation-only bindings and actors without eligible panels have no history.</summary>
    public PanelPreviewHistory? GetPanelPreviewHistory(Guid objectId)
    {
        RequireHealthy();
        return entries[Index(objectId)].PanelHistory;
    }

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
        if (entry.PanelHistory == null && playback?.WritesPreview != true) return;

        // Rebind from the unmodified actor sample, even when the new mode has no targets.
        var next = (Entry[])entries.Clone();
        next[index] = entry with { LocalFrame = SharedLocalFrame(entry, controller.CurrentSample), PanelHistory = null };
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
                ReferenceEquals(entry.PanelHistory?.Current.LocalFrame, entry.LocalFrame)) continue;
            var history = playback.Display(entry.Motion!.Model, entry.Controller.PanelDisplayPose,
                entry.LocalFrame, entry.PanelHistory?.Current);
            input[i] = entry with { LocalFrame = history.Current.LocalFrame, PanelHistory = history };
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

    private long displayVersion;
    private bool cutDisplayHistory;

    internal PanelPreviewHistory Display(PmxModel model, CharacterSample pose, OriginalFrameScene raw,
        PanelPreviewFrame? previous)
    {
        var edits = Corrections(model, pose);
        var local = edits == null ? raw : Apply(raw, edits);
        var history = new PanelPreviewHistory(new(++displayVersion, local, edits), cutDisplayHistory ? null : previous);
        cutDisplayHistory = false;
        return history;
    }

    private SceneVertexCorrections? Corrections(PmxModel model, CharacterSample pose)
    {
        // Fractional playback can have a new display palette without a physics callback.
        // Evaluate that pose statically, holding the current release age without advancing it.
        var (a, b) = SameInputs(pose, visible.Pose.BoneWorldMatrices, visible.Pose.SkinMorphs)
            ? (visible.Right, visible.Left)
            : EvaluateDisplay(model, pose, null, ResolveVertices(pose));
        if (a.Positions.Count == 0 && b.Positions.Count == 0) return null;

        // Both sides own disjoint original indices. Never widen the solver's permissions.
        var positions = a.Positions.Concat(b.Positions).ToDictionary();
        SceneVertex Read(int i) => pose.LocalSkin?.Read(i) ?? pose.Vertices[i];
        var rotated = normals!.Rotate(positions, i => Read(i).Position, i => Read(i).Normal);
        var edits = positions.Keys.Order().Select(i => new SceneVertexCorrection(i, positions[i], rotated[i])).ToArray();
        return new(model.Vertices.Count, edits);
    }

    private static OriginalFrameScene Apply(OriginalFrameScene raw, SceneVertexCorrections corrections)
    {
        var snapshot = raw.Surface.Snapshot;
        OriginalOutlineData? outline;
        if (snapshot.WholeDeformation is { } deferred)
        {
            snapshot = snapshot.WithDeferredDeformation(new(deferred, corrections));
            outline = raw.Outline?.WithDeferredSurface(snapshot);
        }
        else
        {
            var ranges = new (int Start, int Count)[corrections.Changes.Length];
            for (int i = 0; i < ranges.Length; i++) ranges[i] = (corrections.Changes[i].Index, 1);
            snapshot = snapshot.WithComposedVertexChunks(ranges,
                (slot, _, destination) => destination[0] = corrections.Apply(slot, destination[0]));
            outline = raw.Outline?.WithSurfaceVertexChunks(snapshot, ranges, raw.Outline.Materials, 1);
        }
        return new(new(snapshot, raw.Surface.Materials, raw.Surface.Profile), outline,
            raw.OutlineOptions, raw.Options, raw.Materials, raw.Lighting, raw.EditorOverlay);
    }
}
