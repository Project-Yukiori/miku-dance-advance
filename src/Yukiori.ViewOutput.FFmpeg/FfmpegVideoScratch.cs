// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Yukiori.ViewOutput.FFmpeg;

/// <summary>Private materialization of one captured asset. The session gate serializes cleanup.</summary>
internal sealed class FfmpegVideoScratch(string directory, string path)
{
    // Bound the wait to 300 ms across both cleanup steps.
    private static readonly int[] RetryDelaysMs = [20, 40, 80, 160];
    private SafeFileHandle? directoryOwner, fileOwner;
    private bool directoryPending, filePending;
    public string SourcePath => path;

    public async Task WriteAsync(byte[] bytes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(directory);
        if (OperatingSystem.IsWindows())
        {
            directoryOwner = Windows.Open(directory, delete: false);
            if ((File.GetAttributes(directoryOwner) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Refusing a redirected video scratch directory.");
        }
        directoryPending = true;
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read,
            bufferSize: 4096, FileOptions.Asynchronous);
        // The writer denies rename until we have pinned the newly created file.
        if (OperatingSystem.IsWindows())
        {
            fileOwner = Windows.Open(path, delete: false);
            Windows.RequireSameFile(fileOwner, stream.SafeFileHandle);
        }
        filePending = true;
        await stream.WriteAsync(bytes, token).ConfigureAwait(false);
    }

    public async ValueTask CleanupFailedOpenAsync(Exception error)
    {
        try { await CleanupAsync().ConfigureAwait(false); }
        catch (Exception cleanup) { FfmpegException.AddCleanupError(error, cleanup); }
        finally
        {
            // No session was returned to retry cleanup.
            fileOwner?.Dispose();
            directoryOwner?.Dispose();
        }
    }

    public async ValueTask CleanupAsync()
    {
        if (!directoryPending) return;
        if (!OperatingSystem.IsWindows())
        {
            // No Win32 sharing semantics or automatic retries on other platforms.
            if (filePending) { File.Delete(path); filePending = false; }
            Directory.Delete(directory);
            directoryPending = false;
            return;
        }

        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using var parent = Windows.Verified(directory, directoryOwner!, delete: true);
                if (filePending)
                {
                    using var file = Windows.Verified(path, fileOwner!, delete: true);
                    Windows.Remove(file);
                    filePending = false;
                    fileOwner!.Dispose();
                }
                Windows.Remove(parent);
                directoryPending = false;
                directoryOwner!.Dispose();
                return;
            }
            catch (IOException ex) when (ex.HResult == Windows.SharingViolation && attempt < RetryDelaysMs.Length)
            {
                // A reader may briefly deny DELETE. Confirm identity before waiting and again
                // on the actual delete handles. Never retry permissions or a non-empty directory.
                using (Windows.Verified(directory, directoryOwner!, delete: false))
                {
                    if (filePending) Windows.Verified(path, fileOwner!, delete: false).Dispose();
                }
                await Task.Delay(RetryDelaysMs[attempt]).ConfigureAwait(false);
            }
        }
    }

    // A metadata-only owner pins the file ID against reuse without blocking FFmpeg or a rename.
    // Delete handles deny rename and are used for both the identity check and disposition.
    private static class Windows
    {
        internal const int SharingViolation = unchecked((int)0x80070020);
        private const uint Delete = 0x10000, OpenExisting = 3, BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
        private const int FileIdInfo = 18, FileDispositionInfo = 4;

        [StructLayout(LayoutKind.Sequential)]
        private readonly record struct Identity(ulong Volume, ulong Low, ulong High);

        internal static SafeFileHandle Open(string name, bool delete)
        {
            var handle = CreateFileW(name, delete ? Delete : 0, delete ? FileShare.ReadWrite : FileShare.ReadWrite | FileShare.Delete,
                IntPtr.Zero, OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
            if (handle.IsInvalid) throw Error();
            return handle;
        }

        internal static SafeFileHandle Verified(string name, SafeFileHandle owner, bool delete)
        {
            var handle = Open(name, delete);
            try
            {
                RequireSameFile(handle, owner);
                return handle;
            }
            catch { handle.Dispose(); throw; }
        }

        internal static void RequireSameFile(SafeFileHandle handle, SafeFileHandle owner)
        {
            if (Identify(handle) != Identify(owner))
                throw new IOException("The video scratch entry was replaced. Cleanup refused.");
        }

        private static Identity Identify(SafeFileHandle handle)
        {
            if (!GetFileInformationByHandleEx(handle, FileIdInfo, out var id, (uint)Marshal.SizeOf<Identity>()))
                throw Error();
            return id;
        }

        internal static void Remove(SafeFileHandle handle)
        {
            byte remove = 1;
            if (!SetFileInformationByHandle(handle, FileDispositionInfo, ref remove, 1)) throw Error();
        }

        private static Exception Error()
        {
            int code = Marshal.GetLastWin32Error();
            var error = new Win32Exception(code);
            return code == 5 ? new UnauthorizedAccessException(error.Message, error)
                : new IOException(error.Message, unchecked((int)0x80070000) | code);
        }

        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share, IntPtr security,
            uint creation, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int info, out Identity value, uint size);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int info, ref byte value, uint size);
    }
}
