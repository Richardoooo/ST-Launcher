using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms;
using System.Windows.Media;
using System.Windows.Shapes;
using STLauncher.Core;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using MessageBox = System.Windows.MessageBox;
using Orientation = System.Windows.Controls.Orientation;
using RadioButton = System.Windows.Controls.RadioButton;
using Rectangle = System.Windows.Shapes.Rectangle;
using TextBox = System.Windows.Controls.TextBox;
using Path = System.IO.Path;

namespace STLauncher.App;

public enum OnboardingAction
{
    Finish,
    OpenNewProfileWizard,
}

public sealed class OnboardingWindow : Window
{
    private readonly ConfigStore _store;
    private readonly StackPanel _stepBar = new() { Orientation = Orientation.Horizontal };
    private readonly StackPanel _body = new();
    private readonly Button _btnPrev = new() { Content = "← 上一步" };
    private readonly Button _btnNext = new() { Content = "下一步 →" };
    private readonly Button _btnLaunchWizard = new() { Content = "立即新建第一个 Profile →" };
    private readonly Button _btnFinish = new() { Content = "进入主界面" };

    private int _step;
    private string _stPath;
    private string _mode;
    private bool _useRel = true;
    public OnboardingAction ResultAction { get; private set; } = OnboardingAction.Finish;

