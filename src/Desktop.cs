using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace HShot
{
    internal sealed partial class Editor
    {
        private Preferences settings = Preferences.Load(Preferences.FilePath);
        private HwndSource host;
        private Shortcut shortcut;
        private Forms.NotifyIcon tray;
        private Forms.ToolStripMenuItem quickCapture;
        private System.Drawing.Icon icon;
        private bool exiting, warned;
        private readonly Updates updates = new Updates();

        public void StartDesktop()
        {
            var hwnd = new WindowInteropHelper(Window).EnsureHandle();
            host = HwndSource.FromHwnd(hwnd);
            host.AddHook(OnMessage);
            shortcut = new Shortcut(hwnd);
            shortcut.Change(settings.Hotkey, null);
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("HShot.ico"))
                icon = new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
            var menu = new Forms.ContextMenuStrip { ShowImageMargin = false };
            quickCapture = new Forms.ToolStripMenuItem("截屏");
            quickCapture.Click += delegate { QueueCapture(); };
            menu.Items.Add(quickCapture);
            menu.Items.Add("网页高清…", null, (s, e) => WebHelp());
            menu.Items.Add("打开 HShot", null, (s, e) => ShowMain());
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("快捷键与设置…", null, (s, e) => ShowSettings());
            menu.Items.Add("检查更新…", null, async (s, e) => await CheckUpdates(true));
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("退出 HShot", null, (s, e) => ExitDesktop());
            tray = new Forms.NotifyIcon { Icon = icon, ContextMenuStrip = menu, Text = "HShot", Visible = true };
            tray.MouseDoubleClick += (s, e) => { if (e.Button == Forms.MouseButtons.Left) ShowMain(); };
            tray.BalloonTipClicked += delegate
            {
                if (updates.Pending != null) { ShowMain(); CheckReady(); }
                else if (Conflict) ShowSettings();
                else ShowMain();
            };
            RefreshShortcut();
            if (Conflict) Notify("快捷键不可用", settings.Hotkey + " 已被占用或被系统保留。点此更换，也可以右键托盘图标截屏。");
            if (settings.Updates) RefreshWeb();
            ScheduleUpdates();
        }

        private bool Conflict { get { return shortcut != null && settings.Hotkey.Enabled && !shortcut.Current.Enabled; } }

        private void RefreshShortcut()
        {
            var key = shortcut.Current;
            var caption = key.Enabled ? "截屏   " + key : "截屏";
            quickCapture.Text = caption;
            tray.Text = key.Enabled ? "HShot  ·  " + key + " 截屏" : "HShot  ·  右键截屏";
            var grab = Find<Button>("Grab");
            grab.Content = key.ToString().Length <= 12 ? caption : "截屏";
            grab.ToolTip = caption;
            var intro = Find<TextBlock>("Intro");
            intro.Text = Conflict ? settings.Hotkey + " 已被占用或被系统保留。请在设置中更换快捷键。" :
                (key.Enabled ? "按 " + key : "点击开始截图") + "，单击选窗口或拖动框选。也可拖入图片或 PDF。";
            intro.Foreground = Conflict ? Brushes.Firebrick : (Brush)Window.FindResource("Muted");
            Status(Conflict ? "快捷键不可用，请点击「设置」。托盘和按钮仍可截图。" :
                key.Enabled ? "全局快捷键  " + key + "    ·    截图和标注在本机完成" : "全局快捷键已关闭，仍可右键托盘截屏。");
        }

        internal IntPtr OnMessage(IntPtr handle, int message, IntPtr key, IntPtr data, ref bool handled)
        {
            if (message == Native.Message && shortcut != null && shortcut.Handles(key.ToInt32()))
            {
                handled = true;
                QueueCapture();
            }
            return IntPtr.Zero;
        }

        private void QueueCapture()
        {
            if (busy || exiting || !Window.IsEnabled || Window.OwnedWindows.Count > 0) return;
            Window.Dispatcher.BeginInvoke(new Action(async () => await Capture()));
        }

        public void ShowMain()
        {
            if (exiting || busy) return;
            if (!Window.IsVisible) Window.Show();
            if (Window.WindowState == WindowState.Minimized) Window.WindowState = WindowState.Normal;
            if (Window.OwnedWindows.Count > 0) Window.OwnedWindows[0].Activate();
            else Window.Activate();
        }

        private void Notify(string title, string message)
        {
            if (tray != null) tray.ShowBalloonTip(4500, "HShot · " + title, message, Forms.ToolTipIcon.Info);
        }

        private void OnClosing(object sender, CancelEventArgs e)
        {
            if (busy) { e.Cancel = true; return; }
            if (tray != null && settings.MinimizeToTray && !exiting && !Window.Dispatcher.HasShutdownStarted)
            {
                e.Cancel = true;
                Window.Hide();
                if (!warned)
                {
                    warned = true;
                    Notify("已在后台运行", (shortcut.Current.Enabled ? "按 " + shortcut.Current + " 截屏，" : "") +
                        "双击托盘图标打开，右键可退出。");
                }
                return;
            }
            e.Cancel = !CanReplace();
            if (e.Cancel) { exiting = false; ShowMain(); }
        }

        private void ExitDesktop()
        {
            if (busy || Window.OwnedWindows.Count != 0) return;
            if (Unsaved) ShowMain();
            exiting = true;
            Window.Close();
        }

        private void StopDesktop()
        {
            if (host != null) host.RemoveHook(OnMessage);
            if (shortcut != null) shortcut.Dispose();
            if (tray != null)
            {
                tray.Visible = false;
                tray.ContextMenuStrip.Dispose();
                tray.Dispose();
                icon.Dispose();
                tray = null;
                FinishUpdates();
            }
        }

        private Window Dialog(string title, StackPanel body, double width)
        {
            var prompt = new Window
            {
                Title = title, Content = body, ShowInTaskbar = false, Width = width, ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                FontFamily = Window.FontFamily, FontSize = 14, Foreground = Window.Foreground, Background = Brushes.White
            };
            prompt.Resources.MergedDictionaries.Add(Window.Resources);
            if (Window.IsVisible) prompt.Owner = Window;
            else prompt.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return prompt;
        }

        private static TextBlock Label(string value, bool head)
        {
            return new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, LineHeight = 22,
                Foreground = head ? new SolidColorBrush(Color.FromRgb(23, 46, 64)) : Brushes.SlateGray,
                FontSize = head ? 16 : 13, FontWeight = head ? FontWeights.DemiBold : FontWeights.Normal,
                Margin = head ? new Thickness(0, 0, 0, 9) : new Thickness(0, 5, 0, 9) };
        }

        private void ShowSettings()
        {
            if (busy || Window.OwnedWindows.Count != 0) return;
            if (shortcut == null) { Status("请在托盘主实例中更改设置。"); return; }
            ShowMain();
            var panel = new StackPanel { Margin = new Thickness(24) };
            var prompt = Dialog("HShot  ·  设置", panel, 476);
            panel.Children.Add(Label("全局截图快捷键", true));
            Chord next = settings.Hotkey;
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var field = new TextBox { Text = next.ToString(), IsReadOnly = true, Width = 190, Cursor = Cursors.Hand,
                Margin = new Thickness(0, 0, 8, 0), HorizontalContentAlignment = HorizontalAlignment.Center };
            var restore = new Button { Content = "默认" };
            var off = new Button { Content = "停用" };
            var suggest = new Button { Content = "推荐" };
            row.Children.Add(field); row.Children.Add(restore); row.Children.Add(suggest); row.Children.Add(off);
            panel.Children.Add(row);
            const string hint = "点击输入框，直接按新的组合键。支持 Ctrl 或 Alt，配合字母、数字或 F1 到 F11，可加 Shift。";
            var info = Label(hint, false);
            info.MinHeight = 46;
            panel.Children.Add(info);
            Action<string> error = message => { info.Foreground = Brushes.Firebrick; info.Text = message; };
            Action<Chord> set = key =>
            {
                next = key;
                field.Text = key.ToString();
                field.SelectAll();
                bool webKey = key.Key == Key.H && key.Modifiers == (ModifierKeys.Alt | ModifierKeys.Shift);
                info.Foreground = webKey ? Brushes.SaddleBrown : Brushes.SlateGray;
                info.Text = webKey ? "和网页扩展的默认快捷键相同。两个功能都用时，请给其中一个换键。" : hint;
            };
            Func<string> alternative = () =>
            {
                var option = shortcut.Suggest();
                return !option.Enabled ? "请换一个组合键。" : "可以试试 " + option + "。";
            };
            if (Conflict) error(next + " 已被占用或被系统保留。" + alternative());
            restore.Click += delegate { set(Chord.Default); };
            off.Click += delegate { set(Chord.None); };
            suggest.Click += delegate
            {
                var option = shortcut.Suggest();
                if (option.Enabled) set(option); else error("没有找到空闲的推荐组合，请手动输入。");
            };
            field.GotKeyboardFocus += delegate { field.SelectAll(); };
            field.PreviewKeyDown += (s, e) =>
            {
                var key = e.Key == Key.System ? e.SystemKey : e.Key;
                if (key == Key.Escape || key == Key.Tab || key == Key.Enter) return;
                e.Handled = true;
                if (key == Key.LeftAlt || key == Key.RightAlt || key == Key.LeftCtrl || key == Key.RightCtrl ||
                    key == Key.LeftShift || key == Key.RightShift) return;
                try { set(new Chord(Keyboard.Modifiers, key)); }
                catch (ArgumentException ex) { error(ex.Message); }
            };
            panel.Children.Add(Label("截图与后台", true));
            bool startup = Preferences.StartsAtLogin();
            var snap = Option("悬停时识别窗口、工具栏和文档区域", settings.Snap);
            var hide = Option("关闭主窗口时继续在托盘运行", settings.MinimizeToTray);
            var atLogin = Option("登录 Windows 时在后台启动", startup);
            var auto = Option("自动检查并下载正式版，退出时更新", settings.Updates);
            foreach (var box in new[] { snap, hide, atLogin, auto }) panel.Children.Add(box);
            panel.Children.Add(Label("自动更新仅访问 GitHub 检查版本和下载程序。截图不上传。", false));
            var footer = new DockPanel { Margin = new Thickness(0, 9, 0, 0), LastChildFill = false };
            var check = new Button { Content = "v" + Updates.Current + "    检查更新", Padding = new Thickness(4, 0, 4, 0),
                Foreground = (Brush)Window.FindResource("Teal") };
            var cancel = new Button { Content = "取消", IsCancel = true };
            var apply = new Button { Content = "保存设置", IsDefault = true, Style = (Style)Window.FindResource("Primary") };
            check.Click += async delegate { prompt.Close(); await CheckUpdates(true); };
            apply.Click += delegate
            {
                try
                {
                    var desired = new Preferences { Hotkey = next, Snap = snap.IsChecked == true,
                        MinimizeToTray = hide.IsChecked == true, Updates = auto.IsChecked == true };
                    if (!shortcut.Change(next, () =>
                    {
                        bool login = atLogin.IsChecked == true;
                        if (login != startup) Preferences.StartAtLogin(login);
                        try { desired.Save(Preferences.FilePath); }
                        catch { if (login != startup) Preferences.StartAtLogin(startup); throw; }
                    }))
                    {
                        error(next + " 已被占用或被系统保留。原设置未变。" + alternative());
                        return;
                    }
                    bool before = settings.Updates;
                    settings = desired;
                    RefreshShortcut();
                    prompt.DialogResult = true;
                    if (before != settings.Updates) ScheduleUpdates();
                }
                catch (Exception ex) { error("无法保存设置。" + ex.Message); }
            };
            DockPanel.SetDock(apply, Dock.Right); DockPanel.SetDock(cancel, Dock.Right);
            footer.Children.Add(apply); footer.Children.Add(cancel); footer.Children.Add(check);
            panel.Children.Add(footer);
            prompt.ContentRendered += delegate { field.Focus(); };
            prompt.ShowDialog();
        }

        private static CheckBox Option(string caption, bool value)
        {
            return new CheckBox { Content = caption, IsChecked = value, Margin = new Thickness(0, 4, 0, 8),
                VerticalContentAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
        }

        internal static string ExtractWeb(string root)
        {
            var dir = Path.Combine(root, "HShot-Web");
            Directory.CreateDirectory(dir);
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("HShot.Web.zip"))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
                foreach (var entry in zip.Entries)
                {
                    if (entry.Name != entry.FullName || String.IsNullOrEmpty(entry.Name)) throw new InvalidDataException();
                    var target = Path.Combine(dir, entry.Name);
                    var tmp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        entry.ExtractToFile(tmp);
                        if (File.Exists(target)) File.Replace(tmp, target, null); else File.Move(tmp, target);
                    }
                    finally { if (File.Exists(tmp)) File.Delete(tmp); }
                }
            File.WriteAllText(Path.Combine(root, "web-version.txt"), Updates.Current.ToString());
            return dir;
        }

        // Only update the managed copy the user has already opted to extract. Do not
        // install an extension, change browser settings, or write to any browser profile.
        internal static bool RefreshWebBundle(string root)
        {
            string marker = Path.Combine(root, "web-version.txt");
            Version installed;
            if (!File.Exists(marker) || !Directory.Exists(Path.Combine(root, "HShot-Web")) ||
                !Version.TryParse(File.ReadAllText(marker).Trim(), out installed) || installed >= Updates.Current) return false;
            ExtractWeb(root);
            return true;
        }

        private void RefreshWeb()
        {
            try
            {
                if (RefreshWebBundle(Preferences.DirectoryName))
                    Notify("网页扩展已更新", "请在浏览器扩展管理页重新加载 HShot，使新版本生效。");
            }
            catch (Exception error) { Status("网页组件更新未完成，可点击「网页高清」重新解压。" + error.Message); }
        }

        private void WebHelp()
        {
            if (busy || Window.OwnedWindows.Count != 0) return;
            ShowMain();
            var panel = new StackPanel { Margin = new Thickness(24) };
            var dialog = Dialog("HShot  ·  网页高清", panel, 498);
            panel.Children.Add(Label("用 Chrome 或 Edge 重新绘制网页", true));
            panel.Children.Add(Label("文字和矢量图会按目标像素绘制。原本就模糊的位图不会增加细节。首次使用需要加载内置扩展。", false));
            panel.Children.Add(Label("1   点击下方按钮，保留打开的扩展目录。\n2   在浏览器地址栏打开相应的扩展管理页。", false));
            foreach (var address in new[] { "chrome://extensions", "edge://extensions" })
                panel.Children.Add(new TextBox { IsReadOnly = true, Text = address, Margin = new Thickness(0, 0, 0, 4) });
            panel.Children.Add(Label("3   开启「开发者模式」，点击「加载已解压的扩展程序」，选择 HShot-Web 文件夹。开启自动更新后，此目录会随桌面版刷新。升级后在扩展页点重新加载。\n4   回到普通网页，点击扩展图标或按 Alt + Shift + H。浏览器会显示调试提示，完成或取消后断开。", false));
            panel.Children.Add(Label("快捷键被占用时，在浏览器的「扩展程序 → 键盘快捷键」中修改。仅在你主动截取的标签页运行。", false));
            var action = new Button { Content = "解压并打开扩展目录", Style = (Style)Window.FindResource("Primary"),
                Margin = new Thickness(0, 8, 0, 0), Height = 39 };
            action.Click += delegate
            {
                try
                {
                    var dir = ExtractWeb(Preferences.DirectoryName);
                    Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
                }
                catch (Exception error) { MessageBox.Show(dialog, error.Message, "HShot"); }
            };
            panel.Children.Add(action);
            dialog.ShowDialog();
        }
    }
}
