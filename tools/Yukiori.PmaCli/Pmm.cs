// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Yukiori.Application;
using Yukiori.Formats;
using Yukiori.Formats.Pmx.Editing;

namespace Yukiori.PmaCli;

internal static class Pmm
{
    // PMA reloads material flags from the edited PMX, not the transient composition or the PMM metadata.
    private static PmxModel ActiveModel(PreparedPmmModel model)
    {
        const PmxDrawModeFlags shadow = PmxDrawModeFlags.CastSelfShadow | PmxDrawModeFlags.ReceiveSelfShadow;
        if (model.Source.SelfShadowEnabled) return model.Model;
        var changes = new List<PmxMaterialPropertyChange>();
        for (int index = 0; index < model.Model.Materials.Count; index++)
        {
            var mode = model.Model.Materials[index].DrawMode;
            if ((mode & shadow) != 0)
                changes.Add(new() { MaterialIndex = index, DrawMode = mode & ~shadow });
        }
        return changes.Count == 0 ? model.Model : new PmxMaterialEditPatch { MaterialChanges = changes }.Apply(model.Model);
    }

    public static Project Import(string path, string physics, string style, IReadOnlyDictionary<int, string> headers)
    {
        var backend = physics switch
        {
            "Bullet" => ProjectPhysicsBackend.Bullet,
            "Bepu" => ProjectPhysicsBackend.Bepu,
            "BepuMmd" => ProjectPhysicsBackend.BepuMmd,
            _ => throw new ArgumentException("Select Bullet, Bepu or BepuMmd.")
        };
        var plan = PmmProjectReader.Prepare(path);
        if (!plan.CanCommit) throw new InvalidDataException("Unresolved PMM models: " +
            string.Join(", ", plan.UnresolvedAssets.Select(a => $"{a.ModelIndex}: {a.Resolution.Status} {a.Error}")));
        var doc = plan.Document;
        if (doc.Version != 2) throw new NotSupportedException("Save PMM 0001 as PMM 0002 before importing.");
        if (doc.Models.Count == 0) throw new InvalidDataException("PMM requires at least one model.");
        if (plan.OrdinaryAccessoryCount != 0) throw new NotSupportedException("Ordinary PMM accessories cannot be converted.");
        if (plan.HasBackgroundTransform) throw new NotSupportedException("PMM background image/video offsets or scaling cannot be converted.");
        if (headers.Keys.Except(plan.Models.Select(m => (int)m.Source.Index)).Any())
            throw new ArgumentException("Unknown PMM model index in --model-header.");
        plan = plan.ConfirmRoles(plan.ModelRoleSelections.ToDictionary(row => row.ModelIndex,
            row => row.Purpose ?? new ModelPurpose(ModelRole.Unspecified)));
        _ = new PmmSceneTracks(doc).SavedCamera.CreateCamera().ViewProjection(1, 1);
        var layout = new SceneCompositionEditor();
        var lighting = new SceneLightingEditor();
        var actors = new List<SceneActorMotion>();
        var sources = new List<ScenePmmActorSource>();
        foreach (var model in plan.Models.OrderBy(m => m.Source.DrawOrderIndex))
        {
            var active = ActiveModel(model);
            var item = layout.Add(model.ResolveDisplayName(), model.Path, model.Purpose.Role, Models.Rest(active));
            lighting.SetModelRole(item.Key, model.Purpose.Role, model.Purpose.EnvironmentIndoor, model.Purpose.PhysicalStage);
            SceneMotionAsset asset;
            try
            {
                asset = SceneMotionAsset.FromActorMotion(active, model.Motion, "actor.vmd",
                    new() { AnsiCodePage = doc.AnsiCodePage, ModelNameOverride = headers.GetValueOrDefault(model.Source.Index) });
            }
            catch (ArgumentException error) when (error.ParamName == "header.modelName")
            {
                throw new InvalidDataException($"Specify --model-header {model.Source.Index}=NAME with a VMD header of at most 20 bytes in CP{doc.AnsiCodePage}.", error);
            }
            actors.Add(new(item.Id, active, asset.Motion, PhysicsEnabled: plan.EffectivePhysics.Enabled, Asset: asset));
            sources.Add(new(item.Id, model.Source.Index, active));
        }
        var controls = ScenePmmControlState.Create(doc, sources);
        var settings = PmmProjectImport.SettingsFromPmm(plan);
        settings = settings with { Physics = settings.Physics with { Backend = backend } };
        var scene = SceneMotionAsset.FromMotion(PmmProjectImport.SceneMotionFromPmm(doc), "pmm-scene.vmd",
            new() { AnsiCodePage = 932 });
        var media = new List<SceneMediaTrack>();
        var resolver = new PmmAssetPathResolver(path);
        void Add(PmmString reference, SceneMediaKind kind, bool enabled)
        {
            if (string.IsNullOrWhiteSpace(reference.Value)) return;
            var asset = resolver.Resolve(reference);
            if (asset.Status != PmmAssetResolutionStatus.Resolved)
                throw new InvalidDataException($"PMM {kind}: {asset.Status}");
            var frozen = PmmMediaImport.LoadIfSupported(kind, asset.Path!, default)
                ?? throw new InvalidDataException($"Unsupported PMM {kind}.");
            media.Add(new(Guid.NewGuid(), kind, frozen, 0, enabled));
        }
        Add(doc.Settings.AudioPath, SceneMediaKind.Audio, doc.Settings.AudioEnabled);
        Add(doc.Settings.VideoPath, SceneMediaKind.Video, doc.Settings.VideoEnabledRaw != 0);
        Add(doc.Settings.ImagePath, SceneMediaKind.BackgroundImage, doc.Settings.ImageEnabled);
        return Project.Create(layout, lighting, actors, settings, scene, media, plan.CurrentFrame, style,
            controls: controls, diagnostics: plan.Diagnostics);
    }
}
