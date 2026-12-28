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

public sealed class CreditAggregationTests
{
    private const string Key = "sample";

    private static RightsAnalysisInput Input(char code) => new(
        AssetKey: Key, AssetKind: RightsAssetKind.Model,
        StructuredVrm: code is 'U' or 'S' or 'R'
            ? new VrmRawMetadata
            {
                SpecVersion = VrmSpecVersion.Vrm1,
                CreditNotation = code switch { 'S' => "unnecessary", 'R' => "required", _ => null },
            }
            : null,
        TextSources: code is 'A' or 'B' or 'a' or 'b'
            ? [new(char.IsUpper(code) ? RightsExtractionOrigin.EmbeddedComment : RightsExtractionOrigin.CompanionReadme,
                "terms", code is 'A' or 'a' ? "Credit optional" : "Credit required")]
            : []);

    private static void Check(AssetRightsRecord record, TermPolicyState expected)
    {
        Assert.Equal(expected, record.Terms.CreditRequired);
        Assert.Equal(expected == Conditional ? 1 : 0,
            record.Notices.Count(n => n.Code == RightsNoticeCodes.CreditRequired));
        string sheet = RightsExportFormatter.ExportCredits([record]).Content;
        Assert.Equal(expected == Conditional, sheet.Contains("[必须署名]", StringComparison.Ordinal));
        Assert.DoesNotContain("private note", sheet);
    }

    [Theory]
    [InlineData("ABU", Conditional)]
    [InlineData("AUB", Conditional)]
    [InlineData("BAU", Conditional)]
    [InlineData("BUA", Conditional)]
    [InlineData("UAB", Conditional)]
    [InlineData("UBA", Conditional)]
    [InlineData("Uab", Conditional)]
    [InlineData("UaUb", Conditional)]
    [InlineData("AUBB", Conditional)]
    [InlineData("UabA", Allowed)]
    [InlineData("UbA", Allowed)]
    [InlineData("AUb", Allowed)]
    [InlineData("UaB", Conditional)]
    [InlineData("ABUS", Allowed)]
    [InlineData("SUBA", Allowed)]
    [InlineData("AUBR", Conditional)]
    [InlineData("SRU", Conditional)]
    [InlineData("URS", Conditional)]
    [InlineData("UU", Unknown)]
    public void UnknownFieldsDoNotPromoteBorrowedTerms(string order, TermPolicyState expected)
    {
        CheckAggregation(order.Select(Input).ToArray(), expected);
    }

    [Theory]
    [InlineData("无需署名", "需署名")]
    [InlineData("No credit required", "Credit is required")]
    [InlineData("クレジット必須ではない", "クレジット必須")]
    public void NegatedClausesKeepTheirOwnRankAcrossRecords(string optional, string required)
    {
        foreach (var origin in new[] { RightsExtractionOrigin.CompanionReadme, RightsExtractionOrigin.EmbeddedComment })
        {
            RightsAnalysisInput Text(string text) => Input('A') with { TextSources = [new(origin, "terms", text)] };
            var a = Text(optional);
            var b = Text(required);
            var u = Input('U');
            CheckAggregation([a, u], Allowed);
            CheckAggregation([b, u], Conditional);
            CheckAggregation([a, u, Input('R')], Conditional);
            CheckAggregation([b, u, Input('S')], Allowed);
            CheckAggregation([a, b, u], Conditional);
            CheckAggregation([a, u, b], Conditional);
            CheckAggregation([b, a, u], Conditional);
            CheckAggregation([b, u, a], Conditional);
            CheckAggregation([u, a, b], Conditional);
            CheckAggregation([u, b, a], Conditional);
            CheckAggregation([a, u, Input('b')], origin == RightsExtractionOrigin.EmbeddedComment ? Allowed : Conditional);
        }
    }

