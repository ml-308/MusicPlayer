using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Security;
using System.Text;

namespace MusicPlayer
{
    // JSON grammar with bounded recursion and a required end of input.
    internal sealed class JsonReader
    {
        const int MaxDepth = 64;
        readonly string text;
        int position;

        public JsonReader(string text) { this.text = text; }

        public object Read()
        {
            object value = ReadValue(0);
            SkipSpace();
            if (position != text.Length) throw InvalidJson();
            return value;
        }

        object ReadValue(int depth)
        {
            SkipSpace();
            if (depth > MaxDepth || position == text.Length) throw InvalidJson();
            switch (text[position])
            {
                case '{': return ReadObject(depth);
                case '[': return ReadArray(depth);
                case '"': return ReadString();
                case 't': ReadLiteral("true"); return true;
                case 'f': ReadLiteral("false"); return false;
                case 'n': ReadLiteral("null"); return null;
                default: return ReadNumber();
            }
        }

        Dictionary<string, object> ReadObject(int depth)
        {
            position++;
            var fields = new Dictionary<string, object>(StringComparer.Ordinal);
            SkipSpace();
            if (Take('}')) return fields;
            do
            {
                SkipSpace();
                string key = ReadString();
                SkipSpace();
                if (!Take(':') || fields.ContainsKey(key)) throw InvalidJson();
                fields.Add(key, ReadValue(depth + 1));
                SkipSpace();
                if (Take('}')) return fields;
            } while (Take(','));
            throw InvalidJson();
        }

        List<object> ReadArray(int depth)
        {
            position++;
            var items = new List<object>();
            SkipSpace();
            if (Take(']')) return items;
            do
            {
                items.Add(ReadValue(depth + 1));
                SkipSpace();
                if (Take(']')) return items;
            } while (Take(','));
            throw InvalidJson();
        }

        string ReadString()
        {
            if (!Take('"')) throw InvalidJson();
            var value = new StringBuilder();
            while (position < text.Length)
            {
                char c = text[position++];
                if (c == '"') return value.ToString();
                if (c < ' ') throw InvalidJson();
                if (c != '\\') { value.Append(c); continue; }
                if (position == text.Length) throw InvalidJson();
                switch (text[position++])
                {
                    case '"': value.Append('"'); break;
                    case '\\': value.Append('\\'); break;
                    case '/': value.Append('/'); break;
                    case 'b': value.Append('\b'); break;
                    case 'f': value.Append('\f'); break;
                    case 'n': value.Append('\n'); break;
                    case 'r': value.Append('\r'); break;
                    case 't': value.Append('\t'); break;
                    case 'u': value.Append(ReadHexChar()); break;
                    default: throw InvalidJson();
                }
            }
            throw InvalidJson();
        }

        char ReadHexChar()
        {
            if (text.Length - position < 4) throw InvalidJson();
            int value = 0;
            for (int i = 0; i < 4; i++)
            {
                char c = text[position++];
                int digit;
                if (c >= '0' && c <= '9') digit = c - '0';
                else if (c >= 'a' && c <= 'f') digit = c - 'a' + 10;
                else if (c >= 'A' && c <= 'F') digit = c - 'A' + 10;
                else throw InvalidJson();
                value = 16 * value + digit;
            }
            return (char)value;
        }

