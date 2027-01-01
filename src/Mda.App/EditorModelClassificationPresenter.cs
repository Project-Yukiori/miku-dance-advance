// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using Yukiori.Application;

namespace Mda.App;

/// <summary>
/// Formats <see cref="PmxModelClassification"/> results and structured evidence codes into
/// localized UI strings for single-model import dialogs and batch PMM import review rows.
/// </summary>
internal static class EditorModelClassificationPresenter
{
    public static string FormatKind(PmxModelKind kind) => EditorLocalization.Text(kind switch
    {
        PmxModelKind.Character => "Mda.Text.Context.ImportClassifier.Kind.Character",
        PmxModelKind.IndoorEnvironment => "Mda.Text.Context.ImportClassifier.Kind.IndoorEnvironment",
        PmxModelKind.OutdoorEnvironment => "Mda.Text.Context.ImportClassifier.Kind.OutdoorEnvironment",
        PmxModelKind.Skydome => "Mda.Text.Context.ImportClassifier.Kind.Skydome",
        PmxModelKind.Prop => "Mda.Text.Context.ImportClassifier.Kind.Prop",
        _ => "Mda.Text.Context.ImportClassifier.Kind.Prop"
    });

    public static string FormatConfidenceLevel(PmxModelConfidenceLevel level) => EditorLocalization.Text(level switch
    {
        PmxModelConfidenceLevel.High => "Mda.Text.Context.ImportClassifier.Confidence.High",
        PmxModelConfidenceLevel.Medium => "Mda.Text.Context.ImportClassifier.Confidence.Medium",
        PmxModelConfidenceLevel.Low => "Mda.Text.Context.ImportClassifier.Confidence.Low",
        _ => "Mda.Text.Context.ImportClassifier.Confidence.Low"
    });

    public static int ConfidencePercent(float confidence)
    {
        float clamped = Math.Clamp(float.IsFinite(confidence) ? confidence : 0f, 0f, 1f);
        return (int)MathF.Round(clamped * 100f);
    }

    public static string FormatConfidenceBadge(PmxModelClassification classification)
    {
        ArgumentNullException.ThrowIfNull(classification);
        return EditorLocalization.Format(
            "Mda.Text.Context.ImportClassifier.ConfidenceBadge",
            FormatConfidenceLevel(classification.ConfidenceLevel),
            ConfidencePercent(classification.Confidence));
    }

    public static string FormatBannerTitle(PmxModelClassification classification)
    {
        ArgumentNullException.ThrowIfNull(classification);
        return EditorLocalization.Format(
            "Mda.Text.Context.ImportClassifier.BannerTitle",
            FormatKind(classification.Kind));
    }

    public static string FormatReason(PmxModelClassificationReason reason)
    {
        ArgumentNullException.ThrowIfNull(reason);
        string? labelKey = reason.Code switch
        {
            PmxModelEvidenceCode.CoreHumanoidSkeleton => "Mda.Text.Context.ImportClassifier.Reason.CoreHumanoidSkeleton",
            PmxModelEvidenceCode.ArticulatedCreatureSkeleton => "Mda.Text.Context.ImportClassifier.Reason.ArticulatedCreatureSkeleton",
            PmxModelEvidenceCode.BilateralBoneSymmetry => "Mda.Text.Context.ImportClassifier.Reason.BilateralBoneSymmetry",
            PmxModelEvidenceCode.LimbIkChains => "Mda.Text.Context.ImportClassifier.Reason.LimbIkChains",
            PmxModelEvidenceCode.FacialMorphCluster => "Mda.Text.Context.ImportClassifier.Reason.FacialMorphCluster",
            PmxModelEvidenceCode.CharacterRigidBodyRig => "Mda.Text.Context.ImportClassifier.Reason.CharacterRigidBodyRig",
            PmxModelEvidenceCode.HumanoidScaleProportion => "Mda.Text.Context.ImportClassifier.Reason.HumanoidScaleProportion",
            PmxModelEvidenceCode.RadialDomeGeometry => "Mda.Text.Context.ImportClassifier.Reason.RadialDomeGeometry",
            PmxModelEvidenceCode.InwardFacingShell => "Mda.Text.Context.ImportClassifier.Reason.InwardFacingShell",
            PmxModelEvidenceCode.LargeScaleNoWalkableFloor => "Mda.Text.Context.ImportClassifier.Reason.LargeScaleNoWalkableFloor",
            PmxModelEvidenceCode.EmbeddedSkyboxExcluded => "Mda.Text.Context.ImportClassifier.Reason.EmbeddedSkyboxExcluded",
            PmxModelEvidenceCode.OriginFloorDetected => "Mda.Text.Context.ImportClassifier.Reason.OriginFloorDetected",
            PmxModelEvidenceCode.LargeWalkableStageFootprint => "Mda.Text.Context.ImportClassifier.Reason.LargeWalkableStageFootprint",
            PmxModelEvidenceCode.CeilingEnclosureHigh => "Mda.Text.Context.ImportClassifier.Reason.CeilingEnclosureHigh",
            PmxModelEvidenceCode.UpperHemisphereEnclosed => "Mda.Text.Context.ImportClassifier.Reason.UpperHemisphereEnclosed",
            PmxModelEvidenceCode.SurroundingWallsEnclosed => "Mda.Text.Context.ImportClassifier.Reason.SurroundingWallsEnclosed",
            PmxModelEvidenceCode.OpenSkyOverhead => "Mda.Text.Context.ImportClassifier.Reason.OpenSkyOverhead",
            PmxModelEvidenceCode.SemiEnclosedSpace => "Mda.Text.Context.ImportClassifier.Reason.SemiEnclosedSpace",
            PmxModelEvidenceCode.CompactObjectScale => "Mda.Text.Context.ImportClassifier.Reason.CompactObjectScale",
            PmxModelEvidenceCode.LowVerticalProfile => "Mda.Text.Context.ImportClassifier.Reason.LowVerticalProfile",
            PmxModelEvidenceCode.OutwardClosedSurface => "Mda.Text.Context.ImportClassifier.Reason.OutwardClosedSurface",
            PmxModelEvidenceCode.NoCharacterSkeleton => "Mda.Text.Context.ImportClassifier.Reason.NoCharacterSkeleton",
            PmxModelEvidenceCode.PhysicsChainAccessory => "Mda.Text.Context.ImportClassifier.Reason.PhysicsChainAccessory",
            PmxModelEvidenceCode.InsufficientGeometry => "Mda.Text.Context.ImportClassifier.Reason.InsufficientGeometry",
            _ => null
        };

        string label = labelKey is not null
            ? EditorLocalization.Text(labelKey)
            : reason.Code.ToString();

        string? metricText = reason.Metric is { } metric && float.IsFinite(metric)
            ? FormatReasonMetric(reason.Code, metric)
            : null;

        return string.IsNullOrEmpty(metricText)
            ? label
            : EditorLocalization.Format("Mda.Text.Context.ImportClassifier.ReasonWithMetric", label, metricText);
    }

