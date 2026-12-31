using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace HShot
{
    // Coordinates in the editor always refer to preview pixels, even for a PDF.
    internal sealed class Source : IDisposable
    {
        public BitmapSource Preview { get; private set; }
        public string Name { get; private set; }
        public int PageNumber { get; private set; }
        public int PageCount { get { return pdf == null ? 1 : (int)pdf.PageCount; } }
        public bool IsPdf { get { return pdf != null; } }
        public Int32Rect Full { get { return new Int32Rect(0, 0, Preview.PixelWidth, Preview.PixelHeight); } }
        private PdfDocument pdf;
        private IRandomAccessStream pdfData;

        private Source() { }

        public static Source Image(BitmapSource image, string name)
        {
            if (image == null) throw new ArgumentException("没有可用的图像。");
            Sizing.CheckImage(image.PixelWidth, image.PixelHeight);
            if (image.CanFreeze) image.Freeze();
            return new Source { Preview = image, Name = name, PageNumber = 1 };
        }

        public static async Task<Source> OpenAsync(string path)
        {
            string name = Path.GetFileName(path);
            if (new FileInfo(path).Length > 100L * 1024 * 1024)
                throw new ArgumentException("文件超过 100 MB，请先截取需要的部分。");
            if (String.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
                return await PdfAsync(await Task.Run(() => File.ReadAllBytes(path)), name);
            return await Task.Run(() =>
            {
                using (var stream = File.OpenRead(path))
                {
                    var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat,
                        BitmapCacheOption.OnDemand);
                    var frame = decoder.Frames[0];
                    Sizing.CheckImage(frame.PixelWidth, frame.PixelHeight);
                    // Materialise pixels and release the original file before editing.
                    var copy = new WriteableBitmap(frame);
                    copy.Freeze();
                    return Image(copy, name);
                }
            });
        }

        public static async Task<Source> PdfAsync(byte[] bytes, string name)
        {
            var doc = new Source { Name = name };
            try
            {
                doc.pdfData = new MemoryStream(bytes, false).AsRandomAccessStream();
                doc.pdf = await PdfDocument.LoadFromStreamAsync(doc.pdfData);
                await doc.ShowPageAsync(1);
                return doc;
            }
            catch
            {
                doc.Dispose();
                throw;
            }
        }

        public async Task ShowPageAsync(int number)
        {
            if (pdf == null || number < 1 || number > PageCount)
                throw new ArgumentException("找不到指定页。");
            using (var page = pdf.GetPage((uint)(number - 1)))
            {
                var size = page.Size;
                double factor = Math.Min(1600.0 / size.Width, 2200.0 / size.Height);
                int width = Math.Max(1, (int)Math.Round(size.Width * factor));
                int height = Math.Max(1, (int)Math.Round(size.Height * factor));
                Preview = await RenderPdfAsync(page, new Rect(0, 0, size.Width, size.Height), width, height);
                PageNumber = number;
            }
        }

        public async Task<BitmapSource> ReadAsync(Int32Rect region, int width, int height)
        {
            if (!IsPdf)
            {
                if (region.Equals(Full)) return Preview;
                var crop = new CroppedBitmap(Preview, region);
                crop.Freeze();
                return crop;
            }
            // Render only the selected PDF rectangle at the requested output size.
            using (var page = pdf.GetPage((uint)(PageNumber - 1)))
            {
                double sx = page.Size.Width / Preview.PixelWidth;
                double sy = page.Size.Height / Preview.PixelHeight;
                var area = new Rect(region.X * sx, region.Y * sy, region.Width * sx, region.Height * sy);
                return await RenderPdfAsync(page, area, width, height);
            }
        }

        private static async Task<BitmapSource> RenderPdfAsync(PdfPage page, Rect region, int width, int height)
        {
            Sizing.CheckImage(width, height);
            var options = new PdfPageRenderOptions
            {
                SourceRect = new Windows.Foundation.Rect(region.X, region.Y, region.Width, region.Height),
                DestinationWidth = (uint)width, DestinationHeight = (uint)height
            };
            using (var data = new InMemoryRandomAccessStream())
            {
                await page.RenderToStreamAsync(data, options);
                data.Seek(0);
                using (var stream = data.AsStreamForRead())
                {
                    var frame = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    if (frame.PixelWidth != width || frame.PixelHeight != height)
                        throw new InvalidOperationException("系统未能输出指定尺寸，请尝试较小的图片宽度。");
                    frame.Freeze();
                    return frame;
                }
            }
        }

        public void Dispose()
        {
            if (pdfData != null) pdfData.Dispose();
            pdfData = null;
            pdf = null;
        }
    }

    internal static class Sizing
    {
        public const int MaxEdge = 16384;
        public const long MaxPixels = 32000000;

        public static void CheckImage(int width, int height)
        {
            if (width < 1 || height < 1 || width > MaxEdge || height > MaxEdge || (long)width * height > MaxPixels)
                throw new ArgumentException("图片单边最多 16384 像素，总计最多 3200 万像素。请缩小尺寸或分段处理。");
        }

        public static int ForDocument(decimal cm, int ppi)
        {
            if (cm < 0.1m || cm > 100 || ppi < 1 || ppi > 2400)
                throw new ArgumentException("请输入 0.1 至 100 厘米的版宽和 1 至 2400 的 PPI。");
            return (int)Decimal.Ceiling(cm * ppi / 2.54m);
        }

        public static int Height(Int32Rect area, int width)
        {
            CheckImage(width, 1);
            int height = Math.Max(1, (int)Math.Round(area.Height * (double)width / area.Width, MidpointRounding.AwayFromZero));
            CheckImage(width, height);
            return height;
        }
    }
}
