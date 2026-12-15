using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PaintWorld.Launcher
{
    static class Ui
    {
        public static Icon AppIcon()
        {
            try { return Icon.ExtractAssociatedIcon(System.Reflection.Assembly.GetExecutingAssembly().Location); }
            catch (Exception) { return SystemIcons.Application; }
        }

        public static bool AskAdminCode(Form owner, LauncherCore core)
        {
            if (core.AdminHash == null)
                return DialogUi.Confirm(owner, "첫 설정", "관리자 코드 정보가 없습니다. 서버 주소와 PC 번호를 먼저 확인하세요.", "설정 열기");
            using (var f = new ConfirmForm(core, false)) return f.ShowDialog(owner) == DialogResult.OK;
        }
    }

    // 설치본 최초 대조와 이후 로컬 관리자 잠금 해제에 같은 입력 방식을 사용한다.
    sealed class ConfirmForm : Form
    {
        public ConfirmForm(LauncherCore core, bool install = true)
        {
            Text = install ? "설치 확인" : "관리자 설정";
            Font = LibraryTheme.Body;
            ForeColor = LibraryTheme.Ink;
            BackColor = LibraryTheme.Background;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            int width = install ? 640 : 410;
            int y = install ? 294 : 104;
            ClientSize = new Size(width + 56, y + 174);
            this.Caption(Text, 26, 16, width, 42, LibraryTheme.Compact);
            this.Caption(install ? "서버 PC의 배포 관리와 값이 다르면 취소하고 런처를 다시 받으세요." :
                "이 PC의 설정을 변경하려면 관리자 코드를 입력하세요.", 28, 60, width, 32,
                LibraryTheme.Body, LibraryTheme.Soft);
            if (install)
            {
                this.Identity(core.OwnCode, core.OwnSha, 28, 106, width);
                this.Caption($"PC {core.Config.PcId:00}번", 28, 228, 116, 38, LibraryTheme.Strong, LibraryTheme.Blue);
                this.Field("서버 주소", core.Config.ServerUrl, 144, 228, width - 116, true);
            }
            this.Caption("관리자 코드", 28, y, 116, 38, LibraryTheme.Strong);
            var code = this.Field("관리자 코드", "", 144, y, width - 116, secret: true);
            var error = this.Caption("", 28, y + 42, width, 42);
            var cancel = this.Command("취소", width - 216, y + 104, 100, null);
            cancel.DialogResult = DialogResult.Cancel;
            CancelButton = cancel;
            var ok = this.Command(install ? "설치 확인" : "설정 열기", width - 104, y + 104, 132, (s, e) =>
            {
                if (!core.CheckAdminCode(code.Text))
                {
                    error.Feedback("관리자 코드가 일치하지 않습니다. 다시 입력하세요.", false);
                    code.Focus();
                    code.SelectAll();
                    return;
                }
                if (install) core.ConfirmInstall();
                DialogResult = DialogResult.OK;
            }, true);
            ok.Enabled = false;
            code.TextChanged += (s, e) => { error.Text = ""; ok.Enabled = code.TextLength > 0; };
            Shown += (s, e) => code.Focus();
            AcceptButton = ok;
        }
    }

    /// <summary>바로가기 --run: 작은 진행 창. 앱이 열리면 true, 막히거나 취소되면 false.</summary>
    sealed class RunForm : Form
    {
        readonly LauncherCore _core;
        readonly string _id;
        readonly Label _text = new Label { Left = 16, Top = 16, Width = 330, Height = 48 };
        readonly ProgressBar _bar = new ProgressBar { Left = 16, Top = 70, Width = 330, Height = 14 };
        bool _cancelled;

        public RunForm(LauncherCore core, string appId)
        {
            _core = core;
            _id = appId;
            Text = "PaintWorld 런처";
            Icon = Ui.AppIcon();
            Font = LibraryTheme.Body;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(362, 140);
            var cancel = new Button { Text = "취소", Left = 262, Top = 96, Width = 84, Height = 32 };
            cancel.Click += (s, e) => { _cancelled = true; _core.CancelDownload(_id); };
            Controls.AddRange(new Control[] { _text, _bar, cancel });
            _text.Text = "확인하고 있어요…";
        }

        public async Task<bool> WaitDone(Task<bool> start)
        {
            var app = _core.Accepted?.App(_id);
            while (true)
            {
                var rt = _core.Runtime(_id);
                if (_cancelled) return false;
                if (start.IsCompleted && !start.Result) return false;
                if (rt.Stage == "running" || (app != null && Runner.IsRunning(_core.Paths, app))) return true;
                if (start.IsCompleted && rt.PendingRunRequest == null && rt.Stage == null) return app != null && Runner.IsRunning(_core.Paths, app);
                _bar.Visible = rt.Stage == "download";
                if (rt.Stage == "download" && rt.Total > 0) _bar.Value = (int)Math.Min(100, rt.Received * 100 / rt.Total);
                _text.Text = rt.Stage == "waiting" ? (rt.QueuePosition is int n && n > 0 ? $"순서를 기다리고 있어요 (앞에 {n}대)" : "순서를 기다리고 있어요")
                    : rt.Stage == "download" ? "받는 중이에요" : rt.Stage == "install" || rt.Stage == "verify" ? "설치하고 있어요" : "확인하고 있어요…";
                await Task.Delay(300);
            }
        }
    }
}
