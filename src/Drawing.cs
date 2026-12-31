using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace HShot
{
    internal enum Tool { Crop, Box, Arrow, Pen, Pixelate, Cover, Text }

    internal sealed class Mark
    {
        public Tool Kind;
        public Point Start, End;
        public List<Point> Points;
        public Color Color;
        public double Size;
        public string Text;
        public Drawing Blocks;

        public Rect Bounds { get { return new Rect(Start, End); } }

        public Int32Rect Pixels(Int32Rect limit)
        {
            var r = Bounds;
            r.Intersect(new Rect(limit.X, limit.Y, limit.Width, limit.Height));
            if (r.IsEmpty || r.Width == 0 || r.Height == 0) return Int32Rect.Empty;
            int left = (int)Math.Floor(r.Left), top = (int)Math.Floor(r.Top);
            return new Int32Rect(left, top, (int)Math.Ceiling(r.Right) - left, (int)Math.Ceiling(r.Bottom) - top);
        }

        public void PrepareMosaic(BitmapSource source, Int32Rect area)
        {
            var p = Pixels(area);
            var piece = new CroppedBitmap(source, p);
            int nx = Math.Max(1, Math.Min(512, (int)(p.Width / Math.Max(3, Size))));
            int ny = Math.Max(1, Math.Min(512, (int)(p.Height / Math.Max(3, Size))));
            var visual = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
            using (var dc = visual.RenderOpen())
            {
                var r = new Rect(0, 0, nx, ny);
                dc.DrawRectangle(Brushes.White, null, r);
                dc.DrawImage(piece, r);
            }
            var tiny = new RenderTargetBitmap(nx, ny, 96, 96, PixelFormats.Pbgra32);
            tiny.Render(visual);
            tiny.Freeze();
            var blocks = new DrawingGroup();
            RenderOptions.SetBitmapScalingMode(blocks, BitmapScalingMode.NearestNeighbor);
            using (var dc = blocks.Open())
                dc.DrawImage(tiny, new Rect(p.X, p.Y, p.Width, p.Height));
            blocks.Freeze();
            Blocks = blocks;
        }

        public void Draw(DrawingContext dc)
        {
            var ink = new SolidColorBrush(Color);
            var pen = new Pen(ink, Size) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round };
            switch (Kind)
            {
                case Tool.Box:
                    dc.DrawRectangle(null, pen, Bounds);
                    break;
                case Tool.Pen:
                    if (Points.Count < 2) dc.DrawEllipse(ink, null, Start, Size / 2, Size / 2);
                    else dc.DrawGeometry(null, pen, Path(Points, false));
                    break;
                case Tool.Arrow:
                    Vector dir = End - Start;
                    if (dir.Length < 0.01) return;
                    double length = Math.Min(dir.Length * 0.7, Size * 4.8);
                    dir.Normalize();
                    Vector cross = new Vector(-dir.Y, dir.X) * length * 0.42;
                    Point back = End - dir * length;
                    dc.DrawLine(pen, Start, back + dir * length * 0.24);
                    dc.DrawGeometry(ink, null, Path(new[] { End, back + cross, back - cross }, true));
                    break;
                case Tool.Text:
                    if (String.IsNullOrEmpty(Text)) break;
                    var type = new Typeface(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal,
                        FontWeights.SemiBold, FontStretches.Normal);
                    var label = new FormattedText(Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        type, Size, ink, 1.0);
                    dc.DrawText(label, Start);
                    break;
                case Tool.Cover:
                    dc.DrawRectangle(Brushes.Black, null, Bounds);
                    break;
                case Tool.Pixelate:
                    if (Blocks != null) dc.DrawDrawing(Blocks);
                    else dc.DrawRectangle(new SolidColorBrush(System.Windows.Media.Color.FromArgb(150, 31, 50, 60)), null, Bounds);
                    break;
            }
        }

        private static Geometry Path(IList<Point> points, bool closed)
        {
            var path = new StreamGeometry();
            using (var ctx = path.Open())
            {
                ctx.BeginFigure(points[0], closed, closed);
                for (int i = 1; i < points.Count; i++) ctx.LineTo(points[i], true, true);
            }
            path.Freeze();
            return path;
        }
    }

    internal sealed class Edit
    {
        public readonly Source Input;
        private Int32Rect initial;
        private readonly List<Mark> history = new List<Mark>();
        private int cursor;
        public Mark Last { get { return cursor == 0 ? null : history[cursor - 1]; } }
        public bool CanUndo { get { return cursor > 0; } }
        public bool CanRedo { get { return cursor < history.Count; } }
        public Int32Rect Area
        {
            get
            {
                for (int i = cursor - 1; i >= 0; i--)
                    if (history[i].Kind == Tool.Crop) return history[i].Pixels(Input.Full);
                return initial;
            }
        }

        public Edit(Source input) : this(input, input.Full) { }

        public Edit(Source input, Int32Rect area)
        {
            Input = input;
            SetFrame(area);
        }

        // Desktop marks are anchored to the frozen image, even as the selection is adjusted.
        internal void SetFrame(Int32Rect area)
        {
            if (area.X < 0 || area.Y < 0 || area.Width < 1 || area.Height < 1 ||
                (long)area.X + area.Width > Input.Full.Width || (long)area.Y + area.Height > Input.Full.Height)
                throw new ArgumentException("选区超出了图片范围。");
            initial = area;
        }

        public void Add(Mark item)
        {
            if (item.Kind == Tool.Crop || item.Kind == Tool.Pixelate || item.Kind == Tool.Cover || item.Kind == Tool.Box)
            {
                var p = item.Pixels(Area);
                if (p.Width < 1 || p.Height < 1) return;
                if (item.Kind == Tool.Crop)
                {
                    if (p == Area) return;
                    item.Start = new Point(p.X, p.Y);
                    item.End = new Point(p.X + p.Width, p.Y + p.Height);
                }
                if (item.Kind == Tool.Pixelate) item.PrepareMosaic(Input.Preview, Area);
            }
            if (item.Kind == Tool.Text && String.IsNullOrWhiteSpace(item.Text)) return;
            if (item.Kind == Tool.Arrow && (item.End - item.Start).Length < 0.1) return;
            history.RemoveRange(cursor, history.Count - cursor);
            history.Add(item);
            cursor++;
        }

        public void Undo() { if (CanUndo) cursor--; }
        public void Redo() { if (CanRedo) cursor++; }

        public void DrawMarks(DrawingContext dc, Mark pending)
        {
            for (int i = 0; i < cursor; i++)
                if (history[i].Kind != Tool.Cover) history[i].Draw(dc);
            if (pending != null && pending.Kind != Tool.Cover) pending.Draw(dc);
            // Solid covers always stay above every other mark, even a later mosaic.
            for (int i = 0; i < cursor; i++)
                if (history[i].Kind == Tool.Cover) history[i].Draw(dc);
            if (pending != null && pending.Kind == Tool.Cover) pending.Draw(dc);
        }

        public async Task<BitmapSource> ExportAsync(int width, int ppi)
        {
            var area = Area;
            int height = Sizing.Height(area, width);
            var pixels = await Input.ReadAsync(area, width, height);
            var visual = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
            double unit = 96.0 / ppi;
            using (var dc = visual.RenderOpen())
            {
                dc.DrawImage(pixels, new Rect(0, 0, width * unit, height * unit));
                dc.PushTransform(new ScaleTransform(width * unit / area.Width, height * unit / area.Height));
                dc.PushTransform(new TranslateTransform(-area.X, -area.Y));
                DrawMarks(dc, null);
                dc.Pop();
                dc.Pop();
            }
            var target = new RenderTargetBitmap(width, height, ppi, ppi, PixelFormats.Pbgra32);
            target.Render(visual);
            target.Freeze();
            return target;
        }

        public static void SavePng(BitmapSource bitmap, Stream stream)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            encoder.Save(stream);
        }
    }
}
