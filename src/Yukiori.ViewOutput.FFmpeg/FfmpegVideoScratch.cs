// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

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
            directoryOwner = WindowsScratch.Open(directory, delete: false);
            if ((File.GetAttributes(directoryOwner) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Refusing a redirected video scratch directory.");
        }
        directoryPending = true;
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read,
            bufferSize: 4096, FileOptions.Asynchronous);
        // The writer denies rename until we have pinned the newly created file.
        if (OperatingSystem.IsWindows())
        {
            fileOwner = WindowsScratch.Open(path, delete: false);
            WindowsScratch.RequireSameFile(fileOwner, stream.SafeFileHandle);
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
                using var parent = WindowsScratch.Verified(directory, directoryOwner!, delete: true);
                if (filePending)
                {
                    using var file = WindowsScratch.Verified(path, fileOwner!, delete: true);
                    WindowsScratch.Remove(file);
                    filePending = false;
                    fileOwner!.Dispose();
                }
                WindowsScratch.Remove(parent);
                directoryPending = false;
                directoryOwner!.Dispose();
                return;
            }
            catch (IOException ex) when (ex.HResult == WindowsScratch.SharingViolation && attempt < RetryDelaysMs.Length)
            {
                // A reader may briefly deny DELETE. Confirm identity before waiting and again
                // on the actual delete handles. Never retry permissions or a non-empty directory.
                using (WindowsScratch.Verified(directory, directoryOwner!, delete: false))
                {
                    if (filePending) WindowsScratch.Verified(path, fileOwner!, delete: false).Dispose();
                }
                await Task.Delay(RetryDelaysMs[attempt]).ConfigureAwait(false);
            }
        }
    }
}
