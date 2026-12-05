// Shared Updater Client (Catalog) - src/Updater/CadenceInput.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.Runtime.InteropServices;

namespace SharedUpdater;

internal sealed class CadenceInput : NumericUpDown
{
    private readonly TextBox? edit;
    private readonly Control? arrows;
    private bool fittingParts;
    private bool pressedUp;

    internal CadenceInput()
    {
        edit = Controls.OfType<TextBox>().FirstOrDefault();
        if (Controls.Count == 2 && edit is not null)
        {
            // Let the stock control continue to handle input, mouse repeat and accessibility.
            arrows = Controls[0] == edit ? Controls[1] : Controls[0];
            arrows.Paint += PaintArrows;
        }
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        FitParts();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        FitParts();
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        FitParts();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        FitParts();
    }

    protected override void OnTextBoxResize(object? source, EventArgs e)
    {
        if (!fittingParts)
            base.OnTextBoxResize(source, e);
    }

    private void FitParts()
    {
        if (!IsHandleCreated || fittingParts || edit is null || arrows is null)
            return;

        int inset = LogicalToDeviceUnits(2);
        int arrowHeight = ClientSize.Height - 2 * inset;
        bool mirrored = RtlTranslateLeftRight(UpDownAlign) == LeftRightAlignment.Left;
        int arrowLeft = mirrored ? inset : ClientSize.Width - inset - arrows.Width;
        if (arrowHeight <= 0 || ClientSize.Width < arrows.Width + 2 * inset)
            return;

        var arrowBounds = new Rectangle(arrowLeft, inset, arrows.Width, arrowHeight);
        var editBounds = edit.Bounds;
        if (mirrored)
        {
            int left = Math.Max(editBounds.Left, arrowBounds.Right);
            editBounds.Width = Math.Max(0, editBounds.Right - left);
            editBounds.X = left;
        }
        else
        {
            editBounds.Width = Math.Clamp(arrowBounds.Left - editBounds.Left, 0, editBounds.Width);
        }
        int textInset = LogicalToDeviceUnits(4);
        int textGap = LogicalToDeviceUnits(3);
        int leftMargin = mirrored ? textGap : textInset;
        int rightMargin = mirrored ? textInset : textGap;
        const uint SetEditMargins = 0xD3;
        const nuint LeftAndRight = 3;

        fittingParts = true;
        SuspendLayout();
        try
        {
            edit.Bounds = editBounds;
            arrows.Bounds = arrowBounds;
            SendMessageW(edit.Handle, SetEditMargins, LeftAndRight, leftMargin | (rightMargin << 16));
        }
        finally
        {
            ResumeLayout(performLayout: false);
            fittingParts = false;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (arrows is not null && !SystemInformation.HighContrast)
        {
            using var background = new SolidBrush(Enabled ? BackColor : SystemColors.Control);
            e.Graphics.FillRectangle(background, e.ClipRectangle);
        }
        base.OnPaint(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && arrows is { Capture: true })
            pressedUp = e.Y - arrows.Top < arrows.Height / 2;
        base.OnMouseDown(e);
    }

    private void PaintArrows(object? sender, PaintEventArgs e)
    {
        if (arrows is null || SystemInformation.HighContrast)
            return;

        var bounds = arrows.ClientRectangle;
        if (bounds.Width < 4 || bounds.Height < 6)
            return;

        int middle = bounds.Height / 2;
        var graphics = e.Graphics;
        var face = Rectangle.Inflate(bounds, -1, -1);
        using var outline = new SolidBrush(Color.FromArgb(195, 199, 204));
        using var background = new SolidBrush(arrows.Enabled ? BackColor : SystemColors.Control);
        graphics.FillRectangle(outline, bounds);
        graphics.FillRectangle(background, face);

        var pointer = arrows.PointToClient(MousePosition);
        if (arrows.Enabled && bounds.Contains(pointer))
        {
            bool up = pointer.Y < middle;
            bool pressed = arrows.Capture && pressedUp == up;
            var hotFace = up ? Rectangle.FromLTRB(face.Left, face.Top, face.Right, middle)
                : Rectangle.FromLTRB(face.Left, middle + 1, face.Right, face.Bottom);
            graphics.FillRectangle(pressed ? SystemBrushes.ControlLight : SystemBrushes.Control, hotFace);
        }
        graphics.FillRectangle(outline, face.Left, middle, face.Width, 1);

        // Whole-pixel rows keep the arrowheads crisp and mirror them around the center.
        int tipWidth = 2 - bounds.Width % 2;
        int glyphHeight = Math.Min(LogicalToDeviceUnits(3), Math.Min(middle - 2, face.Width / 2));
        int tipLeft = (bounds.Width - tipWidth) / 2;
        int tipTop = (middle - glyphHeight + 1) / 2;
        var ink = arrows.Enabled ? SystemBrushes.ControlText : SystemBrushes.GrayText;
        for (int row = 0; row < glyphHeight; row++)
        {
            int x = tipLeft - row;
            int width = tipWidth + 2 * row;
            graphics.FillRectangle(ink, x, tipTop + row, width, 1);
            graphics.FillRectangle(ink, x, bounds.Bottom - 1 - tipTop - row, width, 1);
        }
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SendMessageW(nint window, uint message, nuint wParam, nint lParam);
}
