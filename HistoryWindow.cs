using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace QuickAI
{
    internal static class HistoryWindow
    {
        internal static void Show(Window owner, QuestionArchive archive, Action<string> recordChanged = null)
        {
            new Reader(owner, archive, recordChanged).Show();
        }

        private sealed class Reader
        {
            private const int PageSize = 25;
            private readonly Window dialog;
            private readonly QuestionArchive archive;
            private readonly Action<string> recordChanged;
            private readonly StackPanel rows;
            private readonly TextBlock notice, count;
            private readonly TextBox search;
            private readonly Button clearSearch, copyDetail;
            private readonly ScrollViewer listScroll, detailScroll;
            private readonly Button back, previous, next, deleteDetail, favoriteDetail;
            private readonly CheckBox favoritesOnly;
            private readonly Dictionary<string,Button> rowStars = new Dictionary<string,Button>();
            private string[] ids = new string[0];
            private int page;
            private volatile int revision;
            private readonly int[] savedPages = new int[2];
            private readonly double[] savedOffsets = new double[2];
            private int activeFilter;
            private double detailOffset;
            // Only completed answers are stable. Keep this bounded cache in memory for this dialog only.
            private readonly Dictionary<string, ArchivedQuestion> searchCache = new Dictionary<string, ArchivedQuestion>();
            private int cachedChars;
            private Button selected, firstEntry;
            private string listNotice;
            private ArchivedQuestion currentDetail;
            private bool changing;

            internal Reader(Window owner, QuestionArchive archive, Action<string> recordChanged)
            {
                this.archive = archive;
                this.recordChanged = recordChanged;
                dialog = (Window)XamlReader.Parse(Layout);
                Rect area = SystemParameters.WorkArea;
                dialog.Width = Math.Min(540, area.Width);
                dialog.Height = Math.Min(580, area.Height);
                dialog.MinWidth = Math.Min(330, area.Width);
                dialog.MinHeight = Math.Min(270, area.Height);
                if (owner != null)
                {
                    dialog.Owner = owner;
                    var view = owner.Content as FrameworkElement;
                    var style = view == null ? null : view.TryFindResource(typeof(ScrollBar)) as Style;
                    if (style != null) dialog.Resources[typeof(ScrollBar)] = style;
                }
                else dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                rows = Find<StackPanel>("Entries");
                notice = Find<TextBlock>("Notice");
                count = Find<TextBlock>("Count");
                search = Find<TextBox>("Search");
                clearSearch = Find<Button>("ClearSearch");
                copyDetail = Find<Button>("CopyDetail");
                back = Find<Button>("Back");
                deleteDetail = Find<Button>("DeleteDetail");
                favoriteDetail = Find<Button>("FavoriteDetail");
                favoritesOnly = Find<CheckBox>("FavoritesOnly");
                previous = Find<Button>("Previous");
                next = Find<Button>("Next");
                listScroll = Find<ScrollViewer>("ListScroll");
                detailScroll = Find<ScrollViewer>("DetailScroll");
                clearSearch.Click += delegate { search.Clear(); search.Focus(); };
                search.TextChanged += async delegate {
                    clearSearch.Visibility = search.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                    savedPages[0] = savedPages[1] = 0;
                    savedOffsets[0] = savedOffsets[1] = 0;
                    await LoadPage(0, true, 0, true);
                };
                search.PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
                    if (e.Key != Key.Enter || !rows.IsEnabled || firstEntry == null) return;
                    e.Handled = true;
                    firstEntry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                };
                back.Click += delegate { ShowList(); };
                copyDetail.Click += delegate {
                    if (currentDetail == null || String.IsNullOrEmpty(currentDetail.Answer)) return;
                    try { Clipboard.SetText(currentDetail.Answer); copyDetail.Content = "已复制"; }
                    catch (System.Runtime.InteropServices.ExternalException) { copyDetail.Content = "复制失败"; }
                };
                deleteDetail.Click += async delegate { if (currentDetail != null) await DeleteEntry(currentDetail); };
                favoriteDetail.Click += async delegate { if (currentDetail != null) await ToggleFavorite(currentDetail); };
                favoritesOnly.Checked += FavoriteFilterChanged;
                favoritesOnly.Unchecked += FavoriteFilterChanged;
                previous.Click += async delegate { if (page > 0) await LoadPage(page - 1, false); };
                next.Click += async delegate { if ((page + 1) * PageSize < ids.Length) await LoadPage(page + 1, false); };
                dialog.Loaded += async delegate {
                    search.Focus();
                    await LoadPage(0, true);
                };
                dialog.Closed += delegate { revision++; lock (searchCache) searchCache.Clear(); };
                dialog.PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
                    if (e.Key == Key.Escape)
                    {
                        e.Handled = true;
                        if (changing) return;
                        if (detailScroll.IsVisible) ShowList();
                        else if (search.Text.Length > 0) { search.Clear(); search.Focus(); }
                        else dialog.Close();
                    }
                    if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && !changing)
                    {
                        e.Handled = true;
                        if (detailScroll.IsVisible) ShowList();
                        search.Focus();
                        search.SelectAll();
                    }
                };
                detailScroll.PreviewMouseWheel += delegate(object sender, MouseWheelEventArgs e) {
                    int lines = SystemParameters.WheelScrollLines;
                    double step = lines < 0 ? detailScroll.ViewportHeight : 18 * lines;
                    detailScroll.ScrollToVerticalOffset(detailScroll.VerticalOffset - e.Delta / 120.0 * step);
                    e.Handled = true;
                };
            }

            internal void Show() { dialog.ShowDialog(); }

            private T Find<T>(string name) where T : FrameworkElement { return (T)dialog.FindName(name); }

            private async void FavoriteFilterChanged(object sender, RoutedEventArgs e)
            {
                if (rows.IsEnabled)
                {
                    savedPages[activeFilter] = page;
                    savedOffsets[activeFilter] = listScroll.VerticalOffset;
                }
                activeFilter = favoritesOnly.IsChecked == true ? 1 : 0;
                await LoadPage(savedPages[activeFilter], true, savedOffsets[activeFilter]);
            }

            private void SetNotice(string value)
            {
                bool empty = rows.Children.Count == 0 && !String.IsNullOrEmpty(value) && detailScroll.Visibility == Visibility.Collapsed;
                notice.Text = value;
                notice.Visibility = String.IsNullOrEmpty(value) || empty ? Visibility.Collapsed : Visibility.Visible;
                Find<StackPanel>("EmptyState").Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            }

            private ArchivedQuestion SearchRecord(string id, int version)
            {
                ArchivedQuestion entry;
                lock (searchCache)
                    if (searchCache.TryGetValue(id, out entry)) return entry;
                entry = archive.ReadSearchText(id);
                if (entry == null || entry.Status != "已回答") return entry;
                int size = entry.Prompt.Length + entry.Answer.Length + entry.Model.Length;
                lock (searchCache)
                {
                    if (version == revision && searchCache.Count < 4096 && cachedChars + size <= 4 * 1024 * 1024)
                    {
                        cachedChars += size;
                        searchCache[id] = entry;
                    }
                }
                return entry;
            }

            // Scanning runs off the dispatcher. A superseded query stops before the next file.
            private string[] SearchFiles(bool favorites, string query, int version)
            {
                string[] files = archive.FilesNewestFirst(favorites);
                if (query.Length == 0) return files;
                var matches = new List<string>();
                foreach (string id in files)
                {
                    if (version != revision) break;
                    ArchivedQuestion entry = SearchRecord(id, version);
                    if (entry != null && (entry.Prompt.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        entry.Answer.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        entry.Model.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0))
                        matches.Add(id);
                }
                return matches.ToArray();
            }

            // A row outlives the scan. Never pin an entire large answer through its buttons.
            private ArchivedQuestion SearchRow(string id, string query, int version)
            {
                var item = SearchRecord(id, version);
                if (item == null) return null;
                int hit = item.Prompt.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ? -1 :
                    item.Answer.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                return new ArchivedQuestion {
                    Id = item.Id, DateUtc = item.DateUtc, Model = item.Model, Prompt = item.Prompt,
                    Status = item.Status, HasImage = item.HasImage, IsFavorite = item.IsFavorite,
                    Answer = hit < 0 ? null : Excerpt(item.Answer, hit)
                };
            }

            private async Task LoadPage(int requestedPage, bool initialize, double offset = 0, bool typed = false)
            {
                int version = ++revision;
                string query = search.Text.Trim();
                previous.IsEnabled = next.IsEnabled = false;
                rows.IsEnabled = false;
                count.Text = query.Length > 0 ? "搜索中…" : "读取中…";
                SetNotice(null);
                try
                {
                    bool favorites = favoritesOnly.IsChecked == true;
                    if (typed && query.Length != 0)
                    {
                        await Task.Delay(180);
                        if (version != revision) return;
                    }
                    if (initialize)
                    {
                        string[] found = archive == null ? new string[0] :
                            await Task.Run(() => SearchFiles(favorites, query, version));
                        if (version != revision) return;
                        ids = found;
                    }
                    requestedPage = Math.Max(0, Math.Min(requestedPage, Math.Max(0, ids.Length - 1) / PageSize));
                    int start = requestedPage * PageSize;
                    int end = Math.Min(start + PageSize, ids.Length);
                    string[] pageIds = ids;
                    var items = await Task.Run(delegate {
                        var read = new List<ArchivedQuestion>();
                        for (int i = start; i < end && version == revision; i++)
                        {
                            var entry = query.Length == 0 ? archive.ReadSummary(pageIds[i]) :
                                SearchRow(pageIds[i], query, version);
                            if (entry != null) read.Add(entry);
                        }
                        return read;
                    });
                    if (version != revision) return;
                    page = requestedPage;
                    selected = firstEntry = null;
                    rowStars.Clear();
                    rows.Children.Clear();
                    foreach (var entry in items) AddEntry(entry, query);
                    int pages = (ids.Length + PageSize - 1) / PageSize;
                    previous.IsEnabled = page > 0;
                    next.IsEnabled = page + 1 < pages;
                    Find<TextBlock>("Page").Text = pages > 0 ? (page + 1) + " / " + pages : "";
                    Find<Grid>("Pagination").Visibility = pages > 1 ? Visibility.Visible : Visibility.Collapsed;
                    count.Text = ids.Length > 0 ? ids.Length + " 条" : "";
                    string problem = archive == null ? null : archive.Problem;
                    if (String.IsNullOrEmpty(problem) && items.Count < end - start) problem = "本页有记录暂时无法读取。";
                    if (String.IsNullOrEmpty(problem) && ids.Length == 0)
                        problem = query.Length > 0 ? (favorites ? "收藏中没有匹配的问答。" : "没有匹配的问答，试试其他关键词。") :
                            favorites ? "还没有收藏的记录。" : "还没有提问记录。";
                    listNotice = problem;
                    SetNotice(listNotice);
                    // Measure the new rows and apply the requested offset before accepting row actions.
                    listScroll.ScrollToVerticalOffset(offset);
                    if (offset != 0 || listScroll.VerticalOffset != 0) listScroll.UpdateLayout();
                }
                catch (IOException) { if (version == revision) SetNotice("暂时无法读取提问记录。"); }
                catch (UnauthorizedAccessException) { if (version == revision) SetNotice("当前账户无法读取提问记录。"); }
                finally { if (version == revision) rows.IsEnabled = true; }
            }

            private static string Date(ArchivedQuestion entry, bool compact = false)
            {
                DateTime date = entry.DateUtc.ToLocalTime();
                if (compact)
                {
                    DateTime today = DateTime.Today;
                    if (date.Date == today) return "今天  " + date.ToString("HH:mm", CultureInfo.InvariantCulture);
                    if (date.Date == today.AddDays(-1)) return "昨天  " + date.ToString("HH:mm", CultureInfo.InvariantCulture);
                }
                return date.ToString("yyyy-MM-dd  HH:mm", CultureInfo.InvariantCulture);
            }

            private static string Excerpt(string text, int match)
            {
                int start = Math.Max(0, match - 12);
                if (start > 0 && Char.IsLowSurrogate(text[start])) start--;
                int end = Math.Min(text.Length, start + 140);
                if (end < text.Length && Char.IsHighSurrogate(text[end - 1])) end--;
                return (start > 0 ? "…" : "") + text.Substring(start, end - start).Replace('\n',' ').Replace('\r',' ').Trim() +
                    (end < text.Length ? "…" : "");
            }

            private void Highlight(TextBlock label, string query)
            {
                if (query.Length == 0) return;
                string text = label.Text;
                int hit = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                if (hit < 0) return;
                label.Inlines.Clear();
                label.Inlines.Add(new Run(text.Substring(0, hit)));
                label.Inlines.Add(new Run(text.Substring(hit, query.Length)) {
                    Background = (Brush)dialog.Resources["Highlight"], Foreground = (Brush)dialog.Resources["Accent"]
                });
                label.Inlines.Add(new Run(text.Substring(hit + query.Length)));
            }

            private void AddEntry(ArchivedQuestion entry, string query)
            {
                string id = entry.Id;
                int match = entry.Prompt.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                string prompt = Excerpt(entry.Prompt, match);
                if (entry.HasImage && prompt.Length == 0) prompt = "图片提问";
                var title = new TextBlock { Text = prompt, FontSize = 15, FontWeight = FontWeights.Medium,
                    TextTrimming = TextTrimming.CharacterEllipsis };
                Highlight(title, query);
                string metaText = Date(entry, true) + "   ·   " + entry.Model;
                if (entry.HasImage) metaText += "   ·   含图";
                if (!String.IsNullOrEmpty(entry.Status) && entry.Status != "已回答") metaText += "   ·   " + entry.Status;
                var meta = new TextBlock { Text = metaText, FontSize = 12, Foreground = (Brush)dialog.Resources["Muted"],
                    Margin = new Thickness(0,4,0,0), TextTrimming = TextTrimming.CharacterEllipsis };
                Highlight(meta, query);
                var pair = new StackPanel();
                pair.Children.Add(title);
                if (entry.Answer != null)
                {
                    var snippet = new TextBlock { Text = entry.Answer, FontSize = 13,
                        Margin = new Thickness(0,3,0,0), Foreground = (Brush)dialog.Resources["Accent"],
                        TextTrimming = TextTrimming.CharacterEllipsis };
                    Highlight(snippet, query);
                    pair.Children.Add(snippet);
                }
                pair.Children.Add(meta);
                var button = new Button { Name = "OpenRow", Content = pair, Style = (Style)dialog.Resources["Entry"], Cursor = Cursors.Hand };
                if (firstEntry == null) firstEntry = button;
                AutomationProperties.SetName(button, prompt);
                button.Click += async delegate { selected = button; await OpenEntry(id); };
                var remove = new Button { Name = "DeleteRow", Content = "删除", Style = (Style)dialog.Resources["DeleteAction"],
                    ToolTip = "删除这条历史记录", VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(remove, "删除历史记录：" + prompt);
                remove.Click += async delegate { await DeleteEntry(entry); };
                var star = new Button { Name = "FavoriteRow", Tag = entry, Style = (Style)dialog.Resources["StarAction"],
                    VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetAutomationId(star, "FavoriteEntry");
                SetStar(star,entry.IsFavorite,false);
                star.Click += async delegate { await ToggleFavorite(entry); };
                rowStars[id] = star;
                var row = new DockPanel { Style = (Style)dialog.Resources["HistoryRow"] };
                DockPanel.SetDock(remove,Dock.Right);
                row.Children.Add(remove);
                DockPanel.SetDock(star,Dock.Right);
                row.Children.Add(star);
                row.Children.Add(button);
                rows.Children.Add(row);
            }

            private bool ConfirmDelete(ArchivedQuestion entry)
            {
                var confirm = (Window)XamlReader.Parse(ConfirmLayout);
                confirm.Owner = dialog;
                confirm.Resources.MergedDictionaries.Add(dialog.Resources);
                confirm.MaxWidth = SystemParameters.WorkArea.Width;
                confirm.MaxHeight = SystemParameters.WorkArea.Height;
                var subject = (TextBox)confirm.FindName("TargetQuestion");
                subject.Text = String.IsNullOrWhiteSpace(entry.Prompt) ? (entry.HasImage ? "图片提问" : "无文字提问") : entry.Prompt;
                ((TextBlock)confirm.FindName("TargetInfo")).Text = Date(entry) + "   ·   " + entry.Model;
                ((TextBlock)confirm.FindName("DeleteEffect")).Text = entry.HasImage ?
                    "问题、回答和所附图片将一起删除，无法恢复。" : "问题和回答将一起删除，无法恢复。";
                var cancel = (Button)confirm.FindName("CancelDelete");
                cancel.Click += delegate { confirm.DialogResult = false; };
                ((Button)confirm.FindName("ConfirmDelete")).Click += delegate { confirm.DialogResult = true; };
                confirm.ContentRendered += delegate { cancel.Focus(); };
                return confirm.ShowDialog() == true;
            }

            private async Task DeleteEntry(ArchivedQuestion entry)
            {
                if (changing || !ConfirmDelete(entry)) return;
                if (!await ApplyChange(entry.Id, () => archive.Delete(entry.Id), "正在删除…",
                        "删除失败。请检查历史目录的写入权限或文件占用情况，再点「删除」重试。")) return;
                await RemoveFromResults(entry.Id);
            }

            private async Task RemoveFromResults(string id)
            {
                double offset = detailScroll.IsVisible ? detailOffset : listScroll.VerticalOffset;
                if (detailScroll.IsVisible) ShowList();
                // The current result set is already sorted and filtered. No second full-text scan.
                ids = Array.FindAll(ids, item => !String.Equals(item, id, StringComparison.OrdinalIgnoreCase));
                await LoadPage(page, false, offset);
            }

            private static void SetStar(Button button, bool favorite, bool detail)
            {
                button.Content = detail ? (favorite ? "★ 已收藏" : "☆ 收藏") : (favorite ? "★" : "☆");
                string label = favorite ? "取消收藏" : "加入收藏";
                button.ToolTip = label;
                AutomationProperties.SetName(button, label);
            }

            private async Task ToggleFavorite(ArchivedQuestion entry)
            {
                bool value = !entry.IsFavorite;
                if (!await ApplyChange(entry.Id, () => archive.SetFavorite(entry.Id, value), "正在更新收藏…",
                        "收藏状态未能保存。请再点星标重试。")) return;
                entry.IsFavorite = value;
                if (!value && favoritesOnly.IsChecked == true)
                {
                    await RemoveFromResults(entry.Id);
                    return;
                }
                Button rowStar;
                if (rowStars.TryGetValue(entry.Id,out rowStar))
                {
                    ((ArchivedQuestion)rowStar.Tag).IsFavorite = value;
                    SetStar(rowStar,value,false);
                }
                if (currentDetail != null && currentDetail.Id == entry.Id)
                {
                    currentDetail.IsFavorite = value;
                    SetStar(favoriteDetail,value,true);
                }
                SetNotice(currentDetail == null ? listNotice : null);
            }

            private async Task<bool> ApplyChange(string id, Func<bool> write, string pending, string failure)
            {
                if (changing) return false;
                changing = true;
                int version = ++revision;
                var content = (FrameworkElement)dialog.Content;
                content.IsEnabled = false;
                SetNotice(pending);
                bool success;
                try { success = await Task.Run(write); }
                finally { changing = false; content.IsEnabled = true; }
                if (success && recordChanged != null) recordChanged(id);
                if (version != revision) return false;
                if (success)
                {
                    lock (searchCache)
                    {
                        ArchivedQuestion cached;
                        if (searchCache.TryGetValue(id, out cached))
                        {
                            cachedChars -= cached.Prompt.Length + cached.Answer.Length + cached.Model.Length;
                            searchCache.Remove(id);
                        }
                    }
                }
                if (!success) SetNotice(failure);
                return success;
            }

            private async Task OpenEntry(string id)
            {
                int version = ++revision;
                detailOffset = listScroll.VerticalOffset;
                Find<Grid>("ListPage").Visibility = Visibility.Collapsed;
                Find<DockPanel>("ListHeader").Visibility = Visibility.Collapsed;
                Find<DockPanel>("DetailHeader").Visibility = Visibility.Visible;
                Find<StackPanel>("Reading").Children.Clear();
                currentDetail = null;
                deleteDetail.Visibility = Visibility.Collapsed;
                favoriteDetail.Visibility = Visibility.Collapsed;
                copyDetail.Visibility = Visibility.Collapsed;
                detailScroll.Visibility = Visibility.Visible;
                back.Focus();
                SetNotice("正在读取问答…");
                ArchivedQuestion entry;
                BitmapSource picture = null;
                try
                {
                    entry = await Task.Run(delegate {
                        var record = archive.Read(id);
                        if (record != null && record.ImageBytes != null) picture = DecodePicture(record.ImageBytes);
                        return record;
                    });
                }
                catch (IOException) { entry = null; }
                catch (UnauthorizedAccessException) { entry = null; }
                if (version != revision) return;
                if (entry == null) { SetNotice("这条记录暂时无法读取。"); return; }
                currentDetail = entry;
                deleteDetail.Visibility = Visibility.Visible;
                favoriteDetail.Visibility = Visibility.Visible;
                copyDetail.Content = "复制回答";
                copyDetail.Visibility = String.IsNullOrEmpty(entry.Answer) ? Visibility.Collapsed : Visibility.Visible;
                SetStar(favoriteDetail,entry.IsFavorite,true);
                SetNotice(null);
                var reading = Find<StackPanel>("Reading");
                var info = new TextBlock { Text = Date(entry) + "   ·   " + entry.Model, FontSize = 12,
                    TextWrapping = TextWrapping.Wrap, Foreground = (Brush)dialog.Resources["Muted"] };
                reading.Children.Add(info);
                var question = new TextBox { Text = entry.Prompt ?? "", IsReadOnly = true, IsTabStop = false, IsUndoEnabled = false,
                    TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Padding = new Thickness(0), Background = Brushes.Transparent,
                    Foreground = (Brush)dialog.Resources["Ink"], FontSize = 18, FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0,6,0,18) };
                AutomationProperties.SetName(question, "完整问题");
                if (!String.IsNullOrWhiteSpace(entry.Prompt)) reading.Children.Add(question);
                if (entry.HasImage)
                {
                    if (picture == null)
                        reading.Children.Add(new TextBlock { Text = "这张图片暂时无法显示。", FontSize = 12,
                            Foreground = (Brush)dialog.Resources["Muted"], Margin = new Thickness(0,2,0,12) });
                    else AddPicture(reading, picture);
                }
                reading.Children.Add(new TextBlock { Text = "Quick AI", FontSize = 13, FontWeight = FontWeights.SemiBold,
                    Foreground = (Brush)dialog.Resources["Accent"], Margin = new Thickness(0,0,0,5) });
                if (!String.IsNullOrEmpty(entry.Answer))
                {
                    var answer = new MarkdownAnswer();
                    try { MarkdownBlocks.Render(answer.Document, entry.Answer); }
                    catch (ArgumentException) { PlainText(answer, entry.Answer); }
                    catch (InvalidOperationException) { PlainText(answer, entry.Answer); }
                    reading.Children.Add(answer);
                }
                if (String.IsNullOrEmpty(entry.Answer) || entry.Status != "已回答")
                    reading.Children.Add(new TextBlock { Text = !String.IsNullOrEmpty(entry.Status) ? entry.Status : "尚无回答。",
                        Margin = new Thickness(0,5,0,0), FontSize = 12, TextWrapping = TextWrapping.Wrap,
                        Foreground = (Brush)dialog.Resources["Muted"] });
                detailScroll.ScrollToHome();
            }

            private static BitmapSource DecodePicture(byte[] bytes)
            {
                try
                {
                    using (var stream = new MemoryStream(bytes, false))
                    {
                        var header = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                        if (header.Frames.Count == 0) return null;
                        int width = header.Frames[0].PixelWidth, height = header.Frames[0].PixelHeight;
                        if (width <= 0 || width > 1600 || height <= 0 || height > 1600) return null;
                        stream.Position = 0;
                        var bitmap = new BitmapImage();
                        bitmap.BeginInit();
                        bitmap.CacheOption = BitmapCacheOption.OnLoad;
                        bitmap.StreamSource = stream;
                        bitmap.EndInit();
                        bitmap.Freeze();
                        return bitmap;
                    }
                }
                catch (Exception error)
                {
                    if (error is IOException || error is FormatException || error is ArgumentException ||
                        error is NotSupportedException || error is InvalidOperationException ||
                        error is System.Runtime.InteropServices.COMException) return null;
                    throw;
                }
            }

            private void AddPicture(StackPanel reading, BitmapSource picture)
            {
                double scale = Math.Min(1.0, Math.Min(230.0 / picture.PixelWidth, 132.0 / picture.PixelHeight));
                var thumbnail = new Image { Source = picture, Stretch = Stretch.Uniform,
                    Width = picture.PixelWidth * scale, Height = picture.PixelHeight * scale };
                var open = new Button { Content = thumbnail, HorizontalAlignment = HorizontalAlignment.Left,
                    Padding = new Thickness(3), Margin = new Thickness(0,1,0,12), ToolTip = "查看大图" };
                AutomationProperties.SetName(open, "查看提问图片");
                open.Click += delegate { AttachedImage.ShowPreview(dialog, picture); };
                reading.Children.Add(open);
            }

            private static void PlainText(MarkdownAnswer answer, string source)
            {
                answer.Document.Blocks.Clear();
                answer.Document.Blocks.Add(new Paragraph(new Run(source)));
            }

            private void ShowList()
            {
                revision++;
                Find<DockPanel>("DetailHeader").Visibility = Visibility.Collapsed;
                Find<DockPanel>("ListHeader").Visibility = Visibility.Visible;
                currentDetail = null;
                detailScroll.Visibility = Visibility.Collapsed;
                Find<StackPanel>("Reading").Children.Clear();
                Find<Grid>("ListPage").Visibility = Visibility.Visible;
                SetNotice(listNotice);
                if (selected != null) selected.Focus();
                listScroll.ScrollToVerticalOffset(detailOffset);
            }
        }

        private const string ConfirmLayout = @"
