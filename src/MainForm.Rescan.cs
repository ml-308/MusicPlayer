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

    // 大小/修改时间变了但内容哈希未变（或只是补齐校验值）的曲目：只刷新文件信息，不重读标签。
    public class RescanHashUpdate
    {
        public Track Old;
        public long Size;
        public long MTime;
        public string Hash = "";
    }

    public class RescanResult
    {
        public string Error = "";
        public int ScannedFiles;
        public int SkippedDuplicates;
        public List<Track> Added = new List<Track>();
        public List<RescanUpdate> Updated = new List<RescanUpdate>();
        public List<RescanHashUpdate> FileInfo = new List<RescanHashUpdate>();   // 校验值/元数据刷新，未重读标签
        public int BackfilledHashes;                                             // 本次补算的 SHA256 条数
        public int PlaylistHashUpdates;                                          // 歌单里校验值被刷新的条数

        public int ChangedCount { get { return Added.Count + Updated.Count; } }
        public bool AnyChange { get { return ChangedCount > 0 || PlaylistHashUpdates > 0 || FileInfo.Count > 0; } }
    }

    // 重新读取文件夹的后台计算部分（不依赖 WinForms，便于自动化测试）。
    internal static class RescanRunner
    {
        public static RescanResult Run(List<Track> snapshot, List<string> folders, Settings settings, TagCache tagCache)
        {
            var result = new RescanResult();
            try
            {
                var trackedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var available = new List<Track>();
                int hashBudget = 400;   // 单次重扫最多补算的 SHA256 数量，避免一次重扫读完整库
                foreach (Track old in snapshot)
                {
                    trackedPaths.Add(old.Path);
                    Track fresh = Library.MakeTrack(old.Path);
                    fresh.IsOffline = !File.Exists(old.Path);
                    if (!fresh.IsOffline) available.Add(fresh);

                    bool sameState = (old.IsOffline == fresh.IsOffline);
                    bool sameMeta = fresh.IsOffline || (old.Size == fresh.Size && old.MTime == fresh.MTime);
                    if (sameState && sameMeta)
                    {
                        // 文件状态和元数据都没变：只把缺失的校验值补上，不重读标签。
                        if (fresh.IsOffline) continue;
                        string known = old.Hash ?? "";
                        DateTime writeUtc = DateTime.MinValue;
                        try { writeUtc = File.GetLastWriteTimeUtc(old.Path); } catch { }
                        if (known.Length == 0 && tagCache != null && writeUtc != DateTime.MinValue)
                        {
                            try { known = tagCache.GetHash(old.Path, fresh.Size, writeUtc); } catch { }
                        }
                        if (known.Length == 0 && hashBudget > 0)
                        {
                            known = Library.Sha256OfFile(old.Path);
                            if (known.Length > 0)
                            {
                                hashBudget--;
                                result.BackfilledHashes++;
                                if (tagCache != null && writeUtc != DateTime.MinValue)
                                {
                                    try { tagCache.PutHash(old.Path, fresh.Size, writeUtc, known); } catch { }
                                }
                            }
                        }
                        if (known.Length > 0 && !string.Equals(known, old.Hash ?? "", StringComparison.OrdinalIgnoreCase))
                        {
                            RescanHashUpdate info = new RescanHashUpdate();
                            info.Old = old;
                            info.Size = fresh.Size;
                            info.MTime = fresh.MTime;
                            info.Hash = known;
                            result.FileInfo.Add(info);
                        }
                        continue;
                    }

                    if (fresh.IsOffline)
                    {
                        // 文件暂时不可访问：保留记录与原有标签，只标记离线。
                        fresh.Size = old.Size;
                        fresh.MTime = old.MTime;
                        fresh.Hash = old.Hash;
                        result.Updated.Add(new RescanUpdate { Old = old, Fresh = fresh });
                        continue;
                    }

                    // 文件在线，但大小/修改时间变了，或刚从离线恢复。
                    // 有旧哈希且原有标签有效时先比哈希：内容没变就只刷新文件信息，不重读标签。
                    // 注意：此处不能提前调用 tagCache.PutHash —— 它会改写缓存条目的元数据，
                    // 让随后 FillTags 误以为旧标签仍对应当前文件。
                    fresh.Hash = "";
                    string currentHash = "";
                    if (fresh.Size > 0) currentHash = Library.Sha256OfFile(fresh.Path);
                    bool contentSame = false;
                    if (currentHash.Length > 0)
                    {
                        string known = old.Hash ?? "";
                        bool tagsUsable = old.TagsLoaded && old.LyricsKnown && !old.TagsFailed;
                        if (known.Length > 0 && string.Equals(known, currentHash, StringComparison.OrdinalIgnoreCase) && tagsUsable)
                        {
                            // 内容未变：把新的大小/时间同步进缓存但保留旧标签，避免缓存元数据与曲库长期脱节。
                            if (tagCache != null)
                            {
                                DateTime sameWriteUtc = DateTime.MinValue;
                                try { sameWriteUtc = File.GetLastWriteTimeUtc(fresh.Path); } catch { }
                                if (sameWriteUtc != DateTime.MinValue)
                                {
                                    try { tagCache.UpdateHashPreservingTags(fresh.Path, fresh.Size, sameWriteUtc, currentHash); } catch { }
                                }
                            }
                            contentSame = true;
                            RescanHashUpdate info = new RescanHashUpdate();
                            info.Old = old;
                            info.Size = fresh.Size;
                            info.MTime = fresh.MTime;
                            info.Hash = currentHash;
                            result.FileInfo.Add(info);
                        }
                        else
                        {
                            // 内容变了、旧记录没有哈希 / 标签不可信，或无法校验。无法算出哈希时
                            // 保持为空，不能沿用旧值，否则下一次重扫会把旧哈希当成当前文件内容。
                            fresh.Hash = currentHash;
                        }
                    }

                    if (contentSame) continue;

                    // 重新读取标签。必须在 PutHash 之前完成：PutHash 会更新缓存条目的
                    // 大小/时间（并作废旧标签），先写会让 FillTags 命中旧标签。
                    Library.FillTags(fresh, tagCache, settings);
                    if (currentHash.Length > 0 && tagCache != null)
                    {
                        DateTime writeUtc = DateTime.MinValue;
                        try { writeUtc = File.GetLastWriteTimeUtc(fresh.Path); } catch { }
                        if (writeUtc != DateTime.MinValue)
                        {
                            try { tagCache.PutHash(fresh.Path, fresh.Size, writeUtc, currentHash); } catch { }
                        }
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
                    if (track.Size > 0)
                    {
                        // 新增曲目也记录 SHA256，后续重扫只需比对，不必重读标签。
                        string hash = track.Hash;
                        if (string.IsNullOrEmpty(hash)) hash = Library.Sha256OfFile(track.Path);
                        if (!string.IsNullOrEmpty(hash))
                        {
                            track.Hash = hash;
                            if (tagCache != null)
                            {
                                try { tagCache.PutHash(track.Path, track.Size, File.GetLastWriteTimeUtc(track.Path), hash); } catch { }
                            }
                        }
                    }
                    result.Added.Add(track);
                }
            }
            catch (Exception ex) { result.Error = ex.Message; }
            return result;
        }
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
                RescanResult result = RescanRunner.Run(snapshot, folders, settings, tagCache);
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
            dst.LyricsKnown = src.LyricsKnown;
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
            // 只刷新文件信息/校验值的条目：不改标签，只更新大小、时间、哈希和离线状态。
            foreach (RescanHashUpdate info in res.FileInfo)
            {
                Track track = info.Old;
                if (track == null) continue;
                track.IsOffline = false;
                track.Size = info.Size;
                track.MTime = info.MTime;
                track.Hash = info.Hash ?? "";
            }
            allTracks.AddRange(res.Added);
            libraryDirty |= res.AnyChange;
            var tracksByPath = new Dictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
            foreach (Track track in allTracks) tracksByPath[track.Path] = track;
            List<PlaylistDef> hashChangedPlaylists = new List<PlaylistDef>();
            foreach (PlaylistDef definition in settings.Playlists)
            {
                bool hashChanged = false;
                foreach (string path in definition.Paths)
                {
                    Track track;
                    if (!tracksByPath.TryGetValue(path, out track) || track.Hash.Length == 0) continue;
                    if (string.Equals(definition.HashOf(path), track.Hash, StringComparison.OrdinalIgnoreCase)) continue;
                    definition.SetHash(path, track.Hash);
                    res.PlaylistHashUpdates++;
                    hashChanged = true;
                }
                if (hashChanged) hashChangedPlaylists.Add(definition);
            }
            // 只保存校验值发生变化的那几个歌单文件，其它歌单不受影响。
            bool playlistSaveFailed = false;
            for (int i = 0; i < hashChangedPlaylists.Count; i++)
                if (!SavePlaylist(hashChangedPlaylists[i])) playlistSaveFailed = true;
            // 歌词文件/内嵌歌词可能随标签或文件状态变化，作废歌词缓存并刷新当前歌词。
            LyricLoader.ClearCache();
            ApplyFilter();
            if (playingTrack != null) SyncLyrics(playingTrack);
            string status = string.Format("重新读取完成 · 新增 {0} 首 · 更新 {1} 首 · 跳过重复 {2} 首",
                res.Added.Count, res.Updated.Count, res.SkippedDuplicates);
            if (res.FileInfo.Count > 0) status += string.Format(" · 刷新文件信息 {0} 首", res.FileInfo.Count);
            if (playlistSaveFailed) status += " · 部分歌单校验值保存失败";
            SetStatus(status);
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


            if (res.FileInfo.Count > 0)
            {
                sb.AppendLine("【文件信息】内容未变，仅刷新大小/时间/校验值 " + res.FileInfo.Count + " 首（未重读标签）");
                if (res.BackfilledHashes > 0)
                    sb.AppendLine("  其中补齐 SHA256 " + res.BackfilledHashes + " 条");
                sb.AppendLine();
            }

            if (res.PlaylistHashUpdates > 0)
                sb.AppendLine("【歌单校验值】已同步更新 " + res.PlaylistHashUpdates + " 条 SHA256 记录");
            return sb.ToString();
        }
    }
}
