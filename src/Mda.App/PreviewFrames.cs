// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Mda.App.Commands;
using Yukiori.Application;
using Yukiori.Application.AssetCatalog;
using Yukiori.ViewOutput;

namespace Mda.App;

internal sealed record PreviewFramesRequest(
    uint[] Frames, int Width, int Height, string PhysicsMode, uint PreRollFrames, string Destination);

internal static class PreviewFrames
{
    internal const int MaximumFrames = 64;
    private const int MaximumEdge = 1920;
    private const long MaximumPixels = 64L * 1024 * 1024;
    private const uint MaximumPreRoll = 300;

    public static int RunCommandLine(string[] args)
    {
        using var stop = new CancellationTokenSource();
        void Cancel(object? sender, ConsoleCancelEventArgs e) { e.Cancel = true; stop.Cancel(); }
        Console.CancelKeyPress += Cancel;
        try
        {
            if (args.Length != 4 || !Path.GetExtension(args[1]).Equals(".pma", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Usage: --preview-frames project.pma existing-output-root request-json");
            var payload = HostCommandJson.Deserialize<PreviewFramesRequest>(args[3]);
            using var workspace = new EditorProjectWorkspace();
            workspace.Open(args[1], stop.Token);
            var project = workspace.Session ?? throw new InvalidDataException("Missing project.");
            var receipt = RunAsync(payload, Path.GetFullPath(args[2]), project.DurationFrames, project.Settings.Background,
                (draft, ct) => EditorExportService.ExportAsync(workspace, draft, null, null, token: ct),
                stop.Token).GetAwaiter().GetResult();
            Console.WriteLine(HostCommandJson.Serialize(receipt));
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            if (error.GetBaseException() != error) Console.Error.WriteLine(error.GetBaseException().Message);
            return stop.IsCancellationRequested ? 130 : 1;
        }
        finally { Console.CancelKeyPress -= Cancel; }
    }

    internal static async Task<object> RunAsync(PreviewFramesRequest request, string root, uint duration,
        Vector4 background, Func<OutputSettingsDraft, CancellationToken, Task<ExportResult>> render, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (request.Frames is not { Length: > 0 and <= MaximumFrames } ||
            request.Frames.Any(frame => frame > duration))
            throw HostCommandJson.RejectInvalidPayload("Supply 1 to 64 frames within the project duration.");
        uint[] frames = request.Frames.Distinct().Order().ToArray();
        if (request.Width is < 1 or > MaximumEdge || request.Height is < 1 or > MaximumEdge ||
            (long)request.Width * request.Height * frames.Length > MaximumPixels)
            throw HostCommandJson.RejectInvalidPayload("Preview exceeds the edge or total pixel budget.");
        bool off = request.PhysicsMode == "off";
        if (off ? request.PreRollFrames != 0 : request.PhysicsMode != "preroll" || request.PreRollFrames is 0 or > MaximumPreRoll)
            throw HostCommandJson.RejectInvalidPayload("Use off with zero pre-roll or preroll with 1 to 300 frames.");
        if (request.Destination is not { Length: > 0 and <= 64 } ||
            request.Destination.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_'))
            throw HostCommandJson.RejectInvalidPayload("Destination must be a simple preview name.");
        if (!Path.IsPathFullyQualified(root) || !Directory.Exists(root))
            throw HostCommandJson.RejectInvalidPayload("An existing absolute preview root is required.");
        root = Path.GetFullPath(root);
        AssetCatalogFileSystem.EnsureNoReparsePoints(root);
        string name = "preview-" + request.Destination;
        string target = Path.Combine(root, name);
        if (Path.Exists(target)) throw HostCommandJson.RejectInvalidPayload("Preview destination already exists.");

        string staging = Path.Combine(root, $".preview-{Guid.NewGuid():N}");
        // Each source frame is a separate single-image export. Gaps never advance the simulation.
        var rate = new OfflineFrameRate(30, 1);
        var preset = new ViewOutputPresetDefinition("preview.frames", "Frame preview",
            new ViewRenderRequest(request.Width, request.Height), new ViewExportPreset(request.Width, request.Height, rate));
        background.W = 1;
        var drafts = frames.Select(frame =>
        {
            var plan = new OfflineFramePlan(request.Width, request.Height, rate, frame, frame, Math.Min(frame, request.PreRollFrames));
            var draft = new OutputSettingsDraft(preset, new ExportRequest(plan), OutputMediaKind.PngImage,
                Path.Combine(staging, $"frame-{frame:D8}.png"), false, background, null)
                { AllowPngOverwrite = false, PreviewReceipt = new(), PreviewPhysicsEnabled = !off };
            draft.Validate();
            return draft;
        }).ToArray();

        // Only the final rename publishes the sequence. No partial output is visible at the requested name.
        Directory.CreateDirectory(staging);
        try
        {
            long ticks = 0;
            foreach (var draft in drafts)
            {
                token.ThrowIfCancellationRequested();
                AssetCatalogFileSystem.EnsureNoReparsePoints(staging);
                var result = await render(draft, token).ConfigureAwait(false);
                if (result.CompletedFrames != 1 || !File.Exists(draft.Destination))
                    throw new InvalidDataException("Expected one exported PNG per preview sample.");
                ticks += result.SimulationTicks;
            }
            var receipt = new
            {
                destination = name, frames, physicsMode = request.PhysicsMode,
                preRollFrames = drafts.Select(d => d.Request.Plan.PhysicsPreRollFrames).ToArray(),
                simulationTicks = ticks, outputPublished = true
            };
            AssetCatalogFileSystem.EnsureNoReparsePoints(staging);
            token.ThrowIfCancellationRequested();
            if (Directory.EnumerateFileSystemEntries(staging).Take(drafts.Length + 1).Count() != drafts.Length)
                throw new IOException("Unexpected preview staging contents.");
            foreach (var draft in drafts) draft.PreviewReceipt!.Verify();
            token.ThrowIfCancellationRequested();
            Directory.Move(staging, target);
            return receipt;
        }
        catch (Exception failure)
        {
            List<Exception> errors = [failure];
            try
            {
                AssetCatalogFileSystem.EnsureNoReparsePoints(staging);
                // Publication precedes renderer disposal. A failed call can still own its PNG.
                foreach (var draft in drafts)
                {
                    try { draft.PreviewReceipt!.Discard(); }
                    catch (Exception cleanup) { errors.Add(cleanup); }
                }
                Directory.Delete(staging);
            }
            catch (Exception cleanup) { errors.Add(cleanup); }
            if (errors.Count > 1)
                throw new AggregateException("Preview failed and staging could not be fully removed.", errors);
            throw;
        }
    }
}
