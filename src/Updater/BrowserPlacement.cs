using System.Runtime.InteropServices;

namespace SharedUpdater;

internal readonly record struct BrowserAnchor(nint Window, uint ProcessId);

internal static class BrowserPlacement
{
    internal static void Attach(Form browser, BrowserAnchor anchor)
    {
        if (!TryReadAnchor(anchor, out var owner))
            return;

        var initialArea = Screen.FromRectangle(owner).WorkingArea;
        browser.StartPosition = FormStartPosition.Manual;
        browser.Location = initialArea.Location;
        browser.MinimumSize = new Size(360, 220);
        browser.Load += (_, _) =>
        {
            if (TryReadAnchor(anchor, out var currentOwner))
            {
                Place(browser, currentOwner);
            }
            else
            {
                FitMinimumToArea(browser, initialArea);
                var size = FitSize(browser.Size, initialArea.Size);
                browser.Bounds = new Rectangle(initialArea.Left + (initialArea.Width - size.Width) / 2,
                    initialArea.Top + (initialArea.Height - size.Height) / 2, size.Width, size.Height);
            }
        };
        browser.Shown += (_, _) =>
        {
            if (TryReadAnchor(anchor, out _))
                browser.Activate();
        };
    }

    private static void Place(Form browser, Rectangle owner)
    {
        var ownerScreen = Screen.FromRectangle(owner);
        var ownerArea = ownerScreen.WorkingArea;
        browser.Location = ownerArea.Location;
        if (TryPlaceBeside(browser, owner, ownerArea))
            return;

        foreach (var screen in Screen.AllScreens.Where(screen => screen.DeviceName != ownerScreen.DeviceName)
                     .OrderBy(screen => ScreenDistance(owner, screen.WorkingArea)))
        {
            var area = screen.WorkingArea;
            browser.Location = area.Location;
            if (TryPlaceBeside(browser, owner, area))
                return;
        }

        browser.Location = ownerArea.Location;
        FitMinimumToArea(browser, ownerArea);
        browser.Bounds = LeastOverlap(owner, ownerArea, browser.MinimumSize);
    }

    private static bool TryPlaceBeside(Form browser, Rectangle owner, Rectangle area)
    {
        // At Load, the form has scaled on its current monitor.
        var gap = Math.Max(1, browser.DeviceDpi / 12);
        if (AdjacentBounds(owner, area, browser.Size, browser.MinimumSize, gap) is not Rectangle bounds)
            return false;

        browser.Bounds = bounds;
        return true;
    }

    internal static Rectangle? AdjacentBounds(Rectangle owner, Rectangle area, Size preferred, Size minimum, int gap)
    {
        var leftEdge = Math.Clamp(owner.Left - gap, area.Left, area.Right);
        var rightEdge = Math.Clamp(owner.Right + gap, area.Left, area.Right);
        var leftWidth = Math.Min(preferred.Width, leftEdge - area.Left);
        var rightWidth = Math.Min(preferred.Width, area.Right - rightEdge);
        if (area.Height >= minimum.Height && Math.Max(leftWidth, rightWidth) >= minimum.Width)
        {
            var height = Math.Min(preferred.Height, area.Height);
            var y = Math.Clamp(owner.Top, area.Top, area.Bottom - height);
            return rightWidth >= leftWidth
                ? new Rectangle(rightEdge, y, rightWidth, height)
                : new Rectangle(leftEdge - leftWidth, y, leftWidth, height);
        }

        var topEdge = Math.Clamp(owner.Top - gap, area.Top, area.Bottom);
        var bottomEdge = Math.Clamp(owner.Bottom + gap, area.Top, area.Bottom);
        var topHeight = Math.Min(preferred.Height, topEdge - area.Top);
        var bottomHeight = Math.Min(preferred.Height, area.Bottom - bottomEdge);
        if (area.Width < minimum.Width || Math.Max(topHeight, bottomHeight) < minimum.Height)
            return null;

        var width = Math.Min(preferred.Width, area.Width);
        var x = Math.Clamp(owner.Left, area.Left, area.Right - width);
        return bottomHeight >= topHeight
            ? new Rectangle(x, bottomEdge, width, bottomHeight)
            : new Rectangle(x, topEdge - topHeight, width, topHeight);
    }

    private static Rectangle LeastOverlap(Rectangle owner, Rectangle area, Size size)
    {
        var x = Math.Clamp(owner.Left, area.Left, area.Right - size.Width);
        var y = Math.Clamp(owner.Top, area.Top, area.Bottom - size.Height);
        Rectangle[] edges =
        [
            new(area.Right - size.Width, y, size.Width, size.Height),
            new(area.Left, y, size.Width, size.Height),
            new(x, area.Bottom - size.Height, size.Width, size.Height),
            new(x, area.Top, size.Width, size.Height)
        ];
        return edges.MinBy(edge =>
        {
            var overlap = Rectangle.Intersect(owner, edge);
            return (long)overlap.Width * overlap.Height;
        });
    }

    private static void FitMinimumToArea(Form browser, Rectangle area)
    {
        var minimum = FitSize(browser.MinimumSize, area.Size);
        if (minimum != browser.MinimumSize)
            browser.MinimumSize = minimum;
    }

    private static Size FitSize(Size size, Size limit) =>
        new(Math.Min(size.Width, limit.Width), Math.Min(size.Height, limit.Height));

    private static long ScreenDistance(Rectangle owner, Rectangle area)
    {
        var x = Math.Max(0, Math.Max(area.Left - owner.Right, owner.Left - area.Right));
        var y = Math.Max(0, Math.Max(area.Top - owner.Bottom, owner.Top - area.Bottom));
        return (long)x * x + (long)y * y;
    }

    internal static bool TryReadAnchor(BrowserAnchor anchor, out Rectangle bounds)
    {
        bounds = Rectangle.Empty;
        if (anchor.ProcessId == 0 || GetWindowThreadProcessId(anchor.Window, out var pid) == 0 ||
            pid != anchor.ProcessId || !IsWindowVisible(anchor.Window) || IsIconic(anchor.Window) ||
            !GetWindowRect(anchor.Window, out var rect) || rect.Right <= rect.Left || rect.Bottom <= rect.Top)
            return false;

        bounds = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out WindowRect rect);
}
