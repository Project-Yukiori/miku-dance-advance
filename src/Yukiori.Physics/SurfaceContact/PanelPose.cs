// Copyright (c) 2027 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using static Yukiori.Physics.SurfaceContact.ProjectedContacts;

namespace Yukiori.Physics.SurfaceContact;

// Both operations refer to one immutable uncorrected pose, in original model indices.
internal interface IPanelSkin
{
    Box ProjectBounds(Face face, HipFrame frame);
    Vector3 Position(int vertex);
}

// Hold just one preceding step for sweeps. A separated sheet can become relevant
// next step, so retain the ability to read its own palette without skinning it now.
internal sealed class PanelPose
{
    private readonly Panel mesh;
    private readonly int[] vertices;
    private readonly HipFrame frame;
    private readonly IPanelSkin? skin;
    private readonly bool[] ready;
    private bool validated;

    public Point3[] Points { get; }
    public Point3[] Projected { get; }

    public PanelPose(Panel mesh, int[] vertices, HipFrame frame, ReadOnlySpan<Vector3> pose, IPanelSkin? skin)
    {
        this.mesh = mesh;
        this.vertices = vertices;
        this.frame = frame;
        this.skin = skin;
        Points = new Point3[mesh.Count];
        Projected = new Point3[vertices.Length];
        ready = new bool[vertices.Length];
        if (skin != null) return;
        for (int i = 0; i < vertices.Length; i++) Store(i, pose[vertices[i]]);
        ValidateSheet();
    }

    private void Store(int index, Vector3 value)
    {
        var p = new Point3(value.X, value.Y, value.Z);
        if (!p.IsFinite) throw new InvalidDataException("Nonfinite local pose.");
        if (index < Points.Length) Points[index] = p;
        Projected[index] = frame.Project(p);
        ready[index] = true;
    }

    private void Load(int i)
    {
        if (!ready[i]) Store(i, skin!.Position(vertices[i]));
    }

    public void Load(Face f)
    {
        Load(f.A);
        Load(f.B);
        Load(f.C);
    }

    public Box Bounds(Face f) => ready[f.A] && ready[f.B] && ready[f.C]
        ? new Box(Projected[f.A], Projected[f.B], Projected[f.C])
        : skin!.ProjectBounds(new(vertices[f.A], vertices[f.B], vertices[f.C]), frame);

    // All folds and edges constrain a solve, including a pure release. Validate
    // before committing any persistent wall, sweep witness or displacement.
    public void ValidateSheet()
    {
        if (validated) return;
        for (int i = 0; i < mesh.Count; i++) Load(i);
        foreach (var face in mesh.Faces) _ = face.Normal(Points);
        validated = true;
    }
}
