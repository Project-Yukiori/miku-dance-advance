// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using System.Text;
using Yukiori.Formats;

namespace Yukiori.Application;

/// <summary>Project-only actor motion. The signature deliberately cannot be opened as an ordinary
/// VMD. A bounded VMD body retains all other fields. UTF-8 names replace empty slots by record
/// position, in bone then morph order, so neither a common prefix nor a duplicate frame can alias.</summary>
internal static class ProjectMotionNames
{
    private static ReadOnlySpan<byte> Signature => "Yukiori.Motion\0\x01"u8;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static bool IsNative(ReadOnlySpan<byte> bytes) => bytes.StartsWith(Signature);

    internal static byte[] Write(VmdMotion motion, VmdWriteOptions options)
    {
        var encoding = LegacyAnsiEncoding.Create(options.AnsiCodePage);
        var bones = motion.BoneKeyframes.ToArray();
        var morphs = motion.MorphKeyframes.ToArray();
        var names = new List<(int Index, string Name)>();
        for (int i = 0; i < bones.Length; i++)
        {
            var key = bones[i];
            if (key.OriginalName is not null || !NeedsExtension(key.BoneName, encoding)) continue;
            names.Add((i, key.BoneName));
            bones[i] = Rename(key, "");
        }
        for (int i = 0; i < morphs.Length; i++)
        {
            var key = morphs[i];
            if (key.OriginalName is not null || !NeedsExtension(key.MorphName, encoding)) continue;
            names.Add((bones.Length + i, key.MorphName));
            morphs[i] = Rename(key, "");
        }

        var body = VmdWriter.ToBytes(WithTracks(motion, bones, morphs), options);
        long length = Signature.Length + 2 * sizeof(int) + body.Length;
        foreach (var entry in names) length += 2 * sizeof(int) + Utf8.GetByteCount(entry.Name);
        if (length > SceneMotionAsset.MaxBytes) throw new InvalidDataException("Project motion exceeds the asset size limit.");
        var bytes = new byte[(int)length];
        using var output = new BinaryWriter(new MemoryStream(bytes), Utf8);
        output.Write(Signature);
        output.Write(body.Length);
        output.Write(names.Count);
        output.Write(body);
        foreach (var entry in names)
        {
            output.Write(entry.Index);
            output.Write(Utf8.GetByteCount(entry.Name));
            output.Write(Utf8.GetBytes(entry.Name));
        }
        return bytes;
    }

    internal static VmdMotion Read(byte[] bytes, VmdReadOptions options)
    {
        var data = bytes.AsSpan(Signature.Length);
        if (data.Length < 2 * sizeof(int)) throw new InvalidDataException("Missing project motion length.");
        int length = BinaryPrimitives.ReadInt32LittleEndian(data);
        int count = BinaryPrimitives.ReadInt32LittleEndian(data[sizeof(int)..]);
        data = data[(2 * sizeof(int))..];
        if (length <= 0 || length >= data.Length || count <= 0) throw new InvalidDataException("Invalid project motion length.");
        using var input = new MemoryStream(bytes, bytes.Length - data.Length, length, writable: false);
        var motion = VmdReader.Read(input, options);
        var bones = motion.BoneKeyframes.ToArray();
        var morphs = motion.MorphKeyframes.ToArray();
        var encoding = LegacyAnsiEncoding.Create(options.AnsiCodePage);
        data = data[length..];
        int previous = -1;
        while (count-- > 0)
        {
            if (data.Length < 8) throw new InvalidDataException("Truncated project motion name.");
            int index = BinaryPrimitives.ReadInt32LittleEndian(data);
            int size = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
            data = data[8..];
            if (index <= previous || index >= bones.Length + morphs.Length || size <= 0 || size > data.Length)
                throw new InvalidDataException("Invalid project motion name record.");
            string name = Utf8.GetString(data[..size]);
            data = data[size..];
            previous = index;
            bool bone = index < bones.Length;
            string slot = bone ? bones[index].BoneName : morphs[index - bones.Length].MorphName;
            if (slot.Length != 0 || !NeedsExtension(name, encoding))
                throw new InvalidDataException("Project motion name does not match its slot.");
            if (bone) bones[index] = Rename(bones[index], name);
            else morphs[index - bones.Length] = Rename(morphs[index - bones.Length], name);
        }
        if (!data.IsEmpty) throw new InvalidDataException("Trailing project motion names.");
        return WithTracks(motion, bones, morphs);
    }

    private static bool NeedsExtension(string name, Encoding encoding)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Contains('\0')) return false;
        try { return encoding.GetByteCount(name) > 15; }
        catch (EncoderFallbackException) { return true; }
    }

    // A VMD read supplies OriginalName for every ordinary key. Only restored names lack it.
    internal static bool MatchesModel(VmdMotion motion, PmxModel model, SceneMotionDetachment? detached) =>
        UniqueBindings(motion.BoneKeyframes.Where(k => k.OriginalName is null).Select(k => k.BoneName),
            model.Bones.Select(b => b.Name), detached?.BoneNames) &&
        UniqueBindings(motion.MorphKeyframes.Where(k => k.OriginalName is null).Select(k => k.MorphName),
            model.Morphs.Select(m => m.Name), detached?.MorphNames);

    private static bool UniqueBindings(IEnumerable<string> names, IEnumerable<string> targets, IReadOnlyList<string>? detached)
    {
        var needed = names.ToHashSet(StringComparer.Ordinal);
        // Replacement retains unbound tracks in the motion but excludes them from playback.
        // A mask applies only to its own channel kind. All active names must still resolve uniquely.
        if (detached is not null) needed.ExceptWith(detached);
        if (needed.Count == 0) return true;
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var target in targets)
            if (needed.Contains(target) && !found.Add(target)) return false;
        return needed.SetEquals(found);
    }

    private static VmdBoneKeyframe Rename(VmdBoneKeyframe key, string name) => new()
    {
        BoneName = name, Frame = key.Frame, Translation = key.Translation,
        Rotation = key.Rotation, Interpolation = key.Interpolation
    };

    private static VmdMorphKeyframe Rename(VmdMorphKeyframe key, string name) => new()
    {
        MorphName = name, Frame = key.Frame, Weight = key.Weight
    };

    private static VmdMotion WithTracks(VmdMotion motion, VmdBoneKeyframe[] bones, VmdMorphKeyframe[] morphs) => new()
    {
        ModelName = motion.ModelName, OriginalModelName = motion.OriginalModelName,
        BoneKeyframes = Array.AsReadOnly(bones), MorphKeyframes = Array.AsReadOnly(morphs),
        CameraKeyframes = motion.CameraKeyframes, LightKeyframes = motion.LightKeyframes,
        SelfShadowKeyframes = motion.SelfShadowKeyframes, IkKeyframes = motion.IkKeyframes,
        Diagnostics = motion.Diagnostics
    };
}
