using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Box = System.Drawing.Rectangle;

namespace HShot
{
    // These helpers belong only to the test assembly.
    internal sealed partial class Editor
    {
        internal void StartTestDesktop()
        {
            settings = new Preferences { Hotkey = Chord.None, Updates = false, MinimizeToTray = true };
            warned = true;
            Window.WindowStartupLocation = WindowStartupLocation.Manual;
            Window.Left = -24000; Window.Top = -22000;
            Window.ShowInTaskbar = false; Window.ShowActivated = false;
            StartDesktop();
        }
        internal bool TrayReady
        {
            get { return tray != null && tray.Visible && tray.Icon != null && tray.ContextMenuStrip.Items.Count >= 8; }
        }
        internal void TestExit() { ExitDesktop(); }
        internal void TestSettings() { ShowSettings(); }
    }

    internal static partial class Tests
    {
        static int ReplaceSelfTest()
        {
            string self = Assembly.GetExecutingAssembly().Location;
            if (Path.GetFileName(self) != "upgrade-test.exe" ||
                !Path.GetFileName(Path.GetDirectoryName(self)).StartsWith("test-upgrade-", StringComparison.Ordinal)) return 2;
            var bytes = File.ReadAllBytes(WorkPath("HShot.exe"));
            string digest;
            using (var sha = SHA256.Create()) digest = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
            var release = new Release { Version = Updates.Current, Size = bytes.Length, Package = bytes, Digest = digest };
            try
            {
                Updates.Apply(release, self, new Version(0, 1, 0));
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }

        static void RunningUpdateTest()
        {
            string folder = WorkPath("test-upgrade-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string probe = Path.Combine(folder, "upgrade-test.exe");
            string package = Path.Combine(folder, "HShot.exe");
            File.Copy(Assembly.GetExecutingAssembly().Location, probe);
            File.Copy(WorkPath("HShot.exe"), package);
            using (var process = Process.Start(new ProcessStartInfo(probe, "--replace-self-test")
                { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder }))
            {
                Check(process.WaitForExit(15000) && process.ExitCode == 0, "replace running test process on Windows");
            }
            Check(File.ReadAllBytes(probe).SequenceEqual(File.ReadAllBytes(package)) &&
                File.ReadAllBytes(probe + ".previous").SequenceEqual(File.ReadAllBytes(Assembly.GetExecutingAssembly().Location)),
                "running update keeps previous binary intact");
            File.Delete(package); File.Delete(probe); File.Delete(probe + ".previous"); Directory.Delete(folder);
        }

        static async Task PublishedTest()
        {
            // Opt in only. Use the production network and SHA-256 validation path.
            // This loads bytes into memory for comparison, without running or installing them.
            var service = new Updates();
            var remote = await service.Download(new Version(0, 0, 0));
            Check(remote != null && remote.Version == Updates.Current, "latest official release is v" + Updates.Current);
            Check(remote.Package.SequenceEqual(File.ReadAllBytes(WorkPath("HShot.exe"))),
                "public package exactly matches this release build");
            service.Cancel();
            Check(await service.Download() == null, "current version declines its own public release");
        }

        static async Task NativeTests()
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var editor = new Editor();
            editor.StartTestDesktop();
            Check(editor.TrayReady && !editor.Window.IsVisible, "notify icon and menu active without showing main UI");
            editor.Window.Show();
            await Task.Delay(150);
            editor.Window.Close();
            Check(editor.TrayReady && !editor.Window.IsVisible, "close to tray");
            editor.Window.Show();
            await Task.Delay(100);
            bool inspected = false;
            var checkDialog = editor.Window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                if (editor.Window.OwnedWindows.Count == 0) return;
                var prompt = editor.Window.OwnedWindows[0];
                var root = (StackPanel)prompt.Content;
                root.Background = Brushes.White;
                Snapshot(prompt, (int)Math.Ceiling(root.ActualWidth + root.Margin.Left + root.Margin.Right),
                    (int)Math.Ceiling(root.ActualHeight + root.Margin.Top + root.Margin.Bottom), "settings");
                inspected = root.ActualHeight > 350 && root.ActualWidth >= 350;
                prompt.Close();
            }));
            editor.TestSettings();
            await checkDialog;
            Check(inspected, "desktop settings renders and cancels without writing preferences");
            var screen = new Box(-17060, -8200, 1100, 799);
            var display = new Box(0, 0, screen.Width, screen.Height);
            var preview = Pattern(screen.Width, screen.Height);
            if (File.Exists(WorkPath("web-sample.png")))
                using (var fixture = await Source.OpenAsync(WorkPath("web-sample.png"))) preview = fixture.Preview;
            var overlay = new CaptureOverlay(preview, screen, new List<Target>(), new List<Box> { display }, false,
                editor.Window.Resources) { ShowActivated = false, Topmost = false };
            var pending = overlay.Run();
            await Task.Delay(160);
            var transform = PresentationSource.FromVisual(overlay).CompositionTarget.TransformToDevice;
            Check(Math.Abs(overlay.ActualWidth * transform.M11 - screen.Width) < 2 &&
                Math.Abs(overlay.ActualHeight * transform.M22 - screen.Height) < 2, "physical native surface size at negative origin");
            overlay.Lock(new Box(100, 150, 900, 300));
            overlay.Document.Add(Drag(Tool.Box, 116, 218, 249, 312));
            overlay.Document.Add(Drag(Tool.Arrow, 419, 199, 254, 244));
            var item = Drag(Tool.Text, 432, 180, 0, 0);
            item.Text = "关注响应时间"; item.Size = 24; overlay.Document.Add(item);
            overlay.Choose(Tool.Arrow);
            Snapshot(overlay, screen.Width, screen.Height, "desktop-inline");
            overlay.ToggleOutput();
            overlay.SetOutput(1772, 300);
            Snapshot(overlay, screen.Width, screen.Height, "desktop-sizing");
            overlay.Close();
            await pending;
            Check(editor.TrayReady && !overlay.IsVisible, "finishing a capture leaves the desktop instance running");
            editor.TestExit();
            Check(!editor.TrayReady, "explicit exit disposes tray icon");
            GC.KeepAlive(app);
        }
    }
}
