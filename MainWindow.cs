using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;

namespace QuickAI
{
    internal delegate Task AnswerStream(string endpoint, string key, string model, IList<ChatTurn> context,
                                        Action<string> onText, CancellationToken stop, Action<int,int> onUsage);

    internal sealed partial class MainWindow : Window
    {
        private readonly Grid view;
        private readonly TextBox question;
        private readonly Button send;
        private readonly StackPanel messages;
        private readonly ScrollViewer scroll;
        private readonly List<ChatTurn> history = new List<ChatTurn>();
        private readonly Dictionary<string,Button> favoriteButtons = new Dictionary<string,Button>();
        private readonly AnswerStream stream;
        private readonly QuestionArchive archive;
        private readonly WordDeck words = new WordDeck();
        private Preferences preferences;
        private FloatingOrb orb;
        private WindowState expandedState = WindowState.Normal;
        private Action saveInterrupted;
        private CancellationTokenSource current;
        private Button lastRetry;
        private DispatcherOperation queuedCollapse;
        private Action resumeStream;
        private string starterPrefix;
        private int providerRevision;
        private ChatTurn latestCompleted;
        private string providerNotice;
        private bool hasUnsavedAnswer;
        private bool dialogOpen;
        private bool composing;
        private bool exiting;
        private bool desktopAttached;
        private bool shortcutRegistered;
        private Func<Hotkey, Action, bool> applyShortcut;

        internal MainWindow(Preferences preferences, AnswerStream stream) : this(preferences, stream, null) { }

