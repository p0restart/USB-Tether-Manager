using System.Drawing.Drawing2D;
using System.Reflection;
using System.Runtime.InteropServices;

namespace UsbTetherManager;

internal enum StatusIconKind { Idle, Working, Healthy, Warning, Error }

internal static class FluentUi
{
    public static string AppVersion
    {
        get
        {
            var version = Assembly.GetExecutingAssembly().GetName().Version;
            return version == null ? "0.4.0" : $"{version.Major}.{version.Minor}.{version.Build}";
        }
    }

    public static Color Canvas => SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(242, 245, 250);
    public static Color Surface => SystemInformation.HighContrast ? SystemColors.Window : Color.White;
    public static Color SubtleSurface => SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(247, 249, 252);
    public static Color Ink => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(20, 30, 48);
    public static Color Muted => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(84, 98, 120);
    public static Color SoftMuted => SystemInformation.HighContrast ? SystemColors.GrayText : Color.FromArgb(124, 138, 158);
    public static Color Line => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(221, 229, 239);
    public static Color SoftLine => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(236, 241, 247);
    public static Color Accent => SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(0, 103, 192);
    public static Color AccentHover => SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(0, 90, 170);
    public static Color AccentPressed => SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(0, 76, 146);
    public static Color AccentSoft => SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(232, 243, 254);
    public static Color AccentInk => SystemInformation.HighContrast ? SystemColors.HighlightText : Color.White;
    public static Color Success => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(15, 123, 67);
    public static Color SuccessSoft => SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(230, 246, 237);
    public static Color Warning => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(166, 91, 10);
    public static Color WarningSoft => SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(254, 243, 224);
    public static Color Danger => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(196, 43, 28);
    public static Color DangerSoft => SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(253, 236, 234);
    public static Color NeutralSoft => SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(237, 241, 247);

    public static Label Label(string text, Color color, float size = 9.5f, FontStyle style = FontStyle.Regular) => new()
    {
        Text = text,
        ForeColor = color,
        Font = new Font("Microsoft YaHei UI", size, style),
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleLeft,
        Margin = Padding.Empty
    };

    public static TableLayoutPanel Rows(params int[] heights)
    {
        var grid = new BufferedTableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 1, RowCount = heights.Length };
        grid.ColumnStyles.Add(new(SizeType.Percent, 100));
        foreach (var height in heights)
            grid.RowStyles.Add(height < 0 ? new(SizeType.Percent, 100) : new(SizeType.Absolute, height));
        return grid;
    }

    public static Panel Divider(Color? color = null) => new BufferedPanel
    {
        Dock = DockStyle.Fill,
        Margin = Padding.Empty,
        BackColor = color ?? SoftLine
    };

    public static GraphicsPath RoundedPath(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        var diameter = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        if (diameter <= 0.1f)
        {
            path.AddRectangle(bounds);
            return path;
        }
        path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void Rounded(Graphics graphics, RectangleF bounds, float radius, Color fill, Color border, float borderWidth = 1f)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = RoundedPath(bounds, radius);
        if (fill != Color.Transparent)
        {
            using var brush = new SolidBrush(fill);
            graphics.FillPath(brush, path);
        }
        if (border != Color.Transparent)
        {
            using var pen = new Pen(border, borderWidth);
            graphics.DrawPath(pen, path);
        }
    }

    public static Color StatusIconColor(StatusIconKind kind) => kind switch
    {
        StatusIconKind.Healthy => Color.FromArgb(16, 137, 62),
        StatusIconKind.Error => Color.FromArgb(217, 48, 37),
        StatusIconKind.Warning => Color.FromArgb(217, 119, 6),
        StatusIconKind.Working => Color.FromArgb(0, 103, 192),
        _ => Color.FromArgb(100, 116, 139)
    };

    public static Bitmap RenderStatusBitmap(StatusIconKind kind, int size = 64)
    {
        var bitmap = new Bitmap(size, size);
        var s = size / 64f;
        using var g = Graphics.FromImage(bitmap);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var bg = StatusIconColor(kind);
        Rounded(g, new(2 * s, 2 * s, 60 * s, 60 * s), 15 * s, bg, Color.FromArgb(55, 255, 255, 255), Math.Max(1f, 1.5f * s));
        using var pen = new Pen(Color.White, Math.Max(1.6f, 4f * s))
        {
            LineJoin = LineJoin.Round,
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };
        Rounded(g, new(18 * s, 11 * s, 28 * s, 42 * s), 5.5f * s, Color.Transparent, Color.White, Math.Max(1.6f, 3.8f * s));
        g.DrawLine(pen, 28 * s, 46 * s, 36 * s, 46 * s);

        if (kind == StatusIconKind.Healthy)
        {
            g.DrawLines(pen, [
                new PointF(25 * s, 29 * s),
                new PointF(30.5f * s, 34.5f * s),
                new PointF(39.5f * s, 23.5f * s)
            ]);
        }
        else if (kind == StatusIconKind.Error)
        {
            g.DrawLine(pen, 26 * s, 23 * s, 38 * s, 35 * s);
            g.DrawLine(pen, 38 * s, 23 * s, 26 * s, 35 * s);
        }
        else if (kind == StatusIconKind.Warning)
        {
            g.DrawLine(pen, 32 * s, 21 * s, 32 * s, 31.5f * s);
            using var dot = new SolidBrush(Color.White);
            g.FillEllipse(dot, 29.5f * s, 35.5f * s, 5 * s, 5 * s);
        }
        else if (kind == StatusIconKind.Working)
        {
            g.DrawLine(pen, 27 * s, 22 * s, 37 * s, 22 * s);
            g.DrawLine(pen, 32 * s, 22 * s, 32 * s, 35 * s);
        }
        return bitmap;
    }

    public static Icon CreateStatusIcon(StatusIconKind kind)
    {
        using var bitmap = RenderStatusBitmap(kind, 64);
        var handle = bitmap.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(handle);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    public static Icon CreateAppIcon() => CreateStatusIcon(StatusIconKind.Working);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr handle);
}

