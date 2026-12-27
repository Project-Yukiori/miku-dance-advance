// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Yukiori.Plugins.Contracts;

namespace EngineInfo;

public sealed class Info : IMdaPlugin, IPluginCommand
{
    public LocalizedText Title { get; } = LocalizedText.From("Engine info");
    public LocalizedText? Description => null;
    private int api;

    public ValueTask StartAsync(IPluginContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        api = context.Host.ApiVersion;
        context.RegisterExtension(PluginCapabilities.EditorCommands, "info", this);
        return ValueTask.CompletedTask;
    }

    public ValueTask<PluginCommandResult> ExecuteAsync(PluginCommandContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(new PluginCommandResult($"API {api}"));
    }

    public ValueTask StopAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
