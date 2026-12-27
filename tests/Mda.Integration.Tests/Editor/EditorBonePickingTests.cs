// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Avalonia.Headless;
using Mda.App;
using Yukiori.Application;
using Yukiori.Core;
using Yukiori.Formats;
using Yukiori.ViewOutput;
using Xunit;

namespace Mda.Integration.Tests;

[Collection(QualityLoadingCollection.Name)]
public sealed class EditorBonePickingTests : IAsyncDisposable
{
    private readonly HeadlessUnitTestSession session = HeadlessTestHost.Start(QualityLoadingAppBuilder.BuildAvaloniaApp);
    private static readonly SceneCamera Camera = new(new(6, 4, -12), Vector3.Zero, Vector3.UnitY, 10, .1f, 100);

    [Fact]
    public async Task LargeClientDragUsesThePresentedBonePixels() => await session.Dispatch(() =>
    {
        var (shell, controller, frame) = Fixture();
        try
        {
            var surface = new EditorPreviewSurface(8192, 6144);
            Assert.Equal((4096, 3072), (surface.Width, surface.Height));
            Assert.Equal((4095, 3071), surface.ToPixel(8191, 6143));
            Assert.Equal((-1, 3072), surface.ToPixel(-1, 6144));
            var start = surface.ToPixel(4096, 3072);
            var end = surface.ToPixel(4144, 3084);
            Assert.Equal((2048, 1536), start);
            Assert.Equal((2072, 1542), end);
            controller.IsManipulationEnabled = true;
            controller.DecorateFrame(frame with { Width = surface.Width, Height = surface.Height });
            Assert.False(controller.TryBeginDrag(4096, 3072, 8192, 6144, Camera));
            Assert.True(controller.TryBeginDrag(start.X, start.Y, surface.Width, surface.Height, Camera));
            Assert.True(controller.MoveDrag(end.X, end.Y));
            controller.EndPointerGesture(end.X, end.Y);
            Assert.Equal("bone 0", Assert.Single(shell.Animation.TimelineDrafts).Name);
            return true;
        }
        finally { shell.Dispose(); }
    }, TestContext.Current.CancellationToken);

    [Fact]
    public async Task RepeatedClicksCycleDrawnCentersButDraggingKeepsTheSelectedBone() => await session.Dispatch(() =>
    {
        var (shell, controller, frame) = Fixture();
        try
        {
            controller.IsManipulationEnabled = true;
            var center = new Vector2(400, 300);
            int x = (int)center.X, y = (int)center.Y;
            Click(); Assert.Equal(0, shell.Animation.SelectedBoneIndex);
            Click(); Assert.Equal(1, shell.Animation.SelectedBoneIndex);
            Click(); Assert.Equal(2, shell.Animation.SelectedBoneIndex);
            Click(); Assert.Equal(0, shell.Animation.SelectedBoneIndex);
            Assert.Empty(shell.Animation.TimelineDrafts);
            controller.DecorateFrame(frame);
            Assert.True(controller.TryBeginDrag(x, y, 800, 600, Camera));
            Assert.True(controller.MoveDrag(x + 24, y + 6));
            controller.EndPointerGesture(x + 24, y + 6);
            Assert.Equal(0, shell.Animation.SelectedBoneIndex);
            Assert.Equal("bone 0", Assert.Single(shell.Animation.TimelineDrafts).Name);
            return true;

            void Click()
            {
                controller.DecorateFrame(frame);
                Assert.True(controller.TryBeginDrag(x, y, 800, 600, Camera));
                controller.EndPointerGesture(x, y);
            }
        }
        finally { shell.Dispose(); }
    }, TestContext.Current.CancellationToken);