internal sealed class BufferedPanel : Panel
{
    public BufferedPanel() => DoubleBuffered = true;
}

internal sealed class BufferedTableLayoutPanel : TableLayoutPanel
{
    public BufferedTableLayoutPanel() => DoubleBuffered = true;
}

internal sealed class BufferedFlowLayoutPanel : FlowLayoutPanel
{
    public BufferedFlowLayoutPanel() => DoubleBuffered = true;
}

internal sealed class FluentCard : Panel
{
    private Color accentStrip = Color.Transparent;

    public FluentCard(Padding padding)
    {
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        Padding = padding;
        BackColor = FluentUi.Surface;
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Color AccentStrip
    {
        get => accentStrip;
        set
        {
            if (accentStrip != value)
            {
                accentStrip = value;
                Invalidate();
            }
        }
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var scale = DeviceDpi / 96f;
        var radius = 11 * scale;
        e.Graphics.Clear(Parent?.BackColor ?? FluentUi.Canvas);
        if (!SystemInformation.HighContrast && Height > 4)
        {
            var shadow = new RectangleF(1f, 2f * scale, Width - 2f, Height - 2.5f * scale);
            FluentUi.Rounded(e.Graphics, shadow, radius, Color.FromArgb(14, 15, 28, 52), Color.Transparent);
        }
        var cardBounds = new RectangleF(.5f, .5f, Width - 1.5f, Height - 2.5f * scale);
        FluentUi.Rounded(e.Graphics, cardBounds, radius, BackColor, FluentUi.Line);
        if (accentStrip != Color.Transparent && !SystemInformation.HighContrast)
        {
            var stripHeight = Math.Max(14 * scale, cardBounds.Height - 24 * scale);
            var stripY = cardBounds.Top + (cardBounds.Height - stripHeight) / 2f;
            FluentUi.Rounded(e.Graphics, new(cardBounds.Left + 1.5f * scale, stripY, 3.5f * scale, stripHeight),
                2 * scale, accentStrip, Color.Transparent);
        }
    }
}

internal sealed class FluentInsetBox : Panel
{
    public FluentInsetBox(Padding padding)
    {
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        Padding = padding;
        BackColor = FluentUi.SubtleSurface;
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var scale = DeviceDpi / 96f;
        e.Graphics.Clear(Parent?.BackColor ?? FluentUi.Surface);
        FluentUi.Rounded(e.Graphics, new(.5f, .5f, Width - 1.5f, Height - 1.5f), 8 * scale, BackColor, FluentUi.Line);
    }
}

internal sealed class FluentBadge : Control
{
    private Color pillFill = FluentUi.NeutralSoft;
    private Color pillText = FluentUi.Muted;
    private Color dotColor = Color.Transparent;
    private bool showDot;

