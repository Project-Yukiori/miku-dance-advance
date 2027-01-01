// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Yukiori.Physics.SurfaceContact;

/// <summary>Automatic mask evidence, independent of geometry and explicit user choices.</summary>
public enum ContactPermission { Unresolved, Auxiliary, Mutual, Masked, Ambiguous }

public readonly record struct ContactPair(int Body, int Cloth, bool BodyAllows, bool ClothAllows);

internal readonly record struct ContactFilter(int Group, ushort Mask)
{
    // Each region must have complete bindings. Only a verified, empty body side
    // means that the caller may supply an auxiliary collider.
    internal static (ContactPermission Permission, ContactPair[] Pairs) Resolve(
        ContactFilter[] filters, IReadOnlyList<int> bodies, IReadOnlyList<int> cloth, bool verified)
    {
        if (cloth.Count == 0 || cloth.Intersect(bodies).Any())
            return (ContactPermission.Unresolved, []);
        if (bodies.Count == 0)
            return (verified ? ContactPermission.Auxiliary : ContactPermission.Unresolved, []);

        var pairs = new List<ContactPair>();
        bool allowed = false, blocked = false;
        foreach (int i in bodies)
        foreach (int j in cloth)
        {
            var a = filters[i];
            var b = filters[j];
            var pair = new ContactPair(i, j, PhysicsMath.Allows(a.Mask, b.Group), PhysicsMath.Allows(b.Mask, a.Group));
            pairs.Add(pair);
            if (pair.BodyAllows && pair.ClothAllows) allowed = true;
            else blocked = true;
        }
        var permission = !verified ? ContactPermission.Unresolved
            : !allowed ? ContactPermission.Masked
            : blocked ? ContactPermission.Ambiguous : ContactPermission.Mutual;
        return (permission, pairs.ToArray());
    }
}
