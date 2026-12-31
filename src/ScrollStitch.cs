using System;
using System.Collections.Generic;

namespace HShot
{
    internal enum Join { Added, Still, Uncertain, Limit }

    // Vertical scrolling. Compare only pixels that changed at a fixed screen coordinate,
    // so stationary sidebars and headers do not outweigh moving content. Splice inside
    // the overlap, retaining the first header and the last footer exactly once.
    internal sealed class ScrollStitch
    {
        public const int MinWidth = 96, MinHeight = 128;
        private const int Columns = 48;
        private readonly List<int[]> rows = new List<int[]>();
        private List<int[]> removed;
        private int undoStart;
        private Frame previous;
        public Frame Last { get; private set; }
        public int Height { get { return rows.Count; } }
        public int Width { get { return Last.Width; } }
        public int Count { get; private set; }
        public bool CanUndo { get { return removed != null; } }

        public ScrollStitch(Frame first)
        {
            if (first.Width < MinWidth || first.Height < MinHeight) throw new ArgumentException("滚动选区太小。");
            Append(first, 0);
        }

        private void Append(Frame image, int from)
        {
            Last = image;
            for (int y = from; y < image.Height; y++)
            {
                var row = new int[image.Width];
                Array.Copy(image.Pixels, image.Width * y, row, 0, image.Width);
                rows.Add(row);
            }
            Count++;
        }

        public void Undo()
        {
            if (removed == null) return;
            rows.RemoveRange(undoStart, rows.Count - undoStart);
            rows.AddRange(removed);
            removed = null;
            Last = previous;
            previous = null;
            Count--;
        }

        public Frame Finish()
        {
            var pixels = new int[Width * Height];
            for (int y = 0; y < rows.Count; y++) Array.Copy(rows[y], 0, pixels, y * Width, Width);
            return new Frame(Width, Height, pixels);
        }

        private static bool Differs(int a, int b)
        {
            if ((a & 0xffffff) == (b & 0xffffff)) return false;
            return Math.Abs((a & 255) - (b & 255)) > 16 || Math.Abs(((a >> 8) & 255) - ((b >> 8) & 255)) > 16 ||
                Math.Abs(((a >> 16) & 255) - ((b >> 16) & 255)) > 16;
        }

        internal static bool Stable(Frame a, Frame b)
        {
            if (a == null || b == null || a.Width != b.Width || a.Height != b.Height) return false;
            int max = Math.Max(5, a.Pixels.Length / 35000);
            for (int i = 0; i < a.Pixels.Length; i += 53)
                if (Differs(a.Pixels[i], b.Pixels[i]) && --max <= 0) return false;
            return true;
        }

        private static int[] Sample(Frame frame)
        {
            var data = new int[frame.Height * Columns];
            int margin = Math.Min(22, frame.Width / 14);
            for (int x = 0; x < Columns; x++)
            {
                // Slightly stagger the sample columns so they do not line up with a grid or glyph spacing.
                int px = margin + (int)((x + (x * 17 % 29) / 29.0) * (frame.Width - 2 * margin) / Columns);
                for (int y = 0; y < frame.Height; y++) data[y * Columns + x] = frame.Pixels[y * frame.Width + px];
            }
            return data;
        }

        internal static int Offset(Frame a, Frame b, out int seam)
        {
            if (b.Width != a.Width || b.Height != a.Height) throw new ArgumentException("滚动期间选区尺寸发生了变化。");
            seam = 0;
            int[] old = Sample(a), now = Sample(b);
            var changed = new bool[old.Length];
            var dirty = new List<int>();
            int total = 0;
            for (int y = 0, k = 0; y < a.Height; y++)
            {
                int count = 0;
                for (int x = 0; x < Columns; x++, k++)
                {
                    changed[k] = Differs(old[k], now[k]);
                    if (changed[k]) count++;
                }
                if (count >= 1) dirty.Add(y);
                total += count;
            }
            if (dirty.Count < 4 || total < 16) return 0;
            int trim = dirty.Count / 100;
            int start = dirty[trim], end = dirty[dirty.Count - trim - 1] + 1;
            int range = end - start;
            if (range < 28) return 0;
            int limit = Math.Min(a.Height * 4 / 5, range - Math.Max(24, range / 5));
            int step = Math.Max(1, range / 170);
            double best = Double.MaxValue, runner = Double.MaxValue;
            int winner = 0;
            for (int delta = 1; delta <= limit; delta++)
            {
                int shift = delta * Columns, amount = 0, errors = 0, detailed = 0;
                for (int y = start; y < end - delta; y += step)
                {
                    int j = y * Columns, stop = j + Columns;
                    // Only a moving, detailed overlap is evidence of alignment.
                    for (int k = j; k < stop; k++)
                    {
                        if (!changed[k] && !changed[k + shift]) continue;
                        amount++;
                        if (Differs(old[k + shift], now[k])) errors++;
                        else if (Differs(now[k], now[k + Columns])) detailed++;
                    }
                }
                if (amount < 18 || detailed < 5 || errors > amount * .28) continue;
                double cost = errors / (double)amount;
                if (cost < best)
                {
                    if (Math.Abs(winner - delta) > 2) runner = best;
                    best = cost;
                    winner = delta;
                }
                else if (Math.Abs(winner - delta) > 2 && cost < runner) runner = cost;
            }
            // With repeating rows there may be several equally valid offsets. Never guess.
            if (winner == 0 || best > .22 || runner - best < .012) return -1;
            seam = (start + end - winner) / 2;
            return winner;
        }

        public Join TryAdd(Frame next)
        {
            int seam;
            int step = Offset(Last, next, out seam);
            if (step == 0) return Join.Still;
            if (step < 0) return Join.Uncertain;
            if (Height + step > Sizing.MaxEdge || (long)Width * (Height + step) > Sizing.MaxPixels) return Join.Limit;
            previous = Last;
            undoStart = Height - Last.Height + step + seam;
            removed = rows.GetRange(undoStart, Height - undoStart);
            rows.RemoveRange(undoStart, Height - undoStart);
            Append(next, seam);
            return Join.Added;
        }
    }
}
