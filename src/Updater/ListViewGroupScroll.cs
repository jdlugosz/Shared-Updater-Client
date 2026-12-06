// Shared Updater Client (Catalog) - src/Updater/ListViewGroupScroll.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SharedUpdater;

internal static class ListViewGroupScroll
{
    private const uint WmVScroll = 0x0115;
    private const int SbVertical = 1;
    private const int SbPageDown = 3;
    private const uint ScrollRangePageAndPosition = 0x7;
    private const uint LvmScroll = 0x1000 + 20;
    private const uint LvmGetHeader = 0x1000 + 31;
    private const uint LvmGetItemW = 0x1000 + 75;
    private const uint LvmGetGroupRect = 0x1000 + 98;
    private const uint LvItemGroupId = 0x0100;
    private const int LvGroupHeader = 1;

    internal static void AlignHeader(ListView list, ListViewGroup group)
    {
        if (!list.IsHandleCreated || group.Items.Count == 0)
            return;

        var handle = list.Handle;
        var first = group.Items[0];
        // The native list can contain an extra default group. Read the row's group ID.
        var item = new NativeItem { Mask = LvItemGroupId, Item = first.Index };
        var groupHeader = new NativeRect { Top = LvGroupHeader };
        var columnHeader = SendMessageW(handle, LvmGetHeader, 0, 0);
        var scroll = new ScrollInfo { Size = (uint)Marshal.SizeOf<ScrollInfo>(), Mask = ScrollRangePageAndPosition };
        if (SendMessageW(handle, LvmGetItemW, 0, ref item) == 0 ||
            SendMessageW(handle, LvmGetGroupRect, item.GroupId, ref groupHeader) == 0 ||
            !GetClientRect(columnHeader, out var columns) ||
            !GetScrollInfo(handle, SbVertical, ref scroll))
            return;

        int lastPosition = scroll.Maximum - Math.Max(0, (int)scroll.Page - 1);
        int offset = groupHeader.Top - columns.Bottom;
        if (scroll.Position + offset >= lastPosition)
        {
            SendMessageW(handle, LvmScroll, 0, lastPosition - scroll.Position);
            if (GetScrollInfo(handle, SbVertical, ref scroll) && scroll.Position < lastPosition)
                SendMessageW(handle, WmVScroll, SbPageDown, 0);
            return;
        }

        // Details view scrolls in whole rows. Round down so the heading stays visible.
        int rowHeight = first.Bounds.Height;
        if (rowHeight > 0)
        {
            int rows = (int)Math.Floor((double)offset / rowHeight);
            SendMessageW(handle, LvmScroll, 0, rows * rowHeight);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeItem
    {
        public uint Mask;
        public int Item;
        public int SubItem;
        public uint State;
        public uint StateMask;
        public nint Text;
        public int TextLength;
        public int Image;
        public nint Parameter;
        public int Indent;
        public int GroupId;
        public uint ColumnCount;
        public nint Columns;
        public nint ColumnFormats;
        public int Group;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ScrollInfo
    {
        public uint Size;
        public uint Mask;
        public int Minimum;
        public int Maximum;
        public uint Page;
        public int Position;
        public int TrackPosition;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SendMessageW(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SendMessageW(nint window, uint message, nint wParam, ref NativeItem item);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SendMessageW(nint window, uint message, nint wParam, ref NativeRect rectangle);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint window, out NativeRect rectangle);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetScrollInfo(nint window, int bar, ref ScrollInfo scroll);
}
