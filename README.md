<p align="left">
  <img src="src/STLauncher.App/Assets/app-icon-256.png" width="84" alt="ST-Launcher Icon" />
</p>

# ST-Launcher

Minecraft 启动器风格的 **SillyTavern 多 Profile 原生 Windows 启动器**（`C# .NET 9` + `WPF` 单文件 `.exe`，零第三方 NuGet 依赖）。

## 新手 3 分钟上手（只有一个酒馆时怎么用）

1. **绑定酒馆本体**：首次打开会弹出 **3 步初始引导**。选中你电脑上现有的 `SillyTavern` 目录（推荐「引用原目录」，不会修改你的原有存档，也不多占磁盘；想便携打包再选「复制一份」）。
2. **新建第 1 个独立 Profile**：引导第 2 步或主界面点击 **`+ 新建第一个 Profile`** → 填名称（端口自动避开冲突）→ 拓展默认已勾「酒馆助手 + 提示词模板」→ API 选「安全合并」→ 预设可单独选择从哪个档导入 → 按需勾选世界书 / User / 角色卡 → 确认创建。
3. **无黑框启动 & 日常管理**：
   - **`02 托管终端`**：类似 Docker Logs 的只读实时控制台，看输出、筛选错误、复制日志、启停实例都在这里。
   - **`03 批量分发`**：新增预设 / 新 API Key 一键群发给选中或全部 Profile（改前自动备份）。
   - **`04 差异体检`**：SHA-256 哈希脱敏对比各档 `secrets.json` 新旧与缺失预设，一键补齐。
   - **`05 归档箱`**：删除的 Profile 默认先安全移入 `_archived/`，随时可恢复。
   - **随时查看本指南**：点击启动器顶栏右上角 **`?`** 按钮，可打开使用指南或重跑初始引导。

## 架构设计

采用核心逻辑与 UI 解耦的双层结构，方便未来复用 `STLauncher.Core` 构建 Android APK 或其他端：

- **`src/STLauncher.Core`**（纯跨平台 `.NET 9` 类库）：
  - `ConfigStore`：双模式导入 SillyTavern 本体（**引用路径 / 便携复制导入**），支持相对路径存储。
  - `YamlConfigHelper`：保留注释与原格式的 `config.yaml` 解析与原地修改。
  - `StScanner`：自动识别主实例与所有子 Profile，扫描角色卡、世界书（含条目数）、预设（`OpenAI Settings` / `QuickReplies` / `themes`）、拓展（全局 + 用户独立 + `disabledExtensions`）、User/Persona 与脱敏 API 摘要（**零明文**）。
  - `ProcessManager`：Windows 原生 `iphlpapi.dll` `GetExtendedTcpTable` **毫秒级** TCP 端口检测、冲突预警、空闲端口推荐、启动（后台日志 / 独立终端窗口）、重启、停止与日志读取/清理。
  - `AssetSyncService`：新建/克隆/编辑/安全归档删除、批量分发、表单新增 API Key / URL / 模型 / Connection Manager、批量开/关拓展、备份回滚、归档箱恢复、差异体检（SHA-256 哈希比对无明文）。
- **`src/STLauncher.App`**（Windows 原生 WPF `.exe`）：
  - **双工业克制主题（一键切换）**：**A. `Slate Studio`（浅色工业纸灰）** 与 **C. `Graphite Signal`（暗色碳钢高对比）** —— 0–2px 锐利微角、单边 1px 无缝账本、极淡工程点阵、`10px` 斜切角主按钮、方块 `ON/OFF` 机械开关、自定义扁平下拉框与 `DWMWA_WINDOW_CORNER_PREFERENCE` 锐利外框。
  - **Docker 风格只读托管终端（`02 托管终端`）**：后台无黑框拉起 SillyTavern 并自动关闭 `stdin` 防阻塞，实时捕获 `STDOUT` / `STDERR` / `SYS` 输出（ANSI 自动清理、1500 行环形缓冲、关键字筛选、仅看错误、`FOLLOW` 自动滚屏、一键复制/清空，同时落盘 `server.out.log`/`server.err.log`）。
  - 含 **系统托盘**（关窗口默认缩托盘）、**原生文件夹/文件选择弹窗**、8 步新建 Profile 向导（默认勾选酒馆助手 + 提示词模板、预设可单独选择来源 Profile）。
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
