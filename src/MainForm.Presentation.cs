using System;
using System.Drawing;
using System.Windows.Forms;

namespace MusicPlayer
{
    public partial class MainForm
    {
        void BuildLibraryActions()
        {
            btnAddFolder.Text = "添加文件夹";
            btnAddFolder.ShowText = true;
            btnAddFolder.Font = T.BoldFont;
            btnMore = MakeIconButton(Glyphs.More, 40, "更多操作");
            libraryMenu = new ContextMenuStrip();
            libraryMenu.BackColor = T.Panel;
            libraryMenu.ForeColor = T.Text;
            libraryMenu.Font = T.BaseFont;
            ToolStripItem rescan = libraryMenu.Items.Add("重新读取文件夹 (Ctrl+R)", null, delegate { RescanFolders(); });
            ToolStripItem importToLibrary = libraryMenu.Items.Add("导入播放列表到曲库…", null, delegate { ImportPlaylist(); });
            // 歌单可以直接从 m3u / 文件夹创建，不需要先把歌曲导入曲库；
            // 这三个入口在「更多」菜单里始终可见，曲库为空时也能使用。
            ToolStripItem importAsPlaylist = libraryMenu.Items.Add("导入为歌单 (m3u)…", null, delegate { ImportPlaylistAsNewPlaylist(); });
            ToolStripItem importFolderAsPlaylist = libraryMenu.Items.Add("从文件夹导入为歌单…", null, delegate { ImportFolderAsNewPlaylist(); });
            ToolStripItem addFilesToActive = libraryMenu.Items.Add("从文件添加到当前歌单…", null, delegate { AddFilesToPlaylist(activePlaylistName); });
            addFilesToActive.Visible = false;
            ToolStripItem export = libraryMenu.Items.Add("导出当前列表…", null, delegate { ExportPlaylist(); });
            ToolStripItem shuffle = libraryMenu.Items.Add("随机打乱列表顺序", null, delegate { ShuffleList(); });
            libraryMenu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem details = new ToolStripMenuItem("显示详细列（艺术家、专辑等）");
            details.CheckOnClick = true;
            details.Checked = showTrackDetails;
            details.CheckedChanged += delegate
            {
                showTrackDetails = settings.ShowTrackDetails = details.Checked;
                FitColumns();
            };
            libraryMenu.Items.Add(details);
            ToolStripMenuItem sort = new ToolStripMenuItem("排序方式");
            sort.DropDown.BackColor = T.Panel;
            sort.DropDown.ForeColor = T.Text;
            sort.DropDown.Font = T.BaseFont;
            ToolStripMenuItem byArtist = new ToolStripMenuItem(Library.Columns[2], null, delegate { SortBy(2); });
            ToolStripMenuItem byAlbum = new ToolStripMenuItem(Library.Columns[3], null, delegate { SortBy(3); });
            sort.DropDownItems.AddRange(new ToolStripItem[] { byArtist, byAlbum });
            libraryMenu.Items.Add(sort);
            libraryMenu.Items.Add(new ToolStripSeparator());
            ToolStripItem remove = libraryMenu.Items.Add("移除选中歌曲 (Delete)", null, delegate { RemoveSelected(); });
            ToolStripItem clear = libraryMenu.Items.Add("清空全部歌曲…", null, delegate { ClearList(); });
            libraryMenu.Opening += delegate
            {
                bool busy = scanning || restorePending;
                bool inPlaylist = (activePaths != null);
                addFilesToActive.Visible = inPlaylist;
                addFilesToActive.Text = inPlaylist ? ("从文件添加到「" + activePlaylistName + "」…") : "从文件添加到当前歌单…";
                importToLibrary.Enabled = importAsPlaylist.Enabled = importFolderAsPlaylist.Enabled = addFilesToActive.Enabled = !busy;
                rescan.Enabled = !scanning && settings.Folders.Count > 0;
                export.Enabled = shuffle.Enabled = sort.Enabled = view.Count > 0;
                byArtist.Checked = sortColumn == 2;
                byAlbum.Checked = sortColumn == 3;
                string direction = sortAsc ? " ↑" : " ↓";
                byArtist.Text = Library.Columns[2] + (byArtist.Checked ? direction : "");
                byAlbum.Text = Library.Columns[3] + (byAlbum.Checked ? direction : "");
                remove.Enabled = list.SelectedIndices.Count > 0;
                clear.Enabled = !scanning && activePaths == null && allTracks.Count > 0;
            };
            btnMore.ContextMenuStrip = libraryMenu;
            Disposed += delegate { libraryMenu.Dispose(); };
            btnMore.Click += delegate { libraryMenu.Show(btnMore, new Point(btnMore.Width, btnMore.Height), ToolStripDropDownDirection.BelowLeft); };
            listActions.Controls.AddRange(new Control[] { btnAddFolder, btnAddFiles, btnMore });
        }

