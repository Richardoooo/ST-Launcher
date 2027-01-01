using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using STLauncher.Core;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using MessageBox = System.Windows.MessageBox;
using Orientation = System.Windows.Controls.Orientation;
using ProgressBar = System.Windows.Controls.ProgressBar;
using TextBox = System.Windows.Controls.TextBox;

namespace STLauncher.App;

public static class UpdateDialog
{
    public static void Show(Window owner, UpdateCheckResult update, Action onRestartForUpdate)
    {
        Brush Res(string key) => (Brush)System.Windows.Application.Current.Resources[key];

        var win = new Window
        {
            Owner = owner,
            Title = $"发现新版本 · {update.TagName}",
            Width = 560,
            Height = 440,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Res("BgPanelBrush"),
            Foreground = Res("TextPrimaryBrush"),
            UseLayoutRounding = true,
            SnapsToDevicePixels = true,
        };
        win.SourceInitialized += (_, _) => ThemeManager.ApplySmallWindowCorners(win);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new Border
        {
            Background = Res("BgTitleBrush"),
            BorderBrush = Res("BorderBrushSubtle"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(20, 14, 20, 14),
            Child = new DockPanel
            {
                Children =
                {
                    new TextBlock
                    {
                        Text = $"v{update.CurrentVersion}  →  v{update.LatestVersion}",
                        FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"),
                        FontSize = 12,
                        Foreground = Res("AccentBrush"),
                        VerticalAlignment = VerticalAlignment.Center,
                    }.Apply(el => DockPanel.SetDock(el, Dock.Right)),
                    new TextBlock
                    {
                        Text = "发现新版本 // UPDATE",
                        FontSize = 15,
                        FontWeight = FontWeights.Bold,
                    },
                }
            }
        };
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        var body = new StackPanel { Margin = new Thickness(20, 16, 20, 14) };
        var sizeHint = update.AssetSize > 0 ? $"安装包大小：{update.AssetSize / 1024.0:F0} KB" : "请确认发布页说明";
        body.Children.Add(new TextBlock
        {
            Text = $"更新说明（{sizeHint}）：",
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Res("TextSubBrush"),
            Margin = new Thickness(0, 0, 0, 8),
        });

        var notesBox = new TextBox
        {
            Text = string.IsNullOrWhiteSpace(update.ReleaseNotes) ? "（该版本未填写详细更新说明）" : update.ReleaseNotes,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Height = 200,
            Background = Res("BgInputBrush"),
            Foreground = Res("TextPrimaryBrush"),
            BorderBrush = Res("BorderBrushSubtle"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10),
            FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI, Cascadia Mono, Consolas"),
            FontSize = 12.5,
        };
        body.Children.Add(notesBox);

        var progressBar = new ProgressBar
        {
            Height = 6,
            Minimum = 0,
            Maximum = 100,
            Value = 0,
            Margin = new Thickness(0, 14, 0, 4),
            Visibility = Visibility.Collapsed,
        };
        var statusText = new TextBlock
        {
            Text = "",
            FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"),
            FontSize = 11.5,
            Foreground = Res("TextSubBrush"),
            Visibility = Visibility.Collapsed,
        };
        body.Children.Add(progressBar);
        body.Children.Add(statusText);
        Grid.SetRow(body, 1);
        root.Children.Add(body);

        var footerDock = new DockPanel();
        var openPageBtn = new Button
        {
            Content = "打开发布页 ↗",
            Style = (Style)System.Windows.Application.Current.Resources["BaseBtn"],
            Padding = new Thickness(12, 6, 12, 6),
        };
        openPageBtn.Click += (_, _) =>
        {
            try
            {
                var url = string.IsNullOrWhiteSpace(update.HtmlUrl) ? UpdateChecker.ReleasesPageUrl : update.HtmlUrl;
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex) { MessageBox.Show(win, ex.Message, "打开失败", MessageBoxButton.OK, MessageBoxImage.Error); }
        };
        footerDock.Children.Add(openPageBtn);

        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        var laterBtn = new Button
        {
            Content = "稍后",
            Style = (Style)System.Windows.Application.Current.Resources["BaseBtn"],
            Padding = new Thickness(14, 6, 14, 6),
            Margin = new Thickness(0, 0, 10, 0),
        };
        laterBtn.Click += (_, _) => win.Close();

        var updateBtn = new Button
        {
            Content = "下载并更新",
            Style = (Style)System.Windows.Application.Current.Resources["PrimaryBtn"],
            Padding = new Thickness(18, 6, 18, 6),
            IsEnabled = !string.IsNullOrWhiteSpace(update.AssetDownloadUrl),
        };
        updateBtn.Click += async (_, _) =>
        {
            updateBtn.IsEnabled = false;
            laterBtn.IsEnabled = false;
            progressBar.Visibility = Visibility.Visible;
            statusText.Visibility = Visibility.Visible;
            statusText.Text = "正在下载安装包…";
            try
            {
                await UpdateChecker.DownloadAndScheduleReplaceAsync(update, pct =>
                {
                    win.Dispatcher.BeginInvoke(() =>
                    {
                        progressBar.Value = pct;
                        statusText.Text = $"下载进度：{pct}%";
                    });
                });
                statusText.Text = "下载完成，正在自动替换并重启…";
                await Task.Delay(300);
                win.Close();
                onRestartForUpdate();
            }
            catch (Exception ex)
            {
                statusText.Text = $"更新失败：{ex.Message}";
                updateBtn.IsEnabled = true;
                laterBtn.IsEnabled = true;
                MessageBox.Show(win, ex.Message, "更新失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };

        rightBtns.Children.Add(laterBtn);
        rightBtns.Children.Add(updateBtn);
        footerDock.Children.Add(rightBtns);

        var footer = new Border
        {
            Background = Res("BgTitleBrush"),
            BorderBrush = Res("BorderBrushSubtle"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(20, 12, 20, 12),
            Child = footerDock,
        };
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        win.Content = root;
        win.ShowDialog();
    }
}
