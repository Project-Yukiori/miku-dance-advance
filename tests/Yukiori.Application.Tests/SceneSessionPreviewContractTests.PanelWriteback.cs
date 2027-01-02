// Copyright (c) 2027 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Xunit;
using Yukiori.Core;

namespace Yukiori.Application.Tests;

public sealed partial class SceneSessionPreviewContractTests
{
    [Theory]
    [InlineData(ContactMode.Off, true, false)]
    [InlineData(ContactMode.Standard, false, false)]
    [InlineData(ContactMode.Standard, true, true)]
    [InlineData(ContactMode.Enhanced, false, true)]
    public void PreviewAppliesOnlySolvedCornersBeforePlacement(ContactMode mode, bool allow, bool active)
    {
        var (layout, actor) = ContactActor(allow);
        var id = actor.ObjectId;
        var offset = new Vector3(8, 0, -4);
        layout.SetTransform(id, offset, new Quaternion(0, 1, 0, 0), 1);
        var world = new TrackingSharedBackend();
        using var scene = new SceneAnimationSession(layout.Objects, [actor], _ => world,
            cancellationToken: Token) { ContinueAfterMotionEnd = true };
        var original = scene.Frame.Surface.Snapshot.Vertices.ToArray();
        var reader = new Reader { RequiresCpuVertices = true };
        scene.SetPanelContactPreview(id, mode, [reader]);
        var retained = scene.Frame;
        var displayed = retained.Surface.Snapshot.Vertices.ToArray();
        var changes = reader.Frames[0].Right.Positions;
        Assert.Equal(active, changes.Count != 0);
        Assert.Empty(reader.Frames[0].Left.Positions);
        for (int i = 0; i < original.Length; i++)
        {
            Assert.Equal(Place(reader.Skins[0][i].Position, offset), original[i].Position);
            if (!changes.TryGetValue(i, out var p)) Assert.Equal(original[i], displayed[i]);
            else
            {
                Assert.Equal(Place(p, offset), displayed[i].Position);
                Assert.Equal(original[i].Uv, displayed[i].Uv);
            }
        }
        // Seven independent copies on the fixed yoke and the first row of the sheet.
        for (int i = 0; i < 7; i++)
        {
            Assert.Equal(original[i].Position, displayed[35 + i].Position);
            Assert.Equal(original[i], displayed[i]);
        }
        scene.SetPanelContactPreview(id);
        Assert.Equal(original, scene.Frame.Surface.Snapshot.Vertices.ToArray());
        Assert.Equal(displayed, retained.Surface.Snapshot.Vertices.ToArray());
        Assert.Equal(0, world.Steps);
        Assert.Equal(0, world.ImpulseCount);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void DeferredPreviewReusesTheContactSkinForLateAndDeclaredCpuReads(bool shared, bool full)
    {
        using var scene = ContactScene(false, shared, !shared, out var id, out var model, out var world);
        using var reference = ContactScene(false, shared, !shared, out var other, out _, out _);
        scene.DeferVertexSkinningToRenderer = true;
        var reader = new Reader();
        var cpu = new Reader { RequiresCpuVertices = full };
        scene.SetPanelContactPreview(id, ContactMode.Enhanced, [reader, cpu]);
        reference.SetPanelContactPreview(other, ContactMode.Enhanced);
        var calls = ObserveSkin(scene);
        AdvancePreview(scene, 1d / TickRate);
        var expected = reference.Advance(1d / TickRate, Token);
        var actual = scene.Frame;
        var frame = reader.Frames[^1];
        Assert.Same(frame, cpu.Frames[^1]);
        var raw = frame.Deformation!;
        var corrected = actual.Surface.Snapshot.WholeDeformation!;
        Assert.False(corrected.IsMaterialized);
        Assert.Equal(full, raw.IsMaterialized);
        Assert.Null(raw.Corrections);
        var edits = corrected.Corrections!.Changes.ToArray();
        Assert.NotEmpty(edits);
        Assert.Equal(frame.Right.Positions.Keys.Order(), edits.Select(e => e.Index));
        foreach (var e in edits) Assert.Equal(frame.Right.Positions[e.Index], e.Position);
        if (full) Assert.Equal([model.Vertices.Count], calls);
        else
        {
            Assert.All(calls, length => Assert.Equal(1, length));
            Assert.InRange(calls.Count, 35, model.Vertices.Count - 1);
        }

        var output = actual.Surface.Snapshot.Vertices.ToArray();
        Assert.Equal(expected.Surface.Snapshot.Vertices.ToArray(), output);
        var input = raw.CopyReferenceVertices();
        if (full) Assert.Equal(input, cpu.Skins[^1]);
        Assert.Contains(edits, e => e.Normal != input[e.Index].Normal);
        foreach (var edit in edits)
        {
            Assert.Equal(edit.Position, output[edit.Index].Position);
            Assert.Equal(edit.Normal, output[edit.Index].Normal);
        }
        Assert.Equal(model.Vertices.Count, calls.Sum());
        Assert.Equal(1, world.Steps);
    }
}
