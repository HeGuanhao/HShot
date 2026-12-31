using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Windows.Media.Imaging;

namespace HShot
{
    internal static class Native
    {
        public const int Message = 0x0312, HotKeyId = 0x4853;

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
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out Box box, int bytes);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int bytes);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr handle);

        public static List<Rectangle> WindowsUnder(Rectangle desktop)
        {
            var result = new List<Rectangle>();
            var desktopHandle = GetShellWindow();
            EnumWindows((hwnd, unused) =>
            {
                if (hwnd == desktopHandle || !IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
                int cloaked;
                if (DwmGetWindowAttribute(hwnd, 14, out cloaked, 4) == 0 && cloaked != 0) return true;
                Box box;
                if (DwmGetWindowAttribute(hwnd, 9, out box, 16) != 0 && !GetWindowRect(hwnd, out box)) return true;
                var r = Rectangle.Intersect(Rectangle.FromLTRB(box.Left, box.Top, box.Right, box.Bottom), desktop);
                if (r.Width >= 32 && r.Height >= 24)
                {
                    r.Offset(-desktop.X, -desktop.Y);
                    result.Add(r);
                }
                return true;
            }, IntPtr.Zero);
            return result;
        }
    }

    // Use physical coordinates on a single frozen virtual desktop, including negative origins.
    internal sealed class ScreenCapture : Form
    {
        private readonly Bitmap shot;
        private readonly List<Rectangle> candidates;
        private readonly Rectangle desktop;
        private Point anchor;
        private Rectangle selection;
        private bool tracking, dragged;
        private readonly Font label = new Font("Microsoft YaHei UI", 11, FontStyle.Regular);

        private ScreenCapture(Bitmap image, List<Rectangle> windows, Rectangle bounds)
        {
            shot = image;
            candidates = windows;
            desktop = bounds;
            StartPosition = FormStartPosition.Manual;
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            Bounds = desktop;
            DoubleBuffered = true;
            ShowInTaskbar = false;
            TopMost = true;
            Cursor = Cursors.Cross;
            KeyPreview = true;
        }

        public static BitmapSource SelectArea()
        {
            var desktop = SystemInformation.VirtualScreen;
            Sizing.CheckImage(desktop.Width, desktop.Height);
            var windows = Native.WindowsUnder(desktop);
            using (var screen = new Bitmap(desktop.Width, desktop.Height, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(screen))
                    g.CopyFromScreen(desktop.Location, Point.Empty, desktop.Size, CopyPixelOperation.SourceCopy);
                using (var overlay = new ScreenCapture(screen, windows, desktop))
                {
                    if (overlay.ShowDialog() != DialogResult.OK) return null;
                    using (var piece = screen.Clone(overlay.selection, PixelFormat.Format24bppRgb))
                    {
                        var handle = piece.GetHbitmap();
                        try
                        {
                            var image = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(handle,
                                IntPtr.Zero, System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                            image.Freeze();
                            return image;
                        }
                        finally { Native.DeleteObject(handle); }
                    }
                }
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Bounds = desktop;
            Activate();
            Hover(PointToClient(Cursor.Position));
        }

        internal static Rectangle Pick(List<Rectangle> windows, Point p, Rectangle fallback)
        {
            foreach (var candidate in windows)
                if (candidate.Contains(p)) return candidate;
            return fallback;
        }

        internal static Rectangle Span(Point a, Point b, Rectangle bounds)
        {
            // Both endpoints are actual pixels.
            var area = Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y),
                Math.Max(a.X, b.X) + 1, Math.Max(a.Y, b.Y) + 1);
            return Rectangle.Intersect(bounds, area);
        }

        private void Hover(Point p)
        {
            var monitor = Screen.FromPoint(PointToScreen(p)).Bounds;
            monitor.Offset(-desktop.X, -desktop.Y);
            var box = Pick(candidates, p, Rectangle.Intersect(monitor, ClientRectangle));
            if (selection != box) { selection = box; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right) { DialogResult = DialogResult.Cancel; return; }
            if (e.Button != MouseButtons.Left) return;
            Hover(e.Location);
            anchor = e.Location;
            tracking = Capture = true;
            dragged = false;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!tracking) { Hover(e.Location); return; }
            if (Math.Abs(e.X - anchor.X) >= 3 || Math.Abs(e.Y - anchor.Y) >= 3) dragged = true;
            if (dragged)
            {
                selection = Span(anchor, e.Location, ClientRectangle);
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || !tracking) return;
            OnMouseMove(e);
            tracking = Capture = false;
            if (selection.Width > 0 && selection.Height > 0) DialogResult = DialogResult.OK;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) DialogResult = DialogResult.Cancel;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.DrawImageUnscaled(shot, 0, 0);
            using (var shade = new SolidBrush(Color.FromArgb(104, 5, 20, 33)))
            {
                g.ExcludeClip(selection);
                g.FillRectangle(shade, ClientRectangle);
                g.ResetClip();
            }
            using (var pen = new Pen(Color.FromArgb(17, 202, 155), 2))
                g.DrawRectangle(pen, selection.X + 1, selection.Y + 1, Math.Max(0, selection.Width - 2), Math.Max(0, selection.Height - 2));
            var text = selection.Width + " × " + selection.Height + " px    " +
                (dragged ? "松开鼠标完成" : "单击选窗口    拖动框选") + "    Esc 取消";
            var size = TextRenderer.MeasureText(text, label);
            var screen = Screen.FromPoint(Cursor.Position).Bounds;
            screen.Offset(-desktop.X, -desktop.Y);
            int left = Math.Max(screen.Left + 5, Math.Min(selection.Left, screen.Right - size.Width - 26));
            int top = Math.Max(screen.Top + 5, Math.Min(selection.Top - size.Height - 18, screen.Bottom - size.Height - 18));
            using (var badge = new SolidBrush(Color.FromArgb(15, 48, 58)))
                g.FillRectangle(badge, left, top, size.Width + 20, size.Height + 12);
            TextRenderer.DrawText(g, text, label, new Point(left + 10, top + 6), Color.White);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) label.Dispose();
            base.Dispose(disposing);
        }
    }
}
