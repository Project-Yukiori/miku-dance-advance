// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;
using System.Text.Json.Serialization;
using Yukiori.Application;
using Yukiori.Physics.Runtime;

namespace Yukiori.PmaCli;

internal static class Program
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    public static int Main(string[] args)
    {
        try
        {
            if (args.Length < 2) return Usage();
            string path = Path.GetFullPath(args[1]);
            object result;
            switch (args[0])
            {
                case "inspect-pmx" when args.Length == 2:
                    result = Models.Describe(path);
                    break;
                case "inspect" or "validate" when args.Length == 2:
                    result = Inspect(path, args[0] == "validate");
                    break;
                case "pack" or "import-pmm" when args.Length >= 3:
                    bool import = args[0] == "import-pmm";
                    var options = args[3..].ToList();
                    bool allow = options.Remove("--allow-missing-dependencies");
                    bool verify = options.Remove("--verify");
                    string? Take(string key)
                    {
                        int i = options.IndexOf(key);
                        if (i < 0 || i + 1 >= options.Count) return null;
                        string value = options[i + 1];
                        options.RemoveRange(i, 2);
                        return value;
                    }
                    string? physics = import ? Take("--physics") : null;
                    string? style = import ? Take("--style") : null;
                    var headers = new Dictionary<int, string>();
                    while (import && Take("--model-header") is { } pair)
                    {
                        int separator = pair.IndexOf('=');
                        if (separator < 1 || !byte.TryParse(pair.AsSpan(0, separator), System.Globalization.NumberStyles.None,
                            System.Globalization.CultureInfo.InvariantCulture, out byte index)
                            || string.IsNullOrWhiteSpace(pair[(separator + 1)..]) || !headers.TryAdd(index, pair[(separator + 1)..]))
                            return Usage();
                    }
                    if (options.Count != 0 || import && (physics is null || style is null)) return Usage();
                    string destination = Path.GetFullPath(args[2]);
                    if (!Path.GetExtension(destination).Equals(".pma", StringComparison.OrdinalIgnoreCase))
                        return Usage();
                    if (Path.Exists(destination)) throw new IOException("Destination already exists.");
                    using (var project = import ? Pmm.Import(path, physics!, style!, headers) : Recipe.Build(path))
                        Console.WriteLine(Save(project, destination, allow, verify));
                    return 0;
                default: return Usage();
            }
            Console.WriteLine(JsonSerializer.Serialize(result, Json));
            return 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.Error.WriteLine(JsonSerializer.Serialize(new { error = ex.Message, cause = ex.InnerException?.Message }, Json));
            return 1;
        }
    }

    private static int Usage()
    {
        Console.Error.WriteLine("inspect-pmx MODEL | inspect PACKAGE | validate PACKAGE | " +
            "pack RECIPE NEW.pma | import-pmm PROJECT NEW.pma --physics Bullet|BepuMmd|Bepu --style ID [--model-header INDEX=NAME] " +
            "(pack/import-pmm: [--verify] [--allow-missing-dependencies])");
        return 2;
    }

    private const string Skipped = PmaProjectStore.SkippedTexturesExtensionName;

    private static string Save(Project project, string destination, bool allow, bool verify)
    {
        using var snapshot = PmaProjectStore.CaptureSnapshot(project.Session, new()
        {
            OptionalExtensions = project.Extensions,
            ReportSkippedTextures = true,
            LeaveMissingModelDependenciesEmpty = allow
        });
        string stage = Path.Combine(Path.GetDirectoryName(destination)!, Guid.NewGuid().ToString("N") + ".pma");
        try { snapshot.SaveNewCopy(stage); }
        catch (PmaSaveCommittedException error)
        {
            File.Delete(stage);
            throw new IOException("Temporary package cleanup failed before publication.", error.InnerException);
        }
        try
        {
            var report = JsonSerializer.Serialize(new { report = Inspect(stage, verify, rejectSkipped: !allow), project.Diagnostics }, Json);
            File.Move(stage, destination, overwrite: false);
            return report;
        }
        catch
        {
            File.Delete(stage);
            throw;
        }
    }

    private static object Inspect(string path, bool full, bool rejectSkipped = false)
    {
        var m = PmaProjectStore.InspectPackageMetadata(path);
        if (rejectSkipped && m.OptionalExtensions.TryGetValue(Skipped, out var omitted))
            throw new InvalidDataException("External textures: " + omitted.GetRawText());
        using var loaded = full ? PmaProjectStore.Load(path, Path.Combine(Path.GetTempPath(), "PmaCli"),
            Models.Load, ProjectPhysicsRuntime.CreateProjectProvider()) : null;
        var session = loaded?.Session;
        if (session is not null)
            foreach (var track in session.Media.Where(t => t.Kind == SceneMediaKind.Audio))
                _ = PcmWaveInfo.Read(track.Asset);
        return new
        {
            m.Format, m.Version, m.ProjectSchema, m.ProjectId, m.Producer, m.FileCount, m.ModelOriginalSourcePaths,
            extensions = m.OptionalExtensions.Keys.Order(StringComparer.Ordinal),
            skippedTextures = m.OptionalExtensions.TryGetValue(Skipped, out var skipped) ? skipped : (JsonElement?)null,
            validated = full, diagnostics = loaded?.Diagnostics,
            physics = session?.Settings.Physics.EffectiveBackend, style = session?.RenderingStyles.DefaultStyle.StableId,
            models = session?.Objects.Select(o => new { o.Id, o.Name, purpose = session.GetModelPurpose(o.Id),
                style = session.GetRenderingStyle(o.Id).StableId }).ToArray(),
            lights = session?.Lighting.Lights.Count, groups = session?.Lighting.Groups.Count,
            outsideParents = session?.OutsideParents.Count, media = session?.Media.Count
        };
    }
}
