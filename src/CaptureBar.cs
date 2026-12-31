using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Microsoft.Win32;
using Box = System.Drawing.Rectangle;
using Shape = System.Windows.Shapes;

namespace HShot
{
    internal sealed partial class CaptureOverlay
    {
        internal readonly Border bar = Card(), options = Card();
        private readonly StackPanel buttons = Row();
        private readonly Dictionary<Tool, Button> tools = new Dictionary<Tool, Button>();
        private readonly TextBox entry = new TextBox { Visibility = Visibility.Collapsed, AcceptsReturn = true,
            MaxLength = 2048, MinWidth = 120, Height = double.NaN, Padding = new Thickness(4), MaxHeight = 220,
            TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontWeight = FontWeights.SemiBold };
        private readonly TextBox widthBox = Field("导出宽度", 78), ppiBox = Field("文档 PPI", 58), cmBox = Field("版宽（厘米）", 56);
        private readonly TextBlock explanation = new TextBlock { FontSize = 12, Margin = new Thickness(5, 6, 0, 2) };
        private Button adjust, undo, redo, scroll, sizeButton, copy, save;
        private Mark writing;
        private bool showingOutput, settingFields, opposite;
        private int width, density;

        private static StackPanel Row()
        {
            return new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        }

        private static Border Card()
        {
            return new Border { Background = Brushes.White, BorderBrush = Tint("#CFDDE2"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10), Padding = new Thickness(5), Visibility = Visibility.Collapsed, Cursor = Cursors.Arrow,
                Effect = new DropShadowEffect { BlurRadius = 13, Direction = 270, ShadowDepth = 3, Color = Color.FromRgb(10, 28, 46), Opacity = .22 } };
        }

        private static TextBox Field(string hint, double w)
        {
            var box = new TextBox { Width = w, ToolTip = hint, HorizontalContentAlignment = HorizontalAlignment.Center,
                Padding = new Thickness(3, 0, 3, 0), FontSize = 14, Margin = new Thickness(3, 0, 3, 0) };
            AutomationProperties.SetName(box, hint);
            return box;
        }

        private static TextBlock Small(string text)
        {
            return new TextBlock { Text = text, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0) };
        }

        private static void Separator(Panel row)
        {
            row.Children.Add(new Border { Width = 1, Height = 21, Margin = new Thickness(5, 0, 5, 0), Background = Tint("#D8E3E9") });
        }

