using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace QuickAI
{
    internal sealed class DesktopShell : IDisposable
    {
        private const int FirstHotkeyId = 0x5141;
        private const int SecondHotkeyId = 0x5142;
        private const int WmHotkey = 0x0312;
        private const uint NoRepeat = 0x4000;

        private readonly Window window;
        private readonly Action onShow;
        private readonly Action onToggle;
        private readonly Action onNew;
        private readonly Action onSettings;
        private readonly Action onExit;
        private HwndSource source;
        private IntPtr hwnd;
        private Icon icon;
        private Forms.ContextMenuStrip menu;
        private Forms.NotifyIcon tray;
        private Hotkey activeShortcut;
        private int activeId;
        private bool disposed;

        internal DesktopShell(Window window, Action onShow, Action onToggle, Action onNew,
            Action onSettings, Action onExit)
        {
            this.window = window;
            this.onShow = onShow;
            this.onToggle = onToggle;
            this.onNew = onNew;
            this.onSettings = onSettings;
            this.onExit = onExit;
        }

        internal bool Attach() { return Attach(Hotkey.Default); }

        internal bool Attach(Hotkey shortcut)
        {
            window.Dispatcher.VerifyAccess();
            if (shortcut == null) throw new ArgumentNullException("shortcut");
            if (disposed) throw new ObjectDisposedException("DesktopShell");
            if (tray != null) return TryRegisterShortcut(shortcut);
            hwnd = new WindowInteropHelper(window).EnsureHandle();
            source = HwndSource.FromHwnd(hwnd);
            try
            {
                source.AddHook(WindowProc);
                menu = new Forms.ContextMenuStrip();
                AddItem("显示窗口", onShow);
                AddItem("新对话", onNew);
                AddItem("设置", onSettings);
                menu.Items.Add(new Forms.ToolStripSeparator());
                AddItem("退出", onExit);
                icon = CreateTrayIcon();
                tray = new Forms.NotifyIcon();
                tray.ContextMenuStrip = menu;
                tray.Icon = icon;
                bool registered = TryRegisterShortcut(shortcut);
                if (!registered) UpdateTrayText();
                tray.MouseUp += TrayMouseUp;
                tray.Visible = true;
                return registered;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal bool TryRegisterShortcut(Hotkey shortcut)
        {
            return ApplyShortcut(shortcut, delegate {});
        }

        internal bool ApplyShortcut(Hotkey next, Action persist)
        {
            window.Dispatcher.VerifyAccess();
            if (disposed) throw new ObjectDisposedException("DesktopShell");
            if (source == null) throw new InvalidOperationException("请先连接窗口。");
            if (next == null) throw new ArgumentNullException("next");
            if (persist == null) throw new ArgumentNullException("persist");
            if (next.Equals(activeShortcut))
            {
                persist();
                return true;
            }

            // Keep the old registration live while reserving the candidate and writing settings.
            // A competing app or an I/O failure must not strand the user without the old shortcut.
            int candidate = activeId == FirstHotkeyId ? SecondHotkeyId : FirstHotkeyId;
            if (!RegisterHotKey(hwnd, candidate, next.ModifierFlags | NoRepeat, next.VirtualKey)) return false;
            try { persist(); }
            catch
            {
                UnregisterHotKey(hwnd, candidate);
                throw;
            }
            if (activeId != 0) UnregisterHotKey(hwnd, activeId);
            activeId = candidate;
            activeShortcut = next;
            UpdateTrayText();
            return true;
        }

        private void UpdateTrayText()
        {
            tray.Text = activeShortcut == null ? "Quick AI · 单击显示窗口" : "Quick AI · " + activeShortcut.Display;
        }

        private void AddItem(string label, Action action)
        {
            menu.Items.Add(label, null, delegate { QueueAction(action); });
        }

        private void TrayMouseUp(object sender, Forms.MouseEventArgs e)
        {
            if (e.Button == Forms.MouseButtons.Left) QueueAction(onShow);
        }

        private IntPtr WindowProc(IntPtr handle, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message == WmHotkey && activeShortcut != null && wParam.ToInt64() == activeId)
            {
                handled = true;
                // Windows may have already queued a message for a retired shortcut whose ID is reused.
                uint chord = unchecked((uint)lParam.ToInt64());
                if ((chord & 0xF) == activeShortcut.ModifierFlags && (chord >> 16) == activeShortcut.VirtualKey)
                    QueueAction(onToggle);
            }
            return IntPtr.Zero;
        }

        private void QueueAction(Action action)
        {
            if (disposed || window.Dispatcher.HasShutdownStarted) return;
            window.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(delegate
            {
                if (!disposed) action();
            }));
        }

        private static Icon CreateTrayIcon()
        {
            string path = Assembly.GetEntryAssembly().Location;
            uint count = ExtractIconEx(path, -1, IntPtr.Zero, IntPtr.Zero, 0);
            if (count > 0 && count != UInt32.MaxValue)
            {
                Icon embedded = Icon.ExtractAssociatedIcon(path);
                if (embedded != null) return embedded;
            }

            using (var bitmap = new Bitmap(32, 32))
            using (var graphics = Graphics.FromImage(bitmap))
            using (var background = new SolidBrush(Color.FromArgb(33, 82, 63)))
            using (var line = new Pen(Color.FromArgb(251, 248, 234), 3))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.FillEllipse(background, 1, 1, 30, 30);
                line.StartCap = LineCap.Round;
                line.EndCap = LineCap.Round;
                graphics.DrawEllipse(line, 8, 7, 15, 16);
                graphics.DrawLine(line, 18, 19, 24, 25);
                IntPtr handle = bitmap.GetHicon();
                try
                {
                    using (var wrapper = Icon.FromHandle(handle))
                        return (Icon)wrapper.Clone();
                }
                finally { DestroyIcon(handle); }
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (activeId != 0) UnregisterHotKey(hwnd, activeId);
            if (source != null && !source.IsDisposed) source.RemoveHook(WindowProc);
            if (tray != null)
            {
                tray.Visible = false;
                tray.MouseUp -= TrayMouseUp;
                tray.Dispose();
            }
            if (menu != null) menu.Dispose();
            if (icon != null) icon.Dispose();
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr handle, int id, uint modifiers, uint key);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr handle, int id);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern uint ExtractIconEx(string path, int index, IntPtr large, IntPtr small, uint count);

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr handle);
    }

    internal sealed class InstanceGate : IDisposable
    {
        private readonly EventWaitHandle signal;
        private readonly RegisteredWaitHandle listener;
        private int disposed;

        private InstanceGate(EventWaitHandle signal, Action requestShow)
        {
            this.signal = signal;
            listener = ThreadPool.RegisterWaitForSingleObject(signal, delegate
            {
                if (Volatile.Read(ref disposed) == 0) requestShow();
            }, null, Timeout.Infinite, false);
        }

        internal static InstanceGate TryOpen(Action requestShow, bool notifyExisting = true)
        {
            if (requestShow == null) throw new ArgumentNullException("requestShow");
            string name;
            using (var identity = WindowsIdentity.GetCurrent())
                name = @"Local\QuickAI.Show.3C3C1293." + identity.User.Value;

            // Creation elects the owner atomically. An early wake-up stays set until its
            // handler is installed, even if both instances start at the same time.
            bool first;
            var signal = new EventWaitHandle(false, EventResetMode.AutoReset, name, out first);
            try
            {
                if (first) return new InstanceGate(signal, requestShow);
                if (notifyExisting) signal.Set();
            }
            catch
            {
                signal.Dispose();
                throw;
            }
            signal.Dispose();
            return null;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            listener.Unregister(null);
            signal.Dispose();
        }
    }
}