        void LayoutContent()
        {
            int pad = S(24), gap = S(6), buttonHeight = S(40);
            int actionsWidth = S(128) + 2 * buttonHeight + 2 * gap;
            listActions.SetBounds(listHeader.Width - pad - actionsWidth, S(22), actionsWidth, buttonHeight);
            btnAddFolder.SetBounds(0, 0, S(128), buttonHeight);
            btnAddFiles.SetBounds(btnAddFolder.Right + gap, 0, buttonHeight, buttonHeight);
            btnMore.SetBounds(btnAddFiles.Right + gap, 0, buttonHeight, buttonHeight);
            int titleWidth = Math.Max(S(64), listActions.Left - pad - S(16));
            lblListTitle.SetBounds(pad, S(12), titleWidth, S(38));
            lblListMeta.SetBounds(pad, S(52), titleWidth, S(20));
            LayoutEmptyState();
        }

        void BuildEmptyState()
        {
            emptyPanel = new Panel { BackColor = T.Window, AllowDrop = true };
            emptyPanel.DragEnter += OnDragEnter;
            emptyPanel.DragDrop += OnDragDrop;
            emptyArtwork = new CoverView(T);
            lblEmptyTitle = new Label { Font = T.BigFont, ForeColor = T.Text, TextAlign = ContentAlignment.MiddleCenter };
            lblEmptyDetail = new Label { Font = T.BaseFont, ForeColor = T.SubText, TextAlign = ContentAlignment.MiddleCenter };
            btnEmptyPrimary = new FlatButton(T) { IsAccent = true, Font = T.BoldFont };
            btnEmptySecondary = new FlatButton(T) { Ghost = true, ShowBorder = true, Text = "添加文件" };
            btnEmptySecondary.Click += delegate { AddFiles(); };
            btnEmptyPrimary.Click += delegate
            {
                if (txtSearch.Text.Trim().Length > 0) ClearSearch();
                else if (activePaths != null) SelectPlaylist("");
                else AddFolders();
            };
            emptyPanel.Controls.AddRange(new Control[] { emptyArtwork, lblEmptyTitle, lblEmptyDetail, btnEmptyPrimary, btnEmptySecondary });
        }

        void LayoutEmptyState()
        {
            if (emptyPanel == null || list == null) return;
            emptyPanel.Bounds = list.Bounds;
            int w = emptyPanel.ClientSize.Width;
            int x = w / 2;
            int y = Math.Max(S(8), (emptyPanel.ClientSize.Height - S(190)) / 2);
            emptyArtwork.SetBounds(x - S(32), y, S(64), S(64));
            emptyArtwork.Radius = S(16);
            lblEmptyTitle.SetBounds(S(16), y + S(76), Math.Max(0, w - S(32)), S(28));
            lblEmptyDetail.SetBounds(S(16), y + S(108), Math.Max(0, w - S(32)), S(36));
            int primaryWidth = S(128), secondaryWidth = S(104), gap = S(8);
            int left = x - (primaryWidth + (btnEmptySecondary.Visible ? secondaryWidth + gap : 0)) / 2;
            btnEmptyPrimary.SetBounds(left, y + S(152), primaryWidth, S(40));
            btnEmptySecondary.SetBounds(btnEmptyPrimary.Right + gap, y + S(152), secondaryWidth, S(40));
        }

