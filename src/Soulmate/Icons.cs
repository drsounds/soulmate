using System.Drawing.Drawing2D;

namespace Soulmate;

/// <summary>The images of the toolbars, drawn in the manner of Office 2003 at the size that the screen needs.</summary>
public static class Icons
{
    private static readonly Color Outline = Color.FromArgb(0x3B, 0x4F, 0x81);
    private static readonly Color Paper = Color.White;
    private static readonly Color Blue = Color.FromArgb(0x4A, 0x7E, 0xD0);
    private static readonly Color Yellow = Color.FromArgb(0xFF, 0xD3, 0x64);
    private static readonly Color Green = Color.FromArgb(0x3F, 0xA0, 0x48);
    private static readonly Color Red = Color.FromArgb(0xD0, 0x42, 0x30);
    private static readonly Color Orange = Color.FromArgb(0xF0, 0x8A, 0x24);
    private static readonly Dictionary<(string, int), Bitmap> Cache = [];

    public static Bitmap Get(string name, int size = 16)
    {
        if (Cache.TryGetValue((name, size), out Bitmap? cached))
            return cached;
        Bitmap bitmap = new(size, size);
        using (Graphics g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.ScaleTransform(size / 16f, size / 16f);
            Draw(g, name);
        }
        return Cache[(name, size)] = bitmap;
    }

