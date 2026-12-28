// SPDX-License-Identifier: MPL-2.0

using System.Text.Json;
using Mda.App;
using Mda.App.Commands;
using Xunit;
using Yukiori.Application;
using Yukiori.Application.Commands;
using Yukiori.Application.Mcp;
using Yukiori.Formats;

namespace Mda.Integration.Tests.Commands;

public sealed partial class HostCommandIpcEndToEndTests
{
    [Fact]
    public void Authoring_OnlyExplicitFirstArgumentSelectsTheCommandHost()
    {
        Assert.False(LocalCommandHost.IsRequested([]));
        Assert.False(LocalCommandHost.IsRequested(["project.pma", "--mcp-stdio"]));
        Assert.False(LocalCommandHost.IsRequested(["--mcp-stdio-extra"]));
        Assert.True(LocalCommandHost.IsRequested(["--mcp-stdio"]));
        Assert.True(LocalCommandHost.IsRequested(["--command-pipe", "local"]));
    }

    [Fact]
    public async Task Authoring_ImportsAndCurvesSurvivePackageAndReopen()
    {
        using var workspace = CreateWorkspace();
        await using var listener = new InMemoryCommandTransportListener();
        await using var service = HostCommandIpcService.CreateForWorkspace(workspace, listener,
            new() { DefaultGrantedScopes = CommandDomainScopes.All });
        await service.StartAsync(Ct);
        await using var client = new YukioriCommandClient(listener.ConnectClient());
        await client.ConnectAsync(service.PrimarySessionToken, Ct);
        var state = service.Coordinator.RevisionState;
        async Task<CommandResultEnvelope> Send(string name, object args, string? scope = null,
            long? revision = null, bool success = true)
        {
            var current = state.Current;
            var result = await client.SubmitAsync(name, JsonSerializer.Serialize(args), documentId: current.DocumentId,
                expectedRevision: revision ?? current.Revision, requestedScopes: scope is null ? null : [scope],
                cancellationToken: Ct);
            Assert.True(success == result.Succeeded, $"{name}: {result.Error}");
            if (!success) Assert.Equal(current, state.Current);
            return result;
        }

        var add = await client.AddCharacterAsync(WriteMinimalRiggedPmx("actor.pmx"), cancellationToken: Ct);
        Assert.True(add.Succeeded, add.Error?.ToString());
        var objectId = Assert.Single(workspace.Motions).ObjectId;
        var path = Path.Combine(_tempDir, "tracks.vmd");
        File.WriteAllBytes(path, VmdWriter.ToBytes(new VmdMotion
        {
            ModelName = "actor",
            BoneKeyframes = [new() { BoneName = "root", Frame = 4 }],
            CameraKeyframes = [new() { Frame = 7, ViewAngle = 42, Distance = -40 }]
        }));
        var actor = new { path, objectId, ansiCodePage = 932 };
        Assert.Equal(CommandErrorCode.Unauthorized,
            (await Send("motion.vmd.import", actor, "motion.write", success: false)).Error!.Code);
        await Send("motion.vmd.import", actor, "motion.import");
        await Send("camera.vmd.import", new { path }, "camera.import");
        var wav = new { path = Path.Combine(_tempDir, "audio.wav") };
        File.WriteAllBytes(wav.path, [0, 1, 2, 3]);
        await Send("media.audio.add", wav, "media.write", success: false);
        Assert.Empty(workspace.Session!.Media);
        File.WriteAllBytes(wav.path, SyntheticCreatorCorpus.CreateDeterministicWav(0.1));
        await Send("media.audio.add", wav, "media.write");
        await Send("media.audio.add", wav, success: false);

        object Bone(int[] interpolation) => new { objectId,
            keyframes = new[] { new { boneName = "root", frame = 9, translation = new[] { 1, 2, 3 }, interpolation } } };
        object Camera(int[]? interpolation) => new { lookAt = new[] { 0, 8, 0 }, angleRadians = new[] { 0, 0, 0 },
            distance = -30, fovDegrees = 38, registerKeyframe = true, frame = 11, interpolation };
        foreach (int bad in new[] { -1, 128 })
        {
            foreach (var response in new[] {
                await Send("motion.bone.set", Bone([bad, .. new int[63]]), success: false),
                await Send("camera.set", Camera([bad, .. new int[23]]), success: false) })
                Assert.Equal(CommandErrorCode.InvalidPayload, response.Error!.Code);
        }
        await Send("camera.set", Camera([]), success: false);
        await Send("motion.bone.set", Bone(new int[63]), success: false);
        int[] bone = [0, 127, .. Enumerable.Range(1, 62)];
        int[] camera = [0, 127, .. Enumerable.Range(1, 22)];
        await Send("motion.bone.set", Bone(bone));
        await Send("camera.set", Camera(camera));
        await Send("camera.set", Camera(null));

        foreach (string style in new[] { "star-rail", "wuthering-waves", "endfield", "example.custom" })
        {
            await Send("look.set", new { defaultStyleId = style,
                modelOverrides = new Dictionary<Guid, string> { [objectId] = style } }, "look.write");
            var result = await Send("look.get", new { }, "look.read");
            using var look = JsonDocument.Parse(result.ResultJson!);
            Assert.Equal(style, look.RootElement.GetProperty("defaultStyleId").GetString());
            Assert.Equal(style, look.RootElement.GetProperty("modelOverrides").GetProperty(objectId.ToString()).GetString());
        }
        await Send("look.set", new { defaultStyleId = "mmd",
            skyEnvironment = new { enabled = true, environmentId = new string('s', 257) }
        }, success: false);
        using var unchanged = JsonDocument.Parse((await Send("look.get", new { })).ResultJson!);
        Assert.Equal("example.custom", unchanged.RootElement.GetProperty("defaultStyleId").GetString());
        await Send("look.set", new {
            styleGlobalParameters = new { mmd = new { styleId = "mmd", modeId = "base", numberValues = new { gain = 1.25 } } },
            skyEnvironment = new { enabled = true, environmentId = "example.sky" },
            postProcessStack = new[] { new { effectId = "example.effect", enabled = true } }
        });
        var destination = new { path = Path.Combine(_tempDir, "scene.pma") };
        await Send("scene.save_as", destination, "scene.write", success: false);
        Assert.Equal(CommandErrorCode.RevisionConflict,
            (await Send("scene.save_as", destination, revision: 0, success: false)).Error!.Code);
        Assert.False(File.Exists(destination.path));
        await Send("scene.save_as", destination, "project.io");
        Assert.False(workspace.IsDirty);
        Assert.Equal(destination.path, workspace.ProjectPath);
        byte[] bytes = File.ReadAllBytes(destination.path);
        await Send("scene.save_as", destination, success: false);
        await Send("scene.save_as", new { destination.path, overwrite = true }, success: false);
        Assert.Equal(bytes, File.ReadAllBytes(destination.path));
        using (var loaded = PmaProjectStore.Load(destination.path, Path.Combine(_tempDir, "verify"),
            EditorProjectWorkspace.LoadModelAsset, new NoPhysicsProvider(), cancellationToken: Ct))
        {
            var content = loaded.Session.CaptureAuthoredContent();
            var keys = Assert.Single(content.Motions).Motion.BoneKeyframes;
            Assert.Contains(keys, k => k.Frame == 4);
            Assert.Equal(bone, keys.Single(k => k.Frame == 9).Interpolation.Select(v => (int)v));
            var cameras = content.SceneMotion!.Motion.CameraKeyframes;
            Assert.Contains(cameras, k => k.Frame == 7);
            Assert.Equal(camera, cameras.Single(k => k.Frame == 11).Interpolation.Select(v => (int)v));
            Assert.Equal(SceneMediaKind.Audio, Assert.Single(loaded.Session.Media).Kind);
        }
        await using var peer = new McpPeer(service);
        await peer.InitializeAsync();
        peer.Bridge.Session.UpdatePolicy(McpAuthorizationPolicy.FullControl);
        var before = state.Current;
        await peer.CallAsync("look.set", new { defaultStyleId = "mmd" }, Target("stale", new(before.DocumentId, 0)),
            McpErrorCode.RevisionConflict);
        var pending = await peer.CallAsync("scene.open", destination, Target("open", before), McpErrorCode.ConfirmationRequired);
        Assert.Equal(before, state.Current);
        string challengeId = pending.GetProperty("data").GetProperty("challengeId").GetString()!;
        var approval = peer.Bridge.Confirmations.Approve(challengeId, "editor");
        var meta = Target("open", before, new { challengeId, token = approval.PlaintextToken });
        await peer.CallAsync("scene.open", destination, meta);
        await peer.CallAsync("scene.open", destination, meta, McpErrorCode.ConfirmationAlreadyConsumed);
        var reopened = Content(await peer.CallAsync("look.get"));
        Assert.Equal("example.custom", reopened.GetProperty("defaultStyleId").GetString());
        Assert.Equal("example.custom", reopened.GetProperty("modelOverrides").GetProperty(objectId.ToString()).GetString());
        Assert.Equal("example.sky", reopened.GetProperty("skyEnvironment").GetProperty("environmentId").GetString());
        Assert.Equal("example.effect", reopened.GetProperty("postProcessStack")[0].GetProperty("effectId").GetString());
        Assert.Equal(1.25, reopened.GetProperty("styleGlobalParameters").GetProperty("mmd")
            .GetProperty("numberValues").GetProperty("gain").GetDouble());
    }
}
