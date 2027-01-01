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

    // 9. 复制导入便携模式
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
