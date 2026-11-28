using System.Drawing.Drawing2D;

namespace SIRemote.Workspace;

/// <summary>A tile's background and foreground colour.</summary>
internal readonly struct TilePair
{
    public readonly Color Bg;
    public readonly Color Fg;
    public TilePair(Color bg, Color fg) { Bg = bg; Fg = fg; }
}

/// <summary>Reads a program's own icon for its tile, scaled to 52×52, and keeps a small per-path cache.
/// When the icon cannot be read the tile falls back to a lettered badge (drawn by the tile itself).</summary>
internal static class TileIcons
{
    const int TileSize = 52;
    const int IconSize = 34;

    static readonly object Gate = new();
    static readonly Dictionary<string, Bitmap?> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The three tile colour pairs of the boards (background, foreground), cycled by tile position.</summary>
    public static readonly TilePair[] Palette =
    {
        new(Color.FromArgb(0xEA, 0xF1, 0xF8), Color.FromArgb(0x1B, 0x5E, 0x9E)),
        new(Color.FromArgb(0xE3, 0xF2, 0xE9), Color.FromArgb(0x1E, 0x7A, 0x46)),
        new(Color.FromArgb(0xFB, 0xF3, 0xE4), Color.FromArgb(0x8A, 0x5A, 0x00)),
    };

    /// <summary>The amber pair the boards use for folder tiles.</summary>
    public static TilePair FolderColours => Palette[2];

    /// <summary>A 52×52 bitmap of the program's own icon, or null to use the lettered badge. Cached by path.</summary>
    public static Bitmap? Get(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        lock (Gate)
        {
            if (Cache.TryGetValue(path, out var cached)) return cached;
            Bitmap? bmp = null;
            try
            {
                if (File.Exists(path))
                {
                    using var ico = Icon.ExtractAssociatedIcon(path);
                    if (ico is not null)
                    {
                        bmp = new Bitmap(TileSize, TileSize);
                        using var g = Graphics.FromImage(bmp);
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.SmoothingMode = SmoothingMode.HighQuality;
                        using var full = ico.ToBitmap();
                        const int off = (TileSize - IconSize) / 2;
                        g.DrawImage(full, new Rectangle(off, off, IconSize, IconSize));
                    }
                }
            }
            catch (Exception e)
            {
                try { Log.Write($"workspace: could not read the icon for {Path.GetFileName(path)}: {e.Message}"); } catch { }
                bmp?.Dispose();
                bmp = null;
            }
            Cache[path] = bmp;
            return bmp;
        }
    }

    /// <summary>Drops the cache and its bitmaps. Called when the shell exits.</summary>
    public static void Clear()
    {
        lock (Gate)
        {
            foreach (var b in Cache.Values) b?.Dispose();
            Cache.Clear();
        }
    }
}
