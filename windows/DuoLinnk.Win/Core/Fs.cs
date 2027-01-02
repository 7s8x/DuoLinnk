using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace DuoLinnk.Core;

/// <summary>文件身份键：卷序列号 + 文件索引。</summary>
public sealed class Key : IEquatable<Key>
{
    public uint Dev { get; set; }
    public ulong Inode { get; set; }

    public Key() { }
    public Key(uint dev, ulong inode) { Dev = dev; Inode = inode; }

    public bool Equals(Key? other) => other != null && Dev == other.Dev && Inode == other.Inode;
    public override bool Equals(object? obj) => obj is Key k && Equals(k);
    public override int GetHashCode() => HashCode.Combine(Dev, Inode);
    public static bool operator ==(Key? a, Key? b) => ReferenceEquals(a, b) || (a is not null && a.Equals(b));
    public static bool operator !=(Key? a, Key? b) => !(a == b);
    public override string ToString() => $"{Dev:X8}/{Inode}";
}

public sealed class Fact
{
    public Key Key { get; init; } = new();
    public uint Attributes { get; init; }
    public int Count { get; init; }
    public long Size { get; init; }
    public long MtimeTicks { get; init; }

    public bool Dir => (Attributes & Native.FILE_ATTRIBUTE_DIRECTORY) != 0;
    /// <summary>重解析点（符号链接、目录联接等），保守跳过。</summary>
    public bool Special => (Attributes & Native.FILE_ATTRIBUTE_REPARSE_POINT) != 0;
    public bool File => !Dir && !Special;

    /// <summary>两端确认为同一文件的硬链接：同卷同索引且链接数一致且大于 1。</summary>
    public bool ConfirmedLink(Fact other) =>
        File && other.File && Key.Inode != 0 && Key.Equals(other.Key) && Count > 1 && Count == other.Count;
}

/// <summary>文件系统辅助：路径、卷、硬链接、哈希。</summary>
public static class Fs
{
    public static string Norm(string path)
    {
        var full = Path.GetFullPath(path);
        if (full.Length > 3 && full.EndsWith('\\')) full = full.TrimEnd('\\');
        return full;
    }

    public static string Leaf(string path)
    {
        var p = path.Length > 3 ? path.TrimEnd('\\') : path;
        return Path.GetFileName(p);
    }

    public static string Parent(string path)
    {
        var p = path.Length > 3 ? path.TrimEnd('\\') : path;
        return Path.GetDirectoryName(p) ?? p;
    }

    /// <summary>a 等于 b 或位于 b 之内（忽略大小写）。</summary>
    public static bool Inside(string a, string b)
    {
        var x = Norm(a);
        var y = Norm(b);
        if (string.Equals(x, y, StringComparison.OrdinalIgnoreCase)) return true;
        var prefix = y.EndsWith('\\') ? y : y + "\\";
        return x.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && x.Length > prefix.Length;
    }

    public static bool Hidden(string path)
    {
        var attr = Native.GetFileAttributes(path);
        return attr != Native.INVALID_FILE_ATTRIBUTES && (attr & Native.FILE_ATTRIBUTE_HIDDEN) != 0;
    }

    public static bool Exists(string path) => Native.GetFileAttributes(path) != Native.INVALID_FILE_ATTRIBUTES;
    public static bool IsDir(string path)
    {
        var attr = Native.GetFileAttributes(path);
        return attr != Native.INVALID_FILE_ATTRIBUTES && (attr & Native.FILE_ATTRIBUTE_DIRECTORY) != 0;
    }

    /// <summary>读取文件事实（不跟随符号链接）。失败返回 null，错误码可从 Marshal.GetLastWin32Error 语义用 LastError 属性获取。</summary>
    public static Fact? FactOf(string path, out int error)
    {
        var ok = Native.TryQuery(path, out var attr, out var serial, out var index, out var links, out var size);
        error = ok ? 0 : System.Runtime.InteropServices.Marshal.GetLastWin32Error();
        if (!ok) return null;
        var ticks = 0L;
        try { ticks = File.GetLastWriteTimeUtc(path).Ticks; } catch { }
        return new Fact
        {
            Key = new Key(serial, index),
            Attributes = attr,
            Count = (int)links,
            Size = size,
            MtimeTicks = ticks
        };
    }

