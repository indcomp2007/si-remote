using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace SIRemote.Workspace;

// 2.3: the pieces of the SI Remote file window that are not the window itself: what a drive and an entry are, the file icons
// (SHGetFileInfo), the window's own clipboard, the remembered window size, and the copy / move / delete job with progress.
// See docs/CONTRACT-2.3.md "Own file window (B)".

/// <summary>One of the person's drives as the workspace mapped it: "X:\" with the name the administrator gave it.</summary>
internal sealed class FileDrive
{
    public string Letter = "";        // "X" (upper case, no colon)
    public string Name = "";          // the folder's name on the tile, e.g. "Accounts"
    public bool ReadOnly;
    /// <summary>2.6: a root that is not a drive letter — the "My PC" tile opens the PC's transfer folder at \\tsclient\&lt;letter&gt;.</summary>
    public string? RootPath;
    public bool IsPc => RootPath is not null;
    public string Root => RootPath ?? Letter + @":\";
    public string Label => IsPc ? Name : $"{Name} ({Letter}:)";
}

/// <summary>One row of the list: a file or a folder of the current folder.</summary>
internal sealed class FileEntry
{
    public string Path = "";
    public string Name = "";
    public bool IsDir;
    public long Size;                 // files only
    public DateTime Modified;
    public string TypeName = "";      // "File folder", "Text Document", …
    public int IconIndex;             // into ShellIcons.Images
}

