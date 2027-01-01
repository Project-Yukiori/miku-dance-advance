// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.CompilerServices;
using Yukiori.Application;
using Yukiori.ViewOutput;

namespace Mda.App;

/// <summary>Non-throwing summary of enabled scene audio tracks for UI presentation.</summary>
public sealed record EditorSceneAudioSummary(int EnabledCount, string? TrackName = null)
{
    public static readonly EditorSceneAudioSummary None = new(0, null);
    public bool HasEnabledTrack => EnabledCount > 0;
    public bool HasMultipleEnabledTracks => EnabledCount > 1;
}

/// <summary>The editor consumes one explicitly enabled frozen PCM track. Disabled resources remain
/// authored project data; selecting an output never drops or rewrites them.</summary>
internal static class EditorSceneAudioInputs
{
    private sealed class ValidatedPcm { }
    private static readonly ConditionalWeakTable<SceneMediaAsset, ValidatedPcm> validated = new();

    internal static EditorSceneAudioSummary Summarize(IReadOnlyList<SceneMediaTrack>? media)
    {
        if (media is null || media.Count == 0)
            return EditorSceneAudioSummary.None;
        int enabledCount = 0;
        string? firstTrackName = null;
        foreach (var track in media)
        {
            if (track is null || track.Kind != SceneMediaKind.Audio || !track.Enabled)
                continue;
            enabledCount++;
            if (enabledCount == 1)
            {
                string? name = track.Asset?.Name?.Trim();
                firstTrackName = string.IsNullOrEmpty(name) ? null : name;
            }
        }
        return enabledCount == 0
            ? EditorSceneAudioSummary.None
            : new EditorSceneAudioSummary(enabledCount, firstTrackName);
    }

    internal static SceneMediaTrack? CaptureEnabled(IReadOnlyList<SceneMediaTrack> media)
    {
        ArgumentNullException.ThrowIfNull(media);
        var tracks = media.Where(value => value.Kind == SceneMediaKind.Audio && value.Enabled).Take(2).ToArray();
        if (tracks.Length > 1)
            throw new NotSupportedException("Audio output supports one enabled PCM WAV track; multiple enabled tracks require mixing and cannot be adopted.");
        var track = tracks.SingleOrDefault();
        track?.Validate();
        return track;
    }

    /// <summary>Run during background candidate preparation, before releasing the active document.
    /// Cache only successful validation, without retaining another copy of the potentially large PCM bytes.</summary>
    internal static void Validate(IReadOnlyList<SceneMediaTrack> media)
    {
        if (CaptureEnabled(media) is not { } track) return;
        _ = validated.GetValue(track.Asset, static asset =>
        {
            _ = ScenePcmAudio.FromAsset(asset);
            return new();
        });
    }
}
