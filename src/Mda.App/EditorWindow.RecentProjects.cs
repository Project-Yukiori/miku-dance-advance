// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Mda.App;

public partial class EditorWindow
{
    private EditorRecentProjectsStore _recentProjects = null!;

    internal EditorRecentProjectsStore RecentProjectsStore => _recentProjects;
    internal Func<FilePickerSaveOptions, Task<string?>>? SaveFilePickerOverride { get; set; }
    internal Func<FilePickerOpenOptions, Task<string[]>>? OpenFilePickerOverride { get; set; }

    private string? CurrentProjectDirectory =>
        EditorFilePickerHelpers.GetParentDirectory(_shell?.Workspace.ProjectPath ?? _shell?.Workspace.UpgradeSourcePath);

    private void InitializeRecentProjects()
    {
        _recentProjects = new EditorRecentProjectsStore(persistToDisk: _persistPreferences);
        EditorLocalization.Observe(this, static window => window.RefreshRecentProjectsMenu());
        RefreshRecentProjectsMenu();
    }

    internal void SetRecentProjectsStore(EditorRecentProjectsStore store)
    {
        _recentProjects = store ?? throw new ArgumentNullException(nameof(store));
        RefreshRecentProjectsMenu();
    }

    private void RefreshRecentProjectsMenu(object? sender, RoutedEventArgs args) => RefreshRecentProjectsMenu();

    internal void RefreshRecentProjectsMenu()
    {
        var menu = this.FindControl<MenuItem>("RecentProjectsMenuItem");
        if (menu is null || _recentProjects is null) return;

        var entries = _recentProjects.Load().RecentProjects;
        menu.Items.Clear();

        if (entries.IsDefaultOrEmpty)
        {
            menu.Items.Add(new MenuItem
            {
                Name = "RecentProjectsEmptyMenuItem",
                Header = EditorLocalization.Text("Mda.Text.Ux.File.RecentProjectsEmpty"),
                IsEnabled = false
            });
            return;
        }

        var names = RecentProjectNames(entries);
        for (int index = 0; index < entries.Length; index++)
        {
            string path = entries[index];
            string label = $"{index + 1}. {names[index]}";
            var item = new MenuItem
            {
                Header = new TextBlock { Text = label },
                Tag = path
            };
            ToolTip.SetTip(item, path);
            AutomationProperties.SetName(item, label);
            item.Click += async (_, _) => await OpenRecentProjectAsync(path);
            menu.Items.Add(item);
        }

        menu.Items.Add(new Separator());
        var clearItem = new MenuItem
        {
            Name = "ClearRecentProjectsMenuItem",
            Header = EditorLocalization.Text("Mda.Text.Ux.File.ClearRecentProjects")
        };
        clearItem.Click += (_, _) => ClearRecentProjects();
        menu.Items.Add(clearItem);
    }

    // Compare whole components from the filename back. The store supplies normalized,
    // distinct paths in recency order, including entries that no longer exist.
    internal static string[] RecentProjectNames(IReadOnlyList<string> paths)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        // Drive roots include their trailing separator, but UNC share roots do not.
        var roots = paths.Select(path =>
        {
            string root = Path.GetPathRoot(path)!;
            return Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        }).ToArray();
        var relative = paths.Select((path, i) => path[roots[i].Length..]).ToArray();
        var parts = relative.Select(path => path.Split(Path.DirectorySeparatorChar)).ToArray();

        // Only identical root-relative paths need the root. Omit intervening private folders.
        foreach (var group in Enumerable.Range(0, paths.Count).GroupBy(i => relative[i], comparer))
            if (group.Count() == 1) roots[group.First()] = "";

