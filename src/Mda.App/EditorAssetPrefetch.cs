// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.ExceptionServices;
using Yukiori.Application;
using Yukiori.Core;
using Yukiori.Formats;

namespace Mda.App;

/// <summary>Background model parsing and image decoding for one project open. The project reader still asks
/// for every model in layout order; each request joins the prepared result or prepares it inline, so results,
/// diagnostics and the first reported failure follow request order. The total decoded pixel limit
/// also covers in-flight work, so the image that exceeds it may depend on scheduling. Disposing cancels and joins all
/// background work and releases every cached entry; nothing is retained after the open returns.</summary>
internal sealed class EditorAssetPrefetch : IDisposable
{
    private static readonly AsyncLocal<EditorAssetPrefetch?> current = new();
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly EditorAssetPrefetch? previous;
    private readonly long modelMaxBytes;
    private readonly Dictionary<string, Task<PmxModel>?> models = new(PathComparer);

    private EditorAssetPrefetch(long modelMaxBytes, long textureMaxBytes, EditorAssetPrefetch? previous)
    {
        this.modelMaxBytes = modelMaxBytes;
        this.previous = previous;
        Batch = new(new(textureMaxBytes));
    }

    internal static EditorAssetPrefetch? Current => current.Value;
    internal EditorTextureBatch Batch { get; }
    internal SceneTextureCache Textures => Batch.Cache;

    internal static EditorAssetPrefetch Begin(long modelMaxBytes, long textureMaxBytes = EditorTextureBudget.DefaultBytes)
    {
        var scope = new EditorAssetPrefetch(modelMaxBytes, textureMaxBytes, current.Value);
        current.Value = scope;
        return scope;
    }

    /// <summary>Starts parsing each distinct model and decoding its images under the shared budget.</summary>
    internal void PrefetchModels(IReadOnlyList<string> paths, CancellationToken token)
    {
        lock (models)
            foreach (var path in paths)
                if (!models.ContainsKey(path))
                    models.Add(path, Textures.Schedule(cancellation =>
                    {
                        var model = EditorProjectWorkspace.ReadModel(path, modelMaxBytes, cancellation);
                        PrefetchTextures(Batch, model, Path.GetDirectoryName(Path.GetFullPath(path))!, cancellation);
                        return model;
                    }, token));
    }

    /// <summary>The project loader callback. A prepared parse is consumed once; repeated instances of the
    /// same file parse again, exactly as before, and reuse the decoded images.</summary>
    internal SceneAnimationModelAsset LoadModel(string path, CancellationToken token)
    {
        Task<PmxModel>? prepared = null;
        if (!string.IsNullOrWhiteSpace(path))
        {
            string normalized = Path.GetFullPath(path);
            lock (models) if (models.TryGetValue(normalized, out prepared)) models[normalized] = null;
        }
        PmxModel? model = null;
        if (prepared is not null)
        {
            try { prepared.Wait(token); }
            catch (AggregateException) { }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            token.ThrowIfCancellationRequested();
            if (prepared.IsCompletedSuccessfully) model = prepared.Result;
            else if (prepared.IsFaulted && prepared.Exception!.InnerException is not OperationCanceledException)
                ExceptionDispatchInfo.Capture(prepared.Exception.InnerException!).Throw();
        }
        model ??= EditorProjectWorkspace.ReadModel(path!, modelMaxBytes, token);
        return EditorProjectWorkspace.CreateModelAsset(model, path!, token);
    }

    internal static void PrefetchTextures(EditorTextureBatch batch, PmxModel model, string root, CancellationToken token,
        Func<string, bool>? retained = null)
    {
        foreach (var relative in PmxOriginalStyleAdapter.RequestedTextures(model))
        {
            string path;
            // Invalid tokens are reported by the ordered load, with its original message.
            try { path = EditorTextureLoader.ResolveLocalPath(root, relative); }
            catch (Exception) { continue; }
            if (retained?.Invoke(path) == true) continue;
            batch.Cache.Prefetch(path, relative, cancellation => EditorTextureLoader.Load(root, relative, cancellation, batch.Budget), token);
        }
    }

    internal static SceneTexture? LoadTexture(EditorTextureBatch batch, string root, string relative, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(relative)) return null;
        string path = EditorTextureLoader.ResolveLocalPath(root, relative);
        return batch.Cache.Load(path, relative, cancellation => EditorTextureLoader.Load(root, relative, cancellation, batch.Budget), token);
    }

    /// <summary>Uses the current open's images when one is active; otherwise decodes directly.</summary>
    internal static SceneTexture? LoadTexture(string root, string relative, CancellationToken token)
        => Current is { } scope ? LoadTexture(scope.Batch, root, relative, token) : EditorTextureLoader.Load(root, relative, token);

    public void Dispose()
    {
        if (ReferenceEquals(current.Value, this)) current.Value = previous;
        Batch.Dispose();
    }
}
