using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static PaintWorld.Launcher.LibraryTheme;

namespace PaintWorld.Launcher
{
    sealed class AdminForm : LauncherDialog
    {
        readonly LauncherCore _core;
        readonly Panel[] _pages;
        readonly Button[] _nav = new Button[4];
        readonly Label _result;
        readonly Button _close;
        readonly System.Windows.Forms.Timer _refresh = new System.Windows.Forms.Timer { Interval = 1000 };
        TextBox _server, _root, _release, _device;
        NumericUpDown _pcId;
        CheckBox _autoStart;
        Label _testResult, _policy, _approved, _installed, _previous, _transfer, _registration, _space, _sizes;
        Button _detailButton;
        string _appId;
        FlowLayoutPanel _appPick;
        Button _save, _test, _get, _again, _all, _inspect, _restore, _clear, _folder, _import, _move;
        Manifest _displayed;
        int _current, _testId;
        bool _working;
        public bool ExitLauncher { get; private set; }

        public AdminForm(LauncherCore core) : base("관리자 설정")
        {
            _core = core;
            RailPanel.Caption("이 PC 관리", 20, 22, 180, 28, Small, Soft);
            string[] names = { "연결 및 시작", "앱 관리", "저장 위치 및 백업", "진단 정보" };
            for (int i = 0; i < names.Length; i++)
            {
                int index = i;
                var b = RailPanel.Command("    " + names[i], 0, 66 + i * 54, RailWidth, (s, e) => Navigate(index), false, 54);
                b.TextAlign = ContentAlignment.MiddleLeft;
                b.Font = Strong;
                _nav[i] = b;
            }
            var exit = RailPanel.Command("런처 종료", 20, 464, 180, (s, e) => Exit());
            exit.ForeColor = Amber;
            exit.BackColor = Surface;
            _pages = new[] { ConnectionPage(), AppsPage(), StoragePage(), DiagnosticsPage() };
            _result = Content.Caption("", 0, 448, 510, 72, Body, Soft);
            _close = Content.Command("닫기", 526, 464, 114, (s, e) => Close());
            CancelButton = _close;
            FormClosing += OnClosing;
            _refresh.Tick += (s, e) => RefreshStatus();
            _refresh.Start();
            Navigate(0);
        }

        void Navigate(int next)
        {
            if (_working) return;
            _current = next;
            for (int i = 0; i < _pages.Length; ++i)
            {
                _pages[i].Visible = i == next;
                _nav[i].BackColor = i == next ? Selected : Rail;
                _nav[i].ForeColor = i == next ? Blue : Ink;
                _nav[i].AccessibleDescription = i == next ? "선택됨" : "";
            }
            _result.Text = "";
            RefreshStatus();
        }

        Panel ConnectionPage()
        {
            var p = Page("연결 및 시작", "서버 주소와 PC 번호를 바꾸면 창을 닫은 뒤 설치 확인을 다시 진행합니다.");
            p.Caption("서버 주소", 0, 116, 410, 28, Strong);
            p.Caption("PC 번호", 534, 116, 106, 28, Strong);
            _server = p.Field("서버 주소", _core.Config?.ServerUrl ?? "http://", 0, 154, 380);
            _test = p.Command("연결 테스트", 392, 154, 122, async (s, e) => await TestServer(), false, 38);
            _pcId = p.PcNumber(_core.Config?.PcId ?? 1, 534, 154);
            _testResult = p.Caption("", 0, 198, PageWidth, 58, Body, Soft);
            _testResult.Feedback("저장하기 전에 입력한 서버에 연결할 수 있는지 확인하세요.");
            _server.TextChanged += (s, e) =>
            {
                _testId++;
                _testResult.Feedback("변경한 주소로 연결을 다시 확인할 수 있습니다.");
                _test.Enabled = true;
                UpdateSave();
            };
            _pcId.ValueChanged += (s, e) => UpdateSave();
            _save = p.Command("주소·번호 저장", 0, 264, 178, (s, e) => SaveConnection(), true);
            p.Caption("변경한 번호는 다음 앱 실행부터 적용됩니다.", 194, 264, 440, 40, Small, Soft);
            var start = p.Place(new Panel { BackColor = Surface }, 0, 336, PageWidth, 100);
            _autoStart = start.Option("Windows 로그인 시 런처 자동 시작", Shortcuts.AutoStart, 18, 14, 570);
            start.Caption("이 설정은 즉시 적용됩니다. 색칠 앱과 게임은 자동으로 열지 않습니다.", 42, 49, 582, 34, Small, Soft);
            _autoStart.Click += (s, e) => Attempt(() =>
            {
                try { Shortcuts.SetAutoStart(_autoStart.Checked, _core.OwnExe); }
                finally { _autoStart.Checked = Shortcuts.AutoStart; }
                _result.Feedback(_autoStart.Checked ? "자동 시작을 켰습니다." : "자동 시작을 껐습니다.", true);
            });
            return p;
        }

