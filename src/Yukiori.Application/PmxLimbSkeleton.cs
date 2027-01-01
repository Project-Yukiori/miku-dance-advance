// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using System.Numerics;
using System.Text;
using Yukiori.Animation;
using Yukiori.Formats;
using Yukiori.Physics.SurfaceContact;

namespace Yukiori.Application;

internal sealed class PmxLimbSkeleton
{
    private const double PositionTolerance = 1e-5;
    private const double RotationTolerance = 1e-5;
    private readonly IReadOnlyList<RigBone> bones;
    private readonly Dictionary<string, int> anchors = new(StringComparer.Ordinal);
    private readonly ILookup<int, int> rotations;
    private readonly Matrix4x4[] bind, bend, twist;
    public LimbScale Scale { get; }

    public PmxLimbSkeleton(IReadOnlyList<PmxBone> source)
    {
        for (int i = 0; i < source.Count; i++)
        {
            string key = source[i].Name.Normalize(NormalizationForm.FormKC);
            if (!anchors.TryAdd(key, i)) anchors[key] = -1;
        }
        // Index names keep unrelated duplicate labels from aliasing the probe tracks.
        var rig = new CharacterRig(source.Select((b, i) => PmxCharacterRigAdapter.CreateBone(b, i)
            with { Name = i.ToString(CultureInfo.InvariantCulture) }), [], [], evaluationSchedule: BoneEvaluationSchedule.Mmd);
        bones = rig.Bones;
        rotations = Enumerable.Range(0, bones.Count).Where(i => bones[i].Append is { Rotate: true })
            .ToLookup(i => bones[i].Append!.SourceBoneIndex);
        Scale = Reference();
        var animator = new CharacterAnimator(rig, new MotionClip([]));
        bind = Probe(animator, []);
        bend = Probe(animator, [("腕", Vector3.UnitZ, .43f), ("ひじ", Vector3.UnitY, .82f),
            ("手首", Vector3.UnitX, .57f), ("足", Vector3.UnitX, .69f),
            ("ひざ", Vector3.UnitX, -.83f), ("足首", Vector3.UnitX, .27f)]);
        twist = Probe(animator, [("腕捩", Vector3.UnitX, .52f), ("手捩", Vector3.UnitX, -.71f)], twisting: true);
    }

    public PanelFrame? PanelReference(HashSet<int> dynamicBones) =>
        PanelFrame.Find(bones.Select((b, i) => new PanelBone(Rest(i), b.ParentIndex,
            b.Append is { Rotate: true }, dynamicBones.Contains(i))).ToArray());

    public Matrix4x4[][] Probes => [bind, bend, twist];

    private Matrix4x4[] Probe(CharacterAnimator animator, (string Joint, Vector3 Axis, float Angle)[] commands,
        bool twisting = false)
    {
        var tracks = new Dictionary<int, BoneTrack>();
        foreach (var side in Enum.GetValues<LimbSide>())
        foreach (var (joint, axis, angle) in commands)
        {
            var targets = twisting ? TwistSources(side, joint) : [Find(Prefix(side) + joint)];
            foreach (int i in targets)
            {
                if (i < 0) continue;
                var rotation = Quaternion.CreateFromAxisAngle(bones[i].FixedAxis ?? axis, angle);
                tracks.TryAdd(i, new(bones[i].Name, [new(0, Vector3.Zero, rotation, BoneCurves.Linear)]));
            }
        }
        var layer = new BoneMotionLayer(new MotionClip(tracks.Values), tracks.Values.Select(t => t.BoneName));
        return animator.SampleBoneWorldMatrices(0, new(EnableIk: false) { BoneLayer = (layer, 1) });
    }

    private IEnumerable<int> TwistSources(LimbSide side, string joint)
    {
        var (start, end) = Controls(side, joint == "腕捩" ? LimbPart.UpperArm : LimbPart.Forearm);
        if (start < 0 || end < 0) yield break;
        int named = Find(Prefix(side) + joint);
        foreach (int i in Path(start, end).Skip(1).SkipLast(1))
            if (i == named || FractionalBranches(i).Any())
                yield return i;
    }

    private IEnumerable<int> FractionalBranches(int source) => rotations[source].Where(i =>
        bones[i].Append!.Weight is > 0 and < 1 && bones[i].ParentIndex == bones[source].ParentIndex);

    private int Find(string key) => anchors.GetValueOrDefault(key, -1);
    private static string Prefix(LimbSide side) => side == LimbSide.Right ? "右" : "左";
    private Point3 Rest(int index) => Point(bones[index].RestPosition);
    internal static Point3 Point(Vector3 v) => new(v.X, v.Y, v.Z);

