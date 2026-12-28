// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Text.Json;
using Yukiori.Core;
using Yukiori.Rendering.D3D12;
using Xunit;

namespace Mda.Integration.Tests;

public sealed class RayGiDenoiserContractTests
{
    private static RayGiOptions Read(string json)=>JsonSerializer.Deserialize<RayGiOptions>(json)!;

    [Fact]
    public void DenoiserIsExplicitAndExistingDefaultsRemainOff()
    {
        var property=typeof(RayGiOptions).GetProperty("Denoiser");
        Assert.NotNull(property);
        Assert.Equal("Off",property.GetValue(new RayGiOptions())!.ToString());
        Assert.Equal("Spatial",property.GetValue(Read("{\"Composition\":1,\"Denoiser\":1}"))!.ToString());
        Read("{\"Composition\":1,\"Denoiser\":1}").Validate();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void UnknownDenoiserIsRejectedInEveryMode(int mode)
        =>Assert.Throws<ArgumentOutOfRangeException>(()=>Read($$"""{"Mode":{{mode}},"Denoiser":77}""").Validate());

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void SpatialRequiresToonPaletteEvenWhenGiIsOff(int mode)
        =>Assert.Throws<ArgumentException>(()=>Read($$"""{"Mode":{{mode}},"Denoiser":1}""").Validate());

    [Fact]
    public void ExistingStatisticsMeanOneGiDispatchAndNoDenoising()
    {
        var stats=new D3D12RayGiStatistics(LightingMode.SoftwareRayTracing,LightingMode.SoftwareRayTracing,1,1,0,0,4,17,.5f,129,129,4);
        var denoiser=typeof(D3D12RayGiStatistics).GetProperty("Denoiser");
        var count=typeof(D3D12RayGiStatistics).GetProperty("DenoiseDispatchCount");
        Assert.NotNull(denoiser);Assert.NotNull(count);
        Assert.Equal("Off",denoiser.GetValue(stats)!.ToString());
        Assert.Equal(0,count.GetValue(stats));Assert.Equal(1,stats.DispatchCount);
    }

    [Theory]
    [InlineData(LightingMode.Legacy,1,RayGiDenoiser.Spatial,false)]
    [InlineData(LightingMode.SoftwareRayTracing,0,RayGiDenoiser.Spatial,false)]
    [InlineData(LightingMode.HardwareRayTracing,0,RayGiDenoiser.Spatial,false)]
    [InlineData(LightingMode.SoftwareRayTracing,1,RayGiDenoiser.Off,false)]
    [InlineData(LightingMode.HardwareRayTracing,1,RayGiDenoiser.Off,false)]
    [InlineData(LightingMode.SoftwareRayTracing,1,RayGiDenoiser.Spatial,true)]
    [InlineData(LightingMode.HardwareRayTracing,1,RayGiDenoiser.Spatial,true)]
    public void FilteringRequiresEnabledGiPositiveStrengthAndSpatial(LightingMode mode,float strength,RayGiDenoiser filter,bool expected)
    {
        var options=new RayGiOptions(mode,Strength:strength,Composition:RayGiComposition.ToonPalette,Denoiser:filter);
        options.Validate();Assert.Equal(expected,D3D12RayGiDenoiser.IsEnabled(options));
    }

    [Fact]
    public void FootprintComesFromTheSelectedOrthographicCameraAndOutputHeight()
    {
        static Vector4 Guide(SceneCamera value, int height) => D3D12RayGiDenoiser.CameraGuides(value, height).ViewGuide;
        var camera=new SceneCamera(new(3,4,-5),new(3,4,9),Vector3.UnitY,6,.1f,100);
        Assert.Equal(new Vector4(0,0,1,.02f),Guide(camera,300));
        Assert.Equal(.01f,Guide(camera,600).W);
        Assert.Equal(.04f,Guide(camera with {OrthographicHeight=12},300).W);
        Assert.Equal(new Vector4(0,0,-1,.02f),Guide(camera with {Eye=camera.Target,Target=camera.Eye},300));
        var huge=camera with {Eye=new(0,0,-float.MaxValue),Target=new(0,0,float.MaxValue)};
        Assert.Equal(new Vector4(0,0,1,.02f),Guide(huge,300));
        Assert.Equal(default,Guide(camera,0));
        Assert.Equal(default,Guide(camera with {Target=camera.Eye},300));
        Assert.Equal(default,Guide(camera with {OrthographicHeight=float.NaN},300));
    }

    [Theory]
    [InlineData(30, 240)]
    [InlineData(70, 720)]
    public void PerspectiveFootprintUsesViewDepthEvenOffAxis(int fov, int height)
    {
        var camera = new SceneCamera(new(3, 4, -5), new(3, 4, 9), Vector3.UnitY, 12, .1f, 100, fov);
        var (guide, eyeProjection) = D3D12RayGiDenoiser.CameraGuides(camera, height);
        Assert.Equal(new Vector4(camera.Eye, 1), eyeProjection);
        Assert.Equal(new Vector4(camera.Eye, 0), D3D12RayGiDenoiser.CameraGuides(camera with { VerticalFovDegrees = null }, height).EyeProjection);
        Assert.Equal(guide, D3D12RayGiDenoiser.CameraGuides(camera with { OrthographicHeight = 24 }, height).ViewGuide);
        foreach (float depth in new[] { 2f, 8f, 32f })
        foreach (float offset in new[] { 0f, .25f })
        {
            var position = camera.Eye + new Vector3(offset, 0, depth);
            var matrix = camera.ViewProjection(height, height);
            var clip = Vector4.Transform(new Vector4(position + Vector3.UnitY, 1), matrix);
            float expected = 2 * Math.Abs(clip.W / clip.Y) / height;
            float size = guide.W * Vector3.Dot(position - camera.Eye, new(guide.X, guide.Y, guide.Z));
            Assert.InRange(Math.Abs(size / expected - 1), 0, 1e-6f);
        }
        foreach (float invalid in new[] { 0f, 180f, float.NaN, float.PositiveInfinity })
            Assert.Equal(default, D3D12RayGiDenoiser.CameraGuides(camera with { VerticalFovDegrees = invalid }, height).ViewGuide);
    }

    [Fact]
    public void SpatialShaderCompilesAsSoftwareCompatibleSm6WithoutGpuExecution()
    {
        string output=Environment.GetEnvironmentVariable("MMD_DENOISE_CPU_ARTIFACTS")??Path.Combine(AppContext.BaseDirectory,"denoise-cpu");
        var compiler=new DxcShaderCompiler(cacheDirectory:Environment.GetEnvironmentVariable("MMD_DXC_CACHE")??Path.Combine(AppContext.BaseDirectory,"denoise-dxc"));
        var result=compiler.CompileCompute(D3D12RayGiDenoiser.Source,"CSMain","cs_6_0");
        Assert.NotEmpty(result.Dxil);Assert.Equal("cs_6_0",result.Profile);
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output,"spatial-compile.json"),JsonSerializer.Serialize(new
        {result.SourceHash,result.OutputHash,result.CompilerHash,result.CompilerVersion,result.Diagnostics,result.Profile},new JsonSerializerOptions{WriteIndented=true}));
    }
}
