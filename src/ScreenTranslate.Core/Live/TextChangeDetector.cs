using System.IO.Hashing;
using System.Runtime.InteropServices;
using ScreenTranslate.Core.Imaging;

namespace ScreenTranslate.Core.Live;

/// <param name="Since">When the oldest change in it happened.</param>
/// <param name="IsSettled">False when it is read although it keeps changing.</param>
public readonly record struct ChangedArea(PixelRect Bounds, long Since, bool IsSettled);

/// <summary>
/// Decides which parts of the screen are worth reading again. The screen is divided into tiles; for each tile a hash
/// over every other pixel row is compared with the previous one. A changed tile only counts when there is or was text
/// in it. A change after a quiet time is handed on at once; when more follows, as in scrolling and animations, the
/// area has to stand still for a moment first.
/// </summary>
public sealed class TextChangeDetector
{
    public const int TileWidth = 32, TileHeight = 16;

    private const int SettleTime = 50, QuietTime = 300;
    // Something that never settles, such as subtitles over a video, is read at this interval instead...
    private const int BusyInterval = 1000;
    // ...which doubles up to this limit as long as there turns out to be nothing to translate.
    private const int MaxBusyInterval = 8000;

    private const int EdgeContrast = 24, MinimumEdges = 6;

    private readonly int _width, _height;
    private readonly ulong[] _hashes;
    private readonly bool[] _hasText, _looksLikeText;
    private readonly bool[] _pending;
    private readonly bool[] _sudden;
    private readonly long[] _firstChange, _lastChange;
    private readonly int[] _busyInterval;
    private bool _primed;

    public TextChangeDetector(int width, int height)
    {
        (_width, _height) = (width, height);
        Columns = (width + TileWidth - 1) / TileWidth;
        Rows = (height + TileHeight - 1) / TileHeight;
        int count = Columns * Rows;
        _hashes = new ulong[count];
        _hasText = new bool[count];
        _looksLikeText = new bool[count];
        _pending = new bool[count];
        _sudden = new bool[count];
        _firstChange = new long[count];
        _lastChange = new long[count];
        Array.Fill(_lastChange, -QuietTime);
        _busyInterval = new int[count];
        Array.Fill(_busyInterval, BusyInterval);
    }

    public int Columns { get; }
    public int Rows { get; }

    /// <summary>Compares the part of the frame that was redrawn. Returns whether any text area changed.</summary>
    /// <param name="now">Milliseconds on any steadily increasing clock.</param>
    public bool Update(ReadOnlySpan<byte> pixels, PixelRect redrawn, long now)
    {
        bool changed = false;
        foreach (int tile in Tiles(redrawn))
        {
            ulong hash = Hash(pixels, tile);
            if (hash == _hashes[tile]) continue;
            _hashes[tile] = hash;
            // What it looked like before counts too, because text may disappear before it was ever read.
            bool hadText = _hasText[tile] || _looksLikeText[tile];
            _looksLikeText[tile] = LooksLikeText(pixels, tile);
            if (!_primed || !(hadText || _looksLikeText[tile])) continue;
            if (!_pending[tile]) _firstChange[tile] = now;
            _sudden[tile] = now - _lastChange[tile] >= QuietTime;
            _pending[tile] = true;
            _lastChange[tile] = now;
            changed = true;
        }
        _primed = true;
        return changed;
    }

    /// <summary>Whether a text area inside <paramref name="area"/> changed and has not been handed on yet.</summary>
    public bool IsPending(PixelRect area)
    {
        foreach (int tile in Tiles(area))
            if (_pending[tile]) return true;
        return false;
    }

    /// <summary>The share of the text in an area, from 0 to 1, that changed and has not been handed on yet.</summary>
    public double PendingShare(PixelRect area)
    {
        int all = 0, pending = 0;
        foreach (int tile in Tiles(area))
        {
            if (_pending[tile]) pending++;
            if (_pending[tile] || _hasText[tile] || _looksLikeText[tile]) all++;
        }
        return all == 0 ? 0 : (double)pending / all;
    }

    /// <summary>Puts back an area that was handed on but not read after all.</summary>
    public void Return(ChangedArea area)
    {
        foreach (int tile in Tiles(area.Bounds))
        {
            _firstChange[tile] = _pending[tile] ? Math.Min(_firstChange[tile], area.Since) : area.Since;
            if (!_pending[tile]) _lastChange[tile] = area.Since;
            _pending[tile] = true;
            _sudden[tile] = false;
        }
    }

