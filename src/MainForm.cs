using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace MusicPlayer
{
    public partial class MainForm : Form
    {
        // ---------- 状态 ----------
        Settings settings;
        string configPath = "";
        string cachePath = "";
        TagCache cache;
        AudioEngine engine;
        Playlist playlist = new Playlist();
        List<Track> allTracks = new List<Track>();
        List<Track> view = new List<Track>();
        Theme T;
        System.Windows.Forms.Timer timer;
        volatile bool scanning = false;
        string coverPathLoaded = "";
        Image coverImage = null;
        DateTime sleepUntil = DateTime.MinValue;
        int sortColumn = 0;
        bool sortAsc = true;

        // ---------- 迷你模式（收起）----------
        MiniPlayerPanel mini;
        bool miniMode = false;                 // 当前是否处于迷你态
        DateTime lastUserAction = DateTime.Now;
        DateTime miniSince = DateTime.MinValue;
        DateTime restoredAt = DateTime.MinValue;   // 最近一次“手动还原”的时刻（用于冷静期）
        Point restoreBoundsLoc;
        Size restoreBoundsSize;
        bool restoreMaximized = false;
        bool miniTopMost = true;
        System.Windows.Forms.Timer miniTick;   // 空闲检测
        FlatButton btnMiniToggle;              // 顶栏“收起”按钮

        // ---------- 控件 ----------
        Panel headerBar, sidebar, contentPanel, listHeader, nowBar, statusBar, searchPanel;
        FlatButton btnAddFolder, btnAddFiles, btnSettings;
        FlatButton btnPrev, btnPlay, btnStop, btnNext, btnMode, btnMute, btnLyrics;
        FlatButton btnLibraryNav;
        LyricsForm lyricsForm;
        TextBox txtSearch;
        FlatButton btnSearchClear;
        Label lblSearchIcon;
        BrandBadge brandBadge;
        Label lblAppName, lblAppSub, lblNavTitle, lblStatTitle;
        Label[] statNames = new Label[3], statValues = new Label[3];
        Label lblListTitle, lblListMeta, lblEmptyTitle, lblEmptyDetail;
        Panel emptyPanel;
        CoverView emptyArtwork;
        FlatButton btnEmptyPrimary, btnEmptySecondary, btnMore;
        ContextMenuStrip libraryMenu;
        bool showTrackDetails;
        Panel listActions, playlistPanel;
        FlatButton btnNewPlaylist;
        Label lblPlaylistTitle;
        List<FlatButton> playlistButtons = new List<FlatButton>();
        string activePlaylistName = "";        // 空 = 全部歌曲
        HashSet<string> activePaths = null;    // 当前歌单的路径集合（null = 不过滤）

        TrackListView list;
        CoverView cover;
        Label lblTitle, lblInfo, lblPos, lblDur, lblVolume, lblStatusLeft, lblStatusMid, lblStatusRight;
        SliderBar seekBar, volBar;
        NotifyIcon tray;
        ContextMenuStrip listMenu, trayMenu;
        ToolTip tips;

        // ---------- 列表聚合统计（避免每次刷新都遍历整个列表） ----------
        Track playingTrack = null;         // 当前曲目对象，与列表顺序解耦
        double viewDuration = 0;
        long viewSize = 0;
        bool statsDirty = true;
        DateTime statsUpdatedAt = DateTime.MinValue;
        System.Windows.Forms.Timer searchTimer;
        bool compactSidebar = false;
        int dpiCache = 96;
        DateTime statusUntil = DateTime.MinValue;
        volatile bool restorePending = false;
        bool searchFocused = false;
        const string DefaultStatus = "就绪 · Ctrl+F 搜索 · 空格播放或暂停";

        // 与 Program.LogError 同一套日志文件（可执行文件同目录的 MusicPlayer.error.log），
        // 供「本该静默但仍需可查」的位置记录真因，不额外弹窗。
        // internal（v2.1.0）：MenuLifetime 是同级类，菜单释放失败也要进同一份日志。
        internal static void LogQuiet(string what, Exception ex)
        {
            try
            {
                string dir = Path.GetDirectoryName(Application.ExecutablePath);
                string file = Path.Combine(dir, "MusicPlayer.error.log");
                File.AppendAllText(file,
                    "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + (what == null ? "" : what) + "\r\n" +
                    (ex == null ? "(无异常对象)" : ex.ToString()) + "\r\n\r\n",
                    Encoding.UTF8);
            }
            catch { }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);
        const int EM_SETCUEBANNER = 0x1501;
        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr hIcon);

        public MainForm()
        {
            configPath = Path.Combine(AppDir(), "MusicPlayer.config.json");
            cachePath = Path.Combine(AppDir(), "MusicPlayer.cache.json");
            settings = Settings.Load(configPath);
            T = Theme.Create(settings.Theme);

            Text = "轻音播放器  -  Light Music Player";
            BackColor = T.Window;
            ForeColor = T.Text;
            Font = T.BaseFont;
            AutoScaleMode = AutoScaleMode.None;
            MinimumSize = new Size(S(860), S(540));
            StartPosition = FormStartPosition.CenterScreen;
            AllowDrop = true;
            KeyPreview = true;

            showTrackDetails = settings.ShowTrackDetails;
            sortColumn = settings.SortColumn;
            sortAsc = settings.SortAsc;
            LoadPlaylistsFromStore();
            ApplyLyricsDirs();
            activePlaylistName = settings.ActivePlaylist ?? "";
            if (settings.FindPlaylist(activePlaylistName) == null) activePlaylistName = "";
            RefreshActivePaths();
            ApplyTheme();

            BuildUI();
            ApplySettingsToUI();

            engine = new AudioEngine(settings);
            engine.TrackOpened += delegate(string p) { OnTrackOpened(p); };
            engine.TrackEnded += delegate() { OnTrackEnded(); };
            engine.TrackFailed += delegate(string msg) { OnTrackFailed(msg); };
            engine.StateChanged += delegate() { UpdatePlayButton(); };

            playlist.Mode = settings.PlayMode;
            playlist.HistoryLength = settings.HistoryLength;
            playlist.StopAfterCurrent = settings.StopAfterCurrent;

            timer = new System.Windows.Forms.Timer();
            timer.Interval = 250;
            timer.Tick += delegate(object s, EventArgs e) { OnTick(); };
            timer.Start();

            // 搜索输入防抖：连续输入时只过滤一次，几万首也不会卡
            searchTimer = new System.Windows.Forms.Timer();
            searchTimer.Interval = 180;
            searchTimer.Tick += delegate(object s, EventArgs e) { searchTimer.Stop(); ApplyFilter(); };

            miniTick = new System.Windows.Forms.Timer();
            miniTick.Interval = 1000;
            miniTick.Tick += delegate(object s, EventArgs e) { CheckIdle(); };
            miniTick.Start();

            cache = TagCache.Load(cachePath);

            RestoreWindow();
            RestoreState();

            DragEnter += OnDragEnter;
            DragDrop += OnDragDrop;
            FormClosing += OnFormClosing;
            HookActivity(this);
            Resize += delegate(object s, EventArgs e) { LayoutAll(); };
            Shown += delegate(object s, EventArgs e)
            {
                LayoutAll();
                try
                {
                    int w = settings.WindowW >= 600 ? settings.WindowW : 1080;
                    int h = settings.WindowH >= 400 ? settings.WindowH : 680;
                    Size nsz = new Size(S(w), S(h));
                    if (Math.Abs(nsz.Width - Width) > 4 || Math.Abs(nsz.Height - Height) > 4)
                    {
                        Size = nsz;
                        LayoutAll();
                    }
                }
                catch { }
                if (settings.LyricsEnabled)
                {
                    EnsureLyrics();
                    lyricsForm.SetTrack(playlist.CurrentTrack);
                    SyncLyricsVisibility();
                }
                UpdateLyricsButton();
                BuildMini();
                try { SendMessage(txtSearch.Handle, EM_SETCUEBANNER, (IntPtr)1, "搜索歌曲 / 艺术家 / 专辑"); } catch { }
                if (settings.CheckUpdateOnStart || UpdateKit.UpdateCheck.ForceNow) UpdateKit.UpdatePrompt.ScheduleAutoCheck(this);

            };
        }

        int Sf = 96;
        int S(int v) { return (int)Math.Round(v * (Sf / 96.0)); }

        static string AppDir()
        {
            try
            {
                string d = Path.GetDirectoryName(Application.ExecutablePath);
                if (!string.IsNullOrEmpty(d)) return d;
            }
            catch { }
            return AppDomain.CurrentDomain.BaseDirectory;
        }

        // ================= 界面构建 =================
        void ApplyTheme()
        {
            BackColor = T.Window;
            ForeColor = T.Text;
            Font = T.BaseFont;
        }

        void BuildUI()
        {
            tips = new ToolTip();
            tips.AutoPopDelay = 6000;
            tips.InitialDelay = 300;

            // ================= 顶栏：品牌 + 搜索 + 全局操作 =================
            headerBar = new Panel();
            headerBar.Dock = DockStyle.Top;
            headerBar.Height = S(62);
            headerBar.BackColor = T.Panel;
            headerBar.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(T.Border)) e.Graphics.DrawLine(p, 0, headerBar.Height - 1, headerBar.Width, headerBar.Height - 1);
            };

            brandBadge = new BrandBadge(T);

            lblAppName = new Label();
            lblAppName.Text = "轻音播放器";
            lblAppName.Font = T.BigFont;
            lblAppName.ForeColor = T.Text;
            lblAppName.BackColor = T.Panel;
            lblAppName.TextAlign = ContentAlignment.MiddleLeft;

            lblAppSub = new Label();
            lblAppSub.Text = "本地音乐";
            lblAppSub.Font = T.SmallFont;
            lblAppSub.ForeColor = T.SubText;
            lblAppSub.BackColor = T.Panel;
            lblAppSub.TextAlign = ContentAlignment.MiddleLeft;

            searchPanel = new Panel();
            searchPanel.Paint += delegate(object s, PaintEventArgs e) { PaintSearchBox(e.Graphics); };
            lblSearchIcon = new Label();
            lblSearchIcon.Text = Glyphs.Search;
            lblSearchIcon.Font = T.IconFontSized(10f);
            lblSearchIcon.ForeColor = T.SubText;
            lblSearchIcon.TextAlign = ContentAlignment.MiddleCenter;
            lblSearchIcon.Cursor = Cursors.IBeam;
            lblSearchIcon.Click += delegate(object s, EventArgs e) { txtSearch.Focus(); };
            txtSearch = new TextBox();
            txtSearch.BorderStyle = BorderStyle.None;
            txtSearch.AccessibleName = "搜索歌曲、艺术家或专辑";
            txtSearch.ForeColor = T.Text;
            txtSearch.Font = T.BaseFont;
            txtSearch.TextChanged += delegate(object s, EventArgs e)
            {
                if (searchTimer != null) { searchTimer.Stop(); searchTimer.Start(); }
                bool has = txtSearch.Text.Length > 0;
                if (btnSearchClear != null && btnSearchClear.Visible != has) LayoutHeader();
            };
            txtSearch.GotFocus += delegate(object s, EventArgs e) { searchFocused = true; searchPanel.Invalidate(); };
            txtSearch.LostFocus += delegate(object s, EventArgs e) { searchFocused = false; searchPanel.Invalidate(); };
            txtSearch.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape) { ClearSearch(); e.SuppressKeyPress = true; }
                if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Enter)
                {
                    SelectFirstSearchResult(e.KeyCode == Keys.Enter);
                    e.SuppressKeyPress = true;
                }
            };
            btnSearchClear = new FlatButton(T);
            btnSearchClear.Glyph = Glyphs.Clear;
            btnSearchClear.AccessibleName = "清空搜索";
            btnSearchClear.Ghost = true;
            btnSearchClear.Radius = 6;
            btnSearchClear.Visible = false;
            btnSearchClear.Click += delegate(object s, EventArgs e) { ClearSearch(); };
            tips.SetToolTip(btnSearchClear, "清空搜索");

            searchPanel.Controls.Add(lblSearchIcon);
            searchPanel.Controls.Add(txtSearch);
            searchPanel.Controls.Add(btnSearchClear);

            btnLyrics = new FlatButton(T);
            btnLyrics.Text = "歌词";
            btnLyrics.Font = T.SmallFont;
            btnLyrics.Ghost = true;
            btnLyrics.Radius = 8;
            btnLyrics.Click += delegate(object s, EventArgs e) { ToggleLyrics(); };
            tips.SetToolTip(btnLyrics, "桌面歌词 (Ctrl+L)");

            btnMiniToggle = MakeIconButton(Glyphs.Up, 32, "收起为迷你窗（Ctrl+D）");
            btnMiniToggle.Click += delegate(object s, EventArgs e) { EnterMiniMode(false); };
            btnSettings = MakeIconButton(Glyphs.Settings, 32, "设置");
            btnSettings.Click += delegate(object s, EventArgs e) { OpenSettings(); };

            headerBar.Controls.Add(brandBadge);
            headerBar.Controls.Add(lblAppName);
            headerBar.Controls.Add(lblAppSub);
            headerBar.Controls.Add(searchPanel);
            headerBar.Controls.Add(btnLyrics);
            headerBar.Controls.Add(btnMiniToggle);
            headerBar.Controls.Add(btnSettings);

            // ================= 左侧导航 / 操作栏 =================
            sidebar = new Panel();
            sidebar.Dock = DockStyle.Left;
            sidebar.Width = S(232);
            sidebar.BackColor = T.Sidebar;
            sidebar.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(T.Border))
                    e.Graphics.DrawLine(p, sidebar.Width - 1, 0, sidebar.Width - 1, sidebar.Height);
            };

            lblNavTitle = MakeSidebarCaption("曲库");
            btnLibraryNav = new FlatButton(T);
            btnLibraryNav.Glyph = Glyphs.Library;
            btnLibraryNav.Text = "全部歌曲";
            btnLibraryNav.Font = T.BoldFont;
            btnLibraryNav.LeftAlign = true;
            btnLibraryNav.Ghost = true;
            btnLibraryNav.Selected = true;
            btnLibraryNav.Radius = 8;
            btnLibraryNav.Click += delegate(object s, EventArgs e) { SelectPlaylist(""); };
            tips.SetToolTip(btnLibraryNav, "显示全部歌曲（清除歌单筛选与搜索）");

            lblPlaylistTitle = MakeSidebarCaption("歌单");
            btnNewPlaylist = new FlatButton(T);
            btnNewPlaylist.Glyph = Glyphs.Add;
            btnNewPlaylist.AccessibleName = "新建歌单";
            btnNewPlaylist.ShowText = false;
            btnNewPlaylist.Ghost = true;
            btnNewPlaylist.Radius = 6;
            btnNewPlaylist.Click += delegate(object s, EventArgs e) { NewPlaylist(); };
            tips.SetToolTip(btnNewPlaylist, "新建歌单");

            playlistPanel = new Panel();
            playlistPanel.BackColor = T.Sidebar;
            playlistPanel.AutoScroll = true;

            btnAddFolder = MakeIconButton(Glyphs.Folder, 32, "添加音乐文件夹 (Ctrl+O)");
            btnAddFolder.IsAccent = true;
            btnAddFiles = MakeIconButton(Glyphs.Add, 32, "添加音乐文件");
            btnAddFolder.Click += delegate(object s, EventArgs e) { AddFolders(); };
            btnAddFiles.Click += delegate(object s, EventArgs e) { AddFiles(); };


            lblStatTitle = MakeSidebarCaption("曲库统计");
            string[] captions = new string[] { "歌曲", "总时长", "占用空间" };
            for (int i = 0; i < 3; i++)
            {
                statNames[i] = MakeSidebarCaption(captions[i]);
                statValues[i] = MakeSidebarCaption("--");
                statValues[i].ForeColor = T.Text;
                statValues[i].TextAlign = ContentAlignment.MiddleRight;
                sidebar.Controls.Add(statNames[i]);
                sidebar.Controls.Add(statValues[i]);
            }

            sidebar.Controls.Add(lblNavTitle);
            sidebar.Controls.Add(btnLibraryNav);
            sidebar.Controls.Add(lblPlaylistTitle);
            sidebar.Controls.Add(btnNewPlaylist);
            sidebar.Controls.Add(playlistPanel);
            sidebar.Controls.Add(lblStatTitle);

            // ================= 主内容区：列表标题 + 歌曲列表 =================
            contentPanel = new Panel();
            contentPanel.Dock = DockStyle.Fill;
            contentPanel.BackColor = T.Window;

            listHeader = new Panel();
            listHeader.Dock = DockStyle.Top;
            listHeader.Height = S(84);
            listHeader.BackColor = T.Window;
            listHeader.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(T.Border)) e.Graphics.DrawLine(p, 0, listHeader.Height - 1, listHeader.Width, listHeader.Height - 1);
            };

            lblListTitle = new Label();
            lblListTitle.Text = "全部歌曲";
            lblListTitle.Font = T.HeadingFont;
            lblListTitle.AutoEllipsis = true;
            lblListTitle.ForeColor = T.Text;
            lblListTitle.BackColor = T.Window;
            lblListTitle.TextAlign = ContentAlignment.MiddleLeft;

            lblListMeta = new Label();
            lblListMeta.Text = "还没有歌曲";
            lblListMeta.Font = T.SmallFont;
            lblListMeta.ForeColor = T.SubText;
            lblListMeta.BackColor = T.Window;
            lblListMeta.TextAlign = ContentAlignment.MiddleLeft;
            lblListMeta.AutoEllipsis = true;

            listActions = new Panel();
            listActions.BackColor = T.Window;
            BuildLibraryActions();

            listHeader.Controls.Add(lblListTitle);
            listHeader.Controls.Add(lblListMeta);
            listHeader.Controls.Add(listActions);

            list = new TrackListView(T);
            list.Dock = DockStyle.Fill;
            list.Provider = delegate(int i) { return (i >= 0 && i < view.Count) ? view[i] : null; };
            list.RetrieveVirtualItem += delegate(object s, RetrieveVirtualItemEventArgs e)
            {
                // 虚拟模式下必须为每一列提供子项，否则 ListView 会抛出异常
                Track track = e.ItemIndex >= 0 && e.ItemIndex < view.Count ? view[e.ItemIndex] : null;
                string[] cells = new string[Library.Columns.Length];
                if (track != null)
                {
                    cells[0] = (e.ItemIndex + 1) + " · " + track.DisplayTitle + " · " + track.DisplayArtist +
                        (track.DisplayAlbum.Length == 0 ? "" : " · " + track.DisplayAlbum) +
                        " · " + Library.FormatDuration(track.Duration) + (track.IsOffline ? " · 文件暂不可用" : "");
                    cells[1] = track.DisplayTitle;
                    cells[2] = track.DisplayArtist;
                    cells[3] = track.DisplayAlbum;
                    cells[4] = Library.FormatDuration(track.Duration);
                    cells[5] = track.Ext.TrimStart('.').ToUpperInvariant();
                    cells[6] = Library.FormatBitrate(track.Bitrate);
                    cells[7] = Library.FormatSize(track.Size);
                    cells[8] = track.Path;
                }
                e.Item = new ListViewItem(cells);
            };
            list.AccessibleName = "歌曲列表";
            list.MouseDoubleClick += delegate(object s, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                ListViewItem row = list.GetItemAt(e.X, e.Y);
                if (row != null) PlayAt(row.Index);
            };
            list.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { PlaySelected(); e.Handled = true; }
            };
            list.ColumnClick += delegate(object s, ColumnClickEventArgs e) { SortBy(e.Column); };
            list.SelectedIndexChanged += delegate(object s, EventArgs e) { UpdateStatus(); };
            BuildColumns();
            BuildListMenu();

            BuildEmptyState();
            contentPanel.Controls.Add(emptyPanel);
            contentPanel.Controls.Add(list);
            contentPanel.Controls.Add(listHeader);

            // ================= 底部正在播放栏 =================
            nowBar = new Panel();
            nowBar.Dock = DockStyle.Bottom;
            nowBar.Height = S(104);
            nowBar.BackColor = T.Panel;
            nowBar.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(T.Border)) e.Graphics.DrawLine(p, 0, 0, nowBar.Width, 0);
            };

            cover = new CoverView(T);
            cover.Size = new Size(S(64), S(64));
            cover.Radius = S(8);

            lblTitle = new Label();
            lblTitle.AutoEllipsis = true;
            lblTitle.Font = T.BigFont;
            lblTitle.ForeColor = T.Text;
            lblTitle.BackColor = T.Panel;
            lblTitle.Text = "未在播放";

            lblInfo = new Label();
            lblInfo.AutoEllipsis = true;
            lblInfo.Font = T.SmallFont;
            lblInfo.ForeColor = T.SubText;
            lblInfo.BackColor = T.Panel;
            lblInfo.Text = "双击歌曲开始播放";

            lblPos = new Label();
            lblPos.Font = T.SmallFont;
            lblPos.ForeColor = T.SubText;
            lblPos.BackColor = T.Panel;
            lblPos.TextAlign = ContentAlignment.MiddleRight;
            lblPos.Text = "00:00";

            lblDur = new Label();
            lblDur.Font = T.SmallFont;
            lblDur.ForeColor = T.SubText;
            lblDur.BackColor = T.Panel;
            lblDur.TextAlign = ContentAlignment.MiddleLeft;
            lblDur.Text = "00:00";

            seekBar = new SliderBar(T);
            seekBar.Min = 0;
            seekBar.Max = 1000;
            seekBar.AccessibleName = "播放进度";
            seekBar.KnobOnHover = true;
            seekBar.UserChanged += delegate
            {
                if (!seekBar.Dragging) SeekTo(seekBar.Value / 1000.0);
            };

            btnPrev = MakeIconButton(Glyphs.Prev, 34, "上一首 (Ctrl+Left)");
            btnPlay = MakeIconButton(Glyphs.Play, 46, "播放/暂停 (空格)");
            btnStop = MakeIconButton(Glyphs.Stop, 30, "停止 (Ctrl+S)");
            btnNext = MakeIconButton(Glyphs.Next, 34, "下一首 (Ctrl+Right)");
            btnMode = MakeIconButton(T.ModeGlyph(settings.PlayMode), 32, "播放模式 (Ctrl+M)");
            btnMute = MakeIconButton(Glyphs.Volume, 32, "静音");

            btnPrev.Click += delegate(object s, EventArgs e) { PrevTrack(); };
            btnPlay.Click += delegate(object s, EventArgs e) { TogglePlay(); };
            btnStop.Click += delegate(object s, EventArgs e) { StopPlay(); };
            btnNext.Click += delegate(object s, EventArgs e) { NextTrack(false); };
            btnMode.Click += delegate(object s, EventArgs e) { CycleMode(); };
            btnMute.Click += delegate(object s, EventArgs e) { ToggleMute(); };

            volBar = new SliderBar(T);
            volBar.Min = 0; volBar.Max = 100; volBar.ShowKnob = true;
            volBar.KnobOnHover = true;
            volBar.WheelEnabled = true;
            volBar.Value = settings.Volume;
            volBar.AccessibleName = "音量";
            volBar.UserChanged += delegate { SetVolume(volBar.Value); };

            lblVolume = new Label();
            lblVolume.Font = T.SmallFont;
            lblVolume.ForeColor = T.SubText;
            lblVolume.BackColor = T.Panel;
            lblVolume.TextAlign = ContentAlignment.MiddleLeft;
            lblVolume.Text = settings.Volume + "%";

            nowBar.Controls.Add(cover);
            nowBar.Controls.Add(lblTitle);
            nowBar.Controls.Add(lblInfo);
            nowBar.Controls.Add(lblPos);
            nowBar.Controls.Add(lblDur);
            nowBar.Controls.Add(seekBar);
            nowBar.Controls.Add(btnPrev);
            nowBar.Controls.Add(btnPlay);
            nowBar.Controls.Add(btnStop);
            nowBar.Controls.Add(btnNext);
            nowBar.Controls.Add(btnMode);
            nowBar.Controls.Add(btnMute);
            nowBar.Controls.Add(volBar);
            nowBar.Controls.Add(lblVolume);

            // ================= 底部状态栏 =================
            statusBar = new Panel();
            statusBar.Dock = DockStyle.Bottom;
            statusBar.Height = S(24);
            statusBar.BackColor = T.Window;

            lblStatusLeft = MakeStatusLabel();
            lblStatusMid = MakeStatusLabel();
            lblStatusMid.TextAlign = ContentAlignment.MiddleCenter;
            lblStatusRight = MakeStatusLabel();
            lblStatusRight.TextAlign = ContentAlignment.MiddleRight;
            statusBar.Controls.Add(lblStatusLeft);
            statusBar.Controls.Add(lblStatusMid);
            statusBar.Controls.Add(lblStatusRight);
            SetStatus(DefaultStatus, TimeSpan.Zero);

            // 添加顺序决定停靠顺序：顶栏/状态栏占满整宽，侧栏只占中间区域
            Controls.Add(contentPanel);
            Controls.Add(sidebar);
            Controls.Add(nowBar);
            Controls.Add(statusBar);
            Controls.Add(headerBar);

            BuildTray();
            LayoutAll();
            RebuildPlaylistNav();
            UpdateEmptyState();
        }

        void PaintSearchBox(Graphics g)
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (SolidBrush pb = new SolidBrush(T.Panel)) g.FillRectangle(pb, searchPanel.ClientRectangle);
            Color fill = searchFocused ? T.InputBackActive : T.InputBack;
            Rectangle r = new Rectangle(0, 0, searchPanel.Width - 1, searchPanel.Height - 1);
            using (SolidBrush b = new SolidBrush(fill)) Draw.FillRounded(g, b, r, S(9));
            using (Pen p = new Pen(searchFocused ? T.Accent : T.Border))
            using (GraphicsPath path = Draw.RoundedPath(r, S(9)))
                g.DrawPath(p, path);
            // 输入框与搜索框底色保持一致，避免出现方块边
            if (txtSearch != null && txtSearch.BackColor != fill) txtSearch.BackColor = fill;
            if (lblSearchIcon != null && lblSearchIcon.BackColor != fill) lblSearchIcon.BackColor = fill;
        }

        Label MakeStatusLabel()
        {
            Label l = new Label();
            l.Font = T.SmallFont;
            l.ForeColor = T.SubText;
            l.BackColor = T.Window;
            l.TextAlign = ContentAlignment.MiddleLeft;
            l.AutoEllipsis = true;
            return l;
        }

        Label MakeSidebarCaption(string text)
        {
            Label l = new Label();
            l.Text = text;
            l.Font = T.SmallFont;
            l.ForeColor = T.SubText;
            l.BackColor = Color.Transparent;
            l.TextAlign = ContentAlignment.MiddleLeft;
            return l;
        }

        FlatButton MakeSidebarButton(string glyph, string text)
        {
            FlatButton b = new FlatButton(T);
            b.Glyph = glyph;
            b.Text = text;
            b.Font = T.BaseFont;
            b.LeftAlign = true;
            b.Ghost = true;
            b.Radius = 8;
            b.Height = S(34);
            return b;
        }

        FlatButton MakeIconButton(string glyph, int size, string tip)
        {
            FlatButton b = new FlatButton(T);
            b.Glyph = glyph;
            b.ShowText = false;
            b.AccessibleName = tip;
            b.Width = S(size);
            b.Height = S(size);
            b.Ghost = true;
            b.Radius = 8;
            b.IsAccent = false;
            if (glyph == Glyphs.Play || glyph == Glyphs.Pause) b.IsAccent = true;
            tips.SetToolTip(b, tip);
            return b;
        }

        void BuildColumns()
        {
            list.Columns.Clear();
            list.Columns.Add(Library.Columns[0], S(44), HorizontalAlignment.Left);
            list.Columns.Add(Library.Columns[1], S(260), HorizontalAlignment.Left);
            list.Columns.Add(Library.Columns[2], S(150), HorizontalAlignment.Left);
            list.Columns.Add(Library.Columns[3], S(150), HorizontalAlignment.Left);
            list.Columns.Add(Library.Columns[4], S(70), HorizontalAlignment.Right);
            list.Columns.Add(Library.Columns[5], S(58), HorizontalAlignment.Left);
            list.Columns.Add(Library.Columns[6], S(78), HorizontalAlignment.Right);
            list.Columns.Add(Library.Columns[7], S(78), HorizontalAlignment.Right);
            list.Columns.Add(Library.Columns[8], S(300), HorizontalAlignment.Left);
            list.SortColumnIndex = sortColumn <= 0 ? -1 : sortColumn;
            list.SortAscending = sortAsc;
        }

        void BuildListMenu()
        {
            listMenu = new ContextMenuStrip();
            listMenu.BackColor = T.Panel;
            listMenu.ForeColor = T.Text;
            listMenu.Font = T.BaseFont;
            listMenu.Items.Add("播放", null, delegate(object s, EventArgs e) { PlaySelected(); });
            listMenu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem addTo = new ToolStripMenuItem("添加到歌单");
            addTo.DropDownOpening += delegate(object s, EventArgs e) { BuildAddToPlaylistMenu(addTo); };
            listMenu.Items.Add(addTo);
            // v2.1.0：当前正查看某个歌单时，直接在列表右键菜单里从磁盘挑文件加入该歌单。
            // 与侧边栏菜单一致走延迟投递（PostMenuAction），不同步执行，避免菜单自身消息处理期间改动列表。
            ToolStripMenuItem addFromFiles = new ToolStripMenuItem("从文件添加到本歌单…", null,
                delegate(object s, EventArgs e)
                {
                    string target = activePlaylistName;
                    PostMenuAction(delegate { AddFilesToPlaylist(target); });
                });
            addFromFiles.Visible = false;
            listMenu.Items.Add(addFromFiles);
            ToolStripMenuItem removeFromPl = new ToolStripMenuItem("从当前歌单移除", null, delegate(object s, EventArgs e) { RemoveSelectedFromPlaylist(); });
            listMenu.Items.Add(removeFromPl);
            ToolStripMenuItem removeLib = new ToolStripMenuItem("从曲库移除", null, delegate(object s, EventArgs e) { RemoveFromLibrary(); });
            listMenu.Items.Add(removeLib);
            listMenu.Items.Add("在资源管理器中显示", null, delegate(object s, EventArgs e) { RevealSelected(); });
            listMenu.Items.Add("显示歌词文件所在目录", null, delegate(object s, EventArgs e) { RevealLyrics(); });
            listMenu.Items.Add("复制文件路径", null, delegate(object s, EventArgs e) { CopyPaths(); });
            listMenu.Items.Add(new ToolStripSeparator());
            listMenu.Items.Add("歌曲属性", null, delegate(object s, EventArgs e) { ShowProperties(); });
            listMenu.Items.Add(new ToolStripSeparator());
            listMenu.Items.Add("随机打乱列表", null, delegate(object s, EventArgs e) { ShuffleList(); });
            listMenu.Items.Add("重新读取文件夹并与曲库同步 (Ctrl+R)", null, delegate(object s, EventArgs e) { RescanFolders(); });
            // 两个导入入口并存：写入曲库 / 新建具名歌单（歌单自带曲目信息，不写入曲库）
            listMenu.Items.Add("导入播放列表到曲库 (m3u)…", null, delegate(object s, EventArgs e) { ImportPlaylist(); });
            listMenu.Items.Add("导入为歌单 (m3u)…", null, delegate(object s, EventArgs e) { ImportPlaylistAsNewPlaylist(); });
            listMenu.Items.Add("从文件夹导入为歌单…", null, delegate(object s, EventArgs e) { ImportFolderAsNewPlaylist(); });
            listMenu.Items.Add("导出播放列表 (m3u)", null, delegate(object s, EventArgs e) { ExportPlaylist(); });
            listMenu.Opening += delegate(object s, System.ComponentModel.CancelEventArgs e)
            {
                bool inPlaylist = (activePaths != null);
                removeFromPl.Visible = inPlaylist;
                addFromFiles.Visible = inPlaylist;
                addFromFiles.Text = inPlaylist ? "从文件添加到「" + activePlaylistName + "」…" : "从文件添加到本歌单…";
                removeLib.Text = inPlaylist ? "从曲库彻底移除…" : "从曲库移除";
            };
            list.ContextMenuStrip = listMenu;
        }

        void BuildTray()
        {
            tray = new NotifyIcon();
            tray.Icon = MakeIcon();
            tray.Text = "轻音播放器";
            tray.Visible = true;
            trayMenu = new ContextMenuStrip();
            trayMenu.BackColor = T.Panel;
            trayMenu.ForeColor = T.Text;
            trayMenu.Items.Add("显示主界面", null, delegate(object s, EventArgs e) { ShowFromTray(); });
            trayMenu.Items.Add("播放 / 暂停", null, delegate(object s, EventArgs e) { TogglePlay(); });
            trayMenu.Items.Add("上一首", null, delegate(object s, EventArgs e) { PrevTrack(); });
            trayMenu.Items.Add("下一首", null, delegate(object s, EventArgs e) { NextTrack(false); });
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add("桌面歌词 开/关", null, delegate(object s, EventArgs e) { ToggleLyrics(); });
            trayMenu.Items.Add("迷你模式 开/关", null, delegate(object s, EventArgs e) { ToggleMiniMode(); });
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add("检查更新…", null, delegate(object s, EventArgs e) { UpdateKit.UpdatePrompt.CheckNow(this); });
            trayMenu.Items.Add("退出", null, delegate(object s, EventArgs e) { QuitApp(); });
            tray.ContextMenuStrip = trayMenu;
            tray.DoubleClick += delegate(object s, EventArgs e) { ShowFromTray(); };
            Icon = tray.Icon;
        }

        Icon MakeIcon()
        {
            Bitmap bmp = new Bitmap(32, 32);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (SolidBrush b = new SolidBrush(Color.FromArgb(79, 140, 255)))
                    FlatButton.FillRounded(g, b, new Rectangle(1, 1, 30, 30), 8);
                using (Font f = T.IconFontSized(16f))
                using (SolidBrush b = new SolidBrush(Color.White))
                using (StringFormat sf = new StringFormat())
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    g.DrawString(Glyphs.Music, f, b, new RectangleF(0, 0, 32, 32), sf);
                }
            }
            IntPtr h = bmp.GetHicon();
            try { Icon ic = (Icon)Icon.FromHandle(h).Clone(); return ic; }
            finally { DestroyIcon(h); bmp.Dispose(); }
        }

        // ================= 布局 =================
        void LayoutAll()
        {
            if (headerBar == null) return;
            if (miniMode)
            {
                if (mini != null && !mini.IsDisposed)
                {
                    mini.Dock = DockStyle.Fill;
                    mini.SetDpi(Sf);
                    mini.RefreshFromHost();
                }
                return;
            }

            Sf = DetectDpi();

            // 窄窗口时侧栏收成图标栏，把宽度让给歌曲列表
            bool wantCompact = ClientSize.Width < S(840);
            int sideW = wantCompact ? S(56) : S(ClientSize.Width < S(980) ? 176 : 208);
            if (compactSidebar != wantCompact) compactSidebar = wantCompact;
            if (sidebar.Width != sideW) sidebar.Width = sideW;

            ApplyMetrics();
            LayoutHeader();
            LayoutSidebar();
            LayoutContent();
            LayoutNowBar();
            LayoutStatusBar();
            FitColumns();
        }

        // DPI 确定后统一重算固定尺寸（构造时按 96 DPI 算的会偏小，导致文字被裁）
        void ApplyMetrics()
        {
            if (miniMode) return;
            Size minSize = new Size(S(860), S(540));
            if (MinimumSize != minSize) MinimumSize = minSize;
            SetHeight(headerBar, 62);
            SetHeight(nowBar, 104);
            SetHeight(statusBar, 24);
            SetHeight(listHeader, 84);
            list.SetRowHeight(S(52));
        }

        void SetHeight(Control c, int h)
        {
            if (c == null) return;
            int nh = S(h);
            if (c.Height != nh) c.Height = nh;
        }

        void SizeSize(Control c, int w, int h)
        {
            if (c == null) return;
            int nw = S(w), nh = S(h);
            if (c.Width != nw || c.Height != nh) c.Size = new Size(nw, nh);
        }

        void LayoutHeader()
        {
            int h = headerBar.Height;
            int pad = S(14);

            int mark = S(34);
            if (brandBadge.Width != mark) brandBadge.Size = new Size(mark, mark);
            brandBadge.Location = new Point(pad, (h - mark) / 2);

            int tx = brandBadge.Right + S(10);
            if (lblAppName.Left != tx) lblAppName.Location = new Point(tx, S(10));
            lblAppName.Size = new Size(S(150), S(24));
            lblAppSub.Location = new Point(tx + S(1), S(36));
            lblAppSub.Size = new Size(S(160), S(14));
            lblAppSub.Visible = h >= S(50);

            SizeSize(btnLyrics, 60, 38);
            SizeSize(btnMiniToggle, 38, 38);
            SizeSize(btnSettings, 38, 38);

            int right = headerBar.Width - pad;
            btnSettings.Location = new Point(right - btnSettings.Width, (h - btnSettings.Height) / 2);
            right = btnSettings.Left - S(6);
            btnMiniToggle.Location = new Point(right - btnMiniToggle.Width, (h - btnMiniToggle.Height) / 2);
            right = btnMiniToggle.Left - S(6);
            btnLyrics.Location = new Point(right - btnLyrics.Width, (h - btnLyrics.Height) / 2);
            right = btnLyrics.Left - S(14);

            int sx = lblAppSub.Right + S(24);
            int availW = right - sx;
            bool showSearch = availW >= S(180);
            if (searchPanel.Visible != showSearch) searchPanel.Visible = showSearch;
            if (!showSearch && btnSearchClear != null) btnSearchClear.Visible = false;
            if (showSearch)
            {
                int w = Math.Min(S(380), availW);
                searchPanel.Size = new Size(w, S(38));
                searchPanel.Location = new Point(right - w, (h - S(38)) / 2);
                lblSearchIcon.Location = new Point(S(10), (S(38) - S(18)) / 2);
                lblSearchIcon.Size = new Size(S(18), S(18));
                bool hasText = txtSearch.Text.Length > 0;
                btnSearchClear.Visible = hasText;
                btnSearchClear.Size = new Size(S(30), S(30));
                btnSearchClear.Location = new Point(w - S(34), S(4));
                txtSearch.Width = Math.Max(S(50), w - S(44) - (hasText ? S(24) : 0));
                txtSearch.Left = S(32);
                txtSearch.Top = Math.Max(0, (searchPanel.Height - txtSearch.Height) / 2);
            }
        }

        void LayoutSidebar()
        {
            if (sidebar == null) return;
            int w = sidebar.Width;
            int pad = S(12);
            int contentW = w - pad * 2;
            int capH = S(18);
            int y = S(12);

            lblNavTitle.Visible = !compactSidebar;
            if (!compactSidebar)
            {
                lblNavTitle.Location = new Point(pad + S(4), y);
                lblNavTitle.Size = new Size(contentW, capH);
                y += capH + S(4);
            }

            btnLibraryNav.ShowText = !compactSidebar;
            btnLibraryNav.LeftAlign = true;
            btnLibraryNav.Size = new Size(compactSidebar ? S(40) : contentW, S(38));
            btnLibraryNav.Location = new Point(compactSidebar ? (w - S(40)) / 2 : pad, y);
            y += S(38) + S(8);

            lblPlaylistTitle.Visible = !compactSidebar;
            btnNewPlaylist.Visible = true;
            if (!compactSidebar)
            {
                int plusSize = S(24);
                lblPlaylistTitle.Location = new Point(pad + S(4), y);
                lblPlaylistTitle.Size = new Size(Math.Max(S(40), contentW - plusSize - S(6)), capH);
                btnNewPlaylist.Size = new Size(plusSize, plusSize);
                btnNewPlaylist.Location = new Point(w - pad - plusSize, y + (capH - plusSize) / 2);
                y += Math.Max(capH, plusSize) + S(4);
            }

            if (compactSidebar)
            {
                btnNewPlaylist.SetBounds((w - S(40)) / 2, y, S(40), S(34));
                y += S(38);
            }

            int statsH = capH + S(6) + 3 * S(20);
            int statsTop = sidebar.Height - S(12) - statsH;
            bool showStats = !compactSidebar && statsTop > y + S(60);
            lblStatTitle.Visible = showStats;
            for (int i = 0; i < 3; i++)
            {
                statNames[i].Visible = showStats;
                statValues[i].Visible = showStats;
            }
            if (showStats)
            {
                lblStatTitle.Location = new Point(pad + S(4), statsTop);
                lblStatTitle.Size = new Size(contentW, capH);
                for (int i = 0; i < 3; i++)
                {
                    int ry = statsTop + capH + S(6) + i * S(20);
                    statNames[i].Location = new Point(pad + S(4), ry);
                    statNames[i].Size = new Size(contentW / 2, S(20));
                    statValues[i].Location = new Point(pad + contentW / 2, ry);
                    statValues[i].Size = new Size(contentW / 2 - S(4), S(20));
                }
            }

            int panelTop = compactSidebar ? y - S(4) : y + S(2);
            int panelBottom = showStats ? statsTop - S(8) : sidebar.Height - S(8);
            playlistPanel.Location = new Point(compactSidebar ? 0 : pad - S(2), panelTop);
            playlistPanel.Size = new Size(Math.Max(S(30), compactSidebar ? w : contentW + S(4)), Math.Max(S(36), panelBottom - panelTop));
            LayoutPlaylistNav();
        }

        void LayoutStatusBar()
        {
            int w = statusBar.Width;
            int pad = S(12);
            // 中段（引擎 / 模式）留得更宽，避免文字被截断
            int leftW = (int)(w * 0.34);
            int midW = (int)(w * 0.38);
            lblStatusLeft.Location = new Point(pad, 0);
            lblStatusLeft.Size = new Size(Math.Max(S(80), leftW - pad), statusBar.Height);
            lblStatusMid.Location = new Point(leftW, 0);
            lblStatusMid.Size = new Size(Math.Max(S(80), midW), statusBar.Height);
            lblStatusRight.Location = new Point(leftW + midW, 0);
            lblStatusRight.Size = new Size(Math.Max(S(60), w - leftW - midW - pad), statusBar.Height);
        }

        // 列表列宽按窗口宽度自适应，保证最后一列不会被挤出去
        int DetectDpi()
        {
            try
            {
                int d = DeviceDpi;
                if (d >= 72 && d <= 480) { dpiCache = d; return d; }
            }
            catch { }
            if (dpiCache >= 72) return dpiCache;
            try
            {
                if (IsHandleCreated)
                {
                    using (Graphics g = CreateGraphics())
                    {
                        int d = (int)Math.Round(g.DpiX);
                        if (d >= 72 && d <= 480) { dpiCache = d; return d; }
                    }
                }
            }
            catch { }
            return 96;
        }

        void ApplySettingsToUI()
        {
            volBar.Value = settings.Volume;
            lblVolume.Text = settings.Volume + "%";
            UpdateModeButton();
            UpdateVolumeUI();
            ApplyFilter();
        }

        void RestoreWindow()
        {
            try
            {
                int w = settings.WindowW, h = settings.WindowH;
                if (w < 600) w = 1080;
                if (h < 400) h = 680;
                Size = new Size(S(w), S(h));
                if (settings.WindowX >= 0 && settings.WindowY >= 0)
                {
                    Point p = new Point(settings.WindowX, settings.WindowY);
                    bool onScreen = false;
                    foreach (Screen sc in Screen.AllScreens)
                        if (sc.WorkingArea.Contains(new Rectangle(p, new Size(60, 60)))) onScreen = true;
                    if (onScreen) Location = p;
                }
                LayoutAll();
            }
            catch { }
        }

        // ================= 扫描 =================
        static bool ContainsQ(string src, string q)
        {
            return src != null && src.Length >= q.Length && src.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // 不产生临时字符串的匹配（几万首时搜索也不卡）
        bool Matches(Track t, string q)
        {
            return ContainsQ(t.DisplayTitle, q)
                || ContainsQ(t.Artist, q)
                || ContainsQ(t.Album, q)
                || ContainsQ(t.AlbumArtist, q)
                || ContainsQ(t.Path, q);
        }

        // 视图 = 歌单自带曲目（v2.0.1 起不再与曲库求交集）或曲库，再按搜索关键词过滤
        void ApplyFilter()
        {
            try
            {
                string q = txtSearch.Text.Trim();
                // 换歌单 / 改筛选即取消上一次的后台补标签任务（token 自增）
                tagFillToken++;
                PlaylistDef act = settings.FindPlaylist(activePlaylistName);
                List<Track> nv;
                if (act != null)
                {
                    // 歌单分支：曲目来自歌单自身（命中曲库时复用同一个 Track 对象）
                    List<Track> source = PlaylistViewTracks(act);
                    nv = new List<Track>(q.Length == 0 ? source.Count : Math.Min(source.Count, 4096));
                    for (int i = 0; i < source.Count; i++)
                    {
                        Track t = source[i];
                        if (q.Length > 0 && !Matches(t, q)) continue;
                        nv.Add(t);
                    }
                }
                else
                {
                    HashSet<string> set = activePaths;
                    nv = new List<Track>(set == null && q.Length == 0 ? allTracks.Count : Math.Min(allTracks.Count, 4096));
                    for (int i = 0; i < allTracks.Count; i++)
                    {
                        Track t = allTracks[i];
                        if (set != null && !set.Contains(t.Path)) continue;
                        if (q.Length > 0 && !Matches(t, q)) continue;
                        nv.Add(t);
                    }
                }
                list.SelectedIndices.Clear();
                view = nv;
                if (sortColumn > 0) view.Sort(Library.Comparer(sortColumn, sortAsc));
                playlist.Tracks = view;
                statsDirty = true;
                SyncPlaylist();
                playlist.ResetHistory();
                SetVirtualSize(view.Count);
                list.Invalidate();
                UpdateStatus();
                UpdateEmptyState();
                // 不在曲库的曲目缺标签：后台补齐（分批发回 UI，可取消）
                if (act != null) QueuePlaylistTagFill(act);
            }
            catch (Exception ex)
            {
                // 行为不变（仍然不让异常冒到 UI），只把真因写进日志，避免筛选失败被永久吞掉
                LogQuiet("ApplyFilter 失败", ex);
            }
        }

        // 缩小虚拟列表前先清空选中项，避免 ListView 在旧选中索引失效时抛异常导致列表卡在筛选状态
        void SetVirtualSize(int count)
        {
            if (list == null || list.VirtualListSize == count) return;
            if (count < list.VirtualListSize)
            {
                try { list.SelectedIndices.Clear(); } catch { }
            }
            try { list.VirtualListSize = count; }
            catch
            {
                try { list.VirtualListSize = 0; list.VirtualListSize = count; }
                catch { }
            }
            FitColumns();
        }

        // 无论输入框是否为空都重建视图，保证「清空搜索后列表一定还原」
        void ClearSearch()
        {
            if (txtSearch.Text.Length > 0) txtSearch.Text = "";
            if (searchTimer != null) searchTimer.Stop();
            ApplyFilter();
            list.Focus();
        }

        // 播放列表直接复用 view 实例：排序/过滤后按对象引用重新定位当前曲目，
        // 不再每次批量加入都复制整张列表（几万首时差别明显）。
        void SyncPlaylist()
        {
            if (!ReferenceEquals(playlist.Tracks, view)) playlist.Tracks = view;
            playlist.Mode = settings.PlayMode;
            playlist.HistoryLength = settings.HistoryLength;
            playlist.StopAfterCurrent = settings.StopAfterCurrent;
            int idx = (playingTrack != null) ? view.IndexOf(playingTrack) : -1;
            if (idx >= view.Count) idx = -1;
            playlist.Current = idx;
            list.PlayingIndex = idx;
        }

        void ApplySort()
        {
            if (sortColumn <= 0) return;
            list.SelectedIndices.Clear();
            view.Sort(Library.Comparer(sortColumn, sortAsc));
            SyncPlaylist();
            list.Invalidate();
        }

        void SortBy(int col)
        {
            list.SelectedIndices.Clear();
            if (col == 0)
            {
                sortColumn = 0;
                sortAsc = true;
                view.Sort(Library.Comparer(8, true));
            }
            else
            {
                if (sortColumn == col) sortAsc = !sortAsc;
                else { sortColumn = col; sortAsc = true; }
                view.Sort(Library.Comparer(sortColumn, sortAsc));
            }
            settings.SortColumn = sortColumn;
            settings.SortAsc = sortAsc;
            list.SortColumnIndex = sortColumn <= 0 ? -1 : sortColumn;
            list.SortAscending = sortAsc;
            SyncPlaylist();
            list.Invalidate();
            SetStatus(sortColumn == 0 ? "已恢复文件顺序" : "排序：" + Library.Columns[sortColumn] + (sortAsc ? " ↑" : " ↓"));
        }

        void RecomputeStats()
        {
            double total = 0;
            long size = 0;
            List<Track> v = view;
            for (int i = 0; i < v.Count; i++) { total += v[i].Duration; size += v[i].Size; }
            viewDuration = total;
            viewSize = size;
            statsDirty = false;
            statsUpdatedAt = DateTime.Now;
        }

        void UpdateStatsLabels()
        {
            if (statValues[0] == null) return;
            statValues[0].Text = view.Count.ToString() + " 首";
            statValues[1].Text = view.Count == 0 ? "--" : Library.FormatDuration(viewDuration);
            statValues[2].Text = viewSize > 0 ? Library.FormatSize(viewSize) : "--";
        }

        void AddFolders()
        {
            if (!CanImport()) return;
            using (var picker = new FolderBrowserDialog())
            {
                picker.Description = "选择要导入的音乐文件夹";
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                string folder = TrackImport.PathKey(picker.SelectedPath);
                if (folder.Length == 0) return;
                bool? include = FolderImportDialog.Choose(this, T, folder, settings.IncludeSubfolders(folder));
                if (!include.HasValue) return;
                if (!settings.Folders.Exists(path => string.Equals(TrackImport.PathKey(path), folder, StringComparison.OrdinalIgnoreCase)))
                    settings.Folders.Add(folder);
                settings.FolderRecursion[folder] = include.Value;
                ImportMusic(new List<string> { folder }, "导入文件夹", false, include);
                if (!settings.Save(configPath)) SetStatus("无法保存文件夹的导入选项");
            }
        }

        void AddFiles()
        {
            if (!CanImport()) return;
            using (var dialog = new OpenFileDialog())
            {
                dialog.Multiselect = true;
                dialog.Filter = AudioFileFilter;   // 与歌单「从文件添加」共用同一份过滤器（见 MainForm.Playlists.cs）
                if (dialog.ShowDialog(this) == DialogResult.OK)
                    ImportMusic(new List<string>(dialog.FileNames), "添加文件", false);
            }
        }

        void RemoveSelected()
        {
            if (list.SelectedIndices.Count == 0) return;
            if (activePaths != null) { RemoveSelectedFromPlaylist(); return; }
            RemoveFromLibrary();
        }

        void RemoveFromLibrary()
        {
            if (!CanImport() || list.SelectedIndices.Count == 0) return;
            HashSet<Track> removed = new HashSet<Track>();
            foreach (int i in list.SelectedIndices)
                if (i >= 0 && i < view.Count) removed.Add(view[i]);
            if (removed.Count == 0) return;

            list.SelectedIndices.Clear();
            libraryDirty = true;
            allTracks.RemoveAll(delegate(Track t) { return removed.Contains(t); });
            view.RemoveAll(delegate(Track t) { return removed.Contains(t); });
            if (playingTrack != null && removed.Contains(playingTrack))
            {
                playingTrack = null;
                SetStatus("当前播放的歌曲已从列表移除（文件仍在磁盘上）");
            }
            SetVirtualSize(view.Count);
            statsDirty = true;
            SyncPlaylist();
            list.Invalidate();
            UpdateStatus();
            UpdateEmptyState();
        }

        void ClearList()
        {
            if (!CanImport() || allTracks.Count == 0) return;
            if (MessageBox.Show(this, "确定清空当前播放列表吗？（不会删除磁盘文件）", "清空列表",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            playlist.StopAfterCurrent = false;
            engine.Stop();
            engine.Unload();
            allTracks.Clear();
            view.Clear();
            playlist.Clear();
            libraryDirty = true;
            playingTrack = null;
            list.PlayingIndex = -1;
            SetVirtualSize(0);
            list.Invalidate();
            lblTitle.Text = "未在播放";
            lblInfo.Text = "双击歌曲开始播放";
            lblDur.Text = "00:00";
            lblPos.Text = "00:00";
            seekBar.Value = 0;
            Text = "轻音播放器  -  Light Music Player";
            SetCover(null, "");
            statsDirty = true;
            UpdateStatus();
            UpdateEmptyState();
            if (SaveLibraryNow())
            {
                settings.LastPlaylist.Clear();
                settings.DataVersion = CurrentDataVersion;
                settings.Save(configPath);
                SetStatus("列表已清空");
            }
        }

        void ShuffleList()
        {
            if (view.Count == 0) return;
            playlist.Tracks = view;
            list.SelectedIndices.Clear();
            playlist.ShuffleAll();
            SyncPlaylist();
            playlist.ResetHistory();
            SetVirtualSize(view.Count);
            list.Invalidate();
            SetStatus("已随机打乱列表顺序");
        }

        void ImportPlaylist()
        {
            if (!CanImport()) return;
            using (var dialog = new OpenFileDialog())
            {
                dialog.Filter = "播放列表 (*.m3u;*.m3u8)|*.m3u;*.m3u8|所有文件|*.*";
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                ImportPlaylistFile(dialog.FileName, "导入播放列表");
            }
        }

        // 把 m3u 解析结果并入 inputs / folders，返回无法解析的条目数；读取失败写进 notes。
        int CollectPlaylist(string file, List<string> inputs, List<string> folders, List<string> notes)
        {
            int skipped;
            string error;
            inputs.AddRange(Playlist.ImportM3U(file, folders, out skipped, out error));
            if (error.Length > 0) notes.Add(Path.GetFileName(file) + " 读取失败：" + error);
            return skipped;
        }

        // 展开说明：文案必须如实反映 include，否则「没展开子文件夹」却写「展开 N 个文件夹」
        static string ExpandNote(bool include, int count, bool fromPlaylist)
        {
            string scope = fromPlaylist ? "播放列表中的 " + count + " 个文件夹" : count + " 个文件夹";
            return include ? "已展开" + scope : scope + "仅导入文件夹中直接包含的歌曲";
        }

        // 导入一个 m3u：里面出现目录条目时才问「包含子文件夹」，取消则中止本次导入。
        void ImportPlaylistFile(string file, string action)
        {
            var inputs = new List<string>();
            var folders = new List<string>();
            var notes = new List<string>();
            int skipped = CollectPlaylist(file, inputs, folders, notes);
            bool? include = null;
            if (folders.Count > 0)
            {
                include = FolderImportDialog.Choose(this, T, file, settings.Recursive, true);
                if (!include.HasValue)
                {
                    SetStatus("已取消导入播放列表：" + Path.GetFileName(file));
                    return;
                }
                // 目录条目并入队尾：m3u 里已解析出的歌曲保持原有先后顺序
                inputs.AddRange(folders);
                notes.Add(ExpandNote(include.Value, folders.Count, true));
            }
            ImportMusic(inputs, action, false, include, skipped, string.Join(" · ", notes.ToArray()));
        }

        void ExportPlaylist()
        {
            if (view.Count == 0) return;
            SaveFileDialog d = new SaveFileDialog();
            d.Filter = "播放列表 (*.m3u)|*.m3u";
            d.FileName = "我的播放列表.m3u";
            if (d.ShowDialog(this) != DialogResult.OK) return;
            Playlist.ExportM3U(d.FileName, view);
            SetStatus("已导出：" + d.FileName);
        }

        // ================= 播放控制 =================
        void PlaySelected()
        {
            if (list.SelectedIndices.Count == 0) return;
            PlayAt(list.SelectedIndices[0]);
        }

        void PlayAt(int index, long startPosition = 0)
        {
            if (index < 0 || index >= view.Count) return;
            Track t = view[index];
            if (!File.Exists(t.Path))
            {
                t.IsOffline = true;
                list.Invalidate();
                SetStatus("文件暂不可用：" + t.DisplayTitle);
                return;
            }
            if (t.IsOffline)
            {
                Track fresh = Library.MakeTrack(t.Path);
                Library.FillTags(fresh, settings.UseCache ? cache : null, settings);
                CopyTrackTags(t, fresh);
                libraryDirty = true;
            }
            playingTrack = t;
            playlist.Tracks = view;
            playlist.Current = index;
            list.PlayingIndex = index;
            engine.Volume = muted ? 0 : settings.Volume;
            resumePosition = 0;
            seekBar.CancelDrag();
            UpdateNowPlayingUI(t);
            engine.PlayTrack(t.Path, startPosition);
            UpdatePlayButton();
            list.EnsureVisible(index);
            list.Invalidate();

            RestartIdleClock();          // 换歌后重新计“无操作”时间
            if (miniMode && mini != null && !mini.IsDisposed)
            {
                mini.ResetProgress((long)(t.Duration * 1000));   // 小窗换歌：进度先归零
                mini.RefreshFromHost();
            }
        }

        void TogglePlay()
        {
            if (!engine.HasTrack)
            {
                if (view.Count > 0)
                {
                    int idx = list.SelectedIndices.Count > 0 ? list.SelectedIndices[0] : view.IndexOf(playingTrack);
                    if (idx < 0) idx = view.FindIndex(t => !t.IsOffline);
                    if (idx >= 0) PlayAt(idx, view[idx] == playingTrack ? resumePosition : 0);
                }
                return;
            }
            engine.Toggle();
            UpdatePlayButton();
        }

        void StopPlay()
        {
            seekBar.CancelDrag();
            engine.Stop();
            seekBar.Value = 0;
            UpdatePlayButton();
        }

        void NextTrack(bool auto)
        {
            if (view.Count == 0 && !auto) return;
            int n = -1;
            if (auto)
            {
                if (playlist.StopAfterCurrent) { StopPlay(); return; }
            }
            n = playlist.NextIndex(auto);
            if (n >= 0 && view[n].IsOffline)
            {
                int first = n;
                do
                {
                    n++;
                    if (n >= view.Count) n = playlist.Mode == "sequential" ? -1 : 0;
                } while (n >= 0 && n != first && view[n].IsOffline);
                if (n == first) n = -1;
            }
            if (n < 0)
            {
                StopPlay();
                SetStatus("播放列表已结束");
                return;
            }
            PlayAt(n);
        }

        void PrevTrack()
        {
            if (engine.PositionMs > 4000) { engine.PositionMs = 0; return; }
            int n = playlist.PrevIndex();
            if (n < 0) return;
            PlayAt(n);
        }

        void CycleMode()
        {
            settings.PlayMode = Playlist.ModeNext(settings.PlayMode);
            playlist.Mode = settings.PlayMode;
            UpdateModeButton();
            SetStatus("播放模式：" + Playlist.ModeName(settings.PlayMode));
            UpdateStatus();
            settings.Save(configPath);
        }

        bool muted = false;
        void ToggleMute()
        {
            muted = !muted;
            engine.Volume = muted ? 0 : settings.Volume;
            UpdateVolumeUI();
        }

        void SeekTo(double ratio)
        {
            long dur = engine.DurationMs;
            if (dur <= 0) dur = playingTrack != null ? (long)(playingTrack.Duration * 1000) : 0;
            if (dur <= 0) return;
            engine.PositionMs = (long)(dur * ratio);
            UpdateTimeLabels();
        }

        void OnTick()
        {
            if (engine != null) engine.Tick();

            if (sleepUntil != DateTime.MinValue && DateTime.Now >= sleepUntil)
            {
                sleepUntil = DateTime.MinValue;
                engine.Stop();
                tray.ShowBalloonTip(3000, "定时停止", "已按设定时间停止播放", ToolTipIcon.Info);
                SetStatus("定时停止已触发");
            }

            if (statusUntil != DateTime.MinValue && DateTime.Now >= statusUntil)
            {
                statusUntil = DateTime.MinValue;
                if (!scanning) SetStatusRaw(DefaultStatus);
            }

            // 最小化 / 收进托盘时不刷新界面：省 CPU，播放与自动下一首照常进行
            if (!Visible || WindowState == FormWindowState.Minimized)
            {
                if (statsDirty && (DateTime.Now - statsUpdatedAt).TotalMilliseconds >= 500) RecomputeStats();
                return;
            }

            if (miniMode && mini != null && !mini.IsDisposed) mini.RefreshFromHost();

            if (engine.HasTrack)
            {
                long dur = engine.DurationMs;
                UpdateTimeLabels(dur, engine.PositionMs);

                // 时长未知或与引擎报告值差异过大（标签解析偏差）时，以引擎为准修正
                if (playingTrack != null && dur > 1000)
                {
                    double engineSec = dur / 1000.0;
                    double metaSec = playingTrack.Duration;
                    bool missing = metaSec <= 0;
                    bool wrong = !missing && Math.Abs(metaSec - engineSec) > Math.Max(2.0, metaSec * 0.05);
                    if (missing || wrong)
                    {
                        playingTrack.Duration = engineSec;
                        statsDirty = true;
                        list.Invalidate();
                    }
                }
            }

            UpdateStatus();
        }

        void OnTrackOpened(string path)
        {
            if (playingTrack == null || !string.Equals(playingTrack.Path, path, StringComparison.OrdinalIgnoreCase)) return;
            UpdateTimeLabels();
            UpdatePlayButton();
        }

        void OnTrackEnded()
        {
            NextTrack(true);
        }

        void OnTrackFailed(string msg)
        {
            SetStatus(msg);
            tray.ShowBalloonTip(4000, "无法播放", msg, ToolTipIcon.Warning);
        }

        void UpdateNowPlayingUI(Track t)
        {
            lblTitle.Text = t.DisplayTitle;
            string s = t.DisplayArtist + (t.Album.Length > 0 ? ("  ·  " + t.Album) : "");
            if (t.Bitrate > 0) s += "   " + t.Bitrate + " kbps";
            if (t.Ext.Length > 0) s += "   " + t.Ext.TrimStart('.').ToUpperInvariant();
            lblInfo.Text = s.Trim();
            long dur = (long)(t.Duration * 1000);
            lblDur.Text = dur > 0 ? Library.FormatDuration(dur / 1000.0) : "--:--";
            lblPos.Text = "00:00";
            seekBar.Value = 0;
            Text = t.DisplayTitle + " - " + t.DisplayArtist + " | 轻音播放器";
            if (tray != null) tray.Text = Truncate("轻音播放器 - " + t.DisplayTitle, 62);
            LoadCoverAsync(t);
            SyncLyrics(t);
            if (miniMode && mini != null && !mini.IsDisposed) mini.RefreshFromHost();
        }

        static string Truncate(string s, int n) { return s.Length <= n ? s : s.Substring(0, n); }

        void LoadCoverAsync(Track t)
        {
            if (!settings.ShowCover) { SetCover(null, t.Path); return; }
            if (string.Equals(coverPathLoaded, t.Path, StringComparison.OrdinalIgnoreCase)) return;
            coverPathLoaded = t.Path;
            string path = t.Path;
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                byte[] data = null;
                try { data = TagReader.ReadCover(path); }
                catch { }
                Image img = null;
                if (data != null && data.Length > 0)
                {
                    try
                    {
                        using (MemoryStream ms = new MemoryStream(data))
                        {
                            using (Image tmp = Image.FromStream(ms))
                            {
                                img = new Bitmap(tmp);
                            }
                        }
                    }
                    catch { img = null; }
                }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        if (!string.Equals(coverPathLoaded, path, StringComparison.OrdinalIgnoreCase)) { if (img != null) img.Dispose(); return; }
                        SetCover(img, path);
                    });
                }
                catch { if (img != null) img.Dispose(); }
            });
        }

        void SetCover(Image img, string path)
        {
            Image old = coverImage;
            coverImage = img;
            cover.Image = img;          // 没有封面时 CoverView 自行绘制占位图标，无需再生成位图
            if (old != null) old.Dispose();
            if (mini != null && !mini.IsDisposed)
                mini.SetCover(img == null ? null : new Bitmap(img));
        }

        void UpdatePlayButton()
        {
            if (miniMode && mini != null && !mini.IsDisposed) mini.RefreshFromHost();
            PlayState st = engine == null ? PlayState.Stopped : engine.State;
            bool playing = st == PlayState.Playing;
            SetButtonGlyph(btnPlay, playing ? Glyphs.Pause : Glyphs.Play, playing ? "暂停（空格）" : "播放（空格）");
            UpdatePlaybackControls();
        }

        void UpdateTimeLabels()
        {
            UpdateTimeLabels(engine.DurationMs, engine.PositionMs);
        }

        void UpdateTimeLabels(long duration, long position)
        {
            if (duration <= 0 && playingTrack != null) duration = (long)(playingTrack.Duration * 1000);
            if (!seekBar.Dragging)
                seekBar.Value = duration > 0 ? (int)Math.Max(0, Math.Min(seekBar.Max, position * (double)seekBar.Max / duration)) : 0;
            string positionText = position <= 0 ? "00:00" : Library.FormatDuration(position / 1000.0);
            if (lblPos.Text != positionText) lblPos.Text = positionText;
            string durationText = Library.FormatDuration(duration / 1000.0);
            if (lblDur.Text != durationText) lblDur.Text = durationText;
        }

        // ================= 状态 =================
        void SetStatusRaw(string s)
        {
            if (lblStatusLeft != null && lblStatusLeft.Text != s) lblStatusLeft.Text = s;
        }

        void SetStatus(string s)
        {
            SetStatus(s, TimeSpan.FromSeconds(7));
        }

        // ttl 为零表示常驻（扫描进度、初始状态等），其它消息 7 秒后自动回到默认文案
        void SetStatus(string s, TimeSpan ttl)
        {
            if (lblStatusLeft == null) return;
            lblStatusLeft.Text = s;
            statusUntil = ttl <= TimeSpan.Zero ? DateTime.MinValue : DateTime.Now + ttl;
        }

        void UpdateStatus()
        {
            if (lblStatusLeft == null) return;
            // 统计按需重算（最多每 250ms 一次），避免每次刷新都遍历整张列表
            if (statsDirty && (DateTime.Now - statsUpdatedAt).TotalMilliseconds >= 250) RecomputeStats();

            bool searching = txtSearch.Text.Trim().Length > 0;
            PlaylistDef act = settings.FindPlaylist(activePlaylistName);
            string meta;
            string title;
            if (act != null)
            {
                // 计数以歌单自身为准：曲目是否在曲库里不再是显示前提，只作为提示提供
                title = act.Name;
                int total = act.Paths.Count;
                int outside = PlaylistTracksOutsideLibrary(act);
                if (searching)
                    meta = string.Format("歌单内筛选 {0} 首 / 共 {1} 首 · {2}", view.Count, total, Library.FormatDuration(viewDuration));
                else
                {
                    meta = string.Format("歌单 {0} 首 · {1}", total, Library.FormatDuration(viewDuration));
                    if (outside > 0) meta += string.Format("（其中 {0} 首不在曲库，仍可播放）", outside);
                }
            }
            else
            {
                title = (allTracks.Count > 0 && view.Count != allTracks.Count) ? "搜索结果" : "全部歌曲";
                if (allTracks.Count == 0) meta = "还没有歌曲";
                else if (view.Count != allTracks.Count)
                    meta = string.Format("筛选 {0} 首 / 共 {1} 首 · {2}", view.Count, allTracks.Count, Library.FormatDuration(viewDuration));
                else
                    meta = string.Format("共 {0} 首 · {1}", view.Count, Library.FormatDuration(viewDuration));
            }

            if (lblListMeta.Text != meta) lblListMeta.Text = meta;
            if (lblListTitle.Text != title) lblListTitle.Text = title;

            UpdatePlaybackControls();

            string mid = "引擎：" + (engine != null && engine.BackendName != "" ? engine.BackendName : "待命")
                       + "   ·   模式：" + Playlist.ModeName(settings.PlayMode);
            if (lblStatusMid.Text != mid) lblStatusMid.Text = mid;

            string right = "";
            if (restorePending) right = "读取曲库中…";
            else if (scanning) right = "正在处理音乐…";
            else if (sleepUntil != DateTime.MinValue)
            {
                TimeSpan ts = sleepUntil - DateTime.Now;
                if (ts.TotalSeconds > 0) right = string.Format("定时停止 {0:00}:{1:00}", (int)ts.TotalMinutes, ts.Seconds);
            }
            if (lblStatusRight.Text != right) lblStatusRight.Text = right;

            UpdateStatsLabels();
        }

        // ================= 键盘 =================
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            try
            {
                if (keyData == Keys.Space && !txtSearch.Focused && !(FindFocusedControl(this) is ButtonBase)) { TogglePlay(); return true; }
                if (keyData == (Keys.Control | Keys.O)) { AddFolders(); return true; }
                if (keyData == (Keys.Control | Keys.R)) { RescanFolders(); return true; }
                if (keyData == (Keys.Control | Keys.F)) { txtSearch.Focus(); txtSearch.SelectAll(); return true; }
                if (keyData == (Keys.Control | Keys.M)) { CycleMode(); return true; }
                if (keyData == (Keys.Control | Keys.L)) { ToggleLyrics(); return true; }
                if (keyData == (Keys.Control | Keys.D)) { ToggleMiniMode(); return true; }
                if (keyData == (Keys.Control | Keys.S)) { StopPlay(); return true; }
                if (keyData == (Keys.Control | Keys.Right)) { NextTrack(false); return true; }
                if (keyData == (Keys.Control | Keys.Left)) { PrevTrack(); return true; }
                if (keyData == (Keys.Control | Keys.Up)) { SetVolume(settings.Volume + 5); return true; }
                if (keyData == (Keys.Control | Keys.Down)) { SetVolume(settings.Volume - 5); return true; }
                if (keyData == Keys.MediaPlayPause) { TogglePlay(); return true; }
                if (keyData == Keys.MediaNextTrack) { NextTrack(false); return true; }
                if (keyData == Keys.MediaPreviousTrack) { PrevTrack(); return true; }
                if (keyData == Keys.MediaStop) { StopPlay(); return true; }
                if (keyData == Keys.Delete && list.Focused) { RemoveSelected(); return true; }
                if (keyData == Keys.Left && !txtSearch.Focused && !volBar.Focused && !seekBar.Focused) { SeekRelative(-settings.SeekStep); return true; }
                if (keyData == Keys.Right && !txtSearch.Focused && !volBar.Focused && !seekBar.Focused) { SeekRelative(settings.SeekStep); return true; }
            }
            catch { }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void SetVolume(int v)
        {
            settings.Volume = Settings.Clamp(v, 0, 100);
            if (engine != null) engine.Volume = settings.Volume;
            muted = false;
            UpdateVolumeUI();
        }

        void SeekRelative(int seconds)
        {
            if (!engine.HasTrack) return;
            long pos = engine.PositionMs + seconds * 1000L;
            if (pos < 0) pos = 0;
            engine.PositionMs = pos;
            UpdateTimeLabels();
        }

        // ================= 拖放 =================
        void OnDragEnter(object s, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy;
        }

        void OnDragDrop(object s, DragEventArgs e)
        {
            string[] items = (string[])e.Data.GetData(DataFormats.FileDrop);
            if (items == null || items.Length == 0 || !CanImport()) return;
            // 拖入的 .m3u/.m3u8 与菜单使用同一套解析与问询；整批只投递一次 ImportMusic，
            // 因为 ImportMusic 会在导入期间把 scanning 置位，第二次调用会被静默拒绝。
            var playlists = Array.FindAll(items, delegate(string p) { return Playlist.IsPlaylistFile(p); });
            var rest = Array.FindAll(items, delegate(string p) { return !Playlist.IsPlaylistFile(p); });
            // 保持用户拖入的原始顺序：文件与目录同列入队（ImportMusic 会按真实类型分流），
            // 只有 m3u 里出现的目录条目在被确认后才追加到队尾，用户直接拖入的条目次序不变。
            var inputs = new List<string>(rest);
            var dragDirs = new List<string>(Array.FindAll(rest, Directory.Exists));
            var playlistDirs = new List<string>();
            var notes = new List<string>();
            int skipped = 0;
            foreach (string playlist in playlists) skipped += CollectPlaylist(playlist, inputs, playlistDirs, notes);
            bool? include = null;
            int dirCount = dragDirs.Count + playlistDirs.Count;
            if (dirCount > 0)
            {
                string selection = dirCount == 1
                    ? (dragDirs.Count == 1 ? dragDirs[0] : playlistDirs[0])
                    : string.Format("已选择 {0} 个文件夹", dirCount);
                bool initial = (dragDirs.Count == 1 && dirCount == 1 && playlists.Length == 0) ? settings.IncludeSubfolders(dragDirs[0]) : settings.Recursive;
                include = FolderImportDialog.Choose(this, T, selection, initial, playlists.Length > 0);
                if (!include.HasValue)
                {
                    SetStatus(playlists.Length > 0 ? "已取消导入播放列表。" : "已取消导入。");
                    return;
                }
                if (playlistDirs.Count > 0) inputs.AddRange(playlistDirs);
                notes.Add(ExpandNote(include.Value, dirCount, playlists.Length > 0));
            }
            ImportMusic(inputs, playlists.Length > 0 ? "拖放导入播放列表" : "拖放导入", false, include, skipped, string.Join(" · ", notes.ToArray()));
        }

        void RevealSelected()
        {
            if (list.SelectedIndices.Count == 0) return;
            Track t = view[list.SelectedIndices[0]];
            try { System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + t.Path + "\""); }
            catch { }
        }

        // 在资源管理器中定位该歌曲的 .lrc（找不到时给出提示）
        void RevealLyrics()
        {
            if (list.SelectedIndices.Count == 0) return;
            Track t = view[list.SelectedIndices[0]];
            string lrc = LyricLoader.FindFile(t.Path, t.Title, t.Artist);
            if (lrc.Length == 0)
            {
                SetStatus("没有找到歌词文件（歌曲目录与设置里的歌词目录都查过了）");
                MessageBox.Show(this,
                    "没有找到这首歌的 .lrc 文件。\r\n\r\n" +
                    "已查找：" + Path.GetDirectoryName(t.Path) + "\r\n" +
                    (settings.LyricsDirs.Count > 0 ? "以及设置的 " + settings.LyricsDirs.Count + " 个歌词目录\r\n" : "") +
                    "把同名 .lrc 放在歌曲旁边，或在 设置 → 目录 里添加歌词目录。",
                    "歌词目录", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try { System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + lrc + "\""); }
            catch { }
            SetStatus("歌词文件：" + lrc);
        }

        void CopyPaths()
        {
            if (list.SelectedIndices.Count == 0) return;
            StringBuilder sb = new StringBuilder();
            foreach (int i in list.SelectedIndices) if (i < view.Count) sb.AppendLine(view[i].Path);
            try { Clipboard.SetText(sb.ToString()); SetStatus("已复制路径"); }
            catch { }
        }

        void ShowProperties()
        {
            if (list.SelectedIndices.Count == 0) return;
            Track t = view[list.SelectedIndices[0]];
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("标题：" + t.DisplayTitle);
            sb.AppendLine("艺术家：" + t.DisplayArtist);
            sb.AppendLine("专辑：" + t.DisplayAlbum);
            sb.AppendLine("流派：" + t.Genre);
            sb.AppendLine("年份：" + (t.Year > 0 ? t.Year.ToString() : "-"));
            sb.AppendLine("音轨：" + (t.TrackNo > 0 ? (t.TrackNo + (t.TrackTotal > 0 ? " / " + t.TrackTotal : "")) : "-"));
            sb.AppendLine("光盘：" + (t.DiscNo > 0 ? t.DiscNo.ToString() : "-"));
            sb.AppendLine("时长：" + Library.FormatDuration(t.Duration));
            sb.AppendLine("比特率：" + (t.Bitrate > 0 ? t.Bitrate + " kbps" : "-"));
            sb.AppendLine("采样率：" + (t.SampleRate > 0 ? t.SampleRate + " Hz" : "-"));
            sb.AppendLine("声道：" + (t.Channels > 0 ? t.Channels.ToString() : "-"));
            sb.AppendLine("大小：" + Library.FormatSize(t.Size));
            sb.AppendLine("格式：" + t.Ext);
            sb.AppendLine("路径：" + t.Path);
            string lrc = LyricLoader.FindFile(t.Path, t.Title, t.Artist);
            sb.AppendLine("歌词文件：" + (lrc.Length > 0 ? lrc : "（未找到）"));
            MessageBox.Show(this, sb.ToString(), "歌曲属性", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // ================= 设置 =================
        void OpenSettings()
        {
            if (!CanImport()) return;
            if (libraryDirty && !libraryReadFailed && !SaveLibraryNow()) return;
            string oldLibrarySetting = settings.LibraryFile;
            string oldPlaylistSetting = settings.PlaylistFile;
            string oldLibraryFile = settings.ResolveLibraryFile();
            string oldPlaylistFile = settings.ResolvePlaylistFile();
            SettingsForm f = new SettingsForm(settings, cache);
            if (f.ShowDialog(this) == DialogResult.OK)
            {
                bool themeChanged = (T.Name != settings.Theme);
                playlist.Mode = settings.PlayMode;
                playlist.HistoryLength = settings.HistoryLength;
                playlist.StopAfterCurrent = settings.StopAfterCurrent;
                engine.Volume = muted ? 0 : settings.Volume;
                UpdateVolumeUI();
                UpdateModeButton();

                // 歌单文件位置可能变了：重新读取并刷新侧边栏
                string newPlFile = settings.ResolvePlaylistFile();
                if (!string.Equals(newPlFile, oldPlaylistFile, StringComparison.OrdinalIgnoreCase))
                {
                    // Q17（用户决策）：这里同样不静默回退 .bak。备份里是上一代内容，
                    // 静默回退会让「刚删掉的歌单」在切换位置时复活。
                    List<PlaylistDef> existingPlaylists;
                    DataFiles.FileHealth plHealth;
                    bool plLoaded = DataFiles.TryLoadPrimary(newPlFile, ReadPlaylistFile, out existingPlaylists, out plHealth);
                    if (plLoaded)
                    {
                        settings.Playlists = existingPlaylists;
                        playlistsDiskTrusted = true;
                        NormalizePlaylistPaths();
                        settings.ClearLegacyPlaylists();
                    }
                    else if (plHealth == DataFiles.FileHealth.Damaged)
                    {
                        // 目标位置的文件是坏的：拒绝切换（不回退、不覆盖目标文件），并明确报错含路径
                        settings.PlaylistFile = oldPlaylistSetting;
                        ReportPlaylistTargetDamaged("切换歌单文件位置", newPlFile);
                    }
                    else if (PlaylistStore.Exists(newPlFile))
                    {
                        // 目标位置只剩上一代备份（主文件不存在）：同样不静默加载它
                        settings.PlaylistFile = oldPlaylistSetting;
                        SetStatus("无法切换歌单文件：目标位置只有备份文件，未自动加载（" + newPlFile + "），已保留原位置。",
                            TimeSpan.FromSeconds(15));
                        MessageBox.Show(this,
                            "目标位置的歌单文件不存在，只剩备份文件，本次没有自动加载它：\n\n" + newPlFile +
                            "\n备份：" + DataFiles.BackupPath(newPlFile) +
                            "\n\n已保留原来的歌单文件位置。需要的话可以把备份改名为 playlists.json 后重新选择该位置。",
                            "无法切换歌单文件", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                    else if (!SavePlaylists())
                    {
                        settings.PlaylistFile = oldPlaylistSetting;
                        SetStatus("无法切换歌单文件，已保留原位置。", TimeSpan.FromSeconds(10));
                    }
                }
                if (settings.FindPlaylist(activePlaylistName) == null) activePlaylistName = "";
                settings.ActivePlaylist = activePlaylistName;
                ApplyLyricsDirs();
                RefreshActivePaths();
                RebuildPlaylistNav();
                ApplyFilter();

                string newLibFile = settings.ResolveLibraryFile();
                if (!string.Equals(newLibFile, oldLibraryFile, StringComparison.OrdinalIgnoreCase))
                {
                    if (LibraryStore.Exists(newLibFile)) RestoreLibrary(newLibFile, true, oldLibrarySetting, f.RequestScan);
                    else
                    {
                        bool previousReadFailed = libraryReadFailed;
                        libraryReadFailed = false;
                        libraryDirty = true;
                        if (!SaveLibraryNow())
                        {
                            settings.LibraryFile = oldLibrarySetting;
                            libraryReadFailed = previousReadFailed;
                        }
                    }
                }
                if (!restorePending)
                {
                    settings.Save(configPath);
                    if (f.RequestScan) StartScan();
                }
                if (settings.SleepTimerMinutes > 0)
                {
                    sleepUntil = DateTime.Now.AddMinutes(settings.SleepTimerMinutes);
                    SetStatus(string.Format("已设置 {0} 分钟后停止播放", settings.SleepTimerMinutes));
                }
                else sleepUntil = DateTime.MinValue;
                try
                {
                    if (settings.LyricsEnabled)
                    {
                        EnsureLyrics();
                        lyricsForm.ApplySettings();
                        lyricsForm.SetTrack(playlist.CurrentTrack);
                        SyncLyricsVisibility();
                    }
                    else if (lyricsForm != null && !lyricsForm.IsDisposed)
                    {
                        lyricsForm.Hide();
                    }
                    UpdateLyricsButton();
                }
                catch { }
                if (themeChanged)
                {
                    MessageBox.Show(this, "主题已保存，重新打开程序后完全生效。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                UpdateStatus();
            }
        }

        // ================= 状态保存 =================


        // ================= 迷你模式（播放中无操作自动收起） =================
        void HookActivity(Control root)
        {
            root.MouseMove += delegate(object s, MouseEventArgs e) { MarkActivity(); };
            root.MouseDown += delegate(object s, MouseEventArgs e) { MarkActivity(); };
            root.MouseWheel += delegate(object s, MouseEventArgs e) { MarkActivity(); };
            root.KeyDown += delegate(object s, KeyEventArgs e) { MarkActivity(); };
            root.GotFocus += delegate(object s, EventArgs e) { MarkActivity(); };
            foreach (Control c in root.Controls) HookActivity(c);
        }

        void MarkActivity()
        {
            lastUserAction = DateTime.Now;
        }

        // 由播放动作触发：重新开始计“无操作”时间
        void RestartIdleClock()
        {
            lastUserAction = DateTime.Now;
        }

        void BuildMini()
        {
            if (mini != null) return;
            mini = new MiniPlayerPanel(new MiniHost(this), T);
            mini.Visible = false;
            Controls.Add(mini);
            mini.BringToFront();
            mini.SetDpi(Sf);
            mini.MouseEnter += delegate(object s, EventArgs e) { MarkActivity(); };
            HookActivity(mini);
        }

        // 供迷你面板调用
        class MiniHost : IMiniHost
        {
            MainForm f;
            public MiniHost(MainForm form) { f = form; }
            public void MiniToggleExpanded() { f.ToggleMiniMode(); }
            public void MiniClose() { f.HideToTrayFromMini(); }
            public string MiniTrackPath { get { Track t = f.playlist.CurrentTrack; return t == null ? "" : t.Path; } }
            public string MiniTrackTitle { get { Track t = f.playlist.CurrentTrack; return t == null ? "未在播放" : t.DisplayTitle; } }
            public string MiniTrackInfo
            {
                get
                {
                    Track t = f.playlist.CurrentTrack;
                    if (t == null) return "双击列表中的歌曲开始播放";
                    string s = t.DisplayArtist;
                    if (!string.IsNullOrEmpty(t.Album)) s += "  ·  " + t.Album;
                    return s;
                }
            }
            public bool MiniIsPlaying { get { return f.engine != null && f.engine.State == PlayState.Playing; } }
            public long MiniPositionMs { get { return f.engine == null ? 0 : f.engine.PositionMs; } }
            public long MiniDurationMs
            {
                get
                {
                    long d = f.engine == null ? 0 : f.engine.DurationMs;
                    if (d <= 0 && f.playlist.CurrentTrack != null) d = (long)(f.playlist.CurrentTrack.Duration * 1000);
                    return d;
                }
            }
            public int MiniVolume { get { return f.settings.Volume; } set { f.ApplyVolumeFromMini(value); } }
            public void MiniSeekTo(double ratio) { f.SeekByRatio(ratio); }
            public void MiniPrev() { f.PrevTrack(); }
            public void MiniNext() { f.NextTrack(false); }
            public void MiniPlayPause() { f.TogglePlay(); }
            public void MiniOpenFull() { f.ExitMiniMode(); }
            public void MiniDragFinished(Point p) { f.SaveMiniPosition(p); }
            public void MiniSetAlwaysOnTop(bool on) { f.SetMiniTopMost(on); }
            public bool MiniAlwaysOnTop { get { return f.miniTopMost; } }
        }

        void ApplyVolumeFromMini(int v)
        {
            SetVolume(v);
            settings.Save(configPath);
        }

        void SeekByRatio(double r)
        {
            if (engine == null) return;
            long dur = engine.DurationMs;
            if (dur <= 0 && playlist.CurrentTrack != null) dur = (long)(playlist.CurrentTrack.Duration * 1000);
            if (dur <= 0) return;
            engine.PositionMs = (long)(dur * Math.Max(0, Math.Min(1, r)));
        }

        void SaveMiniPosition(Point p)
        {
            // 迷你窗位置以“收起后的目标位置”为准
            Screen sc = Screen.FromPoint(p);
            Rectangle wa = sc.WorkingArea;
            int w = mini.Width;
            bool nearRight = wa.Right - (p.X + w) < S(40);
            bool nearTop = p.Y - wa.Top < S(40);
            if (nearRight) { settings.MiniCorner = true; settings.MiniX = -1; }
            else { settings.MiniCorner = false; settings.MiniX = p.X; }
            settings.MiniY = nearTop ? -1 : p.Y;
            settings.Save(configPath);
        }

        void SetMiniTopMost(bool on)
        {
            miniTopMost = on;
            mini.ApplyTargetLocation(mini.Location);
            TopMost = true;   // 迷你窗始终置顶，避免被其他窗口遮挡
            if (mini != null) mini.RefreshFromHost();
        }

        void CheckIdle()
        {
            if (settings == null) return;
            if (miniMode) return;
            // 正常态：播放中且长时间无操作 → 自动收起到右上角
            if (!settings.MiniAuto) return;
            // 手动还原后给一段冷静期，避免刚点开又被收走（首次自动收起不受影响）
            if (restoredAt != DateTime.MinValue && (DateTime.Now - restoredAt).TotalSeconds < Math.Max(15, settings.MiniIdleSeconds + 5)) return;
            if (engine == null || !engine.HasTrack || engine.State != PlayState.Playing) return;
            if (WindowState == FormWindowState.Minimized) return;
            if (!Visible) return;
            double idle = (DateTime.Now - lastUserAction).TotalSeconds;
            if (idle >= settings.MiniIdleSeconds) EnterMiniMode(true);
        }

        Point MiniTargetLocation()
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            int w = S(300), h = S(150);
            int x, y;
            if (settings.MiniCorner || settings.MiniX < 0) x = wa.Right - w - S(16);
            else x = settings.MiniX;
            if (settings.MiniY < 0) y = wa.Top + S(16);
            else y = settings.MiniY;
            // 保证不跑到屏幕外
            if (x + w > wa.Right) x = wa.Right - w - S(8);
            if (x < wa.Left) x = wa.Left + S(8);
            if (y + h > wa.Bottom) y = wa.Bottom - h - S(8);
            if (y < wa.Top) y = wa.Top + S(8);
            return new Point(x, y);
        }

        void EnterMiniMode(bool automatic)
        {
            if (miniMode || mini == null) return;
            // 记住正常态窗口位置，供还原
            restoreMaximized = (WindowState == FormWindowState.Maximized);
            restoreBoundsLoc = restoreMaximized ? RestoreBounds.Location : Location;
            restoreBoundsSize = restoreMaximized ? RestoreBounds.Size : Size;
            if (restoreMaximized) WindowState = FormWindowState.Normal;

            miniMode = true;
            miniSince = DateTime.Now;

            int mw = S(300), mh = S(150);
            Point target = MiniTargetLocation();

            // 1) 先隐藏主窗体的所有内容（不要用 SuspendLayout/ResumeLayout：
            //    AutoScaleMode 会在 ResumeLayout 时把窗体按自动缩放重新撑回原尺寸）
            contentPanel.Visible = false;
            sidebar.Visible = false;
            headerBar.Visible = false;
            statusBar.Visible = false;
            nowBar.Visible = false;

            // 2) 主窗体本身缩成迷你尺寸并移到目标位置，迷你面板铺满整个客户区
            //    注意顺序：必须先解除最小尺寸约束，否则窗体会被顶回 820x540
            MinimumSize = Size.Empty;
            MaximumSize = Size.Empty;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(target, new Size(mw, mh));
            BackColor = T.Window;

            mini.Dock = DockStyle.Fill;
            mini.Visible = true;
            mini.SetDpi(Sf);
            mini.SetCover(coverImage == null ? null : new Bitmap(coverImage));
            mini.SetExpanded(false);
            mini.ApplyTargetLocation(Location);
            mini.RefreshFromHost();
            mini.BringToFront();

            TopMost = true;
            // 迷你窗下歌词照常显示（只有当前歌曲有歌词时才浮出），并自动避开迷你窗
            if (settings.LyricsEnabled)
            {
                EnsureLyrics();
                lyricsForm.SetTrack(playlist.CurrentTrack);
                SyncLyricsVisibility();
            }
            SetStatus(automatic ? "已自动收起为迷你窗（双击还原）" : "已进入迷你模式");
        }

        void ExitMiniMode()
        {
            if (!miniMode) return;
            miniMode = false;

            if (mini != null && !mini.IsDisposed) { mini.Visible = false; mini.Dock = DockStyle.None; }

            // 恢复成普通窗口（顺序很关键：先恢复边框与最小尺寸，再给回正常尺寸）
            FormBorderStyle = FormBorderStyle.Sizable;
            TopMost = false;
            MaximumSize = Size.Empty;
            MinimumSize = new Size(S(860), S(540));
            contentPanel.Visible = true;
            sidebar.Visible = true;
            headerBar.Visible = true;
            statusBar.Visible = true;
            nowBar.Visible = true;
            BackColor = T.Window;

            Size restore = (restoreBoundsSize.Width > 200) ? restoreBoundsSize : new Size(S(1080), S(680));
            ClientSize = restore;
            if (restoreBoundsLoc.X != 0 || restoreBoundsLoc.Y != 0) Location = restoreBoundsLoc;
            if (restoreMaximized) WindowState = FormWindowState.Maximized;

            if (settings.LyricsEnabled) { EnsureLyrics(); lyricsForm.SetTrack(playlist.CurrentTrack); SyncLyricsVisibility(); }
            LayoutAll();
            BringToFront();
            Activate();
            lastUserAction = DateTime.Now;
            miniSince = DateTime.Now;
            restoredAt = DateTime.Now;     // 手动还原 → 冷静期开始
            SetStatus("已展开完整播放器");
            settings.Save(configPath);
        }

        void ToggleMiniMode()
        {
            if (miniMode) ExitMiniMode(); else EnterMiniMode(false);
        }

        void HideToTrayFromMini()
        {
            if (miniMode) ExitMiniMode();
            Hide();
            tray.ShowBalloonTip(2000, "轻音播放器", "已最小化到托盘，双击图标可以恢复", ToolTipIcon.Info);
        }

        internal void OnMiniPositionChanged()
        {
            if (miniMode) settings.Save(configPath);
        }


        // ================= 桌面歌词 =================
        void EnsureLyrics()
        {
            if (lyricsForm != null && !lyricsForm.IsDisposed) return;
            lyricsForm = new LyricsForm(settings,
                delegate() { return engine == null ? 0 : engine.PositionMs; },
                delegate() { return engine != null && engine.HasTrack && engine.State == PlayState.Playing; });
            lyricsForm.Hidden += delegate()
            {
                settings.LyricsEnabled = false;
                UpdateLyricsButton();
                settings.Save(configPath);
            };
            lyricsForm.LockChanged += delegate() { UpdateLyricsButton(); SetStatus(lyricsForm.Locked ? "歌词已锁定（鼠标穿透），按 Ctrl+L 或托盘菜单可关闭" : "歌词已解锁，可拖动"); };
            lyricsForm.PositionChanged += delegate() { settings.Save(configPath); };
        }

        void UpdateLyricsButton()
        {
            if (btnLyrics == null || btnLyrics.IsDisposed) return;
            bool on = settings.LyricsEnabled && lyricsForm != null && !lyricsForm.IsDisposed && lyricsForm.Visible;
            btnLyrics.IsAccent = on;
            btnLyrics.AccessibleName = on ? "关闭桌面歌词" : "显示桌面歌词";
            btnLyrics.Invalidate();
            tips.SetToolTip(btnLyrics, on ? "关闭桌面歌词 (Ctrl+L)" : "显示桌面歌词 (Ctrl+L)");
        }

        void SyncLyrics(Track t)
        {
            if (!settings.LyricsEnabled) return;
            try
            {
                EnsureLyrics();
                lyricsForm.SetTrack(t);
                SyncLyricsVisibility();
            }
            catch { }
        }

        // 主界面 / 迷你窗都要显示歌词；迷你窗下只有确实有歌词时才浮出，
        // 并自动避开迷你窗，避免挡住播放控制。
        void SyncLyricsVisibility()
        {
            if (lyricsForm == null || lyricsForm.IsDisposed) return;
            bool want = settings.LyricsEnabled;
            // 迷你窗空间有限：只有当前歌曲确实有歌词才浮出，避免空白条遮挡
            if (want && miniMode && !lyricsForm.HasLyrics) want = false;

            try
            {
                if (want)
                {
                    Rectangle avoid = Rectangle.Empty;
                    if (miniMode && Visible && WindowState != FormWindowState.Minimized)
                        avoid = new Rectangle(Location, Size);
                    if (!lyricsForm.Visible) lyricsForm.Show();
                    lyricsForm.PlaceSafely(avoid);
                    lyricsForm.BringToFront();
                }
                else if (lyricsForm.Visible)
                {
                    lyricsForm.Hide();
                }
            }
            catch { }
            UpdateLyricsButton();
        }

        void ToggleLyrics()
        {
            try
            {
                if (lyricsForm != null && !lyricsForm.IsDisposed && lyricsForm.Visible)
                {
                    lyricsForm.Hide();
                    settings.LyricsEnabled = false;
                    SetStatus("桌面歌词已关闭");
                }
                else
                {
                    EnsureLyrics();
                    settings.LyricsEnabled = true;
                    lyricsForm.ApplySettings();
                    lyricsForm.SetTrack(playlist.CurrentTrack);
                    SyncLyricsVisibility();
                    SetStatus(lyricsForm.Visible
                        ? "桌面歌词已开启：拖动可移动，拖边角可缩放，双击可锁定（鼠标穿透）"
                        : "当前歌曲没有歌词：把同名 .lrc 放在歌曲旁边即可显示");
                }
                UpdateLyricsButton();
                settings.Save(configPath);
            }
            catch (Exception ex) { SetStatus("歌词窗口出错：" + ex.Message); }
        }



        void ShowFromTray()
        {
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
        }

        void QuitApp()
        {
            allowClose = true;
            Close();
        }

        // 自动更新完成后由更新提示窗调用：跳过「关闭时最小化到托盘」直接退出
        public void QuitForUpdate()
        {
            allowClose = true;
            Close();
        }

        bool allowClose = false;

        void OnFormClosing(object s, FormClosingEventArgs e)
        {
            if (miniMode && e.CloseReason != CloseReason.UserClosing) ExitMiniMode();
            if (!allowClose && settings.MinimizeToTrayInstead && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                tray.ShowBalloonTip(2000, "轻音播放器", "已最小化到托盘，双击图标可以恢复", ToolTipIcon.Info);
                return;
            }
            SaveState();
            try { if (lyricsForm != null && !lyricsForm.IsDisposed) { lyricsForm.Close(); lyricsForm.Dispose(); } } catch { }
            try { engine.Stop(); engine.Dispose(); } catch { }
            if (timer != null) timer.Stop();
            if (miniTick != null) miniTick.Stop();
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
        }
    }
}