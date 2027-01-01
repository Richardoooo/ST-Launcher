using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using STLauncher.Core;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using MessageBox = System.Windows.MessageBox;
using Orientation = System.Windows.Controls.Orientation;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;
using Color = System.Windows.Media.Color;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;

namespace STLauncher.App;

public static class Dialogs
{
    public static readonly string[] Palette =
    [
        "#10B981", "#38BDF8", "#A78BFA", "#F59E0B", "#F43F5E", "#14B8A6", "#EC4899", "#6366F1"
    ];

    public static SolidColorBrush BrushFromHex(string? hex, string fallback = "#38BDF8")
    {
        try
        {
            var c = (Color)System.Windows.Media.ColorConverter.ConvertFromString(string.IsNullOrWhiteSpace(hex) ? fallback : hex);
            return new SolidColorBrush(c);
        }
        catch
        {
            return new SolidColorBrush((Color)System.Windows.Media.ColorConverter.ConvertFromString(fallback));
        }
    }

    private static Window CreateBaseDialog(Window owner, string title, double width = 500, double height = 380)
    {
        return new Window
        {
            Owner = owner,
            Title = title,
            Width = width,
            Height = height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Background = (Brush)System.Windows.Application.Current.Resources["BgPanelBrush"],
            Foreground = (Brush)System.Windows.Application.Current.Resources["TextPrimaryBrush"],
        };
    }