    [Fact]
    public async Task RetainedLightAxisYieldsToTheOverlappingBoneWhileItsBodyRemainsPickable() => await session.Dispatch(() =>
    {
        var (shell, bones, frame) = Fixture();
        try
        {
            // The positive X handle crosses the bone at the viewport center, well outside the lamp icon.
            var size = LightViewportInteraction.Translate(Vector3.Zero, new(70, 0), Camera, 800, 600).Length();
            var lamp = new NativeSceneLight(Guid.NewGuid(), "fill", SceneLightKind.Point,
                new(-.6f * size, 0, 0), Quaternion.Identity, Vector3.One);
            shell.Workspace.EditLighting(new(new([lamp])));
            var lights = new EditorLightViewportController(shell.Workspace, shell.Workspace.EditLighting, () => { });
            lights.Select(lamp.Id);
            var active = lights.DecorateFrame(frame);
            lights.FramePresented(active);
            Assert.True(lights.TryBeginDrag(400, 300, 800, 600, Camera));
            lights.CancelDrag();

            var pending = lights.DecorateFrame(frame);
            var editingIdentity = lights.PresentationIdentity;
            lights.ShowSelectionHandles = false;
            Assert.NotEqual(editingIdentity, lights.PresentationIdentity);
            lights.FramePresented(pending);
            Assert.False(lights.TryBeginDrag(400, 300, 800, 600, Camera));

            var passive = lights.DecorateFrame(frame);
            lights.FramePresented(passive);
            Assert.Equal(2, passive.Scene.EditorOverlay!.Lines.Count);
            Assert.All(passive.Scene.EditorOverlay.Lines, line => Assert.Equal(ViewportOverlayShape.Circle, line.Shape));
            Assert.Equal(lamp.Id, lights.SelectedLightId);
            Assert.False(lights.TryBeginDrag(400, 300, 800, 600, Camera));
            bones.DecorateFrame(passive);
            Assert.True(bones.TryBeginDrag(400, 300, 800, 600, Camera));
            bones.EndPointerGesture(400, 300);
            Assert.NotNull(shell.Animation.SelectedBoneIndex);

            Assert.True(LightViewportInteraction.TryProject(lamp.Position, Camera, 800, 600, out var icon));
            Guid? picked = null;
            lights.SelectionActivated = id => picked = id;
            Assert.True(lights.TryBeginDrag((int)MathF.Round(icon.X), (int)MathF.Round(icon.Y), 800, 600, Camera));
            Assert.Equal(lamp.Id, picked);
            lights.CancelDrag();
            Assert.Equal(lamp, Assert.Single(shell.Workspace.Session!.Lighting.Lights));
            return true;
        }
        finally { shell.Dispose(); }
    }, TestContext.Current.CancellationToken);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task EachCornerAxisRotatesTheActiveBoneInTheSameBasisAsTheWorldRings(int axis) => await session.Dispatch(() =>
    {
        var (shell, controller, frame) = Fixture();
        try
        {
            shell.Browser.SelectedBoneIndex = 1;
            controller.IsManipulationEnabled = true;
            controller.RotateHandle = true;
            var visible = controller.DecorateFrame(frame);
            var corner = visible.Scene.EditorOverlay!.Lines.Where(line => line.Shape == ViewportOverlayShape.Square && line.Radius == 11)
                .OrderBy(line => line.Start.X).ElementAt(axis);
            Assert.True(visible.Scene.EditorOverlay.Lines.Count(line => line.Shape == ViewportOverlayShape.Segment && line.Start.Y < .9) >= 72);
            var pixel = corner.Start * new Vector2(800, 600);
            int x = (int)Math.Round(pixel.X), y = (int)Math.Round(pixel.Y);
            Assert.True(controller.TryBeginDrag(x, y, 800, 600, Camera));
            Assert.True(controller.MoveDrag(x + 30, y));
            Assert.True(controller.EndDrag());
            var draft = Assert.Single(shell.Animation.SnapshotDrafts());
            Assert.Equal(1, draft.BoneIndex);
            var expected = Quaternion.CreateFromAxisAngle(axis == 0 ? Vector3.UnitX : axis == 1 ? Vector3.UnitY : Vector3.UnitZ, .3f);
            Assert.InRange(Math.Abs(Quaternion.Dot(expected, draft.Rotation)), .99999f, 1.00001f);
            var lighting = controller.DecorateFrame(frame, lightDragging: true);
            Assert.Empty(lighting.Scene.EditorOverlay?.Lines ?? []);
            Assert.False(controller.TryBeginDrag(x, y, 800, 600, Camera));
            return true;
        }
        finally { shell.Dispose(); }
    }, TestContext.Current.CancellationToken);

