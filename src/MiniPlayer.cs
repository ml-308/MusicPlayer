using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MusicPlayer
{
    // ============ 迷你播放器（收起状态，贴在屏幕右上角） ============
    // 支持两种操作方式：
    //   目标位置 = “正常位置”，即迷你窗所要吸附的位置；当窗口贴到屏幕右/上边缘时
    //   用它算出 “已隐藏位置”，从而实现“鼠标离开 → 缩进屏幕边缘，鼠标移入 → 滑出”
    public interface IMiniHost
    {
        void MiniToggleExpanded();
        void MiniClose();
        string MiniTrackPath { get; }
        string MiniTrackTitle { get; }
        string MiniTrackInfo { get; }
        bool MiniIsPlaying { get; }
        long MiniPositionMs { get; }
        long MiniDurationMs { get; }
        int MiniVolume { get; set; }
        void MiniSeekTo(double ratio);
        void MiniPrev();
        void MiniNext();
        void MiniPlayPause();
        void MiniOpenFull();
        void MiniDragFinished(Point screenLocation);
        void MiniSetAlwaysOnTop(bool onTop);
        bool MiniAlwaysOnTop { get; }
    }

    public class MiniPlayerPanel : Panel
    {
        IMiniHost host;
        Theme T;
        int Sf = 96;

        // 子控件
        PictureBox cover;
        Label lblTitle, lblInfo, lblTime, lblDragHint;
        MiniSeekBar seek;
        MiniButton btnPrev, btnPlay, btnNext, btnVolume, btnFull, btnTop, btnClose;
        Image coverImage;

        bool expanded = false;
        Point targetLocation = Point.Empty;
        string shownPath = "";     // 用于检测换歌：换歌后进度必须归零

        int S(int v) { return (int)Math.Round(v * (Sf / 96.0)); }

        public MiniPlayerPanel(IMiniHost h, Theme theme)
        {
            host = h;
            T = theme;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                   | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = T.Panel;
            BuildChildren();
        }

        void BuildChildren()
        {
            cover = new PictureBox();
            cover.SizeMode = PictureBoxSizeMode.Zoom;
            cover.BackColor = T.PanelAlt;
            cover.Cursor = Cursors.Hand;
            cover.Click += delegate(object s, EventArgs e) { host.MiniToggleExpanded(); };

            lblTitle = MakeLabel();
            lblTitle.Font = Theme.MakeFont("Microsoft YaHei UI", 10f, FontStyle.Bold);
            lblTitle.ForeColor = T.Text;

            lblInfo = MakeLabel();
            lblInfo.Font = Theme.MakeFont("Microsoft YaHei UI", 8.5f, FontStyle.Regular);
            lblInfo.ForeColor = T.SubText;

            lblTime = MakeLabel();
            lblTime.Font = Theme.MakeFont("Microsoft YaHei UI", 8.5f, FontStyle.Regular);
            lblTime.ForeColor = T.SubText;

            lblDragHint = MakeLabel();
            lblDragHint.Font = Theme.MakeFont("Microsoft YaHei UI", 8f, FontStyle.Regular);
            lblDragHint.ForeColor = T.SubText;
            lblDragHint.Text = "拖动移动 · 双击展开";
            lblDragHint.TextAlign = ContentAlignment.MiddleLeft;
            lblDragHint.Cursor = Cursors.SizeAll;

            seek = new MiniSeekBar(T);
            seek.Height = S(20);
            seek.Cursor = Cursors.Hand;
            seek.Seek += delegate(double r) { host.MiniSeekTo(r); };

            btnPrev = new MiniButton(Glyphs.Prev, T, "上一首");
            btnPrev.Click += delegate(object s, EventArgs e) { host.MiniPrev(); };

            btnPlay = new MiniButton(Glyphs.Play, T, "播放/暂停");
            btnPlay.IsAccent = true;
            btnPlay.Click += delegate(object s, EventArgs e) { host.MiniPlayPause(); };

            btnNext = new MiniButton(Glyphs.Next, T, "下一首");
            btnNext.Click += delegate(object s, EventArgs e) { host.MiniNext(); };

            btnVolume = new MiniButton(Glyphs.Volume, T, "音量");
            btnVolume.Click += delegate(object s, EventArgs e) { ShowVolumeMenu(); };

            btnTop = new MiniButton(Glyphs.Up, T, "窗口置顶");
            btnTop.Click += delegate(object s, EventArgs e) { host.MiniSetAlwaysOnTop(!host.MiniAlwaysOnTop); };

            btnFull = new MiniButton(Glyphs.Open, T, "展开完整播放器");
            btnFull.Click += delegate(object s, EventArgs e) { host.MiniOpenFull(); };

            btnClose = new MiniButton(Glyphs.Clear, T, "隐藏到托盘");
            btnClose.Click += delegate(object s, EventArgs e) { host.MiniClose(); };

            Controls.Add(cover);
            Controls.Add(lblTitle);
            Controls.Add(lblInfo);
            Controls.Add(lblTime);
            Controls.Add(lblDragHint);
            Controls.Add(seek);
            Controls.Add(btnPrev);
            Controls.Add(btnPlay);
            Controls.Add(btnNext);
            Controls.Add(btnVolume);
            Controls.Add(btnTop);
            Controls.Add(btnFull);
            Controls.Add(btnClose);

            HookDrag(this);
        }

        Label MakeLabel()
        {
            Label l = new Label();
            l.AutoSize = false;
            l.AutoEllipsis = true;
            l.BackColor = Color.Transparent;
            l.ForeColor = Color.White;
            l.TextAlign = ContentAlignment.MiddleLeft;
            return l;
        }

        // ---------------- 拖动整个迷你窗 ----------------
        bool dragging = false;
        Point dragOriginCursor;
        Point dragOriginForm;

        void BeginDrag()
        {
            Form f = FindForm();
            if (f == null) return;
            dragging = true;
            dragOriginCursor = Cursor.Position;
            dragOriginForm = f.Location;
        }

        void UpdateDrag()
        {
            if (!dragging) return;
            Form f = FindForm();
            if (f == null) { dragging = false; return; }
            Point p = Cursor.Position;
            f.Location = new Point(dragOriginForm.X + (p.X - dragOriginCursor.X),
                                   dragOriginForm.Y + (p.Y - dragOriginCursor.Y));
        }

        void EndDrag()
        {
            if (!dragging) return;
            dragging = false;
            Form f = FindForm();
            if (f != null && host != null) host.MiniDragFinished(f.Location);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { BeginDrag(); }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (dragging) UpdateDrag();
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (dragging) EndDrag();
            base.OnMouseUp(e);
        }

        // 让所有子控件（标题、封面、按钮之间的空白等）也能拖动
        void HookDrag(Control root)
        {
            foreach (Control c in root.Controls)
            {
                if (c is MiniSeekBar || c is MiniButton) continue;   // 进度条/按钮保留自身交互
                Control cc = c;
                cc.MouseDown += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) BeginDrag(); };
                cc.MouseMove += delegate(object s, MouseEventArgs e) { if (dragging) UpdateDrag(); };
                cc.MouseUp += delegate(object s, MouseEventArgs e) { if (dragging) EndDrag(); };
                if (cc.Cursor == Cursors.Default) cc.Cursor = Cursors.SizeAll;
                HookDrag(cc);
            }
        }

        // ---------------- 布局 ----------------
        public void SetDpi(int dpi)
        {
            if (dpi > 0) Sf = dpi;
            LayoutChildren();
        }

        // 迷你窗是固定尺寸的小窗：不做滑入/滑出动画（旧版本这里会启动一个
        // 永不停止的 16ms 定时器反复设置 Location，表现为整窗爆闪）
        public void ApplyTargetLocation(Point target)
        {
            targetLocation = target;
            // 仅在没有拖动时同步窗口位置，避免与用户拖动互相拉扯
            if (!dragging) Location = target;
        }

        // 保留接口但不再做任何滑动动画
        public void SetExpanded(bool want)
        {
            expanded = want;
            if (want) BringToFront();
        }

        void LayoutChildren()
        {
            int pad = S(10);
            int w = Width, h = Height;
            int cs = S(48);
            cover.Location = new Point(pad, (h - cs) / 2);
            cover.Size = new Size(cs, cs);

            int bx = w - pad;
            btnClose.Size = new Size(S(22), S(22));
            bx -= btnClose.Width;
            btnClose.Location = new Point(bx, S(6));
            btnTop.Size = new Size(S(22), S(22));
            bx -= btnTop.Width + S(4);
            btnTop.Location = new Point(bx, S(6));

            int cx = pad + cs + S(10);
            int rightLimit = btnTop.Left - S(6);
            lblTitle.Location = new Point(cx, S(8));
            lblTitle.Size = new Size(Math.Max(S(60), rightLimit - cx), S(24));
            lblInfo.Location = new Point(cx, S(32));
            lblInfo.Size = new Size(Math.Max(S(60), rightLimit - cx), S(20));
            lblTime.Location = new Point(cx, S(52));
            lblTime.Size = new Size(S(120), S(18));
            lblDragHint.Location = new Point(cx + S(120), S(52));
            lblDragHint.Size = new Size(Math.Max(S(20), rightLimit - cx - S(120)), S(18));

            int sy = S(74);
            seek.Location = new Point(pad, sy);
            seek.Size = new Size(w - pad * 2, S(20));

            // 底部按钮行：居中
            int bs = S(28);
            int total = bs * 4 + S(36) + S(6) * 4;
            int startX = Math.Max(pad, (w - total) / 2);
            int by = S(98);
            btnPrev.Size = new Size(bs, bs);
            btnPlay.Size = new Size(S(36), S(36));
            btnNext.Size = new Size(bs, bs);
            btnVolume.Size = new Size(bs, bs);
            btnFull.Size = new Size(bs, bs);

            int x = startX;
            btnPrev.Location = new Point(x, by + (S(36) - bs) / 2); x += bs + S(6);
            btnPlay.Location = new Point(x, by); x += S(36) + S(6);
            btnNext.Location = new Point(x, by + (S(36) - bs) / 2); x += bs + S(6);
            btnVolume.Location = new Point(x, by + (S(36) - bs) / 2); x += bs + S(6);
            btnFull.Location = new Point(x, by + (S(36) - bs) / 2);

            Invalidate();
        }

        public void RefreshFromHost()
        {
            lblTitle.Text = host.MiniTrackTitle;
            lblInfo.Text = host.MiniTrackInfo;
            btnPlay.SetGlyph(host.MiniIsPlaying ? Glyphs.Pause : Glyphs.Play);
            btnTop.IsAccent = host.MiniAlwaysOnTop;

            string path = host.MiniTrackPath ?? "";
            bool trackChanged = !string.Equals(path, shownPath, StringComparison.OrdinalIgnoreCase);
            long dur = host.MiniDurationMs;
            long pos = host.MiniPositionMs;

            if (trackChanged)
            {
                // 换歌瞬间旧曲目的播放位置可能还没清零，先强制归零再刷新
                shownPath = path;
                ResetProgress(dur);
            }
            else
            {
                seek.DurationMs = dur;
                if (!seek.Dragging) seek.PositionMs = Math.Max(0, dur > 0 ? Math.Min(pos, dur) : pos);
                lblTime.Text = Library.FormatDuration(pos / 1000.0) + " / " + Library.FormatDuration(dur / 1000.0);
            }
            seek.Invalidate();
            btnTop.Invalidate();
        }

        // 换歌调用：进度、时长、时间文字一起归零
        public void ResetProgress(long durationMs)
        {
            seek.CancelDrag();
            seek.DurationMs = durationMs;
            seek.PositionMs = 0;
            seek.Invalidate();
            lblTime.Text = "00:00 / " + (durationMs > 0 ? Library.FormatDuration(durationMs / 1000.0) : "00:00");
        }

        public void SetCover(Image img)
        {
            if (coverImage != null) { coverImage.Dispose(); coverImage = null; }
            coverImage = img;
            cover.Image = img;
            cover.Invalidate();
        }

        // ---------------- 自绘 ----------------
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            // 圆角深色底
            using (GraphicsPath p = Rounded(new Rectangle(0, 0, Width, Height), S(10)))
            {
                using (LinearGradientBrush b = new LinearGradientBrush(
                    new Rectangle(0, 0, Width, Height),
                    T.Panel, T.Window, 90f))
                {
                    g.FillPath(b, p);
                }
                using (Pen pen = new Pen(T.Border, 1))
                    g.DrawPath(pen, p);
            }
        }

        static GraphicsPath Rounded(Rectangle r, int radius)
        {
            GraphicsPath p = new GraphicsPath();
            if (radius <= 1) { p.AddRectangle(r); return p; }
            int d = radius * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d - 1, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d - 1, r.Bottom - d - 1, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d - 1, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        void ShowVolumeMenu()
        {
            ContextMenuStrip m = new ContextMenuStrip();
            m.BackColor = T.Panel;
            m.ForeColor = T.Text;
            m.Font = T.BaseFont;
            // 崩溃修复（v2.0.1）：不能在 Closed 里同步 Dispose。Closed 返回后 WinForms 仍在
            // ToolStripDropDown.OnItemClicked / SetVisibleCore 里访问这个下拉框，
            // 同步释放必抛 ObjectDisposedException（迷你窗音量菜单的黄图标错误框）。
            m.Closed += delegate { MenuLifetime.ReleaseLater(this, m); };
            m.Items.Add("音量：" + host.MiniVolume + "%");
            m.Items.Add(new ToolStripSeparator());
            for (int v = 100; v >= 0; v -= 20)
            {
                int val = v;
                ToolStripMenuItem it = new ToolStripMenuItem((val == 0 ? "静音" : (val + "%")), null,
                    delegate(object s, EventArgs e) { host.MiniVolume = val; RefreshFromHost(); });
                m.Items.Add(it);
            }
            m.Show(btnVolume, new Point(0, btnVolume.Height + 2));
        }

        protected override void OnDoubleClick(EventArgs e)
        {
            host.MiniOpenFull();
            base.OnDoubleClick(e);
        }

        // 双击子控件（标题、封面等）同样还原
        protected override void OnControlAdded(ControlEventArgs e)
        {
            base.OnControlAdded(e);
            if (e.Control != null && !(e.Control is MiniSeekBar))
            {
                e.Control.DoubleClick += delegate(object s, EventArgs a) { host.MiniOpenFull(); };
            }
        }
    }

    // ---------------- 迷你窗的进度条（可拖动） ----------------
    public class MiniSeekBar : Control
    {
        public long DurationMs, PositionMs;
        public event Action<double> Seek;
        bool drag;
        public bool Dragging { get { return drag && Capture; } }
        int Sf = 96;
        int S(int v) { return (int)Math.Round(v * (Sf / 96.0)); }

        readonly Theme T;

        public MiniSeekBar(Theme theme)
        {
            T = theme;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
        }

        double Ratio { get { return DurationMs > 0 ? Math.Max(0, Math.Min(1.0, (double)PositionMs / DurationMs)) : 0; } }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                Capture = true;
                drag = Capture;
                if (drag) Preview(e.X);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (drag && Capture) Preview(e.X);
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (drag && Capture && e.Button == MouseButtons.Left)
            {
                Preview(e.X);
                drag = false;
                Capture = false;
                if (DurationMs > 0 && Seek != null) Seek(Ratio);
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture) drag = false;
            base.OnMouseCaptureChanged(e);
        }

        public void CancelDrag()
        {
            if (!drag) return;
            drag = false;
            Capture = false;
        }

        void Preview(int x)
        {
            if (DurationMs <= 0) return;
            int left = S(2), right = Width - S(2);
            double r = (double)(x - left) / Math.Max(1, right - left);
            r = Math.Max(0, Math.Min(1, r));
            PositionMs = (long)(DurationMs * r);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int cy = Height / 2;
            int h = S(4);
            int left = S(2), right = Width - S(2);
            using (SolidBrush b = new SolidBrush(T.Groove))
                Round(g, b, new Rectangle(left, cy - h / 2, right - left, h), h / 2);
            int fx = left + (int)((right - left) * Ratio);
            if (fx > left)
                using (SolidBrush b = new SolidBrush(T.Accent))
                    Round(g, b, new Rectangle(left, cy - h / 2, fx - left, h), h / 2);
            if (DurationMs > 0)
                using (SolidBrush b = new SolidBrush(T.Accent))
                    g.FillEllipse(b, fx - S(4), cy - S(4), S(8), S(8));
        }

        static void Round(Graphics g, Brush b, Rectangle r, int radius)
        {
            if (r.Width <= 0) return;
            using (GraphicsPath p = new GraphicsPath())
            {
                int d = radius * 2;
                p.AddArc(r.X, r.Y, d, d, 180, 90);
                p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                p.CloseFigure();
                g.FillPath(b, p);
            }
        }
    }

    // ---------------- 迷你窗的图标按钮 ----------------
    public class MiniButton : Control
    {
        string glyph;
        Theme T;
        bool hover, down;
        public bool IsAccent = false;
        ToolTip tip;

        public MiniButton(string g, Theme theme, string tooltip)
        {
            glyph = g;
            T = theme;
            AccessibleName = tooltip;
            AccessibleRole = AccessibleRole.PushButton;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            if (!string.IsNullOrEmpty(tooltip))
            {
                tip = new ToolTip();
                tip.SetToolTip(this, tooltip);
            }
        }

        public void SetGlyph(string value)
        {
            if (glyph == value) return;
            glyph = value;
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && tip != null) tip.Dispose();
            base.Dispose(disposing);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color c = IsAccent ? T.AccentText : T.Text;
            if (IsAccent || hover || down)
            {
                Color fill = IsAccent ? T.Accent : (down ? T.ButtonDown : T.ButtonHover);
                using (SolidBrush b = new SolidBrush(fill))
                    g.FillEllipse(b, 0, 0, Width - 1, Height - 1);
            }
            using (Font f = Theme.MakeFont("Segoe MDL2 Assets", Width >= 32 ? 12f : 9.5f, FontStyle.Regular))
            using (SolidBrush b = new SolidBrush(c))
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                g.DrawString(glyph, f, b, new RectangleF(0, 0, Width, Height), sf);
            }
        }
    }
}
