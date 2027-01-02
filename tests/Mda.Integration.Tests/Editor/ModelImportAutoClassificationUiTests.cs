// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Mda.App;
using Mda.App.Controls;
using Yukiori.Application;
using Yukiori.Core;
using Yukiori.Formats;
using Yukiori.ViewOutput;
using Xunit;

namespace Mda.Integration.Tests;

[Collection(QualityLoadingCollection.Name)]
public sealed class ModelImportAutoClassificationUiTests : IAsyncDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "mda-import-classify-ui-" + Guid.NewGuid().ToString("N"));
    private readonly HeadlessUnitTestSession _session = HeadlessTestHost.Start(QualityLoadingAppBuilder.BuildAvaloniaApp);
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task PresenterFormatsAllEvidenceCodesKindsConfidenceLevelsAndEdgeMetricsAcrossThreeLocales()
        => await _session.Dispatch(() =>
        {
            string previousLanguage = EditorLocalization.CurrentLanguage;
            string[] languages = ["zh-CN", "en", "ja"];
            PmxModelEvidenceCode[] allCodes = Enum.GetValues<PmxModelEvidenceCode>();
            PmxModelKind[] allKinds = Enum.GetValues<PmxModelKind>();
            PmxModelConfidenceLevel[] allLevels = Enum.GetValues<PmxModelConfidenceLevel>();
            float?[] metrics = [null, 0f, 0.5f, 1f, 15f, -0.2f, 120f, 0.04f, float.NaN, float.PositiveInfinity, float.NegativeInfinity];

            Assert.Equal(24, allCodes.Length);
            Assert.Equal(5, allKinds.Length);
            Assert.Equal(3, allLevels.Length);

            Assert.Equal(0, EditorModelClassificationPresenter.ConfidencePercent(-0.5f));
            Assert.Equal(0, EditorModelClassificationPresenter.ConfidencePercent(0f));
            Assert.Equal(85, EditorModelClassificationPresenter.ConfidencePercent(0.854f));
            Assert.Equal(100, EditorModelClassificationPresenter.ConfidencePercent(1.5f));
            Assert.Equal(0, EditorModelClassificationPresenter.ConfidencePercent(float.NaN));
            Assert.Equal(0, EditorModelClassificationPresenter.ConfidencePercent(float.PositiveInfinity));
            Assert.Equal(0, EditorModelClassificationPresenter.ConfidencePercent(float.NegativeInfinity));

            var kindTitlesByLanguage = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                foreach (string language in languages)
                {
                    EditorLocalization.SetLanguage(language);

                    foreach (PmxModelEvidenceCode code in allCodes)
                    {
                        foreach (float? metric in metrics)
                        {
                            string formatted = EditorModelClassificationPresenter.FormatReason(new PmxModelClassificationReason(code, metric));
                            AssertCleanLocalizedText(formatted, $"{language}/{code}/{metric}");
                        }
                    }

                    // Explicit unit regression assertions: PhysicsChainAccessory emits dynamic rigid-body count (Bodies),
                    // while CharacterRigidBodyRig emits distinct static-RB bone count (Bones).
                    string physicsChainFormatted = EditorModelClassificationPresenter.FormatReason(
                        new PmxModelClassificationReason(PmxModelEvidenceCode.PhysicsChainAccessory, 7f));
                    Assert.Contains(
                        EditorLocalization.Format("Mda.Text.Context.ImportClassifier.Unit.Bodies", 7),
                        physicsChainFormatted,
                        StringComparison.Ordinal);
                    Assert.DoesNotContain(
                        EditorLocalization.Format("Mda.Text.Context.ImportClassifier.Unit.Bones", 7),
                        physicsChainFormatted,
                        StringComparison.Ordinal);

                    string rigidBodyRigFormatted = EditorModelClassificationPresenter.FormatReason(
                        new PmxModelClassificationReason(PmxModelEvidenceCode.CharacterRigidBodyRig, 12f));
                    Assert.Contains(
                        EditorLocalization.Format("Mda.Text.Context.ImportClassifier.Unit.Bones", 12),
                        rigidBodyRigFormatted,
                        StringComparison.Ordinal);
                    Assert.DoesNotContain(
                        EditorLocalization.Format("Mda.Text.Context.ImportClassifier.Unit.Bodies", 12),
                        rigidBodyRigFormatted,
                        StringComparison.Ordinal);

                    foreach (PmxModelConfidenceLevel level in allLevels)
                    {
                        string levelText = EditorModelClassificationPresenter.FormatConfidenceLevel(level);
                        AssertCleanLocalizedText(levelText, $"{language}/{level}");
                    }

                    foreach (PmxModelKind kind in allKinds)
                    {
                        string kindText = EditorModelClassificationPresenter.FormatKind(kind);
                        AssertCleanLocalizedText(kindText, $"{language}/{kind}");

                        foreach (float rawConfidence in new[] { -0.5f, 0.42f, 0.68f, 0.93f, 1.5f, float.NaN })
                        {
                            PmxModelConfidenceLevel level = rawConfidence switch
                            {
                                >= 0.80f => PmxModelConfidenceLevel.High,
                                >= 0.55f => PmxModelConfidenceLevel.Medium,
                                _ => PmxModelConfidenceLevel.Low
                            };
                            var classification = new PmxModelClassification(
                                kind,
                                PmxModelClassifier.ToSuggestedPurpose(kind),
                                rawConfidence,
                                level,
                                [
                                    new PmxModelClassificationReason(PmxModelEvidenceCode.OriginFloorDetected, 0f),
                                    new PmxModelClassificationReason(PmxModelEvidenceCode.NoCharacterSkeleton)
                                ]);

                            AssertCleanLocalizedText(EditorModelClassificationPresenter.FormatConfidenceBadge(classification), $"{language}/{kind}/badge");
                            AssertCleanLocalizedText(EditorModelClassificationPresenter.FormatBannerTitle(classification), $"{language}/{kind}/banner");
                            AssertCleanLocalizedText(EditorModelClassificationPresenter.FormatReasonsList(classification.Reasons), $"{language}/{kind}/reasonsList");
                            AssertCleanLocalizedText(EditorModelClassificationPresenter.FormatReasonsSummary(classification), $"{language}/{kind}/reasonsSummary");
                            AssertCleanLocalizedText(EditorModelClassificationPresenter.FormatPmmRowHint(classification), $"{language}/{kind}/pmmHint");
                            AssertCleanLocalizedText(EditorModelClassificationPresenter.FormatPmmRowTooltip(classification), $"{language}/{kind}/pmmTooltip");

                            string? skydomeNote = EditorModelClassificationPresenter.FormatSkydomeNote(classification);
                            if (kind == PmxModelKind.Skydome)
                                AssertCleanLocalizedText(skydomeNote!, $"{language}/skydomeNote");
                            else
                                Assert.Null(skydomeNote);
                        }
                    }

                    kindTitlesByLanguage[language] = EditorModelClassificationPresenter.FormatKind(PmxModelKind.IndoorEnvironment);
                    Assert.Equal(string.Empty, EditorModelClassificationPresenter.FormatReasonsList(null));
                    Assert.Equal(string.Empty, EditorModelClassificationPresenter.FormatReasonsList(Array.Empty<PmxModelClassificationReason>()));
                }

                Assert.NotEqual(kindTitlesByLanguage["zh-CN"], kindTitlesByLanguage["en"]);
                Assert.NotEqual(kindTitlesByLanguage["en"], kindTitlesByLanguage["ja"]);
                return true;
            }
            finally
            {
                EditorLocalization.SetLanguage(previousLanguage);
            }
        }, Token).WaitAsync(Timeout, Token);

    [Theory]
    [InlineData(PmxModelKind.Character, "角色", ModelRole.Character, null, false, false)]
    [InlineData(PmxModelKind.IndoorEnvironment, "Mda.Text.Context.Room.IndoorChoice", ModelRole.Environment, true, false, true)]
    [InlineData(PmxModelKind.OutdoorEnvironment, "Mda.Text.Context.Room.MmdEnvironmentChoice", ModelRole.Environment, false, false, false)]
    [InlineData(PmxModelKind.Skydome, "Mda.Text.Context.Room.MmdEnvironmentChoice", ModelRole.Environment, false, false, false)]
    [InlineData(PmxModelKind.Prop, "道具", ModelRole.Prop, null, false, false)]
    public async Task SingleFileImportDialogPreFillsAllFiveKindsAndShowsClassificationBannerInModernMode(
        PmxModelKind kind,
        string expectedRadioLabelKey,
        ModelRole expectedRole,
        bool? expectedIndoor,
        bool expectedPhysicalStage,
        bool expectOverheadLights)
        => await _session.Dispatch(async () =>
        {
            var owner = new Window { Width = 800, Height = 600 };
            owner.Show();
            try
            {
                var classification = SampleClassification(kind);
                Task<EditorModelImportOptions?> task = EditorDialogs.ChooseModelImportAsync(
                    owner, "sample.pmx", SceneLightingSnapshot.Empty, supportsPhysicalStage: true, classification);
                var dialog = await WaitForDialogAsync(owner);
                var controls = dialog.GetVisualDescendants().ToArray();

                var banner = Assert.Single(controls.OfType<Border>(), c => c.Name == "ImportClassificationBanner");
                Assert.True(banner.IsVisible);

                var headline = Assert.Single(controls.OfType<TextBlock>(), c => c.Name == "ImportClassificationHeadline");
                Assert.Equal(EditorModelClassificationPresenter.FormatBannerTitle(classification), headline.Text);

                var badge = Assert.Single(controls.OfType<TextBlock>(), c => c.Name == "ImportClassificationConfidenceBadge");
                Assert.Equal(EditorModelClassificationPresenter.FormatConfidenceBadge(classification), badge.Text);

                var reasons = Assert.Single(controls.OfType<TextBlock>(), c => c.Name == "ImportClassificationReasons");
                Assert.True(reasons.IsVisible);
                Assert.Equal(EditorModelClassificationPresenter.FormatReasonsSummary(classification), reasons.Text);

                var skydomeNote = controls.OfType<TextBlock>().SingleOrDefault(c => c.Name == "ImportClassificationSkydomeNote");
                if (kind == PmxModelKind.Skydome)
                {
                    Assert.NotNull(skydomeNote);
                    Assert.True(skydomeNote!.IsVisible);
                    Assert.Equal(EditorModelClassificationPresenter.FormatSkydomeNote(classification), skydomeNote.Text);
                }
                else
                {
                    Assert.True(skydomeNote is null || !skydomeNote.IsVisible);
                }

                var expectedRadio = Assert.Single(controls.OfType<RadioButton>(),
                    b => AutomationProperties.GetName(b) == EditorLocalization.Text(expectedRadioLabelKey));
                Assert.True(expectedRadio.IsChecked);

                if (kind == PmxModelKind.IndoorEnvironment)
                {
                    var physicalStageRadio = Assert.Single(controls.OfType<RadioButton>(),
                        b => AutomationProperties.GetName(b) == EditorLocalization.Text("Mda.Text.Context.Room.PhysicalStageChoice"));
                    Assert.NotEqual(true, physicalStageRadio.IsChecked);
                }

                var overheadPanel = Assert.Single(controls.OfType<Control>(), c => c.Name == "StageOverheadLightingPanel");
                Assert.Equal(expectOverheadLights, overheadPanel.IsVisible);
                if (expectOverheadLights)
                {
                    var autoLighting = Assert.Single(controls.OfType<RadioButton>(),
                        b => Equals(b.Content, EditorLocalization.Text("Mda.Text.Context.Room.AngledLighting")));
                    var noOverhead = Assert.Single(controls.OfType<RadioButton>(),
                        b => b.Name == "NoOverheadLightsOption");
                    Assert.True(autoLighting.IsChecked);
                    Assert.NotEqual(true, noOverhead.IsChecked);
                }

                var confirm = Assert.Single(controls.OfType<Button>(), b => b.Name == "ImportModelPurposeButton");
                Assert.True(confirm.IsEnabled);
                confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();

                EditorModelImportOptions? chosen = await task.WaitAsync(Timeout, Token);
                Assert.NotNull(chosen);
                Assert.Equal(new ModelPurpose(expectedRole, expectedIndoor, expectedPhysicalStage), chosen!.Purpose);
                Assert.Equal(expectOverheadLights, chosen.AddStageOverheadLights);
                Assert.Equal(expectOverheadLights, chosen.UseAngledStageKey);
                Assert.False(chosen.AddIndoorBasicLight);
                Assert.Null(chosen.PhysicalStageLightCount);
            }
            finally
            {
                CloseOwnedAndWindow(owner);
            }
            return true;
        }, Token).WaitAsync(TimeSpan.FromSeconds(25), Token);

    [Fact]
    public async Task SingleFileImportDialogSupportsUserOverridesAndNullClassificationFallback()
        => await _session.Dispatch(async () =>
        {
            var owner = new Window { Width = 800, Height = 600 };
            owner.Show();
            try
            {
                // Override pre-filled Prop -> Character.
                Task<EditorModelImportOptions?> overrideToCharacter = EditorDialogs.ChooseModelImportAsync(
                    owner, "override-char.pmx", SceneLightingSnapshot.Empty, supportsPhysicalStage: true, SampleClassification(PmxModelKind.Prop));
                var dialog1 = await WaitForDialogAsync(owner);
                var controls1 = dialog1.GetVisualDescendants().ToArray();
                var propRadio1 = Assert.Single(controls1.OfType<RadioButton>(), b => AutomationProperties.GetName(b) == EditorLocalization.Text("道具"));
                Assert.True(propRadio1.IsChecked);
                var charRadio1 = Assert.Single(controls1.OfType<RadioButton>(), b => AutomationProperties.GetName(b) == EditorLocalization.Text("角色"));
                charRadio1.IsChecked = true;
                var confirm1 = Assert.Single(controls1.OfType<Button>(), b => b.Name == "ImportModelPurposeButton");
                Assert.True(confirm1.IsEnabled);
                confirm1.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                EditorModelImportOptions? result1 = await overrideToCharacter.WaitAsync(Timeout, Token);
                Assert.NotNull(result1);
                Assert.Equal(new ModelPurpose(ModelRole.Character), result1!.Purpose);

                // Override pre-filled Prop -> PhysicalStage.
                Task<EditorModelImportOptions?> overrideToStage = EditorDialogs.ChooseModelImportAsync(
                    owner, "override-stage.pmx", SceneLightingSnapshot.Empty, supportsPhysicalStage: true, SampleClassification(PmxModelKind.Prop));
                var dialog2 = await WaitForDialogAsync(owner);
                var controls2 = dialog2.GetVisualDescendants().ToArray();
                var stageRadio2 = Assert.Single(controls2.OfType<RadioButton>(),
                    b => AutomationProperties.GetName(b) == EditorLocalization.Text("Mda.Text.Context.Room.PhysicalStageChoice"));
                stageRadio2.IsChecked = true;
                var overheadPanel2 = Assert.Single(controls2.OfType<Control>(), c => c.Name == "StageOverheadLightingPanel");
                Assert.True(overheadPanel2.IsVisible);
                var confirm2 = Assert.Single(controls2.OfType<Button>(), b => b.Name == "ImportModelPurposeButton");
                Assert.True(confirm2.IsEnabled);
                confirm2.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                EditorModelImportOptions? result2 = await overrideToStage.WaitAsync(Timeout, Token);
                Assert.NotNull(result2);
                Assert.Equal(new ModelPurpose(ModelRole.Environment, PhysicalStage: true), result2!.Purpose);

                // Null classification preserves backward compatibility: no radio checked, confirm disabled, no banner.
                Task<EditorModelImportOptions?> nullFallback = EditorDialogs.ChooseModelImportAsync(
                    owner, "manual.pmx", SceneLightingSnapshot.Empty, supportsPhysicalStage: true, classification: null);
                var dialog3 = await WaitForDialogAsync(owner);
                var controls3 = dialog3.GetVisualDescendants().ToArray();
                Assert.DoesNotContain(controls3, c => c.Name == "ImportClassificationBanner");
                var purposeRadios = controls3.OfType<RadioButton>().Where(r => r.GroupName == "ModelImportPurpose").ToArray();
                Assert.NotEmpty(purposeRadios);
                Assert.All(purposeRadios, r => Assert.NotEqual(true, r.IsChecked));
                var confirm3 = Assert.Single(controls3.OfType<Button>(), b => b.Name == "ImportModelPurposeButton");
                Assert.False(confirm3.IsEnabled);
                var cancel3 = Assert.Single(controls3.OfType<Button>(), b => b.IsCancel);
                cancel3.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Assert.Null(await nullFallback.WaitAsync(Timeout, Token));
            }
            finally
            {
                CloseOwnedAndWindow(owner);
            }
            return true;
        }, Token).WaitAsync(TimeSpan.FromSeconds(25), Token);

    [Fact]
    public async Task SingleFileImportDialogHandlesUnknownModelKindWithoutThrowing()
        => await _session.Dispatch(async () =>
        {
            var owner = new Window { Width = 800, Height = 600 };
            owner.Show();
            try
            {
                // Case 1: Unknown enum kind with null SuggestedPurpose -> opens cleanly, unselected, confirm disabled, user can pick manually.
                var unknownNullPurpose = new PmxModelClassification(
                    (PmxModelKind)99,
                    SuggestedPurpose: null!,
                    Confidence: 0.40f,
                    PmxModelConfidenceLevel.Low,
                    [new PmxModelClassificationReason(PmxModelEvidenceCode.NoCharacterSkeleton)]);
                Task<EditorModelImportOptions?> task1 = EditorDialogs.ChooseModelImportAsync(
                    owner, "unknown-null.pmx", SceneLightingSnapshot.Empty, supportsPhysicalStage: true, unknownNullPurpose);
                var dialog1 = await WaitForDialogAsync(owner);
                var controls1 = dialog1.GetVisualDescendants().ToArray();

                var banner1 = Assert.Single(controls1.OfType<Border>(), c => c.Name == "ImportClassificationBanner");
                Assert.True(banner1.IsVisible);
                var purposeRadios1 = controls1.OfType<RadioButton>().Where(r => r.GroupName == "ModelImportPurpose").ToArray();
                Assert.NotEmpty(purposeRadios1);
                Assert.All(purposeRadios1, r => Assert.NotEqual(true, r.IsChecked));
                var confirm1 = Assert.Single(controls1.OfType<Button>(), b => b.Name == "ImportModelPurposeButton");
                Assert.False(confirm1.IsEnabled);

                var propRadio1 = Assert.Single(purposeRadios1, b => AutomationProperties.GetName(b) == EditorLocalization.Text("道具"));
                propRadio1.IsChecked = true;
                Assert.True(confirm1.IsEnabled);
                confirm1.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                EditorModelImportOptions? result1 = await task1.WaitAsync(Timeout, Token);
                Assert.NotNull(result1);
                Assert.Equal(new ModelPurpose(ModelRole.Prop), result1!.Purpose);

                // Case 2: Unknown enum kind with Unspecified SuggestedPurpose (not in dialog choices) -> opens cleanly, unselected, confirm disabled.
                var unknownUnspecified = new PmxModelClassification(
                    (PmxModelKind)99,
                    new ModelPurpose(ModelRole.Unspecified),
                    Confidence: 0.35f,
                    PmxModelConfidenceLevel.Low,
                    Array.Empty<PmxModelClassificationReason>());
                Task<EditorModelImportOptions?> task2 = EditorDialogs.ChooseModelImportAsync(
                    owner, "unknown-unspecified.pmx", SceneLightingSnapshot.Empty, supportsPhysicalStage: true, unknownUnspecified);
                var dialog2 = await WaitForDialogAsync(owner);
                var controls2 = dialog2.GetVisualDescendants().ToArray();

                var purposeRadios2 = controls2.OfType<RadioButton>().Where(r => r.GroupName == "ModelImportPurpose").ToArray();
                Assert.All(purposeRadios2, r => Assert.NotEqual(true, r.IsChecked));
                var confirm2 = Assert.Single(controls2.OfType<Button>(), b => b.Name == "ImportModelPurposeButton");
                Assert.False(confirm2.IsEnabled);
                var cancel2 = Assert.Single(controls2.OfType<Button>(), b => b.IsCancel);
                cancel2.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Assert.Null(await task2.WaitAsync(Timeout, Token));

                // Case 3: Unknown enum kind with valid matching SuggestedPurpose -> pre-selects that purpose cleanly without throwing.
                var unknownWithCharacter = new PmxModelClassification(
                    (PmxModelKind)99,
                    new ModelPurpose(ModelRole.Character),
                    Confidence: 0.65f,
                    PmxModelConfidenceLevel.Medium,
                    Array.Empty<PmxModelClassificationReason>());
                Task<EditorModelImportOptions?> task3 = EditorDialogs.ChooseModelImportAsync(
                    owner, "unknown-character.pmx", SceneLightingSnapshot.Empty, supportsPhysicalStage: true, unknownWithCharacter);
                var dialog3 = await WaitForDialogAsync(owner);
                var controls3 = dialog3.GetVisualDescendants().ToArray();

                var charRadio3 = Assert.Single(controls3.OfType<RadioButton>(),
                    b => AutomationProperties.GetName(b) == EditorLocalization.Text("角色"));
                Assert.True(charRadio3.IsChecked);
                var confirm3 = Assert.Single(controls3.OfType<Button>(), b => b.Name == "ImportModelPurposeButton");
                Assert.True(confirm3.IsEnabled);
                confirm3.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                EditorModelImportOptions? result3 = await task3.WaitAsync(Timeout, Token);
                Assert.NotNull(result3);
                Assert.Equal(new ModelPurpose(ModelRole.Character), result3!.Purpose);
            }
            finally
            {
                CloseOwnedAndWindow(owner);
            }
            return true;
        }, Token).WaitAsync(TimeSpan.FromSeconds(25), Token);

    [Fact]
    public async Task ClassicIndoorImportAtActiveLightCapacitySkipsBasicLightAndWorkspaceGuardsDirectRequest()
        => await _session.Dispatch(async () =>
        {
            Directory.CreateDirectory(_directory);
            PmxModel propModel = CreatePropBoxModel("AnchorProp");
            PmxModel roomModel = CreateEnclosedRoomModel("ClassicFullRoom");
            string propPath = WritePmx("classic-anchor.pmx", propModel);
            string roomPath = WritePmx("classic-active-full-room.pmx", roomModel);

            NativeSceneLight[] activeLights = Enumerable.Range(0, SceneLightingSnapshot.MaxActiveLights)
                .Select(i => new NativeSceneLight(
                    Guid.NewGuid(), $"Active Light {i + 1}", SceneLightKind.Point,
                    new Vector3(i, 5f, 0f), Quaternion.Identity, Vector3.One,
                    Intensity: 1f, Range: 20f, Enabled: true, CastShadows: false))
                .ToArray();
            var fullActiveLighting = SceneLightingSnapshot.Empty.WithLights(activeLights);
            Assert.Equal(SceneLightingSnapshot.MaxActiveLights, fullActiveLighting.Lights.Count);
            Assert.True(fullActiveLighting.Lights.Count < SceneLightingSnapshot.MaxLights);
            Assert.Equal(0, EditorIndoorImportLighting.PhysicalStageCapacity(fullActiveLighting));

            EditorModelImportOptions? chosen;
            var owner = new Window { Width = 800, Height = 600 };
            owner.Show();
            try
            {
                Task<EditorModelImportOptions?> task = EditorDialogs.ChooseModelImportAsync(
                    owner, roomPath, fullActiveLighting, supportsPhysicalStage: false,
                    SampleClassification(PmxModelKind.IndoorEnvironment));
                var dialog = await WaitForDialogAsync(owner);
                var controls = dialog.GetVisualDescendants().ToArray();

                var indoorRadio = Assert.Single(controls.OfType<RadioButton>(),
                    b => AutomationProperties.GetName(b) == EditorLocalization.Text("Mda.Text.Context.Room.IndoorChoice"));
                Assert.True(indoorRadio.IsChecked);

                var note = Assert.Single(controls.OfType<TextBlock>(), c => c.Name == "IndoorImportLightingNote");
                Assert.True(note.IsVisible);
                Assert.Equal(EditorLocalization.Text("Mda.Text.Context.Room.LightsFullHelp"), note.Text);

                var confirm = Assert.Single(controls.OfType<Button>(), b => b.Name == "ImportModelPurposeButton");
                Assert.True(confirm.IsEnabled);
                Assert.Equal(EditorLocalization.Text("Mda.Text.Context.Room.ImportUsingLightsAction"), confirm.Content);
                confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();

                chosen = await task.WaitAsync(Timeout, Token);
            }
            finally
            {
                CloseOwnedAndWindow(owner);
            }

            Assert.NotNull(chosen);
            Assert.Equal(new ModelPurpose(ModelRole.Environment, EnvironmentIndoor: true), chosen!.Purpose);
            Assert.False(chosen.AddIndoorBasicLight);
            Assert.False(chosen.AddStageOverheadLights);

            using var workspace = new EditorProjectWorkspace(new NonModernTestEngine())
            {
                PackageCacheDirectory = Path.Combine(_directory, "cache-classic-active-full")
            };
            workspace.AddModel(propPath, EditorProjectWorkspace.CreateModelAsset(propModel, propPath, Token), ModelRole.Prop);
            workspace.EditLighting(new EditorLightingDraft(workspace.Session!.Lighting.WithLights(activeLights)));
            Assert.Equal(SceneLightingSnapshot.MaxActiveLights, workspace.Session.Lighting.Lights.Count);

            Guid importedRoomId = workspace.AddModel(roomPath,
                EditorProjectWorkspace.CreateModelAsset(roomModel, roomPath, Token), chosen);
            Assert.Equal(new ModelPurpose(ModelRole.Environment, EnvironmentIndoor: true),
                workspace.Session.GetModelPurpose(importedRoomId));
            Assert.Equal(SceneLightingSnapshot.MaxActiveLights, workspace.Session.Lighting.Lights.Count);

            var secondAsset = EditorProjectWorkspace.CreateModelAsset(roomModel, roomPath, Token);
            var ex = Assert.Throws<InvalidOperationException>(() => workspace.AddModel(roomPath, secondAsset,
                new EditorModelImportOptions(new ModelPurpose(ModelRole.Environment, EnvironmentIndoor: true),
                    AddIndoorBasicLight: true, AddStageOverheadLights: false)));
            Assert.Equal(EditorLocalization.Text("Mda.Text.Context.Room.LightsChanged"), ex.Message);

            return true;
        }, Token).WaitAsync(TimeSpan.FromSeconds(25), Token);

    [Fact]
    public async Task SingleFileImportDialogModernIndoorOverheadLightingOptionsAndClassicFallback()
        => await _session.Dispatch(async () =>
        {
            var owner = new Window { Width = 800, Height = 600 };
            owner.Show();
            try
            {
                var indoorClassification = SampleClassification(PmxModelKind.IndoorEnvironment);

                var uniformTask = EditorDialogs.ChooseModelImportAsync(
                    owner, "indoor-uniform.pmx", SceneLightingSnapshot.Empty, supportsPhysicalStage: true, indoorClassification);
                var uniformDialog = await WaitForDialogAsync(owner);
                var uniform = Assert.Single(uniformDialog.GetVisualDescendants().OfType<RadioButton>(),
                    b => Equals(b.Content, EditorLocalization.Text("Mda.Text.Context.Room.AutomaticOverheadLights")));
                Assert.NotEqual(true, uniform.IsChecked);
                uniform.IsChecked = true;
                Assert.Equal(EditorLocalization.Text("Mda.Text.Context.Room.AutomaticOverheadLightsHelp"),
                    AutomationProperties.GetHelpText(uniform));
                var uniformConfirm = Assert.Single(uniformDialog.GetVisualDescendants().OfType<Button>(),
                    b => b.Name == "ImportModelPurposeButton");
                Assert.True(uniformConfirm.IsEnabled);
                uniformConfirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                var uniformResult = await uniformTask.WaitAsync(Timeout, Token);
                Assert.NotNull(uniformResult);
                Assert.True(uniformResult.AddStageOverheadLights);
                Assert.False(uniformResult.UseAngledStageKey);
                Assert.Null(uniformResult.PhysicalStageLightCount);

                // Modern Indoor + ManualOverheadLights (count = 2, intensity = 4.5).
                Task<EditorModelImportOptions?> manualTask = EditorDialogs.ChooseModelImportAsync(
                    owner, "indoor-manual.pmx", SceneLightingSnapshot.Empty, supportsPhysicalStage: true, indoorClassification);
                var manualDialog = await WaitForDialogAsync(owner);
                var manualControls = manualDialog.GetVisualDescendants().ToArray();
                var manualRadio = Assert.Single(manualControls.OfType<RadioButton>(),
                    b => Equals(b.Content, EditorLocalization.Text("Mda.Text.Context.Room.ManualOverheadLights")));
                manualRadio.IsChecked = true;
                var countInput = Assert.Single(manualControls.OfType<EditorNumericUpDown>(), c => c.Name == "PhysicalStageLightCount");
                var intensityInput = Assert.Single(manualControls.OfType<EditorNumericUpDown>(), c => c.Name == "PhysicalStageLightIntensity");
                countInput.Text = 2.ToString(countInput.NumberFormat);
                intensityInput.Text = 4.5m.ToString(intensityInput.NumberFormat);
                var manualConfirm = Assert.Single(manualControls.OfType<Button>(), b => b.Name == "ImportModelPurposeButton");
                Assert.True(manualConfirm.IsEnabled);
                manualConfirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();

                EditorModelImportOptions? manualResult = await manualTask.WaitAsync(Timeout, Token);
                Assert.NotNull(manualResult);
                Assert.Equal(new ModelPurpose(ModelRole.Environment, EnvironmentIndoor: true), manualResult!.Purpose);
                Assert.True(manualResult.AddStageOverheadLights);
                Assert.False(manualResult.UseAngledStageKey);
                Assert.False(manualResult.AddIndoorBasicLight);
                Assert.Equal(2, manualResult.PhysicalStageLightCount);
                Assert.Equal(4.5f, manualResult.PhysicalStageLightIntensity);

                // Modern Indoor + invalid manual count -> NoOverheadLightsOption recovers confirm readiness and opts out.
                Task<EditorModelImportOptions?> noneTask = EditorDialogs.ChooseModelImportAsync(
                    owner, "indoor-none.pmx", SceneLightingSnapshot.Empty, supportsPhysicalStage: true, indoorClassification);
                var noneDialog = await WaitForDialogAsync(owner);
                var noneControls = noneDialog.GetVisualDescendants().ToArray();
                var manualRadio2 = Assert.Single(noneControls.OfType<RadioButton>(),
                    b => Equals(b.Content, EditorLocalization.Text("Mda.Text.Context.Room.ManualOverheadLights")));
                var noOverheadRadio = Assert.Single(noneControls.OfType<RadioButton>(),
                    b => b.Name == "NoOverheadLightsOption");
                var countInput2 = Assert.Single(noneControls.OfType<EditorNumericUpDown>(), c => c.Name == "PhysicalStageLightCount");
                var noneConfirm = Assert.Single(noneControls.OfType<Button>(), b => b.Name == "ImportModelPurposeButton");
                manualRadio2.IsChecked = true;
                countInput2.Text = "";
                Assert.False(noneConfirm.IsEnabled);
                noOverheadRadio.IsChecked = true;
                Assert.True(noneConfirm.IsEnabled);
                noneConfirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();

                EditorModelImportOptions? noneResult = await noneTask.WaitAsync(Timeout, Token);
                Assert.NotNull(noneResult);
                Assert.Equal(new ModelPurpose(ModelRole.Environment, EnvironmentIndoor: true), noneResult!.Purpose);
                Assert.False(noneResult.AddStageOverheadLights);
                Assert.False(noneResult.AddIndoorBasicLight);
                Assert.Equal(0, noneResult.PhysicalStageLightCount);

                // Classic mode (supportsPhysicalStage: false) + IndoorEnvironment -> legacy basic light note, no overhead panel.
                Task<EditorModelImportOptions?> classicTask = EditorDialogs.ChooseModelImportAsync(
                    owner, "indoor-classic.pmx", SceneLightingSnapshot.Empty, supportsPhysicalStage: false, indoorClassification);
                var classicDialog = await WaitForDialogAsync(owner);
                var classicControls = classicDialog.GetVisualDescendants().ToArray();
                var classicIndoorRadio = Assert.Single(classicControls.OfType<RadioButton>(),
                    b => AutomationProperties.GetName(b) == EditorLocalization.Text("Mda.Text.Context.Room.IndoorChoice"));
                Assert.True(classicIndoorRadio.IsChecked);
                var classicOverheadPanel = classicControls.OfType<Control>().SingleOrDefault(c => c.Name == "StageOverheadLightingPanel");
                Assert.True(classicOverheadPanel is null || !classicOverheadPanel.IsEffectivelyVisible);
                var indoorNote = Assert.Single(classicControls.OfType<TextBlock>(), c => c.Name == "IndoorImportLightingNote");
                Assert.True(indoorNote.IsVisible);
                var classicConfirm = Assert.Single(classicControls.OfType<Button>(), b => b.Name == "ImportModelPurposeButton");
                Assert.True(classicConfirm.IsEnabled);
                classicConfirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();

                EditorModelImportOptions? classicResult = await classicTask.WaitAsync(Timeout, Token);
                Assert.NotNull(classicResult);
                Assert.Equal(new ModelPurpose(ModelRole.Environment, EnvironmentIndoor: true), classicResult!.Purpose);
                Assert.True(classicResult.AddIndoorBasicLight);
                Assert.False(classicResult.AddStageOverheadLights);
            }
            finally
            {
                CloseOwnedAndWindow(owner);
            }
            return true;
        }, Token).WaitAsync(TimeSpan.FromSeconds(25), Token);

    [Fact]
    public async Task OrdinaryIndoorStageAddModelSupportsAutoManualNoneLegacyValidationAndNonModernMode()
        => await _session.Dispatch(() =>
        {
            Directory.CreateDirectory(_directory);
            PmxModel roomModel = CreateEnclosedRoomModel("IndoorRoom");
            PmxModelClassification roomClassification = PmxModelClassifier.Classify(roomModel);
            Assert.Equal(PmxModelKind.IndoorEnvironment, roomClassification.Kind);
            Assert.Equal(new ModelPurpose(ModelRole.Environment, EnvironmentIndoor: true), roomClassification.SuggestedPurpose);

            string roomPath = WritePmx("indoor-room.pmx", roomModel);
            var indoorPurpose = new ModelPurpose(ModelRole.Environment, EnvironmentIndoor: true, PhysicalStage: false);

            // 1. Modern mode + automatic overhead lights (AddStageOverheadLights: true, count: null).
            using (var autoWorkspace = NewModernWorkspace("auto"))
            {
                SceneAnimationModelAsset asset = EditorProjectWorkspace.CreateModelAsset(roomModel, roomPath, Token);
                Guid stageId = autoWorkspace.AddModel(roomPath, asset,
                    new EditorModelImportOptions(indoorPurpose, AddStageOverheadLights: true, PhysicalStageLightCount: null),
                    new Vector3(0, 4, 0));

                var session = autoWorkspace.Session!;
                Assert.Equal(indoorPurpose, session.GetModelPurpose(stageId));
                var lights = session.Lighting.Lights;
                Assert.NotEmpty(lights);
                Assert.All(lights, light =>
                {
                    Assert.Equal(SceneLightKind.Area, light.Kind);
                    Assert.True(light.IsAutoGeneratedPhysicalStage);
                    Assert.NotNull(light.Parent);
                    Assert.Equal(stageId, light.Parent!.ObjectId);
                    Assert.Null(light.Parent.BoneIndex);
                    Assert.NotNull(light.Receivers);
                    Assert.Equal(SceneLightReceiverMode.StageAndCharacters, light.Receivers!.Mode);
                    Assert.True(light.Receivers.Affects(stageId));
                    Assert.InRange(light.Position.Y, 0.1f, 23.99f);
                });
            }

            // 2. Modern mode + manual overhead lights (count: 2, intensity: 4.25f) + group.
            using (var manualWorkspace = NewModernWorkspace("manual"))
            {
                SceneAnimationModelAsset asset = EditorProjectWorkspace.CreateModelAsset(roomModel, roomPath, Token);
                Guid stageId = manualWorkspace.AddModel(roomPath, asset,
                    new EditorModelImportOptions(indoorPurpose, AddStageOverheadLights: true,
                        PhysicalStageLightCount: 2, PhysicalStageLightIntensity: 4.25f),
                    new Vector3(0, 4, 0));

                var lighting = manualWorkspace.Session!.Lighting;
                Assert.Equal(2, lighting.Lights.Count);
                var group = Assert.Single(lighting.Groups);
                Assert.All(lighting.Lights, light =>
                {
                    Assert.Equal(SceneLightKind.Area, light.Kind);
                    Assert.Equal(4.25f, light.Intensity);
                    Assert.True(light.IsAutoGeneratedPhysicalStage);
                    Assert.Equal(stageId, light.Parent!.ObjectId);
                    Assert.Equal(group.Id, light.GroupId);
                });
            }

            // 3. Modern mode + opt-out (no lights).
            using (var noneWorkspace = NewModernWorkspace("none"))
            {
                SceneAnimationModelAsset asset = EditorProjectWorkspace.CreateModelAsset(roomModel, roomPath, Token);
                noneWorkspace.AddModel(roomPath, asset,
                    new EditorModelImportOptions(indoorPurpose, AddIndoorBasicLight: false,
                        PhysicalStageLightCount: 0, AddStageOverheadLights: false));
                Assert.Empty(noneWorkspace.Session!.Lighting.Lights);
            }

            // 4. Programmatic legacy AddIndoorBasicLight: true -> 1 Point light with IsAutoGeneratedPhysicalStage == false.
            using (var legacyWorkspace = NewModernWorkspace("legacy"))
            {
                SceneAnimationModelAsset asset = EditorProjectWorkspace.CreateModelAsset(roomModel, roomPath, Token);
                legacyWorkspace.AddModel(roomPath, asset,
                    new EditorModelImportOptions(indoorPurpose, AddIndoorBasicLight: true, AddStageOverheadLights: false));
                var light = Assert.Single(legacyWorkspace.Session!.Lighting.Lights);
                Assert.Equal(SceneLightKind.Point, light.Kind);
                Assert.False(light.IsAutoGeneratedPhysicalStage);
            }

            // 5. Validation rejections for invalid import option combinations.
            using (var validationWorkspace = NewModernWorkspace("validation"))
            {
                SceneAnimationModelAsset asset = EditorProjectWorkspace.CreateModelAsset(roomModel, roomPath, Token);
                Assert.Throws<ArgumentException>(() => validationWorkspace.AddModel(roomPath, asset,
                    new EditorModelImportOptions(indoorPurpose, AddIndoorBasicLight: true, AddStageOverheadLights: true)));
                Assert.Throws<ArgumentException>(() => validationWorkspace.AddModel(roomPath, asset,
                    new EditorModelImportOptions(new ModelPurpose(ModelRole.Character), AddStageOverheadLights: true)));
                Assert.Throws<ArgumentException>(() => validationWorkspace.AddModel(roomPath, asset,
                    new EditorModelImportOptions(new ModelPurpose(ModelRole.Environment, EnvironmentIndoor: false), AddStageOverheadLights: true)));
                Assert.Throws<ArgumentException>(() => validationWorkspace.AddModel(roomPath, asset,
                    new EditorModelImportOptions(new ModelPurpose(ModelRole.Prop), AddStageOverheadLights: true)));
                Assert.False(EditorIndoorImportLighting.IsStageOverheadLightEligible(new ModelPurpose(ModelRole.Character, PhysicalStage: true)));
                Assert.False(EditorIndoorImportLighting.IsStageOverheadLightEligible(new ModelPurpose(ModelRole.Prop, PhysicalStage: true)));
                Assert.True(EditorIndoorImportLighting.IsStageOverheadLightEligible(new ModelPurpose(ModelRole.Environment, EnvironmentIndoor: true)));
                Assert.True(EditorIndoorImportLighting.IsStageOverheadLightEligible(new ModelPurpose(ModelRole.Environment, PhysicalStage: true)));
                Assert.Throws<ArgumentException>(() => validationWorkspace.AddModel(roomPath, asset,
                    new EditorModelImportOptions(new ModelPurpose(ModelRole.Character, PhysicalStage: true), AddStageOverheadLights: true)));
            }

            // 6. Non-Modern (Classic-style engine without D3D9 GPU) skips Modern area lights and supports basic Point light.
            using (var nonModernBasic = new EditorProjectWorkspace(new NonModernTestEngine())
            {
                PackageCacheDirectory = Path.Combine(_directory, "cache-nonmodern-basic")
            })
            {
                SceneAnimationModelAsset asset = EditorProjectWorkspace.CreateModelAsset(roomModel, roomPath, Token);
                nonModernBasic.AddModel(roomPath, asset,
                    new EditorModelImportOptions(indoorPurpose, AddIndoorBasicLight: true, AddStageOverheadLights: false));
                var point = Assert.Single(nonModernBasic.Session!.Lighting.Lights);
                Assert.Equal(SceneLightKind.Point, point.Kind);
                Assert.False(point.IsAutoGeneratedPhysicalStage);
                Assert.Equal(0, nonModernBasic.RegeneratePhysicalStageLights());
            }

            using (var nonModernOverhead = new EditorProjectWorkspace(new NonModernTestEngine())
            {
                PackageCacheDirectory = Path.Combine(_directory, "cache-nonmodern-overhead")
            })
            {
                SceneAnimationModelAsset asset = EditorProjectWorkspace.CreateModelAsset(roomModel, roomPath, Token);
                nonModernOverhead.AddModel(roomPath, asset,
                    new EditorModelImportOptions(indoorPurpose, AddIndoorBasicLight: false, AddStageOverheadLights: true));
                Assert.Empty(nonModernOverhead.Session!.Lighting.Lights);
                Assert.Equal(0, nonModernOverhead.RegeneratePhysicalStageLights());
            }

            return true;
        }, Token).WaitAsync(TimeSpan.FromSeconds(25), Token);

    [Fact]
    public async Task RegenerateStageLightsAndInspectorVisibilityCoverOrdinaryIndoorMixedAndNonStageScenes()
        => await _session.Dispatch(() =>
        {
            Directory.CreateDirectory(_directory);
            PmxModel roomModel = CreateEnclosedRoomModel("IndoorStage");
            PmxModel secondRoomModel = CreateEnclosedRoomModel("PhysicalStage");
            PmxModel characterModel = CreateHumanoidCharacterModel("Actor");
            PmxModel outdoorModel = CreateOutdoorGroundModel("OutdoorGround");

            string roomPath = WritePmx("regen-indoor.pmx", roomModel);
            string secondRoomPath = WritePmx("regen-physical.pmx", secondRoomModel);
            string characterPath = WritePmx("regen-actor.pmx", characterModel);
            string outdoorPath = WritePmx("regen-outdoor.pmx", outdoorModel);

            Assert.Equal(PmxModelKind.Character, PmxModelClassifier.Classify(characterModel).Kind);
            Assert.Equal(PmxModelKind.OutdoorEnvironment, PmxModelClassifier.Classify(outdoorModel).Kind);
            Assert.False(EditorWindow.HasAutoStageLightingModels(null));

            // 1. Ordinary IndoorEnvironment: HasAutoStageLightingModels == true, HasPhysicalStageMaterial == false,
            //    inspector button visibility tracks Modern mode + stage presence, and regenerate preserves manual + duplicated lights.
            using (var workspace = NewModernWorkspace("regen-indoor"))
            {
                var indoorPurpose = new ModelPurpose(ModelRole.Environment, EnvironmentIndoor: true, PhysicalStage: false);
                Guid indoorId = workspace.AddModel(roomPath,
                    EditorProjectWorkspace.CreateModelAsset(roomModel, roomPath, Token),
                    new EditorModelImportOptions(indoorPurpose, AddStageOverheadLights: true, PhysicalStageLightCount: 2),
                    new Vector3(0, 4, 0));

                Assert.True(EditorWindow.HasAutoStageLightingModels(workspace.Session));
                Assert.False(EditorWindow.HasPhysicalStageMaterial(workspace.Session));

                // Verify EditorLightInspector regenerate button visibility across Modern/Classic and stage presence.
                var inspector = new EditorLightInspector();
                inspector.SetLighting(workspace.Session!.Lighting, null, workspace.DocumentId);
                var host = new Window { Width = 360, Height = 720, Content = inspector };
                host.Show();
                try
                {
                    var regenButton = inspector.FindControl<Button>("RegeneratePhysicalStageLightsButton")!;
                    var angledButton = inspector.FindControl<Button>("RegenerateAngledLightsButton")!;

                    inspector.UseWorkspaceBrowser(true);
                    inspector.SetHasPhysicalStageModels(EditorWindow.HasAutoStageLightingModels(workspace.Session));
                    Pump(host);
                    Assert.True(regenButton.IsEffectivelyVisible);
                    Assert.True(angledButton.IsEffectivelyVisible);

                    inspector.SetHasPhysicalStageModels(false);
                    Pump(host);
                    Assert.False(regenButton.IsEffectivelyVisible);
                    Assert.False(angledButton.IsEffectivelyVisible);

                    inspector.SetHasPhysicalStageModels(true);
                    inspector.UseWorkspaceBrowser(false);
                    Pump(host);
                    Assert.False(regenButton.IsEffectivelyVisible);
                    Assert.False(angledButton.IsEffectivelyVisible);

                    inspector.UseWorkspaceBrowser(true);
                    Pump(host);
                    Assert.True(regenButton.IsEffectivelyVisible);
                    Assert.True(angledButton.IsEffectivelyVisible);
                }
                finally
                {
                    host.Close();
                    Dispatcher.UIThread.RunJobs();
                }

                var initialAutoLights = workspace.Session.Lighting.Lights.Where(l => l.IsAutoGeneratedPhysicalStage).ToArray();
                Assert.NotEmpty(initialAutoLights);
                var initialAutoIds = initialAutoLights.Select(l => l.Id).ToHashSet();

                var manualPoint = new NativeSceneLight(
                    Guid.NewGuid(), "Manual Accent Point", SceneLightKind.Point,
                    new Vector3(3, 6, -4), Quaternion.Identity, Vector3.One,
                    Intensity: 1.75f, Range: 30f, Enabled: true, CastShadows: false,
                    IsAutoGeneratedPhysicalStage: false);
                var duplicatedStageLight = initialAutoLights[0] with
                {
                    Id = Guid.NewGuid(),
                    Name = "Duplicated Stage Panel",
                    GroupId = null,
                    IsAutoGeneratedPhysicalStage = false
                };

                var beforeRegenSnapshot = workspace.Session.Lighting.WithLights(
                    workspace.Session.Lighting.Lights.Concat(new[] { manualPoint, duplicatedStageLight }));
                workspace.EditLighting(new EditorLightingDraft(beforeRegenSnapshot));

                int regenerated = workspace.RegeneratePhysicalStageLights(new Vector3(0, 4, 0));
                Assert.True(regenerated >= 1);

                var afterLights = workspace.Session.Lighting.Lights;
                Assert.DoesNotContain(afterLights, l => initialAutoIds.Contains(l.Id));
                var newAutoLights = afterLights.Where(l => l.IsAutoGeneratedPhysicalStage).ToArray();
                Assert.Equal(regenerated, newAutoLights.Length);
                Assert.All(newAutoLights, l =>
                {
                    Assert.Equal(SceneLightKind.Area, l.Kind);
                    Assert.Equal(indoorId, l.Parent!.ObjectId);
                });
                Assert.Equal(manualPoint, Assert.Single(afterLights, l => l.Id == manualPoint.Id));
                Assert.Equal(duplicatedStageLight, Assert.Single(afterLights, l => l.Id == duplicatedStageLight.Id));

                // Undo restores previous lights, Redo re-applies regenerated lights.
                Assert.True(workspace.Undo());
                Assert.Equal(beforeRegenSnapshot.Lights, workspace.Session.Lighting.Lights);
                Assert.True(workspace.Redo());
                Assert.Equal(afterLights, workspace.Session.Lighting.Lights);
                Assert.True(workspace.RegeneratePhysicalStageLights(new(0, 4, 0), useAngledKey: true) >= 2);
                var angled = workspace.Session.Lighting.Lights;
                Assert.Contains(angled, l => l.Kind == SceneLightKind.Spot && l.IsAutoGeneratedPhysicalStage && l.CastShadows);
                Assert.Contains(manualPoint, angled);
                Assert.Contains(duplicatedStageLight, angled);
            }

            // 2. Mixed project (ordinary IndoorEnvironment + PhysicalStage): Regenerate updates BOTH stages and preserves manual light.
            using (var mixedWorkspace = NewModernWorkspace("regen-mixed"))
            {
                Guid indoorId = mixedWorkspace.AddModel(roomPath,
                    EditorProjectWorkspace.CreateModelAsset(roomModel, roomPath, Token),
                    new EditorModelImportOptions(new ModelPurpose(ModelRole.Environment, EnvironmentIndoor: true), AddStageOverheadLights: true, PhysicalStageLightCount: 1),
                    new Vector3(0, 4, 0));
                Guid physicalId = mixedWorkspace.AddModel(secondRoomPath,
                    EditorProjectWorkspace.CreateModelAsset(secondRoomModel, secondRoomPath, Token),
                    new EditorModelImportOptions(new ModelPurpose(ModelRole.Environment, PhysicalStage: true), AddStageOverheadLights: true, PhysicalStageLightCount: 1),
                    new Vector3(0, 4, 0));

                Assert.True(EditorWindow.HasAutoStageLightingModels(mixedWorkspace.Session));
                Assert.True(EditorWindow.HasPhysicalStageMaterial(mixedWorkspace.Session));

                var manualKeep = new NativeSceneLight(
                    Guid.NewGuid(), "Mixed Manual Light", SceneLightKind.Point,
                    new Vector3(0, 5, 0), Quaternion.Identity, Vector3.One,
                    Intensity: 1.2f, Range: 25f, IsAutoGeneratedPhysicalStage: false);
                var preMixedAutoIds = mixedWorkspace.Session!.Lighting.Lights
                    .Where(l => l.IsAutoGeneratedPhysicalStage)
                    .Select(l => l.Id)
                    .ToHashSet();
                Assert.NotEmpty(preMixedAutoIds);

                mixedWorkspace.EditLighting(new EditorLightingDraft(
                    mixedWorkspace.Session.Lighting.WithLights(mixedWorkspace.Session.Lighting.Lights.Append(manualKeep))));

                int regeneratedMixed = mixedWorkspace.RegeneratePhysicalStageLights(new Vector3(0, 4, 0));
                Assert.True(regeneratedMixed >= 2);

                var mixedLights = mixedWorkspace.Session.Lighting.Lights;
                Assert.DoesNotContain(mixedLights, l => preMixedAutoIds.Contains(l.Id));
                Assert.Contains(mixedLights, l => l.IsAutoGeneratedPhysicalStage && l.Parent?.ObjectId == indoorId);
                Assert.Contains(mixedLights, l => l.IsAutoGeneratedPhysicalStage && l.Parent?.ObjectId == physicalId);
                Assert.Equal(manualKeep, Assert.Single(mixedLights, l => l.Id == manualKeep.Id));
            }

            // 3. Non-stage scenes (Character only / OutdoorEnvironment only) are NOT eligible for auto stage lighting.
            using (var charOnly = NewModernWorkspace("regen-char-only"))
            {
                charOnly.AddModel(characterPath,
                    EditorProjectWorkspace.CreateModelAsset(characterModel, characterPath, Token),
                    new EditorModelImportOptions(new ModelPurpose(ModelRole.Character), AddCharacterFillLight: false));
                Assert.False(EditorWindow.HasAutoStageLightingModels(charOnly.Session));
                Assert.Equal(0, charOnly.RegeneratePhysicalStageLights());
            }

            using (var outdoorOnly = NewModernWorkspace("regen-outdoor-only"))
            {
                outdoorOnly.AddModel(outdoorPath,
                    EditorProjectWorkspace.CreateModelAsset(outdoorModel, outdoorPath, Token),
                    new EditorModelImportOptions(new ModelPurpose(ModelRole.Environment, EnvironmentIndoor: false)));
                Assert.False(EditorWindow.HasAutoStageLightingModels(outdoorOnly.Session));
                Assert.Equal(0, outdoorOnly.RegeneratePhysicalStageLights());
            }

            return true;
        }, Token).WaitAsync(TimeSpan.FromSeconds(25), Token);

    [Fact]
    public async Task EndToEndDroppedIndoorRoomDefaultsToAngledKeyAndCanReturnToUniformPanels()
        => await _session.Dispatch(async () =>
        {
            Directory.CreateDirectory(_directory);
            string roomPath = WritePmx("dropped-room.pmx", CreateEnclosedRoomModel("DroppedRoom"));
            var (window, shell) = CreateEditor();
            using (shell)
            try
            {
                Task<bool> importTask = window.ImportDroppedFilesAsync([roomPath]);
                var dialog = await WaitForDialogAsync(window);
                var controls = dialog.GetVisualDescendants().ToArray();

                var banner = Assert.Single(controls.OfType<Border>(), c => c.Name == "ImportClassificationBanner");
                Assert.True(banner.IsVisible);

                var indoorRadio = Assert.Single(controls.OfType<RadioButton>(),
                    b => AutomationProperties.GetName(b) == EditorLocalization.Text("Mda.Text.Context.Room.IndoorChoice"));
                Assert.True(indoorRadio.IsChecked);

                var physicalStageRadio = Assert.Single(controls.OfType<RadioButton>(),
                    b => AutomationProperties.GetName(b) == EditorLocalization.Text("Mda.Text.Context.Room.PhysicalStageChoice"));
                Assert.NotEqual(true, physicalStageRadio.IsChecked);

                var overheadPanel = Assert.Single(controls.OfType<Control>(), c => c.Name == "StageOverheadLightingPanel");
                Assert.True(overheadPanel.IsVisible);

                // Confirm directly without modifying any radio buttons.
                var confirm = Assert.Single(controls.OfType<Button>(), b => b.Name == "ImportModelPurposeButton");
                Assert.True(confirm.IsEffectivelyEnabled);
                confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();

                Assert.True(await importTask.WaitAsync(Timeout, Token));
                Dispatcher.UIThread.RunJobs();

                var session = shell.Workspace.Session!;
                var imported = Assert.Single(session.Objects);
                Assert.Equal(new ModelPurpose(ModelRole.Environment, EnvironmentIndoor: true, PhysicalStage: false),
                    session.GetModelPurpose(imported.Id));
                Assert.True(EditorWindow.HasAutoStageLightingModels(session));
                Assert.False(EditorWindow.HasPhysicalStageMaterial(session));
                var key = session.Lighting.Lights[0];
                Assert.Equal(SceneLightKind.Spot, key.Kind);
                Assert.True(key.CastShadows);
                Assert.True(key.Direction.X > 0 && key.Direction.Z > 0 && key.Direction.Y < 0);
                Assert.InRange(key.Position.Y, 0.01f, 23.99f);
                var fill = Assert.Single(session.Lighting.Lights, l => l.Kind == SceneLightKind.Area);
                Assert.False(fill.CastShadows);
                Assert.InRange(fill.Intensity, .01f, key.Intensity * .5f);
                Assert.All(session.Lighting.Lights, light =>
                {
                    Assert.True(light.IsAutoGeneratedPhysicalStage);
                    Assert.Equal(imported.Id, light.Parent!.ObjectId);
                    Assert.Equal(SceneLightReceiverMode.StageAndCharacters, light.Receivers!.Mode);
                });
                Assert.True(shell.Workspace.RegeneratePhysicalStageLights() > 0);
                Assert.All(session.Lighting.Lights, l => Assert.Equal(SceneLightKind.Area, l.Kind));
                Assert.True(shell.Workspace.Undo());
                Assert.Equal(key, session.Lighting.Lights[0]);
            }
            finally
            {
                CloseEditor(window);
            }
            return true;
        }, Token).WaitAsync(TimeSpan.FromSeconds(25), Token);

    [Fact]
    public async Task PmmImportWindowAutoClassifiesPreFillsRelocalizesInPlaceAndSupportsBatchApply()
        => await _session.Dispatch(async () =>
        {
            Directory.CreateDirectory(_directory);
            string previousLanguage = EditorLocalization.CurrentLanguage;

            PmxModel roomModel = CreateEnclosedRoomModel("PmmRoom");
            PmxModel propModel = CreatePropBoxModel("PmmProp");
            PmxModelClassification expectedRoomClass = PmxModelClassifier.Classify(roomModel);
            PmxModelClassification expectedPropClass = PmxModelClassifier.Classify(propModel);
            Assert.Equal(PmxModelKind.IndoorEnvironment, expectedRoomClass.Kind);
            Assert.Equal(PmxModelKind.Prop, expectedPropClass.Kind);

            string pmmPath = CreateDiskPmm("auto-classify.pmm",
                ("pmm-room.pmx", roomModel),
                ("pmm-prop.pmx", propModel));
            var plan = EditorProjectInterchange.PreparePmm(pmmPath, token: Token);
            Assert.True(plan.CanCommit);
            Assert.True(plan.HasUnconfirmedRoles);
            Assert.Equal(2, plan.Models.Count);

            var dialog = new EditorPmmImportWindow(plan);
            try
            {
                EditorLocalization.SetLanguage("zh-CN");
                dialog.Show();
                await dialog.AutoClassificationTask.WaitAsync(Timeout, Token);

                var rows = dialog.FindControl<StackPanel>("PmmModelRows")!;
                var role0 = FindRowControl<ComboBox>(rows, "PmmRole_0");
                var role1 = FindRowControl<ComboBox>(rows, "PmmRole_1");
                var hint0 = FindRowControl<TextBlock>(rows, "PmmAutoHint_0");
                var hint1 = FindRowControl<TextBlock>(rows, "PmmAutoHint_1");
                var confirm = dialog.FindControl<Button>("PmmConfirmImportButton")!;

                Assert.Equal(1, role0.SelectedIndex);
                Assert.Equal(3, role1.SelectedIndex);
                Assert.True(hint0.IsVisible);
                Assert.True(hint1.IsVisible);
                Assert.Equal(EditorModelClassificationPresenter.FormatPmmRowHint(expectedRoomClass), hint0.Text);
                Assert.Equal(EditorModelClassificationPresenter.FormatPmmRowHint(expectedPropClass), hint1.Text);
                Assert.Equal(EditorModelClassificationPresenter.FormatPmmRowTooltip(expectedRoomClass), ToolTip.GetTip(hint0));
                Assert.Equal(EditorModelClassificationPresenter.FormatPmmRowTooltip(expectedPropClass), ToolTip.GetTip(hint1));
                Assert.True(confirm.IsEnabled);

                string zhHint0 = hint0.Text!;
                string zhHint1 = hint1.Text!;

                // Live language switch: zh-CN -> en -> ja must relocalize hints & tooltips while preserving SelectedIndex.
                EditorLocalization.SetLanguage("en");
                Assert.Equal(1, role0.SelectedIndex);
                Assert.Equal(3, role1.SelectedIndex);
                Assert.Equal(EditorModelClassificationPresenter.FormatPmmRowHint(expectedRoomClass), hint0.Text);
                Assert.Equal(EditorModelClassificationPresenter.FormatPmmRowHint(expectedPropClass), hint1.Text);
                Assert.NotEqual(zhHint0, hint0.Text);
                Assert.NotEqual(zhHint1, hint1.Text);
                string enHint0 = hint0.Text!;

                EditorLocalization.SetLanguage("ja");
                Assert.Equal(1, role0.SelectedIndex);
                Assert.Equal(3, role1.SelectedIndex);
                Assert.Equal(EditorModelClassificationPresenter.FormatPmmRowHint(expectedRoomClass), hint0.Text);
                Assert.Equal(EditorModelClassificationPresenter.FormatPmmRowHint(expectedPropClass), hint1.Text);
                Assert.NotEqual(enHint0, hint0.Text);

                // Batch Apply overrides all rows cleanly.
                var batchBox = dialog.FindControl<ComboBox>("PmmBatchRoleBox")!;
                var batchApply = dialog.FindControl<Button>("PmmApplyBatchButton")!;
                Assert.Equal(5, batchBox.ItemCount);
                batchBox.SelectedIndex = 0;
                batchApply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(0, role0.SelectedIndex);
                Assert.Equal(0, role1.SelectedIndex);
            }
            finally
            {
                dialog.Close();
                Dispatcher.UIThread.RunJobs();
                EditorLocalization.SetLanguage(previousLanguage);
            }
            return true;
        }, Token).WaitAsync(TimeSpan.FromSeconds(25), Token);

    [Fact]
    public async Task PmmImportWindowRelinkReclassifiesUnlockedRowPreservesManualOverrideAndHandlesMissingFiles()
        => await _session.Dispatch(async () =>
        {
            Directory.CreateDirectory(_directory);
            PmxModel propA = CreatePropBoxModel("PropA");
            PmxModel propB = CreatePropBoxModel("PropB");
            PmxModel roomModel = CreateEnclosedRoomModel("RelinkedRoom");
            PmxModelClassification expectedRoomClass = PmxModelClassifier.Classify(roomModel);
            Assert.Equal(PmxModelKind.IndoorEnvironment, expectedRoomClass.Kind);

            string roomPath = WritePmx("relink-target-room.pmx", roomModel);

            // Part A: 2-model PMM (two props). Test relink on unlocked row vs manually locked row.
            string pmmTwoProps = CreateDiskPmm("two-props.pmm",
                ("prop-a.pmx", propA),
                ("prop-b.pmx", propB));
            var twoPropPlan = EditorProjectInterchange.PreparePmm(pmmTwoProps, token: Token);
            Assert.True(twoPropPlan.CanCommit);

            var dialog = new EditorPmmImportWindow(twoPropPlan);
            try
            {
                dialog.Show();
                await dialog.AutoClassificationTask.WaitAsync(Timeout, Token);

                var rows = dialog.FindControl<StackPanel>("PmmModelRows")!;
                Assert.Equal(3, FindRowControl<ComboBox>(rows, "PmmRole_0").SelectedIndex);
                Assert.Equal(3, FindRowControl<ComboBox>(rows, "PmmRole_1").SelectedIndex);

                // Row 0 was NOT manually overridden -> relinking to enclosed room must re-classify and pre-fill Indoor Stage (1).
                await RelinkRowAsync(dialog, rows, 0, roomPath);
                Assert.Equal(1, FindRowControl<ComboBox>(rows, "PmmRole_0").SelectedIndex);
                var hint0 = FindRowControl<TextBlock>(rows, "PmmAutoHint_0");
                Assert.True(hint0.IsVisible);
                Assert.Equal(EditorModelClassificationPresenter.FormatPmmRowHint(expectedRoomClass), hint0.Text);
                Assert.Equal(3, FindRowControl<ComboBox>(rows, "PmmRole_1").SelectedIndex);

                // Row 1 IS manually overridden to Character (0) -> relinking to enclosed room must preserve Character (0) while updating hint.
                FindRowControl<ComboBox>(rows, "PmmRole_1").SelectedIndex = 0;
                await RelinkRowAsync(dialog, rows, 1, roomPath);
                Assert.Equal(0, FindRowControl<ComboBox>(rows, "PmmRole_1").SelectedIndex);
                var hint1 = FindRowControl<TextBlock>(rows, "PmmAutoHint_1");
                Assert.True(hint1.IsVisible);
                Assert.Equal(EditorModelClassificationPresenter.FormatPmmRowHint(expectedRoomClass), hint1.Text);

                // Confirming preserves auto-reclassified row 0 and manually overridden row 1.
                var confirm = dialog.FindControl<Button>("PmmConfirmImportButton")!;
                Assert.True(confirm.IsEnabled);
                confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(new ModelPurpose(ModelRole.Environment, EnvironmentIndoor: true), dialog.ImportOptions.ModelPurposes[0]);
                Assert.Equal(new ModelPurpose(ModelRole.Character), dialog.ImportOptions.ModelPurposes[1]);
            }
            finally
            {
                dialog.Close();
                Dispatcher.UIThread.RunJobs();
            }

            // Part B: Missing-file row stays unselected with hidden hint and disabled confirm until relinked.
            string vanishedFileName = "vanished-model.pmx";
            string pmmMissing = CreateDiskPmm("missing-row.pmm", (vanishedFileName, propA));
            File.Delete(Path.Combine(_directory, vanishedFileName));

            var missingPlan = EditorProjectInterchange.PreparePmm(pmmMissing, token: Token);
            Assert.False(missingPlan.CanCommit);
            Assert.Single(missingPlan.UnresolvedAssets);

            var missingDialog = new EditorPmmImportWindow(missingPlan);
            try
            {
                missingDialog.Show();
                await missingDialog.AutoClassificationTask.WaitAsync(Timeout, Token);

                var rows = missingDialog.FindControl<StackPanel>("PmmModelRows")!;
                var role0 = FindRowControl<ComboBox>(rows, "PmmRole_0");
                var hint0 = FindRowControl<TextBlock>(rows, "PmmAutoHint_0");
                var confirm = missingDialog.FindControl<Button>("PmmConfirmImportButton")!;

                Assert.Equal(-1, role0.SelectedIndex);
                Assert.False(hint0.IsVisible);
                Assert.False(confirm.IsEnabled);

                // Relinking missing row to enclosed room auto-classifies and unlocks Confirm.
                await RelinkRowAsync(missingDialog, rows, 0, roomPath);
                Assert.Equal(1, FindRowControl<ComboBox>(rows, "PmmRole_0").SelectedIndex);
                Assert.True(FindRowControl<TextBlock>(rows, "PmmAutoHint_0").IsVisible);
                Assert.True(confirm.IsEnabled);
            }
            finally
            {
                missingDialog.Close();
                Dispatcher.UIThread.RunJobs();
            }
            return true;
        }, Token).WaitAsync(TimeSpan.FromSeconds(25), Token);

    private static void AssertCleanLocalizedText(string text, string context)
    {
        Assert.False(string.IsNullOrWhiteSpace(text), $"Expected non-empty localized text for {context}.");
        Assert.DoesNotContain("Mda.Text.", text, StringComparison.Ordinal);
        Assert.DoesNotContain("NaN", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Infinity", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\u221E", text, StringComparison.Ordinal);
    }

    private static PmxModelClassification SampleClassification(PmxModelKind kind)
    {
        IReadOnlyList<PmxModelClassificationReason> reasons = kind switch
        {
            PmxModelKind.Character =>
            [
                new(PmxModelEvidenceCode.CoreHumanoidSkeleton, 16f),
                new(PmxModelEvidenceCode.LimbIkChains, 2f)
            ],
            PmxModelKind.IndoorEnvironment =>
            [
                new(PmxModelEvidenceCode.CeilingEnclosureHigh, 0.95f),
                new(PmxModelEvidenceCode.OriginFloorDetected, 0f)
            ],
            PmxModelKind.OutdoorEnvironment =>
            [
                new(PmxModelEvidenceCode.OpenSkyOverhead, 0.94f),
                new(PmxModelEvidenceCode.LargeWalkableStageFootprint, 200f)
            ],
            PmxModelKind.Skydome =>
            [
                new(PmxModelEvidenceCode.RadialDomeGeometry, 0.02f),
                new(PmxModelEvidenceCode.InwardFacingShell, 0.98f)
            ],
            _ =>
            [
                new(PmxModelEvidenceCode.CompactObjectScale, 4f),
                new(PmxModelEvidenceCode.NoCharacterSkeleton)
            ]
        };

        return new PmxModelClassification(
            kind,
            PmxModelClassifier.ToSuggestedPurpose(kind),
            Confidence: 0.92f,
            PmxModelConfidenceLevel.High,
            reasons);
    }

    private EditorProjectWorkspace NewModernWorkspace(string tag) => new()
    {
        PackageCacheDirectory = Path.Combine(_directory, "cache-" + tag)
    };

    private string WritePmx(string fileName, PmxModel model)
    {
        Directory.CreateDirectory(_directory);
        string path = Path.Combine(_directory, fileName);
        File.WriteAllBytes(path, PmxWriter.ToBytes(model));
        return path;
    }

    private string CreateDiskPmm(string pmmFileName, params (string ModelFileName, PmxModel Model)[] entries)
    {
        Directory.CreateDirectory(_directory);
        using var workspace = NewModernWorkspace("pmm-export-" + Path.GetFileNameWithoutExtension(pmmFileName));
        foreach (var (modelFileName, model) in entries)
        {
            string modelPath = WritePmx(modelFileName, model);
            Guid id = workspace.AddModel(modelPath,
                EditorProjectWorkspace.CreateModelAsset(model, modelPath, Token),
                ModelRole.Prop);
            workspace.CommitMotion(id, new VmdMotion
            {
                ModelName = model.Name,
                BoneKeyframes = [new() { BoneName = "root", Frame = 0 }]
            });
        }
        workspace.SetPhysicsBackend(ProjectPhysicsBackend.Bullet);
        string pmmPath = Path.Combine(_directory, pmmFileName);
        EditorProjectInterchange.ExportPmm(pmmPath, workspace.Session!, new PmmSessionExportOptions(), Token);
        return pmmPath;
    }

    private async Task RelinkRowAsync(EditorPmmImportWindow dialog, StackPanel rows, int modelIndex, string targetPath)
    {
        dialog.OpenFilePickerOverride = async _ =>
        {
            var file = await dialog.StorageProvider.TryGetFileFromPathAsync(new Uri(targetPath));
            Assert.NotNull(file);
            return [file!];
        };
        var button = FindRowControl<Button>(rows, $"PmmRepair_{modelIndex}");
        Assert.True(button.IsEffectivelyEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UntilAsync(() => rows.IsEnabled);
        await dialog.AutoClassificationTask.WaitAsync(Timeout, Token);
    }

    private static T FindRowControl<T>(StackPanel rows, string name) where T : Control =>
        Assert.Single(rows.GetVisualDescendants().OfType<T>(), control => control.Name == name);

    private (EditorWindow Window, EditorShellViewModel Shell) CreateEditor()
    {
        Directory.CreateDirectory(_directory);
        var preferences = new EditorPreferences
        {
            AutoSaveEnabled = false,
            RecoveryDirectory = Path.Combine(_directory, "recovery")
        };
        var window = new EditorWindow(false, preferences);
        var viewport = window.FindControl<EditorViewportHost>("SceneViewport")!;
        viewport.IsVisible = false;
        viewport.IsSuspended = true;
        var shell = new EditorShellViewModel();
        shell.Workspace.PackageCacheDirectory = Path.Combine(_directory, "editor-cache");
        window.DataContext = shell;
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, shell);
    }

    private static void CloseEditor(EditorWindow window)
    {
        window.DataContext = null;
        CloseOwnedAndWindow(window);
    }

    private static void CloseOwnedAndWindow(Window window)
    {
        foreach (var child in window.OwnedWindows.ToArray()) child.Close();
        window.Close();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Pump(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task<Window> WaitForDialogAsync(Window owner)
    {
        await UntilAsync(() => owner.OwnedWindows.Any(window => window.IsVisible));
        return Assert.Single(owner.OwnedWindows, window => window.IsVisible);
    }

    private static async Task UntilAsync(Func<bool> ready)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(Timeout);
        while (!ready())
        {
            await Task.Delay(10, timeout.Token);
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static PmxModel CreateEnclosedRoomModel(string name)
    {
        var vertices = new List<PmxVertex>();
        var faces = new List<PmxTriangle>();
        AddBox(vertices, faces, new Vector3(-30f, 0f, -30f), new Vector3(30f, 24f, 30f), outward: false);
        return BuildSyntheticModel(name, vertices, faces, PmxDrawModeFlags.BothFaces);
    }

    private static PmxModel CreatePropBoxModel(string name)
    {
        var vertices = new List<PmxVertex>();
        var faces = new List<PmxTriangle>();
        AddBox(vertices, faces, new Vector3(-2f, 0f, -2f), new Vector3(2f, 4f, 2f), outward: true);
        return BuildSyntheticModel(name, vertices, faces, PmxDrawModeFlags.None);
    }

    private static PmxModel CreateOutdoorGroundModel(string name)
    {
        var vertices = new List<PmxVertex>();
        var faces = new List<PmxTriangle>();
        AddQuad(vertices, faces,
            new Vector3(-100f, 0f, -100f),
            new Vector3(-100f, 0f, 100f),
            new Vector3(100f, 0f, 100f),
            new Vector3(100f, 0f, -100f),
            Vector3.UnitY);
        return BuildSyntheticModel(name, vertices, faces, PmxDrawModeFlags.None);
    }

    private static PmxModel CreateHumanoidCharacterModel(string name)
    {
        var vertices = new List<PmxVertex>();
        var faces = new List<PmxTriangle>();
        AddBox(vertices, faces, new Vector3(-3f, 0f, -2f), new Vector3(3f, 16f, 2f), outward: true);
        PmxBone[] bones =
        [
            SyntheticBone("全ての親", Vector3.Zero, -1),
            SyntheticBone("センター", new Vector3(0f, 8f, 0f), 0),
            SyntheticBone("下半身", new Vector3(0f, 8f, 0f), 1),
            SyntheticBone("上半身", new Vector3(0f, 10f, 0f), 1),
            SyntheticBone("首", new Vector3(0f, 13.5f, 0f), 3),
            SyntheticBone("頭", new Vector3(0f, 14.5f, 0f), 4),
            SyntheticBone("左腕", new Vector3(1.8f, 13f, 0f), 3),
            SyntheticBone("左ひじ", new Vector3(3.6f, 11f, 0f), 6),
            SyntheticBone("左手首", new Vector3(5.2f, 9f, 0f), 7),
            SyntheticBone("右腕", new Vector3(-1.8f, 13f, 0f), 3),
            SyntheticBone("右ひじ", new Vector3(-3.6f, 11f, 0f), 9),
            SyntheticBone("右手首", new Vector3(-5.2f, 9f, 0f), 10),
            SyntheticBone("左足", new Vector3(1.0f, 7.5f, 0f), 2),
            SyntheticBone("左ひざ", new Vector3(1.0f, 4.0f, 0f), 12),
            SyntheticBone("左足首", new Vector3(1.0f, 0.5f, 0f), 13),
            SyntheticBone("右足", new Vector3(-1.0f, 7.5f, 0f), 2),
            SyntheticBone("右ひざ", new Vector3(-1.0f, 4.0f, 0f), 15),
            SyntheticBone("右足首", new Vector3(-1.0f, 0.5f, 0f), 16)
        ];
        return BuildSyntheticModel(name, vertices, faces, PmxDrawModeFlags.None, bones);
    }

    private static void AddBox(List<PmxVertex> vertices, List<PmxTriangle> faces, Vector3 min, Vector3 max, bool outward)
    {
        float sign = outward ? 1f : -1f;
        AddQuad(vertices, faces, new(min.X, min.Y, min.Z), new(max.X, min.Y, min.Z), new(max.X, min.Y, max.Z), new(min.X, min.Y, max.Z), -Vector3.UnitY * sign);
        AddQuad(vertices, faces, new(min.X, max.Y, min.Z), new(min.X, max.Y, max.Z), new(max.X, max.Y, max.Z), new(max.X, max.Y, min.Z), Vector3.UnitY * sign);
        AddQuad(vertices, faces, new(min.X, min.Y, min.Z), new(min.X, max.Y, min.Z), new(max.X, max.Y, min.Z), new(max.X, min.Y, min.Z), -Vector3.UnitZ * sign);
        AddQuad(vertices, faces, new(max.X, min.Y, max.Z), new(max.X, max.Y, max.Z), new(min.X, max.Y, max.Z), new(min.X, min.Y, max.Z), Vector3.UnitZ * sign);
        AddQuad(vertices, faces, new(min.X, min.Y, max.Z), new(min.X, max.Y, max.Z), new(min.X, max.Y, min.Z), new(min.X, min.Y, min.Z), -Vector3.UnitX * sign);
        AddQuad(vertices, faces, new(max.X, min.Y, min.Z), new(max.X, max.Y, min.Z), new(max.X, max.Y, max.Z), new(max.X, min.Y, max.Z), Vector3.UnitX * sign);
    }

    private static void AddQuad(List<PmxVertex> vertices, List<PmxTriangle> faces, Vector3 v0, Vector3 v1, Vector3 v2, Vector3 v3, Vector3 desiredNormal)
    {
        int start = vertices.Count;
        Vector3 normal = Vector3.Normalize(desiredNormal);
        vertices.Add(SyntheticVertex(v0, normal));
        vertices.Add(SyntheticVertex(v1, normal));
        vertices.Add(SyntheticVertex(v2, normal));
        vertices.Add(SyntheticVertex(v3, normal));

        Vector3 cross = Vector3.Cross(v1 - v0, v2 - v0);
        if (Vector3.Dot(cross, normal) >= 0f)
        {
            faces.Add(new PmxTriangle(start, start + 1, start + 2));
            faces.Add(new PmxTriangle(start, start + 2, start + 3));
        }
        else
        {
            faces.Add(new PmxTriangle(start, start + 2, start + 1));
            faces.Add(new PmxTriangle(start, start + 3, start + 2));
        }
    }

    private static PmxVertex SyntheticVertex(Vector3 position, Vector3 normal) => new()
    {
        Position = position,
        Normal = normal,
        Uv = Vector2.Zero,
        AdditionalUvs = Array.Empty<Vector4>(),
        WeightType = PmxVertexWeightType.Bdef1,
        BoneIndices = [0, -1, -1, -1],
        BoneWeights = [1f, 0f, 0f, 0f],
        EdgeScale = 1f
    };

    private static PmxBone SyntheticBone(string name, Vector3 position, int parentIndex) => new()
    {
        Name = name,
        EnglishName = "",
        Position = position,
        ParentIndex = parentIndex,
        DeformDepth = 0,
        Flags = PmxBoneFlags.AllowRotate | PmxBoneFlags.AllowTranslate | PmxBoneFlags.Visible
    };

    private static PmxModel BuildSyntheticModel(
        string name,
        IReadOnlyList<PmxVertex> vertices,
        IReadOnlyList<PmxTriangle> faces,
        PmxDrawModeFlags drawMode,
        IReadOnlyList<PmxBone>? bones = null)
    {
        IReadOnlyList<PmxBone> finalBones = bones ?? [SyntheticBone("root", Vector3.Zero, -1)];
        return new PmxModel
        {
            Header = new PmxHeader
            {
                Version = 2.0f,
                HeaderDataSize = 8,
                TextEncoding = PmxTextEncoding.Utf8,
                AdditionalUvCount = 0,
                VertexIndexSize = 4,
                TextureIndexSize = 4,
                MaterialIndexSize = 4,
                BoneIndexSize = 4,
                MorphIndexSize = 4,
                RigidBodyIndexSize = 4
            },
            Name = name,
            EnglishName = name,
            Comment = "",
            EnglishComment = "",
            Vertices = vertices,
            Faces = faces,
            Textures = Array.Empty<string>(),
            Materials =
            [
                new PmxMaterial
                {
                    Name = "surface",
                    EnglishName = "surface",
                    Diffuse = Vector4.One,
                    Specular = Vector3.Zero,
                    SpecularPower = 1f,
                    Ambient = new Vector3(0.3f),
                    DrawMode = drawMode,
                    EdgeColor = new Vector4(0f, 0f, 0f, 1f),
                    EdgeSize = 1f,
                    TextureIndex = -1,
                    SphereTextureIndex = -1,
                    SphereMode = PmxSphereMode.None,
                    ToonMode = PmxToonMode.Separate,
                    ToonTextureIndex = -1,
                    Memo = "",
                    FaceVertexCount = faces.Count * 3
                }
            ],
            Bones = finalBones,
            Morphs = Array.Empty<PmxMorph>(),
            DisplayFrames = Array.Empty<PmxDisplayFrame>(),
            RigidBodies = Array.Empty<PmxRigidBody>(),
            Joints = Array.Empty<PmxJoint>(),
            SoftBodies = Array.Empty<PmxSoftBody>()
        };
    }

    private sealed class NonModernTestEngine : IEditorRenderEngine, IEditorRenderBinding
    {
        public string Id => "test.non-modern-import";
        public IEditorProjectPersistence Persistence => new EditorModernProjectPersistence(this);
        public IEditorRenderEngine Engine => this;
        public IEditorRenderBinding EmptyBinding => this;
        public IEditorRenderBinding Bind(EditorProjectWorkspace workspace) => this;
        public IEditorViewportRenderer CreatePreview(nint window, ViewRenderRequest request) =>
            throw new InvalidOperationException("Preview is not used in workspace lighting tests.");
        public IViewRenderer CreateCapture(ViewRenderRequest request, Vector4 background) =>
            throw new InvalidOperationException("Capture is not used in workspace lighting tests.");
        public ExportRequest PrepareExport(ExportRequest request) => request;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await Task.Run(_session.Dispose).ConfigureAwait(false);
        }
        finally
        {
            if (Directory.Exists(_directory))
            {
                try { Directory.Delete(_directory, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
