using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace STLauncher.Core;

public sealed class AssetSyncService
{
    private readonly ConfigStore _store;
    private static readonly JsonSerializerOptions WriteOpts = new() { WriteIndented = true };

    public AssetSyncService(ConfigStore store)
    {
        _store = store;
    }

    // ==================== 1. 新建 Profile ====================

    public CreateProfileResult CreateProfile(CreateProfileRequest req)
    {
        var cfg = _store.Load();
        var (stDir, profilesDir, _) = _store.GetResolvedPaths(cfg);
        var id = ConfigStore.SanitizeId(req.Name);
        if (string.IsNullOrWhiteSpace(id) || id.Equals("main", StringComparison.OrdinalIgnoreCase) || ConfigStore.IgnoredProfileDirs.Contains(id))
            throw new InvalidOperationException($"无效或保留的 Profile 名称: \"{req.Name}\"");

        var profileDir = Path.Combine(profilesDir, id);
        if (!ConfigStore.IsPathInside(profilesDir, profileDir))
            throw new InvalidOperationException("Profile 路径非法。");
        if (File.Exists(Path.Combine(profileDir, "config.yaml")))
            throw new InvalidOperationException($"Profile \"{id}\" 已存在。");

        var existing = StScanner.ScanAllProfiles(_store, cfg);
        int port;
        if (req.Port.HasValue && req.Port.Value > 0)
        {
            var chk = ProcessManager.CheckPort(existing, req.Port.Value);
            if (!chk.Available) throw new InvalidOperationException(chk.Reason);
            port = req.Port.Value;
        }
        else
        {
            port = ProcessManager.FindNextAvailablePort(existing, cfg.PortRangeStart, cfg.PortRangeEnd);
        }

        var source = StScanner.FindProfile(_store, cfg, req.SourceId)
            ?? throw new InvalidOperationException($"未找到来源 Profile: {req.SourceId}");
        var presetSource = StScanner.FindProfile(_store, cfg, req.PresetSourceId) ?? source;

        var dataRoot = Path.Combine(profileDir, "data");
        var userDir = Path.Combine(dataRoot, "default-user");
        Directory.CreateDirectory(Path.Combine(userDir, "extensions"));

        // 生成 config.yaml
        var templateCfgPath = File.Exists(Path.Combine(stDir, "config.yaml"))
            ? Path.Combine(stDir, "config.yaml")
            : (File.Exists(Path.Combine(stDir, "default", "config.yaml"))
                ? Path.Combine(stDir, "default", "config.yaml")
                : source.ConfigPath);
        var templateText = File.Exists(templateCfgPath)
            ? File.ReadAllText(templateCfgPath)
            : "dataRoot: ./data\nport: 8000\nlisten: false\n";
        var cfgPath = Path.Combine(profileDir, "config.yaml");
        File.WriteAllText(cfgPath, YamlConfigHelper.Patch(templateText, dataRoot.Replace('\\', '/'), port, false, true));

        // 顺手生成双击启动 .bat（无 BOM UTF-8，避免 cmd 报错）
        var displayName = req.Name.Trim();
        File.WriteAllText(Path.Combine(profileDir, $"启动{id}档.bat"), BuildLaunchBat(displayName, port, stDir, cfgPath, false), new UTF8Encoding(false));

        var srcSettings = StScanner.ReadJsonObject(Path.Combine(source.UserDir, "settings.json")) ?? new JsonObject();
        var srcSecrets = StScanner.ReadJsonObject(Path.Combine(source.UserDir, "secrets.json")) ?? new JsonObject();

        var newSettings = new JsonObject
        {
            ["firstRun"] = false,
            ["extension_settings"] = new JsonObject { ["disabledExtensions"] = new JsonArray() },
        };

        var result = new CreateProfileResult();

        ApplyGeneralSettings(srcSettings, newSettings, req.SyncGeneralSettings, req.SyncRegex, req.SyncTavernHelperSettings);

        if (req.SyncApi)
        {
            var mode = req.ApiMode == "overwrite" ? "overwrite" : "merge";
            ApplyApiSettings(srcSettings, newSettings, req.SyncConnectionManager, mode);
            if (File.Exists(Path.Combine(source.UserDir, "secrets.json")))
            {
                var (merged, added) = MergeSecrets(srcSecrets, new JsonObject(), mode);
                WriteJson(Path.Combine(userDir, "secrets.json"), merged);
                result.ApiKeysAdded = added;
            }
        }

        // 拓展开关（默认勾选 JS-Slash-Runner + ST-Prompt-Template）
        var availExts = StScanner.ScanExtensions(stDir, source.UserDir, new HashSet<string>());
        var chosenExtIds = (req.Extensions ?? cfg.DefaultExtensions).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var disabled = new JsonArray();
        foreach (var ext in availExts)
        {
            if (ext.Scope == "global")
            {
                if (chosenExtIds.Contains(ext.Id)) result.EnabledExtensionsCount++;
                else disabled.Add(ext.DisableKey);
            }
            else if (ext.Scope == "user" && chosenExtIds.Contains(ext.Id))
            {
                var srcExt = Path.Combine(source.UserDir, "extensions", ext.Id);
                if (Directory.Exists(srcExt))
                {
                    ConfigStore.CopyDirectoryFiltered(srcExt, Path.Combine(userDir, "extensions", ext.Id), _ => true);
                    result.EnabledExtensionsCount++;
                }
            }
        }
        newSettings["extension_settings"]!["disabledExtensions"] = disabled;

        result.PresetsCopied = CopySelectedFiles(Path.Combine(presetSource.UserDir, "OpenAI Settings"), Path.Combine(userDir, "OpenAI Settings"), req.Presets);
        CopySelectedFiles(Path.Combine(presetSource.UserDir, "QuickReplies"), Path.Combine(userDir, "QuickReplies"), req.QuickReplies);
        CopySelectedFiles(Path.Combine(source.UserDir, "themes"), Path.Combine(userDir, "themes"), req.Themes);
        result.WorldsCopied = CopySelectedFiles(Path.Combine(source.UserDir, "worlds"), Path.Combine(userDir, "worlds"), req.Worlds);
        result.PersonasCopied = ApplyPersonas(source.UserDir, userDir, srcSettings, newSettings, req.Personas, setDefault: true);
        result.CharactersCopied = CopySelectedCharacters(Path.Combine(source.UserDir, "characters"), Path.Combine(userDir, "characters"), req.Characters);

        WriteJson(Path.Combine(userDir, "settings.json"), newSettings);

        cfg.ProfileMeta[id] = new ProfileMeta { DisplayName = displayName, Note = req.Note, Color = string.IsNullOrWhiteSpace(req.Color) ? "#38bdf8" : req.Color };
        _store.Save(cfg);

        result.Profile = StScanner.FindProfile(_store, cfg, id)!;
        return result;
    }

