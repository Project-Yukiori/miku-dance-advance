// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Mda.App.Updates;
using Xunit;

namespace Mda.Integration.Tests;

public sealed class StartupUpdateTransferTests
{
    private const string Identity = "https://api.github.com/repositories/1458051780";
    private const string Old = "luochenYukitsune/miku-dance-advance";
    private const string Current = "Project-Yukiori/miku-dance-advance";
    private const string Tag = "v0.8.0-dev";
    private const string FileName = "MDA-0.8.0-dev-win-x64-setup.exe";
    private const string Asset = "https://github.com/" + Current + "/releases/download/" + Tag + "/" + FileName;
    private const string Cdn = "https://release-assets.githubusercontent.com/github-production-release-asset/1458051780/2c360915-cd64-48af-ab5f-750808a30347?sig=test";
    private static readonly string Hash = new('a', 64);

    [Theory]
    [InlineData(Old, Old, true)]
    [InlineData(Current, Current, true)]
    [InlineData(Old, Current, false)]
    [InlineData(Current, Old, false)]
    [InlineData(Current, "Project-Yukiori/miku-dance-advance2", false)]
    [InlineData(Current, "Project-Yukiorii/miku-dance-advance", false)]
    public async Task ReleaseMustBelongToTheVerifiedOwner(string owner, string claimed, bool allowed)
    {
        var network = new Network(owner) { Release = JsonRelease(claimed) };
        var release = await CheckAsync(network, allowed);
        Assert.Equal(Identity, network.Requests.First());
        Assert.Contains($"https://api.github.com/repos/{owner}/releases?per_page=5", network.Requests);
        if (allowed)
        {
            Assert.Equal(2, network.Requests.Count(x => x == Identity));
            Assert.Equal("0.8.0-dev", release!.Version);
            Assert.Equal(Hash, release.Package!.Sha256);
            Assert.Equal(Asset.Replace(Current, owner, StringComparison.Ordinal), release.Package.Url.AbsoluteUri);
        }
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("moved")]
    [InlineData("private")]
    [InlineData("different-id")]
    [InlineData("different-name")]
    [InlineData("malformed")]
    public async Task TrustCannotComeFromReleaseOrMirror(string failure)
    {
        var network = new Network(Old) { Fault = failure, Release = JsonRelease(Old) };
        await CheckAsync(network, false);
        Assert.Equal([Identity], network.Requests);
    }

    [Theory]
    [InlineData("github.com/", "github.com.example/")]
    [InlineData("github.com/", "github.com:444/")]
    [InlineData("github.com/", "other@github.com/")]
    [InlineData("github.com/", "github.com/x/../")]
    [InlineData("https:", "http:")]
    [InlineData("/download/", "/download//")]
    [InlineData("/download/", "/Download/")]
    [InlineData("/download/", "/download/%2e%2e/download/")]
    [InlineData("/download/", "/download/%2f")]
    [InlineData("setup.exe", "setup.exe?extra")]
    [InlineData("setup.exe", "setup.exe#tail")]
    [InlineData("setup.exe", "other.exe")]
    [InlineData(Tag, "v0.8.1-dev")]
    [InlineData(Current, Old)]
    public async Task InstallerMustMatchReleaseExactly(string from, string to)
    {
        await CheckAsync(new Network(Current) { Release = JsonRelease(Current, Asset.Replace(from, to, StringComparison.Ordinal)) }, false);
    }

    [Theory]
    [InlineData("/releases/latest")]
    [InlineData("/releases/tag/v0.8.1-dev")]
    [InlineData("/releases/tag/v0.8.0-dev/more")]
    [InlineData("/releases/tag/v0.8.0-dev?query")]
    public async Task TagMustMatchMetadata(string path) =>
        await CheckAsync(new Network(Current) { Release = JsonRelease(Current, page: "https://github.com/" + Current + path) }, false);

