using ScreenTranslate.Core.Imaging;
using ScreenTranslate.Core.Ocr;

namespace ScreenTranslate.Core.Layout;

/// <summary>Measures the plain background around a block, which a longer translation may use.</summary>
internal static class Surroundings
{
    /// <summary>
    /// Counts the plain background columns next to a block, so a longer translation stops at other text and at the
    /// edge of the button, bubble or panel it sits on.
    /// </summary>
    public static int FreeSpace(ScreenImage image, TextBlock block, Rgb background, bool centred, int direction)
    {
        var b = block.Bounds;
        double height = block.LineHeight;
        int margin = (int)(height * 0.3);
        // Left of left-aligned text only button padding is worth using; growing further would break the alignment of a column.
        int limit = margin + (int)(direction < 0 && !centred ? height * 0.8 : Math.Max(b.Width * 0.6, height * 3));
        int free = 0;
        while (free < limit)
        {
            int column = direction < 0 ? b.X - 1 - free : b.Right + free;
            if (column < 0 || column >= image.Width || !IsPlain(column)) break;
            free++;
        }
        return Math.Max(0, free - margin);

        bool IsPlain(int column)
        {
            for (int y = b.Y; y < b.Bottom; y++)
                if (!IsBackground(image, column, y, background)) return false;
            return true;
        }
    }

    /// <summary>
    /// The block including tails such as those of y and g that reach a little beyond the detected box and would
    /// otherwise stick out from under the translation.
    /// </summary>
    public static PixelRect WithTails(ScreenImage image, TextBlock block, Rgb background) =>
        WithTails(image, block.Bounds, block.LineHeight, background);

    public static PixelRect WithTails(ScreenImage image, PixelRect b, double lineHeight, Rgb background)
    {
        int limit = Math.Max(3, (int)(lineHeight * 0.15));
        return PixelRect.FromEdges(b.X, b.Y - Tail(b.Y, -1), b.Right, b.Bottom + Tail(b.Bottom - 1, 1));

        // Rows with text following the outermost row of the box; none when there is no end to them, as on a picture.
        int Tail(int row, int step)
        {
            if (IsPlain(row)) return 0;
            int tail = 0;
            for (row += step; tail <= limit && row >= 0 && row < image.Height && !IsPlain(row); row += step) tail++;
            return tail > limit ? 0 : tail;
        }

        bool IsPlain(int row)
        {
            for (int x = b.X; x < b.Right; x++)
                if (!IsBackground(image, x, row, background)) return false;
            return true;
        }
    }

    public static int FreeVertical(ScreenImage image, TextBlock block, Rgb background)
    {
        var b = block.Bounds;
        int limit = (int)(block.LineHeight * 1.6);
        // Leave half of the gap to the block on the other side, which may grow as well.
        return Math.Min(Count(b.Y - 1, -1), Count(b.Bottom, 1)) / 2;

        int Count(int row, int step)
        {
            int free = 0;
            while (free < limit && row >= 0 && row < image.Height && IsPlain(row)) (free, row) = (free + 1, row + step);
            return free;
        }

        bool IsPlain(int row)
        {
            for (int x = b.X; x < b.Right; x++)
                if (!IsBackground(image, x, row, background)) return false;
            return true;
        }
    }

    private static bool IsBackground(ScreenImage image, int x, int y, Rgb background)
    {
        int p = (y * image.Width + x) * 4;
        return Math.Abs(image.Pixels[p] - background.B) <= 12 && Math.Abs(image.Pixels[p + 1] - background.G) <= 12
            && Math.Abs(image.Pixels[p + 2] - background.R) <= 12;
    }

    /// <summary>
    /// Lines of a centred paragraph share their centre but not their left edge. A single line, or lines of the same
    /// width, are centred when they have the same distance to both edges of the button, card or window they are on,
    /// unless that is a chat bubble, which is just as wide as its left-aligned text.
    /// </summary>
    public static bool IsCentred(ScreenImage image, TextBlock block, Rgb background)
    {
        double half = block.LineHeight * 0.5;
        if (Spread(l => l.Bounds.CenterX) >= half) return false;
        return Spread(l => l.Bounds.X) > half || HasEqualSides(image, block, background);

        double Spread(Func<TextLine, double> position) => block.Lines.Max(position) - block.Lines.Min(position);
    }

    private static bool HasEqualSides(ScreenImage image, TextBlock block, Rgb background)
    {
        // Rows at the top and bottom may touch the rounded corners of a button.
        var b = block.Bounds;
        int inset = b.Height / 5, top = b.Y + inset, rows = b.Height - 2 * inset;
        // The detected box is a few pixels wider than the text, not equally on both sides.
        int left = b.X, right = b.Right - 1;
        while (left < right && Foreign(left) == 0) left++;
        while (right > left && Foreign(right) == 0) right--;

        int leftSide = PlainUntilEdge(left, -1), rightSide = PlainUntilEdge(right, 1);
        return leftSide >= 0 && rightSide >= 0 && Math.Abs(leftSide - rightSide) <= Math.Max(3, (leftSide + rightSide) * 0.015)
            && !IsBubble(image, block, background, left - leftSide, right + rightSide);

        // Number of plain columns up to a vertical edge, or -1 when something else comes first, such as other text.
        int PlainUntilEdge(int column, int step)
        {
            int plain = 0;
            for (column += step; column >= 0 && column < image.Width; column += step, plain++)
            {
                int foreign = Foreign(column);
                if (foreign > 0) return foreign == rows ? plain : -1;
            }
            return plain;
        }

        // Pixels of a column that are not background.
        int Foreign(int column)
        {
            int count = 0;
            for (int y = top; y < top + rows; y++)
                if (!IsBackground(image, column, y, background)) count++;
            return count;
        }
    }

