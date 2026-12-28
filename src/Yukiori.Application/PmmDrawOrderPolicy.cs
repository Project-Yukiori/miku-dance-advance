// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Yukiori.Formats;

namespace Yukiori.Application;

internal sealed record PmmDrawOrderEntry(PmmDrawableKind Kind, int StoredIndex, byte SourceDrawOrderIndex, int DrawOrderIndex);

/// <summary>The existing neutral PMM mixed-order policy, shared by both project owners.</summary>
internal static class PmmDrawOrderPolicy
{
    internal static (IReadOnlyList<PmmDrawOrderEntry> Items, IReadOnlyList<string> Diagnostics) Build(PmmDocument document)
    {
        int accessoryCount = document.Accessories.Count;
        int cut = document.Settings.AccessoryIndexAfterModels;
        if (cut < -1)
            throw new NotSupportedException("PMM mixed draw order requires an accessory cut of -1 or a nonnegative index.");
        var items = new List<PmmDrawOrderEntry>(document.Models.Count + accessoryCount);
        // Real MMD 9.32 initializes AccessoryIndexAfterModels to 1 even with 0 accessories, sets cut == accessoryCount
        // when every accessory draws before models, and can retain cut > accessoryCount after deleting accessories.
        // Place models immediately after the highest pre-model accessory draw slot (bounded by byte max + 1),
        // matching MMD's clamped pre-model count for compact 0-based orders without overflowing on large cuts.
        int preModelEnd = 0;
        foreach (var accessory in document.Accessories)
        {
            int order = accessory.DrawOrderIndex;
            if (cut >= 0)
            {
                if (order >= cut) order += document.Models.Count;
                else if (order + 1 > preModelEnd) preModelEnd = order + 1;
            }
            items.Add(new(PmmDrawableKind.Accessory, accessory.Index, accessory.DrawOrderIndex, order));
        }
        foreach (var model in document.Models)
            items.Add(new(PmmDrawableKind.Model, model.Index, model.DrawOrderIndex, model.DrawOrderIndex + preModelEnd));
        var diagnostics = items.GroupBy(item => item.DrawOrderIndex).Where(group => group.Count() > 1)
            .Select(group => $"PMM objects have the same draw order {group.Key}; "
                + "the deterministic fallback preserves accessory document order followed by model document order. Original MMD tie behavior is unverified.").ToArray();
        return (Array.AsReadOnly(items.OrderBy(item => item.DrawOrderIndex).ToArray()), Array.AsReadOnly(diagnostics));
    }
}