    public OnboardingWindow(ConfigStore store)
    {
        _store = store;
        var cfg = store.Load();
        var rt = store.GetStRuntimeInfo(cfg);
        _stPath = rt.StDir;
        _mode = cfg.StMode == "copy" ? "copy" : "reference";

        Title = "ST-Launcher // 初始引导";
        Width = 680;
        Height = 520;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Res("BgPanelBrush");
        Foreground = Res("TextPrimaryBrush");
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        System.Windows.Media.TextOptions.SetTextFormattingMode(this, System.Windows.Media.TextFormattingMode.Display);
        System.Windows.Media.TextOptions.SetTextRenderingMode(this, System.Windows.Media.TextRenderingMode.ClearType);

        SourceInitialized += (_, _) => ThemeManager.ApplySmallWindowCorners(this);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Header
        var header = new Border
        {
            Background = Res("BgTitleBrush"),
            BorderBrush = Res("BorderBrushSubtle"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(22, 14, 22, 14),
            Child = new DockPanel
            {
                Children =
                {
                    new TextBlock { Text = "QUICK START // 01-03", FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 11, Foreground = Res("TextMutedBrush"), VerticalAlignment = VerticalAlignment.Center }.Apply(el => DockPanel.SetDock(el, Dock.Right)),
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Children =
                        {
                            new Rectangle { Width = 8, Height = 8, Fill = Res("AccentBrightBrush"), Margin = new Thickness(0, 0, 10, 0) },
                            new TextBlock { Text = "欢迎使用 ST-Launcher", FontSize = 16, FontWeight = FontWeights.Bold },
                        }
                    }
                }
            }
        };
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        // Step bar
        var stepWrap = new Border
        {
            Background = Res("BgSidebarBrush"),
            BorderBrush = Res("BorderBrushSubtle"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(22, 10, 22, 10),
            Child = _stepBar,
        };
        Grid.SetRow(stepWrap, 1);
        root.Children.Add(stepWrap);

        // Body
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(26, 20, 26, 20), Content = _body };
        Grid.SetRow(scroll, 2);
        root.Children.Add(scroll);

        // Footer
        _btnPrev.Style = (Style)FindResource("BaseBtn");
        _btnPrev.Margin = new Thickness(0, 0, 10, 0);
        _btnPrev.Click += (_, _) => { if (_step > 0) { _step--; Render(); } };

        _btnNext.Style = (Style)FindResource("PrimaryBtn");
        _btnNext.Click += (_, _) => OnNext();

        _btnLaunchWizard.Style = (Style)FindResource("PrimaryBtn");
        _btnLaunchWizard.Margin = new Thickness(0, 0, 10, 0);
        _btnLaunchWizard.Click += (_, _) =>
        {
            MarkCompleted();
            ResultAction = OnboardingAction.OpenNewProfileWizard;
            DialogResult = true;
            Close();
        };

        _btnFinish.Style = (Style)FindResource("BaseBtn");
        _btnFinish.Click += (_, _) =>
        {
            MarkCompleted();
            ResultAction = OnboardingAction.Finish;
            DialogResult = true;
            Close();
        };

        var skipBtn = new Button { Content = "跳过引导", Style = (Style)FindResource("BaseBtn"), Padding = new Thickness(12, 6, 12, 6) };
        skipBtn.Click += (_, _) => { MarkCompleted(); ResultAction = OnboardingAction.Finish; Close(); };

        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        rightBtns.Children.Add(_btnPrev);
        rightBtns.Children.Add(_btnLaunchWizard);
        rightBtns.Children.Add(_btnNext);
        rightBtns.Children.Add(_btnFinish);

        var footerDock = new DockPanel();
        footerDock.Children.Add(skipBtn);
        footerDock.Children.Add(rightBtns);

        var footer = new Border
        {
            Background = Res("BgTitleBrush"),
            BorderBrush = Res("BorderBrushSubtle"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(22, 12, 22, 12),
            Child = footerDock,
        };
        Grid.SetRow(footer, 3);
        root.Children.Add(footer);

        Content = root;
        Render();
    }

    private void OnNext()
    {
        if (_step == 0)
        {
            if (!ConfigStore.IsValidStDir(_stPath))
            {
                MessageBox.Show(this, "请先选择一个有效的 SillyTavern 目录（必须包含 server.js、package.json 和 public/）。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            try
            {
                _store.ImportSillyTavern(_stPath, _mode, _useRel);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "绑定失败", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
        }
        if (_step < 2) { _step++; Render(); }
    }

    private void MarkCompleted()
    {
        var cfg = _store.Load();
        cfg.OnboardingCompleted = true;
        _store.Save(cfg);
    }

    private void Render()
    {
        _stepBar.Children.Clear();
        string[] labels = ["01  接入酒馆本体", "02  新建第一个 Profile", "03  三个核心功能"];
        for (var i = 0; i < labels.Length; i++)
        {
            var act = i == _step;
            _stepBar.Children.Add(new Border
            {
                BorderBrush = act ? Res("AccentBrightBrush") : Brushes.Transparent,
                BorderThickness = new Thickness(0, 0, 0, 2),
                Padding = new Thickness(0, 0, 0, 5),
                Margin = new Thickness(0, 0, 22, 0),
                Child = new TextBlock
                {
                    Text = labels[i],
                    FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"),
                    FontSize = 12,
                    FontWeight = act ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = act ? Res("TextPrimaryBrush") : Res("TextMutedBrush"),
                }
            });
        }

        _btnPrev.Visibility = _step > 0 ? Visibility.Visible : Visibility.Collapsed;
        _btnNext.Visibility = _step < 2 ? Visibility.Visible : Visibility.Collapsed;
        _btnLaunchWizard.Visibility = _step == 1 ? Visibility.Visible : Visibility.Collapsed;
        _btnFinish.Visibility = _step == 2 ? Visibility.Visible : Visibility.Collapsed;
        // 第 2 步以「立即新建第一个 Profile →」为主按钮，「下一步 →」降级为线框次按钮，避免两个大白块贴一起！
        _btnNext.Style = (Style)FindResource(_step == 1 ? "BaseBtn" : "PrimaryBtn");
        _btnNext.Margin = new Thickness(0);

        _body.Children.Clear();
        if (_step == 0) RenderStep1();
        else if (_step == 1) RenderStep2();
        else RenderStep3();
    }

    private void RenderStep1()
    {
        _body.Children.Add(new TextBlock { Text = "第一步：告诉启动器你的 SillyTavern 在哪", FontSize = 18, FontWeight = FontWeights.Bold });
        _body.Children.Add(new TextBlock
        {
            Text = "你电脑上只需要留一份 SillyTavern 程序本体。所有新 Profile 都会共用这一份引擎，但各自拥有完全隔离的数据文件夹与端口。",
            TextWrapping = TextWrapping.Wrap,
            Foreground = Res("TextSubBrush"),
            Margin = new Thickness(0, 6, 0, 16),
            LineHeight = 22,
        });

        var pathDock = new DockPanel();
        var browse = new Button { Content = "选择文件夹…", Style = (Style)FindResource("CyanBtn"), Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(12, 6, 12, 6) };
        DockPanel.SetDock(browse, Dock.Right);
        var box = new TextBox { Text = _stPath, Style = (Style)FindResource("DarkTextBox") };
        var status = new TextBlock { FontSize = 12, FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), Margin = new Thickness(0, 6, 0, 14) };

        void CheckDir()
        {
            if (ConfigStore.IsValidStDir(_stPath))
            {
                var hasMods = Directory.Exists(Path.Combine(_stPath, "node_modules"));
                status.Text = hasMods ? "✔ 有效 SillyTavern 本体（node_modules 已就绪）" : "⚠ 有效本体，但未检测到 node_modules（首次启动前需运行 npm install）";
                status.Foreground = Res(hasMods ? "StatusOnBrush" : "WarnBrush");
            }
            else
            {
                status.Text = "✖ 未检测到 server.js / package.json / public/";
                status.Foreground = Res("DangerBrush");
            }
        }
        box.TextChanged += (_, _) => { _stPath = box.Text.Trim(); CheckDir(); };
        browse.Click += (_, _) =>
        {
            using var fbd = new FolderBrowserDialog { Description = "选择 SillyTavern 根目录（含 server.js）" };
            if (fbd.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                _stPath = fbd.SelectedPath;
                box.Text = fbd.SelectedPath;
            }
        };
        CheckDir();
        pathDock.Children.Add(browse);
        pathDock.Children.Add(box);
        _body.Children.Add(pathDock);
        _body.Children.Add(status);

        var rbRef = new RadioButton { Content = "引用原目录（推荐）— 不复制大文件，不改动你原本的存档", IsChecked = _mode != "copy", Margin = new Thickness(0, 0, 0, 8) };
        var rbCopy = new RadioButton { Content = "复制一份到启动器 runtime/（便携独立，适合打包带走）", IsChecked = _mode == "copy", Margin = new Thickness(0, 0, 0, 10) };
        rbRef.Checked += (_, _) => _mode = "reference";
        rbCopy.Checked += (_, _) => _mode = "copy";
        _body.Children.Add(rbRef);
        _body.Children.Add(rbCopy);

        var relChk = new CheckBox { Content = "优先保存相对路径（方便移动整个启动器目录）", IsChecked = _useRel };
        relChk.Click += (_, _) => _useRel = relChk.IsChecked == true;
        _body.Children.Add(relChk);
    }

    private void RenderStep2()
    {
        _body.Children.Add(new TextBlock { Text = "只有一个酒馆？现在就拆出第 1 个独立 Profile", FontSize = 18, FontWeight = FontWeights.Bold });
        _body.Children.Add(new TextBlock
        {
            Text = "主酒馆会自动识别为 Main。想开新题材或测试新预设时，直接新建一个独立 Profile：",
            TextWrapping = TextWrapping.Wrap,
            Foreground = Res("TextSubBrush"),
            Margin = new Thickness(0, 6, 0, 16),
            LineHeight = 22,
        });

        // 极简架构示意图（原生 WPF 无缝块）
        var diagram = new Grid { Margin = new Thickness(0, 0, 0, 18) };
        diagram.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        diagram.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
        diagram.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star) });

        var mainBox = new Border
        {
            Background = Res("BgCardBrush"),
            BorderBrush = Res("BorderBrushSubtle"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14),
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = "01 // Main (主酒馆)", FontWeight = FontWeights.Bold, FontSize = 13.5 },
                    new TextBlock { Text = "端口 :12600 · 原有数据不动", FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 11.5, Foreground = Res("TextMutedBrush"), Margin = new Thickness(0, 4, 0, 0) },
                }
            }
        };
        var arrow = new TextBlock { Text = "──▶", FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), Foreground = Res("AccentBrush"), HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var newBox = new Border
        {
            Background = Res("BgHoverBrush"),
            BorderBrush = Res("AccentBrightBrush"),
            BorderThickness = new Thickness(2, 1, 1, 1),
            Padding = new Thickness(14),
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = "02 // 新 Profile（例如 Touhou / Fate）", FontWeight = FontWeights.Bold, FontSize = 13.5 },
                    new TextBlock { Text = "自动分配空闲端口 · 独立角色卡/世界书/预设/User", FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 11.5, Foreground = Res("TextSubBrush"), Margin = new Thickness(0, 4, 0, 0) },
                }
            }
        };
        Grid.SetColumn(mainBox, 0); Grid.SetColumn(arrow, 1); Grid.SetColumn(newBox, 2);
        diagram.Children.Add(mainBox); diagram.Children.Add(arrow); diagram.Children.Add(newBox);
        _body.Children.Add(diagram);

        var tips = new Border
        {
            BorderBrush = Res("BorderBrushSubtle"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 12, 14, 12),
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = "•  拓展：新建向导默认只勾选「酒馆助手 + 提示词模板」，干净不卡顿", FontSize = 12.5, Margin = new Thickness(0, 0, 0, 6) },
                    new TextBlock { Text = "•  API：支持安全合并 secrets.json，新档开箱就能直接聊天", FontSize = 12.5, Margin = new Thickness(0, 0, 0, 6) },
                    new TextBlock { Text = "•  预设：可以单独指定「从哪个 Profile 导入预设」", FontSize = 12.5 },
                }
            }
        };
        _body.Children.Add(tips);
    }

    private void RenderStep3()
    {
        _body.Children.Add(new TextBlock { Text = "日常顺手记住这 3 个位置就够了", FontSize = 18, FontWeight = FontWeights.Bold });
        _body.Children.Add(new TextBlock { Text = "以后随时点击顶栏右上角的「?」按钮都能重新查看指南或重跑本引导。", Foreground = Res("TextSubBrush"), Margin = new Thickness(0, 6, 0, 16) });

        var cards = new (string Id, string Title, string Desc)[]
        {
            ("02", "托管终端", "启动时默认不弹黑框，所有 STDOUT / STDERR / 退出码实时进内置终端，支持筛选、仅看错误与复制。"),
            ("03", "批量分发中心", "以后拿到新预设或新 API Key，不用一个个档去改——一键群发给选中或全部 Profile，改前自动备份。"),
            ("04", "差异体检 & 归档箱", "SHA-256 哈希脱敏对比哪份 secrets 最新、哪个档缺预设，一键补齐；删除的档先安全进归档箱随时可恢复。"),
            ("05", "多开报错 Invalid CSRF token？", "多个酒馆同时用 127.0.0.1 打开时，浏览器会共用 Cookie 并互相顶掉，导致报错。纯本机可在「编辑」或「06 导入与设置」关闭 CSRF 保护并重启。"),
        };

        var frame = new Border { BorderBrush = Res("BorderBrushSubtle"), BorderThickness = new Thickness(1) };
        var st = new StackPanel();
        for (var i = 0; i < cards.Length; i++)
        {
            var c = cards[i];
            st.Children.Add(new Border
            {
                BorderBrush = Res("BorderBrushSubtle"),
                BorderThickness = new Thickness(0, 0, 0, i < cards.Length - 1 ? 1 : 0),
                Padding = new Thickness(16, 13, 16, 13),
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = $"{c.Id}  //  {c.Title}", FontWeight = FontWeights.SemiBold, FontSize = 13.5 },
                        new TextBlock { Text = c.Desc, FontSize = 12.5, Foreground = Res("TextSubBrush"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) },
                    }
                }
            });
        }
        frame.Child = st;
        _body.Children.Add(frame);
    }

    private Brush Res(string key) => (Brush)System.Windows.Application.Current.Resources[key];
}