/// <summary>Helpers shared by the window and the job: names, sizes, what may be opened, plain-sentence errors.</summary>
internal static class FilesOps
{
    /// <summary>Extensions that are never opened from the file window: a double-click on one of these would start a program.</summary>
    static readonly HashSet<string> ProgramExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".bat", ".cmd", ".ps1", ".vbs", ".js", ".lnk", ".url",
        // the same family, refused for the same reason
        ".com", ".scr", ".pif", ".jse", ".vbe", ".wsf", ".wsh", ".msc", ".reg", ".hta", ".cpl", ".psm1", ".psd1", ".ps1xml", ".appref-ms",
    };

    public const string ProgramsRefused = "Programs cannot be started from here.";

    public static bool IsProgramFile(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Length > 0 && ProgramExtensions.Contains(ext);
    }

    /// <summary>Opens a document with its default program (ShellExecute). Returns null, or a plain sentence saying why it did not open.</summary>
    public static string? OpenWithDefault(string path)
    {
        if (IsProgramFile(path)) return ProgramsRefused;
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) ?? "" });
            return null;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1155)   // ERROR_NO_ASSOCIATION
        {
            return $"No program on this server opens {Path.GetFileName(path)}.";
        }
        catch (Win32Exception e) when (e.NativeErrorCode is 5 or 1260)   // access denied; blocked by policy (program block)
        {
            return $"{Path.GetFileName(path)} cannot be opened here.";
        }
        catch (Exception e)
        {
            Log.Write($"files: open '{path}': {e.Message}");
            return $"{Path.GetFileName(path)} could not be opened.";
        }
    }

    /// <summary>"12.4 MB" style, or "" for folders.</summary>
    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        double v = bytes / 1024.0;
        if (v < 1024) return v.ToString("0.#") + " KB";
        v /= 1024;
        if (v < 1024) return v.ToString("0.#") + " MB";
        v /= 1024;
        if (v < 1024) return v.ToString("0.##") + " GB";
        v /= 1024;
        return v.ToString("0.##") + " TB";
    }

    /// <summary>Null when the name can be used for a new file or folder; otherwise the sentence to show.</summary>
    public static string? CheckName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Type a name.";
        if (name.Trim() != name || name.EndsWith('.')) return "A name cannot start or end with a space or a dot.";
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('\\') || name.Contains('/'))
            return "A name cannot contain any of these characters: \\ / : * ? \" < > |";
        if (name is "." or "..") return "That name cannot be used.";
        var bare = Path.GetFileNameWithoutExtension(name).ToUpperInvariant();
        if (bare is "CON" or "PRN" or "AUX" or "NUL" || (bare.Length == 4 && (bare.StartsWith("COM") || bare.StartsWith("LPT")) && char.IsDigit(bare[3])))
            return "That name is reserved by Windows.";
        if (name.Length > 200) return "The name is too long.";
        return null;
    }

    /// <summary>"New folder", "New folder (2)", … — the first that does not exist in <paramref name="dir"/>.</summary>
    public static string UniqueName(string dir, string baseName)
    {
        var candidate = baseName;
        for (var i = 2; i < 10000; i++)
        {
            var full = Path.Combine(dir, candidate);
            if (!File.Exists(full) && !Directory.Exists(full)) return candidate;
            var ext = Path.GetExtension(baseName);
            var stem = ext.Length > 0 ? baseName[..^ext.Length] : baseName;
            candidate = $"{stem} ({i}){ext}";
        }
        return Guid.NewGuid().ToString("N")[..8];
    }

    /// <summary>True when <paramref name="path"/> is <paramref name="root"/> or inside it (both full paths).</summary>
    public static bool IsInside(string path, string root)
    {
        var r = root.TrimEnd('\\') + "\\";
        var p = path.TrimEnd('\\') + "\\";
        return p.StartsWith(r, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The plain reason for a file error, for "X could not be copied: &lt;reason&gt;".</summary>
    public static string Reason(Exception e)
    {
        switch (e)
        {
            case UnauthorizedAccessException: return "you do not have permission";
            case PathTooLongException: return "the name is too long";
            case FileNotFoundException or DirectoryNotFoundException: return "it is no longer there";
            case OperationCanceledException: return "it was cancelled";
            case IOException io:
                var code = io.HResult & 0xFFFF;
                return code switch
                {
                    0x20 or 0x21 => "it is open in another program",            // sharing violation / lock violation
                    0x70 or 0x27 => "there is not enough space on the drive",   // disk full
                    0x50 or 0xB7 => "something with that name already exists",  // file exists / already exists
                    0x5 => "you do not have permission",
                    0x91 => "the folder is not empty",
                    _ => io.Message.TrimEnd('.'),
                };
            default: return e.Message.TrimEnd('.');
        }
    }

    /// <summary>"3 items", "1 item".</summary>
    public static string Items(int n) => n == 1 ? "1 item" : $"{n} items";
}

/// <summary>Small file icons from the shell (SHGetFileInfo), cached by extension, for the list's ImageList.</summary>
internal sealed class ShellIcons : IDisposable
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHGetFileInfoW")]
    static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr hIcon);

    const uint SHGFI_ICON = 0x100, SHGFI_SMALLICON = 0x1, SHGFI_USEFILEATTRIBUTES = 0x10, SHGFI_TYPENAME = 0x400;
    const uint FILE_ATTRIBUTE_NORMAL = 0x80, FILE_ATTRIBUTE_DIRECTORY = 0x10;

    readonly Dictionary<string, (int Index, string Type)> cache = new(StringComparer.OrdinalIgnoreCase);

    public ImageList Images { get; } = new() { ColorDepth = ColorDepth.Depth32Bit, ImageSize = new Size(16, 16) };

    public ShellIcons()
    {
        // index 0: a plain folder, index 1: a plain file, so a row always has an icon even when the shell gives none
        Images.Images.Add(DrawnGlyph("folder", Color.FromArgb(0xE0, 0xA8, 0x2E)));
        Images.Images.Add(DrawnGlyph("file", Color.FromArgb(0x8A, 0x94, 0xA6)));
    }

    /// <summary>The icon index and type name for a folder or for a file with this name (by extension; the file is not read).</summary>
    public (int Index, string Type) For(string name, bool isDir)
    {
        var key = isDir ? "<dir>" : Path.GetExtension(name);
        if (key.Length == 0) key = "<none>";
        lock (cache)
        {
            if (cache.TryGetValue(key, out var hit)) return hit;
            var result = (isDir ? 0 : 1, isDir ? "File folder" : "File");
            try
            {
                var info = new SHFILEINFO();
                var attrs = isDir ? FILE_ATTRIBUTE_DIRECTORY : FILE_ATTRIBUTE_NORMAL;
                var probe = isDir ? "folder" : (key == "<none>" ? "file" : "file" + key);
                var r = SHGetFileInfo(probe, attrs, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), SHGFI_ICON | SHGFI_SMALLICON | SHGFI_USEFILEATTRIBUTES | SHGFI_TYPENAME);
                if (r != IntPtr.Zero)
                {
                    var type = string.IsNullOrWhiteSpace(info.szTypeName) ? result.Item2 : info.szTypeName;
                    var index = result.Item1;
                    if (info.hIcon != IntPtr.Zero)
                    {
                        try
                        {
                            using var ico = Icon.FromHandle(info.hIcon);
                            using var bmp = ico.ToBitmap();
                            Images.Images.Add((Bitmap)bmp.Clone());
                            index = Images.Images.Count - 1;
                        }
                        finally { DestroyIcon(info.hIcon); }
                    }
                    result = (index, type);
                }
            }
            catch (Exception e) { try { Log.Write($"files: icon for '{key}': {e.Message}"); } catch { } }
            cache[key] = result;
            return result;
        }
    }

    static Bitmap DrawnGlyph(string glyph, Color color)
    {
        var bmp = new Bitmap(16, 16);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        FilesGlyphs.Draw(g, glyph, new RectangleF(1, 1, 14, 14), color, 1.5f);
        return bmp;
    }

    public void Dispose() => Images.Dispose();
}