    private static void CheckAggregation(RightsAnalysisInput[] inputs, TermPolicyState expected)
    {
        var records = inputs.Select(input => RightsRuleAnalyzer.Analyze(input)).ToArray();
        Check(Assert.Single(RightsCreditAggregator.Aggregate(inputs)), expected);
        Check(Assert.Single(RightsCreditAggregator.AggregateRecords(records)), expected);
        Assert.Equal(inputs.Length, RightsCreditAggregator.AggregateRecords(
            records.Select((r, i) => r with { AssetKey = $"model-{i}" })).Count);

        var note = Assert.Single(RightsCreditAggregator.AggregateRecords(records,
            [new AssetRightsOverride(Key, UserNote: "private note")]));
        Check(note, expected);
        Assert.Null(note.AutomaticSnapshot);

        var renamed = Assert.Single(RightsCreditAggregator.AggregateRecords(records,
            [new AssetRightsOverride(Key, DisplayName: "edited")]));
        Check(renamed, expected);
        Assert.Equal(expected, renamed.AutomaticSnapshot!.Terms.CreditRequired);

        foreach (var choice in new[] { Allowed, Conditional })
        {
            var manual = Assert.Single(RightsCreditAggregator.AggregateRecords(records,
                [new AssetRightsOverride(Key, TermOverrides: new Dictionary<UsageTermDimension, TermPolicyState>
                {
                    [UsageTermDimension.CreditRequired] = choice,
                })]));
            Check(manual, choice);
            Assert.Equal(expected, manual.AutomaticSnapshot!.Terms.CreditRequired);
            Assert.Equal(expected == Conditional, manual.AutomaticSnapshot.Notices.Any(
                n => n.Code == RightsNoticeCodes.CreditRequired));
        }
    }

    [Theory]
    [InlineData("Credit optional", "Credit required")]
    [InlineData("无需署名", "需署名")]
    [InlineData("クレジット不要", "クレジット必須")]
    public void StructuredMetadataOnlyOutranksOtherRecordsWhenItSpecifiesCredit(string optional, string required)
    {
        foreach (bool reverse in new[] { false, true })
        {
            var companion = new RightsTextSource(RightsExtractionOrigin.CompanionReadme,
                "terms", reverse ? required : optional);
            var embedded = new RightsTextSource(RightsExtractionOrigin.EmbeddedComment,
                "model", reverse ? optional : required);
            var a = Input('U') with { TextSources = [companion] };
            var b = Input('A') with { TextSources = [embedded] };
            var analyzed = RightsRuleAnalyzer.Analyze(a);
            Assert.Equal(RightsExtractionOrigin.StructuredSpec, analyzed.Origin);
            Check(analyzed, reverse ? Conditional : Allowed);
            var expected = reverse ? Allowed : Conditional;
            CheckAggregation([a, b], expected);
            CheckAggregation([b, a], expected);
            var peer = embedded with { Origin = RightsExtractionOrigin.CompanionReadme };
            CheckAggregation([a, b with { TextSources = [peer] }], Conditional);
            CheckAggregation([a with { StructuredVrm = Input('R').StructuredVrm }, b], Conditional);
            CheckAggregation([b, a with { StructuredVrm = Input('S').StructuredVrm }], Allowed);
        }
    }

