// Copyright (c) 2027 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Yukiori.Animation;
using Yukiori.Core;

namespace Yukiori.Application;

/// <summary>One actor-local physics boundary, before world placement or any vertex replacement.
/// Version increases within the binding, including at a fixed animation time. Deformation is
/// available for deferred rendering. Both sides refer to the same unmodified input.</summary>
public sealed record PanelContactFrame(long Version, SceneDeformation? Deformation,
    PanelCorrectionStep Right, PanelCorrectionStep Left);

/// <summary>Declare CPU reads before each boundary. Consume runs synchronously on the actor's
/// evaluation thread, including intermediate steps. Vertices are empty for a deferred-only
/// boundary. Do not reenter the session or modify inputs. A failed advance can already have
/// delivered steps, so discard pending output on failure.</summary>
public interface IPanelContactConsumer
{
    bool RequiresCpuVertices { get; }
    void Consume(PanelContactFrame frame, ReadOnlySpan<SceneVertex> vertices);
}

internal sealed class PanelContactPlayback(PmxPanelCorrection right, PmxPanelCorrection left,
    IPanelContactConsumer[] consumers)
{
    private long version;

    // Coupled seeks build a replacement graph before committing it. Its callbacks
    // must not reset the old actor's history if the candidate is later rejected.
    public PanelContactPlayback Restart(Formats.PmxModel model)
        => new(new(model, LimbSide.Right, right.Mode, right.Mapping),
            new(model, LimbSide.Left, left.Mode, left.Mapping), consumers) { version = version };

    public void Reset(CharacterSample pose)
    {
        right.Reset();
        left.Reset();
        Step(pose);
    }

    public void Step(CharacterSample pose)
    {
        var deferred = pose.Deformation;
        bool full = deferred is null || deferred.IsMaterialized;
        foreach (var consumer in consumers) full |= consumer.RequiresCpuVertices;

        // Resolve demand before either side can touch a local vertex. Never expose the
        // caller-owned mutable copy of a deferred CPU reference.
        var vertices = full ? deferred?.Materialize() ?? pose.Vertices : null;
        PanelCorrectionStep a, b;
        if (vertices != null && (right.HasPanels || left.HasPanels))
        {
            var positions = Array.ConvertAll(vertices, vertex => vertex.Position);
            var bones = Array.ConvertAll(pose.BoneWorldMatrices, bone => bone.Translation);
            a = right.Step(positions, bones);
            b = left.Step(positions, bones);
        }
        else
        {
            a = right.Step(pose);
            b = left.Step(pose);
        }
        var frame = new PanelContactFrame(++version, deferred, a, b);
        foreach (var consumer in consumers) consumer.Consume(frame, vertices);
    }
}

public sealed partial class CharacterAnimationController
{
    internal PanelContactPlayback? PanelContacts { get; private set; }

    // The scene can retain the previous vertex storage for equal palettes. Keep its
    // local cache with it, even across unpublished bone-only boundaries.
    private CharacterSample? displayedSkin;

    private CharacterSample MatchDisplayedSkin(CharacterSample sample)
    {
        if (displayedSkin?.Deformation is not { } prior || sample.Deformation is not { } next
            || ReferenceEquals(prior, next) || !prior.HasSameInputs(next)) return sample;
        return new(prior, sample.BoneWorldMatrices, sample.SkinMatrices, displayedSkin.LocalSkin!)
            { Attachments = sample.Attachments };
    }

    internal void BindPanelContacts(PanelContactPlayback? playback)
    {
        playback?.Step(MatchDisplayedSkin(sampledPose ?? throw new InvalidOperationException("A completed pose is required.")));
        PanelContacts = playback;
    }

    internal void ResetPanelContacts() => PanelContacts?.Reset(MatchDisplayedSkin(sampledPose!));
    internal void PublishPanelContacts() => PanelContacts?.Step(MatchDisplayedSkin(sampledPose!));
}

public sealed partial class SceneAnimationSession
{
    /// <summary>Opt in for the currently bound rigid actor. Supplies the current sample,
    /// each seek seed and every executed physics step. An empty list disconnects the stream.
    /// Replace the motion to retire its binding. Change consumer demand between advances
    /// without rebinding to preserve history. This pass does not edit the rendered scene.</summary>
    public void SetPanelContactConsumers(Guid objectId, IEnumerable<IPanelContactConsumer> consumers,
        ContactMode mode = ContactMode.Off, string? modelSha256 = null, LimbProfile? profile = null)
    {
        RequireHealthy();
        ArgumentNullException.ThrowIfNull(consumers);
        var targets = consumers.ToArray();
        if (targets.Any(c => c is null)) throw new ArgumentException("Null contact consumer.", nameof(consumers));
        var entry = entries[Index(objectId)];
        if (entry.Controller is not { SupportsPhysics: true, PhysicsEnabled: true } controller)
            throw new InvalidOperationException("Panel playback requires an active rigid actor.");
        if (targets.Length == 0)
        {
            controller.BindPanelContacts(null);
            return;
        }
        var model = entry.Motion!.Model;
        var right = profile is null ? PmxContacts.PrepareAutomatic(model, LimbSide.Right, mode)
            : PmxContacts.PrepareAutomatic(model, LimbSide.Right, mode,
                modelSha256 ?? throw new ArgumentNullException(nameof(modelSha256)), profile);
        var left = new PmxPanelCorrection(model, LimbSide.Left, mode, right.Mapping);
        controller.BindPanelContacts(new(right, left, targets));
    }
}
