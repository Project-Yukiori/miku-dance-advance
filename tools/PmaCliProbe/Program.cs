// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using Yukiori.Application;
using Yukiori.Core;
using Yukiori.Formats;
using Yukiori.Physics.Runtime;

string cli = Path.GetFullPath(args[0]);
string root = Path.GetFullPath(args[1]);
if (Path.Exists(root)) throw new IOException("Use a new probe directory.");
string src = Directory.CreateDirectory(Path.Combine(root, "input")).FullName;
string model = Path.Combine(src, "actor.pmx"), recipe = Path.Combine(src, "scene.json");
string package = Path.Combine(root, "scene.pma"), legacy = Path.Combine(src, "legacy.pmm");

static void Check(bool valid, string message)
{
    if (!valid) throw new InvalidDataException(message);
}

JsonElement Run(int status, params string[] arguments)
{
    var info = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true,
        WorkingDirectory = root, UseShellExecute = false };
    info.ArgumentList.Add(cli);
    foreach (string arg in arguments) info.ArgumentList.Add(arg);
    using var child = Process.Start(info)!;
    var output = child.StandardOutput.ReadToEndAsync();
    var error = child.StandardError.ReadToEndAsync();
    child.WaitForExit();
    Console.WriteLine($"{arguments[0]}: {child.ExitCode} {error.Result}");
    Check(status == child.ExitCode, arguments[0]);
    return status == 0 ? JsonSerializer.Deserialize<JsonElement>(output.Result) : default;
}

File.WriteAllBytes(model, PmxWriter.ToBytes(Triangle("map.bmp")));
File.WriteAllBytes(Path.Combine(src, "map.bmp"), Convert.FromHexString(
    "424D3A00000000000000360000002800000001000000010000000100180000000000040000000000000000000000000000000000000033221100"));
File.WriteAllBytes(Path.Combine(src, "audio.wav"), Convert.FromHexString(
    "524946462600000057415645666D74201000000001000100401F0000803E00000200100064617461020000001000"));
File.WriteAllBytes(Path.Combine(src, "actor.vmd"), VmdWriter.ToBytes(new()
{
    BoneKeyframes = [new() { BoneName = "root", Frame = 12, Translation = Vector3.UnitX }]
}));
File.WriteAllBytes(Path.Combine(src, "scene.vmd"), VmdWriter.ToBytes(new()
{
    ModelName = "カメラ・照明",
    CameraKeyframes = [new() { Frame = 5, ViewAngle = 42, Distance = -12 }],
    LightKeyframes = [new() { Color = Vector3.One, Direction = -Vector3.UnitY }]
}));
File.WriteAllText(recipe, """
    {
      "version":1, "style":"star-rail", "sceneMotion":"scene.vmd", "audio":"audio.wav",
      "models":[{"id":"hero","path":"actor.pmx","role":"Character","position":[1,2,3],"motion":"actor.vmd"},
                {"id":"room","path":"actor.pmx","role":"Environment","physicalStage":true}],
      "groups":[{"id":"00000000-0000-0000-0000-000000000001","name":"key"}],
      "lights":[{"name":"one","kind":"Point","groupId":"00000000-0000-0000-0000-000000000001"},
                {"name":"two","kind":"Directional"}],
      "outsideParents":[{"model":"hero","boneIndex":0,"parentModel":"room","parentBoneIndex":0}],
      "settings":{"physics":{"backend":"BepuMmd"}},
      "sky":{"enabled":true,"environmentId":"probe"},
      "postProcess":{"entries":[{"effectId":"probe","enabled":false}]}
    }
    """);
