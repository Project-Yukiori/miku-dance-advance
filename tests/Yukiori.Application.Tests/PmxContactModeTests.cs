// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Text.Json;
using Xunit;
using Yukiori.Animation;
using Yukiori.Core;
using Yukiori.Formats;
using Yukiori.Physics.SurfaceContact;
using static Yukiori.Application.Tests.PmxPanelRecognitionTests;

namespace Yukiori.Application.Tests;

public sealed class PmxContactModeTests
{
    private static readonly LimbKey Thigh = new(LimbSide.Right, LimbPart.Thigh);
    private static readonly string Hash = new('a', 64);

    // Rotate the anonymous sheet around the vertical into the right hip half-space.
    // The last triangle straddles the sheet, with normal pointing out of the thigh.
    private static (Vector3[] Skin, Vector3[] Bones) Pose(PmxModel model)
    {
        var skin = model.Vertices.Select(v => new Vector3(v.Position.Z, v.Position.Y, -v.Position.X)).ToArray();
        skin[^3] = new(-.57f, 5.9f, -.2f);
        skin[^2] = new(-.70f, 5.5f, 0);
        skin[^1] = new(-.70f, 5.9f, .2f);
        return (skin, model.Bones.Select(b => b.Position).ToArray());
    }

    [Theory]
    [InlineData(ContactMode.Standard, true)]
    [InlineData(ContactMode.Enhanced, false)]
    public void ExcessDepthCannotSpendTheTravelOfDistantCorners(ContactMode mode, bool allow)
    {
        var model = Grid(allow: allow);
        var (skin, bones) = Pose(model);
        // The entire support projects into one triangle. Only its tip reaches
        // the cloth, and the three free corners can all travel .06.
        skin[^3] = new(-.55f, 5.66f, -.14f);
        skin[^2] = new(-.72f, 5.50f, -.12f);
        skin[^1] = new(-.55f, 5.66f, -.07f);
        var pass = PmxContacts.PrepareAutomatic(model, LimbSide.Right, mode);
        var step = pass.Step(skin, bones);
        Assert.Equal(1, Assert.Single(step.Panels).Witnesses[LimbPart.Thigh]);
        pass.Reset();
        skin[^2].X = -1.2f;
        var deeper = pass.Step(skin, bones);
        Assert.Equal(step.Positions, deeper.Positions);
        foreach (int i in new[] { 24, 31, 32 })
            Assert.InRange(skin[i].X - step.Positions[i].X, .05999f, .06f);
    }

    private static LimbProfile Choice(bool allow) => new(Hash,
        new Dictionary<LimbKey, LimbOverride> { [Thigh] = new(null, new Dictionary<string, bool> { ["0"] = allow }) });