        bool Edited => _server.Text.Trim() != (_core.Config?.ServerUrl ?? "http://") ||
            _pcId.Value != (_core.Config?.PcId ?? 1);

        void UpdateSave() => _save.Enabled = Edited || _core.NeedsSetup;

        async Task TestServer()
        {
            int id = ++_testId;
            _test.Enabled = false;
            _testResult.Feedback("연결을 확인하고 있습니다…");
            var message = await _core.TestConnection(_server.Text.Trim());
            if (IsDisposed || id != _testId) return;
            _test.Enabled = true;
            _testResult.Feedback(message, message.StartsWith("캐릭터 서버 연결됨", StringComparison.Ordinal));
        }

        void SaveConnection()
        {
            Attempt(() =>
            {
                _core.ChangeSettings(_server.Text, (int)_pcId.Value);
                _server.Text = _core.Config.ServerUrl;
                _testResult.Text = "";
                UpdateSave();
                _result.Feedback("저장했습니다. 닫기를 누르고 설치 정보를 확인하세요.", true);
                RefreshStatus();
            });
        }

        Panel AppsPage()
        {
            var p = Page("앱 관리", "");
            _policy = p.Caption("", 0, 64, PageWidth, 32, Body, Soft);
            _appPick = p.Place(new FlowLayoutPanel { AutoScroll = true, WrapContents = false }, 0, 100, PageWidth, 94);
            Label Version(string heading, int x)
            {
                p.Caption(heading, x, 192, 164, 24, Small, Soft);
                return p.Caption("", x, 216, 164, 30, Strong);
            }
            _approved = Version("승인 버전", 0);
            _installed = Version("설치 버전", 168);
            _previous = Version("이전 정상본", 336);
            _detailButton = p.Command("배포 상세", 516, 201, 124, (s, e) => ShowDetails());
            _sizes = p.Caption("", 0, 250, PageWidth, 34, Body, Soft);
            _transfer = p.Caption("", 0, 285, PageWidth, 54, Body, Blue);
            _get = p.Command("지금 받기", 0, 348, 144, async (s, e) => await Install(false), true);
            _again = p.Command("다시 설치", 154, 348, 144, async (s, e) => await Install(true));
            _all = p.Command("모두 미리 받기", 308, 348, 178, async (s, e) => await Preinstall());
            _folder = p.Command("폴더 열기", 496, 348, 144, (s, e) =>
            {
                var app = SelectedApp;
                if (app != null) OpenFolder(_core.Paths.AppDir(app.Folder));
            });
            _inspect = p.Command("파일 검사", 0, 398, 144, async (s, e) => await CheckFiles());
            _restore = p.Command("이전 버전으로 복구", 154, 398, 218, async (s, e) => await Restore());
            _clear = p.Command("복구 표시 해제 · 다시 받기 허용", 382, 398, 258, (s, e) => ClearFailure());
            return p;
        }