<Window xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
        Title='删除历史记录' WindowStartupLocation='CenterOwner' ShowInTaskbar='False' Background='#F8F9F6'
        Width='386' SizeToContent='Height' ResizeMode='NoResize' Foreground='#20352D'
        FontFamily='Segoe UI, Microsoft YaHei UI' FontSize='14' Language='zh-CN' UseLayoutRounding='True'>
  <ScrollViewer VerticalScrollBarVisibility='Auto' HorizontalScrollBarVisibility='Disabled'>
    <StackPanel Margin='20,18'>
      <TextBlock Text='删除这条记录？' FontSize='20' FontWeight='SemiBold' Margin='0,0,0,12'/>
      <TextBox x:Name='TargetQuestion' AutomationProperties.Name='将删除的问题' IsReadOnly='True' IsTabStop='False'
               BorderThickness='0' Background='Transparent' Padding='0' TextWrapping='Wrap' MaxHeight='104' VerticalScrollBarVisibility='Auto'/>
      <TextBlock x:Name='TargetInfo' FontSize='12' Foreground='#5F7062' Margin='0,3,0,12' TextWrapping='Wrap'/>
      <TextBlock x:Name='DeleteEffect' FontSize='13' Foreground='#74463D' TextWrapping='Wrap'/>
      <StackPanel Orientation='Horizontal' HorizontalAlignment='Right' Margin='0,18,0,0'>
        <Button x:Name='CancelDelete' Content='取消' MinWidth='66' Height='32' IsDefault='True' IsCancel='True' Margin='0,0,8,0'/>
        <Button x:Name='ConfirmDelete' Content='删除' MinWidth='66' Height='32' Foreground='#823B30' Background='#F3E8E3'/>
      </StackPanel>
    </StackPanel>
  </ScrollViewer>
