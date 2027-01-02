// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Yukiori.Core;

namespace Yukiori.Rendering.D3D12;

/// <summary>The modern renderer's budgeted shadow face allocation.
/// Recording, memory admission and preview resource identity use this same layout.</summary>
public readonly record struct NativeLightShadowAtlasLayout(int FaceCount, int Columns, int Rows)
{
    public const int TileSize = 512;
    // In a single-projection rig the first shadowed spot gets a 2x2 block. The
    // order is stable under camera moves and intensity animation. Cubemap rigs
    // keep contiguous runs of six cells, including the four area quadrants.
    private int? KeyFace { get; init; }
    internal int LargestTileSize => KeyFace.HasValue ? TileSize * 2 : TileSize;
    public int FaceSize(int face) => AtlasCell(face) == 0 ? LargestTileSize : TileSize;
    public int Width => Columns * TileSize;
    public int Height => Rows * TileSize;
    public static NativeLightShadowAtlasLayout Create(SceneLightingSnapshot? lighting)
    {
        if (lighting is null) return default;
        int faces = 0;
        int? key = null;
        bool hasCube = false;
        foreach (var light in lighting.EffectiveLights)
        {
            if (!Contributes(light) || !light.CastShadows) continue;
            if (light.Kind == SceneLightKind.Spot) key ??= faces;
            bool cube = light.Kind is SceneLightKind.Point or SceneLightKind.Area;
            hasCube |= cube;
            faces += cube ? 6 : 1;
        }
        if (faces == 0) return default;
        if (hasCube) key = null;
        int cells = faces + (key.HasValue ? 3 : 0);
        int columns = (int)Math.Ceiling(Math.Sqrt(cells));
        return new(faces, columns, (cells + columns - 1) / columns) { KeyFace = key };
    }
    internal static bool Contributes(NativeSceneLight light) => light.Enabled && light.Intensity > 0 && light.Color != Vector3.Zero;
    internal int AtlasCell(int face)
    {
        if ((uint)face >= (uint)FaceCount) throw new ArgumentOutOfRangeException(nameof(face));
        if (KeyFace is not { } key) return face;
        if (face == key) return 0;
        // Skip the first two cells in each of the first two rows.
        int cell = (face < key ? face : face - 1) + 2;
        return cell < Columns ? cell : cell + 2;
    }

    public (int X, int Y) TileOrigin(int face)
    {
        int cell = AtlasCell(face);
        return (cell % Columns * TileSize, cell / Columns * TileSize);
    }
}
