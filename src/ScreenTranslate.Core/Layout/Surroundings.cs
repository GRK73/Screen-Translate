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
    /// width, are centred when they have the same distance to both edges of the button, card or window they are on.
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
        return leftSide >= 0 && rightSide >= 0 && Math.Abs(leftSide - rightSide) <= Math.Max(3, (leftSide + rightSide) * 0.015);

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
}
