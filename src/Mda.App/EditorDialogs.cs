// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Mda.App.Controls;
using Yukiori.Application;
using Yukiori.Core;

namespace Mda.App;

internal static class EditorDialogs
{
    /// <param name="destructive">确认操作会删除内容时为 true，确认按钮显示为危险色。</param>
    public static async Task<bool> ConfirmAsync(Window owner, string title, string message, string action = "确认", bool destructive = false) =>
        await ChooseAsync(owner, title, message, ["取消", action], destructive ? -1 : 1, destructive ? 1 : -1) == 1;

    public static async Task<ModelRole?> ChooseRoleAsync(Window owner, string file)
    {
        int choice = await ChooseAsync(owner, "模型用途", System.IO.Path.GetFileName(file) + EditorLocalization.Text("\n请选择此实例的用途，用于正确应用光照与反射策略。"),
            ["取消", "角色", "场景", "道具"]);
        return choice switch { 1 => ModelRole.Character, 2 => ModelRole.Environment, 3 => ModelRole.Prop, _ => null };
    }

    /// <summary>One explicit per-instance purpose choice, optionally pre-selected from structural model classification. No name-based classification or follow-up lighting dialog.</summary>
    public static Task<EditorModelImportOptions?> ChooseModelImportAsync(
        Window owner,
        string file,
        SceneLightingSnapshot lighting,
        bool supportsPhysicalStage,
        PmxModelClassification? classification = null)
    {
        bool lightsFull = EditorIndoorImportLighting.PhysicalStageCapacity(lighting) <= 0;
        var dialog = new Window
        {
            Title = EditorLocalization.Text("Mda.Text.Context.Room.ImportTitle"), Width = 560,
            SizeToContent = SizeToContent.Height, CanResize = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            RequestedThemeVariant = owner.ActualThemeVariant,
            FontFamily = owner.FontFamily, FontSize = 14,
            UseLayoutRounding = true
        };
        if ((owner.Screens.ScreenFromWindow(owner) ?? owner.Screens.Primary) is { } screen)
        {
            var workingSize = screen.WorkingArea.Size.ToSize(screen.Scaling);
            var frame = owner.FrameSize ?? owner.ClientSize;
            dialog.MaxHeight = workingSize.Height - Math.Max(0, frame.Height - owner.ClientSize.Height);
            dialog.MaxWidth = workingSize.Width - Math.Max(0, frame.Width - owner.ClientSize.Width);
        }
        EditorDialogTheme.Apply(dialog, owner);
        List<(ModelPurpose Purpose, string Label, string Help)> choices =
        [
            (new(ModelRole.Character), "角色", "Mda.Text.Context.Room.CharacterHelp"),
            (new(ModelRole.Environment, true), "Mda.Text.Context.Room.IndoorChoice", "Mda.Text.Context.Room.IndoorImportHelp"),
            (new(ModelRole.Environment, false), "Mda.Text.Context.Room.MmdEnvironmentChoice", "Mda.Text.Context.Room.MmdEnvironmentHelp"),
            (new(ModelRole.Prop), "道具", "Mda.Text.Context.Room.PropHelp")
        ];
        if (supportsPhysicalStage)
            choices.Insert(1, (new(ModelRole.Environment, PhysicalStage: true), "Mda.Text.Context.Room.PhysicalStageChoice", "Mda.Text.Context.Room.PhysicalStageHelp"));
        int selected = -1;
        var explanation = new TextBlock
        {
            Name = "IndoorImportLightingNote", TextWrapping = TextWrapping.Wrap, LineHeight = 20,
            IsVisible = false
        };
        var apply = new Button
        {
            Name = "ImportModelPurposeButton", Content = EditorLocalization.Text("Mda.Text.Context.Room.ImportAction"),
            IsDefault = true, IsEnabled = false, MinWidth = 88, Padding = new Thickness(14, 6)
        };
        int capacity = EditorIndoorImportLighting.PhysicalStageCapacity(lighting);
        var count = new EditorNumericUpDown
        {
            Name = "PhysicalStageLightCount", Minimum = 0, Maximum = capacity, Increment = 1, FormatString = "0",
            ParsingNumberStyle = NumberStyles.Integer, Value = EditorIndoorImportLighting.DefaultPhysicalStageCount(lighting)
        };
        var intensity = new EditorNumericUpDown
        {
            Name = "PhysicalStageLightIntensity", Minimum = 0, Maximum = decimal.MaxValue, Increment = .05m, FormatString = "0.###",
            Value = (decimal)EditorIndoorImportLighting.DefaultPhysicalStageIntensity
        };
        static StackPanel LabeledInput(string label, EditorNumericUpDown input)
        {
            input.Classes.Add("editorNumber");
            AutomationProperties.SetName(input, label);
            return new StackPanel { Spacing = 4, Children = { new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }, input } };
        }
        var angledLighting = new RadioButton
        {
            GroupName = "StageLightingMode", Content = EditorLocalization.Text("Mda.Text.Context.Room.AngledLighting"), IsChecked = true
        };
        var autoLighting = new RadioButton
        {
            GroupName = "StageLightingMode", Content = EditorLocalization.Text("Mda.Text.Context.Room.AutomaticOverheadLights")
        };
        var manualLighting = new RadioButton
        {
            GroupName = "StageLightingMode", Content = EditorLocalization.Text("Mda.Text.Context.Room.ManualOverheadLights")
        };
        var noLighting = new RadioButton
        {
            Name = "NoOverheadLightsOption",
            GroupName = "StageLightingMode",
            Content = EditorLocalization.Text("Mda.Text.Context.Room.NoOverheadLights")
        };
        string autoHelpText = EditorLocalization.Text("Mda.Text.Context.Room.AutomaticOverheadLightsHelp");
        string angledHelp = EditorLocalization.Text("Mda.Text.Context.Room.AngledLightingHelp");
        AutomationProperties.SetHelpText(angledLighting, angledHelp);
        var autoHelp = new TextBlock
        {
            Text = angledHelp, TextWrapping = TextWrapping.Wrap, FontSize = 12, LineHeight = 18
        };
        autoHelp.Bind(TextBlock.ForegroundProperty, dialog.GetResourceObservable("EditorMuted"));
        AutomationProperties.SetHelpText(autoLighting, autoHelpText);
        string noLightingHelpText = EditorLocalization.Text("Mda.Text.Context.Room.NoOverheadLightsHelp");
        var noLightingHelp = new TextBlock
        {
            Text = noLightingHelpText, TextWrapping = TextWrapping.Wrap, FontSize = 12, LineHeight = 18, IsVisible = false
        };
        noLightingHelp.Bind(TextBlock.ForegroundProperty, dialog.GetResourceObservable("EditorMuted"));
        AutomationProperties.SetHelpText(noLighting, noLightingHelpText);
        var manualFields = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,*"), IsVisible = false };
        var countField = LabeledInput(EditorLocalization.Format("Mda.Text.Context.Room.PhysicalStageLightCount", capacity), count);
        var intensityField = LabeledInput(EditorLocalization.Text("Mda.Text.Context.Room.PhysicalStageLightIntensity"), intensity);
        Grid.SetColumn(intensityField, 2);
        manualFields.Children.Add(countField);
        manualFields.Children.Add(intensityField);
        var stageLightingCaption = new TextBlock
        {
            Text = EditorLocalization.Text("Mda.Text.Context.Room.StageOverheadLightsSection"),
            FontWeight = FontWeight.SemiBold,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap
        };
        stageLightingCaption.Bind(TextBlock.ForegroundProperty, dialog.GetResourceObservable("EditorText"));
        var stageLighting = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                stageLightingCaption,
                new WrapPanel { ItemSpacing = 12, LineSpacing = 6, Children = { angledLighting, autoLighting, manualLighting, noLighting } },
                autoHelp,
                noLightingHelp,
                manualFields
            }
        };
        var stageLightingContainer = new Border
        {
            Name = "StageOverheadLightingPanel",
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10),
            IsVisible = false,
            Child = stageLighting
        };
        stageLightingContainer.Bind(Border.BackgroundProperty, dialog.GetResourceObservable("EditorPanelSurface"));
        stageLightingContainer.Bind(Border.BorderBrushProperty, dialog.GetResourceObservable("EditorBorder"));

        void RefreshChoice()
        {
            bool hasSelection = selected >= 0;
            var currentPurpose = hasSelection ? choices[selected].Purpose : null;
            bool indoor = currentPurpose?.EnvironmentIndoor == true;
            bool usesStageOverheadControls = supportsPhysicalStage && currentPurpose is not null
                && EditorIndoorImportLighting.IsStageOverheadLightEligible(currentPurpose);
            bool classicIndoor = !supportsPhysicalStage && indoor;
            explanation.IsVisible = classicIndoor;
            explanation.Text = EditorLocalization.Text(lightsFull
                ? "Mda.Text.Context.Room.LightsFullHelp" : "Mda.Text.Context.Room.BasicLightHelp");
            stageLightingContainer.IsVisible = usesStageOverheadControls;
            bool manual = manualLighting.IsChecked == true;
            bool none = noLighting.IsChecked == true;
            bool auto = !manual && !none;
            manualFields.IsVisible = manual;
            autoHelp.IsVisible = auto;
            autoHelp.Text = angledLighting.IsChecked == true ? angledHelp : autoHelpText;
            noLightingHelp.IsVisible = none;
            intensityField.IsEnabled = count.Value > 0;
            apply.IsEnabled = hasSelection && (!usesStageOverheadControls || !manual || (count.IsInputValid && count.Value.HasValue
                && (count.Value == 0 || (intensity.IsInputValid && intensity.Value.HasValue))));
            apply.Content = EditorLocalization.Text(classicIndoor && lightsFull
                ? "Mda.Text.Context.Room.ImportUsingLightsAction" : "Mda.Text.Context.Room.ImportAction");
        }
        void OnStageLightingModeChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
        {
            if (change.Property == RadioButton.IsCheckedProperty) RefreshChoice();
        }
        angledLighting.PropertyChanged += OnStageLightingModeChanged;
        autoLighting.PropertyChanged += OnStageLightingModeChanged;
        manualLighting.PropertyChanged += OnStageLightingModeChanged;
        noLighting.PropertyChanged += OnStageLightingModeChanged;
        count.ValueChanged += (_, _) => RefreshChoice();
        count.InputValidityChanged += (_, _) => RefreshChoice();
        intensity.ValueChanged += (_, _) => RefreshChoice();
        intensity.InputValidityChanged += (_, _) => RefreshChoice();
        var options = new StackPanel { Spacing = 12 };
        var purposeRadios = new List<RadioButton>(choices.Count);
        for (int index = 0; index < choices.Count; index++)
        {
            int choiceIndex = index;
            var choice = choices[index];
            var radio = new RadioButton
            {
                Name = "ModelImportPurpose" + index, GroupName = "ModelImportPurpose", HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = new StackPanel { Spacing = 2, Children =
                {
                    new TextBlock { Text = EditorLocalization.Text(choice.Label), TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = EditorLocalization.Text(choice.Help), TextWrapping = TextWrapping.Wrap, FontSize = 12, LineHeight = 18 }
                } }
            };
            AutomationProperties.SetName(radio, EditorLocalization.Text(choice.Label));
            radio.PropertyChanged += (_, change) =>
            {
                if (change.Property != RadioButton.IsCheckedProperty || radio.IsChecked != true) return;
                selected = choiceIndex; RefreshChoice();
            };
            purposeRadios.Add(radio);
            options.Children.Add(radio);
        }
        if (classification is not null)
        {
            ModelPurpose? suggested = Enum.IsDefined(classification.Kind)
                ? PmxModelClassifier.ToSuggestedPurpose(classification.Kind)
                : classification.SuggestedPurpose;
            int preselectedIndex = suggested is not null
                ? choices.FindIndex(c => c.Purpose == suggested)
                : -1;
            if (preselectedIndex >= 0)
            {
                purposeRadios[preselectedIndex].IsChecked = true;
                selected = preselectedIndex;
                RefreshChoice();
            }
        }
        var cancel = new Button { Content = EditorLocalization.Text("取消"), IsCancel = true, MinWidth = 72, Padding = new Thickness(14, 6) };
        cancel.Click += (_, _) => dialog.Close(null);
        apply.Click += (_, _) =>
        {
            if (!apply.IsEnabled || selected < 0) return;
            var purpose = choices[selected].Purpose;
            bool usesStageOverheadControls = supportsPhysicalStage && EditorIndoorImportLighting.IsStageOverheadLightEligible(purpose);
            if (usesStageOverheadControls)
            {
                if (noLighting.IsChecked == true)
                {
                    dialog.Close(new EditorModelImportOptions(purpose, AddIndoorBasicLight: false,
                        PhysicalStageLightCount: 0,
                        PhysicalStageLightIntensity: EditorIndoorImportLighting.DefaultPhysicalStageIntensity,
                        AddStageOverheadLights: false));
                    return;
                }
                bool manual = manualLighting.IsChecked == true;
                int? manualCount = manual ? (int)count.Value!.Value : null;
                bool addOverhead = manualCount is null || manualCount > 0;
                dialog.Close(new EditorModelImportOptions(purpose, AddIndoorBasicLight: false,
                    PhysicalStageLightCount: manualCount,
                    PhysicalStageLightIntensity: manualCount > 0
                        ? (float)intensity.Value!.Value : EditorIndoorImportLighting.DefaultPhysicalStageIntensity,
                    AddStageOverheadLights: addOverhead) { UseAngledStageKey = angledLighting.IsChecked == true });
                return;
            }
            dialog.Close(new EditorModelImportOptions(purpose, purpose.EnvironmentIndoor == true && !lightsFull,
                PhysicalStageLightCount: null,
                PhysicalStageLightIntensity: EditorIndoorImportLighting.DefaultPhysicalStageIntensity,
                AddStageOverheadLights: false));
        };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0), Children = { cancel, apply }
        };
        DockPanel.SetDock(buttons, Dock.Bottom);
        var content = new StackPanel
        {
            Spacing = 16, Children =
            {
                new StackPanel { Spacing = 6, Children =
                {
                    new TextBlock { Text = System.IO.Path.GetFileName(file), TextTrimming = TextTrimming.CharacterEllipsis,
                        FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = EditorLocalization.Text("Mda.Text.Context.Room.ImportPrompt"), TextWrapping = TextWrapping.Wrap,
                        LineHeight = 20 }
                } }
            }
        };
        if (classification is not null)
            content.Children.Add(BuildClassificationBanner(dialog, classification));
        content.Children.Add(options);
        content.Children.Add(stageLightingContainer);
        content.Children.Add(explanation);
        dialog.Content = new DockPanel
        {
            Margin = new Thickness(24), Children = { buttons, new ScrollViewer { Content = content } }
        };
        dialog.Opened += (_, _) => (selected >= 0 ? purposeRadios[selected] : purposeRadios[0]).Focus();
        return dialog.ShowDialog<EditorModelImportOptions?>(owner);
    }

    private static Border BuildClassificationBanner(Window dialog, PmxModelClassification classification)
    {
        var headline = new TextBlock
        {
            Name = "ImportClassificationHeadline",
            Text = EditorModelClassificationPresenter.FormatBannerTitle(classification),
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        headline.Bind(TextBlock.ForegroundProperty, dialog.GetResourceObservable("EditorText"));

        var confidenceBadgeText = new TextBlock
        {
            Name = "ImportClassificationConfidenceBadge",
            Text = EditorModelClassificationPresenter.FormatConfidenceBadge(classification),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        string badgeForegroundKey = classification.ConfidenceLevel switch
        {
            PmxModelConfidenceLevel.High => "MdaAccentSoft",
            PmxModelConfidenceLevel.Low => "MdaWarning",
            _ => "EditorMuted"
        };
        string badgeBorderKey = classification.ConfidenceLevel switch
        {
            PmxModelConfidenceLevel.High => "MdaAccent",
            PmxModelConfidenceLevel.Low => "MdaWarning",
            _ => "EditorBorder"
        };
        confidenceBadgeText.Bind(TextBlock.ForegroundProperty, dialog.GetResourceObservable(badgeForegroundKey));

        var confidenceBadge = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = confidenceBadgeText
        };
        confidenceBadge.Bind(Border.BackgroundProperty, dialog.GetResourceObservable("EditorInputSurface"));
        confidenceBadge.Bind(Border.BorderBrushProperty, dialog.GetResourceObservable(badgeBorderKey));

        var headerRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,Auto") };
        headerRow.Children.Add(headline);
        Grid.SetColumn(confidenceBadge, 2);
        headerRow.Children.Add(confidenceBadge);

        string reasonsText = EditorModelClassificationPresenter.FormatReasonsSummary(classification);
        var reasonsLine = new TextBlock
        {
            Name = "ImportClassificationReasons",
            Text = reasonsText,
            FontSize = 12,
            LineHeight = 18,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = !string.IsNullOrEmpty(reasonsText)
        };
        reasonsLine.Bind(TextBlock.ForegroundProperty, dialog.GetResourceObservable("EditorMuted"));

        var skydomeNote = new TextBlock
        {
            Name = "ImportClassificationSkydomeNote",
            Text = EditorModelClassificationPresenter.FormatSkydomeNote(classification) ?? "",
            FontSize = 12,
            LineHeight = 18,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = classification.Kind == PmxModelKind.Skydome
        };
        skydomeNote.Bind(TextBlock.ForegroundProperty, dialog.GetResourceObservable("MdaWarning"));

        var banner = new Border
        {
            Name = "ImportClassificationBanner",
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10),
            Child = new StackPanel
            {
                Spacing = 6,
                Children = { headerRow, reasonsLine, skydomeNote }
            }
        };
        banner.Bind(Border.BackgroundProperty, dialog.GetResourceObservable("EditorPanelSurface"));
        banner.Bind(Border.BorderBrushProperty, dialog.GetResourceObservable(
            classification.ConfidenceLevel == PmxModelConfidenceLevel.Low ? "MdaWarning" : "EditorBorder"));
        return banner;
    }

    /// <param name="primary">推荐操作的序号：品牌绿、回车触发。-1 表示没有推荐项（例如几个并列的用途）。</param>
    /// <param name="danger">会删除内容的操作序号，显示为危险色；-1 表示没有。</param>
    /// <param name="cancel">按 Esc 或直接关闭窗口时返回的序号，默认为 0。</param>
    public static async Task<int> ChooseAsync(Window owner, string title, string message, IReadOnlyList<string> choices,
        int primary = -1, int danger = -1, int cancel = 0)
    {
        var dialog = new Window
        {
            Title = EditorLocalization.Text(title), Width = 480, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            RequestedThemeVariant = owner.ActualThemeVariant,
            FontFamily = owner.FontFamily, FontSize = 14, UseLayoutRounding = true
        };
        EditorDialogTheme.Apply(dialog, owner);
        var buttons = new WrapPanel { ItemSpacing = 8, LineSpacing = 8, ItemsAlignment = WrapPanelItemsAlignment.End };
        for (int i = 0; i < choices.Count; i++)
        {
            int result = i;
            var button = new Button { Content = EditorLocalization.Text(choices[i]), MinWidth = 72, IsCancel = i == cancel, IsDefault = i == primary };
            if (i == danger) button.Classes.Add("danger");
            button.Click += (_, _) => dialog.Close(result);
            buttons.Children.Add(button);
        }
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(24), Spacing = 24,
            Children = { new TextBlock { Text = EditorLocalization.Text(message), TextWrapping = TextWrapping.Wrap, LineHeight = 22 }, buttons }
        };
        return await dialog.ShowDialog<int?>(owner) ?? cancel;
    }

    public static Task<string?> PromptAsync(Window owner, string title, string message, string initial = "")
    {
        var dialog = new Window { Title = EditorLocalization.Text(title), Width = 500, SizeToContent = SizeToContent.Height,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            RequestedThemeVariant = owner.ActualThemeVariant, FontFamily = owner.FontFamily, FontSize = 14, UseLayoutRounding = true };
        EditorDialogTheme.Apply(dialog, owner);
        var input = new TextBox { Text = initial, MaxLength = 256 };
        var cancel = new Button { Content = EditorLocalization.Text("取消"), IsCancel = true };
        var apply = new Button { Content = EditorLocalization.Text("确认"), IsDefault = true };
        cancel.Click += (_, _) => dialog.Close(null);
        apply.Click += (_, _) => dialog.Close(input.Text ?? "");
        dialog.Content = new StackPanel { Margin = new Thickness(24), Spacing = 16, Children =
        { new TextBlock { Text = EditorLocalization.Text(message), TextWrapping = TextWrapping.Wrap }, input,
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, apply } } } };
        dialog.Opened += (_, _) => { input.Focus(); input.SelectAll(); };
        return dialog.ShowDialog<string?>(owner);
    }
}
