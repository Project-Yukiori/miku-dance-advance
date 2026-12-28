// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Yukiori.ViewOutput;

// A metadata-only owner pins the file ID against reuse without blocking readers or a rename.
// Delete handles deny rename and are used for both the identity check and disposition.
internal static class WindowsScratch
{
    internal const int SharingViolation = unchecked((int)0x80070020);
    private const uint Delete = 0x10000, OpenExisting = 3, BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
    private const int FileIdInfo = 18, FileDispositionInfo = 4;

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Identity(ulong Volume, ulong Low, ulong High);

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
            throw new IOException("The scratch entry was replaced. Cleanup refused.");
    }

    internal static Identity Identify(SafeFileHandle handle)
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
