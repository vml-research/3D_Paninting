using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;
using static PaintWorld.Launcher.LibraryTheme;

namespace PaintWorld.Launcher
{
    /// <summary>
    /// 설치 마법사 (받은 EXE 하나로 설치): 서버의 서명 목록으로 이 EXE가 승인본인지 확인하고,
    /// 관리자 코드를 받은 뒤 설치 위치로 자기를 복사·설정을 쓰고 설치본을 연다.
    /// </summary>
    public static class SelfInstall
    {
        public sealed class Options
        {
            public string Target, ServerUrl, AdminCodeHash, OwnCode, BackupSource, PaintFolder;
            public int PcId;
            public bool Desktop, AutoStart;
            public Manifest Manifest;
        }

        /// <summary>설정·상태 파일이 하나도 없으면 방금 받은 EXE로 본다 (설정이 깨진 설치본은 관리자 설정으로 고친다).</summary>
        public static bool IsFreshDownload(string dir) =>
            !File.Exists(Path.Combine(dir, "launcher.json")) && !File.Exists(Path.Combine(dir, "launcher.json.bak"))
            && !File.Exists(Path.Combine(dir, "state.json")) && !File.Exists(Path.Combine(dir, "state.json.bak"));

        static readonly Regex PcInName = new Regex(@"_(\d{1,2})(\s*\(\d+\))?\.exe$", RegexOptions.IgnoreCase);

        /// <summary>PaintWorldLauncher_07.exe, 브라우저가 붙인 "PaintWorldLauncher_07 (1).exe"도.</summary>
        public static int? PcIdFromName(string exePath)
        {
            var m = PcInName.Match(Path.GetFileName(exePath) ?? "");
            return m.Success && int.TryParse(m.Groups[1].Value, out var n) && n >= 1 && n <= 99 ? n : (int?)null;
        }

