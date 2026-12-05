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
            btnMore = MakeIconButton(Glyphs.More, 40, "更多曲库操作");
            libraryMenu = new ContextMenuStrip();
            libraryMenu.BackColor = T.Panel;
            libraryMenu.ForeColor = T.Text;
            libraryMenu.Font = T.BaseFont;
            ToolStripItem rescan = libraryMenu.Items.Add("重新读取文件夹 (Ctrl+R)", null, delegate { RescanFolders(); });
            libraryMenu.Items.Add("导入播放列表…", null, delegate { ImportPlaylist(); });
            ToolStripItem export = libraryMenu.Items.Add("导出当前列表…", null, delegate { ExportPlaylist(); });
            ToolStripItem shuffle = libraryMenu.Items.Add("随机打乱列表顺序", null, delegate { ShuffleList(); });
            libraryMenu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem details = new ToolStripMenuItem("显示格式、比特率、大小和路径");
            details.CheckOnClick = true;
            details.CheckedChanged += delegate { showTrackDetails = details.Checked; FitColumns(); };
            libraryMenu.Items.Add(details);
            libraryMenu.Items.Add(new ToolStripSeparator());
            ToolStripItem remove = libraryMenu.Items.Add("移除选中歌曲 (Delete)", null, delegate { RemoveSelected(); });
            ToolStripItem clear = libraryMenu.Items.Add("清空全部歌曲…", null, delegate { ClearList(); });
            libraryMenu.Opening += delegate
            {
                rescan.Enabled = !scanning && settings.Folders.Count > 0;
                export.Enabled = shuffle.Enabled = view.Count > 0;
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
            if (scanning)
            {
                lblEmptyTitle.Text = "正在扫描音乐…";
                lblEmptyDetail.Text = "找到的歌曲会陆续显示在曲库里。";
            }
            else if (searching)
            {
                lblEmptyTitle.Text = "没有匹配的歌曲";
                lblEmptyDetail.Text = "试试歌曲标题、艺术家或专辑名。";
                btnEmptyPrimary.Text = "清空搜索";
            }
            else if (inPlaylist)
            {
                lblEmptyTitle.Text = "这个歌单还没有可播放的歌曲";
                lblEmptyDetail.Text = "在全部歌曲中右键点击歌曲，即可加入歌单。";
                btnEmptyPrimary.Text = "浏览全部歌曲";
            }
            else
            {
                lblEmptyTitle.Text = "添加本地音乐";
                lblEmptyDetail.Text = "选择音乐文件夹，或将歌曲直接拖到这里。";
                btnEmptyPrimary.Text = "添加文件夹";
            }
            btnEmptyPrimary.Visible = !scanning;
            btnEmptySecondary.Visible = !scanning && !searching && !inPlaylist;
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
            int[] widths = { S(60), S(182), S(112), S(112), S(72), S(66), S(84), S(84), S(260) };
            int visible = showTrackDetails ? widths.Length : 5;
            int baseline = 0;
            for (int i = 0; i < visible; i++) baseline += widths[i];
            int extra = Math.Max(0, avail - baseline);
            widths[1] += extra / 2;
            widths[2] += extra / 4;
            widths[showTrackDetails ? 8 : 3] += extra - extra / 2 - extra / 4;
            for (int i = 0; i < widths.Length; i++)
            {
                int width = i < visible ? widths[i] : 0;
                if (list.Columns[i].Width != width) list.Columns[i].Width = width;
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
