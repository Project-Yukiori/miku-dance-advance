// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Text.Json;
using Yukiori.Application;
using Yukiori.Core;
using Yukiori.Formats;
using Yukiori.Physics.Runtime;

namespace Yukiori.PmaCli;

internal sealed record Recipe(int Version, Actor[] Models, string? SceneMotion = null,
    string Style = "mmd", ProjectSettings? Settings = null, double InitialFrame = 0,
    Parent[]? OutsideParents = null, Light[]? Lights = null, SceneLightGroup[]? Groups = null,
    string? Audio = null, long AudioOffsetTicks = 0, PmaSkyEnvironmentDocument? Sky = null,
    PmaPostProcessStackDocument? PostProcess = null, PmaStyleGlobalParametersDocument? StyleParameters = null)
{
    public static Project Build(string path)
    {
        using var input = File.OpenRead(path);
        if (input.Length > 8 * 1024 * 1024) throw new InvalidDataException("Recipe exceeds 8 MiB.");
        var r = JsonSerializer.Deserialize<Recipe>(input, Program.Json);
        if (r is not { Version: 1, Models.Length: > 0 }) throw new InvalidDataException("Expected version 1 and models.");
        string directory = Path.GetDirectoryName(path)!;
        string Full(string file) => Path.GetFullPath(file, directory);
        var layout = new SceneCompositionEditor();
        var lighting = new SceneLightingEditor();
        var motions = new List<SceneActorMotion>();
        var ids = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var a in r.Models)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(a.Id);
            string file = Full(a.Path);
            var model = PmaCli.Models.Load(file, default);
            var item = layout.Add(a.Id, file, a.Role, model.Source);
            ids.Add(a.Id, item.Id);
            layout.SetTransform(item.Id, Vector(a.Position), Rotation(a.Rotation), a.Scale);
            lighting.SetModelRole(item.Key, a.Role, a.EnvironmentIndoor, a.PhysicalStage);
            var asset = a.Motion is null
                ? SceneMotionAsset.FromMotion(new())
                : SceneMotionAsset.Load(Full(a.Motion),
                    options: PmxCharacterLoader.CreateVmdReadOptions(model.Model, a.AnsiCodePage));
            motions.Add(new(item.Id, model.Model, asset.Motion,
                PhysicsEnabled: a.PhysicsEnabled, Asset: asset));
        }
        foreach (var group in r.Groups ?? []) lighting.AddGroup(group);
        foreach (var l in r.Lights ?? [])
            lighting.Add(new(l.Id ?? Guid.NewGuid(), l.Name, l.Kind, Vector(l.Position), Rotation(l.Rotation),
                l.Color is null ? Vector3.One : Vector(l.Color), l.Intensity, l.Range, l.InnerConeRadians,
                l.OuterConeRadians, l.Enabled, l.CastShadows, l.GroupId));
        var parents = (r.OutsideParents ?? []).Select(p => new SceneOutsideParentBinding(ids[p.Model], p.BoneIndex,
            ids[p.ParentModel], p.ParentBoneIndex, Matrix4x4.CreateFromQuaternion(Rotation(p.Rotation)) *
                Matrix4x4.CreateTranslation(Vector(p.Position)))).ToArray();
        var media = new List<SceneMediaTrack>();
        if (r.Audio is not null) media.Add(new(Guid.NewGuid(), SceneMediaKind.Audio,
            SceneMediaAsset.Load(Full(r.Audio)), r.AudioOffsetTicks, true));
        var scene = r.SceneMotion is null ? null : SceneMotionAsset.Load(Full(r.SceneMotion));
        var extensions = new Dictionary<string, JsonElement>();
        void Add(string name, JsonElement? value)
        {
            if (value is { } payload) extensions.Add(name, payload);
        }
        Add(PmaProjectStore.SkyEnvironmentExtensionName, PmaPluginExtensionCodecs.EncodeSkyEnvironment(r.Sky));
        Add(PmaProjectStore.PostProcessStackExtensionName, PmaPluginExtensionCodecs.EncodePostProcessStack(r.PostProcess));
        Add(PmaProjectStore.StyleGlobalParametersExtensionName, PmaPluginExtensionCodecs.EncodeStyleGlobalParameters(r.StyleParameters));
        return Project.Create(layout, lighting, motions, r.Settings ?? new(), scene, media, r.InitialFrame,
            r.Style, parents, overrides: r.Models.Where(a => a.Style != null).ToDictionary(a => ids[a.Id], a => a.Style!),
            extensions: extensions);
    }

    private static Vector3 Vector(float[]? v) => v switch
    {
        null => Vector3.Zero,
        [var x, var y, var z] => new(x, y, z),
        _ => throw new InvalidDataException("Expected [x,y,z].")
    };

    private static Quaternion Rotation(float[]? q) => q switch
    {
        null => Quaternion.Identity,
        [var x, var y, var z, var w] => new(x, y, z, w),
        _ => throw new InvalidDataException("Expected quaternion [x,y,z,w].")
    };
}

internal sealed record Actor(string Id, string Path, ModelRole Role, bool? EnvironmentIndoor = null,
    bool PhysicalStage = false, float[]? Position = null, float[]? Rotation = null, float Scale = 1,
    string? Motion = null, int AnsiCodePage = 932, bool PhysicsEnabled = true, string? Style = null);
internal sealed record Parent(string Model, int BoneIndex, string ParentModel, int ParentBoneIndex,
    float[]? Position = null, float[]? Rotation = null);
internal sealed record Light(string Name, SceneLightKind Kind, Guid? Id = null, Guid? GroupId = null,
    float[]? Position = null, float[]? Rotation = null, float[]? Color = null, float Intensity = 1,
    float Range = 10, float InnerConeRadians = .35f, float OuterConeRadians = .7f,
    bool Enabled = true, bool CastShadows = true);

internal sealed record Project(SceneProjectSession Session,
    Dictionary<string, JsonElement> Extensions, IReadOnlyList<string> Diagnostics) : IDisposable
{
    public void Dispose() => Session.Dispose();

    public static Project Create(SceneCompositionEditor layout, SceneLightingEditor lighting, List<SceneActorMotion> motions,
        ProjectSettings settings, SceneMotionAsset? scene, List<SceneMediaTrack> media, double frame, string style,
        SceneOutsideParentBinding[]? parents = null, ScenePmmControlState? controls = null,
        Dictionary<Guid, string>? overrides = null, Dictionary<string, JsonElement>? extensions = null,
        IReadOnlyList<string>? diagnostics = null)
    {
        foreach (var track in media.Where(t => t.Kind == SceneMediaKind.Audio)) _ = PcmWaveInfo.Read(track.Asset);
        var session = new SceneProjectSession(layout, lighting, motions, ProjectPhysicsRuntime.CreateProjectProvider(),
            settings, parents, scene, media, frame, pmmControls: controls);
        try
        {
            session.EditRenderingStyles(edit =>
            {
                edit.DefaultStyle = new(style);
                if (overrides != null)
                    foreach (var pair in overrides) edit.ModelOverrides.Add(pair.Key, new(pair.Value));
            });
            return new(session, extensions ?? [], diagnostics ?? []);
        }
        catch { session.Dispose(); throw; }
    }
}
