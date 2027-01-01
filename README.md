# ST-Launcher

Minecraft 启动器（PCL2）风格的 **SillyTavern 多 Profile 原生 Windows 启动器**（`C# .NET 9` + `WPF` 单文件 `.exe`，零第三方 NuGet 依赖）。

## 架构设计

采用核心逻辑与 UI 解耦的双层结构，方便未来复用 `STLauncher.Core` 构建 Android APK 或其他端：

- **`src/STLauncher.Core`**（纯跨平台 `.NET 9` 类库）：
  - `ConfigStore`：双模式导入 SillyTavern 本体（**引用路径 / 便携复制导入**），支持相对路径存储。
  - `YamlConfigHelper`：保留注释与原格式的 `config.yaml` 解析与原地修改。
  - `StScanner`：自动识别主实例与所有子 Profile，扫描角色卡、世界书（含条目数）、预设（`OpenAI Settings` / `QuickReplies` / `themes`）、拓展（全局 + 用户独立 + `disabledExtensions`）、User/Persona 与脱敏 API 摘要（**零明文**）。
  - `ProcessManager`：Windows 原生 `iphlpapi.dll` `GetExtendedTcpTable` **毫秒级** TCP 端口检测、冲突预警、空闲端口推荐、启动（后台日志 / 独立终端窗口）、重启、停止与日志读取/清理。
  - `AssetSyncService`：新建/克隆/编辑/安全归档删除、批量分发、表单新增 API Key / URL / 模型 / Connection Manager、批量开/关拓展、备份回滚、归档箱恢复、差异体检（SHA-256 哈希比对无明文）。
- **`src/STLauncher.App`**（Windows 原生 WPF `.exe`）：
  - 深炭黑 + 翡翠绿桌面 UI，含 **系统托盘**（关窗口默认缩托盘）、**原生文件夹/文件选择弹窗**、8 步新建 Profile 向导（默认勾选酒馆助手 + 提示词模板、预设可单独选择来源 Profile）。
- **`tests/STLauncher.Core.Tests`**：纯合成隔离环境自动化测试。

## 构建与运行

需要 `.NET 9 SDK`（Windows 运行时已装 .NET 9 Desktop Runtime 即可免依赖双击运行）：

```powershell
# 运行核心库测试
dotnet run --project tests/STLauncher.Core.Tests

# 编译调试版本
dotnet build STLauncher.sln

# 发布轻量 Windows .exe（框架依赖）
dotnet publish src/STLauncher.App -c Release -r win-x64 --no-self-contained -o publish/win-x64
```

## 安全与隐私原则

- 与用户原有 SillyTavern 完全解耦，支持在全新工作区中以「引用路径」或「复制导入」方式接入任意 SillyTavern 本体。
- `secrets.json` API Key 明文**永远不会**写入启动器配置或在 UI / Diff / 报告中回显。
- 批量修改 `settings.json` / `secrets.json` / `config.yaml` 前自动备份至目标档 `_launcher_backups/`（保留最近 15 份），回滚前自动再生成 `pre-restore-*` 快照。
- 主实例 `main` 受保护不可删除，子 Profile 删除默认安全归档至 `_archived/`。
