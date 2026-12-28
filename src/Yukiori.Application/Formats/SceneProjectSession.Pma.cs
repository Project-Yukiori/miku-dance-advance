// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Yukiori.Formats;
using Yukiori.Physics;

namespace Yukiori.Application;

/// <summary>Shared only by successive scenes of one open document. The loaded package
/// remains the owner of extracted resources until the document closes.</summary>
public sealed class PmaDocumentContext
{
    internal PmaRetainedState? Retained { get; set; }
    internal Guid? ProjectId { get; set; }
    internal PmaSaveTargets Targets { get; } = new();
}

public sealed partial class SceneProjectSession
{
    /// <summary>Reuse across empty-scene transitions, never across documents.</summary>
    public PmaDocumentContext PackageContext { get; init => field = value ?? throw new ArgumentNullException(nameof(value)); } = new();
    internal PmaRetainedState? PmaRetention => PackageContext.Retained;
    internal SceneAnimationSession.SaveSnapshot PmaSnapshot() { RequireIdle(); return animation.CaptureSaveSnapshot(); }
    internal PmmDocument PmaExportRaw(PmmSessionExportOptions? options) { RequireIdle(); return PmmSessionExporter.Export(animation, ProjectPmmOutput(options)); }
    private PmmSessionExportOptions ProjectPmmOutput(PmmSessionExportOptions? options)
    {
        options ??= new();
        return new() { Template = options.Template, TemplateModelIndices = options.TemplateModelIndices,
            StaticModels = options.StaticModels, AnsiCodePage = options.AnsiCodePage,
            OutputWidth = content.Settings.Width, OutputHeight = content.Settings.Height,
            PreferredFps = (float)((double)content.Settings.FpsNumerator / content.Settings.FpsDenominator), OverrideTemplateOutput = true,
            BlackBackgroundEnabled = content.Settings.Background == new System.Numerics.Vector4(0, 0, 0, 1) };
    }
    private void RequirePmmCompatibility(PmmSessionExportOptions? options)
    {
        var report = PmaPmmCompatibility.Inspect(this, options);
        if (!report.CanExport) throw new PmaPmmExportException(report);
    }

    internal PmaProjectInputs CapturePmaSaveInputs(PmaAccessoryPersistenceCapture? accessoryPersistence = null)
    {
        RequireIdle();
        if (accessoryPersistence is null) RequireAccessoryPersistenceSupport();
        else accessoryPersistence.ValidateLive(content.Accessories);
        // All containers below are private copies over the existing immutable authored assets.
        // Capturing does not complete preview leaves, seek, step or construct another session.
        return new(Clone(content.Composition), Clone(content.Lighting), animation.CaptureSaveSnapshot(),
            content.Settings, content.Media.ToArray(), content.RenderingStyles, PmaRetention, PackageContext.ProjectId,
            content.Accessories.ToArray());
    }

    internal sealed record SkippedTexture(int Model, int? Slot, string Reason);