using (var stream = File.OpenRead(model))
{
    var raw = PmxReader.Read(stream);
    var info = Run(0, "inspect-pmx", model);
    Check(info.GetProperty("bones")[1].GetProperty("position")[1].GetSingle() == raw.Bones[1].Position.Y
        && info.GetProperty("ik")[0].GetProperty("ikTargetBoneIndex").GetInt32() == 1
        && info.GetProperty("morphs")[0].GetProperty("name").GetString() == "smile", "PMX metadata");
}
Run(2, "pack");
string minimal = Path.Combine(src, "minimal.json");
File.WriteAllText(minimal, """{"version":1,"models":[{"id":"solo","path":"actor.pmx","role":"Environment","environmentIndoor":true}]}""");
var solo = Run(0, "pack", minimal, "solo.pma", "--verify").GetProperty("report");
Check(solo.GetProperty("physics").GetString() == "BepuMmd"
    && solo.GetProperty("models")[0].GetProperty("purpose").GetProperty("environmentIndoor").GetBoolean(), "defaults");
File.WriteAllText(minimal, """{"version":2,"models":[]}""");
Run(1, "pack", minimal, "unknown.pma");
Run(0, "pack", recipe, package, "--verify");
byte[] digest = SHA256.HashData(File.ReadAllBytes(package));
Run(1, "pack", recipe, package);
Check(digest.SequenceEqual(SHA256.HashData(File.ReadAllBytes(package))), "existing destination");
string external = Path.Combine(root, "outside.bmp");
File.WriteAllBytes(external, [9, 8, 7, 6]);
foreach (string reference in new[] { "missing.bmp", "../outside.bmp" })
{
    File.WriteAllBytes(model, PmxWriter.ToBytes(Triangle(reference)));
    byte[] before = File.ReadAllBytes(model);
    string copy = Path.Combine(root, Path.GetFileName(reference) + ".pma");
    Run(1, "pack", recipe, copy);
    Check(!File.Exists(copy), "strict refusal");
    Run(0, "pack", recipe, copy, "--allow-missing-dependencies", "--verify");
    var skipped = Run(0, "inspect", copy).GetProperty("skippedTextures");
    string reason = reference == "missing.bmp" ? "missing" : "outside-model";
    Check(skipped.GetArrayLength() == 2 && skipped.EnumerateArray().All(s =>
        s.GetProperty("slot").GetInt32() == 0 && s.GetProperty("reason").GetString() == reason), "missing diagnostics");
    Check(File.ReadAllBytes(external).SequenceEqual(new byte[] { 9, 8, 7, 6 }), "external dependency");
    Check(before.SequenceEqual(File.ReadAllBytes(model)), "original PMX");
}

File.WriteAllBytes(model, PmxWriter.ToBytes(Triangle("map.bmp")));
using (var stream = File.OpenRead(model))
{
    var pmx = PmxReader.Read(stream);
    var layout = new SceneCompositionEditor();
    var item = layout.Add("actor", model, ModelRole.Character, Rest(pmx));
    using var session = new SceneProjectSession(layout, new(), [new(item.Id, pmx, new(), PhysicsEnabled: false)],
        ProjectPhysicsRuntime.CreateProjectProvider(), new() { Physics = new() { Backend = ProjectPhysicsBackend.Bullet } });
    session.SavePmm(legacy);
}
byte[] original = File.ReadAllBytes(legacy);
foreach (string backend in new[] { "Bullet", "BepuMmd" })
{
    var copy = Path.Combine(root, backend + ".pma");
    Run(0, "import-pmm", legacy, copy, "--physics", backend, "--style", "endfield", "--verify");
    Check(Run(0, "validate", copy).GetProperty("physics").GetString() == backend, "PMM backend");
    Run(1, "import-pmm", legacy, copy, "--physics", backend, "--style", "mmd");
    Check(original.SequenceEqual(File.ReadAllBytes(legacy)), "PMM original");
}

