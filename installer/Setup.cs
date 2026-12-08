using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyTitle("Quick AI 安装程序")]
[assembly: AssemblyProduct("Quick AI")]
[assembly: AssemblyVersion("0.5.2.0")]
[assembly: AssemblyFileVersion("0.5.2.0")]

namespace QuickAI.Setup
{
    internal static class Installer
    {
        private const string ProductCode = "{C91248FA-F583-426E-A227-514100050002}";
        private const string UpgradeCode = "{B7EB05D3-BF56-4015-AEAD-B102AA8508C3}";
        internal static readonly string AppPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "QuickAI", "QuickAI.exe");

        [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int MsiQueryProductStateW(string product);
        [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint MsiEnumRelatedProductsW(string upgrade, uint reserved, uint index, System.Text.StringBuilder product);

        internal static bool Installed { get { return MsiQueryProductStateW(ProductCode) == 5; } }
        internal static bool Upgrading
        {
            get
            {
                var product = new System.Text.StringBuilder(39);
                for (uint index = 0; MsiEnumRelatedProductsW(UpgradeCode, 0, index, product) == 0; index++)
                    if (MsiQueryProductStateW(product.ToString()) == 5) return true;
                return false;
            }
        }

        internal static bool InstalledAppRunning()
        {
            foreach (var process in Process.GetProcessesByName("QuickAI"))
                using (process)
                {
                    try { if (String.Equals(process.MainModule.FileName, AppPath, StringComparison.OrdinalIgnoreCase)) return true; }
                    catch (Win32Exception) { }
                    catch (InvalidOperationException) { }
                }
            return false;
        }

        internal static int Install(bool? startup)
        {
            if (InstalledAppRunning()) return 32;
            string dir = Path.Combine(Path.GetTempPath(), "QuickAI-Setup-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string msi = Path.Combine(dir, "QuickAI.msi");
            try
            {
                using (var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("QuickAI.Setup.msi"))
                using (var file = new FileStream(msi, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    payload.CopyTo(file);
                string args = "/i \"" + msi + "\" /qn /norestart";
                if (Installed) args += " REINSTALL=ALL REINSTALLMODE=vomus";
                if (startup.HasValue) args += startup.Value ? " STARTUPENABLED=1" : " STARTUPENABLED=0";
                var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe"), args) {
                    UseShellExecute = false, CreateNoWindow = true
                };
                using (var process = Process.Start(info)) { process.WaitForExit(); return process.ExitCode; }
            }
            finally
            {
                try { File.Delete(msi); Directory.Delete(dir); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        internal static string Explain(int code)
        {
            switch (code)
            {
                case 32: return "Quick AI 正在运行。请在系统托盘右键 Quick AI，选择「退出」，再重试。";
                case 1618: return "Windows 正在安装其他程序。请等它完成后重试。";
                case 1625: return "此设备的 Windows Installer 策略限制了安装。请联系设备管理员。";
                case 1638: return "这台电脑已安装其他版本。请使用相同或更新版本的安装包。";
                default: return "Windows Installer 未能完成安装。错误代码 " + code + "。";
            }
        }

        [STAThread]
        private static int Main(string[] args)
        {
            bool quiet = args.Length == 1 && String.Equals(args[0], "/quiet", StringComparison.OrdinalIgnoreCase);
            if (args.Length != 0 && !quiet) return 87;
            try
            {
                if (quiet) return Install(null);
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using (var window = new SetupWindow()) { Application.Run(window); return window.Result; }
            }
            catch (Exception error)
            {
                if (!quiet) MessageBox.Show(error.GetBaseException().Message, "Quick AI 安装", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1603;
            }
        }
    }

    internal sealed class SetupWindow : Form
    {
        private readonly Label title, message;
        private readonly CheckBox startup;
        private readonly Button action, cancel;
        private readonly string verb;
        private bool busy, finished;
        internal int Result = 1602;

        internal SetupWindow()
        {
            SuspendLayout();
            bool installed = Installer.Installed, upgrading = !installed && Installer.Upgrading;
            verb = installed ? "修复" : upgrading ? "更新" : "安装";
            Text = "Quick AI 安装程序";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            Font = new Font("Microsoft YaHei UI", 9);
            ClientSize = new Size(460, 270);
            BackColor = Color.FromArgb(250,249,246);
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(24,18,24,14),
                ColumnCount = 1, RowCount = 5 };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            title = new Label { Text = verb + " Quick AI", AutoSize = true, Font = new Font(Font.FontFamily,18,FontStyle.Bold),
                ForeColor = Color.FromArgb(36,68,53), Margin = new Padding(0,0,0,8) };
            grid.Controls.Add(title,0,0);
            grid.Controls.Add(new Label { Text = "版本 0.5.2   ·   当前 Windows 用户", AutoSize = true,
                Margin = new Padding(1,0,0,9) },0,1);
            message = new Label { Text = Path.GetDirectoryName(Installer.AppPath), Dock = DockStyle.Fill,
                AutoEllipsis = true, Margin = new Padding(1,3,0,0) };
            grid.Controls.Add(message,0,2);
            startup = new CheckBox { Text = "登录 Windows 后自动启动，显示为悬浮球", Checked = true, AutoSize = true,
                Visible = !installed && !upgrading, Margin = new Padding(0,5,0,14) };
            grid.Controls.Add(startup,0,3);
            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true,
                Dock = DockStyle.Fill, WrapContents = false };
            action = new Button { Text = verb, Width = 98, Height = 32 };
            cancel = new Button { Text = "取消", Width = 76, Height = 32 };
            action.Click += async delegate { await Run(); };
            cancel.Click += delegate { Close(); };
            buttons.Controls.Add(action);
            buttons.Controls.Add(cancel);
            grid.Controls.Add(buttons,0,4);
            Controls.Add(grid);
            AcceptButton = action;
            CancelButton = cancel;
            FormClosing += delegate(object sender, FormClosingEventArgs e) { if (busy) e.Cancel = true; };
            ResumeLayout(true);
        }

        private async Task Run()
        {
            if (busy) return;
            if (finished)
            {
                try { Process.Start(new ProcessStartInfo(Installer.AppPath) { UseShellExecute = false }); Close(); }
                catch (Win32Exception error) { message.Text = "启动失败。" + error.Message; }
                return;
            }
            bool? enable = startup.Visible ? (bool?)startup.Checked : null;
            busy = true;
            action.Enabled = cancel.Enabled = startup.Enabled = false;
            message.Text = "正在" + verb + " Quick AI…";
            try
            {
                Result = await Task.Run(() => Installer.Install(enable));
                finished = Result == 0 || Result == 3010;
                if (finished)
                {
                    title.Text = "Quick AI 已" + verb;
                    message.Text = Result == 3010 ? "Windows 提示需要重启以完成安装。" : "可以从开始菜单打开 Quick AI。";
                    startup.Visible = false;
                    action.Text = "打开 Quick AI";
                    cancel.Text = "关闭";
                }
                else { message.Text = Installer.Explain(Result); action.Text = "重试"; }
            }
            catch (Exception error) { Result = 1603; message.Text = error.GetBaseException().Message; action.Text = "重试"; }
            finally { busy = false; action.Enabled = cancel.Enabled = startup.Enabled = true; }
        }
    }
}
