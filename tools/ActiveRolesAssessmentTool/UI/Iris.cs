using System.Drawing.Drawing2D;

namespace ActiveRoles.Dashboard.AssessmentTool.UI;

/// <summary>IRIS design tokens (wwwroot/css/iris-tokens.css) mapped to WinForms.</summary>
internal static class Iris
{
    public static readonly Color BackgroundPrimary = ColorTranslator.FromHtml("#ffffff");
    public static readonly Color BackgroundSecondary = ColorTranslator.FromHtml("#f1f5f9");
    public static readonly Color BackgroundTertiary = ColorTranslator.FromHtml("#e2e8f0");
    public static readonly Color BackgroundBrand = ColorTranslator.FromHtml("#dff2fe");
    public static readonly Color BackgroundSuccess = ColorTranslator.FromHtml("#f0fdf4");
    public static readonly Color BackgroundWarning = ColorTranslator.FromHtml("#fefce8");
    public static readonly Color BackgroundError = ColorTranslator.FromHtml("#fef2f2");
    public static readonly Color BaseBrand = ColorTranslator.FromHtml("#00a6f4");
    public static readonly Color BaseSuccess = ColorTranslator.FromHtml("#00c950");
    public static readonly Color BaseWarning = ColorTranslator.FromHtml("#f0b100");
    public static readonly Color BaseError = ColorTranslator.FromHtml("#fb2c36");
    public static readonly Color BorderDefault = ColorTranslator.FromHtml("#cad5e2");
    public static readonly Color BorderMuted = ColorTranslator.FromHtml("#e2e8f0");
    public static readonly Color BadgeSuccess = ColorTranslator.FromHtml("#05df72");
    public static readonly Color BadgeWarning = ColorTranslator.FromHtml("#fdc700");
    public static readonly Color BadgeError = ColorTranslator.FromHtml("#ffa2a2");
    public static readonly Color BadgeInfo = ColorTranslator.FromHtml("#74d4ff");
    public static readonly Color ContentPrimary = ColorTranslator.FromHtml("#0f172b");
    public static readonly Color ContentSecondary = ColorTranslator.FromHtml("#314158");
    public static readonly Color ContentTertiary = ColorTranslator.FromHtml("#62748e");
    public static readonly Color ContentBrand = ColorTranslator.FromHtml("#0084d1");
    public static readonly Color ContentSuccess = ColorTranslator.FromHtml("#00a63e");
    public static readonly Color ContentWarning = ColorTranslator.FromHtml("#d08700");
    public static readonly Color ContentError = ColorTranslator.FromHtml("#e7000b");
    public static readonly Color ButtonPrimaryHover = ColorTranslator.FromHtml("#0084d1");

    public static readonly string FontFamilyName =
        FontFamily.Families.Any(f => f.Name.Equals("Inter", StringComparison.OrdinalIgnoreCase)) ? "Inter" : "Segoe UI";

    public static Font Font(float px, FontStyle style = FontStyle.Regular) => new(FontFamilyName, px, style, GraphicsUnit.Pixel);

    public static readonly Font BodyS = Font(14);
    public static readonly Font BodyXs = Font(12);
    public static readonly Font LabelS = Font(14, FontStyle.Bold);
    public static readonly Font TitleM = Font(16, FontStyle.Bold);
    public static readonly Font TitleL = Font(20, FontStyle.Bold);
    public static readonly Font TitleXl = Font(24, FontStyle.Bold);

    public static GraphicsPath Rounded(Rectangle r, int radius)
    {
        var path = new GraphicsPath();
        var d = Math.Max(1, radius * 2);
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>Green check or red cross in a filled circle, as used by IRIS status icons.</summary>
    public static Bitmap StatusIcon(bool success, int size = 16)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var fill = new SolidBrush(success ? ContentSuccess : ContentError))
            g.FillEllipse(fill, 0, 0, size - 1, size - 1);
        using var pen = new Pen(Color.White, Math.Max(1.6f, size / 8f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        float s = size;
        if (success)
            g.DrawLines(pen, [new PointF(s * .28f, s * .52f), new PointF(s * .44f, s * .68f), new PointF(s * .72f, s * .36f)]);
        else
        {
            g.DrawLine(pen, s * .33f, s * .33f, s * .67f, s * .67f);
            g.DrawLine(pen, s * .67f, s * .33f, s * .33f, s * .67f);
        }
        return bmp;
    }

    public static Label Text(string text, Font font, Color color, int maxWidth = 0) => new()
    {
        Text = text,
        Font = font,
        ForeColor = color,
        AutoSize = true,
        MaximumSize = new Size(maxWidth, 0),
        Margin = new Padding(0, 0, 0, 4)
    };
}

/// <summary>IRIS button: primary (filled brand) or secondary (outlined).</summary>
internal sealed class IrisButton : Button
{
    private readonly bool _primary;

