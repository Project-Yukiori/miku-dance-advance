// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Mda.App;
using Mda.App.Commands;
using Xunit;
using Yukiori.Application.Commands;
using Yukiori.Application.Mcp;
using Yukiori.ViewOutput;

namespace Mda.Integration.Tests.Commands;

public sealed partial class HostCommandIpcEndToEndTests
{
    [Fact]
    public async Task PreviewFrames_UsesSeparateScopeAndPublishesOnce()
    {
        var frames = new CpuFrames();
        using var workspace = CreateExportWorkspace(frames);
        var history = (workspace.TopUndoEntryId, workspace.TopRedoEntryId, workspace.IsDirty, workspace.Session!.CurrentFrame);
        await using var listener = new InMemoryCommandTransportListener();
        await using var service = HostCommandIpcService.CreateForWorkspace(workspace, listener,
            new HostCommandIpcServiceOptions { PreviewOutputRoot = _tempDir });
        await service.StartAsync(Ct);
        await using var peer = new McpPeer(service);
        await peer.InitializeAsync();
        var before = service.Coordinator.RevisionState.Current;
        var payload = new { frames = new[] { 2, 0, 2 }, width = 8, height = 4, physicsMode = "off", preRollFrames = 0, destination = "sample" };
        const string command = "export.preview_frames", key = "test-preview";
        peer.Bridge.Session.UpdatePolicy(McpAuthorizationPolicy.CreateCustom(CommandScopeSet.Of(CommandScopes.ExportRun)));
        await peer.CallAsync(command, payload, Target(key, before), McpErrorCode.Unauthorized);
        peer.Bridge.Session.UpdatePolicy(McpAuthorizationPolicy.CreateCustom(CommandScopeSet.Of(CommandScopes.ExportPreview)));
        await peer.CallAsync("export.run", error: McpErrorCode.Unauthorized);
        var challenge = await peer.CallAsync(command, payload, Target(key, before), McpErrorCode.ConfirmationRequired);
        Assert.Equal(0, frames.Captures);
        var approval = ApproveExport(peer, challenge.GetProperty("data").GetProperty("challengeId").GetString()!, key, before);
        await peer.CallAsync(command, payload, approval);
        await peer.CallAsync(command, payload, approval, McpErrorCode.ConfirmationAlreadyConsumed);
        Assert.Equal(2, frames.Captures);
        var dir = Path.Combine(_tempDir, "preview-sample");
        Assert.Equal(["frame-00000000.png", "frame-00000002.png"], Directory.GetFiles(dir).Select(path => Path.GetFileName(path)!).Order().ToArray());
        Assert.Equal(before, service.Coordinator.RevisionState.Current);
        Assert.Equal(history, (workspace.TopUndoEntryId, workspace.TopRedoEntryId, workspace.IsDirty, workspace.Session.CurrentFrame));
    }

    [Fact]
    public async Task PreviewFrames_RejectsInvalidBatchBeforeRendering()
    {
        var valid = new PreviewFramesRequest([0, 15, 30], 640, 360, "off", 0, "sample");
        PreviewFramesRequest[] invalid = [
            valid with { Frames = [] }, valid with { Frames = new uint[65] }, valid with { Frames = [0, 31] },
            valid with { Width = 1921 }, valid with { Height = 0 }, valid with { PhysicsMode = "other" },
            valid with { PreRollFrames = 1 }, valid with { PhysicsMode = "preroll", PreRollFrames = 301 },
            valid with { Destination = "../outside" }, valid with { Destination = Path.GetFullPath(_tempDir) },
            valid with { Frames = Enumerable.Range(0, 30).Select(i => (uint)i).ToArray(), Width = 1920, Height = 1920 }
        ];
        foreach (var sample in invalid)
            await Assert.ThrowsAsync<CommandRejectedException>(() => PreviewFrames.RunAsync(
                sample, _tempDir, 30, Vector4.One, (_, _) => throw new InvalidOperationException(), Ct));
        Assert.False(Directory.Exists(Path.Combine(_tempDir, "preview-sample")));
    }

