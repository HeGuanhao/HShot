using System;
using System.Collections.Generic;
using System.Threading;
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
using Shape = System.Windows.Shapes;

namespace HShot
{
    // One image coordinate is one physical pixel throughout selection, editing and export.
    // A single Viewbox compensates for WPF's DIP conversion, including mixed-DPI desktops.
    internal sealed partial class CaptureOverlay : Window
    {
        private readonly Box desktop, bounds;
        private readonly List<Box> monitors;
        private readonly List<Target> windows;
        private readonly bool snap;
        private readonly Canvas stage;
        private readonly Shape.Path shade = new Shape.Path { Fill = Tint("#84071929"), IsHitTestVisible = false };
        private readonly Shape.Rectangle outline = new Shape.Rectangle { Stroke = Tint("#10C59C"),
            StrokeThickness = 2, IsHitTestVisible = false };
        private readonly Shape.Rectangle[] grips = new Shape.Rectangle[8];
        private readonly Border badge = new Border { Background = Tint("#EE102F3B"), CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 6, 10, 6), IsHitTestVisible = false };
        private readonly TextBlock caption = new TextBlock { Foreground = Brushes.White, FontSize = 13 };
        private readonly Image wallpaper;
        private readonly CanvasView board = new CanvasView();
        private readonly ScrollViewer viewport = new ScrollViewer { Visibility = Visibility.Collapsed,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            CanContentScroll = false, Focusable = false, BorderThickness = new Thickness(0), Padding = new Thickness(0) };
        private readonly DispatcherTimer debounce;
        private readonly TaskCompletionSource<bool> completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private static int inspecting;
        private Source source;
        private bool locked, dragging, moved, tall, outputBusy, dead, sampling;
        private double ui = 1;
        private Pixel pointer, anchor;
        private Box selection, original, monitor;
        private List<Target> choices = new List<Target>();
        private Target front;
        private int index, edge;
        private const int LeftEdge = 1, RightEdge = 2, TopEdge = 4, BottomEdge = 8, MoveEdge = 16;
        private Tool? tool;
        internal string Result { get; private set; }
        internal bool Finished { get; private set; }
        internal Edit Document { get { return board.Edit; } }
        internal Box Selection { get { return selection; } }

