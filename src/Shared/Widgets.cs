using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace SIRemote;

/// <summary>Left-hand wizard step list (server app).</summary>
internal sealed class StepRail : Control
{
    readonly string[] steps;
    readonly Font regular = Theme.F(10);
    readonly Font bold = Theme.F(10, FontStyle.Bold);
    readonly Font small = Theme.F(8);
    readonly Font number = Theme.F(8.5f, FontStyle.Bold);
    int current;

    public StepRail(params string[] steps)
    {
        this.steps = steps;
        Dock = DockStyle.Left;
        Width = 196;
        BackColor = Theme.RailBg;
        DoubleBuffered = true;
    }

    public int Current { get => current; set { current = value; Invalidate(); } }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        using (var line = new Pen(Theme.Line)) g.DrawLine(line, Width - 1, 0, Width - 1, Height);

        for (var i = 0; i < steps.Length; i++)
        {
            var y = 28 + i * 42;
            var circle = new Rectangle(20, y, 24, 24);
            if (i < current)
            {
                using var b = new SolidBrush(Theme.Ok);
                g.FillEllipse(b, circle);
                using var p = new Pen(Color.White, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLines(p, new[] { new Point(27, y + 12), new Point(30, y + 16), new Point(37, y + 8) });
            }
            else if (i == current)
            {
                using var b = new SolidBrush(Theme.Accent);
                g.FillEllipse(b, circle);
                TextRenderer.DrawText(g, (i + 1).ToString(), number, circle, Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            else
            {
                g.FillEllipse(Brushes.White, circle);
                using var p = new Pen(Theme.Pending);
                g.DrawEllipse(p, circle);
                TextRenderer.DrawText(g, (i + 1).ToString(), number, circle, Theme.Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            TextRenderer.DrawText(g, steps[i], i == current ? bold : regular,
                new Rectangle(54, y, Width - 60, 24), i <= current ? Theme.Ink : Theme.Muted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
        }
        TextRenderer.DrawText(g, $"Solution Infotech\nVersion {AppInfo.Version}", small,
            new Rectangle(20, Height - 48, Width - 30, 40), Theme.Muted, TextFormatFlags.Left);
    }
}

/// <summary>One line of an install checklist: status glyph, title, optional detail.</summary>
internal sealed class CheckRow : TableLayoutPanel
{
    readonly Label icon = new()
    {
        AutoSize = false, Size = new Size(22, 22), Font = new Font("Segoe UI Symbol", 11f),
        TextAlign = ContentAlignment.MiddleCenter, Margin = new Padding(0, 6, 8, 6),
    };
    readonly Label title;
    readonly Label detail;

    public CheckRow(string text, string? detailText, int width)
    {
        ColumnCount = 3;
        RowCount = 1;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        MinimumSize = new Size(width, 0);
        MaximumSize = new Size(width, 0);
        Margin = new Padding(0);
        BackColor = Color.White;
        ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 32));
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        title = new Label { Text = text, AutoSize = true, Font = Theme.F(10), Margin = new Padding(0, 8, 0, 8) };
        detail = new Label { Text = detailText ?? "", AutoSize = true, Font = Theme.Mono(9), ForeColor = Theme.Muted, Margin = new Padding(8, 8, 0, 8) };
        Controls.Add(icon, 0, 0);
        Controls.Add(title, 1, 0);
        Controls.Add(detail, 2, 0);
        Wait();
    }

    public void Wait() => Set("○", Theme.Pending, Theme.Muted, false);
    public void Busy() => Set("◔", Theme.Accent, Theme.Ink, true);
    public void Fail() => Set("✖", Theme.Bad, Theme.Bad, true);
    public void Done(string? d = null)
    {
        Set("✔", Theme.Ok, Theme.Ink, false);
        if (d is not null) detail.Text = d;
    }
    public bool IsBusy { get; private set; }

    void Set(string glyph, Color iconColor, Color textColor, bool emphasis)
    {
        IsBusy = glyph == "◔";
        icon.Text = glyph;
        icon.ForeColor = iconColor;
        title.ForeColor = textColor;
        title.Font = Theme.F(10, emphasis ? FontStyle.Bold : FontStyle.Regular);
    }
}

internal static class Screens
{
    /// <summary>Replaces the contents of <paramref name="host"/> with a fresh vertical stack.</summary>
    public static FlowLayoutPanel Replace(Control host)
    {
        host.SuspendLayout();
        foreach (Control c in host.Controls.Cast<Control>().ToArray()) { host.Controls.Remove(c); c.Dispose(); }
        var st = Theme.Stack();
        host.Controls.Add(st);
        host.ResumeLayout();
        return st;
    }

    /// <summary>Sets footer buttons. The first one is rightmost (primary).</summary>
    public static Button[] SetButtons(FlowLayoutPanel bar, params (Button Button, Action<Button> OnClick)[] items)
    {
        bar.Controls.Clear();
        foreach (var (b, click) in items)
        {
            b.Click += (_, _) => click(b);
            bar.Controls.Add(b);
        }
        return items.Select(i => i.Button).ToArray();
    }

    public static Label FieldLabel(string text) => new()
    {
        Text = text, AutoSize = true, Font = Theme.F(10, FontStyle.Bold), ForeColor = Theme.Ink, Margin = new Padding(0, 4, 0, 4),
    };

    public static TextBox DarkLog(int width) => new()
    {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None,
        BackColor = Color.FromArgb(0x1F, 0x23, 0x28), ForeColor = Color.FromArgb(0xC9, 0xD1, 0xD9),
        Font = Theme.Mono(8.5f), Width = width, Height = 96, Margin = new Padding(0, 0, 0, 8),
    };
}
