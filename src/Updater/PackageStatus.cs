// Shared Updater Client (Catalog) - src/Updater/PackageStatus.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.Drawing.Drawing2D;

namespace SharedUpdater;

internal enum PackageStatusKind { Information, Success, Error }

internal sealed record PackageStatus(string Text, PackageStatusKind Kind = PackageStatusKind.Information);

internal sealed class PackageStatusLabel : Label
{
    private PackageStatusKind kind;

    internal void Set(string message, PackageStatusKind severity = PackageStatusKind.Information)
    {
        kind = severity;
        FitMarker();
        Text = message;
        Invalidate();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        FitMarker();
    }

    private void FitMarker() => Padding = kind == PackageStatusKind.Information
        ? Padding.Empty : new Padding(18 * DeviceDpi / 96, 0, 0, 0);

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (kind == PackageStatusKind.Information)
            return;

        float scale = DeviceDpi / 96f;
        var graphics = e.Graphics;
        var state = graphics.Save();
        try
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.TranslateTransform(0, (Math.Min(Font.Height, Height) - 16 * scale) / 2);
            graphics.ScaleTransform(scale, scale);
            if (kind == PackageStatusKind.Error)
            {
                using var brush = new SolidBrush(SystemInformation.HighContrast ? ForeColor : Color.Firebrick);
                graphics.FillEllipse(brush, 3, 3, 10, 10);
            }
            else
            {
                using var pen = new Pen(SystemInformation.HighContrast ? ForeColor : Color.ForestGreen, 1.7f)
                {
                    StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round
                };
                graphics.DrawLines(pen, [new Point(3, 8), new Point(7, 12), new Point(13, 4)]);
            }
        }
        finally { graphics.Restore(state); }
    }
}