    [Fact]
    public void NonCreditEditsKeepEvidenceAndExplicitCreditOverridesWin()
    {
        var a = Input('U') with { TextSources = Input('a').TextSources };
        var b = RightsRuleAnalyzer.Analyze(Input('B'));
        foreach (var edit in new[]
        {
            new AssetRightsOverride(Key, UserNote: "private note"),
            new AssetRightsOverride(Key, DisplayName: "edited"),
            new AssetRightsOverride(Key, TermOverrides: new Dictionary<UsageTermDimension, TermPolicyState>
                { [UsageTermDimension.AiTrainingUse] = Prohibited }),
        })
        {
            var edited = Assert.Single(RightsCreditAggregator.Aggregate([a], [edit]));
            var merged = Assert.Single(RightsCreditAggregator.AggregateRecords([edited, b]));
            if (edit.TermOverrides is null)
            {
                Check(merged, Conditional);
            }
            else
            {
                Assert.Equal(Prohibited, merged.Terms.AiTrainingUse);
                Assert.Equal(Conditional, merged.Terms.CreditRequired);
                Assert.Single(merged.Notices, n => n.Code == RightsNoticeCodes.CreditRequired);
                Assert.Contains("[禁止AI训练 / 必须署名]", RightsExportFormatter.ExportCredits([merged]).Content);
            }
        }

        var manual = Assert.Single(RightsCreditAggregator.Aggregate([a],
            [new AssetRightsOverride(Key, TermOverrides: new Dictionary<UsageTermDimension, TermPolicyState>
                { [UsageTermDimension.CreditRequired] = Allowed })]));
        Check(Assert.Single(RightsCreditAggregator.AggregateRecords([manual, b])), Allowed);
        var combined = Assert.Single(RightsCreditAggregator.Aggregate([a, Input('U')]));
        Check(Assert.Single(RightsCreditAggregator.AggregateRecords([combined, b])), Conditional);
    }

    [Fact]
    public void ArchivedRecordWithoutFieldEvidenceUsesItsDeclaredOrigin()
    {
        var a = RightsRuleAnalyzer.Analyze(Input('U') with { TextSources = Input('a').TextSources });
        string json = System.Text.Json.JsonSerializer.Serialize(a);
        Assert.DoesNotContain("CreditOrigin", json);
        var archived = System.Text.Json.JsonSerializer.Deserialize<AssetRightsRecord>(json)!;
        var b = RightsRuleAnalyzer.Analyze(Input('B'));
        Check(Assert.Single(RightsCreditAggregator.AggregateRecords([archived, b])), Allowed);
        Check(Assert.Single(RightsCreditAggregator.AggregateRecords([a, b])), Conditional);
    }

    [Theory]
    [InlineData(Conditional, 'S')]
    [InlineData(Allowed, 'R')]
    public void ExistingDecisionAndSnapshotOutrankNewMetadata(TermPolicyState choice, char conflicting)
    {
        var manual = Assert.Single(RightsCreditAggregator.Aggregate([Input('U')],
            [new AssetRightsOverride(Key, Terms: new AssetUsageTerms(CreditRequired: choice))]));
        var automatic = RightsRuleAnalyzer.Analyze(Input(conflicting));
        foreach (var pair in new[] { new[] { automatic, manual }, new[] { manual, automatic } })
        {
            var preserved = Assert.Single(RightsCreditAggregator.AggregateRecords(pair));
            Check(preserved, choice);
            Assert.Same(manual.AutomaticSnapshot, preserved.AutomaticSnapshot);
        }
    }

    [Fact]
    public void OnlySupersededGeneratedCreditRemindersAreRemoved()
    {
        var higher = RightsRuleAnalyzer.Analyze(Input('S'));
        var lower = RightsRuleAnalyzer.Analyze(Input('B'));
        var independent = new AssetRightsNotice(RightsNoticeCodes.CreditRequired,
            RightsNoticeSeverity.Reminder, "Review the original wording.");
        var warning = new AssetRightsNotice(RightsNoticeCodes.UpstreamParseWarning,
            RightsNoticeSeverity.Info, "Additional evidence.");
        var mixed = lower with
        {
            Notices = [.. lower.Notices, independent, warning],
            Terms = lower.Terms with { AiTrainingUse = Prohibited },
        };
        var merged = Assert.Single(RightsCreditAggregator.AggregateRecords([mixed, higher]));
        Assert.Equal(Allowed, merged.Terms.CreditRequired);
        Assert.Equal(independent, Assert.Single(merged.Notices, n => n.Code == RightsNoticeCodes.CreditRequired));
        Assert.Contains(warning, merged.Notices);
        Assert.Equal(Prohibited, merged.Terms.AiTrainingUse);
        Assert.Contains(merged.Notices, n => n.Code == RightsNoticeCodes.AiTrainingUseProhibited);
        Assert.Equal(Conditional, lower.Terms.CreditRequired);
    }
}