    private LimbScale Reference()
    {
        int head = Find("頭"), waist = Find("腰"), right = Find("右足首"), left = Find("左足首");
        double height = 0;
        bool reliable = false;
        if (head >= 0 && (right >= 0 || left >= 0))
        {
            bool both = right >= 0 && left >= 0;
            var center = both ? .5 * (Rest(right) + Rest(left)) : Rest(Math.Max(right, left));
            height = (Rest(head) - center).Length();
            if (height > 0 && both && waist >= 0)
            {
                var p = AxisProjection.Measure(Rest(waist), new(center, Rest(head)));
                reliable = p.Fraction is > .35 and < .85 && p.Radius < .15 * height;
            }
        }
        else if (head >= 0 && waist >= 0) height = 3.5 * (Rest(head) - Rest(waist)).Length();
        return new(head, waist, right, left, height, height == 0 ? LimbConfidence.Unknown
            : reliable ? LimbConfidence.High : LimbConfidence.Limited);
    }

    public (int Start, int End) Controls(LimbSide side, LimbPart part)
    {
        var (a, b) = part switch
        {
            LimbPart.UpperArm => ("腕", "ひじ"),
            LimbPart.Forearm => ("ひじ", "手首"),
            LimbPart.Palm => ("手首", "中指1"),
            LimbPart.Thigh => ("足", "ひざ"),
            _ => throw new ArgumentOutOfRangeException(nameof(part))
        };
        return (Find(Prefix(side) + a), Find(Prefix(side) + b));
    }

    private int[] Path(int start, int end)
    {
        var chain = new List<int>();
        for (int i = end; i >= 0; i = bones[i].ParentIndex)
        {
            chain.Add(i);
            if (i != start) continue;
            chain.Reverse();
            return chain.ToArray();
        }
        return [];
    }

    private IEnumerable<int> Copies(int source)
    {
        double tolerance = PositionTolerance * Scale.Height;
        foreach (int i in rotations[source])
        {
            if (bones[i].Append!.Weight != 1 || (Rest(i) - Rest(source)).Length() > tolerance) continue;
            bool Matches(Matrix4x4[] pose) =>
                (Point(pose[i].Translation) - Point(pose[source].Translation)).Length() <= tolerance &&
                RotationDifference(pose[i], pose[source]) <= RotationTolerance;
            if (Matches(bind) && Matches(bend) && Matches(twist)) yield return i;
        }
    }

    private static double RotationDifference(Matrix4x4 a, Matrix4x4 b)
    {
        var d = a - b;
        return Math.Sqrt(d.M11*d.M11 + d.M12*d.M12 + d.M13*d.M13 +
            d.M21*d.M21 + d.M22*d.M22 + d.M23*d.M23 + d.M31*d.M31 + d.M32*d.M32 + d.M33*d.M33);
    }

