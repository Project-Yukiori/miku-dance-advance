// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Yukiori.Plugins.Contracts;
using Yukiori.ViewOutput;
using static Mda.App.EditorLocalization;

namespace Mda.App;

public partial class OutputSettingsWindow : Window
{
    private readonly bool canExport;
    private readonly Func<bool, CancellationToken, Task<EditorPreviewCapabilities>> queryCapabilities;
    private CancellationTokenSource? probeCts;
    private Task<bool>? giCapabilityQuery;
    private int? probedWidth, probedHeight;
    private int? inFlightWidth, inFlightHeight;
    private bool dimensionsInvalidated;
    private int probeGeneration;
    private bool closed;

    public OutputSettingsWindow() : this(new OutputSettingsViewModel()) { }

    public OutputSettingsWindow(
        OutputSettingsViewModel viewModel,
        bool canExport = false,
        Func<CancellationToken, Task<EditorPreviewCapabilities>>? queryGiCapabilities = null,
        Func<bool, CancellationToken, Task<EditorPreviewCapabilities>>? queryCapabilities = null)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        InitializeComponent();
        DataContext = viewModel;
        this.canExport = canExport;
        if (queryCapabilities is not null)
        {
            this.queryCapabilities = queryCapabilities;
        }
        else if (queryGiCapabilities is not null)
        {
            this.queryCapabilities = (_, token) => queryGiCapabilities(token);
        }
        else
        {
            this.queryCapabilities = (forceRefresh, token) =>
            {
                var (width, height) = CurrentExportDimensions();
                return Task.Run(() => EditorOutputCapabilities.QueryInstalled(
                    width,
                    height,
                    adapterName: null,
                    forceRefresh: forceRefresh,
                    cancellationToken: token), token);
            };
        }

        if (viewModel.CapabilitiesReady && viewModel.IsModernEngine)
            (probedWidth, probedHeight) = CurrentExportDimensions();

        var startButton = this.FindControl<Button>("StartExportButton")!;
        var applyButton = this.FindControl<Button>("ApplyOutputSettingsButton")!;
        startButton.IsEnabled = canExport;
        if (canExport)
        {
            applyButton.Classes.Remove("primary");
            applyButton.IsDefault = false;
            if (!startButton.Classes.Contains("primary")) startButton.Classes.Add("primary");
            startButton.IsDefault = true;
        }
        else
        {
            if (!applyButton.Classes.Contains("primary")) applyButton.Classes.Add("primary");
            applyButton.IsDefault = true;
            startButton.Classes.Remove("primary");
            startButton.IsDefault = false;
        }

        RefreshLocalization();
        RefreshPluginExportHosts();
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        viewModel.FrameProcessors.CollectionChanged += OnFrameProcessorsChanged;
        Observe(this, static window =>
        {
            window.RefreshLocalization();
            window.RefreshPluginExportHosts();
        });