        void RefreshPicker(Manifest manifest)
        {
            _displayed = manifest;
            while (_appPick.Controls.Count > 0) _appPick.Controls[0].Dispose();
            var apps = manifest?.AvailableApps.ToArray() ?? Array.Empty<AppEntry>();
            if (!apps.Any(app => app.Id == _appId)) _appId = apps.FirstOrDefault()?.Id;
            foreach (var app in apps)
            {
                var button = new LibraryButton
                {
                    Cover = LoadCover(app.Id), Tag = app.Id, Text = app.Name, Status = "",
                    Width = 315, Height = 72, Margin = new Padding(0, 0, _appPick.Controls.Count == 0 ? 10 : 0, 0)
                };
                button.Disposed += (s, e) => button.Cover?.Dispose();
                button.Click += (s, e) => { _appId = app.Id; _result.Text = ""; RenderApp(); };
                _appPick.Controls.Add(button);
            }
        }

        AppEntry SelectedApp
        {
            get
            {
                var app = _core.Accepted?.App(_appId);
                return app?.Available == true ? app : null;
            }
        }

        void ShowDetails()
        {
            var m = _core.Accepted;
            var app = m?.App(_appId);
            if (app == null) return;
            DialogUi.Details(this, app.Name + " 배포 상세",
                $"승인 r{m.Revision}    ·    {m.ReleaseId}\n버전  {app.Version}\n\nSHA-256\n{app.Sha256}\n\n변경 내용\n{m.Notes}");
        }

        static string SizeText(long bytes) => bytes == long.MaxValue ? "확인 불가" :
            bytes > 0 && bytes < 104858 ? "0.1 MB 미만" : bytes >= 1073741824 ? $"{bytes / 1073741824.0:0.#} GB" : $"{bytes / 1048576.0:0.#} MB";

        void RenderApp()
        {
            var app = SelectedApp;
            bool managed = _core.ManagementMode;
            bool idle = !_working && !_core.Busy;
            var record = app == null ? null : _core.Installed(app);
            var st = app == null ? null : _core.State.App(app.Id);
            _policy.Text = managed ? "관리 모드에서는 서버 PC의 [PC 현황]에서 앱을 배포하세요." :
                "앱을 선택하면 설치 상태와 복구 가능한 버전을 확인할 수 있습니다.";
            _appPick.Enabled = app != null && !_working;
            _get.Enabled = idle && !managed && app != null && record?.ZipSha != app.Sha256;
            _again.Enabled = idle && !managed && record != null;
            _all.Enabled = idle && !managed && app != null;
            _inspect.Enabled = idle && record != null;
            _restore.Enabled = idle && st?.Prev != null;
            _clear.Enabled = idle && app != null && st.FailedSha == app.Sha256;
            _detailButton.Enabled = _folder.Enabled = app != null;
            foreach (LibraryButton b in _appPick.Controls)
            {
                var entry = _displayed.App((string)b.Tag);
                var installed = _core.Installed(entry);
                var runtime = _core.Runtime(entry.Id);
                string status = runtime.Stage != null ? LibraryState.For(runtime, null, installed != null, false, true, entry.Id).Status :
                    installed == null ? "미설치" : installed.ZipSha != entry.Sha256 ? "승인 버전과 다름" :
                    installed.RunStatus == "verified" ? "실행 확인" : installed.RunStatus == "restored" ? "복구됨" : "실행 미확인";
                if (b.Selected == (entry.Id == _appId) && b.Status == status) continue;
                b.Selected = entry.Id == _appId;
                b.Status = status;
                b.AccessibleName = (b.Selected ? "선택됨, " : "") + b.Text + ", " + status;
                b.Invalidate();
            }
            if (app == null)
            {
                _transfer.Text = "승인된 앱이 없습니다. 서버 PC의 배포 상태를 확인하세요.";
                _approved.Text = _installed.Text = _previous.Text = "—";
                _sizes.Text = "";
                return;
            }
            _approved.Text = app.Version;
            _installed.Text = record?.Version ?? "없음";
            _previous.Text = st.Prev?.Version ?? "없음";
            _sizes.Text = $"다운로드  {SizeText(app.Bytes)}     ·     설치  {SizeText(app.InstalledBytes)}     ·     남은 공간  {SizeText(Installer.FreeBytes(_core.Paths.Root))}";
            var rt = _core.Runtime(app.Id);
            _transfer.Text = rt.Stage != null ? LibraryState.For(rt, null, record != null, false, true, app.Id).Status :
                st.FailedSha == app.Sha256 ? "이전 버전으로 복구했습니다. 자동으로 다시 받으려면 복구 표시를 해제하세요." :
                rt.Message ?? (record == null ? "아직 이 PC에 설치되지 않았습니다." :
                record.ZipSha == app.Sha256 ? "승인 버전과 일치합니다." : "설치 버전과 승인 버전이 다릅니다.");
        }