    // ==================== 2. 克隆 / 编辑 / 删除 / 归档 ====================

    public ProfileInfo CloneProfile(string sourceId, string newName, int? port = null, bool includeChats = true)
    {
        var cfg = _store.Load();
        var (stDir, profilesDir, _) = _store.GetResolvedPaths(cfg);
        var src = StScanner.FindProfile(_store, cfg, sourceId)
            ?? throw new InvalidOperationException($"未找到源 Profile: {sourceId}");
        var id = ConfigStore.SanitizeId(newName);
        if (string.IsNullOrWhiteSpace(id) || id.Equals("main", StringComparison.OrdinalIgnoreCase) || ConfigStore.IgnoredProfileDirs.Contains(id))
            throw new InvalidOperationException($"无效或保留的名称: \"{newName}\"");

        var destDir = Path.Combine(profilesDir, id);
        if (Directory.Exists(destDir)) throw new InvalidOperationException($"Profile \"{id}\" 已存在。");

        var existing = StScanner.ScanAllProfiles(_store, cfg);
        var finalPort = port.HasValue && port.Value > 0
            ? port.Value
            : ProcessManager.FindNextAvailablePort(existing, cfg.PortRangeStart, cfg.PortRangeEnd);
        var chk = ProcessManager.CheckPort(existing, finalPort);
        if (!chk.Available) throw new InvalidOperationException(chk.Reason);

        var destDataRoot = Path.Combine(destDir, "data");
        if (Directory.Exists(src.DataRoot))
        {
            ConfigStore.CopyDirectoryFiltered(src.DataRoot, destDataRoot, path =>
            {
                var rel = Path.GetRelativePath(src.DataRoot, path).Replace('\\', '/');
                if (rel.Contains("/backups", StringComparison.OrdinalIgnoreCase)) return false;
                if (rel.Contains("_launcher_backups", StringComparison.OrdinalIgnoreCase)) return false;
                if (rel.Contains("_cache", StringComparison.OrdinalIgnoreCase)) return false;
                if (!includeChats && (rel.Contains("/chats", StringComparison.OrdinalIgnoreCase) || rel.Contains("/group chats", StringComparison.OrdinalIgnoreCase)))
                    return false;
                return true;
            });
        }
        else
        {
            Directory.CreateDirectory(Path.Combine(destDataRoot, "default-user"));
        }

        var cfgTemplate = File.Exists(src.ConfigPath)
            ? File.ReadAllText(src.ConfigPath)
            : (File.Exists(Path.Combine(stDir, "default", "config.yaml"))
                ? File.ReadAllText(Path.Combine(stDir, "default", "config.yaml"))
                : "dataRoot: ./data\nport: 8000\nlisten: false\n");
        var destCfgPath = Path.Combine(destDir, "config.yaml");
        File.WriteAllText(destCfgPath, YamlConfigHelper.Patch(cfgTemplate, destDataRoot.Replace('\\', '/'), finalPort, false));
        File.WriteAllText(Path.Combine(destDir, $"启动{id}档.bat"), BuildLaunchBat(newName, finalPort, stDir, destCfgPath, false), new UTF8Encoding(false));

        cfg.ProfileMeta[id] = new ProfileMeta { DisplayName = newName.Trim(), Note = $"克隆自 {src.DisplayName}", Color = "#a78bfa" };
        _store.Save(cfg);
        return StScanner.FindProfile(_store, cfg, id)!;
    }

    public ProfileInfo UpdateProfile(string id, string? displayName = null, int? port = null, string? note = null, string? color = null, IEnumerable<string>? disabledExtensions = null)
    {
        var cfg = _store.Load();
        var (stDir, _, _) = _store.GetResolvedPaths(cfg);
        var profile = StScanner.FindProfile(_store, cfg, id)
            ?? throw new InvalidOperationException($"未找到 Profile: {id}");

        if (port.HasValue && port.Value != profile.Port)
        {
            var others = StScanner.ScanAllProfiles(_store, cfg).Where(p => p.Id != profile.Id);
            var chk = ProcessManager.CheckPort(others, port.Value);
            if (!chk.Available && chk.Reason.Contains("配置"))
                throw new InvalidOperationException(chk.Reason);

            var raw = File.Exists(profile.ConfigPath)
                ? File.ReadAllText(profile.ConfigPath)
                : (File.Exists(Path.Combine(stDir, "default", "config.yaml")) ? File.ReadAllText(Path.Combine(stDir, "default", "config.yaml")) : "dataRoot: ./data\nport: 8000\n");
            if (File.Exists(profile.ConfigPath))
                BackupFiles(profile.UserDir, profile.ConfigPath, ["config.yaml"], "port-edit");
            File.WriteAllText(profile.ConfigPath, YamlConfigHelper.Patch(raw, port: port.Value));
            if (!profile.IsMain)
                File.WriteAllText(Path.Combine(profile.ProfileDir, $"启动{profile.Id}档.bat"), BuildLaunchBat(displayName ?? profile.DisplayName, port.Value, stDir, profile.ConfigPath, false), new UTF8Encoding(false));
        }

        if (disabledExtensions is not null)
        {
            BackupFiles(profile.UserDir, profile.ConfigPath, ["settings.json"], "ext-edit");
            var settingsPath = Path.Combine(profile.UserDir, "settings.json");
            var settings = StScanner.ReadJsonObject(settingsPath) ?? new JsonObject();
            var extSettings = EnsureObject(settings, "extension_settings");
            var arr = new JsonArray();
            foreach (var k in disabledExtensions.Distinct(StringComparer.OrdinalIgnoreCase)) arr.Add(k);
            extSettings["disabledExtensions"] = arr;
            WriteJson(settingsPath, settings);
        }

        if (displayName is not null || note is not null || color is not null)
        {
            var meta = cfg.ProfileMeta.GetValueOrDefault(profile.Id) ?? new ProfileMeta { DisplayName = profile.DisplayName, Color = profile.Color };
            if (displayName is not null && !string.IsNullOrWhiteSpace(displayName)) meta.DisplayName = displayName.Trim();
            if (note is not null) meta.Note = note;
            if (color is not null && !string.IsNullOrWhiteSpace(color)) meta.Color = color;
            cfg.ProfileMeta[profile.Id] = meta;
            _store.Save(cfg);
        }

        return StScanner.FindProfile(_store, cfg, profile.Id)!;
    }