    public FluentBadge(string text, float fontSize = 8.5f, FontStyle style = FontStyle.Bold)
    {
        Text = text;
        Font = new Font("Microsoft YaHei UI", fontSize, style);
        DoubleBuffered = true;
        AutoSize = false;
        Margin = Padding.Empty;
        SetStyle(ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        UpdatePreferredSize();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UpdatePreferredSize();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        UpdatePreferredSize();
    }

    public void UpdateState(string text, Color fill, Color fore, bool withDot = false, Color? dot = null)
    {
        var nextDot = withDot ? (dot ?? fore) : Color.Transparent;
        if (Text == text && pillFill == fill && pillText == fore && showDot == withDot && dotColor == nextDot)
            return;
        Text = text;
        pillFill = fill;
        pillText = fore;
        showDot = withDot;
        dotColor = nextDot;
        AccessibleDescription = text;
        UpdatePreferredSize();
        Invalidate();
    }

    private void UpdatePreferredSize()
    {
        var scale = DeviceDpi / 96f;
        var measured = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        var dotSpace = showDot ? (int)Math.Ceiling(12 * scale) : 0;
        var width = measured.Width + dotSpace + (int)Math.Ceiling(18 * scale);
        var height = Math.Max(measured.Height + (int)Math.Ceiling(6 * scale), (int)Math.Ceiling(22 * scale));
        if (Size.Width != width || Size.Height != height)
            Size = new(width, height);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var scale = DeviceDpi / 96f;
        e.Graphics.Clear(Parent?.BackColor ?? FluentUi.Surface);
        var fill = SystemInformation.HighContrast ? SystemColors.Window : pillFill;
        var border = SystemInformation.HighContrast ? SystemColors.WindowText : Color.Transparent;
        var text = SystemInformation.HighContrast ? SystemColors.WindowText : pillText;
        var bounds = new RectangleF(.5f, .5f, Width - 1.5f, Height - 1.5f);
        FluentUi.Rounded(e.Graphics, bounds, bounds.Height / 2f, fill, border);

        if (showDot)
        {
            var dotSize = 6.5f * scale;
            var dotX = 9f * scale;
            var dotY = (Height - dotSize) / 2f;
            using var brush = new SolidBrush(SystemInformation.HighContrast ? SystemColors.WindowText : dotColor);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.FillEllipse(brush, dotX, dotY, dotSize, dotSize);
            var textLeft = (int)Math.Round(20 * scale);
            var rect = new Rectangle(textLeft, 0, Math.Max(0, Width - textLeft - (int)Math.Round(8 * scale)), Height);
            TextRenderer.DrawText(e.Graphics, Text, Font, rect, text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
        else
        {
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
    }
}

internal enum FluentButtonStyle { Outline, Primary, DangerOutline, Subtle, Text }

internal sealed class FluentButton : Button
{
    private bool hovered;
    private bool pressed;
    private FluentButtonStyle appearance;

    public FluentButton(string text, FluentButtonStyle appearance = FluentButtonStyle.Outline)
    {
        Text = text;
        this.appearance = appearance;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        DoubleBuffered = true;
        MinimumSize = new(76, 32);
        Size = new(104, 36);
        Cursor = Cursors.Hand;
        Margin = Padding.Empty;
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
    }

    public void SetAppearance(FluentButtonStyle value)
    {
        if (appearance != value)
        {
            appearance = value;
            Invalidate();
        }
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = pressed = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); pressed = e.Button == MouseButtons.Left; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); pressed = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); pressed = false; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var scale = DeviceDpi / 96f;
        var background = Parent?.BackColor ?? FluentUi.Surface;
        e.Graphics.Clear(background);

        var primary = appearance == FluentButtonStyle.Primary;
        var danger = appearance == FluentButtonStyle.DangerOutline;
        var subtle = appearance == FluentButtonStyle.Subtle;
        var textOnly = appearance == FluentButtonStyle.Text;

        Color border = appearance switch
        {
            FluentButtonStyle.Outline => FluentUi.Line,
            FluentButtonStyle.DangerOutline => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(236, 192, 188),
            _ => Color.Transparent
        };
        Color fill = appearance switch
        {
            FluentButtonStyle.Primary => FluentUi.Accent,
            FluentButtonStyle.Subtle => FluentUi.SubtleSurface,
            FluentButtonStyle.Text => background,
            _ => FluentUi.Surface
        };
        Color text = appearance switch
        {
            FluentButtonStyle.Primary => FluentUi.AccentInk,
            FluentButtonStyle.DangerOutline => FluentUi.Danger,
            FluentButtonStyle.Text => FluentUi.Accent,
            _ => FluentUi.Ink
        };

        if (!Enabled)
        {
            fill = primary && !SystemInformation.HighContrast ? Color.FromArgb(228, 235, 244) :
                textOnly ? background : FluentUi.SubtleSurface;
            border = textOnly || primary ? Color.Transparent : FluentUi.SoftLine;
            text = SystemInformation.HighContrast ? SystemColors.GrayText : FluentUi.SoftMuted;
        }
        else if ((hovered || pressed) && !SystemInformation.HighContrast)
        {
            if (primary)
                fill = pressed ? FluentUi.AccentPressed : FluentUi.AccentHover;
            else if (danger)
            {
                fill = pressed ? Color.FromArgb(248, 224, 221) : FluentUi.DangerSoft;
                border = Color.FromArgb(222, 152, 145);
            }
            else if (textOnly)
                fill = pressed ? Color.FromArgb(223, 236, 250) : FluentUi.AccentSoft;
            else if (subtle)
                fill = pressed ? Color.FromArgb(227, 234, 244) : Color.FromArgb(236, 241, 248);
            else
            {
                fill = pressed ? Color.FromArgb(233, 239, 247) : Color.FromArgb(245, 248, 252);
                border = Color.FromArgb(198, 210, 225);
            }
        }

        FluentUi.Rounded(e.Graphics, new(.5f, .5f, Width - 1.5f, Height - 1.5f), 7 * scale, fill, border);
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        if (Focused && ShowFocusCues && Enabled)
        {
            var ring = SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(140, FluentUi.Accent);
            FluentUi.Rounded(e.Graphics, new(1.5f, 1.5f, Width - 3.5f, Height - 3.5f), 6.5f * scale, Color.Transparent, ring, 1.6f * scale);
        }
    }
}

internal sealed class FluentToggle : CheckBox
{
    private bool hovered;

