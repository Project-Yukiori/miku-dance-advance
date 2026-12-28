// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Yukiori.Core;
using Yukiori.Formats;

namespace Yukiori.Application;

public sealed record PreparedPmmModel(PmmModel Source, string Path, PmxModel Model, VmdMotion Motion, VmdMotion SavedPoseMotion)
{
    public ModelPurpose Purpose { get; init; } = new(ModelRole.Unspecified);

    public string ResolveDisplayName(IReadOnlyDictionary<int, string>? displayNameOverrides = null)
    {
        var display = PmmNameResolver.ResolveDisplay(Source.Name, [Model.Name, Model.EnglishName]);
        string name = display.BoundName ?? Source.Name.Value;
        if (displayNameOverrides?.TryGetValue(Source.Index, out var selectedName) == true)
        {
            if (!display.Candidates.Any(candidate => candidate.Value == selectedName))
                throw new ArgumentException("A display-name override must select an original PMM encoding interpretation.", nameof(displayNameOverrides));
            name = selectedName;
        }
        if (string.IsNullOrWhiteSpace(name)) name = System.IO.Path.GetFileNameWithoutExtension(Path);
        return name;
    }

    public bool VisibleAt(uint frame)
        => Motion.IkKeyframes.Count == 0
            ? Source.InitialModelKeyframe.Visible
            : MmdModelVisibilityTrack.Evaluate(Motion, frame);
}

public sealed record PmmUnresolvedAsset(int ModelIndex, PmmString Reference, PmmAssetResolution Resolution, string? Error);

/// <summary>A fully prepared candidate. The scene host commits only after this and its rendering preparation succeed.</summary>
public sealed class PmmProjectImportPlan
{
    public PmmDocument Document { get; }
    public int OrdinaryAccessoryCount => Document.Accessories.Count(accessory => !IsMmeHelper(accessory));
    public bool HasBackgroundTransform => Document.Settings.VideoOffsetX != 0 || Document.Settings.VideoOffsetY != 0
        || Document.Settings.VideoScale is not (0 or 1)
        || Document.Settings.ImageOffsetX != 0 || Document.Settings.ImageOffsetY != 0
        || Document.Settings.ImageScale is not (0 or 1);

    // Exact, established helper package/file pairs only. A generic .x mesh or an arbitrary file
    // with a nearby effect is not evidence that its visible geometry can be omitted.
    private static bool IsMmeHelper(PmmAccessory accessory)
    {
        string reference = accessory.Path.Value.Replace('\\', '/').TrimEnd('/');
        string[] pairs = ["ExcellentShadow2/ExcellentShadow.x", "SvSSAO/SvSSAO.x", "Diffusion7/Diffusion.x",
            "LightBloom/LightBloom.x", "AutoLuminous4/AutoLuminous.x"];
        return pairs.Any(pair => reference.Equals(pair, StringComparison.OrdinalIgnoreCase)
            || reference.EndsWith("/" + pair, StringComparison.OrdinalIgnoreCase));
    }

    public string ProjectPath { get; }
    public int CurrentFrame => Document.CurrentFrame;
    /// <summary>Runtime policy kept separate from fields absent in PMM 0001.</summary>
    public PmmEffectivePhysicsSettings EffectivePhysics { get; }
    public int OutputWidth => Document.OutputWidth;
    public int OutputHeight => Document.OutputHeight;
    public IReadOnlyList<PreparedPmmModel> Models { get; }
    public IReadOnlyList<PmmUnresolvedAsset> UnresolvedAssets { get; }
    public IReadOnlyList<string> Diagnostics { get; }
    public IReadOnlyList<PmmModelRoleSelection> ModelRoleSelections { get; }
    public bool HasUnconfirmedRoles => ModelRoleSelections.Any(row => !row.IsConfirmed);
    public IReadOnlyDictionary<int, ModelPurpose> ModelPurposes { get; }
    public bool CanCommit => UnresolvedAssets.Count == 0 && Models.Count == Document.Models.Count;

    internal PmmProjectImportPlan(PmmDocument document, string projectPath, List<PreparedPmmModel> models,
        List<PmmUnresolvedAsset> unresolved, List<string> diagnostics)
        : this(document, projectPath, models, unresolved, diagnostics, new Dictionary<int, ModelPurpose>()) { }

    private PmmProjectImportPlan(PmmDocument document, string projectPath, List<PreparedPmmModel> models,
        List<PmmUnresolvedAsset> unresolved, List<string> diagnostics, IReadOnlyDictionary<int, ModelPurpose> purposes)
    {
        Document = document; ProjectPath = projectPath; EffectivePhysics = PmmPhysicsSettings.Resolve(document); Models = models.AsReadOnly();
        UnresolvedAssets = unresolved.AsReadOnly(); Diagnostics = diagnostics.AsReadOnly();
        ModelPurposes = new System.Collections.ObjectModel.ReadOnlyDictionary<int, ModelPurpose>(new Dictionary<int, ModelPurpose>(purposes));
        ModelRoleSelections = Array.AsReadOnly(document.Models.Select(source => new PmmModelRoleSelection(source.Index,
            source.Name.Value, source.Path, models.FirstOrDefault(model => model.Source.Index == source.Index)?.Path,
            purposes.TryGetValue(source.Index, out var purpose) ? purpose : null)).ToArray());
    }

