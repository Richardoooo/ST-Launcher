using System.Drawing;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using STLauncher.Core;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using MessageBox = System.Windows.MessageBox;
using Orientation = System.Windows.Controls.Orientation;
using PasswordBox = System.Windows.Controls.PasswordBox;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;

namespace STLauncher.App;

public partial class MainWindow : Window
{
    private readonly ConfigStore _store = new();
    private readonly AssetSyncService _svc;
    private readonly ProcessManager _pm = new();
    private readonly DispatcherTimer _pollTimer;
    private NotifyIcon? _trayIcon;
    private bool _exiting;

    private LauncherConfig _cfg = new();
    private StRuntimeInfo _runtime = new();
    private List<ProfileInfo> _profiles = [];
    private List<UnmanagedStProcess> _unmanaged = [];
    private int _suggestedPort = 12346;

    private string _activeView = "instances";
    private string? _selectedId;
    private string _activeTab = "extensions";
    private readonly HashSet<string> _startingIds = new(StringComparer.OrdinalIgnoreCase);

    // 批量分发状态
    private string _bcMode = "sync"; // "sync" | "upload" | "quickApi" | "extBatch"
    private string _bcSourceId = "main";
    private readonly HashSet<string> _bcTargets = new(StringComparer.OrdinalIgnoreCase);
    private bool _bcSyncApi;
    private string _bcApiMode = "merge";
    private readonly HashSet<string> _bcPresets = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _bcWorlds = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _bcChars = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _bcPersonas = new(StringComparer.OrdinalIgnoreCase);
    private string _bcReport = string.Empty;
    private string _bcUploadCategory = "preset";
    private string _bcUploadPath = string.Empty;
    private string _qaProvider = "api_key_custom";
    private string _qaLabel = string.Empty;
    private string _qaUrl = string.Empty;
    private string _qaModel = string.Empty;
    private string _qaCmName = string.Empty;
    private bool _qaActive;
    private readonly Dictionary<string, string> _extBatch = new(StringComparer.OrdinalIgnoreCase);

    // 差异体检状态
    private string _diffBaseId = "main";
    private string _diffTargetId = string.Empty;
    private ProfileDiff? _lastDiff;

    public MainWindow()
    {
        InitializeComponent();
        _svc = new AssetSyncService(_store);
        InitTrayIcon();

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _pollTimer.Tick += (_, _) =>
        {
            RefreshRuntimeOnly();
        };

        Loaded += (_, _) =>
        {
            RefreshAll();
            _pollTimer.Start();
        };
        Closing += (_, e) =>
        {
            if (!_exiting && _cfg.MinimizeToTray)
            {
                e.Cancel = true;
                Hide();
                _trayIcon?.ShowBalloonTip(1500, "ST-Launcher", "已最小化到系统托盘，右键图标可快速管理或退出。", ToolTipIcon.Info);
            }
            else
            {
                _pollTimer.Stop();
                if (_trayIcon is not null) { _trayIcon.Visible = false; _trayIcon.Dispose(); }
            }
        };
    }

    private void InitTrayIcon()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("打开 ST-Launcher", null, (_, _) => Dispatcher.Invoke(RestoreFromTray));
        menu.Items.Add("停止所有运行中酒馆", null, async (_, _) => await StopAllRunningAsync());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("完全退出", null, (_, _) => Dispatcher.Invoke(() => { _exiting = true; Close(); }));