    [Fact]
    public async Task PreviewFrames_RejectsExistingOutputAndRetainsConcurrentDestination()
    {
        var sample = new PreviewFramesRequest([0], 8, 4, "off", 0, "race");
        string target = Path.Combine(_tempDir, "preview-race");
        string marker = Path.Combine(target, "keep.txt");
        async Task<ExportResult> Capture(OutputSettingsDraft draft, CancellationToken token)
        {
            Assert.False(draft.PreviewPhysicsEnabled);
            Directory.CreateDirectory(target);
            File.WriteAllText(marker, "original");
            await WritePreviewSampleAsync(draft, token);
            return new ExportResult(1, 0, "fake");
        }
        await Assert.ThrowsAnyAsync<IOException>(() => PreviewFrames.RunAsync(sample, _tempDir, 0, Vector4.Zero, Capture, Ct));
        await Assert.ThrowsAsync<CommandRejectedException>(() => PreviewFrames.RunAsync(sample, _tempDir, 0,
            Vector4.Zero, (_, _) => throw new InvalidOperationException(), Ct));
        Assert.Equal("original", File.ReadAllText(marker));
        Assert.Empty(Directory.GetDirectories(_tempDir, ".preview-*"));
    }

    private sealed class SoftwareFrames : CpuFrames, IViewRendererDeviceInfoProvider
    {
        public ViewRendererDeviceInfo DeviceInfo => new("d3d12-warp", "Software", 0, true);
    }

    [Fact]
    public async Task PreviewFrames_RejectsSoftwareFallbackBeforeCapture()
    {
        var frames = new SoftwareFrames();
        using var workspace = CreateExportWorkspace(frames);
        var sample = new PreviewFramesRequest([0], 8, 4, "off", 0, "software");
        var error = await Assert.ThrowsAnyAsync<Exception>(() => PreviewFrames.RunAsync(sample, _tempDir,
            2, Vector4.One, (draft, ct) => EditorExportService.ExportAsync(workspace, draft, null, null, token: ct), Ct));
        Assert.IsType<NotSupportedException>(error.GetBaseException());
        Assert.Contains("hardware D3D12", error.GetBaseException().Message);
        Assert.Equal(0, frames.Captures);
        Assert.False(Directory.Exists(Path.Combine(_tempDir, "preview-software")));
    }

    [Fact]
    public async Task PreviewFrames_UnavailableHardwareStopsBeforePublication()
    {
        var sample = new PreviewFramesRequest([0], 8, 4, "off", 0, "missing");
        var unavailable = new NotSupportedException("D3D12 hardware unavailable");
        var error = await Assert.ThrowsAsync<NotSupportedException>(() => PreviewFrames.RunAsync(sample,
            _tempDir, 0, Vector4.Zero, (_, _) => throw unavailable, Ct));
        Assert.Same(unavailable, error);
        Assert.False(Directory.Exists(Path.Combine(_tempDir, "preview-missing")));
        Assert.Empty(Directory.GetDirectories(_tempDir, ".preview-*"));
    }