/// <summary>
/// The file window's own clipboard: a small file in the person's profile, read by every SI Remote file window of this person and by
/// nothing else. Copy / Cut / Paste work between windows through it; the Windows clipboard is never used, so nothing can be pasted into
/// Explorer or another program.
/// </summary>
internal static class FilesClip
{
    sealed class Clip
    {
        public string Op { get; set; } = "copy";       // copy | cut
        public List<string> Paths { get; set; } = new();
        public DateTime At { get; set; }
    }

    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SIRemote", "files-clip.json");

    public static void Set(bool cut, IEnumerable<string> paths)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(new Clip { Op = cut ? "cut" : "copy", Paths = paths.ToList(), At = DateTime.Now }, Json));
        }
        catch (Exception e) { Log.Write($"files: clipboard write: {e.Message}"); }
    }

    /// <summary>What is on the clipboard: the paths that still exist and whether they are to be moved. Empty when there is nothing.</summary>
    public static (bool Cut, List<string> Paths) Get()
    {
        try
        {
            if (!File.Exists(FilePath)) return (false, new List<string>());
            var clip = JsonSerializer.Deserialize<Clip>(File.ReadAllText(FilePath), Json);
            if (clip is null) return (false, new List<string>());
            var paths = clip.Paths.Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
            return (clip.Op == "cut", paths);
        }
        catch (Exception e) { Log.Write($"files: clipboard read: {e.Message}"); return (false, new List<string>()); }
    }

    public static bool HasContent() => Get().Paths.Count > 0;

    public static void Clear()
    {
        try { File.Delete(FilePath); } catch { }
    }
}

/// <summary>The window size the person last used (%LocalAppData%\SIRemote\files.json).</summary>
internal sealed class FilesSettings
{
    public int Width { get; set; }
    public int Height { get; set; }
    public bool Maximized { get; set; }

    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SIRemote", "files.json");

    public static FilesSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize<FilesSettings>(File.ReadAllText(FilePath), Json);
                if (s is not null) return s;
            }
        }
        catch (Exception e) { Log.Write($"files: settings read: {e.Message}"); }
        return new FilesSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch (Exception e) { Log.Write($"files: settings write: {e.Message}"); }
    }
}

/// <summary>What a <see cref="FileJob"/> does.</summary>
internal enum FileJobKind { Copy, Move, Delete }

/// <summary>
/// One copy, move or delete of a set of files and folders, run on its own thread with progress and a cancel flag. Files are copied in a
/// loop (one stream copy per file, so a cancel takes effect within a moment and the half-written file is removed). Problems are collected
/// as plain sentences, one per item, and never stop the other items. Nothing goes to the Recycle Bin.
/// </summary>
internal sealed class FileJob
{
    public FileJobKind Kind { get; }
    public IReadOnlyList<string> Sources { get; }
    public string? Destination { get; }        // the folder the items go into (copy / move)
    public bool Replace { get; set; }           // overwrite files that already exist at the destination (else they are skipped)

    readonly CancellationTokenSource cancel = new();
    long totalBytes, doneBytes;
    int totalItems, doneItems;      // progress units: every file and folder inside the sources
    int doneTop;                    // the sources that were finished (for "3 items copied.")
    readonly List<string> errors = new();

    /// <summary>Called on the job's thread: a short line and a 0..1 fraction. The window marshals it to its own thread.</summary>
    public event Action<string, double>? Progress;
    /// <summary>Called on the job's thread when everything is finished: the sentences of what went wrong (empty when nothing did) and whether it was cancelled.</summary>
    public event Action<List<string>, bool>? Finished;

    public FileJob(FileJobKind kind, IEnumerable<string> sources, string? destination)
    {
        Kind = kind;
        Sources = sources.ToList();
        Destination = destination;
    }

