using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;

namespace QuickAI
{
    internal sealed class Preferences
    {
        private const string DefaultModel = "gpt-5.4-mini";
        private const string DeepSeekModel = "deepseek-flash";
        private const string DeepSeekPro = "deepseek-v4-pro";
        private const int OpenAI = 0, DeepSeek = 1, Custom = 2;
        private const string ProfilesVersion = "profiles-v1";
        private const int DefaultOrbSize = 48;
        private const int DefaultOrbOpacity = 80;
        private const int MinOrbSize = 28, MaxOrbSize = 96;
        private const int MinOrbOpacity = 10, MaxOrbOpacity = 100;
        private const string LoadWarning = "无法读取已保存的设置。请重新填写后保存，或点击取消保留原文件。";
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        private sealed class Profile
        {
            internal readonly string Endpoint, Model, Key;
            internal Profile(string endpoint, string model, string key)
            {
                Endpoint = endpoint;
                Model = model;
                Key = key;
            }
        }

        private readonly Profile[] profiles;
        private readonly int provider;
        internal string Endpoint { get { return profiles[provider].Endpoint; } }
        internal string ApiKey { get { return profiles[provider].Key; } }
        internal string Model { get { return profiles[provider].Model; } }
        internal Hotkey Shortcut { get; private set; }
        internal int OrbSize { get; private set; }
        internal int OrbOpacity { get; private set; }
        internal bool OrbEnabled { get; private set; }
        internal bool HideOrbInFullscreen { get; private set; }
        private string Warning { get; set; }

        private Preferences(string apiKey, string model) : this(OpenAI, new[] {
            new Profile(ApiEndpoint.OpenAI, model, apiKey),
            new Profile(ApiEndpoint.DeepSeek, DeepSeekModel, ""),
            new Profile("", "", "")
        }) { }

        private Preferences(int provider, Profile[] profiles)
        {
            this.provider = provider;
            this.profiles = profiles;
            Shortcut = Hotkey.Default;
            OrbSize = DefaultOrbSize;
            OrbOpacity = DefaultOrbOpacity;
            OrbEnabled = true;
            HideOrbInFullscreen = true;
        }

