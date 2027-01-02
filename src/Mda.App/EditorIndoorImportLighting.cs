// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Yukiori.Application;
using Yukiori.Core;

namespace Mda.App;

/// <summary>Explicit new-import choices. Existing project loads never pass through this path.</summary>
/// <param name="Purpose">Explicit scene role and indoor/physical-stage flags for the imported model.</param>
/// <param name="AddIndoorBasicLight">When <see langword="true"/> for an indoor stage, adds one legacy basic point light. Mutually exclusive with <paramref name="AddStageOverheadLights"/>.</param>
/// <param name="PhysicalStageLightCount">Null enables geometry-based placement, zero opts out, and a positive count requests that many editable lights.</param>
/// <param name="PhysicalStageLightIntensity">Per-light intensity used when <paramref name="PhysicalStageLightCount"/> requests a positive manual count.</param>
/// <param name="AddCharacterFillLight">When <see langword="true"/> for a character in Modern mode, adds an editable directional fill light.</param>
/// <param name="AddStageOverheadLights">When <see langword="true"/> for an eligible indoor or physical stage in Modern mode, generates editable stage lighting via <c>CreatePhysicalStageLights</c>. Mutually exclusive with <paramref name="AddIndoorBasicLight"/>.</param>
public sealed record EditorModelImportOptions(
    ModelPurpose Purpose,
    bool AddIndoorBasicLight = false,
    int? PhysicalStageLightCount = null,
    float PhysicalStageLightIntensity = EditorIndoorImportLighting.DefaultPhysicalStageIntensity,
    bool AddCharacterFillLight = true,
    bool AddStageOverheadLights = false)
{
    /// <summary>Use an angled key for automatic placement in enclosed spaces. Explicit counts still request panels.</summary>
    public bool UseAngledStageKey { get; init; }
}

/// <summary>Builds editable import lights for indoor MMD scenes and Modern physical stages.</summary>
internal static class EditorIndoorImportLighting
{
    public static NativeSceneLight Create(SceneAnimationModelAsset asset, Vector3? workingFocus, IReadOnlyList<NativeSceneLight> existing)
    {
        var minimum = new Vector3(float.PositiveInfinity);
        var maximum = new Vector3(float.NegativeInfinity);
        foreach (var vertex in asset.Model.Vertices)
        {
            if (!Finite(vertex.Position)) continue;
            minimum = Vector3.Min(minimum, vertex.Position);
            maximum = Vector3.Max(maximum, vertex.Position);
        }
        bool hasBounds = Finite(minimum) && Finite(maximum);
        var focus = workingFocus is { } supplied && Finite(supplied) ? supplied : new Vector3(0, 10, 0);
        if (hasBounds) focus = Vector3.Clamp(focus, minimum, maximum);

        // Height, rather than the longest dimension, keeps a long station's starter light local.
        float localSpan = (float)Math.Clamp(hasBounds ? (double)maximum.Y - minimum.Y : 20d, 12d, 60d);
        float elevation = localSpan * .5f;
        var position = new Vector3(focus.X, (float)((double)focus.Y + elevation), (float)((double)focus.Z - localSpan * .25f));
        if (hasBounds)
        {
            position.X = Math.Clamp(position.X, minimum.X, maximum.X);
            position.Z = Math.Clamp(position.Z, minimum.Z, maximum.Z);
            double height = (double)maximum.Y - minimum.Y;
            if (height > 1)
                position.Y = (float)Math.Clamp(position.Y, minimum.Y + height * .1, maximum.Y - height * .1);
        }
        if (!Finite(position)) throw new ArgumentException(EditorLocalization.Text("Mda.Text.Context.Room.InvalidLightPlacement"));
        string label = EditorLocalization.Text("Mda.Text.Context.Room.BasicLightName");
        string name = label;
        int ordinal = 2;
        while (existing.Any(light => string.Equals(light.Name, name, StringComparison.Ordinal))) name = $"{label} {ordinal++}";
        float aim = MathF.Max(Vector3.Distance(position, focus), localSpan * .1f);
        return new(Guid.NewGuid(), name, SceneLightKind.Point, position, Quaternion.Identity, DefaultIndoorLightColor,
            Intensity: .85f, Range: MathF.Max(localSpan * 3, aim / SceneLightFalloff.MaxReferenceFraction), Enabled: true, CastShadows: true,
            AimDistance: aim);
    }

    internal const float DefaultPhysicalStageIntensity = StageLightLayout.DefaultIntensity;
    internal static readonly Vector3 DefaultIndoorLightColor = StageLightLayout.DefaultColor;

