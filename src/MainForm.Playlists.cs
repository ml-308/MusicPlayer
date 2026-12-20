using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace MusicPlayer
{
    // ============ 歌单：数据操作与侧边栏导航（MainForm 分部类） ============
    public partial class MainForm
    {
        // ---------- 歌单自带曲目（不依赖曲库） ----------
        PlaylistDef playlistTracksOwner;            // 当前缓存属于哪个歌单
        int playlistTracksRevision = int.MaxValue;  // 生成缓存时的歌单修订号
        List<Track> playlistTracksCache;            // 按 Paths 顺序；命中曲库时复用同一个 Track 对象
        Dictionary<string, Track> detachedTracks = new Dictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
        int playlistTracksOutside;                  // 缓存中不在曲库的曲目数
        volatile int tagFillToken;                  // 自增即作废上一次后台补标签任务（切换歌单/筛选都会取消）
        bool tagFillChanged;                        // 本次补标签是否补到了新信息（决定是否写回歌单文件）
        HashSet<string> tagFillAttempted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);  // 补不到标签的路径：本次运行不再重试

        // 音频文件多选对话框的过滤器：唯一一份，曲库「添加文件」与歌单「从文件添加」共用
        const string AudioFileFilter = "音频文件|*.mp3;*.wav;*.wma;*.flac;*.m4a;*.aac;*.ogg;*.oga;*.opus;*.aif;*.aiff;*.ape;*.wv;*.mp4;*.mka|所有文件|*.*";

        // 歌单文件读取器：与 Config.cs 内 PlaylistStore 的私有 ReadDocument 同构，
        // 复用其 internal 的 PlaylistStore.ReadPlaylists，供「只读主文件」策略使用。
        static bool ReadPlaylistFile(object document, out List<PlaylistDef> entries)
        {
            Dictionary<string, object> root = Json.AsObj(document);
            object value;
            if (root != null) document = root.TryGetValue("playlists", out value) ? value : null;
            return PlaylistStore.ReadPlaylists(document as List<object>, out entries);
        }

        string SafePlaylistDir()
        {
            try { return settings.ResolvePlaylistDir(); }
            catch { return ""; }
        }

        string SafeLegacyPlaylistFile()
        {
            try { return settings.ResolveLegacyPlaylistFile(); }
            catch { return ""; }
        }

        void ShowLater(string title, string text, MessageBoxIcon icon)
        {
            try
            {
                if (IsDisposed) return;
                if (IsHandleCreated)
                    BeginInvoke((MethodInvoker)delegate
                    {
                        if (!IsDisposed) MessageBox.Show(this, text, title, MessageBoxButtons.OK, icon);
                    });
                else MessageBox.Show(text, title, MessageBoxButtons.OK, icon);
            }
            catch (Exception ex) { LogQuiet("歌单提示失败", ex); }
        }

        // 旧版合并歌单文件损坏：保持原文件不动，不自动回退备份，不创建新版迁移标记，
        // 这样用户修好或恢复 playlists.json 后重启，仍可被迁移。
        void ReportDamagedLegacyPlaylistFile(string file)
        {
            DataFiles.FileHealth backupHealth = DataFiles.Inspect<List<PlaylistDef>>(DataFiles.BackupPath(file), ReadPlaylistFile);
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("旧版歌单文件（合并的 playlists.json）已损坏，本次没有导入它，也没有自动改用备份。");
            sb.AppendLine();
            sb.AppendLine(file);
            sb.AppendLine();
            if (backupHealth == DataFiles.FileHealth.Valid)
            {
                sb.AppendLine("备份文件仍然完好：" + DataFiles.BackupPath(file));
                sb.AppendLine("如需恢复，请把备份复制为 playlists.json 后重启程序；恢复成功后会按新版每歌单独立 JSON 迁移。");
            }
            else
            {
                sb.AppendLine("未找到可用的旧版备份。");
            }
            sb.AppendLine();
            sb.AppendLine("原文件保持不动，其它歌单不受影响。");
            SetStatus("旧版歌单文件损坏，已保留原文件未动：" + file, TimeSpan.FromSeconds(15));
            ShowLater("旧版歌单文件损坏", sb.ToString().TrimEnd(), MessageBoxIcon.Warning);
        }

        void ArchiveLegacyPlaylistFile(string file)
        {
            try
            {
                if (string.IsNullOrEmpty(file) || !File.Exists(file)) return;
                string target = file + ".pre-v4-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                if (!File.Exists(target)) File.Move(file, target);
            }
            catch (Exception ex) { LogQuiet("归档旧版歌单文件失败", ex); }
        }

        // 把旧版歌单（合并文件或 config 内嵌）按名称去重后写入新版目录，每个歌单一个独立 JSON。
        // 已存在的同名歌单优先，避免升级/重试时重复创建或让已删除的歌单复活。
        internal static int ImportLegacyIntoStore(string dir, List<PlaylistDef> target, List<PlaylistDef> legacy, out string error)
        {
            error = "";
            if (target == null || legacy == null) return 0;
            HashSet<string> existingNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (PlaylistDef p in target) if (p != null && !string.IsNullOrEmpty(p.Name)) existingNames.Add(p.Name);
            int migrated = 0;
            foreach (PlaylistDef p in legacy)
            {
                if (p == null || string.IsNullOrEmpty(p.Name)) continue;
                if (existingNames.Contains(p.Name)) continue;
                NormalizePlaylistPaths(p);
                p.FileName = "";
                List<string> reserved = new List<string>();
                foreach (PlaylistDef q in target) if (!string.IsNullOrEmpty(q.FileName)) reserved.Add(q.FileName);
                string saveError;
                if (PlaylistStore.SavePlaylistFile(dir, p, reserved, out saveError))
                {
                    target.Add(p);
                    existingNames.Add(p.Name);
                    migrated++;
                }
                else
                {
                    error = saveError.Length > 0 ? saveError : dir;
                }
            }
            return migrated;
        }

        // 启动时加载歌单：新版每歌单独立 JSON；第一次运行先无损迁移旧版合并文件 / 旧内嵌歌单。
        void LoadPlaylistsFromStore()
        {
            string dir = SafePlaylistDir();
            string legacyFile = SafeLegacyPlaylistFile();
            PlaylistStore.PlaylistLoadReport report;
            List<PlaylistDef> list = PlaylistStore.LoadDirectory(dir, out report);
            string migrationError = "";
            if (!PlaylistStore.HasMarker(dir))
            {
                List<PlaylistDef> legacy = null;
                bool legacyLoadedFromFile = false;
                bool legacyFileExists = false;
                bool legacyDamaged = false;
                try { legacyFileExists = !string.IsNullOrEmpty(legacyFile) && File.Exists(legacyFile); } catch { }
                if (legacyFileExists)
                {
                    DataFiles.FileHealth health;
                    List<PlaylistDef> loadedLegacy;
                    if (DataFiles.TryLoadPrimary(legacyFile, ReadPlaylistFile, out loadedLegacy, out health))
                    {
                        legacy = loadedLegacy;
                        legacyLoadedFromFile = true;
                    }
                    else if (health == DataFiles.FileHealth.Damaged)
                    {
                        legacyDamaged = true;
                        ReportDamagedLegacyPlaylistFile(legacyFile);
                    }
                    else
                    {
                        legacy = new List<PlaylistDef>();
                    }
                }
                if (legacy == null && !legacyDamaged)
                {
                    // 没有可用的旧版合并文件时，才使用 config.json 里内嵌的更早版本歌单。
                    legacy = new List<PlaylistDef>(settings.Playlists);
                }

                if (legacy != null)
                {
                    string importError;
                    ImportLegacyIntoStore(dir, list, legacy, out importError);
                    if (importError.Length > 0)
                    {
                        migrationError = importError;
                    }
                    else
                    {
                        bool marked = PlaylistStore.WriteMarker(dir);
                        if (marked)
                        {
                            settings.ClearLegacyPlaylists();
                            if (!string.IsNullOrEmpty(settings.PlaylistFile))
                            {
                                settings.PlaylistDir = dir;
                                settings.PlaylistFile = "";
                            }
                            if (legacyLoadedFromFile) ArchiveLegacyPlaylistFile(legacyFile);
                            settings.Save(configPath);
                        }
                        else
                        {
                            migrationError = PlaylistStore.MarkerPath(dir);
                        }
                    }
                }
            }
            else if (!string.IsNullOrEmpty(settings.PlaylistFile))
            {
                // 已经使用新版目录格式：清掉旧设置，避免界面继续显示旧版路径。
                settings.PlaylistDir = dir;
                settings.PlaylistFile = "";
                settings.Save(configPath);
            }

            settings.Playlists = list;
            NormalizePlaylistPaths();
            ReportPlaylistLoadIssues(report, migrationError);
        }

        void ReportPlaylistLoadIssues(PlaylistStore.PlaylistLoadReport report, string migrationError)
        {
            StringBuilder sb = new StringBuilder();
            if (report != null && report.DamagedFiles.Count > 0)
            {
                sb.AppendLine("以下歌单文件损坏，本次已跳过（其它歌单不受影响）：");
                for (int i = 0; i < report.DamagedFiles.Count; i++) sb.AppendLine("  " + report.DamagedFiles[i]);
                sb.AppendLine("这些歌单的原文件保持不动；同目录的 .bak 是上一份有效备份，确认需要时可将备份复制为原文件名后重启。");
                sb.AppendLine();
            }
            if (report != null && report.DuplicateFiles.Count > 0)
            {
                sb.AppendLine("以下歌单文件与其它文件中的歌单同名，本次已跳过：");
                for (int i = 0; i < report.DuplicateFiles.Count; i++) sb.AppendLine("  " + report.DuplicateFiles[i]);
                sb.AppendLine();
            }
            if (!string.IsNullOrEmpty(migrationError))
            {
                sb.AppendLine("旧歌单迁移未全部完成，本次没有移除旧版数据；下次启动会继续尝试或由旧版文件重新读取。");
                sb.AppendLine("出错位置：" + migrationError);
                sb.AppendLine();
            }
            if (sb.Length == 0) return;
            SetStatus("部分歌单读取异常，详情见提示", TimeSpan.FromSeconds(15));
            ShowLater("歌单读取提示", sb.ToString().TrimEnd(), MessageBoxIcon.Warning);
        }

        void ResetPlaylistRuntimeCaches()
        {
            playlistTracksOwner = null;
            playlistTracksCache = null;
            playlistTracksRevision = int.MaxValue;
            detachedTracks.Clear();
            tagFillAttempted.Clear();
            tagFillChanged = false;
            tagFillToken++;
        }

        static void NormalizePlaylistPaths(PlaylistDef definition)
        {
            if (definition == null) return;
            var paths = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string old in definition.Paths)
            {
                string path;
                if (!Playlist.TryAddUniquePath(seen, old, out path)) continue;
                paths.Add(path);
                string hash = definition.HashOf(old);
                if (hash.Length > 0) definition.SetHash(path, hash);
                // 路径规范化后，歌单自带的曲目信息也要跟着换键，否则会被当作「没有信息」丢掉
                PlaylistEntry entry = definition.EntryOf(old);
                if (entry != null && !string.Equals(path, old, StringComparison.OrdinalIgnoreCase))
                    definition.SetEntry(path, entry);
            }
            definition.Paths = paths;
            definition.DropHashesExcept(paths);
            definition.DropEntriesExcept(paths);
        }

        void NormalizePlaylistPaths()
        {
            foreach (PlaylistDef definition in settings.Playlists) NormalizePlaylistPaths(definition);
        }

        List<string> OtherPlaylistFileNames(PlaylistDef pd)
        {
            List<string> names = new List<string>();
            foreach (PlaylistDef p in settings.Playlists)
                if (!ReferenceEquals(p, pd) && p != null && !string.IsNullOrEmpty(p.FileName)) names.Add(p.FileName);
            return names;
        }

        // 只保存一个歌单自己的 JSON，其它歌单文件完全不碰。
        bool SavePlaylist(PlaylistDef pd)
        {
            string dir = SafePlaylistDir();
            string error;
            if (PlaylistStore.SavePlaylistFile(dir, pd, OtherPlaylistFileNames(pd), out error)) return true;
            SetStatus("歌单「" + (pd != null ? pd.Name : "") + "」保存失败（" + (error.Length > 0 ? error : dir) + "）", TimeSpan.FromSeconds(12));
            return false;
        }

        void ShowPlaylistSaveFailed(string action, PlaylistDef pd, string detail)
        {
            string dir = SafePlaylistDir();
            string file = (pd != null && !string.IsNullOrEmpty(pd.FileName)) ? Path.Combine(dir, pd.FileName) : dir;
            SetStatus(action + "失败：歌单文件写入失败（" + file + "）", TimeSpan.FromSeconds(12));
            StringBuilder sb = new StringBuilder();
            sb.AppendLine(action + "失败：歌单文件无法写入。");
            sb.AppendLine();
            sb.AppendLine(detail);
            sb.AppendLine();
            sb.AppendLine("歌单文件位置：" + file);
            sb.AppendLine();
            sb.AppendLine("请检查该位置的写入权限或磁盘空间后重试；其它歌单不受影响。");
            ShowLater("歌单保存失败", sb.ToString().TrimEnd(), MessageBoxIcon.Warning);
        }

        // 把一个目录已有的全部歌单写入到另一个新目录（用于设置里切换到一个空文件夹）。
        // 目标目录本次不应已有歌单 JSON / 标记；失败时清理本次创建的文件并恢复 FileName。
        bool SaveAllPlaylistsToDirectory(string dir, out string error)
        {
            error = "";
            List<string> previousNames = new List<string>();
            foreach (PlaylistDef p in settings.Playlists) previousNames.Add(p.FileName);
            List<string> created = new List<string>();
            foreach (PlaylistDef p in settings.Playlists) p.FileName = "";
            List<string> reserved = new List<string>();
            foreach (PlaylistDef p in settings.Playlists)
            {
                string saveError;
                if (!PlaylistStore.SavePlaylistFile(dir, p, reserved, out saveError))
                {
                    error = saveError.Length > 0 ? saveError : dir;
                    for (int i = 0; i < created.Count; i++)
                    {
                        try
                        {
                            if (File.Exists(created[i])) File.Delete(created[i]);
                            if (File.Exists(created[i] + ".bak")) File.Delete(created[i] + ".bak");
                        }
                        catch { }
                    }
                    for (int i = 0; i < settings.Playlists.Count && i < previousNames.Count; i++) settings.Playlists[i].FileName = previousNames[i];
                    return false;
                }
                reserved.Add(p.FileName);
                created.Add(Path.Combine(dir, p.FileName));
            }
            if (!PlaylistStore.WriteMarker(dir))
            {
                error = PlaylistStore.MarkerPath(dir);
                for (int i = 0; i < created.Count; i++)
                {
                    try
                    {
                        if (File.Exists(created[i])) File.Delete(created[i]);
                        if (File.Exists(created[i] + ".bak")) File.Delete(created[i] + ".bak");
                    }
                    catch { }
                }
                for (int i = 0; i < settings.Playlists.Count && i < previousNames.Count; i++) settings.Playlists[i].FileName = previousNames[i];
                return false;
            }
            return true;
        }

        // 采纳一个已经存在的歌单文件夹（含 marker 或歌单 JSON）。全坏 / 全重复时拒绝切换。
        bool AdoptExistingPlaylistDirectory(string dir, out string error)
        {
            error = "";
            PlaylistStore.PlaylistLoadReport report;
            List<PlaylistDef> loaded = PlaylistStore.LoadDirectory(dir, out report);
            if (loaded.Count == 0 && (report.DamagedFiles.Count > 0 || report.DuplicateFiles.Count > 0))
            {
                error = "目标歌单文件夹中没有可读取的歌单（文件损坏或同名），本次没有切换，原歌单保持不变。";
                return false;
            }
            settings.Playlists = loaded;
            NormalizePlaylistPaths();
            settings.ClearLegacyPlaylists();
            PlaylistStore.WriteMarker(dir);
            ResetPlaylistRuntimeCaches();
            if (!string.IsNullOrEmpty(settings.PlaylistFile)) settings.PlaylistFile = "";
            ReportPlaylistLoadIssues(report, "");
            return true;
        }

        void ApplyLyricsDirs()
        {
            try
            {
                LyricLoader.ExtraDirs = new List<string>(settings.LyricsDirs);
                LyricLoader.ClearCache();
            }
            catch { }
        }

        void RefreshActivePaths()
        {
            PlaylistDef pd = settings.FindPlaylist(activePlaylistName);
            if (pd == null)
            {
                activePaths = null;
                return;
            }
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < pd.Paths.Count; i++) set.Add(pd.Paths[i]);
            activePaths = set;
        }

        void SelectPlaylist(string name)
        {
            try
            {
                activePlaylistName = name ?? "";
                settings.ActivePlaylist = activePlaylistName;
                RefreshActivePaths();
                if (txtSearch.Text.Length > 0) txtSearch.Clear();
                if (searchTimer != null) searchTimer.Stop();
                ApplyFilter();
                MarkPlaylistNav();
                settings.Save(configPath);
                SetStatus(activePlaylistName.Length == 0 ? "正在显示全部歌曲" : "歌单：" + activePlaylistName);
            }
            catch (Exception ex)
            {
                // 切换歌单失败只记录真因，不让异常冒到 UI 线程（否则整窗崩溃）
                LogQuiet("SelectPlaylist(" + name + ") 失败", ex);
            }
        }

        // 点击歌单按钮一律延迟执行：菜单/更新等重建导航时会释放旧按钮，
        // 在按钮自己的 Click 里同步切歌单会把「正在处理的事件源」一起释放。
        // pendingPlaylistRequest 保留最后一次点击目标：连点两次时两个延迟回调都按最后目标执行，
        // 因此不会出现「先到的请求把后到的选中覆盖掉」。
        string pendingPlaylistRequest;

        void RequestPlaylist(string name)
        {
            if (string.IsNullOrEmpty(name) || IsDisposed) return;
            pendingPlaylistRequest = name;
            try
            {
                if (!IsHandleCreated) return;
                BeginInvoke((MethodInvoker)delegate
                {
                    if (IsDisposed) return;
                    string target = pendingPlaylistRequest;
                    if (string.IsNullOrEmpty(target)) return;
                    SelectPlaylist(target);
                });
            }
            catch (Exception ex)
            {
                LogQuiet("RequestPlaylist(" + name + ") 排队失败", ex);
            }
        }

        void MarkPlaylistNav()
        {
            if (btnLibraryNav != null && !btnLibraryNav.IsDisposed) btnLibraryNav.Selected = (activePlaylistName.Length == 0);
            for (int i = 0; i < playlistButtons.Count; i++)
            {
                FlatButton b = playlistButtons[i];
                if (b == null || b.IsDisposed) continue;
                b.Selected = string.Equals(Convert.ToString(b.Tag), activePlaylistName, StringComparison.Ordinal);
                b.Invalidate();
            }
            if (btnLibraryNav != null && !btnLibraryNav.IsDisposed) btnLibraryNav.Invalidate();
        }

        void RebuildPlaylistNav()
        {
            if (playlistPanel == null) return;
            playlistPanel.SuspendLayout();
            try
            {
                for (int i = 0; i < playlistButtons.Count; i++)
                {
                    FlatButton old = playlistButtons[i];
                    if (old == null) continue;
                    playlistPanel.Controls.Remove(old);
                    if (!old.IsDisposed) old.Dispose();
                }
                playlistButtons.Clear();

                for (int i = 0; i < settings.Playlists.Count; i++)
                {
                    PlaylistDef pd = settings.Playlists[i];
                    FlatButton b = new FlatButton(T);
                    b.Glyph = Glyphs.Library;
                    b.Text = pd.Name;
                    b.Font = T.BaseFont;
                    b.LeftAlign = true;
                    b.Ghost = true;
                    b.Radius = 8;
                    b.Tag = pd.Name;
                    b.Selected = string.Equals(pd.Name, activePlaylistName, StringComparison.Ordinal);
                    b.Click += delegate(object s, EventArgs e)
                    {
                        Control c = s as Control;
                        string n = c == null ? null : Convert.ToString(c.Tag);
                        RequestPlaylist(n);
                    };
                    b.MouseUp += delegate(object s, MouseEventArgs e)
                    {
                        if (e.Button == MouseButtons.Right) ShowPlaylistMenu((Control)s, Convert.ToString(((Control)s).Tag));
                    };
                    // v2.1.0：资源管理器把文件/文件夹拖到这个歌单按钮上 → 直接加入本歌单
                    b.AllowDrop = true;
                    b.DragEnter += delegate(object s, DragEventArgs e)
                    {
                        e.Effect = (e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop))
                            ? DragDropEffects.Copy : DragDropEffects.None;
                    };
                    b.DragDrop += delegate(object s, DragEventArgs e)
                    {
                        Control c = s as Control;
                        DragFilesToPlaylist(c == null ? null : Convert.ToString(c.Tag), e.Data);
                    };
                    // 计数以歌单自身为准（不以「在曲库里」为前提）；当前歌单额外标出不在曲库的数量
                    string count = pd.Paths.Count + " 首";
                    if (string.Equals(pd.Name, activePlaylistName, StringComparison.Ordinal))
                    {
                        int outside = PlaylistTracksOutsideLibrary(pd);
                        if (outside > 0) count += "，其中 " + outside + " 首不在曲库";
                    }
                    if (tips != null) tips.SetToolTip(b, pd.Name + "（" + count + "）· 右键更多");
                    playlistButtons.Add(b);
                    playlistPanel.Controls.Add(b);
                }
            }
            catch (Exception ex)
            {
                // 创建过程中途失败：把半成品按钮清掉，避免侧栏留下无主控件或半截列表
                LogQuiet("RebuildPlaylistNav 失败", ex);
                for (int i = 0; i < playlistButtons.Count; i++)
                {
                    FlatButton half = playlistButtons[i];
                    if (half == null) continue;
                    try { playlistPanel.Controls.Remove(half); } catch { }
                    try { if (!half.IsDisposed) half.Dispose(); } catch { }
                }
                playlistButtons.Clear();
            }
            finally
            {
                // 无论成功失败都必须恢复布局，否则面板永久停在 Suspend 态
                if (!playlistPanel.IsDisposed) playlistPanel.ResumeLayout(false);
            }
            LayoutPlaylistNav();
            MarkPlaylistNav();
        }

        void LayoutPlaylistNav()
        {
            if (playlistPanel == null || sidebar == null) return;
            int rowH = S(36);
            int gap = S(2);
            int desiredHeight = playlistButtons.Count * (rowH + gap);
            int viewportWidth = playlistPanel.Width - (desiredHeight > playlistPanel.Height ? SystemInformation.VerticalScrollBarWidth : 0);
            int w = compactSidebar ? Math.Min(S(40), viewportWidth) : Math.Max(0, viewportWidth - S(4));
            int x = Math.Max(0, (viewportWidth - w) / 2);
            int y = 0;
            int scroll = playlistPanel.AutoScrollPosition.Y;
            for (int i = 0; i < playlistButtons.Count; i++)
            {
                FlatButton b = playlistButtons[i];
                if (b == null || b.IsDisposed) continue;
                b.ShowText = !compactSidebar;
                b.Size = new Size(w, rowH);
                b.Location = new Point(x, y + scroll);
                y += rowH + gap;
            }
            playlistPanel.AutoScrollMinSize = new Size(0, Math.Max(0, y));
        }

        // ---------------- 歌单菜单与增删改 ----------------
        // 菜单里的操作一律等菜单完全关闭后再执行：
        // 删除歌单会重建侧边栏（释放按钮），若在菜单项点击事件里同步执行，
        // 会把「正在关闭的菜单」的锚点控件一起释放，导致偶发崩溃 / 菜单卡住。
        //
        // v2.1.0 修复（「点删除歌单连确认框都不出现、无任何提示」）：动作投递不再依赖 Closed。
        // 旧结构把动作排在 Closed 里，Closed 一旦在投递之前被中断（释放那步抛出任何未被捕获的异常），
        // 动作就永远不入队，症状正是「点了没反应、也没有提示」。现在由每个菜单项自己的 Click 投递，
        // Closed 只负责菜单寿命；投递/执行/释放三处的异常全部写进 MusicPlayer.error.log，不再静默。
        void ShowPlaylistMenu(Control anchor, string name)
        {
            if (string.IsNullOrEmpty(name)) return;
            string target = name;

            ContextMenuStrip m = new ContextMenuStrip();
            m.BackColor = T.Panel;
            m.ForeColor = T.Text;
            m.Font = T.BaseFont;
            m.Items.Add("用当前列表更新此歌单", null, PostMenuClick(delegate { ReplacePlaylistWithView(target); }));
            m.Items.Add("把选中歌曲加入此歌单", null, PostMenuClick(delegate { AddSelectedToPlaylist(target); }));
            m.Items.Add("从文件添加到本歌单…", null, PostMenuClick(delegate { AddFilesToPlaylist(target); }));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("重命名…", null, PostMenuClick(delegate { RenamePlaylist(target); }));
            m.Items.Add("删除歌单", null, PostMenuClick(delegate { DeletePlaylist(target); }));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("导出为 m3u…", null, PostMenuClick(delegate { ExportPlaylistByName(target); }));

            m.Closed += delegate
            {
                // 崩溃修复（v2.0.1）：不能在 Closed 里同步 Dispose。Closed 返回后 WinForms
                // 仍在 ToolStripDropDown.OnItemClicked / SetVisibleCore 里访问这个下拉框，
                // 同步释放必抛 ObjectDisposedException（黄图标错误框）。改为投递释放。
                // v2.1.0：这里只管菜单寿命；释放失败也只记日志，绝不阻断菜单项动作（动作已在 Click 投递）。
                try { MenuLifetime.ReleaseLater(this, m); }
                catch (Exception ex) { LogQuiet("歌单菜单释放失败", ex); }
            };
            m.Show(anchor, new Point(0, anchor.Height));
        }

        // 把菜单项动作包成「点击后延迟执行」的处理器
        EventHandler PostMenuClick(Action act)
        {
            return delegate(object s, EventArgs e) { PostMenuAction(act); };
        }

        // 动作仍然必须延迟：BeginInvoke 的回调在当前这条消息（菜单项点击 → 菜单关闭 → Closed）全部
        // 处理完之后才执行。所以动作里的 RebuildPlaylistNav() 释放锚点按钮时，菜单自己的消息处理已经
        // 结束，不会重蹈「菜单挂在被释放的按钮上」的旧问题；同时动作不再依赖 Closed 是否触发。
        void PostMenuAction(Action act)
        {
            if (act == null) return;
            try
            {
                if (!IsDisposed && IsHandleCreated)
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        try { act(); }
                        catch (Exception ex) { LogQuiet("歌单菜单动作执行失败", ex); }
                    });
                    return;
                }
            }
            catch (Exception ex) { LogQuiet("歌单菜单动作投递失败", ex); }
            // 窗口正在关闭、句柄已销毁：退化为应用级空闲回调，保证动作不会凭空消失
            EventHandler idle = null;
            idle = delegate
            {
                Application.Idle -= idle;
                try { act(); }
                catch (Exception ex) { LogQuiet("歌单菜单动作（空闲回调）执行失败", ex); }
            };
            try { Application.Idle += idle; }
            catch (Exception ex) { LogQuiet("歌单菜单动作（空闲回调）挂接失败", ex); }
        }

        void NewPlaylist()
        {
            string name = PromptBox.Show(this, T, "新建歌单", "歌单名称", "我的歌单 " + (settings.Playlists.Count + 1));
            if (name == null) return;
            name = name.Trim();
            if (name.Length == 0) { SetStatus("歌单名称不能为空"); return; }
            if (settings.FindPlaylist(name) != null) { SetStatus("已有同名歌单：" + name); return; }

            PlaylistDef pd = new PlaylistDef(name);
            AddSelectedPaths(pd);
            settings.Playlists.Add(pd);
            if (!SavePlaylist(pd))
            {
                // 没写进磁盘就不算创建：撤掉这个歌单，内存与磁盘保持一致
                settings.Playlists.Remove(pd);
                settings.Save(configPath);
                RebuildPlaylistNav();
                ShowPlaylistSaveFailed("新建歌单", pd, "歌单「" + name + "」没有被创建。");
                return;
            }
            settings.Save(configPath);
            RebuildPlaylistNav();
            SelectPlaylist(name);
            SetStatus(pd.Paths.Count > 0
                ? string.Format("已创建歌单「{0}」，并加入 {1} 首", name, pd.Paths.Count)
                : "已创建歌单「" + name + "」，可在列表右键「添加到歌单」加入歌曲");
        }

        void AddSelectedPaths(PlaylistDef pd)
        {
            if (pd == null || list == null) return;
            HashSet<string> have = pd.PathKeySet();
            foreach (int i in list.SelectedIndices)
            {
                if (i < 0 || i >= view.Count) continue;
                Track t = view[i];
                string p;
                if (!Playlist.TryAddUniquePath(have, t.Path, out p)) continue;
                pd.Paths.Add(p);
                if (!string.IsNullOrEmpty(t.Hash)) pd.SetHash(p, t.Hash);
                // 歌单自带曲目信息：把当前已知的标签一并写进歌单
                pd.SetEntry(p, PlaylistEntry.FromTrack(t));
            }
            pd.Touch();
        }

        void BuildAddToPlaylistMenu(ToolStripMenuItem parent)
        {
            parent.DropDownItems.Clear();
            for (int i = 0; i < settings.Playlists.Count; i++)
            {
                string name = settings.Playlists[i].Name;
                int count = settings.Playlists[i].Paths.Count;
                parent.DropDownItems.Add(name + "（" + count + "）", null,
                    delegate(object s, EventArgs e) { AddSelectedToPlaylist(name); });
            }
            if (settings.Playlists.Count > 0) parent.DropDownItems.Add(new ToolStripSeparator());
            parent.DropDownItems.Add("新建歌单…", null, delegate(object s, EventArgs e) { NewPlaylist(); });
        }

        void AddSelectedToPlaylist(string name)
        {
            PlaylistDef pd = settings.FindPlaylist(name);
            if (pd == null) return;
            int before = pd.Paths.Count;
            List<string> previousPaths = new List<string>(pd.Paths);    // 保存失败时回滚用
            AddSelectedPaths(pd);
            int added = pd.Paths.Count - before;
            if (added <= 0) { SetStatus("所选歌曲已经在歌单「" + name + "」里了"); return; }
            if (!SavePlaylist(pd))
            {
                // 回滚：撤掉这次新加的路径，内存与磁盘保持一致（不显示「已加入」）
                pd.Paths = previousPaths;
                pd.DropHashesExcept(pd.Paths);
                pd.DropEntriesExcept(pd.Paths);
                pd.Touch();
                settings.Save(configPath);
                RebuildPlaylistNav();
                if (string.Equals(activePlaylistName, name, StringComparison.Ordinal))
                {
                    RefreshActivePaths();
                    ApplyFilter();
                }
                ShowPlaylistSaveFailed("加入歌单", pd, "这 " + added + " 首歌曲没有加入歌单「" + name + "」。");
                return;
            }
            settings.Save(configPath);
            RebuildPlaylistNav();
            if (string.Equals(activePlaylistName, name, StringComparison.Ordinal))
            {
                RefreshActivePaths();
                ApplyFilter();
            }
            SetStatus(string.Format("已把 {0} 首加入歌单「{1}」", added, name));
        }

        // ============ v2.1.0：在歌单内直接从文件选择歌曲加载 ============
        // 旧版只能把「当前列表里已选中的行」加入歌单；全程序唯一的文件多选对话框只写曲库（allTracks），
        // 从不写 pd.Paths。这里补一条独立入口：直接挑文件 → 只写歌单，不经过曲库。
        void AddFilesToPlaylist(string name)
        {
            if (!CanImport()) return;
            PlaylistDef pd = settings.FindPlaylist(name);
            if (pd == null)
            {
                LogQuiet("AddFilesToPlaylist 找不到歌单：" + name, null);
                RebuildPlaylistNav();
                SetStatus("歌单「" + (name ?? "") + "」已不存在，已刷新歌单列表");
                return;
            }
            List<string> files;
            using (var dialog = new OpenFileDialog())
            {
                dialog.Title = "把音乐文件加入歌单「" + name + "」";
                dialog.Multiselect = true;
                dialog.Filter = AudioFileFilter;   // 与「添加文件」同一套过滤器（见 AudioFileFilter）
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    SetStatus("已取消从文件添加歌曲");
                    return;
                }
                files = new List<string>(dialog.FileNames);
            }
            AddPathsToPlaylist(name, files, "从文件添加");
        }

        // 把一批磁盘路径加入歌单（对话框与拖放共用）：只写歌单自己的 Paths/Entries/Hashes，不写曲库。
        // v2.1.0（用户决策：选中文件后秒回，标签稍后刷新）：UI 线程只做路径级记账 ——
        // Library.MakeTrack 只取路径/扩展名/大小/修改时间，不读标签；标签交给既有后台机制
        // QueuePlaylistTagFill 回填（ThreadPool + tagFillToken 取消 + 每 64 首 BeginInvoke 回 UI）。
        void AddPathsToPlaylist(string name, List<string> inputs, string action)
        {
            if (inputs == null || inputs.Count == 0) return;
            PlaylistDef pd = settings.FindPlaylist(name);
            if (pd == null)
            {
                LogQuiet("AddPathsToPlaylist 找不到歌单：" + name, null);
                RebuildPlaylistNav();
                SetStatus("歌单「" + (name ?? "") + "」已不存在，已刷新歌单列表");
                return;
            }

            // 拖进来的目录按现有文件夹规则展开（与「从文件夹导入为歌单…」一致）
            var all = new List<string>(inputs);
            for (int i = 0; i < inputs.Count; i++)
            {
                string dir = inputs[i];
                if (dir == null || !Directory.Exists(dir)) continue;
                try { all.AddRange(Library.CollectFiles(new List<string> { dir }, settings, null, null, null)); }
                catch (Exception ex) { LogQuiet("展开拖入的文件夹失败", ex); }
            }

            HashSet<string> have = pd.PathKeySet();
            List<string> previousPaths = new List<string>(pd.Paths);    // 保存失败时回滚用
            int added = 0;
            int skipped = 0;
            for (int i = 0; i < all.Count; i++)
            {
                string path = TrackImport.PathKey(all[i]);
                if (string.IsNullOrEmpty(path)) { skipped++; continue; }
                bool audio = false;
                try { audio = File.Exists(path) && TagReader.IsAudio(path, settings.Extensions); }
                catch (Exception ex) { LogQuiet("校验加入歌单的文件失败：" + path, ex); audio = false; }
                if (!audio) { skipped++; continue; }
                string uniquePath;
                if (!Playlist.TryAddUniquePath(have, path, out uniquePath)) { skipped++; continue; }
                path = uniquePath;
                Track t = Library.MakeTrack(path);              // 只取基础信息，不读标签（读标签在后台）
                pd.Paths.Add(path);
                // FromTrack 里 Tags = t.TagsLoaded && !t.TagsFailed；这里的 track 从未读过标签，
                // 所以 entry.Tags=false，正是「未取标签，等后台补」的状态（ApplyTo 不会置 TagsLoaded）
                pd.SetEntry(path, PlaylistEntry.FromTrack(t));
                if (!string.IsNullOrEmpty(t.Hash)) pd.SetHash(path, t.Hash);
                // 与 BuildPlaylistTracks 共用同一个 Track 对象：后台补标签只需按路径找到它，
                // 不必为「刚加入的曲目」另造一套索引（同一路径全程序只有这一个 Track 实例）
                detachedTracks[path] = t;
                added++;
            }
            pd.Touch();

            if (added == 0)
            {
                SetStatus("没有可加入的歌曲" + (skipped > 0 ? "（" + skipped + " 项无法读取、不支持或已在歌单里）" : ""));
                return;
            }
            if (!SavePlaylist(pd))
            {
                // 回滚：撤掉这次新加的路径与自带信息，内存与磁盘保持一致（绝不显示「已加入」）
                pd.Paths = previousPaths;
                pd.DropHashesExcept(pd.Paths);
                pd.DropEntriesExcept(pd.Paths);
                pd.Touch();
                settings.Save(configPath);
                RebuildPlaylistNav();
                if (string.Equals(activePlaylistName, name, StringComparison.Ordinal))
                {
                    RefreshActivePaths();
                    ApplyFilter();
                }
                ShowPlaylistSaveFailed(action, pd, "这 " + added + " 首歌曲没有加入歌单「" + name + "」。");
                return;
            }
            settings.Save(configPath);
            RebuildPlaylistNav();
            if (string.Equals(activePlaylistName, name, StringComparison.Ordinal))
            {
                RefreshActivePaths();
                ApplyFilter();
            }
            SetStatus(string.Format("已从文件加入 {0} 首到歌单「{1}」，正在读取标签…{2}", added, name,
                skipped > 0 ? "（" + skipped + " 项无法读取、不支持或已在歌单里）" : ""));
            // 后台批量补标签：复用既有 QueuePlaylistTagFill —— 它按 pd.Paths 找出 detachedTracks 里
            // 尚未 TagsLoaded 的曲目，ThreadPool 里读标签、每 64 首回 UI、收尾只保存该歌单自己的 JSON。
            // 取消靠 tagFillToken（切歌单/改筛选/删歌单/重命名都会自增）。
            // 当前歌单不必再排：上面的 ApplyFilter 末尾已经排了一次（见 MainForm.cs 的 ApplyFilter）。
            if (!string.Equals(activePlaylistName, name, StringComparison.Ordinal)) QueuePlaylistTagFill(pd);
        }

        // 资源管理器拖到侧边栏歌单按钮上：与对话框入口完全共用 AddPathsToPlaylist
        void DragFilesToPlaylist(string name, IDataObject data)
        {
            if (string.IsNullOrEmpty(name))
            {
                SetStatus("请把文件拖到某个歌单按钮上");
                return;
            }
            if (!CanImport()) return;
            string[] files = null;
            try { files = data == null ? null : (string[])data.GetData(DataFormats.FileDrop); }
            catch (Exception ex) { LogQuiet("读取拖放文件失败", ex); }
            if (files == null || files.Length == 0) return;
            AddPathsToPlaylist(name, new List<string>(files), "拖放加入歌单");
        }

        void RemoveSelectedFromPlaylist()
        {
            PlaylistDef pd = settings.FindPlaylist(activePlaylistName);
            if (pd == null) return;
            HashSet<string> kill = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (int i in list.SelectedIndices)
                if (i >= 0 && i < view.Count) kill.Add(view[i].Path);
            if (kill.Count == 0) return;
            // 保存失败时要整体回滚：路径、校验值、自带信息一并留一份
            List<string> previousPaths = new List<string>(pd.Paths);
            Dictionary<string, string> previousHashes = new Dictionary<string, string>(pd.Hashes, pd.Hashes.Comparer);
            Dictionary<string, PlaylistEntry> previousEntries = new Dictionary<string, PlaylistEntry>(pd.Entries, pd.Entries.Comparer);
            int n = pd.Paths.RemoveAll(delegate(string p) { return kill.Contains(p); });
            if (n <= 0) return;
            pd.DropHashesExcept(pd.Paths);
            pd.DropEntriesExcept(pd.Paths);
            pd.Touch();
            if (!SavePlaylist(pd))
            {
                pd.Paths = previousPaths;
                pd.Hashes = previousHashes;
                pd.Entries = previousEntries;
                pd.Touch();
                settings.Save(configPath);
                RebuildPlaylistNav();
                RefreshActivePaths();
                ApplyFilter();
                ShowPlaylistSaveFailed("从歌单移除歌曲", pd, "这 " + n + " 首没有从歌单「" + pd.Name + "」移除。");
                return;
            }
            settings.Save(configPath);
            RebuildPlaylistNav();
            RefreshActivePaths();
            ApplyFilter();
            SetStatus(string.Format("已从歌单「{0}」移除 {1} 首（文件仍在磁盘上）", pd.Name, n));
        }

        void ReplacePlaylistWithView(string name)
        {
            PlaylistDef pd = settings.FindPlaylist(name);
            if (pd == null) return;
            if (MessageBox.Show(this, "用当前列表（" + view.Count + " 首）替换歌单「" + name + "」的内容？", "更新歌单",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            List<string> ps = new List<string>();
            var entries = new Dictionary<string, PlaylistEntry>(StringComparer.OrdinalIgnoreCase);
            var have = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < view.Count; i++)
            {
                Track t = view[i];
                string path;
                if (!Playlist.TryAddUniquePath(have, t.Path, out path)) continue;
                ps.Add(path);
                PlaylistEntry entry = PlaylistEntry.FromTrack(t);
                if (entry != null) entries[path] = entry;
            }
            List<string> previousPaths = new List<string>(pd.Paths);
            Dictionary<string, PlaylistEntry> previousEntries = new Dictionary<string, PlaylistEntry>(pd.Entries, pd.Entries.Comparer);
            pd.Paths = ps;
            pd.Entries = entries;    // 歌单自带信息随视图重建，避免留下已移除路径的旧条目
            pd.Touch();
            if (!SavePlaylist(pd))
            {
                // 回滚：整个歌单内容退回替换前（内存与磁盘一致，不显示「已更新」）
                pd.Paths = previousPaths;
                pd.Entries = previousEntries;
                pd.Touch();
                settings.Save(configPath);
                RebuildPlaylistNav();
                if (string.Equals(activePlaylistName, name, StringComparison.Ordinal))
                {
                    RefreshActivePaths();
                    ApplyFilter();
                }
                ShowPlaylistSaveFailed("更新歌单", pd, "歌单「" + name + "」的内容没有更新。");
                return;
            }
            settings.Save(configPath);
            RebuildPlaylistNav();
            if (string.Equals(activePlaylistName, name, StringComparison.Ordinal))
            {
                RefreshActivePaths();
                ApplyFilter();
            }
            SetStatus("已用当前列表更新歌单「" + name + "」");
        }

        void RenamePlaylist(string name)
        {
            PlaylistDef pd = settings.FindPlaylist(name);
            if (pd == null) return;
            string nn = PromptBox.Show(this, T, "重命名歌单", "新的名称", pd.Name);
            if (nn == null) return;
            nn = nn.Trim();
            if (nn.Length == 0 || string.Equals(nn, pd.Name, StringComparison.Ordinal)) return;
            if (settings.FindPlaylist(nn) != null) { SetStatus("已有同名歌单：" + nn); return; }
            string previousName = pd.Name;
            string previousActive = activePlaylistName;
            pd.Name = nn;
            if (string.Equals(activePlaylistName, name, StringComparison.Ordinal)) activePlaylistName = nn;
            settings.ActivePlaylist = activePlaylistName;
            if (!SavePlaylist(pd))
            {
                pd.Name = previousName;                     // 回滚：名称与当前歌单都退回原状
                activePlaylistName = previousActive;
                settings.ActivePlaylist = previousActive;
                settings.Save(configPath);
                RebuildPlaylistNav();
                UpdateStatus();
                ShowPlaylistSaveFailed("重命名歌单", pd, "歌单「" + previousName + "」没有改名。");
                return;
            }
            settings.Save(configPath);
            RebuildPlaylistNav();
            UpdateStatus();
            // v2.1.0：重命名后作废上一轮后台补标签（旧任务不得继续回填/写盘），再按新状态重新排队，
            // 否则一次重命名会把「刚加入的曲目」的标签补全打断且不会自动恢复。
            tagFillToken++;
            QueuePlaylistTagFill(pd);
            SetStatus("歌单已重命名：" + nn);
        }

        void DeletePlaylist(string name)
        {
            PlaylistDef pd = settings.FindPlaylist(name);
            if (pd == null)
            {
                // v2.1.0：不再静默返回。侧边栏按钮的 Tag 指向的名字在歌单数据里找不到时
                //（改名失败、外部改了歌单文件、侧边栏未刷新），用户只会看到「点了没反应」。
                // 这里给可见提示并重建导航，让侧边栏与实际数据重新对齐。
                LogQuiet("DeletePlaylist 找不到歌单：" + name, null);
                RebuildPlaylistNav();
                SetStatus("歌单「" + name + "」已不存在，已刷新歌单列表");
                return;
            }
            if (MessageBox.Show(this, "删除歌单「" + name + "」？（不会删除音乐文件）", "删除歌单",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
            {
                SetStatus("已取消删除歌单");
                return;
            }

            // 先取消该歌单的筛选，避免删除后列表还停留在已经不存在的歌单上
            bool wasActive = string.Equals(activePlaylistName, name, StringComparison.Ordinal);
            // 保存失败要整体回滚（内存 = 磁盘），因此先把被删除影响到的状态留一份
            int previousIndex = settings.Playlists.IndexOf(pd);
            string previousActive = activePlaylistName;
            PlaylistDef previousOwner = playlistTracksOwner;
            List<Track> previousCache = playlistTracksCache;
            int previousRevision = playlistTracksRevision;
            int previousToken = tagFillToken;

            settings.Playlists.Remove(pd);
            if (ReferenceEquals(playlistTracksOwner, pd))
            {
                playlistTracksOwner = null;
                playlistTracksCache = null;
                playlistTracksRevision = int.MaxValue;
            }
            tagFillToken++;
            if (wasActive)
            {
                activePlaylistName = "";
                settings.ActivePlaylist = "";
                activePaths = null;
            }
            string deleteError;
            if (!PlaylistStore.DeletePlaylistFile(SafePlaylistDir(), pd, out deleteError))
            {
                // 删除没有写进磁盘：整体回滚，歌单仍在内存里（与磁盘一致），
                // 绝不显示「已删除」，也不让「删了又回来」变成一次静默的意外。
                if (previousIndex >= 0 && previousIndex <= settings.Playlists.Count)
                    settings.Playlists.Insert(previousIndex, pd);
                else settings.Playlists.Add(pd);
                activePlaylistName = previousActive;
                settings.ActivePlaylist = previousActive;
                playlistTracksOwner = previousOwner;
                playlistTracksCache = previousCache;
                playlistTracksRevision = previousRevision;
                tagFillToken = previousToken;
                settings.Save(configPath);
                RefreshActivePaths();
                RebuildPlaylistNav();
                if (wasActive) ApplyFilter();
                else UpdateStatus();
                ShowPlaylistSaveFailed("删除歌单", pd, "歌单「" + name + "」没有被删除（其它歌单不受影响）。");
                return;
            }
            settings.Save(configPath);
            RefreshActivePaths();
            RebuildPlaylistNav();
            if (wasActive) ApplyFilter();
            else UpdateStatus();
            SetStatus("已删除歌单：" + name);
        }

        // ============ 由歌单构建 Track 列表（不依赖曲库） ============
        // 命中曲库：复用同一个 Track 对象（播放高亮 / 选中态才不会分裂成两份状态）。
        // 未命中：只用歌单自带信息构造对象，这里不做任何标签解析（不碰 UI 线程的重活）。
        List<Track> BuildPlaylistTracks(PlaylistDef pd, out int outsideLibrary)
        {
            outsideLibrary = 0;
            List<Track> res = new List<Track>(pd == null ? 0 : pd.Paths.Count);
            if (pd == null) return res;
            Dictionary<string, Track> library = new Dictionary<string, Track>(allTracks.Count, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < allTracks.Count; i++) library[allTracks[i].Path] = allTracks[i];
            for (int i = 0; i < pd.Paths.Count; i++)
            {
                string path = pd.Paths[i];
                Track t;
                if (library.TryGetValue(path, out t)) { res.Add(t); continue; }
                outsideLibrary++;
                if (!detachedTracks.TryGetValue(path, out t))
                {
                    t = new Track();
                    t.Path = path;
                    try { t.Ext = Path.GetExtension(path).ToLowerInvariant(); }
                    catch { t.Ext = ""; }
                    PlaylistEntry entry = pd.EntryOf(path);
                    if (entry != null) entry.ApplyTo(t);   // 自带信息：不读文件、不解析标签
                    detachedTracks[path] = t;
                }
                res.Add(t);
            }
            return res;
        }

        // 视图缓存：同一歌单且未变更时直接复用（搜索每次输入都会走这里，不能重建）
        List<Track> PlaylistViewTracks(PlaylistDef pd)
        {
            if (pd == null) return new List<Track>();
            if (playlistTracksCache != null && ReferenceEquals(playlistTracksOwner, pd)
                && playlistTracksRevision == pd.Revision) return playlistTracksCache;
            int outside;
            List<Track> built = BuildPlaylistTracks(pd, out outside);
            playlistTracksOwner = pd;
            playlistTracksRevision = pd.Revision;
            playlistTracksCache = built;
            playlistTracksOutside = outside;
            return built;
        }

        int PlaylistTracksOutsideLibrary(PlaylistDef pd)
        {
            if (pd == null) return 0;
            if (ReferenceEquals(playlistTracksOwner, pd) && playlistTracksRevision == pd.Revision)
                return playlistTracksOutside;      // 命缓存：几乎免费
            var library = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < allTracks.Count; i++) library.Add(allTracks[i].Path);
            int outside = 0;
            for (int i = 0; i < pd.Paths.Count; i++)
                if (!library.Contains(pd.Paths[i])) outside++;
            return outside;
        }

        // ---------- 后台补标签（缓存 + 分批回 UI + 可取消） ----------
        // 只补「不在曲库」的曲目：它们没有曲库那份已经解析好的标签。
        // tagFillToken 自增即取消（切歌单、改筛选、删歌单都会自增）。
        void QueuePlaylistTagFill(PlaylistDef pd)
        {
            if (pd == null || list == null || IsDisposed) return;
            var pending = new List<string>();
            for (int i = 0; i < pd.Paths.Count; i++)
            {
                string path = pd.Paths[i];
                Track t;
                if (!detachedTracks.TryGetValue(path, out t)) continue;   // 命中曲库的曲目已带标签
                if (t.TagsLoaded) continue;
                if (tagFillAttempted.Contains(path)) continue;            // 补不到的不重复尝试（切歌单不刷屏）
                pending.Add(path);
            }
            if (pending.Count == 0) return;
            int token = tagFillToken;
            TagCache tagCache = settings.UseCache ? cache : null;
            ThreadPool.QueueUserWorkItem(delegate
            {
                var batch = new List<KeyValuePair<string, PlaylistEntry>>(64);
                var missed = new List<string>();
                for (int i = 0; i < pending.Count; i++)
                {
                    if (token != tagFillToken) return;                    // 已取消：不碰 UI，也不写文件
                    string path = pending[i];
                    PlaylistEntry entry = null;
                    try
                    {
                        if (File.Exists(path))
                        {
                            Track fresh = Library.MakeTrack(path);
                            Library.FillTags(fresh, tagCache, settings);    // 后台线程读标签（TagCache 自带锁）
                            entry = PlaylistEntry.FromTrack(fresh);
                        }
                    }
                    catch { entry = null; }
                    if (entry == null) { missed.Add(path); continue; }
                    batch.Add(new KeyValuePair<string, PlaylistEntry>(path, entry));
                    if (batch.Count >= 64)
                    {
                        PostTagBatch(pd, batch, token);                          // 每 64 首回一次 UI
                        batch = new List<KeyValuePair<string, PlaylistEntry>>(64);
                    }
                }
                if (batch.Count > 0) PostTagBatch(pd, batch, token);
                if (missed.Count > 0) PostTagMisses(missed, token);
                try { BeginInvoke((MethodInvoker)delegate { FinishPlaylistTagFill(pd, token); }); }
                catch (InvalidOperationException) { }                          // 窗口已关：放弃收尾
            });
        }

        void PostTagMisses(List<string> missed, int token)
        {
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    if (IsDisposed || token != tagFillToken) return;
                    for (int i = 0; i < missed.Count; i++) tagFillAttempted.Add(missed[i]);
                });
            }
            catch (InvalidOperationException) { }
        }

        void PostTagBatch(PlaylistDef pd, List<KeyValuePair<string, PlaylistEntry>> batch, int token)
        {
            try { BeginInvoke((MethodInvoker)delegate { ApplyTagBatch(pd, batch, token); }); }
            catch (InvalidOperationException) { }
        }

        void ApplyTagBatch(PlaylistDef pd, List<KeyValuePair<string, PlaylistEntry>> batch, int token)
        {
            if (IsDisposed || token != tagFillToken) return;
            int applied = 0;
            for (int i = 0; i < batch.Count; i++)
            {
                Track track;
                if (!detachedTracks.TryGetValue(batch[i].Key, out track)) continue;
                batch[i].Value.ApplyTo(track);        // 同一个对象，行绘制立即用上新标签
                track.TagsLoaded = true;              // 尝试过就不再重试（标签缺失只影响艺术家/专辑列）
                track.TagsFailed = !batch[i].Value.Tags;
                pd.SetEntry(batch[i].Key, batch[i].Value);
                applied++;
            }
            if (applied == 0) return;
            tagFillChanged = true;
            statsDirty = true;
            if (list != null && !list.IsDisposed) list.Invalidate();
            UpdateStatus();
        }

        void FinishPlaylistTagFill(PlaylistDef pd, int token)
        {
            if (IsDisposed || token != tagFillToken) return;
            if (tagFillChanged)
            {
                tagFillChanged = false;
                // 只写回本歌单自己的 JSON（失败时会给出可见提示，不静默当真）
                SavePlaylist(pd);
            }
            // 时长/艺术家补齐后排序结果才准确：当前歌单仍在按列排序就重排一次
            if (sortColumn > 0 && ReferenceEquals(settings.FindPlaylist(activePlaylistName), pd)) ApplyFilter();
        }

        // 导出用（v2.0.1 起不再依赖曲库：曲库里没有的曲目同样能导出 m3u）
        List<Track> TracksForPlaylist(PlaylistDef pd)
        {
            int outside;
            return BuildPlaylistTracks(pd, out outside);
        }

        // ============ 导入为歌单（新建具名歌单，曲目不写入 allTracks） ============
        void ImportPlaylistAsNewPlaylist()
        {
            if (!CanImport()) return;
            using (var dialog = new OpenFileDialog())
            {
                dialog.Filter = "播放列表 (*.m3u;*.m3u8)|*.m3u;*.m3u8|所有文件|*.*";
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                string file = TrackImport.PathKey(dialog.FileName);
                if (file.Length == 0) return;
                var paths = new List<string>();
                var folders = new List<string>();
                var notes = new List<string>();
                int skipped = 0;
                string error = "";
                paths.AddRange(Playlist.ImportM3U(file, folders, out skipped, out error));
                if (error.Length > 0) notes.Add(Path.GetFileName(file) + " 读取失败：" + error);
                bool? include = null;
                if (folders.Count > 0)
                {
                    include = FolderImportDialog.Choose(this, T, file, settings.Recursive, true);
                    if (!include.HasValue) { SetStatus("已取消导入为歌单：" + Path.GetFileName(file)); return; }
                    notes.Add(ExpandNote(include.Value, folders.Count, true));
                }
                string baseName = "";
                try { baseName = Path.GetFileNameWithoutExtension(file); }
                catch { baseName = ""; }
                StartPlaylistImport(baseName, paths, folders, include, skipped, string.Join(" · ", notes.ToArray()));
            }
        }

        void ImportFolderAsNewPlaylist()
        {
            if (!CanImport()) return;
            using (var picker = new FolderBrowserDialog())
            {
                picker.Description = "选择要导入为歌单的音乐文件夹";
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                string folder = TrackImport.PathKey(picker.SelectedPath);
                if (folder.Length == 0) return;
                bool? include = FolderImportDialog.Choose(this, T, folder, settings.IncludeSubfolders(folder));
                if (!include.HasValue) { SetStatus("已取消导入。"); return; }
                string baseName = "";
                try { baseName = new DirectoryInfo(folder).Name; }
                catch { baseName = ""; }
                StartPlaylistImport(baseName, new List<string>(), new List<string> { folder }, include, 0,
                    ExpandNote(include.Value, 1, false));
            }
        }

        // 后台解析标签后建歌单；全程不写 allTracks（曲库不受影响）
        void StartPlaylistImport(string baseName, List<string> files, List<string> folders, bool? include,
            int unavailable, string note)
        {
            if (!CanImport()) return;
            scanning = true;
            SetStatus("正在导入为歌单…", TimeSpan.Zero);
            UpdateEmptyState();
            TagCache tagCache = settings.UseCache ? cache : null;
            var seeds = new List<string>(files);
            ThreadPool.QueueUserWorkItem(delegate
            {
                var tracks = new List<Track>();
                int skipped = unavailable;
                string error = "";
                try
                {
                    // m3u 里解析出的歌曲保持原有先后顺序，目录展开的结果追加到队尾
                    var all = new List<string>(seeds);
                    for (int i = 0; i < folders.Count; i++)
                        all.AddRange(Library.CollectFiles(new List<string> { folders[i] }, settings, null, null, include));
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < all.Count; i++)
                    {
                        string path;
                        if (!Playlist.TryAddUniquePath(seen, all[i], out path)) continue;
                        bool audio = false;
                        try { audio = File.Exists(path) && TagReader.IsAudio(path, settings.Extensions); }
                        catch { audio = false; }
                        if (!audio) { skipped++; continue; }
                        Track track = Library.MakeTrack(path);
                        Library.FillTags(track, tagCache, settings);
                        tracks.Add(track);
                    }
                }
                catch (Exception ex) { error = ex.Message; }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        scanning = false;
                        CreatePlaylistFromTracks(baseName, tracks, skipped, note, error);
                    });
                }
                catch (InvalidOperationException) { }
            });
        }

        void CreatePlaylistFromTracks(string baseName, List<Track> tracks, int skipped, string note, string error)
        {
            if (error.Length > 0)
            {
                SetStatus("导入为歌单失败：" + error, TimeSpan.FromSeconds(10));
                UpdateEmptyState();
                return;
            }
            if (tracks == null || tracks.Count == 0)
            {
                string empty = "未找到可导入的歌曲。";
                if (skipped > 0) empty += string.Format("（{0} 项无法读取或不支持）", skipped);
                if (note.Length > 0) empty += " · " + note;
                SetStatus(empty);
                UpdateEmptyState();
                return;
            }

            string name = UniquePlaylistName(baseName);
            PlaylistDef pd = new PlaylistDef(name);
            HashSet<string> have = pd.PathKeySet();
            for (int i = 0; i < tracks.Count; i++)
            {
                Track t = tracks[i];
                if (t == null || string.IsNullOrEmpty(t.Path)) continue;
                string path;
                if (!Playlist.TryAddUniquePath(have, t.Path, out path)) continue;
                pd.Paths.Add(path);
                pd.SetEntry(path, PlaylistEntry.FromTrack(t));   // 曲目信息随歌单走
                if (!string.IsNullOrEmpty(t.Hash)) pd.SetHash(path, t.Hash);
            }
            if (pd.Paths.Count == 0)
            {
                SetStatus("未找到可导入的歌曲。");
                UpdateEmptyState();
                return;
            }

            settings.Playlists.Add(pd);
            if (!SavePlaylist(pd))
            {
                // 写文件失败必须可见：撤掉这个还没存下的歌单，不假装导入成功
                settings.Playlists.Remove(pd);
                UpdateEmptyState();
                ShowPlaylistSaveFailed("导入为歌单", pd, "导入的「" + name + "」没有创建。");
                return;
            }
            settings.Save(configPath);
            RebuildPlaylistNav();
            SelectPlaylist(name);
            string status = string.Format("已导入为歌单「{0}」· {1} 首（未写入曲库）", name, pd.Paths.Count);
            if (skipped > 0) status += string.Format(" · 无法读取或不支持 {0} 项", skipped);
            if (note.Length > 0) status += " · " + note;
            SetStatus(status, TimeSpan.FromSeconds(9));
        }

        // 自动取名：m3u 文件名去扩展名 / 文件夹名；重名自动加后缀（右键已有重命名，不再弹输入框）
        string UniquePlaylistName(string baseName)
        {
            string root = baseName == null ? "" : baseName.Trim();
            if (root.Length == 0) root = "导入的歌单";
            if (settings.FindPlaylist(root) == null) return root;
            for (int n = 2; n < 1000; n++)
            {
                string candidate = root + " (" + n + ")";
                if (settings.FindPlaylist(candidate) == null) return candidate;
            }
            return root + " (" + DateTime.Now.ToString("HHmmss") + ")";
        }

        void ExportPlaylistByName(string name)
        {
            PlaylistDef pd = settings.FindPlaylist(name);
            if (pd == null) return;
            List<Track> tracks = TracksForPlaylist(pd);
            if (tracks.Count == 0) { SetStatus("歌单「" + name + "」里没有可导出的歌曲"); return; }
            QueuePlaylistTagFill(pd);   // 顺带在后台补齐还缺的标签，下次导出就带着艺术家/时长
            SaveFileDialog d = new SaveFileDialog();
            d.Filter = "播放列表 (*.m3u)|*.m3u";
            d.FileName = SafeFileName(name) + ".m3u";
            if (d.ShowDialog(this) != DialogResult.OK) return;
            Playlist.ExportM3U(d.FileName, tracks);
            SetStatus("已导出歌单：" + d.FileName);
        }

        static string SafeFileName(string s)
        {
            if (string.IsNullOrEmpty(s)) return "playlist";
            StringBuilder sb = new StringBuilder();
            char[] bad = Path.GetInvalidFileNameChars();
            foreach (char c in s) sb.Append(Array.IndexOf(bad, c) >= 0 ? '_' : c);
            string r = sb.ToString().Trim();
            return r.Length == 0 ? "playlist" : r;
        }
    }

    // ============ 临时菜单的释放时机（v2.0.1 崩溃修复） ============
    // 每次显示新建的 ContextMenuStrip 必须在 Closed 回调之外释放：Closed 返回后 WinForms 仍会在
    // ToolStripDropDown.OnItemClicked → SetVisibleCore → CreateHandle 里继续访问这个下拉框，
    // 若在 Closed 里同步 Dispose 必抛 ObjectDisposedException。
    // 这里把释放投递到消息队列末尾（BeginInvoke）；控件已销毁（正在关闭）时退化为 Application.Idle
    // 兜底释放。两条路径都不在菜单自己的消息处理期间执行，因此菜单最终仍会被释放（不会泄漏），
    // 且任何情况下都不会因为「控件已释放」抛出新异常。
    internal static class MenuLifetime
    {
        internal static void ReleaseLater(Control owner, ContextMenuStrip menu)
        {
            if (menu == null) return;
            try
            {
                if (owner != null && !owner.IsDisposed && owner.IsHandleCreated)
                {
                    owner.BeginInvoke((MethodInvoker)delegate
                    {
                        try { if (!menu.IsDisposed) menu.Dispose(); }
                        catch (Exception ex) { MainForm.LogQuiet("菜单释放失败（BeginInvoke 投递）", ex); }
                    });
                    return;
                }
            }
            catch (InvalidOperationException)
            {
                // 句柄恰好在检查与投递之间被销毁（窗口正在关闭）：落到下面的兜底路径
            }
            // 窗体/控件已销毁：不能再在该控件上投递消息，改用应用级空闲回调兜底释放
            EventHandler idle = null;
            idle = delegate
            {
                Application.Idle -= idle;
                try { if (!menu.IsDisposed) menu.Dispose(); }
                catch (Exception ex) { MainForm.LogQuiet("菜单释放失败（空闲回调）", ex); }
            };
            try { Application.Idle += idle; }
            catch (Exception ex) { MainForm.LogQuiet("菜单释放失败（挂接空闲回调）", ex); }
        }
    }

    // ============ 简单的单行输入框（新建 / 重命名歌单用） ============
    public class PromptBox : Form
    {
        TextBox box;

        PromptBox(Theme t, string title, string label, string initial)
        {
            Text = title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(380, 152);
            BackColor = t.Panel;
            ForeColor = t.Text;
            Font = t.BaseFont;
            AutoScaleMode = AutoScaleMode.None;

            Label l = new Label();
            l.Text = label;
            l.ForeColor = t.SubText;
            l.BackColor = t.Panel;
            l.SetBounds(16, 16, 348, 22);
            Controls.Add(l);

            box = new TextBox();
            box.Text = initial ?? "";
            box.BorderStyle = BorderStyle.FixedSingle;
            box.BackColor = t.InputBack;
            box.ForeColor = t.Text;
            box.Font = t.BaseFont;
            box.SetBounds(16, 44, 348, 26);
            Controls.Add(box);

            FlatButton ok = new FlatButton(t);
            ok.Text = "确定";
            ok.IsAccent = true;
            ok.SetBounds(196, 96, 80, 32);
            ok.Click += delegate { DialogResult = DialogResult.OK; };
            Controls.Add(ok);

            FlatButton cancel = new FlatButton(t);
            cancel.Text = "取消";
            cancel.SetBounds(284, 96, 80, 32);
            cancel.Click += delegate { DialogResult = DialogResult.Cancel; };
            Controls.Add(cancel);

            AcceptButton = ok;
            CancelButton = cancel;
            box.SelectAll();
        }

        public static string Show(IWin32Window owner, Theme t, string title, string label, string initial)
        {
            using (PromptBox f = new PromptBox(t, title, label, initial))
                return f.ShowDialog(owner) == DialogResult.OK ? f.box.Text : null;
        }
    }
}
