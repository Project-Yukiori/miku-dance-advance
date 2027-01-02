// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Yukiori.Application;
using Yukiori.Core;

namespace Mda.App;

public sealed partial class EditorViewportHost
{
    // Match the minimum extent used by RuntimeCameraPoseData.CreateCamera.
    private const float MinimumProjectionDepth = .01f;
    private const float MaximumNavigationDepth = 1_000_000;

    internal void ResetView() => ChangeCamera(OriginalCameraPose);
    internal void FocusOn(Vector3 target)
    {
        var pose = ActiveNavigationCamera();
        if (pose.ParentModelIndex < 0)
        {
            ChangeCamera(pose with { LookAt = target, ViewOffset = Vector2.Zero });
            return;
        }
        var parent = project!.ResolveCameraParentTransform(pose)!.Value;
        if (pose.IgnoreParentRotation) target -= parent.Translation;
        else if (Matrix4x4.Invert(parent, out var inverse)) target = Vector3.Transform(target, inverse);
        else return;
        var toCamera = Matrix4x4.CreateRotationY(pose.Angle.Y) * Matrix4x4.CreateRotationX(pose.Angle.X)
            * Matrix4x4.CreateRotationZ(pose.Angle.Z);
        ChangeCamera(pose with { LookAt = Vector3.Transform(target, toCamera) + Vector3.UnitZ * pose.CameraDepth });
    }

    private PmmCameraPose EnsureFreeEditorCameraPose()
    {
        if (freeEditorCameraPose is { } existing) return existing;
        var basePose = manualCameraPose ?? sampledCameraPose ?? project?.CameraPose ?? OriginalCameraPose;
        Matrix4x4? parent = null;
        if (basePose.ParentModelIndex >= 0)
        {
            try { parent = project?.ResolveCameraParentTransform(basePose); }
            catch (Exception) { parent = null; }
        }
        var created = EditorCameraViewportInteraction.CreateObservationCameraAround(basePose, parent);
        freeEditorCameraPose = created;
        return created;
    }

    private PmmCameraPose EditableCamera()
    {
        if (!isPilotingCamera) return EnsureFreeEditorCameraPose();
        var pose = EditableLocalCamera();
        if (pose.ParentModelIndex < 0) return pose;
        var parent = project!.ResolveCameraParentTransform(pose)!.Value;
        return WorldCameraPose(pose, parent);
    }

    private static PmmCameraPose WorldCameraPose(PmmCameraPose pose, Matrix4x4 parent)
    {
        var world = pose.CreateCamera(parent);
        var forward = Vector3.Normalize(world.Target - world.Eye);
        var right = Vector3.Normalize(Vector3.Cross(world.Up, forward));
        var up = Vector3.Normalize(Vector3.Cross(forward, right));
        // Inverse of the original row-vector view rotation Ry(y)*Rx(x)*Rz(z).
        // Normalize the parent's scale and use a synthetic focus in front of the eye;
        // a parented PMM LookAt stores the camera-space eye, not an orbit center.
        float horizontal = MathF.Sqrt(forward.X * forward.X + forward.Z * forward.Z);
        float x = MathF.Atan2(forward.Y, horizontal);
        float y = MathF.Atan2(-forward.X, forward.Z);
        float z = MathF.Atan2(-right.Y, up.Y);
        if (horizontal < 1e-5f)
        { z = MathF.Atan2(up.X, right.X); y = 0; }
        float depth = MathF.Max(MinimumProjectionDepth, MathF.Abs(pose.CameraDepth));
        return pose with { LookAt = world.Eye + forward * depth, Angle = new(x, y, z),
            Distance = -depth, ParentModelIndex = -1, ParentBoneIndex = 0, IgnoreParentRotation = false, ViewOffset = Vector2.Zero };
    }

    internal static PmmCameraPose OrbitCamera(PmmCameraPose pose, float dx, float dy, bool invertX, bool invertY, float sensitivity)
    {
        const float radiansPerPixel = .3f * MathF.PI / 180;
        float scale = EditorPreferences.NormalizeCameraSensitivity(sensitivity);
        float effectiveDx = (invertX ? -dx : dx) * scale;
        float effectiveDy = (invertY ? -dy : dy) * scale;
        return pose with { Angle = pose.Angle + new Vector3(effectiveDy * radiansPerPixel, effectiveDx * radiansPerPixel, 0) };
    }

    internal static PmmCameraPose PanCameraWithPreferences(PmmCameraPose pose, float dx, float dy, bool invertX, bool invertY, float sensitivity)
    {
        const float unitsPerPixel = .05f;
        float scale = unitsPerPixel * EditorPreferences.NormalizeCameraSensitivity(sensitivity);
        var offset = new Vector2(invertX ? dx : -dx, invertY ? -dy : dy) * scale;
        // Fold just the drag delta into the interest using the PMM camera axes.
        // A parented pose already stores the eye in camera space.
        var lookAt = pose.ParentModelIndex >= 0
            ? pose.LookAt + new Vector3(offset, 0)
            : (pose with { ViewOffset = offset }).ToKeyframePose().LookAt;
        return pose with { LookAt = lookAt };
    }