        async Task Install(bool force)
        {
            var app = SelectedApp;
            if (app == null || _core.ManagementMode) return;
            if (force && !DialogUi.Confirm(this, "앱 다시 설치", $"{app.Name}을 닫은 뒤 다시 설치하세요. 승인 버전으로 교체할까요?", "다시 설치")) return;
            await Work("앱을 받고 있습니다…", async () =>
            {
                bool ok = await _core.Install(app, null, CancellationToken.None, force: force);
                return (ok, ok ? $"{app.Name} 설치를 완료했습니다." : _core.Runtime(app.Id).Message ?? "설치하지 못했습니다.");
            });
        }

        async Task Preinstall()
        {
            if (_core.ManagementMode) return;
            await Work("승인된 앱을 차례로 받고 있습니다…", async () =>
            {
                await _core.PreinstallAll();
                var pending = _core.Accepted?.AvailableApps.Where(a => _core.Installed(a)?.ZipSha != a.Sha256).Select(a => a.Name).ToList();
                if (pending == null) return (false, "승인된 앱이 없습니다.");
                return pending.Count == 0 ? (true, "모든 앱이 승인 버전과 일치합니다.") : (false, "설치 상태 확인 필요  ·  " + string.Join(", ", pending));
            });
        }

        async Task CheckFiles()
        {
            var app = SelectedApp;
            if (app == null) return;
            await Work("설치된 파일을 검사하고 있습니다…", () =>
            {
                var bad = _core.CheckFiles(app);
                var message = bad.Count == 0 ? "설치 기록과 모든 파일이 일치합니다." :
                    $"다른 파일 {bad.Count}개  ·  " + string.Join(", ", bad.Take(20));
                return Task.FromResult((bad.Count == 0, message));
            });
        }

        async Task Restore()
        {
            var app = SelectedApp;
            if (app == null || !DialogUi.Confirm(this, "이전 버전으로 복구", $"{app.Name}을 이전 정상본으로 되돌릴까요?\n같은 승인본은 자동으로 다시 받지 않습니다.", "복구")) return;
            await Work("이전 버전으로 복구하고 있습니다…", async () =>
            {
                await _core.RestorePrevious(app, "manual");
                return (true, "이전 버전으로 복구했습니다.");
            });
        }

        void ClearFailure()
        {
            var app = SelectedApp;
            if (app == null || !DialogUi.Confirm(this, "복구 표시 해제", $"{app.Name}에서 실행에 실패한 승인본을 다시 받을 수 있게 합니다.", "해제")) return;
            Attempt(() => { _core.ClearFailed(app.Id); _result.Feedback("다시 받기를 허용했습니다.", true); });
        }