    /// <summary>
    /// Tells a chat bubble from a button of the same shape: it holds a sentence, or it is in a column of boxes that
    /// line up on one side only.
    /// </summary>
    /// <param name="left">First column of the box around the text.</param>
    /// <param name="right">Last column of the box.</param>
    private static bool IsBubble(ScreenImage image, TextBlock block, Rgb background, int left, int right)
    {
        var b = block.Bounds;
        double height = block.LineHeight;
        // Only a box that fits its text; wider ones are cards, windows and buttons of a fixed width.
        if (left <= 0 || right >= image.Width - 1 || b.X - left > height * 1.2 || right - b.Right > height * 1.2) return false;
        // Little else is in it, such as the name of the sender. A card has a heading or buttons as well.
        int column = (left + b.X) / 2, limit = (int)(height * 2.5), rest = 0;
        for (int y = b.Y - 1; rest <= limit && y >= 0 && IsBackground(image, column, y, background); y--) rest++;
        for (int y = b.Bottom; rest <= limit && y < image.Height && IsBackground(image, column, y, background); y++) rest++;
        if (rest > limit) return false;
        return IsSentence(block.Text) || IsInColumn(image, b, height, background, left, right);
    }

    /// <summary>Labels are short and have no punctuation, except for the dots of "Save as...".</summary>
    private static bool IsSentence(string text) => BlockBuilder.TextLength(text) is var length
        && (length >= 14 || length >= 5 && (text[^1] is '?' or '!' or '？' or '！' or '。' or '．' or '～'
            || text[^1] == '.' && !text.EndsWith("..") || text.AsSpan().ContainsAny("，、。") || text.Contains(", ")));

    /// <summary>
    /// Looks above and below for a box of the same colour that shares one side but not the other, with nothing in between
    /// on that side. Buttons and tags have others next to them, or text of the page above and below.
    /// </summary>
    private static bool IsInColumn(ScreenImage image, PixelRect b, double height, Rgb background, int left, int right)
    {
        const int Tolerance = 2;
        int line = (int)height, corner = Math.Max(2, line / 4);
        if (HasNeighbour(left, -1) || HasNeighbour(right, 1)) return false;
        // Columns between the edge and the text, where nothing interrupts the box from top to bottom.
        return HasSibling(left, b.X) || HasSibling(b.Right, right);

        bool HasNeighbour(int edge, int step)
        {
            // An outlined box on a page of its own colour has the page next to it, not another box.
            int x = edge + 3 * step, y = b.Y + b.Height / 2;
            if (!IsInside(x) || IsBackground(image, x, y, background)) return false;
            for (int i = 0; i < line && IsInside(x); i++, x += step)
                if (IsBackground(image, x, y, background)) return true;
            return false;
        }

        bool HasSibling(int from, int to)
        {
            int column = (from + to) / 2, top = b.Y, bottom = b.Bottom - 1;
            while (top > 0 && IsBackground(image, column, top - 1, background)) top--;
            while (bottom < image.Height - 1 && IsBackground(image, column, bottom + 1, background)) bottom++;
            var own = Sides(column, top);
            return Find(top - 1, -1) || Find(bottom + 1, 1);

            // No text in these rows, apart from the blurred edges of the boxes.
            bool IsEmpty(int firstRow, int endRow)
            {
                for (int y = firstRow + corner; y < endRow - corner; y++)
                {
                    int p = (y * image.Width + column) * 4;
                    var colour = new Rgb(image.Pixels[p + 2], image.Pixels[p + 1], image.Pixels[p]);
                    for (int x = from; x < to; x++)
                        if (!IsBackground(image, x, y, colour)) return false;
                }
                return true;
            }

            // Bubbles of the other person may be in between, on the other side.
            bool Find(int row, int step)
            {
                for (int gap = 0; gap < line * 5 && row >= 0 && row < image.Height; row += step)
                {
                    int start = row;
                    while (row >= 0 && row < image.Height && IsBackground(image, column, row, background)) row += step;
                    int length = Math.Abs(row - start);
                    if (length < line)
                    {
                        gap += length + 1;
                        continue;
                    }
                    var other = Sides(column, Math.Min(start, row - step));
                    bool sameLeft = Math.Abs(own.Left - other.Left) <= Tolerance, sameRight = Math.Abs(own.Right - other.Right) <= Tolerance;
                    if (sameLeft != sameRight) return IsEmpty(step < 0 ? start + 1 : bottom + 1, step < 0 ? top : start);
                    gap += length + 1;
                }
                return false;
            }
        }

        // The widest of the first rows of a box, which are above its text; equal corners shorten them equally.
        (int Left, int Right) Sides(int column, int top)
        {
            int first = column, last = column;
            for (int y = top; y < Math.Min(image.Height, top + corner); y++)
            {
                int x = column;
                while (x > 0 && IsBackground(image, x - 1, y, background)) x--;
                first = Math.Min(first, x);
                x = column;
                while (x < image.Width - 1 && IsBackground(image, x + 1, y, background)) x++;
                last = Math.Max(last, x);
            }
            return (first, last);
        }

        bool IsInside(int x) => x >= 0 && x < image.Width;
    }
}
