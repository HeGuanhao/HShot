using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace HShot
{
    internal static partial class Tests
    {
        // The only native screen read in this opt-in test is confined to the visible,
        // generated fixture. The resulting frames are checked in memory, never saved.
        private sealed class DemoScrollWindow : Forms.Form
        {
            public readonly Bitmap Page;
            public const int Step = 104;
            public volatile int Offset;
            public readonly Forms.TextBox Search;
            protected override bool ShowWithoutActivation { get { return true; } }

            public DemoScrollWindow()
            {
                var screen = Forms.Screen.PrimaryScreen.WorkingArea;
                StartPosition = Forms.FormStartPosition.Manual;
                FormBorderStyle = Forms.FormBorderStyle.None;
                ShowInTaskbar = false;
                TopMost = true;
                AutoScaleMode = Forms.AutoScaleMode.None;
                Bounds = new Rectangle(screen.Left + (screen.Width - 520) / 2, screen.Top + (screen.Height - 450) / 2, 520, 352);
                Text = "HShot 测试样例";
                DoubleBuffered = true;
                Page = new Bitmap(Width, Height + Step * 3);
                using (var g = Graphics.FromImage(Page))
                using (var text = new Font("Microsoft YaHei UI", 12))
                {
                    g.Clear(Color.White);
                    var random = new Random(572);
                    for (int y = 0, i = 0; y < Page.Height; y += 32, i++)
                    {
                        var color = i % 2 == 0 ? Brushes.AliceBlue : Brushes.WhiteSmoke;
                        g.FillRectangle(color, 0, y, Width, 32);
                        g.DrawString("HShot  ·  滚动拼接测试     " + (i + 1).ToString("00"), text, Brushes.DarkSlateGray, 12, y + 4);
                        g.FillRectangle(Brushes.Teal, 292, y + 8, random.Next(10, 195), 14);
                    }
                }
                Search = new Forms.TextBox { Text = "HShot · 智能框选测试", Font = new Font("Microsoft YaHei UI", 14),
                    Bounds = new Rectangle(20, 15, 300, 36) };
                Controls.Add(Search);
            }
            protected override void OnPaint(Forms.PaintEventArgs e) { e.Graphics.DrawImageUnscaled(Page, 0, -Offset); }
            protected override void OnMouseWheel(Forms.MouseEventArgs e)
            {
                if (e.Delta < 0) Offset = Math.Min(Offset + Step, Step * 3);
                Refresh();
            }
            protected override void Dispose(bool disposing)
            {
                if (disposing && Page != null) Page.Dispose();
                base.Dispose(disposing);
            }
        }

        private sealed class OwnedViewport : IScrollViewport
        {
            private readonly DemoScrollWindow sample;
            private readonly IntPtr hwnd;
            private readonly Point point;
            public OwnedViewport(DemoScrollWindow sample, IntPtr hwnd, Point p)
            {
                this.sample = sample; this.hwnd = hwnd; point = p;
            }
            public bool Available { get { return !sample.IsDisposed; } }
            public bool Step() { return DesktopViewport.Wheel(hwnd, point); }
            public Frame Read()
            {
                return (Frame)sample.Invoke(new Func<Frame>(() =>
                {
                    var rect = sample.ClientRectangle;
                    using (var buffer = new Bitmap(rect.Width, rect.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb))
                    {
                        sample.DrawToBitmap(buffer, rect);
                        var bits = buffer.LockBits(rect, System.Drawing.Imaging.ImageLockMode.ReadOnly, buffer.PixelFormat);
                        try
                        {
                            var data = new int[rect.Width * rect.Height];
                            System.Runtime.InteropServices.Marshal.Copy(bits.Scan0, data, 0, data.Length);
                            return new Frame(rect.Width, rect.Height, data);
                        }
                        finally { buffer.UnlockBits(bits); }
                    }
                }));
            }
        }

        private static async Task ScrollWindowTest()
        {
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            var shown = new TaskCompletionSource<DemoScrollWindow>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                using (var window = new DemoScrollWindow())
                {
                    window.Shown += delegate { shown.SetResult(window); };
                    Forms.Application.Run(window);
                }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            var sample = await shown.Task;
            try
            {
                await Task.Delay(320);
                var region = (Rectangle)sample.Invoke(new Func<Rectangle>(() => sample.RectangleToScreen(sample.ClientRectangle)));
                var expected = (IntPtr)sample.Invoke(new Func<IntPtr>(() => sample.Handle));
                var center = new Point(region.X + region.Width / 2, region.Y + region.Height / 2);
                var probe = new Point(44, 28);
                var parent = new Target(expected, new Rectangle(Point.Empty, region.Size), "窗口");
                var children = await Task.Run(() => SmartPick.Inspect(parent, probe, region));
                var choices = SmartPick.Candidates(parent, children, probe, parent.Bounds);
                Check(choices.Count >= 2 && choices[0].Bounds.Width == 300, "find an actual native edit control");
                sample.Invoke(new Action(() => { sample.Search.Hide(); sample.Refresh(); }));
                await Task.Delay(160);
                bool visible = new[] { region.Location, new Point(region.Right - 1, region.Top),
                    new Point(region.Left, region.Bottom - 1), new Point(region.Right - 1, region.Bottom - 1), center }
                    .All(p => Native.Root(p) == expected);
                Native.DwmFlush();
                var editor = new Editor();
                IScrollViewport input;
                if (visible)
                {
                    input = new DesktopViewport(region, expected);
                    Console.WriteLine("Input: screen pixels from generated window");
                }
                else
                {
                    bool refused = false;
                    try { new DesktopViewport(region, expected); }
                    catch (InvalidOperationException) { refused = true; }
                    Check(refused, "a different top-level window blocks screen sampling");
                    input = new OwnedViewport(sample, expected, center);
                    Console.WriteLine("Input: fixture DrawToBitmap, screen sampling skipped");
                }
                var recorder = new ScrollRecorder(region, editor.Window.Resources, input);
                var panel = (StackPanel)((Border)recorder.Content).Child;
                var row = (StackPanel)panel.Children[0];
                var height = (TextBlock)row.Children[0];
                var message = (TextBlock)panel.Children[1];
                var watch = Stopwatch.StartNew();
                var check = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
                string failure = null;
                check.Tick += delegate
                {
                    if (watch.ElapsedMilliseconds > 9500 || !input.Available)
                    {
                        failure = height.Text + " " + message.Text + " offset " + sample.Offset;
                        check.Stop(); recorder.Close();
                    }
                    else if (sample.Offset == DemoScrollWindow.Step * 3 && ((Button)row.Children[4]).IsEnabled)
                    {
                        check.Stop();
                        Press((Button)row.Children[4]);
                    }
                };
                recorder.ContentRendered += delegate { Press((Button)row.Children[1]); check.Start(); };
                recorder.ShowDialog();
                check.Stop();
                if (failure != null) throw new InvalidOperationException(failure);
                Check(recorder.Image != null && recorder.Image.PixelHeight == region.Height + DemoScrollWindow.Step * 3,
                    "automatic WM_MOUSEWHEEL scrolling and final-frame handling");
                var pixels = Colors(recorder.Image);
                int mismatches = 0;
                for (int y = 0; y < recorder.Image.PixelHeight; y += 5)
                    for (int x = 0; x < recorder.Image.PixelWidth; x += 7)
                        if ((pixels[y * region.Width + x] & 0xffffff) != (sample.Page.GetPixel(x, y).ToArgb() & 0xffffff)) mismatches++;
                Check(mismatches == 0, "native scroll image matches every sampled fixture pixel: " + mismatches);
                editor.Window.Close();
            }
            finally
            {
                sample.BeginInvoke(new Action(sample.Close));
                thread.Join(3000);
                GC.KeepAlive(app);
            }
        }
    }
}
