// Shared Updater Client (Catalog) - src/Updater/CatalogButton.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace SharedUpdater;

internal sealed class CatalogButton : Button
{
    internal enum Symbol { None, Web, Download, Cancel, Bolt, Revert, Close, Help }
    internal enum Accent { Neutral, Install, Cancel, Help }

    private const TextFormatFlags LabelFormat = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
    private const int IconWidth = 16;
    private const int HorizontalPadding = 13;
    private const int IconGap = 6;
    private readonly string initialText;
    private readonly bool bold;
    private Font? boldFont;
    private Font LabelFont => boldFont ?? Font;
    private Symbol symbol;
    private Accent accent;
    private bool spaceDown;
    private Bitmap? icon;

    internal CatalogButton(string text, Symbol symbol = Symbol.None, Accent accent = Accent.Neutral, bool bold = false)
    {
        initialText = text;
        this.symbol = symbol;
        this.accent = accent;
        this.bold = bold;
        UpdateLabelFont();
        FlatStyle = SystemInformation.HighContrast ? FlatStyle.Standard : FlatStyle.Flat;
        Text = text;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Margin = new Padding(3);
        TextImageRelation = TextImageRelation.ImageBeforeText;
    }

    internal void SetAction(string text, Symbol glyph, Accent color = Accent.Neutral)
    {
        if (Text == text && symbol == glyph && accent == color)
            return;
        accent = color;
        if (symbol != glyph)
        {
            symbol = glyph;
            RefreshImage();
        }
        Text = text;
        Invalidate();
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        var label = TextRenderer.MeasureText(Text, LabelFont, Size.Empty, LabelFormat);
        // Keep the action in the same place when Download becomes Cancel.
        if (symbol == Symbol.Cancel)
            label.Width = Math.Max(label.Width, TextRenderer.MeasureText(initialText, LabelFont, Size.Empty, LabelFormat).Width);
        int height = Math.Max(Math.Max(label.Height, LogicalToDeviceUnits(18)) + LogicalToDeviceUnits(12),
            LogicalToDeviceUnits(30));
        int width = label.Width + 2 * LogicalToDeviceUnits(HorizontalPadding);
        if (symbol != Symbol.None)
            width += LogicalToDeviceUnits(IconWidth) + LogicalToDeviceUnits(IconGap);
        if (symbol == Symbol.Help)
            width = height;
        return new Size(width, height);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (SystemInformation.HighContrast)
        {
            base.OnPaint(e);
            return;
        }

        bool hot = Enabled && ClientRectangle.Contains(PointToClient(MousePosition));
        bool pressed = Enabled && (spaceDown || (hot && Capture && (MouseButtons & MouseButtons.Left) != 0));
        var (ink, wash, edge) = (Enabled ? accent : Accent.Neutral) switch
        {
            Accent.Install => (Color.FromArgb(50, 125, 90), 42, 135),
            Accent.Cancel => (Color.FromArgb(181, 43, 49), 62, 160),
            Accent.Help => (Color.FromArgb(0, 102, 184), 6, 150),
            _ => (Color.FromArgb(85, 90, 95), Enabled ? 8 : 14, Enabled ? 67 : 34)
        };
        var face = Tint(ink, wash + (pressed ? 37 : hot ? 18 : 0));
        var border = Tint(ink, edge + (hot ? 36 : 0));
        DrawFace(e.Graphics, face, border);

        int inset = LogicalToDeviceUnits(HorizontalPadding);
        int labelLeft = inset;
        if (icon is not null)
        {
            int x = symbol == Symbol.Help ? (Width - icon.Width) / 2 : labelLeft;
            int y = (Height - icon.Height) / 2;
            if (Enabled)
                e.Graphics.DrawImageUnscaled(icon, x, y);
            else
                ControlPaint.DrawImageDisabled(e.Graphics, icon, x, y, face);
            labelLeft = x + icon.Width + LogicalToDeviceUnits(IconGap);
        }
        var labelBounds = Rectangle.FromLTRB(labelLeft, 0, Math.Max(labelLeft, Width - inset), Height);
        var flags = LabelFormat | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter;
        if (!ShowKeyboardCues)
            flags |= TextFormatFlags.HidePrefix;
        TextRenderer.DrawText(e.Graphics, Text, LabelFont, labelBounds,
            Enabled ? SystemColors.ControlText : SystemColors.GrayText, flags);
        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -LogicalToDeviceUnits(3), -LogicalToDeviceUnits(3)));
    }

    private void DrawFace(Graphics graphics, Color face, Color border)
    {
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.PixelOffsetMode = PixelOffsetMode.Half;
        using var fill = new SolidBrush(face);
        float scale = DeviceDpi / 96f;
        if (symbol == Symbol.Help)
        {
            using var outline = new Pen(border);
            using var path = new GraphicsPath();
            float helpRadius = 4f * scale;
            path.AddRoundedRectangle(new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f),
                new SizeF(helpRadius, helpRadius));
            graphics.FillPath(fill, path);
            graphics.DrawPath(outline, path);
            return;
        }

        // Match the companions' visible corner curve and keep the outline one physical pixel wide.
        const float borderWidth = 1f;
        float radius = 4f * scale;
        float innerRadius = radius - borderWidth;
        var outer = new RectangleF(0, 0, Width, Height);
        var inner = RectangleF.Inflate(outer, -borderWidth, -borderWidth);
        // The antialiased edge must blend into the panel even when the button paints into a fresh buffer.
        using var background = new SolidBrush(Parent?.BackColor ?? BackColor);
        using var outlineFill = new SolidBrush(border);
        graphics.FillRectangle(background, outer);
        graphics.FillRoundedRectangle(outlineFill, outer, new SizeF(radius, radius));
        graphics.FillRoundedRectangle(fill, inner, new SizeF(innerRadius, innerRadius));
    }

    private static Color Tint(Color color, int strength)
    {
        int Mix(int channel) => (channel * strength + 255 * (255 - strength) + 127) / 255;
        return Color.FromArgb(Mix(color.R), Mix(color.G), Mix(color.B));
    }

    protected override void OnFontChanged(EventArgs e)
    {
        UpdateLabelFont();
        base.OnFontChanged(e);
    }

    private void UpdateLabelFont()
    {
        if (bold)
        {
            boldFont?.Dispose();
            boldFont = new Font(Font, FontStyle.Bold);
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Space)
            spaceDown = true;
        base.OnKeyDown(e);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Space)
            spaceDown = false;
        base.OnKeyUp(e);
    }

    protected override void OnLostFocus(EventArgs e)
    {
        spaceDown = false;
        base.OnLostFocus(e);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        RefreshImage();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        RefreshImage();
    }

    protected override void OnSystemColorsChanged(EventArgs e)
    {
        base.OnSystemColorsChanged(e);
        FlatStyle = SystemInformation.HighContrast ? FlatStyle.Standard : FlatStyle.Flat;
        RefreshImage();
    }

    private void RefreshImage()
    {
        if (symbol == Symbol.None || !IsHandleCreated)
            return;
        int width = LogicalToDeviceUnits(IconWidth);
        int symbolHeight = symbol == Symbol.Bolt ? 18 : IconWidth;
        int height = LogicalToDeviceUnits(symbolHeight);
        Bitmap replacement;
        if (symbol == Symbol.Help && !SystemInformation.HighContrast)
        {
            replacement = LoadHelpIcon(width);
        }
        else
        {
            replacement = new Bitmap(width, height);
            using var graphics = Graphics.FromImage(replacement);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.ScaleTransform(width / (float)IconWidth, height / (float)symbolHeight);
            var color = SystemInformation.HighContrast ? SystemColors.ControlText :
                symbol == Symbol.Close ? Color.FromArgb(181, 43, 49) : Color.FromArgb(68, 83, 94);
            using var pen = new Pen(color, symbol == Symbol.Close ? 2.25f : 1.25f)
            {
                StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round
            };
            DrawSymbol(graphics, pen);
        }
        Image = replacement;
        icon?.Dispose();
        icon = replacement;
    }

    private void DrawSymbol(Graphics graphics, Pen pen)
    {
        switch (symbol)
        {
            case Symbol.Web:
                graphics.DrawLines(pen, [new Point(11, 8), new Point(11, 13), new Point(3, 13), new Point(3, 5), new Point(8, 5)]);
                graphics.DrawLines(pen, [new Point(9, 2), new Point(14, 2), new Point(14, 7)]);
                graphics.DrawLine(pen, 8, 8, 14, 2);
                break;
            case Symbol.Download:
                graphics.DrawLine(pen, 8, 2, 8, 10);
                graphics.DrawLines(pen, [new Point(5, 7), new Point(8, 10), new Point(11, 7)]);
                graphics.DrawLines(pen, [new Point(2, 10), new Point(2, 13), new Point(14, 13), new Point(14, 10)]);
                break;
            case Symbol.Cancel:
                graphics.DrawLine(pen, 4, 4, 12, 12);
                graphics.DrawLine(pen, 12, 4, 4, 12);
                break;
            case Symbol.Close:
                graphics.DrawLine(pen, 2.5f, 2.5f, 13.5f, 13.5f);
                graphics.DrawLine(pen, 13.5f, 2.5f, 2.5f, 13.5f);
                break;
            case Symbol.Bolt:
                // Match the Icon Browser's Append bolt.
                PointF[] bolt = [new(9.4f, 1.4f), new(2.7f, 10), new(7.1f, 10), new(6.1f, 16.6f), new(13.3f, 7.4f), new(8.8f, 7.4f)];
                using (var fill = new SolidBrush(SystemInformation.HighContrast ? SystemColors.ControlText : Color.FromArgb(255, 197, 69)))
                    graphics.FillPolygon(fill, bolt);
                using (var outline = new Pen(SystemInformation.HighContrast ? SystemColors.ControlText : Color.FromArgb(133, 60, 13), 1.6f)
                       { LineJoin = LineJoin.MiterClipped, MiterLimit = 2 })
                    graphics.DrawPolygon(outline, bolt);
                break;
            case Symbol.Revert:
                graphics.DrawArc(pen, 3, 3, 10, 10, 200, 280);
                graphics.DrawLines(pen, [new Point(3, 2), new Point(3, 6), new Point(7, 6)]);
                break;
            case Symbol.Help:
                graphics.DrawEllipse(pen, 1.5f, 1.5f, 13, 13);
                graphics.DrawArc(pen, 6, 4.5f, 4, 4, 180, 250);
                graphics.DrawLine(pen, 8, 8.5f, 8, 9.5f);
                graphics.DrawLine(pen, 8, 11.5f, 8.1f, 11.5f);
                break;
        }
    }

    private static Bitmap LoadHelpIcon(int size)
    {
        // SIID_HELP, the same Windows stock icon used by the Launcher companions.
        const uint Help = 23, Icon = 0x100, SmallIcon = 1, ImageIcon = 1;
        var info = new StockIconInfo { Size = Marshal.SizeOf<StockIconInfo>() };
        if (SHGetStockIconInfo(Help, Icon | SmallIcon, ref info) < 0 || info.Icon == 0)
        {
            using var fallback = new Icon(SystemIcons.Question, size, size);
            return fallback.ToBitmap();
        }
        // Use the same small stock artwork and native scaling as Icon Browser.
        nint scaled = CopyImage(info.Icon, ImageIcon, size, size, 0);
        try
        {
            using var help = System.Drawing.Icon.FromHandle(scaled != 0 ? scaled : info.Icon);
            return help.ToBitmap();
        }
        finally
        {
            if (scaled != 0 && scaled != info.Icon)
                DestroyIcon(scaled);
            DestroyIcon(info.Icon);
        }
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            icon?.Dispose();
            boldFont?.Dispose();
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StockIconInfo
    {
        public int Size;
        public nint Icon;
        public int SystemImageIndex;
        public int IconIndex;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Path;
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetStockIconInfo(uint id, uint flags, ref StockIconInfo info);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint CopyImage(nint handle, uint type, int width, int height, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint icon);
}