        _trayIcon = new NotifyIcon
        {
            Text = "ST-Launcher · SillyTavern 启动器",
            Icon = SystemIcons.Application,
            ContextMenuStrip = menu,
            Visible = true,
        };
        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(RestoreFromTray);
    }

    private void RestoreFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private async Task StopAllRunningAsync()
    {
        foreach (var p in _profiles.Where(x => x.Runtime.Running && x.Runtime.Pid.HasValue).ToList())
        {
            await _pm.StopAsync(p.Runtime.Pid!.Value);
        }
        Dispatcher.Invoke(RefreshAll);
    }

    private void SetStatus(string msg) => TxtStatusBar.Text = $"{DateTime.Now:HH:mm:ss}  {msg}";

    private void RefreshAll()
    {
        _cfg = _store.Load();
        _runtime = _store.GetStRuntimeInfo(_cfg);
        var scanned = StScanner.ScanAllProfiles(_store, _cfg);
        var matched = _pm.RefreshRuntime(scanned);
        _profiles = matched.Profiles;
        _unmanaged = matched.UnmanagedProcs;
        try { _suggestedPort = ProcessManager.FindNextAvailablePort(_profiles, _cfg.PortRangeStart, _cfg.PortRangeEnd); }
        catch { _suggestedPort = _cfg.PortRangeStart; }

        if (_selectedId is null || !_profiles.Any(p => p.Id == _selectedId))
            _selectedId = _profiles.FirstOrDefault()?.Id;
        if (!_profiles.Any(p => p.Id == _bcSourceId))
            _bcSourceId = _profiles.FirstOrDefault()?.Id ?? "main";
        if (!_profiles.Any(p => p.Id == _diffBaseId))
            _diffBaseId = _profiles.FirstOrDefault()?.Id ?? "main";

        RenderTopbarAndSidebar();
        RenderActiveView();
    }

    private void RefreshRuntimeOnly()
    {
        var matched = _pm.RefreshRuntime(_profiles);
        _unmanaged = matched.UnmanagedProcs;
        RenderTopbarAndSidebar();
    }

    private void RenderTopbarAndSidebar()
    {
        TxtStVersion.Text = _runtime.Valid
            ? $"ST v{_runtime.Version ?? "?"} · {(_runtime.StMode == "copy" ? "便携副本" : "引用本体")}"
            : "⚠ 未绑定有效酒馆本体";
        TxtSuggestedPort.Text = $"空闲推荐: :{_suggestedPort}";
        TxtProfileCount.Text = _profiles.Count.ToString();

        // 导航高亮
        foreach (var (btn, tag) in new[] { (NavInstances, "instances"), (NavBroadcast, "broadcast"), (NavDiff, "diff"), (NavArchives, "archives"), (NavSettings, "settings") })
        {
            var active = _activeView == tag;
            btn.Background = active ? (Brush)FindResource("AccentSoftBrush") : Brushes.Transparent;
            btn.Foreground = active ? Dialogs.BrushFromHex("#6EE7B7") : (Brush)FindResource("TextSubBrush");
            btn.BorderBrush = active ? Dialogs.BrushFromHex("#4410B981") : Brushes.Transparent;
        }

        // 顶栏监听端口条
        PortsStripPanel.Children.Clear();
        PortsStripPanel.Children.Add(new TextBlock
        {
            Text = $"运行中端口 ({_profiles.Count(p => p.Runtime.Running) + _unmanaged.Count})",
            FontSize = 11.5,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
        });
        var runningList = _profiles.Where(p => p.Runtime.Running).ToList();
        if (runningList.Count == 0 && _unmanaged.Count == 0)
        {
            PortsStripPanel.Children.Add(new TextBlock { Text = "当前没有运行中的酒馆实例", FontSize = 12, Foreground = (Brush)FindResource("TextMutedBrush"), VerticalAlignment = VerticalAlignment.Center });
        }
        else
        {
            foreach (var rp in runningList)
            {
                var chip = new Button
                {
                    Content = $"● {rp.DisplayName} :{rp.Runtime.ActivePort} ({(rp.Runtime.Source == "launcher" ? "启动器" : "外部终端")})",
                    Background = (Brush)FindResource("AccentSoftBrush"),
                    BorderBrush = Dialogs.BrushFromHex("#6610B981"),
                    BorderThickness = new Thickness(1),
                    Foreground = Dialogs.BrushFromHex("#A7F3D0"),
                    FontSize = 11.5,
                    Padding = new Thickness(9, 3, 9, 3),
                    Margin = new Thickness(0, 2, 6, 2),
                    Cursor = System.Windows.Input.Cursors.Hand,
                };
                chip.Click += (_, _) => { _selectedId = rp.Id; _activeView = "instances"; RenderTopbarAndSidebar(); RenderActiveView(); };
                PortsStripPanel.Children.Add(chip);
            }
            foreach (var o in _unmanaged)
            {
                PortsStripPanel.Children.Add(new Border
                {
                    Background = (Brush)FindResource("AmberSoftBrush"),
                    BorderBrush = Dialogs.BrushFromHex("#66F59E0B"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(99),
                    Padding = new Thickness(9, 3, 9, 3),
                    Margin = new Thickness(0, 2, 6, 2),
                    Child = new TextBlock { Text = $"● 未托管 ST PID {o.Pid}", FontSize = 11.5, Foreground = Dialogs.BrushFromHex("#FDE68A") },
                });
            }
        }

        // 左侧实例列表
        ProfileListPanel.Children.Clear();
        var kw = TxtProfileSearch.Text.Trim();
        var filtered = _profiles.Where(p => string.IsNullOrEmpty(kw)
            || p.DisplayName.Contains(kw, StringComparison.OrdinalIgnoreCase)
            || p.Id.Contains(kw, StringComparison.OrdinalIgnoreCase)
            || p.Port.ToString().Contains(kw)).ToList();

        foreach (var p in filtered)
        {
            var isSelected = _activeView == "instances" && p.Id == _selectedId;
            var card = new Border
            {
                Background = isSelected ? Dialogs.BrushFromHex("#2610B981") : Dialogs.BrushFromHex("#0AFFFFFF"),
                BorderBrush = isSelected ? Dialogs.BrushFromHex("#7710B981") : Brushes.Transparent,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(9, 8, 9, 8),
                Margin = new Thickness(0, 0, 0, 5),
                Cursor = System.Windows.Input.Cursors.Hand,
            };
            var dp = new DockPanel();
            var icon = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(8),
                Background = Dialogs.BrushFromHex(p.Color),
                Margin = new Thickness(0, 0, 10, 0),
                Child = new TextBlock
                {
                    Text = (p.DisplayName.Length > 0 ? p.DisplayName[..1] : "?").ToUpperInvariant(),
                    FontWeight = FontWeights.ExtraBold,
                    Foreground = Brushes.White,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            dp.Children.Add(icon);
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock
            {
                Text = p.IsMain ? $"{p.DisplayName}  [MAIN]" : p.DisplayName,
                FontWeight = FontWeights.SemiBold,
                FontSize = 13,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var statusColor = p.Runtime.Running ? "#6EE7B7" : (p.Runtime.Conflicts.Count > 0 ? "#FBBF24" : "#9AA8BD");
            var statusText = p.Runtime.Running
                ? $"● :{p.Runtime.ActivePort} {(p.Runtime.Source == "launcher" ? "运行中" : "外部运行")}"
                : $"○ :{p.Port}{(p.Runtime.Conflicts.Count > 0 ? " 冲突" : "")}";
            info.Children.Add(new TextBlock { Text = statusText, FontSize = 11.5, FontFamily = new System.Windows.Media.FontFamily("Consolas"), Foreground = Dialogs.BrushFromHex(statusColor) });
            dp.Children.Add(info);
            card.Child = dp;
            card.MouseLeftButtonUp += (_, _) =>
            {
                _selectedId = p.Id;
                _activeView = "instances";
                RenderTopbarAndSidebar();
                RenderActiveView();
            };
            ProfileListPanel.Children.Add(card);
        }
    }

    private void RenderActiveView()
    {
        MainContentPanel.Children.Clear();
        switch (_activeView)
        {
            case "instances": RenderInstancesView(); break;
            case "broadcast": RenderBroadcastView(); break;
            case "diff": RenderDiffView(); break;
            case "archives": RenderArchivesView(); break;
            case "settings": RenderSettingsView(); break;
        }
    }

    // ==================== 视图 1：实例总览 ====================

    private void RenderInstancesView()
    {
        var p = _profiles.FirstOrDefault(x => x.Id == _selectedId);
        if (p is null)
        {
            var empty = new Border { Style = (Style)FindResource("CardBorder") };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = "尚未接入有效的 SillyTavern 本体", FontSize = 18, FontWeight = FontWeights.Bold });
            sp.Children.Add(new TextBlock { Text = "请先点击左侧「导入与设置」，选择或导入一个 SillyTavern 目录喵。", Foreground = (Brush)FindResource("TextSubBrush"), Margin = new Thickness(0, 6, 0, 14) });
            var go = new Button { Content = "前往导入与设置", Style = (Style)FindResource("PrimaryBtn"), HorizontalAlignment = System.Windows.HorizontalAlignment.Left };
            go.Click += (_, _) => { _activeView = "settings"; RenderTopbarAndSidebar(); RenderActiveView(); };
            sp.Children.Add(go);
            empty.Child = sp;
            MainContentPanel.Children.Add(empty);
            return;
        }

        ProfileAssets assets;
        try { assets = StScanner.ScanProfileAssets(_store, _cfg, p.Id); }
        catch (Exception ex) { MainContentPanel.Children.Add(new TextBlock { Text = $"扫描失败：{ex.Message}", Foreground = Dialogs.BrushFromHex("#FB7185") }); return; }

        // Hero 启动卡片
        var hero = new Border
        {
            Background = Dialogs.BrushFromHex("#162235"),
            BorderBrush = (Brush)FindResource("BorderBrushStrong"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(22),
            Margin = new Thickness(0, 0, 0, 14),
        };
        var heroStack = new StackPanel();
        var topDock = new DockPanel();
        var cta = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (p.Runtime.Running)
        {
            var openBtn = MakeBtn("↗ 打开酒馆", "CyanBtn", 0, 18, 10);
            openBtn.Click += (_, _) => SafeRun(() => ProcessManager.OpenBrowser(p.Runtime.Url));
            var restartBtn = MakeBtn("↻ 重启", "BaseBtn", 8, 14, 10);
            restartBtn.Click += async (_, _) => await RestartProfileAsync(p);
            var stopBtn = MakeBtn("■ 停止", "DangerBtn", 8, 18, 10);
            stopBtn.Click += async (_, _) => await StopProfileAsync(p);
            cta.Children.Add(openBtn);
            cta.Children.Add(restartBtn);
            cta.Children.Add(stopBtn);
        }
        else
        {
            var isStarting = _startingIds.Contains(p.Id);
            var startBtn = MakeBtn(isStarting ? "⏳ 启动中…" : "▶ 一键启动", "PrimaryBtn", 0, 26, 11);
            startBtn.FontSize = 14.5;
            startBtn.IsEnabled = !isStarting;
            startBtn.Click += async (_, _) => await StartProfileAsync(p);
            cta.Children.Add(startBtn);
        }
        DockPanel.SetDock(cta, Dock.Right);
        topDock.Children.Add(cta);

        var idStack = new StackPanel { Orientation = Orientation.Horizontal };
        idStack.Children.Add(new Border
        {
            Width = 56,
            Height = 56,
            CornerRadius = new CornerRadius(13),
            Background = Dialogs.BrushFromHex(p.Color),
            Margin = new Thickness(0, 0, 15, 0),
            Child = new TextBlock { Text = (p.DisplayName.Length > 0 ? p.DisplayName[..1] : "?").ToUpperInvariant(), FontSize = 22, FontWeight = FontWeights.ExtraBold, Foreground = Brushes.White, HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        });
        var titleSp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titleSp.Children.Add(new TextBlock
        {
            Text = $"{p.DisplayName}  :{(p.Runtime.Running ? p.Runtime.ActivePort : p.Port)}{(p.Runtime.Running ? $"  (运行中 · PID {p.Runtime.Pid})" : "  (未启动)")}",
            FontSize = 20,
            FontWeight = FontWeights.Bold,
        });
        if (!string.IsNullOrWhiteSpace(p.Note))
            titleSp.Children.Add(new TextBlock { Text = p.Note, Foreground = (Brush)FindResource("TextSubBrush"), Margin = new Thickness(0, 2, 0, 0) });
        titleSp.Children.Add(new TextBlock { Text = p.ProfileDir, FontSize = 11.5, FontFamily = new System.Windows.Media.FontFamily("Consolas"), Foreground = (Brush)FindResource("TextMutedBrush"), Margin = new Thickness(0, 3, 0, 0) });
        idStack.Children.Add(titleSp);
        topDock.Children.Add(idStack);
        heroStack.Children.Add(topDock);

        if (p.Runtime.Conflicts.Count > 0)
        {
            foreach (var c in p.Runtime.Conflicts)
            {
                heroStack.Children.Add(new Border
                {
                    Background = (Brush)FindResource("AmberSoftBrush"),
                    BorderBrush = Dialogs.BrushFromHex("#66F59E0B"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(12, 8, 12, 8),
                    Margin = new Thickness(0, 12, 0, 0),
                    Child = new TextBlock { Text = $"⚠ 端口冲突：{c.Message}", Foreground = Dialogs.BrushFromHex("#FDE68A"), FontSize = 12.5 },
                });
            }
        }

        // 操作栏
        var bar = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        var leftActs = new WrapPanel();
        var editBtn = MakeBtn("✎ 编辑 / 改端口", "BaseBtn", 0, 10, 5);
        editBtn.Click += (_, _) => { if (Dialogs.ShowEditDialog(this, p, _svc, _profiles)) { SetStatus($"已更新「{p.DisplayName}」"); RefreshAll(); } };
        var cloneBtn = MakeBtn("⧉ 克隆档", "BaseBtn", 6, 10, 5);
        cloneBtn.Click += (_, _) => { var c = Dialogs.ShowCloneDialog(this, p, _svc, _suggestedPort); if (c is not null) { _selectedId = c.Id; SetStatus($"已克隆「{c.DisplayName}」"); RefreshAll(); } };
        var bkBtn = MakeBtn("🛡 备份 / 回滚", "BaseBtn", 6, 10, 5);
        bkBtn.Click += (_, _) => Dialogs.ShowBackupsDialog(this, p, _svc, RefreshAll);
        var logBtn = MakeBtn("▤ 日志", "BaseBtn", 6, 10, 5);
        logBtn.Click += (_, _) => Dialogs.ShowLogsDialog(this, p, _runtime.StDir);
        var batBtn = MakeBtn("📄 生成启动脚本", "BaseBtn", 6, 10, 5);
        batBtn.Click += (_, _) => SafeRun(() => { var path = _svc.GenerateLaunchBatFile(p.Id); SetStatus($"已生成 {path}"); MessageBox.Show(this, $"启动脚本已生成：\n{path}", "成功", MessageBoxButton.OK, MessageBoxImage.Information); });
        var dirBtn = MakeBtn("📁 打开目录", "BaseBtn", 6, 10, 5);
        dirBtn.Click += (_, _) => SafeRun(() => ProcessManager.OpenFolder(p.ProfileDir));
        leftActs.Children.Add(editBtn); leftActs.Children.Add(cloneBtn); leftActs.Children.Add(bkBtn);
        leftActs.Children.Add(logBtn); leftActs.Children.Add(batBtn); leftActs.Children.Add(dirBtn);
        bar.Children.Add(leftActs);

        if (p.IsMain)
        {
            var prot = new TextBlock { Text = "主实例受保护不可删除", FontSize = 11.5, Foreground = (Brush)FindResource("TextMutedBrush"), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(prot, Dock.Right);
            bar.Children.Add(prot);
        }
        else
        {
            var delBtn = MakeBtn("🗑 删除 / 归档", "DangerBtn", 8, 10, 5);
            delBtn.Click += (_, _) =>
            {
                if (p.Runtime.Running) { MessageBox.Show(this, "该实例正在运行，请先停止后再删除。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
                var (ok, perm) = Dialogs.ShowDeleteDialog(this, p);
                if (!ok) return;
                SafeRun(() => { _svc.DeleteProfile(p.Id, perm); _selectedId = null; SetStatus(perm ? $"已彻底删除「{p.DisplayName}」" : $"已归档「{p.DisplayName}」"); RefreshAll(); });
            };
            DockPanel.SetDock(delBtn, Dock.Right);
            bar.Children.Add(delBtn);
        }
        heroStack.Children.Add(bar);
        hero.Child = heroStack;
        MainContentPanel.Children.Add(hero);

        // 6 张统计卡片
        var statsGrid = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        for (var i = 0; i < 6; i++) statsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var stats = new (string Key, string Label, int Val)[]
        {
            ("extensions", "已启用拓展", assets.Extensions.Count(e => e.Enabled)),
            ("characters", "角色卡", assets.Characters.Count),
            ("worlds", "世界书", assets.Worlds.Count),
            ("presets", "预设 (OAI)", assets.Presets.Count),
            ("personas", "User (笑脸)", assets.Personas.Count),
            ("api", "API 密钥数", assets.Api.TotalKeys),
        };
        for (var i = 0; i < stats.Length; i++)
        {
            var st = stats[i];
            var active = _activeTab == st.Key;
            var card = new Border
            {
                Background = active ? (Brush)FindResource("BgCardBrush") : (Brush)FindResource("BgPanelBrush"),
                BorderBrush = active ? Dialogs.BrushFromHex("#6610B981") : (Brush)FindResource("BorderBrushSubtle"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(13, 10, 13, 10),
                Margin = new Thickness(i == 0 ? 0 : 8, 0, 0, 0),
                Cursor = System.Windows.Input.Cursors.Hand,
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = st.Label, FontSize = 11.5, Foreground = (Brush)FindResource("TextSubBrush") },
                        new TextBlock { Text = st.Val.ToString(), FontSize = 21, FontWeight = FontWeights.Bold, FontFamily = new System.Windows.Media.FontFamily("Consolas"), Margin = new Thickness(0, 2, 0, 0) },
                    }
                }
            };
            card.MouseLeftButtonUp += (_, _) => { _activeTab = st.Key; RenderActiveView(); };
            Grid.SetColumn(card, i);
            statsGrid.Children.Add(card);
        }
        MainContentPanel.Children.Add(statsGrid);

        // 详情面板
        var panel = new Border { Style = (Style)FindResource("CardBorder") };
        var pStack = new StackPanel();
        var tabsBar = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        foreach (var (k, label) in new[] { ("extensions", "拓展管理"), ("characters", "角色卡"), ("worlds", "世界书"), ("presets", "预设"), ("personas", "User / Persona"), ("api", "API 概览") })
        {
            var isAct = _activeTab == k;
            var tb = new Button
            {
                Content = label,
                Padding = new Thickness(13, 6, 13, 6),
                Margin = new Thickness(0, 0, 6, 0),
                Background = isAct ? (Brush)FindResource("AccentSoftBrush") : Brushes.Transparent,
                Foreground = isAct ? Dialogs.BrushFromHex("#6EE7B7") : (Brush)FindResource("TextSubBrush"),
                BorderBrush = isAct ? Dialogs.BrushFromHex("#5510B981") : (Brush)FindResource("BorderBrushSubtle"),
                BorderThickness = new Thickness(1),
                Cursor = System.Windows.Input.Cursors.Hand,
            };
            tb.Click += (_, _) => { _activeTab = k; RenderActiveView(); };
            tabsBar.Children.Add(tb);
        }
        pStack.Children.Add(tabsBar);
        pStack.Children.Add(BuildTabContent(p, assets));
        panel.Child = pStack;
        MainContentPanel.Children.Add(panel);
    }

    private UIElement BuildTabContent(ProfileInfo p, ProfileAssets assets)
    {
        var stack = new StackPanel();
        switch (_activeTab)
        {
            case "extensions":
                if (assets.Extensions.Count == 0) stack.Children.Add(EmptyText("未检测到拓展（在酒馆 public/scripts/extensions/third-party 或档内 extensions 目录放置后即可识别）。"));
                foreach (var ext in assets.Extensions)
                {
                    var row = MakeListRow();
                    var dp = new DockPanel();
                    var chk = new CheckBox { Content = ext.Enabled ? "已启用" : "已禁用", IsChecked = ext.Enabled, VerticalAlignment = VerticalAlignment.Center };
                    chk.Click += (_, _) =>
                    {
                        var disabled = assets.Extensions.Where(e => !e.Enabled).Select(e => e.DisableKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
                        if (chk.IsChecked == true) disabled.Remove(ext.DisableKey);
                        else disabled.Add(ext.DisableKey);
                        SafeRun(() => { _svc.UpdateProfile(p.Id, disabledExtensions: disabled); SetStatus($"已切换「{ext.DisplayName}」开关（重启该实例生效）"); RenderActiveView(); });
                    };
                    DockPanel.SetDock(chk, Dock.Right);
                    dp.Children.Add(chk);
                    dp.Children.Add(new StackPanel
                    {
                        Children =
                        {
                            new TextBlock { Text = $"{ext.DisplayName}  {(string.IsNullOrEmpty(ext.Version) ? "" : $"v{ext.Version}")}  [{(ext.Scope == "global" ? "全局" : "独立")}]", FontWeight = FontWeights.SemiBold },
                            new TextBlock { Text = ext.Id, FontSize = 11.5, FontFamily = new System.Windows.Media.FontFamily("Consolas"), Foreground = (Brush)FindResource("TextMutedBrush") },
                        }
                    });
                    row.Child = dp;
                    stack.Children.Add(row);
                }
                break;

            case "characters":
                if (assets.Characters.Count == 0) stack.Children.Add(EmptyText("暂无角色卡"));
                else
                {
                    var wp = new WrapPanel();
                    foreach (var c in assets.Characters)
                    {
                        var card = new Border { Width = 240, Background = (Brush)FindResource("BgCardBrush"), BorderBrush = (Brush)FindResource("BorderBrushSubtle"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9), Padding = new Thickness(9), Margin = new Thickness(0, 0, 8, 8) };
                        var sp = new StackPanel { Orientation = Orientation.Horizontal };
                        if (c.IsImage) sp.Children.Add(MakeThumb(c.FullPath, 42, 56));
                        sp.Children.Add(new StackPanel
                        {
                            Margin = new Thickness(10, 0, 0, 0),
                            VerticalAlignment = VerticalAlignment.Center,
                            Children =
                            {
                                new TextBlock { Text = c.Name, FontWeight = FontWeights.SemiBold, MaxWidth = 165, TextTrimming = TextTrimming.CharacterEllipsis },
                                new TextBlock { Text = $"{c.Size / 1024.0:F1} KB", FontSize = 11.5, Foreground = (Brush)FindResource("TextMutedBrush") },
                            }
                        });
                        card.Child = sp;
                        wp.Children.Add(card);
                    }
                    stack.Children.Add(wp);
                }
                break;

            case "worlds":
                if (assets.Worlds.Count == 0) stack.Children.Add(EmptyText("暂无世界书"));
                foreach (var w in assets.Worlds)
                {
                    var r = MakeListRow();
                    r.Child = new DockPanel
                    {
                        Children =
                        {
                            new TextBlock { Text = $"{w.EntryCount} 条目 · {w.Size / 1024.0:F1} KB", FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 11.5, Foreground = (Brush)FindResource("TextSubBrush"), VerticalAlignment = VerticalAlignment.Center }.Apply(el => DockPanel.SetDock(el, Dock.Right)),
                            new TextBlock { Text = $"📘  {w.Name}", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                        }
                    };
                    stack.Children.Add(r);
                }
                break;

            case "presets":
                if (assets.Presets.Count == 0) stack.Children.Add(EmptyText("暂无 OpenAI Settings 预设"));
                foreach (var x in assets.Presets)
                {
                    var r = MakeListRow();
                    r.Child = new DockPanel
                    {
                        Children =
                        {
                            new TextBlock { Text = $"{x.Size / 1024.0:F1} KB", FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 11.5, Foreground = (Brush)FindResource("TextSubBrush"), VerticalAlignment = VerticalAlignment.Center }.Apply(el => DockPanel.SetDock(el, Dock.Right)),
                            new TextBlock { Text = $"🎛  {x.Name}", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                        }
                    };
                    stack.Children.Add(r);
                }
                break;

            case "personas":
                if (assets.Personas.Count == 0) stack.Children.Add(EmptyText("暂无 User / Persona（笑脸）"));
                else
                {
                    var wp = new WrapPanel();
                    foreach (var u in assets.Personas)
                    {
                        var card = new Border { Width = 240, Background = (Brush)FindResource("BgCardBrush"), BorderBrush = (Brush)FindResource("BorderBrushSubtle"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9), Padding = new Thickness(9), Margin = new Thickness(0, 0, 8, 8) };
                        var sp = new StackPanel { Orientation = Orientation.Horizontal };
                        if (u.HasAvatarFile) sp.Children.Add(MakeThumb(u.FullAvatarPath, 46, 46));
                        sp.Children.Add(new StackPanel
                        {
                            Margin = new Thickness(10, 0, 0, 0),
                            VerticalAlignment = VerticalAlignment.Center,
                            Children =
                            {
                                new TextBlock { Text = u.IsDefault ? $"{u.Name} [默认]" : u.Name, FontWeight = FontWeights.SemiBold, MaxWidth = 160, TextTrimming = TextTrimming.CharacterEllipsis },
                                new TextBlock { Text = !string.IsNullOrEmpty(u.Title) ? u.Title : $"{u.DescLength} 字描述", FontSize = 11.5, Foreground = (Brush)FindResource("TextMutedBrush"), MaxWidth = 160, TextTrimming = TextTrimming.CharacterEllipsis },
                            }
                        });
                        card.Child = sp;
                        wp.Children.Add(card);
                    }
                    stack.Children.Add(wp);
                }
                break;

            case "api":
                var a = assets.Api;
                stack.Children.Add(new TextBlock
                {
                    Text = $"主 API：{a.MainApi}   |   Source：{a.ChatCompletionSource}   |   模型：{a.CustomModel}   |   密钥总数：{a.TotalKeys}\nCustom URL：{a.CustomUrl}",
                    FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                    FontSize = 12,
                    LineHeight = 22,
                    Foreground = (Brush)FindResource("TextSubBrush"),
                    Margin = new Thickness(0, 0, 0, 12),
                });
                stack.Children.Add(new TextBlock { Text = "secrets.json 键摘要（已脱敏，不展示任何明文）", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
                foreach (var pr in a.Providers)
                {
                    var r = MakeListRow();
                    r.Child = new DockPanel
                    {
                        Children =
                        {
                            new TextBlock { Text = $"{pr.Count} 条 · {string.Join(", ", pr.Labels.Take(4))}", FontSize = 11.5, Foreground = (Brush)FindResource("TextSubBrush"), VerticalAlignment = VerticalAlignment.Center }.Apply(el => DockPanel.SetDock(el, Dock.Right)),
                            new TextBlock { Text = pr.Provider, FontFamily = new System.Windows.Media.FontFamily("Consolas"), VerticalAlignment = VerticalAlignment.Center },
                        }
                    };
                    stack.Children.Add(r);
                }
                if (a.Providers.Count == 0) stack.Children.Add(EmptyText("未检测到 API 密钥"));
                break;
        }
        return stack;
    }

    // ==================== 视图 2：批量分发 ====================

    private void RenderBroadcastView()
    {
        var head = new Border { Style = (Style)FindResource("CardBorder"), Margin = new Thickness(0, 0, 0, 14) };
        var headDp = new DockPanel();
        var modes = new WrapPanel();
        foreach (var (m, label) in new[] { ("sync", "从 Profile 同步"), ("upload", "选本机文件群发"), ("quickApi", "新增 API / 连接"), ("extBatch", "批量开/关拓展") })
        {
            var mb = MakeBtn(label, _bcMode == m ? "PrimaryBtn" : "BaseBtn", 6, 11, 6);
            mb.Click += (_, _) => { _bcMode = m; RenderActiveView(); };
            modes.Children.Add(mb);
        }
        DockPanel.SetDock(modes, Dock.Right);
        headDp.Children.Add(modes);
        headDp.Children.Add(new StackPanel
        {
            Children =
            {
                new TextBlock { Text = "批量分发中心", FontSize = 18, FontWeight = FontWeights.Bold },
                new TextBlock { Text = "往多个或全部 Profile 推送预设、API（自动备份+去重）、世界书、角色卡、User 或拓展开关。", Foreground = (Brush)FindResource("TextSubBrush"), FontSize = 12.5 },
            }
        });
        head.Child = headDp;
        MainContentPanel.Children.Add(head);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.6, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var leftCard = new Border { Style = (Style)FindResource("CardBorder") };
        var leftSp = new StackPanel();
        ProfileAssets? srcAssets = null;
        if (_profiles.Any(p => p.Id == _bcSourceId))
        {
            try { srcAssets = StScanner.ScanProfileAssets(_store, _cfg, _bcSourceId); } catch { }
        }

        if (_bcMode == "sync" && srcAssets is not null)
        {
            leftSp.Children.Add(MakeFieldLabel("源 Profile"));
            var combo = new ComboBox { Style = (Style)FindResource("DarkComboBox"), Margin = new Thickness(0, 0, 0, 10) };
            foreach (var pr in _profiles) combo.Items.Add(new ComboBoxItem { Content = $"{pr.DisplayName} (:{pr.Port})", Tag = pr.Id, IsSelected = pr.Id == _bcSourceId });
            combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is ComboBoxItem ci && ci.Tag is string id) { _bcSourceId = id; _bcTargets.Remove(id); _bcPresets.Clear(); _bcWorlds.Clear(); _bcChars.Clear(); _bcPersonas.Clear(); RenderActiveView(); } };
            leftSp.Children.Add(combo);

            var apiChk = new CheckBox { Content = $"同步 API 与 secrets.json（源含 {srcAssets.Api.TotalKeys} 条密钥）", IsChecked = _bcSyncApi, Margin = new Thickness(0, 0, 0, 8) };
            apiChk.Checked += (_, _) => { _bcSyncApi = true; RenderActiveView(); };
            apiChk.Unchecked += (_, _) => { _bcSyncApi = false; RenderActiveView(); };
            leftSp.Children.Add(apiChk);
            if (_bcSyncApi)
            {
                var mp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(18, 0, 0, 10) };
                var r1 = new RadioButton { Content = "安全合并", IsChecked = _bcApiMode == "merge", Margin = new Thickness(0, 0, 14, 0) };
                var r2 = new RadioButton { Content = "覆盖（自动备份）", IsChecked = _bcApiMode == "overwrite" };
                r1.Checked += (_, _) => _bcApiMode = "merge"; r2.Checked += (_, _) => _bcApiMode = "overwrite";
                mp.Children.Add(r1); mp.Children.Add(r2); leftSp.Children.Add(mp);
            }
            AddMiniCheckGroup(leftSp, "预设 (OpenAI Settings)", srcAssets.Presets.Select(x => (x.FileName, x.Name)), _bcPresets);
            AddMiniCheckGroup(leftSp, "世界书", srcAssets.Worlds.Select(x => (x.FileName, x.Name)), _bcWorlds);
            AddMiniCheckGroup(leftSp, "角色卡", srcAssets.Characters.Select(x => (x.FileName, x.Name)), _bcChars);
            AddMiniCheckGroup(leftSp, "User / Persona", srcAssets.Personas.Select(x => (x.FileName, x.Name)), _bcPersonas);
        }
        else if (_bcMode == "upload")
        {
            leftSp.Children.Add(MakeFieldLabel("资产类型"));
            var cat = new ComboBox { Style = (Style)FindResource("DarkComboBox"), Margin = new Thickness(0, 0, 0, 10) };
            foreach (var (v, l) in new[] { ("preset", "预设 (OpenAI Settings)"), ("world", "世界书 (worlds)"), ("character", "角色卡 (characters)"), ("quickReply", "快速回复 (QuickReplies)"), ("theme", "主题 (themes)") })
                cat.Items.Add(new ComboBoxItem { Content = l, Tag = v, IsSelected = _bcUploadCategory == v });
            cat.SelectionChanged += (_, _) => { if (cat.SelectedItem is ComboBoxItem ci && ci.Tag is string v) _bcUploadCategory = v; };
            leftSp.Children.Add(cat);

            leftSp.Children.Add(MakeFieldLabel("选择本地文件"));
            var row = new DockPanel();
            var pickBtn = MakeBtn("浏览…", "CyanBtn", 8, 12, 6);
            DockPanel.SetDock(pickBtn, Dock.Right);
            var pathBox = new TextBox { Text = _bcUploadPath, Style = (Style)FindResource("DarkTextBox") };
            pathBox.TextChanged += (_, _) => _bcUploadPath = pathBox.Text;
            pickBtn.Click += (_, _) =>
            {
                using var dlg = new OpenFileDialog();
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK) { _bcUploadPath = dlg.FileName; pathBox.Text = dlg.FileName; }
            };
            row.Children.Add(pickBtn);
            row.Children.Add(pathBox);
            leftSp.Children.Add(row);
        }
        else if (_bcMode == "quickApi")
        {
            leftSp.Children.Add(new TextBlock { Text = "Key 仅在内存写入目标 secrets.json（自动备份 + 去重），不保存、不回显。", FontSize = 12, Foreground = (Brush)FindResource("TextSubBrush"), Margin = new Thickness(0, 0, 0, 10) });
            leftSp.Children.Add(MakeFieldLabel("Provider"));
            var prov = new ComboBox { Style = (Style)FindResource("DarkComboBox"), Margin = new Thickness(0, 0, 0, 8) };
            foreach (var pv in new[] { "api_key_custom", "api_key_openai", "api_key_claude", "api_key_makersuite", "api_key_deepseek", "api_key_openrouter", "api_key_siliconflow" })
                prov.Items.Add(new ComboBoxItem { Content = pv, Tag = pv, IsSelected = _qaProvider == pv });
            prov.SelectionChanged += (_, _) => { if (prov.SelectedItem is ComboBoxItem ci && ci.Tag is string v) _qaProvider = v; };
            leftSp.Children.Add(prov);

            leftSp.Children.Add(MakeFieldLabel("备注 Label"));
            var lblBox = new TextBox { Text = _qaLabel, Style = (Style)FindResource("DarkTextBox"), Margin = new Thickness(0, 0, 0, 8) };
            lblBox.TextChanged += (_, _) => _qaLabel = lblBox.Text;
            leftSp.Children.Add(lblBox);

            leftSp.Children.Add(MakeFieldLabel("API Key（密码框输入，留空可仅改 URL/模型）"));
            var keyBox = new PasswordBox { Style = (Style)FindResource("DarkPasswordBox"), Margin = new Thickness(0, 0, 0, 8), Name = "QaKeyBox" };
            keyBox.Tag = "QA_KEY";
            leftSp.Children.Add(keyBox);

            leftSp.Children.Add(MakeFieldLabel("统一更新 Custom URL（留空不改）"));
            var urlBox = new TextBox { Text = _qaUrl, Style = (Style)FindResource("DarkTextBox"), Margin = new Thickness(0, 0, 0, 8) };
            urlBox.TextChanged += (_, _) => _qaUrl = urlBox.Text;
            leftSp.Children.Add(urlBox);

            leftSp.Children.Add(MakeFieldLabel("统一更新 Custom 模型（留空不改）"));
            var modBox = new TextBox { Text = _qaModel, Style = (Style)FindResource("DarkTextBox"), Margin = new Thickness(0, 0, 0, 8) };
            modBox.TextChanged += (_, _) => _qaModel = modBox.Text;
            leftSp.Children.Add(modBox);

            leftSp.Children.Add(MakeFieldLabel("同时新增/更新 Connection Manager 配置名（留空跳过）"));
            var cmBox = new TextBox { Text = _qaCmName, Style = (Style)FindResource("DarkTextBox"), Margin = new Thickness(0, 0, 0, 8) };
            cmBox.TextChanged += (_, _) => _qaCmName = cmBox.Text;
            leftSp.Children.Add(cmBox);

            var actChk = new CheckBox { Content = "将新增 Key 设为当前激活", IsChecked = _qaActive };
            actChk.Checked += (_, _) => _qaActive = true; actChk.Unchecked += (_, _) => _qaActive = false;
            leftSp.Children.Add(actChk);
            leftSp.Tag = keyBox;
        }
        else if (_bcMode == "extBatch" && srcAssets is not null)
        {
            foreach (var ext in srcAssets.Extensions)
            {
                var r = MakeListRow();
                var dp = new DockPanel();
                var sel = new ComboBox { Style = (Style)FindResource("DarkComboBox"), Width = 120 };
                var cur = _extBatch.GetValueOrDefault(ext.Id, "keep");
                foreach (var (v, l) in new[] { ("keep", "保持不变"), ("enable", "统一开启"), ("disable", "统一禁用") })
                    sel.Items.Add(new ComboBoxItem { Content = l, Tag = v, IsSelected = cur == v });
                sel.SelectionChanged += (_, _) => { if (sel.SelectedItem is ComboBoxItem ci && ci.Tag is string v) _extBatch[ext.Id] = v; };
                DockPanel.SetDock(sel, Dock.Right);
                dp.Children.Add(sel);
                dp.Children.Add(new TextBlock { Text = $"{ext.DisplayName}  [{(ext.Scope == "global" ? "全局" : "独立")}]", VerticalAlignment = VerticalAlignment.Center });
                r.Child = dp;
                leftSp.Children.Add(r);
            }
        }
        leftCard.Child = leftSp;
        Grid.SetColumn(leftCard, 0);
        grid.Children.Add(leftCard);

        // 右侧目标栏
        var rightCard = new Border { Style = (Style)FindResource("CardBorder") };
        var rightSp = new StackPanel();
        var rtHead = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var btns = new StackPanel { Orientation = Orientation.Horizontal };
        var allBtn = MakeBtn("全选", "BaseBtn", 0, 8, 3);
        allBtn.Click += (_, _) => { foreach (var p in _profiles) if (_bcMode != "sync" || p.Id != _bcSourceId) _bcTargets.Add(p.Id); RenderActiveView(); };
        var noneBtn = MakeBtn("清空", "BaseBtn", 4, 8, 3);
        noneBtn.Click += (_, _) => { _bcTargets.Clear(); RenderActiveView(); };
        btns.Children.Add(allBtn); btns.Children.Add(noneBtn);
        DockPanel.SetDock(btns, Dock.Right);
        rtHead.Children.Add(btns);
        rtHead.Children.Add(new TextBlock { Text = $"目标 Profile ({_bcTargets.Count})", FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
        rightSp.Children.Add(rtHead);

        foreach (var p in _profiles.Where(x => _bcMode != "sync" || x.Id != _bcSourceId))
        {
            var chk = new CheckBox { Content = $"{p.DisplayName}  (:{p.Port})", IsChecked = _bcTargets.Contains(p.Id), Margin = new Thickness(0, 0, 0, 6) };
            chk.Checked += (_, _) => _bcTargets.Add(p.Id);
            chk.Unchecked += (_, _) => _bcTargets.Remove(p.Id);
            rightSp.Children.Add(chk);
        }

        var execBtn = MakeBtn("⇄ 立即执行推送", "PrimaryBtn", 0, 14, 9);
        execBtn.Margin = new Thickness(0, 14, 0, 0);
        execBtn.Click += (_, _) => ExecuteBroadcast(leftSp.Tag as PasswordBox);
        rightSp.Children.Add(execBtn);

        if (!string.IsNullOrEmpty(_bcReport))
        {
            rightSp.Children.Add(new TextBox
            {
                Text = _bcReport,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 12, 0, 0),
                Background = Dialogs.BrushFromHex("#0A0E14"),
                Foreground = Dialogs.BrushFromHex("#CBD5E1"),
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 11.5,
                Padding = new Thickness(8),
                MaxHeight = 200,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            });
        }
        rightCard.Child = rightSp;
        Grid.SetColumn(rightCard, 2);
        grid.Children.Add(rightCard);

        MainContentPanel.Children.Add(grid);
    }

    private void ExecuteBroadcast(PasswordBox? keyBox)
    {
        if (_bcTargets.Count == 0) { MessageBox.Show(this, "请先勾选至少一个目标 Profile。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        SafeRun(() =>
        {
            List<OperationItemResult> res;
            if (_bcMode == "sync")
            {
                res = _svc.Broadcast(new BroadcastRequest
                {
                    SourceId = _bcSourceId,
                    TargetIds = _bcTargets.ToList(),
                    SyncApi = _bcSyncApi,
                    ApiMode = _bcApiMode,
                    Presets = _bcPresets.ToList(),
                    Worlds = _bcWorlds.ToList(),
                    Characters = _bcChars.ToList(),
                    Personas = _bcPersonas.ToList(),
                });
            }
            else if (_bcMode == "upload")
            {
                res = _svc.CopyExternalAssetToProfiles(_bcUploadCategory, _bcUploadPath, _bcTargets);
            }
            else if (_bcMode == "quickApi")
            {
                var key = keyBox?.Password ?? string.Empty;
                res = _svc.PushQuickApi(new QuickApiPushRequest
                {
                    TargetIds = _bcTargets.ToList(),
                    Provider = _qaProvider,
                    Label = _qaLabel,
                    ApiKey = key,
                    SetActive = _qaActive,
                    CustomUrl = _qaUrl,
                    CustomModel = _qaModel,
                    ConnectionName = _qaCmName,
                });
                if (keyBox is not null) keyBox.Password = string.Empty;
            }
            else
            {
                var en = _extBatch.Where(kv => kv.Value == "enable").Select(kv => kv.Key).ToList();
                var dis = _extBatch.Where(kv => kv.Value == "disable").Select(kv => kv.Key).ToList();
                res = _svc.Broadcast(new BroadcastRequest { SourceId = _bcSourceId, TargetIds = _bcTargets.ToList(), EnableExtensions = en, DisableExtensions = dis });
            }
            _bcReport = string.Join(Environment.NewLine, res.Select(r => r.Ok ? $"✔ {r.DisplayName}: {r.Message}" : $"✖ {r.TargetId}: {r.Message}"));
            SetStatus($"推送完成：{res.Count(r => r.Ok)}/{res.Count} 成功");
            RefreshAll();
        });
    }

    // ==================== 视图 3：差异体检 ====================

    private void RenderDiffView()
    {
        var healthCard = new Border { Style = (Style)FindResource("CardBorder"), Margin = new Thickness(0, 0, 0, 14) };
        var hs = new StackPanel();
        hs.Children.Add(new TextBlock { Text = "差异体检总览", FontSize = 18, FontWeight = FontWeights.Bold });
        hs.Children.Add(new TextBlock { Text = "密钥使用 SHA-256 哈希比对（零明文），一眼看清哪份 secrets 最新、哪些档缺失预设或密钥。", Foreground = (Brush)FindResource("TextSubBrush"), FontSize = 12.5, Margin = new Thickness(0, 2, 0, 12) });
        var rows = _svc.GetHealthRows(_profiles);
        foreach (var r in rows)
        {
            var row = MakeListRow();
            var mtime = r.SecretsMtimeUtc.HasValue ? r.SecretsMtimeUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "—";
            row.Child = new DockPanel
            {
                Children =
                {
                    new TextBlock { Text = $"预设 {r.PresetsCount} · 世界 {r.WorldsCount} · 卡 {r.CharactersCount} · User {r.PersonasCount} · 拓展 {r.EnabledExtensions}", FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 11.5, Foreground = (Brush)FindResource("TextSubBrush"), VerticalAlignment = VerticalAlignment.Center }.Apply(el => DockPanel.SetDock(el, Dock.Right)),
                    new TextBlock { Text = $"{r.DisplayName} (:{r.Port})   唯一Key: {r.UniqueApiKeys}   secrets: {mtime}{(r.IsNewestSecrets ? " [最新]" : "")}   备份: {r.BackupsCount}", FontSize = 12.5, FontWeight = r.IsNewestSecrets ? FontWeights.SemiBold : FontWeights.Normal, Foreground = r.HasPortConflict ? Dialogs.BrushFromHex("#FDE68A") : (Brush)FindResource("TextPrimaryBrush"), VerticalAlignment = VerticalAlignment.Center },
                }
            };
            hs.Children.Add(row);
        }
        healthCard.Child = hs;
        MainContentPanel.Children.Add(healthCard);

        if (_profiles.Count < 2) return;
        if (string.IsNullOrEmpty(_diffTargetId) || _diffTargetId == _diffBaseId || !_profiles.Any(p => p.Id == _diffTargetId))
            _diffTargetId = _profiles.First(p => p.Id != _diffBaseId).Id;

        var cmpCard = new Border { Style = (Style)FindResource("CardBorder") };
        var cs = new StackPanel();
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        var bSel = new ComboBox { Style = (Style)FindResource("DarkComboBox"), Width = 200 };
        var tSel = new ComboBox { Style = (Style)FindResource("DarkComboBox"), Width = 200 };
        foreach (var pr in _profiles)
        {
            bSel.Items.Add(new ComboBoxItem { Content = pr.DisplayName, Tag = pr.Id, IsSelected = pr.Id == _diffBaseId });
            if (pr.Id != _diffBaseId) tSel.Items.Add(new ComboBoxItem { Content = pr.DisplayName, Tag = pr.Id, IsSelected = pr.Id == _diffTargetId });
        }
        bSel.SelectionChanged += (_, _) => { if (bSel.SelectedItem is ComboBoxItem ci && ci.Tag is string id) { _diffBaseId = id; _lastDiff = null; RenderActiveView(); } };
        tSel.SelectionChanged += (_, _) => { if (tSel.SelectedItem is ComboBoxItem ci && ci.Tag is string id) { _diffTargetId = id; _lastDiff = null; } };
        var runBtn = MakeBtn("开始对比", "PrimaryBtn", 10, 14, 6);
        runBtn.Click += (_, _) => SafeRun(() => { _lastDiff = _svc.CompareProfiles(_diffBaseId, _diffTargetId); RenderActiveView(); });
        bar.Children.Add(new TextBlock { Text = "基准：", VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("TextSubBrush") });
        bar.Children.Add(bSel);
        bar.Children.Add(new TextBlock { Text = "  vs  目标：", VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("TextSubBrush") });
        bar.Children.Add(tSel);
        bar.Children.Add(runBtn);
        cs.Children.Add(bar);

        if (_lastDiff is not null)
        {
            var d = _lastDiff;
            cs.Children.Add(MakeDiffLine($"API 密钥缺失：{d.MissingApiKeys} 条 ｜ 连接配置缺失：{d.MissingConnectionProfiles.Count} 个", d.MissingApiKeys > 0 || d.MissingConnectionProfiles.Count > 0, "合并补齐 API", () =>
            {
                _svc.Broadcast(new BroadcastRequest { SourceId = d.BaseId, TargetIds = [d.TargetId], SyncApi = true, ApiMode = "merge" });
                _lastDiff = _svc.CompareProfiles(d.BaseId, d.TargetId);
                RefreshAll();
            }));
            cs.Children.Add(MakeDiffLine($"预设：{d.Presets.BaseCount} vs {d.Presets.TargetCount}（目标缺 {d.Presets.OnlyInBase.Count} 个）", d.Presets.OnlyInBase.Count > 0, "补齐预设", () =>
            {
                _svc.Broadcast(new BroadcastRequest { SourceId = d.BaseId, TargetIds = [d.TargetId], Presets = d.Presets.OnlyInBase });
                _lastDiff = _svc.CompareProfiles(d.BaseId, d.TargetId);
                RefreshAll();
            }));
            cs.Children.Add(MakeDiffLine($"世界书：{d.Worlds.BaseCount} vs {d.Worlds.TargetCount}（目标缺 {d.Worlds.OnlyInBase.Count} 本）", d.Worlds.OnlyInBase.Count > 0, "补齐世界书", () =>
            {
                _svc.Broadcast(new BroadcastRequest { SourceId = d.BaseId, TargetIds = [d.TargetId], Worlds = d.Worlds.OnlyInBase });
                _lastDiff = _svc.CompareProfiles(d.BaseId, d.TargetId);
                RefreshAll();
            }));
            cs.Children.Add(MakeDiffLine($"角色卡：{d.Characters.BaseCount} vs {d.Characters.TargetCount}（目标缺 {d.Characters.OnlyInBase.Count} 张）", d.Characters.OnlyInBase.Count > 0, "补齐角色卡", () =>
            {
                _svc.Broadcast(new BroadcastRequest { SourceId = d.BaseId, TargetIds = [d.TargetId], Characters = d.Characters.OnlyInBase });
                _lastDiff = _svc.CompareProfiles(d.BaseId, d.TargetId);
                RefreshAll();
            }));
            cs.Children.Add(MakeDiffLine($"User：{d.Personas.BaseCount} vs {d.Personas.TargetCount}（目标缺 {d.Personas.OnlyInBase.Count} 个）", d.Personas.OnlyInBase.Count > 0, "补齐 User", () =>
            {
                _svc.Broadcast(new BroadcastRequest { SourceId = d.BaseId, TargetIds = [d.TargetId], Personas = d.Personas.OnlyInBase });
                _lastDiff = _svc.CompareProfiles(d.BaseId, d.TargetId);
                RefreshAll();
            }));
            cs.Children.Add(new TextBlock { Text = $"拓展开关差异：{d.Extensions.Count} 项", Foreground = (Brush)FindResource("TextSubBrush"), Margin = new Thickness(0, 6, 0, 0) });
        }
        cmpCard.Child = cs;
        MainContentPanel.Children.Add(cmpCard);
    }

    // ==================== 视图 4：归档箱 ====================

    private void RenderArchivesView()
    {
        var card = new Border { Style = (Style)FindResource("CardBorder") };
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = "归档箱 (_archived/)", FontSize = 18, FontWeight = FontWeights.Bold });
        sp.Children.Add(new TextBlock { Text = "安全归档的 Profile 可在此一键恢复或彻底删除。", Foreground = (Brush)FindResource("TextSubBrush"), Margin = new Thickness(0, 2, 0, 12) });
        var items = _svc.ListArchives();
        if (items.Count == 0) sp.Children.Add(EmptyText("归档箱空空如也～很干净喵！"));
        foreach (var a in items)
        {
            var r = MakeListRow();
            var dp = new DockPanel();
            var btns = new StackPanel { Orientation = Orientation.Horizontal };
            var resBtn = MakeBtn("↺ 恢复", "PrimaryBtn", 0, 10, 4);
            resBtn.Click += (_, _) =>
            {
                var (ok, tid, pt) = Dialogs.ShowRestoreArchiveDialog(this, a, _suggestedPort);
                if (!ok) return;
                SafeRun(() => { var p = _svc.RestoreArchive(a.ArchiveName, tid, pt); SetStatus($"已恢复「{p.DisplayName}」(:{p.Port})"); RefreshAll(); });
            };
            var delBtn = MakeBtn("彻底删除", "DangerBtn", 6, 10, 4);
            delBtn.Click += (_, _) =>
            {
                if (MessageBox.Show(this, $"确认永久删除归档 {a.ArchiveName}？不可恢复！", "确认", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                SafeRun(() => { _svc.DeleteArchive(a.ArchiveName); SetStatus($"已删除归档 {a.ArchiveName}"); RenderActiveView(); });
            };
            btns.Children.Add(resBtn); btns.Children.Add(delBtn);
            DockPanel.SetDock(btns, Dock.Right);
            dp.Children.Add(btns);
            dp.Children.Add(new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = $"{a.OriginalId}  ({a.ArchiveName})", FontWeight = FontWeights.SemiBold },
                    new TextBlock { Text = $"{a.ArchivedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm} · 原端口: {a.Port?.ToString() ?? "—"} · {a.SizeBytes / 1024.0:F1} KB", FontSize = 11.5, FontFamily = new System.Windows.Media.FontFamily("Consolas"), Foreground = (Brush)FindResource("TextSubBrush") },
                }
            });
            r.Child = dp;
            sp.Children.Add(r);
        }
        card.Child = sp;
        MainContentPanel.Children.Add(card);
    }

    // ==================== 视图 5：导入与设置 ====================

    private void RenderSettingsView()
    {
        var stCard = new Border { Style = (Style)FindResource("CardBorder"), Margin = new Thickness(0, 0, 0, 14) };
        var ss = new StackPanel();
        ss.Children.Add(new TextBlock { Text = "酒馆本体状态", FontSize = 18, FontWeight = FontWeights.Bold });
        ss.Children.Add(new TextBlock
        {
            Text = $"状态：{(_runtime.Valid ? "✔ 有效" : "✖ 无效")}   |   版本：v{_runtime.Version ?? "?"}   |   模式：{(_runtime.StMode == "copy" ? "复制导入（便携）" : "引用路径")}   |   node_modules：{(_runtime.HasNodeModules ? "已安装" : "未安装（启动前需 npm install）")}\n当前本体路径：{_runtime.StDir}\nProfiles 目录：{_runtime.ProfilesDir}",
            FontFamily = new System.Windows.Media.FontFamily("Consolas"),
            FontSize = 12,
            LineHeight = 23,
            Foreground = (Brush)FindResource("TextSubBrush"),
            Margin = new Thickness(0, 8, 0, 0),
        });
        stCard.Child = ss;
        MainContentPanel.Children.Add(stCard);

        // 导入酒馆本体（原生文件夹选择弹窗！）
        var impCard = new Border { Style = (Style)FindResource("CardBorder"), Margin = new Thickness(0, 0, 0, 14) };
        var is_ = new StackPanel();
        is_.Children.Add(new TextBlock { Text = "导入 SillyTavern 本体（原生选目录弹窗）", FontSize = 16, FontWeight = FontWeights.Bold });
        is_.Children.Add(new TextBlock { Text = "支持引用路径（优先相对路径，省磁盘）或复制导入（放进 launcher/runtime/SillyTavern/ 便携独立）。", Foreground = (Brush)FindResource("TextSubBrush"), FontSize = 12.5, Margin = new Thickness(0, 2, 0, 10) });

        var pathDock = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var browseBtn = MakeBtn("选择文件夹…", "CyanBtn", 8, 12, 6);
        DockPanel.SetDock(browseBtn, Dock.Right);
        var srcBox = new TextBox { Text = _runtime.StDir, Style = (Style)FindResource("DarkTextBox") };
        browseBtn.Click += (_, _) =>
        {
            using var fbd = new FolderBrowserDialog { Description = "选择 SillyTavern 本体根目录（含 server.js）" };
            if (fbd.ShowDialog() == System.Windows.Forms.DialogResult.OK) srcBox.Text = fbd.SelectedPath;
        };
        pathDock.Children.Add(browseBtn);
        pathDock.Children.Add(srcBox);
        is_.Children.Add(pathDock);

        var rbRef = new RadioButton { Content = "引用路径模式（推荐，省空间）", IsChecked = _cfg.StMode != "copy", Margin = new Thickness(0, 0, 0, 6) };
        var rbCopy = new RadioButton { Content = "复制导入模式（完整复制到启动器 runtime/SillyTavern/）", IsChecked = _cfg.StMode == "copy", Margin = new Thickness(0, 0, 0, 8) };
        var relChk = new CheckBox { Content = "优先保存相对路径", IsChecked = true, Margin = new Thickness(0, 0, 0, 6) };
        var portProfChk = new CheckBox { Content = "复制模式时同时把 Profiles 目录切到 ./profiles", IsChecked = false, Margin = new Thickness(0, 0, 0, 12) };
        is_.Children.Add(rbRef); is_.Children.Add(rbCopy); is_.Children.Add(relChk); is_.Children.Add(portProfChk);

        var impBtn = MakeBtn("导入 / 切换酒馆本体", "PrimaryBtn", 0, 16, 7);
        impBtn.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        impBtn.Click += (_, _) => SafeRun(() =>
        {
            var mode = rbCopy.IsChecked == true ? "copy" : "reference";
            var (rt, bytes) = _store.ImportSillyTavern(srcBox.Text, mode, relChk.IsChecked == true, true, rbCopy.IsChecked == true && portProfChk.IsChecked == true);
            SetStatus(mode == "copy" ? $"复制导入完成 ({bytes / 1024.0 / 1024.0:F1} MB)" : $"已绑定本体：{rt.StDir}");
            RefreshAll();
        });
        is_.Children.Add(impBtn);
        impCard.Child = is_;
        MainContentPanel.Children.Add(impCard);

        // 启动器偏好
        var prefCard = new Border { Style = (Style)FindResource("CardBorder") };
        var ps = new StackPanel();
        ps.Children.Add(new TextBlock { Text = "启动器偏好设置", FontSize = 16, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 10) });

        ps.Children.Add(MakeFieldLabel("Profiles 根目录"));
        var profDock = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var pBrowse = MakeBtn("选择…", "BaseBtn", 8, 10, 5);
        DockPanel.SetDock(pBrowse, Dock.Right);
        var pBox = new TextBox { Text = _cfg.ProfilesDir, Style = (Style)FindResource("DarkTextBox") };
        pBrowse.Click += (_, _) => { using var fbd = new FolderBrowserDialog(); if (fbd.ShowDialog() == System.Windows.Forms.DialogResult.OK) pBox.Text = fbd.SelectedPath; };
        profDock.Children.Add(pBrowse); profDock.Children.Add(pBox);
        ps.Children.Add(profDock);

        ps.Children.Add(MakeFieldLabel("默认启动方式"));
        var lm = new ComboBox { Style = (Style)FindResource("DarkComboBox"), Width = 280, HorizontalAlignment = System.Windows.HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 10) };
        lm.Items.Add(new ComboBoxItem { Content = "后台静默运行（写入日志）", Tag = "background", IsSelected = _cfg.LaunchMode != "terminal" });
        lm.Items.Add(new ComboBoxItem { Content = "弹出独立终端窗口", Tag = "terminal", IsSelected = _cfg.LaunchMode == "terminal" });
        ps.Children.Add(lm);

        ps.Children.Add(MakeFieldLabel("新建时默认勾选的拓展 ID（逗号分隔）"));
        var extBox = new TextBox { Text = string.Join(", ", _cfg.DefaultExtensions), Style = (Style)FindResource("DarkTextBox"), Margin = new Thickness(0, 0, 0, 10) };
        ps.Children.Add(extBox);

        var trayChk = new CheckBox { Content = "关闭主窗口时最小化到系统托盘（不退出后台）", IsChecked = _cfg.MinimizeToTray, Margin = new Thickness(0, 0, 0, 12) };
        ps.Children.Add(trayChk);

        var saveBtn = MakeBtn("保存偏好设置", "PrimaryBtn", 0, 16, 7);
        saveBtn.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        saveBtn.Click += (_, _) =>
        {
            _cfg.ProfilesDir = pBox.Text.Trim();
            if (lm.SelectedItem is ComboBoxItem ci && ci.Tag is string lmode) _cfg.LaunchMode = lmode;
            _cfg.DefaultExtensions = extBox.Text.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
            _cfg.MinimizeToTray = trayChk.IsChecked == true;
            _store.Save(_cfg);
            SetStatus("偏好设置已保存");
            RefreshAll();
        };
        ps.Children.Add(saveBtn);
        prefCard.Child = ps;
        MainContentPanel.Children.Add(prefCard);
    }

    // ==================== 进程控制 ====================

    private async Task StartProfileAsync(ProfileInfo p)
    {
        if (!_runtime.Valid) { MessageBox.Show(this, "请先导入有效的 SillyTavern 本体。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        try
        {
            _startingIds.Add(p.Id);
            RenderActiveView();
            _pm.Launch(p, _runtime.StDir, _cfg.LaunchMode);
            SetStatus($"正在启动「{p.DisplayName}」(:{p.Port})…");
            for (var i = 0; i < 14; i++)
            {
                await Task.Delay(700);
                RefreshRuntimeOnly();
                if (p.Runtime.Running) break;
            }
            _startingIds.Remove(p.Id);
            if (p.Runtime.Running) { SetStatus($"「{p.DisplayName}」已上线 :{p.Runtime.ActivePort}"); ProcessManager.OpenBrowser(p.Runtime.Url); }
            else SetStatus($"「{p.DisplayName}」已拉起，请查看日志确认启动状态");
            RenderActiveView();
        }
        catch (Exception ex)
        {
            _startingIds.Remove(p.Id);
            MessageBox.Show(this, ex.Message, "启动失败", MessageBoxButton.OK, MessageBoxImage.Error);
            RenderActiveView();
        }
    }

    private async Task RestartProfileAsync(ProfileInfo p)
    {
        try
        {
            SetStatus($"正在重启「{p.DisplayName}」…");
            await _pm.RestartAsync(p, _runtime.StDir, _cfg.LaunchMode);
            await Task.Delay(1200);
            RefreshAll();
            SetStatus($"「{p.DisplayName}」已重启");
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "重启失败", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private async Task StopProfileAsync(ProfileInfo p)
    {
        if (!p.Runtime.Pid.HasValue) return;
        try
        {
            await _pm.StopAsync(p.Runtime.Pid.Value);
            SetStatus($"已停止「{p.DisplayName}」");
            RefreshAll();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "停止失败", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    // ==================== 事件 & UI 辅助 ====================

    private void OnNavClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string v)
        {
            _activeView = v;
            RenderTopbarAndSidebar();
            RenderActiveView();
        }
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) { RefreshAll(); SetStatus("已刷新所有实例与端口状态"); }
    private void OnProfileSearchChanged(object sender, TextChangedEventArgs e) => RenderTopbarAndSidebar();

    private void OnOpenWizardClick(object sender, RoutedEventArgs e)
    {
        if (!_runtime.Valid || _profiles.Count == 0)
        {
            MessageBox.Show(this, "请先在「导入与设置」中接入有效的 SillyTavern 本体喵！", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var wz = new NewProfileWizardWindow(_store, _svc, _cfg, _profiles, _suggestedPort) { Owner = this };
        if (wz.ShowDialog() == true && wz.CreatedResult is not null)
        {
            _selectedId = wz.CreatedResult.Profile.Id;
            _activeView = "instances";
            SetStatus($"已创建「{wz.CreatedResult.Profile.DisplayName}」(:{wz.CreatedResult.Profile.Port})");
            RefreshAll();
            if (wz.LaunchAfterCreate)
            {
                var created = _profiles.FirstOrDefault(x => x.Id == _selectedId);
                if (created is not null) _ = StartProfileAsync(created);
            }
        }
    }

    private void AddMiniCheckGroup(StackPanel host, string title, IEnumerable<(string Key, string Label)> items, HashSet<string> set)
    {
        var list = items.ToList();
        var dp = new DockPanel { Margin = new Thickness(0, 8, 0, 4) };
        var btns = new StackPanel { Orientation = Orientation.Horizontal };
        var all = MakeBtn("全选", "BaseBtn", 0, 6, 2); all.FontSize = 11;
        all.Click += (_, _) => { foreach (var i in list) set.Add(i.Key); RenderActiveView(); };
        var none = MakeBtn("清空", "BaseBtn", 4, 6, 2); none.FontSize = 11;
        none.Click += (_, _) => { set.Clear(); RenderActiveView(); };
        btns.Children.Add(all); btns.Children.Add(none);
        DockPanel.SetDock(btns, Dock.Right);
        dp.Children.Add(btns);
        dp.Children.Add(new TextBlock { Text = $"{title}（已选 {set.Count}/{list.Count}）", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("TextSubBrush"), VerticalAlignment = VerticalAlignment.Center });
        host.Children.Add(dp);

        var inner = new StackPanel();
        foreach (var (k, l) in list)
        {
            var chk = new CheckBox { Content = l, IsChecked = set.Contains(k), FontSize = 12, Margin = new Thickness(0, 2, 0, 2) };
            chk.Checked += (_, _) => set.Add(k);
            chk.Unchecked += (_, _) => set.Remove(k);
            inner.Children.Add(chk);
        }
        if (list.Count == 0) inner.Children.Add(new TextBlock { Text = "无项目", FontSize = 11.5, Foreground = (Brush)FindResource("TextMutedBrush") });
        host.Children.Add(new Border
        {
            Background = Dialogs.BrushFromHex("#0D131E"),
            BorderBrush = (Brush)FindResource("BorderBrushSubtle"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(8, 5, 8, 5),
            Child = new ScrollViewer { Content = inner, MaxHeight = 115, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        });
    }

    private Border MakeDiffLine(string text, bool hasFix, string fixLabel, Action onFix)
    {
        var row = MakeListRow();
        var dp = new DockPanel();
        if (hasFix)
        {
            var btn = MakeBtn(fixLabel, "PrimaryBtn", 8, 10, 4);
            btn.Click += (_, _) => SafeRun(onFix);
            DockPanel.SetDock(btn, Dock.Right);
            dp.Children.Add(btn);
        }
        else
        {
            var ok = new TextBlock { Text = "✔ 已齐", Foreground = Dialogs.BrushFromHex("#6EE7B7"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(ok, Dock.Right);
            dp.Children.Add(ok);
        }
        dp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5 });
        row.Child = dp;
        return row;
    }

    private Border MakeListRow() => new()
    {
        Background = (Brush)FindResource("BgCardBrush"),
        BorderBrush = (Brush)FindResource("BorderBrushSubtle"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(12, 8, 12, 8),
        Margin = new Thickness(0, 0, 0, 6),
    };

    private TextBlock EmptyText(string s) => new()
    {
        Text = s,
        Foreground = (Brush)FindResource("TextMutedBrush"),
        HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
        Margin = new Thickness(0, 22, 0, 22),
    };

    private TextBlock MakeFieldLabel(string s) => new()
    {
        Text = s,
        FontSize = 12,
        FontWeight = FontWeights.SemiBold,
        Foreground = (Brush)FindResource("TextSubBrush"),
        Margin = new Thickness(0, 0, 0, 4),
    };

    private Button MakeBtn(string text, string styleKey, double leftMargin, double padX, double padY) => new()
    {
        Content = text,
        Style = (Style)FindResource(styleKey),
        Padding = new Thickness(padX, padY, padX, padY),
        Margin = new Thickness(leftMargin, 0, 0, 0),
    };

    private static System.Windows.Controls.Image MakeThumb(string path, double w, double h)
    {
        var img = new System.Windows.Controls.Image { Width = w, Height = h, Stretch = Stretch.UniformToFill };
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(path);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = (int)(w * 2);
            bmp.EndInit();
            bmp.Freeze();
            img.Source = bmp;
        }
        catch { }
        return img;
    }

    private void SafeRun(Action act)
    {
        try { act(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "操作失败", MessageBoxButton.OK, MessageBoxImage.Error); }
    }
}

internal static class UiExtensions
{
    public static T Apply<T>(this T el, Action<T> fn)
    {
        fn(el);
        return el;
    }
}
