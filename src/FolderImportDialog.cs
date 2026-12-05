using System;
using System.Drawing;
using System.Windows.Forms;

namespace MusicPlayer
{
    internal sealed class FolderImportDialog : Form
    {
        readonly CheckBox include;

        FolderImportDialog(Theme theme, string selection, bool includeSubfolders)
        {
            Text = "导入音乐文件夹";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(456, 196);
            BackColor = theme.Panel;
            ForeColor = theme.Text;
            Font = theme.BaseFont;

            var folder = new Label { Text = selection, AutoEllipsis = true, ForeColor = theme.SubText, TextAlign = ContentAlignment.MiddleLeft };
            folder.SetBounds(24, 16, 408, 28);
            include = new CheckBox { Text = "包含子文件夹", Checked = includeSubfolders, ForeColor = theme.Text, UseVisualStyleBackColor = true, TabIndex = 0 };
            include.SetBounds(24, 52, 408, 32);
            var hint = new Label { ForeColor = theme.SubText, TextAlign = ContentAlignment.MiddleLeft };
            hint.SetBounds(44, 86, 388, 24);
            include.CheckedChanged += delegate { SetHint(hint); };
            SetHint(hint);

            var cancel = new FlatButton(theme) { Text = "取消", DialogResult = DialogResult.Cancel, Ghost = true, TabIndex = 1 };
            cancel.SetBounds(236, 128, 88, 44);
            var import = new FlatButton(theme) { Text = "导入", DialogResult = DialogResult.OK, IsAccent = true, TabIndex = 2 };
            import.SetBounds(336, 128, 96, 44);
            Controls.AddRange(new Control[] { folder, include, hint, cancel, import });
            AcceptButton = import;
            CancelButton = cancel;
            ActiveControl = include;
        }

        void SetHint(Label hint)
        {
            hint.Text = include.Checked ? "扫描所选文件夹及其子文件夹。" : "仅扫描所选文件夹中的歌曲。";
        }

        public static bool? Choose(IWin32Window owner, Theme theme, string selection, bool initial)
        {
            using (var dialog = new FolderImportDialog(theme, selection, initial))
                return dialog.ShowDialog(owner) == DialogResult.OK ? (bool?)dialog.include.Checked : null;
        }
    }
}