        internal CaptureOverlay(BitmapSource screenshot, Box virtualScreen, List<Target> targets,
            List<Box> displays, bool smart, ResourceDictionary styles)
        {
            Result = "已取消截图";
            source = Source.Image(screenshot, "屏幕截图");
            desktop = virtualScreen;
            bounds = new Box(0, 0, desktop.Width, desktop.Height);
            windows = targets;
            monitors = displays;
            monitor = displays[0];
            snap = smart;
            Title = "HShot · 屏幕截图";
            ShowInTaskbar = false;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = 0; Top = 0; Width = 1; Height = 1;
            Topmost = true;
            Background = Brushes.Black;
            FontFamily = new FontFamily("Microsoft YaHei UI");
            FontSize = 14;
            Foreground = Tint("#172E40");
            Resources.MergedDictionaries.Add(styles);
            stage = new Canvas { Width = bounds.Width, Height = bounds.Height, ClipToBounds = true, Background = Brushes.Black };
            var frame = new Grid();
            frame.Children.Add(new Viewbox { Stretch = Stretch.Fill, Child = stage });
            Content = frame;
            wallpaper = new Image { Source = screenshot, Width = bounds.Width, Height = bounds.Height,
                Stretch = Stretch.Fill, IsHitTestVisible = false };
            RenderOptions.SetBitmapScalingMode(wallpaper, BitmapScalingMode.NearestNeighbor);
            stage.Children.Add(wallpaper);
            stage.Children.Add(shade);
            viewport.Content = board;
            stage.Children.Add(viewport);
            stage.Children.Add(outline);
            for (int i = 0; i < grips.Length; i++)
            {
                grips[i] = new Shape.Rectangle { IsHitTestVisible = false, Fill = Brushes.White, RadiusX = 1, RadiusY = 1,
                    Stroke = outline.Stroke, StrokeThickness = 1.5, Visibility = Visibility.Collapsed };
                stage.Children.Add(grips[i]);
            }
            badge.Child = caption;
            stage.Children.Add(badge);
            board.Changed = MarksChanged;
            board.EnterText = AskText;
            BuildBar();
            debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
            debounce.Tick += Probe;
            SourceInitialized += delegate { Position(); };
            Loaded += delegate
            {
                Position();
                Activate();
                var p = System.Windows.Forms.Cursor.Position;
                Hover(new Pixel(p.X - desktop.X, p.Y - desktop.Y));
            };
            Closed += delegate
            {
                dead = true;
                debounce.Stop();
                source.Dispose();
                board.Cancel();
                completed.TrySetResult(true);
            };
            PreviewMouseLeftButtonDown += Down;
            PreviewMouseLeftButtonUp += Up;
            PreviewMouseMove += Motion;
            PreviewMouseRightButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                if (InsideControls() || outputBusy) return;
                e.Handled = true;
                Back();
            };
            PreviewMouseWheel += (s, e) =>
            {
                if (locked || dragging) return;
                Cycle(e.Delta > 0 ? -1 : 1);
                e.Handled = true;
            };
            PreviewKeyDown += Press;
            Closing += (s, e) => { if (sampling || outputBusy) e.Cancel = true; };
        }

        public Task Run() { Show(); return completed.Task; }

        private void Position()
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero) return;
            Native.SetWindowPos(handle, Native.Top, desktop.Left, desktop.Top, desktop.Width, desktop.Height, 0x0010);
        }

        private static SolidColorBrush Tint(string hex)
        {
            var color = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            color.Freeze();
            return color;
        }

        private static void At(FrameworkElement element, double left, double top)
        {
            Canvas.SetLeft(element, Math.Round(left));
            Canvas.SetTop(element, Math.Round(top));
        }

        internal static double Clamp(double x, double min, double max)
        {
            return Math.Max(min, Math.Min(x, max));
        }

        private Pixel PointAt(MouseEventArgs e)
        {
            var p = e.GetPosition(stage);
            return new Pixel((int)Clamp(p.X, 0, bounds.Width - 1), (int)Clamp(p.Y, 0, bounds.Height - 1));
        }

        private Box Display(Pixel p)
        {
            foreach (var d in monitors) if (d.Contains(p)) return d;
            return monitors[0];
        }

        private void Hover(Pixel p)
        {
            if (locked || dragging) return;
            monitor = Display(p);
            pointer = p;
            var main = SmartPick.Front(windows, p, monitor);
            if (front == null || front.Handle != main.Handle || front.Bounds != main.Bounds ||
                choices.Count == 0 || !selection.Contains(p))
            {
                front = main;
                choices = SmartPick.Candidates(front, new Target[0], p, monitor);
                index = 0;
                selection = front.Bounds;
            }
            ui = Math.Min(Native.Scale(main.Handle), Math.Max(.6, (monitor.Width - 16) / 680.0));
            stage.Cursor = Cursors.Cross;
            Redraw();
            debounce.Stop();
            if (snap && main.Handle != IntPtr.Zero) debounce.Start();
        }

        private async void Probe(object sender, EventArgs args)
        {
            debounce.Stop();
            if (dragging || locked || front == null || dead) return;
            var target = front;
            var p = pointer;
            if (Interlocked.CompareExchange(ref inspecting, 1, 0) != 0)
            {
                // The last pointer motion may have happened during a previous probe.
                debounce.Start();
                return;
            }
            try
            {
                var area = desktop;
                var found = await Task.Run(() => SmartPick.Inspect(target, p, area));
                if (dead || dragging || locked || front != target || p != pointer || index > 0) return;
                choices = SmartPick.Candidates(target, found, p, monitor);
                selection = choices[0].Bounds;
                Redraw();
            }
            catch (Exception) { /* Inaccessible provider: keep the instant window fallback. */ }
            finally { Interlocked.Exchange(ref inspecting, 0); }
        }

        private void Cycle(int by)
        {
            if (choices.Count == 0 || locked || dragging) return;
            debounce.Stop();
            index = (index + by + choices.Count) % choices.Count;
            selection = choices[index].Bounds;
            Redraw();
        }

        private static Rect WpfRect(Box box) { return new Rect(box.Left, box.Top, box.Width, box.Height); }

        private void Redraw()
        {
            if (selection.Width < 1 || selection.Height < 1) return;
            var area = WpfRect(selection);
            var mask = new GeometryGroup { FillRule = FillRule.EvenOdd };
            mask.Children.Add(new RectangleGeometry(WpfRect(bounds)));
            mask.Children.Add(new RectangleGeometry(area));
            shade.Data = mask;
            outline.Width = selection.Width + 2;
            outline.Height = selection.Height + 2;
            At(outline, selection.Left - 1, selection.Top - 1);
            int n = 0;
            for (int y = 0; y < 3; y++)
                for (int x = 0; x < 3; x++)
                {
                    if (x == 1 && y == 1) continue;
                    var grip = grips[n++];
                    grip.Visibility = CanAdjust && !dragging ? Visibility.Visible : Visibility.Collapsed;
                    grip.Width = grip.Height = 8 * ui;
                    At(grip, selection.Left + x * selection.Width / 2.0 - 4 * ui, selection.Top + y * selection.Height / 2.0 - 4 * ui);
                }
            string hint = dragging ? "松开确认选区" : locked ? (tall ? "长图  ·  滚动预览" : "") :
                (choices.Count == 0 ? "" : choices[index].Label + "    ") + "单击选取    拖动框选    Tab 切换    Esc 取消";
            Caption(hint);
            if (locked && !dragging) LayoutBar();
        }

        private void Caption(string message)
        {
            int w = tall ? source.Full.Width : selection.Width, h = tall ? source.Full.Height : selection.Height;
            caption.Text = w + " × " + h + " px" + (String.IsNullOrEmpty(message) ? "" : "    " + message);
            badge.LayoutTransform = new ScaleTransform(ui, ui);
            badge.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double height = badge.DesiredSize.Height, width = badge.DesiredSize.Width;
            double left = Clamp(selection.Left, monitor.Left + 6, monitor.Right - width - 6);
            double top = selection.Top - height - 9 * ui;
            if (top < monitor.Top + 4) top = selection.Top + 9 * ui;
            At(badge, left, Clamp(top, monitor.Top + 4, monitor.Bottom - height - 4));
        }

        private bool CanAdjust { get { return locked && !tall && !tool.HasValue && Document != null; } }

        private int EdgeAt(Pixel point)
        {
            if (!CanAdjust) return 0;
            int reach = (int)Math.Ceiling(6 * ui);
            if (!Box.Inflate(selection, reach, reach).Contains(point)) return 0;
            int h = Math.Abs(point.X - selection.Left) < reach ? LeftEdge :
                Math.Abs(point.X - selection.Right) < reach ? RightEdge : 0;
            int v = Math.Abs(point.Y - selection.Top) < reach ? TopEdge :
                Math.Abs(point.Y - selection.Bottom) < reach ? BottomEdge : 0;
            return h + v == 0 ? MoveEdge : h | v;
        }

        private static Cursor EdgeCursor(int side)
        {
            switch (side)
            {
                case LeftEdge: case RightEdge: return Cursors.SizeWE;
                case TopEdge: case BottomEdge: return Cursors.SizeNS;
                case LeftEdge | TopEdge: case RightEdge | BottomEdge: return Cursors.SizeNWSE;
                case LeftEdge | BottomEdge: case RightEdge | TopEdge: return Cursors.SizeNESW;
                case MoveEdge: return Cursors.SizeAll;
                default: return Cursors.Cross;
            }
        }

        private void Down(object sender, MouseButtonEventArgs e)
        {
            if (outputBusy || sampling || dragging || entry.IsMouseOver) return;
            FinishText(true);
            if (InsideControls()) return;
            var p = PointAt(e);
            if (locked && selection.Contains(p) && e.ClickCount == 2 && !tool.HasValue)
            {
                e.Handled = true;
                Save(true);
                return;
            }
            edge = EdgeAt(p);
            if (locked && selection.Contains(p) && edge == 0) return;
            if (locked && edge == 0 && (!CanAdjust || Document.CanUndo)) return;
            if (!locked && (choices.Count == 0 || !selection.Contains(p))) Hover(p);
            original = selection;
            anchor = p;
            moved = false;
            dragging = true;
            debounce.Stop();
            Mouse.Capture(stage);
            e.Handled = true;
        }

        private void MoveTo(Pixel p)
        {
            int dx = p.X - anchor.X, dy = p.Y - anchor.Y;
            if (!moved && Math.Abs(dx) < 3 && Math.Abs(dy) < 3) return;
            moved = true;
            if (edge == 0) selection = ScreenCapture.Span(anchor, p, bounds);
            else if (edge == MoveEdge) selection = new Box(
                (int)Clamp(original.Left + dx, 0, bounds.Width - original.Width),
                (int)Clamp(original.Top + dy, 0, bounds.Height - original.Height), original.Width, original.Height);
            else
            {
                int x0 = original.Left, y0 = original.Top, x1 = original.Right, y1 = original.Bottom;
                if ((edge & LeftEdge) != 0) x0 = (int)Clamp(x0 + dx, 0, x1 - 1);
                if ((edge & TopEdge) != 0) y0 = (int)Clamp(y0 + dy, 0, y1 - 1);
                if ((edge & RightEdge) != 0) x1 = (int)Clamp(x1 + dx, x0 + 1, bounds.Width);
                if ((edge & BottomEdge) != 0) y1 = (int)Clamp(y1 + dy, y0 + 1, bounds.Height);
                selection = Box.FromLTRB(x0, y0, x1, y1);
            }
            monitor = Display(p);
            bar.Visibility = options.Visibility = viewport.Visibility = Visibility.Collapsed;
            Redraw();
        }

        private void Motion(object sender, MouseEventArgs e)
        {
            if (outputBusy || sampling) return;
            var p = PointAt(e);
            if (dragging) MoveTo(p);
            else if (!locked) { if (pointer != p || choices.Count == 0) Hover(p); }
            else if (!tool.HasValue && !tall) stage.Cursor = EdgeCursor(EdgeAt(p));
        }

        private void Up(object sender, MouseButtonEventArgs e)
        {
            if (!dragging) return;
            e.Handled = true;
            MoveTo(PointAt(e));
            dragging = false;
            Mouse.Capture(null);
            Lock(selection);
        }

        internal void Lock(Box box)
        {
            if (box.Width < 1 || box.Height < 1) return;
            debounce.Stop();
            locked = true;
            selection = box;
            if (!monitor.IntersectsWith(selection))
                monitor = Display(new Pixel(box.Left + box.Width / 2, box.Top + box.Height / 2));
            board.Cancel();
            var area = new Int32Rect(box.X, box.Y, box.Width, box.Height);
            bool retainSize = Document != null && (width != Document.Area.Width || density != 96);
            if (Document == null) board.Edit = new Edit(source, area);
            else Document.SetFrame(area);
            board.SetScale(1);
            viewport.Width = box.Width;
            viewport.Height = box.Height;
            At(viewport, box.X, box.Y);
            viewport.Visibility = bar.Visibility = Visibility.Visible;
            if (retainSize) SetOutput(width, density); else SetOutput(box.Width, 96);
            Choose(null);
        }

        private void Back()
        {
            if (entry.Visibility == Visibility.Visible) { FinishText(false); return; }
            if (options.Visibility == Visibility.Visible && showingOutput)
            {
                options.Visibility = Visibility.Collapsed;
                showingOutput = false;
                if (!copy.IsEnabled) SetOutput(width, density);
                Focus();
                return;
            }
            if (dragging)
            {
                dragging = false;
                Mouse.Capture(null);
                if (locked) Lock(original);
                else { front = null; Hover(pointer); }
                return;
            }
            if (board.IsMouseCaptured) { board.Cancel(); return; }
            Close();
        }
    }
}
