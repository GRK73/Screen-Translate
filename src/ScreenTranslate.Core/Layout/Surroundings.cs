using ScreenTranslate.Core.Imaging;

namespace ScreenTranslate.Core.Layout;

/// <summary>Measures the plain background around a block, which a longer translation may use.</summary>
internal static class Surroundings
{
    /// <summary>
    /// Counts the plain background columns next to a block, so a longer translation stops at other text and at the
    /// edge of the button, bubble or panel it sits on.
    /// </summary>
    public static int FreeSpace(ScreenImage image, TextBlock block, Rgb background, int direction)
    {
        var b = block.Bounds;
        double height = block.LineHeight;
        int margin = (int)(height * 0.3);
        // To the left only button padding is worth using; growing further would break the alignment of a column.
        int limit = margin + (int)(direction < 0 ? height * 0.8 : Math.Max(b.Width * 0.6, height * 3));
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

    public static bool IsCentred(TextBlock block)
    {
        if (block.Lines.Count < 2) return false;
        double height = block.LineHeight;
        return block.Lines.All(l => Math.Abs(l.Bounds.CenterX - block.Bounds.CenterX) < height * 0.5)
               && block.Lines.Any(l => l.Bounds.X - block.Bounds.X > height);
    }
}