    internal static bool IsStageOverheadLightEligible(ModelPurpose purpose)
        => purpose.Role == ModelRole.Environment && (purpose.PhysicalStage || purpose.EnvironmentIndoor == true);

    internal static int PhysicalStageCapacity(SceneLightingSnapshot existing) => Math.Min(
        SceneLightingSnapshot.MaxLights - existing.Lights.Count,
        SceneLightingSnapshot.MaxActiveLights - existing.EffectiveLights.Count(light => light.Enabled));

    // A newly created object cannot already be a member of any authored receiver list.
    internal static int DefaultPhysicalStageCount(SceneLightingSnapshot existing)
        => PhysicalStageCapacity(existing) > 0 && existing.ReceiverMask(null) == 0 ? 1 : 0;

    internal static NativeSceneLight? CreatePhysicalStage(OriginalFrameScene source, Guid objectId,
        Vector3? workingFocus, SceneLightingSnapshot existing)
        => existing.ReceiverMask(objectId) == 0 && PhysicalStageCapacity(existing) > 0
            ? CreatePhysicalStageLights(source, objectId, workingFocus, existing, 1, DefaultPhysicalStageIntensity).SingleOrDefault() : null;

    internal static bool IsAutoPhysicalStageLight(NativeSceneLight light, Guid objectId) =>
        light.IsAutoGeneratedPhysicalStage
        && light.Parent is { ObjectId: var parentId, BoneIndex: null } && parentId == objectId;

    internal static SceneLightingSnapshot RemoveAutoPhysicalStageLights(SceneLightingSnapshot existing, Guid objectId)
    {
        ArgumentNullException.ThrowIfNull(existing);
        var remainingLights = existing.Lights.Where(light => !IsAutoPhysicalStageLight(light, objectId)).ToArray();
        if (remainingLights.Length == existing.Lights.Count) return existing;
        var usedGroupIds = remainingLights.Select(static l => l.GroupId).OfType<Guid>().ToHashSet();
        var removedLightGroups = existing.Lights.Where(light => IsAutoPhysicalStageLight(light, objectId))
            .Select(static l => l.GroupId).OfType<Guid>().ToHashSet();
        return existing.WithLights(remainingLights)
            .WithGroups(existing.Groups.Where(group => !removedLightGroups.Contains(group.Id) || usedGroupIds.Contains(group.Id)));
    }

    internal static IReadOnlyList<NativeSceneLight> CreatePhysicalStageLights(OriginalFrameScene source, Guid objectId,
        Vector3? workingFocus, SceneLightingSnapshot existing, int? requestedCount, float intensity,
        bool forceRegenerate = false, bool useAngledKey = false)
    {
        if (requestedCount < 0 || requestedCount > SceneLightingSnapshot.MaxActiveLights)
            throw new ArgumentOutOfRangeException(nameof(requestedCount));
        if (!float.IsFinite(intensity) || intensity < 0) throw new ArgumentOutOfRangeException(nameof(intensity));
        var baseline = forceRegenerate ? RemoveAutoPhysicalStageLights(existing, objectId) : existing;
        int capacity = PhysicalStageCapacity(baseline);
        // A stage imported into an empty project leaves room for the first character's fill.
        // If a character came first, its own light already occupies that slot.
        int stageBudget = Math.Min(capacity, SceneLightingSnapshot.MaxActiveLights - 1);
        int count = requestedCount ?? (forceRegenerate || baseline.ReceiverMask(objectId) == 0 ? stageBudget : 0);
        if (count > capacity)
            throw new InvalidOperationException(EditorLocalization.Text("Mda.Text.Context.Room.PhysicalStageCapacityChanged"));
        var mode = requestedCount.HasValue ? StageLightLayoutMode.FixedPanels
            : useAngledKey ? StageLightLayoutMode.AngledKey : StageLightLayoutMode.Uniform;
        var focus = workingFocus is { } point && Finite(point) ? point : EditorLightPlacement.DefaultCamera.LookAt;
        var labels = new StageLightNames(
            EditorLocalization.Text("Mda.Text.Context.Room.PhysicalStageLightName"),
            EditorLocalization.Text("Mda.Text.Context.Room.AngledKeyName"),
            EditorLocalization.Text("Mda.Text.Context.Room.SoftFillName"));
        var receivers = new SceneLightReceivers(SceneLightReceiverMode.StageAndCharacters, [objectId]);
        var lights = StageLightLayout.Create(source, focus, count, mode,
            requestedCount.HasValue ? intensity : DefaultPhysicalStageIntensity, labels);
        return lights.Select(light => light with
        {
            Parent = new(objectId), Receivers = receivers, IsAutoGeneratedPhysicalStage = true
        }).ToArray();
    }

    private static bool Finite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}
