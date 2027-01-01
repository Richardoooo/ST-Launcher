using System.Text.Json;

namespace STLauncher.Core;

public sealed class ConfigStore
{
    public static readonly HashSet<string> IgnoredProfileDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "ST-Launcher",
        "Workspace",
        "_archived",
        "_inspect",
        "_logs",
        "_verify",
        "node_modules",
        ".git",
        "runtime",
        "data",
        "src",
        "public",
        "sandbox-st",
    };

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public string AppBaseDir { get; }
    public string DataDir => Path.Combine(AppBaseDir, "data");
    public string ConfigFile => Path.Combine(DataDir, "config.json");

    public ConfigStore(string? appBaseDir = null)
    {
        AppBaseDir = Path.GetFullPath(appBaseDir ?? AppContext.BaseDirectory);
    }

    public LauncherConfig Load()
    {
        Directory.CreateDirectory(DataDir);
        if (!File.Exists(ConfigFile))
        {
            var initial = CreateDefault();
            Save(initial);
            return initial;
        }
        try
        {
            var text = File.ReadAllText(ConfigFile);
            var cfg = JsonSerializer.Deserialize<LauncherConfig>(text, JsonOpts);
            return cfg ?? CreateDefault();
        }
        catch
        {
            return CreateDefault();
        }
    }

    public void Save(LauncherConfig cfg)
    {
        Directory.CreateDirectory(DataDir);
        var json = JsonSerializer.Serialize(cfg, JsonOpts);
        File.WriteAllText(ConfigFile, json);
    }

    public string ResolvePath(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured)) return string.Empty;
        return Path.IsPathRooted(configured)
            ? Path.GetFullPath(configured)
            : Path.GetFullPath(Path.Combine(AppBaseDir, configured));
    }

    public (string StDir, string ProfilesDir, string ArchiveDir) GetResolvedPaths(LauncherConfig cfg)
    {
        var stDir = ResolvePath(cfg.StDir);
        var profilesDir = ResolvePath(cfg.ProfilesDir);
        if (string.IsNullOrWhiteSpace(profilesDir))
            profilesDir = Path.Combine(AppBaseDir, "profiles");
        var archiveDir = Path.Combine(profilesDir, "_archived");
        return (stDir, profilesDir, archiveDir);
    }

    public static bool IsValidStDir(string? dirPath)
    {
        if (string.IsNullOrWhiteSpace(dirPath)) return false;
        return File.Exists(Path.Combine(dirPath, "server.js"))
               && File.Exists(Path.Combine(dirPath, "package.json"))
               && Directory.Exists(Path.Combine(dirPath, "public"));
    }

    public StRuntimeInfo GetStRuntimeInfo(LauncherConfig cfg)
    {
        var (stDir, profilesDir, _) = GetResolvedPaths(cfg);
        var valid = IsValidStDir(stDir);
        string? version = null;
        ParsedStConfig? parsed = null;
        if (valid)
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(stDir, "package.json")));
                if (doc.RootElement.TryGetProperty("version", out var v))
                    version = v.GetString();
            }
            catch { }
            parsed = EnsureOrParseConfig(stDir);
        }

        return new StRuntimeInfo
        {
            StDir = stDir.Replace('\\', '/'),
            ConfiguredStDir = cfg.StDir,
            StMode = cfg.StMode,
            Valid = valid,
            Version = version,
            MainPort = parsed?.Port ?? 8000,
            MainDataRoot = parsed?.DataRoot.Replace('\\', '/'),
            ProfilesDir = profilesDir.Replace('\\', '/'),
            ConfiguredProfilesDir = cfg.ProfilesDir,
            HasNodeModules = valid && Directory.Exists(Path.Combine(stDir, "node_modules")),
        };
    }

    /// <summary>
    /// 导入 SillyTavern 本体：支持「引用路径」（优先存相对路径）与「复制导入」（便携放入 runtime/SillyTavern）。
    /// </summary>
    public (StRuntimeInfo Runtime, long CopiedBytes) ImportSillyTavern(
        string sourcePath,
        string mode,
        bool useRelativePath = true,
        bool excludeBackups = true,
        bool setPortableProfilesDir = false)
    {
        var absSource = Path.GetFullPath(sourcePath.Trim());
        if (!IsValidStDir(absSource))
            throw new InvalidOperationException("所选目录不是有效的 SillyTavern 本体（缺少 server.js、package.json 或 public/）。");

        var nextStDir = absSource;
        long copiedBytes = 0;

        if (mode == "copy")
        {
            var dest = Path.Combine(AppBaseDir, "runtime", "SillyTavern");
            if (!PathsEqual(dest, absSource))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                if (Directory.Exists(dest))
                    Directory.Delete(dest, recursive: true);

                copiedBytes = CopyDirectoryFiltered(absSource, dest, srcItem =>
                {
                    var rel = Path.GetRelativePath(absSource, srcItem).Replace('\\', '/');
                    if (rel.StartsWith(".git/") || rel == ".git") return false;
                    if (excludeBackups && rel.Contains("/backups/", StringComparison.OrdinalIgnoreCase)) return false;
                    return true;
                });

                var cfgPath = Path.Combine(dest, "config.yaml");
                if (File.Exists(cfgPath))
                {
                    var patched = YamlConfigHelper.Patch(File.ReadAllText(cfgPath), dataRoot: "./data");
                    File.WriteAllText(cfgPath, patched);
                }
            }
            nextStDir = dest;
        }

        var cfg = Load();
        cfg.StDir = useRelativePath ? ToPreferredPath(nextStDir) : nextStDir.Replace('\\', '/');
        cfg.StMode = mode;
        if (setPortableProfilesDir)
        {
            Directory.CreateDirectory(Path.Combine(AppBaseDir, "profiles"));
            cfg.ProfilesDir = "./profiles";
        }
        Save(cfg);
        return (GetStRuntimeInfo(cfg), copiedBytes);
    }

    public static bool IsPathInside(string parentDir, string targetPath)
    {
        var rel = Path.GetRelativePath(Path.GetFullPath(parentDir), Path.GetFullPath(targetPath));
        return rel == "." || (!rel.StartsWith("..") && !Path.IsPathRooted(rel));
    }

    public static string SanitizeId(string? name)
    {
        var raw = (name ?? string.Empty).Trim();
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var cleaned = new string(raw.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).TrimEnd('.');
        return cleaned;
    }

    public static ParsedStConfig? EnsureOrParseConfig(string stDir)
    {
        var cfgPath = Path.Combine(stDir, "config.yaml");
        var parsed = YamlConfigHelper.Parse(cfgPath);
        if (parsed is not null) return parsed;
        // 新克隆的 SillyTavern 默认没有 config.yaml，只有 default/config.yaml
        var defPath = Path.Combine(stDir, "default", "config.yaml");
        return YamlConfigHelper.Parse(defPath);
    }

    private LauncherConfig CreateDefault()
    {
        // 自动探测仅在本地隔离工作区优先（不硬编码绑定用户旧实例）
        var stDir = string.Empty;
        var profilesDir = "./profiles";
        var candidates = new[]
        {
            Path.Combine(AppBaseDir, "runtime", "SillyTavern"),
            Path.Combine(AppBaseDir, "sandbox-st"),
            Path.GetFullPath(Path.Combine(AppBaseDir, "..", "sandbox-st")),
        };
        foreach (var c in candidates)
        {
            if (IsValidStDir(c))
            {
                stDir = ToPreferredPath(c);
                break;
            }
        }
        var sandboxProfiles = Path.GetFullPath(Path.Combine(AppBaseDir, "..", "sandbox-profiles"));
        if (Directory.Exists(sandboxProfiles))
            profilesDir = ToPreferredPath(sandboxProfiles);

        return new LauncherConfig
        {
            StDir = stDir,
            StMode = "reference",
            ProfilesDir = profilesDir,
        };
    }

    private string ToPreferredPath(string targetAbs)
    {
        try
        {
            var rel = Path.GetRelativePath(AppBaseDir, targetAbs).Replace('\\', '/');
            if (!Path.IsPathRooted(rel) && !rel.StartsWith("../../../"))
                return rel;
        }
        catch { }
        return targetAbs.Replace('\\', '/');
    }

    private static bool PathsEqual(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    internal static long CopyDirectoryFiltered(string srcDir, string destDir, Func<string, bool> allow)
    {
        long bytes = 0;
        Directory.CreateDirectory(destDir);
        foreach (var entry in Directory.EnumerateFileSystemEntries(srcDir))
        {
            if (!allow(entry)) continue;
            var name = Path.GetFileName(entry);
            var target = Path.Combine(destDir, name);
            if (Directory.Exists(entry))
            {
                bytes += CopyDirectoryFiltered(entry, target, allow);
            }
            else
            {
                File.Copy(entry, target, overwrite: true);
                bytes += new FileInfo(target).Length;
            }
        }
        return bytes;
    }
}
