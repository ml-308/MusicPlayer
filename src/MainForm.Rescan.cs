using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace MusicPlayer
{
    // ============ 重新读取文件夹的结果（供摘要窗口使用） ============
    public class RescanUpdate
    {
        public Track Old;
        public Track Fresh;
    }

    public class RescanResult
    {
        public string Error = "";
        public int ScannedFiles;
        public List<Track> Added = new List<Track>();
        public List<Track> Removed = new List<Track>();
        public List<RescanUpdate> Updated = new List<RescanUpdate>();
        public List<string> PlaylistRemoved = new List<string>();   // 「歌单名 / 文件名」，仅用于展示
        public int PlaylistRemovedCount;
        public int PlaylistHashUpdates;                             // 歌单里校验值被刷新的条数

        public int ChangedCount { get { return Added.Count + Removed.Count + Updated.Count; } }
        public bool AnyChange { get { return ChangedCount > 0 || PlaylistRemovedCount > 0 || PlaylistHashUpdates > 0; } }
    }

    // ============ 重新读取文件夹：与曲库 / 歌单比对并同步（MainForm 分部类） ============
    public partial class MainForm
    {
        // 路径是否位于任一音乐文件夹下
        static bool UnderAnyFolder(string path, List<string> folders)
        {
            if (string.IsNullOrEmpty(path) || folders == null) return false;
            for (int i = 0; i < folders.Count; i++)
            {
                string f = folders[i];
                if (string.IsNullOrEmpty(f)) continue;
                if (path.Length > f.Length &&
                    path.StartsWith(f, StringComparison.OrdinalIgnoreCase) &&
                    (path[Math.Min(path.Length - 1, f.Length)] == '\\' || path[Math.Min(path.Length - 1, f.Length)] == '/'))
                    return true;
                if (string.Equals(path, f, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        void RescanFolders()
        {
            if (scanning) { SetStatus("正在扫描，请稍候再试"); return; }
            if (settings.Folders.Count == 0)
            {
                MessageBox.Show(this, "还没有添加音乐文件夹。\r\n请先点「添加文件夹」，再使用「重新读取文件夹」。",
                    "重新读取文件夹", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (restorePending) { SetStatus("列表还在恢复中，请稍后再试"); return; }

            if (allTracks.Count == 0)
            {
                // 曲库为空时没有可比对的对象，直接完整扫描
                StartScan();
                return;
            }

            scanning = true;
            SetStatus("正在比对文件夹与曲库…", TimeSpan.Zero);
            UpdateEmptyState();

            List<string> folders = new List<string>(settings.Folders);
            List<Track> snapshot = new List<Track>(allTracks);
            Settings s = settings;
            TagCache c = settings.UseCache ? cache : null;

            // 歌单按值拷贝一份，后台线程里清理，避免与界面线程同时改同一对象
            List<PlaylistDef> playlists = new List<PlaylistDef>();
            for (int i = 0; i < settings.Playlists.Count; i++)
            {
                PlaylistDef src = settings.Playlists[i];
                PlaylistDef copy = new PlaylistDef(src.Name);
                copy.Paths = new List<string>(src.Paths);
                playlists.Add(copy);
            }

            Thread th = new Thread(delegate()
            {
                RescanResult res = new RescanResult();
                try
                {
                    List<string> files = Library.CollectFiles(folders, s, delegate() { return false; }, null);
                    res.ScannedFiles = files.Count;
                    HashSet<string> fileSet = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);

                    HashSet<string> known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < snapshot.Count; i++)
                        if (!string.IsNullOrEmpty(snapshot[i].Path)) known.Add(snapshot[i].Path);

                    // 新增：文件夹里有、曲库里没有
                    for (int i = 0; i < files.Count; i++)
                    {
                        string f = files[i];
                        if (known.Contains(f)) continue;
                        Track t = Library.MakeTrack(f);
                        Library.FillTags(t, c, s);
                        t.Hash = Library.Sha256OfFile(f);
                        try
                        {
                            if (c != null && cache != null && t.Hash.Length > 0)
                                cache.PutHash(f, t.Size, new FileInfo(f).LastWriteTime, t.Hash);
                        }
                        catch { }
                        res.Added.Add(t);
                    }

                    // 移除：文件不存在，或原本在音乐文件夹里但现在找不到了
                    // 更新：先比大小 / 修改时间，再比 SHA256 —— 只有内容真的变了才重读标签
                    int hashBudget = 400;      // 单次重扫最多补算的校验值数量（首次升级时逐步补齐）
                    int hashed = 0;
                    for (int i = 0; i < snapshot.Count; i++)
                    {
                        Track t = snapshot[i];
                        bool exists;
                        try { exists = File.Exists(t.Path); }
                        catch { exists = false; }
                        bool inFolders = UnderAnyFolder(t.Path, folders);

                        if (!exists || (inFolders && !fileSet.Contains(t.Path)))
                        {
                            res.Removed.Add(t);
                            continue;
                        }
                        if (!fileSet.Contains(t.Path)) continue;

                        long size = 0;
                        long mtime = 0;
                        try
                        {
                            FileInfo fi = new FileInfo(t.Path);
                            size = fi.Length;
                            mtime = Library.ToUnix(fi.LastWriteTime);
                        }
                        catch { }
                        if (size <= 0) continue;

                        bool metaSame = (size == t.Size && (t.MTime == 0 || mtime == 0 || mtime == t.MTime));
                        string knownHash = t.Hash ?? "";
                        if (string.IsNullOrEmpty(knownHash) && c != null && cache != null)
                        {
                            try { knownHash = c.GetHash(t.Path, size, new FileInfo(t.Path).LastWriteTime); }
                            catch { }
                        }

                        if (metaSame && !string.IsNullOrEmpty(knownHash))
                        {
                            t.Hash = knownHash;
                            continue;
                        }
                        if (string.IsNullOrEmpty(knownHash) && hashed >= hashBudget) continue;   // 留到下次再补

                        string current = Library.Sha256OfFile(t.Path);
                        hashed++;
                        if (current.Length == 0) continue;
                        if (c != null && cache != null)
                        {
                            try { cache.PutHash(t.Path, size, new FileInfo(t.Path).LastWriteTime, current); }
                            catch { }
                        }

                        if (!string.IsNullOrEmpty(knownHash) && string.Equals(knownHash, current, StringComparison.OrdinalIgnoreCase))
                        {
                            // 内容没变（只是时间戳 / 大小记录不准）：只更新校验信息
                            t.Hash = current;
                            t.Size = size;
                            t.MTime = mtime;
                            continue;
                        }

                        // 内容确实变了：重新读取标签
                        Track fresh = Library.MakeTrack(t.Path);
                        Library.FillTags(fresh, c, s);
                        fresh.Hash = current;
                        RescanUpdate u = new RescanUpdate();
                        u.Old = t;
                        u.Fresh = fresh;
                        res.Updated.Add(u);
                    }

                    // 歌单同步：清掉已经不存在的文件，并刷新每条记录的 SHA256
                    Dictionary<string, Track> byPath = new Dictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < snapshot.Count; i++)
                        if (!string.IsNullOrEmpty(snapshot[i].Path)) byPath[snapshot[i].Path] = snapshot[i];
                    for (int i = 0; i < res.Added.Count; i++) byPath[res.Added[i].Path] = res.Added[i];

                    for (int p = 0; p < playlists.Count; p++)
                    {
                        PlaylistDef pd = playlists[p];
                        List<string> keep = new List<string>(pd.Paths.Count);
                        for (int i = 0; i < pd.Paths.Count; i++)
                        {
                            string path = pd.Paths[i];
                            bool exists;
                            try { exists = File.Exists(path); }
                            catch { exists = false; }
                            if (!exists)
                            {
                                res.PlaylistRemovedCount++;
                                if (res.PlaylistRemoved.Count < 300)
                                    res.PlaylistRemoved.Add(pd.Name + " / " + SafeNameOfPath(path));
                                continue;
                            }
                            keep.Add(path);

                            // 曲目内容有变（或新算出了校验值）就同步到歌单里
                            Track tr;
                            if (byPath.TryGetValue(path, out tr) && tr != null && !string.IsNullOrEmpty(tr.Hash))
                            {
                                string old = pd.HashOf(path);
                                if (!string.Equals(old, tr.Hash, StringComparison.OrdinalIgnoreCase))
                                    res.PlaylistHashUpdates++;
                                pd.SetHash(path, tr.Hash);
                            }
                        }
                        pd.Paths = keep;
                        pd.DropHashesExcept(keep);
                    }
                }
                catch (Exception ex)
                {
                    res.Error = ex.Message;
                }

                for (int attempt = 0; attempt < 3; attempt++)
                {
                    try
                    {
                        BeginInvoke((MethodInvoker)delegate { ApplyRescan(res, playlists); });
                        return;
                    }
                    catch { Thread.Sleep(200); }
                }
                try { BeginInvoke((MethodInvoker)delegate { scanning = false; }); }
                catch { }
            });
            th.IsBackground = true;
            th.SetApartmentState(ApartmentState.STA);
            th.Start();
        }

        static string SafeNameOfPath(string path)
        {
            try { return Path.GetFileName(path); }
            catch { return path; }
        }

        void CopyTrackTags(Track dst, Track src)
        {
            if (dst == null || src == null) return;
            dst.Size = src.Size;
            dst.Title = src.Title;
            dst.Artist = src.Artist;
            dst.Album = src.Album;
            dst.AlbumArtist = src.AlbumArtist;
            dst.Genre = src.Genre;
            dst.Year = src.Year;
            dst.TrackNo = src.TrackNo;
            dst.TrackTotal = src.TrackTotal;
            dst.DiscNo = src.DiscNo;
            dst.Channels = src.Channels;
            dst.Duration = src.Duration;
            dst.Bitrate = src.Bitrate;
            dst.SampleRate = src.SampleRate;
            dst.Lyrics = src.Lyrics;
            dst.TagsLoaded = src.TagsLoaded;
            dst.Hash = src.Hash;
            dst.MTime = src.MTime;
        }

        void ApplyRescan(RescanResult res, List<PlaylistDef> syncedPlaylists)
        {
            scanning = false;
            if (!string.IsNullOrEmpty(res.Error))
            {
                SetStatus("比对失败：" + res.Error);
                UpdateEmptyState();
                UpdateStatus();
                return;
            }

            // 1) 移除失效条目
            if (res.Removed.Count > 0)
            {
                HashSet<Track> rm = new HashSet<Track>(res.Removed);
                if (playingTrack != null && rm.Contains(playingTrack))
                {
                    try { engine.Stop(); } catch { }
                    playingTrack = null;
                }
                foreach (Track t in res.Removed) ForgetTrack(t);
                allTracks.RemoveAll(delegate(Track t) { return rm.Contains(t); });
            }

            // 2) 文件被替换的曲目：把重新读到的信息复制回原对象
            for (int i = 0; i < res.Updated.Count; i++) CopyTrackTags(res.Updated[i].Old, res.Updated[i].Fresh);

            // 3) 新增曲目（同样执行去重）
            for (int i = 0; i < res.Added.Count; i++)
            {
                Track t = res.Added[i];
                if (IsDuplicate(t)) continue;
                RememberTrack(t);
                allTracks.Add(t);
            }

            // 4) 回写清理后的歌单（含刷新后的 SHA256）
            if (syncedPlaylists != null && (res.PlaylistRemovedCount > 0 || res.PlaylistHashUpdates > 0))
            {
                settings.Playlists = syncedPlaylists;
                SavePlaylists();
                RebuildPlaylistNav();
            }

            statsDirty = true;
            RefreshActivePaths();
            ApplyFilter();
            UpdateStatus();
            UpdateEmptyState();
            SaveLibraryNow();

            if (!res.AnyChange) SetStatus("重新读取完成：没有发现变化");
            else SetStatus(string.Format("重新读取完成：新增 {0} · 移除 {1} · 更新 {2}",
                res.Added.Count, res.Removed.Count, res.Updated.Count));

            try
            {
                using (RescanResultForm f = new RescanResultForm(T, res))
                    f.ShowDialog(this);
            }
            catch { }
        }
    }

    // ============ 重新读取结果窗口：列出新增 / 移除 / 更新 / 歌单清理 ============
    public class RescanResultForm : Form
    {
        public RescanResultForm(Theme t, RescanResult res)
        {
            Text = "重新读取文件夹 — 变化汇总";
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(640, 480);
            MinimumSize = new Size(480, 340);
            BackColor = t.Panel;
            ForeColor = t.Text;
            Font = t.BaseFont;
            AutoScaleMode = AutoScaleMode.None;

            Label title = new Label();
            title.Text = string.Format("扫描 {0} 个文件 · 新增 {1} · 移除 {2} · 更新 {3}",
                res.ScannedFiles, res.Added.Count, res.Removed.Count, res.Updated.Count);
            title.Font = t.BoldFont;
            title.ForeColor = t.Text;
            title.BackColor = t.Panel;
            title.SetBounds(16, 14, ClientSize.Width - 32, 24);
            title.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(title);

            Label sub = new Label();
            string summary;
            if (!res.AnyChange) summary = "文件夹内容与曲库一致，没有发现变化";
            else if (res.PlaylistRemovedCount > 0) summary = string.Format("歌单里清理了 {0} 条已失效的记录", res.PlaylistRemovedCount);
            else summary = "曲库与歌单已同步完成";
            sub.Text = summary;
            sub.ForeColor = t.SubText;
            sub.BackColor = t.Panel;
            sub.SetBounds(16, 40, ClientSize.Width - 32, 20);
            sub.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(sub);

            TextBox box = new TextBox();
            box.Multiline = true;
            box.ReadOnly = true;
            box.ScrollBars = ScrollBars.Both;
            box.WordWrap = false;
            box.BackColor = t.ListBack;
            box.ForeColor = t.Text;
            box.BorderStyle = BorderStyle.FixedSingle;
            box.Font = t.BaseFont;
            box.SetBounds(16, 68, ClientSize.Width - 32, ClientSize.Height - 68 - 60);
            box.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            box.Text = BuildText(res);
            box.SelectionStart = 0;
            box.SelectionLength = 0;
            Controls.Add(box);

            FlatButton ok = new FlatButton(t);
            ok.Text = "确定";
            ok.IsAccent = true;
            ok.SetBounds(ClientSize.Width - 16 - 92, ClientSize.Height - 44, 92, 32);
            ok.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            ok.Click += delegate { Close(); };
            Controls.Add(ok);
            AcceptButton = ok;
            CancelButton = ok;
        }

        static string TrackLine(Track t)
        {
            if (t == null) return "";
            string artist = string.IsNullOrEmpty(t.Artist) ? "" : (" — " + t.Artist);
            return t.DisplayTitle + artist;
        }

        static void AppendSection(StringBuilder sb, string head, int total, List<Track> items)
        {
            sb.AppendLine(head + " " + total + " 首");
            int shown = 0;
            for (int i = 0; i < items.Count && shown < 400; i++)
            {
                sb.AppendLine("  " + TrackLine(items[i]));
                shown++;
            }
            if (total > shown) sb.AppendLine("  … 其余 " + (total - shown) + " 首省略");
            sb.AppendLine();
        }

        static string BuildText(RescanResult res)
        {
            StringBuilder sb = new StringBuilder();
            AppendSection(sb, "【新增】（文件夹里有、曲库里没有）", res.Added.Count, res.Added);
            AppendSection(sb, "【移除】（文件已不存在或已移出音乐文件夹）", res.Removed.Count, res.Removed);

            sb.AppendLine("【更新】（SHA256 变化，已重新读取信息） " + res.Updated.Count + " 首");
            for (int i = 0; i < res.Updated.Count && i < 400; i++)
                sb.AppendLine("  " + TrackLine(res.Updated[i].Old));
            if (res.Updated.Count > 400) sb.AppendLine("  … 其余 " + (res.Updated.Count - 400) + " 首省略");
            sb.AppendLine();

            if (res.PlaylistRemovedCount > 0)
            {
                sb.AppendLine("【歌单清理】（文件已不存在，已从歌单移除） " + res.PlaylistRemovedCount + " 条");
                for (int i = 0; i < res.PlaylistRemoved.Count; i++)
                    sb.AppendLine("  " + res.PlaylistRemoved[i]);
                if (res.PlaylistRemovedCount > res.PlaylistRemoved.Count) sb.AppendLine("  … 其余省略");
                sb.AppendLine();
            }

            if (res.PlaylistHashUpdates > 0)
                sb.AppendLine("【歌单校验值】已同步更新 " + res.PlaylistHashUpdates + " 条 SHA256 记录");
            return sb.ToString();
        }
    }
}