    private static void Draw(Graphics g, string name)
    {
        switch (name)
        {
            case "new": Page(g, 3, 1); break;
            case "file": Page(g, 3, 1); Lines(g, 5, 6, 6, 3); break;
            case "open": Folder(g, true); break;
            case "folder": Folder(g, false); break;
            case "workspace": Folder(g, false); Fill(g, Blue, 8, 8, 7, 6); Line(g, Paper, 1, 8, 10, 15, 10); break;
            case "explorer": Page(g, 1, 1); Page(g, 5, 4); break;
            case "save": Disk(g, 1.5f, 1.5f, 13); break;
            case "saveall": Disk(g, 4.5f, 1, 10); Disk(g, 1, 4.5f, 10); break;
            case "print":
                Fill(g, Paper, 4, 1, 8, 6); Box(g, Color.FromArgb(0xC9, 0xD3, 0xE8), 1.5f, 6, 13, 5.5f); Fill(g, Paper, 4, 10, 8, 5); Lines(g, 5, 11.5f, 6, 2);
                Fill(g, Green, 11.5f, 7.3f, 1.6f, 1.4f); break;
            case "cut":
                Line(g, Outline, 1.3f, 5, 1, 9.5f, 10); Line(g, Outline, 1.3f, 11, 1, 6.5f, 10);
                Circle(g, Blue, 3, 9.5f, 4); Circle(g, Blue, 9, 9.5f, 4); break;
            case "copy": Page(g, 1, 1, 8, 10); Page(g, 6, 5, 8, 10); break;
            case "paste": Box(g, Color.FromArgb(0xD9, 0xA5, 0x5B), 1.5f, 2, 10, 12); Fill(g, Color.Gray, 4, 1, 5, 2.5f); Page(g, 6, 6, 8, 9); break;
            case "undo": Curve(g, Blue, false); break;
            case "redo": Curve(g, Blue, true); break;
            case "back": Disc(g, Green, "M"); Arrow(g, Paper, false); break;
            case "forward": Disc(g, Green, "M"); Arrow(g, Paper, true); break;
            case "find": Glass(g, 1.5f, 1.5f); break;
            case "findfiles": Folder(g, false); Glass(g, 5, 4); break;
            case "gotofile": Page(g, 2, 1); Polygon(g, Green, 7, 10, 11, 10, 11, 7, 15.5f, 11.5f, 11, 15.5f, 11, 13, 7, 13); break;
            case "comment": Lines(g, 6, 3, 9, 4, Green); Text(g, "//", Green, 0, 3, 8); break;
            case "indent": Lines(g, 6, 2.5f, 9, 5); Polygon(g, Blue, 1, 5, 5, 8, 1, 11); break;
            case "outdent": Lines(g, 6, 2.5f, 9, 5); Polygon(g, Blue, 5, 5, 1, 8, 5, 11); break;
            case "format": Lines(g, 1.5f, 3, 12, 2); Lines(g, 4.5f, 8, 9, 3, Blue); break;
            case "wrap":
                Lines(g, 1.5f, 3, 13, 1); Line(g, Blue, 1.4f, 1.5f, 8, 13, 8); Line(g, Blue, 1.4f, 13.5f, 8, 13.5f, 12); Line(g, Blue, 1.4f, 13.5f, 12, 8, 12);
                Polygon(g, Blue, 9, 9.5f, 5, 12, 9, 14.5f); break;
            case "whitespace": Text(g, "¶", Blue, 1.5f, 0, 11.5f); break;
            case "palette": Box(g, Paper, 1, 2.5f, 14, 11); Fill(g, Blue, 1.5f, 3, 13, 2.5f); Text(g, ">", Outline, 2, 4.8f, 7.5f); Line(g, Outline, 1.2f, 8, 11.5f, 12.5f, 11.5f); break;
            case "problems": Polygon(g, Yellow, 8, 1, 15.5f, 14.5f, 0.5f, 14.5f); Line(g, Outline, 1.7f, 8, 5.5f, 8, 10); Fill(g, Outline, 7.2f, 11.5f, 1.7f, 1.7f); break;
            case "error": Circle(g, Red, 1.5f, 1.5f, 13, true); Line(g, Paper, 2, 5, 5, 11, 11); Line(g, Paper, 2, 11, 5, 5, 11); break;
            case "information": Circle(g, Blue, 1.5f, 1.5f, 13, true); Line(g, Paper, 2, 8, 7, 8, 12); Fill(g, Paper, 7, 3.8f, 2, 2); break;
            case "output": Box(g, Paper, 1, 2, 14, 12); Lines(g, 3, 5, 9, 4, Blue); break;
            case "extensions": Box(g, Blue, 1.5f, 6.5f, 5.5f, 5.5f); Box(g, Green, 1.5f, 1, 5.5f, 5.5f); Box(g, Yellow, 7, 6.5f, 5.5f, 5.5f); Box(g, Orange, 9.5f, 0.8f, 5.5f, 5.5f); break;
            case "plugin": Line(g, Outline, 1.8f, 5, 1, 5, 5); Line(g, Outline, 1.8f, 11, 1, 11, 5); Box(g, Blue, 2.5f, 4.5f, 11, 6); Line(g, Outline, 1.8f, 8, 10.5f, 8, 15); break;
            case "theme": Circle(g, Color.FromArgb(0xF3, 0xDC, 0xB4), 1, 2, 13, true); Circle(g, Red, 4, 4, 2.5f, true); Circle(g, Blue, 8.5f, 4, 2.5f, true); Circle(g, Green, 4, 9, 2.5f, true); Circle(g, Yellow, 8.5f, 9.5f, 2.5f, true); break;
            case "symbol": Polygon(g, Orange, 8, 1, 15, 8, 8, 15, 1, 8); Polygon(g, Yellow, 8, 3.5f, 12, 7.5f, 8, 8.5f, 4, 7.5f); break;
            case "definition": Page(g, 1, 3); Polygon(g, Blue, 7, 9, 11, 9, 11, 6, 15.5f, 10.5f, 11, 15, 11, 12, 7, 12); break;
            case "references": Page(g, 5, 1); Polygon(g, Orange, 9, 8, 5, 8, 5, 5, 0.5f, 9.5f, 5, 14, 5, 11, 9, 11); break;
            case "run": Polygon(g, Green, 3, 1.5f, 14, 8, 3, 14.5f); break;
            case "stop": Box(g, Red, 2.5f, 2.5f, 11, 11); break;
            case "task": Box(g, Paper, 2, 1.5f, 12, 13); Line(g, Green, 1.8f, 4, 5, 6, 7); Line(g, Green, 1.8f, 6, 7, 11, 3.5f); Lines(g, 4, 10, 8, 2); break;
            case "build": Line(g, Color.FromArgb(0x9A, 0x62, 0x2E), 2.5f, 3, 14, 9, 7); Polygon(g, Color.FromArgb(0x8A, 0x95, 0xAA), 5, 4.5f, 9, 1, 14.5f, 6, 12, 9.5f); break;
            case "terminal": Box(g, Color.FromArgb(0x22, 0x28, 0x38), 1, 2, 14, 12); Text(g, ">_", Color.FromArgb(0x8C, 0xE6, 0x8C), 1.5f, 3, 6.5f); break;
            case "soulmate":
                using (GraphicsPath heart = new())
                {
                    heart.AddBezier(8, 14.5f, -5, 6, 3, -2.5f, 8, 4);
                    heart.AddBezier(8, 4, 13, -2.5f, 21, 6, 8, 14.5f);
                    using LinearGradientBrush brush = new(new RectangleF(0, 0, 16, 16), Color.FromArgb(0x7B, 0xA4, 0xE0), Color.FromArgb(0x00, 0x35, 0x91), 60f);
                    g.FillPath(brush, heart);
                    using Pen pen = new(Color.FromArgb(0x00, 0x2D, 0x70), 0.8f);
                    g.DrawPath(pen, heart);
                }
                Text(g, "{ }", Paper, 2.6f, 3.6f, 5.5f);
                break;
        }
    }