// Change only the length-prefixed PMM v2 display name in this generated fixture.
var document = PmmReader.Read(new MemoryStream(original, writable: false));
var field = document.Models.Single().Name;
int offset = checked((int)field.Offset);
Check(document.Version == 2 && original[offset] == field.RawBytes.Count, "PMM name field");
foreach (string label in new[] { "", "  ", "Named" })
{
    byte[] text = System.Text.Encoding.ASCII.GetBytes(label);
    byte[] input = [.. original[..offset], (byte)text.Length, .. text, .. original[(offset + 1 + field.RawBytes.Count)..]];
    string source = Path.Combine(src, $"label{text.Length}.pmm");
    string output = Path.Combine(root, $"label{text.Length}.pma");
    File.WriteAllBytes(source, input);
    Run(0, "import-pmm", source, output, "--physics", "Bullet", "--style", "mmd", "--verify");
    var reopened = Run(0, "validate", output);
    Check(reopened.GetProperty("models")[0].GetProperty("name").GetString() ==
        (string.IsNullOrWhiteSpace(label) ? "actor" : label), "PMM display name");
    var saved = SHA256.HashData(File.ReadAllBytes(output));
    Run(1, "import-pmm", source, output, "--physics", "Bullet", "--style", "mmd");
    Check(input.SequenceEqual(File.ReadAllBytes(source)) && saved.SequenceEqual(SHA256.HashData(File.ReadAllBytes(output))),
        "PMM name import must preserve both files");
}

void CheckImport(string key, byte[] bytes, int expected, params string[] options)
{
    string input = Path.Combine(src, key + ".pmm");
    string target = Path.Combine(root, key + ".pma");
    File.WriteAllBytes(input, bytes);
    Run(expected, ["import-pmm", input, target, "--physics", "Bullet", "--style", "mmd", "--verify", .. options]);
    Check(File.Exists(target) == (expected == 0) && bytes.SequenceEqual(File.ReadAllBytes(input)), key);
}

foreach (int version in new[] { 1, 2 })
{
    var empty = new PmmDocument
    {
        Version = version, AnsiCodePage = document.AnsiCodePage, PanelStates = new byte[version == 1 ? 6 : 7],
        OutputWidth = 640, OutputHeight = 480, CameraFov = 30, Light = document.Light,
        Camera = new() { InitialKeyframe = new() { ParentModelIndex = -1, ParentBoneIndex = -1, Fov = 30, Interpolation = new byte[24] } },
        Settings = version == 1 ? new() { PreferredFps = 30 } : document.Settings
    };
    CheckImport($"empty-{version}", PmmWriter.ToBytes(empty), 1);
}

// In PMM 0002 the two offsets and scale immediately precede each fixed-width media path.
foreach (var (kind, reference) in new[] { ("image", document.Settings.ImagePath), ("video", document.Settings.VideoPath) })
{
    foreach (var (fieldIndex, value) in new[] { (0, -1), (1, 3), (2, BitConverter.SingleToInt32Bits(1.5f)), (2, 0), (2, BitConverter.SingleToInt32Bits(1f)) })
    {
        byte[] bytes = original.ToArray();
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(checked((int)reference.Offset) - 12 + 4 * fieldIndex), value);
        bool supported = fieldIndex == 2 && (value == 0 || value == BitConverter.SingleToInt32Bits(1f));
        CheckImport($"{kind}-{fieldIndex}-{value}", bytes, supported ? 0 : 1);
    }
}

byte[] Accessory(string path)
{
    var name = new PmmString(0, "object", []);
    return PmmWriter.ToBytes(new PmmDocument
    {
        AnsiCodePage = document.AnsiCodePage, HeaderBytes = document.HeaderBytes, OutputWidth = document.OutputWidth,
        OutputHeight = document.OutputHeight, TimelineWidth = document.TimelineWidth, CameraFov = document.CameraFov,
        PanelStates = document.PanelStates, Models = document.Models, Camera = document.Camera, Light = document.Light,
        Settings = document.Settings, Gravity = document.Gravity, SelfShadow = document.SelfShadow,
        AccessoryNames = [name], Accessories = [new() { Name = name, Path = new(0, path, []), Scale = 1, ParentModelIndex = -1,
            InitialKeyframe = new() { Scale = 1, ParentModelIndex = -1 } }]
    });
}
CheckImport("ordinary", Accessory("object.x"), 1);
CheckImport("helper", Accessory("SvSSAO/SvSSAO.x"), 0);

