// ============================================================================
//  UpdatePrompt.WinForms.cs — 「发现新版本」提示窗（WinForms）
//  与 UpdateCheck.cs 配套：后台检查，发现新版本时可直接下载并重启更新。
// ============================================================================
using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace UpdateKit
{
    internal static class UpdatePrompt
    {
        /// <summary>启动后自动检查（最多每 24 小时一次；--check-update 时立即检查）。</summary>
        public static void ScheduleAutoCheck(Control owner)
        {
            if (owner == null || !UpdateCheck.AutoEnabled) return;
            if (!UpdateCheck.ForceNow && !UpdateCheck.ShouldAutoCheck()) return;
            System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
            timer.Interval = 2200;
            timer.Tick += delegate
            {
                timer.Stop();
                timer.Dispose();
                Run(owner, !UpdateCheck.ForceNow);
            };
            timer.Start();
        }

        /// <summary>菜单「检查更新」用：立刻检查，已是最新也给反馈。</summary>
        public static void CheckNow(Control owner)
        {
            if (owner == null) return;
            Run(owner, false);
        }

        static void Run(Control owner, bool quietWhenUpToDate)
        {
            UpdateCheck.CheckAsync(delegate(UpdateInfo info)
            {
                if (owner == null) return;
                try
                {
                    if (owner.IsDisposed || !owner.IsHandleCreated) return;
                    owner.BeginInvoke(new MethodInvoker(delegate { Handle(owner, info, quietWhenUpToDate); }));
                }
                catch (Exception) { }
            });
        }

        static void Handle(IWin32Window owner, UpdateInfo info, bool quietWhenUpToDate)
        {
            try
            {
                if (!info.Ok)
                {
                    if (!quietWhenUpToDate)
                        MessageBox.Show(owner, "暂时无法检查更新。\n\n" + (info.Error ?? "未知错误") +
                            "\n\n可以稍后在菜单里重试，或直接访问：\n" + UpdateCheck.ReleasesUrl,
                            UpdateCheck.AppName + " - 检查更新", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                if (!info.HasUpdate)
                {
                    if (!quietWhenUpToDate)
                        MessageBox.Show(owner, "当前已是最新版本 v" + info.Current + "。",
                            UpdateCheck.AppName + " - 检查更新", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                if (quietWhenUpToDate && string.Equals(info.Latest, UpdateCheck.SkippedVersion(), StringComparison.Ordinal))
                    return;

                using (UpdateDialog dlg = new UpdateDialog(info, MainOwner(owner)))
                {
                    dlg.ShowDialog(owner);
                    if (dlg.UpdateApplied) QuitOwner(owner);
                }
            }
            catch (Exception) { }
        }

        // 更新成功后退出程序（跳过「关闭时最小化到托盘」），由更新脚本重启新版本
        static MusicPlayer.MainForm MainOwner(IWin32Window owner)
        {
            Form form = owner as Form;
            while (form != null)
            {
                MusicPlayer.MainForm main = form as MusicPlayer.MainForm;
                if (main != null) return main;
                form = form.Owner;
            }
            return null;
        }

        static void QuitOwner(IWin32Window owner)
        {
            try
            {
                MusicPlayer.MainForm mf = MainOwner(owner);
                if (mf != null) { mf.QuitForUpdate(); return; }
            }
            catch (Exception) { }
            Application.Exit();
        }
    }

    /// <summary>发现新版本时的提示窗：直接下载安装 / 稍后提醒 / 跳过此版本。</summary>
    internal sealed class UpdateDialog : Form
    {
        readonly UpdateInfo _info;
        readonly MusicPlayer.MainForm _owner;
        readonly TextBox _notes;
        readonly Button _download;
        readonly Button _later;
        readonly Button _skip;
        readonly ProgressBar _progress;
        readonly Label _status;

        public bool UpdateApplied;

        static readonly Color Ink = Color.FromArgb(26, 26, 30);
        static readonly Color Muted = Color.FromArgb(120, 122, 130);
        static readonly Color Accent = Color.FromArgb(10, 132, 255);

        public UpdateDialog(UpdateInfo info, MusicPlayer.MainForm owner)
        {
            _info = info;
            _owner = owner;

            Text = UpdateCheck.AppName + " - 发现新版本";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(560, 436);
            BackColor = Color.White;
            Font = UiFont(9f);
            AutoScaleMode = AutoScaleMode.Dpi;

            Label title = new Label();
            title.Text = "发现新版本 v" + info.Latest;
            title.Font = UiFont(13f, FontStyle.Bold);
            title.ForeColor = Ink;
            title.SetBounds(22, 20, 500, 32);
            Controls.Add(title);

            Label sub = new Label();
            string name = string.IsNullOrEmpty(info.ReleaseName) ? "" : Trim(info.ReleaseName, 60);
            sub.Text = "当前版本 v" + info.Current + "  →  最新版本 v" + info.Latest +
                       (name.Length > 0 ? "\r\n" + name : "");
            sub.ForeColor = Muted;
            sub.SetBounds(22, 56, 500, 40);
            Controls.Add(sub);

            string published = FormatDate(info.PublishedAt);
            if (published.Length > 0)
            {
                Label date = new Label();
                date.Text = "发布于 " + published + "  ·  " + UpdateCheck.Owner + "/" + UpdateCheck.RepoSlug;
                date.ForeColor = Muted;
                date.Font = UiFont(8.5f);
                date.SetBounds(22, 98, 520, 20);
                Controls.Add(date);
            }

            Label notesLabel = new Label();
            notesLabel.Text = "更新内容";
            notesLabel.ForeColor = Ink;
            notesLabel.Font = UiFont(9f, FontStyle.Bold);
            notesLabel.SetBounds(22, 126, 120, 20);
            Controls.Add(notesLabel);

            _notes = new TextBox();
            _notes.Multiline = true;
            _notes.ReadOnly = true;
            _notes.ScrollBars = ScrollBars.Vertical;
            _notes.BorderStyle = BorderStyle.FixedSingle;
            _notes.BackColor = Color.FromArgb(247, 248, 250);
            _notes.ForeColor = Ink;
            _notes.Font = UiFont(9f);
            _notes.SetBounds(22, 150, 516, 158);
            _notes.Text = NotesText(info.Notes);
            _notes.SelectionStart = 0;
            _notes.SelectionLength = 0;
            Controls.Add(_notes);

            LinkLabel link = new LinkLabel();
            link.Text = "查看 Release 页面";
            link.LinkColor = Accent;
            link.ActiveLinkColor = Accent;
            link.LinkBehavior = LinkBehavior.HoverUnderline;
            link.SetBounds(22, 316, 200, 20);
            link.LinkClicked += delegate { UpdateCheck.OpenReleases(); };
            Controls.Add(link);

            _status = new Label();
            _status.ForeColor = Muted;
            _status.Font = UiFont(8.5f);
            _status.AutoEllipsis = true;
            if (info.CanSelfUpdate)
                _status.Text = "可直接在应用内下载并自动重启更新（约 " + SizeText(info.ExeSize) + "）。";
            else if (info.HasPortableExe)
                _status.Text = "发布附件缺少 SHA256 校验值，无法自动校验；将打开 Release 页面手动下载。";
            else
                _status.Text = "此版本没有便携程序附件，将打开 Release 页面手动下载。";
            _status.SetBounds(22, 340, 516, 20);
            Controls.Add(_status);

            _progress = new ProgressBar();
            _progress.Minimum = 0;
            _progress.Maximum = 100;
            _progress.Style = ProgressBarStyle.Continuous;
            _progress.SetBounds(22, 366, 516, 14);
            _progress.Visible = false;
            Controls.Add(_progress);

            // 右对齐排布：立即更新 | 稍后提醒 | 跳过此版本
            int rightEdge = ClientSize.Width - 22;
            _download = MakeButton(info.CanSelfUpdate ? "立即更新" : "打开下载页", rightEdge - 96, 392, 96, true);
            _download.Click += delegate { OnMainAction(); };
            Controls.Add(_download);

            _later = MakeButton("稍后提醒", rightEdge - 96 - 10 - 100, 392, 100, false);
            _later.Click += delegate { Close(); };
            Controls.Add(_later);

            _skip = MakeButton("跳过此版本", rightEdge - 96 - 10 - 100 - 10 - 116, 392, 116, false);
            _skip.Click += delegate { UpdateCheck.SkipVersion(_info.Latest); Close(); };
            Controls.Add(_skip);

            AcceptButton = _download;
            CancelButton = _later;
        }

        void OnMainAction()
        {
            if (!_info.CanSelfUpdate)
            {
                UpdateCheck.OpenReleases();
                Close();
                return;
            }
            StartDownload();
        }

        void StartDownload()
        {
            _download.Enabled = false;
            _later.Enabled = false;
            _skip.Enabled = false;
            _progress.Visible = true;
            _progress.Value = 0;
            _status.Text = "正在下载更新…";

            string target = UpdateCheck.TempUpdatePath(_info.Latest);
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                bool ok = UpdateCheck.Download(_info.ExeUrl, target, delegate(int pct)
                {
                    try
                    {
                        BeginInvoke(new MethodInvoker(delegate
                        {
                            if (!IsDisposed) _progress.Value = Math.Max(0, Math.Min(100, pct));
                        }));
                    }
                    catch (Exception) { }
                });
                try
                {
                    BeginInvoke(new MethodInvoker(delegate { OnDownloaded(ok, target); }));
                }
                catch (Exception) { }
            });
        }

        void OnDownloaded(bool ok, string file)
        {
            if (ok)
            {
                string verifyError;
                if (!UpdateCheck.VerifyDownloadedUpdate(file, _info.ExeSha256, _info.ExeSize, out verifyError))
                {
                    ok = false;
                    UpdateCheck.LastDownloadError = verifyError;
                }
            }
            if (!ok)
            {
                _status.Text = "下载失败：" + (UpdateCheck.LastDownloadError ?? "未知错误") + "（可打开 Release 页面手动下载）";
                _progress.Visible = false;
                EnableButtons();
                return;
            }

            _progress.Value = 100;
            _status.Text = "下载完成，正在重启程序以完成更新…";
            string err;
            if ((_owner != null && !_owner.PrepareForUpdate(out err)) || !UpdateCheck.ApplyExeUpdate(file, out err))
            {
                _status.Text = "更新失败：" + err + "（可打开 Release 页面手动下载）";
                _progress.Visible = false;
                EnableButtons();
                return;
            }

            UpdateApplied = true;
            DialogResult = DialogResult.OK;
            Close();
        }

        void EnableButtons()
        {
            _download.Enabled = true;
            _later.Enabled = true;
            _skip.Enabled = true;
        }

        static string SizeText(long bytes)
        {
            if (bytes <= 0) return "未知大小";
            if (bytes >= 1024L * 1024L) return (bytes / 1048576.0).ToString("0.0") + " MB";
            return (bytes / 1024.0).ToString("0") + " KB";
        }

        static Button MakeButton(string text, int x, int y, int width, bool accent)
        {
            Button b = new Button();
            b.Text = text;
            b.Font = UiFont(9f, FontStyle.Bold);
            b.SetBounds(x, y, width, 32);
            if (accent)
            {
                b.BackColor = Accent;
                b.ForeColor = Color.White;
                b.FlatStyle = FlatStyle.Flat;
                b.FlatAppearance.BorderSize = 0;
            }
            return b;
        }

        static Font UiFont(float size)
        {
            return UiFont(size, FontStyle.Regular);
        }

        static Font UiFont(float size, FontStyle style)
        {
            try { return new Font("Microsoft YaHei UI", size, style); }
            catch (Exception) { return new Font(FontFamily.GenericSansSerif, size, style); }
        }

        static string NotesText(string notes)
        {
            if (string.IsNullOrEmpty(notes)) return "（本版本未提供更新说明，详见 Release 页面。）";
            string text = notes.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
            if (text.Length > 2400) text = text.Substring(0, 2400) + "\n…";
            return text.Replace("\n", "\r\n");
        }

        static string FormatDate(string iso)
        {
            if (string.IsNullOrEmpty(iso)) return "";
            DateTime parsed;
            if (DateTime.TryParse(iso, CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out parsed))
                return parsed.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return "";
        }

        static string Trim(string text, int max)
        {
            if (text == null) return "";
            text = text.Trim();
            return text.Length <= max ? text : text.Substring(0, max) + "…";
        }
    }
}
