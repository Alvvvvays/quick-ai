using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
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
            private readonly TextBlock notice;
            private readonly ScrollViewer listScroll, detailScroll;
            private readonly Button back, previous, next, deleteDetail, favoriteDetail;
            private readonly CheckBox favoritesOnly;
            private readonly Dictionary<string,Button> rowStars = new Dictionary<string,Button>();
            private string[] ids = new string[0];
            private int page, revision;
            private Button selected;
            private string listNotice;
            private ArchivedQuestion currentDetail;
            private bool changing;

            internal Reader(Window owner, QuestionArchive archive, Action<string> recordChanged)
            {
                this.archive = archive;
                this.recordChanged = recordChanged;
                dialog = (Window)XamlReader.Parse(Layout);
                Rect area = SystemParameters.WorkArea;
                dialog.Width = Math.Min(520, area.Width);
                dialog.Height = Math.Min(530, area.Height);
                dialog.MinWidth = Math.Min(330, area.Width);
                dialog.MinHeight = Math.Min(270, area.Height);
                if (owner != null) dialog.Owner = owner;
                else dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                rows = Find<StackPanel>("Entries");
                notice = Find<TextBlock>("Notice");
                back = Find<Button>("Back");
                deleteDetail = Find<Button>("DeleteDetail");
                favoriteDetail = Find<Button>("FavoriteDetail");
                favoritesOnly = Find<CheckBox>("FavoritesOnly");
                previous = Find<Button>("Previous");
                next = Find<Button>("Next");
                listScroll = Find<ScrollViewer>("ListScroll");
                detailScroll = Find<ScrollViewer>("DetailScroll");
                back.Click += delegate { ShowList(); };
                deleteDetail.Click += async delegate { if (currentDetail != null) await DeleteEntry(currentDetail); };
                favoriteDetail.Click += async delegate { if (currentDetail != null) await ToggleFavorite(currentDetail); };
                favoritesOnly.Checked += FavoriteFilterChanged;
                favoritesOnly.Unchecked += FavoriteFilterChanged;
                previous.Click += async delegate { if (page > 0) await LoadPage(page - 1, false); };
                next.Click += async delegate { if ((page + 1) * PageSize < ids.Length) await LoadPage(page + 1, false); };
                dialog.Loaded += async delegate {
                    if (archive == null) SetNotice("还没有提问记录。");
                    else await LoadPage(0, true);
                };
                dialog.Closed += delegate { revision++; };
                dialog.PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
                    if (e.Key == Key.Escape) { e.Handled = true; dialog.Close(); }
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
                if (archive != null) await LoadPage(0, true);
                else SetNotice(favoritesOnly.IsChecked == true ? "还没有收藏的记录。" : "还没有提问记录。");
            }

            private void SetNotice(string value)
            {
                notice.Text = value;
                notice.Visibility = String.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;
            }

            private async Task LoadPage(int requestedPage, bool initialize)
            {
                int version = ++revision;
                previous.IsEnabled = next.IsEnabled = false;
                rows.IsEnabled = false;
                SetNotice("正在读取历史…");
                try
                {
                    bool favorites = favoritesOnly.IsChecked == true;
                    if (initialize)
                    {
                        string[] found = await Task.Run(() => archive.FilesNewestFirst(favorites));
                        if (version != revision) return;
                        ids = found ?? new string[0];
                    }
                    requestedPage = Math.Max(0, Math.Min(requestedPage, Math.Max(0, ids.Length - 1) / PageSize));
                    int start = requestedPage * PageSize;
                    int end = Math.Min(start + PageSize, ids.Length);
                    string[] pageIds = ids;
                    var items = await Task.Run(delegate {
                        var read = new List<ArchivedQuestion>();
                        for (int i = start; i < end; i++)
                        {
                            var entry = archive.ReadSummary(pageIds[i]);
                            if (entry != null) read.Add(entry);
                        }
                        return read;
                    });
                    if (version != revision) return;
                    page = requestedPage;
                    selected = null;
                    rowStars.Clear();
                    rows.Children.Clear();
                    foreach (var entry in items) AddEntry(entry);
                    listScroll.ScrollToHome();
                    int pages = (ids.Length + PageSize - 1) / PageSize;
                    previous.IsEnabled = page > 0;
                    next.IsEnabled = page + 1 < pages;
                    Find<TextBlock>("Page").Text = pages > 0 ? (page + 1) + " / " + pages : "";
                    Find<Grid>("Pagination").Visibility = pages > 1 ? Visibility.Visible : Visibility.Collapsed;
                    string problem = archive.Problem;
                    if (String.IsNullOrEmpty(problem) && items.Count < end - start) problem = "本页有记录暂时无法读取。";
                    if (String.IsNullOrEmpty(problem) && ids.Length == 0)
                        problem = favorites ? "还没有收藏的记录。" : "还没有提问记录。";
                    listNotice = problem;
                    SetNotice(listNotice);
                }
                catch (IOException) { if (version == revision) SetNotice("暂时无法读取提问记录。"); }
                catch (UnauthorizedAccessException) { if (version == revision) SetNotice("当前账户无法读取提问记录。"); }
                finally { if (version == revision) rows.IsEnabled = true; }
            }

            private static string Date(ArchivedQuestion entry)
            {
                return entry.DateUtc.ToLocalTime().ToString("yyyy-MM-dd  HH:mm", CultureInfo.InvariantCulture);
            }

            private void AddEntry(ArchivedQuestion entry)
            {
                string id = entry.Id;
                string prompt = entry.Prompt ?? "";
                if (prompt.Length > 140) prompt = prompt.Substring(0,140) + "…";
                prompt = prompt.Replace('\n',' ').Replace('\r',' ').Trim();
                if (entry.HasImage && prompt.Length == 0) prompt = "图片提问";
                var title = new TextBlock { Text = prompt, FontSize = 15, TextTrimming = TextTrimming.CharacterEllipsis };
                string metaText = Date(entry) + "   ·   " + entry.Model;
                if (entry.HasImage) metaText += "   ·   含图";
                if (!String.IsNullOrEmpty(entry.Status) && entry.Status != "已回答") metaText += "   ·   " + entry.Status;
                var meta = new TextBlock { Text = metaText, FontSize = 12, Foreground = (Brush)dialog.Resources["Muted"],
                    Margin = new Thickness(0,4,0,0), TextTrimming = TextTrimming.CharacterEllipsis };
                var pair = new StackPanel();
                pair.Children.Add(title);
                pair.Children.Add(meta);
                var button = new Button { Name = "OpenRow", Content = pair, Style = (Style)dialog.Resources["Entry"], Cursor = Cursors.Hand };
                AutomationProperties.SetName(button, prompt);
                button.Click += async delegate { selected = button; await OpenEntry(id); };
                var remove = new Button { Name = "DeleteRow", Content = "删除", Style = (Style)dialog.Resources["DeleteAction"],
                    ToolTip = "删除这条历史记录", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4,0,0,0) };
                AutomationProperties.SetName(remove, "删除历史记录：" + prompt);
                remove.Click += async delegate { await DeleteEntry(entry); };
                var star = new Button { Name = "FavoriteRow", Tag = entry, Style = (Style)dialog.Resources["StarAction"],
                    VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetAutomationId(star, "FavoriteEntry");
                SetStar(star,entry.IsFavorite,false);
                star.Click += async delegate { await ToggleFavorite(entry); };
                rowStars[id] = star;
                var row = new DockPanel();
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
                ShowList();
                await LoadPage(page, true);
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
                    ShowList();
                    await LoadPage(page, true);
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
                if (!success) SetNotice(failure);
                return success;
            }

            private async Task OpenEntry(string id)
            {
                int version = ++revision;
                Find<Grid>("ListPage").Visibility = Visibility.Collapsed;
                Find<StackPanel>("Reading").Children.Clear();
                currentDetail = null;
                deleteDetail.Visibility = Visibility.Collapsed;
                favoriteDetail.Visibility = Visibility.Collapsed;
                favoritesOnly.Visibility = Visibility.Collapsed;
                back.Visibility = Visibility.Visible;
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
                SetStar(favoriteDetail,entry.IsFavorite,true);
                SetNotice(null);
                var reading = Find<StackPanel>("Reading");
                var info = new TextBlock { Text = Date(entry) + "   ·   " + entry.Model, FontSize = 12,
                    TextWrapping = TextWrapping.Wrap, Foreground = (Brush)dialog.Resources["Muted"] };
                reading.Children.Add(info);
                var question = new TextBox { Text = entry.Prompt ?? "", IsReadOnly = true, IsTabStop = false,
                    TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Padding = new Thickness(0), Background = Brushes.Transparent,
                    FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0,6,0,16) };
                AutomationProperties.SetName(question, "完整问题");
                if (!String.IsNullOrWhiteSpace(entry.Prompt)) reading.Children.Add(question);
                if (entry.HasImage)
                {
                    if (picture == null)
                        reading.Children.Add(new TextBlock { Text = "这张图片暂时无法显示。", FontSize = 12,
                            Foreground = (Brush)dialog.Resources["Muted"], Margin = new Thickness(0,2,0,12) });
                    else AddPicture(reading, picture);
                }
                reading.Children.Add(new TextBlock { Text = "AI 助手", FontSize = 12, FontWeight = FontWeights.SemiBold,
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
                open.Click += delegate {
                    Rect area = SystemParameters.WorkArea;
                    var viewer = new Window { Owner = dialog, Title = "提问图片", ShowInTaskbar = false,
                        WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = dialog.Background,
                        Width = Math.Min(area.Width, Math.Max(320, Math.Min(1000, picture.PixelWidth + 44))),
                        Height = Math.Min(area.Height, Math.Max(230, Math.Min(760, picture.PixelHeight + 68))),
                        Content = new Image { Source = picture, Stretch = Stretch.Uniform, Margin = new Thickness(12) } };
                    viewer.PreviewKeyDown += delegate(object sender, KeyEventArgs args) {
                        if (args.Key == Key.Escape) { args.Handled = true; viewer.Close(); }
                    };
                    viewer.ShowDialog();
                };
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
                back.Visibility = Visibility.Collapsed;
                currentDetail = null;
                deleteDetail.Visibility = Visibility.Collapsed;
                favoriteDetail.Visibility = Visibility.Collapsed;
                favoritesOnly.Visibility = Visibility.Visible;
                detailScroll.Visibility = Visibility.Collapsed;
                Find<StackPanel>("Reading").Children.Clear();
                Find<Grid>("ListPage").Visibility = Visibility.Visible;
                SetNotice(listNotice);
                if (selected != null) selected.Focus();
            }
        }

        private const string ConfirmLayout = @"
