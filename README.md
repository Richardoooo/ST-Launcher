<p align="left">
  <img src="src/STLauncher.App/Assets/app-icon-256.png" width="84" alt="ST-Launcher Icon" />
</p>

# ST-Launcher

**SillyTavern 多 Profile 原生 Windows 启动器**（`C# .NET 9` + `WPF` 单文件 `.exe`，零第三方 NuGet 依赖）。

## 新手 3 分钟上手（只有一个酒馆时怎么用）

1. **绑定酒馆本体**：首次打开会运行交互式箭头引导。前往 `06 导入与设置` 选中现有的 `SillyTavern` 目录（推荐「引用原目录」，不会修改原有存档，也不多占磁盘；想便携打包再选「复制一份」）。
2. **新建第 1 个独立 Profile**：点击左侧 **`+ 新建`** → 填名称（端口自动避开冲突）→ 拓展默认已勾「酒馆助手 + 提示词模板」→ API 选「安全合并」→ 预设可单独选择从哪个档导入 → 按需勾选世界书 / User / 角色卡 → 确认创建。
3. **无黑框启动 & 日常管理**：
   - **`02 托管终端`**：内置只读实时控制台，看输出、筛选错误、复制日志、启停实例都在这里。
   - **`03 批量分发`**：新增预设 / 新 API Key / 独立插件代码与配置（可选 NTFS 目录联接共享）一键群发给选中或全部 Profile，改前自动备份。
   - **`04 差异体检`**：SHA-256 哈希脱敏对比各档 `secrets.json` 新旧、缺失预设及插件版本差异，支持一键同步代码或建立目录联接共享。
   - **`05 归档箱`**：删除的 Profile 默认先安全移入 `_archived/`，随时可恢复。
   - **插件 `[全局 | 独立]` 双向切换与防重复覆盖**：支持在「全局」与「独立」模式之间双向切换——转回「独立」时可选择自动为其他已启用实例保留独立副本、仅在当前实例创建覆盖副本或仅移入当前实例；当同名全局与独立副本共存时自动锁定被覆盖项并防止误操作开关。
   - **自动检查更新**：启动时静默检查 GitHub Releases 最新版本，有新版时顶栏提示，支持一键下载替换更新。
   - **随时查看本指南**：点击启动器顶栏右上角 **`?`** 按钮，可打开使用指南或重跑初始引导。

## 架构设计

采用核心逻辑与 UI 解耦的双层结构，方便未来复用 `STLauncher.Core` 构建 Android APK 或其他端：

- **`src/STLauncher.Core`**（纯跨平台 `.NET 9` 类库）：
  - `ConfigStore`：双模式导入 SillyTavern 本体（**引用路径 / 便携复制导入**），支持相对路径存储。
  - `YamlConfigHelper`：保留注释与原格式的 `config.yaml` 解析与原地修改。
  - `StScanner`：自动识别主实例与所有子 Profile，扫描角色卡、世界书（含条目数）、预设（`OpenAI Settings` / `QuickReplies` / `themes`）、拓展（全局 + 用户独立 + `disabledExtensions`）、User/Persona 与脱敏 API 摘要（**零明文**）。
  - `ProcessManager`：Windows 原生 `iphlpapi.dll` `GetExtendedTcpTable` **毫秒级** TCP 端口检测、冲突预警、空闲端口推荐、启动（后台日志 / 独立终端窗口）、重启、停止与日志读取/清理。
  - `AssetSyncService`：新建/克隆/编辑/安全归档删除、批量分发（含独立插件代码与 `extension_settings` 配置同步）、表单新增 API Key / URL / 模型 / Connection Manager、批量开/关拓展、独立/全局插件转换、NTFS 目录联接（`mklink /J`，免管理员，删除时严格只解除联接不伤源目录）、备份回滚、归档箱恢复、差异体检（SHA-256 哈希比对无明文 + 插件版本漂移检测）。
  - `SafeDirectoryHelper` & `UpdateChecker`：`ReparsePoint` 安全删除/复制/体积计算工具与 GitHub Releases 静默更新检测器。
- **`src/STLauncher.App`**（Windows 原生 WPF `.exe`）：
  - **浅色 / 暗色双主题（一键切换）**：`Slate`（浅色工业纸灰）与 `Graphite`（暗色碳钢高对比） —— 0–2px 锐利微角、单边 1px 无缝账本、极淡工程点阵、`10px` 斜切角主按钮、方块 `ON/OFF` 机械开关、自定义扁平下拉框与 `DWMWA_WINDOW_CORNER_PREFERENCE` 锐利外框。
  - **只读托管终端（`02 托管终端`）**：后台无黑框拉起 SillyTavern 并自动关闭 `stdin` 防阻塞，实时捕获 `STDOUT` / `STDERR` / `SYS` 输出（ANSI 自动清理、1500 行环形缓冲、关键字筛选、仅看错误、`FOLLOW` 自动滚屏、一键复制/清空，同时落盘 `server.out.log`/`server.err.log`）。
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

## 常见问题：多开提示 `Invalid CSRF token`

SillyTavern 默认开启 CSRF 保护（`config.yaml` 中 `disableCsrfProtection: false`）。同一个浏览器访问多个 `127.0.0.1:<端口>` 时，Cookie 会互相覆盖，切回旧页面就会报 `ForbiddenError: Invalid CSRF token`。

- **纯本机使用（`listen: false`）**：可在「编辑」实例、新建向导第 8 步，或 `06 导入与设置` 中关闭 CSRF 保护（重启实例生效）。`02 托管终端` 检测到该报错时也会给出快捷处理提示。
- **对外监听（`listen: true`）**：不建议关闭 CSRF 保护。

## 安全与隐私原则

- 与用户原有 SillyTavern 完全解耦，支持在全新工作区中以「引用路径」或「复制导入」方式接入任意 SillyTavern 本体。
- `secrets.json` API Key 明文**永远不会**写入启动器配置或在 UI / Diff / 报告中回显。
- 批量修改 `settings.json` / `secrets.json` / `config.yaml` 前自动备份至目标档 `_launcher_backups/`（保留最近 15 份），回滚前自动再生成 `pre-restore-*` 快照。
- 主实例 `main` 受保护不可删除，子 Profile 删除默认安全归档至 `_archived/`。
