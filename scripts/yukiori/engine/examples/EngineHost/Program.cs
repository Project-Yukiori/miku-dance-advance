// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Yukiori.Physics;
using Yukiori.Physics.Bepu;
using Yukiori.Physics.Bullet;
using Yukiori.Plugins;
using Yukiori.Plugins.Contracts;

try
{
    return await RunAsync(args);
}
catch (Exception error)
{
    Console.Error.WriteLine(error);
    return 1;
}

static async Task<int> RunAsync(string[] args)
{
    switch (args)
    {
        case ["animation"]:
            using (var actor = Ball.Load())
            {
                foreach (var frame in new[] { 0, 4, 0 })
                {
                    actor.SampleAt(frame);
                    var position = actor.BoneWorldMatrices.Single().Translation;
                    if (position != new Vector3(0, 8 + frame, 0))
                        throw new InvalidOperationException($"Frame {frame}: {position}");
                    Console.WriteLine($"frame={frame} root={position}");
                }
            }
            break;
        case ["bepu"]:
        case ["bullet"]:
            Physics(args[0]);
            break;
        case ["plugin"]:
            await CommandAsync();
            break;
        case ["render", var directory]:
            Frames.Render(directory);
            break;
        case ["video", var output, var ffmpeg, var ffprobe]:
            await Frames.EncodeAsync(output, ffmpeg, ffprobe);
            break;
        default:
            Console.Error.WriteLine("animation | bepu | bullet | plugin | render DIR | video DIR FFMPEG FFPROBE");
            return 2;
    }
    Console.WriteLine($"PASS {args[0]}");
    return 0;
}

static void Physics(string kind)
{
    using var actor = Ball.Load();
    Vector3 gravity = new(0, -225, 0);
    ICharacterPhysicsBackend backend = kind == "bepu"
        ? new MmdBepuPhysicsBackend(gravity, groundY: null)
        : new BulletCharacterPhysicsBackend(gravity, groundY: null);
    actor.EnablePhysicsAt(backend, 0);
    // Fixed 120 Hz semi-implicit Euler. The dynamic body drives the bone, overriding the clip.
    for (int k = 1; k <= 8; ++k)
    {
        actor.Advance(k / 4d, 1d / 120);
        float expected = 8 - k * (k + 1) / 128f;
        if (actor.PhysicsLastStepCount != 1 || actor.PhysicsFaulted ||
            actor.BoneWorldMatrices.Single().Translation.Y != expected ||
            backend.GetBodyWorldTransform(0).Translation.Y != expected)
            throw new InvalidOperationException($"Unexpected {kind} step {k}.");
    }
    Console.WriteLine($"{actor.PhysicsBackendName} Y={actor.BoneWorldMatrices.Single().Translation.Y}");
    actor.ResetPhysics(0);
    if (actor.BoneWorldMatrices.Single().Translation.Y != 8)
        throw new InvalidOperationException("Reset failed.");
}

static async Task CommandAsync()
{
    const string id = "example.info";
    const string capability = PluginCapabilities.EditorCommands;
    await using var manager = new PluginManager(new(new(1, 0, 0), 3, "zh-CN"),
        [new(capability, typeof(IPluginCommand))]);
    var scan = await manager.RefreshAsync([Path.Combine(AppContext.BaseDirectory, "plugins")]);
    if (!scan.Succeeded) throw new InvalidOperationException(scan.Diagnostic);
    var enabled = await manager.EnableAsync(id, CancellationToken.None);
    if (!enabled.Succeeded) throw new InvalidOperationException(enabled.Diagnostic);
    var command = manager.Extensions.GetExtensions<IPluginCommand>(capability).Single();
    var context = new PluginCommandContext("zh-CN", WorkspaceSelectionSummary.Empty, null);
    var result = await command.Value.ExecuteAsync(context, CancellationToken.None);
    if (command.RegistrationId != "info" || result.Message != "API 3")
        throw new InvalidOperationException("Unexpected command response.");
    Console.WriteLine(result.Message);
    var disabled = await manager.DisableAsync(id, CancellationToken.None);
    if (!disabled.Succeeded || manager.Extensions.GetExtensions<IPluginCommand>(capability).Any())
        throw new InvalidOperationException(disabled.Diagnostic ?? "Command still registered.");
}
