using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PaintWorld.Launcher
{
    static class Ui
    {
        public static readonly Font Body = new Font("맑은 고딕", 11f);
        public static readonly Font Small = new Font("맑은 고딕", 9.5f);
        public static readonly Font Title = new Font("맑은 고딕", 18f, FontStyle.Bold);
        public static readonly Font Button = new Font("맑은 고딕", 14f, FontStyle.Bold);
        public static readonly Color Back = Color.FromArgb(246, 244, 239), Card = Color.White, Accent = Color.FromArgb(40, 110, 200), Muted = Color.FromArgb(110, 110, 110);

        public static Icon AppIcon()
        {
            try { return Icon.ExtractAssociatedIcon(System.Reflection.Assembly.GetExecutingAssembly().Location); }
            catch (Exception) { return SystemIcons.Application; }
        }

        /// <summary>관리자 코드 묻기 (맞으면 true).</summary>
        public static bool AskAdminCode(IWin32Window owner, LauncherCore core)
        {
            if (core.AdminHash == null)
            {
                MessageBox.Show(owner, "관리자 코드 정보가 없어 설정만 열어요. 서버 주소와 PC 번호를 먼저 맞춰 주세요.", "관리자 설정");
                return true; // 설정 파일과 승인 목록이 모두 없을 때만 (잠금 값이 없음)
            }
            var code = Prompt(owner, "관리자 설정", "관리자 코드를 입력하세요.", password: true);
            if (code == null) return false;
            if (core.CheckAdminCode(code)) return true;
            MessageBox.Show(owner, "코드가 맞지 않아요.", "관리자 설정");
            return false;
        }

        public static string Prompt(IWin32Window owner, string title, string label, bool password = false, string value = "")
        {
            using (var f = new Form { Text = title, Font = Body, FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false, StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(380, 150) })
            {
                var l = new Label { Text = label, Left = 16, Top = 16, Width = 350, Height = 26 };
                var t = new TextBox { Left = 16, Top = 48, Width = 348, UseSystemPasswordChar = password, Text = value };
                var ok = new Button { Text = "확인", Left = 188, Top = 100, Width = 84, Height = 34, DialogResult = DialogResult.OK };
                var cancel = new Button { Text = "취소", Left = 280, Top = 100, Width = 84, Height = 34, DialogResult = DialogResult.Cancel };
                f.Controls.AddRange(new Control[] { l, t, ok, cancel });
                f.AcceptButton = ok;
                f.CancelButton = cancel;
                return f.ShowDialog(owner) == DialogResult.OK ? t.Text : null;
            }
        }
    }

    /// <summary>학생 화면: 위 줄(PC 번호·서버 상태·⚙) + 앱 카드.</summary>
    sealed class MainForm : Form
    {
        readonly LauncherCore _core;
        readonly Label _pc = new Label(), _server = new Label(), _notice = new Label();
        readonly FlowLayoutPanel _cards = new FlowLayoutPanel();
        readonly Timer _refresh = new Timer { Interval = 400 };
        readonly Dictionary<string, AppCard> _byId = new Dictionary<string, AppCard>();
        string _layoutKey;
        volatile bool _dirty = true;
        bool _confirmShown;
        public event Action ExitRequested;

        public MainForm(LauncherCore core)
        {
            _core = core;
            Text = "PaintWorld 런처";
            Icon = Ui.AppIcon();
            Font = Ui.Body;
            BackColor = Ui.Back;
            ClientSize = new Size(900, 560);
            MinimumSize = new Size(640, 420);
            StartPosition = FormStartPosition.CenterScreen;

            var top = new Panel { Dock = DockStyle.Top, Height = 56, Padding = new Padding(16, 10, 16, 6) };
            _pc.SetBounds(16, 14, 220, 30);
            _pc.Font = Ui.Title;
            _pc.AutoSize = true;
            _server.SetBounds(260, 20, 420, 26);
            _server.AutoSize = true;
            var gear = new Button { Text = "⚙", Font = new Font("Segoe UI Symbol", 14f), Width = 44, Height = 40, Anchor = AnchorStyles.Top | AnchorStyles.Right, FlatStyle = FlatStyle.Flat };
            gear.FlatAppearance.BorderSize = 0;
            gear.Left = ClientSize.Width - 60;
            gear.Top = 8;
            gear.Click += (s, e) => OpenAdmin();
            new ToolTip().SetToolTip(gear, "관리자 설정");
            top.Controls.AddRange(new Control[] { _pc, _server, gear });

            _notice.Dock = DockStyle.Top;
            _notice.Height = 0;
            _notice.Padding = new Padding(20, 8, 20, 8);
            _notice.BackColor = Color.FromArgb(255, 243, 205);
            _notice.Font = Ui.Body;

            _cards.Dock = DockStyle.Fill;
            _cards.Padding = new Padding(28, 24, 28, 24);
            _cards.AutoScroll = true;
            _cards.WrapContents = true;

            Controls.Add(_cards);
            Controls.Add(_notice);
            Controls.Add(top);

            core.Changed += () => _dirty = true;
            _refresh.Tick += (s, e) => { if (_dirty) { _dirty = false; Render(); } };
            _refresh.Start();
            Shown += (s, e) => { Render(); CheckSetup(); };
        }

        void CheckSetup()
        {
            if (_core.NeedsSetup)
            {
                MessageBox.Show(this, "설정 파일을 읽지 못했어요. 선생님이 서버 주소와 PC 번호를 확인해야 해요.", "PaintWorld 런처", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                OpenAdmin();
            }
            if (!_core.NeedsSetup && _core.NeedsConfirm && !_confirmShown)
            {
                _confirmShown = true;
                using (var f = new ConfirmForm(_core))
                    if (f.ShowDialog(this) == DialogResult.OK) _core.FirstRunSetup();
            }
            else if (!_core.NeedsSetup && !_core.NeedsConfirm && (!_core.Config.ShortcutsCreated || !_core.Config.BackupsImported) && _core.Accepted != null)
                _core.FirstRunSetup();
        }

        void OpenAdmin()
        {
            if (!Ui.AskAdminCode(this, _core)) return;
            using (var f = new AdminForm(_core))
            {
                f.ShowDialog(this);
                if (f.ExitLauncher) { ExitRequested?.Invoke(); return; }
            }
            _confirmShown = false;
            CheckSetup();
            _dirty = true;
        }

        void Render()
        {
            var cfg = _core.Config;
            _pc.Text = cfg != null && cfg.PcId > 0 ? $"PC {cfg.PcId:D2}번" : "PC 번호 없음";
            _server.Text = _core.ServerOnline ? "● 서버 연결됨" : "○ 서버에 연결할 수 없어요";
            _server.ForeColor = _core.ServerOnline ? Color.FromArgb(30, 140, 70) : Color.FromArgb(190, 60, 40);
            _server.Left = _pc.Right + 24;

            string notice = _core.Notice;
            if (_core.SelfUpdatePending && !_core.ManagementMode) notice = notice ?? "런처를 새 버전으로 바꾸는 중이에요…";
            if (_core.ManagementMode && _core.RegistrationStatus != "approved" && _core.DeviceCode != null && !_core.State.PolicyReceived)
                notice = $"이 PC 등록 코드: {_core.DeviceCode}   선생님 화면의 코드와 같은지 확인해요.";
            _notice.Text = notice ?? "";
            _notice.Height = string.IsNullOrEmpty(notice) ? 0 : 40;

            var apps = _core.Accepted?.AvailableApps.ToList() ?? new List<AppEntry>();
            var key = string.Join("|", apps.Select(a => a.Id + a.Name));
            if (key != _layoutKey)
            {
                _layoutKey = key;
                _cards.SuspendLayout();
                foreach (var c in _byId.Values) c.Dispose();
                _cards.Controls.Clear();
                _byId.Clear();
                foreach (var app in apps)
                {
                    var card = new AppCard(_core, app.Id);
                    _byId[app.Id] = card;
                    _cards.Controls.Add(card);
                    if (_cards.Controls.Count % 2 == 0) _cards.SetFlowBreak(card, true); // 세 번째부터 다음 줄
                }
                if (apps.Count == 0)
                    _cards.Controls.Add(new Label { Text = _core.Notice ?? "서버에 연결할 수 없어요. 선생님께 알려 주세요.", AutoSize = true, Font = Ui.Body, ForeColor = Ui.Muted, Margin = new Padding(8) });
                _cards.ResumeLayout();
            }
            foreach (var app in apps) _byId[app.Id].Render(app);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _refresh.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>앱 카드: 아이콘·이름·상태 문구·진행 막대·[시작하기]/[취소].</summary>
    sealed class AppCard : Panel
    {
        readonly LauncherCore _core;
        readonly string _id;
        readonly PictureBox _icon = new PictureBox { SizeMode = PictureBoxSizeMode.Zoom };
        readonly Label _name = new Label(), _status = new Label();
        readonly ProgressBar _bar = new ProgressBar();
        readonly Button _start = new Button(), _cancel = new Button();
        string _iconFor;

        public AppCard(LauncherCore core, string id)
        {
            _core = core;
            _id = id;
            Size = new Size(390, 300);
            Margin = new Padding(14);
            BackColor = Ui.Card;
            _icon.SetBounds(24, 24, 64, 64);
            _icon.Image = SystemIcons.Application.ToBitmap();
            _name.SetBounds(104, 36, 270, 40);
            _name.Font = Ui.Title;
            _status.SetBounds(24, 110, 342, 70);
            _status.ForeColor = Ui.Muted;
            _bar.SetBounds(24, 186, 342, 14);
            _start.SetBounds(24, 222, 342, 56);
            _start.Font = Ui.Button;
            _start.Text = "시작하기";
            _start.BackColor = Ui.Accent;
            _start.ForeColor = Color.White;
            _start.FlatStyle = FlatStyle.Flat;
            _start.FlatAppearance.BorderSize = 0;
            _start.Click += async (s, e) => await Start();
            _cancel.SetBounds(24, 222, 342, 56);
            _cancel.Font = Ui.Button;
            _cancel.Text = "취소";
            _cancel.FlatStyle = FlatStyle.Flat;
            _cancel.Click += (s, e) => _core.CancelDownload(_id);
            Controls.AddRange(new Control[] { _icon, _name, _status, _bar, _start, _cancel });
        }

        async Task Start()
        {
            _start.Enabled = false;
            try { await Task.Run(() => _core.StartApp(_id)); }
            finally { _start.Enabled = true; }
        }

        public void Render(AppEntry app)
        {
            _name.Text = app.Name;
            var rt = _core.Runtime(_id);
            var installed = _core.Installed(app);
            var exe = installed != null ? Runner.ExePath(_core.Paths, app) : null;
            if (exe != _iconFor)
            {
                _iconFor = exe;
                try { _icon.Image = exe != null && File.Exists(exe) ? Icon.ExtractAssociatedIcon(exe).ToBitmap() : SystemIcons.Application.ToBitmap(); }
                catch (Exception) { _icon.Image = SystemIcons.Application.ToBitmap(); }
            }
            string text;
            bool busy = true, showBar = false;
            int percent = 0;
            switch (rt.Stage)
            {
                case "waiting":
                    text = rt.QueuePosition is int n ? (n == 0 ? "곧 시작해요" : $"순서를 기다리고 있어요 (앞에 {n}대)") : "순서를 기다리고 있어요 (잠시만요)";
                    break;
                case "download":
                    percent = rt.Total > 0 ? (int)Math.Min(100, rt.Received * 100 / rt.Total) : 0;
                    text = $"받는 중 {percent}%";
                    showBar = true;
                    break;
                case "verify":
                case "install":
                    text = "설치하고 있어요";
                    showBar = true;
                    percent = 100;
                    break;
                case "running":
                    text = "여는 중이에요";
                    break;
                default:
                    busy = false;
                    text = _core.BlockReason(app) ?? rt.Message ?? (installed == null ? "처음 누르면 받아서 열어요." : "");
                    break;
            }
            _status.Text = text;
            _bar.Visible = showBar;
            _bar.Value = Math.Max(0, Math.Min(100, percent));
            bool canCancel = busy && rt.StudentStarted && rt.Stage != "running" && (rt.Stage == "waiting" || rt.Cancel != null);
            _cancel.Visible = canCancel;
            _start.Visible = !canCancel;
            _start.Enabled = !busy && _core.BlockReason(app) == null;
            _start.BackColor = _start.Enabled ? Ui.Accent : Color.FromArgb(200, 200, 200);
        }
    }

    /// <summary>처음 실행: 자기 EXE 코드·서버 주소·PC 번호를 보여 주고 관리자 코드로 확인.</summary>
    sealed class ConfirmForm : Form
    {
        public ConfirmForm(LauncherCore core)
        {
            Text = "설치 확인";
            Font = Ui.Body;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(620, 360);
            var info = new Label
            {
                Left = 20, Top = 16, Width = 580, Height = 210,
                Text = "선생님 확인이 필요해요. 서버 PC 관리 화면의 값과 같은지 대조하세요.\n\n"
                       + $"설치 확인 코드:  {core.OwnCode}\n"
                       + $"런처 SHA-256:  {core.OwnSha}\n"
                       + $"서버 주소:  {core.Config.ServerUrl}\n"
                       + $"PC 번호:  {core.Config.PcId}번\n\n"
                       + "다르면 [취소]를 누르고 런처를 다시 받으세요.",
            };
            var sha = new TextBox { Left = 20, Top = 232, Width = 580, ReadOnly = true, Text = core.OwnSha, Font = new Font("Consolas", 9.5f) };
            var codeLabel = new Label { Left = 20, Top = 272, Width = 120, Text = "관리자 코드" };
            var code = new TextBox { Left = 140, Top = 268, Width = 200, UseSystemPasswordChar = true };
            var ok = new Button { Text = "확인", Left = 400, Top = 306, Width = 96, Height = 36 };
            var cancel = new Button { Text = "취소", Left = 504, Top = 306, Width = 96, Height = 36, DialogResult = DialogResult.Cancel };
            ok.Click += (s, e) =>
            {
                if (!core.CheckAdminCode(code.Text)) { MessageBox.Show(this, "코드가 맞지 않아요.", "설치 확인"); return; }
                core.ConfirmInstall();
                DialogResult = DialogResult.OK;
            };
            Controls.AddRange(new Control[] { info, sha, codeLabel, code, ok, cancel });
            AcceptButton = ok;
            CancelButton = cancel;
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
            Font = Ui.Body;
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
