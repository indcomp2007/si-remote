using System.Drawing.Drawing2D;

namespace SIRemote.Workspace;

/// <summary>The line icons of the boards, drawn with GDI so the workspace needs no image files.
/// Every glyph is laid out in a 24-unit square and scaled into the target rectangle, to match the SVGs in the designs.</summary>
internal static class WsGlyphs
{
    /// <summary>A rounded rectangle path (used for tiles, badges and the logo square).</summary>
    public static GraphicsPath Round(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = radius * 2f;
        if (d > r.Width) d = r.Width;
        if (d > r.Height) d = r.Height;
        if (d <= 0f) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    /// <summary>Draws one named glyph in <paramref name="box"/> with the given stroke colour and width.</summary>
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
        void Dot(float x, float y) => g.FillEllipse(fill, X(x) - W(0.9f), Y(y) - H(0.9f), W(1.8f), H(1.8f));

        switch (name)
        {
            case "logo":          // monitor + stand
                using (var r = Round(Rc(3, 5, 18, 11), W(2)))
                    g.DrawPath(pen, r);
                Line(9, 20, 15, 20);
                Line(12, 16, 12, 20);
                break;

            case "minimize":
                Line(5, 12, 19, 12);
                break;

            case "close":
                Line(5, 5, 19, 19);
                Line(19, 5, 5, 19);
                break;

            case "chevron-left":
                g.DrawLines(pen, new[] { new PointF(X(15), Y(6)), new PointF(X(9), Y(12)), new PointF(X(15), Y(18)) });
                break;

            case "chevron-right":
                g.DrawLines(pen, new[] { new PointF(X(9), Y(6)), new PointF(X(15), Y(12)), new PointF(X(9), Y(18)) });
                break;

            case "signout":      // door frame + arrow pointing out
                g.DrawLines(pen, new[] { new PointF(X(9), Y(4)), new PointF(X(5), Y(4)), new PointF(X(5), Y(20)), new PointF(X(9), Y(20)) });
                g.DrawLines(pen, new[] { new PointF(X(14), Y(8)), new PointF(X(18), Y(12)), new PointF(X(14), Y(16)) });
                Line(18, 12, 9, 12);
                break;

            case "apps":         // four squares
                using (var a = Round(Rc(4, 4, 7, 7), W(1.4f))) g.DrawPath(pen, a);
                using (var a = Round(Rc(13, 4, 7, 7), W(1.4f))) g.DrawPath(pen, a);
                using (var a = Round(Rc(4, 13, 7, 7), W(1.4f))) g.DrawPath(pen, a);
                using (var a = Round(Rc(13, 13, 7, 7), W(1.4f))) g.DrawPath(pen, a);
                break;

            case "folder":
                g.DrawLines(pen, new[]
                {
                    new PointF(X(3), Y(19)), new PointF(X(3), Y(6)), new PointF(X(9), Y(6)),
                    new PointF(X(11), Y(8)), new PointF(X(21), Y(8)), new PointF(X(21), Y(19)), new PointF(X(3), Y(19)),
                });
                break;

            case "wifi":         // connected-to-SI-Remote tray glyph
                g.DrawArc(pen, Rc(4, 7, 16, 16), 200, 140);
                g.DrawArc(pen, Rc(7, 10.5f, 10, 12), 205, 130);
                Dot(12, 18);
                break;

            case "info":
                g.DrawEllipse(pen, Rc(3, 3, 18, 18));
                Line(12, 11, 12, 16);
                Dot(12, 8);
                break;

            case "chat":         // message bubble
                using (var b = Round(Rc(3, 4, 18, 14), W(4)))
                    g.DrawPath(pen, b);
                g.DrawLines(pen, new[] { new PointF(X(8), Y(18)), new PointF(X(6), Y(21)), new PointF(X(11), Y(18)) });
                break;

            case "clock":
                g.DrawEllipse(pen, Rc(3, 3, 18, 18));
                Line(12, 7, 12, 12);
                Line(12, 12, 15, 14);
                break;

            case "exit":         // working-hours-over door with arrow
                g.DrawLines(pen, new[] { new PointF(X(9), Y(21)), new PointF(X(5), Y(21)), new PointF(X(5), Y(3)), new PointF(X(9), Y(3)) });
                g.DrawLines(pen, new[] { new PointF(X(16), Y(17)), new PointF(X(21), Y(12)), new PointF(X(16), Y(7)) });
                Line(21, 12, 9, 12);
                break;

            case "lock":
                using (var body = Round(Rc(6, 11, 12, 9), W(1.5f)))
                    g.DrawPath(pen, body);
                g.DrawArc(pen, Rc(8, 5, 8, 10), 180, 180);
                Line(8, 11, 8, 8.5f);
                Line(16, 11, 16, 8.5f);
                break;

            case "pclock":       // monitor with a small padlock
                using (var r = Round(Rc(3, 5, 18, 11), W(2)))
                    g.DrawPath(pen, r);
                Line(9, 20, 15, 20);
                Line(12, 16, 12, 20);
                g.DrawRectangle(pen, X(9.5f), Y(10.5f), W(5), H(4));
                g.DrawArc(pen, Rc(10.5f, 7.5f, 3, 4.5f), 180, 180);
                break;

            default:
                g.DrawEllipse(pen, Rc(4, 4, 16, 16));
                break;
        }

        g.SmoothingMode = oldSmoothing;
    }
}