        void UpdateEmptyState()
        {
            if (emptyPanel == null) return;
            UpdatePlaybackControls();
            emptyPanel.Visible = view.Count == 0;
            if (view.Count != 0) return;
            emptyPanel.BringToFront();
            bool searching = txtSearch.Text.Trim().Length > 0;
            bool inPlaylist = activePaths != null;
            if (restorePending)
            {
                lblEmptyTitle.Text = "正在读取曲库…";
                lblEmptyDetail.Text = "正在恢复歌曲与歌单。";
            }
            else if (scanning)
            {
                lblEmptyTitle.Text = "正在处理音乐…";
                lblEmptyDetail.Text = "正在读取文件并检查重复项。";
            }
            else if (searching)
            {
                lblEmptyTitle.Text = "没有匹配的歌曲";
                lblEmptyDetail.Text = "试试歌曲标题、艺术家或专辑名。";
                btnEmptyPrimary.Text = "清空搜索";
            }
            else if (inPlaylist)
            {
                lblEmptyTitle.Text = "这个歌单还没有歌曲";
                lblEmptyDetail.Text = "点击右上角「更多」从文件添加，或把文件/文件夹拖到左侧歌单。";
                btnEmptyPrimary.Text = "浏览全部歌曲";
            }
            else
            {
                lblEmptyTitle.Text = "添加本地音乐";
                lblEmptyDetail.Text = "选择音乐文件夹，或将歌曲拖到这里；右上角「更多」可把 m3u/文件夹直接导入为歌单。";
                btnEmptyPrimary.Text = "添加文件夹";
            }
            bool busy = scanning || restorePending;
            btnEmptyPrimary.Visible = !busy;
            btnEmptySecondary.Visible = !busy && !searching && !inPlaylist;
            LayoutEmptyState();
        }

        void LayoutNowBar()
        {
            int w = nowBar.ClientSize.Width;
            int pad = S(20), centerY = S(38);
            cover.SetBounds(pad, centerY - S(26), S(52), S(52));
            cover.Radius = S(12);

            SizeSize(btnPrev, 40, 40);
            SizeSize(btnPlay, 48, 48);
            SizeSize(btnNext, 40, 40);
            SizeSize(btnStop, 36, 36);
            SizeSize(btnMode, 40, 40);
            SizeSize(btnMute, 40, 40);
            btnPlay.Radius = S(24);
            int mid = w / 2;
            btnPlay.Location = new Point(mid - btnPlay.Width / 2, centerY - btnPlay.Height / 2);
            btnPrev.Location = new Point(btnPlay.Left - S(8) - btnPrev.Width, centerY - btnPrev.Height / 2);
            btnNext.Location = new Point(btnPlay.Right + S(8), centerY - btnNext.Height / 2);
            btnStop.Location = new Point(btnNext.Right + S(4), centerY - btnStop.Height / 2);
            btnMode.Location = new Point(btnPrev.Left - S(4) - btnMode.Width, centerY - btnMode.Height / 2);

            int infoX = cover.Right + S(12);
            int infoW = Math.Max(0, btnMode.Left - infoX - S(12));
            lblTitle.SetBounds(infoX, centerY - S(24), infoW, S(24));
            lblInfo.SetBounds(infoX, centerY + S(2), infoW, S(18));

            int volumeW = Math.Max(S(40), TextRenderer.MeasureText("100%", lblVolume.Font).Width);
            lblVolume.SetBounds(w - pad - volumeW, centerY - S(10), volumeW, S(20));
            int volSliderW = Math.Max(S(44), Math.Min(S(96), lblVolume.Left - btnStop.Right - S(64)));
            volBar.SetBounds(lblVolume.Left - volSliderW - S(4), centerY - S(12), volSliderW, S(24));
            btnMute.Location = new Point(volBar.Left - btnMute.Width - S(4), centerY - btnMute.Height / 2);

            int timelineY = S(85);
            int timeWidth = Math.Max(S(48), TextRenderer.MeasureText("00:00:00", lblDur.Font).Width + S(4));
            lblPos.SetBounds(pad, timelineY - S(10), timeWidth, S(20));
            lblDur.SetBounds(w - pad - timeWidth, timelineY - S(10), timeWidth, S(20));
            seekBar.SetBounds(lblPos.Right + S(6), timelineY - S(12), Math.Max(0, lblDur.Left - lblPos.Right - S(12)), S(24));
        }

