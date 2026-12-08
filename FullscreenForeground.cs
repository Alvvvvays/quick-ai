using System;
using System.Runtime.InteropServices;
using System.Text;

namespace QuickAI
{
    internal static class FullscreenForeground
    {
        private const uint Visible = 0x10000000, Minimized = 0x20000000, Maximized = 0x01000000;
        private const uint Caption = 0x00C00000;
        private static readonly uint OwnProcess = GetCurrentProcessId();

        internal static bool IsOnMonitor(IntPtr monitor, IntPtr orbHandle, IntPtr panelHandle)
        {
            return IsFullscreenWindow(GetForegroundWindow(), monitor, orbHandle, panelHandle);
        }

        internal static bool IsFullscreenWindow(IntPtr window, IntPtr monitor, IntPtr orbHandle, IntPtr panelHandle)
        {
            if (window == IntPtr.Zero || monitor == IntPtr.Zero || window == orbHandle || window == panelHandle ||
                MonitorFromWindow(window, 0) != monitor) return false;

            uint process;
            if (GetWindowThreadProcessId(window, out process) == 0 || process == OwnProcess) return false;
            var info = new WindowInfo { Size = Marshal.SizeOf(typeof(WindowInfo)) };
            var display = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            if (!GetWindowInfo(window, ref info) || !GetMonitorInfo(monitor, ref display) ||
                (info.Style & (Visible | Minimized)) != Visible) return false;

            PixelRect frame;
            // DWM excludes invisible resize borders. Windows with no compositor frame (some games)
            // still have native window and client rectangles in the per-monitor-aware caller's coordinates.
            if (FrameBounds(window, 9, out frame, Marshal.SizeOf(typeof(PixelRect))) != 0 || frame.Right <= frame.Left || frame.Bottom <= frame.Top)
                frame = info.Window;
            if (!FillsDisplay(display.Monitor, frame, info.Client, info.Style)) return false;

            int cloaked;
            if ((Cloaked(window, 14, out cloaked, sizeof(int)) == 0 && cloaked != 0) ||
                window == GetDesktopWindow() || window == GetShellWindow()) return false;
            var name = new StringBuilder(256);
            if (GetClassName(window, name, name.Capacity) == 0) return false;
            switch (name.ToString())
            {
                case "Progman": case "WorkerW": case "Shell_TrayWnd": case "Shell_SecondaryTrayWnd": return false;
                default: return true;
            }
        }

        internal static bool FillsDisplay(PixelRect screen, PixelRect frame, PixelRect client, uint style)
        {
            // A maximized desktop app can cover rcMonitor with its custom title bar on displays
            // without a taskbar. Standard captioned maximization is still windowed mode.
            if ((style & (Maximized | Caption)) == (Maximized | Caption)) return false;
            // A player can overscan a physical pixel. Leaving even one pixel uncovered can instead
            // be an auto-hidden taskbar's reveal strip. The DWM frame may round a pixel inwards.
            return screen.Left < screen.Right && screen.Top < screen.Bottom &&
                ReachesEdge(screen.Left, client.Left) && ReachesEdge(screen.Top, client.Top) &&
                ReachesEdge(client.Right, screen.Right) && ReachesEdge(client.Bottom, screen.Bottom) &&
                frame.Left <= screen.Left + 1 && frame.Top <= screen.Top + 1 &&
                frame.Right >= screen.Right - 1 && frame.Bottom >= screen.Bottom - 1;
        }

        private static bool ReachesEdge(int outer, int inner) { return outer == inner || (long)outer - inner == 1; }

        [StructLayout(LayoutKind.Sequential)]
        internal struct PixelRect { internal int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo { internal int Size; internal PixelRect Monitor, Work; internal uint Flags; }
        [StructLayout(LayoutKind.Sequential)]
        private struct WindowInfo
        {
            internal int Size;
            internal PixelRect Window, Client;
            internal uint Style, ExtendedStyle, Status, BorderWidth, BorderHeight;
            internal ushort ClassAtom, CreatorVersion;
        }

        [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
        [DllImport("user32.dll")] private static extern bool GetWindowInfo(IntPtr window, ref WindowInfo info);
        [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int GetClassName(IntPtr window, StringBuilder name, int length);
        [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
        private static extern int FrameBounds(IntPtr window, int attribute, out PixelRect value, int size);
        [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
        private static extern int Cloaked(IntPtr window, int attribute, out int value, int size);
    }
}