    public static Fact? FactOf(string path) => FactOf(path, out _);

    public static string? VolumeRoot(string path)
    {
        var buffer = new StringBuilder(1024);
        var probe = IsDir(path) || path.EndsWith('\\') ? path : Parent(path);
        return Native.GetVolumePathNameW(probe, buffer, (uint)buffer.Capacity) ? buffer.ToString() : null;
    }

    public static string? VolumeId(string path)
    {
        var root = VolumeRoot(path);
        return root == null ? null : Native.VolumeGuid(root);
    }

    public static uint VolumeSerialOf(string path)
    {
        var root = VolumeRoot(path);
        return root == null ? 0 : Native.VolumeSerial(root);
    }

    public static string Format(string path)
    {
        var root = VolumeRoot(path);
        if (root == null) return "—";
        try { return new DriveInfo(root).DriveFormat; } catch { return "—"; }
    }

    public static bool IsNetwork(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return true;
        var root = VolumeRoot(path);
        if (root == null) return false;
        try { return new DriveInfo(root).DriveType == DriveType.Network; } catch { return false; }
    }

    public static bool IsLocal(string path) => !IsNetwork(path);

    public static string DriveLabel(string? root)
    {
        if (root == null) return "—";
        try
        {
            var d = new DriveInfo(root);
            return string.IsNullOrWhiteSpace(d.VolumeLabel) ? d.Name : $"{d.Name} {d.VolumeLabel}";
        }
        catch { return root; }
    }

    public static long? FreeSpace(string path)
    {
        var probe = IsDir(path) ? path : Parent(path);
        return Native.GetDiskFreeSpaceExW(probe, out var free, out _, out _) ? (long)free : null;
    }

    /// <summary>用零字节探针文件确认目录可写，探针立即删除。</summary>
    public static bool Writable(string dir)
    {
        try
        {
            var probe = Path.Combine(dir, ".duolinnk-probe-" + Guid.NewGuid().ToString("N"));
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch { return false; }
    }

    public static bool CreateHardLink(string link, string existing, out int error)
    {
        var ok = Native.CreateHardLinkW(link, existing, IntPtr.Zero);
        error = ok ? 0 : System.Runtime.InteropServices.Marshal.GetLastWin32Error();
        return ok;
    }

    /// <summary>同目录改名且不覆盖已存在的目标。</summary>
    public static bool MoveNoClobber(string from, string to, out int error)
    {
        var ok = Native.MoveFileExW(from, to, 0);
        error = ok ? 0 : System.Runtime.InteropServices.Marshal.GetLastWin32Error();
        return ok;
    }

    public static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { }
    }

    /// <summary>错误码映射为中文说明，保留原始错误码。</summary>
    public static string ErrorText(int code)
    {
        var reason = code switch
        {
            2 or 3 => "找不到路径",
            5 => "访问被拒绝，请检查目录权限或其他程序占用",
            17 => "不能跨卷创建硬链接",
            32 => "文件正被其他程序使用",
            50 => "文件系统或共享协议不支持此操作",
            112 => "磁盘空间不足",
            1142 => "文件硬链接数已达上限",
            123 => "文件名或路径无效",
            206 => "文件名或扩展名过长",
            87 => "参数错误",
            1005 => "卷已改变，请重新检查设备",
            _ => "系统错误"
        };
        return $"{reason} (错误 {code})";
    }

    public static string Sha256(string path, CancellationToken token = default)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
        using var sha = SHA256.Create();
        var buffer = new byte[1 << 20];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            token.ThrowIfCancellationRequested();
            sha.TransformBlock(buffer, 0, read, null, 0);
        }
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(sha.Hash!);
    }
}
