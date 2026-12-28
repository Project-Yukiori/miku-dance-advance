// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Yukiori.ViewOutput.Images;

/// <summary>Tracks a single no-overwrite PNG across sink disposal until its enclosing
/// batch is published or discarded. Use only within a private staging directory.</summary>
public sealed class PngFrameReceipt
{
    private WindowsScratch.Identity? identity;
    private string? published;
    private byte[]? digest;

    internal void CaptureIdentity(FileStream writer)
    {
        if (identity is not null || digest is not null)
            throw new InvalidOperationException("A PNG receipt cannot be reused.");
        if (OperatingSystem.IsWindows())
        {
            // No open child handles may survive the final Windows directory rename.
            identity = WindowsScratch.Identify(writer.SafeFileHandle);
        }
        else
        {
            writer.Position = 0;
            digest = System.Security.Cryptography.SHA256.HashData(writer);
        }
    }

    internal void Published(string path) => published = path;

    /// <summary>Verify the file before publishing its containing directory.</summary>
    public void Verify() => Check(delete: false);

    /// <summary>Remove only a file successfully published by this sink in the private staging directory.</summary>
    public void Discard()
    {
        if (published is null) return;
        Check(delete: true);
        published = null;
    }

    private void Check(bool delete)
    {
        string path = published ?? throw new InvalidOperationException("Missing PNG publication.");
        if (OperatingSystem.IsWindows())
        {
            using var handle = WindowsScratch.Open(path, delete);
            if (WindowsScratch.Identify(handle) != identity)
                throw new IOException("Replaced PNG staging file.");
            if (delete) WindowsScratch.Remove(handle);
        }
        else
        {
            // Non-Windows test hosts lack Win32 disposition. Require unchanged private output.
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Redirected PNG staging file.");
            using var file = File.OpenRead(path);
            if (!System.Security.Cryptography.SHA256.HashData(file).AsSpan().SequenceEqual(digest))
                throw new IOException("Changed PNG staging file.");
            if (delete) File.Delete(path);
        }
    }
}
