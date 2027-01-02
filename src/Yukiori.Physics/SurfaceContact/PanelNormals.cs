// Copyright (c) 2027 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;

namespace Yukiori.Physics.SurfaceContact;

/// <summary>Rotate only the selected corners' authored normals, using the final rounded
/// positions on both sides of the sheet. Never weld unrelated coincident vertices.</summary>
internal sealed class PanelNormals
{
    private readonly Dictionary<int, Face[]> incident;

    internal PanelNormals(IEnumerable<Face> faces)
    {
        incident = faces.SelectMany(face => face.Ids.Select(index => (index, face)))
            .GroupBy(pair => pair.index).ToDictionary(group => group.Key, group => group.Select(x => x.face).ToArray());
    }

    internal Dictionary<int, Vector3> Rotate(IReadOnlyDictionary<int, Vector3> positions,
        Func<int, Vector3> original, Func<int, Vector3> normal)
    {
        var faces = positions.Keys.SelectMany(i => incident[i]).Distinct().ToArray();
        var slots = faces.SelectMany(face => face.Ids).Distinct()
            .Select((index, slot) => (index, slot)).ToDictionary(x => x.index, x => x.slot);
        var before = new Point3[slots.Count];
        var after = new Point3[slots.Count];
        foreach (var (i, slot) in slots)
        {
            before[slot] = PanelMap.Point(original(i));
            after[slot] = positions.TryGetValue(i, out var p) ? PanelMap.Point(p) : before[slot];
        }

        var turns = Array.ConvertAll(faces, f => PanelRotation.Measure(
            new(slots[f.A], slots[f.B], slots[f.C]), before, after));
        var indices = faces.Select((face, i) => (face, i)).ToDictionary(x => x.face, x => x.i);
        Dictionary<int, Vector3> result = [];
        foreach (int i in positions.Keys)
        {
            var rotation = PanelRotation.Average(Array.ConvertAll(incident[i], f => indices[f]), turns);
            var n = normal(i);
            result.Add(i, rotation.V == default || n == default ? n : rotation.Apply(PanelMap.Point(n)));
        }
        return result;
    }
}
