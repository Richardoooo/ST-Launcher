using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace STLauncher.Core;

public static partial class StScanner
{
    public static readonly Regex OaiApiKeyPattern = OaiApiRegex();

    public static List<ProfileInfo> ScanAllProfiles(ConfigStore store, LauncherConfig cfg)
    {
        var (stDir, profilesDir, _) = store.GetResolvedPaths(cfg);
        var list = new List<ProfileInfo>();

        // 1. 主实例 main
        if (ConfigStore.IsValidStDir(stDir))
        {
            var mainCfgPath = Path.Combine(stDir, "config.yaml");
            var parsed = ConfigStore.EnsureOrParseConfig(stDir) ?? new ParsedStConfig
            {
                DataRoot = Path.Combine(stDir, "data"),
                Port = 8000,
            };
            var userDir = Path.Combine(parsed.DataRoot, "default-user");
            var meta = cfg.ProfileMeta.GetValueOrDefault("main") ?? new ProfileMeta();
            list.Add(new ProfileInfo
            {
                Id = "main",
                DisplayName = string.IsNullOrWhiteSpace(meta.DisplayName) ? "Main (主实例)" : meta.DisplayName,
                Note = string.IsNullOrWhiteSpace(meta.Note) ? "SillyTavern 主目录默认实例" : meta.Note,
                Color = string.IsNullOrWhiteSpace(meta.Color) ? "#10b981" : meta.Color,
                IsMain = true,
                ProfileDir = stDir,
                ConfigPath = mainCfgPath,
                DataRoot = parsed.DataRoot,
                UserDir = userDir,
                Port = parsed.Port,
                Listen = parsed.Listen,
                ExtensionsEnabled = parsed.ExtensionsEnabled,
                DisableCsrfProtection = parsed.DisableCsrfProtection,
                Counts = GetQuickCounts(userDir),
            });
        }

        // 2. 子 Profile
        if (Directory.Exists(profilesDir))
        {
            foreach (var dir in Directory.EnumerateDirectories(profilesDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(dir);
                if (name.StartsWith('.') || ConfigStore.IgnoredProfileDirs.Contains(name)) continue;
                var cfgPath = Path.Combine(dir, "config.yaml");
                var parsed = YamlConfigHelper.Parse(cfgPath);
                if (parsed is null) continue;
                var userDir = Path.Combine(parsed.DataRoot, "default-user");
                var meta = cfg.ProfileMeta.GetValueOrDefault(name) ?? new ProfileMeta();
                list.Add(new ProfileInfo
                {
                    Id = name,
                    DisplayName = string.IsNullOrWhiteSpace(meta.DisplayName) ? name : meta.DisplayName,
                    Note = meta.Note,
                    Color = string.IsNullOrWhiteSpace(meta.Color) ? "#38bdf8" : meta.Color,
                    IsMain = false,
                    ProfileDir = dir,
                    ConfigPath = cfgPath,
                    DataRoot = parsed.DataRoot,
                    UserDir = userDir,
                    Port = parsed.Port,
                    Listen = parsed.Listen,
                    ExtensionsEnabled = parsed.ExtensionsEnabled,
                    DisableCsrfProtection = parsed.DisableCsrfProtection,
                    Counts = GetQuickCounts(userDir),
                });
            }
        }

        return list;
    }

    public static ProfileInfo? FindProfile(ConfigStore store, LauncherConfig cfg, string id) =>
        ScanAllProfiles(store, cfg).FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    public static ProfileAssets ScanProfileAssets(ConfigStore store, LauncherConfig cfg, string profileId)
    {
        var profile = FindProfile(store, cfg, profileId)
            ?? throw new InvalidOperationException($"未找到 Profile: {profileId}");
        var (stDir, _, _) = store.GetResolvedPaths(cfg);
        var userDir = profile.UserDir;
        var settings = ReadJsonObject(Path.Combine(userDir, "settings.json"));
        var disabledSet = ReadDisabledExtensions(settings);

        var extensions = ScanExtensions(stDir, userDir, disabledSet);

        // 角色卡
        var charDir = Path.Combine(userDir, "characters");
        var characters = new List<CharacterAsset>();
        if (Directory.Exists(charDir))
        {
            var subDirs = Directory.EnumerateDirectories(charDir).Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var f in Directory.EnumerateFiles(charDir))
            {
                var ext = Path.GetExtension(f).ToLowerInvariant();
                if (ext is not (".png" or ".json" or ".webp")) continue;
                var fileName = Path.GetFileName(f);
                var baseName = Path.GetFileNameWithoutExtension(fileName);
                characters.Add(new CharacterAsset
                {
                    FileName = fileName,
                    Name = baseName,
                    FullPath = f,
                    Size = new FileInfo(f).Length,
                    HasAssetsDir = subDirs.Contains(baseName),
                    IsImage = ext is ".png" or ".webp",
                });
            }
            characters.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        }

        // 世界书
        var worlds = new List<WorldAsset>();
        var worldDir = Path.Combine(userDir, "worlds");
        if (Directory.Exists(worldDir))
        {
            foreach (var f in Directory.EnumerateFiles(worldDir, "*.json"))
            {
                var entryCount = 0;
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(f));
                    if (doc.RootElement.TryGetProperty("entries", out var ent) && ent.ValueKind == JsonValueKind.Object)
                        entryCount = ent.EnumerateObject().Count();
                }
                catch { }
                worlds.Add(new WorldAsset
                {
                    FileName = Path.GetFileName(f),
                    Name = Path.GetFileNameWithoutExtension(f),
                    Size = new FileInfo(f).Length,
                    EntryCount = entryCount,
                });
            }
            worlds.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        }

        var presets = ScanJsonDir(Path.Combine(userDir, "OpenAI Settings"));
        var quickReplies = ScanJsonDir(Path.Combine(userDir, "QuickReplies"));
        var themes = ScanJsonDir(Path.Combine(userDir, "themes"));
        var personas = ScanPersonas(userDir, settings);
        var api = ScanApiSummary(userDir, settings);

        var extSettings = settings?["extension_settings"] as JsonObject;
        var regexArr = extSettings?["regex"] as JsonArray;

        return new ProfileAssets
        {
            Profile = profile,
            Extensions = extensions,
            Characters = characters,
            Worlds = worlds,
            Presets = presets,
            QuickReplies = quickReplies,
            Themes = themes,
            Personas = personas,
            Api = api,
            RegexCount = regexArr?.Count ?? 0,
            HasTavernHelperSettings = extSettings?["tavern_helper"] is not null,
            HasGeneralSettings = settings?["power_user"] is not null || settings?["world_info_settings"] is not null,
            ExtensionConfigKeys = ScanExtensionConfigKeys(settings),
        };
    }

    public static List<ExtensionConfigKeySummary> ScanExtensionConfigKeys(JsonObject? settings)
    {
        var list = new List<ExtensionConfigKeySummary>();
        if (settings?["extension_settings"] is not JsonObject extSettings) return list;

        foreach (var kv in extSettings)
        {
            if (kv.Key.Equals("disabledExtensions", StringComparison.OrdinalIgnoreCase)
                || kv.Key.Equals("connectionManager", StringComparison.OrdinalIgnoreCase))
                continue;
            if (kv.Value is null) continue;
            int sizeBytes = 0;
            try { sizeBytes = System.Text.Encoding.UTF8.GetByteCount(kv.Value.ToJsonString()); } catch { }
            list.Add(new ExtensionConfigKeySummary
            {
                Key = kv.Key,
                SizeBytes = sizeBytes,
                DisplayHint = GetExtensionConfigHint(kv.Key),
            });
        }
        return list.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string GetExtensionConfigHint(string key) => key.ToLowerInvariant() switch
    {
        "tavern_helper" => "酒馆助手配置",
        "regex" => "正则脚本",
        "st_memory_table" or "shujuku" => "数据库插件配置",
        "quickreply" or "quick_replies" => "快速回复设置",
        "prompt_template" or "st_prompt_template" => "提示词模板配置",
        "mvu_settings" or "mvu" => "变量系统配置",
        "vectors" => "向量检索配置",
        "memory" => "记忆总结配置",
        "tts" => "语音合成配置",
        "sd" => "绘图插件配置",
        "translate" => "翻译插件配置",
        "variables" => "全局变量",
        _ => string.Empty,
    };

    public static List<ExtensionAsset> ScanExtensions(string stDir, string userDir, HashSet<string> disabledSet)
    {
        var result = new List<ExtensionAsset>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void ReadDir(string baseDir, string scope)
        {
            if (!Directory.Exists(baseDir)) return;
            foreach (var dir in Directory.EnumerateDirectories(baseDir))
            {
                var id = Path.GetFileName(dir);
                if (id.StartsWith('.')) continue;
                var key = $"{scope}:{id}";
                if (!seen.Add(key)) continue;

                var isJunction = SafeDirectoryHelper.IsReparsePoint(dir);
                var linkTarget = isJunction ? SafeDirectoryHelper.TryGetLinkTarget(dir) : null;
                var manifest = ReadJsonObject(Path.Combine(dir, "manifest.json"));
                var disableKey = $"third-party/{id}";
                result.Add(new ExtensionAsset
                {
                    Id = id,
                    Scope = scope,
                    DisableKey = disableKey,
                    DisplayName = manifest?["display_name"]?.GetValue<string>() ?? id,
                    Version = manifest?["version"]?.GetValue<string>() ?? string.Empty,
                    Author = manifest?["author"]?.GetValue<string>() ?? string.Empty,
                    Enabled = !disabledSet.Contains(disableKey),
                    FullPath = Path.GetFullPath(dir),
                    IsJunction = isJunction,
                    LinkTarget = linkTarget,
                });
            }
        }

        ReadDir(Path.Combine(stDir, "public", "scripts", "extensions", "third-party"), "global");
        ReadDir(Path.Combine(userDir, "extensions"), "user");

        // SillyTavern deduplicates global vs local extensions by folder name in favor of local ([独立]),
        // and both share the exact same disableKey: "third-party/<id>".
        var userIds = result.Where(e => e.Scope == "user").Select(e => e.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var globalById = result.Where(e => e.Scope == "global").GroupBy(e => e.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        foreach (var ext in result)
        {
            if (ext.Scope == "global" && userIds.Contains(ext.Id))
            {
                ext.IsOverridden = true;
            }
            else if (ext.Scope == "user" && globalById.TryGetValue(ext.Id, out var gExt))
            {
                ext.ShadowsGlobal = true;
                ext.GlobalVersion = gExt.Version;
            }
        }

        result.Sort((a, b) => a.Scope != b.Scope
            ? string.Compare(a.Scope, b.Scope, StringComparison.Ordinal)
            : string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase));
        return result;
    }

    internal static HashSet<string> ReadDisabledExtensions(JsonObject? settings)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (settings?["extension_settings"] is JsonObject es && es["disabledExtensions"] is JsonArray arr)
        {
            foreach (var item in arr)
            {
                var s = item?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(s)) set.Add(s);
            }
        }
        return set;
    }

    internal static JsonObject? ReadJsonObject(string filePath)
    {
        if (!File.Exists(filePath)) return null;
        try
        {
            return JsonNode.Parse(File.ReadAllText(filePath)) as JsonObject;
        }
        catch
        {
            return null;
        }
    }

    private static ProfileCounts GetQuickCounts(string userDir)
    {
        var secrets = ReadJsonObject(Path.Combine(userDir, "secrets.json"));
        var settings = ReadJsonObject(Path.Combine(userDir, "settings.json"));
        var secretCount = 0;
        if (secrets is not null)
        {
            foreach (var kv in secrets)
            {
                if (kv.Value is JsonArray arr) secretCount += arr.Count;
                else if (kv.Value is not null) secretCount++;
            }
        }

        var avatarDir = Path.Combine(userDir, "User Avatars");
        var avatarCount = Directory.Exists(avatarDir)
            ? Directory.EnumerateFiles(avatarDir).Count(f => IsImageExt(Path.GetExtension(f)))
            : 0;
        var personaMapCount = (settings?["power_user"]?["personas"] as JsonObject)?.Count ?? 0;

        return new ProfileCounts
        {
            Characters = CountFiles(Path.Combine(userDir, "characters"), ".png", ".json", ".webp"),
            Worlds = CountFiles(Path.Combine(userDir, "worlds"), ".json"),
            Presets = CountFiles(Path.Combine(userDir, "OpenAI Settings"), ".json"),
            UserExtensions = Directory.Exists(Path.Combine(userDir, "extensions"))
                ? Directory.EnumerateDirectories(Path.Combine(userDir, "extensions")).Count(d => !Path.GetFileName(d).StartsWith('.'))
                : 0,
            Personas = Math.Max(avatarCount, personaMapCount),
            ApiKeys = secretCount,
        };
    }

    private static int CountFiles(string dir, params string[] exts)
    {
        if (!Directory.Exists(dir)) return 0;
        return Directory.EnumerateFiles(dir).Count(f => exts.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase));
    }

    private static bool IsImageExt(string ext) =>
        ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
        || ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
        || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
        || ext.Equals(".webp", StringComparison.OrdinalIgnoreCase)
        || ext.Equals(".gif", StringComparison.OrdinalIgnoreCase);

    private static List<JsonAsset> ScanJsonDir(string dirPath)
    {
        if (!Directory.Exists(dirPath)) return [];
        return Directory.EnumerateFiles(dirPath, "*.json")
            .Select(f => new JsonAsset
            {
                FileName = Path.GetFileName(f),
                Name = Path.GetFileNameWithoutExtension(f),
                Size = new FileInfo(f).Length,
            })
            .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static List<PersonaAsset> ScanPersonas(string userDir, JsonObject? settings)
    {
        var avatarDir = Path.Combine(userDir, "User Avatars");
        var avatarFiles = Directory.Exists(avatarDir)
            ? Directory.EnumerateFiles(avatarDir)
                .Where(f => IsImageExt(Path.GetExtension(f)))
                .Select(f => Path.GetFileName(f)!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var pu = settings?["power_user"] as JsonObject;
        var namesObj = pu?["personas"] as JsonObject;
        var descsObj = pu?["persona_descriptions"] as JsonObject;
        var defaultPersona = pu?["default_persona"]?.GetValue<string>() ?? settings?["user_avatar"]?.GetValue<string>();

        var allFiles = new HashSet<string>(avatarFiles, StringComparer.OrdinalIgnoreCase);
        if (namesObj is not null) foreach (var kv in namesObj) allFiles.Add(kv.Key);
        if (descsObj is not null) foreach (var kv in descsObj) allFiles.Add(kv.Key);

        var list = new List<PersonaAsset>();
        foreach (var file in allFiles)
        {
            var title = string.Empty;
            var descLen = 0;
            if (descsObj?[file] is JsonObject dobj)
            {
                title = dobj["title"]?.GetValue<string>() ?? string.Empty;
                descLen = (dobj["description"]?.GetValue<string>() ?? string.Empty).Length;
            }
            else if (descsObj?[file] is JsonValue dval && dval.TryGetValue<string>(out var ds))
            {
                descLen = ds.Length;
            }
            list.Add(new PersonaAsset
            {
                FileName = file,
                Name = namesObj?[file]?.GetValue<string>() ?? Path.GetFileNameWithoutExtension(file),
                Title = title,
                FullAvatarPath = Path.Combine(avatarDir, file),
                DescLength = descLen,
                HasAvatarFile = avatarFiles.Contains(file),
                IsDefault = string.Equals(defaultPersona, file, StringComparison.OrdinalIgnoreCase),
            });
        }
        return list.OrderByDescending(x => x.IsDefault).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static ApiSummary ScanApiSummary(string userDir, JsonObject? settings)
    {
        var secretsPath = Path.Combine(userDir, "secrets.json");
        var secrets = ReadJsonObject(secretsPath);
        var providers = new List<ApiProviderSummary>();
        var total = 0;

        if (secrets is not null)
        {
            foreach (var kv in secrets)
            {
                var labels = new List<string>();
                if (kv.Value is JsonArray arr)
                {
                    foreach (var item in arr)
                    {
                        if (item is JsonObject io)
                            labels.Add(io["label"]?.GetValue<string>() ?? io["id"]?.GetValue<string>() ?? "key");
                        else
                            labels.Add("key");
                    }
                }
                else if (kv.Value is not null)
                {
                    labels.Add("default");
                }
                total += labels.Count;
                providers.Add(new ApiProviderSummary { Provider = kv.Key, Count = labels.Count, Labels = labels });
            }
        }

        var oai = settings?["oai_settings"] as JsonObject;
        var cmProfiles = new List<ConnectionProfileSummary>();
        if (settings?["extension_settings"]?["connectionManager"]?["profiles"] is JsonArray cmArr)
        {
            foreach (var node in cmArr)
            {
                if (node is not JsonObject c) continue;
                cmProfiles.Add(new ConnectionProfileSummary
                {
                    Id = c["id"]?.GetValue<string>() ?? string.Empty,
                    Name = c["name"]?.GetValue<string>() ?? string.Empty,
                    Api = c["api"]?.GetValue<string>() ?? string.Empty,
                    Mode = c["mode"]?.GetValue<string>() ?? string.Empty,
                    Model = c["model"]?.GetValue<string>() ?? string.Empty,
                    ApiUrl = c["api-url"]?.GetValue<string>() ?? string.Empty,
                });
            }
        }

        return new ApiSummary
        {
            HasSecretsFile = File.Exists(secretsPath),
            SecretsMtimeUtc = File.Exists(secretsPath) ? File.GetLastWriteTimeUtc(secretsPath) : null,
            TotalKeys = total,
            Providers = providers,
            MainApi = settings?["main_api"]?.GetValue<string>() ?? string.Empty,
            ChatCompletionSource = oai?["chat_completion_source"]?.GetValue<string>() ?? string.Empty,
            CustomUrl = oai?["custom_url"]?.GetValue<string>() ?? string.Empty,
            CustomModel = oai?["custom_model"]?.GetValue<string>() ?? string.Empty,
            ConnectionProfiles = cmProfiles,
        };
    }

    [GeneratedRegex(@"api|url|model|source|proxy|key|secret|custom", RegexOptions.IgnoreCase)]
    private static partial Regex OaiApiRegex();
}
