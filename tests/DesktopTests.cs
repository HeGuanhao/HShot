using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Box = System.Drawing.Rectangle;
using Pixel = System.Drawing.Point;

namespace HShot
{
    internal static partial class Tests
    {
        static string WorkPath(string name) { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name); }

        static Frame Slice(int[] body, int w, int h, int offset, int top, int bottom)
        {
            var data = new int[w * h];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int value = y < top ? x * 11 + y * 1325 :
                        y >= h - bottom ? 0x4b5567 + (h - y) * x : body[(y - top + offset) * w + x];
                    data[y * w + x] = value & 0xffffff;
                }
            }
            return new Frame(w, h, data);
        }

        static void ScrollTests()
        {
            var area = new Box(-1540, 99, 922, 730);
            Check(ScrollRecorder.GuideLines(area).All(b => !b.IntersectsWith(area)), "live scroll border never intersects sampled region");
            int w = 360, h = 420;
            var random = new Random(30);
            var page = new int[w * 2000];
            for (int i = 0; i < page.Length; i++)
                page[i] = random.Next(0xffffff);
            foreach (int header in new[] { 0, 57 })
            {
                int footer = header / 2;
                var first = Slice(page, w, h, 0, header, footer);
                var scroll = new ScrollStitch(first);
                Check(scroll.TryAdd(first) == Join.Still, "unchanged scroll is a no-op");
                int position = 0;
                foreach (int delta in new[] { 155, 97, 231, 25, 3, 119, 1 })
                {
                    position += delta;
                    var next = Slice(page, w, h, position, header, footer);
                    Check(scroll.TryAdd(next) == Join.Added && scroll.Height == h + position, "scroll by " + delta + " px, header " + header);
                }
                var result = scroll.Finish();
                Check(result.Pixels.SequenceEqual(Slice(page, w, h + position, 0, header, footer).Pixels),
                    "scroll stitched pixel-for-pixel, fixed header and footer exactly once");
                scroll.Undo();
                Check(!scroll.CanUndo && scroll.Finish().Pixels.SequenceEqual(Slice(page, w, h + position - 1, 0, header, footer).Pixels),
                    "undo last scroll restores every pixel");
                Check(scroll.TryAdd(first) == Join.Uncertain && scroll.Height == h + position - 1, "reject unrelated frame");
                Check(scroll.TryAdd(Slice(page, w, h, position - 92, header, footer)) == Join.Uncertain,
                    "reject upward motion");
            }
            var flat = new Frame(w, h, new int[w * h]);
            Check(new ScrollStitch(flat).TryAdd(flat) == Join.Still, "blank frames are never repeated");
            for (int i = w * 25; i < page.Length; i++) page[i] = page[i % (w * 25)];
            var rows = new ScrollStitch(Slice(page, w, h, 0, 0, 0));
            Check(rows.TryAdd(Slice(page, w, h, 112, 0, 0)) == Join.Uncertain, "reject a non-unique repeating row offset");
            // Exercise sparse glyphs on a mostly white page.
            for (int y = 0; y < 2000; y++)
                for (int x = 0; x < w; x++)
                    page[y * w + x] = y % 30 >= 16 || x < 30 || x > 265 || random.Next(100) > 24 ? 0xffffff : 0x2a434a;
            var sparse = new ScrollStitch(Slice(page, w, h, 0, 53, 32));
            Check(sparse.TryAdd(Slice(page, w, h, 131, 53, 32)) == Join.Added && sparse.Height == h + 131, "sparse document scroll");
        }

        static void PreferenceTests()
        {
            var path = WorkPath("preferences-test.ini");
            var key = new Chord(ModifierKeys.Control | ModifierKeys.Shift, Key.D8);
            var config = new Preferences { Hotkey = key, Updates = false, Snap = false, MinimizeToTray = true };
            config.Save(path);
            var read = Preferences.Load(path);
            Check(read.Hotkey.Equals(key) && read.Hotkey.ToString() == "Ctrl + Shift + 8" && !read.Updates &&
                !read.Snap && read.MinimizeToTray, "hotkey and desktop settings round trip");
            config.Hotkey = Chord.None;
            config.Save(path);
            Check(!Preferences.Load(path).Hotkey.Enabled, "can turn hotkey off");
            File.WriteAllText(path, "hotkey=5,F12\nupdates=0\n");
            Check(Preferences.Load(path).Hotkey.Equals(Chord.Default) && !Preferences.Load(path).Updates, "malformed key fallback");
            Reject(() => new Chord(ModifierKeys.Alt, Key.F12), "reserved F12");
            Reject(() => new Chord(ModifierKeys.None, Key.S), "avoid plain keys");
            Reject(() => new Chord(ModifierKeys.Control, Key.C), "avoid common clipboard key");
            var one = new Window(); var two = new Window();
            try
            {
                using (var primary = new Shortcut(new WindowInteropHelper(one).EnsureHandle()))
                using (var other = new Shortcut(new WindowInteropHelper(two).EnsureHandle()))
                {
                    Chord keep = primary.Suggest();
                    Check(keep.Enabled && primary.Change(keep, null), "register an available global hotkey");
                    Chord taken = other.Suggest();
                    Check(taken.Enabled && other.Change(taken, null), "second HWND owns a separate hotkey");
                    bool saved = false;
                    Check(!primary.Change(taken, () => saved = true) && !saved && primary.Current.Equals(keep),
                        "conflict retains old registration and does not save");
                    Check(!other.Change(keep, null), "old chord still reserved after conflict");
                    other.Dispose();
                    bool failed = false;
                    try { primary.Change(taken, () => { throw new IOException("disk"); }); }
                    catch (IOException) { failed = true; }
                    Check(failed && primary.Current.Equals(keep) && other.Change(taken, null), "persistence failure rolls back a new key");
                    other.Dispose();
                    Check(primary.Change(taken, null) && other.Change(keep, null), "successful change releases prior key");
                }
            }
            finally { one.Close(); two.Close(); }
        }

        static void UpdateTests()
        {
            string webRoot = WorkPath("bundle-fixture");
            string marker = Path.Combine(webRoot, "web-version.txt");
            if (File.Exists(marker)) File.Delete(marker);
            Check(!Editor.RefreshWebBundle(webRoot), "do not create a web extension directory before opt-in");
            var web = Editor.ExtractWeb(webRoot);
            using (var embedded = typeof(App).Assembly.GetManifestResourceStream("HShot.Web.zip"))
            using (var saved = new MemoryStream())
            {
                embedded.CopyTo(saved);
                Check(saved.ToArray().SequenceEqual(File.ReadAllBytes(WorkPath("HShot-Web.zip"))),
                    "embedded browser package matches the standalone ZIP");
            }
            Check(File.ReadAllText(Path.Combine(web, "manifest.json")).Contains(Updates.Current.ToString()) &&
                File.Exists(Path.Combine(web, "view.js")) && !Editor.RefreshWebBundle(webRoot), "desktop embeds a matching web extension");
            File.WriteAllText(marker, "0.1.0");
            Check(Editor.RefreshWebBundle(webRoot) && !Editor.RefreshWebBundle(webRoot), "refresh the managed extension on an upgrade only");
            var file = WorkPath("HShot.exe");
            var bytes = File.ReadAllBytes(file);
            string digest;
            using (var sha = SHA256.Create()) digest = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
            string json = "{\"tag_name\":\"v" + Updates.Current + "\",\"draft\":false,\"prerelease\":false,\"assets\":[{" +
                "\"name\":\"HShot.exe\",\"state\":\"uploaded\",\"size\":" + bytes.Length + ",\"digest\":\"sha256:" + digest +
                "\",\"browser_download_url\":\"" + Updates.Releases + "/download/v" + Updates.Current + "/HShot.exe\"}]}";
            var prior = new Version(0, 1, 0);
            var release = Updates.Parse(json, prior);
            Check(release != null && release.Version == Updates.Current, "accept newer stable GitHub release");
            Check(Updates.Parse(json, Updates.Current) == null && Updates.Parse(json, new Version(1, 0, 1)) == null, "no reinstallation or downgrade");
            Check(Updates.Parse(json.Replace("false", "true"), prior) == null, "ignore drafts and prereleases");
            Check(Updates.Allowed(new Uri(release.Url)) && !Updates.Allowed(new Uri("http://github.com/")) &&
                !Updates.Allowed(new Uri("https://github.com.invalid/")), "HTTPS update hosts only");
            bool bad = false;
            try { Updates.Parse(json.Replace("HeGuanhao", "unrelated"), prior); }
            catch (InvalidDataException) { bad = true; }
            Check(bad, "reject a mismatched repository");
            var target = WorkPath("update-fixture.exe");
            File.Copy(file, target, true);
            var original = File.ReadAllBytes(target);
            bad = false;
            release.Package = (byte[])bytes.Clone();
            release.Package[bytes.Length / 2] ^= 1;
            try { Updates.Apply(release, target, prior); }
            catch (InvalidDataException) { bad = true; }
            Check(bad && File.ReadAllBytes(target).SequenceEqual(original), "tampered package leaves original intact");
            Check(Updates.Matches(file, Updates.Current), "x64 update assembly identity");
            release.Package = bytes;
            Updates.Apply(release, target, prior);
            Check(File.ReadAllBytes(target).SequenceEqual(bytes) && File.ReadAllBytes(target + ".previous").SequenceEqual(original),
                "stage, validate, replace and preserve rollback executable");
        }

        static async Task OverlayTests()
        {
            var screen = new Box(0, 0, 1152, 732);
            var full = new Target(new IntPtr(31), new Box(0, 0, 1152, 700), "窗口");
            var list = new List<Target> { full };
            var panel = new Target(IntPtr.Zero, new Box(100, 60, 850, 420), "文档");
            var nested = new Target(IntPtr.Zero, new Box(120, 90, 680, 42), "工具栏");
            var choices = SmartPick.Candidates(full, new[] { panel, nested, panel, new Target(IntPtr.Zero, new Box(180, 90, 21, 21), "噪声") },
                new Pixel(190, 93), screen);
            Check(choices.Count == 4 && choices[0].Bounds == nested.Bounds &&
                choices[1].Bounds == panel.Bounds && choices[2].Bounds == full.Bounds &&
                choices[3].Bounds == screen, "smart pick hierarchy, deduplication, small control filtering");
            var below = CaptureOverlay.BarPoint(panel.Bounds, screen, new Size(588, 46), 10);
            var above = CaptureOverlay.BarPoint(new Box(10, 470, 400, 246), screen, new Size(588, 46), 10);
            var inside = CaptureOverlay.BarPoint(screen, screen, new Size(588, 46), 10);
            Check(below.Y > panel.Bounds.Bottom && above.Y + 46 < 470 && inside.Y + 46 < screen.Bottom && above.X >= 0,
                "position toolbar below, above or inside full-screen selection");
            var editor = new Editor();
            using (var fixture = await Source.OpenAsync(WorkPath("editor.png")))
            {
                var capture = new CaptureOverlay(fixture.Preview, screen, list, new List<Box> { screen }, true, editor.Window.Resources);
                new WindowInteropHelper(capture).EnsureHandle();
                var box = new Box(100, 166, 700, 318);
                capture.Lock(box);
                Snapshot(capture, 1152, 732, "selection");
                var noMarks = await capture.Document.ExportAsync(box.Width, 96);
                Check(Diff(noMarks, new CroppedBitmap(fixture.Preview, capture.Document.Area)) == 0,
                    "capture excludes UI, dimming, border and toolbar");
                Check(Canvas.GetTop(capture.bar) > box.Bottom && capture.bar.ActualWidth > 360, "inline toolbar shown below selection");
                capture.Choose(Tool.Arrow);
                capture.Document.Add(Drag(Tool.Box, 118, 302, 299, 369));
                capture.Document.Add(Drag(Tool.Arrow, 440, 271, 309, 321));
                var label = Drag(Tool.Text, 445, 237, 0, 0); label.Text = "重点看响应时间"; label.Size = 22;
                capture.Document.Add(label);
                Snapshot(capture, 1152, 732, "inline");
                capture.ToggleOutput();
                capture.SetOutput(1772, 300);
                Snapshot(capture, 1152, 732, "inline-size");
                capture.ToggleOutput();
                capture.ToggleOutput();
                var output = await capture.Document.ExportAsync(1772, 300);
                Check(output.PixelWidth == 1772 && Math.Abs(output.DpiX - 300) < .1, "direct inline annotated document export");
                var annotated = capture.Document.Last;
                capture.Lock(new Box(70, 140, 810, 420));
                Check(capture.Document.Last == annotated && capture.Document.Area.X == 70 &&
                    capture.Document.Area.Width == 810, "resize after drawing retains the marks");
                capture.PreviewLong(Pattern(550, 1600));
                Snapshot(capture, 1152, 732, "inline-long");
                Check(capture.Document.Area.Height == 1600 && capture.Selection.Height < 700,
                    "long preview is scrollable without reducing export height");
                capture.Close();
            }
            editor.Window.Close();
        }
    }
}