    /// <summary>Returns a new candidate with these explicit selections merged. Validation is atomic;
    /// duplicate source paths remain independent because only stored model indices are accepted.</summary>
    public PmmProjectImportPlan WithModelPurposes(IReadOnlyDictionary<int, ModelPurpose> purposes)
    {
        ArgumentNullException.ThrowIfNull(purposes);
        var identities = ModelRoleSelections.Select(row => row.ModelIndex).ToHashSet();
        if (identities.Count != ModelRoleSelections.Count) throw new InvalidDataException("PMM model indices must be unique for role confirmation.");
        var next = new Dictionary<int, ModelPurpose>(ModelPurposes);
        foreach (var pair in purposes)
        {
            if (!identities.Contains(pair.Key)) throw new ArgumentException($"Unknown PMM model index #{pair.Key}.", nameof(purposes));
            ArgumentNullException.ThrowIfNull(pair.Value);
            SceneLightingEditor.ValidatePurpose("pmm-model:" + pair.Key, pair.Value.Role, pair.Value.EnvironmentIndoor, pair.Value.PhysicalStage);
            next[pair.Key] = pair.Value;
        }
        return new(Document, ProjectPath, Models.Select(model => model with
            { Purpose = next.TryGetValue(model.Source.Index, out var purpose) ? purpose : new(ModelRole.Unspecified) }).ToList(),
            UnresolvedAssets.ToList(), Diagnostics.ToList(), next);
    }

    /// <summary>Atomically confirms all outstanding rows, returning a new candidate only when every model has an answer.</summary>
    public PmmProjectImportPlan ConfirmRoles(IReadOnlyDictionary<int, ModelPurpose> purposes)
        => WithModelPurposes(purposes).RequireConfirmedRoles();

    /// <summary>New interactive hosts call this before commit; legacy Prepare/playback APIs retain their behavior.</summary>
    public PmmProjectImportPlan RequireConfirmedRoles()
    {
        if (HasUnconfirmedRoles) throw new InvalidOperationException("Confirm a role for every PMM model before committing this candidate; Unspecified is an explicit supported choice.");
        return this;
    }
}

/// <summary>Loads read-only model assets and embedded motion without mutating an active project.</summary>
public static class PmmProjectImport
{
    public static VmdMotion SceneMotionFromPmm(PmmDocument document, Func<string, string>? localize = null)
    {
        localize ??= static text => text;
        ArgumentNullException.ThrowIfNull(document);
        byte[] CameraCurve(IReadOnlyList<byte> raw)
        {
            if (raw.Count != 24) throw new InvalidDataException(localize("PMM 相机插值需要 24 字节。"));
            var result = raw.ToArray();
            // Inverse of PmmSceneMotionExporter.CameraInterpolation: PMM x1,y1,x2,y2 -> VMD x1,x2,y1,y2.
            for (int index = 0; index < result.Length; index += 4)
                (result[index + 1], result[index + 2]) = (result[index + 2], result[index + 1]);
            return result;
        }
        return new()
        {
            ModelName = "カメラ・照明",
            CameraKeyframes = new[] { document.Camera.InitialKeyframe }.Concat(document.Camera.Keyframes).Select(key => new VmdCameraKeyframe
            {
                Frame = checked((uint)key.Frame), Distance = key.Distance, Interest = key.LookAt,
                Rotation = key.Angle, ViewAngle = checked((uint)key.Fov), Perspective = key.Perspective,
                Interpolation = CameraCurve(key.Interpolation)
            }).ToArray(),
            LightKeyframes = new[] { document.Light.InitialKeyframe }.Concat(document.Light.Keyframes).Select(key => new VmdLightKeyframe
            { Frame = checked((uint)key.Frame), Color = key.Color, Direction = key.Direction }).ToArray(),
            SelfShadowKeyframes = new[] { document.SelfShadow.InitialKeyframe }.Concat(document.SelfShadow.Keyframes).Select(key => new VmdSelfShadowKeyframe
            { Frame = checked((uint)key.Frame), Mode = key.Mode, Distance = key.Distance }).ToArray()
        };
    }