    private static void Page(Graphics g, float x, float y, float width = 10, float height = 13.5f)
    {
        PointF[] shape = [new(x, y), new(x + width - 3, y), new(x + width, y + 3), new(x + width, y + height), new(x, y + height)];
        using LinearGradientBrush brush = new(new RectangleF(x - 1, y - 1, width + 2, height + 2), Paper, Color.FromArgb(0xD5, 0xE2, 0xF8), 60f);
        using Pen pen = new(Outline, 1);
        g.FillPolygon(brush, shape);
        g.DrawPolygon(pen, shape);
        g.DrawLines(pen, [new PointF(x + width - 3, y), new PointF(x + width - 3, y + 3), new PointF(x + width, y + 3)]);
    }

    private static void Folder(Graphics g, bool open)
    {
        Color edge = Color.FromArgb(0x9C, 0x6F, 0x10);
        using Pen pen = new(edge, 1);
        using LinearGradientBrush brush = new(new RectangleF(0, 1, 16, 14), Color.FromArgb(0xFF, 0xF0, 0xB8), Color.FromArgb(0xF2, 0xBC, 0x42), 80f);
        PointF[] back = [new(1, 3), new(6, 3), new(7.5f, 5), new(13.5f, 5), new(13.5f, 13.5f), new(1, 13.5f)];
        g.FillPolygon(brush, back);
        g.DrawPolygon(pen, back);
        if (!open)
            return;
        PointF[] front = [new(3.5f, 7.5f), new(15.5f, 7.5f), new(13.5f, 13.5f), new(1, 13.5f)];
        g.FillPolygon(brush, front);
        g.DrawPolygon(pen, front);
    }

    private static void Disk(Graphics g, float x, float y, float size)
    {
        Box(g, Blue, x, y, size, size);
        Fill(g, Paper, x + size * 0.2f, y + 0.5f, size * 0.6f, size * 0.42f);
        Fill(g, Color.FromArgb(0xC9, 0xD3, 0xE8), x + size * 0.25f, y + size * 0.62f, size * 0.5f, size * 0.38f);
        Fill(g, Outline, x + size * 0.32f, y + size * 0.68f, size * 0.14f, size * 0.25f);
    }

