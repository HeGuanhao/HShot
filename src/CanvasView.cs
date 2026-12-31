using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace HShot
{
    internal sealed class CanvasView : FrameworkElement
    {
        public Edit Edit;
        public Tool Tool = Tool.Arrow;
        public Color Ink = Color.FromRgb(229, 60, 65);
        public double Thickness = 4, FontPixels = 32, BlockPixels = 18;
        public double Zoom = 1;
        public Action Changed;
        public Action<Mark> EnterText;
        private Mark active;

        public CanvasView()
        {
            Cursor = Cursors.Cross;
            Focusable = true;
            ClipToBounds = true;
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        }

        public void Cancel()
        {
            active = null;
            if (IsMouseCaptured) ReleaseMouseCapture();
            InvalidateVisual();
        }

        public void SetScale(double scale)
        {
            Zoom = scale;
            Width = Edit == null ? 0 : Edit.Area.Width * Zoom;
            Height = Edit == null ? 0 : Edit.Area.Height * Zoom;
            InvalidateVisual();
        }

        private Point ToImage(Point point)
        {
            var region = Edit.Area;
            return new Point(region.X + Math.Max(0, Math.Min(region.Width, point.X / Zoom)),
                region.Y + Math.Max(0, Math.Min(region.Height, point.Y / Zoom)));
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (Edit == null || active != null) return;
            Focus();
            var p = ToImage(e.GetPosition(this));
            double size = Tool == Tool.Text ? FontPixels : Tool == Tool.Pixelate ? BlockPixels : Thickness;
            active = new Mark { Kind = Tool, Start = p, End = p, Size = size, Color = Ink };
            if (Tool == Tool.Text)
            {
                var item = active;
                active = null;
                EnterText(item);
            }
            else
            {
                if (Tool == Tool.Pen) active.Points = new List<Point> { p };
                CaptureMouse();
                InvalidateVisual();
            }
            e.Handled = true;
        }

        private void Move(Point pointer)
        {
            var next = ToImage(pointer);
            if (active.Kind == Tool.Pen && (next - active.End).Length * Zoom >= 0.5)
                active.Points.Add(next);
            if (active.Kind == Tool.Arrow && (Keyboard.Modifiers & ModifierKeys.Shift) != 0)
            {
                Vector d = next - active.Start;
                if (Math.Abs(d.X) >= Math.Abs(d.Y)) next.Y = active.Start.Y;
                else next.X = active.Start.X;
            }
            active.End = next;
            InvalidateVisual();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (active != null && IsMouseCaptured) Move(e.GetPosition(this));
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (active == null) return;
            Move(e.GetPosition(this));
            var item = active;
            Cancel();
            if ((item.End - item.Start).Length * Zoom < 2 && item.Kind != Tool.Pen) return;
            Edit.Add(item);
            Changed();
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            active = null;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (Edit == null || Zoom <= 0) return;
            var area = Edit.Area;
            var image = Edit.Input.Preview;
            var full = new Rect(0, 0, ActualWidth, ActualHeight);
            dc.DrawRectangle(Brushes.White, null, full);
            dc.PushTransform(new ScaleTransform(Zoom, Zoom));
            dc.PushTransform(new TranslateTransform(-area.X, -area.Y));
            dc.DrawImage(image, new Rect(0, 0, image.PixelWidth, image.PixelHeight));
            Edit.DrawMarks(dc, active);
            if (active != null && active.Kind == Tool.Crop)
            {
                var stage = new RectangleGeometry(new Rect(area.X, area.Y, area.Width, area.Height));
                var selection = new RectangleGeometry(active.Bounds);
                var shade = new CombinedGeometry(GeometryCombineMode.Exclude, stage, selection);
                dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(120, 3, 20, 34)), null, shade);
                dc.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromRgb(14, 186, 151)), 2 / Zoom), active.Bounds);
            }
            dc.Pop();
            dc.Pop();
        }
    }
}