    public static ProjectSettings SettingsFromPmm(PmmProjectImportPlan plan, Func<string, string>? localize = null)
    {
        localize ??= static text => text;
        float fps = plan.Document.Settings.PreferredFps;
        if (!float.IsFinite(fps) || fps <= 0) throw new InvalidDataException(localize("PMM 的输出帧率必须大于 0。"));
        // Decimal UI timing uses the same rational conversion as the output settings editor.
        decimal rate = (decimal)fps;
        int denominator = 1;
        while (rate != decimal.Truncate(rate) && denominator <= 100_000_000)
        { rate *= 10; denominator *= 10; }
        if (rate > int.MaxValue || rate != decimal.Truncate(rate))
            throw new NotSupportedException(localize("PMM 的帧率超出当前精确输出计时范围。"));
        int numerator = checked((int)rate);
        int a = numerator, b = denominator;
        while (b != 0) (a, b) = (b, a % b);
        var gravity = plan.EffectivePhysics.Gravity;
        bool black = plan.Document.Settings.BlackBackgroundEnabled;
        return new()
        {
            Width = plan.OutputWidth, Height = plan.OutputHeight, FpsNumerator = numerator / a, FpsDenominator = denominator / a,
            BackgroundRed = black ? 0 : 1, BackgroundGreen = black ? 0 : 1, BackgroundBlue = black ? 0 : 1,
            GroundShadowEnabled = plan.Document.Settings.GroundShadowShown,
            Physics = new()
            {
                Backend = ProjectPhysicsBackend.Bullet, GroundEnabled = plan.EffectivePhysics.GroundEnabled,
                GravityX = gravity.X, GravityY = gravity.Y, GravityZ = gravity.Z
            }
        };
    }

    public static PmmProjectImportPlan Prepare(PmmDocument document, string projectPath, PmmImportOptions? options = null, CancellationToken cancellationToken = default)
        => PrepareWithModelLoader(document, projectPath, options, null, cancellationToken);

    internal static PmmProjectImportPlan PrepareWithModelLoader(PmmDocument document, string projectPath,
        PmmImportOptions? options, Func<string, PmxModel>? modelLoader, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(document); ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        options ??= new();
        var resolver = new PmmAssetPathResolver(projectPath, options);
        var models = new List<PreparedPmmModel>();
        var unresolved = new List<PmmUnresolvedAsset>();
        var diagnostics = new List<string>(document.Diagnostics);
        var modelCache = new Dictionary<string, PmxModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in document.Models)
        {
            cancellationToken.ThrowIfCancellationRequested();
            options.ModelPathOverrides.TryGetValue(source.Index, out string? overridePath);
            var asset = resolver.Resolve(source.Path, overridePath);
            if (asset.Status != PmmAssetResolutionStatus.Resolved)
            {
                unresolved.Add(new(source.Index, source.Path, asset, null));
                continue;
            }
            try
            {
                if (!modelCache.TryGetValue(asset.Path!, out PmxModel? model))
                {
                    if (modelLoader is not null) model = modelLoader(asset.Path!);
                    else
                    {
                        string extension = Path.GetExtension(asset.Path!);
                        if (extension.Equals(".pmx", StringComparison.OrdinalIgnoreCase))
                            model = PmxReader.Read(asset.Path!);
                        else if (extension.Equals(".pmd", StringComparison.OrdinalIgnoreCase))
                        {
                            using var input = File.OpenRead(asset.Path!);
                            model = PmdPmxAdapter.Convert(PmdReader.Read(input), Path.GetDirectoryName(asset.Path));
                        }
                        else throw new NotSupportedException("PMM project character import supports PMX and PMD assets; this model reference is retained for repair.");
                    }
                    modelCache[asset.Path!] = model;
                }
                cancellationToken.ThrowIfCancellationRequested();
                VmdMotion motion = PmmMotionAdapter.Convert(source, model);
                VmdMotion savedPose = PmmMotionAdapter.ConvertSavedPose(source, model);
                models.Add(new(source, asset.Path!, model, motion, savedPose));
                diagnostics.AddRange(motion.Diagnostics.Select(d => $"Model #{source.Index}: {d}"));
                diagnostics.AddRange(savedPose.Diagnostics.Select(d => $"Model #{source.Index}: {d}"));
            }
            catch (Exception e) when (e is IOException or InvalidDataException or PmxFormatException or UnauthorizedAccessException or FormatException or NotSupportedException or ArgumentException)
            {
                unresolved.Add(new(source.Index, source.Path, asset with { Status = PmmAssetResolutionStatus.Invalid }, e.Message));
            }
        }
        if (document.Version == 1)
            diagnostics.Add("PMM 0001 has no physics/gravity controls; application defaults apply: physics On, gravity (0,-98,0), ground On. Absent camera-parent and model edge/self-shadow overrides leave the camera unparented and authored model material settings unchanged. These are runtime policy, not recovered original fields.");
        cancellationToken.ThrowIfCancellationRequested();
        if (document.Accessories.Count > 0)
            diagnostics.Add($"PMM contains {document.Accessories.Count} accessory asset(s); their paths, bindings and tracks remain in project metadata and are not rendered by the current character importer.");
        diagnostics.Add("PMM camera, light, output size, current frame, gravity, self-shadow and media settings remain in Document for the scene host to apply.");
        var plan = new PmmProjectImportPlan(document, Path.GetFullPath(projectPath), models, unresolved, diagnostics.Distinct(StringComparer.Ordinal).ToList());
        return plan.WithModelPurposes(options.ModelPurposes);
    }
}