    private static void Glass(Graphics g, float x, float y)
    {
        Line(g, Color.FromArgb(0x9A, 0x62, 0x2E), 2.6f, x + 7, y + 7, x + 10.5f, y + 10.5f);
        using SolidBrush lens = new(Color.FromArgb(0xB0, 0xD8, 0xEC, 0xFF));
        using Pen pen = new(Outline, 1.5f);
        g.FillEllipse(lens, x, y, 8, 8);
        g.DrawEllipse(pen, x, y, 8, 8);
    }

    private static void Curve(Graphics g, Color color, bool mirrored)
    {
        GraphicsState state = g.Save();
        if (mirrored)
        {
            g.TranslateTransform(16, 0);
            g.ScaleTransform(-1, 1);
        }
        using Pen pen = new(color, 2.2f);
        g.DrawArc(pen, 3, 4.5f, 10.5f, 9, 200, 215);
        Polygon(g, color, 0.8f, 2, 7.5f, 7.8f, 0.8f, 9);
        g.Restore(state);
    }

    private static void Disc(Graphics g, Color color, string _) => Circle(g, color, 1, 1, 14, true);

    private static void Arrow(Graphics g, Color color, bool right)
    {
        float Flip(float x) => right ? 16 - x : x;
        Polygon(g, color, Flip(3.5f), 8, Flip(8), 3.8f, Flip(8), 6.7f, Flip(12.5f), 6.7f, Flip(12.5f), 9.3f, Flip(8), 9.3f, Flip(8), 12.2f);
    }

    private static void Lines(Graphics g, float x, float y, float width, int count, Color? color = null)
    {
        for (int i = 0; i < count; i++)
            Line(g, color ?? Color.FromArgb(0x7A, 0x88, 0xA8), 1.1f, x, y + i * 2.5f, x + (i % 2 == 0 ? width : width * 0.7f), y + i * 2.5f);
    }

    private static void Line(Graphics g, Color color, float width, float x1, float y1, float x2, float y2)
    {
        using Pen pen = new(color, width) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(pen, x1, y1, x2, y2);
    }

    private static void Fill(Graphics g, Color color, float x, float y, float width, float height)
    {
        using SolidBrush brush = new(color);
        g.FillRectangle(brush, x, y, width, height);
    }

    private static void Box(Graphics g, Color color, float x, float y, float width, float height)
    {
        using LinearGradientBrush brush = new(new RectangleF(x - 1, y - 1, width + 2, height + 2), ControlPaint.Light(color, 0.6f), color, 60f);
        using Pen pen = new(Outline, 1);
        g.FillRectangle(brush, x, y, width, height);
        g.DrawRectangle(pen, x, y, width, height);
    }

    private static void Circle(Graphics g, Color color, float x, float y, float size, bool filled = false)
    {
        if (filled)
        {
            using LinearGradientBrush brush = new(new RectangleF(x - 1, y - 1, size + 2, size + 2), ControlPaint.Light(color, 0.6f), color, 60f);
            g.FillEllipse(brush, x, y, size, size);
        }
        using Pen pen = new(filled ? ControlPaint.Dark(color, 0.1f) : color, filled ? 0.8f : 1.6f);
        g.DrawEllipse(pen, x, y, size, size);
    }

    private static void Polygon(Graphics g, Color color, params float[] coordinates)
    {
        PointF[] points = [.. coordinates.Chunk(2).Select(pair => new PointF(pair[0], pair[1]))];
        using SolidBrush brush = new(color);
        using Pen pen = new(ControlPaint.Dark(color, 0.1f), 0.7f) { LineJoin = LineJoin.Round };
        g.FillPolygon(brush, points);
        g.DrawPolygon(pen, points);
    }

    private static void Text(Graphics g, string text, Color color, float x, float y, float size)
    {
        using Font font = new("Consolas", size, FontStyle.Bold, GraphicsUnit.Pixel);
        using SolidBrush brush = new(color);
        g.DrawString(text, font, brush, x, y, StringFormat.GenericTypographic);
    }

    public static Icon CreateIcon(string name, int size = 32)
    {
        // The bitmap handle belongs to the icon until the application ends.
        return Icon.FromHandle(Get(name, size).GetHicon());
    }
}