const string longName = "more-than-twenty-bytes";
File.WriteAllBytes(model, PmxWriter.ToBytes(Triangle("map.bmp", longName)));
CheckImport("unconfirmed", original, 1);
CheckImport("too-wide", original, 1, "--model-header", document.Models.Single().Index + "=" + longName);
string header = document.Models.Single().Index + "=short";
CheckImport("confirmed", original, 0, "--model-header", header);
CheckImport("duplicate", original, 2, "--model-header", header, "--model-header", header);
CheckImport("unknown-index", original, 1, "--model-header", "255=short");
using (var confirmed = PmaProjectStore.Load(Path.Combine(root, "confirmed.pma"), Path.Combine(root, "confirmed-cache"), (file, _) =>
{
    using var stream = File.OpenRead(file);
    var active = PmxReader.Read(stream);
    Check(active.Name == longName, "original PMX name");
    return new(active, Rest(active));
}, ProjectPhysicsRuntime.CreateProjectProvider()))
{
    var motion = confirmed.Session.CaptureAuthoredContent().Motions.Single().Motion;
    Check(motion.ModelName == "short" && motion.BoneKeyframes.Any(k => k.BoneName == "root"), "confirmed VMD header and keys");
}

File.WriteAllBytes(model, PmxWriter.ToBytes(Triangle("map.bmp")));
byte[] toon = File.ReadAllBytes(Path.Combine(src, "map.bmp"));
foreach (var (slot, local) in new[] { (0, false), (0, true), (9, false), (9, true) })
{
    string label = (local ? "local" : "shared") + slot;
    string folder = Directory.CreateDirectory(Path.Combine(src, label)).FullName;
    string path = Path.Combine(folder, "actor.pmd");
    string config = Path.Combine(folder, "pmd.json");
    string target = Path.Combine(root, label + ".pma");
    var pmd = new PmdModel("actor", [new(Vector3.Zero, Vector3.UnitZ, Vector2.Zero, 0, 1, 1),
        new(Vector3.UnitX, Vector3.UnitZ, Vector2.Zero, 0, 1, 1), new(Vector3.UnitY, Vector3.UnitZ, Vector2.Zero, 0, 1, 1)],
        [0, 1, 2], [new(Vector4.One, Vector3.One, Vector3.Zero, 5, "", 0, 3) { ToonIndex = (byte)slot }],
        [new("root", -1, Vector3.Zero) { TailIndex = 1, Type = 1 }, new("child", 0, Vector3.UnitY)], 0);
    byte[] bytes = PmdWriter.ToBytes(pmd);
    File.WriteAllBytes(path, bytes);
    string bitmap = Path.Combine(folder, $"toon{slot + 1:00}.bmp");
    if (local) File.WriteAllBytes(bitmap, toon);
    File.WriteAllText(config, """{"version":1,"models":[{"id":"actor","path":"actor.pmd","role":"Character"}]}""");
    Run(0, "pack", config, target, "--verify");
    Check(bytes.SequenceEqual(File.ReadAllBytes(path)) && (!local || toon.SequenceEqual(File.ReadAllBytes(bitmap))), "PMD original");
    Directory.Move(folder, folder + "-offline");
    Run(0, "validate", target);
    using var reopened = PmaProjectStore.Load(target, Path.Combine(root, "check-" + Path.GetFileName(target)), (file, _) =>
    {
        using var stream = File.OpenRead(file);
        var active = PmxReader.Read(stream);
        var material = active.Materials.Single();
        if (local)
        {
            Check(material.ToonMode == PmxToonMode.Separate, "local PMD toon");
            string texture = Path.Combine(Path.GetDirectoryName(file)!, active.Textures[material.ToonTextureIndex]);
            Check(toon.SequenceEqual(File.ReadAllBytes(texture)), "packaged PMD toon bytes");
        }
        else Check(material.ToonMode == PmxToonMode.Common && material.ToonTextureIndex == slot, "shared PMD toon");
        return new(active, Rest(active));
    }, ProjectPhysicsRuntime.CreateProjectProvider());
    Check(reopened.Session.Objects.Count == 1, "PMD actor");
}

