using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace MusicPlayer
{
    // ============ 极简 JSON 读写（不依赖任何第三方库） ============
    public static class Json
    {
        public static string Encode(object o)
        {
            StringBuilder sb = new StringBuilder();
            Enc(sb, o, 0);
            return sb.ToString();
        }

        static void Enc(StringBuilder sb, object o, int ind)
        {
            string pad = new string(' ', ind + 2);
            string pad2 = new string(' ', ind);
            if (o == null) { sb.Append("null"); return; }
            if (o is string) { EncStr(sb, (string)o); return; }
            if (o is bool) { sb.Append(((bool)o) ? "true" : "false"); return; }
            if (o is int || o is long || o is decimal || o is JsonReader.LargeNumber)
            { sb.Append(Convert.ToString(o, CultureInfo.InvariantCulture)); return; }
            if (o is double) { sb.Append(((double)o).ToString("0.###", CultureInfo.InvariantCulture)); return; }
            if (o is System.Collections.IDictionary)
            {
                var d = (System.Collections.IDictionary)o;
                if (d.Count == 0) { sb.Append("{}"); return; }
                sb.Append("{\n");
                int i = 0;
                foreach (System.Collections.DictionaryEntry e in d)
                {
                    sb.Append(pad); EncStr(sb, Convert.ToString(e.Key)); sb.Append(": ");
                    Enc(sb, e.Value, ind + 2);
                    if (++i < d.Count) sb.Append(",");
                    sb.Append("\n");
                }
                sb.Append(pad2); sb.Append("}");
                return;
            }
            if (o is System.Collections.IEnumerable)
            {
                bool any = false;
                sb.Append("[");
                System.Text.StringBuilder tmp = new StringBuilder();
                foreach (object item in (System.Collections.IEnumerable)o)
                {
                    if (any) tmp.Append(", ");
                    Enc(tmp, item, ind + 2);
                    any = true;
                }
                sb.Append(tmp.ToString());
                sb.Append("]");
                return;
            }
            EncStr(sb, Convert.ToString(o, CultureInfo.InvariantCulture));
        }

        static void EncStr(StringBuilder sb, string s)
        {
            if (s == null) { sb.Append("null"); return; }
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ' || char.IsSurrogate(c)) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        public static object Decode(string text)
        {
            return text == null ? null : new JsonReader(text).Read();
        }

        // ---------- 便捷读取 ----------
        public static Dictionary<string, object> AsObj(object o) { return o as Dictionary<string, object>; }
        public static string GetStr(Dictionary<string, object> d, string key, string def)
        {
            if (d == null || !d.ContainsKey(key)) return def;
            object v = d[key];
            return v == null ? def : Convert.ToString(v, CultureInfo.InvariantCulture);
        }
        public static int GetInt(Dictionary<string, object> d, string key, int def)
        {
            long value = GetLong(d, key, def);
            return value < int.MinValue || value > int.MaxValue ? def : (int)value;
        }
        public static long GetLong(Dictionary<string, object> d, string key, long def)
        {
            object value;
            if (d == null || !d.TryGetValue(key, out value) || value == null) return def;
            if (value is long) return (long)value;
            decimal number;
            if (value is decimal) number = (decimal)value;
            else if (!decimal.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Float,
                CultureInfo.InvariantCulture, out number)) return def;
            number = Math.Round(number);
            return number < long.MinValue || number > long.MaxValue ? def : (long)number;
        }
        public static bool GetBool(Dictionary<string, object> d, string key, bool def)
        {
            if (d == null || !d.ContainsKey(key)) return def;
            object v = d[key];
            if (v is bool) return (bool)v;
            if (v == null) return def;
            bool b;
            if (bool.TryParse(Convert.ToString(v), out b)) return b;
            double dd;
            if (double.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), out dd)) return dd != 0;
            return def;
        }
        internal static bool IsStringArray(object value)
        {
            var list = value as List<object>;
            if (list == null) return false;
            foreach (object item in list) if (!(item is string)) return false;
            return true;
        }
        public static List<string> GetStrList(Dictionary<string, object> d, string key)
        {
            List<string> res = new List<string>();
            if (d == null || !d.ContainsKey(key)) return res;
            var l = d[key] as List<object>;
            if (l == null) return res;
            foreach (object o in l) if (o != null) res.Add(Convert.ToString(o));
            return res;
        }

        // 读取 {"key":"value"} 形式的字符串字典
        public static Dictionary<string, string> GetStrMap(Dictionary<string, object> d, string key)
        {
            Dictionary<string, string> res = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (d == null || !d.ContainsKey(key)) return res;
            Dictionary<string, object> src = d[key] as Dictionary<string, object>;
            if (src == null) return res;
            foreach (KeyValuePair<string, object> kv in src)
                res[kv.Key] = kv.Value == null ? "" : Convert.ToString(kv.Value, CultureInfo.InvariantCulture);
            return res;
        }
    }

    // ============ 歌单（用户自建，一组本地歌曲路径） ============
    public class PlaylistDef
    {
        public string Name = "";
        public List<string> Paths = new List<string>();
        // 路径 → SHA256（用于重扫描时判断文件是否真的变了）
        public Dictionary<string, string> Hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // 路径 → 歌手/专辑/时长等自带信息（v2.0.1 起；歌单不再依赖曲库。
        // 旧文件没有这一段，读侧回退到「从曲库取」的旧逻辑）
        public Dictionary<string, PlaylistEntry> Entries = new Dictionary<string, PlaylistEntry>(StringComparer.OrdinalIgnoreCase);
        // 内容变更计数：只用于界面缓存失效，不参与序列化
        public int Revision;
        // 当前运行期对应的独立歌单 JSON 文件名（不写入歌单文件 / 设置）
        public string FileName = "";

        public PlaylistDef() { }
        public PlaylistDef(string name) { Name = name; }

        public string HashOf(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            string h;
            return Hashes.TryGetValue(path, out h) ? h : "";
        }

        // 本歌单自己的路径索引：只按路径规范化判重，不看音频内容 / SHA256，也不涉及其它歌单或曲库。
        public HashSet<string> PathKeySet()
        {
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < Paths.Count; i++)
            {
                string key = TrackImport.PathKey(Paths[i]);
                if (key.Length > 0) set.Add(key);
            }
            return set;
        }

        public void SetHash(string path, string hash)
        {
            if (string.IsNullOrEmpty(path)) return;
            if (string.IsNullOrEmpty(hash)) Hashes.Remove(path);
            else Hashes[path] = hash;
        }

        public void DropHashesExcept(List<string> keepPaths)
        {
            if (keepPaths == null) { Hashes.Clear(); return; }
            HashSet<string> keep = new HashSet<string>(keepPaths, StringComparer.OrdinalIgnoreCase);
            List<string> dead = new List<string>();
            foreach (KeyValuePair<string, string> kv in Hashes)
                if (!keep.Contains(kv.Key)) dead.Add(kv.Key);
            for (int i = 0; i < dead.Count; i++) Hashes.Remove(dead[i]);
        }

        // 内容变了就加一：界面用它判断「歌单自带曲目」缓存是否还有效
        public void Touch() { Revision++; }

        public PlaylistEntry EntryOf(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            PlaylistEntry entry;
            return Entries.TryGetValue(path, out entry) ? entry : null;
        }

        public void SetEntry(string path, PlaylistEntry entry)
        {
            if (string.IsNullOrEmpty(path)) return;
            if (entry == null) Entries.Remove(path);
            else Entries[path] = entry;
            Touch();
        }

        public void DropEntriesExcept(List<string> keepPaths)
        {
            if (keepPaths == null) { Entries.Clear(); return; }
            HashSet<string> keep = new HashSet<string>(keepPaths, StringComparer.OrdinalIgnoreCase);
            List<string> dead = new List<string>();
            foreach (KeyValuePair<string, PlaylistEntry> kv in Entries)
                if (!keep.Contains(kv.Key)) dead.Add(kv.Key);
            for (int i = 0; i < dead.Count; i++) Entries.Remove(dead[i]);
        }
    }

    // 歌单自带的一首曲目信息：即使该曲目已从曲库移除，歌单仍能显示与播放。
    // v2.0.0 的 playlists.json 里没有这一层，读侧按「从曲库取」的旧逻辑回退。
    public class PlaylistEntry
    {
        public string Title = "";
        public string Artist = "";
        public string Album = "";
        public string AlbumArtist = "";
        public string Genre = "";
        public double Duration;      // 秒
        public long Size;
        public long MTime;           // 文件修改时间（Unix 秒）
        public int Bitrate;
        public int SampleRate;
        public int Year;
        public int TrackNo;
        public int DiscNo;
        public int Channels;
        public bool Tags = true;     // false = 只有路径等基础信息，标签等后台补齐

        public static PlaylistEntry FromTrack(Track t)
        {
            if (t == null) return null;
            PlaylistEntry e = new PlaylistEntry();
            e.Title = t.Title ?? "";
            e.Artist = t.Artist ?? "";
            e.Album = t.Album ?? "";
            e.AlbumArtist = t.AlbumArtist ?? "";
            e.Genre = t.Genre ?? "";
            e.Duration = t.Duration;
            e.Size = t.Size;
            e.MTime = t.MTime;
            e.Bitrate = t.Bitrate;
            e.SampleRate = t.SampleRate;
            e.Year = t.Year;
            e.TrackNo = t.TrackNo;
            e.DiscNo = t.DiscNo;
            e.Channels = t.Channels;
            e.Tags = t.TagsLoaded && !t.TagsFailed;
            return e;
        }

        // 只覆盖确实有值的字段，避免空字段把已有信息抹掉
        public void ApplyTo(Track t)
        {
            if (t == null) return;
            if (!string.IsNullOrEmpty(Title)) t.Title = Title;
            if (!string.IsNullOrEmpty(Artist)) t.Artist = Artist;
            if (!string.IsNullOrEmpty(Album)) t.Album = Album;
            if (!string.IsNullOrEmpty(AlbumArtist)) t.AlbumArtist = AlbumArtist;
            if (!string.IsNullOrEmpty(Genre)) t.Genre = Genre;
            if (Duration > 0) t.Duration = Duration;
            if (Size > 0) t.Size = Size;
            if (MTime > 0) t.MTime = MTime;
            if (Bitrate > 0) t.Bitrate = Bitrate;
            if (SampleRate > 0) t.SampleRate = SampleRate;
            if (Year > 0) t.Year = Year;
            if (TrackNo > 0) t.TrackNo = TrackNo;
            if (DiscNo > 0) t.DiscNo = DiscNo;
            if (Channels > 0) t.Channels = Channels;
            if (Tags) t.TagsLoaded = true;
        }
    }

    // ============ 设置 ============
    public class Settings
    {
        public List<PlaylistDef> Playlists = new List<PlaylistDef>();
        List<object> legacyPlaylists = new List<object>();
        public int DataVersion = 0;
        public string ActivePlaylist = "";         // 空 = 全部歌曲
        public bool CheckUpdateOnStart = true;     // 启动后自动检查新版本
        public string PlaylistFile = "";           // 旧版单文件位置（仅用于升级迁移，新版本不再写入）
        public string PlaylistDir = "";             // 歌单文件夹；空 = 默认位置（每个歌单一个 JSON）
        public string LibraryFile = "";            // 曲库（全部歌曲）保存位置；空 = 默认位置
        public List<string> LyricsDirs = new List<string>();   // 额外的 .lrc 搜索目录
        public List<string> Folders = new List<string>();
        public Dictionary<string, bool> FolderRecursion = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        public List<string> ExcludeDirs = new List<string>();
        public List<string> Extensions = DefaultExtensions();
        public int Volume = 75;
        public string PlayMode = "repeatAll";      // sequential / repeatAll / repeatOne / shuffle
        public bool Recursive = true;
        public bool ScanOnStart = true;
        public bool RememberState = true;
        public bool UseCache = true;
        public bool ShowCover = true;
        public bool ShowTrackDetails = false;
        public string Theme = "dark";              // dark / light
        public string Engine = "auto";             // auto / winrt / mci
        public bool MinimizeTray = false;          // 关闭窗口时最小化到托盘
        public bool MinimizeToTrayInstead = false;
        public int SeekStep = 5;                   // 快进/快退秒数
        public int HistoryLength = 30;             // 随机播放不重复深度
        public bool StopAfterCurrent = false;
        public int SleepTimerMinutes = 0;          // 0 = 关闭
        public int SortColumn = 0;                 // 0=不排序(原始顺序)
        public bool SortAsc = true;
        public bool LyricsEnabled = true;          // 桌面歌词
        public int LyricsFontSize = 30;
        public int LyricsOpacity = 88;
        public bool LyricsLocked = false;
        public int LyricsX = -1, LyricsY = -1;
        public int LyricsW = 0, LyricsH = 0;       // 0 = 自动尺寸（用户拖动边框后可自定义）
        public int WindowX = -1, WindowY = -1, WindowW = 1080, WindowH = 680;
        public bool MiniAuto = true;               // 播放时无操作自动收起为迷你窗
        public int MiniIdleSeconds = 20;           // 判定“无操作”的秒数
        public bool MiniCorner = true;             // 收起时贴到屏幕右上角
        public int MiniX = -1, MiniY = -1;         // 迷你窗位置（-1 表示右上角）
        public string LastTrack = "";
        public long LastPositionMs = 0;
        public List<string> LastPlaylist = new List<string>();

        public static List<string> DefaultExtensions()
        {
            return new List<string>(new string[] {
                ".mp3", ".wav", ".wma", ".flac", ".m4a", ".aac", ".ogg", ".oga",
                ".opus", ".aif", ".aiff", ".ape", ".wv", ".mp4", ".mka", ".alac"
            });
        }

        public static Settings Load(string file)
        {
            Settings settings;
            return TryLoad(file, out settings) ? settings : new Settings();
        }

        public static bool TryLoad(string file, out Settings settings)
        {
            return DataFiles.TryLoad(file, ReadDocument, out settings);
        }

        static bool ReadDocument(object document, out Settings settings)
        {
            settings = null;
            Dictionary<string, object> d = Json.AsObj(document);
            if (d == null || !SettingsFieldsAreValid(d)) return false;
            object embedded;
            List<PlaylistDef> playlists = new List<PlaylistDef>();
            if (d.TryGetValue("playlists", out embedded) && embedded != null &&
                !PlaylistStore.ReadPlaylists(embedded as List<object>, out playlists)) return false;

            Settings s = new Settings();
            s.Folders = Json.GetStrList(d, "folders");
            object folderOptions;
            if (d.TryGetValue("folderRecursion", out folderOptions))
            {
                var options = Json.AsObj(folderOptions);
                if (options != null)
                {
                    foreach (var option in options)
                    {
                        string path = TrackImport.PathKey(option.Key);
                        if (path.Length > 0 && option.Value is bool) s.FolderRecursion[path] = (bool)option.Value;
                    }
                }
            }
            s.ExcludeDirs = Json.GetStrList(d, "exclude");
            List<string> ex = Json.GetStrList(d, "extensions");
            if (ex.Count > 0) s.Extensions = ex;
            s.Volume = Clamp(Json.GetInt(d, "volume", s.Volume), 0, 100);
            s.PlayMode = Json.GetStr(d, "playMode", s.PlayMode);
            s.Recursive = Json.GetBool(d, "recursive", s.Recursive);
            s.ScanOnStart = Json.GetBool(d, "scanOnStart", s.ScanOnStart);
            s.RememberState = Json.GetBool(d, "rememberState", s.RememberState);
            s.UseCache = Json.GetBool(d, "useCache", s.UseCache);
            s.ShowCover = Json.GetBool(d, "showCover", s.ShowCover);
            s.ShowTrackDetails = Json.GetBool(d, "showTrackDetails", s.ShowTrackDetails);
            s.Theme = Json.GetStr(d, "theme", s.Theme);
            s.Engine = Json.GetStr(d, "engine", s.Engine);
            s.MinimizeToTrayInstead = Json.GetBool(d, "minimizeTray", s.MinimizeToTrayInstead);
            s.SeekStep = Clamp(Json.GetInt(d, "seekStep", s.SeekStep), 1, 60);
            s.HistoryLength = Clamp(Json.GetInt(d, "history", s.HistoryLength), 2, 500);
            s.StopAfterCurrent = Json.GetBool(d, "stopAfterCurrent", false);
            s.SleepTimerMinutes = Json.GetInt(d, "sleepTimer", 0);
            s.SortColumn = Json.GetInt(d, "sortColumn", 0);
            s.SortAsc = Json.GetBool(d, "sortAsc", true);
            s.LyricsEnabled = Json.GetBool(d, "lyrics", s.LyricsEnabled);
            s.LyricsFontSize = Clamp(Json.GetInt(d, "lyricsSize", s.LyricsFontSize), 14, 64);
            s.LyricsOpacity = Clamp(Json.GetInt(d, "lyricsOpacity", s.LyricsOpacity), 25, 100);
            s.LyricsLocked = Json.GetBool(d, "lyricsLocked", s.LyricsLocked);
            s.LyricsX = Json.GetInt(d, "lyricsX", -1);
            s.LyricsY = Json.GetInt(d, "lyricsY", -1);
            s.LyricsW = Json.GetInt(d, "lyricsW", 0);
            s.LyricsH = Json.GetInt(d, "lyricsH", 0);
            s.WindowX = Json.GetInt(d, "winX", -1);
            s.WindowY = Json.GetInt(d, "winY", -1);
            s.WindowW = Json.GetInt(d, "winW", 1080);
            s.WindowH = Json.GetInt(d, "winH", 680);
            s.MiniAuto = Json.GetBool(d, "miniAuto", s.MiniAuto);
            s.MiniIdleSeconds = Clamp(Json.GetInt(d, "miniIdle", s.MiniIdleSeconds), 3, 3600);
            s.MiniCorner = Json.GetBool(d, "miniCorner", s.MiniCorner);
            s.MiniX = Json.GetInt(d, "miniX", -1);
            s.MiniY = Json.GetInt(d, "miniY", -1);
            s.LastTrack = Json.GetStr(d, "lastTrack", "");
            s.LastPositionMs = Json.GetLong(d, "lastPos", 0);
            s.LastPlaylist = Json.GetStrList(d, "lastPlaylist");
            s.Playlists = playlists;
            if (embedded != null) s.legacyPlaylists = (List<object>)embedded;
            s.DataVersion = Json.GetInt(d, "dataVersion", 0);
            s.ActivePlaylist = Json.GetStr(d, "activePlaylist", "");
            s.CheckUpdateOnStart = Json.GetBool(d, "checkUpdate", true);
            s.PlaylistFile = Json.GetStr(d, "playlistFile", "");
            s.PlaylistDir = Json.GetStr(d, "playlistDir", "");
            s.LibraryFile = Json.GetStr(d, "libraryFile", "");
            s.LyricsDirs = Json.GetStrList(d, "lyricsDirs");
            settings = s;
            return true;
        }

        static bool SettingsFieldsAreValid(Dictionary<string, object> fields)
        {
            foreach (KeyValuePair<string, object> field in fields)
            {
                if (field.Value == null) continue;
                switch (field.Key)
                {
                    case "folders": case "exclude": case "extensions": case "lastPlaylist": case "lyricsDirs":
                        if (!Json.IsStringArray(field.Value)) return false;
                        break;
                    case "volume": case "playMode": case "recursive": case "scanOnStart": case "rememberState":
                    case "useCache": case "showCover": case "showTrackDetails": case "theme": case "engine":
                    case "minimizeTray": case "seekStep": case "history": case "stopAfterCurrent": case "sleepTimer":
                    case "sortColumn": case "sortAsc": case "lyrics": case "lyricsSize": case "lyricsOpacity":
                    case "lyricsLocked": case "lyricsX": case "lyricsY": case "lyricsW": case "lyricsH":
                    case "winX": case "winY": case "winW": case "winH": case "miniAuto": case "miniIdle":
                    case "miniCorner": case "miniX": case "miniY": case "lastTrack": case "lastPos":
                    case "dataVersion": case "activePlaylist": case "checkUpdate": case "playlistFile": case "playlistDir": case "libraryFile":
                        if (field.Value is List<object> || field.Value is Dictionary<string, object>) return false;
                        break;
                }
            }
            return true;
        }

        public bool IncludeSubfolders(string folder)
        {
            bool include;
            return FolderRecursion.TryGetValue(TrackImport.PathKey(folder), out include) ? include : Recursive;
        }

        // The standalone playlist store is authoritative only after it loads or saves successfully.
        public void ClearLegacyPlaylists()
        {
            legacyPlaylists.Clear();
        }

        public PlaylistDef FindPlaylist(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            foreach (PlaylistDef p in Playlists)
                if (string.Equals(p.Name, name, StringComparison.Ordinal)) return p;
            return null;
        }

        // 旧版单文件歌单的位置（仅升级迁移时作为来源；歌单默认在用户目录，不写程序文件夹）
        public string ResolveLegacyPlaylistFile()
        {
            string f = PlaylistFile;
            if (!string.IsNullOrEmpty(f))
            {
                try
                {
                    if (Path.IsPathRooted(f)) return f;
                    return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, f);
                }
                catch { }
            }
            return PlaylistStore.DefaultPath;
        }

        // 每个歌单一个独立 JSON 的文件夹；旧版自定义单文件会迁移到它旁边的 playlists 子目录。
        public string ResolvePlaylistDir()
        {
            string d = PlaylistDir;
            if (!string.IsNullOrEmpty(d))
            {
                try
                {
                    if (Path.IsPathRooted(d)) return d;
                    return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, d);
                }
                catch { }
            }
            if (!string.IsNullOrEmpty(PlaylistFile))
            {
                try
                {
                    string parent = Path.GetDirectoryName(ResolveLegacyPlaylistFile());
                    if (!string.IsNullOrEmpty(parent)) return Path.Combine(parent, PlaylistStore.PlaylistsFolderName);
                }
                catch { }
            }
            return PlaylistStore.DefaultPlaylistsDir;
        }

        // 曲库（全部歌曲）默认也放在用户目录，不写进程序文件夹
        public string ResolveLibraryFile()
        {
            string f = LibraryFile;
            if (!string.IsNullOrEmpty(f))
            {
                try
                {
                    if (Path.IsPathRooted(f)) return f;
                    return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, f);
                }
                catch { }
            }
            return LibraryStore.DefaultPath;
        }

        public bool Save(string file)
        {
            try
            {
                Dictionary<string, object> d = new Dictionary<string, object>();
                d["dataVersion"] = DataVersion;
                d["folders"] = Folders;
                d["folderRecursion"] = FolderRecursion;
                d["exclude"] = ExcludeDirs;
                d["extensions"] = Extensions;
                d["volume"] = Volume;
                d["playMode"] = PlayMode;
                d["recursive"] = Recursive;
                d["scanOnStart"] = ScanOnStart;
                d["rememberState"] = RememberState;
                d["useCache"] = UseCache;
                d["showCover"] = ShowCover;
                d["showTrackDetails"] = ShowTrackDetails;
                d["theme"] = Theme;
                d["engine"] = Engine;
                d["minimizeTray"] = MinimizeToTrayInstead;
                d["seekStep"] = SeekStep;
                d["history"] = HistoryLength;
                d["stopAfterCurrent"] = StopAfterCurrent;
                d["sleepTimer"] = SleepTimerMinutes;
                d["sortColumn"] = SortColumn;
                d["sortAsc"] = SortAsc;
                d["lyrics"] = LyricsEnabled;
                d["lyricsSize"] = LyricsFontSize;
                d["lyricsOpacity"] = LyricsOpacity;
                d["lyricsLocked"] = LyricsLocked;
                d["lyricsX"] = LyricsX;
                d["lyricsY"] = LyricsY;
                d["lyricsW"] = LyricsW;
                d["lyricsH"] = LyricsH;
                d["winX"] = WindowX;
                d["winY"] = WindowY;
                d["winW"] = WindowW;
                d["winH"] = WindowH;
                d["miniAuto"] = MiniAuto;
                d["miniIdle"] = MiniIdleSeconds;
                d["miniCorner"] = MiniCorner;
                d["miniX"] = MiniX;
                d["miniY"] = MiniY;
                d["lastTrack"] = LastTrack;
                d["lastPos"] = LastPositionMs;
                d["lastPlaylist"] = LastPlaylist;
                // 保留尚未迁移到独立文件的旧歌单。
                d["playlists"] = legacyPlaylists;
                d["activePlaylist"] = ActivePlaylist;
                d["checkUpdate"] = CheckUpdateOnStart;
                d["playlistFile"] = PlaylistFile;
                d["playlistDir"] = PlaylistDir;
                d["libraryFile"] = LibraryFile;
                d["lyricsDirs"] = LyricsDirs;
                return DataFiles.Save<Settings>(file, Json.Encode(d), ReadDocument);
            }
            catch { return false; }
        }

        public static int Clamp(int v, int lo, int hi) { return v < lo ? lo : (v > hi ? hi : v); }
    }

    // ============ 歌单存储（v4：每个歌单一个独立 JSON 文件；旧合并文件只用于升级迁移） ============
    public static class PlaylistStore
    {
        public const string FileName = "playlists.json"; // 旧版合并文件，仅用于升级迁移与兼容读取
        public const string PlaylistsFolderName = "playlists";
        public const string MarkerFileName = ".playlists-v4";
        public const int SingleFileVersion = 4;
        public const int LegacyFileVersion = 3;

        public static string DefaultDir
        {
            get
            {
                try
                {
                    return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LightMusicPlayer");
                }
                catch { return Path.GetTempPath(); }
            }
        }

        public static string DefaultPlaylistsDir { get { return Path.Combine(DefaultDir, PlaylistsFolderName); } }

        // 旧版合并文件位置（迁移来源，也兼容测试与旧数据）
        public static string DefaultPath { get { return Path.Combine(DefaultDir, FileName); } }

        // ---------- 旧版合并格式（兼容读取；Save 保留给旧数据和测试） ----------
        public static List<PlaylistDef> Load(string file)
        {
            List<PlaylistDef> entries;
            TryLoad(file, out entries);
            return entries;
        }

        public static bool TryLoad(string file, out List<PlaylistDef> entries)
        {
            if (DataFiles.TryLoad(file, ReadDocument, out entries)) return true;
            entries = new List<PlaylistDef>();
            return false;
        }

        public static bool Exists(string file) { return DataFiles.Exists(file); }

        static bool ReadDocument(object document, out List<PlaylistDef> entries)
        {
            var root = Json.AsObj(document);
            object value;
            if (root != null) document = root.TryGetValue("playlists", out value) ? value : null;
            return ReadPlaylists(document as List<object>, out entries);
        }

        internal static bool ReadPlaylists(List<object> records, out List<PlaylistDef> entries)
        {
            entries = null;
            if (records == null) return false;
            var result = new List<PlaylistDef>(records.Count);
            foreach (object record in records)
            {
                PlaylistDef playlist;
                if (!ReadRecord(Json.AsObj(record), out playlist)) return false;
                result.Add(playlist);
            }
            entries = result;
            return true;
        }

        static bool ReadRecord(Dictionary<string, object> fields, out PlaylistDef playlist)
        {
            playlist = null;
            object name, tracks, hashes;
            if (fields == null || !fields.TryGetValue("name", out name) || string.IsNullOrEmpty(name as string))
                return false;
            if (fields.TryGetValue("tracks", out tracks) && tracks != null && !Json.IsStringArray(tracks)) return false;
            if (fields.TryGetValue("hashes", out hashes) && hashes != null)
            {
                var hashMap = Json.AsObj(hashes);
                if (hashMap == null) return false;
                foreach (object hash in hashMap.Values) if (hash != null && !(hash is string)) return false;
            }
            var p = new PlaylistDef((string)name);
            p.Paths = Json.GetStrList(fields, "tracks");
            p.Hashes = Json.GetStrMap(fields, "hashes");
            ReadEntries(fields, p);
            playlist = p;
            return true;
        }

        // entries 段是 v2.0.1 新增的。缺失、类型不对、个别记录损坏都只按「从曲库取」回退，
        // 绝不能因此判定整个歌单文件无效——升级不能丢歌单。
        static void ReadEntries(Dictionary<string, object> fields, PlaylistDef playlist)
        {
            object raw;
            if (fields == null || !fields.TryGetValue("entries", out raw) || raw == null) return;
            var map = Json.AsObj(raw);
            if (map == null) return;
            foreach (KeyValuePair<string, object> item in map)
            {
                if (string.IsNullOrEmpty(item.Key)) continue;
                var fields2 = Json.AsObj(item.Value);
                if (fields2 == null) continue;
                PlaylistEntry e = new PlaylistEntry();
                e.Title = EntryStr(fields2, "t");
                e.Artist = EntryStr(fields2, "a");
                e.Album = EntryStr(fields2, "al");
                e.AlbumArtist = EntryStr(fields2, "aa");
                e.Genre = EntryStr(fields2, "g");
                e.Duration = Json.GetLong(fields2, "dur", 0) / 1000.0;
                e.Size = Json.GetLong(fields2, "sz", 0);
                e.MTime = Json.GetLong(fields2, "mt", 0);
                e.Bitrate = Json.GetInt(fields2, "br", 0);
                e.SampleRate = Json.GetInt(fields2, "sr", 0);
                e.Year = Json.GetInt(fields2, "y", 0);
                e.TrackNo = Json.GetInt(fields2, "n", 0);
                e.DiscNo = Json.GetInt(fields2, "dn", 0);
                e.Channels = Json.GetInt(fields2, "ch", 0);
                e.Tags = Json.GetBool(fields2, "ht", true);
                playlist.Entries[item.Key] = e;
            }
        }

        // 只接受标量：结构型值说明文件被改坏了，按缺失处理
        static string EntryStr(Dictionary<string, object> d, string key)
        {
            object value;
            if (d == null || !d.TryGetValue(key, out value) || value == null) return "";
            if (value is Dictionary<string, object> || value is List<object>) return "";
            return Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        static Dictionary<string, object> RecordJson(PlaylistDef p)
        {
            if (p == null || string.IsNullOrEmpty(p.Name) || p.Paths == null) return null;
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["name"] = p.Name;
            d["tracks"] = p.Paths;
            Dictionary<string, object> hs = new Dictionary<string, object>();
            for (int i = 0; i < p.Paths.Count; i++)
            {
                string path = p.Paths[i];
                if (path == null) return null;
                string h = p.HashOf(path);
                if (!string.IsNullOrEmpty(h)) hs[path] = h;
            }
            d["hashes"] = hs;
            d["entries"] = EntriesJson(p);
            return d;
        }

        public static bool Save(string file, List<PlaylistDef> list)
        {
            try
            {
                List<object> arr = new List<object>();
                if (list != null)
                {
                    foreach (PlaylistDef p in list)
                    {
                        Dictionary<string, object> d = RecordJson(p);
                        if (d == null) return false;
                        arr.Add(d);
                    }
                }
                Dictionary<string, object> root = new Dictionary<string, object>();
                root["version"] = LegacyFileVersion;
                root["playlists"] = arr;
                return DataFiles.Save<List<PlaylistDef>>(file, Json.Encode(root), ReadDocument);
            }
            catch { return false; }
        }

        // ---------- 独立歌单 JSON ----------
        // 格式：{ "version": 4, "name": ..., "tracks": [...], "hashes": {...}, "entries": {...} }
        static bool ReadSingleDocument(object document, out PlaylistDef entry)
        {
            entry = null;
            return ReadRecord(Json.AsObj(document), out entry);
        }

        public static bool TryLoadOne(string file, out PlaylistDef entry)
        {
            DataFiles.FileHealth health;
            return DataFiles.TryLoadPrimary<PlaylistDef>(file, ReadSingleDocument, out entry, out health);
        }

        public static bool SaveOne(string file, PlaylistDef p)
        {
            try
            {
                Dictionary<string, object> d = RecordJson(p);
                if (d == null) return false;
                d["version"] = SingleFileVersion;
                return DataFiles.Save<PlaylistDef>(file, Json.Encode(d), ReadSingleDocument);
            }
            catch { return false; }
        }

        public class PlaylistLoadReport
        {
            public int DataFiles;
            public List<string> DamagedFiles = new List<string>();
            public List<string> DuplicateFiles = new List<string>();
        }

        // 读取歌单文件夹：每个 .json 独立解析，坏文件只跳过它自己，不影响其它歌单。
        public static List<PlaylistDef> LoadDirectory(string dir, out PlaylistLoadReport report)
        {
            report = new PlaylistLoadReport();
            var res = new List<PlaylistDef>();
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return res;
            string[] files;
            try { files = Directory.GetFiles(dir, "*.json"); }
            catch { return res; }
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (string file in files)
            {
                report.DataFiles++;
                PlaylistDef pd;
                DataFiles.FileHealth health;
                if (DataFiles.TryLoadPrimary<PlaylistDef>(file, ReadSingleDocument, out pd, out health))
                {
                    if (pd == null || string.IsNullOrEmpty(pd.Name)) { report.DamagedFiles.Add(file); continue; }
                    if (!names.Add(pd.Name)) { report.DuplicateFiles.Add(file); continue; }
                    pd.FileName = Path.GetFileName(file);
                    res.Add(pd);
                }
                else if (health == DataFiles.FileHealth.Damaged)
                {
                    report.DamagedFiles.Add(file);
                }
            }
            return res;
        }

        public static bool HasAnyDataFiles(string dir)
        {
            try { return !string.IsNullOrEmpty(dir) && Directory.Exists(dir) && Directory.GetFiles(dir, "*.json").Length > 0; }
            catch { return false; }
        }

        public static string MarkerPath(string dir) { return Path.Combine(dir, MarkerFileName); }

        public static bool HasMarker(string dir)
        {
            try { return !string.IsNullOrEmpty(dir) && File.Exists(MarkerPath(dir)); }
            catch { return false; }
        }

        public static bool WriteMarker(string dir)
        {
            try
            {
                if (string.IsNullOrEmpty(dir)) return false;
                Directory.CreateDirectory(dir);
                File.WriteAllText(MarkerPath(dir), "v4" + Environment.NewLine, new UTF8Encoding(false));
                return true;
            }
            catch { return false; }
        }

        // 生成只含安全文件名字符的 JSON 文件名；重名或与已有文件冲突时自动加 (2)、(3)…
        public static string NewFileName(string dir, string name, IEnumerable<string> reserved)
        {
            string baseName = SafeBaseName(name);
            HashSet<string> used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (reserved != null)
                foreach (string f in reserved)
                    if (!string.IsNullOrEmpty(f)) used.Add(Path.GetFileName(f));
            for (int n = 1; n < 1000; n++)
            {
                string candidate = (n == 1 ? baseName : baseName + " (" + n.ToString(CultureInfo.InvariantCulture) + ")") + ".json";
                if (used.Contains(candidate)) continue;
                if (!string.IsNullOrEmpty(dir))
                {
                    try
                    {
                        string full = Path.Combine(dir, candidate);
                        if (File.Exists(full) || File.Exists(full + ".bak")) continue;
                    }
                    catch { }
                }
                return candidate;
            }
            return "playlist-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".json";
        }

        static string SafeBaseName(string name)
        {
            if (string.IsNullOrEmpty(name)) name = "playlist";
            char[] bad = Path.GetInvalidFileNameChars();
            StringBuilder sb = new StringBuilder(name.Length);
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                sb.Append(Array.IndexOf(bad, c) >= 0 ? '_' : c);
            }
            string r = sb.ToString().Trim().TrimEnd('.').Trim();
            if (r.Length == 0) r = "playlist";
            if (r.Length > 80) r = r.Substring(0, 80).TrimEnd();
            if (r.Length == 0) r = "playlist";
            string[] reserved = new string[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };
            for (int i = 0; i < reserved.Length; i++)
                if (string.Equals(r, reserved[i], StringComparison.OrdinalIgnoreCase)) { r = "_" + r; break; }
            return r;
        }

        // 保存一个歌单到它自己的 JSON 文件；FileName 为空或与其它歌单冲突时自动分配文件名。
        public static bool SavePlaylistFile(string dir, PlaylistDef pd, IEnumerable<string> otherFileNames, out string error)
        {
            error = "";
            if (pd == null) { error = "歌单不存在"; return false; }
            if (string.IsNullOrEmpty(dir)) { error = "歌单目录为空"; return false; }
            try
            {
                Directory.CreateDirectory(dir);
                HashSet<string> reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (otherFileNames != null)
                    foreach (string f in otherFileNames)
                        if (!string.IsNullOrEmpty(f)) reserved.Add(Path.GetFileName(f));
                string fname = pd.FileName ?? "";
                bool valid = !string.IsNullOrEmpty(fname)
                    && string.Equals(Path.GetFileName(fname), fname, StringComparison.Ordinal)
                    && fname.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
                if (valid)
                {
                    char[] bad = Path.GetInvalidFileNameChars();
                    for (int i = 0; i < fname.Length; i++)
                        if (Array.IndexOf(bad, fname[i]) >= 0) { valid = false; break; }
                }
                if (!valid || reserved.Contains(fname))
                    fname = NewFileName(dir, pd.Name, reserved);
                string full = Path.Combine(dir, fname);
                if (!SaveOne(full, pd)) { error = full; return false; }
                pd.FileName = fname;
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        public static bool DeletePlaylistFile(string dir, PlaylistDef pd, out string error)
        {
            error = "";
            if (pd == null || string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(pd.FileName)) return true;
            string full = Path.Combine(dir, Path.GetFileName(pd.FileName));
            try
            {
                if (File.Exists(full)) File.Delete(full);
            }
            catch (Exception ex) { error = ex.Message; return false; }
            try
            {
                string backup = full + ".bak";
                if (File.Exists(backup)) File.Delete(backup);
            }
            catch { }
            return true;
        }

        static Dictionary<string, object> EntriesJson(PlaylistDef p)
        {
            Dictionary<string, object> res = new Dictionary<string, object>();
            if (p.Entries == null || p.Entries.Count == 0) return res;
            for (int i = 0; i < p.Paths.Count; i++)
            {
                PlaylistEntry e = p.EntryOf(p.Paths[i]);
                if (e == null) continue;
                Dictionary<string, object> d = new Dictionary<string, object>();
                d["t"] = e.Title ?? "";
                d["a"] = e.Artist ?? "";
                d["al"] = e.Album ?? "";
                d["aa"] = e.AlbumArtist ?? "";
                d["g"] = e.Genre ?? "";
                d["dur"] = (long)Math.Round(e.Duration * 1000.0);   // 毫秒，避免浮点落盘
                d["sz"] = e.Size;
                d["mt"] = e.MTime;
                d["br"] = e.Bitrate;
                d["sr"] = e.SampleRate;
                d["y"] = e.Year;
                d["n"] = e.TrackNo;
                d["dn"] = e.DiscNo;
                d["ch"] = e.Channels;
                d["ht"] = e.Tags;
                res[p.Paths[i]] = d;
            }
            return res;
        }
    }

    // ============ 曲库文件（「全部歌曲」的歌曲列表，位置可自定义） ============
    public static class LibraryStore
    {
        public const string FileName = "library.json";

        public static string DefaultDir { get { return PlaylistStore.DefaultDir; } }

        public static string DefaultPath { get { return Path.Combine(DefaultDir, FileName); } }

        public static List<LibraryEntry> Load(string file)
        {
            List<LibraryEntry> entries;
            TryLoad(file, out entries);
            return entries;
        }

        public static bool TryLoad(string file, out List<LibraryEntry> entries)
        {
            if (DataFiles.TryLoad(file, ReadDocument, out entries)) return true;
            entries = new List<LibraryEntry>();
            return false;
        }

        public static bool Exists(string file) { return DataFiles.Exists(file); }

        static bool ReadDocument(object document, out List<LibraryEntry> entries)
        {
            entries = null;
            var root = Json.AsObj(document);
            object value;
            if (root != null) document = root.TryGetValue("tracks", out value) ? value : null;
            var tracks = document as List<object>;
            if (tracks == null) return false;
            var result = new List<LibraryEntry>(tracks.Count);
            foreach (object item in tracks)
            {
                LibraryEntry entry = ParseEntry(item);
                if (entry == null || entry.Path.Length == 0) return false;
                result.Add(entry);
            }
            entries = result;
            return true;
        }

        // 兼容旧的字符串数组与新的对象数组
        static LibraryEntry ParseEntry(object item)
        {
            string plain = item as string;
            if (plain != null) return new LibraryEntry(plain);

            var fields = Json.AsObj(item);
            object path, hash;
            if (fields == null || !fields.TryGetValue("p", out path) || !(path is string)) return null;
            if (fields.TryGetValue("sha256", out hash) && hash != null && !(hash is string)) return null;
            var entry = new LibraryEntry((string)path);
            entry.Hash = hash as string ?? "";
            entry.Size = Json.GetLong(fields, "size", 0);
            entry.MTime = Json.GetLong(fields, "mtime", 0);
            return entry;
        }

        public static bool Save(string file, List<LibraryEntry> tracks)
        {
            try
            {
                List<object> arr = new List<object>();
                if (tracks != null)
                {
                    for (int i = 0; i < tracks.Count; i++)
                    {
                        LibraryEntry e = tracks[i];
                        if (e == null || string.IsNullOrEmpty(e.Path)) continue;
                        Dictionary<string, object> d = new Dictionary<string, object>();
                        d["p"] = e.Path;
                        d["sha256"] = e.Hash ?? "";
                        d["size"] = e.Size;
                        d["mtime"] = e.MTime;
                        arr.Add(d);
                    }
                }

                Dictionary<string, object> root = new Dictionary<string, object>();
                root["version"] = 2;
                root["savedAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                root["tracks"] = arr;
                return DataFiles.Save<List<LibraryEntry>>(file, Json.Encode(root), ReadDocument);
            }
            catch { return false; }
        }
    }

    // 曲库中的一条记录：路径 + 文件校验信息
    public class LibraryEntry
    {
        public string Path = "";
        public string Hash = "";
        public long Size;
        public long MTime;      // Unix 秒

        public LibraryEntry() { }
        public LibraryEntry(string path) { Path = path; }
    }
}
