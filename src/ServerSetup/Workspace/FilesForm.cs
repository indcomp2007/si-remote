using System.Collections;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace SIRemote.Workspace;

/// <summary>
/// Entry point for <c>SIRemoteServer.exe --files &lt;letter&gt;</c> (2.3): SI Remote's own file window, which the workspace's folder tiles
/// open instead of Explorer. Runs as the signed-in person; one window per call (the shell starts a new process for every click, so
/// several windows can be open). The drives it shows are the ones of this person's workspace file; the drive letters themselves were
/// mapped by the workspace shell for this logon session.
/// </summary>
internal static class FilesApp
{
    public static void Run(string letterArg)
    {
        var letter = letterArg.Trim().TrimEnd(':', '\\').ToUpperInvariant();
        if (letter.Length != 1 || letter[0] is < 'A' or > 'Z')
        {
            Log.Write($"files: no usable drive letter given ('{letterArg}')");
            return;
        }

        var drives = ReadDrives();
        var start = drives.FirstOrDefault(d => d.Letter == letter && !d.IsPc);
        if (start is null)
        {
            // Not in the workspace file (an administrator trying the window, or the file is gone): show just that drive, if it exists.
            if (!Directory.Exists(letter + @":\"))
            {
                Log.Write($"files: drive {letter}: is not there");
                MessageBox.Show($"Drive {letter}: is not available right now. Open the folder from the SI Remote panel again.", "SI Remote",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            start = new FileDrive { Letter = letter, Name = letter + ":", ReadOnly = false };
            drives.Add(start);
        }

        try
        {
            using var form = new FilesForm(drives, start);
            Application.Run(form);
        }
        catch (Exception e)
        {
            Log.Write($"files: window error: {e}");
            try { MessageBox.Show("The file window could not open. " + e.Message, "SI Remote", MessageBoxButtons.OK, MessageBoxIcon.Error); } catch { }
        }
    }

    /// <summary>The person's drives, in the order of the workspace file, keeping only those whose letter is really there.</summary>
    static List<FileDrive> ReadDrives()
    {
        var list = new List<FileDrive>();
        var file = ShellApp.ReadWorkspaceFile(out _);
        if (file is null) return list;
        foreach (var f in file.Folders)
        {
            if (string.IsNullOrWhiteSpace(f.Letter)) continue;
            var c = char.ToUpperInvariant(f.Letter.Trim()[0]);
            if (c is < 'A' or > 'Z') continue;
            if (list.Any(d => d.Letter[0] == c)) continue;
            bool exists;
            try { exists = Directory.Exists(c + @":\"); } catch { exists = false; }
            if (!exists) continue;
            list.Add(new FileDrive
            {
                Letter = c.ToString(),
                Name = string.IsNullOrWhiteSpace(f.Name) ? c + ":" : f.Name.Trim(),
                ReadOnly = string.Equals(f.Access, "ro", StringComparison.OrdinalIgnoreCase),
            });
        }
        if (file.Transfer && PcTransferDrive() is { } pc) list.Add(pc);   // 2.6: the PC's transfer folder, when the PC shares it
        return list;
    }

    /// <summary>
    /// 2.6: the "My PC" tile: the transfer folder the person's PC shares with this session, reached as \\tsclient\&lt;letter&gt; (the PC program uses
    /// T:, or the next free letter when T: is taken). Null when the PC shares nothing (the setting is off there, or the person came without SI Remote).
    /// </summary>
    static FileDrive? PcTransferDrive()
    {
        foreach (var c in "TUVWXYZSRQP")
        {
            var root = @"\\tsclient\" + c;
            bool there;
            try { there = Directory.Exists(root); } catch { there = false; }
            if (!there) continue;
            // only SI Remote's transfer folder, not any drive a plain Remote Desktop client happens to share
            try { if (!File.Exists(Path.Combine(root, "SI Remote Transfer.txt"))) continue; } catch { continue; }
            return new FileDrive { Letter = c.ToString(), Name = "My PC", ReadOnly = false, RootPath = root + "\\" };
        }
        return null;
    }
}

/// <summary>The line icons of the file window, in the same 24-unit grid as <see cref="WsGlyphs"/> (which draws the ones it already has).</summary>
internal static class FilesGlyphs
{
    public static void Draw(Graphics g, string name, RectangleF box, Color color, float stroke)
    {
        var oldSmoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(color, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var fill = new SolidBrush(color);

        float X(float v) => box.X + box.Width * (v / 24f);
        float Y(float v) => box.Y + box.Height * (v / 24f);
        float W(float v) => box.Width * (v / 24f);
        float H(float v) => box.Height * (v / 24f);
        RectangleF Rc(float x, float y, float w, float h) => new(X(x), Y(y), W(w), H(h));
        void Line(float x1, float y1, float x2, float y2) => g.DrawLine(pen, X(x1), Y(y1), X(x2), Y(y2));
        void Poly(params float[] xy)
        {
            var pts = new PointF[xy.Length / 2];
            for (int i = 0; i < pts.Length; i++) pts[i] = new PointF(X(xy[i * 2]), Y(xy[i * 2 + 1]));
            g.DrawLines(pen, pts);
        }
        void Dot(float x, float y, float r) => g.FillEllipse(fill, X(x) - W(r), Y(y) - H(r), W(2 * r), H(2 * r));

        switch (name)
        {
            case "back":
                Line(19, 12, 5, 12);
                Poly(11, 6, 5, 12, 11, 18);
                break;
            case "up":
                Line(5, 4, 19, 4);
                Line(12, 20, 12, 8);
                Poly(7, 13, 12, 8, 17, 13);
                break;
            case "folder":
                Poly(3, 19, 3, 6, 9, 6, 11, 8, 21, 8, 21, 19, 3, 19);
                break;
            case "new-folder":
                Poly(12, 19, 3, 19, 3, 6, 9, 6, 11, 8, 21, 8, 21, 11);
                Line(17.5f, 13, 17.5f, 21);
                Line(13.5f, 17, 21.5f, 17);
                break;
            case "rename":
                Poly(4, 20, 4, 16, 16, 4, 20, 8, 8, 20, 4, 20);
                Line(13.5f, 6.5f, 17.5f, 10.5f);
                break;
            case "delete":
                Line(4, 7, 20, 7);
                Poly(9, 7, 9, 4, 15, 4, 15, 7);
                Poly(6, 7, 7, 20, 17, 20, 18, 7);
                Line(10, 11, 10, 16);
                Line(14, 11, 14, 16);
                break;
            case "copy":
                using (var r = WsGlyphs.Round(Rc(9, 8, 11, 12), W(1.5f))) g.DrawPath(pen, r);
                Poly(15, 8, 15, 4, 4, 4, 4, 17, 9, 17);
                break;
            case "cut":
                g.DrawEllipse(pen, Rc(4, 14, 6, 6));
                g.DrawEllipse(pen, Rc(14, 14, 6, 6));
                Line(9, 15, 17, 4);
                Line(15, 15, 7, 4);
                break;
            case "paste":
                using (var r = WsGlyphs.Round(Rc(5, 5, 14, 16), W(2))) g.DrawPath(pen, r);
                using (var r = WsGlyphs.Round(Rc(9, 3, 6, 4), W(1))) g.DrawPath(pen, r);
                Line(8, 12, 16, 12);
                Line(8, 16, 13, 16);
                break;
            case "open":
                Poly(10, 5, 5, 5, 5, 19, 19, 19, 19, 14);
                Line(12, 12, 20, 4);
                Poly(14, 4, 20, 4, 20, 10);
                break;
            case "search":
                g.DrawEllipse(pen, Rc(4, 4, 11, 11));
                Line(13.5f, 13.5f, 20, 20);
                break;
            case "file":
                Poly(6, 3, 14, 3, 19, 8, 19, 21, 6, 21, 6, 3);
                Poly(14, 3, 14, 8, 19, 8);
                break;
            case "drive":
                using (var r = WsGlyphs.Round(Rc(3, 7, 18, 10), W(2))) g.DrawPath(pen, r);
                Line(6, 12, 12, 12);
                Dot(17, 12, 1.1f);
                break;
            case "pc":   // 2.6: a monitor on a stand (the "My PC" tile)
                using (var r = WsGlyphs.Round(Rc(3, 4, 18, 12), W(2))) g.DrawPath(pen, r);
                Line(12, 16, 12, 20);
                Line(8, 20, 16, 20);
                break;
            case "refresh":
                g.DrawArc(pen, Rc(5, 5, 14, 14), 30, 300);
                Poly(19, 4, 19, 9, 14, 9);
                break;
            default:
                WsGlyphs.Draw(g, name, box, color, stroke);
                break;
        }
        g.SmoothingMode = oldSmoothing;
    }
}

/// <summary>The "Files" window: header band, drive tiles at the left, toolbar, breadcrumb, details list, status line.</summary>
internal sealed class FilesForm : Form
{
    readonly List<FileDrive> drives;
    FileDrive drive;
    string currentPath = "";
    readonly Stack<string> back = new();
    readonly List<FileEntry> entries = new();
    int sortColumn;
    bool sortAscending = true;

    readonly FilesSettings settings = FilesSettings.Load();
    readonly ShellIcons icons = new();
    readonly ToolTip tips = new();
    ToastForm? toast;

    readonly FilesBand band;
    readonly DriveStrip strip;
    readonly Panel toolbar;
    readonly ToolButton bBack, bUp, bNewFolder, bRename, bDelete, bCopy, bCut, bPaste, bOpen;
    readonly Panel sepEdit1, sepEdit2;
    readonly SearchBox search;
    readonly BreadcrumbBar crumbs;
    readonly EntryList list;
    readonly Label status;
    readonly Label readOnlyNote;

    FileSystemWatcher? watcher;
    readonly System.Windows.Forms.Timer refreshTimer = new() { Interval = 400 };
    readonly System.Windows.Forms.Timer shellTimer = new() { Interval = 5000 };
    readonly bool startedWithShell;
    int shellMissing;
    FileJob? job;
    bool suppressSearch;

    // internal drag and drop (between the list and the drive tiles of this window; no OLE, so nothing can be dropped outside)
    Point dragStart;
    bool dragArmed, dragging;
    List<string> dragPaths = new();
    ListViewItem? dropItem;

    public FilesForm(List<FileDrive> drives, FileDrive start)
    {
        this.drives = drives;
        drive = start;
        startedWithShell = ShellRunning();

        Text = "Files";
        Font = Theme.F(9.75f);
        BackColor = Theme.Ground;
        KeyPreview = true;
        MinimumSize = new Size(640, 420);
        StartPosition = FormStartPosition.WindowsDefaultLocation;
        try { if (Environment.ProcessPath is { } exe) Icon = Icon.ExtractAssociatedIcon(exe); } catch { }

        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1024, 768);
        var w = settings.Width > 0 ? settings.Width : 980;
        var h = settings.Height > 0 ? settings.Height : 640;
        Size = new Size(Math.Clamp(w, 640, Math.Max(640, area.Width)), Math.Clamp(h, 420, Math.Max(420, area.Height)));
        if (settings.Maximized) WindowState = FormWindowState.Maximized;

        band = new FilesBand();
        strip = new DriveStrip(drives);
        strip.DrivePicked += d => SwitchDrive(d);

        // ── toolbar ──
        toolbar = new Panel { Dock = DockStyle.Top, Height = 46, BackColor = Color.White };
        toolbar.Paint += (_, e) => { using var p = new Pen(Theme.Line); e.Graphics.DrawLine(p, 0, toolbar.Height - 1, toolbar.Width, toolbar.Height - 1); };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Left, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(8, 5, 0, 0), BackColor = Color.White };
        bBack = Tool("back", "Back", "Back (Alt+Left)", () => GoBack());
        bUp = Tool("up", "Up", "Up one folder (Backspace)", () => GoUp());
        sepEdit1 = Separator();
        bNewFolder = Tool("new-folder", "New folder", "Make a new folder here", () => NewFolder());
        bRename = Tool("rename", "Rename", "Rename (F2)", () => RenameSelected());
        bDelete = Tool("delete", "Delete", "Delete (Delete)", () => DeleteSelected());
        sepEdit2 = Separator();
        bCopy = Tool("copy", "Copy", "Copy (Ctrl+C)", () => CopySelected(false));
        bCut = Tool("cut", "Cut", "Cut (Ctrl+X)", () => CopySelected(true));
        bPaste = Tool("paste", "Paste", "Paste (Ctrl+V)", () => Paste());
        var sep3 = Separator();
        bOpen = Tool("open", "Open", "Open (Enter)", () => OpenSelected());
        foreach (Control c in new Control[] { bBack, bUp, sepEdit1, bNewFolder, bRename, bDelete, sepEdit2, bCopy, bCut, bPaste, sep3, bOpen }) buttons.Controls.Add(c);
        search = new SearchBox { Dock = DockStyle.Right, Width = 230, Margin = Padding.Empty };
        search.TextChanged += (_, _) => { if (!suppressSearch) FillList(null); };
        search.EscapePressed += () => { search.Clear(); list.Focus(); };
        search.EnterPressed += () => { list.Focus(); if (list.Items.Count > 0 && list.SelectedItems.Count == 0) { list.Items[0].Selected = true; list.Items[0].Focused = true; } };
        var searchHost = new Panel { Dock = DockStyle.Right, Width = 230 + 12, BackColor = Color.White, Padding = new Padding(0, 8, 12, 8) };
        search.Dock = DockStyle.Fill;
        searchHost.Controls.Add(search);
        toolbar.Controls.Add(buttons);
        toolbar.Controls.Add(searchHost);

        // ── breadcrumb ──
        crumbs = new BreadcrumbBar { Dock = DockStyle.Top, Height = 36 };
        crumbs.SegmentPicked += path => Navigate(path);

        // ── list ──
        list = new EntryList { Dock = DockStyle.Fill, SmallImageList = icons.Images };
        list.Columns.Add("Name", 360);
        list.Columns.Add("Type", 150);
        list.Columns.Add("Size", 90, HorizontalAlignment.Right);
        list.Columns.Add("Date modified", 150);
        list.ListViewItemSorter = new EntrySorter(this);
        list.ColumnClick += (_, e) => { if (e.Column == sortColumn) sortAscending = !sortAscending; else { sortColumn = e.Column; sortAscending = true; } list.Sort(); };
        list.ItemActivate += (_, _) => OpenSelected();
        list.SelectedIndexChanged += (_, _) => UpdateButtons();
        list.BeforeLabelEdit += (_, e) => { if (drive.ReadOnly) e.CancelEdit = true; };
        list.AfterLabelEdit += OnAfterLabelEdit;
        list.MouseDown += OnListMouseDown;
        list.MouseMove += OnListMouseMove;
        list.MouseUp += OnListMouseUp;
        list.Resize += (_, _) => FitNameColumn();

        // ── status ──
        var statusBar = new Panel { Dock = DockStyle.Bottom, Height = 28, BackColor = Color.White };
        statusBar.Paint += (_, e) => { using var p = new Pen(Theme.Line); e.Graphics.DrawLine(p, 0, 0, statusBar.Width, 0); };
        status = new Label { Dock = DockStyle.Fill, Font = Theme.F(9), ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(14, 0, 0, 0), AutoEllipsis = true };
        readOnlyNote = new Label { Dock = DockStyle.Right, AutoSize = true, Font = Theme.F(9, FontStyle.Bold), ForeColor = Theme.Warn, TextAlign = ContentAlignment.MiddleRight, Padding = new Padding(0, 6, 14, 0), Text = "Read only" };
        statusBar.Controls.Add(status);
        statusBar.Controls.Add(readOnlyNote);

        var right = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Ground };
        right.Controls.Add(list);
        right.Controls.Add(crumbs);
        right.Controls.Add(toolbar);
        right.Controls.Add(statusBar);

        Controls.Add(right);
        Controls.Add(strip);
        Controls.Add(band);

        refreshTimer.Tick += (_, _) => { refreshTimer.Stop(); Reload(); };
        shellTimer.Tick += (_, _) => CheckShell();
        if (startedWithShell) shellTimer.Start();

        Navigate(drive.Root, remember: false);
    }

    // ───────── chrome helpers ─────────

    ToolButton Tool(string glyph, string text, string tip, Action click)
    {
        var b = new ToolButton(glyph, text);
        b.Click += (_, _) => { try { click(); } catch (Exception e) { Log.Write($"files: {text}: {e}"); Toast($"{text} did not work: {FilesOps.Reason(e)}."); } };
        tips.SetToolTip(b, tip);
        return b;
    }

    static Panel Separator() => new() { Width = 1, Height = 24, BackColor = Theme.Line, Margin = new Padding(6, 6, 6, 0) };

    void Toast(string text)
    {
        try
        {
            if (!IsHandleCreated) { Log.Write("files: " + text); return; }
            toast ??= new ToastForm();
            var r = RectangleToScreen(ClientRectangle);
            toast.ShowText(text, new Point(r.X + strip.Width + (r.Width - strip.Width) / 2, r.Bottom - 44));
        }
        catch (Exception e) { Log.Write($"files: toast: {e.Message}"); }
    }

    void FitNameColumn()
    {
        try
        {
            int other = 0;
            for (int i = 1; i < list.Columns.Count; i++) other += list.Columns[i].Width;
            int w = list.ClientSize.Width - other - 4;
            if (w > 160) list.Columns[0].Width = w;
        }
        catch { }
    }

    // ───────── navigation ─────────

    void SwitchDrive(FileDrive d)
    {
        if (d == drive) { Navigate(d.Root); return; }
        drive = d;
        back.Clear();
        Navigate(d.Root, remember: false);
    }

    void Navigate(string path, bool remember = true)
    {
        string full;
        try { full = Path.GetFullPath(path); } catch { full = drive.Root; }
        if (!FilesOps.IsInside(full, drive.Root)) full = drive.Root;
        while (!Directory.Exists(full) && !string.Equals(full.TrimEnd('\\'), drive.Root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            Toast("That folder is no longer there.");
            full = Path.GetDirectoryName(full.TrimEnd('\\')) ?? drive.Root;
        }
        if (remember && currentPath.Length > 0 && !string.Equals(currentPath, full, StringComparison.OrdinalIgnoreCase)) back.Push(currentPath);
        currentPath = full;
        suppressSearch = true;
        search.Clear();
        suppressSearch = false;
        Load();
        UpdateChrome();
        Watch();
    }

    bool AtRoot => string.Equals(currentPath.TrimEnd('\\'), drive.Root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    void GoUp()
    {
        if (AtRoot) return;
        var parent = Path.GetDirectoryName(currentPath.TrimEnd('\\'));
        if (string.IsNullOrEmpty(parent)) parent = drive.Root;
        var child = currentPath;
        Navigate(parent);
        SelectPath(child);
    }

    void GoBack()
    {
        if (back.Count == 0) return;
        var target = back.Pop();
        Navigate(target, remember: false);
    }

    void UpdateChrome()
    {
        var name = AtRoot ? drive.Label : Path.GetFileName(currentPath.TrimEnd('\\'));
        Text = name + " — Files";
        band.Set(name, drive.ReadOnly ? "SI Remote · Files · Read only" : "SI Remote · Files");
        strip.Current = drive;
        crumbs.Set(drive, currentPath);
        bool ro = drive.ReadOnly;
        bNewFolder.Visible = bRename.Visible = bDelete.Visible = bCut.Visible = bPaste.Visible = !ro;
        sepEdit1.Visible = sepEdit2.Visible = !ro;
        readOnlyNote.Visible = ro;
        UpdateButtons();
    }

    void UpdateButtons()
    {
        int n = list.SelectedItems.Count;
        bBack.Enabled = back.Count > 0;
        bUp.Enabled = !AtRoot;
        bRename.Enabled = n == 1;
        bDelete.Enabled = n > 0;
        bCopy.Enabled = n > 0;
        bCut.Enabled = n > 0;
        bPaste.Enabled = FilesClip.HasContent();
        bOpen.Enabled = n > 0;
        var total = FilesOps.Items(list.Items.Count);
        status.Text = n > 0 ? $"{total}   ·   {n} selected" : total;
    }

    // ───────── the list ─────────

    void Load(HashSet<string>? select = null)
    {
        entries.Clear();
        try
        {
            var di = new DirectoryInfo(currentPath);
            foreach (var fsi in di.EnumerateFileSystemInfos())
            {
                try
                {
                    if ((fsi.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    var isDir = (fsi.Attributes & FileAttributes.Directory) != 0;
                    var (idx, type) = icons.For(fsi.Name, isDir);
                    entries.Add(new FileEntry
                    {
                        Path = fsi.FullName, Name = fsi.Name, IsDir = isDir,
                        Size = isDir ? 0 : (fsi as FileInfo)?.Length ?? 0,
                        Modified = fsi.LastWriteTime, TypeName = type, IconIndex = idx,
                    });
                }
                catch { /* an entry that vanished or cannot be read is left out */ }
            }
        }
        catch (UnauthorizedAccessException)
        {
            Toast("You do not have permission to open this folder.");
        }
        catch (Exception e)
        {
            Log.Write($"files: list '{currentPath}': {e.Message}");
            Toast($"The folder could not be read: {FilesOps.Reason(e)}.");
        }
        FillList(select);
    }

    /// <summary>Reads the folder again (after a change) and keeps the selection.</summary>
    void Reload()
    {
        var selected = SelectedPaths().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var focused = list.FocusedItem?.Tag is FileEntry f ? f.Path : null;
        Load(selected.Count > 0 ? selected : null);
        if (focused is not null) foreach (ListViewItem it in list.Items) if (it.Tag is FileEntry e && string.Equals(e.Path, focused, StringComparison.OrdinalIgnoreCase)) { it.Focused = true; break; }
    }

    void FillList(HashSet<string>? select)
    {
        var filter = search.Text.Trim();
        list.BeginUpdate();
        try
        {
            list.Items.Clear();
            foreach (var e in entries)
            {
                if (filter.Length > 0 && !e.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                var item = new ListViewItem(e.Name, e.IconIndex) { Tag = e, ToolTipText = e.Name };
                item.SubItems.Add(e.TypeName);
                item.SubItems.Add(e.IsDir ? "" : FilesOps.FormatSize(e.Size));
                item.SubItems.Add(e.Modified.ToString("g"));
                if (select is not null && select.Contains(e.Path)) item.Selected = true;
                list.Items.Add(item);
            }
            list.Sort();
        }
        finally { list.EndUpdate(); }
        UpdateButtons();
    }

    void SelectPath(string path)
    {
        foreach (ListViewItem it in list.Items)
        {
            if (it.Tag is FileEntry e && string.Equals(e.Path.TrimEnd('\\'), path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                it.Selected = true;
                it.Focused = true;
                it.EnsureVisible();
                break;
            }
        }
    }

    IEnumerable<FileEntry> SelectedEntries()
    {
        foreach (ListViewItem it in list.SelectedItems) if (it.Tag is FileEntry e) yield return e;
    }

    IEnumerable<string> SelectedPaths() => SelectedEntries().Select(e => e.Path);

    /// <summary>Sorts folders first, then by the chosen column.</summary>
    sealed class EntrySorter : IComparer
    {
        readonly FilesForm owner;
        public EntrySorter(FilesForm owner) { this.owner = owner; }
        public int Compare(object? x, object? y)
        {
            var a = (x as ListViewItem)?.Tag as FileEntry;
            var b = (y as ListViewItem)?.Tag as FileEntry;
            if (a is null || b is null) return 0;
            if (a.IsDir != b.IsDir) return a.IsDir ? -1 : 1;
            int r = owner.sortColumn switch
            {
                1 => string.Compare(a.TypeName, b.TypeName, StringComparison.CurrentCultureIgnoreCase),
                2 => a.Size.CompareTo(b.Size),
                3 => a.Modified.CompareTo(b.Modified),
                _ => 0,
            };
            if (r == 0) r = NaturalCompare(a.Name, b.Name);
            return owner.sortAscending ? r : -r;
        }

        /// <summary>"file2" before "file10", like Explorer.</summary>
        static int NaturalCompare(string a, string b)
        {
            int i = 0, j = 0;
            while (i < a.Length && j < b.Length)
            {
                if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
                {
                    int si = i, sj = j;
                    while (i < a.Length && char.IsDigit(a[i])) i++;
                    while (j < b.Length && char.IsDigit(b[j])) j++;
                    var na = a[si..i].TrimStart('0');
                    var nb = b[sj..j].TrimStart('0');
                    if (na.Length != nb.Length) return na.Length.CompareTo(nb.Length);
                    var c = string.CompareOrdinal(na, nb);
                    if (c != 0) return c;
                }
                else
                {
                    var c = char.ToUpperInvariant(a[i]).CompareTo(char.ToUpperInvariant(b[j]));
                    if (c != 0) return c;
                    i++; j++;
                }
            }
            return (a.Length - i).CompareTo(b.Length - j);
        }
    }

    // ───────── watching the folder ─────────

    void Watch()
    {
        try { watcher?.Dispose(); } catch { }
        watcher = null;
        try
        {
            watcher = new FileSystemWatcher(currentPath)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                IncludeSubdirectories = false,
            };
            FileSystemEventHandler changed = (_, _) => QueueRefresh();
            watcher.Created += changed;
            watcher.Deleted += changed;
            watcher.Changed += changed;
            watcher.Renamed += (_, _) => QueueRefresh();
            watcher.Error += (_, _) => QueueRefresh();
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception e) { Log.Write($"files: cannot watch '{currentPath}': {e.Message}"); }
    }

    void QueueRefresh()
    {
        try { if (IsHandleCreated && !IsDisposed) BeginInvoke(new Action(() => { if (job is null) { refreshTimer.Stop(); refreshTimer.Start(); } })); }
        catch { }
    }

    // ───────── actions ─────────

    void OpenSelected()
    {
        var picked = SelectedEntries().ToList();
        if (picked.Count == 0) return;
        if (picked.Count == 1 && picked[0].IsDir) { Navigate(picked[0].Path); return; }
        int opened = 0;
        foreach (var e in picked)
        {
            if (e.IsDir) continue;
            if (opened >= 5) { Toast("Open five files at a time at most."); break; }
            var problem = FilesOps.OpenWithDefault(e.Path);
            if (problem is not null) { Toast(problem); break; }
            opened++;
        }
    }

    void NewFolder()
    {
        if (drive.ReadOnly) { Toast("This drive is read only."); return; }
        var name = FilesOps.UniqueName(currentPath, "New folder");
        var full = Path.Combine(currentPath, name);
        try { Directory.CreateDirectory(full); }
        catch (Exception e) { Toast($"The folder could not be made: {FilesOps.Reason(e)}."); return; }
        refreshTimer.Stop();
        Load();
        list.Focus();
        list.SelectedItems.Clear();
        SelectPath(full);
        var item = list.SelectedItems.Count == 1 ? list.SelectedItems[0] : null;
        item?.BeginEdit();
    }

    void RenameSelected()
    {
        if (drive.ReadOnly) { Toast("This drive is read only."); return; }
        if (list.SelectedItems.Count != 1) return;
        list.Focus();
        list.SelectedItems[0].BeginEdit();
    }

    void OnAfterLabelEdit(object? sender, LabelEditEventArgs e)
    {
        e.CancelEdit = true;   // the list is filled again from the disk after the rename
        if (e.Label is null) return;
        if (e.Item < 0 || e.Item >= list.Items.Count || list.Items[e.Item].Tag is not FileEntry entry) return;
        var newName = e.Label;
        if (newName == entry.Name) return;
        var problem = FilesOps.CheckName(newName);
        if (problem is not null) { Toast(problem); return; }
        var target = Path.Combine(currentPath, newName);
        var caseOnly = string.Equals(newName, entry.Name, StringComparison.OrdinalIgnoreCase);
        if (!caseOnly && (File.Exists(target) || Directory.Exists(target))) { Toast("Something with that name is already here."); return; }
        try
        {
            if (entry.IsDir) Directory.Move(entry.Path, target);
            else File.Move(entry.Path, target);
        }
        catch (Exception ex) { Toast($"{entry.Name} could not be renamed: {FilesOps.Reason(ex)}."); return; }
        refreshTimer.Stop();
        Load();
        SelectPath(target);
    }

    void DeleteSelected()
    {
        if (drive.ReadOnly) { Toast("This drive is read only."); return; }
        var paths = SelectedPaths().ToList();
        if (paths.Count == 0) return;
        var what = paths.Count == 1 ? $"Delete \"{Path.GetFileName(paths[0])}\"?" : $"Delete {FilesOps.Items(paths.Count)}?";
        var text = paths.Count == 1 ? "It cannot be restored." : "They cannot be restored.";
        if (FilesDialog.Ask(this, what, text, "Delete", null, danger: true) != DialogResult.OK) return;
        RunJob(new FileJob(FileJobKind.Delete, paths, null));
    }

    void CopySelected(bool cut)
    {
        if (cut && drive.ReadOnly) { Toast("This drive is read only."); return; }
        var paths = SelectedPaths().ToList();
        if (paths.Count == 0) return;
        FilesClip.Set(cut, paths);
        Toast(cut ? $"{FilesOps.Items(paths.Count)} ready to move. Go to the folder and press Paste." : $"{FilesOps.Items(paths.Count)} copied. Go to the folder and press Paste.");
        UpdateButtons();
    }

    void Paste()
    {
        if (drive.ReadOnly) { Toast("This drive is read only."); return; }
        var (cut, paths) = FilesClip.Get();
        if (paths.Count == 0) { Toast("There is nothing to paste."); UpdateButtons(); return; }
        Transfer(paths, currentPath, cut, fromClipboard: true);
    }

    /// <summary>Copies or moves <paramref name="paths"/> into <paramref name="destination"/> (paste or a drop), asking before anything is replaced.</summary>
    void Transfer(List<string> paths, string destination, bool move, bool fromClipboard)
    {
        // things already in that folder: a move changes nothing, a copy makes "name (2)"-style copies, which this window does not do
        var work = paths.Where(p => !string.Equals(Path.GetDirectoryName(p.TrimEnd('\\')) ?? "", destination.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)).ToList();
        if (work.Count == 0) { Toast("Those items are already in this folder."); return; }
        if (FileJob.DestinationInsideSource(work, destination)) { Toast("A folder cannot be copied into itself."); return; }
        if (!drives.Any(d => FilesOps.IsInside(destination, d.Root))) { Toast("That place is not one of your drives."); return; }
        var targetDrive = drives.First(d => FilesOps.IsInside(destination, d.Root));
        if (targetDrive.ReadOnly) { Toast($"{targetDrive.Label} is read only."); return; }
        if (move && work.Any(p => drives.Any(d => d.ReadOnly && FilesOps.IsInside(p, d.Root)))) { Toast("Items on a read-only drive can be copied, not moved."); return; }

        var j = new FileJob(move ? FileJobKind.Move : FileJobKind.Copy, work, destination);
        var conflicts = j.Conflicts();
        if (conflicts.Count > 0)
        {
            var title = conflicts.Count == 1 ? $"\"{conflicts[0]}\" is already there." : $"{FilesOps.Items(conflicts.Count)} are already there.";
            var answer = FilesDialog.Ask(this, title, "Replace what is there with what you are pasting, or skip those?", "Replace", "Skip", danger: false);
            if (answer == DialogResult.Cancel) return;
            j.Replace = answer == DialogResult.OK;
        }
        if (move && fromClipboard) j.Finished += (_, _) => FilesClip.Clear();
        RunJob(j);
    }

    void RunJob(FileJob j)
    {
        if (job is not null) { Toast("Wait for the current operation to finish."); return; }
        job = j;
        refreshTimer.Stop();
        try { if (watcher is not null) watcher.EnableRaisingEvents = false; } catch { }
        using (var progress = new FilesProgressForm(j))
        {
            progress.ShowDialog(this);   // closes itself when the job finishes
        }
        var errors = j.Errors;
        var cancelled = j.Cancelled;
        job = null;
        try { if (watcher is not null) watcher.EnableRaisingEvents = true; } catch { }
        Reload();
        UpdateButtons();
        if (errors.Count > 0)
        {
            var head = j.Kind switch
            {
                FileJobKind.Copy => "Some items could not be copied",
                FileJobKind.Move => "Some items could not be moved",
                _ => "Some items could not be deleted",
            };
            FilesDialog.Show(this, head, errors);
        }
        else Toast(j.DoneText(cancelled));
    }

    // ───────── drag and drop inside this window ─────────

    void OnListMouseDown(object? sender, MouseEventArgs e)
    {
        dragArmed = false;
        if (e.Button != MouseButtons.Left) return;
        var hit = list.HitTest(e.Location);
        if (hit.Item is null) return;
        dragStart = e.Location;
        dragArmed = true;
    }

    void OnListMouseMove(object? sender, MouseEventArgs e)
    {
        if (!dragArmed || e.Button != MouseButtons.Left) return;
        if (!dragging)
        {
            var d = SystemInformation.DragSize;
            if (Math.Abs(e.X - dragStart.X) < d.Width && Math.Abs(e.Y - dragStart.Y) < d.Height) return;
            dragPaths = SelectedPaths().ToList();
            if (dragPaths.Count == 0) { dragArmed = false; return; }
            dragging = true;
            list.Capture = true;
        }
        var target = DropTargetAt(list.PointToScreen(e.Location), out var item, out var tile);
        SetDropItem(item);
        strip.DropTarget = tile;
        list.Cursor = target is null ? Cursors.No : (DropWouldMove(target) ? Cursors.Hand : Cursors.Cross);   // the list holds the mouse while dragging
    }

    void OnListMouseUp(object? sender, MouseEventArgs e)
    {
        var wasDragging = dragging;
        dragArmed = false;
        dragging = false;
        list.Cursor = Cursors.Default;
        SetDropItem(null);
        strip.DropTarget = null;
        if (!wasDragging) return;
        list.Capture = false;
        var target = DropTargetAt(list.PointToScreen(e.Location), out _, out _);
        if (target is null) return;
        var move = DropWouldMove(target);
        Transfer(dragPaths, target, move, fromClipboard: false);
    }

    /// <summary>Move inside the same drive, copy to another one; Ctrl always copies, Shift always moves (as in Explorer).</summary>
    bool DropWouldMove(string target)
    {
        if ((ModifierKeys & Keys.Control) != 0) return false;
        if ((ModifierKeys & Keys.Shift) != 0) return true;
        var root = Path.GetPathRoot(target) ?? "";
        return dragPaths.All(p => string.Equals(Path.GetPathRoot(p), root, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The folder under the mouse: a folder row of the list (not one being dragged) or a drive tile. Null when there is none.</summary>
    string? DropTargetAt(Point screen, out ListViewItem? item, out FileDrive? tile)
    {
        item = null;
        tile = null;
        var inList = list.PointToClient(screen);
        if (list.ClientRectangle.Contains(inList))
        {
            var hit = list.HitTest(inList);
            if (hit.Item?.Tag is FileEntry f && f.IsDir && !dragPaths.Any(p => string.Equals(p, f.Path, StringComparison.OrdinalIgnoreCase)))
            {
                item = hit.Item;
                return f.Path;
            }
            return null;
        }
        var inStrip = strip.PointToClient(screen);
        if (strip.ClientRectangle.Contains(inStrip))
        {
            tile = strip.DriveAt(inStrip);
            return tile?.Root;
        }
        return null;
    }

    void SetDropItem(ListViewItem? item)
    {
        if (dropItem == item) return;
        if (dropItem is not null) { try { dropItem.BackColor = list.BackColor; } catch { } }
        dropItem = item;
        if (dropItem is not null) dropItem.BackColor = Theme.InfoBg;
    }

    // ───────── keyboard ─────────

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        var inSearch = search.HasFocus;
        var editing = list.IsEditing;
        if (!editing)
        {
            switch (keyData)
            {
                case Keys.Control | Keys.F: search.FocusBox(); return true;
                case Keys.Alt | Keys.Left: GoBack(); return true;
                case Keys.F5: Reload(); return true;
            }
            if (!inSearch)
            {
                if (list.Focused)
                {
                    switch (keyData)
                    {
                        case Keys.Back: GoUp(); return true;
                        case Keys.Enter: OpenSelected(); return true;
                        case Keys.Delete: if (!drive.ReadOnly) DeleteSelected(); else Toast("This drive is read only."); return true;
                        case Keys.F2: RenameSelected(); return true;
                    }
                }
                switch (keyData)
                {
                    case Keys.Control | Keys.C: CopySelected(false); return true;
                    case Keys.Control | Keys.X: CopySelected(true); return true;
                    case Keys.Control | Keys.V: Paste(); return true;
                    case Keys.Control | Keys.N: NewFolder(); return true;
                    case Keys.Escape: if (dragging) { OnListMouseUp(null, new MouseEventArgs(MouseButtons.None, 0, -1, -1, 0)); return true; } break;
                }
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // ───────── the workspace shell ─────────

    static bool ShellRunning()
    {
        try
        {
            if (Mutex.TryOpenExisting(@"Local\SIRemoteWorkspace", out var m)) { m.Dispose(); return true; }
        }
        catch (Exception e) { try { Log.Write($"files: shell check: {e.Message}"); } catch { } }
        return false;
    }

    /// <summary>The window belongs to the workspace: when the shell is gone for good (the person was switched to the normal desktop, or
    /// the shell is being restarted) the window closes too, unless a copy is running. A window opened without the shell is left alone.</summary>
    void CheckShell()
    {
        try
        {
            if (ShellRunning()) { shellMissing = 0; return; }
            shellMissing++;
            if (shellMissing >= 3 && job is null)
            {
                Log.Write("files: the workspace is no longer running; closing");
                Close();
            }
        }
        catch { }
    }

    // ───────── window life ─────────

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        FitNameColumn();
        list.Focus();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (job is not null && e.CloseReason == CloseReason.UserClosing) { Toast("Wait for the current operation to finish."); e.Cancel = true; return; }
        try
        {
            settings.Maximized = WindowState == FormWindowState.Maximized;
            var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            if (b.Width >= 640 && b.Height >= 420) { settings.Width = b.Width; settings.Height = b.Height; }
            settings.Save();
        }
        catch { }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try { watcher?.Dispose(); } catch { }
            refreshTimer.Dispose();
            shellTimer.Dispose();
            tips.Dispose();
            try { toast?.Dispose(); } catch { }
            icons.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>The details list, double-buffered (no flicker on refresh) and telling whether a name is being edited.</summary>
internal sealed class EntryList : ListView
{
    public EntryList()
    {
        View = View.Details;
        FullRowSelect = true;
        HideSelection = false;
        LabelEdit = true;
        MultiSelect = true;
        ShowItemToolTips = true;
        BorderStyle = BorderStyle.None;
        BackColor = Color.White;
        ForeColor = Theme.Ink;
        Font = Theme.F(9.75f);
        DoubleBuffered = true;
    }

    public bool IsEditing { get; private set; }

    protected override void OnBeforeLabelEdit(LabelEditEventArgs e) { base.OnBeforeLabelEdit(e); IsEditing = !e.CancelEdit; }
    protected override void OnAfterLabelEdit(LabelEditEventArgs e) { IsEditing = false; base.OnAfterLabelEdit(e); }
}

/// <summary>The band across the top: folder glyph, the folder's name and a small line under it. Same look as the product's BrandBand.</summary>
internal sealed class FilesBand : Control
{
    readonly Font titleFont = Theme.F(13.5f, FontStyle.Bold);
    readonly Font smallFont = Theme.F(9);
    string title = "", sub = "";

    public FilesBand()
    {
        Dock = DockStyle.Top;
        Height = 56;
        DoubleBuffered = true;
        TabStop = false;
        BackColor = Theme.AccentDark;
    }

    public void Set(string title, string sub)
    {
        this.title = title;
        this.sub = sub;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        if (Width <= 0 || Height <= 0) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        using (var br = new LinearGradientBrush(ClientRectangle, Theme.AccentDark, Theme.Accent, LinearGradientMode.Horizontal)) g.FillRectangle(br, ClientRectangle);
        // 2.4: the company logo on a white plate at the left, then the folder tile; the folder tile alone when the logo is missing
        int x = 16;
        var plateW = Theme.DrawLogoPlate(g, x, Height / 2f, 30, 5, 7);
        if (plateW > 0) x += plateW + 10;
        var tile = new RectangleF(x, (Height - 34) / 2f, 34, 34);
        using (var fill = new SolidBrush(Color.FromArgb(48, Color.White))) using (var p = WsGlyphs.Round(tile, 8)) g.FillPath(fill, p);
        FilesGlyphs.Draw(g, "folder", new RectangleF(tile.X + 7, tile.Y + 7, 20, 20), Color.White, 1.8f);
        x += 34 + 12;
        TextRenderer.DrawText(g, title, titleFont, new Rectangle(x, 7, Width - x - 16, 26), Color.White,
            TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(g, sub, smallFont, new Rectangle(x, 34, Width - x - 16, 16), Color.FromArgb(0xD6, 0xE4, 0xFA),
            TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { titleFont.Dispose(); smallFont.Dispose(); }
        base.Dispose(disposing);
    }
}

/// <summary>The strip at the left: one big tile per drive. Click switches; a drag over a tile highlights it as the drop target.</summary>
internal sealed class DriveStrip : Control
{
    const int TileW = 112, TileH = 86, Gap = 10, PadTop = 14, PadLeft = 12;
    readonly List<FileDrive> drives;
    readonly Font letterFont = Theme.F(13f, FontStyle.Bold);
    readonly Font nameFont = Theme.F(9.25f, FontStyle.Bold);
    readonly Font subFont = Theme.F(8.25f);
    FileDrive? current, hover, dropTarget;

    public event Action<FileDrive>? DrivePicked;

    public DriveStrip(List<FileDrive> drives)
    {
        this.drives = drives;
        Dock = DockStyle.Left;
        Width = PadLeft * 2 + TileW;
        BackColor = Theme.RailBg;
        DoubleBuffered = true;
        TabStop = true;
        SetStyle(ControlStyles.Selectable, true);
    }

    public FileDrive? Current { get => current; set { current = value; Invalidate(); } }
    public FileDrive? DropTarget { get => dropTarget; set { if (dropTarget != value) { dropTarget = value; Invalidate(); } } }

    Rectangle TileRect(int i) => new(PadLeft, PadTop + i * (TileH + Gap), TileW, TileH);

    public FileDrive? DriveAt(Point p)
    {
        for (int i = 0; i < drives.Count; i++) if (TileRect(i).Contains(p)) return drives[i];
        return null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var h = DriveAt(e.Location);
        if (h != hover) { hover = h; Cursor = h is null ? Cursors.Default : Cursors.Hand; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = null; Invalidate(); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left) return;
        var d = DriveAt(e.Location);
        if (d is not null) { Focus(); DrivePicked?.Invoke(d); }
    }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Up or Keys.Down or Keys.Enter || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (drives.Count == 0) return;
        int i = current is null ? -1 : drives.IndexOf(current);
        if (e.KeyCode == Keys.Down && i < drives.Count - 1) { DrivePicked?.Invoke(drives[i + 1]); e.Handled = true; }
        else if (e.KeyCode == Keys.Up && i > 0) { DrivePicked?.Invoke(drives[i - 1]); e.Handled = true; }
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        using (var bb = new SolidBrush(BackColor)) g.FillRectangle(bb, ClientRectangle);
        using (var lp = new Pen(Theme.Line)) g.DrawLine(lp, Width - 1, 0, Width - 1, Height);

        for (int i = 0; i < drives.Count; i++)
        {
            var d = drives[i];
            var r = TileRect(i);
            bool sel = d == current, hov = d == hover, drop = d == dropTarget;
            using (var path = WsGlyphs.Round(new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1), 10))
            {
                using (var b = new SolidBrush(drop ? Theme.InfoBg : Color.White)) g.FillPath(b, path);
                using (var p = new Pen(sel || drop ? Theme.Accent : hov ? Theme.ControlLine : Theme.Line, sel || drop ? 2f : 1f)) g.DrawPath(p, path);
            }
            // the letter badge
            var badge = new Rectangle(r.X + 12, r.Y + 12, 34, 34);
            using (var bp = WsGlyphs.Round(badge, 8))
            using (var bb = new SolidBrush(sel ? Theme.Accent : Theme.InfoBg)) g.FillPath(bb, bp);
            if (d.IsPc) FilesGlyphs.Draw(g, "pc", new RectangleF(badge.X + 6, badge.Y + 6, 22, 22), sel ? Color.White : Theme.Accent, 1.8f);   // 2.6: the "My PC" tile
            else TextRenderer.DrawText(g, d.Letter + ":", letterFont, badge, sel ? Color.White : Theme.Accent,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            if (d.ReadOnly) FilesGlyphs.Draw(g, "lock", new RectangleF(r.Right - 12 - 16, r.Y + 12, 16, 16), Theme.Warn, 1.6f);
            TextRenderer.DrawText(g, d.Name, nameFont, new Rectangle(r.X + 12, badge.Bottom + 7, r.Width - 24, 17), Theme.Ink,
                TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            TextRenderer.DrawText(g, d.IsPc ? "Transfer folder" : d.ReadOnly ? "Read only" : "Read and write", subFont, new Rectangle(r.X + 12, badge.Bottom + 25, r.Width - 24, 14), Theme.Muted,
                TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            if (sel && Focused)
            {
                using var fp = new Pen(Theme.Accent, 1) { DashStyle = DashStyle.Dot };
                using var fpath = WsGlyphs.Round(new Rectangle(r.X + 4, r.Y + 4, r.Width - 9, r.Height - 9), 7);
                g.DrawPath(fp, fpath);
            }
        }
        if (drives.Count == 0)
            TextRenderer.DrawText(g, "No drives", subFont, new Rectangle(0, PadTop, Width, 20), Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { letterFont.Dispose(); nameFont.Dispose(); subFont.Dispose(); }
        base.Dispose(disposing);
    }
}

/// <summary>A flat toolbar button: glyph and word, tinted on hover, muted when disabled.</summary>
internal sealed class ToolButton : Control
{
    readonly string glyph;
    readonly Font font = Theme.F(9.25f);
    bool hover, down;

    public ToolButton(string glyph, string text)
    {
        this.glyph = glyph;
        Text = text;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        Cursor = Cursors.Hand;
        BackColor = Color.White;
        Margin = new Padding(0, 0, 2, 0);
        var tw = TextRenderer.MeasureText(text, font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding).Width;
        Size = new Size(10 + 18 + 6 + tw + 12, 34);
        AccessibleName = text;
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Enter or Keys.Space || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Enter or Keys.Space) { e.Handled = true; OnClick(EventArgs.Empty); }
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        using (var bb = new SolidBrush(BackColor)) g.FillRectangle(bb, ClientRectangle);
        if (Enabled && (hover || down))
        {
            using var b = new SolidBrush(down ? Theme.InfoBg : Theme.Hover);
            using var path = WsGlyphs.Round(new Rectangle(0, 0, Width - 1, Height - 1), 6);
            g.FillPath(b, path);
        }
        var color = Enabled ? (hover ? Theme.Accent : Theme.Ink) : Theme.Pending;
        FilesGlyphs.Draw(g, glyph, new RectangleF(10, (Height - 18) / 2f, 18, 18), Enabled ? Theme.Accent : Theme.Pending, 1.7f);
        TextRenderer.DrawText(g, Text, font, new Rectangle(10 + 18 + 6, 0, Width - 34, Height), color,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        if (Focused)
        {
            using var fp = new Pen(Theme.Accent, 1) { DashStyle = DashStyle.Dot };
            using var fpath = WsGlyphs.Round(new Rectangle(2, 2, Width - 5, Height - 5), 5);
            g.DrawPath(fp, fpath);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) font.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>The search box of the toolbar: a magnifier, a borderless text box and a grey hint while it is empty.</summary>
internal sealed class SearchBox : Panel
{
    readonly TextBox box = new() { BorderStyle = BorderStyle.None, Font = Theme.F(9.75f), ForeColor = Theme.Ink, BackColor = Color.White };
    readonly Label hint = new() { Text = "Search this folder", Font = Theme.F(9.75f), ForeColor = Theme.Pending, BackColor = Color.White, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft };
    bool focused;

    public new event EventHandler? TextChanged;
    public event Action? EscapePressed;
    public event Action? EnterPressed;

    public SearchBox()
    {
        BackColor = Color.White;
        Height = 30;
        DoubleBuffered = true;
        box.TextChanged += (_, _) => { ShowHint(); TextChanged?.Invoke(this, EventArgs.Empty); };
        box.GotFocus += (_, _) => { focused = true; ShowHint(); Invalidate(); };
        box.LostFocus += (_, _) => { focused = false; ShowHint(); Invalidate(); };
        box.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape) { e.Handled = true; e.SuppressKeyPress = true; EscapePressed?.Invoke(); }
            else if (e.KeyCode == Keys.Enter) { e.Handled = true; e.SuppressKeyPress = true; EnterPressed?.Invoke(); }
        };
        hint.Click += (_, _) => box.Focus();
        Controls.Add(box);
        Controls.Add(hint);
        hint.BringToFront();   // the hint lies over the empty box and goes away while the person types in it
        Resize += (_, _) => Place();
        Place();
    }

    void ShowHint() => hint.Visible = box.Text.Length == 0 && !focused;

    void Place()
    {
        int h = box.PreferredHeight;
        box.SetBounds(30, (Height - h) / 2, Width - 30 - 10, h);
        hint.SetBounds(30, 0, Width - 30 - 10, Height);
    }

    public override string Text { get => box.Text; set => box.Text = value; }
    public bool HasFocus => box.Focused;
    public void FocusBox() { box.Focus(); box.SelectAll(); }
    public void Clear() { box.Text = ""; }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var p = new Pen(focused ? Theme.Accent : Theme.ControlLine);
        using var path = WsGlyphs.Round(new Rectangle(0, 0, Width - 1, Height - 1), 6);
        g.DrawPath(p, path);
        FilesGlyphs.Draw(g, "search", new RectangleF(8, (Height - 16) / 2f, 16, 16), Theme.Muted, 1.6f);
    }
}

/// <summary>The path as clickable segments: the drive, then every folder down to the current one. Never shows anything above the drive.</summary>
internal sealed class BreadcrumbBar : Control
{
    sealed record Segment(string Text, string Path, Rectangle Box, bool Last);

    readonly Font font = Theme.F(9.75f);
    readonly Font boldFont = Theme.F(9.75f, FontStyle.Bold);
    readonly List<Segment> segments = new();
    FileDrive? drive;
    string path = "";
    int hoverIndex = -1;

    public event Action<string>? SegmentPicked;

    public BreadcrumbBar()
    {
        BackColor = Theme.Ground;
        DoubleBuffered = true;
        TabStop = false;
    }

    public void Set(FileDrive drive, string path)
    {
        this.drive = drive;
        this.path = path;
        Relayout();
        Invalidate();
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); Relayout(); Invalidate(); }

    void Relayout()
    {
        segments.Clear();
        if (drive is null) return;
        var parts = new List<(string Text, string Path)> { (drive.Label, drive.Root) };
        var rel = path.Length > drive.Root.Length ? path[drive.Root.Length..].Trim('\\') : "";
        if (rel.Length > 0)
        {
            var acc = drive.Root.TrimEnd('\\');
            foreach (var p in rel.Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                acc += "\\" + p;
                parts.Add((p, acc + "\\"));
            }
        }
        // measure; when the path is too long, the middle parts are folded into "…" (which goes one level above the first shown part)
        const int chevron = 22, pad = 16;
        int Measure(string t, bool bold) => TextRenderer.MeasureText(t, bold ? boldFont : font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding).Width + pad;
        int avail = Width - 20;
        var widths = parts.Select((p, i) => Measure(p.Text, i == parts.Count - 1)).ToList();
        int total = widths.Sum() + chevron * (parts.Count - 1);
        int skipFrom = -1, skipTo = -1;   // indices folded (inclusive)
        if (total > avail && parts.Count > 2)
        {
            int dots = Measure("…", false) + chevron;
            // keep the drive and the last part; drop from index 1 on until it fits
            int kept = widths[0] + widths[^1] + chevron + dots;
            int end = parts.Count - 2;
            while (end >= 1 && kept + widths[end] + chevron <= avail) { kept += widths[end] + chevron; end--; }
            if (end >= 1) { skipFrom = 1; skipTo = end; }
        }
        int x = 10;
        for (int i = 0; i < parts.Count; i++)
        {
            if (i == skipFrom)
            {
                var above = parts[skipTo].Path;   // "…" goes to the deepest folded folder
                int dw = Measure("…", false);
                segments.Add(new Segment("…", above, new Rectangle(x, 4, dw, Height - 8), false));
                x += dw + chevron;
                i = skipTo;
                continue;
            }
            bool last = i == parts.Count - 1;
            segments.Add(new Segment(parts[i].Text, parts[i].Path, new Rectangle(x, 4, widths[i], Height - 8), last));
            x += widths[i] + chevron;
        }
    }

    int IndexAt(Point p)
    {
        for (int i = 0; i < segments.Count; i++) if (segments[i].Box.Contains(p)) return i;
        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int i = IndexAt(e.Location);
        if (i >= 0 && segments[i].Last) i = -1;
        if (i != hoverIndex) { hoverIndex = i; Cursor = i >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hoverIndex = -1; Cursor = Cursors.Default; Invalidate(); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left) return;
        int i = IndexAt(e.Location);
        if (i >= 0 && !segments[i].Last) SegmentPicked?.Invoke(segments[i].Path);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        using (var bb = new SolidBrush(BackColor)) g.FillRectangle(bb, ClientRectangle);
        for (int i = 0; i < segments.Count; i++)
        {
            var s = segments[i];
            if (i == hoverIndex)
            {
                using var hb = new SolidBrush(Theme.Hover);
                using var hp = WsGlyphs.Round(s.Box, 5);
                g.FillPath(hb, hp);
            }
            TextRenderer.DrawText(g, s.Text, s.Last ? boldFont : font, s.Box, s.Last ? Theme.Ink : (i == hoverIndex ? Theme.Accent : Theme.Muted),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            if (!s.Last)
                WsGlyphs.Draw(g, "chevron-right", new RectangleF(s.Box.Right + 3, s.Box.Y + (s.Box.Height - 14) / 2f, 14, 14), Theme.Pending, 1.6f);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { font.Dispose(); boldFont.Dispose(); }
        base.Dispose(disposing);
    }
}

/// <summary>"Copying 3 items…" with a bar and a Cancel button. Shown modally by the window; closes itself when the job finishes.</summary>
internal sealed class FilesProgressForm : Form
{
    readonly FileJob job;
    readonly Label title = new() { Font = Theme.F(11, FontStyle.Bold), ForeColor = Theme.Ink, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft };
    readonly Label line = new() { Font = Theme.F(9.5f), ForeColor = Theme.Muted, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
    readonly Panel bar = new() { Height = 8, BackColor = Theme.Line };
    readonly Button cancel = Theme.Secondary("Cancel");
    double fraction;
    bool finished;

    public FilesProgressForm(FileJob job)
    {
        this.job = job;
        Text = "SI Remote";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.White;
        ClientSize = new Size(440, 150);
        ControlBox = false;
        Font = Theme.F(9.75f);

        title.SetBounds(22, 18, 396, 26);
        title.Text = job.Title;
        line.SetBounds(22, 48, 396, 20);
        line.Text = "Preparing…";
        bar.SetBounds(22, 80, 396, 8);
        bar.Paint += PaintBar;
        cancel.Location = new Point(440 - 22 - cancel.Width, 104);
        cancel.Click += (_, _) => { cancel.Enabled = false; line.Text = "Stopping…"; job.Cancel(); };
        Controls.Add(title);
        Controls.Add(line);
        Controls.Add(bar);
        Controls.Add(cancel);
        CancelButton = cancel;

        job.Progress += (what, f) => Post(() => { fraction = f; line.Text = what; bar.Invalidate(); });
        job.Finished += (_, _) => Post(() => { finished = true; Close(); });
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        job.Start();
    }

    void Post(Action a)
    {
        try { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); }
        catch { }
    }

    void PaintBar(object? sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var bg = new SolidBrush(Theme.Line)) using (var p = WsGlyphs.Round(new Rectangle(0, 0, bar.Width, bar.Height), 4)) g.FillPath(bg, p);
        int w = (int)Math.Round(bar.Width * fraction);
        if (w > 0)
        {
            using var fg = new SolidBrush(Theme.Accent);
            using var p = WsGlyphs.Round(new Rectangle(0, 0, Math.Max(8, w), bar.Height), 4);
            g.FillPath(fg, p);
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!finished && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; job.Cancel(); return; }
        base.OnFormClosing(e);
    }
}

/// <summary>A small question or notice in the product's look: a heading, a sentence (or a list of them) and one to three buttons.</summary>
internal sealed class FilesDialog : Form
{
    FilesDialog(string heading, IReadOnlyList<string> lines, string? primary, string? secondary, bool danger, bool showCancel)
    {
        Text = "SI Remote";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.White;
        Font = Theme.F(9.75f);
        const int W = 460;

        var head = new Label { Text = heading, Font = Theme.F(11.5f, FontStyle.Bold), ForeColor = Theme.Ink, AutoSize = true, MaximumSize = new Size(W - 44, 0), Location = new Point(22, 18) };
        Controls.Add(head);
        int y = head.Bottom + 8;
        foreach (var l in lines)
        {
            var lab = new Label { Text = l, Font = Theme.F(9.75f), ForeColor = Theme.Muted, AutoSize = true, MaximumSize = new Size(W - 44, 0), Location = new Point(22, y) };
            Controls.Add(lab);
            y = lab.Bottom + 4;
        }
        y += 14;
        var footer = new Panel { BackColor = Theme.Ground, Location = new Point(0, y), Size = new Size(W, 58) };
        footer.Paint += (_, e) => { using var p = new Pen(Theme.Line); e.Graphics.DrawLine(p, 0, 0, W, 0); };
        int x = W - 14;
        if (primary is not null)
        {
            var b = danger ? Theme.Danger(primary) : Theme.Primary(primary);
            b.Click += (_, _) => { DialogResult = DialogResult.OK; Close(); };
            b.Location = new Point(x - b.Width, 12);
            x = b.Left - 8;
            footer.Controls.Add(b);
            AcceptButton = b;
        }
        if (secondary is not null)
        {
            var b = Theme.Secondary(secondary);
            b.Click += (_, _) => { DialogResult = DialogResult.No; Close(); };
            b.Location = new Point(x - b.Width, 12);
            x = b.Left - 8;
            footer.Controls.Add(b);
        }
        if (showCancel)
        {
            var b = Theme.Secondary(primary is null ? "OK" : "Cancel");
            b.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
            b.Location = new Point(x - b.Width, 12);
            footer.Controls.Add(b);
            CancelButton = b;
            if (primary is null) AcceptButton = b;
        }
        Controls.Add(footer);
        ClientSize = new Size(W, y + 58);
    }

    /// <summary>OK for the primary button, No for the secondary (when there is one), Cancel otherwise.</summary>
    public static DialogResult Ask(IWin32Window owner, string heading, string text, string primary, string? secondary, bool danger)
    {
        using var d = new FilesDialog(heading, new[] { text }, primary, secondary, danger, showCancel: true);
        return d.ShowDialog(owner);
    }

    /// <summary>A notice with a list of sentences (at most eight are shown) and an OK button.</summary>
    public static void Show(IWin32Window owner, string heading, IReadOnlyList<string> lines)
    {
        var shown = lines.Take(8).ToList();
        if (lines.Count > 8) shown.Add($"…and {lines.Count - 8} more. Details are in the log.");
        using var d = new FilesDialog(heading, shown, null, null, false, showCancel: true);
        d.ShowDialog(owner);
    }
}
