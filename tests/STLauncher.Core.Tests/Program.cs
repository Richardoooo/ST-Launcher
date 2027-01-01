using STLauncher.Core;

var tempRoot = Path.Combine(Path.GetTempPath(), $"st-launcher-tests-{Guid.NewGuid():N}");
var fakeSt = Path.Combine(tempRoot, "st");
var fakeProfiles = Path.Combine(tempRoot, "profiles");
var launcherDir = Path.Combine(tempRoot, "launcher");
Directory.CreateDirectory(Path.Combine(fakeSt, "public", "scripts", "extensions", "third-party", "JS-Slash-Runner"));
Directory.CreateDirectory(Path.Combine(fakeSt, "public", "scripts", "extensions", "third-party", "ST-Prompt-Template"));
Directory.CreateDirectory(Path.Combine(fakeSt, "public", "scripts", "extensions", "third-party", "OtherExt"));
Directory.CreateDirectory(Path.Combine(fakeSt, "data", "default-user", "OpenAI Settings"));
Directory.CreateDirectory(Path.Combine(fakeSt, "data", "default-user", "worlds"));
Directory.CreateDirectory(Path.Combine(fakeSt, "data", "default-user", "characters"));
Directory.CreateDirectory(Path.Combine(fakeSt, "data", "default-user", "User Avatars"));