    public string DeleteProfile(string id, bool permanent = false)
    {
        if (id.Equals("main", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("主实例 main 受保护，不能删除。");

        var cfg = _store.Load();
        var (_, profilesDir, archiveDir) = _store.GetResolvedPaths(cfg);
        var profile = StScanner.FindProfile(_store, cfg, id)
            ?? throw new InvalidOperationException($"未找到 Profile: {id}");
        if (!ConfigStore.IsPathInside(profilesDir, profile.ProfileDir) || profile.ProfileDir == profilesDir)
            throw new InvalidOperationException("安全校验失败：目标路径不在 profilesDir 内。");

        string resultPath = profile.ProfileDir;
        if (permanent)
        {
            Directory.Delete(profile.ProfileDir, recursive: true);
        }
        else
        {
            Directory.CreateDirectory(archiveDir);
            resultPath = Path.Combine(archiveDir, $"{profile.Id}-{DateTime.Now:yyyyMMdd-HHmmss}");
            Directory.Move(profile.ProfileDir, resultPath);
        }

        cfg.ProfileMeta.Remove(profile.Id);
        _store.Save(cfg);
        return resultPath;
    }

    public List<ArchiveItem> ListArchives()
    {
        var cfg = _store.Load();
        var (_, _, archiveDir) = _store.GetResolvedPaths(cfg);
        if (!Directory.Exists(archiveDir)) return [];
        var list = new List<ArchiveItem>();
        foreach (var dir in Directory.EnumerateDirectories(archiveDir))
        {
            var name = Path.GetFileName(dir);
            var parsed = YamlConfigHelper.Parse(Path.Combine(dir, "config.yaml"));
            var origId = name.Length > 16 && name[^16] == '-' && name[^7] == '-' ? name[..^16] : name;
            list.Add(new ArchiveItem
            {
                ArchiveName = name,
                OriginalId = origId,
                ArchivedAtUtc = Directory.GetLastWriteTimeUtc(dir),
                Port = parsed?.Port,
                SizeBytes = GetDirSize(dir, 3),
            });
        }
        return list.OrderByDescending(x => x.ArchivedAtUtc).ToList();
    }

    public ProfileInfo RestoreArchive(string archiveName, string? targetId = null, int? port = null)
    {
        var cfg = _store.Load();
        var (stDir, profilesDir, archiveDir) = _store.GetResolvedPaths(cfg);
        var safe = Path.GetFileName(archiveName);
        var srcDir = Path.Combine(archiveDir, safe);
        if (!Directory.Exists(srcDir) || !ConfigStore.IsPathInside(archiveDir, srcDir))
            throw new InvalidOperationException("归档目录不存在。");

        var fallbackId = safe.Length > 16 && safe[^16] == '-' && safe[^7] == '-' ? safe[..^16] : safe;
        var nextId = ConfigStore.SanitizeId(string.IsNullOrWhiteSpace(targetId) ? fallbackId : targetId);
        if (string.IsNullOrWhiteSpace(nextId) || nextId.Equals("main", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"无效的恢复名称: {nextId}");

        var destDir = Path.Combine(profilesDir, nextId);
        if (Directory.Exists(destDir)) throw new InvalidOperationException($"目录「{nextId}」已存在。");

        var existing = StScanner.ScanAllProfiles(_store, cfg);
        var parsed = YamlConfigHelper.Parse(Path.Combine(srcDir, "config.yaml"));
        var nextPort = port ?? parsed?.Port ?? 0;
        if (nextPort <= 0 || !ProcessManager.CheckPort(existing, nextPort).Available)
            nextPort = ProcessManager.FindNextAvailablePort(existing, cfg.PortRangeStart, cfg.PortRangeEnd);

        Directory.Move(srcDir, destDir);
        var cfgPath = Path.Combine(destDir, "config.yaml");
        if (File.Exists(cfgPath))
        {
            File.WriteAllText(cfgPath, YamlConfigHelper.Patch(File.ReadAllText(cfgPath), Path.Combine(destDir, "data").Replace('\\', '/'), nextPort));
            File.WriteAllText(Path.Combine(destDir, $"启动{nextId}档.bat"), BuildLaunchBat(nextId, nextPort, stDir, cfgPath, false), new UTF8Encoding(false));
        }

        cfg.ProfileMeta[nextId] = new ProfileMeta { DisplayName = nextId, Note = $"恢复自 {safe}", Color = "#38bdf8" };
        _store.Save(cfg);
        return StScanner.FindProfile(_store, cfg, nextId)!;
    }

    public void DeleteArchive(string archiveName)
    {
        var cfg = _store.Load();
        var (_, _, archiveDir) = _store.GetResolvedPaths(cfg);
        var safe = Path.GetFileName(archiveName);
        var target = Path.Combine(archiveDir, safe);
        if (!Directory.Exists(target) || !ConfigStore.IsPathInside(archiveDir, target) || target == archiveDir)
            throw new InvalidOperationException("归档目录不存在或路径非法。");
        Directory.Delete(target, recursive: true);
    }

    // ==================== 3. 批量分发 / 上传新文件 / 表单新增 API ====================

    public List<OperationItemResult> Broadcast(BroadcastRequest req)
    {
        var cfg = _store.Load();
        var (stDir, _, _) = _store.GetResolvedPaths(cfg);
        var src = StScanner.FindProfile(_store, cfg, req.SourceId)
            ?? throw new InvalidOperationException($"未找到源 Profile: {req.SourceId}");
        var srcSettings = StScanner.ReadJsonObject(Path.Combine(src.UserDir, "settings.json")) ?? new JsonObject();
        var srcSecrets = StScanner.ReadJsonObject(Path.Combine(src.UserDir, "secrets.json")) ?? new JsonObject();
        var batchTag = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var results = new List<OperationItemResult>();

        foreach (var tid in req.TargetIds.Where(id => !string.Equals(id, req.SourceId, StringComparison.OrdinalIgnoreCase)).Distinct())
        {
            var target = StScanner.FindProfile(_store, cfg, tid);
            if (target is null) { results.Add(new OperationItemResult { TargetId = tid, Ok = false, Message = "Profile 不存在" }); continue; }
            try
            {
                var notes = new List<string>();
                var settingsPath = Path.Combine(target.UserDir, "settings.json");
                var dstSettings = StScanner.ReadJsonObject(settingsPath) ?? new JsonObject();
                var dirty = false;

                if (req.SyncApi)
                {
                    var mode = req.ApiMode == "overwrite" ? "overwrite" : "merge";
                    if (File.Exists(Path.Combine(src.UserDir, "secrets.json")))
                    {
                        BackupFiles(target.UserDir, target.ConfigPath, ["secrets.json"], batchTag);
                        var secPath = Path.Combine(target.UserDir, "secrets.json");
                        var dstSecrets = StScanner.ReadJsonObject(secPath) ?? new JsonObject();
                        var (merged, added) = MergeSecrets(srcSecrets, dstSecrets, mode);
                        WriteJson(secPath, merged);
                        notes.Add($"密钥+{added}");
                    }
                    ApplyApiSettings(srcSettings, dstSettings, req.SyncConnectionManager, mode);
                    dirty = true;
                }

                if (req.Presets.Count > 0) notes.Add($"预设{CopySelectedFiles(Path.Combine(src.UserDir, "OpenAI Settings"), Path.Combine(target.UserDir, "OpenAI Settings"), req.Presets)}");
                if (req.QuickReplies.Count > 0) CopySelectedFiles(Path.Combine(src.UserDir, "QuickReplies"), Path.Combine(target.UserDir, "QuickReplies"), req.QuickReplies);
                if (req.Themes.Count > 0) CopySelectedFiles(Path.Combine(src.UserDir, "themes"), Path.Combine(target.UserDir, "themes"), req.Themes);
                if (req.Worlds.Count > 0) notes.Add($"世界书{CopySelectedFiles(Path.Combine(src.UserDir, "worlds"), Path.Combine(target.UserDir, "worlds"), req.Worlds)}");
                if (req.Characters.Count > 0) notes.Add($"角色卡{CopySelectedCharacters(Path.Combine(src.UserDir, "characters"), Path.Combine(target.UserDir, "characters"), req.Characters)}");
                if (req.Personas.Count > 0)
                {
                    notes.Add($"User{ApplyPersonas(src.UserDir, target.UserDir, srcSettings, dstSettings, req.Personas, setDefault: false)}");
                    dirty = true;
                }

                if (req.EnableExtensions.Count > 0 || req.DisableExtensions.Count > 0)
                {
                    var extSettings = EnsureObject(dstSettings, "extension_settings");
                    var disabled = StScanner.ReadDisabledExtensions(dstSettings);
                    var srcExts = StScanner.ScanExtensions(stDir, src.UserDir, new HashSet<string>());
                    foreach (var extId in req.EnableExtensions)
                    {
                        var ext = srcExts.FirstOrDefault(e => e.Id.Equals(extId, StringComparison.OrdinalIgnoreCase));
                        var key = ext?.DisableKey ?? $"third-party/{extId}";
                        disabled.Remove(key);
                        if (ext?.Scope == "user")
                            ConfigStore.CopyDirectoryFiltered(Path.Combine(src.UserDir, "extensions", ext.Id), Path.Combine(target.UserDir, "extensions", ext.Id), _ => true);
                    }
                    foreach (var extId in req.DisableExtensions)
                    {
                        var ext = srcExts.FirstOrDefault(e => e.Id.Equals(extId, StringComparison.OrdinalIgnoreCase));
                        disabled.Add(ext?.DisableKey ?? $"third-party/{extId}");
                    }
                    var arr = new JsonArray();
                    foreach (var k in disabled) arr.Add(k);
                    extSettings["disabledExtensions"] = arr;
                    notes.Add($"拓展开{req.EnableExtensions.Count}/关{req.DisableExtensions.Count}");
                    dirty = true;
                }

                if (req.SyncGeneralSettings || req.SyncRegex || req.SyncTavernHelperSettings)
                {
                    ApplyGeneralSettings(srcSettings, dstSettings, req.SyncGeneralSettings, req.SyncRegex, req.SyncTavernHelperSettings);
                    notes.Add("设置已同步");
                    dirty = true;
                }

                if (dirty)
                {
                    BackupFiles(target.UserDir, target.ConfigPath, ["settings.json"], batchTag);
                    WriteJson(settingsPath, dstSettings);
                }

                results.Add(new OperationItemResult { TargetId = tid, DisplayName = target.DisplayName, Ok = true, Message = notes.Count > 0 ? string.Join(" · ", notes) : "无变更" });
            }
            catch (Exception ex)
            {
                results.Add(new OperationItemResult { TargetId = tid, DisplayName = target.DisplayName, Ok = false, Message = ex.Message });
            }
        }
        return results;
    }

    public List<OperationItemResult> CopyExternalAssetToProfiles(string category, string sourceFilePath, IEnumerable<string> targetIds)
    {
        var subDir = category switch
        {
            "preset" => "OpenAI Settings",
            "world" => "worlds",
            "character" => "characters",
            "quickReply" => "QuickReplies",
            "theme" => "themes",
            _ => throw new InvalidOperationException($"不支持的类型: {category}"),
        };
        if (!File.Exists(sourceFilePath)) throw new InvalidOperationException("所选文件不存在。");
        var fileName = Path.GetFileName(sourceFilePath);
        var cfg = _store.Load();
        var results = new List<OperationItemResult>();

        foreach (var tid in targetIds.Distinct())
        {
            var p = StScanner.FindProfile(_store, cfg, tid);
            if (p is null) { results.Add(new OperationItemResult { TargetId = tid, Ok = false, Message = "Profile 不存在" }); continue; }
            try
            {
                var destDir = Path.Combine(p.UserDir, subDir);
                Directory.CreateDirectory(destDir);
                File.Copy(sourceFilePath, Path.Combine(destDir, fileName), overwrite: true);
                results.Add(new OperationItemResult { TargetId = tid, DisplayName = p.DisplayName, Ok = true, Message = $"已导入 {fileName}" });
            }
            catch (Exception ex)
            {
                results.Add(new OperationItemResult { TargetId = tid, DisplayName = p.DisplayName, Ok = false, Message = ex.Message });
            }
        }
        return results;
    }

    public List<OperationItemResult> PushQuickApi(QuickApiPushRequest req)
    {
        if (req.TargetIds.Count == 0) throw new InvalidOperationException("请至少选择一个目标 Profile。");
        var apiKey = req.ApiKey.Trim();
        var customUrl = req.CustomUrl.Trim();
        var customModel = req.CustomModel.Trim();
        var cmName = req.ConnectionName.Trim();
        if (string.IsNullOrEmpty(apiKey) && string.IsNullOrEmpty(customUrl) && string.IsNullOrEmpty(customModel) && string.IsNullOrEmpty(cmName))
            throw new InvalidOperationException("请至少填写 API Key、Custom URL、Custom 模型或连接配置名之一。");

        var cfg = _store.Load();
        var batchTag = $"api-{DateTime.Now:yyyyMMdd-HHmmss}";
        var label = string.IsNullOrWhiteSpace(req.Label) ? batchTag : req.Label.Trim();
        var results = new List<OperationItemResult>();

        foreach (var tid in req.TargetIds.Distinct())
        {
            var target = StScanner.FindProfile(_store, cfg, tid);
            if (target is null) { results.Add(new OperationItemResult { TargetId = tid, Ok = false, Message = "Profile 不存在" }); continue; }
            try
            {
                var notes = new List<string>();
                if (!string.IsNullOrEmpty(apiKey))
                {
                    var secPath = Path.Combine(target.UserDir, "secrets.json");
                    BackupFiles(target.UserDir, target.ConfigPath, ["secrets.json"], batchTag);
                    var secrets = StScanner.ReadJsonObject(secPath) ?? new JsonObject();
                    if (secrets[req.Provider] is not JsonArray arr)
                    {
                        arr = new JsonArray();
                        secrets[req.Provider] = arr;
                    }
                    var exists = arr.Any(n => (n is JsonObject o ? o["value"]?.GetValue<string>() : n?.GetValue<string>()) == apiKey);
                    if (exists) notes.Add("Key已存在(跳过)");
                    else
                    {
                        if (req.SetActive)
                            foreach (var n in arr) if (n is JsonObject o) o["active"] = false;
                        arr.Add(new JsonObject
                        {
                            ["id"] = Guid.NewGuid().ToString(),
                            ["label"] = label,
                            ["value"] = apiKey,
                            ["active"] = req.SetActive || arr.Count == 0,
                        });
                        WriteJson(secPath, secrets);
                        notes.Add("Key已添加");
                    }
                }

                if (!string.IsNullOrEmpty(customUrl) || !string.IsNullOrEmpty(customModel) || !string.IsNullOrEmpty(cmName))
                {
                    var settingsPath = Path.Combine(target.UserDir, "settings.json");
                    BackupFiles(target.UserDir, target.ConfigPath, ["settings.json"], batchTag);
                    var settings = StScanner.ReadJsonObject(settingsPath) ?? new JsonObject();
                    var oai = EnsureObject(settings, "oai_settings");
                    if (!string.IsNullOrEmpty(customUrl)) { oai["custom_url"] = customUrl; notes.Add("URL已更新"); }
                    if (!string.IsNullOrEmpty(customModel)) { oai["custom_model"] = customModel; notes.Add("模型已更新"); }
                    if (!string.IsNullOrEmpty(cmName))
                    {
                        var extSettings = EnsureObject(settings, "extension_settings");
                        var cm = EnsureObject(extSettings, "connectionManager");
                        if (cm["profiles"] is not JsonArray cmArr) { cmArr = new JsonArray(); cm["profiles"] = cmArr; }
                        var existing = cmArr.OfType<JsonObject>().FirstOrDefault(o => o["name"]?.GetValue<string>() == cmName);
                        if (existing is not null)
                        {
                            if (!string.IsNullOrEmpty(customModel)) existing["model"] = customModel;
                            if (!string.IsNullOrEmpty(customUrl)) existing["api-url"] = customUrl;
                            notes.Add("连接配置已更新");
                        }
                        else
                        {
                            cmArr.Add(new JsonObject
                            {
                                ["id"] = Guid.NewGuid().ToString(),
                                ["name"] = cmName,
                                ["api"] = "custom",
                                ["mode"] = "cc",
                                ["model"] = customModel,
                                ["api-url"] = customUrl,
                            });
                            notes.Add("连接配置已添加");
                        }
                    }
                    WriteJson(settingsPath, settings);
                }

                results.Add(new OperationItemResult { TargetId = tid, DisplayName = target.DisplayName, Ok = true, Message = string.Join(" · ", notes) });
            }
            catch (Exception ex)
            {
                results.Add(new OperationItemResult { TargetId = tid, DisplayName = target.DisplayName, Ok = false, Message = ex.Message });
            }
        }
        return results;
    }

    // ==================== 4. 备份与回滚 ====================

    public List<BackupSnapshot> ListBackups(string profileId)
    {
        var cfg = _store.Load();
        var profile = StScanner.FindProfile(_store, cfg, profileId)
            ?? throw new InvalidOperationException($"未找到 Profile: {profileId}");
        var root = Path.Combine(profile.UserDir, "_launcher_backups");
        if (!Directory.Exists(root)) return [];
        var list = new List<BackupSnapshot>();
        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            var files = Directory.EnumerateFiles(dir).Select(f => new FileInfo(f)).ToList();
            list.Add(new BackupSnapshot
            {
                Tag = Path.GetFileName(dir),
                CreatedAtUtc = Directory.GetLastWriteTimeUtc(dir),
                Files = files.Select(f => f.Name).ToList(),
                TotalBytes = files.Sum(f => f.Length),
            });
        }
        return list.OrderByDescending(x => x.CreatedAtUtc).ToList();
    }

    public string CreateManualBackup(string profileId)
    {
        var cfg = _store.Load();
        var profile = StScanner.FindProfile(_store, cfg, profileId)
            ?? throw new InvalidOperationException($"未找到 Profile: {profileId}");
        return BackupFiles(profile.UserDir, profile.ConfigPath, ["settings.json", "secrets.json", "config.yaml"], "manual");
    }

    public (List<string> Restored, string SafetyTag) RestoreBackup(string profileId, string tag)
    {
        var cfg = _store.Load();
        var profile = StScanner.FindProfile(_store, cfg, profileId)
            ?? throw new InvalidOperationException($"未找到 Profile: {profileId}");
        var root = Path.Combine(profile.UserDir, "_launcher_backups");
        var srcDir = Path.Combine(root, Path.GetFileName(tag));
        if (!Directory.Exists(srcDir) || !ConfigStore.IsPathInside(root, srcDir))
            throw new InvalidOperationException("未找到指定的备份快照。");

        var safety = BackupFiles(profile.UserDir, profile.ConfigPath, ["settings.json", "secrets.json", "config.yaml"], "pre-restore");
        var restored = new List<string>();
        foreach (var name in new[] { "settings.json", "secrets.json", "config.yaml" })
        {
            var src = Path.Combine(srcDir, name);
            if (!File.Exists(src)) continue;
            var dest = name == "config.yaml" ? profile.ConfigPath : Path.Combine(profile.UserDir, name);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(src, dest, overwrite: true);
            restored.Add(name);
        }
        return (restored, safety);
    }

    // ==================== 5. 差异对比 & 全局体检（SHA-256 脱敏） ====================

    public List<ProfileHealthRow> GetHealthRows(List<ProfileInfo> profilesWithRuntime)
    {
        var cfg = _store.Load();
        var (stDir, _, _) = _store.GetResolvedPaths(cfg);
        DateTime? newest = null;
        var rows = new List<ProfileHealthRow>();
        var portFreq = profilesWithRuntime.GroupBy(p => p.Port).ToDictionary(g => g.Key, g => g.Count());

        foreach (var p in profilesWithRuntime)
        {
            var secPath = Path.Combine(p.UserDir, "secrets.json");
            var mtime = File.Exists(secPath) ? File.GetLastWriteTimeUtc(secPath) : (DateTime?)null;
            if (mtime.HasValue && (!newest.HasValue || mtime.Value > newest.Value)) newest = mtime;

            var secrets = StScanner.ReadJsonObject(secPath);
            var settings = StScanner.ReadJsonObject(Path.Combine(p.UserDir, "settings.json"));
            var uniqueKeys = ExtractSecretHashes(secrets).Values.Sum(m => m.Count);
            var enabledExts = StScanner.ScanExtensions(stDir, p.UserDir, StScanner.ReadDisabledExtensions(settings)).Count(e => e.Enabled);
            var bkDir = Path.Combine(p.UserDir, "_launcher_backups");
            var bkCount = Directory.Exists(bkDir) ? Directory.EnumerateDirectories(bkDir).Count() : 0;

            rows.Add(new ProfileHealthRow
            {
                Id = p.Id,
                DisplayName = p.DisplayName,
                IsMain = p.IsMain,
                Port = p.Port,
                Running = p.Runtime.Running,
                HasPortConflict = portFreq.GetValueOrDefault(p.Port) > 1 || p.Runtime.Conflicts.Count > 0,
                UniqueApiKeys = uniqueKeys,
                SecretsMtimeUtc = mtime,
                CustomModel = settings?["oai_settings"]?["custom_model"]?.GetValue<string>() ?? string.Empty,
                EnabledExtensions = enabledExts,
                PresetsCount = p.Counts.Presets,
                WorldsCount = p.Counts.Worlds,
                CharactersCount = p.Counts.Characters,
                PersonasCount = p.Counts.Personas,
                BackupsCount = bkCount,
            });
        }

        foreach (var r in rows)
            r.IsNewestSecrets = newest.HasValue && r.SecretsMtimeUtc == newest;

        return rows;
    }

    public ProfileDiff CompareProfiles(string baseId, string targetId)
    {
        var cfg = _store.Load();
        var (stDir, _, _) = _store.GetResolvedPaths(cfg);
        var b = StScanner.FindProfile(_store, cfg, baseId) ?? throw new InvalidOperationException($"未找到基准 Profile: {baseId}");
        var t = StScanner.FindProfile(_store, cfg, targetId) ?? throw new InvalidOperationException($"未找到目标 Profile: {targetId}");

        var bs = StScanner.ReadJsonObject(Path.Combine(b.UserDir, "settings.json"));
        var ts = StScanner.ReadJsonObject(Path.Combine(t.UserDir, "settings.json"));
        var bSec = StScanner.ReadJsonObject(Path.Combine(b.UserDir, "secrets.json"));
        var tSec = StScanner.ReadJsonObject(Path.Combine(t.UserDir, "secrets.json"));

        var bHash = ExtractSecretHashes(bSec);
        var tHash = ExtractSecretHashes(tSec);
        var secDiffs = new List<SecretProviderDiff>();
        var totalMissing = 0;
        foreach (var provider in bHash.Keys.Union(tHash.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(x => x))
        {
            var bm = bHash.GetValueOrDefault(provider) ?? [];
            var tm = tHash.GetValueOrDefault(provider) ?? [];
            var miss = bm.Count(h => !tm.Contains(h));
            var extra = tm.Count(h => !bm.Contains(h));
            totalMissing += miss;
            secDiffs.Add(new SecretProviderDiff { Provider = provider, BaseUnique = bm.Count, TargetUnique = tm.Count, MissingInTarget = miss, ExtraInTarget = extra });
        }

        var bCm = (bs?["extension_settings"]?["connectionManager"]?["profiles"] as JsonArray)?.OfType<JsonObject>().Select(o => o["name"]?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToHashSet() ?? [];
        var tCm = (ts?["extension_settings"]?["connectionManager"]?["profiles"] as JsonArray)?.OfType<JsonObject>().Select(o => o["name"]?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToHashSet() ?? [];

        var bExts = StScanner.ScanExtensions(stDir, b.UserDir, StScanner.ReadDisabledExtensions(bs));
        var tExts = StScanner.ScanExtensions(stDir, t.UserDir, StScanner.ReadDisabledExtensions(ts));
        var extKeys = bExts.Concat(tExts).Select(e => $"{e.Scope}:{e.Id}").Distinct().ToList();
        var extDiff = new List<ExtensionDiffItem>();
        foreach (var key in extKeys)
        {
            var be = bExts.FirstOrDefault(e => $"{e.Scope}:{e.Id}" == key);
            var te = tExts.FirstOrDefault(e => $"{e.Scope}:{e.Id}" == key);
            var bsState = be is null ? "无" : (be.Enabled ? "启用" : "禁用");
            var tsState = te is null ? "无" : (te.Enabled ? "启用" : "禁用");
            if (bsState != tsState)
                extDiff.Add(new ExtensionDiffItem { Id = (be ?? te)!.Id, DisplayName = (be ?? te)!.DisplayName, Scope = (be ?? te)!.Scope, BaseState = bsState, TargetState = tsState });
        }

        return new ProfileDiff
        {
            BaseId = b.Id,
            BaseName = b.DisplayName,
            TargetId = t.Id,
            TargetName = t.DisplayName,
            MissingApiKeys = totalMissing,
            Secrets = secDiffs,
            MissingConnectionProfiles = bCm.Where(x => !tCm.Contains(x)).ToList(),
            BaseModel = bs?["oai_settings"]?["custom_model"]?.GetValue<string>() ?? string.Empty,
            TargetModel = ts?["oai_settings"]?["custom_model"]?.GetValue<string>() ?? string.Empty,
            Presets = DiffDir(Path.Combine(b.UserDir, "OpenAI Settings"), Path.Combine(t.UserDir, "OpenAI Settings"), ".json"),
            Worlds = DiffDir(Path.Combine(b.UserDir, "worlds"), Path.Combine(t.UserDir, "worlds"), ".json"),
            Characters = DiffDir(Path.Combine(b.UserDir, "characters"), Path.Combine(t.UserDir, "characters"), ".png", ".json", ".webp"),
            Personas = DiffDir(Path.Combine(b.UserDir, "User Avatars"), Path.Combine(t.UserDir, "User Avatars"), ".png", ".jpg", ".jpeg", ".webp", ".gif"),
            Extensions = extDiff,
        };
    }

    public string GenerateLaunchBatFile(string profileId)
    {
        var cfg = _store.Load();
        var (stDir, _, _) = _store.GetResolvedPaths(cfg);
        var p = StScanner.FindProfile(_store, cfg, profileId) ?? throw new InvalidOperationException($"未找到 Profile: {profileId}");
        var fileName = p.IsMain ? "启动SillyTavern主档.bat" : $"启动{p.Id}档.bat";
        var path = Path.Combine(p.ProfileDir, fileName);
        File.WriteAllText(path, BuildLaunchBat(p.DisplayName, p.Port, stDir, p.ConfigPath, p.IsMain), new UTF8Encoding(false));
        return path;
    }

    // ==================== 内部辅助 ====================

    private static (JsonObject Merged, int Added) MergeSecrets(JsonObject src, JsonObject dst, string mode)
    {
        if (mode == "overwrite")
        {
            var clone = (JsonObject)src.DeepClone();
            var count = clone.Sum(kv => kv.Value is JsonArray a ? a.Count : (kv.Value is not null ? 1 : 0));
            return (clone, count);
        }

        var output = (JsonObject)dst.DeepClone();
        var added = 0;
        foreach (var kv in src)
        {
            if (kv.Value is JsonArray sArr)
            {
                if (output[kv.Key] is not JsonArray dArr)
                {
                    dArr = new JsonArray();
                    if (output[kv.Key] is JsonValue oldVal)
                        dArr.Add(new JsonObject { ["id"] = "legacy", ["label"] = "legacy", ["value"] = oldVal.DeepClone(), ["active"] = true });
                    output[kv.Key] = dArr;
                }
                var existing = dArr.Select(n => n is JsonObject o ? o["value"]?.GetValue<string>() : n?.GetValue<string>()).Where(v => v is not null).ToHashSet();
                foreach (var item in sArr)
                {
                    if (item is null) continue;
                    var val = item is JsonObject o ? o["value"]?.GetValue<string>() : item.GetValue<string>();
                    if (val is not null && existing.Contains(val)) continue;
                    dArr.Add(item.DeepClone());
                    if (val is not null) existing.Add(val);
                    added++;
                }
            }
            else if (kv.Value is not null && output[kv.Key] is null)
            {
                output[kv.Key] = kv.Value.DeepClone();
                added++;
            }
        }
        return (output, added);
    }

    private static void ApplyApiSettings(JsonObject src, JsonObject dst, bool syncCm, string mode)
    {
        if (src["main_api"] is not null) dst["main_api"] = src["main_api"]!.DeepClone();
        if (src["oai_settings"] is JsonObject sOai)
        {
            var dOai = EnsureObject(dst, "oai_settings");
            foreach (var kv in sOai)
            {
                if (StScanner.OaiApiKeyPattern.IsMatch(kv.Key) && kv.Value is not null)
                    dOai[kv.Key] = kv.Value.DeepClone();
            }
        }
        if (src["proxies"] is not null) dst["proxies"] = src["proxies"]!.DeepClone();
        if (src["selected_proxy"] is not null) dst["selected_proxy"] = src["selected_proxy"]!.DeepClone();

        if (syncCm && src["extension_settings"]?["connectionManager"] is JsonObject sCm)
        {
            var extSettings = EnsureObject(dst, "extension_settings");
            if (mode == "overwrite" || extSettings["connectionManager"] is not JsonObject dCm)
            {
                extSettings["connectionManager"] = sCm.DeepClone();
            }
            else
            {
                if (dCm["profiles"] is not JsonArray dArr) { dArr = new JsonArray(); dCm["profiles"] = dArr; }
                var names = dArr.OfType<JsonObject>().Select(o => o["name"]?.GetValue<string>()).ToHashSet();
                if (sCm["profiles"] is JsonArray sArr)
                {
                    foreach (var node in sArr)
                    {
                        if (node is not JsonObject o) continue;
                        var n = o["name"]?.GetValue<string>();
                        if (!string.IsNullOrEmpty(n) && names.Contains(n)) continue;
                        dArr.Add(o.DeepClone());
                    }
                }
            }
        }
    }

    private static void ApplyGeneralSettings(JsonObject src, JsonObject dst, bool general, bool regex, bool thSettings)
    {
        if (general)
        {
            foreach (var key in new[] { "amount_gen", "max_context", "world_info_settings", "swipes", "background", "tags", "tag_map", "textgenerationwebui_settings", "nai_settings", "kai_settings", "horde_settings" })
            {
                if (src[key] is not null) dst[key] = src[key]!.DeepClone();
            }
            if (src["power_user"] is JsonObject sPu)
            {
                var dPuPrev = dst["power_user"] as JsonObject;
                var keepPersonas = dPuPrev?["personas"]?.DeepClone();
                var keepDescs = dPuPrev?["persona_descriptions"]?.DeepClone();
                var keepDefault = dPuPrev?["default_persona"]?.DeepClone();
                var clone = (JsonObject)sPu.DeepClone();
                if (keepPersonas is not null) clone["personas"] = keepPersonas;
                if (keepDescs is not null) clone["persona_descriptions"] = keepDescs;
                if (keepDefault is not null) clone["default_persona"] = keepDefault;
                dst["power_user"] = clone;
            }
        }
        var dExt = EnsureObject(dst, "extension_settings");
        if (regex && src["extension_settings"]?["regex"] is not null)
            dExt["regex"] = src["extension_settings"]!["regex"]!.DeepClone();
        if (thSettings && src["extension_settings"]?["tavern_helper"] is not null)
            dExt["tavern_helper"] = src["extension_settings"]!["tavern_helper"]!.DeepClone();
    }

    private static int ApplyPersonas(string srcUserDir, string dstUserDir, JsonObject srcSettings, JsonObject dstSettings, IEnumerable<string> fileNames, bool setDefault)
    {
        var chosen = fileNames.Select(Path.GetFileName).Where(f => !string.IsNullOrEmpty(f)).ToList()!;
        var copied = CopySelectedFiles(Path.Combine(srcUserDir, "User Avatars"), Path.Combine(dstUserDir, "User Avatars"), chosen!);
        var sPu = srcSettings["power_user"] as JsonObject;
        var sNames = sPu?["personas"] as JsonObject;
        var sDescs = sPu?["persona_descriptions"] as JsonObject;
        var dPu = EnsureObject(dstSettings, "power_user");
        var dNames = EnsureObject(dPu, "personas");
        var dDescs = EnsureObject(dPu, "persona_descriptions");

        foreach (var file in chosen)
        {
            if (string.IsNullOrEmpty(file)) continue;
            if (sNames?[file] is not null) dNames[file] = sNames[file]!.DeepClone();
            if (sDescs?[file] is not null) dDescs[file] = sDescs[file]!.DeepClone();
        }
        if (setDefault && chosen.Count > 0 && dstSettings["user_avatar"] is null)
        {
            var first = chosen[0]!;
            dstSettings["user_avatar"] = first;
            dstSettings["username"] = dNames[first]?.GetValue<string>() ?? "User";
            dPu["default_persona"] = first;
        }
        return copied;
    }

    private static int CopySelectedFiles(string srcDir, string dstDir, IEnumerable<string> fileNames)
    {
        if (!Directory.Exists(srcDir)) return 0;
        var list = fileNames.Select(Path.GetFileName).Where(n => !string.IsNullOrEmpty(n)).ToList();
        if (list.Count == 0) return 0;
        Directory.CreateDirectory(dstDir);
        var count = 0;
        foreach (var name in list)
        {
            var s = Path.Combine(srcDir, name!);
            if (!File.Exists(s) || !ConfigStore.IsPathInside(srcDir, s)) continue;
            File.Copy(s, Path.Combine(dstDir, name!), overwrite: true);
            count++;
        }
        return count;
    }

    private static int CopySelectedCharacters(string srcDir, string dstDir, IEnumerable<string> fileNames)
    {
        if (!Directory.Exists(srcDir)) return 0;
        var list = fileNames.Select(Path.GetFileName).Where(n => !string.IsNullOrEmpty(n)).ToList();
        if (list.Count == 0) return 0;
        Directory.CreateDirectory(dstDir);
        var count = 0;
        foreach (var name in list)
        {
            var s = Path.Combine(srcDir, name!);
            if (!File.Exists(s) || !ConfigStore.IsPathInside(srcDir, s)) continue;
            File.Copy(s, Path.Combine(dstDir, name!), overwrite: true);
            var sub = Path.Combine(srcDir, Path.GetFileNameWithoutExtension(name!));
            if (Directory.Exists(sub) && ConfigStore.IsPathInside(srcDir, sub))
                ConfigStore.CopyDirectoryFiltered(sub, Path.Combine(dstDir, Path.GetFileName(sub)), _ => true);
            count++;
        }
        return count;
    }

    private static Dictionary<string, HashSet<string>> ExtractSecretHashes(JsonObject? secrets)
    {
        var map = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        if (secrets is null) return map;
        foreach (var kv in secrets)
        {
            var set = new HashSet<string>();
            if (kv.Value is JsonArray arr)
            {
                foreach (var n in arr)
                {
                    var raw = n is JsonObject o ? o["value"]?.GetValue<string>() : n?.GetValue<string>();
                    if (!string.IsNullOrEmpty(raw)) set.Add(HashShort(raw));
                }
            }
            else if (kv.Value is JsonValue v && v.TryGetValue<string>(out var sv) && !string.IsNullOrEmpty(sv))
            {
                set.Add(HashShort(sv));
            }
            map[kv.Key] = set;
        }
        return map;
    }

    private static FileDiffBucket DiffDir(string baseDir, string targetDir, params string[] exts)
    {
        Dictionary<string, long> ReadMap(string d)
        {
            var m = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            if (!Directory.Exists(d)) return m;
            foreach (var f in Directory.EnumerateFiles(d))
            {
                if (!exts.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)) continue;
                m[Path.GetFileName(f)] = new FileInfo(f).Length;
            }
            return m;
        }

        var bm = ReadMap(baseDir);
        var tm = ReadMap(targetDir);
        return new FileDiffBucket
        {
            BaseCount = bm.Count,
            TargetCount = tm.Count,
            OnlyInBase = bm.Keys.Where(k => !tm.ContainsKey(k)).OrderBy(x => x).ToList(),
            OnlyInTarget = tm.Keys.Where(k => !bm.ContainsKey(k)).OrderBy(x => x).ToList(),
            SizeDiff = bm.Where(kv => tm.TryGetValue(kv.Key, out var sz) && sz != kv.Value).Select(kv => kv.Key).OrderBy(x => x).ToList(),
        };
    }

    private static string BackupFiles(string userDir, string configPath, string[] names, string prefix)
    {
        var tag = $"{prefix}-{DateTime.Now:yyyyMMdd-HHmmss}";
        var root = Path.Combine(userDir, "_launcher_backups");
        var destDir = Path.Combine(root, tag);
        var any = false;
        foreach (var name in names)
        {
            var src = name == "config.yaml" ? configPath : Path.Combine(userDir, name);
            if (!File.Exists(src)) continue;
            Directory.CreateDirectory(destDir);
            File.Copy(src, Path.Combine(destDir, name), overwrite: true);
            any = true;
        }
        if (any)
        {
            var oldDirs = Directory.EnumerateDirectories(root)
                .OrderByDescending(d => Directory.GetLastWriteTimeUtc(d))
                .Skip(15)
                .ToList();
            foreach (var old in oldDirs)
                try { Directory.Delete(old, true); } catch { }
        }
        return tag;
    }

    private static string HashShort(string val)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(val));
        return Convert.ToHexString(bytes)[..16];
    }

    private static JsonObject EnsureObject(JsonObject parent, string key)
    {
        if (parent[key] is JsonObject existing) return existing;
        var next = new JsonObject();
        parent[key] = next;
        return next;
    }

    private static void WriteJson(string filePath, JsonObject obj)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        File.WriteAllText(filePath, obj.ToJsonString(WriteOpts));
    }

    private static long GetDirSize(string dir, int maxDepth, int depth = 0)
    {
        if (!Directory.Exists(dir) || depth > maxDepth) return 0;
        long total = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir))
                try { total += new FileInfo(f).Length; } catch { }
            foreach (var d in Directory.EnumerateDirectories(dir))
                total += GetDirSize(d, maxDepth, depth + 1);
        }
        catch { }
        return total;
    }

    private static string BuildLaunchBat(string name, int port, string stDir, string configPath, bool isMain)
    {
        var safe = name.Replace("%", "").Replace("&", "").Replace("|", "").Replace("<", "").Replace(">", "").Replace("\"", "");
        var cmd = isMain ? "node server.js" : $"node server.js --configPath \"{Path.GetFullPath(configPath)}\"";
        return $"@echo off\r\nchcp 65001 >nul\r\npushd \"{Path.GetFullPath(stDir)}\"\r\nset NODE_ENV=production\r\necho [{safe}] Starting... port {port}\r\n{cmd}\r\npopd\r\npause\r\n";
    }
}
