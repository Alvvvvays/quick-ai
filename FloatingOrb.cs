using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace QuickAI
{
    internal sealed class FloatingOrb : Window
    {
        internal enum AnswerState { Idle, Generating, Ready, Interrupted }
        private readonly Ellipse badge;
        private const int ExStyle = -20, ToolWindow = 0x80, AppWindow = 0x40000, NoActivate = 0x08000000;
        private const uint KeepZAndFocus = 0x0004 | 0x0010 | 0x0200;
        private const int NearestMonitor = 2;
        private readonly Action restore;
        private readonly DispatcherTimer dragTimer;
        private readonly DispatcherTimer fullscreenTimer;
        private HwndSource source;
        private IntPtr handle, anchorHandle, orbMonitor;
        private int diameter = 48;
        private PixelPoint? savedCenter;
        private PixelPoint pressedAt;
        private double gripX, gripY, thresholdX, thresholdY;
        private bool holding, dragging, layoutQueued, presenting, hideForFullscreen;

        internal FloatingOrb(Action restore)
        {
            if (restore == null) throw new ArgumentNullException("restore");
            this.restore = restore;
            Title = "Quick AI 悬浮球";
            AutomationProperties.SetName(this, Title);
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowActivated = false;
            ShowInTaskbar = false;
            Topmost = true;
            Focusable = false;
            Cursor = Cursors.Hand;
            Width = Height = diameter;
            var face = (Viewbox)CreateFace();
            badge = new Ellipse { Width = 12, Height = 12, Stroke = Brushes.White, StrokeThickness = 2,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0,3,3,0), IsHitTestVisible = false };
            ((Grid)face.Child).Children.Add(badge);
            Content = face;
            SetAnswerState(AnswerState.Idle);
            dragTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(24) };
            dragTimer.Tick += TrackDrag;
            fullscreenTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) {
                Interval = TimeSpan.FromMilliseconds(300)
            };
            fullscreenTimer.Tick += CheckFullscreen;
            IsVisibleChanged += delegate { if (!IsVisible) EndGesture(); };
        }

        // A static marker signals background progress without stealing focus or running an animation.
        internal void SetAnswerState(AnswerState state)
        {
            badge.Visibility = state == AnswerState.Idle ? Visibility.Collapsed : Visibility.Visible;
            string hint = "单击打开 Quick AI，拖动调整位置";
            if (state == AnswerState.Generating) { badge.Fill = Brushes.Goldenrod; hint = "正在回答，单击查看进度"; }
            if (state == AnswerState.Ready) { badge.Fill = Brushes.MediumSpringGreen; hint = "回答已完成，单击查看"; }
            if (state == AnswerState.Interrupted) { badge.Fill = Brushes.Coral; hint = "回答未完成，单击查看"; }
            ((FrameworkElement)Content).ToolTip = hint;
            AutomationProperties.SetHelpText(this, hint);
        }

        internal static FrameworkElement CreateFace()
        {
            var art = new Grid { Width = 48, Height = 48 };
            art.Children.Add(new Ellipse {
                Margin = new Thickness(0.6), Fill = new SolidColorBrush(Color.FromRgb(32,84,66)),
                Stroke = new SolidColorBrush(Color.FromRgb(205,220,203)), StrokeThickness = 1.15
            });
            art.Children.Add(new Path {
                Data = Geometry.Parse("M3,3 L14,3 Q16,3 16,5 L16,12 Q16,14 14,14 L8,14 L4,17 L4,14 L3,14 Q1,14 1,12 L1,5 Q1,3 3,3 Z M5,7 L12,7 M5,10 L10,10"),
                Width = 23, Height = 23, Stretch = Stretch.Uniform, StrokeThickness = 1.8,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Stroke = new SolidColorBrush(Color.FromRgb(250,249,246)), StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
            });
            return new Viewbox { Child = art, Stretch = Stretch.Uniform };
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            handle = new WindowInteropHelper(this).Handle;
            source = HwndSource.FromHwnd(handle);
            int style = GetWindowLong(handle, ExStyle);
            SetWindowLong(handle, ExStyle, (style | ToolWindow | NoActivate) & ~AppWindow);
            source.AddHook(WindowProc);
        }

        internal void ShowOrb(Window anchor, int diameter, int opacityPercent, bool hideInFullscreen)
        {
            Dispatcher.VerifyAccess();
            this.diameter = Math.Max(28, Math.Min(96, diameter));
            Width = Height = this.diameter;
            Opacity = Math.Max(10, Math.Min(100, opacityPercent)) / 100.0;
            anchorHandle = anchor == null ? IntPtr.Zero : new WindowInteropHelper(anchor).Handle;
            new WindowInteropHelper(this).EnsureHandle();
            presenting = true;
            hideForFullscreen = hideInFullscreen;
            PositionOrb();
            UpdateOrbVisibility();
            if (hideForFullscreen) fullscreenTimer.Start();
            else fullscreenTimer.Stop();
        }

        internal void StopPresentation()
        {
            presenting = false;
            fullscreenTimer.Stop();
            if (IsVisible) Hide();
        }

        private void CheckFullscreen(object sender, EventArgs args)
        {
            if (!holding) UpdateOrbVisibility();
        }

        private void UpdateOrbVisibility()
        {
            if (!presenting) return;
            if (hideForFullscreen && FullscreenForeground.IsOnMonitor(orbMonitor, handle, anchorHandle))
            {
                if (IsVisible) Hide();
            }
            else if (!IsVisible)
            {
                Show();
                PositionOrb();
            }
        }

        private void PositionOrb()
        {
            IntPtr monitor = savedCenter.HasValue ? MonitorFromPoint(savedCenter.Value, NearestMonitor)
                : MonitorFromWindow(anchorHandle, NearestMonitor);
            orbMonitor = monitor;
            MonitorInfo info;
            if (!TryMonitor(monitor, out info)) return;
            double scale = MonitorScale(monitor);
            int size = Math.Max(1, (int)Math.Round(diameter * scale));
            int x = savedCenter.HasValue ? savedCenter.Value.X - size / 2 :
                info.Work.Right - size - (int)Math.Round(14 * scale);
            int y = savedCenter.HasValue ? savedCenter.Value.Y - size / 2 :
                info.Work.Top + (info.Work.Bottom - info.Work.Top - size) / 2;
            Place(info.Work, x, y, size, savedCenter.HasValue);
        }

        // Work areas and pointer positions come from Win32 in the same coordinate space,
        // including monitors with a negative origin or different DPI.
        private void Place(PixelRect work, int x, int y, int size, bool remember)
        {
            x = Math.Max(work.Left, Math.Min(x, work.Right - size));
            y = Math.Max(work.Top, Math.Min(y, work.Bottom - size));
            if (SetWindowPos(handle, IntPtr.Zero, x, y, size, size, KeepZAndFocus) && remember)
                savedCenter = new PixelPoint(x + size / 2, y + size / 2);
        }

        private void QueueLayout()
        {
            if (layoutQueued || !presenting || Dispatcher.HasShutdownStarted) return;
            layoutQueued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate {
                layoutQueued = false;
                if (handle == IntPtr.Zero || !presenting || holding) return;
                PositionOrb();
                UpdateOrbVisibility();
            }));
        }

        private IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            switch (msg)
            {
                case 0x0021: // WM_MOUSEACTIVATE
                    handled = true;
                    return new IntPtr(3); // MA_NOACTIVATE, deliver the click
                case 0x0201: // WM_LBUTTONDOWN
                    handled = true;
                    StartGesture(ScreenPoint(lParam));
                    break;
                case 0x0200: // WM_MOUSEMOVE
                    if (holding) { handled = true; MoveGesture(ScreenPoint(lParam)); }
                    break;
                case 0x0202: // WM_LBUTTONUP
                    if (holding) { handled = true; FinishGesture(ScreenPoint(lParam)); }
                    break;
                case 0x0215: // WM_CAPTURECHANGED
                case 0x001F: // WM_CANCELMODE
                    EndGesture();
                    break;
                case 0x007E: // WM_DISPLAYCHANGE
                case 0x001A: // WM_SETTINGCHANGE (including taskbar/work area)
                case 0x02E0: // WM_DPICHANGED
                    QueueLayout();
                    break;
            }
            return IntPtr.Zero;
        }

        private PixelPoint ScreenPoint(IntPtr lParam)
        {
            int coords = unchecked((int)lParam.ToInt64());
            var p = new PixelPoint(unchecked((short)coords), unchecked((short)(coords >> 16)));
            ClientToScreen(handle, ref p);
            return p;
        }

        private static bool InCircle(PixelPoint point, PixelRect rect)
        {
            double rx = (rect.Right - rect.Left) * 0.5, ry = (rect.Bottom - rect.Top) * 0.5;
            if (rx <= 0 || ry <= 0) return false;
            double dx = (point.X - rect.Left - rx) / rx, dy = (point.Y - rect.Top - ry) / ry;
            return dx * dx + dy * dy <= 1;
        }

        private void StartGesture(PixelPoint p)
        {
            PixelRect rect;
            if (holding || !GetWindowRect(handle, out rect) || !InCircle(p, rect)) return;
            pressedAt = p;
            gripX = (double)(p.X - rect.Left) / (rect.Right - rect.Left);
            gripY = (double)(p.Y - rect.Top) / (rect.Bottom - rect.Top);
            double scale = MonitorScale(MonitorFromPoint(p, NearestMonitor));
            thresholdX = Math.Max(2, SystemParameters.MinimumHorizontalDragDistance * scale);
            thresholdY = Math.Max(2, SystemParameters.MinimumVerticalDragDistance * scale);
            holding = true;
            dragging = false;
            SetCapture(handle);
            // Windows restricts capture by an inactive window. During a physical press,
            // follow its cursor beyond the orb without installing any global input hook.
            if (PhysicalButtonDown()) dragTimer.Start();
        }

        private void MoveGesture(PixelPoint p)
        {
            if (!dragging)
            {
                if (Math.Abs(p.X - pressedAt.X) < thresholdX && Math.Abs(p.Y - pressedAt.Y) < thresholdY) return;
                dragging = true;
                Cursor = Cursors.SizeAll;
            }
            IntPtr monitor = MonitorFromPoint(p, NearestMonitor);
            MonitorInfo info;
            if (!TryMonitor(monitor, out info)) return;
            orbMonitor = monitor;
            int size = Math.Max(1, (int)Math.Round(diameter * MonitorScale(monitor)));
            Place(info.Work, p.X - (int)Math.Round(gripX * size), p.Y - (int)Math.Round(gripY * size), size, true);
        }

        private void FinishGesture(PixelPoint p)
        {
            MoveGesture(p);
            PixelRect rect;
            bool click = !dragging && GetWindowRect(handle, out rect) && InCircle(p, rect);
            EndGesture();
            if (click) restore();
        }

        private void TrackDrag(object sender, EventArgs e)
        {
            PixelPoint p;
            if (!holding || !GetCursorPos(out p)) { EndGesture(); return; }
            if (PhysicalButtonDown()) MoveGesture(p);
            else FinishGesture(p);
        }

        private static bool PhysicalButtonDown()
        {
            // GetAsyncKeyState uses physical button identities, even for a left-handed mouse.
            int primary = GetSystemMetrics(23) == 0 ? 1 : 2;
            return (GetAsyncKeyState(primary) & 0x8000) != 0;
        }

        private void EndGesture()
        {
            if (!holding) return;
            holding = false;
            dragging = false;
            dragTimer.Stop();
            Cursor = Cursors.Hand;
            if (handle != IntPtr.Zero && GetCapture() == handle) ReleaseCapture();
        }

        protected override void OnClosed(EventArgs e)
        {
            EndGesture();
            dragTimer.Stop();
            dragTimer.Tick -= TrackDrag;
            presenting = false;
            fullscreenTimer.Stop();
            fullscreenTimer.Tick -= CheckFullscreen;
            if (source != null && !source.IsDisposed) source.RemoveHook(WindowProc);
            handle = IntPtr.Zero;
            base.OnClosed(e);
        }

        private static bool TryMonitor(IntPtr monitor, out MonitorInfo info)
        {
            info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            return monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info);
        }

        private double MonitorScale(IntPtr monitor)
        {
            try
            {
                uint x, y;
                if (monitor != IntPtr.Zero && GetDpiForMonitor(monitor, 0, out x, out y) == 0 && x > 0)
                    return x / 96.0;
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            return source != null && source.CompositionTarget != null ? source.CompositionTarget.TransformToDevice.M11 : 1;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PixelPoint
        {
            internal int X, Y;
            internal PixelPoint(int x, int y) { X = x; Y = y; }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PixelRect { internal int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo { internal int Size; internal PixelRect Monitor, Work; internal uint Flags; }

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(PixelPoint point, uint flags);
        [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref PixelPoint point);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out PixelRect rect);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out PixelPoint point);
        [DllImport("user32.dll")] private static extern IntPtr SetCapture(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr GetCapture();
        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    }
}