try
{
    // 准备合成 SillyTavern 本体（完全隔离，不含任何真实数据）
    File.WriteAllText(Path.Combine(fakeSt, "server.js"), "// stub");
    File.WriteAllText(Path.Combine(fakeSt, "package.json"), "{\"version\":\"1.19.0\"}");
    File.WriteAllText(Path.Combine(fakeSt, "config.yaml"), "dataRoot: ./data\nport: 12500\nlisten: false\nextensions:\n  enabled: true\n");
    File.WriteAllText(Path.Combine(fakeSt, "public", "scripts", "extensions", "third-party", "JS-Slash-Runner", "manifest.json"), "{\"display_name\":\"酒馆助手\",\"version\":\"4.13.2\"}");
    File.WriteAllText(Path.Combine(fakeSt, "public", "scripts", "extensions", "third-party", "ST-Prompt-Template", "manifest.json"), "{\"display_name\":\"提示词模板\",\"version\":\"1.17.9\"}");
    File.WriteAllText(Path.Combine(fakeSt, "public", "scripts", "extensions", "third-party", "OtherExt", "manifest.json"), "{\"display_name\":\"其他拓展\",\"version\":\"1.0.0\"}");

    // 准备合成主档资产
    const string fakeSecret = "sk-synthetic-secret-value-001";
    File.WriteAllText(Path.Combine(fakeSt, "data", "default-user", "secrets.json"), $$"""
    {
      "api_key_custom": [
        { "id": "k1", "label": "main-key", "value": "{{fakeSecret}}", "active": true }
      ]
    }
    """);
    File.WriteAllText(Path.Combine(fakeSt, "data", "default-user", "settings.json"), """
    {
      "main_api": "openai",
      "user_avatar": "u1.png",
      "username": "TestUser",
      "power_user": {
        "personas": { "u1.png": "TestUser", "u2.png": "AltUser" },
        "persona_descriptions": { "u1.png": { "title": "MainPersona", "description": "hello" } }
      },
      "oai_settings": { "chat_completion_source": "custom", "custom_url": "http://127.0.0.1:2048/v1", "custom_model": "test-model" },
      "extension_settings": { "disabledExtensions": [], "connectionManager": { "profiles": [ { "id": "c1", "name": "Conn1", "api": "custom", "mode": "cc", "model": "test-model", "api-url": "http://127.0.0.1:2048/v1" } ] } }
    }
    """);
    File.WriteAllText(Path.Combine(fakeSt, "data", "default-user", "OpenAI Settings", "PresetA.json"), "{\"t\":1}");
    File.WriteAllText(Path.Combine(fakeSt, "data", "default-user", "OpenAI Settings", "PresetB.json"), "{\"t\":2}");
    File.WriteAllText(Path.Combine(fakeSt, "data", "default-user", "worlds", "WorldA.json"), "{\"entries\":{\"0\":{},\"1\":{}}}");
    File.WriteAllText(Path.Combine(fakeSt, "data", "default-user", "characters", "CharA.png"), "PNG");
    File.WriteAllText(Path.Combine(fakeSt, "data", "default-user", "User Avatars", "u1.png"), "PNG");
    File.WriteAllText(Path.Combine(fakeSt, "data", "default-user", "User Avatars", "u2.png"), "PNG");

    var store = new ConfigStore(launcherDir);
    var (_, _) = store.ImportSillyTavern(fakeSt, "reference", useRelativePath: true);
    var cfg = store.Load();
    cfg.ProfilesDir = fakeProfiles;
    cfg.PortRangeStart = 12501;
    cfg.PortRangeEnd = 12550;
    store.Save(cfg);

    var svc = new AssetSyncService(store);
    var pm = new ProcessManager();

    // 1. 扫描主档
    var profiles = StScanner.ScanAllProfiles(store, cfg);
    Assert(profiles.Count == 1 && profiles[0].IsMain, "Should discover main profile");
    var mainAssets = StScanner.ScanProfileAssets(store, cfg, "main");
    Assert(mainAssets.Extensions.Count == 3, "Should find 3 global extensions");
    Assert(mainAssets.Worlds[0].EntryCount == 2, "Should count 2 world entries");
    Assert(mainAssets.Personas.Count == 2, "Should find 2 personas");

    // 2. 新建 Profile（默认仅勾选酒馆助手+提示词模板，保留 API，挑 1 预设/1 世界书/1 User/1 角色卡）
    var created = svc.CreateProfile(new CreateProfileRequest
    {
        Name = "DemoProfile",
        Port = 12505,
        SourceId = "main",
        PresetSourceId = "main",
        Extensions = ["JS-Slash-Runner", "ST-Prompt-Template"],
        SyncApi = true,
        Presets = ["PresetA.json"],
        Worlds = ["WorldA.json"],
        Personas = ["u1.png"],
        Characters = ["CharA.png"],
    });
    Assert(created.Profile.Port == 12505, "Port should be 12505");
    Assert(created.PresetsCopied == 1 && created.WorldsCopied == 1 && created.PersonasCopied == 1 && created.CharactersCopied == 1, "Counts mismatch");
    var demoAssets = StScanner.ScanProfileAssets(store, cfg, "DemoProfile");
    Assert(demoAssets.Extensions.Single(e => e.Id == "OtherExt").Enabled == false, "OtherExt should be disabled");
    Assert(demoAssets.Extensions.Single(e => e.Id == "JS-Slash-Runner").Enabled == true, "JS-Slash-Runner should be enabled");

    // 3. Diff 体检（main vs DemoProfile 应缺 1 预设和 1 User，密钥应已齐且无明文）
    var diff = svc.CompareProfiles("main", "DemoProfile");
    Assert(diff.MissingApiKeys == 0, "API keys should match");
    Assert(diff.Presets.OnlyInBase.SequenceEqual(["PresetB.json"]), "Should miss PresetB.json");
    Assert(diff.Personas.OnlyInBase.SequenceEqual(["u2.png"]), "Should miss u2.png");

    // 4. 表单新增 API Key + 去重校验
    const string newKey = "sk-synthetic-new-key-002";
    var p1 = svc.PushQuickApi(new QuickApiPushRequest { TargetIds = ["DemoProfile"], Provider = "api_key_custom", Label = "k2", ApiKey = newKey, CustomModel = "model-x" });
    Assert(p1[0].Ok && p1[0].Message.Contains("Key已添加"), "Quick API add failed");
    var p2 = svc.PushQuickApi(new QuickApiPushRequest { TargetIds = ["DemoProfile"], Provider = "api_key_custom", Label = "k2dup", ApiKey = newKey });
    Assert(p2[0].Ok && p2[0].Message.Contains("跳过"), "Quick API dedupe failed");

    // 5. 备份与回滚
    var tag = svc.CreateManualBackup("DemoProfile");
    var backups = svc.ListBackups("DemoProfile");
    Assert(backups.Any(b => b.Tag == tag), "Manual backup missing");
    var (restored, safety) = svc.RestoreBackup("DemoProfile", tag);
    Assert(restored.Contains("settings.json") && !string.IsNullOrEmpty(safety), "Restore failed");

    // 6. 归档、恢复与彻底删除
    svc.DeleteProfile("DemoProfile", permanent: false);
    var arcs = svc.ListArchives();
    Assert(arcs.Count == 1 && arcs[0].OriginalId == "DemoProfile", "Archive missing");
    var restoredProfile = svc.RestoreArchive(arcs[0].ArchiveName, "RestoredDemo", 12506);
    Assert(restoredProfile.Port == 12506, "Restore port mismatch");
    svc.DeleteProfile("RestoredDemo", permanent: true);

    // 7. 保护 main 不允许删除
    bool blockedMain = false;
    try { svc.DeleteProfile("main"); } catch (InvalidOperationException) { blockedMain = true; }
    Assert(blockedMain, "main deletion should be blocked");

    // 8. 毫秒级原生端口表检查 + 托管终端缓冲测试
    var rt = pm.RefreshRuntime(StScanner.ScanAllProfiles(store, cfg));
    Assert(rt.Profiles.Count == 1, "Runtime match count mismatch");
    var console = pm.GetConsole("main");
    console.Clear();
    Assert(console.Snapshot().Count == 0, "Console clear failed");

    // 9. Duplicate global vs local extension override detection + promote + remove override
    var globalDupDir = Path.Combine(fakeSt, "public", "scripts", "extensions", "third-party", "shujuku");
    var userDupDir = Path.Combine(fakeSt, "data", "default-user", "extensions", "shujuku");
    Directory.CreateDirectory(globalDupDir);
    Directory.CreateDirectory(userDupDir);
    File.WriteAllText(Path.Combine(globalDupDir, "manifest.json"), "{\"display_name\":\"数据库\",\"version\":\"1.2.9\"}");
    File.WriteAllText(Path.Combine(userDupDir, "manifest.json"), "{\"display_name\":\"数据库\",\"version\":\"2.2.2\"}");

    var dupAssets = StScanner.ScanProfileAssets(store, cfg, "main");
    var dupGlobal = dupAssets.Extensions.Single(e => e.Id == "shujuku" && e.Scope == "global");
    var dupUser = dupAssets.Extensions.Single(e => e.Id == "shujuku" && e.Scope == "user");
    Assert(dupGlobal.IsOverridden, "Global shujuku should be marked IsOverridden when user copy exists");
    Assert(!dupUser.IsOverridden && dupUser.ShadowsGlobal && dupUser.GlobalVersion == "1.2.9", "User shujuku should shadow global v1.2.9");

    // Non-overwrite promote must throw
    bool blockedOverwrite = false;
    try { svc.PromoteExtensionToGlobal("main", "shujuku", overwriteExisting: false); } catch (InvalidOperationException) { blockedOverwrite = true; }
    Assert(blockedOverwrite, "Promote overwrite=false should fail when global exists");

    // Overwrite global with local v2.2.2
    var promoteMsg = svc.PromoteExtensionToGlobal("main", "shujuku", overwriteExisting: true);
    Assert(promoteMsg.Contains("备份"), "Promote overwrite should mention backup");
    var afterPromote = StScanner.ScanProfileAssets(store, cfg, "main");
    var onlyGlobal = afterPromote.Extensions.Single(e => e.Id == "shujuku");
    Assert(onlyGlobal.Scope == "global" && onlyGlobal.Version == "2.2.2" && !onlyGlobal.IsOverridden, "Promoted shujuku should be sole global v2.2.2");

    // Local override fallback test
    Directory.CreateDirectory(userDupDir);
    File.WriteAllText(Path.Combine(userDupDir, "manifest.json"), "{\"display_name\":\"数据库\",\"version\":\"2.3.0\"}");
    var rmMsg = svc.RemoveUserExtensionOverride("main", "shujuku");
    Assert(rmMsg.Contains("备份"), "Remove override should back up local copy");
    var afterFallback = StScanner.ScanProfileAssets(store, cfg, "main");
    Assert(afterFallback.Extensions.Count(e => e.Id == "shujuku") == 1 && afterFallback.Extensions.Single(e => e.Id == "shujuku").Version == "2.2.2", "Should fall back to global v2.2.2");

    // Standalone local ext promote (non-conflicting)
    var localOnlyDir = Path.Combine(fakeSt, "data", "default-user", "extensions", "LocalOnly");
    Directory.CreateDirectory(localOnlyDir);
    File.WriteAllText(Path.Combine(localOnlyDir, "manifest.json"), "{\"display_name\":\"独立测试\",\"version\":\"1.0.0\"}");
    svc.PromoteExtensionToGlobal("main", "LocalOnly", overwriteExisting: false);
    Assert(Directory.Exists(Path.Combine(fakeSt, "public", "scripts", "extensions", "third-party", "LocalOnly")), "LocalOnly should move to global");

    // 10. Extension version drift diff + extension_settings config key sync
    var srcJuncExt = Path.Combine(fakeSt, "data", "default-user", "extensions", "JuncExt");
    Directory.CreateDirectory(srcJuncExt);
    File.WriteAllText(Path.Combine(srcJuncExt, "manifest.json"), "{\"display_name\":\"联接测试\",\"version\":\"4.13.2\"}");
    File.WriteAllText(Path.Combine(srcJuncExt, "index.js"), "console.log('v4.13.2');");

    // Add custom extension_settings key on main
    var mainSettingsPath = Path.Combine(fakeSt, "data", "default-user", "settings.json");
    var mainSettingsText = File.ReadAllText(mainSettingsPath)
        .Replace("\"disabledExtensions\": [],", "\"disabledExtensions\": [], \"st_memory_table\": {\"enabled\": true, \"cols\": 3},");
    File.WriteAllText(mainSettingsPath, mainSettingsText);
    var cfgKeys = StScanner.ScanProfileAssets(store, cfg, "main").ExtensionConfigKeys;
    Assert(cfgKeys.Any(k => k.Key == "st_memory_table") && !cfgKeys.Any(k => k.Key == "disabledExtensions") && !cfgKeys.Any(k => k.Key == "connectionManager"), "ExtensionConfigKeys scan mismatch");

    svc.CreateProfile(new CreateProfileRequest { Name = "测试联接档", Port = 12507, SourceId = "main", Extensions = ["JS-Slash-Runner"] });
    var tExtDir = Path.Combine(fakeProfiles, "测试联接档", "data", "default-user", "extensions", "JuncExt");
    Directory.CreateDirectory(tExtDir);
    File.WriteAllText(Path.Combine(tExtDir, "manifest.json"), "{\"display_name\":\"联接测试\",\"version\":\"4.13.1\"}");
    File.WriteAllText(Path.Combine(tExtDir, "index.js"), "console.log('old');");

    var verDiff = svc.CompareProfiles("main", "测试联接档");
    var juncDiffItem = verDiff.Extensions.Single(e => e.Id == "JuncExt");
    Assert(juncDiffItem.VersionDiff && juncDiffItem.VersionOutdated && juncDiffItem.BaseVersion == "4.13.2" && juncDiffItem.TargetVersion == "4.13.1", "Version drift diff failed");

    // Broadcast extension_settings config key
    var bcRes = svc.Broadcast(new BroadcastRequest { SourceId = "main", TargetIds = ["测试联接档"], SyncExtensionConfigKeys = ["st_memory_table"] });
    Assert(bcRes[0].Ok && bcRes[0].Message.Contains("插件配置1"), "Extension config key broadcast failed");
    var targetSettings = File.ReadAllText(Path.Combine(fakeProfiles, "测试联接档", "data", "default-user", "settings.json"));
    Assert(targetSettings.Contains("\"st_memory_table\""), "Target should receive st_memory_table config");

    // 11. NTFS Junction sharing + ReparsePoint safety on delete/clone/sync
    svc.LinkExtensionJunction("main", "测试联接档", "JuncExt", replaceExisting: true);
    var linkedExt = StScanner.ScanProfileAssets(store, cfg, "测试联接档").Extensions.Single(e => e.Id == "JuncExt");
    Assert(linkedExt.IsJunction && !string.IsNullOrEmpty(linkedExt.LinkTarget), "Target JuncExt should be a junction");

    // Edit source -> immediately visible in target
    File.WriteAllText(Path.Combine(srcJuncExt, "index.js"), "console.log('updated-via-source');");
    Assert(File.ReadAllText(Path.Combine(tExtDir, "index.js")).Contains("updated-via-source"), "Junction should reflect source edits immediately");

    // Sync code in copy mode on already-linked dir must NOT clobber source
    var sameMsg = svc.SyncExtensionCode("main", "测试联接档", "JuncExt", useJunction: false);
    Assert(sameMsg.Contains("无需重复复制") && File.ReadAllText(Path.Combine(srcJuncExt, "index.js")).Contains("updated-via-source"), "Sync copy onto self-junction must be skipped safely");

    // Clone profile containing junction must succeed cleanly
    var cloned = svc.CloneProfile("测试联接档", "ClonedJunc", 12508, includeChats: false);
    Assert(File.Exists(Path.Combine(cloned.UserDir, "extensions", "JuncExt", "index.js")), "Cloned profile should have extension files");

    // Permanent delete of target profile with junction MUST NOT delete source files!
    svc.DeleteProfile("测试联接档", permanent: true);
    Assert(File.Exists(Path.Combine(srcJuncExt, "index.js")), "CRITICAL: Deleting junctioned profile must NEVER delete source target files!");
    Assert(File.ReadAllText(Path.Combine(srcJuncExt, "index.js")).Contains("updated-via-source"), "Source content must remain intact");

    // Unlink junction -> independent copy
    svc.LinkExtensionJunction("main", "ClonedJunc", "JuncExt", replaceExisting: true);
    Assert(StScanner.ScanProfileAssets(store, cfg, "ClonedJunc").Extensions.Single(e => e.Id == "JuncExt").IsJunction, "ClonedJunc should be junctioned");
    svc.UnlinkExtensionToCopy("ClonedJunc", "JuncExt");
    Assert(!StScanner.ScanProfileAssets(store, cfg, "ClonedJunc").Extensions.Single(e => e.Id == "JuncExt").IsJunction, "Unlinked ext should no longer be junction");
    File.WriteAllText(Path.Combine(srcJuncExt, "index.js"), "console.log('source-diverged');");
    Assert(File.ReadAllText(Path.Combine(cloned.UserDir, "extensions", "JuncExt", "index.js")).Contains("updated-via-source"), "Unlinked independent copy must not change with source");
    svc.DeleteProfile("ClonedJunc", permanent: true);

    // 12. Semantic version comparison for update checker & version diff
    Assert(UpdateChecker.CompareVersions("v1.1.0", "1.0.0") > 0, "1.1.0 > 1.0.0");
    Assert(UpdateChecker.CompareVersions("v4.13.1", "4.13.2") < 0, "4.13.1 < 4.13.2");
    Assert(UpdateChecker.CompareVersions("1.2", "1.2.0") == 0, "1.2 == 1.2.0");
    Assert(UpdateChecker.CompareVersions("1.10.0", "1.9.9") > 0, "1.10.0 > 1.9.9");

    // 13. Demote global extension back to independent (3 modes)
    svc.CreateProfile(new CreateProfileRequest { Name = "KeepPeer", Port = 12509, SourceId = "main", Extensions = ["JS-Slash-Runner", "LocalOnly"] });
    svc.CreateProfile(new CreateProfileRequest { Name = "DisabledPeer", Port = 12510, SourceId = "main", Extensions = [] });

    // Mode 1: MoveAndPreserveOthers — main gets LocalOnly, KeepPeer gets copy, DisabledPeer does NOT get copy, global removed
    var demoteMsg = svc.DemoteGlobalExtensionToLocal("main", "LocalOnly", DemoteExtensionMode.MoveAndPreserveOthers);
    Assert(!Directory.Exists(Path.Combine(fakeSt, "public", "scripts", "extensions", "third-party", "LocalOnly")), "Global LocalOnly should be moved out");
    Assert(Directory.Exists(Path.Combine(fakeSt, "data", "default-user", "extensions", "LocalOnly")), "main should own LocalOnly");
    Assert(Directory.Exists(Path.Combine(fakeProfiles, "KeepPeer", "data", "default-user", "extensions", "LocalOnly")), "KeepPeer (enabled) should get preserved copy");
    Assert(!Directory.Exists(Path.Combine(fakeProfiles, "DisabledPeer", "data", "default-user", "extensions", "LocalOnly")), "DisabledPeer should not get copy");
    Assert(demoteMsg.Contains("1"), "Should report 1 preserved peer");

    // Promote back to global, then test Mode 2: CopyOverrideKeepGlobal
    svc.RemoveUserExtensionOverride("KeepPeer", "LocalOnly");
    svc.PromoteExtensionToGlobal("main", "LocalOnly", overwriteExisting: false);
    svc.DemoteGlobalExtensionToLocal("main", "LocalOnly", DemoteExtensionMode.CopyOverrideKeepGlobal);
    var overrideScan = StScanner.ScanProfileAssets(store, cfg, "main");
    Assert(overrideScan.Extensions.Single(e => e.Id == "LocalOnly" && e.Scope == "global").IsOverridden, "CopyOverrideKeepGlobal should leave global overridden");
    Assert(overrideScan.Extensions.Single(e => e.Id == "LocalOnly" && e.Scope == "user").ShadowsGlobal, "Local copy should shadow global");

    // Clean up local copy, then test Mode 3: MoveOnlyToCurrent
    svc.RemoveUserExtensionOverride("main", "LocalOnly");
    svc.DemoteGlobalExtensionToLocal("main", "LocalOnly", DemoteExtensionMode.MoveOnlyToCurrent);
    Assert(!Directory.Exists(Path.Combine(fakeSt, "public", "scripts", "extensions", "third-party", "LocalOnly")), "MoveOnly should remove global");
    Assert(Directory.Exists(Path.Combine(fakeSt, "data", "default-user", "extensions", "LocalOnly")), "main should have LocalOnly");
    Assert(!Directory.Exists(Path.Combine(fakeProfiles, "KeepPeer", "data", "default-user", "extensions", "LocalOnly")), "MoveOnly should not copy to peers");
    svc.DeleteProfile("KeepPeer", permanent: true);
    svc.DeleteProfile("DisabledPeer", permanent: true);

    // 14. CSRF protection parsing, patching (including CRLF & newline preservation), create/edit, and batch skip listen:true
    var crlfSample = "dataRoot: ./data\r\nport: 8000\r\nlisten: false\r\nextensions:\r\n  enabled: true\r\n  autoUpdate: true\r\ndisableCsrfProtection: false\r\n";
    var crlfPatched = YamlConfigHelper.Patch(crlfSample, port: 12399, extensionsEnabled: true, disableCsrfProtection: true);
    Assert(crlfPatched.Contains("  enabled: true\r\n  autoUpdate: true\r\n"), "Patch must preserve CRLF newline after extensions.enabled");
    Assert(crlfPatched.Contains("disableCsrfProtection: true\r\n") && crlfPatched.Contains("port: 12399\r\n"), "Patch must update CRLF port and CSRF cleanly");

    var csrfOff = svc.CreateProfile(new CreateProfileRequest { Name = "CsrfOff", Port = 12511, SourceId = "main", DisableCsrfProtection = true });
    Assert(csrfOff.Profile.DisableCsrfProtection, "CreateProfile should write disableCsrfProtection: true when requested");
    Assert(File.ReadAllText(csrfOff.Profile.ConfigPath).Contains("disableCsrfProtection: true"), "config.yaml should contain disableCsrfProtection: true");

    var csrfOn = svc.CreateProfile(new CreateProfileRequest { Name = "CsrfListen", Port = 12512, SourceId = "main", DisableCsrfProtection = false });
    Assert(!csrfOn.Profile.DisableCsrfProtection, "CreateProfile default should keep CSRF enabled (false)");
    // Mark CsrfListen as listen: true
    File.WriteAllText(csrfOn.Profile.ConfigPath, YamlConfigHelper.Patch(File.ReadAllText(csrfOn.Profile.ConfigPath), listen: true));

    // Patching port AND CSRF simultaneously must preserve both changes
    svc.UpdateProfile("CsrfOff", port: 12513, disableCsrfProtection: false);
    var updatedOff = StScanner.FindProfile(store, cfg, "CsrfOff")!;
    Assert(updatedOff.Port == 12513 && !updatedOff.DisableCsrfProtection, "UpdateProfile port+CSRF patch failed");

    // Batch disable skipping listen: true
    var batchOff = svc.SetCsrfProtectionBatch(disableCsrf: true, skipListening: true);
    Assert(StScanner.FindProfile(store, cfg, "CsrfOff")!.DisableCsrfProtection, "Batch disable should turn off local profile CSRF");
    Assert(!StScanner.FindProfile(store, cfg, "CsrfListen")!.DisableCsrfProtection, "Batch disable must skip listen: true profile");
    Assert(batchOff.Any(r => r.TargetId == "CsrfListen" && r.Message.Contains("跳过")), "Batch result should report skipped listen profile");

    // Batch restore all
    svc.SetCsrfProtectionBatch(disableCsrf: false, skipListening: false);
    Assert(!StScanner.FindProfile(store, cfg, "CsrfOff")!.DisableCsrfProtection && !StScanner.FindProfile(store, cfg, "main")!.DisableCsrfProtection, "Batch restore should re-enable CSRF");
    svc.DeleteProfile("CsrfOff", permanent: true);
    svc.DeleteProfile("CsrfListen", permanent: true);

    // 15. 复制导入便携模式
    var (copiedRuntime, copiedBytes) = store.ImportSillyTavern(fakeSt, "copy", useRelativePath: true, excludeBackups: true);
    Assert(copiedRuntime.Valid && copiedRuntime.StMode == "copy" && copiedBytes > 0, "Copy import failed");

    Console.WriteLine("ALL STLauncher.Core TESTS PASSED!");
}
finally
{
    try { Directory.Delete(tempRoot, recursive: true); } catch { }
}

static void Assert(bool cond, string msg)
{
    if (!cond) throw new Exception("ASSERTION FAILED: " + msg);
}
