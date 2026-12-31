using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace HShot
{
    internal static class App
    {
        [STAThread]
        public static void Main(string[] args)
        {
            try
            {
                var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                var editor = new Editor();
                editor.EnableShortcut();
                if (args.Length == 1 && File.Exists(args[0]))
                    editor.Window.Loaded += async delegate { await editor.OpenPath(args[0]); };
                app.Run(editor.Window);
            }
            catch (Exception error) { MessageBox.Show(error.Message, "HShot", MessageBoxButton.OK, MessageBoxImage.Error); }
        }
    }

    internal sealed partial class Editor
    {
        public readonly Window Window;
        private readonly CanvasView canvas = new CanvasView();
        private Edit edit;
        private bool busy, hotkey;
        private Mark savedPoint;
        private bool Unsaved { get { return edit != null && edit.Last != savedPoint; } }
        private HwndSource host;
        private IntPtr hwnd;

        private T Find<T>(string name) where T : FrameworkElement
        {
            T el = Window.FindName(name) as T;
            if (el == null) throw new InvalidOperationException("缺少界面组件 " + name);
            return el;
        }

        private void Click(string name, Action action)
        {
            Find<Button>(name).Click += delegate { action(); };
        }

        private void Show(string name, bool visible)
        {
            Find<FrameworkElement>(name).Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Status(string text)
        {
            var label = Find<TextBlock>("Status");
            label.Text = text;
            label.ToolTip = text;
        }

        public Editor()
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("HShot.Main.xaml"))
                Window = (Window)XamlReader.Load(stream);
            var work = SystemParameters.WorkArea;
            Window.Width = Math.Min(Window.Width, work.Width);
            Window.Height = Math.Min(Window.Height, work.Height);
            Find<Grid>("Board").Children.Add(canvas);
            canvas.Changed = Changed;
            canvas.EnterText = AddText;
            BuildToolbar();
            InitOutput();
            Click("Grab", async () => await Capture());
            Click("StartGrab", async () => await Capture());
            Click("StartOpen", OpenFile);
            Click("OpenFile", OpenFile);
            Click("Example", async () => await Example());
            Click("Paste", Paste);
            Click("Undo", Undo);
            Click("Redo", Redo);
            Click("Copy", async () => await Export(true));
            Click("Save", async () => await Export(false));
            Click("Prev", async () => await Turn(-1));
            Click("Next", async () => await Turn(1));
            Window.PreviewKeyDown += KeyDown;
            Window.Closing += (s, e) => { e.Cancel = busy || !CanReplace(); };
            Window.Closed += delegate
            {
                if (edit != null) edit.Input.Dispose();
                if (hotkey) Native.UnregisterHotKey(hwnd, Native.HotKeyId);
                if (host != null) host.RemoveHook(OnMessage);
            };
            Window.PreviewDragOver += (s, e) =>
            {
                e.Effects = !busy && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            Window.Drop += async (s, e) =>
            {
                string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files != null && files.Length > 0) await OpenPath(files[0]);
            };
            SetDocument(null);
        }

        public void EnableShortcut()
        {
            Window.SourceInitialized += delegate
            {
                hwnd = new WindowInteropHelper(Window).Handle;
                host = HwndSource.FromHwnd(hwnd);
                host.AddHook(OnMessage);
                hotkey = Native.RegisterHotKey(hwnd, Native.HotKeyId, 0x4001, 0x51); // MOD_NOREPEAT | ALT, Q
                if (!hotkey)
                {
                    Find<Button>("Grab").Content = "截屏";
                    Find<TextBlock>("Intro").Text = "Alt + Q 被占用。点击下方按钮，或将文件拖到这里。";
                    Status("全局快捷键 Alt + Q 不可用，仍可点击截屏。");
                }
            };
        }

        private IntPtr OnMessage(IntPtr handle, int message, IntPtr key, IntPtr data, ref bool handled)
        {
            if (message == Native.Message && key.ToInt32() == Native.HotKeyId)
            {
                handled = true;
                if (!busy && Window.IsEnabled && Window.IsVisible && Window.OwnedWindows.Count == 0)
                    Window.Dispatcher.BeginInvoke(new Action(async () => await Capture()));
            }
            return IntPtr.Zero;
        }

        private bool CanReplace()
        {
            return !Unsaved || MessageBox.Show(Window, "当前标注或裁剪还没有保存，继续将丢弃这些修改。要继续吗？",
                "HShot", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
        }

        private async Task Work(string message, Func<Task> operation)
        {
            if (busy) return;
            busy = true;
            Window.IsEnabled = false;
            Status(message);
            try { await operation(); }
            catch (Exception e)
            {
                Status("操作未完成，请检查输入。");
                MessageBox.Show(Window, e.Message, "HShot", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally { Window.IsEnabled = true; busy = false; }
        }

        internal void SetDocument(Source doc)
        {
            canvas.Cancel();
            if (edit != null && edit.Input != doc) edit.Input.Dispose();
            canvas.Edit = edit = doc == null ? null : new Edit(doc);
            bool open = doc != null;
            foreach (var part in new[] { "ToolsBar", "Options", "Actions", "ZoomBar", "Viewport" }) Show(part, open);
            Show("Start", !open);
            Show("Pages", open && doc.IsPdf);
            savedPoint = null;
            Window.Title = open ? doc.Name + "   ·   HShot" : "HShot";
            if (!open) { Status("本机处理    PNG、JPEG、BMP、TIFF、PDF"); return; }
            Find<TextBlock>("PageNumber").Text = doc.PageNumber + " / " + doc.PageCount;
            Find<Button>("Prev").IsEnabled = doc.PageNumber > 1;
            Find<Button>("Next").IsEnabled = doc.PageNumber < doc.PageCount;
            lastArea = Int32Rect.Empty;
            SetTool(Tool.Arrow);
            Changed();
        }

        private void Changed()
        {
            Find<Button>("Undo").IsEnabled = edit.CanUndo;
            Find<Button>("Redo").IsEnabled = edit.CanRedo;
            if (lastArea != edit.Area)
            {
                lastArea = edit.Area;
                Fit();
                if (useLayout) ApplyLayout();
                else SetWidth(edit.Area.Width);
            }
            canvas.InvalidateVisual();
            Status(edit.Input.Name + (Unsaved ? "    ·    有未保存的修改" : ""));
        }

        private void Undo()
        {
            if (edit == null || !edit.CanUndo) return;
            canvas.Cancel(); edit.Undo(); Changed();
        }

        private void Redo()
        {
            if (edit == null || !edit.CanRedo) return;
            canvas.Cancel(); edit.Redo(); Changed();
        }

        private async Task Capture()
        {
            if (busy || !CanReplace()) return;
            await Work("正在截取屏幕…", async () =>
            {
                BitmapSource captured;
                var before = Window.WindowState;
                try
                {
                    Window.Hide();
                    await Task.Delay(180);
                    captured = ScreenCapture.SelectArea();
                }
                finally
                {
                    Window.WindowState = before == WindowState.Minimized ? WindowState.Normal : before;
                    Window.Show();
                    Window.Activate();
                }
                if (captured == null) { Status("已取消截屏"); return; }
                SetDocument(Source.Image(captured, "屏幕截图"));
            });
        }

        private async void OpenFile()
        {
            if (busy) return;
            var picker = new OpenFileDialog
            {
                Title = "打开图片或 PDF",
                Filter = "图片和 PDF|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff;*.pdf|图片|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff|PDF|*.pdf",
                Multiselect = false
            };
            busy = true;
            bool picked;
            try { picked = picker.ShowDialog(Window) == true; }
            finally { busy = false; }
            if (picked) await OpenPath(picker.FileName);
        }

        public async Task OpenPath(string path)
        {
            if (busy || !CanReplace()) return;
            await Work("正在打开文件…", async () => SetDocument(await Source.OpenAsync(path)));
        }

        internal async Task Example()
        {
            if (busy || !CanReplace()) return;
            await Work("正在绘制示例…", async () => SetDocument(await Source.PdfAsync(Demo.Pdf(), "示例报告.pdf")));
        }

        private async void Paste()
        {
            if (busy || !CanReplace()) return;
            await Work("正在读取剪贴板…", () =>
            {
                var data = Clipboard.GetDataObject();
                var image = ReadClipboardImage(data);
                if (image == null) { Status("剪贴板中没有图片。"); return Task.CompletedTask; }
                SetDocument(Source.Image(image, "粘贴的图片"));
                return Task.CompletedTask;
            });
        }

        internal static BitmapSource ReadClipboardImage(IDataObject data)
        {
            if (data == null) return null;
            // Prefer PNG over a DIB converted by another application. This also preserves alpha.
            var png = data.GetData("PNG", false) as Stream;
            if (png != null && png.CanRead && png.CanSeek)
            {
                try
                {
                    png.Position = 0;
                    var frame = BitmapFrame.Create(png, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnDemand);
                    Sizing.CheckImage(frame.PixelWidth, frame.PixelHeight);
                    return new WriteableBitmap(frame);
                }
                catch (FileFormatException) { }
                catch (NotSupportedException) { }
            }
            var image = data.GetData(DataFormats.Bitmap) as BitmapSource;
            if (image == null) return null;
            Sizing.CheckImage(image.PixelWidth, image.PixelHeight);
            return new WriteableBitmap(image);
        }

        private async Task Turn(int delta)
        {
            if (busy || edit == null || !edit.Input.IsPdf || !CanReplace()) return;
            await Work("正在绘制页面…", async () =>
            {
                var source = edit.Input;
                await source.ShowPageAsync(source.PageNumber + delta);
                SetDocument(source);
            });
        }

        private async void KeyDown(object sender, KeyEventArgs e)
        {
            if (busy) return;
            if (e.Key == Key.Escape) { canvas.Cancel(); return; }
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            if (Keyboard.FocusedElement is TextBox && e.Key != Key.O && e.Key != Key.S) return;
            switch (e.Key)
            {
                case Key.O: OpenFile(); break;
                case Key.V: Paste(); break;
                case Key.Z: Undo(); break;
                case Key.Y: Redo(); break;
                case Key.C: await Export(true); break;
                case Key.S: await Export(false); break;
                default: return;
            }
            e.Handled = true;
        }
    }
}