    public static string FormatReasonsList(IReadOnlyList<PmxModelClassificationReason>? reasons, int maxCount = 5)
    {
        if (reasons is null || reasons.Count == 0 || maxCount <= 0)
            return string.Empty;

        var items = new List<string>(Math.Min(reasons.Count, maxCount));
        for (int i = 0; i < reasons.Count && items.Count < maxCount; i++)
        {
            if (reasons[i] is not { } reason)
                continue;
            string formatted = FormatReason(reason);
            if (!string.IsNullOrEmpty(formatted))
                items.Add(formatted);
        }

        if (items.Count == 0)
            return string.Empty;

        return string.Join(EditorLocalization.Text("Mda.Text.Context.ImportClassifier.ReasonSeparator"), items);
    }

    public static string FormatReasonsSummary(PmxModelClassification classification, int maxCount = 5)
    {
        ArgumentNullException.ThrowIfNull(classification);
        string joined = FormatReasonsList(classification.Reasons, maxCount);
        return string.IsNullOrEmpty(joined)
            ? string.Empty
            : EditorLocalization.Format("Mda.Text.Context.ImportClassifier.ReasonsPrefix", joined);
    }

    public static string? FormatSkydomeNote(PmxModelClassification classification)
    {
        ArgumentNullException.ThrowIfNull(classification);
        return classification.Kind == PmxModelKind.Skydome
            ? EditorLocalization.Text("Mda.Text.Context.ImportClassifier.SkydomeNote")
            : null;
    }

    public static string FormatPmmRowHint(PmxModelClassification classification, int maxReasons = 2)
    {
        ArgumentNullException.ThrowIfNull(classification);
        string kind = FormatKind(classification.Kind);
        string badge = FormatConfidenceBadge(classification);

        var detailParts = new List<string>(Math.Max(1, Math.Min(maxReasons, 5) + 1));
        if (classification.Kind == PmxModelKind.Skydome)
            detailParts.Add(EditorLocalization.Text("Mda.Text.Context.ImportClassifier.SkydomeCompactNote"));

        if (maxReasons > 0 && classification.Reasons is { Count: > 0 } reasons)
        {
            int added = 0;
            for (int i = 0; i < reasons.Count && added < maxReasons; i++)
            {
                if (reasons[i] is not { } reason)
                    continue;
                string formatted = FormatReason(reason);
                if (!string.IsNullOrEmpty(formatted))
                {
                    detailParts.Add(formatted);
                    added++;
                }
            }
        }

        if (detailParts.Count == 0)
            return EditorLocalization.Format("Mda.Text.Context.ImportClassifier.PmmRowHint", kind, badge);

        string detail = string.Join(EditorLocalization.Text("Mda.Text.Context.ImportClassifier.ReasonSeparator"), detailParts);
        return EditorLocalization.Format("Mda.Text.Context.ImportClassifier.PmmRowHintWithReasons", kind, badge, detail);
    }

