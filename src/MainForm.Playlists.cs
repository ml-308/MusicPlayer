using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace MusicPlayer
{
    // ============ 歌单：数据操作与侧边栏导航（MainForm 分部类） ============
    public partial class MainForm
    {
        void LoadPlaylistsFromStore()
        {
            string file = settings.ResolvePlaylistFile();
            List<PlaylistDef> list;
            if (PlaylistStore.TryLoad(file, out list))
            {
                settings.Playlists = list;
                settings.ClearLegacyPlaylists();
            }
            NormalizePlaylistPaths();
            if (settings.Playlists.Count > 0 && !PlaylistStore.Exists(file)) SavePlaylists();
        }

        void NormalizePlaylistPaths()
        {
            foreach (PlaylistDef definition in settings.Playlists)
            {
                var paths = new List<string>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string old in definition.Paths)
                {
                    string path = TrackImport.PathKey(old);
                    if (path.Length == 0 || !seen.Add(path)) continue;
                    paths.Add(path);
                    string hash = definition.HashOf(old);
                    if (hash.Length > 0) definition.SetHash(path, hash);
                }
                definition.Paths = paths;
                definition.DropHashesExcept(paths);
            }
        }

        bool SavePlaylists()
        {
            if (!PlaylistStore.Save(settings.ResolvePlaylistFile(), settings.Playlists))
            {
                if (lblStatusLeft != null) SetStatus("歌单保存失败，请检查设置中的歌单文件位置。", TimeSpan.FromSeconds(10));
                return false;
            }
            settings.ClearLegacyPlaylists();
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
                    if (tips != null) tips.SetToolTip(b, pd.Name + "（" + pd.Paths.Count + " 首）· 右键更多");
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
        void ShowPlaylistMenu(Control anchor, string name)
        {
            if (string.IsNullOrEmpty(name)) return;
            string target = name;
            Action pending = null;

            ContextMenuStrip m = new ContextMenuStrip();
            m.BackColor = T.Panel;
            m.ForeColor = T.Text;
            m.Font = T.BaseFont;
            m.Items.Add("用当前列表更新此歌单", null, delegate { pending = delegate { ReplacePlaylistWithView(target); }; });
            m.Items.Add("把选中歌曲加入此歌单", null, delegate { pending = delegate { AddSelectedToPlaylist(target); }; });
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("重命名…", null, delegate { pending = delegate { RenamePlaylist(target); }; });
            m.Items.Add("删除歌单", null, delegate { pending = delegate { DeletePlaylist(target); }; });
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("导出为 m3u…", null, delegate { pending = delegate { ExportPlaylistByName(target); }; });

            m.Closed += delegate
            {
                Action act = pending;
                pending = null;
                try { m.Dispose(); } catch { }
                if (act == null) return;
                try { BeginInvoke((MethodInvoker)delegate { act(); }); }
                catch { }
            };
            m.Show(anchor, new Point(0, anchor.Height));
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
            SavePlaylists();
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
            HashSet<string> have = new HashSet<string>(pd.Paths, StringComparer.OrdinalIgnoreCase);
            foreach (int i in list.SelectedIndices)
            {
                if (i < 0 || i >= view.Count) continue;
                Track t = view[i];
                string p = t.Path;
                if (!have.Add(p)) continue;
                pd.Paths.Add(p);
                if (!string.IsNullOrEmpty(t.Hash)) pd.SetHash(p, t.Hash);
            }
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
            AddSelectedPaths(pd);
            int added = pd.Paths.Count - before;
            if (added <= 0) { SetStatus("所选歌曲已经在歌单「" + name + "」里了"); return; }
            SavePlaylists();
            settings.Save(configPath);
            RebuildPlaylistNav();
            if (string.Equals(activePlaylistName, name, StringComparison.Ordinal))
            {
                RefreshActivePaths();
                ApplyFilter();
            }
            SetStatus(string.Format("已把 {0} 首加入歌单「{1}」", added, name));
        }

        void RemoveSelectedFromPlaylist()
        {
            PlaylistDef pd = settings.FindPlaylist(activePlaylistName);
            if (pd == null) return;
            HashSet<string> kill = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (int i in list.SelectedIndices)
                if (i >= 0 && i < view.Count) kill.Add(view[i].Path);
            if (kill.Count == 0) return;
            int n = pd.Paths.RemoveAll(delegate(string p) { return kill.Contains(p); });
            if (n <= 0) return;
            pd.DropHashesExcept(pd.Paths);
            SavePlaylists();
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
            for (int i = 0; i < view.Count; i++) ps.Add(view[i].Path);
            pd.Paths = ps;
            SavePlaylists();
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
            pd.Name = nn;
            if (string.Equals(activePlaylistName, name, StringComparison.Ordinal)) activePlaylistName = nn;
            settings.ActivePlaylist = activePlaylistName;
            SavePlaylists();
            settings.Save(configPath);
            RebuildPlaylistNav();
            UpdateStatus();
            SetStatus("歌单已重命名：" + nn);
        }

        void DeletePlaylist(string name)
        {
            PlaylistDef pd = settings.FindPlaylist(name);
            if (pd == null) return;
            if (MessageBox.Show(this, "删除歌单「" + name + "」？（不会删除音乐文件）", "删除歌单",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;

            // 先取消该歌单的筛选，避免删除后列表还停留在已经不存在的歌单上
            bool wasActive = string.Equals(activePlaylistName, name, StringComparison.Ordinal);
            settings.Playlists.Remove(pd);
            if (wasActive)
            {
                activePlaylistName = "";
                settings.ActivePlaylist = "";
                activePaths = null;
            }
            SavePlaylists();
            settings.Save(configPath);
            RefreshActivePaths();
            RebuildPlaylistNav();
            if (wasActive) ApplyFilter();
            else UpdateStatus();
            SetStatus("已删除歌单：" + name);
        }

        List<Track> TracksForPlaylist(PlaylistDef pd)
        {
            List<Track> res = new List<Track>();
            if (pd == null) return res;
            Dictionary<string, Track> map = new Dictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < allTracks.Count; i++) map[allTracks[i].Path] = allTracks[i];
            for (int i = 0; i < pd.Paths.Count; i++)
            {
                Track t;
                if (map.TryGetValue(pd.Paths[i], out t)) res.Add(t);
            }
            return res;
        }

        void ExportPlaylistByName(string name)
        {
            PlaylistDef pd = settings.FindPlaylist(name);
            if (pd == null) return;
            List<Track> tracks = TracksForPlaylist(pd);
            if (tracks.Count == 0) { SetStatus("歌单「" + name + "」里没有可导出的歌曲"); return; }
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
