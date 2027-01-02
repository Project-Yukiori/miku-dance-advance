// Copyright (c) 2027 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;

namespace Yukiori.Core;

/// <summary>Absolute replacement after skinning and before placement. UVs stay with the source.</summary>
public readonly record struct SceneVertexCorrection(int Index, Vector3 Position, Vector3 Normal);

/// <summary>Immutable model-local replacements in strictly increasing vertex order.</summary>
public sealed class SceneVertexCorrections
{
    private readonly SceneVertexCorrection[] changes;
    public ReadOnlySpan<SceneVertexCorrection> Changes => changes;

    internal SceneVertexCorrections(int vertexCount, ReadOnlySpan<SceneVertexCorrection> source)
    {
        changes = source.ToArray();
        int previous = -1;
        foreach (var item in changes)
        {
            if (item.Index <= previous || item.Index >= vertexCount ||
                !float.IsFinite(item.Position.X) || !float.IsFinite(item.Position.Y) ||
                !float.IsFinite(item.Position.Z) || !float.IsFinite(item.Normal.LengthSquared()))
                throw new ArgumentException("Invalid post-skin replacement.", nameof(source));
            previous = item.Index;
        }
    }

    internal SceneVertex Apply(int slot, SceneVertex vertex)
        => vertex with { Position = changes[slot].Position, Normal = changes[slot].Normal };

    internal SceneVertex[] Apply(SceneDeformation raw)
    {
        var result = raw.CopyReferenceVertices();
        for (int i = 0; i < changes.Length; i++)
        {
            int index = changes[i].Index;
            result[index] = Apply(i, result[index]);
        }
        return result;
    }
}