        var outputTabs = this.FindControl<TabControl>("OutputTabs")!;
        Opened += async (_, _) =>
        {
            RequestedThemeVariant = Owner?.ActualThemeVariant ?? ThemeVariant.Dark;
            if (ViewModel.IsModernEngine && outputTabs.SelectedIndex == 1)
                await EnsureCapabilitiesAsync(forceRefresh: false);
        };
        outputTabs.SelectionChanged += async (_, args) =>
        {
            if (!ReferenceEquals(args.Source, outputTabs)) return;
            if (IsVisible && ViewModel.IsModernEngine && outputTabs.SelectedIndex == 1)
                await EnsureCapabilitiesAsync(forceRefresh: false);
        };
        Closed += (_, _) =>
        {
            closed = true;
            probeGeneration++;
            viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            viewModel.FrameProcessors.CollectionChanged -= OnFrameProcessorsChanged;
            CancelCurrentProbe();
        };
        KeyDown += (_, args) =>
        {
            if (args.Key != Key.Escape) return;
            Close(null);
            args.Handled = true;
        };
    }

    private static int ClampExportDimension(decimal? value, int fallback)
    {
        if (value is not { } number || number <= 0m)
            return fallback;
        decimal truncated = decimal.Truncate(number);
        if (truncated < EditorPreviewCapabilities.MinDisplayDimension)
            return EditorPreviewCapabilities.MinDisplayDimension;
        if (truncated > EditorPreviewCapabilities.MaxDisplayDimension)
            return EditorPreviewCapabilities.MaxDisplayDimension;
        return (int)truncated;
    }

    private (int Width, int Height) CurrentExportDimensions()
        => (ClampExportDimension(ViewModel.Width, 1920), ClampExportDimension(ViewModel.Height, 1080));

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(OutputSettingsViewModel.SelectedSinkIndex))
        {
            RefreshSinkOptionsHost();
        }
        else if (args.PropertyName is nameof(OutputSettingsViewModel.Width) or nameof(OutputSettingsViewModel.Height)
            && ViewModel.IsModernEngine)
        {
            var (w, h) = CurrentExportDimensions();
            if (probedWidth is { } pw && probedHeight is { } ph && (pw != w || ph != h))
            {
                probedWidth = null;
                probedHeight = null;
                dimensionsInvalidated = true;
            }
        }
    }

    private void OnFrameProcessorsChanged(object? sender, NotifyCollectionChangedEventArgs args)
        => RefreshFrameProcessorsHost();

    private void RefreshPluginExportHosts()
    {
        RefreshSinkOptionsHost();
        RefreshFrameProcessorsHost();
    }

    private void RefreshSinkOptionsHost()
    {
        var host = this.FindControl<ContentControl>("PluginSinkOptionsHost");
        if (host is null) return;
        if (ViewModel.SelectedPluginSink is not { Metadata: { Options: { Count: > 0 } opts } meta })
        {
            host.Content = null;
            return;
        }
        host.Content = EditorPluginUiRenderer.BuildStyleParametersEditor(
            opts,
            ViewModel.SinkOptionsData,
            meta.SinkId,
            "sink-options",
            null,
            updated => ViewModel.SinkOptionsData = updated);
    }

    private void RefreshFrameProcessorsHost()
    {
        var host = this.FindControl<StackPanel>("FrameProcessorsHost");
        if (host is null) return;
        host.Children.Clear();
        var items = ViewModel.FrameProcessors;
        for (int i = 0; i < items.Count; i++)
        {
            int idx = i;
            var item = items[i];
            var toggle = new CheckBox
            {
                IsChecked = item.IsEnabled,
                VerticalAlignment = VerticalAlignment.Center,
                Content = new TextBlock { Text = item.DisplayName, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap }
            };
            toggle.IsCheckedChanged += (_, _) => item.IsEnabled = toggle.IsChecked == true;

            var upBtn = new Button
            {
                Content = "↑",
                Width = 26,
                Height = 24,
                Padding = new Thickness(0),
                IsEnabled = idx > 0
            };
            upBtn.Classes.Add("action");
            ToolTip.SetTip(upBtn, Text("Mda.Text.Plugins.Stack.MoveUp"));
            upBtn.Click += (_, _) => ViewModel.MoveFrameProcessor(idx, -1);

            var downBtn = new Button
            {
                Content = "↓",
                Width = 26,
                Height = 24,
                Padding = new Thickness(0),
                IsEnabled = idx + 1 < items.Count
            };
            downBtn.Classes.Add("action");
            ToolTip.SetTip(downBtn, Text("Mda.Text.Plugins.Stack.MoveDown"));
            downBtn.Click += (_, _) => ViewModel.MoveFrameProcessor(idx, +1);

            var header = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
                ColumnSpacing = 6
            };
            header.Children.Add(toggle);
            header.Children.Add(upBtn); Grid.SetColumn(upBtn, 1);
            header.Children.Add(downBtn); Grid.SetColumn(downBtn, 2);

            var cardBody = new StackPanel { Spacing = 8 };
            cardBody.Children.Add(header);
            if (item.Processor.Parameters is { Count: > 0 } procParams)
            {
                var editor = EditorPluginUiRenderer.BuildStyleParametersEditor(
                    procParams,
                    item.ParametersData,
                    item.Processor.ProcessorId,
                    "frame-processor",
                    null,
                    updated => item.ParametersData = updated,
                    isEnabled: item.IsEnabled);
                toggle.IsCheckedChanged += (_, _) => editor.IsEnabled = toggle.IsChecked == true;
                cardBody.Children.Add(editor);
            }

            var card = new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(10),
                BorderThickness = new Thickness(1),
                Child = cardBody
            };
            card.Bind(Border.BackgroundProperty, this.GetResourceObservable("EditorInputSurface"));
            card.Bind(Border.BorderBrushProperty, this.GetResourceObservable("EditorBorder"));
            host.Children.Add(card);
        }
    }

    public OutputSettingsViewModel ViewModel => (OutputSettingsViewModel)DataContext!;
    public bool ExportRequested { get; private set; }

    private void RefreshLocalization()
    {
        string availability = Text(canExport ? "使用当前工程快照导出" : "载入模型后可导出");
        this.FindControl<TextBlock>("ExportAvailability")!.Text = availability;
        // A disabled export button explains itself on hover instead of looking merely broken.
        var start = this.FindControl<Button>("StartExportButton")!;
        ToolTip.SetTip(start, availability); ToolTip.SetShowOnDisabled(start, true);
    }

    private void CancelCurrentProbe()
    {
        var current = Interlocked.Exchange(ref probeCts, null);
        if (current is null) return;
        try { current.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private bool NeedsCapabilitiesForCurrentDimensions()
    {
        if (!ViewModel.IsModernEngine)
            return false;
        if (ViewModel.NeedsCapabilitiesForApply)
            return true;
        if (!dimensionsInvalidated)
            return false;
        return ViewModel.IsGiEnabled || ViewModel.IsPathTracing
            || ViewModel.UpscalingIndex == 1 || ViewModel.TemporalIndex > 0;
    }

    private Task<bool> EnsureCapabilitiesAsync(bool forceRefresh)
    {
        if (!ViewModel.IsModernEngine)
            return Task.FromResult(true);
        var (targetWidth, targetHeight) = CurrentExportDimensions();
        if (!forceRefresh)
        {
            if (ViewModel.CapabilitiesReady && !dimensionsInvalidated
                && (probedWidth is null || (probedWidth == targetWidth && probedHeight == targetHeight)))
                return Task.FromResult(true);
            if (giCapabilityQuery is { IsCompleted: false } inFlight
                && inFlightWidth == targetWidth && inFlightHeight == targetHeight)
                return inFlight;
        }
        inFlightWidth = targetWidth;
        inFlightHeight = targetHeight;
        return giCapabilityQuery = LoadCapabilitiesAsync(forceRefresh, targetWidth, targetHeight);
    }

    private async Task<bool> LoadCapabilitiesAsync(bool forceRefresh, int targetWidth, int targetHeight)
    {
        if (closed || !ViewModel.IsModernEngine) return false;
        var cts = new CancellationTokenSource();
        var token = cts.Token;
        var priorCts = Interlocked.Exchange(ref probeCts, cts);
        if (priorCts is not null)
        {
            try { priorCts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        int generation = ++probeGeneration;
        if (forceRefresh || ViewModel.CapabilitiesReady)
            ViewModel.BeginCapabilitiesProbe();

        EditorPreviewCapabilities capabilities;
        try
        {
            capabilities = await queryCapabilities(forceRefresh, token);
        }
        catch (OperationCanceledException) when (closed || token.IsCancellationRequested || generation != probeGeneration)
        {
            return false;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (closed || token.IsCancellationRequested || generation != probeGeneration)
                return false;
            capabilities = new() { DeviceUnavailableReason = "D3D12 设备检查未完成，可重试或检查显卡驱动。" };
        }
        finally
        {
            Interlocked.CompareExchange(ref probeCts, null, cts);
            if (generation == probeGeneration)
            {
                inFlightWidth = null;
                inFlightHeight = null;
            }
            cts.Dispose();
        }

        if (closed || token.IsCancellationRequested || generation != probeGeneration)
            return false;
        var (currentWidth, currentHeight) = CurrentExportDimensions();
        if (currentWidth == targetWidth && currentHeight == targetHeight)
        {
            probedWidth = targetWidth;
            probedHeight = targetHeight;
            dimensionsInvalidated = false;
        }
        else
        {
            probedWidth = null;
            probedHeight = null;
            dimensionsInvalidated = true;
        }
        ViewModel.ApplyCapabilities(capabilities);
        return true;
    }

    private static bool TryQualityCategoryIndex(string? panelName, out int categoryIndex)
    {
        categoryIndex = panelName switch
        {
            "OutputCategoryOverviewPanel" => 0,
            "OutputCategoryAntialiasingPanel" => 1,
            "OutputCategoryShadowsPanel" => 2,
            "OutputCategoryPipelinePanel" => 3,
            "OutputCategoryPostPanel" => 4,
            _ => -1
        };
        return categoryIndex >= 0;
    }

    private bool RevealInvalidInput() => EditorDialogValidation.TryRevealInvalidInput(
        this,
        ancestor =>
        {
            if (ancestor is Control panel && TryQualityCategoryIndex(panel.Name, out int categoryIndex))
                ViewModel.SelectedQualityCategoryIndex = categoryIndex;
        },
        ancestor => TryQualityCategoryIndex(ancestor.Name, out _));

    private async void StartExport(object? sender, RoutedEventArgs args)
    {
        if (RevealInvalidInput())
        {
            ViewModel.SetValidationMessage("请先修正标出的输入值，再导出。");
            return;
        }
        if (NeedsCapabilitiesForCurrentDimensions())
        {
            if (!await EnsureCapabilitiesAsync(forceRefresh: false))
                return;
            if (closed) return;
            if (RevealInvalidInput())
            {
                ViewModel.SetValidationMessage("请先修正标出的输入值，再导出。");
                return;
            }
        }
        if (closed) return;
        if (!ViewModel.TryCreate(out var draft)) return;
        ExportRequested = true;
        Close(draft);
    }

    private async void ApplyConfiguration(object? sender, RoutedEventArgs args)
    {
        if (RevealInvalidInput())
        {
            ViewModel.SetValidationMessage("请先修正标出的输入值，再应用配置。");
            return;
        }
        if (NeedsCapabilitiesForCurrentDimensions())
        {
            if (!await EnsureCapabilitiesAsync(forceRefresh: false))
                return;
            if (closed) return;
            if (RevealInvalidInput())
            {
                ViewModel.SetValidationMessage("请先修正标出的输入值，再应用配置。");
                return;
            }
        }
        if (closed) return;
        if (ViewModel.TryCreate(out var draft)) Close(draft);
    }

    private void CancelConfiguration(object? sender, RoutedEventArgs args) => Close(null);

    private void ResolveOutputPhysicalStageConflictClick(object? sender, RoutedEventArgs args)
        => ViewModel.ResolvePhysicalStageConflict();

    private void ApplyFullRangeClick(object? sender, RoutedEventArgs args)
        => ViewModel.ApplyFullRange();

    private void ApplyCurrentFrameClick(object? sender, RoutedEventArgs args)
        => ViewModel.ApplyCurrentFrame();

    private void ApplyPerformancePresetClick(object? sender, RoutedEventArgs args)
        => ViewModel.ApplyBuiltInPreset(BuiltInPreviewPresetKind.Performance);

    private void ApplyBalancedPresetClick(object? sender, RoutedEventArgs args)
        => ViewModel.ApplyBuiltInPreset(BuiltInPreviewPresetKind.Balanced);

    private void ApplyHighPresetClick(object? sender, RoutedEventArgs args)
        => ViewModel.ApplyBuiltInPreset(BuiltInPreviewPresetKind.High);

    private void ApplyUltraRayTracedPresetClick(object? sender, RoutedEventArgs args)
        => ViewModel.ApplyBuiltInPreset(BuiltInPreviewPresetKind.UltraRayTraced);

    private void LoadFromPreviewClick(object? sender, RoutedEventArgs args)
        => ViewModel.LoadFromPreview();

    private async void RefreshCapabilitiesClick(object? sender, RoutedEventArgs args)
    {
        if (closed || !ViewModel.IsModernEngine) return;
        await EnsureCapabilitiesAsync(forceRefresh: true);
    }

    private async void BrowseDestination(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button button) return;
        button.IsEnabled = false;
        try
        {
            if (ViewModel.IsSequence)
            {
                if (!StorageProvider.CanPickFolder) { ViewModel.SetValidationMessage("请在路径栏填写新序列文件夹。"); return; }
                var folders = await StorageProvider.OpenFolderPickerAsync(new()
                { Title = Text("选择序列的上级文件夹"), AllowMultiple = false });
                if (folders.FirstOrDefault()?.TryGetLocalPath() is { } parent)
                    ViewModel.Destination = Path.Combine(parent, "MDA-frames");
            }
            else
            {
                if (!StorageProvider.CanSave) { ViewModel.SetValidationMessage("请在路径栏填写输出文件。"); return; }
                string extension = ViewModel.RequiredExtension;
                string fileTypeLabel = ViewModel.SelectedPluginSink?.Metadata is { } sinkMeta
                    ? (sinkMeta.FileTypeDescription?.Resolve(CurrentLanguage) ?? sinkMeta.DisplayName.Resolve(CurrentLanguage))
                    : Text(ViewModel.IsVideo ? "视频" : "PNG 图片");
                var file = await StorageProvider.SaveFilePickerAsync(new()
                {
                    Title = Text("选择输出文件"), SuggestedFileName = Path.GetFileName(ViewModel.Destination),
                    DefaultExtension = extension.TrimStart('.'), ShowOverwritePrompt = true,
                    FileTypeChoices = [new FilePickerFileType(fileTypeLabel)
                    { Patterns = ["*" + extension] }]
                });
                if (file?.TryGetLocalPath() is { } path) ViewModel.Destination = path;
            }
        }
        catch (Exception error) when (error is IOException or ArgumentException or NotSupportedException)
        { ViewModel.SetValidationMessage("暂时无法打开文件选择器，请直接填写输出路径。"); }
        finally { button.IsEnabled = true; }
    }
}