    [Theory]
    [InlineData(ContactMode.Off, true, false)]
    [InlineData(ContactMode.Standard, false, false)]
    [InlineData(ContactMode.Standard, true, true)]
    [InlineData(ContactMode.Enhanced, false, true)]
    [InlineData(ContactMode.Enhanced, true, true)]
    public void ReversedSheetReducesTheSameThighPenetration(ContactMode mode, bool allow, bool move)
    {
        var model = Grid(allow: allow, sheetNormal: -Vector3.UnitZ, reverseSheet: true);
        var original = model.Faces.ToArray();
        var (skin, bones) = Pose(model);
        var pass = PmxContacts.PrepareAutomatic(model, LimbSide.Right, mode);
        var step = pass.Step(skin, bones);
        Assert.Equal(original, model.Faces);
        if (mode != ContactMode.Off)
            Assert.All(pass.Mapping.Contacts.Single(c => c.Shape.Key == Thigh).Panels["0"],
                f => Assert.Equal(allow ? ContactPermission.Mutual : ContactPermission.Masked, f.Permission));
        if (!move)
        {
            Assert.Empty(step.Positions);
            return;
        }

        var control = PmxContacts.PrepareAutomatic(Grid(allow: allow, sheetNormal: -Vector3.UnitZ),
            LimbSide.Right, mode).Step(skin, bones);
        Assert.True(Assert.Single(step.Panels).Witnesses[LimbPart.Thigh] > 0);
        Assert.Equal(control.Positions, step.Positions);
        // At the thigh tip (z=0) the surface lies on the center column's last edge.
        const int top = 24, bottom = 31;
        var tip = skin[^2];
        float t = (tip.Y - skin[top].Y) / (skin[bottom].Y - skin[top].Y);
        float X(int v) => step.Positions.GetValueOrDefault(v, skin[v]).X;
        float residual = X(top) + t * (X(bottom) - X(top)) - tip.X;
        Assert.True(residual >= 0 && residual < skin[top].X - tip.X);
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void ReversedSweepStillRejectsBacksAndPoseInversions(bool inwardNormals, bool flip, bool expected)
    {
        var model = Grid(sheetNormal: inwardNormals ? Vector3.UnitZ : -Vector3.UnitZ, reverseSheet: true);
        var (skin, bones) = Pose(model);
        if (flip)
            for (int i = 0; i < 35; i++) skin[i].Z *= -1;
        var pass = PmxContacts.PrepareAutomatic(model, LimbSide.Right, ContactMode.Standard);
        Assert.Equal(expected, pass.Step(skin, bones).Positions.Count > 0);
        pass.Reset();
        for (int i = 0; i < 35; i++) skin[i].X = -1.8f;
        bones[5] = new(-2, 6, -MathF.Sqrt(6.75f));
        Assert.Empty(pass.Step(skin, bones).Positions);
        bones[5].Z *= -1;
        var step = pass.Step(skin, bones);
        Assert.Equal(expected, Assert.Single(step.Panels).Witnesses[LimbPart.Thigh] > 0);
        Assert.Equal(expected, step.Positions.Count > 0);
        Assert.All(step.Positions, pair =>
        {
            Assert.InRange(pair.Key, 7, 34);
            Assert.True(pair.Value.X < skin[pair.Key].X);
        });
    }

    [Theory]
    [InlineData(ContactMode.Off, true, false)]
    [InlineData(ContactMode.Standard, false, false)]
    [InlineData(ContactMode.Standard, true, true)]
    [InlineData(ContactMode.Enhanced, false, true)]
    [InlineData(ContactMode.Enhanced, true, true)]
    public void OnlyTheNearColumnOfAStraddlingContactCanMove(ContactMode mode, bool allow, bool move)
    {
        var model = Grid(allow: allow);
        var (skin, bones) = Pose(model);
        for (int i = 0; i < 35; i++)
            skin[i].X = i % 7 == 3 ? -.05f : .02f;
        skin[^3].X = skin[^1].X = .02f;
        skin[^2].X = -.10f;
        var original = skin.ToArray();
        var pass = PmxContacts.PrepareAutomatic(model, LimbSide.Right, mode);
        var step = pass.Step(skin, bones);
        Assert.Equal(original, skin);
        Assert.Equal(move, step.Positions.Count > 0);
        if (!move) return;

        Assert.True(Assert.Single(step.Panels).Witnesses[LimbPart.Thigh] > 0);
        Assert.All(step.Positions, pair =>
        {
            Assert.InRange(pair.Key, 7, 34);
            Assert.Equal(3, pair.Key % 7);
            Assert.True(pair.Value.X < skin[pair.Key].X);
        });
        // Compare signed penetration at the tip on the shared center edge.
        var tip = skin[^2];
        float t = (tip.Y - skin[24].Y) / (skin[31].Y - skin[24].Y);
        float X(int v) => step.Positions.GetValueOrDefault(v, skin[v]).X;
        Assert.True(X(24) + t * (X(31) - X(24)) - tip.X < skin[24].X - tip.X);
    }

    [Fact]
    public void DefaultDoesNotInspectOrAdvanceAnything()
    {
        var pass = PmxContacts.PrepareAutomatic(Grid(), LimbSide.Right);
        Assert.Equal(ContactMode.Off, pass.Mode);
        Assert.Empty(pass.Mapping.Regions);
        Assert.Empty(pass.Mapping.Contacts);
        Assert.Empty(pass.Step([], []).Positions);
        Assert.Empty(pass.Step([], []).Panels);
    }

    [Theory]
    [InlineData(ContactMode.Standard, false, false)]
    [InlineData(ContactMode.Standard, true, true)]
    [InlineData(ContactMode.Enhanced, false, true)]
    [InlineData(ContactMode.Enhanced, true, true)]
    public void PolicyChangesOnlyLocalTargetsAndActualWriteback(ContactMode mode, bool allow, bool move)
    {
        var model = Grid(allow: allow);
        var (skin, bones) = Pose(model);
        var original = JsonSerializer.Serialize(model);
        var before = skin.ToArray();
        var pass = PmxContacts.PrepareAutomatic(model, LimbSide.Right, mode);
        var contacts = pass.Mapping.Contacts.Single(c => c.Shape.Key == Thigh).Panels["0"];
        var old = PmxContacts.AnalyzeAutomaticEnhanced(model).Contacts.Single(c => c.Shape.Key == Thigh).Panels["0"];
        foreach (var (face, author) in contacts.Zip(old))
        {
            Assert.Equal(allow ? ContactPermission.Mutual : ContactPermission.Masked, face.Permission);
            Assert.Equal(author.Permission, face.Permission);
            Assert.Equal(author.Pairs.ToArray(), face.Pairs);
            Assert.All(face.Pairs, pair => Assert.Equal(allow, pair.BodyAllows));
            Assert.Equal(allow, author.Targets.Count > 0);
            Assert.Equal(move, face.Targets.Count > 0);
        }
        var step = pass.Step(skin, bones);
        Assert.Equal(move, step.Positions.Count > 0);
        if (move) Assert.True(Assert.Single(step.Panels).Witnesses[LimbPart.Thigh] > 0);
        foreach (var (i, p) in step.Positions)
        {
            Assert.InRange(i, 7, 34);
            Assert.Equal(skin[i].Y, p.Y);
            Assert.Equal(skin[i].Z, p.Z);
            Assert.True(p.X < skin[i].X);
            Assert.InRange(p.X, skin[i].X - (i < 14 ? .03f : .06f), skin[i].X);
        }
        Assert.Equal(original, JsonSerializer.Serialize(model));
        Assert.Equal(before, skin);
        Assert.Equal(model.Bones.Select(b => b.Position), bones);
    }

    [Theory]
    [InlineData(ContactMode.Standard, true, false)]
    [InlineData(ContactMode.Standard, false, true)]
    [InlineData(ContactMode.Enhanced, true, false)]
    [InlineData(ContactMode.Enhanced, false, false)]
    public void ExclusionWinsAndStandardCannotBePromoted(ContactMode mode, bool maskAllows, bool choice)
    {
        var model = Grid(allow: maskAllows);
        var pass = PmxContacts.PrepareAutomatic(model, LimbSide.Right, mode, Hash, Choice(choice));
        var (skin, bones) = Pose(model);
        Assert.Empty(pass.Step(skin, bones).Positions);
        var row = pass.Mapping.Contacts.Single(c => c.Shape.Key == Thigh);
        Assert.Equal(choice, row.Shape.Contacts["0"]);
        Assert.All(row.Panels["0"], face => Assert.Empty(face.Targets));
    }

    [Theory]
    [InlineData("still", true, false)]
    [InlineData("pants", false, false)]
    [InlineData("flat", false, false)]
    [InlineData("still", false, true)]
    public void UntrustedOrAlreadyOwnedGeometryCannotMove(string kind, bool soft, bool anonymous)
    {
        var model = Grid(kind: kind, allow: false, soft: soft, anonymous: anonymous);
        var pass = PmxContacts.PrepareAutomatic(model, LimbSide.Right, ContactMode.Enhanced);
        var (skin, bones) = Pose(model);
        Assert.Empty(pass.Step(skin, bones).Positions);
        Assert.Empty(pass.Mapping.Contacts.SelectMany(c => c.Panels.Values).SelectMany(x => x).SelectMany(f => f.Targets));
    }

    [Fact]
    public void DisjointProjectionCannotStartContactAndReleaseIsPerStream()
    {
        var model = Grid(allow: false);
        var (skin, bones) = Pose(model);
        var clear = skin.ToArray();
        clear[^3].X = -.70f;
        var pass = PmxContacts.PrepareAutomatic(model, LimbSide.Right, ContactMode.Enhanced);
        Assert.Empty(pass.Step(clear, bones).Positions);
        var first = pass.Step(skin, bones);
        Assert.NotEmpty(first.Positions);
        var tail = pass.Step(clear, bones);
        Assert.True(Assert.Single(tail.Panels).Releasing);
        Assert.NotEmpty(tail.Positions);
        foreach (var (i, p) in tail.Positions) Assert.InRange(p.X, first.Positions[i].X, skin[i].X);
        for (int i = 1; i < 32; i++) tail = pass.Step(clear, bones);
        Assert.Empty(tail.Positions);
        Assert.Equal(first.Positions, pass.Step(skin, bones).Positions);
        pass.Reset();
        Assert.Empty(pass.Step(clear, bones).Positions);
    }

    [Theory]
    [InlineData(ContactMode.Standard)]
    [InlineData(ContactMode.Enhanced)]
    public void LimitedSupportDoesNotGainCorrectionFromAnAuthorShape(ContactMode mode)
    {
        var model = Grid(kind: "limited");
        var pass = PmxContacts.PrepareAutomatic(model, LimbSide.Right, mode);
        var row = pass.Mapping.Contacts.Single(c => c.Shape.Key == Thigh);
        Assert.Equal(LimbConfidence.Limited, row.Shape.Location.Confidence);
        Assert.Equal(ShapeSource.Author, row.Shape.Reference.Source);
        Assert.All(row.Panels["0"], face => Assert.Empty(face.Targets));
        var (skin, bones) = Pose(model);
        Assert.Empty(pass.Step(skin, bones).Positions);
    }

    [Fact]
    public void CheckTheRoundedReplacementAgainstTheActualLimit()
    {
        var model = Grid(allow: false);
        var (skin, bones) = Pose(model);
        for (int i = 0; i < 35; i++) skin[i].X = -10;
        skin[^3].X = -9.95f;
        skin[^2].X = skin[^1].X = -10.25f;
        var pass = PmxContacts.PrepareAutomatic(model, LimbSide.Right, ContactMode.Enhanced);
        for (int i = 0; i < skin.Length; i++)
        {
            skin[i].Y = 5 * (skin[i].Y - 5.5f) + 3.5f;
            skin[i].Z *= 5;
        }
        var result = pass.Step(skin, bones);
        Assert.NotEmpty(result.Positions);
        foreach (var (v, q) in result.Positions) Assert.True(Math.Abs((double)q.X - skin[v].X) <= .06);
    }

    [Theory]
    [InlineData(ContactMode.Standard)]
    [InlineData(ContactMode.Enhanced)]
    public void CollapsedSheetDropsItsHistory(ContactMode mode)
    {
        var model = Grid(allow: mode == ContactMode.Standard);
        var (skin, bones) = Pose(model);
        var pass = PmxContacts.PrepareAutomatic(model, LimbSide.Right, mode);
        Assert.NotEmpty(pass.Step(skin, bones).Positions);
        var collapsed = skin.ToArray();
        collapsed[0] = collapsed[1];
        var skipped = pass.Step(collapsed, bones);
        Assert.True(Assert.Single(skipped.Panels).Skipped);
        Assert.Empty(skipped.Positions);
        skin[^3].X = -.70f;
        Assert.Empty(pass.Step(skin, bones).Positions);
    }

    private static CharacterAnimator Animator(PmxModel model) => new(new CharacterRig(
        model.Bones.Select((b, i) => new RigBone($"joint{i}", b.Position, b.ParentIndex)),
        model.Vertices.Select(v => new SceneVertex(v.Position, v.Normal, v.Uv)),
        model.Vertices.Select(v => new SkinBinding(SkinningKind.Bdef4, v.BoneIndices[0], v.BoneIndices[1],
            -1, -1, new(v.BoneWeights[0], v.BoneWeights[1], 0, 0)))), new([]));

    private static MorphPose Move(PmxModel model, Vector3[] positions) => new(
        model.Vertices.Select((v, i) => positions[i] - v.Position), new Vector3[model.Bones.Count],
        Enumerable.Repeat(Quaternion.Identity, model.Bones.Count));

    [Theory]
    [InlineData(ContactMode.Off, true, false)]
    [InlineData(ContactMode.Standard, false, false)]
    [InlineData(ContactMode.Standard, true, true)]
    [InlineData(ContactMode.Enhanced, false, true)]
    public void DeferredContactMatchesFullThroughReleaseAndReentry(ContactMode mode, bool allow, bool enabled)
    {
        var model = Grid(allow: allow, seam: "sewn");
        var animator = Animator(model);
        var (skin, _) = Pose(model);
        var worlds = model.Bones.Select(b => Matrix4x4.CreateTranslation(b.Position)).ToArray();
        var sparse = PmxContacts.PrepareAutomatic(model, LimbSide.Right, mode);
        var full = PmxContacts.PrepareAutomatic(model, LimbSide.Right, mode);
        var far = skin.ToArray();
        for (int i = 0; i < 35; i++) far[i].Y += 20;
        for (int tick = 0; tick <= 36; tick++)
        {
            var target = tick is 0 or 1 ? far : skin;
            // The support leaves the projection while the sheet still needs release limits.
            if (tick is 3 or 36)
                for (int i = skin.Length - 3; i < skin.Length; i++) skin[i].Y += tick == 3 ? 20 : -20;
            var morph = Move(model, target);
            var deferred = animator.DeferWorldPose(worlds, morph);
            var actual = sparse.Step(deferred);
            Assert.False(deferred.Deformation!.IsMaterialized);
            var reference = animator.SkinWorldPose(worlds, morph);
            var expected = full.Step(reference.Vertices.Select(v => v.Position).ToArray(),
                worlds.Select(m => m.Translation).ToArray());
            Assert.Equal(expected.Positions, actual.Positions);
            Assert.Equal(JsonSerializer.Serialize(expected.Panels), JsonSerializer.Serialize(actual.Panels));
            Assert.Equal(full.QueryCurrentCandidates(), sparse.QueryCurrentCandidates());
            if (tick < 2 || !enabled)
                Assert.Equal(0, deferred.SparseVertexCount);
            else if (tick is 2 or 3 or 36)
            {
                Assert.NotEmpty(actual.Positions);
                Assert.InRange(deferred.SparseVertexCount, 35, skin.Length - 1);
                Assert.Equal(tick == 3, Assert.Single(actual.Panels).Releasing);
                if (tick == 3)
                {
                    Assert.Empty(sparse.QueryCurrentCandidates());
                    Assert.Equal(35, deferred.SparseVertexCount);
                }
            }
            else if (tick == 35) Assert.Empty(actual.Positions);
        }
    }

    [Fact]
    public void DeferredSweepRecoversAnUnevaluatedPreviousEndpointAndResetDropsIt()
    {
        var model = Grid();
        var animator = Animator(model);
        var (skin, bones) = Pose(model);
        for (int i = 0; i < 35; i++) skin[i].X = -1.8f;
        for (int i = 35; i < skin.Length; i++) skin[i].Y += 20;
        var morph = Move(model, skin);
        var pass = PmxContacts.PrepareAutomatic(model, LimbSide.Right, ContactMode.Standard);
        var full = PmxContacts.PrepareAutomatic(model, LimbSide.Right, ContactMode.Standard);
        CharacterSample Sample(float sign)
        {
            bones[5] = new(-2, 6, sign * MathF.Sqrt(6.75f));
            return animator.DeferWorldPose(Array.ConvertAll(bones, Matrix4x4.CreateTranslation), morph);
        }
        var before = Sample(-1);
        var after = Sample(1);
        Assert.Empty(pass.Step(before).Positions);
        Assert.Equal(0, before.SparseVertexCount);
        var hit = pass.Step(after);
        Assert.Empty(pass.QueryCurrentCandidates());
        Assert.NotEmpty(hit.Positions);
        Assert.InRange(before.SparseVertexCount, 1, 35);
        Assert.InRange(after.SparseVertexCount, 1, 35);
        Assert.False(before.Deformation!.IsMaterialized);
        Assert.False(after.Deformation!.IsMaterialized);
        _ = before.Vertices;
        _ = after.Vertices;
        full.Step(before);
        Assert.Equal(full.Step(after).Positions, hit.Positions);
        pass.Reset();
        var fresh = Sample(1);
        Assert.Empty(pass.Step(fresh).Positions);
        Assert.Equal(0, fresh.SparseVertexCount);
    }

    [Fact]
    public void SeparatedCollapsedEndpointCannotSeedASweep()
    {
        var model = Grid();
        var animator = Animator(model);
        var (skin, bones) = Pose(model);
        for (int i = 0; i < 35; i++) skin[i].X = -1.8f;
        for (int i = 35; i < skin.Length; i++) skin[i].Y += 20;
        var pass = PmxContacts.PrepareAutomatic(model, LimbSide.Right, ContactMode.Standard);
        bones[5] = new(-2, 6, -MathF.Sqrt(6.75f));
        var collapsed = skin.ToArray();
        collapsed[0] = collapsed[1];
        var before = animator.DeferWorldPose(Array.ConvertAll(bones, Matrix4x4.CreateTranslation), Move(model, collapsed));
        Assert.Empty(pass.Step(before).Positions);
        Assert.Equal(0, before.SparseVertexCount);
        bones[5].Z *= -1;
        var after = animator.DeferWorldPose(Array.ConvertAll(bones, Matrix4x4.CreateTranslation), Move(model, skin));
        var result = pass.Step(after);
        Assert.Empty(result.Positions);
        Assert.Equal(35, before.SparseVertexCount);
        Assert.False(Assert.Single(result.Panels).Skipped);
    }

    [Fact]
    public void AlreadyMaterializedPoseDoesNotRepeatSkinning()
    {
        var model = Grid();
        var (skin, bones) = Pose(model);
        var sample = Animator(model).DeferWorldPose(Array.ConvertAll(bones, Matrix4x4.CreateTranslation), Move(model, skin));
        var pass = PmxContacts.PrepareAutomatic(model, LimbSide.Right, ContactMode.Enhanced);
        var vertices = sample.Vertices;
        var expected = pass.Step(Array.ConvertAll(vertices, v => v.Position), bones);
        pass.Reset();
        Assert.NotEmpty(expected.Positions);
        Assert.Equal(expected.Positions, pass.Step(sample).Positions);
        Assert.Equal(0, sample.SparseVertexCount);
    }

    [Fact]
    public void InvalidModesAndStaleOverridesAreRejected()
    {
        var model = Grid();
        Assert.Throws<ArgumentOutOfRangeException>(() => PmxContacts.PrepareAutomatic(model, LimbSide.Right, (ContactMode)99));
        Assert.Throws<ArgumentOutOfRangeException>(() => PmxContacts.PrepareAutomatic(model, (LimbSide)99));
        Assert.Throws<ArgumentException>(() => PmxContacts.PrepareAutomatic(model, LimbSide.Right, ContactMode.Enhanced,
            new string('b', 64), Choice(false)));
    }
}