        object ReadNumber()
        {
            int start = position;
            Take('-');
            if (!Take('0')) ReadDigits();
            if (Take('.')) ReadDigits();
            if (Take('e') || Take('E'))
            {
                if (!Take('+')) Take('-');
                ReadDigits();
            }
            string token = text.Substring(start, position - start);
            long integer;
            if (long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out integer)) return integer;
            decimal fraction;
            if (decimal.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out fraction)) return fraction;
            // JSON numbers do not have a fixed numeric range.
            return new LargeNumber(token);
        }

        internal sealed class LargeNumber
        {
            readonly string token;
            public LargeNumber(string token) { this.token = token; }
            public override string ToString() { return token; }
        }

        void ReadDigits()
        {
            int start = position;
            while (position < text.Length && text[position] >= '0' && text[position] <= '9') position++;
            if (start == position) throw InvalidJson();
        }

        void ReadLiteral(string literal)
        {
            if (text.Length - position < literal.Length ||
                string.CompareOrdinal(text, position, literal, 0, literal.Length) != 0) throw InvalidJson();
            position += literal.Length;
        }

        void SkipSpace()
        {
            while (position < text.Length)
            {
                char c = text[position];
                if (c != ' ' && c != '\t' && c != '\r' && c != '\n') break;
                position++;
            }
        }

        bool Take(char c)
        {
            if (position == text.Length || text[position] != c) return false;
            position++;
            return true;
        }

        FormatException InvalidJson()
        {
            return new FormatException("Invalid JSON at character " + position.ToString(CultureInfo.InvariantCulture) + ".");
        }
    }

    internal static class DataFiles
    {
        enum ReadStatus { Missing, Invalid, Valid }

        // 单个文件的健康状态，供「不允许静默回退到 .bak」的调用方判断
        internal enum FileHealth { Missing, Valid, Damaged }

        internal const string BackupSuffix = ".bak";
        internal delegate bool ReadDocument<T>(object document, out T data);

        static readonly object gate = new object();
        static readonly UTF8Encoding utf8 = new UTF8Encoding(true, true);
        static readonly UnicodeEncoding utf16LE = new UnicodeEncoding(false, false, true);
        static readonly UnicodeEncoding utf16BE = new UnicodeEncoding(true, false, true);
        static readonly UTF32Encoding utf32LE = new UTF32Encoding(false, false, true);
        static readonly UTF32Encoding utf32BE = new UTF32Encoding(true, false, true);

        public static bool TryLoad<T>(string file, ReadDocument<T> read, out T data)
        {
            data = default(T);
            if (string.IsNullOrEmpty(file)) return false;
            lock (gate)
            {
                byte[] bytes;
                if (Read(file, read, out data, out bytes) == ReadStatus.Valid) return true;
                return Read(file + BackupSuffix, read, out data, out bytes) == ReadStatus.Valid;
            }
        }

        internal static string BackupPath(string file) { return file + BackupSuffix; }

        // 只读这一个文件：不回退 .bak。给「备份里是上一代内容、静默回退等于让已删除的
        // 数据复活」的调用方（playlists.json）用；曲库/设置继续走上面的 TryLoad，行为不变。
        public static bool TryLoadPrimary<T>(string file, ReadDocument<T> read, out T data, out FileHealth health)
        {
            data = default(T);
            health = FileHealth.Missing;
            if (string.IsNullOrEmpty(file)) return false;
            lock (gate)
            {
                byte[] bytes;
                ReadStatus status = Read(file, read, out data, out bytes);
                if (status == ReadStatus.Valid)
                {
                    health = FileHealth.Valid;
                    return true;
                }
                data = default(T);
                health = status == ReadStatus.Invalid ? FileHealth.Damaged : FileHealth.Missing;
                return false;
            }
        }

        public static FileHealth Inspect<T>(string file, ReadDocument<T> read)
        {
            T ignored;
            FileHealth health;
            TryLoadPrimary(file, read, out ignored, out health);
            return health;
        }

        public static bool Exists(string file)
        {
            return !string.IsNullOrEmpty(file) && (MayExist(file) || MayExist(file + BackupSuffix));
        }

        public static bool Save<T>(string file, string content, ReadDocument<T> read)
        {
            if (string.IsNullOrEmpty(file)) return false;
            lock (gate)
            {
                string pending = null;
                string pendingBackup = null;
                try
                {
                    file = Path.GetFullPath(file);
                    string dir = Path.GetDirectoryName(file);
                    string backup = BackupPath(file);
                    T ignored;
                    byte[] primaryBytes;
                    ReadStatus primary = Read(file, read, out ignored, out primaryBytes);
                    if (primary != ReadStatus.Valid)
                    {
                        byte[] backupBytes;
                        ReadStatus fallback = Read(backup, read, out ignored, out backupBytes);
                        if (fallback != ReadStatus.Valid &&
                            (primary != ReadStatus.Missing || fallback != ReadStatus.Missing)) return false;
                    }

                    Directory.CreateDirectory(dir);
                    using (FileStream stream = OpenTemporary(dir, out pending))
                    {
                        byte[] preamble = utf8.GetPreamble();
                        byte[] payload = utf8.GetBytes(content);
                        stream.Write(preamble, 0, preamble.Length);
                        stream.Write(payload, 0, payload.Length);
                        stream.Flush(true);
                    }

                    if (primary == ReadStatus.Valid)
                    {
                        // Back up the exact bytes that passed validation. A failed primary write
                        // still leaves a usable prior generation in the backup.
                        using (FileStream stream = OpenTemporary(dir, out pendingBackup))
                        {
                            stream.Write(primaryBytes, 0, primaryBytes.Length);
                            stream.Flush(true);
                        }
                        Install(pendingBackup, backup, MayExist(backup));
                        pendingBackup = null;
                    }

                    // With a damaged primary, leave the validated backup untouched.
                    Install(pending, file, primary != ReadStatus.Missing);
                    pending = null;
                    return true;
                }
                catch (Exception ex) { if (!IsFileError(ex)) throw; return false; }
                finally
                {
                    RemoveTemporary(pending);
                    RemoveTemporary(pendingBackup);
                }
            }
        }

        static FileStream OpenTemporary(string directory, out string path)
        {
            path = null;
            string candidate = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            var stream = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            path = candidate;
            return stream;
        }

        [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool MoveFileEx(string source, string destination, int flags);

        static void Install(string pending, string target, bool targetExists)
        {
            // Temporaries live in the same directory, so Windows can atomically rename them.
            const int replaceExisting = 1;
            const int writeThrough = 8;
            if (!MoveFileEx(pending, target, writeThrough | (targetExists ? replaceExisting : 0)))
                throw new IOException(new Win32Exception(Marshal.GetLastWin32Error()).Message);
        }

        static void RemoveTemporary(string file)
        {
            if (file == null) return;
            try { File.Delete(file); }
            catch (Exception ex) { if (!IsFileError(ex)) throw; }
        }

        static ReadStatus Read<T>(string file, ReadDocument<T> read, out T data, out byte[] bytes)
        {
            data = default(T);
            bytes = null;
            try
            {
                byte[] candidate = File.ReadAllBytes(file);
                object document = Json.Decode(DecodeText(candidate));
                T result;
                if (!read(document, out result)) return ReadStatus.Invalid;
                data = result;
                bytes = candidate;
                return ReadStatus.Valid;
            }
            catch (FileNotFoundException) { return MayExist(file) ? ReadStatus.Invalid : ReadStatus.Missing; }
            catch (DirectoryNotFoundException) { return MayExist(file) ? ReadStatus.Invalid : ReadStatus.Missing; }
            catch (FormatException) { return ReadStatus.Invalid; }
            catch (Exception ex) { if (!IsFileError(ex)) throw; return ReadStatus.Invalid; }
        }

        // Match the previous BOM-aware reads while reporting malformed byte sequences.
        static string DecodeText(byte[] bytes)
        {
            if (HasPrefix(bytes, 0xff, 0xfe, 0, 0)) return utf32LE.GetString(bytes, 4, bytes.Length - 4);
            if (HasPrefix(bytes, 0, 0, 0xfe, 0xff)) return utf32BE.GetString(bytes, 4, bytes.Length - 4);
            if (HasPrefix(bytes, 0xff, 0xfe)) return utf16LE.GetString(bytes, 2, bytes.Length - 2);
            if (HasPrefix(bytes, 0xfe, 0xff)) return utf16BE.GetString(bytes, 2, bytes.Length - 2);
            int offset = HasPrefix(bytes, 0xef, 0xbb, 0xbf) ? 3 : 0;
            return utf8.GetString(bytes, offset, bytes.Length - offset);
        }

        static bool HasPrefix(byte[] bytes, params byte[] prefix)
        {
            if (bytes.Length < prefix.Length) return false;
            for (int i = 0; i < prefix.Length; i++)
                if (bytes[i] != prefix[i]) return false;
            return true;
        }

        static bool MayExist(string file)
        {
            try { File.GetAttributes(file); return true; }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
            catch (Exception ex) { if (!IsFileError(ex)) throw; return true; }
        }

        static bool IsFileError(Exception ex)
        {
            return ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException ||
                ex is ArgumentException || ex is NotSupportedException;
        }
    }
}
