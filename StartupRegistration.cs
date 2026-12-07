using System;
using System.IO;
using System.Reflection;
using System.Security;
using Microsoft.Win32;

namespace QuickAI
{
    internal sealed class StartupRegistration
    {
        private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "QuickAI";
        private readonly RegistryKey hive;
        private readonly string subkey;
        private readonly string command;
        internal bool IsInstalled { get; private set; }

        internal StartupRegistration(string runningExe, string installedExe, RegistryKey hive, string subkey)
        {
            this.hive = hive;
            this.subkey = subkey;
            string target = Path.GetFullPath(installedExe);
            command = "\"" + target + "\" --startup";
            IsInstalled = string.Equals(Path.GetFullPath(runningExe), target, StringComparison.OrdinalIgnoreCase);
        }

        internal static StartupRegistration ForCurrentProcess()
        {
            string installedExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "QuickAI", "QuickAI.exe");
            return new StartupRegistration(Assembly.GetEntryAssembly().Location, installedExe, Registry.CurrentUser, RunPath);
        }

        internal bool IsEnabled()
        {
            if (!IsInstalled) return false;
            using (var run = hive.OpenSubKey(subkey))
                return run != null && Matches(run.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames));
        }

        private bool Matches(object value)
        {
            return string.Equals((value as string ?? "").Trim(), command, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsRegistryError(Exception error)
        {
            return error is IOException || error is SecurityException || error is UnauthorizedAccessException;
        }

        // Apply the Run value before the atomic settings-file write. If that write fails,
        // restore the original registry data and type unless another writer has since changed it.
        internal void Apply(bool enable, Action persistSettings)
        {
            if (!IsInstalled) { persistSettings(); return; }
            RegistryKey run;
            try { run = enable ? hive.CreateSubKey(subkey) : hive.OpenSubKey(subkey, true); }
            catch (Exception error)
            {
                if (!IsRegistryError(error)) throw;
                throw new WriteError("无法更新登录启动选项。请检查当前账户的启动项权限后重试。", error);
            }
            using (run)
            {
                if (run == null)
                {
                    if (enable) throw new WriteError("无法创建当前账户的登录启动项。", null);
                    persistSettings(); return;
                }
                object before;
                RegistryValueKind originalKind = RegistryValueKind.String;
                bool change;
                try
                {
                    before = run.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    change = enable != Matches(before);
                    if (change)
                    {
                        if (before != null) originalKind = run.GetValueKind(ValueName);
                        if (enable) run.SetValue(ValueName, command, RegistryValueKind.String);
                        else run.DeleteValue(ValueName, false);
                    }
                }
                catch (Exception error)
                {
                    if (!IsRegistryError(error)) throw;
                    throw new WriteError("无法更新登录启动选项。请检查当前账户的启动项权限后重试。", error);
                }
                try { persistSettings(); }
                catch
                {
                    if (change)
                    {
                        try
                        {
                            object now = run.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                            bool stillOurs = enable
                                ? string.Equals(now as string, command, StringComparison.Ordinal) &&
                                    run.GetValueKind(ValueName) == RegistryValueKind.String
                                : now == null;
                            if (stillOurs)
                            {
                                if (before == null) run.DeleteValue(ValueName, false);
                                else run.SetValue(ValueName, before, originalKind);
                            }
                        }
                        catch (Exception error)
                        {
                            if (!IsRegistryError(error)) throw;
                            throw new WriteError("保存失败，先前的登录启动选项也未能恢复。请重新打开设置核对。", error);
                        }
                    }
                    throw;
                }
            }
        }

        internal sealed class WriteError : IOException
        {
            internal WriteError(string message, Exception inner) : base(message, inner) { }
        }
    }
}
