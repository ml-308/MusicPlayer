using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MusicPlayer
{
    public class Playlist
    {
        public List<Track> Tracks = new List<Track>();
        public int Current = -1;
        public string Mode = "repeatAll";      // sequential / repeatAll / repeatOne / shuffle
        public bool StopAfterCurrent = false;
        public int HistoryLength = 30;

        List<int> history = new List<int>();
        Random rnd = new Random();

        // 歌单判重规则（原子操作）：只比较规范化后的文件路径，不看内容哈希；
        // have 必须是「本歌单自己」的路径集合，所以同一首歌可以独立存在于多个歌单。
        public static bool TryAddUniquePath(HashSet<string> have, string rawPath, out string normalized)
        {
            normalized = TrackImport.PathKey(rawPath);
            if (string.IsNullOrEmpty(normalized) || have == null || !have.Add(normalized)) return false;
            return true;
        }

        public static string ModeName(string mode)
        {
            if (mode == "sequential") return "顺序播放";
            if (mode == "repeatOne") return "单曲循环";
            if (mode == "shuffle") return "随机播放";
            return "列表循环";
        }

        public static string ModeNext(string mode)
        {
            if (mode == "sequential") return "repeatAll";
            if (mode == "repeatAll") return "repeatOne";
            if (mode == "repeatOne") return "shuffle";
            return "sequential";
        }

        public Track CurrentTrack
        {
            get { return (Current >= 0 && Current < Tracks.Count) ? Tracks[Current] : null; }
        }

        public void Clear()
        {
            Tracks.Clear();
            Current = -1;
            history.Clear();
        }

        public void Add(Track t) { Tracks.Add(t); }

        public void ResetHistory()
        {
            history.Clear();
            if (Current >= 0) history.Add(Current);
        }

        public int NextIndex(bool auto)
        {
            int n = Tracks.Count;
            if (n == 0) return -1;
            if (StopAfterCurrent && auto) return -1;
            if (Current < 0) return 0;
            if (Mode == "repeatOne") return auto ? Current : ((Current + 1) % n);
            if (Mode == "shuffle")
            {
                if (n == 1) return 0;
                int tries = 0;
                while (tries++ < 200)
                {
                    int k = rnd.Next(n);
                    if (k == Current) continue;
                    if (history.Contains(k)) continue;
                    Push(k);
                    return k;
                }
                int fallback = rnd.Next(n);
                if (fallback == Current && n > 1) fallback = (fallback + 1) % n;
                Push(fallback);
                return fallback;
            }
            int next = Current + 1;
            if (next >= n)
            {
                if (Mode == "sequential") return -1;
                next = 0;
            }
            return next;
        }

        void Push(int idx)
        {
            history.Add(idx);
            while (history.Count > Math.Max(2, HistoryLength)) history.RemoveAt(0);
        }

        public int PrevIndex()
        {
            int n = Tracks.Count;
            if (n == 0) return -1;
            if (Mode == "shuffle")
            {
                if (history.Count > 1)
                {
                    history.RemoveAt(history.Count - 1);
                    return history[history.Count - 1];
                }
                int k = rnd.Next(n);
                Push(k);
                return k;
            }
            if (Mode == "repeatOne") return Current < 0 ? 0 : Current;
            int p = Current - 1;
            if (p < 0) p = (Mode == "sequential") ? 0 : n - 1;
            return p;
        }

        public void ShuffleAll()
        {
            int n = Tracks.Count;
            for (int i = n - 1; i > 0; i--)
            {
                int j = rnd.Next(i + 1);
                Track t = Tracks[i]; Tracks[i] = Tracks[j]; Tracks[j] = t;
            }
            Current = -1;
            history.Clear();
        }

        // ---- M3U 导入导出 ----
        public static bool IsPlaylistFile(string path)
        {
            if (path == null) return false;
            string ext = Path.GetExtension(path).ToLowerInvariant();
            return ext == ".m3u" || ext == ".m3u8";
        }

        // 旧签名：只要文件路径，不要目录，也不报跳过数量。
        public static List<string> ImportM3U(string file)
        {
            int skipped;
            string error;
            return ImportM3U(file, null, out skipped, out error);
        }

        // 返回可导入的音频文件路径；folders 非空时追加 m3u 里的目录条目，
        // skipped 是既不是文件也不是目录（含无法解析的路径）的条目数，error 是读取失败原因。
        public static List<string> ImportM3U(string file, List<string> folders, out int skipped, out string error)
        {
            List<string> res = new List<string>();
            skipped = 0;
            error = "";
            try
            {
                string dir = Path.GetDirectoryName(Path.GetFullPath(file));
                foreach (string raw in File.ReadAllLines(file, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0) continue;
                    if (line.StartsWith("#")) continue;
                    try
                    {
                        string p = line;
                        if (!Path.IsPathRooted(p)) p = Path.Combine(dir, p);
                        if (File.Exists(p)) res.Add(p);
                        else if (Directory.Exists(p)) { if (folders != null) folders.Add(p); }
                        else skipped++;
                    }
                    catch { skipped++; }
                }
            }
            catch (Exception ex) { error = ex.Message; }
            return res;
        }

        public static void ExportM3U(string file, List<Track> tracks)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("#EXTM3U");
            foreach (Track t in tracks)
            {
                sb.AppendLine("#EXTINF:" + (int)Math.Round(t.Duration) + "," + t.DisplayArtist + " - " + t.DisplayTitle);
                sb.AppendLine(t.Path);
            }
            File.WriteAllText(file, sb.ToString(), new UTF8Encoding(true));
        }
    }
}