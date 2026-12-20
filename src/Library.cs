using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace MusicPlayer
{
    public class Track
    {
        public string Path = "";
        public string Title = "";
        public string Artist = "";
        public string Album = "";
        public string AlbumArtist = "";
        public string Genre = "";
        public int Year;
        public int TrackNo;
        public int TrackTotal;
        public int DiscNo;
        public int Channels;
        public double Duration;
        public int Bitrate;
        public int SampleRate;
        public long Size;
        public string Ext = "";
        public bool TagsLoaded;
        public bool TagsFailed;
        public bool IsOffline;
        public string Lyrics = "";
        public bool LyricsKnown;   // 内嵌歌词状态已读取（Lyrics 为空也可能是确实没有）
        public string Hash = "";      // 文件 SHA256，用于判断内容是否变化
        public long MTime;            // 文件修改时间（Unix 秒）

        string titleFallback;   // 缓存文件名回退值，搜索/绘制时不再反复取文件名

        public string DisplayTitle
        {
            get
            {
                if (!string.IsNullOrEmpty(Title)) return Title;
                if (titleFallback == null)
                {
                    try { titleFallback = Library.TitleFromFileName(Path); }
                    catch { titleFallback = Path; }
                    if (string.IsNullOrEmpty(titleFallback)) titleFallback = Path;
                }
                return titleFallback;
            }
        }

        public string DisplayArtist
        {
            get { return string.IsNullOrEmpty(Artist) ? "未知艺术家" : Artist; }
        }

        public string DisplayAlbum
        {
            get { return string.IsNullOrEmpty(Album) ? "" : Album; }
        }
    }

    public static class Library
    {
        public static readonly string[] Columns = new string[] { "#", "标题", "艺术家", "专辑", "时长", "格式", "比特率", "大小", "文件路径" };

        public static long ToUnix(DateTime t)
        {
            try
            {
                if (t.Kind == DateTimeKind.Unspecified) t = DateTime.SpecifyKind(t, DateTimeKind.Local);
                return (long)(t.ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            }
            catch { return 0; }
        }

        // 分块计算 SHA256，避免把大文件读进内存
        public static string Sha256OfFile(string path)
        {
            FileStream fs = null;
            try
            {
                fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16);
                using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
                {
                    byte[] buf = new byte[1 << 16];
                    while (true)
                    {
                        int n = fs.Read(buf, 0, buf.Length);
                        if (n <= 0) break;
                        sha.TransformBlock(buf, 0, n, null, 0);
                    }
                    sha.TransformFinalBlock(new byte[0], 0, 0);
                    byte[] hash = sha.Hash;
                    if (hash == null) return "";
                    StringBuilder sb = new StringBuilder(hash.Length * 2);
                    for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
                    return sb.ToString();
                }
            }
            catch { return ""; }
            finally { if (fs != null) try { fs.Close(); } catch { } }
        }

        public static string FormatDuration(double seconds)
        {
            if (seconds <= 0 || double.IsNaN(seconds) || double.IsInfinity(seconds)) return "--:--";
            int total = (int)Math.Round(seconds);
            int h = total / 3600, m = (total % 3600) / 60, s = total % 60;
            if (h > 0) return string.Format("{0}:{1:00}:{2:00}", h, m, s);
            return string.Format("{0:00}:{1:00}", m, s);
        }

        public static string FormatSize(long bytes)
        {
            if (bytes <= 0) return "";
            if (bytes >= 1024L * 1024L * 1024L) return (bytes / 1073741824.0).ToString("0.00") + " GB";
            if (bytes >= 1024L * 1024L) return (bytes / 1048576.0).ToString("0.0") + " MB";
            return (bytes / 1024.0).ToString("0") + " KB";
        }

        public static string FormatBitrate(int kbps)
        {
            return kbps > 0 ? (kbps + " kbps") : "";
        }

        // 文本清理：修复编码乱码、合并多余空白
        public static string CleanText(string s)
        {
            return TextDecode.Tidy(TextDecode.Fix(s));
        }

        // 去掉文件名 / 标签开头的音轨号："01 - 晴天" -> "晴天"，"03.标题" -> "标题"
        public static string StripLeadingTrackNumber(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            int i = 0;
            while (i < s.Length && (s[i] == ' ' || s[i] == '\u3000')) i++;
            int start = i;
            while (i < s.Length && s[i] >= '0' && s[i] <= '9') i++;
            if (i == start || i - start > 3) return s.Trim();
            // 音轨号后面必须有分隔符，避免把 "7 Rings" 这类歌名截断
            int j = i;
            while (j < s.Length && (s[j] == ' ' || s[j] == '\u3000')) j++;
            if (j < s.Length && (s[j] == '-' || s[j] == '.' || s[j] == '_' || s[j] == '、' || s[j] == ')' || s[j] == '）'))
            {
                j++;
                while (j < s.Length && (s[j] == ' ' || s[j] == '\u3000')) j++;
                string rest = s.Substring(j).Trim();
                if (rest.Length >= 2) return rest;
            }
            // "01 标题" 这种没有分隔符的，只有位数 >= 2 才认为是音轨号
            if (i - start >= 2 && j > i && j < s.Length)
            {
                string rest = s.Substring(j).Trim();
                if (rest.Length >= 2) return rest;
            }
            return s.Trim();
        }

        // 文件名兜底标题：去掉扩展名、音轨号与常见下载后缀
        public static string TitleFromFileName(string path)
        {
            string name;
            try { name = System.IO.Path.GetFileNameWithoutExtension(path); }
            catch { return path; }
            if (string.IsNullOrEmpty(name)) return "";
            return StripLeadingTrackNumber(CleanText(name));
        }

        // 只读取文件名/大小等基础信息，不打开文件内容（极快）
        public static Track MakeTrack(string path)
        {
            Track t = new Track();
            t.Path = path;
            t.Ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            try
            {
                FileInfo fi = new FileInfo(path);
                t.Size = fi.Length;
                t.MTime = ToUnix(fi.LastWriteTime);
            }
            catch { }
            return t;
        }

        public static void FillTags(Track t, TagCache cache, Settings s)
        {
            try
            {
                bool useCache = (s != null && s.UseCache && cache != null);
                TagInfo info = null;
                if (useCache)
                {
                    // 只有启用缓存时才需要额外读取修改时间
                    DateTime mt = DateTime.MinValue;
                    try { mt = File.GetLastWriteTimeUtc(t.Path); } catch { }
                    info = cache.Get(t.Path, t.Size, mt);
                    if (info == null)
                    {
                        info = TagReader.Read(t.Path);
                        cache.Put(t.Path, t.Size, mt, info);
                    }
                }
                else
                {
                    info = TagReader.Read(t.Path);
                }
                // 缓存里可能是旧版本写入的未清理文本，这里再整理一次
                t.Title = CleanText(info.Title);
                t.Artist = CleanText(info.Artist);
                if (t.Title.Length == 0 && t.Artist.Length > 0)
                {
                    // 「艺术家 - 标题」写进了艺术家字段的情况
                    int sep = t.Artist.IndexOf(" - ", StringComparison.Ordinal);
                    if (sep > 0 && sep < t.Artist.Length - 3)
                    {
                        t.Title = t.Artist.Substring(sep + 3).Trim();
                        t.Artist = t.Artist.Substring(0, sep).Trim();
                    }
                }
                t.Album = info.Album;
                t.AlbumArtist = info.AlbumArtist;
                t.Genre = info.Genre;
                t.Year = info.Year;
                t.TrackNo = info.TrackNo;
                t.TrackTotal = info.TrackTotal;
                t.DiscNo = info.DiscNo;
                t.Channels = info.Channels;
                t.Duration = info.Duration;
                t.Bitrate = info.Bitrate;
                t.SampleRate = info.SampleRate;
                t.Lyrics = info.Lyrics;
                t.TagsLoaded = true;
                t.LyricsKnown = true;
            }
            catch { t.TagsFailed = true; t.TagsLoaded = true; }
        }

        public static List<string> CollectFiles(List<string> folders, Settings s, Func<bool> cancelled, Action<string> progress, bool? recursive = null)
        {
            List<string> res = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string folder in folders)
            {
                if (cancelled != null && cancelled()) break;
                string f = TrackImport.PathKey(folder);
                if (f.Length == 0) continue;
                if (Directory.Exists(f)) Walk(f, s, res, seen, cancelled, progress, recursive ?? s.IncludeSubfolders(f));
                else if (File.Exists(f))
                {
                    if (TagReader.IsAudio(f, s.Extensions) && !seen.Contains(f)) { seen.Add(f); res.Add(f); }
                }
            }
            return res;
        }

        static bool IsExcluded(string dir, List<string> excludes)
        {
            if (excludes == null) return false;
            string name = Path.GetFileName(dir);
            if (name.StartsWith("$") || name.StartsWith(".")) return true;
            foreach (string e in excludes)
            {
                if (string.IsNullOrEmpty(e)) continue;
                if (string.Equals(dir, e, StringComparison.OrdinalIgnoreCase)) return true;
                if (name.Length > 0 && string.Equals(name, e, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        static void Walk(string dir, Settings s, List<string> res, HashSet<string> seen, Func<bool> cancelled, Action<string> progress, bool recursive)
        {
            if (cancelled != null && cancelled()) return;
            if (IsExcluded(dir, s.ExcludeDirs)) return;
            string[] files = null;
            try { files = Directory.GetFiles(dir); }
            catch { return; }
            foreach (string f in files)
            {
                if (cancelled != null && cancelled()) return;
                if (!TagReader.IsAudio(f, s.Extensions)) continue;
                if (seen.Contains(f)) continue;
                seen.Add(f);
                res.Add(f);
                if (progress != null && (res.Count % 64) == 0) progress(dir);
            }
            if (!recursive) return;
            string[] dirs = null;
            try { dirs = Directory.GetDirectories(dir); }
            catch { return; }
            foreach (string d in dirs)
            {
                if (cancelled != null && cancelled()) return;
                Walk(d, s, res, seen, cancelled, progress, recursive);
            }
        }

        // 排序
        public static Comparison<Track> Comparer(int column, bool asc)
        {
            return delegate(Track a, Track b)
            {
                int r = 0;
                switch (column)
                {
                    case 1: r = string.Compare(a.DisplayTitle, b.DisplayTitle, StringComparison.CurrentCultureIgnoreCase); break;
                    case 2: r = string.Compare(a.DisplayArtist, b.DisplayArtist, StringComparison.CurrentCultureIgnoreCase); break;
                    case 3: r = string.Compare(a.DisplayAlbum, b.DisplayAlbum, StringComparison.CurrentCultureIgnoreCase); break;
                    case 4: r = a.Duration.CompareTo(b.Duration); break;
                    case 5: r = string.Compare(a.Ext, b.Ext, StringComparison.OrdinalIgnoreCase); break;
                    case 6: r = a.Bitrate.CompareTo(b.Bitrate); break;
                    case 7: r = a.Size.CompareTo(b.Size); break;
                    case 8: r = string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase); break;
                    default: r = 0; break;
                }
                if (r == 0) r = string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
                return asc ? r : -r;
            };
        }

        public static string SafeName(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = new StringBuilder();
            foreach (char c in s)
            {
                if (char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_' || c == '.' || c == '(' || c == ')' || c > 127) sb.Append(c);
                else sb.Append('_');
            }
            return sb.ToString().Trim();
        }
    }

    // ================= 标签缓存（避免重复解析，加快二次扫描）=================
    public class TagCache
    {
        class Entry
        {
            public long Size;
            public long MTime;
            public string Title = "", Artist = "", Album = "", AlbumArtist = "", Genre = "";
            public int Year, TrackNo, TrackTotal, DiscNo, Channels;
            public double Duration;
            public int Bitrate, SampleRate;
            public string Hash = "";
            public string Lyrics = "";
            public bool LyricsKnown; // 新缓存才带歌词字段；旧缓存需重读一次标签
            public bool HasTags;     // 只有真正读过标签的条目才可用于 Get()
        }

        Dictionary<string, Entry> map = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        bool dirty;
        // 扫描线程、恢复线程与界面线程会同时访问，简单加锁即可
        readonly object gate = new object();

        public static TagCache Load(string file)
        {
            TagCache c = new TagCache();
            try
            {
                if (!File.Exists(file)) return c;
                List<object> arr = Json.Decode(File.ReadAllText(file, Encoding.UTF8)) as List<object>;
                if (arr == null) return c;
                foreach (object o in arr)
                {
                    Dictionary<string, object> d = Json.AsObj(o);
                    if (d == null) continue;
                    string p = Json.GetStr(d, "p", null);
                    if (string.IsNullOrEmpty(p)) continue;
                    Entry e = new Entry();
                    e.Size = Json.GetLong(d, "sz", 0);
                    e.MTime = Json.GetLong(d, "mt", 0);
                    e.Title = Json.GetStr(d, "t", ""); e.Artist = Json.GetStr(d, "a", "");
                    e.Album = Json.GetStr(d, "al", ""); e.AlbumArtist = Json.GetStr(d, "aa", "");
                    e.Genre = Json.GetStr(d, "g", "");
                    e.Year = Json.GetInt(d, "y", 0); e.TrackNo = Json.GetInt(d, "n", 0);
                    e.TrackTotal = Json.GetInt(d, "tt", 0); e.DiscNo = Json.GetInt(d, "dn", 0);
                    e.Channels = Json.GetInt(d, "ch", 0);
                    e.Duration = Json.GetLong(d, "dur", 0) / 1000.0;
                    e.Bitrate = Json.GetInt(d, "br", 0); e.SampleRate = Json.GetInt(d, "sr", 0);
                    e.Hash = Json.GetStr(d, "sha256", "");
                    // "ly" 是 v2.1.1 新增字段。旧缓存没有它：不能把空歌词当成
                    // 「确实没有歌词」，否则升级后内嵌歌词仍会丢失。
                    e.LyricsKnown = d.ContainsKey("ly");
                    e.Lyrics = Json.GetStr(d, "ly", "");
                    e.HasTags = Json.GetBool(d, "ht", true) && e.LyricsKnown;
                    c.map[p] = e;
                }
            }
            catch { }
            return c;
        }

        public void Save(string file)
        {
            try
            {
                List<object> arr = new List<object>();
                lock (gate)
                {
                    if (!dirty) return;
                    foreach (KeyValuePair<string, Entry> kv in map)
                    {
                        Dictionary<string, object> d = new Dictionary<string, object>();
                        Entry e = kv.Value;
                        d["p"] = kv.Key; d["sz"] = e.Size; d["mt"] = e.MTime;
                        d["t"] = e.Title; d["a"] = e.Artist; d["al"] = e.Album; d["aa"] = e.AlbumArtist; d["g"] = e.Genre;
                        d["y"] = e.Year; d["n"] = e.TrackNo;
                        d["tt"] = e.TrackTotal; d["dn"] = e.DiscNo; d["ch"] = e.Channels;
                        d["dur"] = (long)Math.Round(e.Duration * 1000);
                        d["br"] = e.Bitrate; d["sr"] = e.SampleRate;
                        if (!string.IsNullOrEmpty(e.Hash)) d["sha256"] = e.Hash;
                        // 只给真正带歌词状态的条目写 "ly"；从旧缓存原样保留的条目不写，
                        // 这样下次加载仍会被识别为「歌词状态未知」，继续尝试重读。
                        if (e.LyricsKnown) d["ly"] = e.Lyrics ?? "";
                        d["ht"] = e.HasTags && e.LyricsKnown;
                        arr.Add(d);
                    }
                    dirty = false;
                }
                string dir = Path.GetDirectoryName(file);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(file, Json.Encode(arr), new UTF8Encoding(true));
            }
            catch { }
        }

        static long ToUnix(DateTime t)
        {
            try { return (long)(t.ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds; }
            catch { return 0; }
        }

        public TagInfo Get(string path, long size, DateTime mtime)
        {
            Entry e;
            lock (gate)
            {
                if (!map.TryGetValue(path, out e)) return null;
            }
            if (!e.HasTags || !e.LyricsKnown) return null;
            if (e.Size != size) return null;
            long mt = ToUnix(mtime);
            if (e.MTime != mt && mt != 0) return null;
            TagInfo t = new TagInfo();
            t.Title = e.Title; t.Artist = e.Artist; t.Album = e.Album; t.AlbumArtist = e.AlbumArtist;
            t.Genre = e.Genre; t.Year = e.Year; t.TrackNo = e.TrackNo;
            t.TrackTotal = e.TrackTotal; t.DiscNo = e.DiscNo; t.Channels = e.Channels;
            t.Duration = e.Duration; t.Bitrate = e.Bitrate; t.SampleRate = e.SampleRate;
            t.Lyrics = e.Lyrics ?? "";
            return t;
        }

        public void Put(string path, long size, DateTime mtime, TagInfo t)
        {
            long mt = ToUnix(mtime);
            lock (gate)
            {
                Entry e;
                bool same = map.TryGetValue(path, out e) && e.Size == size && e.MTime == mt;
                if (!same) { e = new Entry(); e.Size = size; e.MTime = mt; }
                e.HasTags = true;
                e.Title = t.Title; e.Artist = t.Artist; e.Album = t.Album; e.AlbumArtist = t.AlbumArtist;
                e.Genre = t.Genre; e.Year = t.Year; e.TrackNo = t.TrackNo;
                e.TrackTotal = t.TrackTotal; e.DiscNo = t.DiscNo; e.Channels = t.Channels;
                e.Duration = t.Duration; e.Bitrate = t.Bitrate; e.SampleRate = t.SampleRate;
                e.Lyrics = t.Lyrics ?? "";
                e.LyricsKnown = true;
                map[path] = e;
                dirty = true;
            }
        }

        public void Clear()
        {
            lock (gate) { map.Clear(); dirty = true; }
        }

        // 取缓存的 SHA256（size + mtime 都对得上才用）
        public string GetHash(string path, long size, DateTime mtime)
        {
            Entry e;
            lock (gate)
            {
                if (!map.TryGetValue(path, out e)) return "";
            }
            if (e.Size != size) return "";
            long mt = ToUnix(mtime);
            if (e.MTime != mt && mt != 0) return "";
            return e.Hash ?? "";
        }

        // 记录校验值；元数据变了就作废旧标签（调用方应在 FillTags 之前处理标签）。
        public void PutHash(string path, long size, DateTime mtime, string hash)
        {
            PutHashCore(path, size, mtime, hash, true);
        }

        // 已确认文件内容没变（仅大小/时间变了）时使用：保留旧标签，只更新元数据与哈希。
        public void UpdateHashPreservingTags(string path, long size, DateTime mtime, string hash)
        {
            PutHashCore(path, size, mtime, hash, false);
        }

        void PutHashCore(string path, long size, DateTime mtime, string hash, bool invalidateTagsOnMetadataChange)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(hash)) return;
            long mt = ToUnix(mtime);
            lock (gate)
            {
                Entry e;
                bool isNew = !map.TryGetValue(path, out e);
                if (isNew)
                {
                    e = new Entry();
                    map[path] = e;
                }
                if (isNew || e.Size != size || e.MTime != mt)
                {
                    e.Size = size;
                    e.MTime = mt;
                    if (invalidateTagsOnMetadataChange)
                    {
                        // 元数据变了：旧标签/歌词不再可信，清掉它们，等下一次 FillTags 重新读取。
                        // 否则 FillTags 会拿着旧标签当新内容用。
                        e.Title = ""; e.Artist = ""; e.Album = ""; e.AlbumArtist = ""; e.Genre = "";
                        e.Year = 0; e.TrackNo = 0; e.TrackTotal = 0; e.DiscNo = 0; e.Channels = 0;
                        e.Duration = 0; e.Bitrate = 0; e.SampleRate = 0;
                        e.Lyrics = "";
                        e.LyricsKnown = false;
                        e.HasTags = false;
                        e.Hash = "";
                    }
                    dirty = true;
                }
                if (e.Hash != hash)
                {
                    e.Hash = hash;
                    dirty = true;
                }
            }
        }

        public int Count { get { lock (gate) { return map.Count; } } }
    }
}