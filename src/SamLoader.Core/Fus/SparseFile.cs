using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SamLoader.Core.Fus;

/// <summary>
/// NTFS sparse files. The downloader sizes the .part file to the full firmware size and writes the
/// footer at its end right away. Without the sparse flag NTFS zero-fills everything before that write
/// (tens of GB), which stalls the start of a download and writes the whole file twice.
/// </summary>
internal static partial class SparseFile
{
    private const uint FsctlSetSparse = 0x000900C4;

    /// <summary>Creates the file if needed and marks it sparse. Best effort: FAT32/exFAT have no sparse files.</summary>
    public static bool TryMarkSparse(string path)
    {
        try
        {
            using var handle = File.OpenHandle(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
            return DeviceIoControl(handle, FsctlSetSparse, 0, 0, 0, 0, out _, 0);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(SafeFileHandle device, uint ioControlCode, nint inBuffer, uint inBufferSize,
        nint outBuffer, uint outBufferSize, out uint bytesReturned, nint overlapped);
}
