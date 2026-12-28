// SPDX-License-Identifier: MPL-2.0

using Yukiori.Application;
using Yukiori.Application.Commands;
using Yukiori.Plugins.Contracts;
using static Mda.App.EditorModernProjectPersistence;
using static Mda.App.Commands.HostCommandJson;

namespace Mda.App.Commands;

internal sealed class AuthoringCommandHandler : IHostCommandDomainHandler
{
    internal const string Motion = "motion.vmd.import";
    internal const string Camera = "camera.vmd.import";
    internal const string Audio = "media.audio.add";
    internal const string Open = "scene.open";
    internal const string SaveAs = "scene.save_as";
    internal const string LookGet = "look.get";
    internal const string LookSet = "look.set";

    private record FileInput(string Path);
    private sealed record SaveInput(string Path, bool Overwrite = false) : FileInput(Path);
    private record CameraInput(string Path, int AnsiCodePage = 932) : FileInput(Path);
    private sealed record MotionInput(string Path, Guid ObjectId, int AnsiCodePage = 932) : CameraInput(Path, AnsiCodePage);
    private sealed record LookInput(string? DefaultStyleId = null, Dictionary<Guid, string?>? ModelOverrides = null,
        Dictionary<string, PmaPluginParameterBag>? StyleGlobalParameters = null,
        PmaSkyEnvironmentDocument? SkyEnvironment = null, PmaPostProcessStackEntry[]? PostProcessStack = null);

    public IReadOnlyList<HostCommandRegistration> GetRegistrations() =>
    [
        new(Motion, CommandScopes.MotionImport, ImportAsync) { PayloadType = typeof(MotionInput) },
        new(Camera, CommandScopes.CameraImport, ImportAsync) { PayloadType = typeof(CameraInput) },
        new(Audio, CommandScopes.MediaWrite, ImportAsync) { PayloadType = typeof(FileInput) },
        new(Open, CommandScopes.ProjectIo, ProjectAsync) { PayloadType = typeof(FileInput) },
        new(SaveAs, CommandScopes.ProjectIo, ProjectAsync) { PayloadType = typeof(SaveInput) },
        new(LookGet, CommandScopes.LookRead, ReadAsync),
        new(LookSet, CommandScopes.LookWrite, UpdateAsync) { PayloadType = typeof(LookInput) }
    ];

    private static void RequireTarget(CommandExecutionContext context)
    {
        if (context.Envelope.DocumentId is null || context.Envelope.ExpectedRevision is null)
            throw RejectInvalidPayload("Supply documentId and expectedRevision.");
    }

    internal static string? OverwritePath(string json)
    {
        var input = Deserialize<SaveInput>(json);
        return input.Overwrite ? CheckedPath(input.Path, ".pma") : null;
    }

