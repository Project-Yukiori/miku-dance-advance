// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Yukiori.Application;
using Yukiori.Formats;

namespace Mda.App;

public sealed partial class EditorAnimationViewModel
{
    /// <summary>Opaque channel state captured before a viewport gesture; exact source quaternion and
    /// prior incomplete/complete draft values survive cancellation, while other channels are untouched.</summary>
    internal sealed record ViewportBoneDraftState(Guid ObjectId, PmxModel Model, VmdMotion? Source, int Frame,
        int BoneIndex, VpdLocalBoneTransform LocalPose, bool HadDraft, decimal? X, decimal? Y, decimal? Z,
        decimal? Pitch, decimal? Yaw, decimal? Roll, Quaternion SampledRotation, bool RotationEdited);

    internal ViewportBoneDraftState? CaptureViewportBoneDraft()
    {
        if (!IsBoneSelected || IsProjectBusy || !DraftIsValid) return null;
        return new(objectId!.Value, model!, sourceMotion, CurrentFrame, boneIndex!.Value,
            new(DraftTranslation, DraftRotation), hasDraft, positionX, positionY, positionZ,
            rotationX, rotationY, rotationZ, sampledRotation, rotationEdited);
    }

    internal void ApplyViewportBoneDraft(ViewportBoneDraftState before, VpdLocalBoneTransform pose)
    {
        using var measure = InteractionDiagnostics.Measure("bone.apply-draft", EditorInteractionTrace.CurrentInput);
        if (!ViewportContextMatches(before) || objectId != before.ObjectId || boneIndex != before.BoneIndex || IsProjectBusy) return;
        if (!FiniteTranslation(pose.Translation) || !TryNormalizeSavedRotation(pose.Rotation, out var normalized)) return;
        var degrees = ToDegrees(normalized);
        var draft = new BoneDraft(ToDecimal(pose.Translation.X), ToDecimal(pose.Translation.Y), ToDecimal(pose.Translation.Z),
            ToDecimal(degrees.X), ToDecimal(degrees.Y), ToDecimal(degrees.Z), pose.Rotation, false);
        if (!draft.IsValid) return;
        if (!actorDrafts.TryGetValue((before.ObjectId, before.Frame), out var pending)) actorDrafts.Add((before.ObjectId, before.Frame), pending = new(before.Model, before.Source));
        pending.Bones[before.BoneIndex] = draft;
        LoadPose(); Changed(nameof(HasInvalidDrafts)); NotifyDraftContentEdited(); PoseDraftChanged?.Invoke(this, EventArgs.Empty);
    }

    internal void RestoreViewportBoneDraft(ViewportBoneDraftState before)
    {
        if (!ViewportContextMatches(before) || IsProjectBusy) return;
        if (before.HadDraft)
        {
            if (!actorDrafts.TryGetValue((before.ObjectId, before.Frame), out var pending)) actorDrafts.Add((before.ObjectId, before.Frame), pending = new(before.Model, before.Source));
            pending.Bones[before.BoneIndex] = new(before.X, before.Y, before.Z, before.Pitch, before.Yaw, before.Roll,
                before.SampledRotation, before.RotationEdited);
        }
        else if (actorDrafts.TryGetValue((before.ObjectId, before.Frame), out var pending))
        {
            pending.Bones.Remove(before.BoneIndex);
            if (pending.IsEmpty) actorDrafts.Remove((before.ObjectId, before.Frame));
        }
        LoadPose(); Changed(nameof(HasInvalidDrafts)); NotifyDraftContentEdited(); PoseDraftChanged?.Invoke(this, EventArgs.Empty);
    }

    private bool ViewportContextMatches(ViewportBoneDraftState before) => CurrentFrame == before.Frame
        && (objectId == before.ObjectId ? ReferenceEquals(model, before.Model) && ReferenceEquals(sourceMotion, before.Source)
            : actorDrafts.TryGetValue((before.ObjectId, before.Frame), out var pending) && ReferenceEquals(pending.Model, before.Model) && ReferenceEquals(pending.Source, before.Source));
}
