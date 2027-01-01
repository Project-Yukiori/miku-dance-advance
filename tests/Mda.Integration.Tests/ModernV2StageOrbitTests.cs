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

        // Pull the camera straight back from close-up through and far past the 120-unit near-frustum range.
        // On bounded stages the last cascade is world-anchored, so stage shadows remain continuous at every distance.
        int CenterAt(float distance) => Render(Orbit(0, distance), true)(Vector3.Zero);
        int[] dollySamples = [CenterAt(10), CenterAt(60), CenterAt(115), CenterAt(185), CenterAt(250), CenterAt(320)];
        string dolly = $"dolly=[{string.Join(", ", dollySamples)}]";
        output.WriteLine(dolly);
        Assert.All(dollySamples, s => Assert.True(control.Center - s > 25, dolly));
        Assert.True(dollySamples.Max() - dollySamples.Min() <= 2, dolly);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void GiantUnboundedStageSmoothlyFadesAtCameraFittedLastCascadeBorder(int cascades)
    {
        const int width = 1322, height = 675;
        using var renderer = new D3D12FrameRenderer();
        Vector3 light = Vector3.Normalize(new Vector3(0, 1, -1));
        // Floor spans 1800x1800 (radius ~1273 > 600), exercising the camera-fitted last-cascade fallback and its 3% border fade.
        SceneVertex[] vertices =
        [
            new(new(-900, 0, -900), Vector3.UnitY, default), new(new(900, 0, -900), Vector3.UnitY, default),
            new(new(900, 0, 900), Vector3.UnitY, default), new(new(-900, 0, 900), Vector3.UnitY, default),
            new(new(-5, 10, -15), Vector3.UnitY, default), new(new(29, 10, -15), Vector3.UnitY, default),
            new(new(29, 10, -5), Vector3.UnitY, default), new(new(-5, 10, -5), Vector3.UnitY, default),
        ];
        uint[] indices = [0, 2, 1, 0, 3, 2, 4, 6, 5, 4, 7, 6];
        SceneMaterial[] materials = [new("GiantStage", 0, indices.Length, new(.5f, .5f, .5f, 1), Vector3.Zero, Vector3.Zero, 8)];
        OriginalFrameMaterialFlags[] flags = [new(true, true, false, ShadowDoubleSided: true)
            { SemanticRole = MaterialSemanticRole.Stage, UseSceneLighting = true }];
        OriginalStyleMaterialBinding[] bindings = [new(new(.5f), DoubleSided: true)];
        var snapshot = new SceneSnapshot(vertices, indices, materials, [], Matrix4x4.Identity, SceneCamera.Default, light);
        var surface = new OriginalStyleScene(snapshot, bindings);

        static SceneCamera Orbit(float yaw, float distance)
        {
            float a = yaw * MathF.PI / 180, e = MathF.PI / 12;
            Vector3 forward = new(MathF.Sin(a) * MathF.Cos(e), -MathF.Sin(e), MathF.Cos(a) * MathF.Cos(e));
            return new SceneCamera(-distance * forward, Vector3.Zero, Vector3.UnitY, 8, .1f, 2500,
                VerticalFovDegrees: 30, LeftHanded: true);
        }

        int RenderCenter(float distance, bool shadows)
        {
            var camera = Orbit(0, distance);
            var options = new OriginalFrameOptions(OriginalAlphaBlendMode.Normal, true, false,
                CameraOverride: camera, Antialiasing: FrameAntialiasing.Fxaa)
            {
                ModernV2 = new(Shadow: new(EnableSceneCsm: shadows, SceneCsmCascadeCount: cascades, EnableContactShadow: false),
                    Features: new(EnableSemanticMaskedSsao: false, EnableSemanticMaskedDepthRim: false))
            };
            var image = renderer.Render(new OriginalFrameScene(surface, null, null, options, flags), width, height);
            Assert.Empty(renderer.LastDebugMessages);
            var vp = Matrix4x4.CreateLookAtLeftHanded(camera.Eye, camera.Target, camera.Up)
                * Matrix4x4.CreatePerspectiveFieldOfViewLeftHanded(MathF.PI / 6, (float)width / height, camera.Near, camera.Far);
            var clip = Vector4.Transform(new Vector4(Vector3.Zero, 1), vp);
            int x = (int)((1 + clip.X / clip.W) * width / 2);
            int y = (int)((1 - clip.Y / clip.W) * height / 2);
            return image.Rgba[(y * width + x) * 4];
        }

        int control = RenderCenter(115, false);
        var reference = Orbit(0, 115);
        var last = SceneCsmProjection.Fit(reference, width, height, light, cascades,
            sceneCasterBoundsMin: new Vector3(-900, 0, -900),
            sceneCasterBoundsMax: new Vector3(900, 10, 900),
            worldAnchorLastCascadeMaxRadius: 600f).Cascades[^1];
        var forward = Vector3.Normalize(reference.Target - reference.Eye);
        float dotFwd = Vector3.Dot(forward, -light);
        float edgeDistance = Vector3.Distance(reference.Eye, last.BoundingSphereCenter)
            + last.BoundingSphereRadius / dotFwd;
        float farEdge = edgeDistance + (0.01f * last.DepthRange) / dotFwd;
        float fadeSpan = (0.03f * last.DepthRange) / dotFwd;

        int close = RenderCenter(10, true);
        int inside = RenderCenter(farEdge - fadeSpan - 5f, true);
        int border = RenderCenter(farEdge - fadeSpan * 0.5f, true);
        int outside = RenderCenter(farEdge + 5f, true);
        string edge = $"control={control} close={close} inside={inside} border={border} outside={outside} farEdge={farEdge:F2} fadeSpan={fadeSpan:F2}";
        output.WriteLine(edge);
        Assert.True(control - close > 25 && control - inside > 25, edge);
        Assert.True(inside < border && border < outside, edge);
        Assert.True(Math.Abs(control - outside) <= 2, edge);
    }

    [Fact]
    public void DefaultFeaturesLargeStageOrbitDollyPanKeepsShadowsAndContactStable()
    {
        const int width = 960, height = 540;
        using var renderer = new D3D12FrameRenderer();
        Vector3 light = Vector3.Normalize(new Vector3(0.35f, 0.80f, -0.49f));

        var verts = new List<SceneVertex>();
        var idx = new List<uint>();
        var mats = new List<SceneMaterial>();
        var bindings = new List<OriginalStyleMaterialBinding>();
        var flags = new List<OriginalFrameMaterialFlags>();

        void AddBox(string name, Vector3 min, Vector3 max, Vector4 diffuse, MaterialSemanticRole role, bool useSceneLight)
        {
            int start = idx.Count;
            void Face(Vector3 n, Vector3 a, Vector3 b, Vector3 c, Vector3 d)
            {
                uint v0 = (uint)verts.Count;
                verts.Add(new(a, n, new(0, 1)));
                verts.Add(new(b, n, new(1, 1)));
                verts.Add(new(c, n, new(1, 0)));
                verts.Add(new(d, n, new(0, 0)));
                // Left-handed clockwise front-facing winding matching outward normal n.
                idx.AddRange([v0, v0 + 2, v0 + 1, v0, v0 + 3, v0 + 2]);
            }
            Face(Vector3.UnitY, new(min.X, max.Y, min.Z), new(max.X, max.Y, min.Z), new(max.X, max.Y, max.Z), new(min.X, max.Y, max.Z));
            Face(-Vector3.UnitY, new(min.X, min.Y, max.Z), new(max.X, min.Y, max.Z), new(max.X, min.Y, min.Z), new(min.X, min.Y, min.Z));
            Face(-Vector3.UnitZ, new(min.X, min.Y, min.Z), new(max.X, min.Y, min.Z), new(max.X, max.Y, min.Z), new(min.X, max.Y, min.Z));
            Face(Vector3.UnitZ, new(max.X, min.Y, max.Z), new(min.X, min.Y, max.Z), new(min.X, max.Y, max.Z), new(max.X, max.Y, max.Z));
            Face(-Vector3.UnitX, new(min.X, min.Y, max.Z), new(min.X, min.Y, min.Z), new(min.X, max.Y, min.Z), new(min.X, max.Y, max.Z));
            Face(Vector3.UnitX, new(max.X, min.Y, min.Z), new(max.X, min.Y, max.Z), new(max.X, max.Y, max.Z), new(max.X, max.Y, min.Z));

            mats.Add(new(name, start, idx.Count - start, diffuse, Vector3.Zero, new(0.08f), 8f));
            bindings.Add(new(new(diffuse.X, diffuse.Y, diffuse.Z), DoubleSided: false));
            flags.Add(new(true, true, false, ShadowDoubleSided: true)
            {
                SemanticRole = role,
                UseSceneLighting = useSceneLight,
            });
        }

        // Solid 360x360 stage floor + two overhead canopies + solid pillar under center canopy + sunlit wall + character under canopy.
        AddBox("StageFloor", new(-180, -1f, -180), new(180, 0f, 180), new(0.55f, 0.55f, 0.55f, 1f), MaterialSemanticRole.Stage, true);
        AddBox("CanopyCenter", new(-28, 22, -28), new(28, 23, 28), new(0.45f, 0.45f, 0.48f, 1f), MaterialSemanticRole.Stage, true);
        AddBox("CanopyFar", new(45, 20, -78), new(98, 21, -28), new(0.45f, 0.45f, 0.48f, 1f), MaterialSemanticRole.Stage, true);
        AddBox("PillarUnderCanopy", new(-18, 0, 8), new(-12, 16, 14), new(0.58f, 0.58f, 0.58f, 1f), MaterialSemanticRole.Stage, true);
        AddBox("SunlitWall", new(-55, 0, -48), new(-25, 16, -46), new(0.60f, 0.60f, 0.60f, 1f), MaterialSemanticRole.Stage, true);
        AddBox("CharCloth", new(-2f, 1f, -1f), new(2f, 10f, 1f), new(0.75f, 0.72f, 0.70f, 1f), MaterialSemanticRole.Cloth, false);
        AddBox("CharFace", new(-1.2f, 10.2f, -1f), new(1.2f, 12.6f, 1f), new(0.95f, 0.85f, 0.80f, 1f), MaterialSemanticRole.Face, false);

        var snapshot = new SceneSnapshot(verts.ToArray(), idx.ToArray(), mats.ToArray(), [], Matrix4x4.Identity, SceneCamera.Default, light);
        var surface = new OriginalStyleScene(snapshot, bindings.ToArray());

        Vector3 floorShadeFar = new(65f, 0f, -55f);
        Vector3 pillarFrontShaded = new(-15f, 8f, 7.95f);
        Vector3 sunlitWall = new(-40f, 8f, -48.05f);
        Vector3 charClothFront = new(0f, 5.5f, -1.05f);

        static SceneCamera MakeCam(float yawDeg, float distance, Vector3 target, float elevDeg = 18f)
        {
            float a = yawDeg * MathF.PI / 180f, e = elevDeg * MathF.PI / 180f;
            Vector3 forward = new(MathF.Sin(a) * MathF.Cos(e), -MathF.Sin(e), MathF.Cos(a) * MathF.Cos(e));
            return new SceneCamera(target - distance * forward, target, Vector3.UnitY, 8f, 0.1f, 1500f,
                VerticalFovDegrees: 32f, LeftHanded: true);
        }

        Func<Vector3, int> Render(SceneCamera cam, bool contactShadow, bool shadows = true)
        {
            var options = new OriginalFrameOptions(OriginalAlphaBlendMode.Normal, true, false,
                CameraOverride: cam, Antialiasing: FrameAntialiasing.Fxaa, PipelineMode: RenderPipelineMode.ModernV2)
            {
                ModernV2 = new(
                    Shadow: ModernV2ShadowOptions.Default with
                    {
                        EnableSceneCsm = shadows,
                        EnablePerCharacterShadow = shadows,
                        EnableContactShadow = contactShadow,
                    },
                    Features: ModernV2FeatureOptions.Default)
            };
            var image = renderer.Render(new OriginalFrameScene(surface, null, null, options, flags.ToArray()), width, height);
            Assert.Empty(renderer.LastDebugMessages);
            var vp = Matrix4x4.CreateLookAtLeftHanded(cam.Eye, cam.Target, cam.Up)
                * Matrix4x4.CreatePerspectiveFieldOfViewLeftHanded(32f * MathF.PI / 180f, (float)width / height, cam.Near, cam.Far);
            return world =>
            {
                var clip = Vector4.Transform(new Vector4(world, 1f), vp);
                int x = (int)((1f + clip.X / clip.W) * width * 0.5f);
                int y = (int)((1f - clip.Y / clip.W) * height * 0.5f);
                Assert.InRange(x, 0, width - 1);
                Assert.InRange(y, 0, height - 1);
                int off = (y * width + x) * 4;
                return (image.Rgba[off] + image.Rgba[off + 1] + image.Rgba[off + 2]) / 3;
            };
        }

        // 1. Far off-axis shaded floor (65, 0, -55) stays deeply shaded across full 360-degree orbit without CSM cutoff or moving studio-sun glare.
        // Use elevDeg=8 so the camera eye (y~16.7) stays strictly below both canopies (y=20..22) across all 360 degrees.
        int unshadowedFar = Render(MakeCam(120f, 120f, floorShadeFar, elevDeg: 8f), contactShadow: true, shadows: false)(floorShadeFar);
        int[] farOrbit = new[] { 0f, 60f, 120f, 180f, 240f, 300f }
            .Select(y => Render(MakeCam(y, 120f, floorShadeFar, elevDeg: 8f), contactShadow: true)(floorShadeFar)).ToArray();
        string farSummary = $"unshadowedFar={unshadowedFar} farOrbit=[{string.Join(", ", farOrbit)}]";
        output.WriteLine(farSummary);
        Assert.All(farOrbit, v => Assert.True(unshadowedFar - v > 80 && v < 25, farSummary));
        Assert.True(farOrbit.Max() - farOrbit.Min() <= 2, farSummary);

        // 2. Wide dolly (d = 25..280): sun-facing character cloth and pillar under canopy never lose CSM shadow.
        int unshadowedPillar = Render(MakeCam(0f, 120f, pillarFrontShaded), contactShadow: true, shadows: false)(pillarFrontShaded);
        int unshadowedChar = Render(MakeCam(0f, 120f, charClothFront), contactShadow: true, shadows: false)(charClothFront);
        int[] charDolly = new[] { 25f, 60f, 120f, 185f, 280f }
            .Select(d => Render(MakeCam(0f, d, new Vector3(0, 6f, 0)), contactShadow: true)(charClothFront)).ToArray();
        int[] pillarDolly = new[] { 45f, 100f, 185f, 280f }
            .Select(d => Render(MakeCam(0f, d, new Vector3(-15f, 8f, 8f)), contactShadow: true)(pillarFrontShaded)).ToArray();
        string dollySummary = $"unshadowedChar={unshadowedChar} charDolly=[{string.Join(", ", charDolly)}] unshadowedPillar={unshadowedPillar} pillarDolly=[{string.Join(", ", pillarDolly)}]";
        output.WriteLine(dollySummary);
        Assert.All(charDolly, v => Assert.True(unshadowedChar - v > 40, dollySummary));
        Assert.All(pillarDolly, v => Assert.True(unshadowedPillar - v > 50, dollySummary));
        Assert.True(charDolly.Max() - charDolly.Min() <= 2, dollySummary);
        Assert.True(pillarDolly.Max() - pillarDolly.Min() <= 2, dollySummary);

        // 3. Horizontal camera pan keeps sunlit wall invariant.
        int[] wallPan = new[] { -55f, -40f, -25f }
            .Select(tx => Render(MakeCam(0f, 80f, new Vector3(tx, 8f, -48f)), contactShadow: true)(sunlitWall)).ToArray();
        string panSummary = $"wallPan=[{string.Join(", ", wallPan)}]";
        output.WriteLine(panSummary);
        Assert.True(wallPan.Max() - wallPan.Min() <= 2, panSummary);

        // 4. Default ContactShadow causes ZERO false self-darkening on open sunlit wall or distant solid pillar/character.
        var wallCamNear = MakeCam(0f, 55f, sunlitWall);
        var wallCamFar = MakeCam(0f, 240f, sunlitWall);
        var pillarCamFar = MakeCam(0f, 240f, pillarFrontShaded);
        int wallContactOnNear = Render(wallCamNear, contactShadow: true)(sunlitWall);
        int wallContactOffNear = Render(wallCamNear, contactShadow: false)(sunlitWall);
        int wallContactOnFar = Render(wallCamFar, contactShadow: true)(sunlitWall);
        int wallContactOffFar = Render(wallCamFar, contactShadow: false)(sunlitWall);
        int pillarContactOnFar = Render(pillarCamFar, contactShadow: true)(pillarFrontShaded);
        int pillarContactOffFar = Render(pillarCamFar, contactShadow: false)(pillarFrontShaded);
        string contactSummary = $"wallNear={wallContactOnNear}/{wallContactOffNear} wallFar={wallContactOnFar}/{wallContactOffFar} pillarFar={pillarContactOnFar}/{pillarContactOffFar}";
        output.WriteLine(contactSummary);
        Assert.True(wallContactOnNear > 100, contactSummary);
        Assert.InRange(Math.Abs(wallContactOnNear - wallContactOffNear), 0, 1);
        Assert.InRange(Math.Abs(wallContactOnFar - wallContactOffFar), 0, 1);
        Assert.InRange(Math.Abs(pillarContactOnFar - pillarContactOffFar), 0, 1);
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