    private static string CheckedPath(string path, string extension)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            !extension.Equals(Path.GetExtension(path), StringComparison.OrdinalIgnoreCase))
            throw RejectInvalidPayload($"Expected an absolute {extension} path.");
        return Path.GetFullPath(path);
    }

    private static WorkspacePluginStagedTransaction Stage(IWorkspaceTransaction tx) =>
        tx as WorkspacePluginStagedTransaction ?? throw new NotSupportedException("Requires an editor workspace.");

    private static async ValueTask<CommandTargetOutcome> ImportAsync(CommandExecutionContext context,
        HostCommandExecution execution, CancellationToken token)
    {
        RequireTarget(context);
        string json = context.CanonicalPayloadJson;
        string name = context.Envelope.CommandName;
        if (name == Audio)
        {
            var path = CheckedPath(Deserialize<FileInput>(json).Path, ".wav");
            var asset = SceneMediaAsset.Load(path, token);
            var id = await execution.ExecuteWorkspaceEditAsync(context.Envelope.CallerId,
                CommandDomainScopes.CharacterWriteCapabilities, $"Command: {name}",
                tx => ValueTask.FromResult(Stage(tx).AddAudio(asset)), token).ConfigureAwait(false);
            return new(Serialize(new { trackId = id }));
        }
        CameraInput input = name == Motion ? Deserialize<MotionInput>(json) : Deserialize<CameraInput>(json);
        Guid? objectId = (input as MotionInput)?.ObjectId;
        if (objectId == Guid.Empty || input.AnsiCodePage <= 0)
            throw RejectInvalidPayload("Invalid objectId or ansiCodePage.");
        string vmd = CheckedPath(input.Path, ".vmd");
        await execution.ExecuteWorkspaceEditAsync(context.Envelope.CallerId,
            CommandDomainScopes.MotionWriteCapabilities, $"Command: {name}", tx =>
            {
                Stage(tx).ImportVmd(objectId, vmd, input.AnsiCodePage, token);
                return ValueTask.FromResult(true);
            }, token).ConfigureAwait(false);
        return new(Serialize(new { objectId, imported = true }));
    }

    private static async ValueTask<CommandTargetOutcome> ProjectAsync(CommandExecutionContext context,
        HostCommandExecution execution, CancellationToken token)
    {
        RequireTarget(context);
        if (execution.Host is not EditorWorkspaceCommandHostAdapter editor)
            throw new NotSupportedException("Requires an editor workspace.");
        bool open = context.Envelope.CommandName == Open;
        FileInput input = open ? Deserialize<FileInput>(context.CanonicalPayloadJson)
            : Deserialize<SaveInput>(context.CanonicalPayloadJson);
        string path = CheckedPath(input.Path, ".pma");
        var documentId = await editor.ProjectIoAsync(execution.RequireExpectedDocumentGuid(), path,
            open, input is SaveInput { Overwrite: true }, token).ConfigureAwait(false);
        string result = Serialize(new { documentId, path });
        return open ? new(result, MutationKind: RevisionMutationKind.SwitchDocument,
            NewDocumentId: documentId.ToString("D"), NewDocumentInitialRevision: 0, IrreversibleCommit: true)
            : new(result, IrreversibleCommit: true);
    }

    private static async ValueTask<CommandTargetOutcome> ReadAsync(CommandExecutionContext context,
        HostCommandExecution execution, CancellationToken token)
    {
        EnsureEmptyObject(context.CanonicalPayloadJson);
        var snapshot = await execution.CaptureVerifiedSnapshotAsync(context.Envelope.CallerId, token).ConfigureAwait(false);
        if (snapshot.EngineMode != "Modern")
            throw new NotSupportedException("Appearance commands require a modern workspace.");
        var scene = snapshot.Scene;
        var sky = scene.SkyEnvironment;
        return new(Serialize(new LookInput(scene.Styles.DefaultStyleId,
            scene.Styles.ModelOverrides.ToDictionary(p => p.Key, p => (string?)p.Value),
            scene.Styles.StyleGlobalParameters.ToDictionary(p => p.Key, p => ToBag(p.Value)),
            new(sky.Enabled, sky.EnvironmentId, sky.Parameters is null ? null : ToBag(sky.Parameters)),
            scene.PostProcessStack.Select(e => new PmaPostProcessStackEntry(e.EffectId, e.Enabled,
                e.Parameters is null ? null : ToBag(e.Parameters))).ToArray())), AdvancesRevision: false, EmitEvent: false);
    }

    private static async ValueTask<CommandTargetOutcome> UpdateAsync(CommandExecutionContext context,
        HostCommandExecution execution, CancellationToken token)
    {
        RequireTarget(context);
        var input = Deserialize<LookInput>(context.CanonicalPayloadJson);
        if (input.DefaultStyleId is null && input.ModelOverrides is not { Count: > 0 } &&
            input.StyleGlobalParameters is not { Count: > 0 } && input.SkyEnvironment is null && input.PostProcessStack is null)
            throw RejectInvalidPayload("No appearance changes supplied.");
        await execution.ExecuteWorkspaceEditAsync(context.Envelope.CallerId, CommandDomainScopes.LookCapabilities,
            $"Command: {LookSet}", tx =>
            {
                var staged = Stage(tx);
                if (tx.Snapshot.EngineMode != "Modern")
                    throw new NotSupportedException("Appearance commands require a modern workspace.");
                if (input.DefaultStyleId is { } style) staged.SetDefaultStyle(style, allowMissing: true);
                foreach (var (id, value) in input.ModelOverrides ?? [])
                    staged.SetModelStyleOverride(id, value, allowMissing: true);
                if (input.StyleGlobalParameters is { } globals)
                {
                    PmaPluginExtensionCodecs.EncodeStyleGlobalParameters(new(globals));
                    foreach (var (id, bag) in globals)
                    {
                        if (bag is null || id != bag.StyleId) throw RejectInvalidPayload("Style key must match styleId.");
                        staged.SetStyleGlobalParameters(id, FromBag(bag));
                    }
                    PmaPluginExtensionCodecs.EncodeStyleGlobalParameters(new(
                        staged.StagedStyleGlobals.ToDictionary(p => p.Key, p => ToBag(p.Value))));
                }
                if (input.PostProcessStack is { } stack)
                {
                    if (stack.Any(e => e is null)) throw RejectInvalidPayload("Null effect.");
                    PmaPluginExtensionCodecs.EncodePostProcessStack(new(stack));
                    staged.SetPostProcessStack(stack.Select(e => new PostProcessEntryConfig(e.EffectId, e.Enabled,
                        e.Parameters is null ? null : FromBag(e.Parameters))).ToArray());
                }
                if (input.SkyEnvironment is { } sky)
                {
                    PmaPluginExtensionCodecs.EncodeSkyEnvironment(sky);
                    staged.SetSkyEnvironment(new(sky.Enabled, sky.EnvironmentId,
                        sky.Parameters is null ? null : FromBag(sky.Parameters)));
                }
                return ValueTask.FromResult(true);
            }, token).ConfigureAwait(false);
        return new("{\"updated\":true}");
    }
}