    internal static PmmCameraPose ZoomCameraWithPreferences(PmmCameraPose pose, int delta, bool invertZoom, float sensitivity)
    {
        const float wheelDelta = 120f;
        const float unitsPerNotch = 6f;
        float notches = delta / wheelDelta * EditorPreferences.NormalizeCameraSensitivity(sensitivity);
        if (invertZoom) notches = -notches;
        float depth = pose.CameraDepth;
        // Imported values outside the navigation range must not snap back on the first tick.
        float limit = MathF.Max(MaximumNavigationDepth, MathF.Abs(depth));
        if (pose.Perspective)
        {
            // MMD moves the eye along its forward axis, including through zero.
            depth = Math.Clamp(depth + notches * unitsPerNotch, -limit, limit);
        }
        else
        {
            // Orthographic extent is proportional to |depth|. Crossing zero would
            // zoom back out, so keep a fixed magnification ratio and the original side.
            const float extentPerNotch = .9f;
            float extent = MathF.Max(MinimumProjectionDepth, MathF.Abs(depth));
            float next = Math.Clamp(extent * MathF.Pow(extentPerNotch, notches), MinimumProjectionDepth, limit);
            if (next == extent) return pose;
            depth = depth > 0 ? next : -next;
        }
        return WithCameraDepth(pose, depth);
    }

    private static PmmCameraPose WithCameraDepth(PmmCameraPose pose, float depth)
        => pose.ParentModelIndex >= 0 ? pose with { LookAt = pose.LookAt with { Z = depth } }
            : pose with { Distance = depth };

    private PmmCameraPose EditableLocalCamera()
    {
        if (manualCameraPose is { } edited) return edited;
        if (sampledCameraPose is { } sampled) return sampled;
        if (project?.CameraPose is { } current) return current;
        if (currentCamera == OriginalCameraPose.CreateCamera()) return OriginalCameraPose;
        var forward = Vector3.Normalize(currentCamera.Target - currentCamera.Eye);
        float fov = currentCamera.VerticalFovDegrees ?? 30;
        float distance = MathF.Max(.05f, currentCamera.OrthographicHeight / (2 * MathF.Tan(fov * MathF.PI / 360)));
        return new(currentCamera.Eye + forward * distance,
            new(MathF.Asin(Math.Clamp(forward.Y, -1, 1)), MathF.Atan2(-forward.X, forward.Z), 0),
            -distance, fov, currentCamera.VerticalFovDegrees is not null);
    }

    private void ChangeCamera(PmmCameraPose pose)
    {
        lock (workerGate) InvalidateRecordingAheadLocked();
        if (isPilotingCamera)
        {
            manualCameraPose = pose;
            currentCamera = ResolveCamera(pose);
            CameraPoseChanged?.Invoke(pose); CameraChanged?.Invoke(currentCamera);
        }
        else
        {
            freeEditorCameraPose = pose;
            currentCamera = ResolveCamera(pose);
            CameraChanged?.Invoke(currentCamera);
        }
        RequestRender();
    }

    private PmmCameraPose ActiveNavigationCamera() => isPilotingCamera ? EditableLocalCamera() : EnsureFreeEditorCameraPose();

    private SceneCamera ResolveCamera(PmmCameraPose pose)
    {
        Matrix4x4? parent = null;
        if (pose.ParentModelIndex >= 0)
            parent = project?.ResolveCameraParentTransform(pose)
                ?? throw new InvalidDataException("The camera's follow object or bone is unavailable in the current project.");
        return pose.CreateCamera(parent);
    }

    private void BeginCameraDrag()
    {
        cameraBeforeDrag = isPilotingCamera ? manualCameraPose : freeEditorCameraPose;
        dragCamera = ActiveNavigationCamera();
    }

    // Pointer deltas are relative to mouse-down, but the wheel can move the eye mid-drag.
    private PmmCameraPose DragPose() => WithCameraDepth(dragCamera, ActiveNavigationCamera().CameraDepth);

    internal void ApplyOrbitDrag(float dx, float dy)
        => ChangeCamera(OrbitCamera(DragPose(), dx, dy, InvertCameraOrbitX, InvertCameraOrbitY, CameraOrbitSensitivity));

    internal void ApplyPanDrag(float dx, float dy)
        => ChangeCamera(PanCameraWithPreferences(DragPose(), dx, dy, InvertCameraPanX, InvertCameraPanY, CameraPanSensitivity));

    internal void ApplyZoomWheel(int delta)
    {
        if (delta == 0) return;
        var pose = ActiveNavigationCamera();
        var zoomed = ZoomCameraWithPreferences(pose, delta, InvertCameraZoom, CameraZoomSensitivity);
        if (zoomed != pose) ChangeCamera(zoomed);
    }

    private void PanViewport(Avalonia.Vector delta)
    {
        if (Bounds.Height <= 0 || IsSuspended) return;
        ApplyPanDrag((float)delta.X, (float)delta.Y);
    }

    private void RevertCameraDrag()
    {
        lock (workerGate) InvalidateRecordingAheadLocked();
        if (isPilotingCamera)
        {
            manualCameraPose = cameraBeforeDrag;
            if (manualCameraPose is { } restored) ChangeCamera(restored);
            else
            {
                currentCamera = ResolveCamera(dragCamera);
                CameraPoseChanged?.Invoke(dragCamera); CameraChanged?.Invoke(currentCamera);
                RequestRender();
            }
        }
        else
        {
            freeEditorCameraPose = cameraBeforeDrag ?? dragCamera;
            currentCamera = ResolveCamera(freeEditorCameraPose.Value);
            CameraChanged?.Invoke(currentCamera);
            RequestRender();
        }
    }
}
