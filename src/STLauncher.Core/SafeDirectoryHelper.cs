using System.Diagnostics;
using System.Text;

namespace STLauncher.Core;

public static class SafeDirectoryHelper
{
    public static bool IsReparsePoint(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            return attrs != (FileAttributes)(-1) && attrs.HasFlag(FileAttributes.ReparsePoint);
        }
        catch
        {
            return false;
        }
    }

    public static string? TryGetLinkTarget(string path)
    {
        try
        {
            if (!IsReparsePoint(path)) return null;
            var di = new DirectoryInfo(path);
            return di.ResolveLinkTarget(returnFinalTarget: false)?.FullName ?? di.LinkTarget;
        }
        catch
        {
            return null;
        }
    }

    public static string ResolveRealPath(string path)
    {
        var full = Path.GetFullPath(path);
        try
        {
            if (IsReparsePoint(full))
            {
                var di = new DirectoryInfo(full);
                var resolved = di.ResolveLinkTarget(returnFinalTarget: true);
                if (resolved is not null) return Path.GetFullPath(resolved.FullName);
            }
        }
        catch { }
        return full;
    }

    public static bool SameRealDirectory(string pathA, string pathB)
    {
        var a = ResolveRealPath(pathA).TrimEnd('\\', '/');
        var b = ResolveRealPath(pathB).TrimEnd('\\', '/');
        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Create an NTFS Directory Junction (mklink /J). Does not require administrator rights.
    /// </summary>
    public static void CreateJunction(string linkPath, string targetPath)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("NTFS 目录联接仅支持 Windows。");

        var fullLink = Path.GetFullPath(linkPath);
        var fullTarget = ResolveRealPath(targetPath);
        if (!Directory.Exists(fullTarget))
            throw new DirectoryNotFoundException($"联接目标目录不存在：{fullTarget}");
        if (string.Equals(fullLink.TrimEnd('\\', '/'), fullTarget.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("联接路径不能与目标路径相同。");
        if (Directory.Exists(fullLink) || IsReparsePoint(fullLink))
            throw new InvalidOperationException($"目标位置已存在：{fullLink}");

        var parent = Path.GetDirectoryName(fullLink);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);

        var psi = new ProcessStartInfo("cmd.exe", $"/d /s /c \"mklink /J \"{fullLink}\" \"{fullTarget}\"\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("无法启动 cmd.exe 创建目录联接。");
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(10000);

        if (proc.ExitCode != 0 || !IsReparsePoint(fullLink))
        {
            var detail = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
            throw new InvalidOperationException($"创建目录联接失败：{detail.Trim()}");
        }
    }

    /// <summary>
    /// Safely delete a directory tree without ever recursing into NTFS junctions / symlinks.
    /// Junctions are only unlinked so their target data stays completely intact.
    /// </summary>
    public static void DeleteDirectorySafely(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var full = Path.GetFullPath(path);

        if (IsReparsePoint(full))
        {
            Directory.Delete(full, recursive: false);
            return;
        }

        if (!Directory.Exists(full)) return;

        foreach (var entry in Directory.EnumerateFileSystemEntries(full))
        {
            if (IsReparsePoint(entry))
            {
                try
                {
                    if ((File.GetAttributes(entry) & FileAttributes.Directory) != 0)
                        Directory.Delete(entry, recursive: false);
                    else
                        File.Delete(entry);
                }
                catch (IOException)
                {
                    Directory.Delete(entry, recursive: false);
                }
            }
            else if (Directory.Exists(entry))
            {
                DeleteDirectorySafely(entry);
            }
            else
            {
                try { File.SetAttributes(entry, FileAttributes.Normal); } catch { }
                File.Delete(entry);
            }
        }

        try { File.SetAttributes(full, FileAttributes.Normal); } catch { }
        Directory.Delete(full, recursive: false);
    }

    public static long CopyDirectoryFiltered(string srcDir, string destDir, Func<string, bool> allow, int maxDepth = 24, int depth = 0)
    {
        if (depth > maxDepth) return 0;
        long bytes = 0;
        Directory.CreateDirectory(destDir);
        foreach (var entry in Directory.EnumerateFileSystemEntries(srcDir))
        {
            if (!allow(entry)) continue;
            var name = Path.GetFileName(entry);
            var target = Path.Combine(destDir, name);
            if (IsReparsePoint(entry))
            {
                // Dereference valid directory junctions safely with depth cap; skip broken ones.
                var realTarget = TryGetLinkTarget(entry);
                if (!string.IsNullOrEmpty(realTarget) && Directory.Exists(realTarget))
                    bytes += CopyDirectoryFiltered(realTarget, target, allow, maxDepth, depth + 1);
            }
            else if (Directory.Exists(entry))
            {
                bytes += CopyDirectoryFiltered(entry, target, allow, maxDepth, depth + 1);
            }
            else
            {
                File.Copy(entry, target, overwrite: true);
                bytes += new FileInfo(target).Length;
            }
        }
        return bytes;
    }

    public static long GetDirectorySizeSafely(string dir, int maxDepth, int depth = 0)
    {
        if (depth > maxDepth || !Directory.Exists(dir) || IsReparsePoint(dir)) return 0;
        long total = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir))
                try { total += new FileInfo(f).Length; } catch { }
            foreach (var d in Directory.EnumerateDirectories(dir))
                total += GetDirectorySizeSafely(d, maxDepth, depth + 1);
        }
        catch { }
        return total;
    }
}