        void FitColumns()
        {
            if (list == null || list.Columns.Count < Library.Columns.Length) return;
            int avail = list.ClientSize.Width;
            if (avail <= 0) return;
            // 保留原生列索引，让表头、虚拟行及已保存的排序方式使用同一套映射。
            int[] widths;
            if (showTrackDetails)
            {
                widths = new int[] { S(52), S(200), S(116), S(116), S(88), S(70), S(80), S(84), S(248) };
                int baseline = 0;
                foreach (int width in widths) baseline += width;
                int extra = Math.Max(0, avail - baseline);
                widths[1] += extra / 2;
                widths[8] += extra - extra / 2;
            }
            else
            {
                int index = S(52), duration = S(88);
                widths = new int[] { index, Math.Max(0, avail - index - duration), 0, 0, duration, 0, 0, 0, 0 };
            }
            for (int i = 0; i < widths.Length; i++)
            {
                if (list.Columns[i].Width != widths[i]) list.Columns[i].Width = widths[i];
            }
            // 折叠详细列后，原生控件可能移除滚动条并扩大客户区。
            if (!showTrackDetails && list.ClientSize.Width != avail)
            {
                int songWidth = Math.Max(0, list.ClientSize.Width - widths[0] - widths[4]);
                if (list.Columns[1].Width != songWidth) list.Columns[1].Width = songWidth;
            }
            list.SortColumnIndex = sortColumn <= 0 ? -1 : sortColumn;
            list.SortAscending = sortAsc;
        }

        void SelectFirstSearchResult(bool play)
        {
            if (searchTimer != null && searchTimer.Enabled)
            {
                searchTimer.Stop();
                ApplyFilter();
            }
            if (view.Count == 0) return;
            list.Focus();
            list.SelectedIndices.Clear();
            list.SelectedIndices.Add(0);
            list.Items[0].Focused = true;
            list.EnsureVisible(0);
            if (play) PlayAt(0);
        }

        static Control FindFocusedControl(ContainerControl container)
        {
            Control active = container.ActiveControl;
            ContainerControl child = active as ContainerControl;
            return child == null ? active : FindFocusedControl(child);
        }

        void SetButtonGlyph(FlatButton button, string glyph, string name)
        {
            if (button.Glyph != glyph)
            {
                button.Glyph = glyph;
                button.Invalidate();
            }
            button.AccessibleName = name;
            tips.SetToolTip(button, name);
        }

        void UpdateModeButton()
        {
            SetButtonGlyph(btnMode, T.ModeGlyph(settings.PlayMode), "播放模式：" + Playlist.ModeName(settings.PlayMode) + "（Ctrl+M）");
        }

        void UpdateVolumeUI()
        {
            volBar.Value = muted ? 0 : settings.Volume;
            lblVolume.Text = muted ? "静音" : settings.Volume + "%";
            SetButtonGlyph(btnMute, muted || settings.Volume == 0 ? Glyphs.Mute : Glyphs.Volume,
                muted ? "取消静音" : "静音 · 当前音量 " + settings.Volume + "%");
        }

        void UpdatePlaybackControls()
        {
            bool hasTrack = engine != null && engine.HasTrack;
            btnPlay.Enabled = hasTrack || view.Count > 0;
            btnPrev.Enabled = hasTrack || view.Count > 0;
            btnNext.Enabled = view.Count > 0;
            btnStop.Enabled = hasTrack;
            seekBar.Enabled = hasTrack;
        }
    }
}