    internal static (int Schema, PmaModelVersion[] Models, List<SkippedTexture>? Skipped) StagePma(string stage, PmaProjectInputs input, PmaSaveOptions options, CancellationToken token)
    {
        var ids = input.Composition.Objects.Select(o => o.Id).ToHashSet();
        if (options.ModelOverrides.Keys.Any(id => !ids.Contains(id))) throw new ArgumentException("PMX override refers to an unknown actor.");
        string path = Path.Combine(stage, "project.mmdscene");
        // The legacy section deliberately has no rendering-style fields; the PMA manifest owns that versioned extension.
        // Both original and edited model spools belong to this configured, private PMA
        // stage. Do not create a second implicit cache at the system drive root.
        var limits = PortableModelAssets.Limits.FromPma(options.ValidationOptions) with { TemporaryDirectory = stage };
        bool leaveMissing = options.LeaveMissingModelDependenciesEmpty;

        // After reopening, the disk source is the last edit. Only a new actor or a
        // source shared with a retained original needs a second, unedited capture.
        var retained = input.Retained?.Models.ToDictionary(m => m.ObjectId) ?? [];
        var originalPaths = retained.Values.Select(m => m.OriginalModelPath).ToHashSet(StringComparer.Ordinal);
        var candidates = input.Composition.Objects.Where(item => !retained.TryGetValue(item.Id, out var previous)
            || originalPaths.Contains(previous.EditedModelPath)).ToArray();
        using var originals = PortableModelAssets.Prepare(candidates, token, limits: limits, leaveMissingDependenciesEmpty: leaveMissing);
        var reloaded = PmaProjectStore.ReloadedOriginals(input.Retained, originals.Paths, token, leaveMissing);
        // Stage originals before enumerating edits. Unchanged retained originals
        // remain available through the validated input inventory.
        var needed = originals.Paths.Where(pair => !retained.ContainsKey(pair.Key)).Select(pair => pair.Value)
            .Concat(reloaded.Values).Select(PortableModelAssets.BundleHash).OfType<string>().ToHashSet(StringComparer.Ordinal);
        originals.Publish(stage, token, needed);

        var overrides = input.Animation.Motions.ToDictionary(m => m.ObjectId, m => m.Model);
        foreach (var pair in options.ModelOverrides) overrides[pair.Key] = pair.Value ?? throw new ArgumentException("PMX override cannot be null.");
        using var edited = PortableModelAssets.Prepare(input.Composition.Objects, token, overrides, limits, leaveMissing);
        int schema = SceneAnimationProjectStore.SaveSnapshot(path, input.Composition, input.Lighting, input.Animation,
            input.Settings, input.Media, new(), token, edited);

        var models = new List<PmaModelVersion>();
        foreach (var item in input.Composition.Objects)
        {
            token.ThrowIfCancellationRequested();
            if (retained.TryGetValue(item.Id, out var previous))
                models.Add(previous with
                {
                    OriginalModelPath = reloaded.GetValueOrDefault(previous.OriginalModelPath, previous.OriginalModelPath),
                    EditedModelPath = edited.Paths[item.Id]
                });
            else
            {
                string original = "sources/" + item.Id.ToString("N") + Path.GetExtension(item.SourcePath).ToLowerInvariant();
                PmaProjectStore.CopyFile(item.SourcePath, Path.Combine(stage, original), token, limits.FileBytes);
                models.Add(new(item.Id, original, originals.Paths[item.Id], edited.Paths[item.Id]));
            }
        }
        List<SkippedTexture>? skipped = null;
        if (options.ReportSkippedTextures && (originals.SkippedTextures.Count != 0 || edited.SkippedTextures.Count != 0))
        {
            skipped = [];
            var byModel = originals.SkippedTextures.Concat(edited.SkippedTextures)
                .Distinct().ToLookup(row => row.Key.Model, ModelTexturePath.PathComparison == StringComparison.Ordinal
                    ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < input.Composition.Objects.Count; i++)
            {
                var item = input.Composition.Objects[i];
                var slots = overrides.TryGetValue(item.Id, out var model)
                    ? model.Textures.Select((reference, index) => (reference, index)).ToLookup(s => s.reference, s => s.index)
                    : null;
                foreach (var row in byModel[Path.GetFullPath(item.SourcePath)])
                {
                    var indices = slots?[row.Key.Reference];
                    if (indices is null || !indices.Any()) skipped.Add(new(i, null, row.Value));
                    else foreach (int slot in indices) skipped.Add(new(i, slot, row.Value));
                }
            }
        }
        return (schema, models.ToArray(), skipped);
    }

    internal static SceneProjectSession LoadPma(string path, Func<string, CancellationToken, SceneAnimationModelAsset> loadModel,
        IProjectPhysicsBackendProvider physics, PortableModelAssets.Verification verification, CancellationToken token,
        PmaAccessoryPersistenceCapture? accessoryPersistence = null)
    {
        ArgumentNullException.ThrowIfNull(physics);
        var provider = new ProjectPhysicsProvider(physics);
        var prepared = SceneAnimationProjectStore.LoadPma(path, loadModel, provider, verification, token, accessoryPersistence);
        try { return new(prepared, provider, token); }
        catch (Exception error) { PhysicsCleanup.DisposeAfterFailure(prepared, error); throw; }
    }
}
