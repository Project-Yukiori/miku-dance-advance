// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Yukiori.Application;
using Yukiori.Formats;

namespace Yukiori.PmaCli;

internal static class Pmm
{
    public static Project Import(string path, string physics, string style)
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
        plan = plan.ConfirmRoles(plan.ModelRoleSelections.ToDictionary(row => row.ModelIndex,
            row => row.Purpose ?? new ModelPurpose(ModelRole.Unspecified)));
        _ = new PmmSceneTracks(doc).SavedCamera.CreateCamera().ViewProjection(1, 1);
        var layout = new SceneCompositionEditor();
        var lighting = new SceneLightingEditor();
        var actors = new List<SceneActorMotion>();
        var sources = new List<ScenePmmActorSource>();
        foreach (var model in plan.Models.OrderBy(m => m.Source.DrawOrderIndex))
        {
            var name = PmmNameResolver.ResolveDisplay(model.Source.Name, [model.Model.Name, model.Model.EnglishName]);
            var item = layout.Add(name.BoundName ?? model.Source.Name.Value, model.Path,
                model.Purpose.Role, Models.Rest(model.Model));
            lighting.SetModelRole(item.Key, model.Purpose.Role, model.Purpose.EnvironmentIndoor, model.Purpose.PhysicalStage);
            var asset = SceneMotionAsset.FromActorMotion(model.Model, model.Motion, "actor.vmd",
                new() { AnsiCodePage = doc.AnsiCodePage });
            actors.Add(new(item.Id, model.Model, asset.Motion, PhysicsEnabled: plan.EffectivePhysics.Enabled, Asset: asset));
            sources.Add(new(item.Id, model.Source.Index, model.Model));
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
