using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace HShot
{
    internal sealed partial class Editor
    {
        private readonly Dictionary<Tool, Button> buttons = new Dictionary<Tool, Button>();
        private readonly List<Button> colors = new List<Button>();
        internal static readonly string[] ToolNames = { "裁剪", "矩形", "箭头", "画笔", "马赛克", "遮盖", "文字" };
        internal static readonly string[] ToolTips =
        {
            "拖出要保留的区域，松开生效。可撤销裁剪。",
            "在需要强调的位置拖出空心矩形。",
            "从起点拖向目标。按住 Shift 可画水平或垂直箭头。",
            "按住鼠标绘制，单击可标记一个点。",
            "框选需要模糊的区域。敏感信息请用实色遮盖。",
            "拖动绘制不透明黑框。导出时始终置于最上层。",
            "单击图片确定起点，输入文字。支持中文和换行。"
        };
        private bool changingSize;

        internal static readonly string[] ToolIcons =
            {
                "M5,1 L5,15 19,15 M1,5 L15,5 15,19",
                "M2,3 H18 V17 H2 Z",
                "M3,17 L17,3 M7,3 H17 V13",
                "M3,13 L14,2 18,6 7,17 2,18 Z M12,4 L16,8",
                "M2,2 H8 V8 H2 Z M12,2 H18 V8 H12 Z M2,12 H8 V18 H2 Z M12,12 H18 V18 H12 Z",
                "M2,4 H18 V16 H2 Z M2,9 L7,4 M2,15 L13,4 M7,16 L18,5 M13,16 L18,11",
                "M2,6 V3 H18 V6 M10,3 V17 M6,17 H14"
            };
        internal static readonly string[] ColorNames = { "红色", "橙色", "绿色", "蓝色", "紫色", "黑色", "白色" };
        internal static readonly string[] Palette = { "#E53C41", "#E78111", "#008569", "#156AD9", "#8550C7", "#192F3F", "#FFFFFF" };

        private void BuildToolbar()
        {
            foreach (Tool tool in Enum.GetValues(typeof(Tool)))
            {
                var id = tool;
                var panel = new StackPanel { Orientation = Orientation.Horizontal };
                var path = new Path { Data = Geometry.Parse(ToolIcons[(int)tool]), Width = 17, Height = 17, Stretch = Stretch.Uniform,
                    StrokeThickness = 1.65, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round, VerticalAlignment = VerticalAlignment.Center };
                panel.Children.Add(path);
                panel.Children.Add(new TextBlock { Text = ToolNames[(int)tool], Margin = new Thickness(7, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center });
                var b = new Button { Content = panel, Padding = new Thickness(11, 0, 11, 0), ToolTip = ToolTips[(int)tool] };
                System.Windows.Automation.AutomationProperties.SetName(b, ToolNames[(int)tool]);
                b.Click += delegate { SetTool(id); };
                buttons.Add(tool, b);
                Find<StackPanel>("Tools").Children.Add(b);
            }
            for (int i = 0; i < Palette.Length; i++)
            {
                var c = (Color)ColorConverter.ConvertFromString(Palette[i]);
                var dot = new Ellipse { Fill = new SolidColorBrush(c), Width = 18, Height = 18,
                    Stroke = c == System.Windows.Media.Colors.White ? Brushes.LightGray : null };
                var color = new Button { Content = dot, ToolTip = ColorNames[i], Margin = new Thickness(0, 0, 2, 0),
                    Width = 27, Height = 27, Padding = new Thickness(0), Tag = c };
                System.Windows.Automation.AutomationProperties.SetName(color, ColorNames[i]);
                color.Click += delegate { canvas.Ink = c; HighlightColor(); };
                colors.Add(color);
                Find<StackPanel>("Swatches").Children.Add(color);
            }
            Find<ComboBox>("Weight").SelectionChanged += delegate
            {
                var item = Find<ComboBox>("Weight").SelectedItem as ComboBoxItem;
                if (item == null || changingSize) return;
                double size = (int)item.Tag;
                if (canvas.Tool == Tool.Text) canvas.FontPixels = size;
                else if (canvas.Tool == Tool.Pixelate) canvas.BlockPixels = size;
                else canvas.Thickness = size;
            };
            HighlightColor();
        }

        private void HighlightColor()
        {
            foreach (var item in colors)
            {
                item.BorderBrush = ((Color)item.Tag == canvas.Ink) ? (Brush)Window.FindResource("Teal") : Brushes.Transparent;
                item.Background = ((Color)item.Tag == canvas.Ink) ? (Brush)Window.FindResource("Soft") : Brushes.Transparent;
            }
        }

        private void SetTool(Tool tool)
        {
            canvas.Cancel();
            canvas.Tool = tool;
            canvas.Cursor = tool == Tool.Text ? Cursors.IBeam : Cursors.Cross;
            foreach (var item in buttons)
            {
                bool selected = item.Key == tool;
                var button = item.Value;
                button.Background = selected ? (Brush)Window.FindResource("Soft") : Brushes.Transparent;
                button.Foreground = (Brush)Window.FindResource(selected ? "Teal" : "Text");
                var panel = (StackPanel)button.Content;
                ((Path)panel.Children[0]).Stroke = button.Foreground;
            }
            Find<TextBlock>("ToolName").Text = ToolNames[(int)tool];
            Find<TextBlock>("Tip").Text = ToolTips[(int)tool];
            bool text = tool == Tool.Text, pixel = tool == Tool.Pixelate;
            bool canSetSize = tool != Tool.Cover && tool != Tool.Crop;
            Find<StackPanel>("Swatches").IsEnabled = canSetSize && !pixel;
            Find<StackPanel>("Swatches").Opacity = canSetSize && !pixel ? 1 : .35;
            Find<DockPanel>("WeightRow").IsEnabled = canSetSize;
            Find<TextBlock>("WeightLabel").Text = text ? "字号" : pixel ? "色块大小" : "线宽";
            var sizes = Find<ComboBox>("Weight");
            changingSize = true;
            sizes.Items.Clear();
            int[] choices = text ? new[] { 12, 16, 20, 24, 32, 40, 48, 64, 80, 96 } :
                pixel ? new[] { 6, 10, 14, 18, 24, 32, 48, 64 } : new[] { 1, 2, 3, 4, 6, 8, 12, 18 };
            double current = text ? canvas.FontPixels : pixel ? canvas.BlockPixels : canvas.Thickness;
            foreach (var n in choices)
            {
                var item = new ComboBoxItem { Content = n + " px", Tag = n };
                sizes.Items.Add(item);
                if (n == current) sizes.SelectedItem = item;
            }
            changingSize = false;
        }

        private void AddText(Mark mark)
        {
            var panel = new StackPanel { Margin = new Thickness(20) };
            var prompt = new Window { Owner = Window, Title = "添加文字", ShowInTaskbar = false, Width = 436,
                SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = panel, FontFamily = Window.FontFamily, FontSize = 14 };
            panel.Children.Add(new TextBlock { Text = "输入标注文字", FontWeight = FontWeights.DemiBold });
            var box = new TextBox { AcceptsReturn = true, MaxLength = 2048, Padding = new Thickness(8),
                Margin = new Thickness(0, 10, 0, 12), Height = 105, FontSize = 16, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
            panel.Children.Add(box);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancel = new Button { Content = "取消", IsCancel = true, Style = (Style)Window.FindResource("Outline") };
            var apply = new Button { Content = "添加   Ctrl + Enter", Style = (Style)Window.FindResource("Primary") };
            apply.Click += delegate { prompt.DialogResult = true; };
            row.Children.Add(cancel);
            row.Children.Add(apply);
            panel.Children.Add(row);
            prompt.ContentRendered += delegate { box.Focus(); };
            prompt.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
                { e.Handled = true; prompt.DialogResult = true; }
            };
            if (prompt.ShowDialog() != true || String.IsNullOrWhiteSpace(box.Text)) return;
            mark.Text = box.Text;
            edit.Add(mark);
            Changed();
        }
    }
}
