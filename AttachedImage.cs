using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace QuickAI
{
    internal sealed class AttachedImage
    {
        private const int MaxInputBytes = 20 * 1024 * 1024;
        private const int MaxInputSide = 16384, MaxInputPixels = 32000000;
        private const int LongEdge = 1600, MaxOutputBytes = 4 * 1024 * 1024;
        internal BitmapSource Preview { get; private set; }
        internal byte[] Bytes { get; private set; }
        internal string MimeType { get; private set; }
        internal string Name { get; private set; }
        internal int PixelWidth { get; private set; }
        internal int PixelHeight { get; private set; }

        private AttachedImage() {}

        // Only decode the final, locally prepared bytes when the user requests a large preview.
        internal static BitmapSource DecodePreview(byte[] bytes)
        {
            if (bytes == null) return null;
            using (var input = new MemoryStream(bytes, false))
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                image.StreamSource = input;
                image.EndInit();
                image.Freeze();
                return image;
            }
        }

        internal static void ShowPreview(Window owner, BitmapSource picture)
        {
            Rect area = SystemParameters.WorkArea;
            var viewer = new Window {
                Title = String.Format("图片预览    {0} × {1}", picture.PixelWidth, picture.PixelHeight),
                Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
                Background = new SolidColorBrush(Color.FromRgb(248,249,246)), FontFamily = owner.FontFamily,
                MinWidth = Math.Min(300, area.Width), MinHeight = Math.Min(200, area.Height),
                Width = Math.Min(area.Width, Math.Max(400, Math.Min(1040, picture.PixelWidth + 40))),
                Height = Math.Min(area.Height, Math.Max(270, Math.Min(800, picture.PixelHeight + 96)))
            };
            var photo = new Image { Source = picture, Stretch = Stretch.Uniform, Cursor = Cursors.Hand };
            RenderOptions.SetBitmapScalingMode(photo, BitmapScalingMode.HighQuality);
            var scroller = new ScrollViewer { Content = photo, Margin = new Thickness(10,10,10,0) };
            var toggle = new Button { Padding = new Thickness(14,4,14,4), Margin = new Thickness(6,8,6,9),
                Background = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(187,206,194)),
                Foreground = new SolidColorBrush(Color.FromRgb(32,84,66)), HorizontalAlignment = HorizontalAlignment.Center,
                Cursor = Cursors.Hand, ToolTip = "单击图片也可切换，Esc 关闭预览" };
            var root = new DockPanel();
            DockPanel.SetDock(toggle, Dock.Bottom);
            root.Children.Add(toggle);
            root.Children.Add(scroller);
            viewer.Content = root;
            bool fit = false;
            Action switchScale = delegate {
                fit = !fit;
                double scale = VisualTreeHelper.GetDpi(viewer).DpiScaleX;
                photo.Width = fit ? Double.NaN : picture.PixelWidth / scale;
                photo.Height = fit ? Double.NaN : picture.PixelHeight / scale;
                scroller.HorizontalScrollBarVisibility = scroller.VerticalScrollBarVisibility =
                    fit ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
                toggle.Content = fit ? "查看原尺寸" : "适应窗口";
            };
            switchScale();
            toggle.Click += delegate { switchScale(); };
            photo.MouseLeftButtonUp += delegate { switchScale(); };
            viewer.PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.Key == Key.Escape) { e.Handled = true; viewer.Close(); }
            };
            viewer.ShowDialog();
        }

        internal static AttachedImage FromFile(string path)
        {
            return Guard(delegate {
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    return Decode(ReadBounded(file), Path.GetFileName(path), false);
            });
        }

        internal static AttachedImage FromPngStream(Stream source, string name)
        {
            return Guard(delegate {
                if (source == null || !source.CanRead) throw InvalidImage();
                long position = source.CanSeek ? source.Position : -1;
                try
                {
                    if (position >= 0) source.Position = 0;
                    return Decode(ReadBounded(source), name, true);
                }
                finally { if (position >= 0) source.Position = position; }
            });
        }

        internal static AttachedImage FromBitmap(BitmapSource source, string name)
        {
            return Guard(delegate {
                if (source == null || !source.CheckAccess()) throw InvalidImage();
                CheckDimensions(source.PixelWidth, source.PixelHeight, source.Format.BitsPerPixel);
                var pixels = Scale(RepairClipboardAlpha(source), LongEdge);
                return Prepare(pixels, name, false);
            });
        }

        private static AttachedImage Guard(Func<AttachedImage> action)
        {
            try { return action(); }
            catch (InvalidDataException) { throw; }
            catch (FileNotFoundException) { throw new InvalidDataException("找不到所选图片，请重新选择。"); }
            catch (Exception ex)
            {
                if (ex is UnauthorizedAccessException || ex is SecurityException || ex is IOException)
                    throw new InvalidDataException("无法读取图片，请检查文件或重新粘贴。");
                if (ex is OutOfMemoryException) throw new InvalidDataException("图片处理所需内存过大，请先缩小图片。");
                if (ex is ArgumentException || ex is InvalidOperationException || ex is FormatException ||
                    ex is NotSupportedException || ex is COMException || ex is OverflowException)
                    throw InvalidImage();
                throw;
            }
        }

        private static InvalidDataException InvalidImage()
        {
            return new InvalidDataException("图片格式不支持或内容不完整，请使用有效的 PNG 或 JPEG。");
        }

        private static byte[] ReadBounded(Stream source)
        {
            if (source.CanSeek)
            {
                long length = source.Length - source.Position;
                if (length > MaxInputBytes) throw new InvalidDataException("图片文件超过 20 MiB，请先压缩或裁剪。");
                if (length < 1) throw InvalidImage();
                var data = new byte[(int)length];
                int at = 0;
                while (at < data.Length)
                {
                    int count = source.Read(data, at, data.Length - at);
                    if (count == 0) throw InvalidImage();
                    at += count;
                }
                return data;
            }
            using (var data = new MemoryStream())
            {
                var buffer = new byte[32768];
                int count;
                while ((count = source.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (data.Length + count > MaxInputBytes) throw new InvalidDataException("图片文件超过 20 MiB，请先压缩或裁剪。");
                    data.Write(buffer, 0, count);
                }
                return data.ToArray();
            }
        }

        private static void CheckDimensions(int w, int h, int bits)
        {
            if (w < 1 || h < 1) throw InvalidImage();
            if (w > MaxInputSide || h > MaxInputSide || (long)w * h > MaxInputPixels ||
                (long)w * h * Math.Max(32, bits) > 128L * 1024 * 1024 * 8)
                throw new InvalidDataException("图片尺寸过大，请裁剪后再添加（最长边 16384 像素，最多 3200 万像素）。");
        }

        private static AttachedImage Decode(byte[] data, string name, bool pngOnly)
        {
            bool jpeg = data.Length >= 4 && data[0] == 255 && data[1] == 216;
            int w, h, orientation;
            Stream compressed;
            if (jpeg && !pngOnly)
            {
                ReadJpegHeader(data, out w, out h, out orientation);
                compressed = new MemoryStream(data, false);
            }
            else compressed = ReadPng(data, out w, out h, out orientation);
            using (compressed)
            {
                int targetW, targetH;
                Fit(w, h, LongEdge, out targetW, out targetH);
                var decoded = new BitmapImage();
                decoded.BeginInit();
                decoded.CacheOption = BitmapCacheOption.OnLoad;
                decoded.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                decoded.DecodePixelWidth = targetW;
                decoded.DecodePixelHeight = targetH;
                decoded.StreamSource = compressed;
                decoded.EndInit();
                if (decoded.PixelWidth != targetW || decoded.PixelHeight != targetH) throw InvalidImage();
                decoded.Freeze();
                return Prepare(Orient(decoded, orientation), name, jpeg);
            }
        }

        private static uint Big32(byte[] b, int i)
        {
            return ((uint)b[i] << 24) | ((uint)b[i + 1] << 16) | ((uint)b[i + 2] << 8) | b[i + 3];
        }

        private static Stream ReadPng(byte[] data, out int width, out int height, out int orientation)
        {
            width = height = 0;
            orientation = 1;
            if (data.Length < 33 || Big32(data, 0) != 0x89504e47 || Big32(data, 4) != 0x0d0a1a0a) throw InvalidImage();
            const uint ihdr = 0x49484452, idat = 0x49444154, iend = 0x49454e44, palette = 0x504c5445,
                transparency = 0x74524e53, exif = 0x65584966;
            // Supply WIC only the chunks needed for raster pixels. Compressed ancillary metadata
            // such as iTXt and iCCP is never inflated by the decoder or copied to an attachment.
            var clean = new MemoryStream();
            try
            {
                clean.Write(data, 0, 8);
                bool sawPixels = false;
                int i = 8, chunks = 0;
                while (i <= data.Length - 12 && ++chunks <= 65536)
                {
                    uint length = Big32(data, i), type = Big32(data, i + 4);
                    if (length > data.Length - i - 12 || (i == 8 && type != ihdr)) throw InvalidImage();
                    int size = (int)length, start = i + 8;
                    if (type == ihdr)
                    {
                        if (i != 8 || size != 13) throw InvalidImage();
                        width = unchecked((int)Big32(data, start));
                        height = unchecked((int)Big32(data, start + 4));
                        int color = data[start + 9], depth = data[start + 8];
                        int channels = color == 0 || color == 3 ? 1 : color == 2 ? 3 : color == 4 ? 2 : color == 6 ? 4 : 0;
                        if (channels == 0 || (depth != 1 && depth != 2 && depth != 4 && depth != 8 && depth != 16))
                            throw InvalidImage();
                        CheckDimensions(width, height, depth * channels);
                    }
                    if ((type == palette && (size < 3 || size > 768 || size % 3 != 0)) ||
                        (type == transparency && size > 256)) throw InvalidImage();
                    if (type == idat && size > 0) sawPixels = true;
                    if (type == exif) orientation = ExifOrientation(data, start, size);
                    if (type == ihdr || type == palette || type == transparency || type == idat || type == iend)
                        clean.Write(data, i, size + 12);
                    else if ((data[i + 4] & 32) == 0) throw InvalidImage();
                    i += size + 12;
                    if (type == iend)
                    {
                        if (size != 0 || !sawPixels) throw InvalidImage();
                        clean.Position = 0;
                        return clean;
                    }
                }
                throw InvalidImage();
            }
            catch { clean.Dispose(); throw; }
        }

        private static void ReadJpegHeader(byte[] data, out int width, out int height, out int orientation)
        {
            width = height = 0;
            orientation = 1;
            int i = 2, segments = 0;
            while (i + 1 < data.Length && ++segments <= 65536)
            {
                if (data[i] != 255) break;
                while (i < data.Length && data[i] == 255) i++;
                if (i >= data.Length) break;
                int marker = data[i++];
                if (marker == 1 || (marker >= 0xd0 && marker <= 0xd7)) continue;
                if (i + 2 > data.Length) break;
                int size = (data[i] << 8) | data[i + 1], start = i + 2;
                if (size < 2 || size > data.Length - i) break;
                if (marker >= 0xc0 && marker <= 0xcf && marker != 0xc4 && marker != 0xc8 && marker != 0xcc)
                {
                    if (size < 8 || width != 0) throw InvalidImage();
                    height = (data[start + 1] << 8) | data[start + 2];
                    width = (data[start + 3] << 8) | data[start + 4];
                    CheckDimensions(width, height, data[start] * data[start + 5]);
                }
                if (marker == 0xe1 && size >= 16 && data[start] == 'E' && data[start + 1] == 'x' &&
                    data[start + 2] == 'i' && data[start + 3] == 'f' && data[start + 4] == 0 && data[start + 5] == 0)
                    orientation = ExifOrientation(data, start + 6, size - 8);
                if (marker == 0xda && width > 0)
                {
                    for (int j = data.Length - 1; j > i + size; j--)
                        if (data[j] == 0xd9 && data[j - 1] == 255) return;
                    break;
                }
                i += size;
            }
            throw InvalidImage();
        }

        private static uint TiffNumber(byte[] b, int i, int count, bool little)
        {
            uint value = 0;
            for (int n = 0; n < count; n++) value = (value << 8) | b[i + (little ? count - 1 - n : n)];
            return value;
        }

        private static int ExifOrientation(byte[] data, int start, int size)
        {
            if (size < 10) return 1;
            bool little = data[start] == 'I' && data[start + 1] == 'I';
            if ((!little && (data[start] != 'M' || data[start + 1] != 'M')) ||
                TiffNumber(data, start + 2, 2, little) != 42) return 1;
            uint offset = TiffNumber(data, start + 4, 4, little);
            if (offset < 8 || offset > size - 2) return 1;
            int at = start + (int)offset, count = (int)TiffNumber(data, at, 2, little);
            at += 2;
            if (count > (start + size - at) / 12) return 1;
            for (int n = 0; n < count; n++, at += 12)
                if (TiffNumber(data, at, 2, little) == 274 && TiffNumber(data, at + 2, 2, little) == 3 &&
                    TiffNumber(data, at + 4, 4, little) == 1)
                {
                    uint value = TiffNumber(data, at + 8, 2, little);
                    return value >= 1 && value <= 8 ? (int)value : 1;
                }
            return 1;
        }

        private static BitmapSource Orient(BitmapSource source, int orientation)
        {
            Matrix transform;
            switch (orientation)
            {
                case 2: transform = new Matrix(-1,0,0,1,0,0); break;
                case 3: transform = new Matrix(-1,0,0,-1,0,0); break;
                case 4: transform = new Matrix(1,0,0,-1,0,0); break;
                case 5: transform = new Matrix(0,1,1,0,0,0); break;
                case 6: transform = new Matrix(0,1,-1,0,0,0); break;
                case 7: transform = new Matrix(0,-1,-1,0,0,0); break;
                case 8: transform = new Matrix(0,-1,1,0,0,0); break;
                default: return source;
            }
            return new TransformedBitmap(source, new MatrixTransform(transform));
        }

        private static void Fit(int w, int h, int edge, out int targetW, out int targetH)
        {
            double ratio = Math.Min(1, (double)edge / Math.Max(w, h));
            targetW = Math.Max(1, (int)Math.Round(w * ratio));
            targetH = Math.Max(1, (int)Math.Round(h * ratio));
        }

        private static BitmapSource Scale(BitmapSource source, int edge)
        {
            int w, h;
            Fit(source.PixelWidth, source.PixelHeight, edge, out w, out h);
            if (w == source.PixelWidth && h == source.PixelHeight) return source;
            return new TransformedBitmap(source, new ScaleTransform((double)w / source.PixelWidth, (double)h / source.PixelHeight));
        }

        private static BitmapSource RepairClipboardAlpha(BitmapSource image)
        {
            // Some CF_DIB producers put BGRX data in a BGRA slot with an entirely zero fourth
            // byte. Preserve visible RGB in this clipboard-only case before WIC premultiplies it.
            if (image.Format != PixelFormats.Bgra32 && image.Format != PixelFormats.Pbgra32) return image;
            int w = image.PixelWidth, h = image.PixelHeight, stride = w * 4;
            var row = new byte[stride];
            bool color = false;
            for (int y = 0; y < h; y++)
            {
                image.CopyPixels(new Int32Rect(0,y,w,1), row, stride, 0);
                for (int p = 0; p < stride; p += 4)
                {
                    if (row[p + 3] != 0) return image;
                    if ((row[p] | row[p + 1] | row[p + 2]) != 0) color = true;
                }
            }
            if (!color) return image;
            int tw, th;
            Fit(w, h, LongEdge, out tw, out th);
            var opaque = new byte[tw * th * 3];
            for (int y = 0; y < th; y++)
            {
                int sy = (int)(((long)y * 2 + 1) * h / (th * 2));
                image.CopyPixels(new Int32Rect(0,sy,w,1), row, stride, 0);
                for (int x = 0; x < tw; x++)
                {
                    int sx = (int)(((long)x * 2 + 1) * w / (tw * 2));
                    int dest = (y * tw + x) * 3, src = sx * 4;
                    opaque[dest] = row[src]; opaque[dest + 1] = row[src + 1]; opaque[dest + 2] = row[src + 2];
                }
            }
            return BitmapSource.Create(tw, th, 96, 96, PixelFormats.Bgr24, null, opaque, tw * 3);
        }

        private static BitmapSource OpaqueCopy(BitmapSource image)
        {
            int w = image.PixelWidth, h = image.PixelHeight, stride = w * 3;
            var result = new byte[stride * h];
            if (image.Format == PixelFormats.Bgr24) image.CopyPixels(result, stride, 0);
            else
            {
                var bgra = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
                var row = new byte[w * 4];
                for (int y = 0; y < h; y++)
                {
                    bgra.CopyPixels(new Int32Rect(0,y,w,1), row, row.Length, 0);
                    for (int x = 0; x < w; x++)
                    {
                        int p = x * 4, d = y * stride + x * 3, a = row[p + 3];
                        for (int c = 0; c < 3; c++)
                            result[d + c] = (byte)((row[p + c] * a + 255 * (255 - a) + 127) / 255);
                    }
                }
            }
            var copy = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr24, null, result, stride);
            copy.Freeze();
            return copy;
        }

        private static AttachedImage Prepare(BitmapSource source, string name, bool jpegOrigin)
        {
            var image = OpaqueCopy(source);
            var result = new AttachedImage {
                Name = String.IsNullOrWhiteSpace(name) ? "图片" : Path.GetFileName(name),
                PixelWidth = image.PixelWidth, PixelHeight = image.PixelHeight,
                Preview = OpaqueCopy(Scale(image, 256))
            };
            // Lossless PNG keeps text and line drawings sharp. For larger rasters, prefer JPEG
            // when it saves at least two thirds of the payload or PNG exceeds the hard limit.
            using (var png = jpegOrigin ? null : Encode(new PngBitmapEncoder(), image))
            {
                if (png != null && png.Length <= 1536 * 1024) { result.SetBytes(png, "image/png"); return result; }
                foreach (int quality in new[] { 90, 75, 55 })
                    using (var jpg = Encode(new JpegBitmapEncoder { QualityLevel = quality }, image))
                    {
                        if (png != null && png.Length <= MaxOutputBytes && png.Length <= jpg.Length * 3)
                        { result.SetBytes(png, "image/png"); return result; }
                        if (jpg.Length <= MaxOutputBytes) { result.SetBytes(jpg, "image/jpeg"); return result; }
                    }
            }
            throw new InvalidDataException("图片处理后仍超过 4 MiB，请裁剪后重试。");
        }

        private void SetBytes(MemoryStream data, string mime)
        {
            Bytes = data.ToArray();
            MimeType = mime;
        }

        private static MemoryStream Encode(BitmapEncoder encoder, BitmapSource image)
        {
            var result = new MemoryStream();
            try
            {
                encoder.Frames.Add(BitmapFrame.Create(image, null, null, null));
                encoder.Save(result);
                return result;
            }
            catch { result.Dispose(); throw; }
        }
    }
}