    /// <summary>Areas that changed and are ready to be read. They count as unchanged afterwards.</summary>
    /// <param name="nextCheck">Milliseconds until another area may become ready without any further change.</param>
    public List<ChangedArea> TakeReady(long now, out int nextCheck)
    {
        nextCheck = int.MaxValue;
        var ready = new List<ChangedArea>();
        if (!_pending.AsSpan().Contains(true)) return ready;
        var visited = new bool[_pending.Length];
        var stack = new Stack<int>();
        var members = new List<int>();
        for (int start = 0; start < _pending.Length; start++)
        {
            if (!_pending[start] || visited[start]) continue;
            members.Clear();
            visited[start] = true;
            stack.Push(start);
            long first = long.MaxValue, last = 0;
            int interval = int.MaxValue;
            bool sudden = true;
            int left = Columns, top = Rows, right = 0, bottom = 0;
            while (stack.Count > 0)
            {
                int tile = stack.Pop(), column = tile % Columns, row = tile / Columns;
                members.Add(tile);
                first = Math.Min(first, _firstChange[tile]);
                last = Math.Max(last, _lastChange[tile]);
                interval = Math.Min(interval, _busyInterval[tile]);
                sudden &= _sudden[tile];
                (left, right) = (Math.Min(left, column), Math.Max(right, column + 1));
                (top, bottom) = (Math.Min(top, row), Math.Max(bottom, row + 1));
                // Tiles up to two apart belong together: words of one line, lines of one paragraph.
                for (int r = Math.Max(0, row - 2); r <= Math.Min(Rows - 1, row + 2); r++)
                for (int c = Math.Max(0, column - 2); c <= Math.Min(Columns - 1, column + 2); c++)
                {
                    int next = r * Columns + c;
                    if (visited[next] || !_pending[next]) continue;
                    visited[next] = true;
                    stack.Push(next);
                }
            }
            bool settled = sudden || now - last >= SettleTime;
            if (!settled && now - first < interval)
            {
                nextCheck = (int)Math.Min(nextCheck, Math.Min(last + SettleTime, first + interval) - now);
                continue;
            }
            foreach (int tile in members)
            {
                _pending[tile] = false;
                _busyInterval[tile] = settled ? BusyInterval : Math.Min(MaxBusyInterval, interval * 2);
            }
            ready.Add(new ChangedArea(PixelRect.FromEdges(left * TileWidth, top * TileHeight, right * TileWidth, bottom * TileHeight).Clamp(_width, _height),
                first, settled));
        }
        return ready;
    }

    /// <summary>Records where text was found after reading, so that its disappearance is noticed as well.</summary>
    /// <param name="translatable">Where that text is worth translating; these places keep being read at the normal pace.</param>
    public void SetText(IEnumerable<PixelRect> lines, IEnumerable<PixelRect> translatable)
    {
        Array.Clear(_hasText);
        foreach (var line in lines)
            foreach (int tile in Tiles(line)) _hasText[tile] = true;
        foreach (var block in translatable)
            foreach (int tile in Tiles(block)) _busyInterval[tile] = BusyInterval;
    }

    private IEnumerable<int> Tiles(PixelRect area)
    {
        area = area.Clamp(_width, _height);
        if (area.Width == 0 || area.Height == 0) yield break;
        for (int row = area.Y / TileHeight; row <= (area.Bottom - 1) / TileHeight; row++)
        for (int column = area.X / TileWidth; column <= (area.Right - 1) / TileWidth; column++)
            yield return row * Columns + column;
    }

    private ReadOnlySpan<byte> Row(ReadOnlySpan<byte> pixels, int tile, int y)
    {
        int x = tile % Columns * TileWidth;
        return pixels.Slice((y * _width + x) * 4, Math.Min(TileWidth, _width - x) * 4);
    }

    private ulong Hash(ReadOnlySpan<byte> pixels, int tile)
    {
        int top = tile / Columns * TileHeight, bottom = Math.Min(_height, top + TileHeight);
        ulong hash = 0;
        for (int y = top; y < bottom; y += 2) hash = XxHash3.HashToUInt64(Row(pixels, tile, y), (long)hash);
        return hash;
    }

    /// <summary>Text has many sharp steps in brightness along a row; gradients, photos and plain areas have few.</summary>
    private bool LooksLikeText(ReadOnlySpan<byte> pixels, int tile)
    {
        int top = tile / Columns * TileHeight, bottom = Math.Min(_height, top + TileHeight), edges = 0;
        for (int y = top; y < bottom; y += 2)
        {
            var row = MemoryMarshal.Cast<byte, uint>(Row(pixels, tile, y));
            for (int x = 1; x < row.Length; x++)
                if (Math.Abs(Brightness(row[x]) - Brightness(row[x - 1])) > EdgeContrast && ++edges >= MinimumEdges) return true;
        }
        return false;
    }

    private static int Brightness(uint bgra) => (int)((bgra & 0xFF) + 2 * (bgra >> 8 & 0xFF) + (bgra >> 16 & 0xFF)) / 4;
}
