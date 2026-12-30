// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Xunit;
using Yukiori.Core;
using Yukiori.Rendering.D3D12;

namespace Mda.Integration.Tests;

[Trait("Category", "Gpu")]
public sealed class ModernV2StageOrbitTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void OrbitAcrossLastCascadeKeepsStageLightingContinuous(int cascades)
    {
        const int width = 1322, height = 675;
        using var renderer = new D3D12FrameRenderer();
        Vector3 floor = new(24, 0, 0);
        Vector3 wall = new(-24, 4, 0);
        Vector3 light = Vector3.Normalize(new Vector3(0, 1, -1));
        // The canopy casts onto x=[-5,29], z=[-5,5]. Both floor probes stay deep in shade.
        SceneVertex[] vertices =
        [
            new(new(-40, 0, -20), Vector3.UnitY, default), new(new(40, 0, -20), Vector3.UnitY, default),
            new(new(40, 0, 20), Vector3.UnitY, default), new(new(-40, 0, 20), Vector3.UnitY, default),
            new(new(-5, 10, -15), Vector3.UnitY, default), new(new(29, 10, -15), Vector3.UnitY, default),
            new(new(29, 10, -5), Vector3.UnitY, default), new(new(-5, 10, -5), Vector3.UnitY, default),
            new(new(-30, 0, 0), -Vector3.UnitZ, default), new(new(-18, 0, 0), -Vector3.UnitZ, default),
            new(new(-18, 12, 0), -Vector3.UnitZ, default), new(new(-30, 12, 0), -Vector3.UnitZ, default)
        ];
        uint[] indices = [0, 2, 1, 0, 3, 2, 4, 6, 5, 4, 7, 6, 8, 10, 9, 8, 11, 10];
        SceneMaterial[] materials = [new("Stage", 0, indices.Length, new(.5f, .5f, .5f, 1), Vector3.Zero, Vector3.Zero, 8)];
        OriginalFrameMaterialFlags[] flags = [new(true, true, false, ShadowDoubleSided: true)
            { SemanticRole = MaterialSemanticRole.Stage, UseSceneLighting = true }];
        OriginalStyleMaterialBinding[] bindings = [new(new(.5f), DoubleSided: true)];
        var snapshot = new SceneSnapshot(vertices, indices, materials, [], Matrix4x4.Identity, SceneCamera.Default, light);
        var surface = new OriginalStyleScene(snapshot, bindings);

        static SceneCamera Orbit(float yaw, float distance)
        {
            float a = yaw * MathF.PI / 180, e = MathF.PI / 12;
            Vector3 forward = new(MathF.Sin(a) * MathF.Cos(e), -MathF.Sin(e), MathF.Cos(a) * MathF.Cos(e));
            return new SceneCamera(-distance * forward, Vector3.Zero, Vector3.UnitY, 8, .1f, 1000,
                VerticalFovDegrees: 30, LeftHanded: true);
        }

        Func<Vector3, int> Render(SceneCamera camera, bool shadows)
        {
            var options = new OriginalFrameOptions(OriginalAlphaBlendMode.Normal, true, false,
                CameraOverride: camera, Antialiasing: FrameAntialiasing.Fxaa)
            {
                ModernV2 = new(Shadow: new(EnableSceneCsm: shadows, SceneCsmCascadeCount: cascades, EnableContactShadow: false),
                    Features: new(EnableSemanticMaskedSsao: false, EnableSemanticMaskedDepthRim: false))
            };
            var image = renderer.Render(new OriginalFrameScene(surface, null, null, options, flags), width, height);
            Assert.Empty(renderer.LastDebugMessages);
            Assert.Equal(shadows ? cascades : 0, renderer.ModernV2Statistics?.CsmCascadeCount);
            Assert.False(renderer.ModernV2Statistics?.PcsmActive);
            var vp = Matrix4x4.CreateLookAtLeftHanded(camera.Eye, camera.Target, camera.Up)
                * Matrix4x4.CreatePerspectiveFieldOfViewLeftHanded(MathF.PI / 6, (float)width / height, camera.Near, camera.Far);
            int Channel(Vector3 world)
            {
                var clip = Vector4.Transform(new Vector4(world, 1), vp);
                int x = (int)((1 + clip.X / clip.W) * width / 2);
                int y = (int)((1 - clip.Y / clip.W) * height / 2);
                Assert.InRange(x, 0, width - 1);
                Assert.InRange(y, 0, height - 1);
                return image.Rgba[(y * width + x) * 4];
            }
            return Channel;
        }

        (int Center, int Floor, int Wall) Sample(float yaw, bool shadows)
        {
            var channel = Render(Orbit(yaw, 115), shadows);
            return (channel(Vector3.Zero), channel(floor), channel(wall));
        }

        // The off-axis point crosses view depth 120 at about 12.46 degrees.
        var control = Sample(-30, false);
        var near = Sample(-30, true);
        var before = Sample(12, true);
        var after = Sample(13, true);
        var far = Sample(30, true);
        var revisit = Sample(-30, true);
        string values = $"off={control} near={near} before={before} after={after} far={far} revisit={revisit}";
        output.WriteLine(values);
        Assert.True(near.Wall > 0 && before.Wall > 0, values);
        Assert.True(control.Floor - near.Floor > 25, values);
        Assert.True(Math.Abs(before.Wall - after.Wall) <= 2 && Math.Abs(before.Center - after.Center) <= 2, values);
        Assert.True(Math.Abs(near.Floor - far.Floor) <= 2 && Math.Abs(near.Wall - far.Wall) <= 2, values);
        Assert.True(near == revisit, values);
        Assert.True(Math.Abs(before.Floor - after.Floor) <= 8, values);

        // Move the camera straight back. The center reaches the far light plane
        // when its displacement along the light axis equals the bounding radius.
        // The projection's depth padding puts that point inside the border fade.
        var reference = Orbit(0, 115);
        var last = SceneCsmProjection.Fit(reference, width, height, light, cascades).Cascades[^1];
        var forward = Vector3.Normalize(reference.Target - reference.Eye);
        float edgeDistance = Vector3.Distance(reference.Eye, last.BoundingSphereCenter)
            + last.BoundingSphereRadius / Vector3.Dot(forward, -light);
        int CenterAt(float distance) => Render(Orbit(0, distance), true)(Vector3.Zero);
        int close = CenterAt(10);
        int inside = CenterAt(edgeDistance - 2);
        int border = CenterAt(edgeDistance);
        int outside = CenterAt(edgeDistance + 2);
        string edge = $"close={close} inside={inside} border={border} outside={outside} distance={edgeDistance}";
        output.WriteLine(edge);
        Assert.True(control.Center - close > 25 && control.Center - inside > 25, edge);
        Assert.True(inside < border && border < outside, edge);
        Assert.True(Math.Abs(control.Center - outside) <= 2, edge);
    }

    [Fact]
    public void ComplexStageCharacterAndTranslucentOrbitKeepsAllLightingContinuous()
    {
        const int width = 1280, height = 720;
        using var renderer = new D3D12FrameRenderer();
        Vector3 light = Vector3.Normalize(new Vector3(0.15f, 1f, -0.85f));
        Vector3 floorProbe = new(22f, 0f, 0f);
        Vector3 wallProbe = new(-22f, 5f, 0f);
        Vector3 glassProbe = new(10f, 4f, -1f);
        Vector3 charBodyProbe = new(0f, 5f, -0.5f);

        var verts = new List<SceneVertex>();
        var idx = new List<uint>();
        var mats = new List<SceneMaterial>();
        var bindings = new List<OriginalStyleMaterialBinding>();
        var flags = new List<OriginalFrameMaterialFlags>();

        void AddQuad(string name, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 n, Vector4 diffuse,
            MaterialSemanticRole role, bool castShadow, bool recvShadow, bool useSceneLight)
        {
            int start = idx.Count;
            uint v0 = (uint)verts.Count;
            verts.Add(new(a, n, new(0, 1)));
            verts.Add(new(b, n, new(1, 1)));
            verts.Add(new(c, n, new(1, 0)));
            verts.Add(new(d, n, new(0, 0)));
            idx.AddRange([v0, v0 + 2, v0 + 1, v0, v0 + 3, v0 + 2]);
            mats.Add(new(name, start, 6, diffuse, Vector3.Zero, new(0.12f), 8f));
            bindings.Add(new(new(diffuse.X, diffuse.Y, diffuse.Z), DoubleSided: true));
            flags.Add(new(castShadow, recvShadow, false, ShadowDoubleSided: true)
            {
                SemanticRole = role,
                UseSceneLighting = useSceneLight,
            });
        }

        // 1. Opaque stage floor, overhead canopy casting deep shade onto floorProbe + charBodyProbe, and sunlit back wall
        AddQuad("StageFloor", new(-45, 0, -25), new(45, 0, -25), new(45, 0, 25), new(-45, 0, 25),
            Vector3.UnitY, new(0.55f, 0.55f, 0.55f, 1f), MaterialSemanticRole.Stage, true, true, true);
        AddQuad("StageCanopy", new(-10, 14, -18), new(32, 14, -18), new(32, 14, 6), new(-10, 14, 6),
            Vector3.UnitY, new(0.45f, 0.45f, 0.48f, 1f), MaterialSemanticRole.Stage, true, true, true);
        AddQuad("StageWall", new(-32, 0, 0), new(-12, 0, 0), new(-12, 12, 0), new(-32, 12, 0),
            -Vector3.UnitZ, new(0.55f, 0.55f, 0.55f, 1f), MaterialSemanticRole.Stage, true, true, true);

        // 2. Character body + face + hair (activates PCSM + CSM + HairDepth simultaneously)
        AddQuad("CharBody", new(-2f, 1f, -0.5f), new(2f, 1f, -0.5f), new(2f, 9f, -0.5f), new(-2f, 9f, -0.5f),
            -Vector3.UnitZ, new(0.75f, 0.72f, 0.70f, 1f), MaterialSemanticRole.Cloth, true, true, false);
        AddQuad("CharFace", new(-1.2f, 9.2f, -0.5f), new(1.2f, 9.2f, -0.5f), new(1.2f, 11.4f, -0.5f), new(-1.2f, 11.4f, -0.5f),
            -Vector3.UnitZ, new(0.95f, 0.85f, 0.80f, 1f), MaterialSemanticRole.Face, true, true, false);
        AddQuad("CharHair", new(-1.4f, 10.6f, -0.8f), new(1.4f, 10.6f, -0.8f), new(1.4f, 12.2f, -0.8f), new(-1.4f, 12.2f, -0.8f),
            -Vector3.UnitZ, new(0.30f, 0.35f, 0.65f, 1f), MaterialSemanticRole.Hair, true, true, false);

        // 3. Two overlapping translucent stage panels (exercises GPU OIT + CSM stage shadow interaction)
        AddQuad("TransGlassA", new(6f, 0.5f, -1f), new(14f, 0.5f, -1f), new(14f, 8.5f, -1f), new(6f, 8.5f, -1f),
            -Vector3.UnitZ, new(0.65f, 0.75f, 0.90f, 0.45f), MaterialSemanticRole.Translucent, false, true, true);
        AddQuad("TransGlassB", new(7f, 0.5f, -2.5f), new(15f, 0.5f, -2.5f), new(15f, 8.5f, -2.5f), new(7f, 8.5f, -2.5f),
            -Vector3.UnitZ, new(0.90f, 0.72f, 0.65f, 0.35f), MaterialSemanticRole.Translucent, false, true, true);

        var snapshot = new SceneSnapshot(verts.ToArray(), idx.ToArray(), mats.ToArray(), [], Matrix4x4.Identity, SceneCamera.Default, light);
        var surface = new OriginalStyleScene(snapshot, bindings.ToArray());
        var lighting = new SceneLightingSnapshot(
            [
                new NativeSceneLight(Guid.NewGuid(), "StageLamp", SceneLightKind.Point,
                    new(-18f, 7f, -6f), Quaternion.Identity, new(1f, 0.95f, 0.85f),
                    Intensity: 1.2f, Range: 30f, Enabled: true, CastShadows: false),
            ],
            [],
            SceneLightingSettings.Default);

        static SceneCamera Orbit(float yaw, float distance)
        {
            float a = yaw * MathF.PI / 180f, e = MathF.PI / 12f;
            Vector3 forward = new(MathF.Sin(a) * MathF.Cos(e), -MathF.Sin(e), MathF.Cos(a) * MathF.Cos(e));
            return new SceneCamera(-distance * forward, new(0, 4f, 0), Vector3.UnitY, 8f, 0.1f, 1000f,
                VerticalFovDegrees: 32f, LeftHanded: true);
        }

        (int Floor, int Wall, int Glass, int Body) Sample(float yaw, bool shadows)
        {
            var cam = Orbit(yaw, 114f);
            var options = new OriginalFrameOptions(OriginalAlphaBlendMode.Normal, true, false,
                CameraOverride: cam, Antialiasing: FrameAntialiasing.Fxaa, PipelineMode: RenderPipelineMode.ModernV2)
            {
                ModernV2 = new(
                    Shadow: new(EnableSceneCsm: shadows, SceneCsmCascadeCount: 3, EnablePerCharacterShadow: shadows, EnableContactShadow: false),
                    Features: new(EnableSemanticMaskedSsao: false, EnableSemanticMaskedDepthRim: false))
            };
            var frame = new OriginalFrameScene(surface, null, null, options, flags.ToArray(), lighting);
            var image = renderer.Render(frame, width, height);
            Assert.Empty(renderer.LastDebugMessages);
            Assert.Equal(shadows ? 3 : 0, renderer.ModernV2Statistics?.CsmCascadeCount);
            Assert.Equal(shadows, renderer.ModernV2Statistics?.PcsmActive);
            var vp = Matrix4x4.CreateLookAtLeftHanded(cam.Eye, cam.Target, cam.Up)
                * Matrix4x4.CreatePerspectiveFieldOfViewLeftHanded(32f * MathF.PI / 180f, (float)width / height, cam.Near, cam.Far);
            int Luma(Vector3 world)
            {
                var clip = Vector4.Transform(new Vector4(world, 1f), vp);
                int x = (int)((1f + clip.X / clip.W) * width * 0.5f);
                int y = (int)((1f - clip.Y / clip.W) * height * 0.5f);
                Assert.InRange(x, 0, width - 1);
                Assert.InRange(y, 0, height - 1);
                int off = (y * width + x) * 4;
                return (image.Rgba[off] + image.Rgba[off + 1] + image.Rgba[off + 2]) / 3;
            }
            return (Luma(floorProbe), Luma(wallProbe), Luma(glassProbe), Luma(charBodyProbe));
        }

        var unshadowed = Sample(-25f, false);
        var near = Sample(-25f, true);
        var before = Sample(11f, true);
        var after = Sample(14f, true);
        var far = Sample(28f, true);
        var revisit = Sample(-25f, true);
        string summary = $"off={unshadowed} near={near} before={before} after={after} far={far} revisit={revisit}";
        output.WriteLine(summary);

        // Floor stays shaded across the last cascade plane; wall, glass, and character stay continuous with no pop.
        Assert.True(unshadowed.Floor - near.Floor > 20, summary);
        Assert.True(Math.Abs(before.Floor - after.Floor) <= 8, summary);
        Assert.True(Math.Abs(near.Floor - far.Floor) <= 8, summary);
        Assert.True(Math.Abs(before.Wall - after.Wall) <= 4, summary);
        Assert.True(Math.Abs(before.Glass - after.Glass) <= 8, summary);
        Assert.True(Math.Abs(before.Body - after.Body) <= 6, summary);
        Assert.Equal(near, revisit);
    }
}
