using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security;
using System.Security.Cryptography;
using System.Text;

namespace QuickAI
{
    internal sealed class ArchivedQuestion
    {
        internal string Id { get; set; }
        internal DateTime DateUtc { get; set; }
        internal string Model { get; set; }
        internal string Prompt { get; set; }
        internal string Answer { get; set; }
        internal string Status { get; set; }
        internal bool HasImage { get; set; }
        internal byte[] ImageBytes { get; set; }
        internal bool IsFavorite { get; set; }
    }

    internal sealed class QuestionArchive
    {
        // Image records have two DPAPI-protected sections so paging never reads the image ciphertext.
        private const uint ImageRecordMagic = 0x32484151; // QAH2
        private const int MaxImageBytes = 4 * 1024 * 1024;
        private const int MaxTextBytes = 64 * 1024 * 1024;
        private const int ProtectionOverhead = 65536;
        private const string PlainSuffix = ".qah";
        private const string FavoriteSuffix = ".star.qah";
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private readonly string directory;
        private readonly object writeLock = new object();
        private readonly HashSet<string> deletedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private volatile string problem = "";
        internal string Problem { get { return problem; } }

        internal QuestionArchive(string directory) { this.directory = directory; }

        internal static QuestionArchive ForCurrentUser()
        {
            return new QuestionArchive(Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData), "QuickAI", "history"));
        }

        internal static string NewId()
        {
            return DateTime.UtcNow.Ticks.ToString("D19", CultureInfo.InvariantCulture) +
                   "-" + Guid.NewGuid().ToString("N");
        }

        private static bool ParseId(string id, out long ticks)
        {
            ticks = 0;
            Guid unique;
            return id != null && id.Length == 52 && id[19] == '-' &&
                long.TryParse(id.Substring(0, 19), NumberStyles.None, CultureInfo.InvariantCulture, out ticks) &&
                ticks <= DateTime.MaxValue.Ticks && Guid.TryParseExact(id.Substring(20), "N", out unique);
        }

        private static bool IsStorageError(Exception error)
        {
            return error is IOException || error is InvalidDataException || error is CryptographicException ||
                error is UnauthorizedAccessException || error is SecurityException || error is FormatException;
        }

        // An absent history folder is normal on first use. A regular file in its place,
        // an inaccessible parent or an unavailable drive must surface as an I/O failure.
        private bool HistoryDirectoryMissing()
        {
            string path = Path.GetFullPath(directory);
            bool target = true;
            while (path != null)
            {
                try
                {
                    FileAttributes attributes = File.GetAttributes(path);
                    return !target && (attributes & FileAttributes.Directory) != 0;
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
                path = Path.GetDirectoryName(path);
                target = false;
            }
            return false;
        }

        private string[] MatchingFiles(string pattern, bool includeDirectories)
        {
            try { return includeDirectories ? Directory.GetFileSystemEntries(directory, pattern) : Directory.GetFiles(directory, pattern); }
            catch (DirectoryNotFoundException)
            {
                if (!HistoryDirectoryMissing()) throw;
                return new string[0];
            }
        }

        // Return the on-disk spelling of the ID. Image records use it as DPAPI entropy,
        // and Windows can resolve an upper-case query to a lower-case physical filename.
        private string ExistingPath(string id, bool favorite)
        {
            string name = id + (favorite ? FavoriteSuffix : PlainSuffix);
            foreach (string path in MatchingFiles(name, true))
            {
                if (!String.Equals(Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase)) continue;
                if ((File.GetAttributes(path) & FileAttributes.Directory) != 0)
                    throw new IOException("历史记录文件的位置被同名目录占用。");
                return path;
            }
            return null;
        }

        private static string IdFromPath(string path, bool favorite)
        {
            string name = Path.GetFileName(path);
            return name.Substring(0, name.Length - (favorite ? FavoriteSuffix : PlainSuffix).Length);
        }

        internal string[] FilesNewestFirst() { return FilesNewestFirst(false); }

        internal string[] FilesNewestFirst(bool favoritesOnly)
        {
            try
            {
                lock (writeLock)
                {
                    var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (string path in MatchingFiles(favoritesOnly ? "*" + FavoriteSuffix : "*" + PlainSuffix, false))
                    {
                        bool favorite = path.EndsWith(FavoriteSuffix, StringComparison.OrdinalIgnoreCase);
                        if ((!favorite && favoritesOnly) || !path.EndsWith(PlainSuffix, StringComparison.OrdinalIgnoreCase)) continue;
                        string id = IdFromPath(path, favorite);
                        long ticks;
                        if (ParseId(id, out ticks) && !deletedIds.Contains(id)) ids.Add(id);
                    }
                    var sorted = new string[ids.Count];
                    ids.CopyTo(sorted);
                    Array.Sort(sorted, StringComparer.OrdinalIgnoreCase);
                    Array.Reverse(sorted);
                    return sorted;
                }
            }
            catch (Exception error)
            {
                if (!IsStorageError(error)) throw;
                problem = "无法读取本机的历史目录。";
                return new string[0];
            }
        }

        internal bool Contains(string id) { return Exists(id, false); }

        internal bool IsFavorite(string id) { return Exists(id, true); }

        private bool Exists(string id, bool favoriteOnly)
        {
            long ticks;
            if (!ParseId(id, out ticks)) return false;
            lock (writeLock)
            {
                try
                {
                    return !deletedIds.Contains(id) && (ExistingPath(id, true) != null ||
                        (!favoriteOnly && ExistingPath(id, false) != null));
                }
                catch (Exception error)
                {
                    if (!IsStorageError(error)) throw;
                    problem = "无法读取本机的历史目录。";
                    return false;
                }
            }
        }

        internal bool SetFavorite(string id, bool value)
        {
            long ticks;
            if (!ParseId(id, out ticks)) return false;
            lock (writeLock)
            {
                if (deletedIds.Contains(id)) return false;
                try
                {
                    string source = ExistingPath(id, !value);
                    string destination = ExistingPath(id, value);
                    if (source == null) return destination != null;
                    if (destination != null) return false;
                    string originalId = IdFromPath(source, !value);
                    File.Move(source, Path.Combine(directory, originalId + (value ? FavoriteSuffix : PlainSuffix)));
                    return true;
                }
                catch (Exception error)
                {
                    if (!IsStorageError(error)) throw;
                    return false;
                }
            }
        }

        internal ArchivedQuestion Read(string id)
        {
            return ReadRecord(id, true, true);
        }

        internal ArchivedQuestion ReadSummary(string id)
        {
            return ReadRecord(id, false, false);
        }

        // Full-text search needs the answer, but never the (potentially much larger) attachment.
        internal ArchivedQuestion ReadSearchText(string id)
        {
            return ReadRecord(id, true, false);
        }

        internal bool Delete(string id)
        {
            long ticks;
            if (!ParseId(id, out ticks)) return false;
            lock (writeLock)
            {
                try
                {
                    string plain = ExistingPath(id, false);
                    string favorite = ExistingPath(id, true);
                    // External duplicate copies are ambiguous; never partially delete the pair.
                    if (plain != null && favorite != null) return false;
                    if (plain != null || favorite != null) File.Delete(plain ?? favorite);
                }
                catch (Exception error)
                {
                    if (!IsStorageError(error)) throw;
                    return false;
                }
                // A running answer or its retry can still call Save after deletion.
                deletedIds.Add(id);
                return true;
            }
        }

        private ArchivedQuestion ReadRecord(string id, bool includeAnswer, bool includeImage)
        {
            long ticks;
            if (!ParseId(id, out ticks)) return null;
            try
            {
                FileStream opened;
                bool favorite;
                lock (writeLock)
                {
                    if (deletedIds.Contains(id)) return null;
                    string path = ExistingPath(id, true);
                    favorite = path != null;
                    if (!favorite) path = ExistingPath(id, false);
                    if (path == null) return null;
                    id = IdFromPath(path, favorite);
                    opened = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                }
                using (var input = opened)
                using (var reader = new BinaryReader(input))
                {
                    bool hasImage = reader.ReadUInt32() == ImageRecordMagic;
                    long textLength;
                    int imageLength = 0;
                    if (hasImage)
                    {
                        textLength = reader.ReadInt32();
                        imageLength = reader.ReadInt32();
                        if (imageLength <= 0 || imageLength > MaxImageBytes + ProtectionOverhead ||
                            textLength + imageLength != input.Length - input.Position) throw new InvalidDataException();
                    }
                    else
                    {
                        input.Position = 0;
                        textLength = input.Length;
                    }
                    if (textLength <= 0 || textLength > MaxTextBytes + ProtectionOverhead) throw new InvalidDataException();
                    byte[] entropy = hasImage ? Encoding.ASCII.GetBytes(id) : null;
                    byte[] data = ProtectedData.Unprotect(reader.ReadBytes((int)textLength), entropy, DataProtectionScope.CurrentUser);
                    ArchivedQuestion entry;
                    try
                    {
                        using (var fields = new BinaryReader(new MemoryStream(data), Utf8))
                        {
                            if (fields.ReadByte() != 1) throw new InvalidDataException();
                            entry = new ArchivedQuestion { Id = id, DateUtc = new DateTime(ticks, DateTimeKind.Utc),
                                Model = ReadField(fields, data, false), Prompt = ReadField(fields, data, false),
                                Answer = ReadField(fields, data, !includeAnswer), Status = ReadField(fields, data, false),
                                HasImage = hasImage, IsFavorite = favorite };
                            if (fields.BaseStream.Position != data.Length) throw new InvalidDataException();
                        }
                    }
                    finally { Array.Clear(data, 0, data.Length); }
                    if (hasImage && includeImage)
                    {
                        try
                        {
                            byte[] bytes = ProtectedData.Unprotect(reader.ReadBytes(imageLength), entropy, DataProtectionScope.CurrentUser);
                            if (IsPreparedImage(bytes)) entry.ImageBytes = bytes;
                        }
                        catch (CryptographicException) { /* The authenticated text can still be read. */ }
                    }
                    return entry;
                }
            }
            catch (FileNotFoundException) { return null; }
            catch (Exception error)
            {
                if (!IsStorageError(error) && !(error is OverflowException) && !(error is DecoderFallbackException)) throw;
                problem = "有历史记录无法读取。";
                return null;
            }
        }

        // BinaryWriter.Write(string) uses a 7-bit encoded UTF-8 byte length. Check it against
        // the remaining authenticated payload before allocating, and skip answers in summaries.
        private static string ReadField(BinaryReader input, byte[] data, bool skip)
        {
            int length = 0;
            for (int shift = 0; shift <= 28; shift += 7)
            {
                byte part = input.ReadByte();
                if (shift == 28 && (part & 0xF8) != 0) throw new InvalidDataException();
                length |= (part & 127) << shift;
                if ((part & 128) != 0) continue;
                int start = (int)input.BaseStream.Position;
                if (length > data.Length - start) throw new InvalidDataException();
                input.BaseStream.Position += length;
                return skip ? null : Utf8.GetString(data, start, length);
            }
            throw new InvalidDataException();
        }

        private static bool IsPreparedImage(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 24 || bytes.Length > MaxImageBytes) return false;
            if (bytes[0] == 137 && bytes[1] == 80 && bytes[2] == 78 && bytes[3] == 71 &&
                bytes[4] == 13 && bytes[5] == 10 && bytes[6] == 26 && bytes[7] == 10 &&
                bytes[12] == 'I' && bytes[13] == 'H' && bytes[14] == 'D' && bytes[15] == 'R')
            {
                return bytes[16] == 0 && bytes[17] == 0 && bytes[20] == 0 && bytes[21] == 0 &&
                    FitsFrame(BigEndianWord(bytes, 18), BigEndianWord(bytes, 22));
            }
            if (bytes[0] != 0xFF || bytes[1] != 0xD8) return false;
            // JPEG dimensions are in the first Start-of-Frame segment, after optional metadata.
            for (int pos = 2; pos < bytes.Length; )
            {
                if (bytes[pos] != 0xFF) return false;
                while (pos < bytes.Length && bytes[pos] == 0xFF) pos++;
                if (pos + 3 > bytes.Length) return false;
                byte marker = bytes[pos++];
                if (marker == 0xD9 || marker == 0xDA) return false;
                int length = BigEndianWord(bytes, pos);
                if (length < 2 || length > bytes.Length - pos) return false;
                if (marker >= 0xC0 && marker <= 0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC)
                    return length >= 8 && FitsFrame(BigEndianWord(bytes, pos + 5), BigEndianWord(bytes, pos + 3));
                pos += length;
            }
            return false;
        }

        private static int BigEndianWord(byte[] data, int position)
        {
            return data[position] << 8 | data[position + 1];
        }

        private static bool FitsFrame(int width, int height)
        {
            return width > 0 && width <= 1600 && height > 0 && height <= 1600;
        }

        internal void Save(string id, string model, string prompt, string answer, string status)
        {
            Save(id, model, prompt, answer, status, null);
        }

        internal bool Save(string id, string model, string prompt, string answer, string status, byte[] imageBytes)
        {
            long ticks;
            if (!ParseId(id, out ticks)) throw new ArgumentException("Invalid history ID.", "id");
            lock (writeLock)
            {
                if (deletedIds.Contains(id)) return true;
                return WriteRecord(id, model, prompt, answer, status, imageBytes);
            }
        }

        private bool WriteRecord(string id, string model, string prompt, string answer, string status, byte[] imageBytes)
        {
            // A retry replaces its own record. Readers see either the old or the complete new file.
            string staging = null;
            try
            {
                string favorite = ExistingPath(id, true);
                string plain = ExistingPath(id, false);
                if (plain != null && favorite != null) throw new InvalidDataException("Duplicate history ID.");
                string destination = favorite ?? plain ?? Path.Combine(directory, id + PlainSuffix);
                id = IdFromPath(destination, favorite != null);
                staging = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
                bool hasImage = imageBytes != null && imageBytes.Length > 0;
                if (hasImage && !IsPreparedImage(imageBytes)) throw new InvalidDataException();
                long textBytes = (long)Encoding.UTF8.GetByteCount(model) + Encoding.UTF8.GetByteCount(prompt) +
                    Encoding.UTF8.GetByteCount(answer) + Encoding.UTF8.GetByteCount(status);
                if (textBytes + 21 > MaxTextBytes) throw new InvalidDataException();
                byte[] entropy = hasImage ? Encoding.ASCII.GetBytes(id) : null;
                byte[] cipher;
                // Preallocate once so growing the stream cannot strand earlier plaintext buffers.
                using (var memory = new MemoryStream((int)textBytes + 21))
                using (var writer = new BinaryWriter(memory, Encoding.UTF8))
                {
                    byte[] data;
                    try
                    {
                        writer.Write((byte)1);
                        writer.Write(model);
                        writer.Write(prompt);
                        writer.Write(answer);
                        writer.Write(status);
                        writer.Flush();
                        data = memory.ToArray();
                    }
                    finally { Array.Clear(memory.GetBuffer(), 0, (int)memory.Length); }
                    try { cipher = ProtectedData.Protect(data, entropy, DataProtectionScope.CurrentUser); }
                    finally { Array.Clear(data, 0, data.Length); }
                }
                Directory.CreateDirectory(directory);
                using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new BinaryWriter(output))
                {
                    if (hasImage)
                    {
                        byte[] picture = ProtectedData.Protect(imageBytes, entropy, DataProtectionScope.CurrentUser);
                        writer.Write(ImageRecordMagic);
                        writer.Write(cipher.Length);
                        writer.Write(picture.Length);
                        writer.Write(cipher);
                        writer.Write(picture);
                    }
                    else writer.Write(cipher);
                    writer.Flush();
                    output.Flush(true);
                }
                if (File.Exists(destination)) File.Replace(staging, destination, null);
                else File.Move(staging, destination);
                return true;
            }
            catch (Exception error)
            {
                if (!IsStorageError(error)) throw;
                problem = "有问答未能保存，请检查本机历史目录的空间和写入权限。";
                return false;
            }
            finally
            {
                try { if (staging != null) File.Delete(staging); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (SecurityException) { }
            }
        }
    }
}