        /// <summary>브라우저가 남긴 Zone.Identifier의 HostUrl(없으면 ReferrerUrl)에서 서버 주소.</summary>
        public static string OriginFromZone(string zoneText)
        {
            if (string.IsNullOrEmpty(zoneText)) return null;
            foreach (var key in new[] { "HostUrl=", "ReferrerUrl=" })
            {
                var line = zoneText.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith(key, StringComparison.OrdinalIgnoreCase));
                if (line == null || !Uri.TryCreate(line.Substring(key.Length), UriKind.Absolute, out var uri)) continue;
                if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) continue;
                var origin = $"{uri.Scheme}://{uri.Host}:{uri.Port}";
                if (ServerAddress.TryNormalize(origin, out var normalized, out _)) return normalized;
            }
            return null;
        }

        const uint GenericRead = 0x80000000, ShareRead = 1, OpenExisting = 3;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool DeleteFileW(string name);

        /// <summary>.NET Framework 파일 API는 ":Zone.Identifier" 경로를 못 열어 Win32로 읽는다.</summary>
        public static string ReadZone(string path)
        {
            using (var h = CreateFileW(path + ":Zone.Identifier", GenericRead, ShareRead, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) return null;
                using (var fs = new FileStream(h, FileAccess.Read))
                using (var r = new StreamReader(fs, Encoding.Default)) return r.ReadToEnd();
            }
        }

        /// <summary>설치본의 인터넷 받음 표시를 지운다 (승인 해시를 확인한 파일만). 바로가기로 열 때마다 SmartScreen이 묻지 않게.</summary>
        public static void Unblock(string path) => DeleteFileW(path + ":Zone.Identifier");

        public static string DefaultTarget()
        {
            var system = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? @"C:\";
            return Path.Combine(system, "PaintWorld");
        }

        /// <summary>예전 색칠 앱(zip 방식) 그림 백업이 있을 만한 곳.</summary>
        public static string FindOldBackups(string exePath)
        {
            var places = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "PaintApp", "Backups"),
                Path.Combine(Path.GetDirectoryName(exePath) ?? "", "PaintApp", "Backups"),
            };
            return places.FirstOrDefault(p => Directory.Exists(p) && Directory.EnumerateFiles(p).Any());
        }

        /// <summary>설치. 이미 설치된 폴더면 아무것도 바꾸지 않고 그 런처 경로를 돌려준다 (existing = true).</summary>
        public static string Install(string ownExe, string ownSha, Options o, out bool existing)
        {
            var target = Path.GetFullPath(o.Target).TrimEnd('\\');
            var dest = Path.Combine(target, "PaintWorldLauncher.exe");
            existing = File.Exists(Path.Combine(target, "launcher.json"));
            if (existing) return dest;
            if (string.Equals(target, Path.GetDirectoryName(Path.GetFullPath(ownExe)), StringComparison.OrdinalIgnoreCase))
                throw new InstallException("bad_path", "받은 파일이 있는 폴더가 아닌 다른 폴더를 고르세요.");
            Directory.CreateDirectory(target);
            File.Copy(ownExe, dest, true);
            if (Crypto.Sha256File(dest) != ownSha) throw new InstallException("copy_failed", "복사한 런처가 원본과 다릅니다.");
            Unblock(dest);
            if (o.BackupSource != null && o.PaintFolder != null)
                BackupImport.Import(o.BackupSource, Path.Combine(target, "data", o.PaintFolder, "Backups"));
            if (o.Desktop) Shortcuts.CreateAll(o.Manifest, dest);
            if (o.AutoStart) Shortcuts.SetAutoStart(true, dest);
            var config = new LauncherConfig
            {
                ServerUrl = o.ServerUrl, PcId = o.PcId, AdminCodeHash = o.AdminCodeHash, DeviceId = ManagementClient.NewId(),
                ConfirmedCode = o.OwnCode, ConfirmedServer = o.ServerUrl, ConfirmedPcId = o.PcId,
                ShortcutsCreated = true, BackupsImported = true, // 마법사가 이미 처리 (끈 항목은 다시 하지 않음)
            };
            config.Save(Path.Combine(target, "launcher.json")); // 마지막에 써야 중간에 실패한 폴더가 설치본으로 보이지 않는다
            return dest;
        }
    }

    /// <summary>서명 목록과 파일을 대조한 뒤에만 설치 옵션으로 이동한다.</summary>
    sealed class SetupWizard : LauncherDialog
    {
        readonly string _exe, _sha, _code, _backupSource;
        readonly RSAParameters _trust;
        readonly Panel _connection, _options;
        readonly Label _first, _second, _status, _summary, _result;
        readonly TextBox _server, _target, _admin;
        readonly NumericUpDown _pcId;
        readonly CheckBox _desktop, _autoStart, _backup;
        readonly Button _check, _next, _back, _install, _cancel;
        int _request;
        Manifest _manifest;
        string _checkedServer;
        bool _installing;

        public SetupWizard(string exe, RSAParameters trust) : base("런처 설치", true)
        {
            _exe = exe;
            _trust = trust;
            _sha = Crypto.Sha256File(exe);
            _code = Crypto.ShortCode(_sha);
            RailPanel.Caption("설치 순서", 20, 22, 180, 28, Small, Soft);
            _first = RailPanel.Caption("    01    서버 연결", 0, 66, RailWidth, 58, Strong);
            _second = RailPanel.Caption("    02    설치 옵션", 0, 124, RailWidth, 58, Strong);
            AddIllustration("paint", 210);

            _connection = Page("서버와 설치 파일 확인", "서버 PC의 배포 관리에서 설치 확인 코드와 SHA-256을 대조하세요.");
            _connection.Identity(_code, _sha, 0, 112, PageWidth);
            _connection.Caption("서버 주소", 0, 232, 442, 26, Strong);
            _connection.Caption("PC 번호", 534, 232, 106, 26, Strong);
            _server = _connection.Field("서버 주소", SelfInstall.OriginFromZone(SafeZone(exe)) ?? "http://", 0, 266, 380);
            _check = _connection.Command("연결 확인", 392, 266, 122, async (s, e) => await CheckServer(), false, 38);
            _pcId = _connection.PcNumber(SelfInstall.PcIdFromName(exe) ?? 1, 534, 266);
            _connection.Caption("다운로드에 사용한 서버 주소와 이 자리의 PC 번호를 확인하세요.", 0, 310, PageWidth, 30, Small, Soft);
            _status = _connection.Caption("", 0, 352, PageWidth, 74);
            _status.BackColor = Surface;
            _status.Padding = new Padding(14, 2, 14, 2);

            _options = Page("설치 옵션", "");
            _summary = _options.Caption("", 0, 65, PageWidth, 30, Body, Blue);
            _options.Caption("설치 위치", 0, 106, 400, 28, Strong);
            _target = _options.Field("설치 위치", SelfInstall.DefaultTarget(), 0, 142, 498);
            _options.Command("찾아보기…", 510, 142, 130, Browse, false, 38);
            _options.Caption("재부팅하면 초기화되는 PC라면 파일이 보존되는 드라이브를 선택하세요.", 0, 185, PageWidth, 26, Small, Soft);
            _desktop = _options.Option("바탕 화면에 바로가기 만들기", true, 0, 224, 305);
            _autoStart = _options.Option("Windows 로그인 시 런처 시작", false, 318, 224, 320);
            string backupHint = "자동으로 찾은 그림 백업이 없습니다. 설치 후에도 가져올 수 있습니다.";
            try { _backupSource = SelfInstall.FindOldBackups(exe); }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException)
            {
                backupHint = "백업을 읽을 수 없습니다. 설치 후 관리자 설정에서 가져오세요.";
            }
            if (_backupSource != null)
            {
                _backup = _options.Option("예전 그림 백업 가져오기", true, 0, 267, 220);
                _options.Field("백업 위치", _backupSource, 225, 264, 415, true);
            }
            else _options.Caption(backupHint, 0, 263, PageWidth, 32, Small, Soft);

            _options.Caption("관리자 코드", 0, 322, 146, 38, Strong);
            _admin = _options.Field("관리자 코드", "", 146, 322, 278, secret: true);
            _result = _options.Caption("", 0, 370, PageWidth, 70);
            _back = Content.Command("이전", 0, 464, 100, (s, e) => ShowOptions(false));
            _cancel = Content.Command("취소", 358, 464, 108, (s, e) => Close());
            _next = Content.Command("다음  ›", 478, 464, 162, (s, e) => ShowOptions(true), true);
            _install = Content.Command("설치 후 열기", 478, 464, 162, async (s, e) => await DoInstall(), true);
            CancelButton = _cancel;
            _server.TextChanged += (s, e) => ResetCheck();
            _admin.TextChanged += (s, e) => UpdateInstall();
            _target.TextChanged += (s, e) => UpdateInstall();
            ResetCheck();
            ShowOptions(false);
            Shown += async (s, e) =>
            {
                _server.Focus();
                if (_server.Text != "http://") await CheckServer();
            };
            FormClosing += (s, e) => { if (_installing && e.CloseReason == CloseReason.UserClosing) e.Cancel = true; };
        }

        void Browse(object sender, EventArgs e)
        {
            using (var d = new FolderBrowserDialog { Description = "런처를 설치할 폴더를 선택하세요." })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                _target.Text = string.Equals(Path.GetFileName(d.SelectedPath), "PaintWorld", StringComparison.OrdinalIgnoreCase)
                    ? d.SelectedPath : Path.Combine(d.SelectedPath, "PaintWorld");
            }
        }

        static string SafeZone(string exe)
        {
            try { return SelfInstall.ReadZone(exe); }
            catch (Exception) { return null; }
        }

        bool Verified => _manifest != null && _checkedServer == _server.Text && _manifest.Launcher.Sha256 == _sha;

        void ShowOptions(bool on)
        {
            if (on && !Verified) return;
            _first.BackColor = on ? Rail : Selected;
            _first.ForeColor = on ? Green : Ink;
            _second.BackColor = on ? Selected : Rail;
            _second.ForeColor = on ? Ink : Soft;
            _connection.Visible = _next.Visible = !on;
            _options.Visible = _install.Visible = _back.Visible = on;
            ContextLabel.Text = on ? "2 / 2    설치 옵션" : "1 / 2    서버 연결";
            if (on)
            {
                _summary.Text = $"PC {_pcId.Value:00}번    ·    {_checkedServer}    ·    승인 r{_manifest.Revision}";
                UpdateInstall();
                AcceptButton = _install;
                _admin.Focus();
            }
            else
            {
                _admin.Clear();
                AcceptButton = Verified ? _next : _check;
                _server.Focus();
            }
        }

        void ResetCheck()
        {
            ++_request;
            _checkedServer = null;
            _manifest = null;
            _next.Enabled = _install.Enabled = false;
            _check.Enabled = true;
            _status.Feedback("서버 주소를 입력한 뒤 연결 확인을 누르세요.");
            AcceptButton = _check;
        }

        async Task CheckServer()
        {
            ResetCheck();
            if (!ServerAddress.TryNormalize(_server.Text.Trim(), out var origin, out var error))
            {
                _status.Feedback(error, false);
                return;
            }
            int request = _request;
            _check.Enabled = false;
            _status.Feedback("서버에 연결해 설치 파일을 확인하고 있습니다…");
            try
            {
                using (var http = new Http(origin))
                {
                    var (status, body) = await http.GetString("/api/launcher", TimeSpan.FromSeconds(5));
                    if (IsDisposed || request != _request) return;
                    if (status == 404) { _status.Feedback("승인된 런처가 없습니다. 서버 PC에서 먼저 배포를 승인하세요.", false); return; }
                    if (status != 200) { _status.Feedback($"서버 응답 {status}", false); return; }
                    var m = Manifest.Open(body, _trust);
                    if (m.Launcher.Sha256 != _sha)
                    {
                        _status.Feedback($"승인 코드 {Crypto.ShortCode(m.Launcher.Sha256)}와 파일이 다릅니다.\n/download에서 런처를 다시 받으세요.", false);
                        return;
                    }
                    _server.Text = origin;
                    _manifest = m;
                    _checkedServer = origin;
                    _status.Feedback($"연결됨    ·    승인 r{m.Revision}    ·    런처 파일이 일치합니다.", true);
                    _next.Enabled = _check.Enabled = true;
                    AcceptButton = _next;
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                if (IsDisposed || request != _request) return;
                string reason = e is ManagementKeyException ? "관리 설정 오류" :
                    e is SignatureException ? "배포 서명 불일치" : "연결 확인 실패";
                _status.Feedback(reason + "  ·  " + e.Message, false);
            }
            finally { if (!IsDisposed && request == _request) _check.Enabled = true; }
        }

        void UpdateInstall()
        {
            _install.Enabled = Verified && !_installing && _admin.TextLength > 0 && !string.IsNullOrWhiteSpace(_target.Text);
            _result.Feedback("배포 승인에 사용한 관리자 코드를 입력하세요.");
        }

        async Task DoInstall()
        {
            if (!Verified || !_install.Enabled || _installing) return;
            if (Crypto.Sha256Hex(Encoding.UTF8.GetBytes(_admin.Text)) != _manifest.AdminCodeHash)
            {
                _result.Feedback("관리자 코드가 일치하지 않습니다. 다시 입력하세요.", false);
                _admin.Focus();
                _admin.SelectAll();
                return;
            }
            var options = new SelfInstall.Options
            {
                Target = _target.Text.Trim(), ServerUrl = _checkedServer, PcId = (int)_pcId.Value, AdminCodeHash = _manifest.AdminCodeHash,
                OwnCode = _code, Desktop = _desktop.Checked, AutoStart = _autoStart.Checked, Manifest = _manifest,
                BackupSource = _backup?.Checked == true ? _backupSource : null, PaintFolder = _manifest.App("paint")?.Folder,
            };
            _installing = true;
            _install.Enabled = _back.Enabled = _cancel.Enabled = _options.Enabled = false;
            _result.Feedback("런처를 설치하고 있습니다. 잠시 기다려 주세요.");
            try
            {
                bool existing = false;
                string dest = await Task.Run(() => SelfInstall.Install(_exe, _sha, options, out existing));
                if (IsDisposed) return;
                if (existing && !DialogUi.Confirm(this, "이미 설치된 런처", "이 위치에는 런처가 있습니다. 기존 설정을 그대로 두고 열까요?\n" + dest, "기존 런처 열기"))
                {
                    _result.Feedback("설정을 변경하지 않았습니다. 다른 설치 위치를 선택할 수 있습니다.");
                    return;
                }
                Process.Start(new ProcessStartInfo(dest) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(dest) });
                _installing = false;
                Close();
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                if (!IsDisposed) _result.Feedback((e is System.ComponentModel.Win32Exception ? "런처 열기 실패" : "설치 실패") + "  ·  " + e.Message, false);
            }
            finally
            {
                _installing = false;
                if (!IsDisposed) _install.Enabled = _back.Enabled = _cancel.Enabled = _options.Enabled = true;
            }
        }
    }
}
