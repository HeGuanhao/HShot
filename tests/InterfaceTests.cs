using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Box = System.Drawing.Rectangle;
using Pixel = System.Drawing.Point;

namespace HShot
{
    internal static partial class Tests
    {
        static void Press(Button control)
        {
            control.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, control));
        }

        static void Snapshot(Window window, int w, int h, string name)
        {
            var root = (FrameworkElement)window.Content;
            var size = new Size(w, h);
            root.Measure(size);
            root.Arrange(new Rect(size));
            root.UpdateLayout();
            var view = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            view.Render(root);
            using (var file = File.Create(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name + ".png")))
                Edit.SavePng(view, file);
        }

        private static async Task InterfaceTests()
        {
            var desk = new Box(0, 0, 3200, 1080);
            var front = new Box(300, 60, 720, 560);
            var windows = new List<Target> {
                new Target(new IntPtr(1), front, "窗口"),
                new Target(new IntPtr(2), new Box(0, 0, 1600, 1080), "窗口")
            };
            Check(SmartPick.Front(windows, new Pixel(500, 90), desk).Bounds == front, "topmost window wins");
            Check(SmartPick.Front(windows, new Pixel(2320, 720), desk).Bounds == desk, "fallback monitor");
            Check(ScreenCapture.Span(new Pixel(330, 470), new Pixel(-1, 10), desk) == new Box(0, 10, 331, 461), "clip reverse drag to desktop");
            Check(ScreenCapture.Span(new Pixel(-1700, 20), new Pixel(-1400, 240), new Box(-1600, 0, 3200, 1080))
                == new Box(-1600, 20, 201, 221), "negative secondary monitor coordinates");

            var editor = new Editor();
            var window = editor.Window;
            var handle = new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
            Check(handle != IntPtr.Zero, "native WPF window initialises without showing the desktop");
            Snapshot(window, 1152, 732, "welcome");
            var doc = await Source.PdfAsync(Demo.Pdf(), "HShot-sample.pdf");
            editor.SetDocument(doc);
            Snapshot(window, 1152, 732, "editor");
            var board = (CanvasView)((Grid)window.FindName("Board")).Children[0];
            Check(board.Zoom > .1 && board.ActualWidth > 300 && board.ActualHeight > 200, "fit loaded PDF to window");
            var tools = (StackPanel)window.FindName("Tools");
            foreach (var tool in (Tool[])Enum.GetValues(typeof(Tool)))
            {
                Press((Button)tools.Children[(int)tool]);
                Check(board.Tool == tool, "switch toolbar to " + tool);
            }
            var output = (TextBox)window.FindName("WidthBox");
            var height = (TextBox)window.FindName("HeightBox");
            Press((Button)window.FindName("Apply"));
            Check(output.Text == "1772" && height.Text == "1052", "document sizing button");
            ((TextBox)window.FindName("Ppi")).Text = "220";
            Check(output.Text == "1300", "live density input");
            ((TextBox)window.FindName("Ppi")).Text = "300";
            output.Text = "0";
            Check(!((StackPanel)window.FindName("Actions")).IsEnabled, "reject invalid width before export");
            Press((Button)window.FindName("Double"));
            Check(output.Text == "3200" && height.Text == "1900", "2x dimensions");
            Press((Button)window.FindName("Apply"));
            Press((Button)tools.Children[(int)Tool.Arrow]);
            var edit = board.Edit;
            var box = Drag(Tool.Box, 60, 342, 430, 465);
            box.Size = 6;
            edit.Add(box);
            var arrow = Drag(Tool.Arrow, 803, 273, 450, 360);
            arrow.Size = 7;
            edit.Add(arrow);
            var caption = Drag(Tool.Text, 803, 204, 0, 0);
            caption.Size = 42;
            caption.Text = "重点看响应时间";
            edit.Add(caption);
            board.Changed();
            Snapshot(window, 1152, 732, "annotate");
            Snapshot(window, 865, 505, "compact");
            Press((Button)window.FindName("Undo"));
            Check(edit.CanRedo, "undo through UI");
            Press((Button)window.FindName("Redo"));
            Check(!edit.CanRedo, "redo through UI");
            var saved = await edit.ExportAsync(1772, 300);
            using (var buffer = new MemoryStream())
            {
                Edit.SavePng(saved, buffer);
                var data = new DataObject();
                data.SetImage(Pattern(8, 8));
                data.SetData("PNG", buffer, false);
                var pasted = Editor.ReadClipboardImage(data);
                Check(pasted.PixelWidth == 1772 && Diff(pasted, saved) == 0, "prefer original PNG from mixed clipboard data");
            }
            var bitmapOnly = new DataObject();
            bitmapOnly.SetImage(Pattern(9, 7));
            Check(Editor.ReadClipboardImage(bitmapOnly).PixelWidth == 9, "fallback to bitmap clipboard format");
            Check(Editor.ReadClipboardImage(new DataObject()) == null, "no image on clipboard");
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "export.png");
            await Task.Run(() => Editor.SaveToFile(saved, path));
            await Task.Run(() => Editor.SaveToFile(saved, path));
            using (var result = await Source.OpenAsync(path))
            {
                Check(result.Preview.PixelWidth == 1772 && result.Preview.PixelHeight == 1052, "save, replace and reopen");
                Check(Diff(result.Preview, saved) == 0, "reopened pixels match");
            }
            editor.SetDocument(null);
            window.Close();
        }
    }
}