    [Theory]
    [InlineData(Old, true)]
    [InlineData(Current, true)]
    [InlineData("other/miku-dance-advance", false)]
    public async Task AtomUsesVerifiedTagAndDirectChecksums(string claimed, bool allowed)
    {
        var network = new Network(claimed == Old ? Old : Current) { AtomOwner = claimed };
        var release = await CheckAsync(network, allowed, atom: true);
        if (!allowed) return;
        Assert.Equal(Hash, release!.Package!.Sha256);
        Assert.Equal(Asset.Replace(Current, claimed, StringComparison.Ordinal), release.Package.Url.AbsoluteUri);
        Assert.DoesNotContain(network.Requests, x => x.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal) &&
            !x.StartsWith("https://github.com/", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("bad-atom-id")]
    [InlineData("different-tag")]
    [InlineData("no-direct-checksum")]
    [InlineData("changed-owner")]
    public async Task AtomCannotAuthorizeItself(string fault) =>
        await CheckAsync(new Network(Current) { Fault = fault }, false, atom: true);

    [Theory]
    [InlineData(Identity, "https://api.github.com/repositories/12")]
    [InlineData(Identity, "https://github.com/")]
    [InlineData(Asset, "https://github.com/other/repo/releases/latest")]
    [InlineData(Asset, "https://release-assets.githubusercontent.com/github-production-release-asset/14580517801/2c360915-cd64-48af-ab5f-750808a30347")]
    [InlineData(Asset, "https://release-assets.githubusercontent.com/other")]
    [InlineData(Asset, "https://example.org/file")]
    [InlineData(Asset, "https://ghfast.top/" + Asset)]
    [InlineData("https://ghfast.top/" + Asset, Cdn)]
    [InlineData(Identity, Cdn)]
    public async Task UnexpectedRedirectNeverContactsTarget(string start, string destination)
    {
        var network = new Network(Current) { Redirect = destination };
        using var client = new HttpClient(new HttpsOnlyRedirectHandler(network));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(start, TestContext.Current.CancellationToken));
        Assert.Equal([start], network.Requests);
    }

    [Fact]
    public async Task OfficialAssetMayUseItsOwnReleaseCdn()
    {
        var network = new Network(Current) { Redirect = Cdn };
        using var client = new HttpClient(new HttpsOnlyRedirectHandler(network));
        using var result = await client.GetAsync(Asset, TestContext.Current.CancellationToken);
        Assert.Equal([Asset, Cdn], network.Requests);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
    }

    [Theory]
    [InlineData("https://api.github.com/repos/other/miku-dance-advance/releases?per_page=5")]
    [InlineData("https://github.com/Project-Yukiori/miku-dance-advance/releases.atom?x")]
    [InlineData("https://github.com/other/../Project-Yukiori/miku-dance-advance/releases.atom")]
    public async Task NonCanonicalEndpointsAreRejectedBeforeContact(string url)
    {
        var network = new Network(Old);
        using var client = new HttpClient(network);
        var source = new GitHubReleaseUpdateMetadataSource(client);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            source.GetLatestAsync(new Uri(url), TestContext.Current.CancellationToken));
        Assert.Empty(network.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MirrorCannotInventChecksumsWhenDirectRequestFails(bool includeWrongDigest)
    {
        var sums = $"https://github.com/{Current}/releases/download/{Tag}/SHA256SUMS.txt";
        var json = JsonSerializer.Serialize(new[]
        {
            new
            {
                tag_name = Tag, html_url = $"https://github.com/{Current}/releases/tag/{Tag}",
                assets = new object[]
                {
                    new { name = FileName, browser_download_url = Asset, size = 32 },
                    new { name = "SHA256SUMS.txt", browser_download_url = sums,
                        digest = includeWrongDigest ? "sha256:" + Hash : null }
                }
            }
        });
        var network = new Network(Current) { Release = json, Fault = "no-direct-checksum" };
        using var client = new HttpClient(new HttpsOnlyRedirectHandler(network));
        var release = await new GitHubReleaseUpdateMetadataSource(client).GetLatestAsync(
            StartupUpdateConfiguration.GitHubReleasesApiEndpoint, TestContext.Current.CancellationToken);
        Assert.Null(release);
        Assert.Contains(sums, network.Requests);
        Assert.Equal(includeWrongDigest, network.Requests.Contains("https://ghfast.top/" + sums));
    }

    [Theory]
    [InlineData("https://api.github.com/repositories/14580517801")]
    [InlineData("https://github.com/bogus/miku-dance-advance/releases.atom")]
    [InlineData("https://ghfast.top.fake/" + Asset)]
    [InlineData("https://ghfast.top/https://github.com/other/repo/releases/download/v1.2.3/file")]
    [InlineData("https://ghfast.top/https://ghfast.top/" + Asset)]
    [InlineData(Cdn)]
    public async Task ProductionHandlerRejectsInvalidInitialRoute(string url)
    {
        var network = new Network(Current);
        using var client = new HttpClient(new HttpsOnlyRedirectHandler(network));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(url, TestContext.Current.CancellationToken));
        Assert.Empty(network.Requests);
    }

