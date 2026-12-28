// SPDX-License-Identifier: MPL-2.0

using System.IO.Pipes;
using System.Text.Json;
using Mda.App.Mcp;
using Yukiori.Application.Commands;
using Yukiori.Application.Mcp;

namespace Mda.App.Commands;

internal static class LocalCommandHost
{
    internal static bool IsRequested(string[] args) =>
        args is ["--command-pipe" or "--mcp-stdio", ..];

    internal static async Task<int> RunAsync(string[] args)
    {
        try
        {
            bool pipe = args[0] == "--command-pipe";
            int start = pipe ? 2 : 1;
            if (args.Length < start || !Console.IsInputRedirected || !Console.IsOutputRedirected)
                return 2;

            var scopes = CommandScopeSet.From(CommandDomainScopes.All.Scopes.Where(McpScopes.ReadOnlySet.Contains));
            string? approvalInput = null, approvalOutput = null;
            string? previewRoot = null;
            bool explicitScopes = false;
            for (int i = start; i < args.Length; i++)
            {
                if (args[i] == "--scopes" && !explicitScopes && i + 1 < args.Length)
                {
                    scopes = CommandScopeSet.From(args[++i].Split(','));
                    if (!CommandDomainScopes.All.Covers(scopes)) return 2;
                    explicitScopes = true;
                }
                else if (args[i] == "--preview-output-root" && previewRoot is null && i + 1 < args.Length)
                {
                    var root = args[++i];
                    if (!Path.IsPathFullyQualified(root) || !Directory.Exists(root)) return 2;
                    previewRoot = Path.GetFullPath(root);
                }
                else if (!pipe && args[i] == "--approval-handles" && approvalInput is null && i + 2 < args.Length)
                {
                    approvalInput = args[++i];
                    approvalOutput = args[++i];
                }
                else return 2;
            }

            using var workspace = new EditorProjectWorkspace();
            if (pipe)
            {
                if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(args[1])) return 2;
                var token = Environment.GetEnvironmentVariable("MDA_COMMAND_TOKEN");
                if (token is not { Length: 64 } || !token.All(char.IsAsciiHexDigit)) return 2;
                Environment.SetEnvironmentVariable("MDA_COMMAND_TOKEN", null, EnvironmentVariableTarget.Process);
                await using var endpoint = new NamedPipeCommandTransportListener(args[1]);
                await using var service = HostCommandIpcService.CreateForWorkspace(workspace, endpoint,
                    new() { DefaultGrantedScopes = scopes, PrimarySessionToken = token, PreviewOutputRoot = previewRoot });
                await service.StartAsync().ConfigureAwait(false);
                await endpoint.Ready.ConfigureAwait(false);
                await Console.Out.WriteLineAsync("ready").ConfigureAwait(false);
                await Console.In.ReadLineAsync().ConfigureAwait(false);
                return 0;
            }

            await using var listener = new InMemoryCommandTransportListener();
            await using var host = HostCommandIpcService.CreateForWorkspace(workspace, listener,
                new() { DefaultGrantedScopes = CommandScopeSet.Empty, PreviewOutputRoot = previewRoot });
            await host.StartAsync().ConfigureAwait(false);
            await using var peer = new MdaMcpHostBridge(host, Console.OpenStandardInput(), Console.OpenStandardOutput(),
                "local-mcp", McpAuthorizationPolicy.CreateCustom(allowedScopes: scopes));
            if (approvalInput is null)
                await peer.RunAsync().ConfigureAwait(false);
            else
            {
                // A trusted launcher owns both anonymous pipes. Neither handle belongs to the MCP client.
                using var input = new AnonymousPipeClientStream(PipeDirection.In, approvalInput);
                using var output = new AnonymousPipeClientStream(PipeDirection.Out, approvalOutput!);
                using var reader = new StreamReader(input);
                using var writer = new StreamWriter(output) { AutoFlush = true };
                var control = Task.Run(() => RunApprovalsAsync(peer.Confirmations, reader, writer));
                var session = peer.RunAsync();
                await (await Task.WhenAny(session, control).ConfigureAwait(false)).ConfigureAwait(false);
            }
            return 0;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or UnauthorizedAccessException)
        {
            return 1;
        }
    }

    internal static async Task RunApprovalsAsync(IMcpConfirmationHostAuthority authority, TextReader reader, TextWriter writer)
    {
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            var parts = line.Split(' ');
            string? token = null;
            if (parts is ["approve", var id, var hash] && authority.TryGetChallenge(id, out var challenge)
                && challenge?.CanonicalArgumentsHash == hash)
                token = authority.Approve(id, "local-operator").PlaintextToken;
            else if (parts is ["deny", var denied])
                authority.Deny(denied, "local-operator");
            await writer.WriteLineAsync(JsonSerializer.Serialize(new { token })).ConfigureAwait(false);
        }
    }
}