    public static string FormatPmmRowTooltip(PmxModelClassification classification)
    {
        ArgumentNullException.ThrowIfNull(classification);
        var lines = new List<string>(3)
        {
            $"{FormatBannerTitle(classification)} · {FormatConfidenceBadge(classification)}"
        };
        string reasons = FormatReasonsSummary(classification, int.MaxValue);
        if (!string.IsNullOrEmpty(reasons))
            lines.Add(reasons);
        if (FormatSkydomeNote(classification) is { Length: > 0 } skydomeNote)
            lines.Add(skydomeNote);
        return string.Join("\n", lines);
    }

    private static string? FormatReasonMetric(PmxModelEvidenceCode code, float metric)
    {
        var culture = CultureInfo.GetCultureInfo(EditorLocalization.CurrentLanguage);
        switch (code)
        {
            case PmxModelEvidenceCode.BilateralBoneSymmetry:
            case PmxModelEvidenceCode.InwardFacingShell:
            case PmxModelEvidenceCode.CeilingEnclosureHigh:
            case PmxModelEvidenceCode.UpperHemisphereEnclosed:
            case PmxModelEvidenceCode.SurroundingWallsEnclosed:
            case PmxModelEvidenceCode.OpenSkyOverhead:
            case PmxModelEvidenceCode.SemiEnclosedSpace:
            case PmxModelEvidenceCode.OutwardClosedSurface:
            {
                int pct = (int)MathF.Round(Math.Clamp(metric, 0f, 1f) * 100f);
                return EditorLocalization.Format("Mda.Text.Context.ImportClassifier.Unit.Percent", pct);
            }

            case PmxModelEvidenceCode.CoreHumanoidSkeleton:
            case PmxModelEvidenceCode.ArticulatedCreatureSkeleton:
            case PmxModelEvidenceCode.CharacterRigidBodyRig:
                return EditorLocalization.Format("Mda.Text.Context.ImportClassifier.Unit.Bones", SafeCount(metric));

            case PmxModelEvidenceCode.LimbIkChains:
                return EditorLocalization.Format("Mda.Text.Context.ImportClassifier.Unit.Chains", SafeCount(metric));

            case PmxModelEvidenceCode.FacialMorphCluster:
                return EditorLocalization.Format("Mda.Text.Context.ImportClassifier.Unit.Morphs", SafeCount(metric));

            case PmxModelEvidenceCode.PhysicsChainAccessory:
                return EditorLocalization.Format("Mda.Text.Context.ImportClassifier.Unit.Bodies", SafeCount(metric));

            case PmxModelEvidenceCode.EmbeddedSkyboxExcluded:
                return EditorLocalization.Format("Mda.Text.Context.ImportClassifier.Unit.Materials", SafeCount(metric));

            case PmxModelEvidenceCode.OriginFloorDetected:
            {
                float normalized = MathF.Abs(metric) < 0.05f ? 0f : metric;
                return EditorLocalization.Format(
                    "Mda.Text.Context.ImportClassifier.Unit.FloorY",
                    normalized.ToString("0.0", culture));
            }

            case PmxModelEvidenceCode.HumanoidScaleProportion:
            case PmxModelEvidenceCode.LowVerticalProfile:
            {
                float nonNegative = metric <= 0f ? 0f : metric;
                return EditorLocalization.Format(
                    "Mda.Text.Context.ImportClassifier.Unit.Height",
                    nonNegative.ToString("0.0", culture));
            }

            case PmxModelEvidenceCode.LargeScaleNoWalkableFloor:
            case PmxModelEvidenceCode.LargeWalkableStageFootprint:
            {
                float nonNegative = metric <= 0f ? 0f : metric;
                return EditorLocalization.Format(
                    "Mda.Text.Context.ImportClassifier.Unit.Span",
                    nonNegative.ToString("0", culture));
            }

            case PmxModelEvidenceCode.CompactObjectScale:
            {
                float nonNegative = metric <= 0f ? 0f : metric;
                return EditorLocalization.Format(
                    "Mda.Text.Context.ImportClassifier.Unit.Span",
                    nonNegative.ToString("0.0", culture));
            }

            case PmxModelEvidenceCode.RadialDomeGeometry:
            {
                float nonNegative = metric <= 0f ? 0f : metric;
                return EditorLocalization.Format(
                    "Mda.Text.Context.ImportClassifier.Unit.RadialCv",
                    nonNegative.ToString("0.00", culture));
            }

            case PmxModelEvidenceCode.NoCharacterSkeleton:
            case PmxModelEvidenceCode.InsufficientGeometry:
            default:
                return null;
        }
    }

    private static int SafeCount(float metric)
    {
        if (!float.IsFinite(metric) || metric <= 0f)
            return 0;
        double rounded = Math.Round((double)metric);
        return rounded >= int.MaxValue ? int.MaxValue : (int)rounded;
    }
}