    public FluentToggle(string name)
    {
        AccessibleName = name;
        AutoSize = false;
        Size = new(48, 30);
        Margin = Padding.Empty;
        Anchor = AnchorStyles.Right;
        Cursor = Cursors.Hand;
        DoubleBuffered = true;
        SetStyle(ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
    }

    protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); Invalidate(); }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? FluentUi.Surface);
        var scale = DeviceDpi / 96f;
        var track = new RectangleF((Width - 44 * scale) / 2f, (Height - 24 * scale) / 2f, 44 * scale, 24 * scale);

        Color fill;
        Color border;
        Color knob;
        if (SystemInformation.HighContrast)
        {
            fill = Checked && Enabled ? SystemColors.Highlight : SystemColors.Window;
            border = SystemColors.WindowText;
            knob = Checked && Enabled ? SystemColors.HighlightText : SystemColors.WindowText;
        }
        else if (!Enabled)
        {
            fill = Checked ? Color.FromArgb(160, 198, 232) : Color.FromArgb(238, 242, 247);
            border = Checked ? Color.Transparent : FluentUi.Line;
            knob = Checked ? Color.White : Color.FromArgb(165, 176, 192);
        }
        else if (Checked)
        {
            fill = hovered ? FluentUi.AccentHover : FluentUi.Accent;
            border = Color.Transparent;
            knob = Color.White;
        }
        else
        {
            fill = hovered ? Color.FromArgb(228, 234, 243) : Color.FromArgb(236, 241, 247);
            border = hovered ? Color.FromArgb(170, 183, 201) : Color.FromArgb(194, 205, 220);
            knob = hovered ? Color.FromArgb(62, 76, 98) : Color.FromArgb(90, 104, 126);
        }

        FluentUi.Rounded(e.Graphics, track, 12 * scale, fill, border);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var diameter = 16 * scale;
        var left = Checked ? track.Right - diameter - 4 * scale : track.Left + 4 * scale;
        var top = track.Top + 4 * scale;
        if (!SystemInformation.HighContrast && Checked)
        {
            using var shadowBrush = new SolidBrush(Color.FromArgb(35, 10, 25, 50));
            e.Graphics.FillEllipse(shadowBrush, left, top + 0.8f * scale, diameter, diameter);
        }
        using var brush = new SolidBrush(knob);
        e.Graphics.FillEllipse(brush, left, top, diameter, diameter);

        if (Focused && ShowFocusCues && Enabled)
        {
            var ring = SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(140, FluentUi.Accent);
            FluentUi.Rounded(e.Graphics, RectangleF.Inflate(track, 2 * scale, 2 * scale), 14 * scale, Color.Transparent, ring, 1.5f * scale);
        }
    }
}