const PmxDrawModeFlags cast = PmxDrawModeFlags.CastSelfShadow, receive = PmxDrawModeFlags.ReceiveSelfShadow;
const PmxDrawModeFlags other = PmxDrawModeFlags.GroundShadow | PmxDrawModeFlags.BothFaces;
var shadows = new List<(string Key, PmxDrawModeFlags Expected)>();
foreach (bool enabled in new[] { false, true })
foreach (var flags in new[] { cast | receive, cast, receive, PmxDrawModeFlags.None })
{
    string key = $"shadow-{enabled}-{(byte)flags}";
    byte[] pmx = PmxWriter.ToBytes(Triangle("map.bmp", flags: other | flags));
    File.WriteAllBytes(model, pmx);
    byte[] bytes = original.ToArray();
    // The single model ends in self-shadow and transform order, just before the camera.
    bytes[checked((int)document.Camera.Offset) - 2] = (byte)(enabled ? 1 : 0);
    Check(PmmReader.Read(new MemoryStream(bytes)).Models.Single().SelfShadowEnabled == enabled, "PMM shadow fixture");
    CheckImport(key, bytes, 0);
    Check(File.ReadAllBytes(model).SequenceEqual(pmx), "original draw flags");
    shadows.Add((key, enabled ? other | flags : other));
}
File.WriteAllBytes(model, PmxWriter.ToBytes(Triangle("map.bmp")));
Directory.Move(src, Path.Combine(root, "offline"));
foreach (var (key, expected) in shadows)
{
    using var reopened = PmaProjectStore.Load(Path.Combine(root, key + ".pma"), Path.Combine(root, key), (file, _) =>
    {
        using var stream = File.OpenRead(file);
        var active = PmxReader.Read(stream);
        Check(active.Materials.Single().DrawMode == expected, key + " active draw flags");
        return new(active, Rest(active));
    }, ProjectPhysicsRuntime.CreateProjectProvider());
    var flags = reopened.Session.Objects.Single().Source.Materials.Single();
    Check(flags.CastSelfShadow == expected.HasFlag(cast) && flags.ReceiveSelfShadow == expected.HasFlag(receive),
        key + " scene flags");
}
string corrupt = Path.Combine(root, "corrupt.pma");
File.Copy(package, corrupt);
using (var zip = ZipFile.Open(corrupt, ZipArchiveMode.Update))
{
    using var blob = zip.Entries.First(x => x.FullName.StartsWith("blobs/", StringComparison.Ordinal) && x.Length > 0).Open();
    int first = blob.ReadByte();
    blob.Position = 0;
    blob.WriteByte((byte)(first ^ 1));
}
Run(0, "inspect", corrupt);
Run(1, "validate", corrupt);
var metadata = Run(0, "inspect", package);
Check(!metadata.GetProperty("validated").GetBoolean(), "inspect must not imply full load");
Check(Run(0, "validate", package).GetProperty("validated").GetBoolean(), "validation");
using var loaded = PmaProjectStore.Load(package, Path.Combine(root, "readback"), (file, _) =>
{
    using var input = File.OpenRead(file);
    var pmx = PmxReader.Read(input);
    var pixels = File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(file)!, pmx.Textures.Single()));
    Check(pixels.Length == 58 && Convert.ToHexString(pixels.AsSpan(54)) == "33221100", "texture");
    return new(pmx, Rest(pmx));
}, ProjectPhysicsRuntime.CreateProjectProvider());
var scene = loaded.Session;
var content = scene.CaptureAuthoredContent();
Check(scene.Objects.Count == 2 && scene.Objects[0].Position == new Vector3(1, 2, 3)
    && scene.GetModelPurpose(scene.Objects[1].Id) == new ModelPurpose(ModelRole.Environment, null, true)
    && scene.Lighting.Lights.Count == 2 && scene.Lighting.Groups.Count == 1 && scene.Media.Count == 1
    && scene.OutsideParents.Count == 1 && scene.RenderingStyles.DefaultStyle.StableId == "star-rail"
    && content.Motions[0].Motion.BoneKeyframes.Single().Frame == 12
    && content.SceneMotion!.Motion.CameraKeyframes.Single().ViewAngle == 42
    && content.SceneMotion.Motion.LightKeyframes.Count == 1
    && loaded.OptionalExtensions.ContainsKey(PmaProjectStore.SkyEnvironmentExtensionName)
    && loaded.OptionalExtensions.ContainsKey(PmaProjectStore.PostProcessStackExtensionName), "package content");
