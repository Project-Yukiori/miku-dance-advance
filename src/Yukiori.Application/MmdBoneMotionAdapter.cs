// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Yukiori.Animation;
using Yukiori.Application.MotionEditing;
using Yukiori.Formats;

namespace Yukiori.Application;

/// <summary>MMD import policy, kept separate from the format-neutral animation evaluator.</summary>
public static class MmdBoneMotionAdapter
{
    public static MotionClip Convert(VmdMotion motion)
    {
        ArgumentNullException.ThrowIfNull(motion);
        var records = motion.BoneKeyframes;
        BoneTrack Track(IGrouping<string, int> group)
        {
            // Original import overwrites an existing frame in file order. Every bone starts at rest on frame zero.
            var keys=new Dictionary<uint,BoneKeyframe> { [0]=new(0,Vector3.Zero,Quaternion.Identity,BoneCurves.Linear) };
            foreach (int index in group)
            {
                var key = records[index];
                keys[key.Frame] = new(key.Frame, key.Translation, key.Rotation, DecodeBoneCurves(key, index));
            }
            return new(group.Key,keys.Values);
        }
        var groups = Enumerable.Range(0, records.Count).GroupBy(i => records[i].BoneName, StringComparer.Ordinal);
        return new(groups.Select(Track), SegmentCurveOwnership.Next);
    }

    // VmdBoneKeyframe snapshots the table on assignment. Keep the shared default read-only.
    internal static IReadOnlyList<byte> LinearInterpolation { get; } = Array.AsReadOnly(EncodeBoneCurves(
        [20, 20, 107, 107, 20, 20, 107, 107, 20, 20, 107, 107, 20, 20, 107, 107]));

    // Pack four validated (x1, y1, x2, y2) channels in X, Y, Z, rotation order.
    internal static byte[] EncodeBoneCurves(IReadOnlyList<byte> controls)
    {
        var table = new byte[64];
        for (int channel = 0; channel < 4; channel++)
            for (int coordinate = 0; coordinate < 4; coordinate++)
                table[4 * coordinate + channel] = controls[4 * channel + coordinate];

        // Each redundant slice starts one channel later and ends in zero padding.
        for (int slice = 1; slice < 4; slice++)
            table.AsSpan(slice, 16 - slice).CopyTo(table.AsSpan(16 * slice));
        return table;
    }

    // Public VMD 64-byte bone interpolation layout: four 16-byte slices where slice c (0=X, 1=Y, 2=Z, 3=Rotation)
    // begins on channel c, placing its cubic Bezier controls (x1, y1, x2, y2) at offsets 16*c + {0, 4, 8, 12} in [0, 127].
    private static BoneCurves DecodeBoneCurves(VmdBoneKeyframe key, int recordIndex)
    {
        float ReadControl(BoneInterpolationChannel channel, int offset, string coordinate)
        {
            int index = (int)channel * 16 + offset;
            byte value = key.Interpolation[index];
            if (value > 127)
                throw new ArgumentOutOfRangeException($"bones[{recordIndex}].interpolation[{index}]", value,
                    $"VMD bone frame {key.Frame}, {channel}.{coordinate} must be in [0, 127].");
            return value / 127f;
        }

        BezierCurve ReadChannel(BoneInterpolationChannel channel) => new(
            ReadControl(channel, 0, "x1"), ReadControl(channel, 4, "y1"),
            ReadControl(channel, 8, "x2"), ReadControl(channel, 12, "y2"));

        return new(ReadChannel(BoneInterpolationChannel.X), ReadChannel(BoneInterpolationChannel.Y),
            ReadChannel(BoneInterpolationChannel.Z), ReadChannel(BoneInterpolationChannel.Rotation));
    }
}
