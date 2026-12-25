using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

[assembly: AssemblyTitle("Android Tool")]
[assembly: AssemblyDescription("APK 分析、签名验证与 ADB 安装")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace AndroidTool
{
    /// <summary>
    /// 文件拖放、工具选择、设备安装和分析结果展示。
    /// </summary>
    public partial class MainWindow : Window
    {
        private string[] files = new string[0];
        private int current;
        private string action;
        private bool installing;
        private bool installOnOpen;
        private CancellationTokenSource pending;

        [STAThread]
        public static int Main(string[] args)
        {
            try { return new Application().Run(new MainWindow(args)); }
            catch (Exception ex)
            {
                MessageBox.Show("无法启动 Android Tool。\n" + ex.GetBaseException().Message,
                    "Android Tool", MessageBoxButton.OK, MessageBoxImage.Error);
                return 1;
            }
        }

        public MainWindow(string[] args)
        {
            InitializeComponent();
            Height = Math.Min(Height, SystemParameters.WorkArea.Height);
            Width = Math.Min(Width, SystemParameters.WorkArea.Width);
            Loaded += delegate {
                if (action != null) return;
                bool option = args.Length > 0 && args[0].StartsWith("--");
                string command = option ? args[0].Substring(2) : "info";
                string[] paths = option ? args.Skip(1).ToArray() : args;
                Legacy.IsChecked = command == "install-old";
                if (Legacy.IsChecked == true) command = "install";
                if (paths.Length > 0) AcceptFiles(paths);
                // 只有明确的安装脚本入口、单个 APK 和唯一在线设备才可直接开始安装。
                installOnOpen = command == "install" && paths.Length == 1 && files.Length == 1;
                SelectTab(command);
            };
        }

        private void ResizeNavigation(object sender, SizeChangedEventArgs e)
        {
            bool compact = e.NewSize.Height < 510;
            foreach (var title in Nav.Children.OfType<TextBlock>())
                title.Margin = compact ? new Thickness(15, 6, 0, 4) : new Thickness(15, 18, 0, 7);
            foreach (var tab in Nav.Children.OfType<RadioButton>())
                tab.Height = compact ? Math.Max(30, Math.Min(40, Math.Floor((e.NewSize.Height - 90) / 9) - 2)) : 40;
        }

        private void SelectTab(string name)
        {
            var tabs = Nav.Children.OfType<RadioButton>();
            var item = tabs.FirstOrDefault(t => (string)t.Tag == name) ?? tabs.First();
            item.IsChecked = true;
            item.BringIntoView();
        }

        private void TabChanged(object sender, RoutedEventArgs e)
        {
            var tab = (RadioButton)e.OriginalSource;
            action = (string)tab.Tag;
            Heading.Text = tab.Content.ToString();
            bool auto = installOnOpen;
            installOnOpen = false;
            ShowPage(auto);
        }

        private void Shortcut(object sender, RoutedEventArgs e)
        {
            SelectTab((string)((Button)sender).Tag);
            Browse(sender, e);
        }

        private void Browse(object sender, RoutedEventArgs e)
        {
            if (installing) return;
            var dialog = new OpenFileDialog { Title = "选择 APK 文件", Filter = "Android 安装包 (*.apk)|*.apk", Multiselect = true };
            if (dialog.ShowDialog(this) == true) AcceptFiles(dialog.FileNames);
        }

        private void DragOverWindow(object sender, DragEventArgs e)
        {
            bool ok = !installing && e.Data.GetDataPresent(DataFormats.FileDrop);
            e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
            DropOverlay.Visibility = Show(ok);
            e.Handled = true;
        }

        private void LeaveWindow(object sender, DragEventArgs e) { DropOverlay.Visibility = Visibility.Collapsed; }

        private void DropFiles(object sender, DragEventArgs e)
        {
            e.Handled = true;
            DropOverlay.Visibility = Visibility.Collapsed;
            if (!installing) AcceptFiles(e.Data.GetData(DataFormats.FileDrop) as string[] ?? new string[0]);
        }

        private void KeyPressed(object sender, KeyEventArgs e)
        {
            if (installing) return;
            if (SearchBar.IsVisible && e.Key == Key.Escape) { CloseSearch(sender, e); e.Handled = true; return; }
            if (SearchBar.IsVisible && e.Key == Key.Enter) { FindNext(sender, e); e.Handled = true; return; }
            if (SearchText.IsKeyboardFocused && e.Key == Key.V) return;
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.O) Browse(sender, e);
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Tab && files.Length > 1)
                ChangeFile((current + 1) % files.Length);
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F && SearchButton.IsVisible)
                OpenSearch(sender, e);
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.V)
            {
                try
                {
                    if (Clipboard.ContainsFileDropList()) AcceptFiles(Clipboard.GetFileDropList().Cast<string>().ToArray());
                    else AcceptFiles(Clipboard.GetText().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
                }
                catch (Exception ex) { Notify("无法读取剪贴板。" + ex.Message); }
            }
            else if (e.Key == Key.F5) ShowPage(false);
            else if (e.Key == Key.Escape && pending != null) pending.Cancel();
            else return;
            e.Handled = true;
        }

        private void OpenSearch(object sender, RoutedEventArgs e)
        {
            SearchBar.Visibility = Visibility.Visible;
            SearchTip.Text = "";
            SearchText.Focus();
            SearchText.SelectAll();
        }

        private void CloseSearch(object sender, RoutedEventArgs e)
        {
            SearchBar.Visibility = Visibility.Collapsed;
            Output.Focus();
        }

        private void FindNext(object sender, RoutedEventArgs e)
        {
            string term = SearchText.Text;
            if (term.Length == 0) { SearchText.Focus(); return; }
            int start = Output.SelectionStart + Output.SelectionLength;
            int pos = Output.Text.IndexOf(term, start, StringComparison.OrdinalIgnoreCase);
            if (pos < 0) pos = Output.Text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
            SearchTip.Text = pos < 0 ? "未找到" : pos < start ? "已回到开头" : "";
            if (pos < 0) return;
            Output.Focus();
            Output.Select(pos, term.Length);
            int line = Output.GetLineIndexFromCharacterIndex(pos);
            if (line >= 0) Output.ScrollToLine(line);
        }

        private void AcceptFiles(string[] paths)
        {
            string[] valid = paths.Select(p => p.Trim().Trim('"'))
                .Where(p => p.EndsWith(".apk", StringComparison.OrdinalIgnoreCase) && File.Exists(p))
                .Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (valid.Length == 0) { Notify("请选择存在的 .apk 文件，或粘贴完整的 APK 路径。"); return; }
            files = valid;
            current = 0;
            if (action != null) ShowPage(false);
            if (valid.Length != paths.Length) Notify("已跳过不存在、重复或格式不符的文件。");
        }

        private void SwitchFile(object sender, RoutedEventArgs e)
        {
            var menu = new ContextMenu { PlacementTarget = Switch, Placement = PlacementMode.Bottom };
            for (int i = 0; i < files.Length; i++)
            {
                int index = i;
                var item = new MenuItem { Header = new TextBlock { Text = (i + 1) + ".  " + Path.GetFileName(files[i]),
                    MaxWidth = 500, TextTrimming = TextTrimming.CharacterEllipsis }, IsChecked = current == i, ToolTip = files[i] };
                item.Click += delegate { ChangeFile(index); };
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        }

        private void ChangeFile(int index)
        {
            if (installing || index < 0 || index >= files.Length) return;
            current = index;
            ShowPage(false);
        }

        private void ClearFiles(object sender, RoutedEventArgs e)
        {
            Notify("");
            files = new string[0];
            current = 0;
            ShowPage(false);
        }

        private static Visibility Show(bool visible) { return visible ? Visibility.Visible : Visibility.Collapsed; }

        private void Notify(string text)
        {
            Notice.Text = text;
            Notice.Visibility = Show(text.Length > 0);
        }

        private void UpdateFile(string apk)
        {
            FileBar.Visibility = Results.Visibility = Show(apk != null);
            Welcome.Visibility = Show(apk == null);
            Shortcuts.Visibility = Show(action == "info");
            ActionHint.Visibility = Show(action != "info");
            ActionHint.Text = action == "install" ? "选择 APK 后，请核对设备，再点击「安装 APK」。" :
                "选择文件后将自动执行「" + Heading.Text + "」。";
            DevicePanel.Visibility = Show(action == "install");
            if (apk == null) return;
            FileName.Text = Path.GetFileName(apk);
            FilePath.Text = apk;
            FilePath.ToolTip = FileName.ToolTip = apk;
            Switch.Visibility = Show(files.Length > 1);
            Switch.Content = String.Format("文件  {0} / {1}  ▾", current + 1, files.Length);
            FileSize.Text = "";
            var info = new FileInfo(apk);
            if (!info.Exists) throw new FileNotFoundException("文件已被移动或删除，请重新选择 APK。");
            FileSize.Text = ApkAnalysis.Size(info.Length);
        }

        private void Busy(bool active)
        {
            Progress.Visibility = Show(active);
            Progress.IsIndeterminate = active;
            Cancel.Visibility = Show(active && !installing);
            SearchButton.Visibility = Show(!active && Output.Visibility == Visibility.Visible && Output.Text.Length > 0);
            Again.Visibility = Show(!active && action != "install");
            Nav.IsEnabled = FileBar.IsEnabled = Open.IsEnabled = !installing;
            DevicePanel.IsEnabled = Save.IsEnabled = Copy.IsEnabled = !active;
            Install.IsEnabled = files.Length > 0 && DeviceList.SelectedValue != null;
        }

        private void Result(string title, string text, bool failed = false)
        {
            SearchBar.Visibility = Visibility.Collapsed;
            Status.Text = title;
            Status.Foreground = failed ? Brushes.Firebrick : (Brush)FindResource("Green");
            Output.Text = text;
            Output.ScrollToHome();
            Output.Visibility = Visibility.Visible;
            InfoView.Visibility = Visibility.Collapsed;
        }

        // 分析结果按行展示，可单独选择和复制包名等字段。
        private void DisplayInfo(string text)
        {
            InfoRows.Children.Clear();
            foreach (string line in text.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] pair = line.Split(new[] { "    " }, 2, StringSplitOptions.None);
                if (pair.Length != 2) return;
                var row = new DockPanel { Margin = new Thickness(0, 11, 0, 11) };
                row.Children.Add(new TextBlock { Text = pair[0], Width = 130, Foreground = (Brush)FindResource("Muted") });
                row.Children.Add(new TextBox { Text = pair[1], BorderThickness = new Thickness(0), IsReadOnly = true,
                    Foreground = (Brush)FindResource("Ink"), Background = Brushes.Transparent, TextWrapping = TextWrapping.Wrap });
                InfoRows.Children.Add(row);
            }
            InfoView.ScrollToTop();
            InfoView.Visibility = Visibility.Visible;
            Output.Visibility = Visibility.Collapsed;
        }

        private async void ShowPage(bool autoInstall)
        {
            if (installing) return;
            if (pending != null) pending.Cancel();
            var job = pending = new CancellationTokenSource();
            var token = job.Token;
            string mode = action;
            string apk = files.Length > 0 ? files[current] : null;
            string selected = DeviceList.SelectedValue as string;
            bool startInstall = false;
            try
            {
                if (action == null) return;
                if (files.Length > 0) Notify("");
                Result(apk == null ? "等待文件" : "正在读取…", "");
                UpdateFile(apk);
                Busy(true);
                if (mode == "install")
                {
                    DeviceHint.Text = "正在查找 ADB 设备…";
                    string tip = "";
                    var devices = await Task.Run(() => Installer.Devices(token, out tip), token);
                    token.ThrowIfCancellationRequested();
                    FillDevices(devices, selected, tip);
                    if (autoInstall && devices.Count == 1) startInstall = true;
                    else if (autoInstall && devices.Count == 0)
                    {
                        Result("没有在线设备，正在读取包信息与签名…", "");
                        string report = await Task.Run(() => InspectOffline(apk, token), token);
                        token.ThrowIfCancellationRequested();
                        Result("未安装 · 已查看 APK", report);
                    }
                    else Result("等待安装", "请确认目标设备和当前 APK。覆盖安装会尝试保留已有应用数据，遇到冲突时不会自动卸载。");
                }
                else if (apk != null)
                {
                    string result = await Task.Run(() => ApkAnalysis.Run(mode, apk, token), token);
                    token.ThrowIfCancellationRequested();
                    Result(mode == "info" ? "基本信息" : "已完成", result);
                    if (mode == "info") DisplayInfo(result);
                }
            }
            catch (OperationCanceledException)
            {
                if (pending == job)
                {
                    Result("已取消", "当前操作已停止。");
                    if (mode == "install") DeviceHint.Text = "已取消刷新。";
                }
            }
            catch (Exception ex)
            {
                if (pending != job) return;
                if (mode == "install") FillDevices(new Dictionary<string, string>(), null, ex.Message);
                Result("操作未完成", ex.Message, true);
            }
            finally
            {
                // 切换文件或工具时，前一次请求的回调不得覆盖新结果。
                if (pending == job) { pending = null; Busy(false); }
                job.Dispose();
            }
            if (startInstall) InstallClicked(this, null);
        }

        private static string InspectOffline(string apk, CancellationToken token)
        {
            var text = new StringBuilder();
            foreach (string mode in new[] { "info", "verify" })
            {
                try { text.AppendLine(ApkAnalysis.Run(mode, apk, token)).AppendLine(); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { text.AppendLine(ex.Message).AppendLine(); }
            }
            return text.ToString().Trim();
        }

        private void FillDevices(Dictionary<string, string> devices, string preferred, string tip)
        {
            DeviceList.Items.Clear();
            DeviceList.SelectedValuePath = "Tag";
            bool lost = preferred != null && !devices.ContainsKey(preferred);
            if (devices.Count != 1 || lost)
                DeviceList.Items.Add(new ComboBoxItem { Content = devices.Count == 0 ? "暂无在线设备" : "请选择目标设备", IsEnabled = false });
            foreach (var device in devices)
                DeviceList.Items.Add(new ComboBoxItem { Tag = device.Key, Content = device.Value, Padding = new Thickness(6) });
            if (preferred != null && !lost) DeviceList.SelectedValue = preferred;
            else DeviceList.SelectedIndex = 0;
            string state = lost ? "上次所选设备已断开，请重新选择。" :
                devices.Count == 0 ? "请连接设备并开启 USB 调试，然后点击刷新。" :
                devices.Count + " 台设备在线。";
            DeviceHint.Text = state + " " + tip;
        }

        private void DeviceChanged(object sender, SelectionChangedEventArgs e)
        {
            if (Install != null) Install.IsEnabled = files.Length > 0 && DeviceList.SelectedValue != null;
        }

        private void RefreshClicked(object sender, RoutedEventArgs e) { ShowPage(false); }
        private void CancelWork(object sender, RoutedEventArgs e) { if (pending != null) pending.Cancel(); }
        private void Rerun(object sender, RoutedEventArgs e) { ShowPage(false); }

        private async void InstallClicked(object sender, RoutedEventArgs e)
        {
            string serial = DeviceList.SelectedValue as string;
            if (installing || pending != null || action != "install" || files.Length == 0 || serial == null) return;
            string apk = files[current];
            bool legacy = Legacy.IsChecked == true;
            installing = true;
            Busy(true);
            Result("正在安装…", "目标设备    " + serial + "\r\n请留意设备上的安装确认提示。");
            try
            {
                string text = await Task.Run(() => Installer.Install(serial, apk, legacy, CancellationToken.None));
                Result("安装成功", text);
            }
            catch (Exception ex) { Result("安装未完成", ex.Message, true); }
            finally { installing = false; Busy(false); }
        }

        private void CopyResult(object sender, RoutedEventArgs e)
        {
            try { Clipboard.SetText(Output.Text); Status.Text = "已复制结果"; }
            catch (Exception ex) { Notify("复制失败。" + ex.Message); }
        }

        private void SaveResult(object sender, RoutedEventArgs e)
        {
            var save = new SaveFileDialog { Filter = "文本文件 (*.txt)|*.txt",
                FileName = Path.GetFileNameWithoutExtension(files[current]) + "-" + Heading.Text + ".txt" };
            if (save.ShowDialog(this) != true) return;
            try
            {
                if (!String.Equals(Path.GetExtension(save.FileName), ".txt", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("请保存为 .txt 文件。");
                File.WriteAllText(save.FileName, FilePath.Text + "\r\n" + Heading.Text + "\r\n\r\n" + Output.Text, new UTF8Encoding(true));
                Status.Text = "结果已导出";
            }
            catch (Exception ex) { Notify("导出失败。" + ex.Message); }
        }

        private void ShowEnvironment(object sender, RoutedEventArgs e)
        {
            MessageBox.Show(this, Toolbox.EnvironmentReport(), "工具环境", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void ShowScripts(object sender, RoutedEventArgs e)
        {
            try { Process.Start(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "scripts")); }
            catch (Exception ex) { Notify("无法打开脚本目录。" + ex.Message); }
        }

        private void OnClosing(object sender, CancelEventArgs e)
        {
            if (installing) { Notify("安装尚未结束，请稍后关闭窗口。"); e.Cancel = true; }
            else if (pending != null) pending.Cancel();
        }
    }
}
