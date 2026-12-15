using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PaintWorld.Launcher
{
    /// <summary>⚙ 관리자 설정: 설정 탭(번호·주소·자동 시작·설치 위치·백업·바로가기) + 앱 탭(버전·설치·복구).</summary>
    sealed class AdminForm : Form
    {
        readonly LauncherCore _core;
        readonly NumericUpDown _pcId = new NumericUpDown { Minimum = 1, Maximum = 99 };
        readonly TextBox _server = new TextBox();
        readonly Label _testResult = new Label { AutoSize = false }, _root = new Label(), _info = new Label();
        readonly CheckBox _autoStart = new CheckBox { Text = "로그인 시 자동 시작 (런처만 열림)", AutoSize = true };
        readonly TextBox _apps = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Font = new Font("맑은 고딕", 10f) };
        readonly ComboBox _appPick = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        readonly System.Windows.Forms.Timer _refresh = new System.Windows.Forms.Timer { Interval = 1000 };
        public bool ExitLauncher { get; private set; }

        public AdminForm(LauncherCore core)
        {
            _core = core;
            Text = "관리자 설정";
            Font = Ui.Body;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(760, 540);
            MinimizeBox = false;
            var tabs = new TabControl { Dock = DockStyle.Fill };
            tabs.TabPages.Add(SettingsTab());
            tabs.TabPages.Add(AppsTab());
            Controls.Add(tabs);
            _refresh.Tick += (s, e) => RenderApps();
            _refresh.Start();
            RenderApps();
        }

        TabPage SettingsTab()
        {
            var page = new TabPage("설정") { Padding = new Padding(12) };
            var cfg = _core.Config;
            int y = 16;
            Control Row(string label, Control c, int width)
            {
                page.Controls.Add(new Label { Text = label, Left = 16, Top = y + 4, Width = 120 });
                c.Left = 140;
                c.Top = y;
                c.Width = width;
                page.Controls.Add(c);
                y += 40;
                return c;
            }
            _pcId.Value = cfg != null && cfg.PcId >= 1 && cfg.PcId <= 99 ? cfg.PcId : 1;
            _server.Text = cfg?.ServerUrl ?? "http://";
            Row("PC 번호", _pcId, 80);
            Row("서버 주소", _server, 360);
            var test = new Button { Text = "연결 테스트", Left = 510, Top = y - 41, Width = 120, Height = 32 };
            test.Click += async (s, e) => { _testResult.Text = "확인 중…"; _testResult.Text = await _core.TestConnection(_server.Text.Trim()); };
            page.Controls.Add(test);
            _testResult.SetBounds(140, y - 6, 560, 24);
            _testResult.ForeColor = Ui.Muted;
            page.Controls.Add(_testResult);
            y += 22;
            var save = new Button { Text = "주소·번호 저장", Left = 140, Top = y, Width = 160, Height = 34 };
            save.Click += (s, e) =>
            {
                try
                {
                    _core.ChangeSettings(_server.Text.Trim(), (int)_pcId.Value);
                    MessageBox.Show(this, "저장했어요. 바뀐 번호는 다음에 앱을 열 때부터 적용돼요.\n주소나 번호가 바뀌면 설치 확인을 다시 받아요.", "관리자 설정");
                }
                catch (FormatException ex) { MessageBox.Show(this, ex.Message, "관리자 설정"); }
            };
            page.Controls.Add(save);
            y += 52;

            _autoStart.Checked = Shortcuts.AutoStart;
            _autoStart.SetBounds(16, y, 400, 28);
            _autoStart.CheckedChanged += (s, e) => Try(() => Shortcuts.SetAutoStart(_autoStart.Checked, _core.OwnExe));
            page.Controls.Add(_autoStart);
            y += 40;

            _root.SetBounds(16, y + 4, 560, 24);
            _root.Text = "설치 위치: " + _core.Paths.Root;
            page.Controls.Add(_root);
            var move = new Button { Text = "옮기기…", Left = 590, Top = y, Width = 120, Height = 32 };
            move.Click += async (s, e) => await MoveRoot();
            page.Controls.Add(move);
            y += 44;

            var buttons = new FlowLayoutPanel { Left = 12, Top = y, Width = 720, Height = 90, WrapContents = true };
            buttons.Controls.Add(Btn("예전 백업 가져오기…", ImportBackups));
            buttons.Controls.Add(Btn("로그 폴더 열기", () => OpenFolder(_core.Paths.LogsDir)));
            buttons.Controls.Add(Btn("바로가기 만들기", () => { Shortcuts.CreateAll(_core.Accepted, _core.OwnExe); MessageBox.Show(this, "바탕 화면에 만들었어요.", "관리자 설정"); }));
            buttons.Controls.Add(Btn("바로가기 제거", () => Shortcuts.RemoveAll(_core.Accepted, _core.OwnExe)));
            buttons.Controls.Add(Btn("런처 종료", () =>
            {
                if (MessageBox.Show(this, "런처를 끌까요?" + (_core.ManagementMode ? "\n관리 모드에서는 꺼진 동안 서버에 상태가 보이지 않아요." : ""), "관리자 설정", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                ExitLauncher = true;
                Close();
            }));
            page.Controls.Add(buttons);
            y += 96;

            _info.SetBounds(16, y, 720, 110);
            _info.ForeColor = Ui.Muted;
            _info.Font = Ui.Small;
            page.Controls.Add(_info);
            return page;
        }

        TabPage AppsTab()
        {
            var page = new TabPage("앱") { Padding = new Padding(12) };
            _appPick.SetBounds(16, 16, 220, 30);
            foreach (var a in _core.Accepted?.AvailableApps ?? Enumerable.Empty<AppEntry>()) _appPick.Items.Add(new Pick(a));
            if (_appPick.Items.Count > 0) _appPick.SelectedIndex = 0;
            _appPick.SelectedIndexChanged += (s, e) => RenderApps();
            page.Controls.Add(_appPick);
            _apps.SetBounds(16, 56, 720, 300);
            page.Controls.Add(_apps);
            var buttons = new FlowLayoutPanel { Left = 12, Top = 364, Width = 724, Height = 120, WrapContents = true };
            bool managed = _core.ManagementMode;
            var get = Btn("지금 받기", () => RunInstall(false));
            var reinstall = Btn("다시 설치", () => RunInstall(true));
            var all = Btn("모두 미리 받기", () => _ = _core.PreinstallAll());
            foreach (var b in new[] { get, reinstall, all }) b.Enabled = !managed; // 관리 모드에서는 서버 관리 화면으로 받는다
            buttons.Controls.Add(get);
            buttons.Controls.Add(reinstall);
            buttons.Controls.Add(all);
            buttons.Controls.Add(Btn("파일 검사", CheckFiles));
            buttons.Controls.Add(Btn("이전 버전으로 복구", Restore));
            buttons.Controls.Add(Btn("복구 표시 해제(다시 받기 허용)", () => { if (Selected != null) _core.ClearFailed(Selected.Id); }));
            buttons.Controls.Add(Btn("폴더 열기", () => { if (Selected != null) OpenFolder(_core.Paths.AppDir(Selected.Folder)); }));
            page.Controls.Add(buttons);
            if (managed) page.Controls.Add(new Label { Text = "관리 모드: 앱 받기는 서버 PC 관리 화면에서 해요.", Left = 250, Top = 20, Width = 480, ForeColor = Ui.Muted });
            return page;
        }

        sealed class Pick
        {
            public readonly AppEntry App;
            public Pick(AppEntry app) { App = app; }
            public override string ToString() => App.Name;
        }

        AppEntry Selected => (_appPick.SelectedItem as Pick)?.App;

        Button Btn(string text, Action action)
        {
            var b = new Button { Text = text, AutoSize = true, Height = 34, Margin = new Padding(4) };
            b.Click += (s, e) => Try(action);
            return b;
        }

        void Try(Action action)
        {
            try { action(); }
            catch (Exception e) when (!(e is OutOfMemoryException)) { MessageBox.Show(this, e.Message, "관리자 설정"); }
        }

        void RenderApps()
        {
            var m = _core.Accepted;
            _info.Text = $"런처 설치 확인 코드 {_core.OwnCode}   SHA-256 {_core.OwnSha}\n"
                         + $"승인 r{_core.State.AcceptedRevision}{(m != null ? $" ({m.ReleaseId})" : "")}   "
                         + (_core.ManagementMode ? $"관리 모드 · 등록 {_core.RegistrationStatus ?? "확인 중"} · 코드 {_core.DeviceCode ?? "-"} · 단계 {_core.EffectivePhase}" : "단독 모드")
                         + $"\n설치 ID {_core.Config?.DeviceId}   로그 {_core.Log.FilePath}";
            var app = Selected;
            if (app == null) { _apps.Text = "승인된 앱이 없어요."; return; }
            var st = _core.State.App(app.Id);
            var installed = _core.Installed(app);
            var rt = _core.Runtime(app.Id);
            long free = Installer.FreeBytes(_core.Paths.Root);
            var text = $"승인 버전: {app.Version} (r{m.Revision})\r\n"
                       + $"설치 버전: {(installed != null ? installed.Version : "없음")}{(installed != null && installed.ZipSha != app.Sha256 ? "  ← 승인본과 다름" : "")}\r\n"
                       + $"실행 확인: {RunText(installed?.RunStatus)}\r\n"
                       + $"이전 정상본: {(st.Prev != null ? st.Prev.Version : "없음")}\r\n"
                       + (st.FailedSha == app.Sha256 ? "복구 표시: 이 승인본은 실행 실패로 되돌렸어요. 다시 받으려면 [복구 표시 해제].\r\n" : "")
                       + $"크기: 받기 {Mb(app.Bytes)}, 설치 {Mb(app.InstalledBytes)}   남은 공간: {Mb(free)}\r\n"
                       + $"상태: {rt.Stage ?? "-"} {rt.Message}\r\n"
                       + $"SHA-256: {app.Sha256}\r\n\r\n변경 내용:\r\n{m.Notes}";
            if (_apps.Text != text) _apps.Text = text;
        }

        static string RunText(string s) => s == "verified" ? "확인됨" : s == "restored" ? "이전 버전으로 복구됨" : s == "unverified" ? "설치 완료·실행 미확인" : "설치 안 됨";
        static string Mb(long bytes) => $"{bytes / 1048576.0:0.#} MB";

        void RunInstall(bool force)
        {
            var app = Selected;
            if (app == null) return;
            _ = Task.Run(async () =>
            {
                bool ok = await _core.Install(app, null, CancellationToken.None, force: force);
                BeginInvoke((Action)(() => MessageBox.Show(this, ok ? $"{app.Name}: 설치 완료 (실행 미확인)" : $"{app.Name}: {_core.Runtime(app.Id).Message}", "관리자 설정")));
            });
        }

        void CheckFiles()
        {
            var app = Selected;
            if (app == null) return;
            var bad = _core.CheckFiles(app);
            MessageBox.Show(this, bad.Count == 0 ? "모든 파일이 설치 기록과 같아요." : $"다른 파일 {bad.Count}개:\n" + string.Join("\n", bad.Take(20)) + "\n\n[다시 설치]로 고칠 수 있어요.", "파일 검사");
        }

        void Restore()
        {
            var app = Selected;
            if (app == null) return;
            if (MessageBox.Show(this, $"{app.Name}을 이전 정상본으로 되돌릴까요?\n같은 승인본은 자동으로 다시 받지 않아요.", "복구", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            _ = Task.Run(async () =>
            {
                string msg;
                try { await _core.RestorePrevious(app, "manual"); msg = "되돌렸어요."; }
                catch (InstallException e) { msg = e.Message; }
                BeginInvoke((Action)(() => MessageBox.Show(this, msg, "복구")));
            });
        }

        void ImportBackups()
        {
            var paint = _core.Accepted?.App("paint");
            if (paint == null) throw new InvalidOperationException("색칠 앱 승인 정보가 없어요.");
            using (var d = new FolderBrowserDialog { Description = "예전 색칠 앱 Backups 폴더를 고르세요." })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                var (copied, skipped, renamed) = BackupImport.Import(d.SelectedPath, _core.ImportTarget(paint));
                _core.Log.Info($"백업 가져오기: {copied}개 복사, {renamed}개 새 이름, {skipped}개 같음");
                MessageBox.Show(this, $"{copied}개 복사, {renamed}개는 이름을 바꿔 복사, {skipped}개는 이미 있어요.\n원본은 그대로 남아 있어요.", "백업 가져오기");
            }
        }

        async Task MoveRoot()
        {
            using (var d = new FolderBrowserDialog { Description = "새 설치 위치 (빈 폴더 권장)" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    await Task.Run(() => _core.ChangeInstallRoot(d.SelectedPath));
                    _root.Text = "설치 위치: " + _core.Paths.Root;
                    MessageBox.Show(this, "옮겼어요. 이전 위치의 파일은 확인한 뒤 직접 지우세요.", "설치 위치");
                }
                catch (Exception e) when (e is InstallException || e is IOException || e is UnauthorizedAccessException)
                {
                    MessageBox.Show(this, "옮기지 못했어요. 지금 위치를 그대로 써요.\n" + e.Message, "설치 위치");
                }
            }
        }

        static void OpenFolder(string path)
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true });
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _refresh.Dispose();
            base.Dispose(disposing);
        }
    }
}
