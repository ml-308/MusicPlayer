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
        public int SkippedDuplicates;
        public List<Track> Added = new List<Track>();
        public List<RescanUpdate> Updated = new List<RescanUpdate>();
        public int PlaylistHashUpdates;                             // 歌单里校验值被刷新的条数

        public int ChangedCount { get { return Added.Count + Updated.Count; } }
        public bool AnyChange { get { return ChangedCount > 0 || PlaylistHashUpdates > 0; } }
    }

    // ============ 重新读取文件夹：与曲库 / 歌单比对并同步（MainForm 分部类） ============
    public partial class MainForm
    {
        void RescanFolders()
        {
            if (!CanImport()) return;
            if (settings.Folders.Count == 0)
            {
                SetStatus("请先添加音乐文件夹。");
                return;
            }
            scanning = true;
            SetStatus("正在重新读取音乐文件夹…", TimeSpan.Zero);
            UpdateEmptyState();
            var folders = new List<string>(settings.Folders);
            var snapshot = new List<Track>(allTracks);
            TagCache tagCache = settings.UseCache ? cache : null;
            ThreadPool.QueueUserWorkItem(delegate
            {
                var result = new RescanResult();
                try
                {
                    var trackedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var available = new List<Track>();
                    foreach (Track old in snapshot)
                    {
                        trackedPaths.Add(old.Path);
                        Track fresh = Library.MakeTrack(old.Path);
                        fresh.IsOffline = !File.Exists(old.Path);
                        if (!fresh.IsOffline) available.Add(fresh);
                        if (old.IsOffline == fresh.IsOffline && (fresh.IsOffline ||
                            (old.Size == fresh.Size && old.MTime == fresh.MTime))) continue;
                        if (fresh.IsOffline)
                        {
                            fresh.Size = old.Size;
                            fresh.MTime = old.MTime;
                            fresh.Hash = old.Hash;
                        }
                        else
                        {
                            Library.FillTags(fresh, tagCache, settings);
                            if (fresh.Size > 0) fresh.Hash = Library.Sha256OfFile(fresh.Path);
                        }
                        result.Updated.Add(new RescanUpdate { Old = old, Fresh = fresh });
                    }
                    var index = new TrackImport(available);
                    List<string> files = Library.CollectFiles(folders, settings, null, null);
                    result.ScannedFiles = files.Count;
                    foreach (string path in files)
                    {
                        if (trackedPaths.Contains(path)) continue;
                        Track track = Library.MakeTrack(path);
                        if (!index.TryAdd(track)) { result.SkippedDuplicates++; continue; }
                        Library.FillTags(track, tagCache, settings);
                        result.Added.Add(track);
                    }
                }
                catch (Exception ex) { result.Error = ex.Message; }
                try { BeginInvoke((MethodInvoker)delegate { ApplyRescan(result); }); }
                catch (InvalidOperationException) { }
            });
        }

        static string SafeNameOfPath(string path)
        {
            try { return Path.GetFileName(path); }
            catch { return path; }
        }

        void CopyTrackTags(Track dst, Track src)
        {
            if (dst == null || src == null) return;
            dst.IsOffline = src.IsOffline;
            if (src.IsOffline) return;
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

        void ApplyRescan(RescanResult res)
        {
            scanning = false;
            if (res.Error.Length > 0)
            {
                SetStatus("重新读取失败：" + res.Error);
                UpdateEmptyState();
                return;
            }
            foreach (RescanUpdate update in res.Updated) CopyTrackTags(update.Old, update.Fresh);
            allTracks.AddRange(res.Added);
            libraryDirty |= res.AnyChange;
            var tracksByPath = new Dictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
            foreach (Track track in allTracks) tracksByPath[track.Path] = track;
            foreach (PlaylistDef definition in settings.Playlists)
            {
                foreach (string path in definition.Paths)
                {
                    Track track;
                    if (!tracksByPath.TryGetValue(path, out track) || track.Hash.Length == 0) continue;
                    if (string.Equals(definition.HashOf(path), track.Hash, StringComparison.OrdinalIgnoreCase)) continue;
                    definition.SetHash(path, track.Hash);
                    res.PlaylistHashUpdates++;
                }
            }
            if (res.PlaylistHashUpdates > 0) SavePlaylists();
            ApplyFilter();
            SetStatus(string.Format("重新读取完成 · 新增 {0} 首 · 更新 {1} 首 · 跳过重复 {2} 首",
                res.Added.Count, res.Updated.Count, res.SkippedDuplicates));
            SaveLibraryNow();
            using (var dialog = new RescanResultForm(T, res)) dialog.ShowDialog(this);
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
            title.Text = string.Format("扫描 {0} 个文件 · 新增 {1} · 更新 {2} · 跳过重复 {3}",
                res.ScannedFiles, res.Added.Count, res.Updated.Count, res.SkippedDuplicates);
            title.Font = t.BoldFont;
            title.ForeColor = t.Text;
            title.BackColor = t.Panel;
            title.SetBounds(16, 14, ClientSize.Width - 32, 24);
            title.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(title);

            Label sub = new Label();
            string summary;
            summary = "暂时无法访问的文件会保留在曲库和歌单中。";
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


            sb.AppendLine("【更新】（文件状态或信息变更） " + res.Updated.Count + " 首");
            for (int i = 0; i < res.Updated.Count && i < 400; i++)
                sb.AppendLine("  " + TrackLine(res.Updated[i].Old) + (res.Updated[i].Old.IsOffline ? " · 文件暂不可用" : ""));
            if (res.Updated.Count > 400) sb.AppendLine("  … 其余 " + (res.Updated.Count - 400) + " 首省略");
            sb.AppendLine();


            if (res.PlaylistHashUpdates > 0)
                sb.AppendLine("【歌单校验值】已同步更新 " + res.PlaylistHashUpdates + " 条 SHA256 记录");
            return sb.ToString();
        }
    }
}