        private static string FilePath
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "QuickAI", "settings.dat");
            }
        }

        internal static Preferences Load()
        {
            return LoadFile(FilePath);
        }

        private static Preferences LoadFile(string path)
        {
            try
            {
                byte[] cipher;
                using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    if (input.Length == 0 || input.Length > 65536)
                        throw new InvalidDataException();
                    using (var reader = new BinaryReader(input))
                        cipher = reader.ReadBytes((int)input.Length);
                }
                byte[] plain = ProtectedData.Unprotect(cipher, null, DataProtectionScope.CurrentUser);
                try
                {
                    string[] parts = Utf8.GetString(plain).Split('\n');
                    if (parts.Length < 2 || !ValidModel(parts[0]) || !ValidKey(parts[1]))
                        throw new InvalidDataException();
                    Hotkey shortcut = Hotkey.Default;
                    if (parts.Length >= 3 && !Hotkey.TryParse(parts[2], out shortcut))
                        throw new InvalidDataException();
                    var settings = parts.Length > 7 ? ReadProfiles(parts) : new Preferences(parts[1], parts[0]);
                    settings.Shortcut = shortcut;
                    settings.OrbSize = ReadNumber(parts, 3, MinOrbSize, MaxOrbSize, DefaultOrbSize);
                    settings.OrbOpacity = ReadNumber(parts, 4, MinOrbOpacity, MaxOrbOpacity, DefaultOrbOpacity);
                    settings.OrbEnabled = ReadOrbFlag(parts, 5);
                    settings.HideOrbInFullscreen = ReadOrbFlag(parts, 6);
                    return settings;
                }
                finally
                {
                    Array.Clear(plain, 0, plain.Length);
                }
            }
            catch (FileNotFoundException) { return new Preferences("", DefaultModel); }
            catch (DirectoryNotFoundException) { return new Preferences("", DefaultModel); }
            catch (Exception ex)
            {
                if (!StorageError(ex)) throw;
                return new Preferences("", DefaultModel) { Warning = LoadWarning };
            }
        }

        private static bool StorageError(Exception ex)
        {
            return ex is IOException || ex is InvalidDataException || ex is CryptographicException ||
                ex is UnauthorizedAccessException || ex is SecurityException ||
                ex is DecoderFallbackException || ex is EncoderFallbackException;
        }

        private static bool ValidModel(string model)
        {
            return model.Length > 0 && model.Length <= 256 && !model.Any(c => char.IsWhiteSpace(c) || char.IsControl(c));
        }

        private static bool ValidKey(string key)
        {
            return key.Length <= 4096 && key.All(c => c >= '!' && c <= '~');
        }

        private static int ReadNumber(string[] fields, int index, int minimum, int maximum, int fallback)
        {
            int value;
            return index < fields.Length && int.TryParse(fields[index], NumberStyles.None, CultureInfo.InvariantCulture, out value) &&
                value >= minimum && value <= maximum ? value : fallback;
        }

        private static bool ReadOrbFlag(string[] fields, int index)
        {
            bool value;
            return index < fields.Length && bool.TryParse(fields[index], out value) ? value : true;
        }

        private static Preferences ReadProfiles(string[] parts)
        {
            int active;
            if (parts.Length != 14 || parts[7] != ProfilesVersion ||
                !int.TryParse(parts[8], NumberStyles.None, CultureInfo.InvariantCulture, out active) ||
                active < OpenAI || active > Custom || !ValidModel(parts[9]) || !ValidKey(parts[10]))
                throw new InvalidDataException();
            string endpoint;
            if (parts[11].Length == 0)
            {
                if (active == Custom || parts[12].Length != 0 || parts[13].Length != 0) throw new InvalidDataException();
            }
            else if (!ApiEndpoint.TryNormalizeCustom(parts[11], out endpoint) || endpoint != parts[11] ||
                !ValidModel(parts[12]) || !ValidKey(parts[13])) throw new InvalidDataException();
            return new Preferences(active, new[] {
                new Profile(ApiEndpoint.OpenAI, parts[0], parts[1]),
                new Profile(ApiEndpoint.DeepSeek, parts[9], parts[10]),
                new Profile(parts[11], parts[12], parts[13])
            });
        }

        private void SaveFile(string path)
        {
            // Older builds always send the first two fields to OpenAI. Keep those fields
            // bound to OpenAI even when the active provider is different.
            string data = string.Join("\n", profiles[OpenAI].Model, profiles[OpenAI].Key, Shortcut.Serialize(),
                OrbSize.ToString(CultureInfo.InvariantCulture), OrbOpacity.ToString(CultureInfo.InvariantCulture),
                OrbEnabled ? "true" : "false", HideOrbInFullscreen ? "true" : "false");
            Profile deepSeek = profiles[DeepSeek], custom = profiles[Custom];
            if (provider != OpenAI || deepSeek.Model != DeepSeekModel || deepSeek.Key.Length != 0 || custom.Endpoint.Length != 0)
                data = string.Join("\n", data, ProfilesVersion, provider.ToString(CultureInfo.InvariantCulture),
                    deepSeek.Model, deepSeek.Key, custom.Endpoint, custom.Model, custom.Key);
            byte[] plain = Utf8.GetBytes(data);
            byte[] cipher;
            try
            {
                cipher = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
            }
            finally
            {
                Array.Clear(plain, 0, plain.Length);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(cipher, 0, cipher.Length);
                    stream.Flush(true);
                }
                if (File.Exists(path))
                    File.Replace(temporary, path, null);
                else
                    File.Move(temporary, path);
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        internal static Preferences Edit(Window owner, Preferences current)
        {
            return Edit(owner, current, delegate(Hotkey ignored, Action persist) { persist(); return true; });
        }

        internal static Preferences Edit(Window owner, Preferences current, Func<Hotkey, Action, bool> applyShortcut)
        {
            return Edit(owner, current, applyShortcut, StartupRegistration.ForCurrentProcess(), FilePath);
        }

        internal static Preferences Edit(Window owner, Preferences current, Func<Hotkey, Action, bool> applyShortcut,
            StartupRegistration startup, string settingsPath)
        {
            var dialog = (Window)XamlReader.Parse(DialogXaml);
            dialog.MaxHeight = SystemParameters.WorkArea.Height;
            dialog.MaxWidth = SystemParameters.WorkArea.Width;
            if (owner != null)
                dialog.Owner = owner;
            else
                dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            var key = (PasswordBox)dialog.FindName("ApiKey");
            var model = (TextBox)dialog.FindName("Model");
            var message = (TextBlock)dialog.FindName("Message");
            var save = (Button)dialog.FindName("Save");
            var autoStart = (CheckBox)dialog.FindName("AutoStart");
            var startupNote = (TextBlock)dialog.FindName("StartupNote");
            bool startEnabled = false;
            autoStart.IsEnabled = startup.IsInstalled;
            if (startup.IsInstalled)
            {
                try { startEnabled = startup.IsEnabled(); }
                catch (Exception error)
                {
                    if (!StartupRegistration.IsRegistryError(error)) throw;
                    autoStart.IsEnabled = false;
                    startupNote.Text = "无法读取当前账户的登录启动项。";
                }
            }
            else startupNote.Text = "安装版可设置登录启动。";
            startupNote.Visibility = autoStart.IsEnabled ? Visibility.Collapsed : Visibility.Visible;
            autoStart.IsChecked = startEnabled;
            var shortcutBox = (TextBox)dialog.FindName("ShortcutBox");
            var orbEnabled = (CheckBox)dialog.FindName("OrbEnabled");
            var hideInFullscreen = (CheckBox)dialog.FindName("HideOrbInFullscreen");
            var sizeSlider = (Slider)dialog.FindName("OrbSizeSlider");
            var opacitySlider = (Slider)dialog.FindName("OrbOpacitySlider");
            var preview = (Border)dialog.FindName("OrbPreview");
            var sizeValue = (TextBlock)dialog.FindName("OrbSizeValue");
            var opacityValue = (TextBlock)dialog.FindName("OrbOpacityValue");
            orbEnabled.IsChecked = current.OrbEnabled;
            hideInFullscreen.IsChecked = current.HideOrbInFullscreen;
            sizeSlider.Minimum = MinOrbSize;
            sizeSlider.Maximum = MaxOrbSize;
            sizeSlider.Value = current.OrbSize;
            opacitySlider.Minimum = MinOrbOpacity;
            opacitySlider.Maximum = MaxOrbOpacity;
            opacitySlider.Value = current.OrbOpacity;
            preview.Child = FloatingOrb.CreateFace();
            Action updatePreview = delegate {
                int diameter = (int)Math.Round(sizeSlider.Value);
                int opacity = (int)Math.Round(opacitySlider.Value);
                preview.Width = preview.Height = diameter;
                preview.Opacity = opacity / 100.0;
                sizeValue.Text = diameter.ToString() + " px";
                opacityValue.Text = opacity.ToString() + "%";
            };
            sizeSlider.ValueChanged += delegate { updatePreview(); };
            opacitySlider.ValueChanged += delegate { updatePreview(); };
            ((Button)dialog.FindName("DefaultOrb")).Click += delegate {
                orbEnabled.IsChecked = true;
                hideInFullscreen.IsChecked = true;
                sizeSlider.Value = DefaultOrbSize;
                opacitySlider.Value = DefaultOrbOpacity;
            };
            updatePreview();
            shortcutBox.Text = current.Shortcut.Display;
            var recorder = new ShortcutRecorder(dialog, owner, shortcutBox);
            var profiles = new ProfileEditor(dialog, current, key, model);
            Action<string, Control> report = delegate(string text, Control field) {
                message.Text = text;
                message.Visibility = Visibility.Visible;
                if (field == null) return;
                field.Focus();
                field.BringIntoView();
                var input = field as TextBox;
                if (input != null) input.SelectAll();
            };
            Action dismiss = delegate {
                if (message.Text != current.Warning) message.Visibility = Visibility.Collapsed;
            };
            model.TextChanged += delegate { dismiss(); };
            key.PasswordChanged += delegate { dismiss(); };
            ((TextBox)dialog.FindName("BaseUrl")).TextChanged += delegate { dismiss(); };
            ((ListBox)dialog.FindName("Provider")).SelectionChanged += delegate { dismiss(); };
            shortcutBox.TextChanged += delegate { dismiss(); };
            if (!string.IsNullOrEmpty(current.Warning))
            {
                message.Text = current.Warning;
                message.Visibility = Visibility.Visible;
            }
            Preferences result = null;
            dialog.ContentRendered += delegate {
                if (current.ApiKey.Length == 0) key.Focus();
                else { model.Focus(); model.SelectAll(); }
            };
            save.Click += delegate
            {
                var candidate = profiles.Read(report);
                if (candidate == null) return;
                Hotkey shortcut;
                if (!Hotkey.TryParse(shortcutBox.Text, out shortcut))
                {
                    report("请输入带 Ctrl 或 Alt 的组合键，例如 Ctrl + Shift + J。", shortcutBox);
                    return;
                }
                candidate.Shortcut = shortcut;
                candidate.OrbSize = (int)Math.Round(sizeSlider.Value);
                candidate.OrbOpacity = (int)Math.Round(opacitySlider.Value);
                candidate.OrbEnabled = orbEnabled.IsChecked == true;
                candidate.HideOrbInFullscreen = hideInFullscreen.IsChecked == true;
                try
                {
                    bool startRequested = autoStart.IsChecked == true;
                    Action persist = delegate { candidate.SaveFile(settingsPath); };
                    if (!applyShortcut(shortcut, delegate {
                        if (autoStart.IsEnabled && startRequested != startEnabled) startup.Apply(startRequested, persist);
                        else persist();
                    }))
                    {
                        report("此快捷键已被占用或由系统保留，请换一个组合键。", shortcutBox);
                        return;
                    }
                }
                catch (Exception ex)
                {
                    if (!StorageError(ex)) throw;
                    report(ex is StartupRegistration.WriteError ? ex.Message :
                        "保存失败。请检查可用磁盘空间和本机应用数据目录的写入权限。", null);
                    return;
                }
                result = candidate;
                dialog.DialogResult = true;
            };
            try { dialog.ShowDialog(); }
            finally { recorder.Dispose(); key.Clear(); }
            return result;
        }

        // Keep drafts isolated, including edits made before the user switches providers.
        private sealed class ProfileEditor
        {
            private sealed class Draft
            {
                internal string Address, Model, SavedKey, Input = "";
                internal bool Remove, RequireKey;

                internal Draft(Profile profile)
                {
                    Address = profile.Endpoint;
                    Model = profile.Model;
                    SavedKey = profile.Key;
                    // Display a shorter base URL only if it maps back to the exact stored destination.
                    const string suffix = "/chat/completions";
                    if (Address != ApiEndpoint.DeepSeek && Address.EndsWith(suffix, StringComparison.Ordinal))
                    {
                        string baseUrl = Address.Substring(0, Address.Length - suffix.Length), normalized;
                        if (ApiEndpoint.TryNormalizeCustom(baseUrl, out normalized) && normalized == Address)
                            Address = baseUrl;
                    }
                }

                internal string Key
                {
                    get
                    {
                        string typed = Input.Trim();
                        return typed.Length == 0 && !Remove ? SavedKey : typed;
                    }
                }
            }

            private readonly ListBox provider;
            private readonly PasswordBox key;
            private readonly TextBox model, address;
            private readonly TextBlock hint, addressHint;
            private readonly Button action;
            private readonly FrameworkElement customPanel, deepSeekModels;
            private readonly Draft[] drafts;
            private int selected;
            private bool loading, original, restore;

            private Draft Current { get { return drafts[selected]; } }

            internal ProfileEditor(Window dialog, Preferences current, PasswordBox key, TextBox model)
            {
                this.key = key;
                this.model = model;
                provider = (ListBox)dialog.FindName("Provider");
                address = (TextBox)dialog.FindName("BaseUrl");
                addressHint = (TextBlock)dialog.FindName("AddressHint");
                customPanel = (FrameworkElement)dialog.FindName("CustomAddress");
                deepSeekModels = (FrameworkElement)dialog.FindName("DeepSeekModels");
                hint = (TextBlock)dialog.FindName("KeyHint");
                action = (Button)dialog.FindName("KeyAction");
                drafts = current.profiles.Select(p => new Draft(p)).ToArray();
                selected = provider.SelectedIndex = current.provider;
                provider.SelectionChanged += delegate {
                    if (provider.SelectedIndex < 0) { provider.SelectedIndex = selected; return; }
                    if (provider.SelectedIndex == selected) return;
                    Capture();
                    selected = provider.SelectedIndex;
                    ShowProfile();
                };
                address.TextChanged += delegate { if (!loading && selected == Custom) ChangeAddress(); };
                ((Button)dialog.FindName("ResetCustom")).Click += delegate {
                    drafts[Custom] = new Draft(current.profiles[Custom]);
                    ShowProfile();
                    address.Focus();
                    address.SelectAll();
                };
                ((Button)dialog.FindName("UseFlash")).Click += delegate { model.Text = DeepSeekModel; };
                ((Button)dialog.FindName("UsePro")).Click += delegate { model.Text = DeepSeekPro; };
                key.PasswordChanged += delegate {
                    if (loading) return;
                    original = false;
                    RefreshKey();
                };
                key.GotKeyboardFocus += delegate {
                    if (original) { original = false; key.Clear(); }
                    RefreshKey();
                };
                key.LostKeyboardFocus += delegate { RefreshKey(); };
                key.PreviewMouseRightButtonDown += delegate { key.Focus(); };
                action.Click += delegate {
                    Current.Remove = Current.SavedKey.Length != 0 && !restore;
                    key.Clear();
                    RefreshKey();
                };
                ShowProfile();
            }

            private void Capture()
            {
                Current.Input = original ? "" : key.Password;
                Current.Model = model.Text;
            }

            private void ShowProfile()
            {
                loading = true;
                try
                {
                    key.Clear();
                    original = Current.SavedKey.Length != 0 && !Current.Remove && Current.Input.Length == 0;
                    key.Password = original ? Current.SavedKey : Current.Input;
                    model.Text = Current.Model;
                    model.ToolTip = selected == Custom ? "填写服务商提供的模型 ID" : "填写当前 API 项目可用的模型 ID";
                    customPanel.Visibility = selected == Custom ? Visibility.Visible : Visibility.Collapsed;
                    deepSeekModels.Visibility = selected == DeepSeek ? Visibility.Visible : Visibility.Collapsed;
                    address.Text = selected == Custom ? Current.Address : "";
                    RefreshKey();
                }
                finally { loading = false; }
            }

            private bool KeyEmpty()
            {
                using (var value = key.SecurePassword) return value.Length == 0;
            }

            // Never transfer even an unsaved key to a new host or tenant path.
            private void ChangeAddress()
            {
                string oldUrl, newUrl;
                ApiEndpoint.TryNormalizeCustom(Current.Address, out oldUrl);
                ApiEndpoint.TryNormalizeCustom(address.Text, out newUrl);
                Current.Address = address.Text;
                if (oldUrl != newUrl)
                {
                    if (Current.SavedKey.Length != 0 || !KeyEmpty()) Current.RequireKey = true;
                    Current.SavedKey = Current.Input = "";
                    Current.Remove = original = false;
                    key.Clear();
                }
                RefreshKey();
            }

            private void RefreshKey()
            {
                bool configured = Current.SavedKey.Length != 0;
                bool empty = KeyEmpty();
                if (selected == Custom)
                {
                    string endpoint;
                    key.IsEnabled = ApiEndpoint.TryNormalizeCustom(Current.Address, out endpoint);
                    addressHint.Text = !key.IsEnabled ? "请填写 HTTPS 地址，服务需支持流式 Chat Completions。" :
                        Current.RequireKey && empty ? "地址已更改，请为新地址重新填写 API Key。" :
                        "仅使用可信接口。密钥与提问将发送至 " + ApiEndpoint.Name(endpoint) + "。";
                    address.ToolTip = key.IsEnabled ? endpoint : "例如 https://example.com/v1";
                }
                else key.IsEnabled = true;
                if (!empty) Current.Remove = false;
                hint.Visibility = empty || original ? Visibility.Visible : Visibility.Collapsed;
                hint.Background = original ? System.Windows.Media.Brushes.White : null;
                hint.Text = !key.IsEnabled ? "请先填写接口地址" : Current.Remove ? "保存后将移除密钥" :
                    configured ? (key.IsKeyboardFocused ? "留空保留原密钥" : "已保存，点击替换") :
                    selected == Custom ? "粘贴此接口的 API Key" : "粘贴 " + ApiEndpoint.Name(Current.Address) + " API Key";
                restore = Current.Remove || (!original && !empty);
                action.Content = !configured ? "清空" : restore ? "还原" : "移除";
                action.IsEnabled = key.IsEnabled && (configured || !empty);
                action.ToolTip = !configured ? "清空输入" : restore ? "使用原密钥" : "保存后移除此服务商的本机密钥";
            }

            internal Preferences Read(Action<string, Control> report)
            {
                Capture();
                var profiles = new Profile[drafts.Length];
                for (int offset = 0; offset < drafts.Length; offset++)
                {
                    int index = (selected + offset) % drafts.Length;
                    Draft draft = drafts[index];
                    string endpoint = draft.Address, id = draft.Model.Trim(), secret = draft.Key;
                    string error = null;
                    Control field = null;
                    if (index == Custom && selected != Custom && !draft.RequireKey &&
                        endpoint.Trim().Length == 0 && id.Length == 0 && secret.Length == 0)
                    {
                        profiles[index] = new Profile("", "", "");
                        continue;
                    }
                    if (index == Custom && !ApiEndpoint.TryNormalizeCustom(draft.Address, out endpoint))
                    {
                        error = "请填写有效的 HTTPS Base URL 或完整的 Chat Completions 地址。";
                        field = address;
                    }
                    else if (draft.RequireKey && secret.Length == 0)
                    {
                        error = "接口地址已更改，请重新填写 API Key，或还原原来的接口设置。";
                        field = key;
                    }
                    else if (!ValidModel(id))
                    {
                        error = "请填写模型 ID，最多 256 个字符，中间不能有空格。";
                        field = model;
                    }
                    else if (!ValidKey(secret))
                    {
                        error = "请检查 API Key，最多 4096 个字符，中间不能有空格或换行。";
                        field = key;
                    }
                    if (error != null)
                    {
                        if (index == selected)
                        {
                            report(error, field);
                            if (field == key) key.SelectAll();
                        }
                        else
                        {
                            var item = (ListBoxItem)provider.Items[index];
                            report("请切换到「" + item.Content + "」检查设置。" + error, provider);
                        }
                        return null;
                    }
                    profiles[index] = new Profile(endpoint, id, secret);
                }
                return new Preferences(selected, profiles);
            }
        }

        private sealed class ShortcutRecorder : IDisposable
        {
            private const string DefaultHint = "可输入或录制，需包含 Ctrl 或 Alt。";
            private readonly Window dialog;
            private readonly IntPtr ownerHandle;
            private readonly TextBox field;
            private readonly Button record;
            private readonly TextBlock hint;
            private bool recording;

            internal ShortcutRecorder(Window dialog, Window owner, TextBox field)
            {
                this.dialog = dialog;
                this.field = field;
                ownerHandle = owner == null ? IntPtr.Zero : new WindowInteropHelper(owner).Handle;
                record = (Button)dialog.FindName("RecordShortcut");
                hint = (TextBlock)dialog.FindName("ShortcutHint");
                hint.Text = DefaultHint;
                record.Click += delegate {
                    recording = !recording;
                    record.Content = recording ? "取消录制" : "录制";
                    hint.Text = recording ? "请按下组合键，按 Esc 取消录制。" : DefaultHint;
                    if (recording) record.Focus();
                };
                record.LostKeyboardFocus += delegate { Stop(); };
                dialog.Deactivated += delegate { Stop(); };
                ((Button)dialog.FindName("DefaultShortcut")).Click += delegate {
                    Stop();
                    field.Text = Hotkey.Default.Display;
                };
                ComponentDispatcher.ThreadFilterMessage += CaptureMessage;
            }

            private void Stop()
            {
                recording = false;
                record.Content = "录制";
                hint.Text = DefaultHint;
            }

            // A registered chord can bypass WPF KeyDown. Read only messages addressed to
            // this dialog / its owner while the user is explicitly recording a shortcut.
            private void CaptureMessage(ref MSG msg, ref bool handled)
            {
                if (!recording || handled) return;
                const int WmKeyDown = 0x100, WmSysKeyDown = 0x104, WmHotkey = 0x312;
                ModifierKeys modifiers;
                Key key;
                long flags = msg.lParam.ToInt64();
                if (msg.message == WmHotkey && ownerHandle != IntPtr.Zero && msg.hwnd == ownerHandle)
                {
                    modifiers = (ModifierKeys)(flags & 15);
                    key = KeyInterop.KeyFromVirtualKey((int)(flags >> 16) & 65535);
                }
                else if ((msg.message == WmKeyDown || msg.message == WmSysKeyDown) &&
                         msg.hwnd == new WindowInteropHelper(dialog).Handle)
                {
                    key = KeyInterop.KeyFromVirtualKey(msg.wParam.ToInt32());
                    modifiers = ModifierKeys.None;
                    if (GetKeyState(0x11) < 0) modifiers |= ModifierKeys.Control;
                    if (GetKeyState(0x10) < 0) modifiers |= ModifierKeys.Shift;
                    if (GetKeyState(0x12) < 0 || (flags & (1L << 29)) != 0) modifiers |= ModifierKeys.Alt;
                    if (GetKeyState(0x5B) < 0 || GetKeyState(0x5C) < 0) modifiers |= ModifierKeys.Windows;
                    if (key == Key.Tab && (modifiers & ~ModifierKeys.Shift) == 0) { Stop(); return; }
                }
                else return;

                handled = true;
                if (key == Key.Escape && modifiers == ModifierKeys.None) { Stop(); return; }
                if (key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftAlt || key == Key.RightAlt ||
                    key == Key.LeftShift || key == Key.RightShift || key == Key.LWin || key == Key.RWin ||
                    key == Key.ImeProcessed) return;
                Hotkey candidate;
                if (!Hotkey.TryFromKeys(modifiers, key, out candidate))
                {
                    hint.Text = "请按 Ctrl 或 Alt，加字母、数字、功能键、空格或导航键。";
                    return;
                }
                field.Text = candidate.Display;
                Stop();
            }

            public void Dispose() { ComponentDispatcher.ThreadFilterMessage -= CaptureMessage; }

            [DllImport("user32.dll")]
            private static extern short GetKeyState(int virtualKey);
        }

        private const string DialogXaml = @"
<Window xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
        xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
        Title='Quick AI 设置' Width='470' SizeToContent='Height' ResizeMode='NoResize'
        WindowStartupLocation='CenterOwner' ShowInTaskbar='False' Background='#F8F9F6'
        Foreground='#203B33' FontFamily='Segoe UI, Microsoft YaHei UI' FontSize='14'
        UseLayoutRounding='True' TextOptions.TextFormattingMode='Display'>
  <Window.Resources>
    <Style x:Key='Section' TargetType='Border'>
      <Setter Property='Background' Value='White'/><Setter Property='CornerRadius' Value='12'/>
      <Setter Property='BorderBrush' Value='#DFE6DF'/><Setter Property='BorderThickness' Value='1'/>
      <Setter Property='Padding' Value='17,13,17,16'/>
    </Style>
    <Style x:Key='Heading' TargetType='TextBlock'>
      <Setter Property='FontSize' Value='15'/><Setter Property='FontWeight' Value='SemiBold'/>
      <Setter Property='Foreground' Value='#183F33'/><Setter Property='VerticalAlignment' Value='Center'/>
      <Setter Property='Margin' Value='9,0,0,0'/>
    </Style>
    <Style x:Key='Icon' TargetType='Path'>
      <Setter Property='Width' Value='18'/><Setter Property='Height' Value='18'/>
      <Setter Property='VerticalAlignment' Value='Center'/><Setter Property='Stroke' Value='#296B52'/>
      <Setter Property='StrokeThickness' Value='1.55'/><Setter Property='StrokeLineJoin' Value='Round'/>
      <Setter Property='StrokeStartLineCap' Value='Round'/><Setter Property='StrokeEndLineCap' Value='Round'/>
    </Style>
    <Style x:Key='Note' TargetType='TextBlock'>
      <Setter Property='FontSize' Value='12'/><Setter Property='Foreground' Value='#607269'/>
      <Setter Property='VerticalAlignment' Value='Center'/><Setter Property='TextWrapping' Value='Wrap'/>
    </Style>
    <Style TargetType='Label'>
      <Setter Property='FontSize' Value='13'/><Setter Property='Foreground' Value='#354D41'/>
      <Setter Property='VerticalAlignment' Value='Center'/><Setter Property='Width' Value='58'/>
      <Setter Property='Padding' Value='0'/>
    </Style>
    <Style TargetType='CheckBox'>
      <Setter Property='FontSize' Value='13'/><Setter Property='Foreground' Value='#2A4036'/>
      <Setter Property='Cursor' Value='Hand'/><Setter Property='MinHeight' Value='27'/>
      <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='CheckBox'>
        <Border x:Name='Row' CornerRadius='5' Background='Transparent' BorderBrush='Transparent' BorderThickness='1' Padding='3,1'>
          <DockPanel>
            <Border x:Name='Switch' DockPanel.Dock='Right' CornerRadius='10' Width='35' Height='20' Background='#9DAAA4' Margin='10,0,0,0'>
              <Ellipse x:Name='Knob' Fill='White' Width='14' Height='14' HorizontalAlignment='Left' Margin='3,0'/>
            </Border>
            <ContentPresenter VerticalAlignment='Center'/>
          </DockPanel>
        </Border>
        <ControlTemplate.Triggers>
          <Trigger Property='IsChecked' Value='True'>
            <Setter TargetName='Switch' Property='Background' Value='#257556'/>
            <Setter TargetName='Knob' Property='HorizontalAlignment' Value='Right'/>
          </Trigger>
          <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Row' Property='Background' Value='#F1F6F2'/></Trigger>
          <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Row' Property='BorderBrush' Value='#43876C'/></Trigger>
          <Trigger Property='IsEnabled' Value='False'><Setter TargetName='Row' Property='Opacity' Value='0.52'/></Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate></Setter.Value></Setter>
    </Style>
    <Style x:Key='SliderTrackButton' TargetType='RepeatButton'>
      <Setter Property='Focusable' Value='False'/>
      <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='RepeatButton'>
        <Grid Background='Transparent'><Border Height='4' VerticalAlignment='Center' CornerRadius='2' Background='{TemplateBinding Background}'/></Grid>
      </ControlTemplate></Setter.Value></Setter>
    </Style>
    <Style x:Key='AppearanceSlider' TargetType='Slider'>
      <Setter Property='Height' Value='24'/><Setter Property='IsMoveToPointEnabled' Value='True'/><Setter Property='Cursor' Value='Hand'/>
      <Setter Property='SmallChange' Value='1'/><Setter Property='LargeChange' Value='10'/>
      <Setter Property='TickFrequency' Value='1'/><Setter Property='IsSnapToTickEnabled' Value='True'/>
      <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Slider'>
        <Grid Background='Transparent'>
          <Track x:Name='PART_Track'>
            <Track.DecreaseRepeatButton><RepeatButton Command='{x:Static Slider.DecreaseLarge}' Style='{StaticResource SliderTrackButton}' Background='#257556'/></Track.DecreaseRepeatButton>
            <Track.Thumb><Thumb Width='16' Cursor='Hand'><Thumb.Template><ControlTemplate TargetType='Thumb'>
              <Ellipse Height='16' VerticalAlignment='Center' Fill='White' Stroke='#256A50' StrokeThickness='2'/>
            </ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
            <Track.IncreaseRepeatButton><RepeatButton Command='{x:Static Slider.IncreaseLarge}' Style='{StaticResource SliderTrackButton}' Background='#DCE6DF'/></Track.IncreaseRepeatButton>
          </Track>
        </Grid>
      </ControlTemplate></Setter.Value></Setter>
    </Style>
    <Style x:Key='Field' TargetType='Control'>
      <Setter Property='Height' Value='36'/><Setter Property='Padding' Value='0'/>
      <Setter Property='Background' Value='White'/><Setter Property='BorderBrush' Value='#CDD9D1'/>
      <Setter Property='Foreground' Value='#183A2E'/><Setter Property='VerticalContentAlignment' Value='Center'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Control'>
            <Border x:Name='Outline' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1'
                    Background='{TemplateBinding Background}' CornerRadius='7' Padding='10,0'>
              <ScrollViewer x:Name='PART_ContentHost' VerticalAlignment='Center'
                            Focusable='False' HorizontalScrollBarVisibility='Hidden' VerticalScrollBarVisibility='Hidden'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Outline' Property='BorderBrush' Value='#8DAE9E'/></Trigger>
              <Trigger Property='IsKeyboardFocusWithin' Value='True'>
                <Setter TargetName='Outline' Property='BorderBrush' Value='#267453'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style TargetType='Button'>
      <Setter Property='MinWidth' Value='76'/><Setter Property='Height' Value='36'/>
      <Setter Property='Padding' Value='12,0'/><Setter Property='Background' Value='#ECF3EE'/>
      <Setter Property='FontSize' Value='13'/><Setter Property='FontWeight' Value='SemiBold'/>
      <Setter Property='Foreground' Value='#235943'/><Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='Fill' CornerRadius='7' Background='{TemplateBinding Background}'
                    Padding='{TemplateBinding Padding}' BorderThickness='1' BorderBrush='Transparent'>
              <ContentPresenter VerticalAlignment='Center' HorizontalAlignment='Center'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Fill' Property='BorderBrush' Value='#8BAA99'/></Trigger>
              <Trigger Property='IsPressed' Value='True'><Setter TargetName='Fill' Property='Opacity' Value='0.78'/></Trigger>
              <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Fill' Property='BorderBrush' Value='#45876C'/></Trigger>
              <Trigger Property='IsEnabled' Value='False'><Setter TargetName='Fill' Property='Opacity' Value='0.48'/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style x:Key='Reset' TargetType='Button' BasedOn='{StaticResource {x:Type Button}}'>
      <Setter Property='MinWidth' Value='0'/><Setter Property='Padding' Value='6,0'/>
      <Setter Property='FontSize' Value='12'/><Setter Property='FontWeight' Value='Normal'/>
      <Setter Property='Height' Value='26'/><Setter Property='Background' Value='Transparent'/>
      <Setter Property='Margin' Value='0,0,-6,0'/><Setter Property='Foreground' Value='#28664D'/>
    </Style>
    <Style x:Key='ProviderTab' TargetType='ListBoxItem'>
      <Setter Property='Foreground' Value='#52685D'/><Setter Property='Cursor' Value='Hand'/>
      <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
      <Setter Property='FontSize' Value='13'/><Setter Property='Height' Value='30'/>
      <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ListBoxItem'>
        <Border x:Name='Tab' Background='Transparent' BorderBrush='Transparent' BorderThickness='1' CornerRadius='6'>
          <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
        </Border>
        <ControlTemplate.Triggers>
          <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Tab' Property='Background' Value='#E3EEE7'/></Trigger>
          <Trigger Property='IsSelected' Value='True'>
            <Setter TargetName='Tab' Property='Background' Value='White'/><Setter TargetName='Tab' Property='BorderBrush' Value='#D7E3D9'/>
            <Setter Property='Foreground' Value='#205442'/><Setter Property='FontWeight' Value='SemiBold'/>
          </Trigger>
          <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Tab' Property='BorderBrush' Value='#43876C'/></Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate></Setter.Value></Setter>
    </Style>
  </Window.Resources>
  <Grid Background='{Binding Background, RelativeSource={RelativeSource AncestorType=Window}}'>
    <Grid.RowDefinitions><RowDefinition Height='*'/><RowDefinition Height='Auto'/></Grid.RowDefinitions>
    <ScrollViewer x:Name='SettingsScroll' VerticalScrollBarVisibility='Auto' HorizontalScrollBarVisibility='Disabled' Focusable='False'>
      <StackPanel Margin='16,16,16,12'>
        <Border Style='{StaticResource Section}'>
          <StackPanel>
            <DockPanel Margin='0,1,0,13'>
              <Path Style='{StaticResource Icon}' Data='M9,1.5 L16,5.3 L16,12.7 L9,16.5 L2,12.7 L2,5.3 Z M2.2,5.4 L9,9.2 L15.8,5.4 M9,9.2 V16.2'/>
              <TextBlock Style='{StaticResource Heading}' Text='API 与模型'/>
              <TextBlock Style='{StaticResource Note}' HorizontalAlignment='Right' Text='密钥由当前 Windows 账户加密'/>
            </DockPanel>
            <ListBox x:Name='Provider' AutomationProperties.Name='API 服务商' ItemContainerStyle='{StaticResource ProviderTab}'
                     KeyboardNavigation.TabNavigation='Once' KeyboardNavigation.DirectionalNavigation='Contained'
                     Margin='0,0,0,10' TabIndex='0' Focusable='False'>
              <ListBox.Template><ControlTemplate TargetType='ListBox'>
                <Border Background='#EFF4F0' CornerRadius='8' Padding='3'><ItemsPresenter/></Border>
              </ControlTemplate></ListBox.Template>
              <ListBox.ItemsPanel><ItemsPanelTemplate><UniformGrid Rows='1'/></ItemsPanelTemplate></ListBox.ItemsPanel>
              <ListBoxItem Content='OpenAI'/>
              <ListBoxItem Content='DeepSeek'/>
              <ListBoxItem Content='自定义兼容'/>
            </ListBox>
            <StackPanel x:Name='CustomAddress' Margin='0,0,0,10' Visibility='Collapsed'>
              <DockPanel>
                <Label Target='{Binding ElementName=BaseUrl}' Content='Base URL' FontSize='12'/>
                <Button x:Name='ResetCustom' DockPanel.Dock='Right' Margin='8,0,0,0' MinWidth='54' Padding='10,0' TabIndex='2'
                        Content='还原' ToolTip='撤销自定义接口的地址、密钥和模型改动' AutomationProperties.Name='还原自定义接口设置'/>
                <Grid>
                  <TextBox x:Name='BaseUrl' Style='{StaticResource Field}' MaxLength='1025' TabIndex='1' SelectionBrush='#75AE92'
                           AutomationProperties.Name='自定义 HTTPS Base URL' SpellCheck.IsEnabled='False'/>
                  <TextBlock Text='https://example.com/v1' IsHitTestVisible='False' TextTrimming='CharacterEllipsis'
                             VerticalAlignment='Center' Margin='14,0,8,0' FontSize='13' Foreground='#66796F'>
                    <TextBlock.Style><Style TargetType='TextBlock'>
                      <Setter Property='Visibility' Value='Collapsed'/>
                      <Style.Triggers>
                        <DataTrigger Binding='{Binding Text, ElementName=BaseUrl}' Value=''><Setter Property='Visibility' Value='Visible'/></DataTrigger>
                      </Style.Triggers>
                    </Style></TextBlock.Style>
                  </TextBlock>
                </Grid>
              </DockPanel>
              <TextBlock x:Name='AddressHint' Style='{StaticResource Note}' TextTrimming='CharacterEllipsis' Margin='58,5,0,0'/>
            </StackPanel>
            <DockPanel>
              <Label Target='{Binding ElementName=ApiKey}' Content='API Key'/>
              <Button x:Name='KeyAction' DockPanel.Dock='Right' Margin='8,0,0,0' MinWidth='54' Padding='10,0' Content='清空' TabIndex='4'/>
              <Grid>
                <PasswordBox x:Name='ApiKey' Style='{StaticResource Field}' MaxLength='4097' TabIndex='3'
                             AutomationProperties.HelpText='{Binding Text, ElementName=KeyHint}'
                             AutomationProperties.Name='API Key' InputMethod.IsInputMethodEnabled='False'/>
                <TextBlock x:Name='KeyHint' VerticalAlignment='Center' Margin='3,0' Padding='11,0'
                           Foreground='#66796F' IsHitTestVisible='False' TextTrimming='CharacterEllipsis' FontSize='13'/>
              </Grid>
            </DockPanel>
            <DockPanel Margin='0,10,0,0'>
              <Label Target='{Binding ElementName=Model}' Content='模型 ID'/>
              <TextBox x:Name='Model' Style='{StaticResource Field}' MaxLength='257' TabIndex='5' SelectionBrush='#75AE92'
                       AutomationProperties.Name='模型 ID' ToolTip='填写你的 OpenAI API 项目可用的模型 ID' SpellCheck.IsEnabled='False'/>
            </DockPanel>
            <WrapPanel x:Name='DeepSeekModels' Margin='58,6,0,-4' Visibility='Collapsed'>
              <Button x:Name='UseFlash' Content='Flash · 图文' Padding='10,0' FontSize='12' Height='27' TabIndex='6' Margin='0,0,6,2'
                      ToolTip='deepseek-flash'/>
              <Button x:Name='UsePro' Content='V4 Pro · 文字' Padding='10,0' FontSize='12' Height='27' TabIndex='7' Margin='0,0,0,2'
                      ToolTip='deepseek-v4-pro'/>
            </WrapPanel>
          </StackPanel>
        </Border>

        <Border Style='{StaticResource Section}' Margin='0,12,0,12'>
          <StackPanel>
            <DockPanel Margin='0,0,0,10'>
              <Button x:Name='DefaultShortcut' DockPanel.Dock='Right' Style='{StaticResource Reset}' Content='恢复默认'
                      ToolTip='恢复默认快捷键' AutomationProperties.Name='恢复默认快捷键'/>
              <Path Style='{StaticResource Icon}' Data='M2,3.5 H16 Q17,3.5 17,4.5 V13.5 Q17,14.5 16,14.5 H2 Q1,14.5 1,13.5 V4.5 Q1,3.5 2,3.5 Z M4,7 h0.2 M7.3,7 h0.2 M10.6,7 h0.2 M13.9,7 h0.2 M5.5,11 H12.5'/>
              <TextBlock Style='{StaticResource Heading}' Text='快捷键与启动'/>
            </DockPanel>
            <Grid>
              <Grid.ColumnDefinitions><ColumnDefinition Width='Auto'/><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>
              <Label Target='{Binding ElementName=ShortcutBox}' Content='全局唤起'/>
              <TextBox x:Name='ShortcutBox' Grid.Column='1' Style='{StaticResource Field}' MaxLength='80' TabIndex='8' SelectionBrush='#75AE92'
                       AutomationProperties.Name='全局唤醒快捷键' SpellCheck.IsEnabled='False'/>
              <Button x:Name='RecordShortcut' Content='录制' Grid.Column='2' Width='74' TabIndex='9' Padding='6,0' Margin='8,0,0,0'
                      AutomationProperties.Name='录制全局快捷键'/>
            </Grid>
            <TextBlock x:Name='ShortcutHint' Style='{StaticResource Note}' Margin='58,5,0,0'/>
            <CheckBox x:Name='AutoStart' Content='登录 Windows 时自动启动 Quick AI' Margin='-4,10,-4,0'/>
            <TextBlock x:Name='StartupNote' Visibility='Collapsed' Style='{StaticResource Note}' Margin='0,2,0,0'/>
          </StackPanel>
        </Border>

        <Border Style='{StaticResource Section}'>
          <StackPanel>
            <DockPanel Margin='0,0,0,6'>
              <Button x:Name='DefaultOrb' DockPanel.Dock='Right' Style='{StaticResource Reset}' Content='恢复默认'
                      AutomationProperties.Name='恢复悬浮球默认设置'/>
              <Path Style='{StaticResource Icon}' Data='M2,3 H16 A1,1 0 0 1 17,4 V10 M8.5,14.5 H2 A1,1 0 0 1 1,13.5 V4 A1,1 0 0 1 2,3 M1,6 H17 M17,13.5 A3,3 0 1 1 11,13.5 A3,3 0 1 1 17,13.5 Z'/>
              <TextBlock Style='{StaticResource Heading}' Text='窗口外观'/>
            </DockPanel>
            <CheckBox x:Name='OrbEnabled' Content='显示悬浮球' Margin='-4,0,-4,0'
                      ToolTip='关闭后仍可通过托盘菜单或全局快捷键打开问答窗口。'/>
            <CheckBox x:Name='HideOrbInFullscreen' Content='全屏应用中自动隐藏' Margin='-4,4,-4,0'
                      IsEnabled='{Binding IsChecked, ElementName=OrbEnabled}'/>
            <Grid x:Name='OrbAppearance' IsEnabled='{Binding IsChecked, ElementName=OrbEnabled}' Margin='0,10,0,0'>
              <Grid.Style><Style TargetType='Grid'>
                <Style.Triggers><Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.5'/></Trigger></Style.Triggers>
              </Style></Grid.Style>
              <Grid.ColumnDefinitions><ColumnDefinition Width='*'/><ColumnDefinition Width='108'/></Grid.ColumnDefinitions>
              <StackPanel Margin='0,0,20,0' VerticalAlignment='Center'>
                <DockPanel>
                  <TextBlock x:Name='OrbSizeValue' DockPanel.Dock='Right' Foreground='#245F48' FontSize='13' FontWeight='SemiBold'/>
                  <TextBlock Text='直径' FontSize='13' ToolTip='按 Windows 逻辑像素计算'/>
                </DockPanel>
                <Slider x:Name='OrbSizeSlider' Style='{StaticResource AppearanceSlider}' Margin='0,2,0,9' AutomationProperties.Name='悬浮球直径'/>
                <DockPanel>
                  <TextBlock x:Name='OrbOpacityValue' DockPanel.Dock='Right' Foreground='#245F48' FontSize='13' FontWeight='SemiBold'/>
                  <TextBlock Text='不透明度' FontSize='13' ToolTip='100% 为完全不透明'/>
                </DockPanel>
                <Slider x:Name='OrbOpacitySlider' Style='{StaticResource AppearanceSlider}' Margin='0,2,0,0'
                        ToolTip='100% 为完全不透明' AutomationProperties.Name='悬浮球不透明度'/>
              </StackPanel>
              <Border Grid.Column='1' Height='108' CornerRadius='9' BorderThickness='1' BorderBrush='#DFE9E1' ToolTip='实际大小预览'>
                <Border.Background>
                  <DrawingBrush Viewport='0,0,16,16' ViewportUnits='Absolute' TileMode='Tile'>
                    <DrawingBrush.Drawing><DrawingGroup>
                      <GeometryDrawing Brush='#F7F9F7' Geometry='M0,0 H16 V16 H0 Z'/>
                      <GeometryDrawing Brush='#E9EFEB' Geometry='M0,0 H8 V8 H0 Z M8,8 H16 V16 H8 Z'/>
                    </DrawingGroup></DrawingBrush.Drawing>
                  </DrawingBrush>
                </Border.Background>
                <Border x:Name='OrbPreview' HorizontalAlignment='Center' VerticalAlignment='Center'
                        IsHitTestVisible='False' AutomationProperties.Name='悬浮球预览'/>
              </Border>
            </Grid>
          </StackPanel>
        </Border>
      </StackPanel>
    </ScrollViewer>
    <Border Grid.Row='1' Background='White' BorderBrush='#E0E8E2' BorderThickness='0,1,0,0' Padding='17,12,17,13'>
      <StackPanel>
        <TextBlock x:Name='Message' Visibility='Collapsed' TextWrapping='Wrap' FontSize='13' Foreground='#923B2D' Margin='0,0,0,10'/>
        <StackPanel Orientation='Horizontal' HorizontalAlignment='Right'>
          <Button Content='取消' IsCancel='True' Margin='0,0,8,0' Background='#F1F4F1' Foreground='#485F53'/>
          <Button x:Name='Save' Content='保存' IsDefault='True' Background='#205442' Foreground='White' MinWidth='88'/>
        </StackPanel>
      </StackPanel>
    </Border>
  </Grid>
</Window>";
    }
}
