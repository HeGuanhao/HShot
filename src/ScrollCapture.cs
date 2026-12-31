using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Box = System.Drawing.Rectangle;
using Pixel = System.Drawing.Point;

namespace HShot
{
    internal interface IScrollViewport
    {
        bool Available { get; }
        Frame Read();
        bool Step();
    }

    internal sealed class DesktopViewport : IScrollViewport
    {
        private readonly Box area;
        private readonly Pixel center;
        private readonly IntPtr target;

        public DesktopViewport(Box area, IntPtr expected)
        {
            this.area = area;
            center = new Pixel(area.X + area.Width / 2, area.Y + area.Height / 2);
            target = Native.Root(center);
            if (target == IntPtr.Zero || (expected != IntPtr.Zero && target != expected))
                throw new InvalidOperationException("选区中的窗口发生变化。请回到要截取的窗口，重新框选正文区域。");
        }

        public bool Available { get { return Native.Root(center) == target; } }

        public Frame Read()
        {
            if (!Available) throw new InvalidOperationException("目标窗口已变化。");
            return ScreenCapture.Grab(area);
        }

        internal static bool Wheel(IntPtr child, Pixel position)
        {
            int coords = (position.X & 65535) | ((position.Y & 65535) << 16);
            return child != IntPtr.Zero && Native.PostMessage(child, 0x020A, new IntPtr(-120 << 16), new IntPtr(coords));
        }

        public bool Step()
        {
            var child = Native.WindowFromPoint(center);
            return Native.GetAncestor(child, 2) == target && Wheel(child, center);
        }
    }

