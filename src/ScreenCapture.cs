using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Windows.Media.Imaging;
using System.Windows.Automation;
using System.Diagnostics;
using Wpf = System.Windows;

namespace HShot
{
    internal sealed class Target
    {
        public readonly IntPtr Handle;
        public readonly Rectangle Bounds;
        public readonly string Label;

        public Target(IntPtr hwnd, Rectangle bounds, string label)
        {
            Handle = hwnd;
            Bounds = bounds;
            Label = label;
        }
    }

    internal static class Native
    {
        public const int Message = 0x0312, HotKeyId = 0x4853;
        public static readonly IntPtr Top = new IntPtr(-1);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);
        [DllImport("user32.dll")]
        public static extern bool UnregisterHotKey(IntPtr hwnd, int id);

        [StructLayout(LayoutKind.Sequential)]
        private struct Box { public int Left, Top, Right, Bottom; }

        private delegate bool WalkWindow(IntPtr hwnd, IntPtr state);
        [DllImport("user32.dll")] private static extern bool EnumWindows(WalkWindow visit, IntPtr state);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Box box);
        [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr hwnd, ref Point pt);
        [DllImport("user32.dll")] private static extern IntPtr ChildWindowFromPointEx(IntPtr hwnd, Point pt, uint skip);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(Point position);
        [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
        [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out Box box, int bytes);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int bytes);
        [DllImport("dwmapi.dll")] public static extern int DwmFlush();

        public static List<Target> WindowsUnder(Rectangle desktop)
        {
            var result = new List<Target>();
            var shell = GetShellWindow();
            EnumWindows((hwnd, unused) =>
            {
                if (hwnd == shell || !IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
                int cloaked;
                if (DwmGetWindowAttribute(hwnd, 14, out cloaked, 4) == 0 && cloaked != 0) return true;
                Box box;
                if (DwmGetWindowAttribute(hwnd, 9, out box, 16) != 0 && !GetWindowRect(hwnd, out box)) return true;
                var r = Rectangle.Intersect(Rectangle.FromLTRB(box.Left, box.Top, box.Right, box.Bottom), desktop);
                if (r.Width >= 32 && r.Height >= 24)
                {
                    r.Offset(-desktop.X, -desktop.Y);
                    result.Add(new Target(hwnd, r, "窗口"));
                }
                return true;
            }, IntPtr.Zero);
            return result;
        }

        public static double Scale(IntPtr handle)
        {
            if (handle == IntPtr.Zero) return 1;
            try { return Math.Max(1, GetDpiForWindow(handle) / 96.0); }
            catch (EntryPointNotFoundException) { return 1; }
        }

        public static IntPtr Root(Point p) { return GetAncestor(WindowFromPoint(p), 2); }

        internal static void Children(IntPtr hwnd, Point screen, Rectangle desktop, List<Target> parts)
        {
            for (int i = 0; i < 12; i++)
            {
                var client = screen;
                if (!ScreenToClient(hwnd, ref client)) return;
                var child = ChildWindowFromPointEx(hwnd, client, 7);
                if (child == hwnd || child == IntPtr.Zero) return;
                Box box;
                if (!GetWindowRect(child, out box)) return;
                var rect = Rectangle.FromLTRB(box.Left, box.Top, box.Right, box.Bottom);
                rect.Offset(-desktop.X, -desktop.Y);
                parts.Add(new Target(child, rect, "子窗口"));
                hwnd = child;
            }
        }
    }

    internal static class SmartPick
    {
        public static Target Front(List<Target> windows, Point p, Rectangle monitor)
        {
            foreach (var win in windows) if (win.Bounds.Contains(p)) return win;
            return new Target(IntPtr.Zero, monitor, "屏幕");
        }

        private static string Role(ControlType type)
        {
            if (type == ControlType.Document) return "文档";
            if (type == ControlType.Pane) return "面板";
            if (type == ControlType.ToolBar || type == ControlType.MenuBar || type == ControlType.Tab)
                return "工具栏";
            if (type == ControlType.DataGrid || type == ControlType.Table) return "表格";
            if (type == ControlType.List || type == ControlType.Tree) return "列表";
            if (type == ControlType.Edit || type == ControlType.ComboBox) return "输入框";
            if (type == ControlType.Image) return "图片";
            if (type == ControlType.Group || type == ControlType.Custom) return "区域";
            return null;
        }

        // Call on a worker thread. Walk the original HWND, not the overlay covering it.
        // We only need control type and geometry, never text or other control values.
        internal static List<Target> Inspect(Target front, Point point, Rectangle desktop)
        {
            var parts = new List<Target>();
            if (front.Handle == IntPtr.Zero) return parts;
            var physical = new Point(point.X + desktop.X, point.Y + desktop.Y);
            try
            {
                Native.Children(front.Handle, physical, desktop, parts);
                var current = AutomationElement.FromHandle(front.Handle);
                var walk = TreeWalker.ControlViewWalker;
                var watch = Stopwatch.StartNew();
                for (int depth = 0; current != null && depth < 15 && watch.ElapsedMilliseconds < 320; depth++)
                {
                    var child = walk.GetFirstChild(current);
                    current = null;
                    for (int i = 0; child != null && i < 128 && watch.ElapsedMilliseconds < 320; i++)
                    {
                        var box = child.Current.BoundingRectangle;
                        if (!box.IsEmpty && box.Contains(physical.X, physical.Y))
                        {
                            var role = Role(child.Current.ControlType);
                            if (role != null)
                            {
                                var bounds = Rectangle.FromLTRB((int)Math.Floor(box.Left), (int)Math.Floor(box.Top),
                                    (int)Math.Ceiling(box.Right), (int)Math.Ceiling(box.Bottom));
                                bounds.Offset(-desktop.X, -desktop.Y);
                                parts.Add(new Target(front.Handle, bounds, role));
                            }
                            current = child;
                            break;
                        }
                        child = walk.GetNextSibling(child);
                    }
                }
            }
            // A provider can disappear, be inaccessible, or not support UI Automation.
            catch (ElementNotAvailableException) { }
            catch (InvalidOperationException) { }
            catch (ArgumentException) { }
            catch (COMException) { }
            catch (UnauthorizedAccessException) { }
            return parts;
        }

        private static bool Same(Rectangle a, Rectangle b)
        {
            return Math.Abs(a.Left - b.Left) <= 3 && Math.Abs(a.Top - b.Top) <= 3 &&
                Math.Abs(a.Right - b.Right) <= 3 && Math.Abs(a.Bottom - b.Bottom) <= 3;
        }

        internal static List<Target> Candidates(Target front, IEnumerable<Target> parts, Point p, Rectangle monitor)
        {
            var result = new List<Target>();
            foreach (var part in parts)
            {
                var r = Rectangle.Intersect(front.Bounds, part.Bounds);
                if (!r.Contains(p) || r.Width < 72 || r.Height < 22 || Same(r, front.Bounds)) continue;
                bool bar = part.Label == "工具栏" || part.Label == "输入框";
                if (!bar && (r.Height < 54 || (long)r.Width * r.Height < 15000)) continue;
                if (bar && r.Width < 116) continue;
                int prior = result.FindIndex(t => Same(t.Bounds, r));
                if (prior >= 0)
                {
                    if (result[prior].Label == "子窗口") result[prior] = new Target(part.Handle, r, part.Label);
                    continue;
                }
                result.Add(new Target(part.Handle, r, part.Label));
            }
            result.Sort((a, b) => ((long)a.Bounds.Width * a.Bounds.Height).CompareTo((long)b.Bounds.Width * b.Bounds.Height));
            result.Add(front);
            if (monitor.Contains(p) && !Same(monitor, front.Bounds))
                result.Add(new Target(IntPtr.Zero, monitor, "屏幕"));
            return result;
        }
    }

    internal sealed class Frame
    {
        public readonly int Width, Height;
        public readonly int[] Pixels;
        public Frame(int w, int h, int[] pixels)
        {
            Sizing.CheckImage(w, h);
            if (pixels == null || pixels.Length != w * h) throw new ArgumentException("图像数据不完整。");
            Width = w; Height = h; Pixels = pixels;
        }
        public BitmapSource Bitmap()
        {
            var image = BitmapSource.Create(Width, Height, 96, 96, Wpf.Media.PixelFormats.Bgr32, null, Pixels, Width * 4);
            image.Freeze();
            return image;
        }
    }

    internal static class ScreenCapture
    {
        public static Frame Grab(Rectangle desktop)
        {
            Sizing.CheckImage(desktop.Width, desktop.Height);
            using (var screen = new Bitmap(desktop.Width, desktop.Height, PixelFormat.Format32bppRgb))
            {
                using (var g = Graphics.FromImage(screen))
                    g.CopyFromScreen(desktop.Location, Point.Empty, desktop.Size, CopyPixelOperation.SourceCopy);
                var data = screen.LockBits(new Rectangle(Point.Empty, desktop.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                try
                {
                    int[] pixels = new int[desktop.Width * desktop.Height];
                    Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
                    return new Frame(desktop.Width, desktop.Height, pixels);
                }
                finally { screen.UnlockBits(data); }
            }
        }

        public static CaptureOverlay Start(bool snap, Wpf.ResourceDictionary resources)
        {
            var desktop = SystemInformation.VirtualScreen;
            Native.DwmFlush();
            var targets = Native.WindowsUnder(desktop);
            var frozen = Grab(desktop).Bitmap();
            var monitors = new List<Rectangle>();
            foreach (var display in Screen.AllScreens)
            {
                var screen = display.Bounds;
                screen.Offset(-desktop.X, -desktop.Y);
                monitors.Add(screen);
            }
            return new CaptureOverlay(frozen, desktop, targets, monitors, snap, resources);
        }

        internal static Rectangle Span(Point a, Point b, Rectangle bounds)
        {
            var area = Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y),
                Math.Max(a.X, b.X) + 1, Math.Max(a.Y, b.Y) + 1);
            return Rectangle.Intersect(bounds, area);
        }
    }
}
