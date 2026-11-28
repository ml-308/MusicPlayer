using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MusicPlayer
{
    // ============ 桌面歌词浮窗（参考 Ever Play 的卡拉 OK 逐字高亮效果） ============
    // 支持：拖动移动、拖动四边/四角缩放、右键菜单（字号 / 锁定 / 隐藏 / 恢复大小）
    public class LyricsForm : Form
    {
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        const int GWL_EXSTYLE = -20;
        const int WS_EX_TRANSPARENT = 0x20;
        const int WS_EX_TOOLWINDOW = 0x80;
        const int WS_EX_NOACTIVATE = 0x08000000;

        const int EdgeLeft = 1, EdgeRight = 2, EdgeTop = 4, EdgeBottom = 8;

        Settings settings;
        Theme T;
        Func<long> position;
        Func<bool> playing;
        Track track;
        Lyrics lyrics = Lyrics.Empty;
        System.Windows.Forms.Timer timer;

        int idx = -1;
        float appear = 1f;
        long posBase;
        long posStamp;
        long lastDrawn = -1;
        bool locked;
        int Sf = 96;

        // 拖动 / 缩放状态
        bool dragging;
        bool resizing;
        int resizeEdge;
        Rectangle resizeRect;
        Point dragStart;
        Point winStart;
        Point resizeCursorStart;
        bool hovered;
        int customW, customH;      // 0 = 自动尺寸

        Font fontMain, fontTrans, fontNext;
        Bitmap bgCache;

        public event Action LockChanged;
        public event Action Hidden;
        public event Action PositionChanged;

        int S(int v) { return (int)Math.Round(v * (Sf / 96.0)); }

        public LyricsForm(Settings s, Func<long> posProvider, Func<bool> playingProvider)
        {
            settings = s;
            T = Theme.Create(s.Theme);
            position = posProvider;
            playing = playingProvider;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(18, 19, 22);
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                   | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            customW = settings.LyricsW > 0 ? settings.LyricsW : 0;
            customH = settings.LyricsH > 0 ? settings.LyricsH : 0;

            BuildFonts();
            ApplyOpacity();
            locked = settings.LyricsLocked;
            BuildContextMenu();
            ApplyGeometry();

            timer = new System.Windows.Forms.Timer();
            timer.Interval = 33;
            timer.Tick += delegate(object o, EventArgs e) { OnFrame(); };
            timer.Start();
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
                if (locked) cp.ExStyle |= WS_EX_TRANSPARENT;
                return cp;
            }
        }

        // 这首歌是否真的有歌词（迷你窗模式据此决定是否浮出歌词条）
        public bool HasLyrics
        {
            get { return lyrics != null && lyrics.Found && lyrics.Lines.Count > 0; }
        }

        public bool ResizedByUser { get { return customW > 0 && customH > 0; } }

        void BuildFonts()
        {
            int size = settings.LyricsFontSize;
            if (fontMain != null) fontMain.Dispose();
            if (fontTrans != null) fontTrans.Dispose();
            if (fontNext != null) fontNext.Dispose();
            fontMain = Theme.MakeFont("Microsoft YaHei UI", size, FontStyle.Bold);
            fontTrans = Theme.MakeFont("Microsoft YaHei UI", Math.Max(10f, size * 0.5f), FontStyle.Regular);
            fontNext = Theme.MakeFont("Microsoft YaHei UI", Math.Max(9f, size * 0.45f), FontStyle.Regular);
            RebuildBg();
        }

        void ApplyOpacity()
        {
            int v = Settings.Clamp(settings.LyricsOpacity, 25, 100);
            Opacity = v / 100.0;
        }

        int DetectDpi()
        {
            try
            {
                if (IsHandleCreated)
                {
                    using (Graphics g = CreateGraphics())
                    {
                        int d = (int)Math.Round(g.DpiX);
                        if (d >= 72 && d <= 480) return d;
                    }
                }
            }
            catch { }
            try { int d = DeviceDpi; if (d >= 72 && d <= 480) return d; } catch { }
            return 96;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyGeometry();
        }

        // 自动高度（按最坏情况：当前句 + 翻译 + 下一句）
        int ContentHeight()
        {
            return S(26) + fontMain.Height + S(6) + fontTrans.Height + S(6) + fontNext.Height + S(26);
        }

        int MinHeight() { return Math.Max(S(76), fontMain.Height + fontNext.Height + S(34)); }

        int MinWidth() { return S(280); }

        Rectangle HomeArea()
        {
            try
            {
                if (settings.LyricsX >= 0 && settings.LyricsY >= 0)
                    return Screen.FromPoint(new Point(settings.LyricsX, settings.LyricsY)).WorkingArea;
            }
            catch { }
            return Screen.PrimaryScreen.WorkingArea;
        }

        public void ApplyGeometry()
        {
            Sf = DetectDpi();
            if (Sf <= 0) Sf = 96;
            Rectangle wa = HomeArea();

            int defW = Math.Min(S(1080), wa.Width - S(120));
            if (defW < S(460)) defW = Math.Min(S(460), wa.Width - S(40));
            if (defW < MinWidth()) defW = MinWidth();

            int w = customW > 0 ? customW : defW;
            int h = customH > 0 ? customH : ContentHeight();
            w = Math.Max(MinWidth(), Math.Min(w, Math.Max(MinWidth(), wa.Width - S(20))));
            h = Math.Max(MinHeight(), Math.Min(h, Math.Max(MinHeight(), wa.Height - S(20))));
            Size = new Size(w, h);

            Point p;
            if (settings.LyricsX >= 0 && settings.LyricsY >= 0)
                p = new Point(settings.LyricsX, settings.LyricsY);
            else
                p = new Point(wa.Left + (wa.Width - w) / 2, wa.Bottom - h - S(90));

            Location = ClampToScreen(p, wa, new Size(w, h));
            RebuildBg();
        }

        static Point ClampToScreen(Point p, Rectangle wa, Size size)
        {
            if (p.X < wa.Left) p.X = wa.Left;
            if (p.Y < wa.Top) p.Y = wa.Top;
            if (p.X + size.Width > wa.Right) p.X = Math.Max(wa.Left, wa.Right - size.Width);
            if (p.Y + size.Height > wa.Bottom) p.Y = Math.Max(wa.Top, wa.Bottom - size.Height);
            return p;
        }

        public void ApplySettings()
        {
            // 设置页里可能改过尺寸（恢复到自动），这里同步一次
            customW = settings.LyricsW > 0 ? settings.LyricsW : 0;
            customH = settings.LyricsH > 0 ? settings.LyricsH : 0;
            BuildFonts();
            ApplyOpacity();
            ApplyGeometry();
            if (locked != settings.LyricsLocked) SetLocked(settings.LyricsLocked);
            Invalidate();
        }

        // 恢复默认（自动）尺寸
        public void ResetSize()
        {
            customW = 0;
            customH = 0;
            settings.LyricsW = 0;
            settings.LyricsH = 0;
            ApplyGeometry();
            if (PositionChanged != null) PositionChanged();
        }

        // 避免与迷你窗重叠，并保证整条歌词在屏幕内
        public void PlaceSafely(Rectangle avoid)
        {
            if (!IsHandleCreated) return;
            Rectangle wa = Screen.FromRectangle(Bounds).WorkingArea;
            Rectangle r = Bounds;
            bool moved = false;

            if (!avoid.IsEmpty && r.IntersectsWith(avoid))
            {
                // 依次尝试：屏幕下方居中、屏幕上方居中、左侧居中、右侧居中
                Rectangle[] cands = new Rectangle[] {
                    new Rectangle(wa.Left + (wa.Width - Width) / 2, wa.Bottom - Height - S(80), Width, Height),
                    new Rectangle(wa.Left + (wa.Width - Width) / 2, wa.Top + S(40), Width, Height),
                    new Rectangle(wa.Left + S(40), wa.Top + (wa.Height - Height) / 2, Width, Height),
                    new Rectangle(wa.Right - Width - S(40), wa.Top + (wa.Height - Height) / 2, Width, Height)
                };
                bool placed = false;
                for (int i = 0; i < cands.Length; i++)
                {
                    if (!cands[i].IntersectsWith(avoid)) { r = cands[i]; placed = true; break; }
                }
                if (!placed) r = new Rectangle(wa.Left + (wa.Width - Width) / 2, wa.Bottom - Height - S(8), Width, Height);
                moved = true;
            }

            Point clamped = ClampToScreen(r.Location, wa, Size);
            if (!moved && clamped != r.Location) moved = true;
            if (moved)
            {
                Location = clamped;
                settings.LyricsX = Left;
                settings.LyricsY = Top;
                if (PositionChanged != null) PositionChanged();
            }
        }

        void RebuildBg()
        {
            if (Width <= 0 || Height <= 0) return;
            if (bgCache != null) bgCache.Dispose();
            bgCache = new Bitmap(Width, Height);
            using (Graphics g = Graphics.FromImage(bgCache))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (LinearGradientBrush b = new LinearGradientBrush(
                    new Rectangle(0, 0, Width, Height),
                    Color.FromArgb(255, 34, 36, 43), Color.FromArgb(255, 15, 16, 20), 90f))
                {
                    g.FillRectangle(b, ClientRectangle);
                }
                using (Pen p = new Pen(Color.FromArgb(46, 255, 255, 255), 1))
                    g.DrawLine(p, S(22), 1, Width - S(22), 1);
            }
            using (GraphicsPath path = Rounded(new Rectangle(0, 0, Width, Height), S(16)))
            {
                Region = new Region(path);
            }
        }

        static GraphicsPath Rounded(Rectangle r, int radius)
        {
            GraphicsPath p = new GraphicsPath();
            if (radius <= 1) { p.AddRectangle(r); return p; }
            int d = radius * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        void BuildContextMenu()
        {
            ContextMenuStrip m = new ContextMenuStrip();
            m.BackColor = Color.FromArgb(40, 42, 48);
            m.ForeColor = Color.FromArgb(232, 234, 237);
            m.Font = T.BaseFont;
            m.Items.Add("锁定歌词（鼠标穿透）", null, delegate(object o, EventArgs e) { SetLocked(true); });
            m.Items.Add("解锁歌词", null, delegate(object o, EventArgs e) { SetLocked(false); });
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("字号增大", null, delegate(object o, EventArgs e) { ChangeFontSize(2); });
            m.Items.Add("字号减小", null, delegate(object o, EventArgs e) { ChangeFontSize(-2); });
            m.Items.Add("恢复默认大小", null, delegate(object o, EventArgs e) { ResetSize(); });
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("隐藏歌词", null, delegate(object o, EventArgs e) { HideOverlay(); });
            m.Items.Add("打开设置", null, delegate(object o, EventArgs e) { if (Hidden != null) Hidden(); });
            ContextMenuStrip = m;
        }

        void ChangeFontSize(int delta)
        {
            settings.LyricsFontSize = Settings.Clamp(settings.LyricsFontSize + delta, 14, 64);
            ApplySettings();
            if (PositionChanged != null) PositionChanged();
        }

        public void SetLocked(bool v)
        {
            locked = v;
            settings.LyricsLocked = v;
            if (IsHandleCreated)
            {
                int ex = GetWindowLong(Handle, GWL_EXSTYLE);
                if (v) ex |= WS_EX_TRANSPARENT;
                else ex = ex & ~WS_EX_TRANSPARENT;
                SetWindowLong(Handle, GWL_EXSTYLE, ex);
            }
            Invalidate();
            if (LockChanged != null) LockChanged();
        }

        public bool Locked { get { return locked; } }

        public void HideOverlay()
        {
            Hide();
            if (Hidden != null) Hidden();
        }

        public void SetTrack(Track t)
        {
            track = t;
            lyrics = (t == null) ? Lyrics.Empty : LyricLoader.ForTrack(t);
            idx = -1;
            appear = 1f;
            posStamp = 0;
            lastDrawn = -1;
            Invalidate();
        }

        void OnFrame()
        {
            if (!Visible) return;
            long now = Environment.TickCount;
            if (posStamp == 0 || now - posStamp > 120)
            {
                posBase = position == null ? 0 : position();
                posStamp = now;
            }
            bool isPlaying = playing == null ? false : playing();
            long pos = posBase + (isPlaying ? (now - posStamp) : 0);
            if (pos < 0) pos = 0;

            bool animating = appear < 1f;
            int newIdx = (lyrics.Lines.Count > 0) ? lyrics.IndexAt(pos) : -1;
            if (newIdx != idx)
            {
                idx = newIdx;
                appear = 0f;
                animating = true;
            }
            if (animating) appear = Math.Min(1f, appear + 0.11f);

            if (animating || Math.Abs(pos - lastDrawn) > 3)
            {
                lastDrawn = pos;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            try { g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit; } catch { }

            if (bgCache != null) g.DrawImageUnscaled(bgCache, 0, 0);
            else { using (SolidBrush b = new SolidBrush(BackColor)) g.FillRectangle(b, ClientRectangle); }

            int pad = S(22);
            bool hasTrans = false;
            LyricLine cur = null;
            LyricLine trans = null;
            LyricLine next = null;

            if (lyrics.Lines.Count > 0 && idx >= 0 && idx < lyrics.Lines.Count)
            {
                cur = lyrics.Lines[idx];
                hasTrans = cur.Trans.Length > 0;
                if (hasTrans) trans = cur;
                if (idx + 1 < lyrics.Lines.Count) next = lyrics.Lines[idx + 1];
            }

            if (cur != null)
            {
                int contentH = fontMain.Height + S(6) + (hasTrans ? fontTrans.Height + S(6) : 0) + S(4) + fontNext.Height;
                int y = (Height - contentH) / 2;
                int slide = (int)Math.Round((1f - EaseOut(appear)) * S(10));

                // 当前句：卡拉 OK 逐字高亮
                Rectangle rMain = new Rectangle(pad, y, Math.Max(S(40), Width - pad * 2), fontMain.Height);
                double prog = LineProgress(idx);
                Color dim = Color.FromArgb(255, 138, 144, 158);
                Color bright = Color.FromArgb(255, 255, 255, 255);
                DrawKaraoke(g, cur.Text, fontMain, rMain, prog, dim, bright, slide);
                y += fontMain.Height + S(6);

                if (hasTrans)
                {
                    Rectangle rT = new Rectangle(pad, y, Math.Max(S(40), Width - pad * 2), fontTrans.Height);
                    TextRenderer.DrawText(g, trans.Trans, fontTrans, rT,
                        Color.FromArgb(255, 176, 184, 196),
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
                    y += fontTrans.Height + S(6);
                }
                y += S(4);

                if (next != null && next.Text.Trim().Length > 0)
                {
                    Rectangle rN = new Rectangle(pad, y, Math.Max(S(40), Width - pad * 2), fontNext.Height);
                    TextRenderer.DrawText(g, next.Text, fontNext, rN,
                        Color.FromArgb(255, 112, 118, 132),
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
                }
            }
            else
            {
                DrawNoLyrics(g, pad);
            }

            // 未锁定时显示可拖动 / 可缩放的视觉提示
            if (!locked)
            {
                if (hovered || resizing)
                {
                    using (Pen p = new Pen(Color.FromArgb(resizing ? 120 : 60, 255, 255, 255), 1))
                    using (GraphicsPath path = Rounded(new Rectangle(0, 0, Width - 1, Height - 1), S(16)))
                        g.DrawPath(p, path);
                }
                DrawGrip(g);
            }
        }

        void DrawGrip(Graphics g)
        {
            int len = S(14), gap = S(4);
            int x = Width - S(12);
            int y = Height - S(12);
            using (Pen p = new Pen(Color.FromArgb(resizing ? 220 : 120, 255, 255, 255), Math.Max(1f, (float)S(1))))
            {
                for (int i = 0; i < 3; i++)
                {
                    int off = i * gap;
                    g.DrawLine(p, x - len + off, y - off, x - off, y - len + off);
                }
            }
        }

        static float EaseOut(float t)
        {
            float u = 1f - t;
            return 1f - u * u * u;
        }

        double LineProgress(int i)
        {
            if (i < 0 || i >= lyrics.Lines.Count) return 0;
            if (!lyrics.Synced) return 0;
            long t0 = lyrics.Lines[i].Time;
            long t1;
            if (i + 1 < lyrics.Lines.Count) t1 = lyrics.Lines[i + 1].Time;
            else t1 = t0 + 5000;
            if (t1 <= t0) t1 = t0 + 3000;
            long now = posBase + ((playing != null && playing()) ? (Environment.TickCount - posStamp) : 0);
            double p = (now - t0) / (double)(t1 - t0);
            if (p < 0) p = 0;
            if (p > 1) p = 1;
            return p;
        }

        void DrawKaraoke(Graphics g, string text, Font f, Rectangle r, double progress, Color dim, Color bright, int dy)
        {
            if (string.IsNullOrEmpty(text)) return;
            // 注意：TextRenderer 走 GDI HDC，不受 Graphics.SetClip 影响，因此这里用 GDI+ 的 DrawString 才能做逐字裁剪
            RectangleF rf = new RectangleF(r.X, r.Y + dy, r.Width, r.Height);
            using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic))
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                sf.Trimming = StringTrimming.EllipsisCharacter;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                using (SolidBrush b = new SolidBrush(dim))
                    g.DrawString(text, f, b, rf, sf);

                if (progress > 0.001)
                {
                    SizeF sz = g.MeasureString(text, f, new SizeF(r.Width, r.Height), sf);
                    float tw = Math.Min(sz.Width, r.Width);
                    float x = r.X + (r.Width - tw) / 2f;
                    float cw = (float)(tw * Math.Min(1.0, progress));
                    if (cw > 0.5f)
                    {
                        Region old = g.Clip;
                        g.SetClip(new RectangleF(x, rf.Y - S(4), cw, rf.Height + S(8)));
                        using (SolidBrush b = new SolidBrush(bright))
                            g.DrawString(text, f, b, rf, sf);
                        g.Clip = old;
                        if (old != null) old.Dispose();
                    }
                }
            }
        }

        // 提示歌词应该放在哪个目录：优先歌曲目录，其次第一个额外歌词目录
        static string LyricsFolderHint(Track t)
        {
            try
            {
                string dir = System.IO.Path.GetDirectoryName(t.Path);
                if (!string.IsNullOrEmpty(dir)) return dir;
            }
            catch { }
            try
            {
                if (LyricLoader.ExtraDirs != null && LyricLoader.ExtraDirs.Count > 0)
                    return LyricLoader.ExtraDirs[0];
            }
            catch { }
            return "歌曲所在文件夹";
        }

        void DrawNoLyrics(Graphics g, int pad)
        {
            string title = track != null ? track.DisplayTitle : "未在播放";
            string sub = (track != null)
                ? "暂无歌词 · 把同名 .lrc 放到 " + LyricsFolderHint(track) + " 即可显示"
                : "双击主界面歌曲开始播放";
            int y = Height / 2 - fontNext.Height;
            Rectangle r1 = new Rectangle(pad, y, Math.Max(S(40), Width - pad * 2), fontTrans.Height + S(4));
            TextRenderer.DrawText(g, title, fontTrans, r1, Color.FromArgb(255, 205, 210, 220),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
            Rectangle r2 = new Rectangle(pad, y + fontTrans.Height + S(6), Math.Max(S(40), Width - pad * 2), fontNext.Height);
            TextRenderer.DrawText(g, sub, fontNext, r2, Color.FromArgb(255, 118, 124, 136),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }

        // ---------- 边角命中判定（拖动缩放） ----------
        int EdgeAt(Point p)
        {
            if (locked) return 0;
            int m = Math.Max(4, S(7));
            int e = 0;
            if (p.X <= m) e |= EdgeLeft;
            if (p.X >= Width - m) e |= EdgeRight;
            if (p.Y <= m) e |= EdgeTop;
            if (p.Y >= Height - m) e |= EdgeBottom;
            return e;
        }

        static Cursor CursorForEdge(int edge)
        {
            bool l = (edge & EdgeLeft) != 0, r = (edge & EdgeRight) != 0;
            bool t = (edge & EdgeTop) != 0, b = (edge & EdgeBottom) != 0;
            if ((l && t) || (r && b)) return Cursors.SizeNWSE;
            if ((r && t) || (l && b)) return Cursors.SizeNESW;
            if (l || r) return Cursors.SizeWE;
            if (t || b) return Cursors.SizeNS;
            return Cursors.SizeAll;      // 内部：可拖动
        }

        void ApplyResize()
        {
            Point p = Cursor.Position;
            int dx = p.X - resizeCursorStart.X;
            int dy = p.Y - resizeCursorStart.Y;
            Rectangle r = resizeRect;
            int minW = MinWidth(), minH = MinHeight();

            if ((resizeEdge & EdgeLeft) != 0)
            {
                int nw = Math.Max(minW, r.Width - dx);
                r.X = r.Right - nw;
                r.Width = nw;
            }
            if ((resizeEdge & EdgeRight) != 0) r.Width = Math.Max(minW, r.Width + dx);
            if ((resizeEdge & EdgeTop) != 0)
            {
                int nh = Math.Max(minH, r.Height - dy);
                r.Y = r.Bottom - nh;
                r.Height = nh;
            }
            if ((resizeEdge & EdgeBottom) != 0) r.Height = Math.Max(minH, r.Height + dy);

            Rectangle wa = Screen.FromRectangle(r).WorkingArea;
            r.Width = Math.Min(r.Width, Math.Max(minW, wa.Width));
            r.Height = Math.Min(r.Height, Math.Max(minH, wa.Height));
            if (r.Right > wa.Right) r.X = Math.Max(wa.Left, wa.Right - r.Width);
            if (r.Bottom > wa.Bottom) r.Y = Math.Max(wa.Top, wa.Bottom - r.Height);
            if (r.X < wa.Left) { r.Width = Math.Max(minW, r.Right - wa.Left); r.X = wa.Left; }
            if (r.Y < wa.Top) { r.Height = Math.Max(minH, r.Bottom - wa.Top); r.Y = wa.Top; }

            Bounds = r;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            hovered = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (!dragging && !resizing)
            {
                hovered = false;
                Cursor = Cursors.Default;
                Invalidate();
            }
            base.OnMouseLeave(e);
        }

        // ---------- 拖动 / 缩放 / 双击锁定 ----------
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && !locked)
            {
                int edge = EdgeAt(e.Location);
                if (edge != 0)
                {
                    resizing = true;
                    resizeEdge = edge;
                    resizeRect = Bounds;
                    resizeCursorStart = Cursor.Position;
                }
                else
                {
                    dragging = true;
                    movedByUser = false;
                    dragStart = Cursor.Position;
                    winStart = Location;
                }
                Capture = true;
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (resizing)
            {
                ApplyResize();
            }
            else if (dragging)
            {
                Point p = Cursor.Position;
                int dx = p.X - dragStart.X, dy = p.Y - dragStart.Y;
                if (Math.Abs(dx) > 2 || Math.Abs(dy) > 2) movedByUser = true;
                Location = new Point(winStart.X + dx, winStart.Y + dy);
            }
            else
            {
                Cursor = CursorForEdge(EdgeAt(e.Location));
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            bool changed = false;
            if (resizing)
            {
                resizing = false;
                Capture = false;
                customW = Width;
                customH = Height;
                settings.LyricsW = customW;
                settings.LyricsH = customH;
                suppressDoubleClickUntil = Environment.TickCount + 450;
                changed = true;
            }
            else if (dragging)
            {
                dragging = false;
                Capture = false;
                settings.LyricsX = Left;
                settings.LyricsY = Top;
                if (movedByUser) suppressDoubleClickUntil = Environment.TickCount + 450;
                changed = true;
            }
            if (changed)
            {
                hovered = true;
                Invalidate();
                if (PositionChanged != null) PositionChanged();
            }
            base.OnMouseUp(e);
        }

        bool movedByUser;
        int suppressDoubleClickUntil;

        protected override void OnDoubleClick(EventArgs e)
        {
            // 刚拖过 / 缩放过时不触发锁定，避免「拖一下就锁住」
            if (Environment.TickCount < suppressDoubleClickUntil) return;
            SetLocked(!locked);
            base.OnDoubleClick(e);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            RebuildBg();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (timer != null) { timer.Stop(); timer.Dispose(); }
                if (fontMain != null) fontMain.Dispose();
                if (fontTrans != null) fontTrans.Dispose();
                if (fontNext != null) fontNext.Dispose();
                if (bgCache != null) bgCache.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