        internal MainWindow(Preferences preferences, AnswerStream stream, QuestionArchive archive)
        {
            this.preferences = preferences;
            this.stream = stream;
            this.archive = archive;
            Title = "Quick AI";
            WindowStyle = WindowStyle.None;
            WindowChrome.SetWindowChrome(this, new WindowChrome {
                CaptionHeight = 0, CornerRadius = new CornerRadius(8), ResizeBorderThickness = new Thickness(5),
                GlassFrameThickness = new Thickness(0), UseAeroCaptionButtons = false
            });
            ResizeMode = ResizeMode.CanResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Rect area = SystemParameters.WorkArea;
            MinWidth = Math.Min(392, area.Width);
            MinHeight = Math.Min(320, area.Height);
            Width = Math.Min(520, area.Width);
            Height = Math.Min(500, area.Height);
            ShowInTaskbar = false;
            Topmost = true;
            Background = BrushOf("#F8F9F6");
            FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI, Microsoft JhengHei UI");
            Language = XmlLanguage.GetLanguage("zh-CN");
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            using (var layout = Assembly.GetExecutingAssembly().GetManifestResourceStream("QuickAI.MainView.xaml"))
                view = (Grid)XamlReader.Load(layout);
            Content = view;
            question = Find<TextBox>("Question");
            send = Find<Button>("SendButton");
            messages = Find<StackPanel>("Messages");
            scroll = Find<ScrollViewer>("ConversationScroll");
            var jump = Find<Button>("JumpButton");
            scroll.ScrollChanged += delegate(object sender, ScrollChangedEventArgs e) {
                if (e.OriginalSource == scroll)
                    jump.Visibility = scroll.ScrollableHeight - scroll.VerticalOffset > 48 ?
                        Visibility.Visible : Visibility.Collapsed;
            };
            jump.Click += delegate { scroll.ScrollToEnd(); question.Focus(); };
            Find<Grid>("ReadingArea").SizeChanged += delegate { FitWelcome(); };
            SizeChanged += delegate { question.MaxHeight = Math.Max(40, Math.Min(112, ActualHeight - 300)); };
            // Route the wheel over selectable answer text to the conversation itself.
            scroll.PreviewMouseWheel += delegate(object sender, MouseWheelEventArgs e) {
                int lines = SystemParameters.WheelScrollLines;
                double step = lines < 0 ? scroll.ViewportHeight : 18 * lines;
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset - e.Delta / 120.0 * step);
                e.Handled = true;
            };
            Find<Button>("NewButton").Click += delegate { NewChat(); };
            Find<Button>("HideButton").Click += delegate { CollapseToOrb(); };
            Find<Button>("HistoryButton").Click += delegate { ShowHistory(); };
            Find<Button>("SetupButton").Click += delegate { Settings(); };
            Find<Button>("ModelButton").Click += delegate { Settings(); };
            Find<Button>("NextWordButton").Click += delegate { NextWord(); question.Focus(); };
            Find<Button>("TranslateButton").Click += delegate {
                StartDraft("请在中文和英文之间互译，保留原文的格式和专业术语。\n");
            };
            Find<Button>("SummarizeButton").Click += delegate {
                StartDraft("请提炼以下内容的要点，保留关键数据和待办事项。\n");
            };
            Find<Button>("PictureButton").Click += delegate { PickImage(); };
            ConnectImageControls();
            Find<Border>("Header").MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs args) {
                if (args.LeftButton == MouseButtonState.Pressed) DragMove();
            };
            send.Click += async delegate {
                if (current != null) current.Cancel();
                else await SubmitDraft();
            };
            question.TextChanged += delegate {
                if (starterPrefix != null && !question.Text.StartsWith(starterPrefix, StringComparison.Ordinal))
                    starterPrefix = null;
                UpdateComposer();
            };
            TextCompositionManager.AddPreviewTextInputStartHandler(question, delegate { composing = true; });
            question.AddHandler(TextCompositionManager.TextInputEvent,
                new TextCompositionEventHandler(delegate { composing = false; }), true);
            question.LostKeyboardFocus += delegate { composing = false; };
            question.PreviewKeyDown += QuestionKeyDown;
            PreviewKeyDown += WindowKeyDown;
            Loaded += delegate { if (IsVisible) question.Focus(); };
            NextWord();
            UpdatePreferences();
            UpdateComposer();
        }

        private T Find<T>(string name) where T : FrameworkElement { return (T)view.FindName(name); }

        private void FitWelcome()
        {
            double room = Find<Grid>("ReadingArea").ActualHeight;
            Find<Grid>("WelcomeArt").Visibility = room >= 235 ? Visibility.Visible : Visibility.Collapsed;
            Find<TextBlock>("WelcomeTitle").Visibility = room >= 137 ? Visibility.Visible : Visibility.Collapsed;
            Find<TextBlock>("WelcomeHint").Visibility = room >= 112 ? Visibility.Visible : Visibility.Collapsed;
            Find<StackPanel>("Starters").Visibility = room >= 108 && !String.IsNullOrEmpty(preferences.ApiKey) &&
                draftImage == null && !preparingImage ? Visibility.Visible : Visibility.Collapsed;
        }

        private void StartDraft(string prefix)
        {
            // Change just the prefix inserted by a shortcut. Never discard or send the user's text.
            question.Select(0, starterPrefix == null ? 0 : starterPrefix.Length);
            question.SelectedText = prefix;
            starterPrefix = question.Text.Substring(0, question.Text.IndexOf('\n') + 1);
            question.CaretIndex = question.Text.Length;
            question.Focus();
        }

        private static SolidColorBrush BrushOf(string color)
        {
            var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(color);
            brush.Freeze();
            return brush;
        }

        internal void SetDesktopStatus(bool registered, Func<Hotkey, Action, bool> registerAndSave)
        {
            desktopAttached = true;
            shortcutRegistered = registered;
            applyShortcut = registerAndSave;
            UpdatePreferences();
        }

        private void UpdatePreferences()
        {
            bool configured = !String.IsNullOrEmpty(preferences.ApiKey);
            Find<TextBlock>("ModelName").Text = preferences.Model;
            Find<Button>("ModelButton").ToolTip = ApiEndpoint.Name(preferences.Endpoint) + "  ·  " +
                preferences.Model + "\nAPI、快捷键与窗口设置（Ctrl+,）";
            Find<System.Windows.Shapes.Ellipse>("ModelDot").Fill = BrushOf(configured ? "#53835D" : "#969C90");
            bool conflict = desktopAttached && !shortcutRegistered;
            string wakeHint = conflict ? "可从系统托盘打开窗口" : "按 " + preferences.Shortcut.Display + " 随时唤起";
            Find<TextBlock>("WelcomeHint").Text = configured ? wakeHint : "连接 OpenAI、DeepSeek 或其他兼容服务";
            Find<Button>("SetupButton").Visibility = configured ? Visibility.Collapsed : Visibility.Visible;
            string notice = conflict ? preferences.Shortcut.Display + " 无法注册。请在设置中更换快捷键，也可从托盘打开窗口。" : "";
            if (!String.IsNullOrEmpty(providerNotice))
                notice = notice.Length == 0 ? providerNotice : notice + "\n" + providerNotice;
            Find<TextBlock>("NoticeText").Text = notice;
            Find<Border>("Notice").Visibility = notice.Length != 0 ? Visibility.Visible : Visibility.Collapsed;
            bool globalUsesNewChat = shortcutRegistered && preferences.Shortcut.Modifiers == ModifierKeys.Control &&
                preferences.Shortcut.MainKey == Key.N;
            Find<Button>("NewButton").ToolTip = globalUsesNewChat ? "新对话" : "新对话（Ctrl+N）";
            Find<Button>("HistoryButton").ToolTip = shortcutRegistered && preferences.Shortcut.Modifiers == ModifierKeys.Control &&
                preferences.Shortcut.MainKey == Key.H ? "提问历史" : "提问历史（Ctrl+H）";
            FitWelcome();
        }

        private void UpdateComposer()
        {
            bool busy = current != null;
            FitWelcome();
            Find<TextBlock>("Placeholder").Visibility = question.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            send.IsEnabled = busy || (!preparingImage && (draftImage != null || !String.IsNullOrWhiteSpace(question.Text)));
            Find<System.Windows.Shapes.Path>("SendGlyph").Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
            Find<System.Windows.Shapes.Rectangle>("StopGlyph").Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            send.ToolTip = busy ? "停止生成" : "发送（Enter），换行（Shift+Enter）";
            AutomationProperties.SetName(send, busy ? "停止生成" : "发送问题");
            var hide = Find<Button>("HideButton");
            string hideLabel = preferences.OrbEnabled ? "收起为悬浮球" : "隐藏窗口";
            hide.ToolTip = hideLabel + (AnswerToDismiss() == null ? "（Esc）" : "（Esc），下次打开新对话");
            AutomationProperties.SetName(hide, hideLabel);
        }

        private async void QuestionKeyDown(object sender, KeyEventArgs args)
        {
            if (IsImagePasteGesture(args) && TryPasteImage()) { args.Handled = true; return; }
            if (args.Key != Key.Return || composing || Keyboard.Modifiers != ModifierKeys.None) return;
            args.Handled = true;
            if (current == null && !args.IsRepeat) await SubmitDraft();
        }

        private void WindowKeyDown(object sender, KeyEventArgs args)
        {
            if (composing || args.Key == Key.ImeProcessed) return;
            if (args.Key == Key.Escape)
            {
                args.Handled = true;
                CollapseToOrb();
            }
            else if (args.Key == Key.N && Keyboard.Modifiers == ModifierKeys.Control)
            {
                args.Handled = true;
                NewChat();
            }
            else if (args.Key == Key.H && Keyboard.Modifiers == ModifierKeys.Control)
            {
                args.Handled = true;
                if (!args.IsRepeat) ShowHistory();
            }
            else if (args.Key == Key.OemComma && Keyboard.Modifiers == ModifierKeys.Control)
            {
                args.Handled = true;
                if (!args.IsRepeat) Settings();
            }
        }

        private void NextWord()
        {
            var word = Find<TextBlock>("FooterWord");
            string entry = words.Next();
            int end = entry.IndexOf(' ');
            word.Inlines.Clear();
            word.Inlines.Add(new System.Windows.Documents.Run(entry.Substring(0, end)) {
                FontFamily = new FontFamily("Segoe UI Semibold"), Foreground = BrushOf("#315E48"), FontSize = 12 });
            word.Inlines.Add(new System.Windows.Documents.Run(entry.Substring(end)));
        }

        internal void CollapseToOrb()
        {
            if (queuedCollapse == null) HideAsOrb(AnswerToDismiss());
        }

        private ChatTurn AnswerToDismiss()
        {
            if (current != null || lastRetry != null || hasUnsavedAnswer ||
                question.Text.Length != 0 || draftImage != null || preparingImage || composing) return null;
            return latestCompleted;
        }

        internal void StartInOrb()
        {
            // Construct the hidden HWND to register the tray / hotkey without ever showing the panel.
            new WindowInteropHelper(this).EnsureHandle();
            ShowOrb();
        }

        private void ShowOrb()
        {
            if (!preferences.OrbEnabled) return;
            if (orb == null)
            {
                orb = new FloatingOrb(ShowPanel);
                orb.Closed += delegate { orb = null; };
            }
            orb.SetAnswerState(current == null ? FloatingOrb.AnswerState.Idle : FloatingOrb.AnswerState.Generating);
            orb.ShowOrb(this, preferences.OrbSize, preferences.OrbOpacity, preferences.HideOrbInFullscreen);
        }

        private void HideAsOrb(ChatTurn completedAnswer)
        {
            if (exiting || dialogOpen || !IsVisible) return;
            Hide();
            ShowOrb();
            if (completedAnswer != null && completedAnswer == AnswerToDismiss()) ClearConversation();
        }

        private void QueueCollapse(bool nativeMinimize)
        {
            if (exiting || dialogOpen || !IsVisible || queuedCollapse != null) return;
            // Capture the answer when Windows asks to hide. A stream may finish before dispatch.
            var completedAnswer = AnswerToDismiss();
            queuedCollapse = Dispatcher.BeginInvoke(new Action(delegate {
                queuedCollapse = null;
                if (!nativeMinimize || WindowState == WindowState.Minimized) HideAsOrb(completedAnswer);
            }));
        }

        private void CancelQueuedCollapse()
        {
            if (queuedCollapse == null) return;
            queuedCollapse.Abort();
            queuedCollapse = null;
        }

        protected override void OnStateChanged(EventArgs args)
        {
            base.OnStateChanged(args);
            if (WindowState == WindowState.Minimized) QueueCollapse(true);
            else { expandedState = WindowState; CancelQueuedCollapse(); }
        }

        internal void ShowPanel()
        {
            if (exiting) return;
            CancelQueuedCollapse();
            if (dialogOpen)
            {
                foreach (Window dialog in OwnedWindows) if (dialog.IsVisible) dialog.Activate();
                return;
            }
            if (WindowState == WindowState.Minimized) WindowState = expandedState;
            if (orb != null) orb.StopPresentation();
            if (!IsVisible) { NextWord(); Show(); }
            if (resumeStream != null) resumeStream();
            Activate();
            question.Focus();
            Keyboard.Focus(question);
        }

        internal void TogglePanel()
        {
            if (IsVisible && IsActive && !dialogOpen) CollapseToOrb();
            else ShowPanel();
        }

        internal void NewChat()
        {
            if (dialogOpen || exiting) return;
            CancelPending();
            ClearConversation();
            ShowPanel();
        }

        private void ClearConversation()
        {
            lastRetry = null;
            latestCompleted = null;
            providerNotice = null;
            hasUnsavedAnswer = false;
            history.Clear();
            favoriteButtons.Clear();
            starterPrefix = null;
            messages.Children.Clear();
            question.Clear();
            ClearDraftImage();
            Find<StackPanel>("Welcome").Visibility = Visibility.Visible;
            UpdatePreferences();
            UpdateComposer();
        }

        internal void Settings()
        {
            if (dialogOpen || exiting) { ShowPanel(); return; }
            ShowPanel();
            dialogOpen = true;
            try
            {
                var updated = Preferences.Edit(this, preferences, ApplySettings);
                if (updated != null) UsePreferences(updated);
            }
            finally { dialogOpen = false; question.Focus(); }
        }

        private void UsePreferences(Preferences updated)
        {
            if (draftImage != null && !preparingImage && (preferences.Endpoint != updated.Endpoint ||
                preferences.Model != updated.Model)) ImageFeedback(null);
            if (preferences.Endpoint != updated.Endpoint)
            {
                // Keep the visible transcript and draft, but never send them implicitly to a new destination.
                providerRevision++;
                history.Clear();
                HideRetry();
                if (messages.Children.Count > 0 || question.Text.Length != 0 || draftImage != null || preparingImage)
                    providerNotice = "下一条将发往 " + ApiEndpoint.Name(updated.Endpoint) + "，不会附带先前的问答。";
            }
            preferences = updated;
            UpdatePreferences();
            UpdateComposer();
        }

        private void ShowHistory()
        {
            if (dialogOpen || exiting) { ShowPanel(); return; }
            ShowPanel();
            dialogOpen = true;
            try { HistoryWindow.Show(this, archive, delegate(string id) {
                Button button;
                if (favoriteButtons.TryGetValue(id, out button)) RefreshFavorite(id, button);
            }); }
            finally { dialogOpen = false; question.Focus(); }
        }

        private bool ApplySettings(Hotkey shortcut, Action persist)
        {
            if (applyShortcut == null) { persist(); return true; }
            if (applyShortcut(shortcut, persist)) { shortcutRegistered = true; return true; }
            // An unavailable shortcut from startup must not block edits to the API key.
            if (!shortcutRegistered && shortcut.Serialize() == preferences.Shortcut.Serialize())
            {
                persist();
                return true;
            }
            return false;
        }

        internal void Quit()
        {
            if (exiting) return;
            exiting = true;
            CancelPending();
            Close();
        }

        private void CancelPending()
        {
            var previous = current;
            current = null;
            resumeStream = null;
            if (previous != null) previous.Cancel();
            if (saveInterrupted != null) { saveInterrupted(); saveInterrupted = null; }
        }

        protected override void OnClosed(EventArgs args)
        {
            if (orb != null) orb.Close();
            base.OnClosed(args);
        }

        protected override void OnClosing(CancelEventArgs args)
        {
            base.OnClosing(args);
            if (!exiting && desktopAttached)
            {
                args.Cancel = true;
                QueueCollapse(false);
            }
        }

        private async Task SubmitDraft()
        {
            string prompt = question.Text.Trim();
            if (current != null || preparingImage || (prompt.Length == 0 && draftImage == null)) return;
            if (String.IsNullOrWhiteSpace(preferences.ApiKey)) { Settings(); return; }
            if (!AcceptsPicture(draftImage)) return;
            if (prompt.Length == 0) prompt = "请解读这张图片。";
            var image = draftImage;
            ClearDraftImage();
            question.Clear();
            await Ask(prompt, true, null, image);
        }

        private bool AcceptsPicture(AttachedImage picture)
        {
            if (picture == null || preferences.Endpoint != ApiEndpoint.DeepSeek ||
                !String.Equals(preferences.Model, "deepseek-v4-pro", StringComparison.OrdinalIgnoreCase)) return true;
            ImageFeedback("deepseek-v4-pro 仅支持文字。请切换到 deepseek-flash，或移除图片再发送。");
            return false;
        }

        private TextBox MessageText(string value)
        {
            return new TextBox {
                Style = (Style)view.FindResource("QuietTextBox"), IsReadOnly = true, IsReadOnlyCaretVisible = false,
                IsTabStop = false, IsUndoEnabled = false, Text = value, FontSize = 15, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, AcceptsReturn = true
            };
        }

        private void AddQuestion(string text, AttachedImage picture, string id)
        {
            var box = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(32, 0, 0, 18) };
            if (picture != null)
            {
                var thumbnail = new Image { Source = picture.Preview, MaxWidth = 160, MaxHeight = 95,
                    Stretch = Stretch.Uniform, StretchDirection = System.Windows.Controls.StretchDirection.DownOnly,
                    HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,0,0,4) };
                AutomationProperties.SetName(thumbnail, "已发送的图片");
                box.Children.Add(SentPictureButton(thumbnail, id));
            }
            var body = MessageText(text);
            AutomationProperties.SetName(body, "你的问题");
            box.Children.Add(new Border { Child = body, Background = BrushOf("#E1EFE6"),
                Padding = new Thickness(13,9,13,10), CornerRadius = new CornerRadius(14,4,14,14) });
            messages.Children.Add(box);
        }

        private Button ActionButton(string text)
        {
            return new Button { Content = text, FontSize = 12, Padding = new Thickness(6,4,6,4), Foreground = BrushOf("#49685A") };
        }

        private void RefreshFavorite(string id, Button button)
        {
            if (!archive.Contains(id)) { button.Visibility = Visibility.Collapsed; return; }
            bool saved = archive.IsFavorite(id);
            button.Content = saved ? "已收藏" : "收藏";
            button.Foreground = BrushOf(saved ? "#875F18" : "#49685A");
            button.ToolTip = saved ? "取消收藏" : "收藏到提问历史";
            AutomationProperties.SetName(button, saved ? "取消收藏" : "收藏回答");
            button.Visibility = Visibility.Visible;
        }

        private void AddFavorite(StackPanel actions, string id)
        {
            var button = ActionButton("");
            button.ContentTemplate = (DataTemplate)view.FindResource("StarLabel");
            button.Margin = new Thickness(5,0,0,0);
            favoriteButtons[id] = button;
            actions.Children.Add(button);
            RefreshFavorite(id, button);
            button.Click += delegate {
                bool saved = archive.SetFavorite(id, !archive.IsFavorite(id));
                RefreshFavorite(id, button);
                if (!saved && button.IsVisible)
                {
                    button.Content = "保存失败，重试";
                    button.ToolTip = "未能更新本机收藏，点击重试";
                }
            };
        }

        private void HideRetry()
        {
            if (lastRetry != null)
            {
                lastRetry.CommandParameter = null;
                lastRetry.Visibility = Visibility.Collapsed;
                lastRetry = null;
            }
        }

        private async Task Ask(string prompt, bool addQuestion, string previousId, AttachedImage picture)
        {
            if (current != null || exiting) return;
            HideRetry();
            latestCompleted = null;
            int targetRevision = providerRevision;
            string endpoint = preferences.Endpoint;
            if (providerNotice != null)
            {
                providerNotice = null;
                UpdatePreferences();
                if (messages.Children.Count > 0)
                    messages.Children.Add(new TextBlock { Text = "新对话  ·  " + ApiEndpoint.Name(endpoint),
                        TextTrimming = TextTrimming.CharacterEllipsis, Foreground = BrushOf("#567467"), FontSize = 12,
                        TextAlignment = TextAlignment.Center, Margin = new Thickness(0,4,0,14) });
            }
            Find<StackPanel>("Welcome").Visibility = Visibility.Collapsed;
            string id = previousId ?? QuestionArchive.NewId();
            if (addQuestion) AddQuestion(prompt, picture, id);
            var turn = new ChatTurn("user", prompt);
            var context = new List<ChatTurn>(history);
            context.Add(picture == null ? turn : new ChatTurn("user", prompt,
                "data:" + picture.MimeType + ";base64," + Convert.ToBase64String(picture.Bytes)));
            var token = new CancellationTokenSource();
            current = token;
            UpdateComposer();
            var section = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
            var heading = new DockPanel();
            var count = new TextBlock { FontSize = 11.5, Foreground = BrushOf("#607569"), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(count, Dock.Right);
            heading.Children.Add(count);
            heading.Children.Add(new System.Windows.Shapes.Path {
                Width = 17, Height = 17, Stretch = Stretch.Uniform, Fill = BrushOf("#297257"),
                Data = Geometry.Parse("M7,2 Q8,9 14,10 Q8,11 7,18 Q6,11 0,10 Q6,9 7,2 Z M14,0 Q14.5,3 18,4 Q14.5,4.5 14,8 Q13.5,4.5 10,4 Q13.5,3 14,0 Z")
            });
            heading.Children.Add(new TextBlock { Text = "Quick AI", ToolTip = ApiEndpoint.Name(endpoint) + "  ·  " + preferences.Model,
                FontFamily = new FontFamily("Segoe UI Semibold"),
                Margin = new Thickness(6,0,0,0), Foreground = BrushOf("#205442"), FontSize = 13.5 });
            section.Children.Add(heading);
            var answer = new MarkdownAnswer();
            AutomationProperties.SetName(answer, "AI 回答");
            answer.Margin = new Thickness(-3,7,-2,2);
            answer.Visibility = Visibility.Collapsed;
            section.Children.Add(answer);
            var status = new TextBlock { Text = "正在回答…", Foreground = BrushOf("#637162"),
                TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0,4,0,3) };
            section.Children.Add(status);
            var usage = new TextBlock { FontSize = 11, Foreground = BrushOf("#637162"), Visibility = Visibility.Collapsed,
                ToolTip = "本次请求总用量，含图片、前文和模型输出" };
            if (picture != null) section.Children.Add(usage);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-5,0,0,0) };
            section.Children.Add(actions);
            var copy = ActionButton("复制回答");
            copy.ContentTemplate = (DataTemplate)view.FindResource("CopyLabel");
            copy.ToolTip = "复制原始 Markdown 和公式";
            copy.Visibility = Visibility.Collapsed;
            copy.Click += delegate {
                try { Clipboard.SetText(answer.SourceText); copy.ToolTip = "已复制 Markdown 原文"; copy.Content = "已复制"; }
                catch (System.Runtime.InteropServices.ExternalException) { copy.Content = "复制失败，请重试"; }
            };
            actions.Children.Add(copy);
            messages.Children.Add(section);
            scroll.UpdateLayout();
            scroll.ScrollToEnd();
            question.Focus();

            // Batch tokens and leave the dispatcher time for scrolling even as a large table grows.
            var pending = new StringBuilder();
            var guard = new object();
            string model = preferences.Model;
            if (archive != null)
            {
                archive.Save(id, model, prompt, "", "未完成", picture == null ? null : picture.Bytes);
                saveInterrupted = delegate {
                    string tail;
                    lock (guard) tail = pending.ToString();
                    archive.Save(id, model, prompt, answer.SourceText + tail, "已停止", picture == null ? null : picture.Bytes);
                };
            }
            var timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) {
                Interval = TimeSpan.FromMilliseconds(60)
            };
            Action flush = delegate {
                timer.Stop();
                if (current != token || !IsVisible) return;
                string chunk;
                lock (guard) { if (pending.Length == 0) return; chunk = pending.ToString(); pending.Clear(); }
                bool follow = scroll.ScrollableHeight - scroll.VerticalOffset < 32;
                answer.Visibility = Visibility.Visible;
                status.Visibility = Visibility.Collapsed;
                var renderTime = System.Diagnostics.Stopwatch.StartNew();
                answer.AppendMarkdown(chunk);
                if (follow) { scroll.UpdateLayout(); scroll.ScrollToEnd(); }
                timer.Interval = TimeSpan.FromMilliseconds(Math.Min(500, Math.Max(60, renderTime.Elapsed.TotalMilliseconds * 4)));
            };
            // The first delta is shown immediately. No polling while the server is idle or the panel is hidden.
            Action schedule = delegate {
                if (current != token || !IsVisible || timer.IsEnabled) return;
                if (answer.HasText) timer.Start();
                else flush();
            };
            resumeStream = flush;
            timer.Tick += delegate { flush(); };
            string failure = null;
            int inputTokens = -1, outputTokens = -1;
            try
            {
                await stream(endpoint, preferences.ApiKey, model, context,
                    delegate(string chunk) {
                        bool first;
                        lock (guard) { first = pending.Length == 0; pending.Append(chunk); }
                        if (first && !Dispatcher.HasShutdownStarted)
                            Dispatcher.BeginInvoke(DispatcherPriority.Background, schedule);
                    }, token.Token,
                    delegate(int input, int output) { inputTokens = input; outputTokens = output; });
                token.Token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) { failure = "已停止。本轮未加入后续对话。"; }
            catch (Exception error) { failure = error.Message; }
            finally
            {
                timer.Stop();
                if (current == token)
                {
                    resumeStream = null;
                    bool follow = scroll.ScrollableHeight - scroll.VerticalOffset < 32;
                    string tail;
                    lock (guard) { tail = pending.ToString(); pending.Clear(); }
                    string markdown = answer.CompleteWithTail(tail);
                    if (answer.HasText) answer.Visibility = Visibility.Visible;
                    if (failure == null)
                    {
                        if (String.IsNullOrWhiteSpace(markdown)) failure = "这次没有返回可显示的文字。";
                        else
                        {
                            latestCompleted = new ChatTurn("assistant", markdown);
                            if (targetRevision == providerRevision) { history.Add(turn); history.Add(latestCompleted); }
                        }
                    }
                    bool saved = archive == null || archive.Save(id, model, prompt, markdown,
                            failure == null ? "已回答" : token.IsCancellationRequested ? "已停止" : failure,
                            picture == null ? null : picture.Bytes);
                    if (!saved)
                    {
                        hasUnsavedAnswer = true;
                        section.Children.Add(new TextBlock { Text = "本次问答未能写入历史，请在退出前复制需要的内容。",
                            TextWrapping = TextWrapping.Wrap, Foreground = BrushOf("#965D1F"), FontSize = 12 });
                    }
                    if (inputTokens >= 0 && outputTokens >= 0)
                    {
                        string detail = String.Format("本次用量  ·  输入 {0:N0} / 输出 {1:N0} token", inputTokens, outputTokens);
                        if (picture == null)
                        {
                            count.Text = String.Format("{0:N0} tokens", (long)inputTokens + outputTokens);
                            count.ToolTip = detail;
                        }
                        else { usage.Text = detail; usage.Visibility = Visibility.Visible; }
                    }
                    saveInterrupted = null;
                    current = null;
                    if (!IsVisible && orb != null)
                        orb.SetAnswerState(failure == null ? FloatingOrb.AnswerState.Ready : FloatingOrb.AnswerState.Interrupted);
                    status.Visibility = failure == null ? Visibility.Collapsed : Visibility.Visible;
                    if (failure != null)
                    {
                        status.Text = failure;
                        status.Foreground = BrushOf("#925024");
                    }
                    if (failure != null && targetRevision == providerRevision)
                    {
                        var retry = ActionButton("重新回答");
                        retry.CommandParameter = picture;
                        retry.Click += async delegate {
                            if (String.IsNullOrWhiteSpace(preferences.ApiKey)) { Settings(); return; }
                            if (current != null || exiting || lastRetry != retry || targetRevision != providerRevision) return;
                            if (!AcceptsPicture(retry.CommandParameter as AttachedImage)) return;
                            if (!preparingImage) ImageFeedback(null);
                            messages.Children.Remove(section);
                            await Ask(prompt, false, id, retry.CommandParameter as AttachedImage);
                        };
                        actions.Children.Add(retry);
                        if (picture != null) retry.ToolTip = "重新发送本题和图片，按新请求计费";
                        lastRetry = retry;
                    }
                    if (answer.HasText) copy.Visibility = Visibility.Visible;
                    if (failure == null && archive != null && saved) AddFavorite(actions, id);
                    UpdateComposer();
                    if (follow) { scroll.UpdateLayout(); scroll.ScrollToEnd(); }
                }
                picture = null;
                token.Dispose();
            }
        }
    }
}
