// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Yukiori.Application;

public sealed partial class PmmProjectPlayback
{
    /// <summary>Samples all model and accessory entries at the current project clock, including hidden entries.
    /// Supply exactly one current accessory frame per stored PMM accessory ID, as returned by PmmAccessoryPlayback.Sample.
    /// The host applies this project's Camera and light tracks to all entries together.</summary>
    public PmmDrawPlan SampleDrawPlan(IReadOnlyList<PmmAccessoryFrame>? accessoryFrames = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var document = Plan.Document;
        int accessoryCount = document.Accessories.Count;
        // Original MMD 9.32 stores a nonnegative pre-model accessory split (defaulting to 1 even
        // when accessoryCount == 0, equal to accessoryCount when all accessories draw before models,
        // and possibly larger after deletions); nanoem's raw-order sentinel is -1. Reject < -1.
        var order = PmmDrawOrderPolicy.Build(document);

        accessoryFrames ??= [];
        if (accessoryFrames.Count != accessoryCount)
            throw new ArgumentException("Supply exactly one sampled frame for every stored PMM accessory ID.", nameof(accessoryFrames));
        var sources = document.Accessories.ToDictionary(accessory => (int)accessory.Index);
        var samples = new Dictionary<int, PmmAccessoryFrame>();
        foreach (var frame in accessoryFrames)
        {
            if (frame is null || frame.Frame is null || !sources.TryGetValue(frame.Index, out var source)
                || frame.AddBlendEnabled != source.AddBlendEnabled || !samples.TryAdd(frame.Index, frame))
                throw new ArgumentException("Accessory samples must have unique known stored IDs, non-null frames and the original additive blend requirement.", nameof(accessoryFrames));
        }

        // Interoperability mapping observed in nanoem's PMM host: a nonnegative cut inserts the
        // entire model block at that accessory draw index. A -1 value leaves both raw keys intact.
        // This independently expressed mapping does not assume that stored IDs are array positions.
        var shown = visible.ToHashSet();
        var items = order.Items.Select(item =>
        {
            var sampled = item.Kind == PmmDrawableKind.Accessory ? samples[item.StoredIndex] : null;
            return new PmmDrawItem(item.Kind, item.StoredIndex, item.SourceDrawOrderIndex, item.DrawOrderIndex,
                sampled?.Frame ?? entries[item.StoredIndex].Frame,
                sampled?.Visible ?? shown.Contains(item.StoredIndex), sampled?.AddBlendEnabled ?? false);
        });
        return new(items, order.Diagnostics);
    }
}
