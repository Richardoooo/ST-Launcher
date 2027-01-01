using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using STLauncher.Core;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using MessageBox = System.Windows.MessageBox;
using Orientation = System.Windows.Controls.Orientation;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;

namespace STLauncher.App;

public partial class NewProfileWizardWindow : Window
{
    private static readonly string[] StepTitles = ["1 基本信息", "2 拓展", "3 API", "4 预设", "5 世界书", "6 User(笑脸)", "7 角色卡", "8 设置与确认"];

    private readonly ConfigStore _store;
    private readonly AssetSyncService _svc;
    private readonly LauncherConfig _cfg;
    private readonly List<ProfileInfo> _profiles;
    private readonly Dictionary<string, ProfileAssets> _assetsCache = new(StringComparer.OrdinalIgnoreCase);

    private int _step;
    private string _name = string.Empty;
    private int _port;
    private string _note = string.Empty;
    private string _color = "#38BDF8";
    private string _sourceId;
    private string _presetSourceId;
    private HashSet<string> _selectedExts;
    private bool _syncApi = true;
    private string _apiMode = "merge";
    private bool _syncCm = true;
    private HashSet<string> _selectedPresets = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _selectedWorlds = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _selectedPersonas = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _selectedChars = new(StringComparer.OrdinalIgnoreCase);
    private bool _syncGeneral;
    private bool _syncRegex;
    private bool _syncTh;
    private bool _disableCsrf;
    private bool _launchAfter = true;

    public CreateProfileResult? CreatedResult { get; private set; }
    public bool LaunchAfterCreate => _launchAfter;

    public NewProfileWizardWindow(ConfigStore store, AssetSyncService svc, LauncherConfig cfg, List<ProfileInfo> profiles, int suggestedPort)
    {
        InitializeComponent();
        _store = store;
        _svc = svc;
        _cfg = cfg;
        _profiles = profiles;
        _port = suggestedPort;
        _sourceId = profiles.FirstOrDefault(p => p.IsMain)?.Id ?? profiles[0].Id;
        _presetSourceId = _sourceId;
        _selectedExts = cfg.DefaultExtensions.ToHashSet(StringComparer.OrdinalIgnoreCase);

        RenderStep();
    }

    private ProfileAssets GetAssets(string profileId)
    {
        if (!_assetsCache.TryGetValue(profileId, out var a))
        {
            a = StScanner.ScanProfileAssets(_store, _cfg, profileId);
            _assetsCache[profileId] = a;
        }
        return a;
    }

    private void RenderStep()
    {
        // Step bar
        StepBarPanel.Children.Clear();
        for (var i = 0; i < StepTitles.Length; i++)
        {
            var idx = i;
            var btn = new Button
            {
                Content = StepTitles[i],
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 0, 5, 2),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Cursor = System.Windows.Input.Cursors.Hand,
                Background = i == _step ? (Brush)FindResource("AccentSoftBrush") : Brushes.Transparent,
                Foreground = i == _step ? (Brush)FindResource("TextPrimaryBrush") : (Brush)FindResource("TextMutedBrush"),
                BorderBrush = i == _step ? (Brush)FindResource("AccentBrush") : Brushes.Transparent,
                BorderThickness = new Thickness(1),
            };
            btn.Click += (_, _) => { _step = idx; RenderStep(); };
            StepBarPanel.Children.Add(btn);
        }

        BtnPrev.Visibility = _step > 0 ? Visibility.Visible : Visibility.Collapsed;
        BtnNext.Visibility = _step < StepTitles.Length - 1 ? Visibility.Visible : Visibility.Collapsed;
        BtnCreate.Visibility = _step == StepTitles.Length - 1 ? Visibility.Visible : Visibility.Collapsed;

        StepContentPanel.Children.Clear();
        var src = GetAssets(_sourceId);
        var presetSrc = GetAssets(_presetSourceId);