<Window xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
        Title='删除历史记录' WindowStartupLocation='CenterOwner' ShowInTaskbar='False' Background='#FAF9F6'
        Width='386' SizeToContent='Height' ResizeMode='NoResize' Foreground='#27392E'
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
        Title='Quick AI · 提问历史' WindowStartupLocation='CenterOwner' ShowInTaskbar='False' Background='#FAF9F6'
        Foreground='#27392E' FontFamily='Segoe UI, Microsoft YaHei UI' FontSize='14' Language='zh-CN' UseLayoutRounding='True'
        TextOptions.TextFormattingMode='Display'>
  <Window.Resources>
    <SolidColorBrush x:Key='Muted' Color='#5F7062'/><SolidColorBrush x:Key='Accent' Color='#315940'/>
    <Style TargetType='Button'>
      <Setter Property='Background' Value='#EDF0E9'/><Setter Property='Foreground' Value='#31523D'/>
      <Setter Property='Padding' Value='10,4'/><Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'>
        <Border x:Name='Frame' Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}'
                CornerRadius='5' BorderThickness='1' BorderBrush='Transparent'>
          <ContentPresenter VerticalAlignment='Center' HorizontalAlignment='Center'/>
        </Border>
        <ControlTemplate.Triggers>
          <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Frame' Property='Background' Value='#E0E8DC'/></Trigger>
          <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Frame' Property='BorderBrush' Value='#60816B'/></Trigger>
          <Trigger Property='IsEnabled' Value='False'><Setter TargetName='Frame' Property='Opacity' Value='0.42'/></Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate></Setter.Value></Setter>
    </Style>
    <Style x:Key='DeleteAction' TargetType='Button' BasedOn='{StaticResource {x:Type Button}}'>
      <Setter Property='FontSize' Value='12'/><Setter Property='Foreground' Value='#82564B'/>
      <Setter Property='Background' Value='Transparent'/><Setter Property='Padding' Value='7,5'/>
    </Style>
    <Style x:Key='StarAction' TargetType='Button' BasedOn='{StaticResource {x:Type Button}}'>
      <Setter Property='Background' Value='Transparent'/><Setter Property='FontSize' Value='18'/>
      <Setter Property='MinWidth' Value='32'/><Setter Property='FontFamily' Value='Segoe UI Symbol'/>
      <Setter Property='Foreground' Value='#456D51'/><Setter Property='Padding' Value='4,1'/>
    </Style>
    <Style x:Key='Entry' TargetType='Button'>
      <Setter Property='Foreground' Value='#293A30'/><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'>
        <Border x:Name='Row' Padding='5,10' Background='Transparent' BorderBrush='#DFE5DB' BorderThickness='0,0,0,1'>
          <ContentPresenter HorizontalAlignment='Stretch'/>
        </Border>
        <ControlTemplate.Triggers>
          <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Row' Property='Background' Value='#EDF1EA'/></Trigger>
          <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Row' Property='Background' Value='#E3ECE0'/></Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate></Setter.Value></Setter>
    </Style>
  </Window.Resources>
  <Grid Margin='20,18,20,12'>
    <Grid.RowDefinitions><RowDefinition Height='Auto'/><RowDefinition Height='Auto'/><RowDefinition Height='*'/></Grid.RowDefinitions>
    <DockPanel LastChildFill='True' Margin='0,0,0,10'>
      <Button x:Name='Back' DockPanel.Dock='Right' Visibility='Collapsed' Content='返回列表' FontSize='12' AutomationProperties.Name='返回历史列表'/>
      <Button x:Name='DeleteDetail' DockPanel.Dock='Right' Visibility='Collapsed' Content='删除' Margin='0,0,6,0'
              Style='{StaticResource DeleteAction}' AutomationProperties.Name='删除这条历史记录'/>
      <Button x:Name='FavoriteDetail' DockPanel.Dock='Right' Visibility='Collapsed' FontSize='12' Margin='0,0,4,0'/>
      <CheckBox x:Name='FavoritesOnly' DockPanel.Dock='Right' Content='只看收藏' VerticalAlignment='Center' FontSize='13'
                Foreground='#3F614A' Padding='4,0,0,0' Cursor='Hand' ToolTip='显示所有已收藏的问题'/>
      <TextBlock Text='提问历史' FontSize='23' FontWeight='SemiBold'/>
    </DockPanel>
    <TextBlock x:Name='Notice' Grid.Row='1' FontSize='13' Foreground='{StaticResource Muted}' TextWrapping='Wrap' Margin='0,5,0,9'/>
    <Grid x:Name='ListPage' Grid.Row='2'>
      <Grid.RowDefinitions><RowDefinition Height='*'/><RowDefinition Height='Auto'/></Grid.RowDefinitions>
      <ScrollViewer x:Name='ListScroll' VerticalScrollBarVisibility='Auto' HorizontalScrollBarVisibility='Disabled' Focusable='False'>
        <StackPanel x:Name='Entries'/>
      </ScrollViewer>
      <Grid x:Name='Pagination' Grid.Row='1' Margin='0,10,0,0' Visibility='Collapsed'>
        <Button x:Name='Previous' Content='上一页' HorizontalAlignment='Left'/>
        <TextBlock x:Name='Page' VerticalAlignment='Center' HorizontalAlignment='Center' Foreground='{StaticResource Muted}' FontSize='12'/>
        <Button x:Name='Next' Content='下一页' HorizontalAlignment='Right'/>
      </Grid>
    </Grid>
    <ScrollViewer x:Name='DetailScroll' Grid.Row='2' Visibility='Collapsed' VerticalScrollBarVisibility='Auto' HorizontalScrollBarVisibility='Disabled'>
      <StackPanel x:Name='Reading' Margin='2,2,4,7'/>
    </ScrollViewer>
  </Grid>
</Window>";
    }
}
