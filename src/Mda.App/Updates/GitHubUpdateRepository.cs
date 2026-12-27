// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;

namespace Mda.App.Updates;

/// <summary>
/// Resolve the owner from GitHub for each check. The old name is a pre-1.0 compatibility
/// route, never an independent authority. A transfer during a check requires a new check.
/// </summary>
internal sealed class GitHubUpdateRepository
{
    private const long RepositoryId = 1458051780;
    private const string Legacy = "luochenYukitsune/miku-dance-advance";
    private const string Organization = StartupUpdateConfiguration.GitHubRepository;
    private const string Checksums = "SHA256SUMS.txt";

    internal static readonly Uri Identity = new($"https://api.github.com/repositories/{RepositoryId}");
    internal static readonly string AtomIdPrefix = $"tag:github.com,2008:Repository/{RepositoryId}/";

    private GitHubUpdateRepository(string name) => Name = name;
    internal string Name { get; }
    internal Uri Api => new($"https://api.github.com/repos/{Name}/releases?per_page=5");
    internal Uri Atom => new($"https://github.com/{Name}/releases.atom");
    internal string TagPrefix => $"https://github.com/{Name}/releases/tag/";
    internal string Download(string tag, string file) =>
        $"https://github.com/{Name}/releases/download/{Uri.EscapeDataString(tag)}/{Uri.EscapeDataString(file)}";

    internal static GitHubUpdateRepository Parse(byte[] bytes)
    {
        using var doc = JsonDocument.Parse(bytes);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number ||
            !id.TryGetInt64(out var number) || number != RepositoryId ||
            !root.TryGetProperty("private", out var visibility) || visibility.ValueKind != JsonValueKind.False ||
            !root.TryGetProperty("full_name", out var name) || name.ValueKind != JsonValueKind.String ||
            name.GetString() is not (Legacy or Organization))
            throw new InvalidDataException("GitHub did not confirm the public update repository.");
        return new(name.GetString()!);
    }

    // An endpoint selects the feed format only. Never fetch an owner taken from a caller or mirror.
    internal static bool IsFeed(Uri uri, bool atom)
    {
        foreach (var name in new[] { Legacy, Organization })
        {
            var repo = new GitHubUpdateRepository(name);
            if (uri.OriginalString == (atom ? repo.Atom : repo.Api).AbsoluteUri) return true;
        }
        return false;
    }

    // The production handler is also shared by the download and range-probe clients.
    internal static bool IsRequest(Uri uri)
    {
        if (uri.OriginalString == Identity.AbsoluteUri || IsFeed(uri, atom: false) ||
            IsFeed(uri, atom: true) || IsDownload(uri)) return true;

        foreach (var mirror in StartupUpdateConfiguration.DefaultDownloadMirrorBases)
        {
            if (uri.OriginalString.StartsWith(mirror.AbsoluteUri, StringComparison.Ordinal) &&
                Uri.TryCreate(uri.OriginalString[mirror.AbsoluteUri.Length..], UriKind.Absolute, out var inner))
                return IsDownload(inner) || (StartupUpdateConfiguration.DefaultMirrorBases.Contains(mirror) &&
                    IsFeed(inner, atom: true));
        }
        return false;
    }

    internal static bool IsDownload(Uri uri)
    {
        if (uri is not { IsAbsoluteUri: true, Host: "github.com" } || uri.OriginalString != uri.AbsoluteUri)
            return false;
        var segments = uri.AbsolutePath.Split('/');
        if (segments is not ["", _, _, "releases", "download", var tag, var file] ||
            $"{segments[1]}/{segments[2]}" is not (Legacy or Organization)) return false;
        var version = tag.StartsWith('v') || tag.StartsWith('V') ? tag[1..] : tag;
        return UpdateVersion.TryParse(version, out _) && (file == Checksums || IsInstaller(file, version)) &&
            uri.AbsoluteUri == $"https://github.com{uri.AbsolutePath}";
    }

    internal static bool IsInstaller(string file, string version) =>
        file == $"MDA-{version}-win-x64-setup.exe" || file == $"MDA-{version}-win-arm64-setup.exe";

    // The signed query is opaque. Only a direct GitHub asset can redirect, and only to
    // the release asset namespace of this numeric repository. Feeds never redirect.
    internal static bool AllowsRedirect(Uri source, Uri target)
    {
        string prefix = $"https://release-assets.githubusercontent.com/github-production-release-asset/{RepositoryId}/";
        return IsDownload(source) && target.IsAbsoluteUri && target.Fragment.Length == 0 &&
            target.OriginalString.StartsWith(prefix, StringComparison.Ordinal) &&
            target.AbsoluteUri.StartsWith(prefix, StringComparison.Ordinal) &&
            Guid.TryParseExact(target.OriginalString[prefix.Length..].Split('?')[0], "D", out _);
    }

    internal static bool MatchesResponse(Uri request, Uri? final) =>
        final is { IsAbsoluteUri: true } &&
        (request.OriginalString == final.OriginalString || AllowsRedirect(request, final));
}