public static class HelpGuideDialog
{
    public enum HelpAction { None, RerunOnboarding, OpenNewProfileWizard }

    public static HelpAction Show(Window owner)
    {
        Brush Res(string key) => (Brush)System.Windows.Application.Current.Resources[key];
        var action = HelpAction.None;

        var win = new Window
        {
            Owner = owner,
            Title = "ST-Launcher // 使用指南",
            Width = 660,
            Height = 520,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Res("BgPanelBrush"),
            Foreground = Res("TextPrimaryBrush"),
            UseLayoutRounding = true,
            SnapsToDevicePixels = true,
        };
        win.SourceInitialized += (_, _) => ThemeManager.ApplySmallWindowCorners(win);

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new Border
        {
            Background = Res("BgTitleBrush"),
            BorderBrush = Res("BorderBrushSubtle"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(22, 14, 22, 14),
            Child = new TextBlock { Text = "使用指南 // QUICK GUIDE", FontSize = 15, FontWeight = FontWeights.Bold },
        };
        Grid.SetRow(header, 0);
        grid.Children.Add(header);

        var sp = new StackPanel();
        var items = new (string Id, string Title, string Body)[]
        {
            ("01", "只有一个酒馆怎么开始？", "在「06 导入与设置」绑定你现有的 SillyTavern 目录（推荐引用模式，不改原存档）。主档自动成为 Main；之后点左侧「+ 新建」即可拆出独立 Profile，共享同一个引擎，角色卡 / 世界书 / 预设 / 聊天互不干扰。"),
            ("02", "新建 Profile 时怎么勾选最舒服？", "拓展默认勾选「酒馆助手 + 提示词模板」；API 推荐选「安全合并」保留所有唯一 Key；预设步骤可单独切换到其他已有 Profile 导入；端口会自动避开冲突。"),
            ("03", "托管终端 & 外部启动接管", "通过本启动器「启动实例」会在后台无黑框运行，并在「02 托管终端」实时输出（支持过滤 / 仅看 ERR / 自动滚屏）。如果某档是以前用黑框或 .bat 启动的，重启一次即可切入托管。"),
            ("04", "备份、差异体检与归档箱", "所有批量同步与修改前都会自动快照至 _launcher_backups/；在「04 差异体检」可一键看出哪份 secrets 最新并补齐缺失预设；删除的子 Profile 默认安全进入「05 归档箱」，随时可恢复。"),
            ("05", "多开提示 Invalid CSRF token 怎么办？", "酒馆默认开启 CSRF 保护。同一个浏览器同时打开多个 127.0.0.1 端口时，Cookie 会互相覆盖，切回旧网页就会报 Invalid CSRF token。\n解决办法：仅在本机使用时，可在「编辑」单个实例、「新建向导」最后一步，或「06 导入与设置」批量关闭 CSRF 保护并重启；若托管终端检测到该报错，也会提示一键处理。若实例开启了对外监听（listen: true），不建议关闭。"),
        };

        var frame = new Border { BorderBrush = Res("BorderBrushSubtle"), BorderThickness = new Thickness(1) };
        var inner = new StackPanel();
        for (var i = 0; i < items.Length; i++)
        {
            var it = items[i];
            inner.Children.Add(new Border
            {
                BorderBrush = Res("BorderBrushSubtle"),
                BorderThickness = new Thickness(0, 0, 0, i < items.Length - 1 ? 1 : 0),
                Padding = new Thickness(16, 12, 16, 12),
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = $"{it.Id}  //  {it.Title}", FontWeight = FontWeights.SemiBold, FontSize = 13.5 },
                        new TextBlock { Text = it.Body, FontSize = 12.5, Foreground = Res("TextSubBrush"), TextWrapping = TextWrapping.Wrap, LineHeight = 20, Margin = new Thickness(0, 4, 0, 0) },
                    }
                }
            });
        }
        frame.Child = inner;
        sp.Children.Add(frame);

        var scroll = new ScrollViewer { Padding = new Thickness(22, 18, 22, 18), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = sp };
        Grid.SetRow(scroll, 1);
        grid.Children.Add(scroll);

        var footerDock = new DockPanel();
        var rerunBtn = new Button { Content = "▶ 播放箭头引导", Style = (Style)System.Windows.Application.Current.Resources["CyanBtn"] };
        rerunBtn.Click += (_, _) => { action = HelpAction.RerunOnboarding; win.Close(); };
        var newBtn = new Button { Content = "+ 新建 Profile", Style = (Style)System.Windows.Application.Current.Resources["PrimaryBtn"], Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(16, 6, 16, 6) };
        newBtn.Click += (_, _) => { action = HelpAction.OpenNewProfileWizard; win.Close(); };
        var closeBtn = new Button { Content = "关闭", Style = (Style)System.Windows.Application.Current.Resources["BaseBtn"] };
        closeBtn.Click += (_, _) => win.Close();
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        right.Children.Add(newBtn); right.Children.Add(closeBtn);
        footerDock.Children.Add(rerunBtn); footerDock.Children.Add(right);

        var footer = new Border
        {
            Background = Res("BgTitleBrush"),
            BorderBrush = Res("BorderBrushSubtle"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(22, 12, 22, 12),
            Child = footerDock,
        };
        Grid.SetRow(footer, 2);
        grid.Children.Add(footer);

        win.Content = grid;
        win.ShowDialog();
        return action;
    }
}