    private Point3 LocalTwist(int i)
    {
        var local = twist[i] * Matrix4x4.Transpose(twist[bones[i].ParentIndex]);
        var q = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(local));
        var axis = new Point3(q.X, q.Y, q.Z);
        double n = axis.Length();
        return n == 0 ? default : (2 * Math.Atan2(n, q.W) / n) * axis;
    }

    private Dictionary<int, double> Twists(int[] chain, Segment axis, double radius)
    {
        var helpers = new Dictionary<int, double>();
        for (int k = 1; k < chain.Length - 1; k++)
        {
            int source = chain[k];
            var rotation = LocalTwist(source);
            if (rotation.Length() < RotationTolerance) continue;
            foreach (int i in FractionalBranches(source))
            {
                float ratio = bones[i].Append!.Weight;
                var p = AxisProjection.Measure(Rest(i), axis);
                if (p.Fraction is < 0 or > 1 || p.Radius > radius) continue;
                double error = (LocalTwist(i) - ratio * rotation).Length();
                if (error <= RotationTolerance) helpers.Add(i, error);
            }
        }
        return helpers;
    }

    private double Radius(LimbPart part) => (part == LimbPart.Thigh ? .060 : .032) * Scale.Height;

    public HashSet<int> BodyBones()
    {
        var body = new HashSet<int>();
        void Include(int i)
        {
            while (i >= 0 && body.Add(i)) i = bones[i].ParentIndex;
        }
        Include(Scale.Head);
        foreach (var side in Enum.GetValues<LimbSide>())
        {
            string prefix = Prefix(side);
            foreach (string joint in new[] { "足", "ひざ", "足首" })
            {
                int i = Find(prefix + joint);
                if (i < 0) continue;
                Include(i);
                foreach (int copy in Copies(i)) Include(copy);
            }
            foreach (var part in Enum.GetValues<LimbPart>())
            {
                var (a, b) = Controls(side, part);
                Include(a);
                Include(b);
                if (a < 0 || b < 0 || (Rest(a) - Rest(b)).Length() <= PositionTolerance * Scale.Height) continue;
                foreach (int i in Twists(Path(a, b), new(Rest(a), Rest(b)), Radius(part)).Keys) Include(i);
            }
            int wrist = Find(prefix + "手首");
            if (wrist < 0) continue;
            foreach (var (name, i) in anchors)
                if (name.StartsWith(prefix, StringComparison.Ordinal) &&
                    (name.EndsWith("指2", StringComparison.Ordinal) || name.EndsWith("指3", StringComparison.Ordinal)) &&
                    Path(wrist, i).Length > 0) Include(i);
        }
        return body;
    }

    private int FingerJoint(LimbSide side, LimbFinger finger, int number)
    {
        string joint = finger switch
        {
            LimbFinger.Index => "人指", LimbFinger.Middle => "中指",
            LimbFinger.Ring => "薬指", LimbFinger.Little => "小指",
            _ => throw new ArgumentOutOfRangeException(nameof(finger))
        };
        return Find(Prefix(side) + joint + number.ToString(CultureInfo.InvariantCulture));
    }

    public (int, int) FingerEnds(LimbSide side, LimbFinger finger) =>
        (FingerJoint(side, finger, 1), FingerJoint(side, finger, 3));

    public Point3? PalmWidth(LimbSide side, Segment axis, int wrist)
    {
        int index = FingerJoint(side, LimbFinger.Index, 1), little = FingerJoint(side, LimbFinger.Little, 1);
        if (index < 0 || little < 0 || Path(wrist, index).Length == 0 || Path(wrist, little).Length == 0) return null;
        var width = Rest(index) - Rest(little);
        return width.Cross((axis.End - axis.Start).Unit()).Length() > PositionTolerance * Scale.Height ? width : null;
    }

    public IEnumerable<LimbCandidate> FingerCandidates(LimbSide side, LimbFinger finger, int start, int end)
    {
        int wrist = Find(Prefix(side) + "手首"), middle = FingerJoint(side, finger, 2);
        if (wrist < 0 || start < 0 || middle < 0 || end < 0 || Scale.Height == 0 ||
            !Path(wrist, end).SequenceEqual([wrist, start, middle, end])) yield break;
        var axis = new Segment(Rest(start), Rest(end));
        if ((axis.End - axis.Start).Length() <= PositionTolerance * Scale.Height) yield break;
        yield return Candidate(LimbPart.Palm, [start, middle, end], [], axis, BendError(start, end), finger: true);
    }

    private double BendError(int start, int end)
    {
        var tip = Vector3.Transform(bones[end].RestPosition - bones[start].RestPosition, bend[start]);
        return (Point(tip) - Point(bend[end].Translation)).Length() / Scale.Height;
    }

    private LimbCandidate Candidate(LimbPart part, int[] chain, Dictionary<int, double> twists,
        Segment axis, double error, bool finger = false)
    {
        LimbAxis Ends(Matrix4x4[] pose) => new(pose[chain[0]].Translation, pose[chain[^1]].Translation);
        return new(part, chain, twists, axis, Radius(part), error, Ends(bind), Ends(bend), Ends(twist), finger);
    }

    public IEnumerable<LimbCandidate> Candidates(LimbPart part, int start, int end)
    {
        if (start < 0 || end < 0 || Scale.Height == 0) yield break;
        IEnumerable<(int, int)> Pairs()
        {
            yield return (start, end);
            if (part != LimbPart.Thigh) yield break;
            var starts = Copies(start).ToHashSet();
            foreach (int j in Copies(end))
                for (int i = bones[j].ParentIndex; i >= 0; i = bones[i].ParentIndex)
                    if (starts.Contains(i)) yield return (i, j);
        }

        foreach (var (i, j) in Pairs())
        {
            var chain = Path(i, j);
            if (chain.Length == 0 || RotationDifference(bend[i], bind[i]) <= RotationTolerance) continue;
            var axis = new Segment(Rest(i), Rest(j));
            if ((axis.End - axis.Start).Length() <= PositionTolerance * Scale.Height) continue;
            double error = BendError(i, j);
            if (!(error <= PositionTolerance)) continue;
            yield return Candidate(part, chain, Twists(chain, axis, Radius(part)), axis, error);
        }
    }
}
