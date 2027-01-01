using System.Drawing;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Forms;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using STLauncher.Core;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Clipboard = System.Windows.Clipboard;
using ComboBox = System.Windows.Controls.ComboBox;
using MessageBox = System.Windows.MessageBox;
using Orientation = System.Windows.Controls.Orientation;
using PasswordBox = System.Windows.Controls.PasswordBox;
using RadioButton = System.Windows.Controls.RadioButton;
using Rectangle = System.Windows.Shapes.Rectangle;
using RichTextBox = System.Windows.Controls.RichTextBox;
using TextBox = System.Windows.Controls.TextBox;
using Path = System.IO.Path;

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

    // 托管终端状态
    private string? _consoleProfileId;
    private ManagedConsoleSession? _subscribedConsole;
    private RichTextBox? _consoleRtb;
    private bool _consoleFollow = true;
    private bool _consoleOnlyErr;
    private string _consoleFilter = string.Empty;
    private Border? _consoleCsrfBanner;
    private readonly HashSet<string> _dismissedCsrfBannerIds = new(StringComparer.OrdinalIgnoreCase);
    private string _csrfBatchStatus = string.Empty;

    // 批量分发状态
    private string _bcMode = "sync";
    private string _bcSourceId = "main";
    private readonly HashSet<string> _bcTargets = new(StringComparer.OrdinalIgnoreCase);
    private bool _bcSyncApi;
    private string _bcApiMode = "merge";
    private readonly HashSet<string> _bcPresets = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _bcWorlds = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _bcChars = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _bcPersonas = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _bcExtCodes = new(StringComparer.OrdinalIgnoreCase);
    private bool _bcUseJunction;
    private readonly HashSet<string> _bcExtConfigs = new(StringComparer.OrdinalIgnoreCase);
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

    // 聚光灯箭头引导（Spotlight Tour）状态
    private int _tourStep = -1;
    private FrameworkElement? _tourLaunchTarget;

    // 自动更新状态
    private UpdateCheckResult? _availableUpdate;
    private string _updateStatusText = string.Empty;

    public MainWindow()
    {
        InitializeComponent();
        _svc = new AssetSyncService(_store);
        InitTrayIcon();

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _pollTimer.Tick += (_, _) => RefreshRuntimeOnly();

        SourceInitialized += (_, _) => ThemeManager.ApplySmallWindowCorners(this);
        SizeChanged += (_, _) => { if (_tourStep >= 0) RenderTourStep(); };
        Loaded += (_, _) =>
        {
            RefreshAll();
            _pollTimer.Start();
            _ = CheckForUpdatesAsync(silent: true);
            if (!_cfg.OnboardingCompleted)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => StartGuidedTour());
            }
        };
        Closing += (_, e) =>
        {
            if (!_exiting && _cfg.MinimizeToTray)
            {
                e.Cancel = true;
                Hide();
                _trayIcon?.ShowBalloonTip(1500, "ST-Launcher", "已缩至系统托盘，右键可快速管理或退出。", ToolTipIcon.Info);
            }
            else
            {
                DetachConsoleSubscription();
                _pollTimer.Stop();
                if (_trayIcon is not null) { _trayIcon.Visible = false; _trayIcon.Dispose(); }
            }
        };
    }

    private Brush Res(string key) => (Brush)FindResource(key);

    private void InitTrayIcon()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("打开 ST-Launcher", null, (_, _) => Dispatcher.Invoke(RestoreFromTray));
        menu.Items.Add("停止所有运行中酒馆", null, async (_, _) => await StopAllRunningAsync());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("完全退出", null, (_, _) => Dispatcher.Invoke(() => { _exiting = true; Close(); }));

        Icon? trayIco = null;
        try
        {
            var streamInfo = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
            if (streamInfo?.Stream is not null) trayIco = new Icon(streamInfo.Stream);
        }
        catch { }

        _trayIcon = new NotifyIcon
        {
            Text = "ST-Launcher · SillyTavern 启动器",
            Icon = trayIco ?? SystemIcons.Application,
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
            await _pm.StopAsync(p.Runtime.Pid!.Value);
        Dispatcher.Invoke(RefreshAll);
    }

    private void SetStatus(string msg) => TxtStatusBar.Text = $"{DateTime.Now:HH:mm:ss} // {msg}";

    private void RefreshAll()
    {
        _cfg = _store.Load();
        ThemeManager.Apply(_cfg.Theme);
        BtnThemeToggle.Content = ThemeManager.CurrentTheme == ThemeManager.ThemeSlate ? "THEME // 浅" : "THEME // 暗";

        _runtime = _store.GetStRuntimeInfo(_cfg);
        var scanned = StScanner.ScanAllProfiles(_store, _cfg);
        var matched = _pm.RefreshRuntime(scanned);
        _profiles = matched.Profiles;
        _unmanaged = matched.UnmanagedProcs;
        try { _suggestedPort = ProcessManager.FindNextAvailablePort(_profiles, _cfg.PortRangeStart, _cfg.PortRangeEnd); }
        catch { _suggestedPort = _cfg.PortRangeStart; }

        if (_selectedId is null || !_profiles.Any(p => p.Id == _selectedId))
            _selectedId = _profiles.FirstOrDefault()?.Id;
        if (_consoleProfileId is null || !_profiles.Any(p => p.Id == _consoleProfileId))
            _consoleProfileId = _selectedId;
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
            ? $"// ST v{_runtime.Version ?? "?"} · {(_runtime.StMode == "copy" ? "PORTABLE" : "REF")}"
            : "// UNBOUND";
        TxtSuggestedPort.Text = $"NEXT PORT // :{_suggestedPort}";
        TxtProfileCount.Text = $" [{_profiles.Count:D2}]";

        // 导航高亮（0px 直角 + 2px 酸黄左竖条）
        var navs = new[] { (NavInstances, "instances"), (NavConsole, "console"), (NavBroadcast, "broadcast"), (NavDiff, "diff"), (NavArchives, "archives"), (NavSettings, "settings") };
        foreach (var (btn, tag) in navs)
        {
            var active = _activeView == tag;
            btn.Background = active ? Res("BgHoverBrush") : Brushes.Transparent;
            btn.Foreground = active ? Res("TextPrimaryBrush") : Res("TextSubBrush");
            btn.BorderBrush = active ? Res("AccentBrightBrush") : Brushes.Transparent;
            btn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }

        // 顶栏实时监听端口条（简洁锋利无气泡）
        PortsStripPanel.Children.Clear();
        var runningList = _profiles.Where(p => p.Runtime.Running).ToList();
        if (runningList.Count == 0 && _unmanaged.Count == 0)
        {
            PortsStripPanel.Children.Add(new TextBlock
            {
                Text = "IDLE // 无活跃端口",
                FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"),
                FontSize = 11.5,
                Foreground = Res("TextMutedBrush"),
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        else
        {
            foreach (var rp in runningList)
            {
                var chip = new Button
                {
                    Content = $"● {rp.DisplayName} :{rp.Runtime.ActivePort}",
                    Style = (Style)FindResource("BaseBtn"),
                    FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"),
                    FontSize = 11.5,
                    Padding = new Thickness(8, 2, 8, 2),
                    Margin = new Thickness(0, 0, 6, 0),
                    BorderBrush = Res("StatusOnBrush"),
                    Foreground = Res("TextPrimaryBrush"),
                };
                chip.Click += (_, _) => { _consoleProfileId = rp.Id; _activeView = "console"; RenderTopbarAndSidebar(); RenderActiveView(); };
                PortsStripPanel.Children.Add(chip);
            }
            foreach (var o in _unmanaged)
            {
                PortsStripPanel.Children.Add(new Border
                {
                    BorderBrush = Res("WarnBrush"),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(8, 2, 8, 2),
                    Margin = new Thickness(0, 0, 6, 0),
                    Child = new TextBlock { Text = $"● EXT PID {o.Pid}", FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 11, Foreground = Res("WarnBrush") },
                });
            }
        }

        // 左侧实例列表（01 Main  :12600）
        ProfileListPanel.Children.Clear();
        var kw = TxtProfileSearch.Text.Trim();
        var filtered = _profiles.Where(p => string.IsNullOrEmpty(kw)
            || p.DisplayName.Contains(kw, StringComparison.OrdinalIgnoreCase)
            || p.Id.Contains(kw, StringComparison.OrdinalIgnoreCase)
            || p.Port.ToString().Contains(kw)).ToList();

        for (var i = 0; i < filtered.Count; i++)
        {
            var p = filtered[i];
            var isSelected = (_activeView == "instances" && p.Id == _selectedId)
                             || (_activeView == "console" && p.Id == _consoleProfileId);
            var row = new Border
            {
                Background = isSelected ? Res("BgHoverBrush") : Brushes.Transparent,
                BorderBrush = isSelected ? Res("AccentBrightBrush") : Res("BorderBrushSubtle"),
                BorderThickness = isSelected ? new Thickness(2, 0, 0, 1) : new Thickness(0, 0, 0, 1),
                Padding = new Thickness(12, 11, 14, 11),
                Cursor = System.Windows.Input.Cursors.Hand,
            };
            var dp = new DockPanel();
            var rightStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            rightStack.Children.Add(new Rectangle
            {
                Width = 6,
                Height = 6,
                Fill = p.Runtime.Running ? Res("StatusOnBrush") : (p.Runtime.Conflicts.Count > 0 ? Res("WarnBrush") : Res("StatusOffBrush")),
                Margin = new Thickness(0, 0, 7, 0),
            });
            rightStack.Children.Add(new TextBlock
            {
                Text = $":{p.Port}",
                FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"),
                FontSize = 12,
                Foreground = p.Runtime.Running ? Res("TextPrimaryBrush") : Res("TextMutedBrush"),
            });
            DockPanel.SetDock(rightStack, Dock.Right);
            dp.Children.Add(rightStack);

            var leftStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            leftStack.Children.Add(new TextBlock
            {
                Text = $"{i + 1:D2}",
                FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"),
                FontSize = 11.5,
                Foreground = isSelected ? Res("AccentBrush") : Res("TextMutedBrush"),
                Margin = new Thickness(0, 0, 9, 0),
            });
            leftStack.Children.Add(new TextBlock
            {
                Text = p.DisplayName,
                FontSize = 13,
                FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = isSelected ? Res("TextPrimaryBrush") : Res("TextSubBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 126,
            });
            dp.Children.Add(leftStack);
            row.Child = dp;
            row.MouseLeftButtonUp += (_, _) =>
            {
                if (_activeView == "console") _consoleProfileId = p.Id;
                else { _selectedId = p.Id; _activeView = "instances"; }
                RenderTopbarAndSidebar();
                RenderActiveView();
            };
            ProfileListPanel.Children.Add(row);
        }
    }

    private void RenderActiveView()
    {
        if (_activeView == "console")
        {
            MainScrollViewer.Visibility = Visibility.Collapsed;
            ConsoleHostGrid.Visibility = Visibility.Visible;
            RenderConsoleView();
            return;
        }

        DetachConsoleSubscription();
        ConsoleHostGrid.Visibility = Visibility.Collapsed;
        MainScrollViewer.Visibility = Visibility.Visible;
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

    // ==================== 01 实例总览（无缝 1px 账本 + 极淡点阵 Hero） ====================

    private void RenderInstancesView()
    {
        var p = _profiles.FirstOrDefault(x => x.Id == _selectedId);
        if (p is null)
        {
            var empty = new Border { Padding = new Thickness(28), BorderBrush = Res("BorderBrushSubtle"), BorderThickness = new Thickness(0, 0, 0, 1) };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = "尚未接入有效的 SillyTavern 本体", FontSize = 19, FontWeight = FontWeights.Bold });
            sp.Children.Add(new TextBlock { Text = "请先切换到「06 导入与设置」，绑定或导入一个 SillyTavern 目录。", Foreground = Res("TextSubBrush"), Margin = new Thickness(0, 6, 0, 16) });
            var go = new Button { Content = "前往导入与设置", Style = (Style)FindResource("PrimaryBtn"), HorizontalAlignment = System.Windows.HorizontalAlignment.Left };
            go.Click += (_, _) => { _activeView = "settings"; RenderTopbarAndSidebar(); RenderActiveView(); };
            sp.Children.Add(go);
            empty.Child = sp;
            MainContentPanel.Children.Add(empty);
            return;
        }

        ProfileAssets assets;
        try { assets = StScanner.ScanProfileAssets(_store, _cfg, p.Id); }
        catch (Exception ex) { MainContentPanel.Children.Add(new TextBlock { Text = $"扫描失败：{ex.Message}", Margin = new Thickness(24), Foreground = Res("DangerBrush") }); return; }

        var idxStr = $"{Math.Max(1, _profiles.FindIndex(x => x.Id == p.Id) + 1):D2}";

        // Hero 头部（极淡工程点阵 + 左上 8x8 酸黄 L 型微角标 + 斜切角主按钮）
        var hero = new Grid { Background = Res("HeroDotPatternBrush") };
        var heroBorder = new Border { BorderBrush = Res("BorderBrushSubtle"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(26, 22, 26, 22) };
        var heroInner = new Grid();

        // 左上微角标
        var cornerL = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 0,9 L 0,0 L 9,0"),
            Stroke = Res("AccentBrightBrush"),
            StrokeThickness = 1.6,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(-14, -12, 0, 0),
        };
        heroInner.Children.Add(cornerL);

        var topDock = new DockPanel();
        _tourLaunchTarget = null;
        var cta = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (p.Runtime.Running)
        {
            var openBtn = MakeBtn("打开酒馆 ↗", "PrimaryBtn", 0, 20, 9);
            openBtn.Click += (_, _) => SafeRun(() => ProcessManager.OpenBrowser(p.Runtime.Url));
            _tourLaunchTarget = openBtn;
            var consBtn = MakeBtn("终端", "BaseBtn", 8, 14, 9);
            consBtn.Click += (_, _) => { _consoleProfileId = p.Id; _activeView = "console"; RenderTopbarAndSidebar(); RenderActiveView(); };
            var restartBtn = MakeBtn("重启", "BaseBtn", 6, 14, 9);
            restartBtn.Click += async (_, _) => await RestartProfileAsync(p);
            var stopBtn = MakeBtn("停止", "DangerBtn", 6, 14, 9);
            stopBtn.Click += async (_, _) => await StopProfileAsync(p);
            cta.Children.Add(openBtn); cta.Children.Add(consBtn); cta.Children.Add(restartBtn); cta.Children.Add(stopBtn);
        }
        else
        {
            var isStarting = _startingIds.Contains(p.Id);
            var startBtn = MakeBtn(isStarting ? "启动中…" : "启动实例", "PrimaryBtn", 0, 26, 10);
            startBtn.IsEnabled = !isStarting;
            startBtn.Click += async (_, _) => await StartProfileAsync(p);
            _tourLaunchTarget = startBtn;
            cta.Children.Add(startBtn);
        }
        DockPanel.SetDock(cta, Dock.Right);
        topDock.Children.Add(cta);

        var titleSp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titleRow.Children.Add(new Border
        {
            Background = Res("IndexChipBgBrush"),
            Padding = new Thickness(7, 2, 7, 2),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = idxStr, FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Res("TextSubBrush") },
        });
        titleRow.Children.Add(new TextBlock { Text = p.DisplayName, FontSize = 26, FontWeight = FontWeights.Bold, Foreground = Res("TextPrimaryBrush"), VerticalAlignment = VerticalAlignment.Center });
        titleRow.Children.Add(new Border
        {
            BorderBrush = Res("BorderBrushSubtle"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(12, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = $":{((p.Runtime.Running ? p.Runtime.ActivePort : p.Port))}", FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 12, Foreground = Res("TextSubBrush") },
        });
        titleRow.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Rectangle { Width = 6, Height = 6, Fill = p.Runtime.Running ? Res("StatusOnBrush") : Res("StatusOffBrush"), Margin = new Thickness(0, 0, 6, 0) },
                new TextBlock { Text = p.Runtime.Running ? $"运行中 · PID {p.Runtime.Pid}" : "未启动", FontSize = 12, Foreground = p.Runtime.Running ? Res("TextPrimaryBrush") : Res("TextMutedBrush") },
            }
        });
        titleSp.Children.Add(titleRow);
        titleSp.Children.Add(new TextBlock
        {
            Text = $"// {p.ProfileDir}{(p.DisableCsrfProtection ? "   ·   CSRF:关" : "")}{(string.IsNullOrWhiteSpace(p.Note) ? "" : $"   ·   {p.Note}")}",
            FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12,
            Foreground = Res("TextMutedBrush"),
            Margin = new Thickness(0, 8, 0, 0),
        });
        topDock.Children.Add(titleSp);
        heroInner.Children.Add(topDock);
        heroBorder.Child = heroInner;
        hero.Children.Add(heroBorder);
        MainContentPanel.Children.Add(hero);

        if (p.Runtime.Conflicts.Count > 0)
        {
            foreach (var c in p.Runtime.Conflicts)
            {
                MainContentPanel.Children.Add(new Border
                {
                    Background = Res("WarnSoftBrush"),
                    BorderBrush = Res("WarnBrush"),
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Padding = new Thickness(26, 9, 26, 9),
                    Child = new TextBlock { Text = $"⚠ 端口冲突 // {c.Message}", Foreground = Res("WarnBrush"), FontSize = 12.5 },
                });
            }
        }

        // 工具条（无缝单边底线）
        var bar = new Border { BorderBrush = Res("BorderBrushSubtle"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(26, 10, 26, 10) };
        var barDock = new DockPanel();
        if (p.IsMain)
        {
            var prot = new TextBlock { Text = "PROTECTED // MAIN", FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 11.5, Foreground = Res("TextMutedBrush"), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(prot, Dock.Right);
            barDock.Children.Add(prot);
        }
        else
        {
            var delBtn = MakeBtn("删除 / 归档", "DangerBtn", 8, 12, 5);
            delBtn.Click += (_, _) =>
            {
                if (p.Runtime.Running) { MessageBox.Show(this, "该实例正在运行，请先停止后再删除。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
                var (ok, perm) = Dialogs.ShowDeleteDialog(this, p);
                if (!ok) return;
                SafeRun(() => { _svc.DeleteProfile(p.Id, perm); _selectedId = null; SetStatus(perm ? $"已彻底删除 {p.DisplayName}" : $"已归档 {p.DisplayName}"); RefreshAll(); });
            };
            DockPanel.SetDock(delBtn, Dock.Right);
            barDock.Children.Add(delBtn);
        }
        var acts = new WrapPanel();
        var editBtn = MakeBtn("编辑", "BaseBtn", 0, 12, 5);
        editBtn.Click += (_, _) => { if (Dialogs.ShowEditDialog(this, p, _svc, _profiles)) { SetStatus($"已更新 {p.DisplayName}"); RefreshAll(); } };
        var cloneBtn = MakeBtn("克隆", "BaseBtn", 6, 12, 5);
        cloneBtn.Click += (_, _) => { var c = Dialogs.ShowCloneDialog(this, p, _svc, _suggestedPort); if (c is not null) { _selectedId = c.Id; SetStatus($"已克隆 {c.DisplayName}"); RefreshAll(); } };
        var bkBtn = MakeBtn("备份 / 回滚", "BaseBtn", 6, 12, 5);
        bkBtn.Click += (_, _) => Dialogs.ShowBackupsDialog(this, p, _svc, RefreshAll);
        var logBtn = MakeBtn("托管终端", "BaseBtn", 6, 12, 5);
        logBtn.Click += (_, _) => { _consoleProfileId = p.Id; _activeView = "console"; RenderTopbarAndSidebar(); RenderActiveView(); };
        var batBtn = MakeBtn("生成脚本", "BaseBtn", 6, 12, 5);
        batBtn.Click += (_, _) => SafeRun(() => { var path = _svc.GenerateLaunchBatFile(p.Id); SetStatus($"已生成 {path}"); MessageBox.Show(this, $"启动脚本已生成：\n{path}", "成功", MessageBoxButton.OK, MessageBoxImage.Information); });
        var dirBtn = MakeBtn("打开目录", "BaseBtn", 6, 12, 5);
        dirBtn.Click += (_, _) => SafeRun(() => ProcessManager.OpenFolder(p.ProfileDir));
        acts.Children.Add(editBtn); acts.Children.Add(cloneBtn); acts.Children.Add(bkBtn);
        acts.Children.Add(logBtn); acts.Children.Add(batBtn); acts.Children.Add(dirBtn);
        barDock.Children.Add(acts);
        bar.Child = barDock;
        MainContentPanel.Children.Add(bar);

        // 上下文新手轻提示：当只有 1 个主实例且用户未隐藏时显示
        if (_profiles.Count == 1 && !_cfg.HideSingleProfileTip)
        {
            var tipBar = new Border
            {
                Background = Res("AccentSoftBrush"),
                BorderBrush = Res("AccentBrightBrush"),
                BorderThickness = new Thickness(2, 0, 0, 1),
                Padding = new Thickness(24, 10, 24, 10),
            };
            var tipDock = new DockPanel();
            var tipBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var newFirstBtn = MakeBtn("+ 新建第一个 Profile", "PrimaryBtn", 0, 14, 5);
            newFirstBtn.Click += (_, _) => OnOpenWizardClick(this, new RoutedEventArgs());
            var guideBtn = MakeBtn("使用指南", "BaseBtn", 6, 10, 5);
            guideBtn.Click += (_, _) => OnHelpClick(this, new RoutedEventArgs());
            var dismissBtn = MakeBtn("不再提示", "BaseBtn", 6, 10, 5);
            dismissBtn.Click += (_, _) => { _cfg.HideSingleProfileTip = true; _store.Save(_cfg); RenderActiveView(); };
            tipBtns.Children.Add(newFirstBtn); tipBtns.Children.Add(guideBtn); tipBtns.Children.Add(dismissBtn);
            DockPanel.SetDock(tipBtns, Dock.Right);
            tipDock.Children.Add(tipBtns);
            tipDock.Children.Add(new TextBlock
            {
                Text = "提示 // 当前仅检测到 1 个主实例。建议新建独立 Profile 来隔离不同题材的角色卡、世界书与预设。",
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12.5,
                Foreground = Res("TextPrimaryBrush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 14, 0),
            });
            tipBar.Child = tipDock;
            MainContentPanel.Children.Add(tipBar);
        }

        // 无缝 6 格账本条（零悬浮卡片，顶部 2px 酸黄选中条）
        var statsGrid = new Grid();
        for (var i = 0; i < 6; i++) statsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var stats = new (string Key, string Label, int Val)[]
        {
            ("extensions", "拓展", assets.Extensions.Count(e => !e.IsOverridden && e.Enabled)),
            ("characters", "角色卡", assets.Characters.Count),
            ("worlds", "世界书", assets.Worlds.Count),
            ("presets", "预设", assets.Presets.Count),
            ("personas", "User", assets.Personas.Count),
            ("api", "API", assets.Api.TotalKeys),
        };
        for (var i = 0; i < stats.Length; i++)
        {
            var st = stats[i];
            var active = _activeTab == st.Key;
            var cell = new Border
            {
                Background = active ? Res("BgHoverBrush") : Brushes.Transparent,
                BorderBrush = Res("BorderBrushSubtle"),
                BorderThickness = new Thickness(0, 0, i < 5 ? 1 : 0, 1),
                Cursor = System.Windows.Input.Cursors.Hand,
            };
            var inner = new Grid();
            if (active)
                inner.Children.Add(new Rectangle { Height = 2, Fill = Res("AccentBrightBrush"), VerticalAlignment = VerticalAlignment.Top });
            inner.Children.Add(new StackPanel
            {
                Margin = new Thickness(18, 14, 14, 14),
                Children =
                {
                    new DockPanel
                    {
                        Children =
                        {
                            new TextBlock { Text = $"0{i + 1}", FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 11, Foreground = Res("TextMutedBrush"), Opacity = 0.7 }.Apply(el => DockPanel.SetDock(el, Dock.Right)),
                            new TextBlock { Text = st.Label, FontSize = 12, Foreground = active ? Res("TextPrimaryBrush") : Res("TextSubBrush") },
                        }
                    },
                    new TextBlock { Text = st.Val.ToString("D2"), FontSize = 22, FontWeight = FontWeights.SemiBold, FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), Foreground = Res("TextPrimaryBrush"), Margin = new Thickness(0, 4, 0, 0) },
                }
            });
            cell.Child = inner;
            cell.MouseLeftButtonUp += (_, _) => { _activeTab = st.Key; RenderActiveView(); };
            Grid.SetColumn(cell, i);
            statsGrid.Children.Add(cell);
        }
        MainContentPanel.Children.Add(statsGrid);

        // 下方表格详情区
        var bodyWrap = new StackPanel { Margin = new Thickness(26, 20, 26, 28) };
        var sectionTitle = _activeTab switch
        {
            "extensions" => "拓展管理 // EXTENSIONS",
            "characters" => "角色卡 // CHARACTERS",
            "worlds" => "世界书 // WORLDBOOKS",
            "presets" => "预设 // PRESETS",
            "personas" => "USER / PERSONA // 笑脸",
            "api" => "API 密钥与连接 // READONLY",
            _ => _activeTab,
        };
        bodyWrap.Children.Add(new TextBlock
        {
            Text = sectionTitle,
            FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = Res("TextSubBrush"),
            Margin = new Thickness(0, 0, 0, 12),
        });
        bodyWrap.Children.Add(BuildTabContent(p, assets));
        MainContentPanel.Children.Add(bodyWrap);
    }

    private UIElement BuildTabContent(ProfileInfo p, ProfileAssets assets)
    {
        var tableFrame = new Border { BorderBrush = Res("BorderBrushSubtle"), BorderThickness = new Thickness(1) };
        var stack = new StackPanel();
        tableFrame.Child = stack;

        switch (_activeTab)
        {
            case "extensions":
                if (assets.Extensions.Count == 0) return EmptyText("未检测到拓展（放置于 third-party/ 或档内 extensions/ 即可识别）。");
                var hasShadowed = assets.Extensions.Any(e => e.IsOverridden);
                if (hasShadowed)
                {
                    stack.Children.Add(new Border
                    {
                        Background = Res("WarnSoftBrush"),
                        BorderBrush = Res("WarnBrush"),
                        BorderThickness = new Thickness(0, 0, 0, 1),
                        Padding = new Thickness(14, 9, 14, 9),
                        Child = new TextBlock
                        {
                            Text = "提示 // 检测到同名全局与独立插件共存。SillyTavern 优先加载 [独立] 版本且两者共用同一开关，被覆盖的全局副本已锁定为「未生效」。",
                            FontSize = 12,
                            Foreground = Res("WarnBrush"),
                            TextWrapping = TextWrapping.Wrap,
                        },
                    });
                }
                for (var i = 0; i < assets.Extensions.Count; i++)
                {
                    var ext = assets.Extensions[i];
                    var row = MakeLedgerRow(i < assets.Extensions.Count - 1);
                    var dp = new DockPanel();

                    var rightArea = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                    if (ext.IsOverridden)
                    {
                        rightArea.Children.Add(new TextBlock
                        {
                            Text = "已被覆盖 · 未生效",
                            FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"),
                            FontSize = 11.5,
                            Foreground = Res("TextMutedBrush"),
                            VerticalAlignment = VerticalAlignment.Center,
                        });
                    }
                    else
                    {
                        if (ext.Scope == "user" && ext.IsJunction)
                        {
                            var unlinkCopyBtn = MakeBtn("断开为独立", "BaseBtn", 0, 9, 3);
                            unlinkCopyBtn.FontSize = 11.5;
                            unlinkCopyBtn.ToolTip = "断开目录联接并复制成独立副本，用于固定当前版本";
                            unlinkCopyBtn.Click += (_, _) =>
                            {
                                if (MessageBox.Show(this, $"确认将「{ext.DisplayName}」断开目录联接并复制为独立副本？\n之后更新源目录不会影响此档案。", "断开联接", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                                SafeRun(() => { var msg = _svc.UnlinkExtensionToCopy(p.Id, ext.Id); SetStatus(msg); RenderActiveView(); });
                            };
                            var rmLinkBtn = MakeBtn("移除联接", "DangerBtn", 6, 9, 3);
                            rmLinkBtn.FontSize = 11.5;
                            rmLinkBtn.Margin = new Thickness(6, 0, 10, 0);
                            rmLinkBtn.ToolTip = "仅删除联接快捷入口，不会删除源插件目录";
                            rmLinkBtn.Click += (_, _) =>
                            {
                                if (MessageBox.Show(this, $"确认移除「{ext.DisplayName}」的目录联接？\n源目录数据不会被删除。", "移除联接", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                                SafeRun(() => { var msg = _svc.RemoveUserExtensionOverride(p.Id, ext.Id); SetStatus(msg); RenderActiveView(); });
                            };
                            rightArea.Children.Add(unlinkCopyBtn);
                            rightArea.Children.Add(rmLinkBtn);
                        }
                        else if (ext.Scope == "user" && ext.ShadowsGlobal)
                        {
                            var overwriteBtn = MakeBtn("覆盖全局", "BaseBtn", 0, 9, 3);
                            overwriteBtn.FontSize = 11.5;
                            overwriteBtn.ToolTip = "用此独立版替换全局插件（旧全局版会自动备份）";
                            overwriteBtn.Click += (_, _) =>
                            {
                                var gVerText = string.IsNullOrEmpty(ext.GlobalVersion) ? "" : $" v{ext.GlobalVersion}";
                                var uVerText = string.IsNullOrEmpty(ext.Version) ? "" : $" v{ext.Version}";
                                if (MessageBox.Show(this, $"确认用此独立版「{ext.DisplayName}{uVerText}」覆盖全局版本「{gVerText.Trim()}」？\n旧全局版会自动备份到 data/_launcher_backups/，覆盖后所有档案共用同一份插件代码。", "覆盖全局插件", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                                SafeRun(() => { var msg = _svc.PromoteExtensionToGlobal(p.Id, ext.Id, overwriteExisting: true); SetStatus(msg); RefreshAll(); });
                            };
                            var fallbackBtn = MakeBtn("恢复全局", "BaseBtn", 6, 9, 3);
                            fallbackBtn.FontSize = 11.5;
                            fallbackBtn.Margin = new Thickness(6, 0, 10, 0);
                            fallbackBtn.ToolTip = "备份并移除独立副本，回退使用全局版本";
                            fallbackBtn.Click += (_, _) =>
                            {
                                if (MessageBox.Show(this, $"确认移除「{ext.DisplayName}」的独立副本（自动备份），改回使用全局版本？", "恢复全局插件", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                                SafeRun(() => { var msg = _svc.RemoveUserExtensionOverride(p.Id, ext.Id); SetStatus(msg); RefreshAll(); });
                            };
                            rightArea.Children.Add(overwriteBtn);
                            rightArea.Children.Add(fallbackBtn);
                        }
                        else
                        {
                            // 双向模式开关：[ 全局 | 独立 ]
                            var isGlobal = ext.Scope == "global";
                            var modeBorder = new Border
                            {
                                BorderBrush = Res("BorderBrushSubtle"),
                                BorderThickness = new Thickness(1),
                                Margin = new Thickness(0, 0, 10, 0),
                                Height = 24,
                                VerticalAlignment = VerticalAlignment.Center,
                            };
                            var modePanel = new StackPanel { Orientation = Orientation.Horizontal };

                            var segGlobal = new Button
                            {
                                Content = "全局",
                                Padding = new Thickness(9, 0, 9, 0),
                                FontSize = 11,
                                FontWeight = isGlobal ? FontWeights.Bold : FontWeights.Normal,
                                Background = isGlobal ? Res("AccentSoftBrush") : Brushes.Transparent,
                                Foreground = isGlobal ? Res("TextPrimaryBrush") : Res("TextMutedBrush"),
                                BorderBrush = isGlobal ? Res("AccentBrightBrush") : Brushes.Transparent,
                                BorderThickness = isGlobal ? new Thickness(0, 0, 0, 2) : new Thickness(0),
                                FocusVisualStyle = null,
                                Cursor = isGlobal ? System.Windows.Input.Cursors.Arrow : System.Windows.Input.Cursors.Hand,
                                ToolTip = isGlobal ? "当前为全局插件（所有实例共享代码）" : "切换为全局插件：所有实例共享同一份代码，配置仍各自隔离",
                            };
                            if (!isGlobal)
                            {
                                segGlobal.Click += (_, _) =>
                                {
                                    if (MessageBox.Show(this, $"确认将「{ext.DisplayName}」从独立插件切换为全局插件？\n切换后所有实例共用同一份插件代码，但各档配置（settings.json）仍保持独立。", "切换为全局插件", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                                    SafeRun(() => { var msg = _svc.PromoteExtensionToGlobal(p.Id, ext.Id, overwriteExisting: false); SetStatus(msg); RefreshAll(); });
                                };
                            }

                            var segLocal = new Button
                            {
                                Content = "独立",
                                Padding = new Thickness(9, 0, 9, 0),
                                FontSize = 11,
                                FontWeight = !isGlobal ? FontWeights.Bold : FontWeights.Normal,
                                Background = !isGlobal ? Res("AccentSoftBrush") : Brushes.Transparent,
                                Foreground = !isGlobal ? Res("TextPrimaryBrush") : Res("TextMutedBrush"),
                                BorderBrush = !isGlobal ? Res("AccentBrightBrush") : Brushes.Transparent,
                                BorderThickness = !isGlobal ? new Thickness(0, 0, 0, 2) : new Thickness(0),
                                FocusVisualStyle = null,
                                Cursor = !isGlobal ? System.Windows.Input.Cursors.Arrow : System.Windows.Input.Cursors.Hand,
                                ToolTip = !isGlobal ? "当前为独立插件（仅此实例目录持有）" : "切换为独立插件：可选择全部改为独立、仅当前实例分叉，或仅移入当前实例",
                            };
                            if (isGlobal)
                            {
                                segLocal.Click += (_, _) =>
                                {
                                    var (confirmed, mode) = Dialogs.ShowDemoteExtensionDialog(this, p, ext);
                                    if (!confirmed) return;
                                    SafeRun(() => { var msg = _svc.DemoteGlobalExtensionToLocal(p.Id, ext.Id, mode); SetStatus(msg); RefreshAll(); });
                                };
                            }

                            modePanel.Children.Add(segGlobal);
                            modePanel.Children.Add(new Rectangle { Width = 1, Fill = Res("BorderBrushSubtle") });
                            modePanel.Children.Add(segLocal);
                            modeBorder.Child = modePanel;
                            rightArea.Children.Add(modeBorder);
                        }

                        var toggle = new CheckBox
                        {
                            Style = (Style)FindResource("MechanicalToggle"),
                            IsChecked = ext.Enabled,
                            VerticalAlignment = VerticalAlignment.Center,
                        };
                        toggle.Click += (_, _) =>
                        {
                            var disabled = assets.Extensions.Where(e => !e.IsOverridden && !e.Enabled).Select(e => e.DisableKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
                            if (toggle.IsChecked == true) disabled.Remove(ext.DisableKey);
                            else disabled.Add(ext.DisableKey);
                            SafeRun(() => { _svc.UpdateProfile(p.Id, disabledExtensions: disabled); SetStatus($"已切换「{ext.DisplayName}」（重启生效）"); RenderActiveView(); });
                        };
                        rightArea.Children.Add(toggle);
                    }
                    DockPanel.SetDock(rightArea, Dock.Right);
                    dp.Children.Add(rightArea);

                    var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Opacity = ext.IsOverridden ? 0.58 : 1.0 };
                    left.Children.Add(new TextBlock { Text = $"{i + 1:D2}", FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 12, Foreground = Res("TextMutedBrush"), Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center });
                    left.Children.Add(new TextBlock { Text = ext.DisplayName, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Res("TextPrimaryBrush"), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center });
                    left.Children.Add(new TextBlock { Text = ext.Id, FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 12, Foreground = Res("TextMutedBrush"), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
                    if (!string.IsNullOrEmpty(ext.Version))
                        left.Children.Add(new TextBlock { Text = $"v{ext.Version}", FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 12, Foreground = Res("TextSubBrush"), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
                    left.Children.Add(new TextBlock { Text = ext.Scope == "global" ? "[全局]" : "[独立]", FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 11.5, Foreground = Res("TextMutedBrush"), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
                    if (ext.IsOverridden)
                        left.Children.Add(new TextBlock { Text = "[已被独立版覆盖]", FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 11.5, Foreground = Res("WarnBrush"), VerticalAlignment = VerticalAlignment.Center });
                    else if (ext.IsJunction)
                        left.Children.Add(new TextBlock { Text = "[联接共享]", FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 11.5, Foreground = Res("AccentBrush"), VerticalAlignment = VerticalAlignment.Center, ToolTip = $"目标：{ext.LinkTarget ?? "未知"}" });
                    else if (ext.ShadowsGlobal)
                        left.Children.Add(new TextBlock { Text = $"[覆盖全局{(string.IsNullOrEmpty(ext.GlobalVersion) ? "" : $" v{ext.GlobalVersion}")}]", FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 11.5, Foreground = Res("WarnBrush"), VerticalAlignment = VerticalAlignment.Center });
                    dp.Children.Add(left);
                    row.Child = dp;
                    stack.Children.Add(row);
                }
                return tableFrame;

            case "characters":
                if (assets.Characters.Count == 0) return EmptyText("暂无角色卡");
                var wp = new WrapPanel();
                foreach (var c in assets.Characters)
                {
                    var card = new Border { Width = 236, Background = Res("BgCardBrush"), BorderBrush = Res("BorderBrushSubtle"), BorderThickness = new Thickness(1), Padding = new Thickness(10), Margin = new Thickness(0, 0, 8, 8) };
                    var sp = new StackPanel { Orientation = Orientation.Horizontal };
                    if (c.IsImage) sp.Children.Add(MakeThumb(c.FullPath, 42, 56));
                    sp.Children.Add(new StackPanel
                    {
                        Margin = new Thickness(10, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            new TextBlock { Text = c.Name, FontWeight = FontWeights.SemiBold, Foreground = Res("TextPrimaryBrush"), MaxWidth = 160, TextTrimming = TextTrimming.CharacterEllipsis },
                            new TextBlock { Text = $"{c.Size / 1024.0:F1} KB", FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 11.5, Foreground = Res("TextMutedBrush") },
                        }
                    });
                    card.Child = sp;
                    wp.Children.Add(card);
                }
                return wp;

            case "worlds":
                if (assets.Worlds.Count == 0) return EmptyText("暂无世界书");
                for (var i = 0; i < assets.Worlds.Count; i++)
                {
                    var w = assets.Worlds[i];
                    var r = MakeLedgerRow(i < assets.Worlds.Count - 1);
                    r.Child = new DockPanel
                    {
                        Children =
                        {
                            new TextBlock { Text = $"{w.EntryCount} 条目 // {w.Size / 1024.0:F1} KB", FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 12, Foreground = Res("TextSubBrush") }.Apply(el => DockPanel.SetDock(el, Dock.Right)),
                            new TextBlock { Text = $"{i + 1:D2}   {w.Name}", FontSize = 13, FontWeight = FontWeights.Medium, Foreground = Res("TextPrimaryBrush") },
                        }
                    };
                    stack.Children.Add(r);
                }
                return tableFrame;

            case "presets":
                if (assets.Presets.Count == 0) return EmptyText("暂无 OpenAI Settings 预设");
                for (var i = 0; i < assets.Presets.Count; i++)
                {
                    var x = assets.Presets[i];
                    var r = MakeLedgerRow(i < assets.Presets.Count - 1);
                    r.Child = new DockPanel
                    {
                        Children =
                        {
                            new TextBlock { Text = $"{x.Size / 1024.0:F1} KB", FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 12, Foreground = Res("TextSubBrush") }.Apply(el => DockPanel.SetDock(el, Dock.Right)),
                            new TextBlock { Text = $"{i + 1:D2}   {x.Name}", FontSize = 13, FontWeight = FontWeights.Medium, Foreground = Res("TextPrimaryBrush") },
                        }
                    };
                    stack.Children.Add(r);
                }
                return tableFrame;

            case "personas":
                if (assets.Personas.Count == 0) return EmptyText("暂无 User / Persona");
                var pwp = new WrapPanel();
                foreach (var u in assets.Personas)
                {
                    var card = new Border { Width = 240, Background = Res("BgCardBrush"), BorderBrush = Res("BorderBrushSubtle"), BorderThickness = new Thickness(1), Padding = new Thickness(10), Margin = new Thickness(0, 0, 8, 8) };
                    var sp = new StackPanel { Orientation = Orientation.Horizontal };
                    if (u.HasAvatarFile) sp.Children.Add(MakeThumb(u.FullAvatarPath, 44, 44));
                    sp.Children.Add(new StackPanel
                    {
                        Margin = new Thickness(10, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            new TextBlock { Text = u.IsDefault ? $"{u.Name} [默认]" : u.Name, FontWeight = FontWeights.SemiBold, Foreground = Res("TextPrimaryBrush"), MaxWidth = 160, TextTrimming = TextTrimming.CharacterEllipsis },
                            new TextBlock { Text = !string.IsNullOrEmpty(u.Title) ? u.Title : $"{u.DescLength} 字", FontSize = 11.5, Foreground = Res("TextMutedBrush"), MaxWidth = 160, TextTrimming = TextTrimming.CharacterEllipsis },
                        }
                    });
                    card.Child = sp;
                    pwp.Children.Add(card);
                }
                return pwp;

            case "api":
                var a = assets.Api;
                var infoRow = MakeLedgerRow(a.Providers.Count > 0);
                infoRow.Child = new TextBlock
                {
                    Text = $"MAIN_API: {a.MainApi}   //   SOURCE: {a.ChatCompletionSource}   //   MODEL: {a.CustomModel}   //   KEYS: {a.TotalKeys}\nCUSTOM_URL: {a.CustomUrl}",
                    FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"),
                    FontSize = 12,
                    LineHeight = 22,
                    Foreground = Res("TextSubBrush"),
                };
                stack.Children.Add(infoRow);
                for (var i = 0; i < a.Providers.Count; i++)
                {
                    var pr = a.Providers[i];
                    var r = MakeLedgerRow(i < a.Providers.Count - 1);
                    r.Child = new DockPanel
                    {
                        Children =
                        {
                            new TextBlock { Text = $"{pr.Count} 条 · {string.Join(", ", pr.Labels.Take(4))}", FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 12, Foreground = Res("TextSubBrush") }.Apply(el => DockPanel.SetDock(el, Dock.Right)),
                            new TextBlock { Text = pr.Provider, FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 12.5, Foreground = Res("TextPrimaryBrush") },
                        }
                    };
                    stack.Children.Add(r);
                }
                return tableFrame;
        }
        return EmptyText("无数据");
    }

    // ==================== 02 托管终端 ====================

    private void DetachConsoleSubscription()
    {
        if (_subscribedConsole is not null)
        {
            _subscribedConsole.LineReceived -= OnConsoleLineReceived;
            _subscribedConsole = null;
        }
        _consoleRtb = null;
    }

    private void RenderConsoleView()
    {
        DetachConsoleSubscription();
        ConsoleHostGrid.Children.Clear();
        ConsoleHostGrid.RowDefinitions.Clear();
        ConsoleHostGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        ConsoleHostGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        ConsoleHostGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        ConsoleHostGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var p = _profiles.FirstOrDefault(x => x.Id == _consoleProfileId) ?? _profiles.FirstOrDefault();
        if (p is null)
        {
            ConsoleHostGrid.Children.Add(EmptyText("暂无可托管的实例。"));
            return;
        }
        _consoleProfileId = p.Id;

        // 1. 顶部实例终端切换 Tab 条
        var tabBar = new Border { Background = Res("BgSidebarBrush"), BorderBrush = Res("BorderBrushSubtle"), BorderThickness = new Thickness(0, 0, 0, 1) };
        var tabWrap = new WrapPanel();
        foreach (var pr in _profiles)
        {
            var isAct = pr.Id == p.Id;
            var tb = new Button
            {
                Background = isAct ? Res("BgPanelBrush") : Brushes.Transparent,
                BorderBrush = isAct ? Res("AccentBrightBrush") : Res("BorderBrushSubtle"),
                BorderThickness = isAct ? new Thickness(0, 2, 1, 0) : new Thickness(0, 0, 1, 0),
                Foreground = isAct ? Res("TextPrimaryBrush") : Res("TextSubBrush"),
                Padding = new Thickness(16, 10, 16, 10),
                Cursor = System.Windows.Input.Cursors.Hand,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new Rectangle { Width = 6, Height = 6, Fill = pr.Runtime.Running ? Res("StatusOnBrush") : Res("StatusOffBrush"), Margin = new Thickness(0, 0, 8, 0) },
                        new TextBlock { Text = $"{pr.DisplayName}  :{pr.Port}", FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 12, FontWeight = isAct ? FontWeights.SemiBold : FontWeights.Normal },
                    }
                }
            };
            tb.Click += (_, _) => { _consoleProfileId = pr.Id; RenderTopbarAndSidebar(); RenderConsoleView(); };
            tabWrap.Children.Add(tb);
        }
        tabBar.Child = tabWrap;
        Grid.SetRow(tabBar, 0);
        ConsoleHostGrid.Children.Add(tabBar);

        // 2. 控制栏（过滤 / 仅错误 / FOLLOW / 复制 / 清空 / 启停）
        var ctrlBar = new Border { Background = Res("BgPanelBrush"), BorderBrush = Res("BorderBrushSubtle"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(16, 9, 16, 9) };
        var dock = new DockPanel();

        var rightActs = new StackPanel { Orientation = Orientation.Horizontal };
        if (p.Runtime.Running)
        {
            var openBtn = MakeBtn("打开酒馆", "CyanBtn", 0, 10, 4);
            openBtn.Click += (_, _) => SafeRun(() => ProcessManager.OpenBrowser(p.Runtime.Url));
            var rstBtn = MakeBtn("重启", "BaseBtn", 6, 10, 4);
            rstBtn.Click += async (_, _) => await RestartProfileAsync(p);
            var stpBtn = MakeBtn("停止", "DangerBtn", 6, 10, 4);
            stpBtn.Click += async (_, _) => await StopProfileAsync(p);
            rightActs.Children.Add(openBtn); rightActs.Children.Add(rstBtn); rightActs.Children.Add(stpBtn);
        }
        else
        {
            var goBtn = MakeBtn("启动实例", "PrimaryBtn", 0, 14, 5);
            goBtn.Click += async (_, _) => await StartProfileAsync(p);
            rightActs.Children.Add(goBtn);
        }
        DockPanel.SetDock(rightActs, Dock.Right);
        dock.Children.Add(rightActs);

        var leftActs = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        var filterBox = new TextBox { Text = _consoleFilter, Width = 175, Style = (Style)FindResource("DarkTextBox"), Padding = new Thickness(7, 4, 7, 4), FontSize = 12, ToolTip = "按关键字筛选日志" };
        filterBox.TextChanged += (_, _) => { _consoleFilter = filterBox.Text; RefillConsoleBuffer(p); };
        var errChk = new CheckBox { Content = "仅看 ERR", IsChecked = _consoleOnlyErr, Margin = new Thickness(12, 0, 12, 0) };
        errChk.Click += (_, _) => { _consoleOnlyErr = errChk.IsChecked == true; RefillConsoleBuffer(p); };
        var followChk = new CheckBox { Content = "FOLLOW 自动滚屏", IsChecked = _consoleFollow, Margin = new Thickness(0, 0, 12, 0) };
        followChk.Click += (_, _) => _consoleFollow = followChk.IsChecked == true;
        var copyBtn = MakeBtn("复制", "BaseBtn", 0, 10, 4);
        copyBtn.Click += (_, _) =>
        {
            if (_consoleRtb is null) return;
            var text = new TextRange(_consoleRtb.Document.ContentStart, _consoleRtb.Document.ContentEnd).Text;
            Clipboard.SetText(text);
            SetStatus($"已复制 {p.DisplayName} 终端日志");
        };
        var clearBtn = MakeBtn("清空", "BaseBtn", 6, 10, 4);
        clearBtn.Click += (_, _) =>
        {
            _pm.GetConsole(p.Id).Clear();
            ProcessManager.ClearLogs(p, _runtime.StDir);
            RefillConsoleBuffer(p);
            SetStatus($"已清空 {p.DisplayName} 终端缓冲与日志");
        };
        leftActs.Children.Add(filterBox); leftActs.Children.Add(errChk); leftActs.Children.Add(followChk);
        leftActs.Children.Add(copyBtn); leftActs.Children.Add(clearBtn);
        dock.Children.Add(leftActs);
        ctrlBar.Child = dock;
        Grid.SetRow(ctrlBar, 1);
        ConsoleHostGrid.Children.Add(ctrlBar);

        // 2.5 CSRF 多开失效快捷提示条（检测到日志含 Invalid CSRF token 时自动显示）
        var csrfBanner = new Border
        {
            Background = Res("WarnSoftBrush"),
            BorderBrush = Res("WarnBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(16, 8, 16, 8),
            Visibility = Visibility.Collapsed,
        };
        var csrfDock = new DockPanel();
        var csrfActs = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (!p.DisableCsrfProtection)
        {
            var fixCsrfBtn = MakeBtn("关闭此实例 CSRF 并重启", "PrimaryBtn", 0, 12, 4);
            fixCsrfBtn.FontSize = 11.5;
            fixCsrfBtn.Click += async (_, _) =>
            {
                if (p.Listen && MessageBox.Show(this, "该实例已开启对外监听（listen: true），关闭 CSRF 保护会降低安全性。\n确认仍要关闭并重启吗？", "安全提示", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                    return;
                try
                {
                    _svc.UpdateProfile(p.Id, disableCsrfProtection: true);
                    p.DisableCsrfProtection = true;
                    _dismissedCsrfBannerIds.Remove(p.Id);
                    _pm.GetConsole(p.Id).Clear();
                    SetStatus($"已关闭 {p.DisplayName} 的 CSRF 保护，正在重启…");
                    await RestartProfileAsync(p);
                }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, "操作失败", MessageBoxButton.OK, MessageBoxImage.Error); }
            };
            csrfActs.Children.Add(fixCsrfBtn);
        }
        else
        {
            var restartNowBtn = MakeBtn("重启生效", "PrimaryBtn", 0, 12, 4);
            restartNowBtn.FontSize = 11.5;
            restartNowBtn.Click += async (_, _) => await RestartProfileAsync(p);
            csrfActs.Children.Add(restartNowBtn);
        }
        var dismissCsrfBtn = MakeBtn("忽略", "BaseBtn", 6, 9, 4);
        dismissCsrfBtn.FontSize = 11.5;
        dismissCsrfBtn.Click += (_, _) => { _dismissedCsrfBannerIds.Add(p.Id); csrfBanner.Visibility = Visibility.Collapsed; };
        csrfActs.Children.Add(dismissCsrfBtn);
        DockPanel.SetDock(csrfActs, Dock.Right);
        csrfDock.Children.Add(csrfActs);
        csrfDock.Children.Add(new TextBlock
        {
            Text = p.DisableCsrfProtection
                ? "提示 // 已关闭 CSRF 配置，重启此实例后即可消除 Invalid CSRF token 报错。"
                : "提示 // 检测到 Invalid CSRF token（多开网页共用 127.0.0.1 Cookie 会互相覆盖）。纯本机使用可一键关闭保护并重启。",
            Foreground = Res("WarnBrush"),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 12, 0),
        });
        csrfBanner.Child = csrfDock;
        _consoleCsrfBanner = csrfBanner;
        Grid.SetRow(csrfBanner, 2);
        ConsoleHostGrid.Children.Add(csrfBanner);

        // 3. 只读托管终端输出区（护眼深色等宽，实时流追加）
        var doc = new FlowDocument { PagePadding = new Thickness(16, 14, 16, 14), LineHeight = 20 };
        var rtb = new RichTextBox
        {
            Document = doc,
            IsReadOnly = true,
            BorderThickness = new Thickness(0),
            Background = Res("TermBgBrush"),
            Foreground = Dialogs.BrushFromHex("#DCE2EC"),
            FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12.5,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var termFrame = new Border
        {
            Background = Res("TermBgBrush"),
            BorderBrush = Res("TermBorderBrush"),
            BorderThickness = new Thickness(0),
            Child = rtb,
        };
        _consoleRtb = rtb;
        Grid.SetRow(termFrame, 3);
        ConsoleHostGrid.Children.Add(termFrame);

        var session = _pm.GetConsole(p.Id);
        _subscribedConsole = session;
        session.LineReceived += OnConsoleLineReceived;

        RefillConsoleBuffer(p);
    }

    private void RefillConsoleBuffer(ProfileInfo p)
    {
        if (_consoleRtb is null) return;
        var doc = _consoleRtb.Document;
        doc.Blocks.Clear();
        var para = new Paragraph { Margin = new Thickness(0) };
        doc.Blocks.Add(para);

        var lines = _pm.GetConsole(p.Id).Snapshot();
        var sawCsrf = lines.Any(l => l.Text.Contains("Invalid CSRF token", StringComparison.OrdinalIgnoreCase));
        if (lines.Count == 0)
        {
            // 若重启了启动器或为外部运行，回填磁盘历史日志
            var (outLog, errLog) = ProcessManager.ReadLogs(p, _runtime.StDir, 150);
            if (outLog.Contains("Invalid CSRF token", StringComparison.OrdinalIgnoreCase)
                || errLog.Contains("Invalid CSRF token", StringComparison.OrdinalIgnoreCase))
                sawCsrf = true;
            if (!string.IsNullOrWhiteSpace(outLog) || !string.IsNullOrWhiteSpace(errLog))
            {
                AppendFormattedLine(para, new ConsoleLogLine { Timestamp = DateTime.Now, Stream = "sys", Text = $"[ATTACHED HISTORICAL LOG] {p.DisplayName} // 以下为磁盘历史输出" });
                foreach (var l in outLog.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries))
                    AppendFormattedLine(para, new ConsoleLogLine { Timestamp = DateTime.Now, Stream = "out", Text = l });
                foreach (var l in errLog.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries))
                    AppendFormattedLine(para, new ConsoleLogLine { Timestamp = DateTime.Now, Stream = "err", Text = l });
            }
            else if (p.Runtime.Running && p.Runtime.Source == "external")
            {
                AppendFormattedLine(para, new ConsoleLogLine { Timestamp = DateTime.Now, Stream = "sys", Text = $"[EXTERNAL TERMINAL] {p.DisplayName} 由外部终端启动 (PID {p.Runtime.Pid})，实时输出位于原窗口。用本启动器重启即可在此完全托管。" });
            }
            else
            {
                AppendFormattedLine(para, new ConsoleLogLine { Timestamp = DateTime.Now, Stream = "sys", Text = $"[READONLY CONSOLE READY] {p.DisplayName} // 点击右上角「启动实例」即可在此实时托管输出（无黑框，无需输入）。" });
            }
        }
        else
        {
            foreach (var line in lines)
            {
                if (PassesConsoleFilter(line)) AppendFormattedLine(para, line);
            }
        }

        if (_consoleCsrfBanner is not null)
            _consoleCsrfBanner.Visibility = sawCsrf && !_dismissedCsrfBannerIds.Contains(p.Id)
                ? Visibility.Visible
                : Visibility.Collapsed;

        if (_consoleFollow) _consoleRtb.ScrollToEnd();
    }

    private void OnConsoleLineReceived(object? sender, ConsoleLogLine line)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_consoleRtb is null) return;
            if (_consoleCsrfBanner is not null
                && !string.IsNullOrEmpty(_consoleProfileId)
                && !_dismissedCsrfBannerIds.Contains(_consoleProfileId)
                && line.Text.Contains("Invalid CSRF token", StringComparison.OrdinalIgnoreCase))
            {
                _consoleCsrfBanner.Visibility = Visibility.Visible;
            }
            if (!PassesConsoleFilter(line)) return;
            if (_consoleRtb.Document.Blocks.LastBlock is not Paragraph para)
            {
                para = new Paragraph { Margin = new Thickness(0) };
                _consoleRtb.Document.Blocks.Add(para);
            }
            AppendFormattedLine(para, line);
            if (_consoleFollow) _consoleRtb.ScrollToEnd();
        });
    }

    private bool PassesConsoleFilter(ConsoleLogLine line)
    {
        if (_consoleOnlyErr && line.Stream != "err") return false;
        if (!string.IsNullOrEmpty(_consoleFilter) && !line.Text.Contains(_consoleFilter, StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    private static void AppendFormattedLine(Paragraph para, ConsoleLogLine line)
    {
        var tsColor = Dialogs.BrushFromHex("#6B7688");
        var (tag, tagColor, textColor) = line.Stream switch
        {
            "err" => ("[ERR]", "#FB7185", "#FECDD3"),
            "sys" => ("[SYS]", "#E1F033", "#E9F266"),
            _ => ("[OUT]", "#7DD3FC", "#E5EAF2"),
        };

        para.Inlines.Add(new Run($"{line.Timestamp:HH:mm:ss} ") { Foreground = tsColor });
        para.Inlines.Add(new Run($"{tag} ") { Foreground = Dialogs.BrushFromHex(tagColor), FontWeight = FontWeights.SemiBold });
        para.Inlines.Add(new Run(line.Text + "\n") { Foreground = Dialogs.BrushFromHex(textColor) });
    }

    // ==================== 03 批量分发 ====================

    private void RenderBroadcastView()
    {
        var head = new Border { BorderBrush = Res("BorderBrushSubtle"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(26, 20, 26, 16) };
        var headDp = new DockPanel();
        var modes = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        foreach (var (m, label) in new[] { ("sync", "从 Profile 同步"), ("upload", "选文件群发"), ("quickApi", "新增 API / 连接"), ("extBatch", "批量开/关拓展") })
        {
            var mb = MakeBtn(label, _bcMode == m ? "PrimaryBtn" : "BaseBtn", 6, 12, 6);
            mb.Click += (_, _) => { _bcMode = m; RenderActiveView(); };
            modes.Children.Add(mb);
        }
        DockPanel.SetDock(modes, Dock.Right);
        headDp.Children.Add(modes);
        headDp.Children.Add(new StackPanel
        {
            Children =
            {
                new TextBlock { Text = "批量分发中心 // DISPATCH", FontSize = 20, FontWeight = FontWeights.Bold },
                new TextBlock { Text = "向多个或全部 Profile 同步预设、API（自动备份+去重）、世界书、角色卡、User 或拓展开关。", Foreground = Res("TextSubBrush"), FontSize = 12.5, Margin = new Thickness(0, 4, 0, 0) },
            }
        });
        head.Child = headDp;
        MainContentPanel.Children.Add(head);

        var grid = new Grid { Margin = new Thickness(26, 20, 26, 28) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.6, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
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
            combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is ComboBoxItem ci && ci.Tag is string id) { _bcSourceId = id; _bcTargets.Remove(id); _bcPresets.Clear(); _bcWorlds.Clear(); _bcChars.Clear(); _bcPersonas.Clear(); _bcExtCodes.Clear(); _bcExtConfigs.Clear(); RenderActiveView(); } };
            leftSp.Children.Add(combo);

            var apiChk = new CheckBox { Content = $"同步 API 与 secrets.json（源含 {srcAssets.Api.TotalKeys} 条密钥）", IsChecked = _bcSyncApi, Margin = new Thickness(0, 2, 0, 8) };
            apiChk.Click += (_, _) => { _bcSyncApi = apiChk.IsChecked == true; RenderActiveView(); };
            leftSp.Children.Add(apiChk);
            if (_bcSyncApi)
            {
                var mp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(22, 0, 0, 10) };
                var r1 = new RadioButton { Content = "安全合并", IsChecked = _bcApiMode == "merge", Margin = new Thickness(0, 0, 14, 0) };
                var r2 = new RadioButton { Content = "覆盖（自动备份）", IsChecked = _bcApiMode == "overwrite" };
                r1.Checked += (_, _) => _bcApiMode = "merge"; r2.Checked += (_, _) => _bcApiMode = "overwrite";
                mp.Children.Add(r1); mp.Children.Add(r2); leftSp.Children.Add(mp);
            }
            AddMiniCheckGroup(leftSp, "预设 (OpenAI Settings)", srcAssets.Presets.Select(x => (x.FileName, x.Name)), _bcPresets);
            AddMiniCheckGroup(leftSp, "世界书", srcAssets.Worlds.Select(x => (x.FileName, x.Name)), _bcWorlds);
            AddMiniCheckGroup(leftSp, "角色卡", srcAssets.Characters.Select(x => (x.FileName, x.Name)), _bcChars);
            AddMiniCheckGroup(leftSp, "User / Persona", srcAssets.Personas.Select(x => (x.FileName, x.Name)), _bcPersonas);
            AddMiniCheckGroup(leftSp, "独立插件代码 (extensions/)", srcAssets.Extensions.Where(x => x.Scope == "user").Select(x => (x.Id, $"{x.DisplayName}{(string.IsNullOrEmpty(x.Version) ? "" : $" v{x.Version}")}{(x.IsJunction ? " [联接]" : "")}")), _bcExtCodes);
            var juncChk = new CheckBox { Content = "使用目录联接共享（Junction，免管理员，改源端全部同步）", IsChecked = _bcUseJunction, FontSize = 12, Margin = new Thickness(0, 6, 0, 2) };
            juncChk.Click += (_, _) => _bcUseJunction = juncChk.IsChecked == true;
            leftSp.Children.Add(juncChk);
            AddMiniCheckGroup(leftSp, "插件配置 (extension_settings)", srcAssets.ExtensionConfigKeys.Select(x => (x.Key, $"{x.Key}{(string.IsNullOrEmpty(x.DisplayHint) ? "" : $" · {x.DisplayHint}")} ({x.SizeBytes / 1024.0:F1} KB)")), _bcExtConfigs);
        }
        else if (_bcMode == "upload")
        {
            leftSp.Children.Add(MakeFieldLabel("资产类型"));
            var cat = new ComboBox { Style = (Style)FindResource("DarkComboBox"), Margin = new Thickness(0, 0, 0, 12) };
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
            row.Children.Add(pickBtn); row.Children.Add(pathBox);
            leftSp.Children.Add(row);
        }
        else if (_bcMode == "quickApi")
        {
            leftSp.Children.Add(new TextBlock { Text = "Key 仅在内存写入目标 secrets.json（自动备份+去重），不保存、不回显。", FontSize = 12, Foreground = Res("TextSubBrush"), Margin = new Thickness(0, 0, 0, 10) });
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

            leftSp.Children.Add(MakeFieldLabel("API Key（留空可仅改 URL/模型）"));
            var keyBox = new PasswordBox { Style = (Style)FindResource("DarkPasswordBox"), Margin = new Thickness(0, 0, 0, 8) };
            leftSp.Children.Add(keyBox);

            leftSp.Children.Add(MakeFieldLabel("统一更新 Custom URL（留空不改）"));
            var urlBox = new TextBox { Text = _qaUrl, Style = (Style)FindResource("DarkTextBox"), Margin = new Thickness(0, 0, 0, 8) };
            urlBox.TextChanged += (_, _) => _qaUrl = urlBox.Text;
            leftSp.Children.Add(urlBox);

            leftSp.Children.Add(MakeFieldLabel("统一更新 Custom 模型（留空不改）"));
            var modBox = new TextBox { Text = _qaModel, Style = (Style)FindResource("DarkTextBox"), Margin = new Thickness(0, 0, 0, 8) };
            modBox.TextChanged += (_, _) => _qaModel = modBox.Text;
            leftSp.Children.Add(modBox);

            leftSp.Children.Add(MakeFieldLabel("新增/更新 Connection Manager 配置名（留空跳过）"));
            var cmBox = new TextBox { Text = _qaCmName, Style = (Style)FindResource("DarkTextBox"), Margin = new Thickness(0, 0, 0, 10) };
            cmBox.TextChanged += (_, _) => _qaCmName = cmBox.Text;
            leftSp.Children.Add(cmBox);

            var actChk = new CheckBox { Content = "将新增 Key 设为当前激活", IsChecked = _qaActive };
            actChk.Click += (_, _) => _qaActive = actChk.IsChecked == true;
            leftSp.Children.Add(actChk);
            leftSp.Tag = keyBox;
        }
        else if (_bcMode == "extBatch" && srcAssets is not null)
        {
            var table = new Border { BorderBrush = Res("BorderBrushSubtle"), BorderThickness = new Thickness(1) };
            var ts = new StackPanel();
            var effExts = srcAssets.Extensions.Where(e => !e.IsOverridden).ToList();
            for (var i = 0; i < effExts.Count; i++)
            {
                var ext = effExts[i];
                var r = MakeLedgerRow(i < effExts.Count - 1);
                var dp = new DockPanel();
                var sel = new ComboBox { Style = (Style)FindResource("DarkComboBox"), Width = 120 };
                var cur = _extBatch.GetValueOrDefault(ext.Id, "keep");
                foreach (var (v, l) in new[] { ("keep", "保持不变"), ("enable", "统一开启"), ("disable", "统一禁用") })
                    sel.Items.Add(new ComboBoxItem { Content = l, Tag = v, IsSelected = cur == v });
                sel.SelectionChanged += (_, _) => { if (sel.SelectedItem is ComboBoxItem ci && ci.Tag is string v) _extBatch[ext.Id] = v; };
                DockPanel.SetDock(sel, Dock.Right);
                dp.Children.Add(sel);
                dp.Children.Add(new TextBlock { Text = $"{i + 1:D2}   {ext.DisplayName}  [{(ext.Scope == "global" ? "全局" : "独立")}]", VerticalAlignment = VerticalAlignment.Center, Foreground = Res("TextPrimaryBrush") });
                r.Child = dp;
                ts.Children.Add(r);
            }
            table.Child = ts;
            leftSp.Children.Add(table);
        }
        leftCard.Child = leftSp;
        Grid.SetColumn(leftCard, 0);
        grid.Children.Add(leftCard);

        var rightCard = new Border { Style = (Style)FindResource("CardBorder") };
        var rightSp = new StackPanel();
        var rtHead = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var btns = new StackPanel { Orientation = Orientation.Horizontal };
        var allBtn = MakeBtn("全选", "BaseBtn", 0, 8, 3);
        allBtn.Click += (_, _) => { foreach (var p in _profiles) if (_bcMode != "sync" || p.Id != _bcSourceId) _bcTargets.Add(p.Id); RenderActiveView(); };
        var noneBtn = MakeBtn("清空", "BaseBtn", 4, 8, 3);
        noneBtn.Click += (_, _) => { _bcTargets.Clear(); RenderActiveView(); };
        btns.Children.Add(allBtn); btns.Children.Add(noneBtn);
        DockPanel.SetDock(btns, Dock.Right);
        rtHead.Children.Add(btns);
        rtHead.Children.Add(new TextBlock { Text = $"目标 Profile [{_bcTargets.Count}]", FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        rightSp.Children.Add(rtHead);

        foreach (var p in _profiles.Where(x => _bcMode != "sync" || x.Id != _bcSourceId))
        {
            var chk = new CheckBox { Content = $"{p.DisplayName}  :{p.Port}", IsChecked = _bcTargets.Contains(p.Id), Margin = new Thickness(0, 0, 0, 8) };
            chk.Click += (_, _) => { if (chk.IsChecked == true) _bcTargets.Add(p.Id); else _bcTargets.Remove(p.Id); };
            rightSp.Children.Add(chk);
        }

        var execBtn = MakeBtn("执行推送", "PrimaryBtn", 0, 20, 9);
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
                Background = Res("TermBgBrush"),
                Foreground = Dialogs.BrushFromHex("#E5EAF2"),
                FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"),
                FontSize = 11.5,
                Padding = new Thickness(9),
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
                    SyncExtensionCodeIds = _bcExtCodes.ToList(),
                    UseJunctionForExtensions = _bcUseJunction,
                    SyncExtensionConfigKeys = _bcExtConfigs.ToList(),
                });
            else if (_bcMode == "upload")
                res = _svc.CopyExternalAssetToProfiles(_bcUploadCategory, _bcUploadPath, _bcTargets);
            else if (_bcMode == "quickApi")
            {
                var key = keyBox?.Password ?? string.Empty;
                res = _svc.PushQuickApi(new QuickApiPushRequest { TargetIds = _bcTargets.ToList(), Provider = _qaProvider, Label = _qaLabel, ApiKey = key, SetActive = _qaActive, CustomUrl = _qaUrl, CustomModel = _qaModel, ConnectionName = _qaCmName });
                if (keyBox is not null) keyBox.Password = string.Empty;
            }
            else
                res = _svc.Broadcast(new BroadcastRequest { SourceId = _bcSourceId, TargetIds = _bcTargets.ToList(), EnableExtensions = _extBatch.Where(kv => kv.Value == "enable").Select(kv => kv.Key).ToList(), DisableExtensions = _extBatch.Where(kv => kv.Value == "disable").Select(kv => kv.Key).ToList() });
            _bcReport = string.Join(Environment.NewLine, res.Select(r => r.Ok ? $"✔ {r.DisplayName}: {r.Message}" : $"✖ {r.TargetId}: {r.Message}"));
            SetStatus($"推送完成：{res.Count(r => r.Ok)}/{res.Count} 成功");
            RefreshAll();
        });
    }

    // ==================== 04 差异体检 ====================

    private void RenderDiffView()
    {
        var head = new Border { BorderBrush = Res("BorderBrushSubtle"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(26, 20, 26, 16) };
        head.Child = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = "差异体检总览 // HEALTH & DIFF", FontSize = 20, FontWeight = FontWeights.Bold },
                new TextBlock { Text = "密钥使用 SHA-256 哈希比对（零明文），一眼看清哪份 secrets 最新、哪些档缺失预设或密钥。", Foreground = Res("TextSubBrush"), FontSize = 12.5, Margin = new Thickness(0, 4, 0, 0) },
            }
        };
        MainContentPanel.Children.Add(head);

        var wrap = new StackPanel { Margin = new Thickness(26, 18, 26, 28) };
        var rows = _svc.GetHealthRows(_profiles);
        var table = new Border { BorderBrush = Res("BorderBrushSubtle"), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 18) };
        var ts = new StackPanel();
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var row = MakeLedgerRow(i < rows.Count - 1);
            var mtime = r.SecretsMtimeUtc.HasValue ? r.SecretsMtimeUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "—";
            row.Child = new DockPanel
            {
                Children =
                {
                    new TextBlock { Text = $"预设 {r.PresetsCount} · 世界 {r.WorldsCount} · 卡 {r.CharactersCount} · User {r.PersonasCount} · 拓展 {r.EnabledExtensions}", FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 11.5, Foreground = Res("TextSubBrush"), VerticalAlignment = VerticalAlignment.Center }.Apply(el => DockPanel.SetDock(el, Dock.Right)),
                    new TextBlock { Text = $"{i + 1:D2}   {r.DisplayName} (:{r.Port})   KEY:{r.UniqueApiKeys}   SECRETS:{mtime}{(r.IsNewestSecrets ? " [最新]" : "")}   BK:{r.BackupsCount}", FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 12, FontWeight = r.IsNewestSecrets ? FontWeights.SemiBold : FontWeights.Normal, Foreground = r.HasPortConflict ? Res("WarnBrush") : Res("TextPrimaryBrush"), VerticalAlignment = VerticalAlignment.Center },
                }
            };
            ts.Children.Add(row);
        }
        table.Child = ts;
        wrap.Children.Add(table);

        if (_profiles.Count >= 2)
        {
            if (string.IsNullOrEmpty(_diffTargetId) || _diffTargetId == _diffBaseId || !_profiles.Any(p => p.Id == _diffTargetId))
                _diffTargetId = _profiles.First(p => p.Id != _diffBaseId).Id;

            var cmpCard = new Border { Style = (Style)FindResource("CardBorder") };
            var cs = new StackPanel();
            var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
            var bSel = new ComboBox { Style = (Style)FindResource("DarkComboBox"), Width = 200 };
            var tSel = new ComboBox { Style = (Style)FindResource("DarkComboBox"), Width = 200 };
            foreach (var pr in _profiles)
            {
                bSel.Items.Add(new ComboBoxItem { Content = pr.DisplayName, Tag = pr.Id, IsSelected = pr.Id == _diffBaseId });
                if (pr.Id != _diffBaseId) tSel.Items.Add(new ComboBoxItem { Content = pr.DisplayName, Tag = pr.Id, IsSelected = pr.Id == _diffTargetId });
            }
            bSel.SelectionChanged += (_, _) => { if (bSel.SelectedItem is ComboBoxItem ci && ci.Tag is string id) { _diffBaseId = id; _lastDiff = null; RenderActiveView(); } };
            tSel.SelectionChanged += (_, _) => { if (tSel.SelectedItem is ComboBoxItem ci && ci.Tag is string id) { _diffTargetId = id; _lastDiff = null; } };
            var runBtn = MakeBtn("开始对比", "PrimaryBtn", 12, 18, 7);
            runBtn.Click += (_, _) => SafeRun(() => { _lastDiff = _svc.CompareProfiles(_diffBaseId, _diffTargetId); RenderActiveView(); });
            bar.Children.Add(new TextBlock { Text = "基准：", VerticalAlignment = VerticalAlignment.Center, Foreground = Res("TextSubBrush") });
            bar.Children.Add(bSel);
            bar.Children.Add(new TextBlock { Text = "   vs   目标：", VerticalAlignment = VerticalAlignment.Center, Foreground = Res("TextSubBrush") });
            bar.Children.Add(tSel);
            bar.Children.Add(runBtn);
            cs.Children.Add(bar);

            if (_lastDiff is not null)
            {
                var d = _lastDiff;
                var dt = new Border { BorderBrush = Res("BorderBrushSubtle"), BorderThickness = new Thickness(1) };
                var ds = new StackPanel();
                ds.Children.Add(MakeDiffLine($"API 密钥缺失：{d.MissingApiKeys} 条 // 连接配置缺失：{d.MissingConnectionProfiles.Count} 个", d.MissingApiKeys > 0 || d.MissingConnectionProfiles.Count > 0, "合并补齐 API", () => { _svc.Broadcast(new BroadcastRequest { SourceId = d.BaseId, TargetIds = [d.TargetId], SyncApi = true, ApiMode = "merge" }); _lastDiff = _svc.CompareProfiles(d.BaseId, d.TargetId); RefreshAll(); }, true));
                ds.Children.Add(MakeDiffLine($"预设：{d.Presets.BaseCount} vs {d.Presets.TargetCount}（缺 {d.Presets.OnlyInBase.Count}）", d.Presets.OnlyInBase.Count > 0, "补齐预设", () => { _svc.Broadcast(new BroadcastRequest { SourceId = d.BaseId, TargetIds = [d.TargetId], Presets = d.Presets.OnlyInBase }); _lastDiff = _svc.CompareProfiles(d.BaseId, d.TargetId); RefreshAll(); }, true));
                ds.Children.Add(MakeDiffLine($"世界书：{d.Worlds.BaseCount} vs {d.Worlds.TargetCount}（缺 {d.Worlds.OnlyInBase.Count}）", d.Worlds.OnlyInBase.Count > 0, "补齐世界书", () => { _svc.Broadcast(new BroadcastRequest { SourceId = d.BaseId, TargetIds = [d.TargetId], Worlds = d.Worlds.OnlyInBase }); _lastDiff = _svc.CompareProfiles(d.BaseId, d.TargetId); RefreshAll(); }, true));
                ds.Children.Add(MakeDiffLine($"角色卡：{d.Characters.BaseCount} vs {d.Characters.TargetCount}（缺 {d.Characters.OnlyInBase.Count}）", d.Characters.OnlyInBase.Count > 0, "补齐角色卡", () => { _svc.Broadcast(new BroadcastRequest { SourceId = d.BaseId, TargetIds = [d.TargetId], Characters = d.Characters.OnlyInBase }); _lastDiff = _svc.CompareProfiles(d.BaseId, d.TargetId); RefreshAll(); }, true));
                ds.Children.Add(MakeDiffLine($"User：{d.Personas.BaseCount} vs {d.Personas.TargetCount}（缺 {d.Personas.OnlyInBase.Count}）", d.Personas.OnlyInBase.Count > 0, "补齐 User", () => { _svc.Broadcast(new BroadcastRequest { SourceId = d.BaseId, TargetIds = [d.TargetId], Personas = d.Personas.OnlyInBase }); _lastDiff = _svc.CompareProfiles(d.BaseId, d.TargetId); RefreshAll(); }, true));
                if (d.Extensions.Count == 0)
                {
                    ds.Children.Add(MakeDiffLine("拓展状态与版本：完全一致", false, "", () => { }, false));
                }
                else
                {
                    for (var ei = 0; ei < d.Extensions.Count; ei++)
                    {
                        var ex = d.Extensions[ei];
                        var verInfo = ex.VersionDiff
                            ? $"  v{(string.IsNullOrEmpty(ex.BaseVersion) ? "?" : ex.BaseVersion)} vs v{(string.IsNullOrEmpty(ex.TargetVersion) ? "?" : ex.TargetVersion)}{(ex.VersionOutdated ? " [版本落后]" : "")}"
                            : (!string.IsNullOrEmpty(ex.BaseVersion) ? $"  v{ex.BaseVersion}" : "");
                        var stateInfo = ex.BaseState != ex.TargetState ? $"  [{ex.BaseState} vs {ex.TargetState}]" : "";
                        var missInfo = ex.MissingInTarget ? "  [目标未安装]" : "";
                        var linkInfo = ex.TargetIsJunction ? "  [已联接]" : "";
                        var row = MakeLedgerRow(ei < d.Extensions.Count - 1);
                        var dp = new DockPanel();
                        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                        if (ex.BaseIsUser && (ex.VersionDiff || ex.MissingInTarget) && !ex.TargetIsJunction)
                        {
                            var syncCodeBtn = MakeBtn("同步代码", ex.VersionOutdated || ex.MissingInTarget ? "PrimaryBtn" : "BaseBtn", 6, 10, 4);
                            syncCodeBtn.FontSize = 11.5;
                            syncCodeBtn.Click += (_, _) => SafeRun(() => { var msg = _svc.SyncExtensionCode(d.BaseId, d.TargetId, ex.Id, false); SetStatus(msg); _lastDiff = _svc.CompareProfiles(d.BaseId, d.TargetId); RefreshAll(); });
                            var linkBtn = MakeBtn("联接共享", "CyanBtn", 6, 10, 4);
                            linkBtn.FontSize = 11.5;
                            linkBtn.ToolTip = "建立 NTFS 目录联接，之后更新基准档即可自动同步";
                            linkBtn.Click += (_, _) => SafeRun(() => { var msg = _svc.LinkExtensionJunction(d.BaseId, d.TargetId, ex.Id); SetStatus(msg); _lastDiff = _svc.CompareProfiles(d.BaseId, d.TargetId); RefreshAll(); });
                            actions.Children.Add(syncCodeBtn);
                            actions.Children.Add(linkBtn);
                        }
                        else if (ex.BaseState != ex.TargetState && ex.BaseState != "无" && ex.TargetState != "无")
                        {
                            var alignBtn = MakeBtn($"设为{ex.BaseState}", "BaseBtn", 6, 10, 4);
                            alignBtn.FontSize = 11.5;
                            alignBtn.Click += (_, _) => SafeRun(() =>
                            {
                                var req = new BroadcastRequest { SourceId = d.BaseId, TargetIds = [d.TargetId] };
                                if (ex.BaseState == "启用") req.EnableExtensions.Add(ex.Id);
                                else req.DisableExtensions.Add(ex.Id);
                                _svc.Broadcast(req);
                                _lastDiff = _svc.CompareProfiles(d.BaseId, d.TargetId);
                                RefreshAll();
                            });
                            actions.Children.Add(alignBtn);
                        }
                        DockPanel.SetDock(actions, Dock.Right);
                        dp.Children.Add(actions);
                        dp.Children.Add(new TextBlock
                        {
                            Text = $"拓展 · {ex.DisplayName} ({ex.Id}){verInfo}{stateInfo}{missInfo}{linkInfo}",
                            VerticalAlignment = VerticalAlignment.Center,
                            FontSize = 12.5,
                            Foreground = (ex.VersionOutdated || ex.MissingInTarget) ? Res("WarnBrush") : Res("TextPrimaryBrush"),
                        });
                        row.Child = dp;
                        ds.Children.Add(row);
                    }
                }
                dt.Child = ds;
                cs.Children.Add(dt);
            }
            cmpCard.Child = cs;
            wrap.Children.Add(cmpCard);
        }
        MainContentPanel.Children.Add(wrap);
    }

    // ==================== 05 归档箱 ====================

    private void RenderArchivesView()
    {
        var head = new Border { BorderBrush = Res("BorderBrushSubtle"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(26, 20, 26, 16) };
        head.Child = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = "归档箱 // _ARCHIVED", FontSize = 20, FontWeight = FontWeights.Bold },
                new TextBlock { Text = "安全归档的 Profile 可随时恢复或彻底删除。", Foreground = Res("TextSubBrush"), FontSize = 12.5, Margin = new Thickness(0, 4, 0, 0) },
            }
        };
        MainContentPanel.Children.Add(head);

        var wrap = new StackPanel { Margin = new Thickness(26, 18, 26, 28) };
        var items = _svc.ListArchives();
        if (items.Count == 0) { wrap.Children.Add(EmptyText("归档箱为空。")); MainContentPanel.Children.Add(wrap); return; }

        var table = new Border { BorderBrush = Res("BorderBrushSubtle"), BorderThickness = new Thickness(1) };
        var ts = new StackPanel();
        for (var i = 0; i < items.Count; i++)
        {
            var a = items[i];
            var r = MakeLedgerRow(i < items.Count - 1);
            var dp = new DockPanel();
            var btns = new StackPanel { Orientation = Orientation.Horizontal };
            var resBtn = MakeBtn("恢复", "CyanBtn", 0, 12, 4);
            resBtn.Click += (_, _) =>
            {
                var (ok, tid, pt) = Dialogs.ShowRestoreArchiveDialog(this, a, _suggestedPort);
                if (!ok) return;
                SafeRun(() => { var p = _svc.RestoreArchive(a.ArchiveName, tid, pt); SetStatus($"已恢复 {p.DisplayName} (:{p.Port})"); RefreshAll(); });
            };
            var delBtn = MakeBtn("彻底删除", "DangerBtn", 6, 12, 4);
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
                    new TextBlock { Text = $"{i + 1:D2}   {a.OriginalId}  //  {a.ArchiveName}", FontWeight = FontWeights.SemiBold, Foreground = Res("TextPrimaryBrush") },
                    new TextBlock { Text = $"{a.ArchivedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm} · 原端口 :{a.Port?.ToString() ?? "—"} · {a.SizeBytes / 1024.0:F1} KB", FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 11.5, Foreground = Res("TextSubBrush") },
                }
            });
            r.Child = dp;
            ts.Children.Add(r);
        }
        table.Child = ts;
        wrap.Children.Add(table);
        MainContentPanel.Children.Add(wrap);
    }

    // ==================== 06 导入与设置 ====================

    private void RenderSettingsView()
    {
        var head = new Border { BorderBrush = Res("BorderBrushSubtle"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(26, 20, 26, 16) };
        head.Child = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = "导入与设置 // SYSTEM CONFIG", FontSize = 20, FontWeight = FontWeights.Bold },
                new TextBlock { Text = "绑定 SillyTavern 本体（引用/复制双模式）、切换浅色 / 暗色主题与检查更新。", Foreground = Res("TextSubBrush"), FontSize = 12.5, Margin = new Thickness(0, 4, 0, 0) },
            }
        };
        MainContentPanel.Children.Add(head);

        var wrap = new StackPanel { Margin = new Thickness(26, 18, 26, 28) };

        // 主题选择卡（A Slate Studio / C Graphite Signal）
        var themeCard = new Border { Style = (Style)FindResource("CardBorder"), Margin = new Thickness(0, 0, 0, 16) };
        var thSp = new StackPanel();
        thSp.Children.Add(new TextBlock { Text = "界面主题", FontSize = 15, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 10) });
        var thRow = new StackPanel { Orientation = Orientation.Horizontal };
        var btnSlate = MakeBtn("浅色（Slate）", ThemeManager.CurrentTheme == ThemeManager.ThemeSlate ? "PrimaryBtn" : "BaseBtn", 0, 16, 8);
        btnSlate.Click += (_, _) => SetTheme(ThemeManager.ThemeSlate);
        var btnGraphite = MakeBtn("暗色（Graphite）", ThemeManager.CurrentTheme == ThemeManager.ThemeGraphite ? "PrimaryBtn" : "BaseBtn", 10, 16, 8);
        btnGraphite.Click += (_, _) => SetTheme(ThemeManager.ThemeGraphite);
        thRow.Children.Add(btnSlate); thRow.Children.Add(btnGraphite);
        thSp.Children.Add(thRow);
        themeCard.Child = thSp;
        wrap.Children.Add(themeCard);

        // 本体状态
        var stCard = new Border { Style = (Style)FindResource("CardBorder"), Margin = new Thickness(0, 0, 0, 16) };
        stCard.Child = new TextBlock
        {
            Text = $"本体状态：{(_runtime.Valid ? "✔ 有效" : "✖ 无效")}   //   版本：v{_runtime.Version ?? "?"}   //   模式：{(_runtime.StMode == "copy" ? "PORTABLE" : "REF")}   //   依赖：{(_runtime.HasNodeModules ? "已安装" : "未安装")}\n本体路径：{_runtime.StDir}\nProfiles：{_runtime.ProfilesDir}",
            FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12,
            LineHeight = 24,
            Foreground = Res("TextSubBrush"),
        };
        wrap.Children.Add(stCard);

        // 导入酒馆本体
        var impCard = new Border { Style = (Style)FindResource("CardBorder"), Margin = new Thickness(0, 0, 0, 16) };
        var is_ = new StackPanel();
        is_.Children.Add(new TextBlock { Text = "导入 / 切换 SillyTavern 本体", FontSize = 15, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 10) });
        var pathDock = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var browseBtn = MakeBtn("选择文件夹…", "CyanBtn", 8, 12, 6);
        DockPanel.SetDock(browseBtn, Dock.Right);
        var srcBox = new TextBox { Text = _runtime.StDir, Style = (Style)FindResource("DarkTextBox") };
        browseBtn.Click += (_, _) =>
        {
            using var fbd = new FolderBrowserDialog { Description = "选择 SillyTavern 本体根目录（含 server.js）" };
            if (fbd.ShowDialog() == System.Windows.Forms.DialogResult.OK) srcBox.Text = fbd.SelectedPath;
        };
        pathDock.Children.Add(browseBtn); pathDock.Children.Add(srcBox);
        is_.Children.Add(pathDock);

        var rbRef = new RadioButton { Content = "引用路径模式（推荐，省磁盘）", IsChecked = _cfg.StMode != "copy", Margin = new Thickness(0, 0, 0, 6) };
        var rbCopy = new RadioButton { Content = "复制导入模式（完整复制到 runtime/SillyTavern/）", IsChecked = _cfg.StMode == "copy", Margin = new Thickness(0, 0, 0, 8) };
        var relChk = new CheckBox { Content = "优先保存相对路径", IsChecked = true, Margin = new Thickness(0, 0, 0, 6) };
        var portProfChk = new CheckBox { Content = "复制模式时同时把 Profiles 目录切到 ./profiles", IsChecked = false, Margin = new Thickness(0, 0, 0, 12) };
        is_.Children.Add(rbRef); is_.Children.Add(rbCopy); is_.Children.Add(relChk); is_.Children.Add(portProfChk);

        var impBtn = MakeBtn("导入 / 切换本体", "PrimaryBtn", 0, 20, 8);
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
        wrap.Children.Add(impCard);

        // 启动器版本与更新
        var verCard = new Border { Style = (Style)FindResource("CardBorder"), Margin = new Thickness(0, 0, 0, 16) };
        var verDock = new DockPanel();
        var verBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var chkUpdBtn = MakeBtn("检查更新", "BaseBtn", 0, 14, 6);
        chkUpdBtn.Click += async (_, _) => await CheckForUpdatesAsync(silent: false);
        verBtns.Children.Add(chkUpdBtn);
        if (_availableUpdate?.HasUpdate == true)
        {
            var openUpdBtn = MakeBtn($"更新至 v{_availableUpdate.LatestVersion}", "PrimaryBtn", 8, 16, 6);
            openUpdBtn.Click += (_, _) => UpdateDialog.Show(this, _availableUpdate, () => { _exiting = true; Close(); });
            verBtns.Children.Add(openUpdBtn);
        }
        DockPanel.SetDock(verBtns, Dock.Right);
        verDock.Children.Add(verBtns);
        verDock.Children.Add(new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = $"ST-Launcher v{UpdateChecker.AppVersion}", FontSize = 14.5, FontWeight = FontWeights.Bold },
                new TextBlock
                {
                    Text = string.IsNullOrEmpty(_updateStatusText) ? "启动时静默检查 GitHub Releases 最新版本。" : _updateStatusText,
                    FontSize = 12,
                    Foreground = Res("TextSubBrush"),
                    Margin = new Thickness(0, 3, 0, 0),
                },
            }
        });
        verCard.Child = verDock;
        wrap.Children.Add(verCard);

        // 多开兼容性（CSRF 保护）
        var csrfDisabledCount = _profiles.Count(x => x.DisableCsrfProtection);
        var csrfListenCount = _profiles.Count(x => x.Listen);
        var csrfCard = new Border { Style = (Style)FindResource("CardBorder"), Margin = new Thickness(0, 0, 0, 16) };
        var csrfSp = new StackPanel();
        csrfSp.Children.Add(new TextBlock { Text = "多开兼容性（CSRF 保护）", FontSize = 15, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 6) });
        csrfSp.Children.Add(new TextBlock
        {
            Text = $"酒馆默认开启 CSRF 保护。同一个浏览器同时打开多个 127.0.0.1 页面时，Cookie 会互相覆盖并报错 Invalid CSRF token。当前 {csrfDisabledCount}/{_profiles.Count} 个实例已关闭保护（改后需重启生效）。",
            FontSize = 12,
            Foreground = Res("TextSubBrush"),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 19,
            Margin = new Thickness(0, 0, 0, 12),
        });
        var csrfBtnRow = new WrapPanel();
        var offLocalBtn = MakeBtn("关闭纯本机实例 CSRF", "BaseBtn", 0, 14, 6);
        offLocalBtn.Click += (_, _) =>
        {
            var skipNote = csrfListenCount > 0 ? $"（会自动跳过 {csrfListenCount} 个对外监听 listen: true 的实例）" : "";
            if (MessageBox.Show(this, $"确认关闭所有纯本机实例的 CSRF 保护{skipNote}？\n修改前会自动备份 config.yaml，重启对应实例后生效。", "批量关闭 CSRF", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            SafeRun(() =>
            {
                var res = _svc.SetCsrfProtectionBatch(disableCsrf: true, skipListening: true);
                _csrfBatchStatus = string.Join(" · ", res.Select(r => $"{r.DisplayName}:{r.Message}"));
                SetStatus("已批量更新纯本机实例 CSRF 配置");
                RefreshAll();
            });
        };
        var onAllBtn = MakeBtn("恢复全部 CSRF 保护", "BaseBtn", 8, 14, 6);
        onAllBtn.Click += (_, _) =>
        {
            if (MessageBox.Show(this, "确认恢复所有实例的 CSRF 保护（disableCsrfProtection: false）？\n修改前会自动备份 config.yaml，重启对应实例后生效。", "批量恢复 CSRF", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            SafeRun(() =>
            {
                var res = _svc.SetCsrfProtectionBatch(disableCsrf: false, skipListening: false);
                _csrfBatchStatus = string.Join(" · ", res.Select(r => $"{r.DisplayName}:{r.Message}"));
                SetStatus("已批量恢复 CSRF 保护配置");
                RefreshAll();
            });
        };
        csrfBtnRow.Children.Add(offLocalBtn);
        csrfBtnRow.Children.Add(onAllBtn);
        csrfSp.Children.Add(csrfBtnRow);
        if (!string.IsNullOrEmpty(_csrfBatchStatus))
        {
            csrfSp.Children.Add(new TextBlock
            {
                Text = _csrfBatchStatus,
                FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"),
                FontSize = 11.5,
                Foreground = Res("TextMutedBrush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 10, 0, 0),
            });
        }
        csrfCard.Child = csrfSp;
        wrap.Children.Add(csrfCard);

        // 启动器偏好
        var prefCard = new Border { Style = (Style)FindResource("CardBorder") };
        var ps = new StackPanel();
        ps.Children.Add(new TextBlock { Text = "偏好设置", FontSize = 15, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 10) });
        ps.Children.Add(MakeFieldLabel("Profiles 根目录"));
        var profDock = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var pBrowse = MakeBtn("选择…", "BaseBtn", 8, 12, 5);
        DockPanel.SetDock(pBrowse, Dock.Right);
        var pBox = new TextBox { Text = _cfg.ProfilesDir, Style = (Style)FindResource("DarkTextBox") };
        pBrowse.Click += (_, _) => { using var fbd = new FolderBrowserDialog(); if (fbd.ShowDialog() == System.Windows.Forms.DialogResult.OK) pBox.Text = fbd.SelectedPath; };
        profDock.Children.Add(pBrowse); profDock.Children.Add(pBox);
        ps.Children.Add(profDock);

        ps.Children.Add(MakeFieldLabel("默认启动方式"));
        var lm = new ComboBox { Style = (Style)FindResource("DarkComboBox"), Width = 290, HorizontalAlignment = System.Windows.HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 10) };
        lm.Items.Add(new ComboBoxItem { Content = "内置托管终端（无黑框，实时输出）", Tag = "background", IsSelected = _cfg.LaunchMode != "terminal" });
        lm.Items.Add(new ComboBoxItem { Content = "弹出独立 cmd 终端窗口", Tag = "terminal", IsSelected = _cfg.LaunchMode == "terminal" });
        ps.Children.Add(lm);

        ps.Children.Add(MakeFieldLabel("新建默认勾选拓展 ID（逗号分隔）"));
        var extBox = new TextBox { Text = string.Join(", ", _cfg.DefaultExtensions), Style = (Style)FindResource("DarkTextBox"), Margin = new Thickness(0, 0, 0, 10) };
        ps.Children.Add(extBox);

        var trayChk = new CheckBox { Content = "关闭主窗口时最小化到系统托盘（不中断托管进程）", IsChecked = _cfg.MinimizeToTray, Margin = new Thickness(0, 0, 0, 12) };
        ps.Children.Add(trayChk);

        var saveBtn = MakeBtn("保存设置", "PrimaryBtn", 0, 20, 8);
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
        wrap.Children.Add(prefCard);

        MainContentPanel.Children.Add(wrap);
    }

    // ==================== 进程控制与主题切换 ====================

    private void SetTheme(string themeId)
    {
        _cfg.Theme = themeId;
        _store.Save(_cfg);
        ThemeManager.Apply(themeId);
        BtnThemeToggle.Content = ThemeManager.CurrentTheme == ThemeManager.ThemeSlate ? "THEME // 浅" : "THEME // 暗";
        RenderTopbarAndSidebar();
        RenderActiveView();
        SetStatus($"已切换主题：{(ThemeManager.CurrentTheme == ThemeManager.ThemeSlate ? "浅色 (Slate)" : "暗色 (Graphite)")}");
    }

    private void OnToggleThemeClick(object sender, RoutedEventArgs e)
    {
        var next = ThemeManager.CurrentTheme == ThemeManager.ThemeSlate ? ThemeManager.ThemeGraphite : ThemeManager.ThemeSlate;
        SetTheme(next);
    }

    private void OnMinClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaxClick(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private async Task CheckForUpdatesAsync(bool silent)
    {
        if (!silent)
        {
            _updateStatusText = "正在检查更新…";
            SetStatus("正在检查 GitHub 最新版本…");
            RenderActiveView();
        }
        var res = await UpdateChecker.CheckLatestReleaseAsync(UpdateChecker.AppVersion);
        if (res.HasUpdate)
        {
            _availableUpdate = res;
            _updateStatusText = $"发现新版本 v{res.LatestVersion}（当前 v{res.CurrentVersion}）";
            BtnUpdateBadge.Content = $"UPDATE v{res.LatestVersion}";
            BtnUpdateBadge.Visibility = Visibility.Visible;
            SetStatus($"发现新版本 v{res.LatestVersion}，可点击顶栏更新");
            if (!silent)
            {
                RenderActiveView();
                UpdateDialog.Show(this, res, () => { _exiting = true; Close(); });
            }
        }
        else if (!string.IsNullOrEmpty(res.Error))
        {
            _updateStatusText = $"检查失败：{res.Error}";
            if (!silent)
            {
                SetStatus("检查更新失败");
                RenderActiveView();
                MessageBox.Show(this, $"无法检查更新：{res.Error}", "检查更新", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        else
        {
            _updateStatusText = $"当前已是最新版本 (v{UpdateChecker.AppVersion})";
            if (!silent)
            {
                SetStatus("当前已是最新版本");
                RenderActiveView();
                MessageBox.Show(this, $"当前版本 v{UpdateChecker.AppVersion} 已是最新版。", "检查更新", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
    }

    private void OnUpdateBadgeClick(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate is not null)
            UpdateDialog.Show(this, _availableUpdate, () => { _exiting = true; Close(); });
    }

    private async Task StartProfileAsync(ProfileInfo p)
    {
        if (!_runtime.Valid) { MessageBox.Show(this, "请先导入有效的 SillyTavern 本体。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        try
        {
            _startingIds.Add(p.Id);
            _consoleProfileId = p.Id;
            RenderActiveView();
            _pm.Launch(p, _runtime.StDir, _cfg.LaunchMode);
            SetStatus($"正在拉起 {p.DisplayName} (:{p.Port})…");
            for (var i = 0; i < 16; i++)
            {
                await Task.Delay(650);
                RefreshRuntimeOnly();
                if (p.Runtime.Running) break;
            }
            _startingIds.Remove(p.Id);
            if (p.Runtime.Running) { SetStatus($"{p.DisplayName} 已上线 :{p.Runtime.ActivePort}"); }
            else SetStatus($"{p.DisplayName} 已拉起，可在「02 托管终端」查看输出");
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
            SetStatus($"正在重启 {p.DisplayName}…");
            await _pm.RestartAsync(p, _runtime.StDir, _cfg.LaunchMode);
            await Task.Delay(1200);
            RefreshAll();
            SetStatus($"{p.DisplayName} 已重启");
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "重启失败", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private async Task StopProfileAsync(ProfileInfo p)
    {
        if (!p.Runtime.Pid.HasValue) return;
        try
        {
            await _pm.StopAsync(p.Runtime.Pid.Value);
            SetStatus($"已停止 {p.DisplayName}");
            RefreshAll();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "停止失败", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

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

    private void OpenOnboarding()
    {
        var ob = new OnboardingWindow(_store) { Owner = this };
        ob.ShowDialog();
        RefreshAll();
        if (ob.ResultAction == OnboardingAction.OpenNewProfileWizard)
        {
            OnOpenWizardClick(this, new RoutedEventArgs());
        }
    }

    private void OnHelpClick(object sender, RoutedEventArgs e)
    {
        var act = HelpGuideDialog.Show(this);
        if (act == HelpGuideDialog.HelpAction.RerunOnboarding) StartGuidedTour();
        else if (act == HelpGuideDialog.HelpAction.OpenNewProfileWizard) OnOpenWizardClick(this, new RoutedEventArgs());
    }

    // ==================== 聚光灯箭头引导引擎（Spotlight Guided Tour） ====================

    private void StartGuidedTour()
    {
        _activeView = "instances";
        RenderTopbarAndSidebar();
        RenderActiveView();
        _tourStep = 0;
        TourOverlayCanvas.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, RenderTourStep);
    }

    private void EndGuidedTour(bool markCompleted = true)
    {
        _tourStep = -1;
        TourOverlayCanvas.Visibility = Visibility.Collapsed;
        TourOverlayCanvas.Children.Clear();
        if (markCompleted)
        {
            _cfg.OnboardingCompleted = true;
            _store.Save(_cfg);
        }
    }

    private void RenderTourStep()
    {
        if (_tourStep < 0) return;
        TourOverlayCanvas.Children.Clear();

        var steps = new List<(FrameworkElement? Target, string StepNo, string Title, string Body, string PreferSide)>
        {
            (NavSettings, "01", "先接入你的 SillyTavern 本体", "如果你只有一个酒馆，先点这里选择现有的 SillyTavern 目录（推荐引用模式，不改原存档、不占额外空间）。", "right"),
            (BtnNewProfile, "02", "在这里新建第 1 个独立 Profile", "新 Profile 与主档共用同一个引擎，但角色卡、世界书、预设与聊天完全隔离；端口会自动避开冲突，拓展默认勾选酒馆助手 + 提示词模板。", "right"),
            (_tourLaunchTarget, "03", "一键启动当前实例", "点击启动按钮，会在后台无黑框拉起 SillyTavern；酒馆自身就绪后会自动打开页面，也可随时点「打开酒馆 ↗」重新打开。", "below-left"),
            (NavConsole, "04", "托管终端", "启动后的 STDOUT / STDERR / 退出码都会实时汇聚到这里，支持关键字搜索、仅看错误与一键复制。", "right"),
            (NavSettings, "05", "多开报错 Invalid CSRF token？", "这是最常见的情况：同一个浏览器同时开多个 127.0.0.1 页面会互相覆盖 Cookie。纯本机使用可以在「编辑」或「06 导入与设置」里关闭 CSRF 保护并重启；终端看到报错也会提示一键处理。", "right"),
            (BtnHelp, "06", "随时重播引导与使用指南", "以后想往所有 Profile 群发预设或新 API Key，去「03 批量分发」；随时点右上角「?」可再次播放引导。", "below-left"),
        };

        if (_tourStep >= steps.Count) { EndGuidedTour(); return; }
        var s = steps[_tourStep];
        var w = RootLayoutGrid.ActualWidth;
        var h = RootLayoutGrid.ActualHeight;
        if (w <= 0 || h <= 0) return;

        // 1. 计算目标控件在 RootLayoutGrid 中的精准边界
        Rect hole = new Rect(0, 0, 0, 0);
        var hasTarget = s.Target is not null && s.Target.IsVisible && s.Target.ActualWidth > 0 && s.Target.ActualHeight > 0;
        if (hasTarget)
        {
            var pt = s.Target!.TransformToAncestor(RootLayoutGrid).Transform(new System.Windows.Point(0, 0));
            const double pad = 5;
            hole = new Rect(
                Math.Max(2, pt.X - pad),
                Math.Max(2, pt.Y - pad),
                Math.Min(w - 4, s.Target.ActualWidth + pad * 2),
                Math.Min(h - 4, s.Target.ActualHeight + pad * 2));
        }

        // 2. 半透明聚光灯镂空遮罩（随浅/暗主题自动适配）
        var isLight = ThemeManager.CurrentTheme == ThemeManager.ThemeSlate;
        var maskColor = isLight ? "#7A181C20" : "#A805070A";
        Geometry maskGeo = hasTarget
            ? new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, w, h)), new RectangleGeometry(hole))
            : new RectangleGeometry(new Rect(0, 0, w, h));
        TourOverlayCanvas.Children.Add(new System.Windows.Shapes.Path
        {
            Data = maskGeo,
            Fill = Dialogs.BrushFromHex(maskColor),
        });

        // 3. 高亮边框（随主题取清晰强调色）
        var accentBar = Res("AccentBrightBrush");
        if (hasTarget)
        {
            var ring = new Rectangle
            {
                Width = hole.Width,
                Height = hole.Height,
                Stroke = accentBar,
                StrokeThickness = 2,
                Fill = Brushes.Transparent,
            };
            Canvas.SetLeft(ring, hole.X);
            Canvas.SetTop(ring, hole.Y);
            TourOverlayCanvas.Children.Add(ring);
        }

        // 4. 说明浮标卡片（完全跟随当前浅色/暗色主题）
        const double cardW = 350;
        const double cardH = 192;
        var card = new Border
        {
            Width = cardW,
            Background = Res("BgPanelBrush"),
            BorderBrush = Res("BorderBrushStrong"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(18, 15, 18, 14),
        };
        var inner = new StackPanel();
        inner.Children.Add(new DockPanel
        {
            Margin = new Thickness(0, 0, 0, 8),
            Children =
            {
                new TextBlock { Text = $"{s.StepNo} / {steps.Count:D2}", FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 11.5, Foreground = isLight ? Res("TextMutedBrush") : accentBar, FontWeight = FontWeights.SemiBold }.Apply(el => DockPanel.SetDock(el, Dock.Right)),
                new TextBlock { Text = s.Title, FontSize = 14.5, FontWeight = FontWeights.Bold, Foreground = Res("TextPrimaryBrush") },
            }
        });
        inner.Children.Add(new TextBlock
        {
            Text = s.Body,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12.5,
            LineHeight = 19,
            Foreground = Res("TextSubBrush"),
            Margin = new Thickness(0, 0, 0, 14),
        });

        var footer = new DockPanel();
        var skipBtn = new Button
        {
            Content = "跳过引导",
            Style = (Style)FindResource("BaseBtn"),
            Padding = new Thickness(10, 5, 10, 5),
            FontSize = 12,
        };
        skipBtn.Click += (_, _) => EndGuidedTour(true);
        footer.Children.Add(skipBtn);

        var navRight = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        if (_tourStep > 0)
        {
            var prevBtn = new Button
            {
                Content = "← 上一步",
                Style = (Style)FindResource("BaseBtn"),
                Padding = new Thickness(11, 5, 11, 5),
                Margin = new Thickness(0, 0, 10, 0),
                FontSize = 12,
            };
            prevBtn.Click += (_, _) => { _tourStep--; RenderTourStep(); };
            navRight.Children.Add(prevBtn);
        }
        var isLast = _tourStep == steps.Count - 1;
        var nextBtn = new Button
        {
            Content = isLast ? "完成引导" : "下一步 →",
            Background = Res("CtaBgBrush"),
            Foreground = Res("CtaFgBrush"),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(14, 5, 14, 5),
            FontSize = 12,
            FontWeight = FontWeights.Bold,
            FocusVisualStyle = null,
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        nextBtn.Click += (_, _) =>
        {
            if (isLast) EndGuidedTour(true);
            else { _tourStep++; RenderTourStep(); }
        };
        navRight.Children.Add(nextBtn);
        footer.Children.Add(navRight);
        inner.Children.Add(footer);

        // 左侧 3px 主题强调竖条包裹
        var cardWrap = new Grid();
        cardWrap.Children.Add(card);
        cardWrap.Children.Add(new Rectangle { Width = 3, Fill = accentBar, HorizontalAlignment = System.Windows.HorizontalAlignment.Left });
        card.Child = inner;

        // 5. 计算浮标卡片坐标 + 折线箭头指向目标
        double cardX = (w - cardW) / 2;
        double cardY = (h - cardH) / 2;
        if (hasTarget)
        {
            if (s.PreferSide == "right")
            {
                cardX = Math.Min(w - cardW - 24, hole.Right + 56);
                cardY = Math.Clamp(hole.Y - 12, 54, h - cardH - 36);
                DrawTourArrow(new System.Windows.Point(cardX, cardY + 26), new System.Windows.Point(hole.Right + 4, hole.Y + hole.Height / 2), accentBar);
            }
            else
            {
                cardX = Math.Clamp(hole.Right - cardW - 28, 24, w - cardW - 24);
                cardY = Math.Min(h - cardH - 36, hole.Bottom + 54);
                var arrowStart = new System.Windows.Point(Math.Clamp(hole.X + hole.Width / 2, cardX + 30, cardX + cardW - 30), cardY);
                var arrowEnd = new System.Windows.Point(hole.X + hole.Width / 2, hole.Bottom + 4);
                DrawTourArrow(arrowStart, arrowEnd, accentBar);
            }
        }

        Canvas.SetLeft(cardWrap, cardX);
        Canvas.SetTop(cardWrap, cardY);
        TourOverlayCanvas.Children.Add(cardWrap);
    }

    private void DrawTourArrow(System.Windows.Point from, System.Windows.Point to, Brush brush)
    {
        // 折线引导杆
        var mid = Math.Abs(from.Y - to.Y) < Math.Abs(from.X - to.X)
            ? new System.Windows.Point((from.X + to.X) / 2, to.Y)
            : new System.Windows.Point(to.X, (from.Y + to.Y) / 2);

        TourOverlayCanvas.Children.Add(new Polyline
        {
            Points = [from, mid, to],
            Stroke = brush,
            StrokeThickness = 2,
        });

        // 终点方向三角形箭头
        var dx = to.X - mid.X;
        var dy = to.Y - mid.Y;
        var len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1) return;
        dx /= len; dy /= len;
        var px = -dy; var py = dx;
        const double headLen = 10;
        const double headW = 6;
        var p1 = to;
        var p2 = new System.Windows.Point(to.X - dx * headLen + px * headW, to.Y - dy * headLen + py * headW);
        var p3 = new System.Windows.Point(to.X - dx * headLen - px * headW, to.Y - dy * headLen - py * headW);
        TourOverlayCanvas.Children.Add(new Polygon { Points = [p1, p2, p3], Fill = brush });
    }

    private void OnOpenWizardClick(object sender, RoutedEventArgs e)
    {
        if (!_runtime.Valid || _profiles.Count == 0)
        {
            MessageBox.Show(this, "请先在「06 导入与设置」接入有效的 SillyTavern 本体。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var wz = new NewProfileWizardWindow(_store, _svc, _cfg, _profiles, _suggestedPort) { Owner = this };
        if (wz.ShowDialog() == true && wz.CreatedResult is not null)
        {
            _selectedId = wz.CreatedResult.Profile.Id;
            _consoleProfileId = _selectedId;
            _activeView = "instances";
            SetStatus($"已创建 {wz.CreatedResult.Profile.DisplayName} (:{wz.CreatedResult.Profile.Port})");
            RefreshAll();
            if (wz.LaunchAfterCreate)
            {
                var created = _profiles.FirstOrDefault(x => x.Id == _selectedId);
                if (created is not null) _ = StartProfileAsync(created);
            }
        }
    }

    // ==================== UI 辅助 ====================

    private void AddMiniCheckGroup(StackPanel host, string title, IEnumerable<(string Key, string Label)> items, HashSet<string> set)
    {
        var list = items.ToList();
        var dp = new DockPanel { Margin = new Thickness(0, 10, 0, 4) };
        var btns = new StackPanel { Orientation = Orientation.Horizontal };
        var all = MakeBtn("全选", "BaseBtn", 0, 8, 2); all.FontSize = 11;
        all.Click += (_, _) => { foreach (var i in list) set.Add(i.Key); RenderActiveView(); };
        var none = MakeBtn("清空", "BaseBtn", 4, 8, 2); none.FontSize = 11;
        none.Click += (_, _) => { set.Clear(); RenderActiveView(); };
        btns.Children.Add(all); btns.Children.Add(none);
        DockPanel.SetDock(btns, Dock.Right);
        dp.Children.Add(btns);
        dp.Children.Add(new TextBlock { Text = $"{title} [{set.Count}/{list.Count}]", FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 11.5, Foreground = Res("TextSubBrush"), VerticalAlignment = VerticalAlignment.Center });
        host.Children.Add(dp);

        var inner = new StackPanel();
        foreach (var (k, l) in list)
        {
            var chk = new CheckBox { Content = l, IsChecked = set.Contains(k), FontSize = 12, Margin = new Thickness(0, 3, 0, 3) };
            chk.Click += (_, _) => { if (chk.IsChecked == true) set.Add(k); else set.Remove(k); };
            inner.Children.Add(chk);
        }
        if (list.Count == 0) inner.Children.Add(new TextBlock { Text = "无项目", FontSize = 11.5, Foreground = Res("TextMutedBrush") });
        host.Children.Add(new Border
        {
            Background = Res("BgInputBrush"),
            BorderBrush = Res("BorderBrushSubtle"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(9, 6, 9, 6),
            Child = new ScrollViewer { Content = inner, MaxHeight = 115, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        });
    }

    private Border MakeDiffLine(string text, bool hasFix, string fixLabel, Action onFix, bool bottomBorder)
    {
        var row = MakeLedgerRow(bottomBorder);
        var dp = new DockPanel();
        if (hasFix)
        {
            var btn = MakeBtn(fixLabel, "PrimaryBtn", 8, 12, 4);
            btn.Click += (_, _) => SafeRun(onFix);
            DockPanel.SetDock(btn, Dock.Right);
            dp.Children.Add(btn);
        }
        else
        {
            var ok = new TextBlock { Text = "OK", FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), Foreground = Res("StatusOnBrush"), FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(ok, Dock.Right);
            dp.Children.Add(ok);
        }
        dp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5, Foreground = Res("TextPrimaryBrush") });
        row.Child = dp;
        return row;
    }

    private Border MakeLedgerRow(bool bottomBorder) => new()
    {
        Background = Res("BgPanelBrush"),
        BorderBrush = Res("BorderBrushSubtle"),
        BorderThickness = new Thickness(0, 0, 0, bottomBorder ? 1 : 0),
        Padding = new Thickness(14, 11, 14, 11),
    };

    private TextBlock EmptyText(string s) => new()
    {
        Text = s,
        Foreground = Res("TextMutedBrush"),
        HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
        Margin = new Thickness(0, 26, 0, 26),
    };

    private TextBlock MakeFieldLabel(string s) => new()
    {
        Text = s,
        FontSize = 12,
        FontWeight = FontWeights.SemiBold,
        Foreground = Res("TextSubBrush"),
        Margin = new Thickness(0, 0, 0, 5),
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