    public static bool ShowEditDialog(Window owner, ProfileInfo p, AssetSyncService svc, IEnumerable<ProfileInfo> allProfiles)
    {
        var win = CreateBaseDialog(owner, $"编辑 · {p.DisplayName}", 520, 495);
        var selectedColor = string.IsNullOrWhiteSpace(p.Color) ? "#38BDF8" : p.Color;

        var root = new StackPanel { Margin = new Thickness(20) };
        root.Children.Add(MakeLabel("显示名称"));
        var nameBox = MakeTextBox(p.DisplayName);
        root.Children.Add(nameBox);

        root.Children.Add(MakeLabel("端口（修改后重启该实例生效）", 12));
        var portBox = MakeTextBox(p.Port.ToString());
        root.Children.Add(portBox);
        var portHint = new TextBlock { Text = "", FontSize = 11.5, Margin = new Thickness(0, 4, 0, 0), Foreground = (Brush)System.Windows.Application.Current.Resources["TextMutedBrush"] };
        portBox.TextChanged += (_, _) =>
        {
            if (int.TryParse(portBox.Text.Trim(), out var pt))
            {
                var chk = ProcessManager.CheckPort(allProfiles, pt, p.Id);
                portHint.Text = chk.Available ? $"✔ {chk.Reason}" : $"✖ {chk.Reason}";
                portHint.Foreground = (Brush)System.Windows.Application.Current.Resources[chk.Available ? "StatusOnBrush" : "DangerBrush"];
            }
            else
            {
                portHint.Text = "请输入有效数字端口";
                portHint.Foreground = (Brush)System.Windows.Application.Current.Resources["DangerBrush"];
            }
        };
        root.Children.Add(portHint);

        root.Children.Add(MakeLabel("备注", 12));
        var noteBox = MakeTextBox(p.Note);
        root.Children.Add(noteBox);

        var csrfChk = new CheckBox
        {
            Content = "关闭 CSRF 保护（允许多端口同时打开，重启生效）",
            IsChecked = p.DisableCsrfProtection,
            Margin = new Thickness(0, 14, 0, 0),
        };
        root.Children.Add(csrfChk);
        root.Children.Add(new TextBlock
        {
            Text = p.Listen
                ? "当前实例已开启对外监听（listen: true），不建议关闭 CSRF 保护。"
                : "多个实例同时用 127.0.0.1 打开会共用浏览器 Cookie 并提示 Invalid CSRF token，纯本机可按需关闭。",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(23, 4, 0, 0),
            Foreground = (Brush)System.Windows.Application.Current.Resources[p.Listen ? "WarnBrush" : "TextMutedBrush"],
        });

        root.Children.Add(MakeLabel("图标色标", 12));
        var swatchPanel = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        var swatchButtons = new List<Button>();
        void RefreshSwatches()
        {
            foreach (var sb in swatchButtons)
                sb.BorderBrush = (sb.Tag as string) == selectedColor ? Brushes.White : Brushes.Transparent;
        }
        foreach (var hex in Palette)
        {
            var b = new Button
            {
                Width = 28,
                Height = 28,
                Margin = new Thickness(0, 0, 8, 0),
                Background = BrushFromHex(hex),
                BorderThickness = new Thickness(2),
                Tag = hex,
                Cursor = System.Windows.Input.Cursors.Hand,
            };
            b.Click += (_, _) => { selectedColor = hex; RefreshSwatches(); };
            swatchButtons.Add(b);
            swatchPanel.Children.Add(b);
        }
        RefreshSwatches();
        root.Children.Add(swatchPanel);

        var ok = false;
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        var cancelBtn = MakeBtn("取消", "BaseBtn");
        cancelBtn.Click += (_, _) => win.Close();
        var saveBtn = MakeBtn("保存修改", "PrimaryBtn", 10);
        saveBtn.Click += (_, _) =>
        {
            try
            {
                if (!int.TryParse(portBox.Text.Trim(), out var nextPort))
                    throw new InvalidOperationException("端口必须是数字。");
                var nextDisableCsrf = csrfChk.IsChecked == true;
                if (nextDisableCsrf && !p.DisableCsrfProtection && p.Listen)
                {
                    if (MessageBox.Show(win, "该实例已开启对外监听（listen: true），关闭 CSRF 保护会降低安全性。\n确认仍要关闭吗？", "安全提示", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                        return;
                }
                svc.UpdateProfile(p.Id, nameBox.Text.Trim(), nextPort, noteBox.Text, selectedColor, disableCsrfProtection: nextDisableCsrf);
                ok = true;
                win.Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(win, ex.Message, "保存失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        footer.Children.Add(cancelBtn);
        footer.Children.Add(saveBtn);
        root.Children.Add(footer);

        win.Content = root;
        win.ShowDialog();
        return ok;
    }

    public static ProfileInfo? ShowCloneDialog(Window owner, ProfileInfo src, AssetSyncService svc, int suggestedPort)
    {
        var win = CreateBaseDialog(owner, $"克隆 · {src.DisplayName}", 460, 320);
        var root = new StackPanel { Margin = new Thickness(20) };
        root.Children.Add(MakeLabel("新 Profile 名称"));
        var nameBox = MakeTextBox($"{src.Id}-copy");
        root.Children.Add(nameBox);

        root.Children.Add(MakeLabel("端口", 12));
        var portBox = MakeTextBox(suggestedPort.ToString());
        root.Children.Add(portBox);

        var chatsChk = new CheckBox { Content = "包含聊天记录 (chats)", IsChecked = true, Margin = new Thickness(0, 14, 0, 0) };
        root.Children.Add(chatsChk);

        ProfileInfo? created = null;
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Margin = new Thickness(0, 26, 0, 0) };
        var cancelBtn = MakeBtn("取消", "BaseBtn");
        cancelBtn.Click += (_, _) => win.Close();
        var goBtn = MakeBtn("开始克隆", "PrimaryBtn", 10);
        goBtn.Click += (_, _) =>
        {
            try
            {
                int? pt = int.TryParse(portBox.Text.Trim(), out var v) ? v : null;
                created = svc.CloneProfile(src.Id, nameBox.Text.Trim(), pt, chatsChk.IsChecked == true);
                win.Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(win, ex.Message, "克隆失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        footer.Children.Add(cancelBtn);
        footer.Children.Add(goBtn);
        root.Children.Add(footer);

        win.Content = root;
        win.ShowDialog();
        return created;
    }

    public static (bool Confirmed, bool Permanent) ShowDeleteDialog(Window owner, ProfileInfo p)
    {
        var win = CreateBaseDialog(owner, $"删除 / 归档 · {p.DisplayName}", 460, 260);
        var root = new StackPanel { Margin = new Thickness(20) };
        root.Children.Add(new TextBlock
        {
            Text = $"确定要移除 Profile「{p.DisplayName}」吗？\n默认会安全移入 _archived/ 目录，可在「归档箱」随时恢复。",
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)System.Windows.Application.Current.Resources["TextSubBrush"],
            Margin = new Thickness(0, 0, 0, 14),
        });
        var rbArchive = new RadioButton { Content = "安全归档到 _archived/（推荐）", IsChecked = true, Margin = new Thickness(0, 0, 0, 8) };
        var rbPerm = new RadioButton { Content = "彻底删除目录（不可恢复！）", Foreground = BrushFromHex("#FDA4AF") };
        root.Children.Add(rbArchive);
        root.Children.Add(rbPerm);

        var confirmed = false;
        var perm = false;
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Margin = new Thickness(0, 26, 0, 0) };
        var cancelBtn = MakeBtn("取消", "BaseBtn");
        cancelBtn.Click += (_, _) => win.Close();
        var okBtn = MakeBtn("确认执行", "DangerBtn", 10);
        okBtn.Click += (_, _) =>
        {
            confirmed = true;
            perm = rbPerm.IsChecked == true;
            win.Close();
        };
        footer.Children.Add(cancelBtn);
        footer.Children.Add(okBtn);
        root.Children.Add(footer);

        win.Content = root;
        win.ShowDialog();
        return (confirmed, perm);
    }

    public static (bool Confirmed, DemoteExtensionMode Mode) ShowDemoteExtensionDialog(Window owner, ProfileInfo profile, ExtensionAsset ext)
    {
        var win = CreateBaseDialog(owner, $"切换为独立插件 · {ext.DisplayName}", 580, 405);
        var root = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        root.Children.Add(new TextBlock
        {
            Text = $"「{ext.DisplayName}」（{ext.Id}）当前为全局插件。切换到「{profile.DisplayName}」的独立模式时，请选择处理方式：",
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)System.Windows.Application.Current.Resources["TextSubBrush"],
            Margin = new Thickness(0, 0, 0, 16),
            LineHeight = 20,
        });

        RadioButton MakeOption(string title, string desc, bool isChecked, bool warn = false)
        {
            var sp = new StackPanel { Margin = new Thickness(4, -1, 0, 0) };
            sp.Children.Add(new TextBlock
            {
                Text = title,
                FontWeight = FontWeights.SemiBold,
                FontSize = 13,
                Foreground = (Brush)System.Windows.Application.Current.Resources[warn ? "WarnBrush" : "TextPrimaryBrush"],
                TextWrapping = TextWrapping.Wrap,
            });
            sp.Children.Add(new TextBlock
            {
                Text = desc,
                FontSize = 12,
                Foreground = (Brush)System.Windows.Application.Current.Resources["TextSubBrush"],
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 18,
                Margin = new Thickness(0, 3, 0, 0),
            });
            return new RadioButton
            {
                Content = sp,
                IsChecked = isChecked,
                Margin = new Thickness(0, 0, 0, 14),
                VerticalContentAlignment = VerticalAlignment.Top,
            };
        }

        var rbPreserve = MakeOption(
            "取消全局，所有已启用实例改为各自独立（推荐）",
            "移除全局目录；当前实例及其他已启用该插件的实例会各保留一份副本，后续更新互不影响。",
            isChecked: true);
        var rbCopyOverride = MakeOption(
            "保留全局，仅当前实例改为独立副本",
            "全局目录不变，其他实例继续共用；仅为当前实例复制一份独立副本，适合锁定版本或单独修改。",
            isChecked: false);
        var rbMoveOnly = MakeOption(
            "仅移入当前实例（其他实例将不再加载）",
            "将全局目录直接移入当前实例，不复制到其他实例；适合误装为全局、只想给当前实例使用的插件。",
            isChecked: false,
            warn: true);

        root.Children.Add(rbPreserve);
        root.Children.Add(rbCopyOverride);
        root.Children.Add(rbMoveOnly);

        var confirmed = false;
        var mode = DemoteExtensionMode.MoveAndPreserveOthers;
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        var cancelBtn = MakeBtn("取消", "BaseBtn");
        cancelBtn.Click += (_, _) => win.Close();
        var okBtn = MakeBtn("确认切换", "PrimaryBtn", 10);
        okBtn.Click += (_, _) =>
        {
            confirmed = true;
            mode = rbMoveOnly.IsChecked == true
                ? DemoteExtensionMode.MoveOnlyToCurrent
                : (rbCopyOverride.IsChecked == true
                    ? DemoteExtensionMode.CopyOverrideKeepGlobal
                    : DemoteExtensionMode.MoveAndPreserveOthers);
            win.Close();
        };
        footer.Children.Add(cancelBtn);
        footer.Children.Add(okBtn);
        root.Children.Add(footer);

        win.Content = root;
        win.ShowDialog();
        return (confirmed, mode);
    }

    public static (bool Confirmed, string TargetId, int? Port) ShowRestoreArchiveDialog(Window owner, ArchiveItem item, int suggestedPort)
    {
        var win = CreateBaseDialog(owner, $"恢复归档 · {item.OriginalId}", 450, 270);
        var root = new StackPanel { Margin = new Thickness(20) };
        root.Children.Add(MakeLabel("恢复后的 Profile ID / 名称"));
        var idBox = MakeTextBox(item.OriginalId);
        root.Children.Add(idBox);
        root.Children.Add(MakeLabel("端口（若冲突会自动换空闲端口）", 12));
        var portBox = MakeTextBox((item.Port ?? suggestedPort).ToString());
        root.Children.Add(portBox);

        var ok = false;
        int? port = null;
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Margin = new Thickness(0, 24, 0, 0) };
        var cancelBtn = MakeBtn("取消", "BaseBtn");
        cancelBtn.Click += (_, _) => win.Close();
        var goBtn = MakeBtn("确认恢复", "PrimaryBtn", 10);
        goBtn.Click += (_, _) =>
        {
            port = int.TryParse(portBox.Text.Trim(), out var v) ? v : null;
            ok = true;
            win.Close();
        };
        footer.Children.Add(cancelBtn);
        footer.Children.Add(goBtn);
        root.Children.Add(footer);

        win.Content = root;
        win.ShowDialog();
        return (ok, idBox.Text.Trim(), port);
    }

    public static void ShowBackupsDialog(Window owner, ProfileInfo p, AssetSyncService svc, Action onChanged)
    {
        var win = new Window
        {
            Owner = owner,
            Title = $"配置备份与回滚 · {p.DisplayName}",
            Width = 640,
            Height = 460,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (Brush)System.Windows.Application.Current.Resources["BgPanelBrush"],
            Foreground = (Brush)System.Windows.Application.Current.Resources["TextPrimaryBrush"],
        };
        var grid = new Grid { Margin = new Thickness(18) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var createBtn = MakeBtn("＋ 立即备份快照", "PrimaryBtn");
        DockPanel.SetDock(createBtn, Dock.Right);
        header.Children.Add(createBtn);
        header.Children.Add(new TextBlock
        {
            Text = "包含 settings.json / secrets.json / config.yaml；回滚前会自动留一份 pre-restore 快照。",
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)System.Windows.Application.Current.Resources["TextSubBrush"],
            Margin = new Thickness(0, 0, 12, 0),
        });
        Grid.SetRow(header, 0);
        grid.Children.Add(header);

        var listStack = new StackPanel();
        var scroll = new ScrollViewer { Content = listStack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(scroll, 1);
        grid.Children.Add(scroll);

        void Reload()
        {
            listStack.Children.Clear();
            var items = svc.ListBackups(p.Id);
            if (items.Count == 0)
            {
                listStack.Children.Add(new TextBlock { Text = "暂无备份快照", Margin = new Thickness(0, 30, 0, 0), HorizontalAlignment = System.Windows.HorizontalAlignment.Center, Foreground = (Brush)System.Windows.Application.Current.Resources["TextMutedBrush"] });
                return;
            }
            foreach (var b in items)
            {
                var card = new Border
                {
                    Background = (Brush)System.Windows.Application.Current.Resources["BgCardBrush"],
                    BorderBrush = (Brush)System.Windows.Application.Current.Resources["BorderBrushSubtle"],
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(12, 9, 12, 9),
                    Margin = new Thickness(0, 0, 0, 6),
                };
                var dp = new DockPanel();
                var rb = MakeBtn("回滚到此版本", "CyanBtn");
                rb.Click += (_, _) =>
                {
                    try
                    {
                        var (restored, safety) = svc.RestoreBackup(p.Id, b.Tag);
                        MessageBox.Show(win, $"已恢复：{string.Join("、", restored)}\n安全快照：{safety}", "回滚完成", MessageBoxButton.OK, MessageBoxImage.Information);
                        onChanged();
                        Reload();
                    }
                    catch (Exception ex) { MessageBox.Show(win, ex.Message, "回滚失败", MessageBoxButton.OK, MessageBoxImage.Error); }
                };
                DockPanel.SetDock(rb, Dock.Right);
                dp.Children.Add(rb);
                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                info.Children.Add(new TextBlock { Text = b.Tag, FontWeight = FontWeights.SemiBold, FontFamily = new System.Windows.Media.FontFamily("Consolas") });
                info.Children.Add(new TextBlock { Text = $"{b.CreatedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} · {string.Join(", ", b.Files)} · {b.TotalBytes / 1024.0:F1} KB", FontSize = 11.5, Foreground = (Brush)System.Windows.Application.Current.Resources["TextSubBrush"] });
                dp.Children.Add(info);
                card.Child = dp;
                listStack.Children.Add(card);
            }
        }

        createBtn.Click += (_, _) =>
        {
            var tag = svc.CreateManualBackup(p.Id);
            MessageBox.Show(win, $"已创建快照：{tag}", "备份成功", MessageBoxButton.OK, MessageBoxImage.Information);
            Reload();
        };

        var closeBtn = MakeBtn("关闭", "BaseBtn");
        closeBtn.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
        closeBtn.Margin = new Thickness(0, 12, 0, 0);
        closeBtn.Click += (_, _) => win.Close();
        Grid.SetRow(closeBtn, 2);
        grid.Children.Add(closeBtn);

        Reload();
        win.Content = grid;
        win.ShowDialog();
    }

    public static void ShowLogsDialog(Window owner, ProfileInfo p, string stDir)
    {
        var win = new Window
        {
            Owner = owner,
            Title = $"日志 · {p.DisplayName}",
            Width = 760,
            Height = 560,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (Brush)System.Windows.Application.Current.Resources["BgPanelBrush"],
            Foreground = (Brush)System.Windows.Application.Current.Resources["TextPrimaryBrush"],
        };
        var grid = new Grid { Margin = new Thickness(16) };
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var logBox = new TextBox
        {
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = BrushFromHex("#0A0E14"),
            Foreground = BrushFromHex("#CBD5E1"),
            BorderBrush = (Brush)System.Windows.Application.Current.Resources["BorderBrushSubtle"],
            FontFamily = new System.Windows.Media.FontFamily("Consolas"),
            FontSize = 12,
            Padding = new Thickness(10),
        };
        Grid.SetRow(logBox, 0);
        grid.Children.Add(logBox);

        void Reload()
        {
            var (outLog, errLog) = ProcessManager.ReadLogs(p, stDir, 200);
            var hint = p.Runtime.Running && p.Runtime.Source == "external" && string.IsNullOrEmpty(outLog) && string.IsNullOrEmpty(errLog)
                ? "[提示] 该实例从外部终端启动，日志请看原终端窗口；通过本启动器启动时会记录于此。\n\n"
                : "";
            logBox.Text = $"{hint}=== stdout ===\n{(string.IsNullOrEmpty(outLog) ? "(暂无输出)" : outLog)}\n\n=== stderr ===\n{(string.IsNullOrEmpty(errLog) ? "(暂无错误)" : errLog)}";
            logBox.ScrollToEnd();
        }

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        timer.Tick += (_, _) => Reload();
        win.Closed += (_, _) => timer.Stop();

        var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var leftBtns = new StackPanel { Orientation = Orientation.Horizontal };
        var refreshBtn = MakeBtn("↻ 刷新", "BaseBtn");
        refreshBtn.Click += (_, _) => Reload();
        var clearBtn = MakeBtn("清空日志", "DangerBtn", 8);
        clearBtn.Click += (_, _) => { ProcessManager.ClearLogs(p, stDir); Reload(); };
        var autoChk = new CheckBox { Content = "自动刷新 (2.5s)", Margin = new Thickness(12, 0, 0, 0) };
        autoChk.Checked += (_, _) => timer.Start();
        autoChk.Unchecked += (_, _) => timer.Stop();
        leftBtns.Children.Add(refreshBtn);
        leftBtns.Children.Add(clearBtn);
        leftBtns.Children.Add(autoChk);
        footer.Children.Add(leftBtns);
        var closeBtn = MakeBtn("关闭", "BaseBtn");
        DockPanel.SetDock(closeBtn, Dock.Right);
        closeBtn.Click += (_, _) => win.Close();
        footer.Children.Add(closeBtn);
        Grid.SetRow(footer, 1);
        grid.Children.Add(footer);

        Reload();
        win.Content = grid;
        win.ShowDialog();
    }

    private static TextBlock MakeLabel(string text, double topMargin = 0) => new()
    {
        Text = text,
        FontSize = 12.5,
        FontWeight = FontWeights.SemiBold,
        Foreground = (Brush)System.Windows.Application.Current.Resources["TextSubBrush"],
        Margin = new Thickness(0, topMargin, 0, 5),
    };

    private static TextBox MakeTextBox(string text) => new()
    {
        Text = text,
        Style = (Style)System.Windows.Application.Current.Resources["DarkTextBox"],
    };

    private static Button MakeBtn(string text, string styleKey, double leftMargin = 0) => new()
    {
        Content = text,
        Style = (Style)System.Windows.Application.Current.Resources[styleKey],
        Margin = new Thickness(leftMargin, 0, 0, 0),
    };
}