        Panel StoragePage()
        {
            var p = Page("저장 위치 및 백업", "설치 위치를 옮기면 데이터를 복사하고 새 폴더에 앱을 다시 설치합니다.");
            p.Caption("앱과 데이터 위치", 0, 114, 230, 28, Strong);
            _space = p.Caption("", 250, 114, 390, 28, Small, Blue);
            _space.TextAlign = ContentAlignment.MiddleRight;
            _root = p.Field("설치 위치", _core.Paths.Root, 0, 154, 478, true);
            _move = p.Command("위치 옮기기…", 490, 154, 150, async (s, e) => await MoveRoot(), false, 38);
            p.Caption("그림 백업", 0, 218, 240, 30, Strong);
            p.Caption("원본은 그대로 두고 같은 그림은 건너뜁니다. 이름만 같으면 새 이름으로 복사합니다.", 0, 252, PageWidth, 28, Small, Soft);
            _import = p.Command("예전 백업 가져오기…", 0, 292, 202, async (s, e) => await ImportBackups());
            p.Caption("바탕 화면 바로가기", 0, 349, 400, 30, Strong);
            p.Command("바로가기 만들기", 0, 392, 202, (s, e) => Attempt(() =>
            {
                Shortcuts.CreateAll(_core.Accepted, _core.OwnExe);
                _result.Feedback("바탕 화면에 바로가기를 만들었습니다.", true);
            }));
            p.Command("바로가기 제거", 214, 392, 182, (s, e) => Attempt(() =>
            {
                if (!DialogUi.Confirm(this, "바로가기 제거", "바탕 화면의 런처와 앱 바로가기를 제거할까요? 설치한 파일은 그대로 남습니다.", "제거")) return;
                Shortcuts.RemoveAll(_core.Accepted, _core.OwnExe);
                _result.Feedback("바탕 화면에서 바로가기를 제거했습니다.", true);
            }));
            return p;
        }

        async Task ImportBackups()
        {
            var paint = _core.Accepted?.App("paint");
            if (paint?.Folder == null) return;
            using (var d = new FolderBrowserDialog { Description = "예전 색칠 앱의 Backups 폴더를 선택하세요." })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                string path = d.SelectedPath;
                await Work("백업을 가져오고 있습니다…", () =>
                {
                    var (copied, skipped, renamed) = BackupImport.Import(path, _core.ImportTarget(paint));
                    string summary = $"복사 {copied}개    ·    건너뜀 {skipped}개    ·    이름 변경 {renamed}개";
                    _core.Log.Info("백업 가져오기 " + summary);
                    return Task.FromResult((true, summary));
                });
            }
        }