    internal sealed class ScrollRecorder : Window
    {
        private readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(165) };
        private readonly Button auto = new Button { Content = "自动滚动" };
        private readonly Button undo = new Button { Content = "退一段", IsEnabled = false };
        private readonly Button done = new Button { Content = "完成", IsEnabled = false };
        private readonly TextBlock status = new TextBlock { FontSize = 13, Foreground = Brushes.SlateGray,
            Margin = new Thickness(6, 7, 0, 2), TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock height = new TextBlock { FontWeight = FontWeights.DemiBold, Width = 112, VerticalAlignment = VerticalAlignment.Center };
        private readonly Box region;
        private readonly Pixel center;
        private readonly IScrollViewport source;
        private readonly ScrollStitch stitch;
        private bool running, working, closed, paused, awaitingMove, finishing;
        private readonly System.Collections.Generic.List<Window> guides = new System.Collections.Generic.List<Window>();
        private Frame rejected;
        private int unchanged;
        private Frame candidate;
        public BitmapSource Image { get; private set; }
        public string Failure { get; private set; }

        public ScrollRecorder(Box area, ResourceDictionary styles, IScrollViewport source)
        {
            region = area;
            center = new Pixel(area.X + area.Width / 2, area.Y + area.Height / 2);
            this.source = source;
            stitch = new ScrollStitch(source.Read());
            Title = "HShot · 滚动截图";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            ShowInTaskbar = false;
            Topmost = true;
            ShowActivated = false;
            FontFamily = new FontFamily("Microsoft YaHei UI");
            FontSize = 14;
            Resources.MergedDictionaries.Add(styles);
            var panel = new StackPanel { Margin = new Thickness(10, 9, 5, 8), Width = 457 };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var cancel = new Button { Content = "取消" };
            height.Margin = new Thickness(6, 0, 0, 0);
            height.Foreground = (Brush)FindResource("Teal");
            done.Style = (Style)FindResource("Primary");
            auto.Click += delegate
            {
                if (paused)
                {
                    paused = false;
                    candidate = null;
                    auto.Content = "自动滚动";
                    Say("回到上次位置后，缓慢向下滚动。");
                    return;
                }
                if (running) { StopAuto(); Say("已转为手动滚动。"); }
                else { running = true; auto.Content = "停止自动"; candidate = null; Say("自动滚动中，随时可以停止。"); }
            };
            cancel.Click += delegate { Close(); };
            done.Click += async delegate { await Complete(); };
            undo.Click += delegate
            {
                if (working || finishing) return;
                StopAuto();
                auto.IsEnabled = true;
                rejected = null;
                stitch.Undo();
                candidate = null;
                paused = true;
                auto.Content = "继续采集";
                Say("已撤回。请向上滚回上一段，再点「继续采集」。");
            };
            row.Children.Add(height); row.Children.Add(auto); row.Children.Add(undo);
            row.Children.Add(cancel); row.Children.Add(done);
            panel.Children.Add(row);
            panel.Children.Add(status);
            Content = new Border { Child = panel, Background = Brushes.White, BorderThickness = new Thickness(2),
                BorderBrush = (Brush)FindResource("Teal") };
            timer.Tick += Tick;
            Closed += delegate
            {
                timer.Stop(); closed = true;
                foreach (var guide in guides) if (guide.IsVisible) guide.Close();
            };
            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) Close(); };
            Loaded += delegate
            {
                Place();
                if (Failure == null) { Outline(); Say("在绿色边框内向下滚动，或点击「自动滚动」。"); timer.Start(); }
                else Close();
            };
        }

        // Keep a physical gap. No transparent full-size window sits above the real
        // application, so WindowFromPoint and the mouse wheel still reach it.
        internal static Box[] GuideLines(Box area)
        {
            return new[] {
                new Box(area.Left - 4, area.Top - 4, area.Width + 8, 2),
                new Box(area.Left - 4, area.Bottom + 2, area.Width + 8, 2),
                new Box(area.Left - 4, area.Top - 2, 2, area.Height + 4),
                new Box(area.Right + 2, area.Top - 2, 2, area.Height + 4)
            };
        }

        private void Outline()
        {
            foreach (var line in GuideLines(region))
            {
                if (!System.Windows.Forms.SystemInformation.VirtualScreen.IntersectsWith(line)) continue;
                var guide = new Window { Title = "HShot · 滚动选区", WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                    Topmost = true, ShowActivated = false, ShowInTaskbar = false, IsHitTestVisible = false, Focusable = false,
                    Width = 1, Height = 1, Background = new SolidColorBrush(Color.FromRgb(7, 192, 150)) };
                guides.Add(guide);
                guide.Show();
                var handle = new WindowInteropHelper(guide).Handle;
                Native.SetWindowPos(handle, Native.Top, line.Left, line.Top, line.Width, line.Height, 0x10);
            }
        }

        private async Task Complete()
        {
            if (finishing || stitch.Count < 2) return;
            finishing = true;
            timer.Stop();
            StopAuto();
            auto.IsEnabled = undo.IsEnabled = done.IsEnabled = false;
            try
            {
                while (working && !closed) await Task.Delay(25);
                if (closed) return;
                // A click can arrive between the last wheel event and the next timer tick.
                // Include that final viewport only when it has settled and is trustworthy.
                if (!paused && source.Available)
                {
                    var last = source.Read();
                    if (!ScrollStitch.Stable(stitch.Last, last) && !ScrollStitch.Stable(rejected, last))
                    {
                        await Task.Delay(140);
                        if (closed) return;
                        if (source.Available)
                        {
                            var check = source.Read();
                            if (ScrollStitch.Stable(last, check))
                                await Task.Run(() => stitch.TryAdd(check));
                        }
                    }
                }
                if (!closed) Image = stitch.Finish().Bitmap();
            }
            catch (Exception error) { Failure = error.Message; }
            finally { if (!closed) Close(); }
        }

        private void Place()
        {
            var handle = new WindowInteropHelper(this).Handle;
            var display = System.Windows.Forms.Screen.FromPoint(center).Bounds;
            var scale = Native.Scale(handle);
            int w = (int)Math.Ceiling(ActualWidth * scale), h = (int)Math.Ceiling(ActualHeight * scale);
            int x = (int)CaptureOverlay.Clamp(region.Right - w, display.Left + 6, display.Right - w - 6);
            int y = region.Bottom + 10;
            if (y + h > display.Bottom - 6) y = region.Top - h - 10;
            if (y < display.Top + 6)
            {
                y = display.Top + 10;
                if (region.Right + w + 15 < display.Right) x = region.Right + 10;
                else if (region.Left - w - 15 > display.Left) x = region.Left - w - 10;
                else x = display.Right - w - 10;
            }
            Native.SetWindowPos(handle, Native.Top, x, y, w, h, 0x10);
            // Exclude only this recorder's controls if the selection fills the screen.
            if (new Box(x, y, w, h).IntersectsWith(region) && (Environment.OSVersion.Version.Build < 19041 ||
                !Native.SetWindowDisplayAffinity(handle, 0x11)))
                Failure = "当前系统无法排除浮动工具条，请缩小选区，留出一条空白再试。";
        }

        private void Say(string text)
        {
            height.Text = stitch.Height + " px  ·  " + stitch.Count + " 段";
            status.Text = text;
            status.ToolTip = text;
            done.IsEnabled = stitch.Count > 1 && !finishing;
            undo.IsEnabled = stitch.CanUndo && !finishing;
        }

        private void StopAuto()
        {
            running = awaitingMove = false;
            unchanged = 0;
            auto.Content = "自动滚动";
        }

        private async void Tick(object sender, EventArgs e)
        {
            if (working || closed || paused) return;
            if (!source.Available)
            {
                StopAuto();
                candidate = null;
                Say("目标窗口已改变，采集暂停。切回原窗口后继续。");
                return;
            }
            working = true;
            try
            {
                var next = await Task.Run(() => source.Read());
                if (closed || paused || !source.Available) return;
                if (!ScrollStitch.Stable(candidate, next))
                {
                    candidate = next;
                    return;
                }
                if (ScrollStitch.Stable(rejected, next) && !running) return;
                rejected = null;
                if (ScrollStitch.Stable(stitch.Last, next))
                {
                    if (running && awaitingMove && ++unchanged >= 4)
                    {
                        StopAuto();
                        Say("页面没有继续移动。已到底部或不支持自动滚动，可手动继续。");
                    }
                    else if (!running) Say(stitch.Count > 1 ? "已拼接。继续滚动，或点「完成」预览标注。" : "等待向下滚动…");
                }
                else
                {
                    var result = await Task.Run(() => stitch.TryAdd(next));
                    if (closed) return;
                    if (result == Join.Added)
                    {
                        awaitingMove = false;
                        unchanged = 0;
                        Say("已拼接。继续滚动，或点「完成」预览标注。");
                    }
                    else if (result == Join.Limit)
                    {
                        StopAuto();
                        paused = true; auto.IsEnabled = false;
                        Say("已达到图片尺寸上限，请先完成这一段。");
                    }
                    else if (result == Join.Uncertain)
                    {
                        StopAuto();
                        rejected = next;
                        Say("本屏未拼接。请回滚一点重试，或仅完成已拼接部分。");
                    }
                    else if (running && awaitingMove && ++unchanged >= 4)
                    {
                        StopAuto();
                        Say("没有识别到滚动，请在正文内手动滚动。");
                    }
                }
                if (running && !awaitingMove)
                {
                    if (!source.Step()) { StopAuto(); Say("无法向此窗口发送滚动操作，请手动滚动。"); }
                    else { awaitingMove = true; candidate = null; }
                }
            }
            catch (Exception error)
            {
                StopAuto();
                Say("采集暂停。" + error.Message);
                paused = true;
                auto.Content = "继续采集";
            }
            finally { working = false; }
        }
    }

    internal sealed partial class CaptureOverlay
    {
        private async void StartScroll()
        {
            if (!locked || sampling || outputBusy || !scroll.IsEnabled) return;
            FinishText(true);
            Choose(null);
            sampling = true;
            var area = selection;
            area.Offset(desktop.Left, desktop.Top);
            BitmapSource image = null;
            string failure = null;
            try
            {
                Hide();
                await Task.Delay(180);
                Native.DwmFlush();
                var center = new Pixel(selection.X + selection.Width / 2, selection.Y + selection.Height / 2);
                var expected = SmartPick.Front(windows, center, monitor).Handle;
                var recorder = new ScrollRecorder(area, Resources, new DesktopViewport(area, expected));
                recorder.ShowDialog();
                image = recorder.Image;
                failure = recorder.Failure;
            }
            catch (Exception ex) { failure = ex.Message; }
            finally
            {
                sampling = false;
                Show();
                Position();
                Activate();
            }
            if (image != null) PreviewLong(image);
            else if (failure != null) MessageBox.Show(this, failure, "HShot · 长图", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        internal void PreviewLong(BitmapSource image)
        {
            tall = true;
            source.Dispose();
            source = Source.Image(image, "滚动长截图");
            board.Edit = new Edit(source);
            double zoom = Math.Min(1, (monitor.Width - 76 * ui) / image.PixelWidth);
            int w = (int)Math.Ceiling(image.PixelWidth * zoom) + (int)Math.Ceiling(23 * ui);
            int h = (int)Math.Min(Math.Ceiling(image.PixelHeight * zoom), Math.Max(100, monitor.Height - 212 * ui));
            int x = monitor.X + (monitor.Width - w) / 2, y = monitor.Y + (int)(49 * ui);
            selection = new Box(x, y, w, h);
            board.SetScale(zoom);
            viewport.Width = w;
            viewport.Height = h;
            viewport.Background = Brushes.White;
            viewport.VerticalScrollBarVisibility = ScrollBarVisibility.Visible;
            viewport.ScrollToTop();
            At(viewport, x, y);
            scroll.Visibility = Visibility.Collapsed;
            SetOutput(image.PixelWidth, 96);
            Choose(null);
        }
    }
}
