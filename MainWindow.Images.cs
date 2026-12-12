using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace QuickAI
{
    internal sealed partial class MainWindow
    {
        private AttachedImage draftImage;
        private bool preparingImage;
        private int imageRevision;

        private void ConnectImageControls()
        {
            Find<Button>("AddImageButton").Click += delegate { PickImage(); };
            Find<Button>("PreviewButton").Click += delegate {
                if (draftImage != null) PreviewImage(draftImage.Bytes, null);
            };
            Find<Button>("RemoveImageButton").Click += delegate { ClearDraftImage(); question.Focus(); };
            AllowDrop = true;
            PreviewDragEnter += DragImage;
            PreviewDragOver += DragImage;
            PreviewDragLeave += delegate { Find<Border>("DropHint").Visibility = Visibility.Collapsed; };
            PreviewDrop += delegate(object sender, DragEventArgs e) {
                Find<Border>("DropHint").Visibility = Visibility.Collapsed;
                if (!e.Data.GetDataPresent(DataFormats.FileDrop, false)) return;
                e.Handled = true;
                e.Effects = DragDropEffects.None;
                if ((e.AllowedEffects & DragDropEffects.Copy) == 0 || dialogOpen || exiting) return;
                if (PasteImageData(e.Data)) { e.Effects = DragDropEffects.Copy; question.Focus(); }
                else ImageFeedback("请一次拖入一张 PNG 或 JPEG 图片。");
            };
            DataObject.AddPastingHandler(question, delegate(object sender, DataObjectPastingEventArgs e) {
                if (!e.IsDragDrop && PasteImageData(e.SourceDataObject)) e.CancelCommand();
            });
        }

        private void DragImage(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop, false)) return;
            e.Handled = true;
            e.Effects = dialogOpen || exiting ? DragDropEffects.None : e.AllowedEffects & DragDropEffects.Copy;
            Find<Border>("DropHint").Visibility = e.Effects == DragDropEffects.None ? Visibility.Collapsed : Visibility.Visible;
        }

        private Button SentPictureButton(Image thumbnail, string id)
        {
            var open = new Button { Content = thumbnail, HorizontalAlignment = HorizontalAlignment.Right,
                Padding = new Thickness(2), ToolTip = "查看已发送的图片" };
            System.Windows.Automation.AutomationProperties.SetName(open, "查看提问图片");
            open.Click += delegate { PreviewImage(null, id); };
            return open;
        }

        private async void PreviewImage(byte[] bytes, string id)
        {
            if (dialogOpen || exiting) return;
            dialogOpen = true;
            try
            {
                var image = await Task.Run(delegate {
                    if (id == null) return AttachedImage.DecodePreview(bytes);
                    var record = archive == null ? null : archive.Read(id);
                    return record == null ? null : AttachedImage.DecodePreview(record.ImageBytes);
                });
                if (exiting || !IsVisible) return;
                if (image == null) ImageFeedback("这张图片已删除或未能保存。");
                else AttachedImage.ShowPreview(this, image);
            }
            catch (Exception error)
            {
                if (!IsImageError(error)) throw;
                ImageFeedback("无法预览这张图片。");
            }
            finally { dialogOpen = false; if (!exiting) question.Focus(); }
        }

        private void PickImage()
        {
            if (dialogOpen || exiting) return;
            var picker = new OpenFileDialog {
                Title = "添加一张图片", Filter = "PNG 或 JPEG 图片|*.png;*.jpg;*.jpeg",
                Multiselect = false, CheckFileExists = true
            };
            dialogOpen = true;
            bool chosen;
            try { chosen = picker.ShowDialog(this) == true; }
            finally { dialogOpen = false; question.Focus(); }
            if (chosen)
            {
                string path = picker.FileName;
                PrepareImage(delegate { return AttachedImage.FromFile(path); });
            }
        }

        private static bool IsImagePasteGesture(KeyEventArgs e)
        {
            return (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control) ||
                   (e.Key == Key.Insert && Keyboard.Modifiers == ModifierKeys.Shift);
        }

        private bool TryPasteImage()
        {
            try { return PasteImageData(Clipboard.GetDataObject()); }
            catch (ExternalException) { ImageFeedback("剪贴板正在使用，请再粘贴一次。"); return true; }
        }

        private bool PasteImageData(IDataObject data)
        {
            if (data == null) return false;
            try
            {
                if (data.GetDataPresent(DataFormats.FileDrop, false))
                {
                    var paths = data.GetData(DataFormats.FileDrop, false) as string[];
                    if (paths == null || paths.Length != 1) return false;
                    string path = paths[0], ext = Path.GetExtension(path).ToLowerInvariant();
                    if (ext != ".png" && ext != ".jpg" && ext != ".jpeg") return false;
                    PrepareImage(delegate { return AttachedImage.FromFile(path); });
                    return true;
                }
                // Excel ranges and browser selections often offer both text and a bitmap.
                // Let the normal paste command handle a selection that offers real text.
                bool hasPng = data.GetDataPresent("PNG", false);
                bool hasBitmap = data.GetDataPresent(DataFormats.Bitmap);
                if (!hasPng && !hasBitmap) return false;
                if ((data.GetDataPresent(DataFormats.UnicodeText, false) &&
                     !String.IsNullOrEmpty(data.GetData(DataFormats.UnicodeText, false) as string)) ||
                    (data.GetDataPresent(DataFormats.Text, false) &&
                     !String.IsNullOrEmpty(data.GetData(DataFormats.Text, false) as string))) return false;
                if (hasPng)
                {
                    object png = data.GetData("PNG", false);
                    byte[] bytes = png as byte[];
                    var clipboardStream = png as Stream;
                    if (bytes == null && clipboardStream != null) bytes = CopyClipboardPng(clipboardStream);
                    if (bytes != null)
                    {
                        if (bytes.Length > MaxClipboardBytes) throw new InvalidDataException("截图过大，请裁剪后粘贴。");
                        PrepareImage(delegate {
                            using (var input = new MemoryStream(bytes, false))
                                return AttachedImage.FromPngStream(input, "粘贴的截图");
                        });
                        return true;
                    }
                }
                var bitmap = hasBitmap ? data.GetData(DataFormats.Bitmap) as BitmapSource : null;
                if (bitmap == null) return false;
                var frozen = bitmap.IsFrozen ? bitmap : (BitmapSource)bitmap.GetAsFrozen();
                PrepareImage(delegate { return AttachedImage.FromBitmap(frozen, "粘贴的截图"); });
                return true;
            }
            catch (ExternalException) { ImageFeedback("暂时无法读取剪贴板中的图片，请再粘贴一次。"); }
            catch (Exception error)
            {
                if (!IsImageError(error)) throw;
                ImageFeedback("无法粘贴图片，请尝试通过图片按钮选择 PNG 或 JPEG。");
            }
            return true;
        }

        private const int MaxClipboardBytes = 32 * 1024 * 1024;
        private static byte[] CopyClipboardPng(Stream input)
        {
            if (input.CanSeek) input.Position = 0;
            using (var result = new MemoryStream())
            {
                var buffer = new byte[32768];
                int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (result.Length + n > MaxClipboardBytes) throw new InvalidDataException("截图过大，请先裁剪。");
                    result.Write(buffer, 0, n);
                }
                return result.ToArray();
            }
        }

        private static bool IsImageError(Exception error)
        {
            return error is IOException || error is InvalidDataException || error is UnauthorizedAccessException ||
                error is ArgumentException || error is NotSupportedException || error is InvalidOperationException ||
                error is FormatException || error is ExternalException || error is System.Security.SecurityException;
        }

        private async void PrepareImage(Func<AttachedImage> read)
        {
            int revision = ++imageRevision;
            preparingImage = true;
            ImageFeedback("正在处理图片…");
            UpdateComposer();
            try
            {
                var prepared = await Task.Run(read);
                if (revision != imageRevision || exiting) return;
                SetDraftImage(prepared);
                ImageFeedback(null);
            }
            catch (Exception error)
            {
                if (!IsImageError(error)) throw;
                if (revision == imageRevision && !exiting)
                    ImageFeedback((error is InvalidDataException ? error.Message : "无法读取图片，请选择有效的 PNG 或 JPEG。") +
                                  (draftImage == null ? "" : " 仍保留上一张图片。"));
            }
            finally
            {
                if (revision == imageRevision && !exiting) { preparingImage = false; UpdateComposer(); }
            }
        }

        private void ImageFeedback(string message)
        {
            var hint = Find<TextBlock>("AttachmentFeedback");
            hint.Text = message ?? "";
            hint.Visibility = String.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void SetDraftImage(AttachedImage image)
        {
            draftImage = image;
            Find<Image>("AttachmentPreview").Source = image == null ? null : image.Preview;
            Find<TextBlock>("AttachmentName").Text = image == null ? "" : image.Name;
            Find<TextBlock>("AttachmentMeta").Text = image == null ? "" :
                String.Format("{0} × {1}  ·  仅本次发送", image.PixelWidth, image.PixelHeight);
            Find<Border>("AttachmentTray").Visibility = image == null ? Visibility.Collapsed : Visibility.Visible;
            Find<TextBlock>("Placeholder").Text = image == null ? "输入问题，或粘贴截图…" : "想了解图中的什么？";
        }

        private void ClearDraftImage()
        {
            imageRevision++;
            preparingImage = false;
            SetDraftImage(null);
            ImageFeedback(null);
            UpdateComposer();
        }
    }
}