        async Task MoveRoot()
        {
            using (var d = new FolderBrowserDialog { Description = "새 설치 위치를 선택하세요. 빈 폴더를 권장합니다." })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                string path = d.SelectedPath;
                if (!DialogUi.Confirm(this, "설치 위치 옮기기", "앱을 모두 종료하세요. 대상 폴더의 같은 이름 파일이 바뀔 수 있습니다.\n" + path, "옮기기")) return;
                await Work("데이터를 복사하고 앱을 확인하고 있습니다…", async () =>
                {
                    await _core.ChangeInstallRoot(path);
                    return (true, "옮겼습니다. 이전 위치의 파일은 그대로 남겨 두었습니다.");
                });
            }
        }

        Panel DiagnosticsPage()
        {
            var p = Page("진단 정보", "서버 PC에서 승인한 런처와 비교할 수 있습니다. 필요한 값을 선택해 복사하세요.");
            p.Identity(_core.OwnCode, _core.OwnSha, 0, 108, PageWidth);
            _registration = p.Caption("", 0, 218, PageWidth, 40, Strong, Blue);
            p.Caption("승인 정보", 0, 270, 114, 38, Small, Soft);
            _release = p.Field("승인 정보", "", 116, 270, 524, true);
            p.Caption("설치 ID", 0, 324, 114, 38, Small, Soft);
            _device = p.Field("설치 ID", _core.Config?.DeviceId, 116, 324, 524, true, mono: true);
            p.Caption("로그 파일", 0, 378, 114, 38, Small, Soft);
            p.Field("로그 파일", _core.Log.FilePath, 116, 378, 360, true);
            p.Command("로그 폴더 열기", 488, 378, 152, (s, e) => OpenFolder(_core.Paths.LogsDir), false, 38);
            return p;
        }

        void RefreshStatus()
        {
            bool managed = _core.ManagementMode;
            var pc = _core.NeedsSetup ? "PC 미설정" : $"PC {_core.Config.PcId:00}번";
            ContextLabel.Text = $"{pc}    ·    {(managed ? "관리 모드" : "단독 모드")}    ·    {(_core.ServerOnline ? "서버 연결됨" : "서버 미연결")}";
            if (_current == 0) UpdateSave();
            if (_current == 1)
            {
                var manifest = _core.Accepted;
                if (_displayed != manifest) RefreshPicker(manifest);
                RenderApp();
            }
            if (_current == 2 && !_working)
            {
                _root.Text = _core.Paths.Root;
                _space.Text = "남은 공간  " + SizeText(Installer.FreeBytes(_core.Paths.Root));
                _import.Enabled = !_core.Busy && _core.Accepted?.App("paint")?.Folder != null;
                _move.Enabled = !_core.Busy && _core.Accepted != null;
            }
            if (_current == 3)
            {
                var m = _core.Accepted;
                _device.Text = _core.Config?.DeviceId ?? "";
                _release.Text = m == null ? "승인된 배포가 없습니다." : $"r{m.Revision}    ·    {m.ReleaseId}";
                string registration = _core.RegistrationStatus == "approved" ? "등록 완료" : "등록 대기";
                var phase = _core.EffectivePhase;
                string step = phase == "paint" ? "색칠 시간" : phase == "game" ? "게임 시간" : phase == "free" ? "자유 체험" : "준비 시간";
                _registration.Text = managed ? $"{registration}    ·    등록 코드  {_core.DeviceCode ?? "없음"}    ·    {step}" : "단독 모드";
            }
        }

        void Attempt(Action action)
        {
            try { action(); }
            catch (Exception e) when (!(e is OutOfMemoryException)) { _result.Feedback(e.Message, false); }
        }

        async Task Work(string progress, Func<Task<(bool ok, string message)>> run)
        {
            if (_working) return;
            _working = true;
            _pages[_current].Enabled = RailPanel.Enabled = _close.Enabled = false;
            _result.Feedback(progress);
            try
            {
                var result = await Task.Run(run);
                if (IsDisposed) return;
                _result.Feedback(result.message, result.ok);
                if (result.message.Length > 80) DialogUi.Details(this, "작업 결과", result.message);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                if (!IsDisposed) _result.Feedback(e.Message, false);
            }
            finally
            {
                _working = false;
                if (!IsDisposed)
                {
                    _pages[_current].Enabled = RailPanel.Enabled = _close.Enabled = true;
                    RefreshStatus();
                }
            }
        }

        void OpenFolder(string path) => Attempt(() =>
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true });
        });

        void Exit()
        {
            if (_working || _core.Busy) { _result.Feedback("진행 중인 작업을 마친 뒤 종료하세요.", false); return; }
            if (!DialogUi.Confirm(this, "런처 종료", _core.ManagementMode ?
                "런처를 종료하면 서버에 이 PC의 상태가 표시되지 않습니다. 계속할까요?" : "이 PC의 런처를 종료할까요?", "종료")) return;
            ExitLauncher = true;
            Close();
        }

        void OnClosing(object sender, FormClosingEventArgs e)
        {
            if (e.CloseReason != CloseReason.UserClosing) return;
            if (_working || (Edited && !DialogUi.Confirm(this, "저장하지 않은 변경", "서버 주소와 PC 번호 변경을 버리고 닫을까요?", "변경 버리기")))
            {
                ExitLauncher = false;
                e.Cancel = true;
                DialogResult = DialogResult.None;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _refresh.Dispose();
            base.Dispose(disposing);
        }
    }
}
