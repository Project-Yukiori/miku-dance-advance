// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Yukiori.Formats;

namespace Mda.App;

/// <summary>One model import or project open. Count unique decoded RGBA payloads, not codec scratch
/// buffers, mip levels or the encoded files. Charges follow cache misses, including file revisions.</summary>
internal sealed class EditorTextureBudget
{
    // Match the default input allowance for one model, independently of its encoded file limit.
    internal const long DefaultBytes = 10 * EditorPreferences.Gibibyte;
    private readonly long limit;
    private readonly object gate = new();
    private long used;

    internal EditorTextureBudget(long bytes = DefaultBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytes);
        limit = bytes;
    }

    internal sealed class Reservation(EditorTextureBudget budget) : IDisposable
    {
        private long charge;

        internal void Reserve(long width, long height)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
            if (charge != 0) throw new InvalidOperationException("Only one reservation per decode is allowed.");
            long bytes = checked(width * height * 4);
            lock (budget.gate)
            {
                if (bytes > budget.limit - budget.used)
                    throw new InvalidDataException(EditorLocalization.Text("Mda.Text.Texture.DecodedBudgetExceeded"));
                budget.used += bytes;
                charge = bytes;
            }
        }

        internal void Commit() => charge = 0;

        public void Dispose()
        {
            lock (budget.gate)
            {
                budget.used -= charge;
                charge = 0;
            }
        }
    }
}

internal sealed class EditorTextureBatch(EditorTextureBudget budget) : IDisposable
{
    internal SceneTextureCache Cache { get; } = new();
    internal EditorTextureBudget Budget => budget;
    public void Dispose() => Cache.Dispose();
}