    [Fact]
    public async Task ExistingOldEndpointFollowsVerifiedIdentityAcrossTransfer()
    {
        var network = new Network(Old) { Release = JsonRelease(Old) };
        using var client = new HttpClient(new HttpsOnlyRedirectHandler(network));
        var source = new GitHubReleaseUpdateMetadataSource(client, architecture: "x64");
        var endpoint = new Uri($"https://api.github.com/repos/{Old}/releases?per_page=5");
        var token = TestContext.Current.CancellationToken;
        var before = await source.GetLatestAsync(endpoint, token);
        Assert.Equal(Asset.Replace(Current, Old, StringComparison.Ordinal), before?.Package?.Url.AbsoluteUri);
        network.Requests.Clear();
        network.Owner = Current;
        network.Release = JsonRelease(Current);
        var after = await source.GetLatestAsync(endpoint, token);
        Assert.Equal(Asset, after?.Package?.Url.AbsoluteUri);
        Assert.Equal([Identity, $"https://api.github.com/repos/{Current}/releases?per_page=5", Identity], network.Requests);
    }

    private static string JsonRelease(string name, string? download = null, string? page = null) =>
        JsonSerializer.Serialize(new[] { new
        {
            tag_name = Tag, html_url = page ?? $"https://github.com/{name}/releases/tag/{Tag}",
            assets = new[] { new
            {
                name = FileName, digest = "sha256:" + Hash, size = 32,
                browser_download_url = download ?? Asset.Replace(Current, name, StringComparison.Ordinal)
            } }
        } });

    private static async Task<StartupUpdateRelease?> CheckAsync(Network network, bool allowed, bool atom = false)
    {
        using var client = new HttpClient(new HttpsOnlyRedirectHandler(network));
        var options = StartupUpdateConfiguration.CreateProductionOptions();
        if (atom) options = options with { Endpoint = StartupUpdateConfiguration.GitHubReleasesAtomEndpoint };
        var service = new StartupUpdateService(options, "0.7.1-dev",
            () => new GitHubReleaseUpdateMetadataSource(client, options, "x64"), new EmptyStore());
        var result = await service.CheckAsync(TestContext.Current.CancellationToken);
        if (allowed) Assert.Equal(StartupUpdateStatus.Available, result.Status);
        else
        {
            Assert.True(result.Status is StartupUpdateStatus.InvalidMetadata or StartupUpdateStatus.Unavailable);
            Assert.Null(result.Release);
        }
        return result.Release;
    }

    private sealed class EmptyStore : IStartupUpdateSkipStore
    {
        public Task<string?> ReadAsync(CancellationToken cancellationToken) => Task.FromResult<string?>(null);
        public Task WriteAsync(string version, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class Network(string owner) : HttpMessageHandler
    {
        private int checks;
        public ConcurrentQueue<string> Requests { get; } = new();
        public string? Fault { get; init; }
        public string? Redirect { get; init; }
        public string Owner { get; set; } = owner;
        public string? Release { get; set; }
        public string? AtomOwner { get; init; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.AbsoluteUri;
            Requests.Enqueue(url);
            var response = Reply(url);
            response.RequestMessage ??= request;
            return Task.FromResult(response);
        }

        private HttpResponseMessage Reply(string url)
        {
            if (Redirect is not null && Requests.Count == 1)
                return new(HttpStatusCode.Redirect) { Headers = { Location = new Uri(Redirect) } };
            if (url == Cdn) return Ok("cdn");
            if (url == Identity)
            {
                if (Fault == "missing") return new(HttpStatusCode.ServiceUnavailable);
                if (Fault == "malformed") return Ok("[]");
                var name = Fault switch
                {
                    "different-name" => "other/miku-dance-advance",
                    "changed-owner" when Interlocked.Increment(ref checks) > 1 => Old,
                    _ => Owner
                };
                var response = Ok(JsonSerializer.Serialize(new
                {
                    id = Fault == "different-id" ? 42 : 1458051780, full_name = name, @private = Fault == "private"
                }));
                if (Fault == "moved")
                    response.RequestMessage = new(HttpMethod.Get, "https://mirror.invalid/repositories/1458051780");
                return response;
            }
            if (url.StartsWith("https://api.github.com/", StringComparison.Ordinal) && Release is not null) return Ok(Release);
            if (url.EndsWith("/releases.atom", StringComparison.Ordinal))
            {
                var id = Fault == "bad-atom-id" ? 42 : 1458051780;
                var tag = Fault == "different-tag" ? "v0.9.0" : Tag;
                return Ok($"""
                    <feed xmlns="http://www.w3.org/2005/Atom"><entry>
                    <id>tag:github.com,2008:Repository/{id}/{tag}</id>
                    <link href="https://github.com/{AtomOwner ?? Owner}/releases/tag/{Tag}"/>
                    </entry></feed>
                    """);
            }
            if (url.EndsWith("/SHA256SUMS.txt", StringComparison.Ordinal))
                return Fault == "no-direct-checksum" && url.StartsWith("https://github.com/", StringComparison.Ordinal)
                    ? new(HttpStatusCode.NotFound) : Ok($"{Hash} *{FileName}");
            return url.EndsWith("/" + FileName, StringComparison.Ordinal) ? Ok(new string('x', 32)) : new(HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
    }
}
