using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DuoLinnk.Core;

/// <summary>Win32 原生调用：文件身份、硬链接、卷信息、进程挂起。</summary>
internal static class Native
{
    public const uint FILE_ATTRIBUTE_READONLY = 0x1;
    public const uint FILE_ATTRIBUTE_HIDDEN = 0x2;
    public const uint FILE_ATTRIBUTE_SYSTEM = 0x4;
    public const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;
    public const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x400;
    public const uint INVALID_FILE_ATTRIBUTES = 0xFFFFFFFF;

    private const uint FILE_SHARE_ALL = 0x7;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    private const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;

    [StructLayout(LayoutKind.Sequential)]
    public struct BY_HANDLE_FILE_INFORMATION
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle hFile, out BY_HANDLE_FILE_INFORMATION info);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool CreateHardLinkW(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool MoveFileExW(string lpExistingFileName, string lpNewFileName, uint dwFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool GetVolumeInformationW(string lpRootPathName, StringBuilder? lpVolumeNameBuffer,
        uint nVolumeNameSize, out uint lpVolumeSerialNumber, out uint lpMaximumComponentLength, out uint lpFileSystemFlags,
        StringBuilder? lpFileSystemNameBuffer, uint nFileSystemNameSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern uint GetFileAttributesW(string lpFileName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool GetDiskFreeSpaceExW(string lpDirectoryName, out ulong lpFreeBytesAvailable,
        out ulong lpTotalNumberOfBytes, out ulong lpTotalNumberOfFreeBytes);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool GetVolumePathNameW(string lpszFileName, StringBuilder lpszVolumePathName, uint cchBufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string lpszVolumeMountPoint, StringBuilder lpszVolumeName, uint cchBufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetFileAttributesW(string lpFileName, uint dwFileAttributes);

    [DllImport("ntdll.dll")]
    public static extern int NtSuspendProcess(IntPtr handle);

    [DllImport("ntdll.dll")]
    public static extern int NtResumeProcess(IntPtr handle);

    /// <summary>取文件（含目录）身份：卷序列号、文件索引、链接数、属性、大小。不跟随符号链接。</summary>
    public static bool TryQuery(string path, out uint attributes, out uint volumeSerial, out ulong index, out uint links, out long size)
    {
        attributes = volumeSerial = links = 0;
        index = 0;
        size = 0;
        using var handle = CreateFileW(path, 0, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
        if (handle.IsInvalid) return false;
        if (!GetFileInformationByHandle(handle, out var info)) return false;
        attributes = info.FileAttributes;
        volumeSerial = info.VolumeSerialNumber;
        index = ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow;
        links = info.NumberOfLinks;
        size = ((long)info.FileSizeHigh << 32) | info.FileSizeLow;
        return true;
    }

    public static uint GetFileAttributes(string path) => GetFileAttributesW(path);

    public static bool SetAttributes(string path, uint attributes) => SetFileAttributesW(path, attributes);

    /// <summary>卷 GUID（\\?\Volume{...}\），用于判断是否仍为同一卷。</summary>
    public static string? VolumeGuid(string mountRoot)
    {
        var buffer = new StringBuilder(128);
        return GetVolumeNameForVolumeMountPointW(mountRoot, buffer, (uint)buffer.Capacity) ? buffer.ToString() : null;
    }

    public static uint VolumeSerial(string root)
    {
        if (GetVolumeInformationW(root, null, 0, out var serial, out _, out _, null, 0)) return serial;
        return 0;
    }
}