        private static Button ActionButton(Panel row, string name, string icon, string text, string tip, Action action)
        {
            var panel = Row();
            if (icon != null)
            {
                var path = new Shape.Path { Data = Geometry.Parse(icon), Width = 17, Height = 17, Stretch = Stretch.Uniform,
                    StrokeThickness = 1.8, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round, VerticalAlignment = VerticalAlignment.Center };
                path.SetBinding(Shape.Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground")
                    { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1) });
                panel.Children.Add(path);
            }
            if (!String.IsNullOrEmpty(text)) panel.Children.Add(Small(text));
            var b = new Button { Content = panel, MinWidth = 34, Height = 34, Padding = new Thickness(6, 0, 6, 0),
                Margin = new Thickness(1, 0, 1, 0), ToolTip = tip ?? name, Focusable = false };
            AutomationProperties.SetName(b, name);
            ToolTipService.SetInitialShowDelay(b, 260);
            b.Click += delegate { action(); };
            row.Children.Add(b);
            return b;
        }

        private void BuildBar()
        {
            adjust = ActionButton(buttons, "调整选区",
                "M10,1 V19 M7,4 L10,1 13,4 M7,16 L10,19 13,16 M1,10 H19 M4,7 L1,10 4,13 M16,7 L19,10 16,13",
                null, "调整选区  Space  ·  拖动选区或边框，标注保持在屏幕原位\nTab 可将工具栏移至另一侧", () => Choose(null));
            string[] keys = { "", "R", "A", "P", "M", "B", "T" };
            foreach (var item in new[] { Tool.Box, Tool.Arrow, Tool.Pen, Tool.Text, Tool.Pixelate, Tool.Cover })
            {
                Tool kind = item;
                string name = Editor.ToolNames[(int)kind];
                tools[kind] = ActionButton(buttons, name, Editor.ToolIcons[(int)kind], null,
                    name + "  " + keys[(int)kind] + "\n" + Editor.ToolTips[(int)kind], () => Choose(tool == kind ? (Tool?)null : kind));
            }
            Separator(buttons);
            undo = ActionButton(buttons, "撤销", "M8,3 L2,9 8,15 M2,9 H12 A6,6 0 0 1 18,15 V17", null, "撤销  Ctrl + Z", () => History(false));
            redo = ActionButton(buttons, "重做", "M12,3 L18,9 12,15 M18,9 H8 A6,6 0 0 0 2,15 V17", null, "重做  Ctrl + Y", () => History(true));
            Separator(buttons);
            scroll = ActionButton(buttons, "滚动长截图", "M2,6 V2 H7 M13,2 H18 V6 M2,14 V18 H7 M13,18 H18 V14 M10,4 V16 M6,12 L10,16 14,12",
                "长图", "滚动长截图  L   ·   先截长图，再标注", StartScroll);
            sizeButton = ActionButton(buttons, "输出尺寸", null, "尺寸", "调整像素宽度，或按文档版宽与 PPI 计算", ToggleOutput);
            Separator(buttons);
            save = ActionButton(buttons, "保存 PNG", "M10,2 V13 M5,8 L10,13 15,8 M2,13 V18 H18 V13", null, "另存 PNG  Ctrl + S", () => Save(false));
            ActionButton(buttons, "取消", "M4,4 L16,16 M4,16 L16,4", null, "取消截图  Esc", Close);
            copy = ActionButton(buttons, "复制", "M2,10 L8,16 18,4", "复制", "复制到剪贴板并完成  Enter 或 Ctrl + C", () => Save(true));
            copy.Style = (Style)FindResource("Primary");
            bar.Child = buttons;
            bar.SizeChanged += delegate { if (locked && !dragging) LayoutBar(); };
            options.SizeChanged += delegate { if (locked && !dragging) LayoutBar(); };
            stage.Children.Add(bar);
            stage.Children.Add(options);
            stage.Children.Add(entry);
            cmBox.Text = "15"; ppiBox.Text = "300";
            widthBox.TextChanged += delegate
            {
                if (settingFields || Document == null) return;
                int value;
                Int32.TryParse(widthBox.Text, out value);
                UpdateSize(value, 96);
            };
            cmBox.TextChanged += delegate { if (!settingFields && showingOutput) PageWidth(); };
            ppiBox.TextChanged += delegate { if (!settingFields && showingOutput) PageWidth(); };
        }

        private bool InsideControls()
        {
            return bar.IsMouseOver || options.IsMouseOver || entry.IsMouseOver;
        }

        internal static Point BarPoint(Box selected, Box display, Size size, double gap)
        {
            double x = Clamp(selected.Right - size.Width, display.Left + 6, display.Right - size.Width - 6);
            double y = selected.Bottom + gap;
            if (y + size.Height + 6 > display.Bottom)
            {
                y = selected.Top - size.Height - gap;
                if (y < display.Top + 6) y = Math.Min(selected.Bottom, display.Bottom) - size.Height - gap;
            }
            return new Point(x, Clamp(y, display.Top + 6, display.Bottom - size.Height - 6));
        }

        private void FitCard(Border card)
        {
            card.LayoutTransform = Transform.Identity;
            var available = new Size(double.PositiveInfinity, double.PositiveInfinity);
            card.Measure(available);
            double factor = Math.Min(ui, (monitor.Width - 16) / Math.Max(1, card.DesiredSize.Width));
            card.LayoutTransform = new ScaleTransform(factor, factor);
            card.Measure(available);
        }

        private void LayoutBar()
        {
            if (!locked || bar.Visibility != Visibility.Visible) return;
            FitCard(bar);
            var place = BarPoint(selection, monitor, bar.DesiredSize, 10 * ui);
            At(bar, place.X, place.Y);
            if (opposite)
            {
                double mid = selection.Top + selection.Height / 2.0;
                double y = place.Y + bar.DesiredSize.Height / 2 > mid ?
                    selection.Top - bar.DesiredSize.Height - 10 * ui : selection.Bottom + 10 * ui;
                if (y < monitor.Top + 6) y = selection.Top + 10 * ui;
                else if (y + bar.DesiredSize.Height > monitor.Bottom - 6)
                    y = selection.Bottom - bar.DesiredSize.Height - 10 * ui;
                place.Y = Clamp(y, monitor.Top + 6, monitor.Bottom - bar.DesiredSize.Height - 6);
                At(bar, place.X, place.Y);
            }
            var line = new Rect(place, bar.DesiredSize);
            var note = new Rect(new Point(Canvas.GetLeft(badge), Canvas.GetTop(badge)), badge.DesiredSize);
            bool hideBadge = line.IntersectsWith(note);
            if (options.Visibility == Visibility.Visible)
            {
                FitCard(options);
                var size = options.DesiredSize;
                double x = Clamp(line.Right - size.Width, monitor.Left + 6, monitor.Right - size.Width - 6);
                double above = line.Top - size.Height - 5 * ui, below = line.Bottom + 5 * ui;
                bool up = line.Top < selection.Bottom && above >= monitor.Top + 5;
                if (below + size.Height > monitor.Bottom - 5) up = true;
                var point = new Point(x, Clamp(up ? above : below, monitor.Top + 6, monitor.Bottom - size.Height - 6));
                At(options, point.X, point.Y);
                hideBadge |= new Rect(point, size).IntersectsWith(note);
            }
            badge.Visibility = hideBadge ? Visibility.Hidden : Visibility.Visible;
        }

        internal void Choose(Tool? next)
        {
            FinishText(true);
            board.Cancel();
            tool = next;
            adjust.Visibility = tall ? Visibility.Collapsed : Visibility.Visible;
            adjust.Foreground = next == null ? Tint("#006E61") : Foreground;
            adjust.Background = next == null ? Tint("#DDF4ED") : Brushes.Transparent;
            showingOutput = false;
            foreach (var entryButton in tools)
            {
                entryButton.Value.Background = next == entryButton.Key ? Tint("#DDF4ED") : Brushes.Transparent;
                entryButton.Value.Foreground = next == entryButton.Key ? Tint("#006E61") : Foreground;
            }
            board.IsHitTestVisible = next.HasValue;
            board.Cursor = next == Tool.Text ? Cursors.IBeam : Cursors.Cross;
            if (next.HasValue) board.Tool = next.Value;
            stage.Cursor = Cursors.Arrow;
            options.Visibility = Visibility.Collapsed;
            if (next.HasValue && next != Tool.Cover) ShowPalette(next.Value);
            MarksChanged();
            Focus();
        }

        private void ShowPalette(Tool kind)
        {
            var row = Row();
            if (kind != Tool.Pixelate)
            {
                for (int i = 0; i < Editor.Palette.Length; i++)
                {
                    var color = (Color)ColorConverter.ConvertFromString(Editor.Palette[i]);
                    var swatch = ActionButton(row, Editor.ColorNames[i], null, null, null, () =>
                    {
                        board.Ink = color;
                        ShowPalette(kind);
                        LayoutBar();
                    });
                    swatch.MinWidth = 0; swatch.Width = 28; swatch.Height = 28; swatch.Padding = new Thickness(0);
                    swatch.Content = new Shape.Ellipse { Fill = new SolidColorBrush(color), Width = 17, Height = 17,
                        Stroke = color == Colors.White ? Brushes.Silver : null };
                    if (board.Ink == color) swatch.BorderBrush = Tint("#007A68");
                }
                Separator(row);
            }
            bool pixelate = kind == Tool.Pixelate, text = kind == Tool.Text;
            row.Children.Add(Small(pixelate ? "色块" : text ? "字号" : "线宽"));
            var sizes = pixelate ? new[] { 8, 12, 18, 24, 36, 48 } : text ? new[] { 14, 18, 24, 32, 48, 64 } : new[] { 2, 4, 6, 9, 14 };
            foreach (int pixels in sizes)
            {
                int value = pixels;
                var b = ActionButton(row, pixels + " px", null, pixels.ToString(), null, () =>
                {
                    if (text) board.FontPixels = value;
                    else if (pixelate) board.BlockPixels = value;
                    else board.Thickness = value;
                    ShowPalette(kind);
                    LayoutBar();
                });
                b.Padding = new Thickness(0); b.MinWidth = 29; b.Height = 28;
                if (pixels == (text ? board.FontPixels : pixelate ? board.BlockPixels : board.Thickness))
                { b.Background = Tint("#DDF4ED"); b.Foreground = Tint("#006E61"); }
            }
            if (text) row.Children.Add(Small("Enter 确认  ·  Shift 换行"));
            options.Child = row;
            options.Visibility = Visibility.Visible;
        }

        private void PageWidth()
        {
            decimal cm;
            int ppi;
            if (!Decimal.TryParse(cmBox.Text, NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out cm)
                || !Int32.TryParse(ppiBox.Text, out ppi)) { UpdateSize(0, 96); return; }
            try { SetOutput(Sizing.ForDocument(cm, ppi), ppi); }
            catch (ArgumentException) { UpdateSize(0, 96); }
        }

        internal void SetOutput(int target, int ppi)
        {
            settingFields = true;
            widthBox.Text = target.ToString(CultureInfo.InvariantCulture);
            settingFields = false;
            UpdateSize(target, ppi);
        }

        private void UpdateSize(int target, int ppi)
        {
            try
            {
                int h = Sizing.Height(Document.Area, target);
                width = target; density = ppi;
                bool enlarge = width > Document.Area.Width;
                explanation.Text = width + " × " + h + " px   ·   " + ppi + " PPI    " +
                    (enlarge ? "桌面底图会插值放大，标注按目标像素绘制。" : "宽高等比，PNG 无损导出。");
                explanation.Foreground = enlarge ? Brushes.SaddleBrown : Tint("#006E61");
                sizeButton.Content = width == Document.Area.Width && ppi == 96 ? "尺寸 ▾" : width + " px ▾";
                copy.IsEnabled = save.IsEnabled = true;
            }
            catch (ArgumentException)
            {
                explanation.Text = "请填写有效宽度、版宽和 PPI。单边最多 16384 px，总计最多 3200 万像素。";
                explanation.Foreground = Brushes.Firebrick;
                sizeButton.Content = "检查尺寸";
                copy.IsEnabled = save.IsEnabled = false;
            }
            if (locked && !dragging) LayoutBar();
        }

        internal void ToggleOutput()
        {
            if (showingOutput)
            {
                showingOutput = false;
                options.Visibility = Visibility.Collapsed;
                Focus();
                return;
            }
            Choose(null);
            showingOutput = true;
            var column = new StackPanel { Margin = new Thickness(4, 2, 4, 2) };
            var row = Row();
            row.Children.Add(Small("宽"));
            foreach (FrameworkElement el in new FrameworkElement[] { widthBox, ppiBox, cmBox, explanation })
                if (el.Parent is Panel) ((Panel)el.Parent).Children.Remove(el);
            row.Children.Add(widthBox);
            row.Children.Add(Small("px"));
            for (int i = 1; i <= 3; i++)
            {
                int scale = i;
                ActionButton(row, i + " 倍", null, i + "×", null, () => SetOutput(Document.Area.Width * scale, 96)).Padding = new Thickness(0);
            }
            Separator(row);
            row.Children.Add(cmBox); row.Children.Add(Small("cm")); row.Children.Add(ppiBox); row.Children.Add(Small("PPI"));
            ActionButton(row, "按版宽", null, "按版宽", "按文档厘米宽度和 PPI 计算像素", PageWidth).Foreground = Tint("#006E61");
            column.Children.Add(row);
            column.Children.Add(explanation);
            options.Child = column;
            options.Visibility = Visibility.Visible;
            LayoutBar();
            widthBox.Focus(); widthBox.SelectAll();
        }

        private void MarksChanged()
        {
            undo.IsEnabled = Document.CanUndo;
            redo.IsEnabled = Document.CanRedo;
            scroll.IsEnabled = !tall && !Document.CanUndo && selection.Width >= ScrollStitch.MinWidth && selection.Height >= ScrollStitch.MinHeight;
            scroll.ToolTip = tall ? "已完成长图" : Document.CanUndo ? "请先撤销标注，截完长图再标注。" :
                !scroll.IsEnabled ? "滚动区域最小为 " + ScrollStitch.MinWidth + " × " + ScrollStitch.MinHeight + " px。" :
                "向下滚动并拼接  L";
            board.InvalidateVisual();
            Redraw();
        }

        private void History(bool forward)
        {
            board.Cancel();
            if (forward) Document.Redo(); else Document.Undo();
            MarksChanged();
        }

        private void AskText(Mark mark)
        {
            writing = mark;
            var x = (mark.Start.X - Document.Area.X) * board.Zoom;
            var y = (mark.Start.Y - Document.Area.Y) * board.Zoom;
            var point = board.TranslatePoint(new Point(x, y), stage);
            entry.FontSize = Clamp(mark.Size * board.Zoom, 13, 72);
            entry.Foreground = new SolidColorBrush(mark.Color);
            entry.Background = mark.Color == Colors.White ? Tint("#E9243744") : Tint("#F8FAFCFE");
            entry.Text = "";
            entry.MaxWidth = Math.Max(140, Math.Min(720 * ui, monitor.Right - point.X - 10));
            entry.MaxHeight = Math.Min(220, monitor.Height * .4);
            entry.Visibility = Visibility.Visible;
            At(entry, Clamp(point.X - 5, monitor.Left + 5, monitor.Right - entry.MaxWidth - 5),
                Clamp(point.Y - 5, monitor.Top + 5, monitor.Bottom - entry.MaxHeight - 5));
            entry.Focus();
            Keyboard.Focus(entry);
        }

        private void FinishText(bool commit)
        {
            if (writing == null) return;
            var mark = writing;
            writing = null;
            entry.Visibility = Visibility.Collapsed;
            if (commit && !String.IsNullOrWhiteSpace(entry.Text))
            {
                mark.Text = entry.Text;
                Document.Add(mark);
                MarksChanged();
            }
            Focus();
        }

        private void Press(object sender, KeyEventArgs e)
        {
            if (outputBusy || sampling) return;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Escape) { e.Handled = true; Back(); return; }
            if (dragging || board.IsMouseCaptured) return;
            if (!locked)
            {
                if (key == Key.Tab) Cycle((Keyboard.Modifiers & ModifierKeys.Shift) == 0 ? 1 : -1);
                else if (key == Key.W && front != null) Lock(front.Bounds);
                else if (key == Key.Enter && !selection.IsEmpty) Lock(selection);
                else return;
                e.Handled = true;
                return;
            }
            if (entry.IsKeyboardFocusWithin)
            {
                if (key == Key.Enter && Keyboard.Modifiers != ModifierKeys.Shift) { FinishText(true); e.Handled = true; }
                return;
            }
            if (Keyboard.FocusedElement is TextBox)
            {
                if (key == Key.Enter) { ToggleOutput(); e.Handled = true; }
                return;
            }
            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (key == Key.Z) History(false);
                else if (key == Key.Y) History(true);
                else if (key == Key.C) Save(true);
                else if (key == Key.S) Save(false);
                else return;
            }
            else if (Keyboard.Modifiers == ModifierKeys.None)
            {
                switch (key)
                {
                    case Key.Enter: Save(true); break;
                    case Key.L: StartScroll(); break;
                    case Key.R: Choose(Tool.Box); break;
                    case Key.A: Choose(Tool.Arrow); break;
                    case Key.M: Choose(Tool.Pixelate); break;
                    case Key.P: Choose(Tool.Pen); break;
                    case Key.T: Choose(Tool.Text); break;
                    case Key.B: Choose(Tool.Cover); break;
                    case Key.Space: Choose(null); break;
                    case Key.Tab: opposite = !opposite; LayoutBar(); break;
                    default: return;
                }
            }
            else return;
            e.Handled = true;
        }

        private async void Save(bool toClipboard)
        {
            if (!locked || outputBusy || sampling) return;
            FinishText(true);
            if (!copy.IsEnabled) { if (!showingOutput) ToggleOutput(); return; }
            outputBusy = true;
            try
            {
                string path = null;
                if (!toClipboard)
                {
                    var picker = new SaveFileDialog { Filter = "PNG 图像|*.png", DefaultExt = ".png", AddExtension = true,
                        OverwritePrompt = true, FileName = "HShot-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png" };
                    if (picker.ShowDialog(this) != true) return;
                    path = picker.FileName;
                    if (!String.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
                        throw new ArgumentException("请使用 .png 文件名保存。");
                }
                stage.IsEnabled = false;
                var image = await Document.ExportAsync(width, density);
                if (toClipboard) Editor.CopyImage(image);
                else await Task.Run(() => Editor.SaveToFile(image, path));
                Finished = true;
                Result = (toClipboard ? "已复制图片" : "已保存 PNG") + "   " + image.PixelWidth + " × " + image.PixelHeight + " px";
                outputBusy = false;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message + "\n选区和标注已保留，可重试。", "HShot · 导出未完成", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally { outputBusy = false; stage.IsEnabled = true; }
        }
    }
}