</Window>";

        private const string Layout = @"
<Window xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
        Title='Quick AI · 提问历史' WindowStartupLocation='CenterOwner' ShowInTaskbar='False' Background='#F8F9F6'
        Foreground='#20352D' FontFamily='Segoe UI, Microsoft YaHei UI' FontSize='14' Language='zh-CN'
        UseLayoutRounding='True' SnapsToDevicePixels='True' TextOptions.TextFormattingMode='Display'>
  <Window.Resources>
    <SolidColorBrush x:Key='Ink' Color='#20352D'/><SolidColorBrush x:Key='Accent' Color='#205442'/>
    <SolidColorBrush x:Key='Muted' Color='#62756B'/>
    <SolidColorBrush x:Key='Highlight' Color='#D9EFDD'/>
    <Style TargetType='Button'>
      <Setter Property='Background' Value='#EAF1EC'/><Setter Property='Foreground' Value='{StaticResource Accent}'/>
      <Setter Property='Padding' Value='9,5'/><Setter Property='Cursor' Value='Hand'/>
      <Setter Property='FontSize' Value='13'/>
      <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'>
        <Border x:Name='Frame' Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}'
                CornerRadius='7' BorderThickness='1' BorderBrush='Transparent'>
          <ContentPresenter VerticalAlignment='Center' HorizontalAlignment='Center'/>
        </Border>
        <ControlTemplate.Triggers>
          <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Frame' Property='Background' Value='#DDEAE2'/></Trigger>
          <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Frame' Property='BorderBrush' Value='#557F6C'/></Trigger>
          <Trigger Property='IsPressed' Value='True'><Setter TargetName='Frame' Property='Opacity' Value='0.72'/></Trigger>
          <Trigger Property='IsEnabled' Value='False'><Setter TargetName='Frame' Property='Opacity' Value='0.42'/></Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate></Setter.Value></Setter>
    </Style>
    <Style x:Key='DeleteAction' TargetType='Button' BasedOn='{StaticResource {x:Type Button}}'>
      <Setter Property='Foreground' Value='#728178'/><Setter Property='Background' Value='Transparent'/>
      <Setter Property='Padding' Value='7'/><Setter Property='Margin' Value='2,0,6,0'/>
      <Setter Property='ContentTemplate'><Setter.Value><DataTemplate>
        <Path Stroke='{Binding Foreground, RelativeSource={RelativeSource AncestorType=Button}}'
              StrokeThickness='1.3' StrokeLineJoin='Round' StrokeStartLineCap='Round' StrokeEndLineCap='Round'
              Data='M1,4 H15 M5,4 V2 Q5,1 6,1 H10 Q11,1 11,2 V4 M3,4 L4,14 Q4,15 5,15 H11 Q12,15 12,14 L13,4 M6.5,7 V12 M9.5,7 V12' Width='16' Height='16'/>
      </DataTemplate></Setter.Value></Setter>
      <Style.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter Property='Foreground' Value='#A4443C'/></Trigger></Style.Triggers>
    </Style>
    <Style x:Key='StarAction' TargetType='Button' BasedOn='{StaticResource {x:Type Button}}'>
      <Setter Property='Background' Value='Transparent'/><Setter Property='FontSize' Value='19'/>
      <Setter Property='Width' Value='32'/><Setter Property='Height' Value='32'/><Setter Property='FontFamily' Value='Segoe UI Symbol'/>
      <Setter Property='Foreground' Value='#728178'/><Setter Property='Padding' Value='0,0,0,2'/>
      <Style.Triggers><Trigger Property='Content' Value='★'><Setter Property='Foreground' Value='#AD711E'/></Trigger></Style.Triggers>
    </Style>
    <Style x:Key='HistoryRow' TargetType='DockPanel'>
      <Setter Property='Background' Value='Transparent'/>
      <Style.Triggers>
        <Trigger Property='IsMouseOver' Value='True'><Setter Property='Background' Value='#EFF5F0'/></Trigger>
        <Trigger Property='IsKeyboardFocusWithin' Value='True'><Setter Property='Background' Value='#EAF2ED'/></Trigger>
      </Style.Triggers>
    </Style>
    <Style x:Key='Entry' TargetType='Button'>
      <Setter Property='Foreground' Value='{StaticResource Ink}'/><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'>
        <Border Padding='13,11,5,11' Background='Transparent' BorderBrush='#E9EDE8' BorderThickness='0,0,0,1'>
          <ContentPresenter HorizontalAlignment='Stretch'/>
        </Border>
      </ControlTemplate></Setter.Value></Setter>
    </Style>
    <Style x:Key='Filter' TargetType='CheckBox'>
      <Setter Property='Cursor' Value='Hand'/><Setter Property='Foreground' Value='{StaticResource Accent}'/>
      <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='CheckBox'>
        <Border x:Name='Frame' CornerRadius='8' Padding='10,5' BorderThickness='1' BorderBrush='#D9E3DB' Background='White'>
          <StackPanel Orientation='Horizontal'>
            <Path x:Name='Star' Data='M8,1 L10.3,5.6 15.4,6.3 11.7,9.9 12.6,15 8,12.6 3.4,15 4.3,9.9 0.6,6.3 5.7,5.6 Z'
                Stroke='{TemplateBinding Foreground}' StrokeThickness='1.2' StrokeLineJoin='Round' Width='16' Height='16' VerticalAlignment='Center'/>
            <ContentPresenter Margin='6,0,0,0' VerticalAlignment='Center'/>
          </StackPanel>
        </Border>
        <ControlTemplate.Triggers>
          <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Frame' Property='Background' Value='#ECF3ED'/></Trigger>
          <Trigger Property='IsChecked' Value='True'>
            <Setter TargetName='Frame' Property='Background' Value='#DDEEE3'/>
            <Setter TargetName='Frame' Property='BorderBrush' Value='#B5D1BC'/>
            <Setter TargetName='Star' Property='Fill' Value='{StaticResource Accent}'/>
          </Trigger>
          <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Frame' Property='BorderBrush' Value='#557F6C'/></Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate></Setter.Value></Setter>
    </Style>
  </Window.Resources>
  <Grid Margin='18,15,18,15'>
    <Grid.RowDefinitions>
      <RowDefinition Height='Auto'/><RowDefinition Height='Auto'/><RowDefinition Height='*'/>
    </Grid.RowDefinitions>
    <DockPanel x:Name='ListHeader' Margin='0,0,0,13'>
      <CheckBox x:Name='FavoritesOnly' Style='{StaticResource Filter}' DockPanel.Dock='Right' Content='只看收藏'
                VerticalAlignment='Center' FontSize='13' ToolTip='只显示已收藏的问答'/>
      <TextBlock Text='提问历史' FontSize='22' FontWeight='SemiBold' VerticalAlignment='Center'/>
      <TextBlock x:Name='Count' VerticalAlignment='Center' FontSize='13' Foreground='{StaticResource Muted}' Margin='10,3,0,0'
                 TextTrimming='CharacterEllipsis'/>
    </DockPanel>
    <DockPanel x:Name='DetailHeader' LastChildFill='False' Visibility='Collapsed' Margin='0,0,0,12'>
      <Button x:Name='Back' Background='Transparent' Padding='5,5' AutomationProperties.Name='返回历史列表' ToolTip='返回列表 (Esc)'>
        <StackPanel Orientation='Horizontal'>
          <Path Width='16' Height='16' Stroke='{StaticResource Accent}' StrokeThickness='1.6' StrokeLineJoin='Round'
                VerticalAlignment='Center' Data='M8,2 L2,8 8,14 M2,8 H15'/>
          <TextBlock Text='返回' Margin='5,0,0,0'/>
        </StackPanel>
      </Button>
      <Button x:Name='DeleteDetail' DockPanel.Dock='Right' Visibility='Collapsed' Content='删除' Margin='4,0,0,0'
              Style='{StaticResource DeleteAction}' ToolTip='删除这条历史记录' AutomationProperties.Name='删除这条历史记录'/>
      <Button x:Name='FavoriteDetail' DockPanel.Dock='Right' Visibility='Collapsed' Padding='6,5'/>
      <Button x:Name='CopyDetail' DockPanel.Dock='Right' Visibility='Collapsed' Padding='6,5' Margin='0,0,6,0'
              ToolTip='复制 Markdown 原文' AutomationProperties.Name='复制回答'/>
    </DockPanel>
    <TextBlock x:Name='Notice' Grid.Row='1' FontSize='13' Foreground='{StaticResource Muted}' TextWrapping='Wrap' Margin='0,0,0,10' Visibility='Collapsed'/>
    <Grid x:Name='ListPage' Grid.Row='2'>
      <Grid.RowDefinitions><RowDefinition Height='Auto'/><RowDefinition Height='*'/><RowDefinition Height='Auto'/></Grid.RowDefinitions>
      <Border Background='White' CornerRadius='10' BorderThickness='1' Height='39' Margin='0,0,0,11' Padding='11,0,5,0'>
        <Border.Style><Style TargetType='Border'>
          <Setter Property='BorderBrush' Value='#D7E1D8'/>
          <Style.Triggers><Trigger Property='IsKeyboardFocusWithin' Value='True'><Setter Property='BorderBrush' Value='#749A85'/></Trigger></Style.Triggers>
        </Style></Border.Style>
        <DockPanel>
          <Path Data='M12.5,7 A5.5,5.5 0 1 1 1.5,7 A5.5,5.5 0 1 1 12.5,7 M11,11 L16,16' Stroke='{StaticResource Muted}' StrokeThickness='1.5'
                StrokeEndLineCap='Round' Width='17' Height='17' Margin='0,0,7,0' VerticalAlignment='Center'/>
          <Button x:Name='ClearSearch' Visibility='Collapsed' DockPanel.Dock='Right' Width='28' Height='28'
                  Background='Transparent' Padding='4' AutomationProperties.Name='清空搜索' ToolTip='清空搜索 (Esc)'>
            <Path Data='M2,2 L12,12 M2,12 L12,2' Stroke='{StaticResource Muted}' StrokeThickness='1.4' Width='14' Height='14'/>
          </Button>
          <Grid>
            <TextBlock Text='搜索问题、回答或模型' Margin='2,0' VerticalAlignment='Center' Foreground='#708177' IsHitTestVisible='False'>
              <TextBlock.Style><Style TargetType='TextBlock'>
                <Setter Property='Visibility' Value='Collapsed'/>
                <Style.Triggers><DataTrigger Binding='{Binding Text, ElementName=Search}' Value=''><Setter Property='Visibility' Value='Visible'/></DataTrigger></Style.Triggers>
              </Style></TextBlock.Style>
            </TextBlock>
            <TextBox x:Name='Search' Background='Transparent' Foreground='{StaticResource Ink}' BorderThickness='0' Padding='0'
                     VerticalContentAlignment='Center' MaxLength='256' CaretBrush='{StaticResource Accent}' SelectionBrush='#9DB7A0'
                     ToolTip='搜索问题、回答或模型 (Ctrl+F)' AutomationProperties.Name='搜索问题、回答或模型'/>
          </Grid>
        </DockPanel>
      </Border>
      <Border Grid.Row='1' Background='White' CornerRadius='11' BorderThickness='1' BorderBrush='#DEE6DE' Padding='1,4'>
        <ScrollViewer x:Name='ListScroll' VerticalScrollBarVisibility='Auto' HorizontalScrollBarVisibility='Disabled' Focusable='False'>
          <StackPanel x:Name='Entries'/>
        </ScrollViewer>
      </Border>
      <StackPanel Grid.Row='1' x:Name='EmptyState' Visibility='Collapsed' VerticalAlignment='Center' IsHitTestVisible='False'>
        <Path Width='30' Height='30' HorizontalAlignment='Center' Stroke='#8BA798' StrokeThickness='1.8' StrokeLineJoin='Round'
              StrokeStartLineCap='Round' StrokeEndLineCap='Round' Data='M2,12 A13,13 0 1 1 4,22 M2,4 V12 H10 M15,7 V15 L21,18'/>
        <TextBlock Text='{Binding Text, ElementName=Notice}' FontSize='14' Foreground='{StaticResource Muted}'
                   TextWrapping='Wrap' TextAlignment='Center' Margin='10,9,10,0'/>
      </StackPanel>
      <Grid x:Name='Pagination' Grid.Row='2' Margin='0,11,0,0' Visibility='Collapsed'>
        <Button x:Name='Previous' Content='上一页' HorizontalAlignment='Left'/>
        <TextBlock x:Name='Page' VerticalAlignment='Center' HorizontalAlignment='Center' Foreground='{StaticResource Muted}' FontSize='13'/>
        <Button x:Name='Next' Content='下一页' HorizontalAlignment='Right'/>
      </Grid>
    </Grid>
    <ScrollViewer x:Name='DetailScroll' Grid.Row='2' Visibility='Collapsed' VerticalScrollBarVisibility='Auto' HorizontalScrollBarVisibility='Disabled'>
      <StackPanel x:Name='Reading' Margin='3,5,6,8'/>
    </ScrollViewer>
  </Grid>
</Window>";
    }
}
