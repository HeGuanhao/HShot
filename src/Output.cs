using System;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace HShot
{
    internal sealed partial class Editor
    {
        private Int32Rect lastArea;
        private bool fitting = true, useLayout, changingOutput;
        private int width, density;
        private TextBox pixels, cm, ppi;
        private ScrollViewer viewport;

        private void InitOutput()
        {
            pixels = Find<TextBox>("WidthBox");
            cm = Find<TextBox>("Centimeters");
            ppi = Find<TextBox>("Ppi");
            viewport = Find<ScrollViewer>("Viewport");
            viewport.SizeChanged += delegate { if (fitting) Fit(); };
            Click("Fit", Fit);
            Click("Smaller", () => Scale(canvas.Zoom / 1.25));
            Click("Larger", () => Scale(canvas.Zoom * 1.25));
            Click("Actual", () => Scale(1));
            Click("Original", () => SetWidth(edit.Area.Width));
            Click("Double", () => SetWidth(edit.Area.Width * 2));
            Click("Triple", () => SetWidth(edit.Area.Width * 3));
            Click("Apply", ApplyLayout);
            pixels.TextChanged += delegate
            {
                if (changingOutput) return;
                useLayout = false;
                RefreshOutput();
            };
            foreach (var field in new[] { cm, ppi })
            {
                field.TextChanged += delegate { if (useLayout) ApplyLayout(); else RefreshOutput(); };
                field.KeyDown += (s, e) => { if (e.Key == Key.Enter) { ApplyLayout(); e.Handled = true; } };
            }
        }

        private void Fit()
        {
            if (edit == null) return;
            fitting = true;
            double x = (viewport.ActualWidth - 44) / edit.Area.Width;
            double y = (viewport.ActualHeight - 44) / edit.Area.Height;
            canvas.SetScale(Math.Min(1, Math.Max(.001, Math.Min(x, y))));
            viewport.ScrollToTop();
            viewport.ScrollToLeftEnd();
            ZoomText();
        }

        private void Scale(double z)
        {
            if (edit == null) return;
            fitting = false;
            double actual = Math.Max(.005, Math.Min(6, z));
            double x = (viewport.HorizontalOffset + viewport.ViewportWidth / 2) / canvas.Zoom;
            double y = (viewport.VerticalOffset + viewport.ViewportHeight / 2) / canvas.Zoom;
            canvas.SetScale(actual);
            viewport.ScrollToHorizontalOffset(x * actual - viewport.ViewportWidth / 2);
            viewport.ScrollToVerticalOffset(y * actual - viewport.ViewportHeight / 2);
            ZoomText();
        }

        private void ZoomText()
        {
            Find<Button>("Actual").Content = (canvas.Zoom * 100).ToString("0.#", CultureInfo.CurrentCulture) + "%";
        }

        private void SetWidth(int value)
        {
            useLayout = false;
            changingOutput = true;
            pixels.Text = value.ToString(CultureInfo.InvariantCulture);
            changingOutput = false;
            RefreshOutput();
        }

        private void ApplyLayout()
        {
            useLayout = true;
            RefreshOutput();
        }

        private void RefreshOutput()
        {
            if (edit == null) return;
            var info = Find<TextBlock>("OutputInfo");
            var area = edit.Area;
            Find<TextBlock>("Raw").Text = (edit.Input.IsPdf ? "PDF 选区参考  " : "原始选区  ") +
                area.Width + " × " + area.Height + " px";
            bool valid = false;
            int target;
            decimal centimeters;
            bool hasCm = Decimal.TryParse(cm.Text, NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out centimeters)
                && centimeters >= .1m && centimeters <= 100;
            try
            {
                if (useLayout)
                {
                    if (!hasCm || !Int32.TryParse(ppi.Text, out target))
                        throw new ArgumentException("请填写有效的文档宽度和目标 PPI。");
                    width = Sizing.ForDocument(centimeters, target);
                    density = target;
                    changingOutput = true;
                    pixels.Text = width.ToString(CultureInfo.InvariantCulture);
                    changingOutput = false;
                }
                else
                {
                    if (!Int32.TryParse(pixels.Text, out width))
                        throw new ArgumentException("请输入输出图片的像素宽度。");
                    density = 96;
                }
                int height = Sizing.Height(area, width);
                Find<TextBox>("HeightBox").Text = height.ToString(CultureInfo.InvariantCulture);
                bool up = !edit.Input.IsPdf && width > area.Width;
                string label = edit.Input.IsPdf ? "PDF 源文件重绘，扫描图除外。" :
                    up ? "底图将插值放大，新增标注按目标尺寸绘制。" :
                    width == area.Width ? "保留底图原始像素。" : "底图等比缩小。";
                info.Foreground = up ? Brushes.SaddleBrown : (Brush)Window.FindResource("Muted");
                info.Text = label + (hasCm ? "\n按 " + centimeters + " 厘米排版约 " +
                    Math.Round(width * 2.54m / centimeters) + " PPI。" : "");
                valid = true;
            }
            catch (ArgumentException ex)
            {
                Find<TextBox>("HeightBox").Text = "—";
                info.Text = ex.Message;
                info.Foreground = Brushes.Firebrick;
            }
            Find<Button>("Apply").Content = useLayout && valid ? "已按版宽计算   ✓" : "按版宽计算";
            Find<StackPanel>("Actions").IsEnabled = valid;
        }

        private async Task Export(bool copy)
        {
            if (edit == null || busy || !Find<StackPanel>("Actions").IsEnabled) return;
            string path = null;
            if (!copy)
            {
                var dialog = new SaveFileDialog
                {
                    Filter = "PNG 图像|*.png", AddExtension = true, DefaultExt = ".png", OverwritePrompt = true,
                    FileName = "HShot-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".png"
                };
                busy = true;
                bool picked;
                try { picked = dialog.ShowDialog(Window) == true; }
                finally { busy = false; }
                if (!picked) return;
                path = dialog.FileName;
                if (!String.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
                { Status("请使用 .png 文件名保存。"); return; }
            }
            await Work("正在按指定像素绘制…", async () =>
            {
                var image = await edit.ExportAsync(width, density);
                string size = image.PixelWidth + " × " + image.PixelHeight + " px";
                if (copy)
                {
                    CopyImage(image);
                    Status("已复制图片    " + size);
                }
                else
                {
                    await Task.Run(() => SaveToFile(image, path));
                    Status("已保存    " + size + "    " + path);
                }
                savedPoint = edit.Last;
            });
        }

        internal static void CopyImage(BitmapSource image)
        {
            using (var stream = new MemoryStream())
            {
                Edit.SavePng(image, stream);
                stream.Position = 0;
                var data = new DataObject();
                data.SetImage(image);
                data.SetData("PNG", stream, false);
                Clipboard.SetDataObject(data, true);
            }
        }

        internal static void SaveToFile(BitmapSource image, string path)
        {
            string tmp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)), ".hshot-" + Guid.NewGuid().ToString("N") + ".tmp");
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                try { Edit.SavePng(image, fs); }
                catch { fs.Close(); File.Delete(tmp); throw; }
            }
            try
            {
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }
    }
}
