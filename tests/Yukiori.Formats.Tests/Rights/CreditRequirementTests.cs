// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Xunit;
using Yukiori.Formats.Rights;
using Yukiori.Formats.Vrm;
using static Yukiori.Formats.Rights.TermPolicyState;

namespace Yukiori.Formats.Tests.Rights;

public sealed class CreditRequirementTests
{
    [Theory]
    [InlineData("无需署名", Allowed)]
    [InlineData("需署名", Conditional)]
    [InlineData("必须署名", Conditional)]
    [InlineData("署名任意", Allowed)]
    [InlineData("クレジット不要", Allowed)]
    [InlineData("クレジット表記必須", Conditional)]
    [InlineData("クレジット表記任意", Allowed)]
    [InlineData("Credit not required", Allowed)]
    [InlineData("Credit required", Conditional)]
    [InlineData("Credit optional", Allowed)]
    [InlineData("必须署名。署名任意。", Conditional, true)]
    [InlineData("署名任意。必须署名。", Conditional, true)]
    [InlineData("Credit required. Credit optional.", Conditional, true)]
    [InlineData("Credit optional. Credit required.", Conditional, true)]
    [InlineData("クレジット必須。クレジット不要。", Conditional, true)]
    [InlineData("クレジット不要。クレジット必須。", Conditional, true)]
    [InlineData("其他说明", Unknown)]
    [InlineData("署名任意", Conditional, false, "required")]
    [InlineData("必须署名", Allowed, false, "unnecessary")]
    [InlineData("必须署名", Conditional, false, "")]
    [InlineData("不需署名", Allowed)]
    [InlineData("クレジット必須ではない", Allowed)]
    [InlineData("No credit required", Allowed)]
    [InlineData("Credit is required", Conditional)]
    [InlineData("Credit is optional. Credit is required.", Conditional, true)]
    [InlineData("Credit is required. Credit is optional.", Conditional, true)]
    [InlineData("No credit required. Must credit", Conditional, true)]
    [InlineData("クレジット必須ではない。作者名の記載必須", Conditional, true)]
    [InlineData("Piano credit required", Conditional)]
    [InlineData("无需署名。需署名。", Conditional, true)]
    [InlineData("需署名。无需署名。", Conditional, true)]
    [InlineData("无需署名。必须署名。", Conditional, true)]
    [InlineData("CREDITnotationREQUIRED", Conditional)]
    [InlineData("credit is unnecessary", Allowed)]
    [InlineData("Attribution\u2003required", Conditional)]
    [InlineData("must credit", Conditional)]
    [InlineData("accredit required / must creditable / credit optional_2", Unknown)]
    [InlineData("あcredit required / must credit\u0301", Unknown)]
    public void ReportsOriginalTermsAndExportReminders(
        string text, TermPolicyState expected, bool conflict = false, string? notation = null) =>
        AssertCredit(text, expected, conflict, notation);

    private static void AssertCredit(
        string text, TermPolicyState expected, bool conflict = false, string? notation = null)
    {
        var record = RightsRuleAnalyzer.Analyze(new RightsAnalysisInput(
            AssetKey: "sample", AssetKind: RightsAssetKind.Model,
            StructuredVrm: notation is null ? null : new VrmRawMetadata
            {
                SpecVersion = VrmSpecVersion.Vrm1,
                CreditNotation = notation,
            },
            TextSources: [new(RightsExtractionOrigin.CompanionReadme, "terms", text)]));

        Assert.Equal(expected, record.Terms.CreditRequired);
        Assert.Equal(conflict, record.Notices.Any(n => n.Code == RightsNoticeCodes.AmbiguousClause));
        Assert.Equal(expected == Conditional, record.Notices.Any(n => n.Code == RightsNoticeCodes.CreditRequired));
        if (!string.IsNullOrEmpty(notation))
        {
            Assert.Equal(RightsExtractionOrigin.StructuredSpec, record.Origin);
            Assert.Empty(record.SanitizedExcerpts);
        }
        else if (expected != Unknown)
        {
            var excerpt = text.Replace('\u2003', ' ').Replace('\u00a0', ' ').Replace('\u202f', ' ');
            Assert.Equal(excerpt, Assert.Single(record.SanitizedExcerpts));
        }
        foreach (var (language, label) in new[]
        {
            (CreditLanguage.ZhCn, "必须署名"),
            (CreditLanguage.En, "Credit Required"),
            (CreditLanguage.Ja, "クレジット必須"),
        })
        {
            string sheet = RightsExportFormatter.ExportCredits([record], new CreditExportOptions(Language: language)).Content;
            Assert.Equal(expected == Conditional, sheet.Contains(label, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void ConflictingLinesKeepBothExcerptsWithoutSourceLocations()
    {
        var record = RightsRuleAnalyzer.Analyze(new RightsAnalysisInput(
            AssetKey: "sample", AssetKind: RightsAssetKind.Model,
            TextSources:
            [
                new(RightsExtractionOrigin.CompanionReadme, "terms",
                    "无需署名 file://example.invalid/source-a\n需署名 file://example.invalid/source-b"),
            ]));

        Assert.Equal(Conditional, record.Terms.CreditRequired);
        Assert.Contains(record.Notices, n => n.Code == RightsNoticeCodes.AmbiguousClause);
        Assert.Equal(2, record.SanitizedExcerpts.Count);
        Assert.Contains("无需署名 [REDACTED_PATH]", record.SanitizedExcerpts);
        Assert.Contains("需署名 [REDACTED_PATH]", record.SanitizedExcerpts);
        Assert.DoesNotContain("example.invalid", RightsExportFormatter.ExportCredits([record]).Content);
    }

    [Theory]
    [InlineData("Attribution required", "Credit optional")]
    [InlineData("Attribution is required", "Credit optional")]
    [InlineData("Credit notation is required", "Credit optional")]
    [InlineData("Credit notation is required", "No credit notation required")]
    [InlineData("Credit required", "No attribution required")]
    [InlineData("Credit required", "No attribution is required")]
    [InlineData("Credit required", "Attribution is not required")]
    [InlineData("Credit required", "No\u00a0credit required")]
    [InlineData("Attribution is required", "NO\u202fATTRIBUTION IS REQUIRED")]
    [InlineData("クレジット表記必須", "クレジット表記必須ではありません")]
    [InlineData("作者名の記載必須", "作者名の記載必須ではない")]
    public void RecognizesWholeClausesInIsolationAndBothOrders(string required, string optional)
    {
        AssertCredit(required, Conditional);
        AssertCredit(optional, Allowed);
        AssertCredit($"{required}. {optional}.", Conditional, true);
        AssertCredit($"{optional}. {required}.", Conditional, true);
    }

    [Theory]
    [InlineData("无需署名", "必须署名")]
    [InlineData("必须署名", "无需署名")]
    public void PreservesIndependentEvidenceAcrossSources(string first, string second)
    {
        var record = RightsRuleAnalyzer.Analyze(new RightsAnalysisInput(
            AssetKey: "sample", AssetKind: RightsAssetKind.Model,
            TextSources:
            [
                new(RightsExtractionOrigin.CompanionReadme, "terms", first),
                new(RightsExtractionOrigin.EmbeddedComment, "comment", second),
            ]));
        Assert.Equal(Conditional, record.Terms.CreditRequired);
        Assert.Contains(record.Notices, n => n.Code == RightsNoticeCodes.AmbiguousClause);
        Assert.Contains(first, record.SanitizedExcerpts);
        Assert.Contains(second, record.SanitizedExcerpts);
    }
}
