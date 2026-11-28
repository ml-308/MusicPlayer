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
        volatile bool scanCancel = false;
        string coverPathLoaded = "";
        Image coverImage = null;
        DateTime sleepUntil = DateTime.MinValue;
        bool seeking = false;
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
        FlatButton btnAddFolder, btnAddFiles, btnRemove, btnClear, btnSortShuffle, btnSettings, btnRescan;
        FlatButton btnPrev, btnPlay, btnStop, btnNext, btnMode, btnMute, btnImport, btnExport, btnLyrics;
        FlatButton btnLibraryNav;
        LyricsForm lyricsForm;
        TextBox txtSearch;
        FlatButton btnSearchClear;
        Label lblSearchIcon;
        BrandBadge brandBadge;
        Label lblAppName, lblAppSub, lblNavTitle, lblStatTitle;
        Label[] statNames = new Label[3], statValues = new Label[3];
        Label lblListTitle, lblListMeta, lblEmpty;
        Panel listActions, playlistPanel;
        FlatButton btnNewPlaylist;
        Label lblPlaylistTitle;
        List<FlatButton> playlistButtons = new List<FlatButton>();
        string activePlaylistName = "";        // 空 = 全部歌曲
        HashSet<string> activePaths = null;    // 当前歌单的路径集合（null = 不过滤）

        // ---------- 去重索引（导入 / 扫描时跳过重复歌曲） ----------
        HashSet<string> knownPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, int> knownKeys = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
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
        const string DefaultStatus = "就绪 · 双击歌曲开始播放";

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
                if (!restorePending && settings.ScanOnStart && settings.Folders.Count > 0 && allTracks.Count == 0) StartScan();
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
            headerBar.Height = S(54);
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
            lblAppSub.Text = "LIGHT MUSIC PLAYER";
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
                if (e.KeyCode == Keys.Down) { list.Focus(); e.SuppressKeyPress = true; }
            };
            btnSearchClear = new FlatButton(T);
            btnSearchClear.Text = Glyphs.Clear;
            btnSearchClear.Font = T.IconFontSized(8f);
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

            lblNavTitle = MakeSidebarCaption("曲 库");
            btnLibraryNav = new FlatButton(T);
            btnLibraryNav.Glyph = Glyphs.Library;
            btnLibraryNav.Text = "全部歌曲";
            btnLibraryNav.Font = T.BoldFont;
            btnLibraryNav.LeftAlign = true;
            btnLibraryNav.Ghost = true;
            btnLibraryNav.Selected = true;
            btnLibraryNav.Radius = 8;
            btnLibraryNav.Click += delegate(object s, EventArgs e) { SelectPlaylist(""); ClearSearch(); };
            tips.SetToolTip(btnLibraryNav, "显示全部歌曲（清除歌单筛选与搜索）");

            lblPlaylistTitle = MakeSidebarCaption("歌 单");
            btnNewPlaylist = new FlatButton(T);
            btnNewPlaylist.Glyph = Glyphs.Add;
            btnNewPlaylist.Text = "";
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
            btnAddFiles = MakeIconButton(Glyphs.Add, 32, "添加单个音乐文件");
            btnImport = MakeIconButton(Glyphs.Open, 32, "导入 m3u 播放列表");
            btnExport = MakeIconButton(Glyphs.Save, 32, "导出当前列表为 m3u");
            btnSortShuffle = MakeIconButton(Glyphs.Shuffle, 32, "随机打乱列表顺序");
            btnRescan = MakeIconButton(Glyphs.Sync, 32, "重新读取文件夹：与曲库 / 歌单比对并同步 (Ctrl+R)");
            btnRemove = MakeIconButton(Glyphs.Delete, 32, "移除选中歌曲 (Delete)");
            btnClear = MakeIconButton(Glyphs.Clear, 32, "清空列表（不会删除磁盘文件）");

            btnAddFolder.Click += delegate(object s, EventArgs e) { AddFolders(); };
            btnAddFiles.Click += delegate(object s, EventArgs e) { AddFiles(); };
            btnRescan.Click += delegate(object s, EventArgs e) { RescanFolders(); };
            btnRemove.Click += delegate(object s, EventArgs e) { RemoveSelected(); };
            btnClear.Click += delegate(object s, EventArgs e) { ClearList(); };
            btnImport.Click += delegate(object s, EventArgs e) { ImportPlaylist(); };
            btnExport.Click += delegate(object s, EventArgs e) { ExportPlaylist(); };
            btnSortShuffle.Click += delegate(object s, EventArgs e) { ShuffleList(); };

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
            listHeader.Height = S(56);
            listHeader.BackColor = T.Window;
            listHeader.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(T.Border)) e.Graphics.DrawLine(p, 0, listHeader.Height - 1, listHeader.Width, listHeader.Height - 1);
            };

            lblListTitle = new Label();
            lblListTitle.Text = "全部歌曲";
            lblListTitle.Font = T.BigFont;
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
            listActions.Controls.Add(btnAddFolder);
            listActions.Controls.Add(btnAddFiles);
            listActions.Controls.Add(btnImport);
            listActions.Controls.Add(btnExport);
            listActions.Controls.Add(btnSortShuffle);
            listActions.Controls.Add(btnRescan);
            listActions.Controls.Add(btnRemove);
            listActions.Controls.Add(btnClear);

            listHeader.Controls.Add(lblListTitle);
            listHeader.Controls.Add(lblListMeta);
            listHeader.Controls.Add(listActions);

            list = new TrackListView(T);
            list.Dock = DockStyle.Fill;
            list.Provider = delegate(int i) { return (i >= 0 && i < view.Count) ? view[i] : null; };
            list.RetrieveVirtualItem += delegate(object s, RetrieveVirtualItemEventArgs e)
            {
                // 虚拟模式下必须为每一列提供子项，否则 ListView 会抛出异常
                e.Item = new ListViewItem(new string[Library.Columns.Length]);
            };
            list.MouseDoubleClick += delegate(object s, MouseEventArgs e) { PlaySelected(); };
            list.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { PlaySelected(); e.Handled = true; }
            };
            list.ColumnClick += delegate(object s, ColumnClickEventArgs e) { SortBy(e.Column); };
            list.SelectedIndexChanged += delegate(object s, EventArgs e) { UpdateStatus(); };
            BuildColumns();
            BuildListMenu();

            lblEmpty = new Label();
            lblEmpty.Font = T.BaseFont;
            lblEmpty.ForeColor = T.SubText;
            lblEmpty.BackColor = T.Window;
            lblEmpty.TextAlign = ContentAlignment.MiddleCenter;
            lblEmpty.Visible = true;

            contentPanel.Controls.Add(lblEmpty);
            contentPanel.Controls.Add(list);
            contentPanel.Controls.Add(listHeader);

            // ================= 底部正在播放栏 =================
            nowBar = new Panel();
            nowBar.Dock = DockStyle.Bottom;
            nowBar.Height = S(88);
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
            lblInfo.Text = "双击列表中的歌曲开始播放";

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
            seekBar.KnobOnHover = true;
            seekBar.DragStarted += delegate(object s, EventArgs e) { seeking = true; };
            seekBar.DragFinished += delegate(object s, EventArgs e) { SeekTo(seekBar.Value / 1000.0); seeking = false; };
            seekBar.UserChanged += delegate(object s, EventArgs e)
            {
                if (!seeking) SeekTo(seekBar.Value / 1000.0);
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
            volBar.UserChanged += delegate(object s, EventArgs e)
            {
                engine.Volume = volBar.Value;
                settings.Volume = volBar.Value;
                lblVolume.Text = volBar.Value + "%";
            };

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
            b.Text = glyph;
            b.Font = T.IconFontSized(Math.Max(9f, size * 0.36f));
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
            listMenu.Items.Add("立即播放并设为当前", null, delegate(object s, EventArgs e) { PlaySelected(); });
            listMenu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem addTo = new ToolStripMenuItem("添加到歌单");
            addTo.DropDownOpening += delegate(object s, EventArgs e) { BuildAddToPlaylistMenu(addTo); };
            listMenu.Items.Add(addTo);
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
            listMenu.Items.Add("导入播放列表 (m3u)", null, delegate(object s, EventArgs e) { ImportPlaylist(); });
            listMenu.Items.Add("导出播放列表 (m3u)", null, delegate(object s, EventArgs e) { ExportPlaylist(); });
            listMenu.Opening += delegate(object s, System.ComponentModel.CancelEventArgs e)
            {
                bool inPlaylist = (activePaths != null);
                removeFromPl.Visible = inPlaylist;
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
            bool wantCompact = ClientSize.Width < S(960);
            int sideW = wantCompact ? S(56) : S(232);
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
            SetHeight(headerBar, 54);
            SetHeight(nowBar, 88);
            SetHeight(statusBar, 24);
            SetHeight(listHeader, 56);
            try
            {
                if (list.SmallImageList != null && list.SmallImageList.ImageSize.Height != S(27))
                {
                    list.SmallImageList.ImageSize = new Size(1, S(27));
                    list.Invalidate();
                }
            }
            catch { }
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

            int mark = S(26);
            if (brandBadge.Width != mark) brandBadge.Size = new Size(mark, mark);
            brandBadge.Location = new Point(pad, (h - mark) / 2);

            int tx = brandBadge.Right + S(10);
            if (lblAppName.Left != tx) lblAppName.Location = new Point(tx, S(8));
            lblAppName.Size = new Size(S(150), S(24));
            lblAppSub.Location = new Point(tx + S(1), S(31));
            lblAppSub.Size = new Size(S(160), S(14));
            lblAppSub.Visible = h >= S(50);

            SizeSize(btnLyrics, 56, 28);
            SizeSize(btnMiniToggle, 32, 32);
            SizeSize(btnSettings, 32, 32);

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
                searchPanel.Size = new Size(w, S(32));
                searchPanel.Location = new Point(right - w, (h - S(32)) / 2);
                lblSearchIcon.Location = new Point(S(10), (S(32) - S(18)) / 2);
                lblSearchIcon.Size = new Size(S(18), S(18));
                bool hasText = txtSearch.Text.Length > 0;
                btnSearchClear.Visible = hasText;
                btnSearchClear.Size = new Size(S(18), S(18));
                btnSearchClear.Location = new Point(w - S(26), (S(32) - S(18)) / 2);
                txtSearch.Width = Math.Max(S(50), w - S(44) - (hasText ? S(22) : 0));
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
            btnNewPlaylist.Visible = !compactSidebar;
            if (!compactSidebar)
            {
                int plusSize = S(24);
                lblPlaylistTitle.Location = new Point(pad + S(4), y);
                lblPlaylistTitle.Size = new Size(Math.Max(S(40), contentW - plusSize - S(6)), capH);
                btnNewPlaylist.Size = new Size(plusSize, plusSize);
                btnNewPlaylist.Location = new Point(w - pad - plusSize, y + (capH - plusSize) / 2);
                y += Math.Max(capH, plusSize) + S(4);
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

        void LayoutContent()
        {
            int pad = S(16);
            int btnW = S(32), gap = S(4);
            int minTitle = S(150);

            // 宽度不够时逐级收起次要按钮，保证标题不被挤压
            int avail = listHeader.Width - pad * 2;
            bool showOptional = avail - 8 * btnW - 7 * gap >= minTitle;   // 全部按钮
            bool showMedium = avail - 5 * btnW - 4 * gap >= minTitle;     // 添加 / 重新读取 / 移除 / 清空
            bool showSmall = avail - 3 * btnW - 2 * gap >= minTitle;      // 添加文件夹 / 添加文件 / 移除

            List<FlatButton> acts = new List<FlatButton>();
            acts.Add(btnAddFolder);
            acts.Add(btnAddFiles);
            if (showOptional) { acts.Add(btnImport); acts.Add(btnExport); acts.Add(btnSortShuffle); }
            if (showMedium) acts.Add(btnRescan);
            if (showSmall) acts.Add(btnRemove);
            if (showMedium) acts.Add(btnClear);

            btnImport.Visible = showOptional;
            btnExport.Visible = showOptional;
            btnSortShuffle.Visible = showOptional;
            btnRescan.Visible = showMedium;
            btnRemove.Visible = showSmall;
            btnClear.Visible = showMedium;

            int actionsW = acts.Count * btnW + (acts.Count - 1) * gap;
            int actionsH = S(32);
            listActions.Size = new Size(actionsW, actionsH);
            listActions.Location = new Point(Math.Max(pad, listHeader.Width - pad - actionsW), S(12));
            for (int i = 0; i < acts.Count; i++)
            {
                SizeSize(acts[i], 32, 32);
                acts[i].Location = new Point(i * (btnW + gap), 0);
            }

            int titleW = Math.Max(S(80), listActions.Left - pad - S(12));
            lblListTitle.Location = new Point(pad, S(8));
            lblListTitle.Size = new Size(titleW, S(24));
            lblListMeta.Location = new Point(pad, S(32));
            lblListMeta.Size = new Size(titleW, S(16));
            if (lblEmpty != null && list != null) lblEmpty.Bounds = list.Bounds;
        }

        void LayoutNowBar()
        {
            int h = nowBar.Height;
            int pad = S(14);
            int cy = h / 2;

            int cs = S(64);
            if (cover.Width != cs) cover.Size = new Size(cs, cs);
            cover.Location = new Point(pad, (h - cs) / 2);

            int infoX = cover.Right + S(12);

            SizeSize(btnMode, 32, 32);
            SizeSize(btnMute, 32, 32);
            bool showVol = nowBar.Width >= S(980);
            btnMute.Visible = showVol;
            volBar.Visible = showVol;
            lblVolume.Visible = showVol;

            int right = nowBar.Width - pad;
            if (showVol)
            {
                int volW = Math.Max(S(38), TextRenderer.MeasureText("100%", lblVolume.Font).Width + S(6));
                lblVolume.Size = new Size(volW, S(20));
                lblVolume.Location = new Point(right - lblVolume.Width, cy - S(10));
                right = lblVolume.Left - S(8);
                volBar.Size = new Size(S(96), S(22));
                volBar.Location = new Point(right - volBar.Width, cy - S(11));
                right = volBar.Left - S(8);
                btnMute.Location = new Point(right - btnMute.Width, cy - S(16));
                right = btnMute.Left - S(10);
            }
            btnMode.Location = new Point(right - btnMode.Width, cy - S(16));
            right = btnMode.Left - S(10);

            // 时长可能是 "1:23:45"，按实际文字宽度留足空间，避免显示不全
            int timeW = Math.Max(S(46), TextRenderer.MeasureText("00:00:00", lblDur.Font).Width + S(8));
            lblDur.Size = new Size(timeW, S(18));
            lblDur.Location = new Point(right - lblDur.Width, cy - S(9));
            int seekRight = lblDur.Left - S(4);

            SizeSize(btnPrev, 34, 34);
            SizeSize(btnPlay, 46, 46);
            SizeSize(btnNext, 34, 34);
            SizeSize(btnStop, 30, 30);
            btnPlay.Radius = S(23);
            btnPrev.Radius = S(17);
            btnNext.Radius = S(17);
            btnStop.Radius = S(15);

            int infoW = Math.Max(S(110), Math.Min(S(240), nowBar.Width - S(700)));
            lblTitle.Location = new Point(infoX, cy - S(23));
            lblTitle.Size = new Size(infoW, S(24));
            lblInfo.Location = new Point(infoX, cy + S(3));
            lblInfo.Size = new Size(infoW, S(18));

            int bx = infoX + infoW + S(14);
            btnPrev.Location = new Point(bx, cy - btnPrev.Height / 2); bx += btnPrev.Width + S(4);
            btnPlay.Location = new Point(bx, cy - btnPlay.Height / 2); bx += btnPlay.Width + S(4);
            btnNext.Location = new Point(bx, cy - btnNext.Height / 2); bx += btnNext.Width + S(6);
            btnStop.Location = new Point(bx, cy - btnStop.Height / 2); bx += btnStop.Width + S(12);

            lblPos.Size = new Size(timeW, S(18));
            lblPos.Location = new Point(bx, cy - S(9));
            int seekLeft = lblPos.Right + S(6);
            int seekW = seekRight - seekLeft;

            bool showSeek = seekW >= S(60);
            btnStop.Visible = seekW >= S(80);
            seekBar.Visible = showSeek;
            lblPos.Visible = showSeek || seekW >= 0;
            lblDur.Visible = true;
            if (seekBar.Visible)
            {
                seekBar.Location = new Point(seekLeft, cy - S(11));
                seekBar.Size = new Size(seekW, S(22));
            }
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
        void FitColumns()
        {
            if (list == null || list.Columns.Count < 9) return;
            int avail = list.ClientSize.Width;
            if (avail <= 0) return;
            double[] weight = new double[] { 44, 260, 150, 150, 70, 58, 78, 78, 300 };
            int[] min = new int[] { S(34), S(120), S(72), S(70), S(58), S(42), S(58), S(58), S(90) };
            double totalW = 0;
            int sumMin = 0;
            for (int i = 0; i < 9; i++) { totalW += weight[i]; sumMin += min[i]; }
            int extra = avail - sumMin;
            if (extra < 0) extra = 0;

            int[] want = new int[9];
            int used = 0;
            for (int i = 0; i < 9; i++)
            {
                int v = min[i] + (int)Math.Round(extra * (weight[i] / totalW));
                if (i == 8) v = Math.Max(min[i], avail - used);
                want[i] = v;
                used += v;
            }

            bool changed = false;
            for (int i = 0; i < 9; i++) if (list.Columns[i].Width != want[i]) { changed = true; break; }
            if (changed)
            {
                for (int i = 0; i < 9; i++) list.Columns[i].Width = want[i];
            }
            list.SortColumnIndex = sortColumn <= 0 ? -1 : sortColumn;
            list.SortAscending = sortAsc;
        }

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
            btnMode.Text = T.ModeGlyph(settings.PlayMode);
            tips.SetToolTip(btnMode, "播放模式：" + Playlist.ModeName(settings.PlayMode) + " (Ctrl+M)");
            tips.SetToolTip(btnMute, "音量：" + settings.Volume + "%");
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
        void StartScan()
        {
            if (scanning)
            {
                scanCancel = true;
                return;
            }
            if (settings.Folders.Count == 0)
            {
                MessageBox.Show(this, "请先在左侧「添加文件夹」中添加音乐文件夹，或把文件夹直接拖进窗口。", "提示",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            scanCancel = false;
            scanning = true;
            SetStatus("正在扫描音乐文件…", TimeSpan.Zero);
            UpdateEmptyState();
            DateTime t0 = DateTime.Now;

            Thread th = new Thread(delegate()
            {
                List<Track> mine = new List<Track>();
                try
                {
                    List<string> files = Library.CollectFiles(settings.Folders, settings, delegate() { return scanCancel; },
                        delegate(string dir) { PostText("正在扫描：" + dir); });

                    // 第一阶段：先把文件加入列表（不含标签），界面立刻有内容
                    List<Track> batch = new List<Track>(256);
                    for (int i = 0; i < files.Count; i++)
                    {
                        if (scanCancel) break;
                        Track t = Library.MakeTrack(files[i]);
                        mine.Add(t);
                        batch.Add(t);
                        if (batch.Count >= 200)
                        {
                            List<Track> b2 = batch;
                            batch = new List<Track>(256);
                            PostTracks(b2);
                        }
                    }
                    if (batch.Count > 0) PostTracks(batch);

                    int total = mine.Count;
                    PostText("正在读取音乐信息… 0/" + total);

                    // 第二阶段：逐个读取标签（只读文件头，不加载整首音乐）
                    int done = 0;
                    int lastUi = 0;
                    for (int i = 0; i < mine.Count; i++)
                    {
                        if (scanCancel) break;
                        Track t = mine[i];
                        Library.FillTags(t, settings.UseCache ? cache : null, settings);
                        done++;
                        if (done % 20 == 0)
                        {
                            int now = Environment.TickCount;
                            if (now - lastUi >= 150)
                            {
                                lastUi = now;
                                int d0 = done;
                                PostStatus(string.Format("正在读取音乐信息… {0}/{1}", d0, total));
                            }
                        }
                    }
                    try { if (cache != null) cache.Save(cachePath); } catch { }
                    PostFinish(mine.Count, t0);
                }
                catch (Exception ex)
                {
                    string msg = ex.Message;
                    PostText("扫描出错：" + msg);
                    PostFinish(-1, t0);
                }
            });
            th.IsBackground = true;
            th.SetApartmentState(ApartmentState.STA);
            th.Start();
        }

        void PostTracks(List<Track> batch)
        {
            try { BeginInvoke((MethodInvoker)delegate { AddTracks(batch); }); } catch { }
        }

        void PostText(string text)
        {
            try { BeginInvoke((MethodInvoker)delegate { SetStatus(text, TimeSpan.Zero); }); } catch { }
        }

        void PostStatus(string text)
        {
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    SetStatus(text, TimeSpan.Zero);
                    list.Invalidate();
                    UpdateStatus();
                });
            }
            catch { }
        }

        void PostFinish(int total, DateTime t0)
        {
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    scanning = false;
                    if (sortColumn > 0) ApplySort();
                    if (total >= 0) SetStatus(string.Format("扫描完成：{0} 首，用时 {1:0.0} 秒", total, (DateTime.Now - t0).TotalSeconds));
                    statsDirty = true;
                    list.Invalidate();
                    UpdateStatus();
                    UpdateEmptyState();
                    SaveLibraryNow();          // 扫描完成后立即写入曲库文件
                });
            }
            catch { }
        }

        // ================= 去重：同一路径，或「标题+艺术家+大小」相同的都算重复 =================
        static string DupKey(Track t)
        {
            if (t == null) return null;
            string title = (t.Title ?? "").Trim();
            if (title.Length == 0) return null;
            return title.ToLowerInvariant() + "|" + (t.Artist ?? "").Trim().ToLowerInvariant() + "|" + t.Size;
        }

        void RememberTrack(Track t)
        {
            if (t == null) return;
            if (!string.IsNullOrEmpty(t.Path)) knownPaths.Add(t.Path);
            string k = DupKey(t);
            if (k != null)
            {
                int c;
                knownKeys.TryGetValue(k, out c);
                knownKeys[k] = c + 1;
            }
        }

        void ForgetTrack(Track t)
        {
            if (t == null) return;
            if (!string.IsNullOrEmpty(t.Path)) knownPaths.Remove(t.Path);
            string k = DupKey(t);
            if (k == null) return;
            int c;
            if (knownKeys.TryGetValue(k, out c))
            {
                if (c <= 1) knownKeys.Remove(k);
                else knownKeys[k] = c - 1;
            }
        }

        void RebuildKnownIndex()
        {
            knownPaths.Clear();
            knownKeys.Clear();
            for (int i = 0; i < allTracks.Count; i++) RememberTrack(allTracks[i]);
        }

        bool IsDuplicate(Track t)
        {
            if (t == null) return true;
            if (!string.IsNullOrEmpty(t.Path) && knownPaths.Contains(t.Path)) return true;
            string k = DupKey(t);
            return k != null && knownKeys.ContainsKey(k);
        }

        // 返回被跳过的重复数量，方便调用方提示
        int AddTracks(List<Track> batch)
        {
            if (batch == null || batch.Count == 0) return 0;
            List<Track> unique = new List<Track>(batch.Count);
            int skipped = 0;
            for (int i = 0; i < batch.Count; i++)
            {
                Track t = batch[i];
                if (IsDuplicate(t)) { skipped++; continue; }
                unique.Add(t);
                RememberTrack(t);
            }
            if (unique.Count == 0)
            {
                if (skipped > 0) SetStatus(string.Format("已跳过 {0} 首重复歌曲", skipped));
                return skipped;
            }

            allTracks.AddRange(unique);
            string q = txtSearch.Text.Trim();
            HashSet<string> set = activePaths;
            for (int i = 0; i < unique.Count; i++)
            {
                Track t = unique[i];
                if (set != null && !set.Contains(t.Path)) continue;
                if (q.Length == 0 || Matches(t, q)) view.Add(t);
            }
            if (!ReferenceEquals(playlist.Tracks, view)) playlist.Tracks = view;
            SetVirtualSize(view.Count);
            statsDirty = true;
            list.Invalidate();
            UpdateStatus();
            UpdateEmptyState();
            if (skipped > 0) SetStatus(string.Format("已跳过 {0} 首重复歌曲", skipped));
            return skipped;
        }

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

        // 视图 = （当前歌单 ∩ 曲库）∩ 搜索关键词
        void ApplyFilter()
        {
            try
            {
                string q = txtSearch.Text.Trim();
                HashSet<string> set = activePaths;
                List<Track> nv = new List<Track>(set == null && q.Length == 0 ? allTracks.Count : Math.Min(allTracks.Count, 4096));
                for (int i = 0; i < allTracks.Count; i++)
                {
                    Track t = allTracks[i];
                    if (set != null && !set.Contains(t.Path)) continue;
                    if (q.Length > 0 && !Matches(t, q)) continue;
                    nv.Add(t);
                }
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
            }
            catch { }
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
            view.Sort(Library.Comparer(sortColumn, sortAsc));
            SyncPlaylist();
            list.Invalidate();
        }

        void SortBy(int col)
        {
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

        void UpdateEmptyState()
        {
            if (lblEmpty == null) return;
            bool empty = (view.Count == 0);
            if (lblEmpty.Visible != empty)
            {
                lblEmpty.Visible = empty;
                if (empty) lblEmpty.BringToFront();
            }
            if (!empty) return;
            if (scanning) lblEmpty.Text = "正在扫描音乐…";
            else if (txtSearch.Text.Trim().Length > 0) lblEmpty.Text = "没有匹配的歌曲\r\n换个关键词，或点搜索框右侧的 × 清空搜索";
            else if (activePaths != null) lblEmpty.Text = "这个歌单里还没有歌曲\r\n在列表里右键歌曲 →「添加到歌单」即可加入";
            else lblEmpty.Text = "还没有添加音乐\r\n点击右上角「添加文件夹」，或把文件夹 / 文件直接拖进窗口";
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
            FolderBrowserDialog d = new FolderBrowserDialog();
            d.Description = "选择音乐文件夹（会自动扫描其中的音乐文件）";
            if (d.ShowDialog(this) == DialogResult.OK)
            {
                if (!settings.Folders.Contains(d.SelectedPath))
                {
                    settings.Folders.Add(d.SelectedPath);
                    settings.Save(configPath);
                }
                StartScan();
            }
        }

        void AddFiles()
        {
            OpenFileDialog d = new OpenFileDialog();
            d.Multiselect = true;
            d.Filter = "音频文件|*.mp3;*.wav;*.wma;*.flac;*.m4a;*.aac;*.ogg;*.oga;*.opus;*.aif;*.aiff;*.ape;*.wv;*.mp4;*.mka|所有文件|*.*";
            if (d.ShowDialog(this) == DialogResult.OK)
            {
                List<Track> batch = new List<Track>();
                foreach (string f in d.FileNames)
                {
                    Track t = Library.MakeTrack(f);
                    Library.FillTags(t, settings.UseCache ? cache : null, settings);
                    batch.Add(t);
                }
                int skipped = AddTracks(batch);
                if (settings.SortColumn > 0) ApplySort();
                SetStatus(skipped > 0
                    ? string.Format("已添加 {0} 个文件，跳过 {1} 首重复", batch.Count - skipped, skipped)
                    : string.Format("已添加 {0} 个文件", batch.Count));
            }
        }

        // 在歌单里按 Delete 只把歌曲移出歌单，在曲库里才是彻底移除
        void RemoveSelected()
        {
            if (list.SelectedIndices.Count == 0) return;
            if (activePaths != null) { RemoveSelectedFromPlaylist(); return; }
            RemoveFromLibrary();
        }

        void RemoveFromLibrary()
        {
            if (list.SelectedIndices.Count == 0) return;
            HashSet<Track> removed = new HashSet<Track>();
            foreach (int i in list.SelectedIndices)
                if (i >= 0 && i < view.Count) removed.Add(view[i]);
            if (removed.Count == 0) return;

            foreach (Track t in removed) ForgetTrack(t);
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
            if (allTracks.Count == 0) return;
            if (MessageBox.Show(this, "确定清空当前播放列表吗？（不会删除磁盘文件）", "清空列表",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            playlist.StopAfterCurrent = false;
            engine.Stop();
            engine.Unload();
            allTracks.Clear();
            view.Clear();
            playlist.Clear();
            knownPaths.Clear();
            knownKeys.Clear();
            playingTrack = null;
            list.PlayingIndex = -1;
            SetVirtualSize(0);
            list.Invalidate();
            lblTitle.Text = "未在播放";
            lblInfo.Text = "双击列表中的歌曲开始播放";
            lblDur.Text = "00:00";
            lblPos.Text = "00:00";
            seekBar.Value = 0;
            Text = "轻音播放器  -  Light Music Player";
            SetCover(null, "");
            statsDirty = true;
            UpdateStatus();
            UpdateEmptyState();
            SetStatus("列表已清空");
        }

        void ShuffleList()
        {
            if (view.Count == 0) return;
            playlist.Tracks = view;
            playlist.ShuffleAll();
            SyncPlaylist();
            playlist.ResetHistory();
            SetVirtualSize(view.Count);
            list.Invalidate();
            SetStatus("已随机打乱列表顺序");
        }

        void ImportPlaylist()
        {
            OpenFileDialog d = new OpenFileDialog();
            d.Filter = "播放列表 (*.m3u;*.m3u8)|*.m3u;*.m3u8|所有文件|*.*";
            if (d.ShowDialog(this) != DialogResult.OK) return;
            List<string> files = Playlist.ImportM3U(d.FileName);
            List<Track> batch = new List<Track>();
            foreach (string f in files)
            {
                Track t = Library.MakeTrack(f);
                Library.FillTags(t, settings.UseCache ? cache : null, settings);
                batch.Add(t);
            }
            int skipped = AddTracks(batch);
            SetStatus(skipped > 0
                ? string.Format("已导入 {0} 首，跳过 {1} 首重复", batch.Count - skipped, skipped)
                : string.Format("已导入 {0} 首", batch.Count));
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

        void PlayAt(int index)
        {
            if (index < 0 || index >= view.Count) return;
            Track t = view[index];
            playingTrack = t;
            playlist.Tracks = view;
            playlist.Current = index;
            list.PlayingIndex = index;
            engine.Volume = settings.Volume;
            engine.PlayTrack(t.Path, 0);
            list.EnsureVisible(index);
            list.Invalidate();
            UpdateNowPlayingUI(t);
            SaveStateSoon();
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
                    int idx = (list.SelectedIndices.Count > 0) ? list.SelectedIndices[0] : 0;
                    PlayAt(idx);
                }
                return;
            }
            engine.Toggle();
            UpdatePlayButton();
        }

        void StopPlay()
        {
            engine.Stop();
            seekBar.Value = 0;
            UpdatePlayButton();
        }

        void NextTrack(bool auto)
        {
            int n = -1;
            if (auto)
            {
                if (playlist.StopAfterCurrent) { StopPlay(); return; }
            }
            n = playlist.NextIndex(auto);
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
            btnMode.Text = T.ModeGlyph(settings.PlayMode);
            tips.SetToolTip(btnMode, "播放模式：" + Playlist.ModeName(settings.PlayMode) + " (Ctrl+M)");
            SetStatus("播放模式：" + Playlist.ModeName(settings.PlayMode));
            UpdateStatus();
            settings.Save(configPath);
        }

        bool muted = false;
        int volumeBeforeMute = 0;

        void ToggleMute()
        {
            if (!muted)
            {
                volumeBeforeMute = settings.Volume;
                engine.Volume = 0;
                muted = true;
                btnMute.Text = Glyphs.Mute;
                lblVolume.Text = "静音";
            }
            else
            {
                muted = false;
                engine.Volume = volumeBeforeMute;
                settings.Volume = volumeBeforeMute;
                volBar.Value = settings.Volume;
                btnMute.Text = Glyphs.Volume;
                lblVolume.Text = settings.Volume + "%";
            }
        }

        void SeekTo(double ratio)
        {
            long dur = engine.DurationMs;
            if (dur <= 0) dur = (playlist.CurrentTrack != null) ? (long)(playlist.CurrentTrack.Duration * 1000) : 0;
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

            if (engine.HasTrack && !seeking)
            {
                long dur = engine.DurationMs;
                long pos = engine.PositionMs;
                if (dur <= 0 && playingTrack != null)
                {
                    long meta = (long)(playingTrack.Duration * 1000);
                    if (meta > 0) dur = meta;
                }
                if (dur > 0)
                {
                    int v = (int)Math.Max(0, Math.Min(1000, pos * 1000 / dur));
                    seekBar.Value = v;
                }
                string posText = Library.FormatDuration(pos / 1000.0);
                if (lblPos.Text != posText) lblPos.Text = posText;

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
                        if (lblDur.Text == "--:--" || wrong) lblDur.Text = Library.FormatDuration(engineSec);
                    }
                }
                else if (lblDur.Text == "--:--" && dur > 0)
                {
                    lblDur.Text = Library.FormatDuration(dur / 1000.0);
                }
            }

            UpdateStatus();
        }

        void OnTrackOpened(string path)
        {
            Track t = playingTrack;
            if (t == null || !string.Equals(t.Path, path, StringComparison.OrdinalIgnoreCase))
            {
                t = null;
                for (int i = 0; i < view.Count; i++)
                {
                    if (string.Equals(view[i].Path, path, StringComparison.OrdinalIgnoreCase)) { t = view[i]; break; }
                }
            }
            if (t != null) UpdateNowPlayingUI(t);
            UpdatePlayButton();
            UpdateStatus();
        }

        void OnTrackEnded()
        {
            if (playlist.Mode == "repeatOne") { PlayAt(playlist.Current); return; }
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
            btnPlay.Text = playing ? Glyphs.Pause : Glyphs.Play;
        }

        void UpdateTimeLabels()
        {
            long dur = engine.DurationMs;
            if (dur > 0)
            {
                int v = (int)Math.Max(0, Math.Min(1000, engine.PositionMs * 1000 / dur));
                seekBar.Value = v;
            }
            lblPos.Text = Library.FormatDuration(engine.PositionMs / 1000.0);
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
                title = act.Name;
                int missing = act.Paths.Count - view.Count;
                if (searching)
                    meta = string.Format("歌单内筛选 {0} 首 · {1}", view.Count, Library.FormatDuration(viewDuration));
                else
                {
                    meta = string.Format("歌单 {0} 首 · {1}", view.Count, Library.FormatDuration(viewDuration));
                    if (missing > 0) meta += string.Format("（{0} 首不在当前曲库）", missing);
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

            string mid = "引擎：" + (engine != null && engine.BackendName != "" ? engine.BackendName : "待命")
                       + "   ·   模式：" + Playlist.ModeName(settings.PlayMode);
            if (lblStatusMid.Text != mid) lblStatusMid.Text = mid;

            string right = "";
            if (scanning) right = "扫描中…";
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
                if (keyData == Keys.Space && !txtSearch.Focused) { TogglePlay(); return true; }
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
                if (keyData == Keys.Delete && !txtSearch.Focused) { RemoveSelected(); return true; }
                if (keyData == Keys.Left && !txtSearch.Focused) { SeekRelative(-settings.SeekStep); return true; }
                if (keyData == Keys.Right && !txtSearch.Focused) { SeekRelative(settings.SeekStep); return true; }
                if (keyData == (Keys.Control | Keys.A) && !txtSearch.Focused) { list.Focus(); return true; }
            }
            catch { }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void SetVolume(int v)
        {
            settings.Volume = Settings.Clamp(v, 0, 100);
            engine.Volume = settings.Volume;
            volBar.Value = settings.Volume;
            muted = false;
            btnMute.Text = Glyphs.Volume;
            lblVolume.Text = settings.Volume + "%";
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
            if (items == null || items.Length == 0) return;
            List<Track> batch = new List<Track>();
            foreach (string it in items)
            {
                if (Directory.Exists(it))
                {
                    List<string> files = Library.CollectFiles(new List<string>(new string[] { it }), settings, null, null);
                    foreach (string f in files)
                    {
                        Track t = Library.MakeTrack(f);
                        Library.FillTags(t, settings.UseCache ? cache : null, settings);
                        batch.Add(t);
                    }
                }
                else if (File.Exists(it))
                {
                    Track t = Library.MakeTrack(it);
                    Library.FillTags(t, settings.UseCache ? cache : null, settings);
                    batch.Add(t);
                }
            }
            if (batch.Count > 0)
            {
                int skipped = AddTracks(batch);
                SetStatus(skipped > 0
                    ? string.Format("已添加 {0} 首，跳过 {1} 首重复", batch.Count - skipped, skipped)
                    : string.Format("已添加 {0} 首", batch.Count));
            }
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
            string oldLibraryFile = settings.ResolveLibraryFile();
            SettingsForm f = new SettingsForm(settings, cache);
            if (f.ShowDialog(this) == DialogResult.OK)
            {
                Theme before = T;
                bool themeChanged = (before.Name != settings.Theme);
                T = Theme.Create(settings.Theme);
                playlist.Mode = settings.PlayMode;
                playlist.HistoryLength = settings.HistoryLength;
                playlist.StopAfterCurrent = settings.StopAfterCurrent;
                engine.Volume = settings.Volume;
                volBar.Value = settings.Volume;
                lblVolume.Text = settings.Volume + "%";
                btnMode.Text = T.ModeGlyph(settings.PlayMode);
                btnMode.Font = T.IconFontSized(12f);

                // 歌单文件位置可能变了：重新读取并刷新侧边栏
                string newPlFile = settings.ResolvePlaylistFile();
                LoadPlaylistsFromStore();
                if (settings.FindPlaylist(activePlaylistName) == null) activePlaylistName = "";
                settings.ActivePlaylist = activePlaylistName;
                ApplyLyricsDirs();
                RefreshActivePaths();
                RebuildPlaylistNav();
                ApplyFilter();

                SavePlaylists();
                settings.Save(configPath);

                // 曲库文件位置变了：已有内容就加载它，否则把当前曲库写过去
                string newLibFile = settings.ResolveLibraryFile();
                if (!string.Equals(newLibFile, oldLibraryFile, StringComparison.OrdinalIgnoreCase))
                {
                    List<LibraryEntry> existing = LibraryStore.Load(newLibFile);
                    if (existing.Count > 0) RestoreLibraryFrom(existing);
                    else SaveLibraryNow();
                }
                SetStatus("歌单文件：" + newPlFile + "    曲库文件：" + newLibFile, TimeSpan.FromSeconds(10));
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
        void SaveStateSoon() { }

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
            settings.Volume = Settings.Clamp(v, 0, 100);
            if (engine != null) engine.Volume = settings.Volume;
            if (volBar != null) volBar.Value = settings.Volume;
            if (lblVolume != null) lblVolume.Text = settings.Volume + "%";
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
            if (miniMode)
            {
                // 迷你态只刷新显示；不再根据鼠标位置反复切换，避免窗口抖动/爆闪
                if (mini != null && !mini.IsDisposed) mini.RefreshFromHost();
                return;
            }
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
            BackColor = Color.FromArgb(24, 25, 29);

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
            btnLyrics.Text = on ? "歌词" : "歌词";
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

        void SaveState()
        {
            try
            {
                settings.WindowW = (int)Math.Round(Width * 96.0 / Sf);
                settings.WindowH = (int)Math.Round(Height * 96.0 / Sf);
                settings.WindowX = (WindowState == FormWindowState.Normal) ? Left : settings.WindowX;
                settings.WindowY = (WindowState == FormWindowState.Normal) ? Top : settings.WindowY;
                settings.SortColumn = sortColumn;
                settings.SortAsc = sortAsc;
                settings.PlayMode = playlist.Mode;
                if (settings.RememberState)
                {
                    settings.LastTrack = playlist.CurrentTrack != null ? playlist.CurrentTrack.Path : "";
                    settings.LastPositionMs = engine != null ? engine.PositionMs : 0;
                }
                // 曲库（全部歌曲）单独写到自定义/默认位置，不再撑大 config.json
                SaveLibraryNow();
                settings.LastPlaylist = new List<string>();
                settings.Save(configPath);
                if (cache != null) cache.Save(cachePath);
            }
            catch { }
        }

        // 把「全部歌曲」写入曲库文件（含 SHA256，位置可在 设置 → 常规 自定义）
        void SaveLibraryNow()
        {
            try
            {
                List<LibraryEntry> list = new List<LibraryEntry>(allTracks.Count);
                for (int i = 0; i < allTracks.Count; i++)
                {
                    Track t = allTracks[i];
                    if (t == null || string.IsNullOrEmpty(t.Path)) continue;
                    LibraryEntry e = new LibraryEntry(t.Path);
                    e.Hash = t.Hash ?? "";
                    e.Size = t.Size;
                    e.MTime = t.MTime;
                    list.Add(e);
                }
                LibraryStore.Save(settings.ResolveLibraryFile(), list);
            }
            catch { }
        }

        // 读取曲库文件；旧版本存在 config.json 的 lastPlaylist 会被迁移过来
        List<LibraryEntry> LoadLibraryPaths()
        {
            List<LibraryEntry> entries = new List<LibraryEntry>();
            try { entries = LibraryStore.Load(settings.ResolveLibraryFile()); }
            catch { }
            if (entries.Count == 0 && settings.LastPlaylist.Count > 0)
            {
                for (int i = 0; i < settings.LastPlaylist.Count; i++)
                    entries.Add(new LibraryEntry(settings.LastPlaylist[i]));
                try
                {
                    LibraryStore.Save(settings.ResolveLibraryFile(), entries);
                    settings.LastPlaylist = new List<string>();
                    settings.Save(configPath);
                }
                catch { }
            }
            return entries;
        }

        // 恢复上次播放列表：读标签放到后台线程，窗口先出来，启动不再卡住
        void RestoreState()
        {
            if (!settings.RememberState) return;
            List<LibraryEntry> saved = LoadLibraryPaths();
            if (saved.Count == 0) return;
            // 保留旧文件里记录的 SHA256，重扫描时可直接复用
            Dictionary<string, string> savedHash = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < saved.Count; i++)
                if (!string.IsNullOrEmpty(saved[i].Hash)) savedHash[saved[i].Path] = saved[i].Hash;
            string[] paths = new string[saved.Count];
            for (int i = 0; i < saved.Count; i++) paths[i] = saved[i].Path;

            bool useCache = settings.UseCache;
            restorePending = true;
            UpdateEmptyState();
            IntPtr h = Handle;      // 提前建好窗口句柄，后台线程才能安全地 BeginInvoke
            if (h == IntPtr.Zero) restorePending = false;

            Thread th = new Thread(delegate()
            {
                List<Track> batch = new List<Track>();
                try
                {
                    // 只恢复一部分，保证启动速度；从上次播放的歌曲附近开始，避免它被裁掉
                    int limit = Math.Min(paths.Length, 5000);
                    int start = 0;
                    if (paths.Length > limit)
                    {
                        for (int i = 0; i < paths.Length; i++)
                        {
                            if (string.Equals(paths[i], settings.LastTrack, StringComparison.OrdinalIgnoreCase))
                            {
                                start = Math.Max(0, Math.Min(i - limit / 2, paths.Length - limit));
                                break;
                            }
                        }
                    }
                    for (int i = start; i < paths.Length && batch.Count < limit; i++)
                    {
                        string p = paths[i];
                        try { if (!File.Exists(p)) continue; }
                        catch { continue; }
                        Track t = Library.MakeTrack(p);
                        Library.FillTags(t, useCache ? cache : null, settings);
                        string sh;
                        if (savedHash.TryGetValue(p, out sh)) t.Hash = sh;
                        batch.Add(t);
                    }
                }
                catch { }
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    try
                    {
                        BeginInvoke((MethodInvoker)delegate
                        {
                            restorePending = false;
                            ApplyRestored(batch);
                        });
                        return;
                    }
                    catch { Thread.Sleep(200); }
                }
                restorePending = false;
            });
            th.IsBackground = true;
            th.Start();
        }

        // 换曲库文件位置时：用新文件里的列表替换当前曲库（后台读标签，界面不卡）
        void RestoreLibraryFrom(List<LibraryEntry> entries)
        {
            if (entries == null || entries.Count == 0) return;
            string[] arr = new string[entries.Count];
            Dictionary<string, string> hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < entries.Count; i++)
            {
                arr[i] = entries[i].Path;
                if (!string.IsNullOrEmpty(entries[i].Hash)) hashes[entries[i].Path] = entries[i].Hash;
            }
            bool useCache = settings.UseCache;
            restorePending = true;
            UpdateEmptyState();
            IntPtr h = Handle;
            if (h == IntPtr.Zero) restorePending = false;

            Thread th = new Thread(delegate()
            {
                List<Track> batch = new List<Track>();
                try
                {
                    int limit = Math.Min(arr.Length, 20000);
                    for (int i = 0; i < limit; i++)
                    {
                        string p = arr[i];
                        try { if (!File.Exists(p)) continue; }
                        catch { continue; }
                        Track t = Library.MakeTrack(p);
                        Library.FillTags(t, useCache ? cache : null, settings);
                        string hh;
                        if (hashes.TryGetValue(p, out hh)) t.Hash = hh;
                        batch.Add(t);
                    }
                }
                catch { }
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    try
                    {
                        BeginInvoke((MethodInvoker)delegate
                        {
                            restorePending = false;
                            allTracks.Clear();
                            view.Clear();
                            knownPaths.Clear();
                            knownKeys.Clear();
                            playingTrack = null;
                            allTracks.AddRange(batch);
                            RebuildKnownIndex();
                            ApplyFilter();
                            SaveLibraryNow();
                            SetStatus(string.Format("已切换到新的曲库文件（{0} 首）", batch.Count));
                        });
                        return;
                    }
                    catch { Thread.Sleep(200); }
                }
                restorePending = false;
            });
            th.IsBackground = true;
            th.Start();
        }

        void ApplyRestored(List<Track> batch)
        {
            try
            {
                if (batch.Count > 0)
                {
                    allTracks.AddRange(batch);
                    RebuildKnownIndex();
                    // 按当前歌单与搜索条件生成视图，避免恢复后与侧边栏状态不一致
                    ApplyFilter();

                    Track cur = null;
                    for (int i = 0; i < view.Count; i++)
                    {
                        if (string.Equals(view[i].Path, settings.LastTrack, StringComparison.OrdinalIgnoreCase)) { cur = view[i]; break; }
                    }
                    playingTrack = cur;
                    SyncPlaylist();
                    SetVirtualSize(view.Count);
                    list.SortColumnIndex = sortColumn <= 0 ? -1 : sortColumn;
                    list.SortAscending = sortAsc;
                    statsDirty = true;
                    list.Invalidate();
                    UpdateStatus();
                    UpdateEmptyState();
                    SetStatus(string.Format("已恢复上次的播放列表（{0} 首）", view.Count));
                    if (cur != null) UpdateNowPlayingUI(cur);
                }
                if (allTracks.Count == 0 && settings.ScanOnStart && settings.Folders.Count > 0) StartScan();
            }
            catch { }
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
            try { if (engine != null) engine.Stop(); } catch { }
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