Console.WriteLine("PASS");

static OriginalFrameScene Rest(PmxModel model) => new(PmxOriginalStyleAdapter.FromRestPose(model).Scene,
    PmxOriginalOutlineAdapter.FromRestPose(model), new(Vector4.One, Matrix4x4.Identity, new(0, 0, -10), 30, 1),
    materials: PmxOriginalFrameAdapter.FromMaterials(model));

static PmxModel Triangle(string texture, string name = "actor", PmxDrawModeFlags flags = PmxDrawModeFlags.None) => new()
{
    Header = new() { Version = 2, HeaderDataSize = 8, TextEncoding = PmxTextEncoding.Utf8, AdditionalUvCount = 0,
        VertexIndexSize = 1, TextureIndexSize = 1, MaterialIndexSize = 1, BoneIndexSize = 1, MorphIndexSize = 1, RigidBodyIndexSize = 1 },
    Name = name, EnglishName = "", Comment = "", EnglishComment = "",
    Vertices = new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY }.Select(p => new PmxVertex
    {
        Position = p, Normal = Vector3.UnitZ, Uv = Vector2.Zero, AdditionalUvs = [], WeightType = PmxVertexWeightType.Bdef1,
        BoneIndices = [0, -1, -1, -1], BoneWeights = [1, 0, 0, 0], EdgeScale = 1
    }).ToArray(),
    Faces = [new(0, 1, 2)], Textures = [texture],
    Materials = [new() { Name = "mat", EnglishName = "", Diffuse = Vector4.One,
        Specular = Vector3.Zero, SpecularPower = 1, Ambient = Vector3.Zero, EdgeColor = new(0, 0, 0, 1), EdgeSize = 1,
        DrawMode = flags, TextureIndex = 0, SphereTextureIndex = -1, SphereMode = PmxSphereMode.None,
        ToonMode = PmxToonMode.Separate, ToonTextureIndex = -1, Memo = "", FaceVertexCount = 3 }],
    Bones = [
        new() { Name = "root", EnglishName = "", Position = Vector3.Zero, ParentIndex = -1, DeformDepth = 0,
            Flags = PmxBoneFlags.AllowRotate | PmxBoneFlags.AllowTranslate },
        new() { Name = "頭", EnglishName = "", Position = Vector3.UnitY, ParentIndex = 0, DeformDepth = 0, Flags = PmxBoneFlags.None },
        new() { Name = "IK", EnglishName = "", Position = Vector3.UnitY, ParentIndex = -1, DeformDepth = 1, Flags = PmxBoneFlags.Ik,
            IkTargetBoneIndex = 1, IkIterationCount = 1, IkLimit = 1, IkLinks = [new(0, false, default, default)] }],
    Morphs = [new() { Name = "smile", EnglishName = "", ControlPanel = 1, Type = PmxMorphType.Position }],
    DisplayFrames = [], RigidBodies = [], Joints = [], SoftBodies = []
};
