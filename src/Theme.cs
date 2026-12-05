using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace MusicPlayer
{
    public static class Glyphs
    {
        public const string Play = "\uE768";
        public const string Pause = "\uE769";
        public const string Stop = "\uE71A";
        public const string Prev = "\uE892";
        public const string Next = "\uE893";
        public const string Volume = "\uE767";
        public const string Mute = "\uE74F";
        public const string Shuffle = "\uE8B1";
        public const string RepeatAll = "\uE8EE";
        public const string RepeatOne = "\uE8ED";
        public const string Sequential = "\uE8FD";
        public const string Folder = "\uE838";
        public const string Music = "\uE8D6";
        public const string Add = "\uE710";
        public const string Delete = "\uE74D";
        public const string Settings = "\uE713";
        public const string More = "\uE712";
        public const string Search = "\uE721";
        public const string Save = "\uE74E";
        public const string Open = "\uE8E5";
        public const string Speaker = "\uE7F5";
        public const string Clock = "\uE823";
        public const string Info = "\uE946";
        public const string Clear = "\uE894";
        public const string Up = "\uE74A";
        public const string Down = "\uE74B";
        public const string ChevronUp = "\uE70E";
        public const string ChevronDown = "\uE70D";
        public const string Library = "\uE8F1";
        public const string Sync = "\uE895";
        public const string Refresh = "\uE72C";
    }

    // ============ 通用绘制工具（避免各处重复拼 GraphicsPath） ============
    public static class Draw
    {
        public static GraphicsPath RoundedPath(Rectangle r, int radius)
        {
            GraphicsPath p = new GraphicsPath();
            int d = Math.Max(0, radius) * 2;
            if (d <= 1 || d > r.Width || d > r.Height)
            {
                p.AddRectangle(r);
                return p;
            }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void FillRounded(Graphics g, Brush b, Rectangle r, int radius)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            if (radius <= 1)
            {
                g.FillRectangle(b, r);
                return;
            }
            using (GraphicsPath p = RoundedPath(r, radius)) g.FillPath(b, p);
        }

        public static Color Blend(Color a, Color b, double t)
        {
            if (t <= 0) return a;
            if (t >= 1) return b;
            return Color.FromArgb(
                (int)Math.Round(a.R + (b.R - a.R) * t),
                (int)Math.Round(a.G + (b.G - a.G) * t),
                (int)Math.Round(a.B + (b.B - a.B) * t));
        }

        public static Color Lighten(Color c) { return Blend(c, Color.White, 0.12); }
        public static Color Darken(Color c) { return Blend(c, Color.Black, 0.14); }
    }

    public class Theme
    {
        public string Name = "dark";
        public Color Window, Panel, PanelAlt, Text, SubText, Accent, AccentText, Border,
                     ListBack, ListAlt, SelectionBack, SelectionText, HeaderBack, HeaderText,
                     Groove, ButtonBack, ButtonHover, ButtonDown, TrackPlaying, ScrollBar,
                     Sidebar, SidebarHover, SidebarActive, RowHover, InputBack, InputBackActive;
        public Font BaseFont, BoldFont, SmallFont, BigFont, HeadingFont, IconFont;
        public bool IsDark = true;

        public static Theme Create(string name)
        {
            Theme t = new Theme();
            t.Name = name;
            t.IsDark = !(name == "light");
            if (t.IsDark)
            {
                t.Window = Color.FromArgb(16, 25, 23);
                t.Panel = Color.FromArgb(23, 35, 32);
                t.PanelAlt = Color.FromArgb(33, 51, 46);
                t.Text = Color.FromArgb(238, 247, 244);
                t.SubText = Color.FromArgb(168, 193, 185);
                t.Accent = Color.FromArgb(114, 225, 193);
                t.AccentText = Color.FromArgb(16, 40, 33);
                t.Border = Color.FromArgb(48, 70, 62);
                t.ListBack = Color.FromArgb(19, 30, 27);
                t.ListAlt = Color.FromArgb(21, 33, 30);
                t.SelectionBack = Color.FromArgb(40, 72, 62);
                t.SelectionText = Color.FromArgb(237, 253, 247);
                t.HeaderBack = Color.FromArgb(27, 43, 37);
                t.HeaderText = Color.FromArgb(165, 191, 182);
                t.Groove = Color.FromArgb(82, 108, 98);
                t.ButtonBack = Color.FromArgb(38, 58, 51);
                t.ButtonHover = Color.FromArgb(48, 74, 63);
                t.ButtonDown = Color.FromArgb(34, 54, 47);
                t.TrackPlaying = Color.FromArgb(136, 227, 201);
                t.ScrollBar = Color.FromArgb(72, 98, 89);
                t.Sidebar = Color.FromArgb(18, 28, 25);
                t.SidebarHover = Color.FromArgb(33, 53, 46);
                t.SidebarActive = Color.FromArgb(37, 65, 56);
                t.RowHover = Color.FromArgb(32, 52, 45);
                t.InputBack = Color.FromArgb(27, 41, 36);
                t.InputBackActive = Color.FromArgb(32, 55, 46);
            }
            else
            {
                t.Window = Color.FromArgb(240, 246, 243);
                t.Panel = Color.FromArgb(255, 255, 255);
                t.PanelAlt = Color.FromArgb(231, 240, 235);
                t.Text = Color.FromArgb(23, 44, 36);
                t.SubText = Color.FromArgb(69, 98, 89);
                t.Accent = Color.FromArgb(20, 108, 85);
                t.AccentText = Color.FromArgb(255, 255, 255);
                t.Border = Color.FromArgb(198, 216, 208);
                t.ListBack = Color.FromArgb(255, 255, 255);
                t.ListAlt = Color.FromArgb(247, 250, 248);
                t.SelectionBack = Color.FromArgb(220, 238, 230);
                t.SelectionText = Color.FromArgb(20, 62, 50);
                t.HeaderBack = Color.FromArgb(237, 245, 240);
                t.HeaderText = Color.FromArgb(60, 91, 80);
                t.Groove = Color.FromArgb(139, 169, 156);
                t.ButtonBack = Color.FromArgb(230, 240, 235);
                t.ButtonHover = Color.FromArgb(216, 234, 225);
                t.ButtonDown = Color.FromArgb(200, 223, 212);
                t.TrackPlaying = Color.FromArgb(21, 94, 75);
                t.ScrollBar = Color.FromArgb(137, 163, 152);
                t.Sidebar = Color.FromArgb(232, 241, 236);
                t.SidebarHover = Color.FromArgb(217, 233, 225);
                t.SidebarActive = Color.FromArgb(211, 233, 223);
                t.RowHover = Color.FromArgb(233, 244, 237);
                t.InputBack = Color.FromArgb(243, 248, 245);
                t.InputBackActive = Color.FromArgb(255, 255, 255);
            }
            t.BaseFont = MakeFont("Microsoft YaHei UI", 9.75f, FontStyle.Regular);
            t.BoldFont = MakeFont("Microsoft YaHei UI", 9.75f, FontStyle.Bold);
            t.SmallFont = MakeFont("Microsoft YaHei UI", 8.5f, FontStyle.Regular);
            t.BigFont = MakeFont("Microsoft YaHei UI", 12f, FontStyle.Bold);
            t.HeadingFont = MakeFont("Microsoft YaHei UI", 20f, FontStyle.Bold);
            t.IconFont = MakeFont("Segoe MDL2 Assets", 11f, FontStyle.Regular);
            return t;
        }

        public static Font MakeFont(string family, float size, FontStyle style)
        {
            try
            {
                Font f = new Font(family, size, style);
                if (f.FontFamily.Name != family)
                {
                    f.Dispose();
                    return new Font(SystemFonts.MessageBoxFont.FontFamily, size, style);
                }
                return f;
            }
            catch
            {
                return new Font(SystemFonts.MessageBoxFont.FontFamily, size, style);
            }
        }

        public Font IconFontSized(float size)
        {
            return MakeFont("Segoe MDL2 Assets", size, FontStyle.Regular);
        }

        public string ModeGlyph(string mode)
        {
            if (mode == "shuffle") return Glyphs.Shuffle;
            if (mode == "repeatOne") return Glyphs.RepeatOne;
            if (mode == "repeatAll") return Glyphs.RepeatAll;
            return Glyphs.Sequential;
        }
    }

    // ============ 扁平按钮（支持“图标 + 文字”、导航选中态、幽灵底） ============
    public class FlatButton : Button
    {
        public Theme T;
        public bool IsAccent = false;
        public bool IsRound = true;
        public bool IsFlatSquare = false;
        public bool Ghost = false;          // 无底色，仅悬停时出现浅底（侧边栏导航项）
        public bool Selected = false;       // 当前选中项
        public bool ShowBorder = false;
        public string Glyph = "";
        public bool LeftAlign = false;
        public bool ShowText = true;
        public int Radius = 10;
        Font glyphFont;
        bool hover, down;

        public FlatButton(Theme t)
        {
            T = t;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            UseVisualStyleBackColor = false;
            Font = t.BaseFont;
            ForeColor = t.Text;
            BackColor = t.Panel;
            Cursor = Cursors.Hand;
            TabStop = true;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing && glyphFont != null) glyphFont.Dispose();
            base.Dispose(disposing);
        }

        void EnsureGlyphFont()
        {
            float logicalHeight = Height * 96f / Math.Max(96, DeviceDpi);
            float want = Math.Max(9f, Math.Min(20f, logicalHeight * 0.36f));
            if (glyphFont == null || Math.Abs(glyphFont.Size - want) > 0.4f)
            {
                if (glyphFont != null) glyphFont.Dispose();
                glyphFont = T.IconFontSized(want);
            }
        }

        protected override void OnPaint(PaintEventArgs pe)
        {
            Graphics g = pe.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color parentBack = (Parent != null) ? Parent.BackColor : T.Panel;
            using (SolidBrush pb = new SolidBrush(parentBack)) g.FillRectangle(pb, ClientRectangle);

            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            int radius = IsRound ? Math.Min(Radius, Math.Min(r.Width, r.Height) / 2) : 0;

            Color back = parentBack;
            bool filled = false;
            if (!Enabled)
            {
                if (!Ghost) { back = T.PanelAlt; filled = true; }
            }
            else if (IsAccent)
            {
                double delta = T.IsDark ? 0.14 : 0.08;
                back = down ? Draw.Blend(T.Accent, Color.Black, delta) : (hover ? Draw.Blend(T.Accent, Color.White, delta) : T.Accent);
                filled = true;
            }
            else if (Selected)
            {
                back = T.SidebarActive; filled = true;
            }
            else if (down)
            {
                back = T.ButtonDown; filled = true;
            }
            else if (hover)
            {
                back = Ghost ? T.SidebarHover : T.ButtonHover; filled = true;
            }
            else if (!Ghost)
            {
                back = T.ButtonBack; filled = true;
            }

            if (filled)
            {
                using (SolidBrush b = new SolidBrush(back))
                {
                    if (radius > 0) Draw.FillRounded(g, b, r, radius);
                    else g.FillRectangle(b, r);
                }
            }
            if (ShowBorder)
            {
                using (Pen pen = new Pen(T.Border))
                using (GraphicsPath p = Draw.RoundedPath(r, radius))
                    g.DrawPath(pen, p);
            }
            if (Focused && ShowFocusCues && r.Width > 6 && r.Height > 6)
            {
                Rectangle focus = Rectangle.Inflate(r, -2, -2);
                using (Pen pen = new Pen(IsAccent && Enabled ? T.AccentText : T.Accent, 2))
                using (GraphicsPath path = Draw.RoundedPath(focus, Math.Max(0, radius - 2)))
                    g.DrawPath(pen, path);
            }
            if (Selected && radius > 0)
            {
                int barW = Math.Max(2, Height / 11);
                int inset = Math.Max(2, Height / 5);
                using (SolidBrush b = new SolidBrush(T.Accent))
                    Draw.FillRounded(g, b, new Rectangle(r.X + 1, r.Y + inset, barW, Math.Max(2, Height - inset * 2)), barW);
            }

            Color fc = !Enabled ? T.SubText : (IsAccent ? T.AccentText : (Selected ? T.Accent : T.Text));
            bool hasGlyph = !string.IsNullOrEmpty(Glyph);
            bool hasText = ShowText && !string.IsNullOrEmpty(Text);
            if (hasText && hasGlyph)
            {
                int pad = Math.Max(5, (Height * 13) / 36);
                int gw = Math.Max(16, (Height * 20) / 36);
                EnsureGlyphFont();
                TextRenderer.DrawText(g, Glyph, glyphFont, new Rectangle(pad, 0, gw, Height), fc,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                int trX = pad + gw + 2;
                int trW = Width - trX - pad;
                if (trW > 6)
                {
                    TextFormatFlags tf = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
                    tf |= LeftAlign ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter;
                    TextRenderer.DrawText(g, Text, Font, new Rectangle(trX, 0, trW, Height), fc, tf);
                }
            }
            else if (hasText)
            {
                TextFormatFlags tf = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
                tf |= LeftAlign ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter;
                Rectangle tr = LeftAlign
                    ? new Rectangle(Math.Max(6, (Height * 13) / 36), 0, Width - Math.Max(12, (Height * 26) / 36), Height)
                    : ClientRectangle;
                TextRenderer.DrawText(g, Text, Font, tr, fc, tf);
            }
            else if (hasGlyph)
            {
                EnsureGlyphFont();
                TextRenderer.DrawText(g, Glyph, glyphFont, ClientRectangle, fc,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }

        public static void FillRounded(Graphics g, Brush b, Rectangle r, int radius)
        {
            Draw.FillRounded(g, b, r, radius);
        }
    }

    // ============ 可点击进度条 / 音量条 ============
    public class SliderBar : Control
    {
        public Theme T;
        public int Min = 0, Max = 100;
        public bool ShowKnob = true;
        public bool KnobOnHover = false;    // 仅悬停/拖动时显示圆点，静止时更清爽
        public bool WheelEnabled = false;
        public bool Dragging = false;
        public event EventHandler UserChanged;
        public event EventHandler DragStarted;
        public event EventHandler DragFinished;
        int val = 0;
        bool hover;

        public SliderBar(Theme t)
        {
            T = t;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
            AccessibleRole = AccessibleRole.Slider;
            Height = 22;
            Cursor = Cursors.Hand;
            BackColor = t.Panel;
        }

        public int Value
        {
            get { return val; }
            set
            {
                int v = value;
                if (v < Min) v = Min;
                if (v > Max) v = Max;
                if (v == val) return;
                val = v;
                Invalidate();
            }
        }

        int ValueFromX(int x)
        {
            int left = 6, right = Width - 6;
            int w = right - left;
            if (w <= 0) return Min;
            int p = x - left;
            if (p < 0) p = 0;
            if (p > w) p = w;
            double ratio = (double)p / w;
            return Min + (int)Math.Round(ratio * (Max - Min));
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e)
        {
            if (!Dragging) { hover = false; Invalidate(); }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                Focus();
                Dragging = true;
                Capture = true;
                Value = ValueFromX(e.X);
                Invalidate();
                if (DragStarted != null) DragStarted(this, EventArgs.Empty);
                if (UserChanged != null) UserChanged(this, EventArgs.Empty);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (Dragging)
            {
                Value = ValueFromX(e.X);
                if (UserChanged != null) UserChanged(this, EventArgs.Empty);
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (Dragging && e.Button == MouseButtons.Left)
            {
                Value = ValueFromX(e.X);
                if (UserChanged != null) UserChanged(this, EventArgs.Empty);
                FinishDrag();
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (Dragging && !Capture) FinishDrag();
        }

        void FinishDrag()
        {
            Dragging = false;
            Capture = false;
            hover = ClientRectangle.Contains(PointToClient(Cursor.Position));
            Invalidate();
            if (DragFinished != null) DragFinished(this, EventArgs.Empty);
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

        protected override bool IsInputKey(Keys keyData)
        {
            return keyData == Keys.Left || keyData == Keys.Right || keyData == Keys.Home || keyData == Keys.End || base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            int step = Math.Max(1, (Max - Min) / 20);
            switch (e.KeyData)
            {
                case Keys.Left: Value -= step; break;
                case Keys.Right: Value += step; break;
                case Keys.Home: Value = Min; break;
                case Keys.End: Value = Max; break;
                default: base.OnKeyDown(e); return;
            }
            e.Handled = true;
            if (UserChanged != null) UserChanged(this, EventArgs.Empty);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (WheelEnabled && Enabled)
            {
                int step = Math.Max(1, (Max - Min) / 20);
                Value = val + (e.Delta > 0 ? step : -step);
                if (UserChanged != null) UserChanged(this, EventArgs.Empty);
            }
            base.OnMouseWheel(e);
        }

        protected override void OnPaint(PaintEventArgs pe)
        {
            Graphics g = pe.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color parentBack = (Parent != null) ? Parent.BackColor : T.Panel;
            using (SolidBrush pb = new SolidBrush(parentBack)) g.FillRectangle(pb, ClientRectangle);

            int cy = Height / 2;
            int left = 6, right = Width - 6;
            if (right <= left) return;
            bool active = Enabled && (hover || Dragging || Focused);
            if (Enabled && Focused && ShowFocusCues && Width > 3 && Height > 3)
            {
                using (Pen pen = new Pen(T.Accent))
                using (GraphicsPath path = Draw.RoundedPath(Rectangle.Inflate(ClientRectangle, -1, -1), 4))
                    g.DrawPath(pen, path);
            }
            int grooveH = active ? 6 : 4;
            double ratio = (Max > Min) ? (double)(val - Min) / (Max - Min) : 0;
            if (ratio < 0) ratio = 0;
            if (ratio > 1) ratio = 1;
            int fx = left + (int)Math.Round((right - left) * ratio);

            // 轨道与进度、圆点全部跟随主题色
            Color groove = Draw.Blend(T.ListBack, Enabled ? T.Accent : T.SubText, active ? 0.28 : 0.18);
            using (SolidBrush b = new SolidBrush(groove))
                Draw.FillRounded(g, b, new Rectangle(left, cy - grooveH / 2, right - left, grooveH), grooveH / 2);
            if (fx > left)
            {
                Color filled = Enabled ? (active ? Draw.Lighten(T.Accent) : T.Accent) : Draw.Blend(T.Accent, T.SubText, 0.6);
                using (SolidBrush b = new SolidBrush(filled))
                    Draw.FillRounded(g, b, new Rectangle(left, cy - grooveH / 2, fx - left, grooveH), grooveH / 2);
            }

            bool showKnob = ShowKnob && Enabled && (!KnobOnHover || active);
            if (showKnob)
            {
                int r = active ? 6 : 5;
                int kx = Math.Max(left + r, Math.Min(right - r, fx));
                // 圆点外圈用主题强调色，内部填充面板底色，浅色/深色主题都能看清
                using (SolidBrush b = new SolidBrush(T.Accent)) g.FillEllipse(b, kx - r, cy - r, r * 2, r * 2);
                int ir = Math.Max(1, r - 3);
                using (SolidBrush b = new SolidBrush(T.Panel)) g.FillEllipse(b, kx - ir, cy - ir, ir * 2, ir * 2);
                using (SolidBrush b = new SolidBrush(T.Accent)) g.FillEllipse(b, kx - 2, cy - 2, 4, 4);
            }
        }
    }

    // ============ 圆角封面（内嵌占位图标） ============
    public class CoverView : Control
    {
        Theme T;
        Image img;
        Font glyphFont;
        int radius = 8;

        public CoverView(Theme t)
        {
            T = t;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = t.Panel;
        }

        public Image Image
        {
            get { return img; }
            set
            {
                if (ReferenceEquals(img, value)) return;
                img = value;
                Invalidate();
            }
        }

        public int Radius { get { return radius; } set { radius = value; Invalidate(); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color parentBack = (Parent != null) ? Parent.BackColor : T.Panel;
            using (SolidBrush pb = new SolidBrush(parentBack)) g.FillRectangle(pb, ClientRectangle);

            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath path = Draw.RoundedPath(r, radius))
            {
                if (img != null)
                {
                    using (Region old = g.Clip)
                    {
                        g.SetClip(path, CombineMode.Intersect);
                        double scale = Math.Max((double)r.Width / img.Width, (double)r.Height / img.Height);
                        float width = (float)(img.Width * scale), height = (float)(img.Height * scale);
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(img, new RectangleF((Width - width) / 2, (Height - height) / 2, width, height));
                        g.Clip = old;
                    }
                    using (Pen pen = new Pen(Color.FromArgb(70, 0, 0, 0)))
                        g.DrawPath(pen, path);
                }
                else
                {
                    using (LinearGradientBrush b = new LinearGradientBrush(r,
                        Draw.Blend(T.PanelAlt, T.Accent, 0.22), T.PanelAlt, 55f)) g.FillPath(b, path);
                    float want = Math.Max(10f, Height * 0.36f);
                    if (glyphFont == null || Math.Abs(glyphFont.Size - want) > 0.5f)
                    {
                        if (glyphFont != null) glyphFont.Dispose();
                        glyphFont = T.IconFontSized(want);
                    }
                    using (SolidBrush b = new SolidBrush(T.Accent))
                    using (StringFormat sf = new StringFormat())
                    {
                        sf.Alignment = StringAlignment.Center;
                        sf.LineAlignment = StringAlignment.Center;
                        g.DrawString(Glyphs.Music, glyphFont, b, new RectangleF(0, 0, Width, Height), sf);
                    }
                }
            }
        }
    }

    // ============ 顶栏品牌图标 ============
    public class BrandBadge : Control
    {
        Theme T;
        Font glyphFont;

        public BrandBadge(Theme t)
        {
            T = t;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = t.Panel;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color parentBack = (Parent != null) ? Parent.BackColor : T.Panel;
            using (SolidBrush pb = new SolidBrush(parentBack)) g.FillRectangle(pb, ClientRectangle);

            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath path = Draw.RoundedPath(r, Math.Max(6, Width / 4)))
            using (LinearGradientBrush b = new LinearGradientBrush(
                new Rectangle(0, 0, Math.Max(1, Width), Math.Max(1, Height)),
                Draw.Lighten(T.Accent), Draw.Darken(T.Accent), 65f))
                g.FillPath(b, path);

            float want = Math.Max(9f, Height * 0.5f);
            if (glyphFont == null || Math.Abs(glyphFont.Size - want) > 0.5f)
            {
                if (glyphFont != null) glyphFont.Dispose();
                glyphFont = T.IconFontSized(want);
            }
            using (SolidBrush b = new SolidBrush(T.AccentText))
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                g.DrawString(Glyphs.Music, glyphFont, b, new RectangleF(0, 0, Width, Height), sf);
            }
        }
    }

    // ============ 自绘歌曲列表（虚拟模式，可承载数万首） ============
    public class TrackListView : ListView
    {
        public const string OfflineLabel = "离线";
        public Theme T;
        public Func<int, Track> Provider;
        public int PlayingIndex = -1;
        public List<int> FilteredMap;     // 可选：视图索引 -> 原始索引
        int sortColumnIndex = -1;
        bool sortAscending = true;

        public int SortColumnIndex
        {
            get { return sortColumnIndex; }
            set
            {
                if (sortColumnIndex == value) return;
                sortColumnIndex = value;
                Invalidate(true);
            }
        }

        public bool SortAscending
        {
            get { return sortAscending; }
            set
            {
                if (sortAscending == value) return;
                sortAscending = value;
                Invalidate(true);
            }
        }

        const TextFormatFlags RowTextFlags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding |
            TextFormatFlags.PreserveGraphicsClipping;
        readonly ImageList rowMetrics;
        readonly Font rowGlyphFont;
        readonly Font sortGlyphFont;
        int hoverIndex = -1;

        public TrackListView(Theme t)
        {
            T = t;
            OwnerDraw = true;
            View = View.Details;
            FullRowSelect = true;
            VirtualMode = true;
            HideSelection = false;
            MultiSelect = true;
            BorderStyle = BorderStyle.None;
            HeaderStyle = ColumnHeaderStyle.Clickable;
            BackColor = t.ListBack;
            ForeColor = t.Text;
            Font = t.BaseFont;
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
            // 原生 ListView 通过小图标列表确定行高；这里不存储任何封面。
            rowMetrics = new ImageList { ImageSize = new Size(1, 52) };
            SmallImageList = rowMetrics;
            rowGlyphFont = t.IconFontSized(10f);
            sortGlyphFont = t.IconFontSized(8f);
        }

        public void SetRowHeight(int height)
        {
            height = Math.Max(1, Math.Min(256, height));
            if (rowMetrics.ImageSize.Height == height) return;
            rowMetrics.ImageSize = new Size(1, height);
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                rowMetrics.Dispose();
                rowGlyphFont.Dispose();
                sortGlyphFont.Dispose();
            }
        }

        int ScalePixels(int pixels) { return (int)Math.Round(pixels * DeviceDpi / 96.0); }

        static bool IsNumeric(int column) { return column == 4 || column == 6 || column == 7; }

        int IndexAt(int x, int y)
        {
            try
            {
                ListViewItem it = GetItemAt(x, y);
                return it == null ? -1 : it.Index;
            }
            catch { return -1; }
        }

        void InvalidateRow(int index)
        {
            if (index < 0 || index >= VirtualListSize) return;
            try
            {
                Rectangle r = GetItemRect(index);
                if (r.Height > 0) Invalidate(r);
            }
            catch { }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int idx = IndexAt(e.X, e.Y);
            if (idx != hoverIndex)
            {
                int old = hoverIndex;
                hoverIndex = idx;
                InvalidateRow(old);
                InvalidateRow(idx);
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            int old = hoverIndex;
            hoverIndex = -1;
            InvalidateRow(old);
            base.OnMouseLeave(e);
        }

        protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
        {
            if (e.Bounds.Width <= 0) return;
            bool sorted = e.ColumnIndex == SortColumnIndex;
            using (SolidBrush b = new SolidBrush(sorted ? T.PanelAlt : T.HeaderBack))
                e.Graphics.FillRectangle(b, e.Bounds);

            int pad = ScalePixels(8);
            int sortWidth = sorted ? ScalePixels(14) : 0;
            Rectangle text = Rectangle.Inflate(e.Bounds, -pad, 0);
            text.Width -= sortWidth;
            if (text.Width > 0)
            {
                TextFormatFlags alignment = e.ColumnIndex == 0 ? TextFormatFlags.HorizontalCenter :
                    IsNumeric(e.ColumnIndex) ? TextFormatFlags.Right : TextFormatFlags.Left;
                TextRenderer.DrawText(e.Graphics, e.Header.Text, T.BoldFont, text, sorted ? T.Text : T.HeaderText,
                    RowTextFlags | alignment);
            }
            if (sorted && text.Width > 0)
            {
                Rectangle arrow = new Rectangle(text.Right, text.Top, sortWidth, text.Height);
                TextRenderer.DrawText(e.Graphics, SortAscending ? Glyphs.ChevronUp : Glyphs.ChevronDown,
                    sortGlyphFont, arrow, T.Accent, RowTextFlags | TextFormatFlags.HorizontalCenter);
            }
            int lineInset = ScalePixels(5);
            using (Pen p = new Pen(T.Border))
                e.Graphics.DrawLine(p, e.Bounds.Right - 1, e.Bounds.Top + lineInset, e.Bounds.Right - 1, e.Bounds.Bottom - lineInset);
        }

        protected override void OnDrawItem(DrawListViewItemEventArgs e)
        {
            bool selected = e.Item.Selected;
            bool playing = e.ItemIndex == PlayingIndex;
            Color back = (e.ItemIndex % 2 == 0) ? T.ListBack : T.ListAlt;
            if (playing) back = Draw.Blend(T.ListBack, T.Accent, T.IsDark ? 0.16 : 0.10);
            if (e.ItemIndex == hoverIndex && !selected) back = playing ? Draw.Blend(back, T.Accent, 0.06) : T.RowHover;
            if (selected) back = T.SelectionBack;

            using (SolidBrush b = new SolidBrush(back))
                e.Graphics.FillRectangle(b, e.Bounds);

            int inset = ScalePixels(4);
            if ((selected || playing) && e.Bounds.Height > 2 * inset)
            {
                using (SolidBrush b = new SolidBrush(selected ? T.SelectionText : T.Accent))
                    e.Graphics.FillRectangle(b, e.Bounds.X, e.Bounds.Top + inset, ScalePixels(3), e.Bounds.Height - 2 * inset);
            }
            if (Focused && ShowFocusCues && e.Item.Focused)
            {
                Rectangle focus = Rectangle.Inflate(Rectangle.Intersect(e.Bounds, ClientRectangle), -1, -1);
                if (focus.Width > 0 && focus.Height > 0)
                    ControlPaint.DrawFocusRectangle(e.Graphics, focus, selected ? T.SelectionText : T.Text, back);
            }
        }

        protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
        {
            if (e.Header.Width <= 0) return;
            Rectangle text = e.Bounds;
            // 第一列的原生绘制范围在部分 Windows 版本上覆盖整行。
            text.Width = Math.Min(e.Header.Width, text.Width);
            text = Rectangle.Inflate(text, -ScalePixels(8), 0);
            if (text.Width <= 0) return;

            bool selected = e.Item.Selected;
            bool playing = e.ItemIndex == PlayingIndex;
            Color primary = selected ? T.SelectionText : playing ? T.TrackPlaying : T.Text;
            Color secondary = selected ? Draw.Blend(T.SelectionText, T.SubText, 0.65) : T.SubText;
            if (e.ColumnIndex == 0)
            {
                TextRenderer.DrawText(e.Graphics, playing ? Glyphs.Speaker : (e.ItemIndex + 1).ToString(),
                    playing ? rowGlyphFont : T.BaseFont, text, playing ? primary : secondary,
                    RowTextFlags | TextFormatFlags.HorizontalCenter);
                return;
            }

            Track track = Provider == null ? null : Provider(e.ItemIndex);
            if (track == null) return;
            if (e.ColumnIndex == 1)
            {
                DrawSong(e.Graphics, track, text, primary, secondary);
                return;
            }
            TextFormatFlags alignment = IsNumeric(e.ColumnIndex) ? TextFormatFlags.Right : TextFormatFlags.Left;
            TextRenderer.DrawText(e.Graphics, DetailText(track, e.ColumnIndex), T.BaseFont, text, secondary,
                RowTextFlags | alignment);
        }

        void DrawSong(Graphics graphics, Track track, Rectangle bounds, Color primary, Color secondary)
        {
            int titleHeight = (int)Math.Ceiling(T.BoldFont.GetHeight(graphics)) + ScalePixels(2);
            int metaHeight = (int)Math.Ceiling(T.SmallFont.GetHeight(graphics)) + ScalePixels(2);
            int gap = ScalePixels(2);
            int blockHeight = titleHeight + gap + metaHeight;
            if (blockHeight > bounds.Height)
            {
                TextRenderer.DrawText(graphics, track.DisplayTitle, T.BoldFont, bounds, primary, RowTextFlags);
                return;
            }
            int top = bounds.Top + (bounds.Height - blockHeight) / 2;
            Rectangle titleBounds = new Rectangle(bounds.X, top, bounds.Width, titleHeight);
            Rectangle metaBounds = new Rectangle(bounds.X, titleBounds.Bottom + gap, bounds.Width, metaHeight);
            string metadata = track.DisplayArtist;
            if (!string.IsNullOrWhiteSpace(track.DisplayAlbum)) metadata += " · " + track.DisplayAlbum;
            if (track.IsOffline) metadata = OfflineLabel + " · " + metadata;
            TextRenderer.DrawText(graphics, track.DisplayTitle, T.BoldFont, titleBounds, primary, RowTextFlags);
            TextRenderer.DrawText(graphics, metadata, T.SmallFont, metaBounds, secondary, RowTextFlags);
        }

        static string DetailText(Track track, int column)
        {
            switch (column)
            {
                case 2: return track.DisplayArtist;
                case 3: return track.DisplayAlbum;
                case 4: return Library.FormatDuration(track.Duration);
                case 5: return (track.Ext ?? "").TrimStart('.').ToUpperInvariant();
                case 6: return Library.FormatBitrate(track.Bitrate);
                case 7: return Library.FormatSize(track.Size);
                case 8: return track.Path;
            }
            return "";
        }
    }
}