    public bool Cancelled => cancel.IsCancellationRequested;
    /// <summary>The sentences of what went wrong so far (complete once <see cref="Finished"/> was raised).</summary>
    public IReadOnlyList<string> Errors => errors;
    public void Cancel() { try { cancel.Cancel(); } catch { } }

    /// <summary>The plain sentence for the title of the progress window: "Copying 3 items…".</summary>
    public string Title => Kind switch
    {
        FileJobKind.Copy => $"Copying {FilesOps.Items(Sources.Count)}…",
        FileJobKind.Move => $"Moving {FilesOps.Items(Sources.Count)}…",
        _ => $"Deleting {FilesOps.Items(Sources.Count)}…",
    };

    /// <summary>The sentence for the toast when it is done: "3 items copied."</summary>
    public string DoneText(bool cancelled) => (cancelled ? "Stopped. " : "") + Kind switch
    {
        FileJobKind.Copy => $"{FilesOps.Items(doneTop)} copied.",
        FileJobKind.Move => $"{FilesOps.Items(doneTop)} moved.",
        _ => $"{FilesOps.Items(doneTop)} deleted.",
    };

    /// <summary>True when the destination is one of the sources or inside one of them (a folder cannot be copied into itself).</summary>
    public static bool DestinationInsideSource(IEnumerable<string> sources, string destination) =>
        sources.Any(s => Directory.Exists(s) && FilesOps.IsInside(destination, s));

    /// <summary>The names that already exist at the destination (so the window can ask before replacing them).</summary>
    public List<string> Conflicts()
    {
        var list = new List<string>();
        if (Destination is null) return list;
        foreach (var s in Sources)
        {
            var target = Path.Combine(Destination, Path.GetFileName(s));
            if (string.Equals(Path.GetFullPath(target), Path.GetFullPath(s), StringComparison.OrdinalIgnoreCase)) continue;
            if (File.Exists(target) || (Directory.Exists(s) && Directory.Exists(target)) || (File.Exists(s) && Directory.Exists(target)))
                list.Add(Path.GetFileName(s));
        }
        return list;
    }

    public void Start()
    {
        var t = new Thread(Run) { IsBackground = true, Name = "files-job" };
        t.Start();
    }

    void Run()
    {
        var cancelled = false;
        try
        {
            Count();
            foreach (var s in Sources)
            {
                if (Cancelled) { cancelled = true; break; }
                var name = Path.GetFileName(s.TrimEnd('\\'));
                try
                {
                    switch (Kind)
                    {
                        case FileJobKind.Delete: DeleteOne(s); break;
                        case FileJobKind.Copy: CopyOne(s, Path.Combine(Destination!, name)); break;
                        case FileJobKind.Move: MoveOne(s, Path.Combine(Destination!, name)); break;
                    }
                    doneTop++;
                }
                catch (OperationCanceledException) { cancelled = true; break; }
                catch (Exception e)
                {
                    errors.Add($"{name} could not be {Verb()}: {FilesOps.Reason(e)}.");
                    Log.Write($"files: {Kind} '{s}': {e.GetType().Name}: {e.Message}");
                }
            }
        }
        catch (Exception e)
        {
            errors.Add($"The operation stopped: {FilesOps.Reason(e)}.");
            Log.Write($"files: job failed: {e}");
        }
        try { Finished?.Invoke(errors, cancelled || Cancelled); } catch { }
    }

    string Verb() => Kind switch { FileJobKind.Copy => "copied", FileJobKind.Move => "moved", _ => "deleted" };

    void Count()
    {
        foreach (var s in Sources)
        {
            try
            {
                if (Directory.Exists(s))
                {
                    totalItems++;
                    foreach (var f in Directory.EnumerateFiles(s, "*", SearchOption.AllDirectories))
                    {
                        totalItems++;
                        try { totalBytes += new FileInfo(f).Length; } catch { }
                    }
                }
                else if (File.Exists(s)) { totalItems++; totalBytes += new FileInfo(s).Length; }
            }
            catch { /* counted as it goes */ }
        }
        Report("Preparing…");
    }

    void Report(string what)
    {
        double frac = Kind == FileJobKind.Delete
            ? (totalItems == 0 ? 0 : (double)doneItems / totalItems)
            : (totalBytes == 0 ? (totalItems == 0 ? 0 : (double)doneItems / totalItems) : (double)doneBytes / totalBytes);
        try { Progress?.Invoke(what, Math.Clamp(frac, 0, 1)); } catch { }
    }

    // ── delete ──