    public IrisButton(string text, bool primary)
    {
        _primary = primary;
        Text = text;
        Font = Iris.LabelS;
        FlatStyle = FlatStyle.Flat;
        Cursor = Cursors.Hand;
        AutoSize = true;
        MinimumSize = new Size(0, 36);
        Padding = new Padding(12, 0, 12, 0);
        FlatAppearance.BorderSize = primary ? 0 : 1;
        FlatAppearance.BorderColor = Iris.BorderDefault;
        FlatAppearance.MouseOverBackColor = primary ? Iris.ButtonPrimaryHover : Iris.BackgroundSecondary;
        FlatAppearance.MouseDownBackColor = primary ? Iris.ButtonPrimaryHover : Iris.BackgroundTertiary;
        ApplyColors();
        EnabledChanged += (_, _) => ApplyColors();
    }

    private void ApplyColors()
    {
        BackColor = _primary ? (Enabled ? Iris.BaseBrand : Iris.BackgroundTertiary) : Iris.BackgroundPrimary;
        ForeColor = _primary ? (Enabled ? Color.White : Iris.ContentTertiary) : (Enabled ? Iris.ContentPrimary : Iris.ContentTertiary);
    }
}

/// <summary>Rounded, bordered IRIS card surface.</summary>
internal class IrisCard : Panel
{
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Color BorderColor { get; set; } = Iris.BorderMuted;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Color? AccentColor { get; set; }

    public IrisCard()
    {
        BackColor = Iris.BackgroundPrimary;
        Padding = new Padding(16);
        DoubleBuffered = true;
        ResizeRedraw = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
    }

    protected override void OnControlAdded(ControlEventArgs e)
    {
        base.OnControlAdded(e);
        e.Control!.Dock = DockStyle.None;
        e.Control.Location = new Point(Padding.Left, Padding.Top);
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        var h = Padding.Vertical;
        foreach (Control c in Controls) if (c.Visible) h = Math.Max(h, c.Bottom + Padding.Bottom);
        return new Size(MinimumSize.Width > 0 ? MinimumSize.Width : Width, h);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Iris.BackgroundSecondary);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = Iris.Rounded(r, 8);
        using var fill = new SolidBrush(BackColor);
        e.Graphics.FillPath(fill, path);
        if (AccentColor is { } accent)
        {
            using var clip = new Region(path);
            e.Graphics.SetClip(clip, CombineMode.Replace);
            using var a = new SolidBrush(accent);
            e.Graphics.FillRectangle(a, 0, 0, 4, Height);
            e.Graphics.ResetClip();
        }
        using var pen = new Pen(BorderColor);
        e.Graphics.DrawPath(pen, path);
    }
}

/// <summary>IRIS badge (pill) with tinted background and border.</summary>
internal sealed class IrisBadge : Control
{
    private readonly Color _back, _border, _fore;

    public IrisBadge(string text, Color back, Color border, Color fore)
    {
        Text = text;
        _back = back;
        _border = border;
        _fore = fore;
        Font = Iris.Font(12, FontStyle.Bold);
        DoubleBuffered = true;
        var size = TextRenderer.MeasureText(text, Font);
        Size = new Size(size.Width + 14, 22);
        Margin = new Padding(0, 0, 6, 0);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Iris.BackgroundPrimary);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Iris.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), (Height - 1) / 2);
        using var fill = new SolidBrush(_back);
        using var pen = new Pen(_border);
        e.Graphics.FillPath(fill, path);
        e.Graphics.DrawPath(pen, path);
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, _fore, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}

/// <summary>Circular grade indicator with a score ring.</summary>
internal sealed class GradeRing : Control
{
    private readonly string _grade;
    private readonly int _score;
    private readonly Color _color;

    public GradeRing(string grade, int score, Color color)
    {
        _grade = grade;
        _score = score;
        _color = color;
        Size = new Size(96, 96);
        DoubleBuffered = true;
        Margin = new Padding(0, 0, 16, 0);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Iris.BackgroundPrimary);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new Rectangle(6, 6, Width - 13, Height - 13);
        using (var track = new Pen(Iris.BackgroundTertiary, 8))
            g.DrawEllipse(track, r);
        using (var arc = new Pen(_color, 8) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            if (_score > 0) g.DrawArc(arc, r, -90, 360f * Math.Clamp(_score, 0, 100) / 100f);
        TextRenderer.DrawText(g, _grade, Iris.Font(30, FontStyle.Bold), new Rectangle(0, 14, Width, 44), _color,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        TextRenderer.DrawText(g, $"{_score}/100", Iris.BodyXs, new Rectangle(0, 54, Width, 20), Iris.ContentTertiary,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}