        switch (_step)
        {
            case 0: RenderBasicStep(); break;
            case 1: RenderCheckListStep("默认勾选「酒馆助手 + 提示词模板」，未勾选的拓展会在该档禁用。", src.Extensions.Where(e => !e.IsOverridden).Select(e => (e.Id, $"{e.DisplayName}{(string.IsNullOrEmpty(e.Version) ? "" : $" v{e.Version}")} [{(e.Scope == "global" ? "全局" : "独立")}]")), _selectedExts); break;
            case 2: RenderApiStep(src); break;
            case 3: RenderPresetStep(presetSrc); break;
            case 4: RenderCheckListStep($"来自「{_sourceId}」的世界书（共 {src.Worlds.Count} 本）：", src.Worlds.Select(w => (w.FileName, $"{w.Name}  ({w.EntryCount} 条目)")), _selectedWorlds); break;
            case 5: RenderCheckListStep($"来自「{_sourceId}」的 User / Persona（笑脸，共 {src.Personas.Count} 个）：", src.Personas.Select(u => (u.FileName, $"{u.Name}{(string.IsNullOrEmpty(u.Title) ? "" : $"  — {u.Title}")}")), _selectedPersonas); break;
            case 6: RenderCheckListStep($"来自「{_sourceId}」的角色卡（共 {src.Characters.Count} 张）：", src.Characters.Select(c => (c.FileName, c.Name)), _selectedChars); break;
            case 7: RenderConfirmStep(src); break;
        }
    }

    private void RenderBasicStep()
    {
        var p = StepContentPanel;
        p.Children.Add(MakeLabel("Profile 名称 *"));
        var nameBox = new TextBox { Text = _name, Style = (Style)FindResource("DarkTextBox") };
        nameBox.TextChanged += (_, _) => _name = nameBox.Text;
        p.Children.Add(nameBox);

        p.Children.Add(MakeLabel("监听端口（自动推荐空闲端口并检测冲突）", 14));
        var portBox = new TextBox { Text = _port.ToString(), Style = (Style)FindResource("DarkTextBox"), Width = 220, HorizontalAlignment = System.Windows.HorizontalAlignment.Left };
        var portHint = new TextBlock { FontSize = 12, Margin = new Thickness(0, 4, 0, 0) };
        void UpdatePortHint()
        {
            var chk = ProcessManager.CheckPort(_profiles, _port);
            portHint.Text = chk.Available ? $"✔ 端口 {_port} 可用" : $"✖ {chk.Reason}";
            portHint.Foreground = Dialogs.BrushFromHex(chk.Available ? "#6EE7B7" : "#FB7185");
        }
        portBox.TextChanged += (_, _) =>
        {
            if (int.TryParse(portBox.Text.Trim(), out var pt)) { _port = pt; UpdatePortHint(); }
            else { portHint.Text = "请输入有效端口数字"; portHint.Foreground = Dialogs.BrushFromHex("#FB7185"); }
        };
        UpdatePortHint();
        p.Children.Add(portBox);
        p.Children.Add(portHint);

        p.Children.Add(MakeLabel("默认继承来源 Profile", 14));
        var srcCombo = new ComboBox { Style = (Style)FindResource("DarkComboBox"), Width = 300, HorizontalAlignment = System.Windows.HorizontalAlignment.Left };
        foreach (var pr in _profiles) srcCombo.Items.Add(new ComboBoxItem { Content = $"{pr.DisplayName} (:{pr.Port})", Tag = pr.Id, IsSelected = pr.Id == _sourceId });
        srcCombo.SelectionChanged += (_, _) =>
        {
            if (srcCombo.SelectedItem is ComboBoxItem ci && ci.Tag is string id && id != _sourceId)
            {
                _sourceId = id;
                _presetSourceId = id;
                _selectedPresets.Clear();
                _selectedWorlds.Clear();
                _selectedPersonas.Clear();
                _selectedChars.Clear();
            }
        };
        p.Children.Add(srcCombo);

        p.Children.Add(MakeLabel("备注（可选）", 14));
        var noteBox = new TextBox { Text = _note, Style = (Style)FindResource("DarkTextBox") };
        noteBox.TextChanged += (_, _) => _note = noteBox.Text;
        p.Children.Add(noteBox);

        p.Children.Add(MakeLabel("色标", 14));
        var sw = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        foreach (var hex in Dialogs.Palette)
        {
            var b = new Button { Width = 28, Height = 28, Margin = new Thickness(0, 0, 8, 0), Background = Dialogs.BrushFromHex(hex), BorderThickness = new Thickness(2), BorderBrush = hex == _color ? Brushes.White : Brushes.Transparent };
            b.Click += (_, _) => { _color = hex; RenderStep(); };
            sw.Children.Add(b);
        }
        p.Children.Add(sw);
    }

    private void RenderApiStep(ProfileAssets src)
    {
        var p = StepContentPanel;
        var chkApi = new CheckBox { Content = $"同步 API 配置与 secrets.json（来自 {_sourceId}，共 {src.Api.TotalKeys} 条密钥）", IsChecked = _syncApi, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) };
        chkApi.Checked += (_, _) => { _syncApi = true; RenderStep(); };
        chkApi.Unchecked += (_, _) => { _syncApi = false; RenderStep(); };
        p.Children.Add(chkApi);

        if (_syncApi)
        {
            var rbMerge = new RadioButton { Content = "安全合并模式（推荐，按值去重不丢 Key）", IsChecked = _apiMode == "merge", Margin = new Thickness(16, 0, 0, 8) };
            var rbOver = new RadioButton { Content = "完整覆盖模式（与来源完全一致）", IsChecked = _apiMode == "overwrite", Margin = new Thickness(16, 0, 0, 12) };
            rbMerge.Checked += (_, _) => _apiMode = "merge";
            rbOver.Checked += (_, _) => _apiMode = "overwrite";
            p.Children.Add(rbMerge);
            p.Children.Add(rbOver);

            var chkCm = new CheckBox { Content = $"同步 Connection Manager 连接配置（{src.Api.ConnectionProfiles.Count} 个）", IsChecked = _syncCm, Margin = new Thickness(16, 0, 0, 16) };
            chkCm.Checked += (_, _) => _syncCm = true;
            chkCm.Unchecked += (_, _) => _syncCm = false;
            p.Children.Add(chkCm);

            var info = new Border { Style = (Style)FindResource("CardBorder"), Background = (Brush)FindResource("BgCardBrush") };
            info.Child = new TextBlock
            {
                Text = $"主 API：{src.Api.MainApi}  |  Source：{src.Api.ChatCompletionSource}\nCustom 模型：{src.Api.CustomModel}\nCustom URL：{src.Api.CustomUrl}",
                Foreground = (Brush)FindResource("TextSubBrush"),
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 12,
            };
            p.Children.Add(info);
        }
    }

    private void RenderPresetStep(ProfileAssets presetSrc)
    {
        var top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        top.Children.Add(new TextBlock { Text = "预设来源 Profile：", VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("TextSubBrush") });
        var combo = new ComboBox { Style = (Style)FindResource("DarkComboBox"), Width = 240, Margin = new Thickness(6, 0, 0, 0) };
        foreach (var pr in _profiles) combo.Items.Add(new ComboBoxItem { Content = $"{pr.DisplayName} (:{pr.Port})", Tag = pr.Id, IsSelected = pr.Id == _presetSourceId });
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem ci && ci.Tag is string id && id != _presetSourceId)
            {
                _presetSourceId = id;
                _selectedPresets.Clear();
                RenderStep();
            }
        };
        top.Children.Add(combo);
        StepContentPanel.Children.Add(top);

        RenderCheckListStep($"勾选要导入的 OpenAI Settings 预设（共 {presetSrc.Presets.Count} 个）：", presetSrc.Presets.Select(x => (x.FileName, x.Name)), _selectedPresets);
    }

    private void RenderCheckListStep(string subtitle, IEnumerable<(string Key, string Label)> items, HashSet<string> targetSet)
    {
        var list = items.ToList();
        var toolbar = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var btns = new StackPanel { Orientation = Orientation.Horizontal };
        var allBtn = new Button { Content = $"全选 ({list.Count})", Style = (Style)FindResource("BaseBtn"), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0) };
        allBtn.Click += (_, _) => { foreach (var i in list) targetSet.Add(i.Key); RenderStep(); };
        var noneBtn = new Button { Content = "清空", Style = (Style)FindResource("BaseBtn"), Padding = new Thickness(10, 4, 10, 4) };
        noneBtn.Click += (_, _) => { targetSet.Clear(); RenderStep(); };
        btns.Children.Add(allBtn);
        btns.Children.Add(noneBtn);
        DockPanel.SetDock(btns, Dock.Right);
        toolbar.Children.Add(btns);
        toolbar.Children.Add(new TextBlock { Text = subtitle, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("TextSubBrush") });
        StepContentPanel.Children.Add(toolbar);

        if (list.Count == 0)
        {
            StepContentPanel.Children.Add(new TextBlock { Text = "该来源下暂无此类资产。", Foreground = (Brush)FindResource("TextMutedBrush"), Margin = new Thickness(0, 20, 0, 0) });
            return;
        }

        foreach (var (key, label) in list)
        {
            var chk = new CheckBox { Content = label, IsChecked = targetSet.Contains(key), Margin = new Thickness(0, 0, 0, 6) };
            chk.Checked += (_, _) => targetSet.Add(key);
            chk.Unchecked += (_, _) => targetSet.Remove(key);
            var row = new Border
            {
                Background = (Brush)FindResource("BgCardBrush"),
                BorderBrush = (Brush)FindResource("BorderBrushSubtle"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(11, 7, 11, 7),
                Margin = new Thickness(0, 0, 0, 5),
                Child = chk,
            };
            StepContentPanel.Children.Add(row);
        }
    }

    private void RenderConfirmStep(ProfileAssets src)
    {
        var p = StepContentPanel;
        p.Children.Add(MakeLabel("额外设置同步（可选）"));
        var g = new CheckBox { Content = "同步通用界面 / 主题 / 背景偏好", IsChecked = _syncGeneral, Margin = new Thickness(0, 4, 0, 6) };
        g.Checked += (_, _) => _syncGeneral = true; g.Unchecked += (_, _) => _syncGeneral = false;
        var r = new CheckBox { Content = $"同步正则脚本 ({src.RegexCount} 条)", IsChecked = _syncRegex, Margin = new Thickness(0, 0, 0, 6) };
        r.Checked += (_, _) => _syncRegex = true; r.Unchecked += (_, _) => _syncRegex = false;
        var t = new CheckBox { Content = "同步酒馆助手设置", IsChecked = _syncTh, Margin = new Thickness(0, 0, 0, 10) };
        t.Checked += (_, _) => _syncTh = true; t.Unchecked += (_, _) => _syncTh = false;
        var csrfChk = new CheckBox { Content = "关闭 CSRF 保护（允许多端口同时打开，仅建议纯本机使用）", IsChecked = _disableCsrf, Margin = new Thickness(0, 2, 0, 3) };
        csrfChk.Checked += (_, _) => _disableCsrf = true; csrfChk.Unchecked += (_, _) => _disableCsrf = false;
        var csrfHint = new TextBlock
        {
            Text = "酒馆默认开启此保护；同时开多个 127.0.0.1 页面会互相覆盖 Cookie 并提示 Invalid CSRF token。",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            Margin = new Thickness(23, 0, 0, 14),
        };
        p.Children.Add(g); p.Children.Add(r); p.Children.Add(t); p.Children.Add(csrfChk); p.Children.Add(csrfHint);

        var summary = new Border { Style = (Style)FindResource("CardBorder"), Background = (Brush)FindResource("BgCardBrush"), Margin = new Thickness(0, 0, 0, 14) };
        summary.Child = new TextBlock
        {
            Text =
                $"名称：{(string.IsNullOrWhiteSpace(_name) ? "(未填写)" : _name)}\n" +
                $"端口：{_port}   |   来源：{_sourceId}   |   预设来源：{_presetSourceId}\n" +
                $"启用拓展：{_selectedExts.Count} 个   |   同步 API：{(_syncApi ? $"是 ({_apiMode})" : "否")}\n" +
                $"预设：{_selectedPresets.Count} 个   |   世界书：{_selectedWorlds.Count} 本   |   User：{_selectedPersonas.Count} 个   |   角色卡：{_selectedChars.Count} 张\n" +
                $"CSRF 保护：{(_disableCsrf ? "关闭（允许多开）" : "开启（默认）")}",
            LineHeight = 24,
            FontSize = 13.5,
        };
        p.Children.Add(summary);

        var launchChk = new CheckBox { Content = "创建完成后立即启动实例", IsChecked = _launchAfter, FontWeight = FontWeights.SemiBold };
        launchChk.Checked += (_, _) => _launchAfter = true;
        launchChk.Unchecked += (_, _) => _launchAfter = false;
        p.Children.Add(launchChk);
    }

    private void OnInheritAllClick(object sender, RoutedEventArgs e)
    {
        var src = GetAssets(_sourceId);
        _selectedExts = src.Extensions.Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _syncApi = true; _syncCm = true;
        _selectedPresets = src.Presets.Select(x => x.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _selectedWorlds = src.Worlds.Select(x => x.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _selectedPersonas = src.Personas.Select(x => x.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _selectedChars = src.Characters.Select(x => x.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _syncGeneral = true; _syncRegex = true; _syncTh = true;
        RenderStep();
    }

    private void OnPresetCleanClick(object sender, RoutedEventArgs e)
    {
        _selectedExts = _cfg.DefaultExtensions.ToHashSet(StringComparer.OrdinalIgnoreCase);
        _syncApi = true; _syncCm = true;
        _selectedPresets.Clear(); _selectedWorlds.Clear(); _selectedPersonas.Clear(); _selectedChars.Clear();
        _syncGeneral = false; _syncRegex = false; _syncTh = false;
        RenderStep();
    }

    private void OnPrevClick(object sender, RoutedEventArgs e) { if (_step > 0) { _step--; RenderStep(); } }
    private void OnNextClick(object sender, RoutedEventArgs e)
    {
        if (_step == 0 && string.IsNullOrWhiteSpace(_name))
        {
            MessageBox.Show(this, "请先输入 Profile 名称。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (_step < StepTitles.Length - 1) { _step++; RenderStep(); }
    }
    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();

    private void OnCreateClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_name)) { _step = 0; RenderStep(); return; }
        try
        {
            CreatedResult = _svc.CreateProfile(new CreateProfileRequest
            {
                Name = _name.Trim(),
                Port = _port,
                Note = _note,
                Color = _color,
                SourceId = _sourceId,
                PresetSourceId = _presetSourceId,
                Extensions = _selectedExts.ToList(),
                SyncApi = _syncApi,
                ApiMode = _apiMode,
                SyncConnectionManager = _syncCm,
                Presets = _selectedPresets.ToList(),
                Worlds = _selectedWorlds.ToList(),
                Personas = _selectedPersonas.ToList(),
                Characters = _selectedChars.ToList(),
                SyncGeneralSettings = _syncGeneral,
                SyncRegex = _syncRegex,
                SyncTavernHelperSettings = _syncTh,
                DisableCsrfProtection = _disableCsrf,
            });
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "创建失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private TextBlock MakeLabel(string text, double top = 0) => new()
    {
        Text = text,
        FontSize = 12.5,
        FontWeight = FontWeights.SemiBold,
        Foreground = (Brush)FindResource("TextSubBrush"),
        Margin = new Thickness(0, top, 0, 5),
    };
}
