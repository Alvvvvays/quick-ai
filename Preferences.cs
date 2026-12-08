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
        private const int DefaultOrbSize = 48;
        private const int DefaultOrbOpacity = 80;
        private const int MinOrbSize = 28, MaxOrbSize = 96;
        private const int MinOrbOpacity = 10, MaxOrbOpacity = 100;
        private const string LoadWarning = "无法读取已保存的设置。请重新填写后保存，或点击取消保留原文件。";
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        internal string ApiKey { get; private set; }
        internal string Model { get; private set; }
        internal Hotkey Shortcut { get; private set; }
        internal int OrbSize { get; private set; }
        internal int OrbOpacity { get; private set; }
        internal bool OrbEnabled { get; private set; }
        internal bool HideOrbInFullscreen { get; private set; }
        private string Warning { get; set; }

        private Preferences(string apiKey, string model)
        {
            ApiKey = apiKey;
            Model = model;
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
                    return new Preferences(parts[1], parts[0]) {
                        Shortcut = shortcut,
                        OrbSize = ReadNumber(parts, 3, MinOrbSize, MaxOrbSize, DefaultOrbSize),
                        OrbOpacity = ReadNumber(parts, 4, MinOrbOpacity, MaxOrbOpacity, DefaultOrbOpacity),
                        OrbEnabled = ReadOrbFlag(parts, 5),
                        HideOrbInFullscreen = ReadOrbFlag(parts, 6)
                    };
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
                ex is UnauthorizedAccessException || ex is SecurityException || ex is DecoderFallbackException;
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

        private void SaveFile(string path)
        {
            byte[] plain = Utf8.GetBytes(string.Join("\n", Model, ApiKey, Shortcut.Serialize(),
                OrbSize.ToString(CultureInfo.InvariantCulture), OrbOpacity.ToString(CultureInfo.InvariantCulture),
                OrbEnabled ? "true" : "false", HideOrbInFullscreen ? "true" : "false"));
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
                sizeValue.Text = diameter.ToString() + " 逻辑像素";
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
            key.Password = current.ApiKey;
            model.Text = current.Model;
            if (!string.IsNullOrEmpty(current.Warning))
            {
                message.Text = current.Warning;
                message.Visibility = Visibility.Visible;
            }
            Preferences result = null;
            dialog.ContentRendered += delegate { key.Focus(); };
            save.Click += delegate
            {
                string id = model.Text.Trim();
                string secret = key.Password.Trim();
                if (!ValidModel(id) || !ValidKey(secret))
                {
                    bool modelInvalid = !ValidModel(id);
                    message.Text = modelInvalid ? "请填写有效的模型 ID，最多 256 个字符，中间不能包含空格。" :
                        "请粘贴有效的 API Key，或清空此栏移除密钥。";
                    message.Visibility = Visibility.Visible;
                    Keyboard.Focus(modelInvalid ? (IInputElement)model : key);
                    return;
                }
                Hotkey shortcut;
                if (!Hotkey.TryParse(shortcutBox.Text, out shortcut))
                {
                    message.Text = "请输入带 Ctrl 或 Alt 的组合键，例如 Ctrl + Shift + J。";
                    message.Visibility = Visibility.Visible;
                    shortcutBox.Focus();
                    return;
                }
                var candidate = new Preferences(secret, id) {
                    Shortcut = shortcut,
                    OrbSize = (int)Math.Round(sizeSlider.Value),
                    OrbOpacity = (int)Math.Round(opacitySlider.Value),
                    OrbEnabled = orbEnabled.IsChecked == true,
                    HideOrbInFullscreen = hideInFullscreen.IsChecked == true
                };
                try
                {
                    bool startRequested = autoStart.IsChecked == true;
                    Action persist = delegate { candidate.SaveFile(settingsPath); };
                    if (!applyShortcut(shortcut, delegate {
                        if (autoStart.IsEnabled && startRequested != startEnabled) startup.Apply(startRequested, persist);
                        else persist();
                    }))
                    {
                        message.Text = "此快捷键已被占用，或由系统保留。请换一个组合键再保存。";
                        message.Visibility = Visibility.Visible;
                        shortcutBox.Focus();
                        return;
                    }
                }
                catch (Exception ex)
                {
                    if (!StorageError(ex)) throw;
                    message.Text = ex is StartupRegistration.WriteError ? ex.Message :
                        "保存失败。请检查本机磁盘空间及本地应用数据目录的写入权限，再试一次。";
                    message.Visibility = Visibility.Visible;
                    return;
                }
                result = candidate;
                dialog.DialogResult = true;
            };
            try { dialog.ShowDialog(); }
            finally { recorder.Dispose(); key.Clear(); }
            return result;
        }

        private sealed class ShortcutRecorder : IDisposable
        {
            private const string DefaultHint = "可直接输入，如 Ctrl + Shift + J，也可点「录制」后按组合键。";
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
                    hint.Text = recording ? "按下组合键。按 Esc 取消录制。" : DefaultHint;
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
                    if (key == Key.Tab && modifiers == ModifierKeys.None) { Stop(); return; }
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
        Title='Quick AI 设置' Width='436' SizeToContent='Height' ResizeMode='NoResize'
        WindowStartupLocation='CenterOwner' ShowInTaskbar='False' Background='#FAF9F6'
        Foreground='#242D29' FontFamily='Segoe UI, Microsoft YaHei UI' FontSize='14'
        UseLayoutRounding='True' TextOptions.TextFormattingMode='Display'>
  <Window.Resources>
    <Style x:Key='SliderTrackButton' TargetType='RepeatButton'>
      <Setter Property='Focusable' Value='False'/>
      <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='RepeatButton'>
        <Grid Background='Transparent'><Border Height='4' VerticalAlignment='Center' CornerRadius='2' Background='{TemplateBinding Background}'/></Grid>
      </ControlTemplate></Setter.Value></Setter>
    </Style>
    <Style x:Key='AppearanceSlider' TargetType='Slider'>
      <Setter Property='Height' Value='23'/><Setter Property='IsMoveToPointEnabled' Value='True'/>
      <Setter Property='SmallChange' Value='1'/><Setter Property='LargeChange' Value='10'/>
      <Setter Property='TickFrequency' Value='1'/><Setter Property='IsSnapToTickEnabled' Value='True'/>
      <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Slider'>
        <Grid Background='Transparent'>
          <Track x:Name='PART_Track'>
            <Track.DecreaseRepeatButton><RepeatButton Command='{x:Static Slider.DecreaseLarge}' Style='{StaticResource SliderTrackButton}' Background='#456B56'/></Track.DecreaseRepeatButton>
            <Track.Thumb><Thumb Width='16' Cursor='Hand'><Thumb.Template><ControlTemplate TargetType='Thumb'>
              <Ellipse Height='16' VerticalAlignment='Center' Fill='#FAF9F6' Stroke='#365A47' StrokeThickness='2'/>
            </ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
            <Track.IncreaseRepeatButton><RepeatButton Command='{x:Static Slider.IncreaseLarge}' Style='{StaticResource SliderTrackButton}' Background='#CCD4C9'/></Track.IncreaseRepeatButton>
          </Track>
        </Grid>
      </ControlTemplate></Setter.Value></Setter>
    </Style>
    <Style x:Key='Field' TargetType='Control'>
      <Setter Property='Height' Value='40'/><Setter Property='Padding' Value='10,1'/>
      <Setter Property='Background' Value='White'/><Setter Property='BorderBrush' Value='#C9CFC9'/>
      <Setter Property='BorderThickness' Value='1'/><Setter Property='VerticalContentAlignment' Value='Center'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Control'>
            <Border x:Name='Outline' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1'
                    Background='{TemplateBinding Background}' CornerRadius='6' Padding='{TemplateBinding Padding}'>
              <ScrollViewer x:Name='PART_ContentHost' VerticalAlignment='Center'
                            Focusable='False' HorizontalScrollBarVisibility='Hidden' VerticalScrollBarVisibility='Hidden'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsKeyboardFocusWithin' Value='True'>
                <Setter TargetName='Outline' Property='BorderBrush' Value='#367158'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style TargetType='Button'>
      <Setter Property='MinWidth' Value='76'/><Setter Property='Height' Value='35'/>
      <Setter Property='Padding' Value='14,0'/><Setter Property='Background' Value='#F1F1ED'/>
      <Setter Property='Foreground' Value='#32483D'/><Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='Fill' CornerRadius='6' Background='{TemplateBinding Background}'
                    Padding='{TemplateBinding Padding}' BorderThickness='1' BorderBrush='Transparent'>
              <ContentPresenter VerticalAlignment='Center' HorizontalAlignment='Center'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Fill' Property='Opacity' Value='0.88'/></Trigger>
              <Trigger Property='IsPressed' Value='True'><Setter TargetName='Fill' Property='Opacity' Value='0.75'/></Trigger>
              <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Fill' Property='BorderBrush' Value='#63977D'/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
  </Window.Resources>
  <ScrollViewer VerticalScrollBarVisibility='Auto' HorizontalScrollBarVisibility='Disabled'>
  <StackPanel Margin='26,22,26,23'>
    <TextBlock Text='设置' FontSize='23' FontWeight='SemiBold' Margin='0,0,0,18'/>
    <Label Target='{Binding ElementName=ApiKey}' Content='OpenAI API Key' Padding='0' FontWeight='SemiBold'/>
    <PasswordBox x:Name='ApiKey' Style='{StaticResource Field}' MaxLength='4096' Margin='0,7,0,0'
                 AutomationProperties.Name='OpenAI API Key'/>
    <TextBlock Text='由当前 Windows 账户加密保存。清空后保存可移除密钥。' FontSize='12' Foreground='#55685C' Margin='0,6,0,19' TextWrapping='Wrap'/>
    <Label Target='{Binding ElementName=Model}' Content='模型 ID' Padding='0' FontWeight='SemiBold'/>
    <TextBox x:Name='Model' Style='{StaticResource Field}' MaxLength='256' Margin='0,7,0,0'
             AutomationProperties.Name='模型 ID' SpellCheck.IsEnabled='False'/>
    <TextBlock Text='填写你的 OpenAI API 项目可用的文本模型名称。' FontSize='12' Foreground='#55685C' Margin='0,6,0,0' TextWrapping='Wrap'/>
    <Label Target='{Binding ElementName=ShortcutBox}' Content='全局唤醒快捷键' Padding='0' FontWeight='SemiBold' Margin='0,17,0,0'/>
    <Grid Margin='0,7,0,0'>
      <Grid.ColumnDefinitions><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>
      <TextBox x:Name='ShortcutBox' Style='{StaticResource Field}' MaxLength='80'
               AutomationProperties.Name='全局唤醒快捷键' SpellCheck.IsEnabled='False'/>
      <Button x:Name='RecordShortcut' Content='录制' Grid.Column='1' Height='38' MinWidth='66' Margin='6,0,0,0' Padding='7,0'
              AutomationProperties.Name='录制全局快捷键'/>
      <Button x:Name='DefaultShortcut' Content='默认' ToolTip='恢复默认组合键' Grid.Column='2' Height='38' MinWidth='48' Margin='4,0,0,0' Padding='7,0'
              AutomationProperties.Name='恢复默认快捷键'/>
    </Grid>
    <TextBlock x:Name='ShortcutHint' FontSize='12' Foreground='#55685C' Margin='0,6,0,0' TextWrapping='Wrap'/>
    <Grid Margin='0,15,0,7'>
      <TextBlock Text='窗口外观 · 悬浮球' FontWeight='SemiBold' VerticalAlignment='Center'/>
      <Button x:Name='DefaultOrb' HorizontalAlignment='Right' Content='恢复默认' Height='26' MinWidth='66'
              FontSize='12' Padding='8,0' AutomationProperties.Name='恢复悬浮球默认设置'/>
    </Grid>
    <WrapPanel Margin='0,1,0,4'>
      <CheckBox x:Name='OrbEnabled' Content='显示悬浮球' Margin='0,0,16,5' FontSize='13'
                Padding='4,0,0,0' VerticalContentAlignment='Center'
                ToolTip='关闭后仍可通过托盘菜单或全局快捷键打开问答窗口。'/>
      <CheckBox x:Name='HideOrbInFullscreen' Content='全屏应用中自动隐藏' Margin='0,0,0,5' FontSize='13'
                Padding='4,0,0,0' VerticalContentAlignment='Center' IsEnabled='{Binding IsChecked, ElementName=OrbEnabled}'/>
    </WrapPanel>
    <Grid x:Name='OrbAppearance' IsEnabled='{Binding IsChecked, ElementName=OrbEnabled}'>
      <Grid.Style><Style TargetType='Grid'>
        <Style.Triggers><Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.5'/></Trigger></Style.Triggers>
      </Style></Grid.Style>
      <Grid.ColumnDefinitions><ColumnDefinition Width='*'/><ColumnDefinition Width='104'/></Grid.ColumnDefinitions>
      <StackPanel Margin='0,0,16,0' VerticalAlignment='Center'>
        <Grid>
          <TextBlock Text='直径' FontSize='13'/>
          <TextBlock x:Name='OrbSizeValue' HorizontalAlignment='Right' Foreground='#526657' FontSize='12'/>
        </Grid>
        <Slider x:Name='OrbSizeSlider' Style='{StaticResource AppearanceSlider}' Margin='0,1,0,7' AutomationProperties.Name='悬浮球直径'/>
        <Grid>
          <TextBlock Text='不透明度' FontSize='13' ToolTip='100% 为完全不透明'/>
          <TextBlock x:Name='OrbOpacityValue' HorizontalAlignment='Right' Foreground='#526657' FontSize='12'/>
        </Grid>
        <Slider x:Name='OrbOpacitySlider' Style='{StaticResource AppearanceSlider}' Margin='0,1,0,0'
                ToolTip='100% 为完全不透明' AutomationProperties.Name='悬浮球不透明度'/>
      </StackPanel>
      <Border Grid.Column='1' Width='104' Height='104' CornerRadius='8' BorderThickness='1' BorderBrush='#D9DFD6' ToolTip='实际大小预览'>
        <Border.Background>
          <DrawingBrush Viewport='0,0,20,20' ViewportUnits='Absolute' TileMode='Tile'>
            <DrawingBrush.Drawing><DrawingGroup>
              <GeometryDrawing Brush='#F1F2ED' Geometry='M0,0 H20 V20 H0 Z'/>
              <GeometryDrawing Brush='#E5E8E1' Geometry='M0,0 H10 V10 H0 Z M10,10 H20 V20 H10 Z'/>
            </DrawingGroup></DrawingBrush.Drawing>
          </DrawingBrush>
        </Border.Background>
        <Border x:Name='OrbPreview' HorizontalAlignment='Center' VerticalAlignment='Center'
                IsHitTestVisible='False' AutomationProperties.Name='悬浮球预览'/>
      </Border>
    </Grid>
    <CheckBox x:Name='AutoStart' Content='登录 Windows 时自动启动 Quick AI' Margin='0,16,0,0'
              VerticalContentAlignment='Center' FontSize='13' Foreground='#32483D' Padding='5,0,0,0'/>
    <TextBlock x:Name='StartupNote' Visibility='Collapsed' FontSize='12' Foreground='#55685C'
               Margin='22,3,0,0' TextWrapping='Wrap'/>
    <TextBlock x:Name='Message' Visibility='Collapsed' TextWrapping='Wrap' Foreground='#8C442F' Margin='0,12,0,0'/>
    <StackPanel Orientation='Horizontal' HorizontalAlignment='Right' Margin='0,22,0,0'>
      <Button Content='取消' IsCancel='True' Margin='0,0,8,0'/>
      <Button x:Name='Save' Content='保存' IsDefault='True' Background='#254B3E' Foreground='White'/>
    </StackPanel>
  </StackPanel>
  </ScrollViewer>
</Window>";
    }
}