    [Theory]
    [InlineData(100, false, false, false)]
    [InlineData(150, false, false, false)]
    [InlineData(150, false, false, true)]
    [InlineData(100, true, false, false)]
    [InlineData(150, true, false, false)]
    [InlineData(100, false, true, false)]
    [InlineData(150, false, true, false)]
    public async Task PausedPickRequiresThePresentedTimeAndCamera(int ms, bool advance, bool changeCamera, bool cancel)
        => await session.Dispatch(() =>
    {
        var (shell, controller, _) = Fixture();
        using var owned = shell;
        var id = shell.Browser.SelectedModel!.ObjectId;
        shell.Workspace.CommitMotion(id, new VmdMotion { ModelName = "Overlap", BoneKeyframes = [
            new() { BoneName = "bone 0", Frame = 0, Rotation = Quaternion.Identity },
            new() { BoneName = "bone 0", Frame = 30, Rotation = Quaternion.Identity }] });
        shell.RefreshWorkspace(id);
        controller.IsManipulationEnabled = true;
        long now = 0;
        shell.PlaybackClock = () => now;
        shell.PlayCommand.Execute(null);
        Assert.True(shell.IsPlaying);
        now = System.Diagnostics.Stopwatch.Frequency * ms / 1000;
        shell.AdvancePlaybackForFrame();
        shell.StopPlayback();
        var project = shell.Workspace.Session!;
        var snapshot = project.CaptureRenderSnapshot(controller.SnapshotRequests([]));
        var frame = new PreviewFrame(800, 600, snapshot.SourceFrame, snapshot.Scene, snapshot.Camera, snapshot.Light, snapshot.SelfShadow)
            { ResolvedCamera = Camera, SceneInputs = snapshot.SceneInputs };
        Assert.Equal(ms * .03, frame.SourceFrame);
        int editFrame = (int)frame.SourceFrame;
        Assert.Equal(editFrame, shell.CurrentFrame);
        controller.FramePresented(controller.DecorateFrame(frame, publishPicking: false));
        if (advance) project.AdvancePreview(1d / 120);
        double before = project.CurrentFrame;
        Assert.Equal(frame.SourceFrame + (advance ? .25 : 0), before);
        bool hit = controller.TryBeginDrag(400, 300, 800, 600, changeCamera ? SceneCamera.Default : Camera);
        Assert.Equal(!advance && !changeCamera, hit);
        if (!hit)
        {
            Assert.False(controller.HasPointerGesture);
            Assert.Equal(before, project.CurrentFrame);
            Assert.Empty(shell.Animation.TimelineDrafts);
            return true;
        }

        Assert.True(controller.MoveDrag(424, 306));
        Assert.Equal(editFrame, Assert.Single(shell.Animation.DraftFrames));
        if (cancel)
        {
            controller.CancelDrag();
            Assert.Empty(shell.Animation.TimelineDrafts);
        }
        else
        {
            controller.EndPointerGesture(424, 306);
            Assert.Equal(editFrame, Assert.Single(shell.Animation.DraftFrames));
            shell.Animation.RegisterKeyframeCommand.Execute(null);
            Assert.Empty(shell.Animation.TimelineDrafts);
            bool HasEdit() => shell.Workspace.Motions.Single(m => m.ObjectId == id).Motion.BoneKeyframes
                .Any(key => key.BoneName == "bone 0" && key.Frame == editFrame);
            Assert.True(HasEdit());
            shell.UndoCommand.Execute(null);
            Assert.False(HasEdit());
            shell.RedoCommand.Execute(null);
            Assert.True(HasEdit());
        }
        Assert.Equal(editFrame, shell.CurrentFrame);
        return true;
    }, TestContext.Current.CancellationToken);

    private static (EditorShellViewModel Shell, EditorBoneViewportController Controller, PreviewFrame Frame) Fixture()
    {
        var source = MorphApplicationTests.Model([]);
        var model = new PmxModel
        {
            Header = source.Header, Name = "Overlap", EnglishName = "", Comment = "", EnglishComment = "",
            Vertices = source.Vertices, Faces = source.Faces, Textures = [], Materials = source.Materials,
            Morphs = [], DisplayFrames = [], RigidBodies = [], Joints = [], SoftBodies = [],
            Bones = Enumerable.Range(0, 3).Select(index => new PmxBone { Name = "bone " + index, EnglishName = "",
                ParentIndex = -1, Position = Vector3.Zero, DeformDepth = 0, Flags = PmxBoneFlags.AllowRotate
                    | PmxBoneFlags.AllowTranslate | PmxBoneFlags.AllowControl | PmxBoneFlags.Visible }).ToArray()
        };
        var shell = new EditorShellViewModel();
        var path = Path.Combine(AppContext.BaseDirectory, "overlap.pmx");
        var id = shell.Workspace.AddModel(path, EditorProjectWorkspace.CreateModelAsset(model, path), ModelRole.Character);
        shell.RefreshWorkspace(id);
        var controller = new EditorBoneViewportController(shell, () => { });
        var snapshot = shell.Workspace.Session!.CaptureRenderSnapshot(controller.SnapshotRequests([]));
        var frame = new PreviewFrame(800, 600, snapshot.SourceFrame, snapshot.Scene, snapshot.Camera, snapshot.Light, snapshot.SelfShadow)
            { ResolvedCamera = Camera, SceneInputs = snapshot.SceneInputs };
        return (shell, controller, frame);
    }

    public async ValueTask DisposeAsync() => await Task.Run(session.Dispose).ConfigureAwait(false);
}