    void DeleteOne(string path)
    {
        if (Directory.Exists(path))
        {
            foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                cancel.Token.ThrowIfCancellationRequested();
                DeleteFile(f);
            }
            foreach (var d in Directory.EnumerateDirectories(path, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
            {
                cancel.Token.ThrowIfCancellationRequested();
                try { File.SetAttributes(d, FileAttributes.Normal); } catch { }
                Directory.Delete(d, false);
            }
            try { File.SetAttributes(path, FileAttributes.Normal); } catch { }
            Directory.Delete(path, false);
        }
        else if (File.Exists(path)) DeleteFile(path);
        Report("Deleting " + Path.GetFileName(path));
    }

    void DeleteFile(string f)
    {
        try { var a = File.GetAttributes(f); if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(f, a & ~FileAttributes.ReadOnly); } catch { }
        File.Delete(f);
        doneItems++;
        if ((doneItems & 15) == 0) Report("Deleting " + Path.GetFileName(f));
    }

    // ── copy ──

    void CopyOne(string source, string target)
    {
        if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            throw new IOException("the source and the destination are the same");
        if (Directory.Exists(source))
        {
            if (File.Exists(target)) throw new IOException("a file with that name is already there", unchecked((int)0x800700B7));
            Directory.CreateDirectory(target);
            foreach (var d in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
            {
                cancel.Token.ThrowIfCancellationRequested();
                Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, d)));
            }
            foreach (var f in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                cancel.Token.ThrowIfCancellationRequested();
                var to = Path.Combine(target, Path.GetRelativePath(source, f));
                try { CopyFile(f, to); }
                catch (OperationCanceledException) { throw; }
                catch (Exception e) { errors.Add($"{Path.GetFileName(f)} could not be copied: {FilesOps.Reason(e)}."); }
            }
        }
        else
        {
            if (Directory.Exists(target)) throw new IOException("a folder with that name is already there", unchecked((int)0x800700B7));
            CopyFile(source, target);
        }
    }

    void CopyFile(string from, string to)
    {
        if (File.Exists(to))
        {
            if (!Replace) { try { doneBytes += new FileInfo(from).Length; } catch { } doneItems++; Report("Skipped " + Path.GetFileName(from)); return; }
            try { var a = File.GetAttributes(to); if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(to, a & ~FileAttributes.ReadOnly); } catch { }
        }
        Report("Copying " + Path.GetFileName(from));
        var buffer = new byte[1 << 20];
        var finished = false;
        try
        {
            using (var src = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
            using (var dst = new FileStream(to, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            {
                int n;
                while ((n = src.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (Cancelled) throw new OperationCanceledException();
                    dst.Write(buffer, 0, n);
                    doneBytes += n;
                    if ((doneBytes & 0x3FFFFF) < (uint)n) Report("Copying " + Path.GetFileName(from));   // about every 4 MB
                }
            }
            try { File.SetLastWriteTimeUtc(to, File.GetLastWriteTimeUtc(from)); } catch { }
            finished = true;
            doneItems++;
        }
        finally
        {
            if (!finished) { try { File.Delete(to); } catch { } }   // never leave half a file behind
        }
    }

    // ── move ──

    void MoveOne(string source, string target)
    {
        if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) return;
        var isDir = Directory.Exists(source);
        if (isDir && Directory.Exists(target) && !Replace) throw new IOException("a folder with that name is already there", unchecked((int)0x800700B7));
        if (!isDir && File.Exists(target) && !Replace) { try { doneBytes += new FileInfo(source).Length; } catch { } Report("Skipped " + Path.GetFileName(source)); return; }
        Report("Moving " + Path.GetFileName(source));
        var sameDrive = string.Equals(Path.GetPathRoot(source), Path.GetPathRoot(target), StringComparison.OrdinalIgnoreCase);
        if (sameDrive && !(isDir && Directory.Exists(target)))
        {
            // a rename on the same drive is instant and keeps everything (dates, permissions)
            try
            {
                if (isDir) Directory.Move(source, target);
                else File.Move(source, target, Replace);
                try { doneBytes += isDir ? 0 : new FileInfo(target).Length; } catch { }
                doneItems++;
                return;
            }
            catch (IOException) { /* fall through: copy and delete */ }
            catch (UnauthorizedAccessException) { /* same */ }
        }
        var before = errors.Count;
        CopyOne(source, target);
        if (isDir && errors.Count > before) return;   // something inside could not be copied: the original stays whole
        DeleteOne(source);
    }
}