        var names = new string[paths.Count];
        for (int i = 0; i < parts.Length; i++)
        {
            string[] current = parts[i];
            int parents = current.Length - 1;
            int count = 0;
            for (int j = 0; j < parts.Length; j++)
            {
                string[] other = parts[j];
                if (i == j || !comparer.Equals(current[^1], other[^1])) continue;

                int depth = 1;
                if (comparer.Equals(roots[i], roots[j]))
                {
                    while (depth <= parents && depth < other.Length
                        && comparer.Equals(current[^(depth + 1)], other[^(depth + 1)]))
                        depth++;
                }
                count = Math.Max(count, Math.Min(parents, depth));
            }

            string suffix = string.Join(Path.DirectorySeparatorChar.ToString(), current, parents - count, count);
            if (roots[i].Length > 0)
            {
                string gap = count < parents ? $"…{Path.DirectorySeparatorChar}" : "";
                suffix = roots[i] + gap + suffix;
            }
            names[i] = suffix.Length == 0 ? current[^1] : $"{current[^1]} ({suffix})";
        }
        return names;
    }

    internal async Task<bool> OpenRecentProjectAsync(string path)
    {
        if (_shell is not { IsBusy: false } shell || string.IsNullOrWhiteSpace(path)) return false;
        string normalized = EditorRecentProjectsStore.TryNormalizeFilePath(path) ?? path;
        if (!File.Exists(normalized))
        {
            string fileName = Path.GetFileName(normalized);
            shell.OperationStatus = EditorLocalization.Format("Mda.Text.Ux.File.RecentProjectMissingStatus", fileName);
            bool remove = await EditorDialogs.ConfirmAsync(
                this,
                EditorLocalization.Text("Mda.Text.Ux.File.RecentProjectMissingTitle"),
                EditorLocalization.Format("Mda.Text.Ux.File.RecentProjectMissingMessage", fileName, normalized),
                EditorLocalization.Text("Mda.Text.Ux.File.RemoveFromRecentProjects"));
            if (remove)
            {
                _recentProjects.RemoveProject(normalized, out bool removed);
                if (removed) RefreshRecentProjectsMenu();
                else shell.OperationStatus = EditorLocalization.Text("Mda.Text.Ux.File.RecentProjectRemovalFailed");
            }
            return false;
        }
        return await OpenGuardedProjectFileAsync(normalized);
    }

    internal void ClearRecentProjects()
    {
        _recentProjects.ClearRecentProjects(out bool cleared);
        if (cleared) RefreshRecentProjectsMenu();
        if (_shell is { } shell)
            shell.OperationStatus = EditorLocalization.Text(cleared
                ? "Mda.Text.Ux.File.RecentProjectsCleared"
                : "Mda.Text.Ux.File.RecentProjectsClearFailed");
    }

    private void RememberOpenedOrSavedProject(string path)
    {
        _recentProjects.RecordProject(path);
        RefreshRecentProjectsMenu();
    }

    private void RememberProjectDirectory(string path) => _recentProjects.RecordProjectDirectory(path);
    private void RememberOpenDirectory(string path) => _recentProjects.RecordOpenDirectory(path);
    private void RememberExportDirectory(string path) => _recentProjects.RecordExportDirectory(path);

    private Task<IStorageFolder?> TryGetStartLocationAsync(params string?[] candidates) =>
        EditorFilePickerHelpers.TryGetSuggestedStartLocationAsync(StorageProvider, candidates);

    private async Task<string?> PickSaveFileAsync(FilePickerSaveOptions options)
    {
        if (SaveFilePickerOverride is { } picker)
            return await picker(options);
        using var file = await StorageProvider.SaveFilePickerAsync(options);
        return file?.TryGetLocalPath();
    }

    private async Task<string[]> PickOpenFilesAsync(FilePickerOpenOptions options)
    {
        if (OpenFilePickerOverride is { } picker)
            return await picker(options);
        var files = await StorageProvider.OpenFilePickerAsync(options);
        try
        {
            return files.Select(static file => file.TryGetLocalPath()).OfType<string>().ToArray();
        }
        finally
        {
            foreach (var file in files)
                file.Dispose();
        }
    }
}