    [Fact]
    public async Task PreviewFrames_PreRollIsBoundedByFrameAndCancellationDiscardsStaging()
    {
        var sample = new PreviewFramesRequest([30, 0, 15, 30], 640, 360, "preroll", 20, "check");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        List<(uint, uint)> seen = [];
        async Task<ExportResult> Capture(OutputSettingsDraft draft, CancellationToken token)
        {
            Assert.True(draft.PreviewPhysicsEnabled);
            Assert.False(draft.AllowPngOverwrite);
            Assert.Equal(1, draft.BackgroundColor.W);
            var plan = draft.Request.Plan;
            seen.Add((plan.StartFrame, plan.PhysicsPreRollFrames));
            await WritePreviewSampleAsync(draft, token);
            if (seen.Count == 3) cancel.Cancel();
            return new ExportResult(1, 0, "fake");
        }
        var prior = Directory.GetFileSystemEntries(_tempDir).Order().ToArray();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            PreviewFrames.RunAsync(sample, _tempDir, 30, Vector4.Zero, Capture, cancel.Token));
        Assert.Equal([(0u, 0u), (15u, 15u), (30u, 20u)], seen);
        Assert.Equal(prior, Directory.GetFileSystemEntries(_tempDir).Order().ToArray());
    }

    private static async Task WritePreviewSampleAsync(OutputSettingsDraft draft, CancellationToken token)
    {
        var plan = draft.Request.Plan;
        await using var sink = new Yukiori.ViewOutput.Images.PngFrameSink(draft.Destination)
        { AllowOverwrite = draft.AllowPngOverwrite, Receipt = draft.PreviewReceipt };
        using var pixels = new FrameBufferLease(plan.Width, plan.Height, plan.Width * 4,
            new byte[plan.Width * plan.Height * 4]);
        await sink.BeginAsync(draft.Request, token);
        await sink.WriteAsync(plan.GetSample(0), pixels, token);
        await sink.CompleteAsync(token);
    }

    private sealed class FailingReleaseFrames(int failAt) : CpuFrames, IAsyncDisposable
    {
        private int releases;
        ValueTask IAsyncDisposable.DisposeAsync() => ++releases == failAt
            ? ValueTask.FromException(new IOException("Renderer release failed."))
            : ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task PreviewFrames_ReleaseFailureAfterPngMoveRemovesOwnedFrames(int failAt)
    {
        var frames = new FailingReleaseFrames(failAt);
        using var workspace = CreateExportWorkspace(frames);
        var request = new PreviewFramesRequest([0, 1], 8, 4, "off", 0, "late");
        var error = await Assert.ThrowsAsync<IOException>(() => PreviewFrames.RunAsync(request, _tempDir,
            2, Vector4.One, (draft, ct) => EditorExportService.ExportAsync(workspace, draft, null, null, token: ct), Ct));
        Assert.Equal("Renderer release failed.", error.Message);
        Assert.Equal(failAt, frames.Captures);
        Assert.False(Directory.Exists(Path.Combine(_tempDir, "preview-late")));
        Assert.Empty(Directory.GetDirectories(_tempDir, ".preview-*"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreviewFrames_PreserveUnownedPngDuringFailure(bool replaceFirst)
    {
        var frames = new FailingReleaseFrames(2);
        using var workspace = CreateExportWorkspace(frames);
        string? foreign = null;
        frames.BeforeCapture = count =>
        {
            if (count != 2) return;
            string staging = Assert.Single(Directory.GetDirectories(_tempDir, ".preview-*"));
            foreign = Path.Combine(staging, replaceFirst ? "frame-00000000.png" : "frame-00000001.png");
            if (replaceFirst) File.Move(foreign, Path.Combine(_tempDir, "first.png"));
            File.WriteAllText(foreign, "keep");
        };
        var request = new PreviewFramesRequest([0, 1], 8, 4, "off", 0, "conflict");
        await Assert.ThrowsAsync<AggregateException>(() => PreviewFrames.RunAsync(request, _tempDir,
            2, Vector4.One, (draft, ct) => EditorExportService.ExportAsync(workspace, draft, null, null, token: ct), Ct));
        Assert.False(Directory.Exists(Path.Combine(_tempDir, "preview-conflict")));
        Assert.NotNull(foreign);
        Assert.Equal("keep", File.ReadAllText(foreign));
        Assert.Equal(foreign, Assert.Single(Directory.GetFiles(Path.GetDirectoryName(foreign)!)));
    }

    [Fact]
    public async Task PreviewFrames_RejectsReplacedFirstFrameBeforeDirectoryPublication()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires Windows file IDs.");
        var frames = new CpuFrames();
        using var workspace = CreateExportWorkspace(frames);
        string? first = null;
        string original = Path.Combine(_tempDir, "original.png");
        frames.BeforeCapture = count =>
        {
            if (count != 2) return;
            first = Path.Combine(Assert.Single(Directory.GetDirectories(_tempDir, ".preview-*")), "frame-00000000.png");
            File.Move(first, original);
            File.Copy(original, first);
        };
        var request = new PreviewFramesRequest([0, 1], 8, 4, "off", 0, "replaced");
        await Assert.ThrowsAsync<AggregateException>(() => PreviewFrames.RunAsync(request, _tempDir,
            2, Vector4.One, (draft, ct) => EditorExportService.ExportAsync(workspace, draft, null, null, token: ct), Ct));
        Assert.False(Directory.Exists(Path.Combine(_tempDir, "preview-replaced")));
        Assert.NotNull(first);
        Assert.Equal(File.ReadAllBytes(original), File.ReadAllBytes(first));
        Assert.Equal(first, Assert.Single(Directory.GetFiles(Path.GetDirectoryName(first)!)));
    }
}
