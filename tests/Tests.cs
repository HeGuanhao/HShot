using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace HShot
{
    internal static partial class Tests
    {
        private static int count;
        private static void Check(bool ok, string name)
        {
            if (!ok) throw new Exception("Failed: " + name);
            Console.WriteLine("OK  " + name);
            count++;
        }

        private static void Reject(Action action, string name)
        {
            try { action(); }
            catch (ArgumentException) { Check(true, name); return; }
            throw new Exception("Expected rejection: " + name);
        }

        private static BitmapSource Pattern(int w, int h)
        {
            var bytes = new byte[w * h * 4];
            for (int j = 0; j < h; j++)
                for (int i = 0; i < w; i++)
                {
                    int k = (j * w + i) * 4;
                    bytes[k] = (byte)((i % 2 == 0) ? 180 : 250);
                    bytes[k + 1] = (byte)(j % 255);
                    bytes[k + 2] = (byte)(i % 255);
                    bytes[k + 3] = 255;
                }
            return BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, bytes, w * 4);
        }

        private static int[] Colors(BitmapSource image)
        {
            var src = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            var pixels = new int[src.PixelWidth * src.PixelHeight];
            src.CopyPixels(pixels, src.PixelWidth * 4, 0);
            return pixels;
        }

        private static int Diff(BitmapSource x, BitmapSource y)
        {
            int[] a = Colors(x), b = Colors(y);
            int different = 0;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) different++;
            return different;
        }

        private static Mark Drag(Tool kind, int x, int y, int dx, int dy)
        {
            var a = new Point(x, y);
            var b = new Point(dx, dy);
            return new Mark { Kind = kind, Start = a, End = b, Size = 4, Color = Color.FromRgb(229, 60, 65),
                Points = new List<Point> { a, b } };
        }

        private static async Task Run()
        {
            Check(Sizing.ForDocument(15m, 300) == 1772, "15 cm at 300 PPI");
            Check(Sizing.ForDocument(2.54m, 300) == 300, "exact inch boundary");
            Check(Sizing.Height(new Int32Rect(0, 0, 900, 300), 1772) == 591, "rounded height");
            Reject(() => Sizing.ForDocument(0, 300), "zero size");
            Reject(() => Sizing.CheckImage(6000, 6000), "pixel budget");
            Reject(() => Sizing.Height(new Int32Rect(0, 0, 1, 50), 9000), "height budget");

            using (var input = Source.Image(Pattern(240, 180), "pattern"))
            {
                var edit = new Edit(input);
                var plain = await edit.ExportAsync(240, 96);
                Check(Diff(plain, input.Preview) == 0, "1:1 capture retains opaque source pixels");
                edit.Add(Drag(Tool.Crop, 200, 160, 20, 10));
                Check(edit.Area == new Int32Rect(20, 10, 180, 150), "reverse crop");
                var crop = await edit.ExportAsync(180, 96);
                Check(Diff(crop, new CroppedBitmap(input.Preview, edit.Area)) == 0, "pixel-exact crop");
                edit.Undo();
                Check(edit.Area == input.Full && edit.CanRedo, "undo cropping");
                edit.Redo();
                Check(edit.Area.Width == 180, "redo cropping");
                edit.Undo();
                foreach (Tool tool in new[] { Tool.Pen, Tool.Box, Tool.Arrow, Tool.Text, Tool.Pixelate, Tool.Cover })
                {
                    var mark = Drag(tool, 15, 20, 135, 105);
                    if (tool == Tool.Text) { mark.Text = "示例\nHShot"; mark.Size = 20; }
                    edit.Add(mark);
                    Check(Diff(plain, await edit.ExportAsync(240, 96)) > 60, "draw " + tool);
                    edit.Undo();
                    Check(Diff(plain, await edit.ExportAsync(240, 96)) == 0, "undo " + tool);
                }
                edit.Add(Drag(Tool.Cover, 40, 30, 120, 100));
                Check(!edit.CanRedo, "new edit discards redo branch");
                edit.Add(Drag(Tool.Pixelate, 25, 20, 155, 120));
                edit.Add(Drag(Tool.Arrow, 10, 65, 180, 65));
                edit.Add(Drag(Tool.Crop, 10, 10, 210, 160));
                var bitmap = await edit.ExportAsync(400, 300);
                using (var memory = new MemoryStream())
                {
                    Edit.SavePng(bitmap, memory);
                    memory.Position = 0;
                    var saved = BitmapFrame.Create(memory, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    int[] pixels = Colors(saved);
                    bool black = true;
                    for (int y = 40; y < 180; y++)
                        for (int x = 60; x < 220; x++)
                            black &= pixels[y * 400 + x] == unchecked((int)0xff000000);
                    Check(black, "solid mask covers every pixel even after crop, mosaic and arrow");
                    Check(saved.PixelWidth == 400 && saved.PixelHeight == 300 && Math.Abs(saved.DpiX - 300) < 0.1, "PNG dimensions and density");
                }
            }
            using (var pdf = await Source.PdfAsync(Demo.Pdf(), "demo.pdf"))
            {
                Check(pdf.PageCount == 2 && pdf.Preview.PixelWidth == 1600 && pdf.Preview.PixelHeight == 950, "read sample PDF");
                var edit = new Edit(pdf);
                edit.Add(Drag(Tool.Crop, 60, 140, 1560, 840));
                var lo = await edit.ExportAsync(750, 96);
                var hi = await edit.ExportAsync(1500, 96);
                Check(hi.PixelWidth == 1500 && hi.PixelHeight == 700, "render non-origin PDF selection");
                var reference = new CroppedBitmap(pdf.Preview, edit.Area);
                Check(Diff(hi, reference) < hi.PixelWidth * hi.PixelHeight / 12, "PDF crop stays aligned with preview");
                using (var raster = Source.Image(lo, "raster"))
                {
                    var scaled = await new Edit(raster).ExportAsync(1500, 96);
                    Check(Diff(hi, scaled) > 10000, "PDF re-render differs from bitmap scaling");
                }
                await pdf.ShowPageAsync(2);
                Check(pdf.PageNumber == 2 && Diff(hi, new CroppedBitmap(pdf.Preview, edit.Area)) > 20000, "switch to second PDF page");
            }
        }

        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "--replace-self-test") return ReplaceSelfTest();
            int result = 1;
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    if (args.Length == 1 && args[0] == "--published") await PublishedTest();
                    else if (args.Length == 1 && args[0] == "--native") await NativeTests();
                    else if (args.Length == 1 && args[0] == "--scroll-window") await ScrollWindowTest();
                    else
                    {
                        await Run(); await InterfaceTests();
                        ScrollTests(); PreferenceTests(); UpdateTests(); await OverlayTests();
                        RunningUpdateTest();
                    }
                    Console.WriteLine("PASS: " + count);
                    result = 0;
                }
                catch (Exception e) { Console.Error.WriteLine(e); }
                finally { dispatcher.InvokeShutdown(); }
            }));
            Dispatcher.Run();
            return result;
        }
    }
}
