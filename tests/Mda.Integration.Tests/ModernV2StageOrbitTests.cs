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
}
