using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace PaintWorld.Launcher
{
    /// <summary>앱 카드 하나의 화면 상태.</summary>
    public sealed class AppRuntime
    {
        public string Stage;            // null | waiting | download | verify | install | running
        public long Received, Total;
        public int? QueuePosition;
        public string Message;
        public string PendingRunRequest; // 관리 모드: 이 요청이 끝나면 실행
        public bool StudentStarted;
        public CancellationTokenSource Cancel;
    }

    /// <summary>런처 동작 전부 (화면과 분리): 목록 확인·설치·실행·자기 업데이트·관리 보고.</summary>
    public sealed class LauncherCore : IDisposable
    {
        public const int ManagementProtocol = 1;
        static readonly TimeSpan ManifestEvery = TimeSpan.FromSeconds(30), HealthEvery = TimeSpan.FromSeconds(10);

        public Paths Paths { get; }
        public Logger Log { get; }
        public LauncherConfig Config { get; private set; }
        public LauncherState State { get; private set; }
        public Manifest Accepted { get; private set; }
        public RSAParameters Trust { get; }
        public string OwnExe { get; }
        public string OwnSha { get; }
        public string OwnCode => Crypto.ShortCode(OwnSha);
        public bool ServerOnline { get; private set; }
        public bool EverConnected { get; private set; }
        public string Notice { get; private set; }
        public string RegistrationStatus { get; private set; } // null | pending | approved
        public string DeviceCode { get; private set; }
        public bool Busy => _gate.CurrentCount == 0;
        public event Action Changed;
        public event Action<string> ExitRequested;

        readonly object _sync = new object();
        readonly Dictionary<string, AppRuntime> _runtime = new Dictionary<string, AppRuntime>();
        readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1); // 한 PC에 다운로드 하나
        readonly CancellationTokenSource _stop = new CancellationTokenSource();
        readonly Installer _installer;
        Http _http;
        ManagementClient _mgmt;
        DeviceKey _deviceKey;
        Dictionary<string, object> _job;     // 보고할 관리 작업 진행
        string _jobItem;
        readonly HashSet<string> _cancelledJobs = new HashSet<string>();
        readonly SemaphoreSlim _reportNow = new SemaphoreSlim(0);
        public string PendingRunArg; // 자기 업데이트 뒤 넘겨줄 --run (한 번만)

        public LauncherCore(string launcherDir, string ownExe, RSAParameters trust)
        {
            OwnExe = ownExe;
            OwnSha = Crypto.Sha256File(ownExe);
            Trust = trust;
            Paths = new Paths(launcherDir);
            Log = new Logger(Paths.LogsDir);
            _installer = new Installer(Paths, Log);
        }

        public AppRuntime Runtime(string id)
        {
            lock (_sync)
            {
                if (!_runtime.TryGetValue(id, out var r)) _runtime[id] = r = new AppRuntime();
                return r;
            }
        }

        void Raise() => Changed?.Invoke();

        void SaveState()
        {
            lock (_sync) State.Save(Paths.StatePath);
        }

        public void SaveConfig()
        {
            lock (_sync) Config.Save(Paths.ConfigPath);
        }

        // ───────────── 시작 ─────────────

        public void Load()
        {
            Config = LauncherConfig.Load(Paths.ConfigPath, Log.Warn);
            if (Config == null) Log.Error("launcher.json을 읽지 못했습니다. 관리자 설정이 필요합니다.");
            else if (Config.DeviceId.Length != 32)
            {
                Config.DeviceId = ManagementClient.NewId(); // 설치별 무작위 ID (배포 ZIP에 넣지 않음)
                SaveConfig();
            }
            Paths.SetRoot(Config?.InstallRoot);
            State = LauncherState.Load(Paths.StatePath, Log.Warn);
            var failed = Path.Combine(Paths.LauncherDir, "selfupdate-failed.txt");
            if (File.Exists(failed))
            {
                State.SelfUpdateFailedSha = File.ReadAllText(failed).Trim();
                File.Delete(failed);
                Log.Error("새 런처가 30초 안에 시작되지 않아 이전 런처로 되돌렸습니다.");
                SaveState();
            }
            // 재시작하면 학생의 시작 의사는 사라진다: 끝나지 않은 시작 요청은 취소로 바꿔 보낸다
            foreach (var r in State.Requests.Where(r => !r.Final && r.Action == "start")) { r.Action = "cancel"; r.Status = "pending"; }
            var oldExe = OwnExe + ".old";
            if (File.Exists(oldExe)) try { File.Delete(oldExe); } catch (IOException) { }
            if (State.AcceptedDocument != null)
            {
                try { Accepted = Manifest.Open(State.AcceptedDocument, Trust); }
                catch (Exception e) when (e is FormatException || e is SignatureException || e is ManagementKeyException)
                {
                    Log.Error("저장된 승인 목록을 확인하지 못했습니다: " + e.Message);
                }
            }
            // 서명 목록의 런처로 바뀐 EXE(자기 업데이트·검증된 수동 교체)는 설치 확인을 다시 받지 않는다
            if (Config != null && Accepted != null && Accepted.Launcher.Sha256 == OwnSha && Config.ConfirmedCode.Length > 0
                && Config.ConfirmedCode != OwnCode && Config.ConfirmedServer == Config.ServerUrl && Config.ConfirmedPcId == Config.PcId)
            {
                Log.Info($"승인된 런처로 바뀌어 설치 확인을 이어받습니다: {Config.ConfirmedCode} → {OwnCode}");
                Config.ConfirmedCode = OwnCode;
                SaveConfig();
            }
            if (Accepted != null)
                foreach (var app in Accepted.AvailableApps)
                    if (_installer.Recover(app.Folder)) Log.Warn($"{app.Name}: 교체 도중 멈춰 이전 정상본으로 되돌렸습니다.");
            _http = new Http(Origin());
            _mgmt = new ManagementClient(_http, () => _deviceKey);
        }

        string Origin() => Config != null && ServerAddress.TryNormalize(Config.ServerUrl, out var o, out _) ? o : "http://127.0.0.1:1";

        /// <summary>처음 한 번: 캐릭터 서버 연결과 승인 목록 (목록은 5초 제한).</summary>
        public async Task FirstCheck()
        {
            try { await Task.WhenAll(CheckHealth(), CheckManifest()).ConfigureAwait(false); }
            catch (Exception e) { Log.Error($"첫 확인 실패: {e.Message}"); }
        }

        public void StartLoops()
        {
            Task.Run(() => Loop(ManifestEvery, CheckManifest, ManifestEvery));
            Task.Run(() => Loop(HealthEvery, CheckHealth, HealthEvery));
            Task.Run(() => Loop(TimeSpan.FromSeconds(5), ShipLogs, TimeSpan.FromSeconds(5)));
            Task.Run(ManagementLoop);
        }

        async Task Loop(TimeSpan every, Func<Task> work, TimeSpan first)
        {
            await Task.Delay(first).ConfigureAwait(false);
            while (!_stop.IsCancellationRequested)
            {
                try { await work().ConfigureAwait(false); }
                catch (Exception e) { Log.Error($"{work.Method.Name}: {e.GetType().Name} {e.Message}"); }
                try { await Task.Delay(every, _stop.Token).ConfigureAwait(false); } catch (TaskCanceledException) { return; }
            }
        }

        public bool NeedsSetup => Config == null || !Config.IsValid;
        public bool NeedsConfirm => !NeedsSetup && !Config.IsConfirmed(OwnCode);
        public bool ManagementMode => State != null && State.ManagementRequired;
        public bool ManagementHold => State != null && State.ManagementHoldRevision > State.AcceptedRevision;

        public string AdminHash => Accepted?.AdminCodeHash ?? (string.IsNullOrEmpty(Config?.AdminCodeHash) ? null : Config.AdminCodeHash);

        public bool CheckAdminCode(string code)
        {
            var hash = AdminHash;
            return hash != null && Crypto.Sha256Hex(System.Text.Encoding.UTF8.GetBytes(code ?? "")) == hash;
        }

        public void ConfirmInstall()
        {
            Config.ConfirmedCode = OwnCode;
            Config.ConfirmedServer = Config.ServerUrl;
            Config.ConfirmedPcId = Config.PcId;
            SaveConfig();
            Log.Info($"설치 확인 완료: {OwnCode}, {Config.ServerUrl}, PC {Config.PcId}");
            Raise();
        }

        /// <summary>설치 확인 뒤 한 번: 바탕 화면 바로가기, 옆 폴더 PaintApp/Backups 가져오기.</summary>
        public void FirstRunSetup()
        {
            if (!Config.ShortcutsCreated)
            {
                try { Shortcuts.CreateAll(Accepted, OwnExe); Log.Info("바탕 화면 바로가기를 만들었습니다."); }
                catch (Exception e) when (!(e is OutOfMemoryException)) { Log.Warn("바로가기를 만들지 못했습니다: " + e.Message); }
                Config.ShortcutsCreated = Accepted != null; // 목록을 받기 전이면 앱 바로가기를 다음에 만든다
            }
            if (!Config.BackupsImported)
            {
                var paint = Accepted?.App("paint");
                var source = Path.Combine(Path.GetDirectoryName(Paths.LauncherDir.TrimEnd('\\')) ?? "", "PaintApp", "Backups");
                if (paint?.Folder != null)
                {
                    try
                    {
                        var (copied, skipped, renamed) = BackupImport.Import(source, ImportTarget(paint));
                        if (copied + renamed > 0) Log.Info($"예전 백업 가져오기: {copied}개 복사, {renamed}개 새 이름, {skipped}개 같음");
                        Config.BackupsImported = true;
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Log.Warn("예전 백업을 가져오지 못했습니다: " + e.Message); }
                }
            }
            SaveConfig();
        }

        public string ImportTarget(AppEntry paint) => Path.Combine(Paths.AppDataDir(paint.Folder), "Backups");

        /// <summary>관리자 설정에서 주소·번호 바꾸기. 바뀌면 설치 확인을 다시 받는다. 승인 번호·관리 기록은 지우지 않는다.</summary>
        public void ChangeSettings(string serverUrl, int pcId)
        {
            if (!ServerAddress.TryNormalize(serverUrl, out var origin, out var error)) throw new FormatException(error);
            if (pcId < 1 || pcId > 99) throw new FormatException("PC 번호는 1~99예요.");
            if (Config == null) Config = new LauncherConfig { DeviceId = ManagementClient.NewId() };
            Config.ServerUrl = origin;
            Config.PcId = pcId;
            SaveConfig();
            _http.Origin = origin;
            Log.Info($"설정 변경: {origin}, PC {pcId}");
            Kick();
            Raise();
        }

        public async Task<string> TestConnection(string serverUrl)
        {
            if (!ServerAddress.TryNormalize(serverUrl, out var origin, out var error)) return error;
            using (var http = new Http(origin))
            {
                try
                {
                    var (status, _) = await http.GetString("/api/health", TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                    var (ls, _) = await http.GetString("/api/launcher", TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                    return status == 200 ? $"캐릭터 서버 연결됨 · 승인 목록 {(ls == 200 ? "있음" : "없음")}" : $"서버 응답 {status}";
                }
                catch (Exception e) { return "연결 실패: " + e.Message; }
            }
        }

        void Kick()
        {
            Task.Run(CheckManifest);
            Task.Run(CheckHealth);
        }

        // ───────────── 서버 확인 ─────────────

        async Task CheckHealth()
        {
            if (NeedsSetup) return;
            bool ok;
            try { ok = (await _http.GetString("/api/health", TimeSpan.FromSeconds(5)).ConfigureAwait(false)).status == 200; }
            catch (Exception) { ok = false; }
            if (ok != ServerOnline) Log.Info(ok ? "캐릭터 서버 연결됨" : "캐릭터 서버 연결 끊김");
            ServerOnline = ok;
            EverConnected |= ok;
            Raise();
        }

        async Task CheckManifest()
        {
            if (NeedsSetup) return;
            int status;
            string body;
            try { (status, body) = await _http.GetString("/api/launcher", TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
            catch (Exception) { return; } // 오프라인: 마지막 검증 목록을 쓴다
            if (status == 404) { Notice = Accepted == null ? "서버에 아직 승인된 배포가 없어요. 선생님께 알려 주세요." : null; Raise(); return; }
            if (status != 200) return;
            Manifest m;
            try { m = Manifest.Open(body, Trust); }
            catch (ManagementKeyException e)
            {
                if (e.Revision > State.AcceptedRevision && e.Revision > State.ManagementHoldRevision)
                {
                    State.ManagementHoldRevision = e.Revision;
                    SaveState();
                    Log.Error($"관리 필수 목록 r{e.Revision}의 관리 키가 잘못돼 실행을 보류합니다: {e.Message}");
                    Raise();
                }
                return;
            }
            catch (Exception e) when (e is FormatException || e is SignatureException)
            {
                Log.Error("승인 목록 검증 실패: " + e.Message);
                return;
            }
            var reason = Manifest.CheckAcceptance(m, State.AcceptedRevision, State.AcceptedPayloadSha);
            if (reason != null)
            {
                Log.Warn("승인 목록 거부: " + reason);
                return;
            }
            bool changed = m.Revision != State.AcceptedRevision;
            lock (_sync)
            {
                if (changed)
                {
                    // 관리 필수 상태를 앱 설치·실행·자기 업데이트보다 먼저 저장
                    State.AcceptedRevision = m.Revision;
                    State.AcceptedPayloadSha = m.PayloadSha;
                    State.AcceptedDocument = m.Document;
                    State.ManagementRequired = m.ManagementRequired;
                    foreach (var app in m.AvailableApps)
                        if (State.App(app.Id).FailedSha != app.Sha256) State.App(app.Id).FailedSha = ""; // 새 승인으로 복구 표시 해제
                    State.Save(Paths.StatePath);
                    if (Config.AdminCodeHash != m.AdminCodeHash) { Config.AdminCodeHash = m.AdminCodeHash; Config.Save(Paths.ConfigPath); }
                }
                Accepted = m;
            }
            if (changed)
            {
                Log.Info($"승인 목록 r{m.Revision} 수락 ({m.ReleaseId}{(m.ManagementRequired ? ", 관리 모드" : "")})");
                _reportNow.Release();
            }
            Notice = null;
            Raise();
            if (!m.ManagementRequired) await MaybeSelfUpdate(null).ConfigureAwait(false);
        }

        async Task ShipLogs()
        {
            if (NeedsSetup) return;
            var batch = Log.Take(out int dropped);
            if (batch.Count == 0 && dropped == 0) return;
            var body = Json.Write(new Dictionary<string, object>
            {
                ["device"] = $"launcher-{Config.PcId:D2}", ["entries"] = batch, ["dropped"] = (long)dropped,
                ["role"] = "launcher", ["appVersion"] = OwnSha.Substring(0, 12),
            });
            try
            {
                var (status, _) = await _http.PostJson("/api/logs", body, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                if (status != 200 && status != 400) Log.Requeue(batch, dropped);
            }
            catch (Exception) { Log.Requeue(batch, dropped); }
        }

        // ───────────── 실행 가능 여부 ─────────────

        public string EffectivePhase
        {
            get
            {
                if (!ManagementMode) return "free";
                if (!State.PolicyReceived || State.PolicyRevision != State.AcceptedRevision) return "prep"; // 새 승인의 정책을 받기 전
                return State.Phase;
            }
        }

        public static bool PhaseAllows(string phase, string appId) =>
            phase == "free" || (phase == "paint" && appId == "paint") || (phase == "game" && appId == "game");

        public InstallRecord Installed(AppEntry app)
        {
            var st = State.App(app.Id);
            if (st.Current == null || !string.Equals(st.Root, Paths.Root, StringComparison.OrdinalIgnoreCase)) return null;
            return Directory.Exists(Paths.AppDir(app.Folder)) ? st.Current : null;
        }

        /// <summary>시작 버튼을 막는 이유 (null = 누를 수 있음).</summary>
        public string BlockReason(AppEntry app)
        {
            if (NeedsSetup) return "선생님이 설정을 확인해야 해요.";
            if (NeedsConfirm) return "선생님이 설치 확인을 해야 해요.";
            if (ManagementHold) return "관리 설정을 확인하고 있어요. 선생님께 알려 주세요.";
            if (Accepted == null) return "서버에 연결할 수 없어요. 선생님께 알려 주세요.";
            if (ManagementMode && RegistrationStatus != "approved" && !State.PolicyReceived) return "이 PC 등록을 기다리고 있어요.";
            if (!PhaseAllows(EffectivePhase, app.Id)) return "아직 시작할 수 없어요. 선생님 안내를 기다려 주세요";
            if (app.Id == "game" && ServerAddress.IsHttps(Config.ServerUrl)) return "게임은 HTTP 서버 주소가 필요해요";
            var installed = Installed(app);
            if (ManagementMode && State.FrozenRevision != 0 && installed != null && installed.ZipSha != app.Sha256
                && State.FrozenRevision == State.AcceptedRevision && State.App(app.Id).FailedSha == app.Sha256)
                return "행사 버전과 달라 선생님 확인이 필요해요.";
            return null;
        }

        // ───────────── 시작하기 ─────────────

        /// <summary>[시작하기]·바로가기 --run. 설치가 필요하면 승인본을 받은 뒤 실행. 성공이면 true.</summary>
        public async Task<bool> StartApp(string appId)
        {
            var app = Accepted?.App(appId);
            if (app == null || !app.Available) return Fail(appId, "없는 앱이에요.");
            using (var running = Runner.FindRunning(Paths, app))
                if (running != null) { Runner.BringToFront(running); return true; }
            var block = BlockReason(app);
            if (block != null) return Fail(appId, block);
            var rt = Runtime(appId);
            var installed = Installed(app);
            bool current = installed != null && installed.ZipSha == app.Sha256;
            bool restored = installed != null && State.App(app.Id).FailedSha == app.Sha256; // 같은 실패본을 자동으로 다시 받지 않음
            if (!current && !restored)
            {
                if (!ServerOnline && installed != null && app.Id == "paint")
                    rt.Message = "서버에 연결할 수 없어 지금 버전으로 열어요. 그림 보내기가 안 될 수 있어요 (백업은 ⚙ → 앱 폴더 옆 data에 남아요).";
                else if (!ServerOnline && app.Id == "game")
                    return Fail(appId, "게임은 서버에 연결돼야 해요. 잠시 뒤 다시 눌러 주세요.");
                else if (!ServerOnline)
                    return Fail(appId, "서버에 연결할 수 없어요. 선생님께 알려 주세요.");
                else if (ManagementMode)
                {
                    RequestStart(app);
                    return true; // 순서를 받으면 설치하고 이어서 연다
                }
                else
                {
                    if (!await Install(app, null, CancellationToken.None, student: true).ConfigureAwait(false)) return false;
                }
            }
            else if (!ServerOnline && app.Id == "game") return Fail(appId, "게임은 서버에 연결돼야 해요. 잠시 뒤 다시 눌러 주세요.");
            return await Launch(app).ConfigureAwait(false);
        }

        bool Fail(string appId, string message)
        {
            var rt = Runtime(appId);
            rt.Message = message;
            rt.Stage = null;
            Raise();
            return false;
        }

        async Task<bool> Launch(AppEntry app)
        {
            var rt = Runtime(app.Id);
            var st = State.App(app.Id);
            var record = Installed(app);
            if (record == null) return Fail(app.Id, "설치된 앱이 없어요.");
            var values = Placeholders.Values(Config.ServerUrl, Config.PcId, Paths.AppDataDir(app.Folder));
            Process p;
            try { p = Runner.Start(Paths, app, values); }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception || e is InstallException || e is IOException || e is FormatException || e is UnauthorizedAccessException)
            {
                Log.Error($"{app.Name} 실행 오류: {e.Message}");
                if (record.RunStatus == "unverified") await AutoRestore(app, "start_error").ConfigureAwait(false);
                return Fail(app.Id, "앱을 열지 못했어요. 선생님께 알려 주세요.");
            }
            rt.Stage = "running";
            Raise();
            Log.Info($"{app.Name} 실행 ({record.Version})");
            if (record.RunStatus != "unverified")
            {
                rt.Stage = null;
                Raise();
                return true;
            }
            var (result, exit) = await Runner.Watch(p).ConfigureAwait(false);
            Log.Info($"{app.Name} 첫 실행 판정: {result}{(exit.HasValue ? $" (종료 코드 {exit})" : "")}");
            rt.Stage = null;
            if (result == LaunchResult.Verified)
            {
                lock (_sync) record.RunStatus = "verified";
                SaveState();
            }
            else if (result == LaunchResult.Crashed)
            {
                await AutoRestore(app, "crashed").ConfigureAwait(false);
                return Fail(app.Id, "새 버전이 바로 꺼져서 이전 버전으로 되돌렸어요. 다시 눌러 주세요.");
            }
            Raise();
            return true;
        }

        async Task AutoRestore(AppEntry app, string why)
        {
            var st = State.App(app.Id);
            if (st.Prev == null || !Directory.Exists(Paths.PrevDir(app.Folder)))
            {
                Log.Error($"{app.Name}: {why}, 되돌릴 이전 정상본이 없습니다.");
                return;
            }
            try { await RestorePrevious(app, why).ConfigureAwait(false); }
            catch (InstallException e) { Log.Error($"{app.Name} 복구 실패: {e.Message}"); }
        }

        public async Task RestorePrevious(AppEntry app, string why)
        {
            if (Runner.IsRunning(Paths, app)) throw new InstallException("running", "앱이 실행 중이에요. 끈 뒤 다시 하세요.");
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                var st = State.App(app.Id);
                if (st.Prev == null) throw new InstallException("no_previous", "되돌릴 이전 버전이 없습니다.");
                await _installer.RestorePrevious(app.Folder).ConfigureAwait(false);
                lock (_sync)
                {
                    st.FailedSha = st.Current?.ZipSha ?? "";
                    st.Current = st.Prev;
                    st.Current.RunStatus = "restored";
                    st.Prev = null;
                    State.Save(Paths.StatePath);
                }
                Log.Warn($"{app.Name}: 이전 버전 {st.Current.Version}으로 복구 ({why})");
            }
            finally { _gate.Release(); Raise(); }
        }

        /// <summary>[다시 시도]: 복구 표시를 풀어 같은 승인본을 다시 받게 한다.</summary>
        public void ClearFailed(string appId)
        {
            State.App(appId).FailedSha = "";
            SaveState();
            Raise();
        }

        // ───────────── 설치 ─────────────

        /// <summary>처음 설치·업데이트·다시 설치·미리 받기 공통. 앱은 열지 않는다.</summary>
        public async Task<bool> Install(AppEntry app, string urlQuery, CancellationToken ct, bool student = false, bool force = false)
        {
            var rt = Runtime(app.Id);
            if (!force && Installed(app)?.ZipSha == app.Sha256) return true;
            if (Runner.IsRunning(Paths, app)) return Fail(app.Id, "앱이 켜져 있어서 끈 뒤에 설치해요.");
            if (!await _gate.WaitAsync(0).ConfigureAwait(false)) return Fail(app.Id, "다른 앱을 받는 중이에요. 잠시만요.");
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct, _stop.Token))
            {
                rt.StudentStarted = student;
                rt.Cancel = cts;
                rt.Message = null;
                try
                {
                    var progress = new Progress<InstallProgress>(p =>
                    {
                        rt.Stage = p.Stage;
                        rt.Received = p.Received;
                        rt.Total = p.Total;
                        if (_jobItem != null) _job = JobReport(p.Stage, p.Received, p.Total, null);
                        Raise();
                    });
                    var revision = Accepted.Revision;
                    Log.Info($"{app.Name} {app.Version} 받기 시작 (r{revision})");
                    var record = await _installer.Prepare(_http, app, revision, urlQuery, progress, cts.Token).ConfigureAwait(false);
                    rt.Stage = "install";
                    if (_jobItem != null) _job = JobReport("install", app.Bytes, app.Bytes, null);
                    Raise();
                    if (Accepted.App(app.Id)?.Sha256 != app.Sha256) throw new InstallException("stale", "설치 중에 승인 목록이 바뀌었어요.");
                    if (Runner.IsRunning(Paths, app)) throw new InstallException("running", "앱이 켜져 있어서 교체를 미뤘어요.");
                    var st = State.App(app.Id);
                    bool keepPrev = Installed(app)?.RunStatus == "verified";
                    try { await _installer.Swap(app.Folder, keepPrev).ConfigureAwait(false); }
                    catch
                    {
                        _installer.Recover(app.Folder);
                        throw;
                    }
                    lock (_sync)
                    {
                        if (keepPrev) st.Prev = st.Current;
                        else if (!Directory.Exists(Paths.PrevDir(app.Folder))) st.Prev = null;
                        st.Current = record;
                        st.Root = Paths.Root;
                        st.FailedSha = "";
                        State.InstalledDocument = Accepted.Document;
                        State.Save(Paths.StatePath);
                    }
                    Log.Info($"{app.Name} {app.Version} 설치 완료 (실행 미확인)");
                    rt.Message = "설치 완료";
                    return true;
                }
                catch (OperationCanceledException)
                {
                    Log.Info($"{app.Name} 받기 취소");
                    rt.Message = "취소했어요.";
                    if (_jobItem != null) _job = JobReport("failed", 0, 0, "cancelled");
                    return false;
                }
                catch (Exception e) when (e is InstallException || e is IOException || e is UnauthorizedAccessException || e is System.Net.Http.HttpRequestException || e is InvalidDataException)
                {
                    var code = (e as InstallException)?.Code ?? (e is InvalidDataException ? "bad_zip" : "download_failed");
                    Log.Error($"{app.Name} 설치 실패 [{code}]: {e.Message}");
                    rt.Message = code == "disk_full" ? "디스크 공간이 부족해요. 선생님께 알려 주세요." : "받지 못했어요. 잠시 뒤 다시 눌러 주세요.";
                    if (_jobItem != null) _job = JobReport("failed", 0, 0, code);
                    return false;
                }
                finally
                {
                    rt.Cancel = null;
                    rt.StudentStarted = false;
                    rt.Stage = null;
                    _gate.Release();
                    Raise();
                }
            }
        }

        /// <summary>[모두 미리 받기]: 이 PC의 미설치·갱신 대상 앱을 차례로 (단독 모드).</summary>
        public async Task PreinstallAll()
        {
            if (Accepted == null || ManagementMode) return;
            foreach (var app in Accepted.AvailableApps.ToList())
                if (Installed(app)?.ZipSha != app.Sha256 && State.App(app.Id).FailedSha != app.Sha256)
                    await Install(app, null, CancellationToken.None).ConfigureAwait(false);
        }

        public void CancelDownload(string appId)
        {
            var rt = Runtime(appId);
            if (ManagementMode && rt.PendingRunRequest != null) CancelRequest(appId);
            if (rt.StudentStarted) rt.Cancel?.Cancel();
            rt.StudentStarted = false;
        }

        /// <summary>설치 위치 바꾸기: 앱이 모두 꺼진 상태에서 data/를 복사·대조하고 새 위치에 앱 설치를 검증한 뒤에만 설정을 바꾼다.</summary>
        public async Task ChangeInstallRoot(string newRoot)
        {
            newRoot = Path.GetFullPath(newRoot).TrimEnd('\\');
            string oldRoot = Paths.Root.TrimEnd('\\');
            bool Inside(string a, string b) => (a + "\\").StartsWith(b + "\\", StringComparison.OrdinalIgnoreCase);
            if (Inside(newRoot, oldRoot) || Inside(oldRoot, newRoot) || Inside(newRoot, Paths.LauncherDir.TrimEnd('\\')))
                throw new InstallException("bad_path", "지금 위치·런처 폴더와 겹치지 않는 폴더를 고르세요.");
            if (Accepted == null || !ServerOnline) throw new InstallException("offline", "서버에 연결된 상태에서만 옮길 수 있어요.");
            if (Accepted.AvailableApps.Any(a => Runner.IsRunning(Paths, a))) throw new InstallException("running", "앱을 모두 끈 뒤에 하세요.");
            Directory.CreateDirectory(newRoot);
            File.WriteAllText(Path.Combine(newRoot, ".write-test"), "ok");
            File.Delete(Path.Combine(newRoot, ".write-test"));
            CopyVerified(Path.Combine(oldRoot, "data"), Path.Combine(newRoot, "data"));
            var saved = State.Apps.ToDictionary(kv => kv.Key, kv => Json.Write(kv.Value.ToJson()));
            Paths.SetRoot(newRoot);
            try
            {
                foreach (var app in Accepted.AvailableApps.ToList())
                    if (!await Install(app, null, CancellationToken.None, force: true).ConfigureAwait(false))
                        throw new InstallException("install_failed", $"{app.Name} 설치에 실패했어요: {Runtime(app.Id).Message}");
            }
            catch
            {
                Paths.SetRoot(oldRoot);
                lock (_sync)
                {
                    foreach (var kv in saved) State.Apps[kv.Key] = AppState.From(Json.ParseObject(kv.Value));
                    State.Save(Paths.StatePath);
                }
                throw;
            }
            Config.InstallRoot = newRoot;
            SaveConfig();
            Log.Info("설치 위치를 옮겼습니다. 이전 위치는 그대로 남겨 두었습니다.");
            Raise();
        }

        static void CopyVerified(string from, string to)
        {
            if (!Directory.Exists(from)) return;
            foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            {
                var dest = Path.Combine(to, file.Substring(from.Length + 1));
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                if (!File.Exists(dest) || Crypto.Sha256File(dest) != Crypto.Sha256File(file)) File.Copy(file, dest, true);
                if (Crypto.Sha256File(dest) != Crypto.Sha256File(file)) throw new IOException($"복사한 파일이 원본과 다릅니다: {file.Substring(from.Length + 1)}");
            }
        }

        public List<string> CheckFiles(AppEntry app) => Installer.CheckFiles(Paths.AppDir(app.Folder), Installed(app));

        // ───────────── 자기 업데이트 ─────────────

        public bool SelfUpdatePending => Accepted != null && Accepted.Launcher.Sha256 != OwnSha && State.SelfUpdateFailedSha != Accepted.Launcher.Sha256;

        async Task MaybeSelfUpdate(string urlQuery)
        {
            bool blocked = !SelfUpdatePending || NeedsSetup || NeedsConfirm
                           || Accepted.AvailableApps.Any(a => Runner.IsRunning(Paths, a)); // 앱 교체·실행 중에는 미룬다
            if (blocked || !await _gate.WaitAsync(0).ConfigureAwait(false))
            {
                if (urlQuery != null) _job = JobReport("failed", 0, 0, "held");
                return;
            }
            var l = Accepted.Launcher;
            var newExe = Path.Combine(Paths.LauncherDir, "PaintWorldLauncher.new.exe");
            try
            {
                Log.Info($"런처 업데이트 받기 {l.Version}");
                await _http.Download(l.Url + (urlQuery ?? ""), newExe, l.Bytes, l.Sha256, null, _stop.Token).ConfigureAwait(false);
                var helper = Path.Combine(Path.GetTempPath(), $"PaintWorldLauncher-helper-{Guid.NewGuid():N}.exe");
                File.Copy(OwnExe, helper);
                var evt = "PaintWorldLauncher-updated-" + Guid.NewGuid().ToString("N");
                var args = $"--update-helper --target \"{OwnExe}\" --new \"{newExe}\" --pid {Process.GetCurrentProcess().Id} --event {evt} --sha {l.Sha256}"
                           + (PendingRunArg != null ? $" --run {PendingRunArg}" : "");
                Process.Start(new ProcessStartInfo(helper, args) { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
                Log.Info("런처를 교체하려고 다시 시작합니다.");
                if (_jobItem != null) _job = JobReport("install", l.Bytes, l.Bytes, null);
                ExitRequested?.Invoke("update");
            }
            catch (Exception e) when (e is InstallException || e is IOException || e is UnauthorizedAccessException || e is System.ComponentModel.Win32Exception || e is System.Net.Http.HttpRequestException)
            {
                Log.Error("런처 업데이트 실패: " + e.Message);
                if (_jobItem != null) _job = JobReport("failed", 0, 0, (e as InstallException)?.Code ?? "download_failed");
            }
            finally { _gate.Release(); }
        }

        // ───────────── 관리 모드 (043) ─────────────

        Dictionary<string, object> JobReport(string stage, long received, long total, string error) => new Dictionary<string, object>
        {
            ["itemId"] = _jobItem, ["stage"] = stage, ["received"] = received, ["total"] = total, ["error"] = error,
        };

        void EnsureDeviceKey()
        {
            if (_deviceKey != null) return;
            _deviceKey = DeviceKey.LoadOrCreate(Paths.KeyPath, out bool created);
            if (created) Log.Info("이 PC의 관리 키를 새로 만들었습니다.");
            DeviceCode = Crypto.ShortCode(_deviceKey.Fingerprint);
        }

        void Reissue()
        {
            Log.Warn("서버가 새 설치 ID를 요구해 다시 등록합니다 (설치 폴더 복제 또는 키 변경).");
            try { File.Delete(Paths.KeyPath); } catch (IOException) { }
            _deviceKey?.Dispose();
            _deviceKey = null;
            Config.DeviceId = ManagementClient.NewId();
            SaveConfig();
            RegistrationStatus = null;
        }

        async Task ManagementLoop()
        {
            var random = new Random();
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    if (ManagementMode && !ManagementHold && !NeedsSetup && Accepted?.ManagementKey != null)
                        await ManagementTick().ConfigureAwait(false);
                }
                catch (SignatureException e) { Log.Error("관리 응답 거부: " + e.Message); _ = CheckManifest(); }
                catch (InstallException e) when (e.Code == "management_key") { Log.Warn("관리 서버가 응답을 멈췄습니다 (관리 키 재승인 대기)."); _ = CheckManifest(); }
                catch (Exception e) when (!(e is OutOfMemoryException)) { Log.Warn($"관리 보고 실패: {e.Message}"); }
                await Task.WhenAny(Task.Delay(TimeSpan.FromMilliseconds(5000 + random.Next(-700, 700))), _reportNow.WaitAsync()).ConfigureAwait(false);
            }
        }

        async Task ManagementTick()
        {
            EnsureDeviceKey();
            var m = Accepted;
            if (RegistrationStatus != "approved")
            {
                var reg = await _mgmt.Register(Config.DeviceId, Config.PcId, m).ConfigureAwait(false);
                if (reg.Status == "reissue") { Reissue(); return; }
                RegistrationStatus = reg.Status;
                Raise();
                if (reg.Status != "approved") return;
            }
            var reply = await _mgmt.Report(BuildReport(m), Config.DeviceId, m).ConfigureAwait(false);
            if (reply.Revision > m.Revision) { await CheckManifest().ConfigureAwait(false); return; }
            if (reply.Revision < m.Revision) throw new SignatureException("이전 승인 번호의 응답입니다.");
            switch (reply.Status)
            {
                case "reissue": Reissue(); return;
                case "register": case "unregistered": RegistrationStatus = null; return;
                case "pending": RegistrationStatus = "pending"; Raise(); return;
            }
            RegistrationStatus = "approved";
            ApplyPolicy(reply);
            ApplyRequests(reply);
            ApplyItems(reply, m);
            Raise();
        }

        Dictionary<string, object> BuildReport(Manifest m)
        {
            var apps = new Dictionary<string, object>();
            var running = new List<object>();
            foreach (var app in m.AvailableApps)
            {
                var rec = Installed(app);
                apps[app.Id] = new Dictionary<string, object>
                {
                    ["sha256"] = rec?.ZipSha, ["version"] = rec?.Version, ["run"] = rec?.RunStatus ?? "none",
                };
                if (Runner.IsRunning(Paths, app)) running.Add(app.Id);
            }
            List<object> requests;
            lock (_sync)
                requests = State.Requests.Where(r => !r.Final).Select(r => (object)new Dictionary<string, object>
                {
                    ["requestId"] = r.RequestId, ["action"] = r.Action, ["appId"] = r.AppId, ["revision"] = r.Revision,
                }).ToList();
            var job = _job;
            if (job != null && ((string)job["stage"] == "failed" || (string)job["stage"] == "done")) { _job = null; _jobItem = null; }
            return new Dictionary<string, object>
            {
                ["pcId"] = (long)Config.PcId, ["revision"] = State.AcceptedRevision, ["launcher"] = new Dictionary<string, object> { ["sha256"] = OwnSha },
                ["protocol"] = (long)ManagementProtocol, ["apps"] = apps, ["running"] = running,
                ["freeBytes"] = Math.Max(0, Math.Min(Installer.FreeBytes(Paths.Root), long.MaxValue / 2)),
                ["job"] = job, ["requests"] = requests,
                ["gameHttps"] = m.App("game")?.Available == true && ServerAddress.IsHttps(Config.ServerUrl),
            };
        }

        void ApplyPolicy(ManagementReply r)
        {
            // 정책 번호가 역행하면 받지 않는다 (승인 번호가 오르면 새 정책)
            if (r.PolicyRevision < State.PolicyRevision || (r.PolicyRevision == State.PolicyRevision && r.PolicyNo < State.PolicyNo)) return;
            if (State.PolicyReceived && r.PolicyRevision == State.PolicyRevision && r.PolicyNo == State.PolicyNo) return;
            lock (_sync)
            {
                State.PolicyReceived = true;
                State.PolicyRevision = r.PolicyRevision;
                State.PolicyNo = r.PolicyNo;
                State.Phase = r.Phase;
                State.FrozenRevision = r.FrozenRevision;
                State.Save(Paths.StatePath);
            }
            Log.Info($"정책 {r.PolicyNo}: 단계 {r.Phase}{(r.FrozenRevision != 0 ? $", 고정 r{r.FrozenRevision}" : "")}");
        }

        void RequestStart(AppEntry app)
        {
            var rt = Runtime(app.Id);
            lock (_sync)
            {
                var existing = State.Requests.FirstOrDefault(r => r.AppId == app.Id && r.Action == "start" && !r.Final && r.Revision == State.AcceptedRevision);
                if (existing == null)
                {
                    existing = new StudentRequest { RequestId = ManagementClient.NewId().Substring(0, 24), Action = "start", AppId = app.Id, Revision = State.AcceptedRevision };
                    State.Requests.Add(existing);
                    State.Save(Paths.StatePath);
                }
                rt.PendingRunRequest = existing.RequestId;
                rt.StudentStarted = true;
                rt.Stage = "waiting";
                rt.QueuePosition = null;
                rt.Message = null;
            }
            _reportNow.Release();
            Raise();
        }

        /// <summary>학생 취소: 시작 의사를 먼저 지우고, 확인이 올 때까지 같은 요청 ID로 취소를 보낸다.</summary>
        public void CancelRequest(string appId)
        {
            var rt = Runtime(appId);
            lock (_sync)
            {
                var req = State.Requests.FirstOrDefault(r => r.RequestId == rt.PendingRunRequest);
                rt.PendingRunRequest = null;
                rt.Stage = null;
                rt.QueuePosition = null;
                if (req != null)
                {
                    req.Action = "cancel";
                    req.Status = "pending";
                    _cancelledJobs.Add(req.RequestId);
                }
                State.Save(Paths.StatePath);
            }
            rt.Cancel?.Cancel();
            _reportNow.Release();
            Raise();
        }

        void ApplyRequests(ManagementReply r)
        {
            var toRun = new List<string>();
            lock (_sync)
            {
                foreach (var res in r.Requests)
                {
                    var req = State.Requests.FirstOrDefault(x => x.RequestId == res.OptStr("requestId"));
                    if (req == null) continue;
                    var status = res.OptStr("status") ?? "";
                    var jobId = res.OptStr("jobId");
                    if (req.Action == "cancel")
                    {
                        if (status == "cancelled" || status == "completed" || status == "rejected") req.Status = status; // 끝난 응답이면 재전송 멈춤
                        if (jobId != null) _cancelledJobs.Add(jobId);
                        continue;
                    }
                    req.Status = status;
                    var rt = Runtime(req.AppId);
                    if (status == "completed" && rt.PendingRunRequest == req.RequestId) toRun.Add(req.AppId);
                    if (status == "rejected" && rt.PendingRunRequest == req.RequestId)
                    {
                        rt.PendingRunRequest = null;
                        rt.Stage = null;
                        rt.Message = res.OptStr("reason") == "phase" ? "아직 시작할 수 없어요. 선생님 안내를 기다려 주세요" : "지금은 시작할 수 없어요. 다시 눌러 주세요.";
                    }
                }
                State.Requests.RemoveAll(x => x.Final);
                State.Save(Paths.StatePath);
            }
            foreach (var id in toRun)
            {
                var rt = Runtime(id);
                rt.PendingRunRequest = null;
                rt.Stage = null;
                var app = Accepted.App(id);
                if (app != null && BlockReason(app) == null && Installed(app)?.ZipSha == app.Sha256) _ = Launch(app);
            }
        }

        void ApplyItems(ManagementReply r, Manifest m)
        {
            foreach (var item in r.Items)
            {
                var target = item.OptStr("target");
                if (target == null || target == "launcher") continue;
                var rt = Runtime(target);
                if (rt.PendingRunRequest != null && rt.Stage == "waiting")
                    rt.QueuePosition = item.TryGetValue("queuePosition", out var q) && q is long l ? (int)l : (int?)null;
            }
            // 진행 중인 작업이 목록에서 빠졌으면 (취소·회수) 전송을 멈춘다
            if (_jobItem != null && !r.Items.Any(i => i.OptStr("itemId") == _jobItem) && r.Grant?.OptStr("itemId") != _jobItem)
            {
                foreach (var app in m.AvailableApps) Runtime(app.Id).Cancel?.Cancel();
            }
            var grant = r.Grant;
            if (grant == null || _jobItem != null || Busy) return;
            var jobId = grant.OptStr("jobId");
            if (jobId != null && _cancelledJobs.Contains(jobId)) return; // 늦게 온 허가는 쓰지 않는다
            _jobItem = grant.OptStr("itemId");
            _job = JobReport("download", 0, 0, null);
            var query = grant.Str("url");
            query = query.Substring(query.IndexOf('?'));
            var tgt = grant.Str("target");
            if (tgt == "launcher") { _ = MaybeSelfUpdate(query); return; }
            var appEntry = m.App(tgt);
            if (appEntry == null || !appEntry.Available) { _job = JobReport("failed", 0, 0, "unknown_target"); return; }
            _ = Task.Run(async () =>
            {
                var rt = Runtime(tgt);
                bool ok = await Install(appEntry, query, CancellationToken.None, rt.PendingRunRequest != null, force: true).ConfigureAwait(false);
                if (ok) _job = JobReport("done", appEntry.Bytes, appEntry.Bytes, null);
                else if (_job == null || (string)_job["stage"] != "failed") _job = JobReport("failed", 0, 0, "held"); // 실행 중·다른 설치 중
                _reportNow.Release();
            });
        }

        public void Dispose()
        {
            _stop.Cancel();
            _http?.Dispose();
            _deviceKey?.Dispose();
        }

        /// <summary>EXE에 넣은 배포 공개키 (build.ps1이 trust/release-public.json을 포함 리소스로 넣는다).</summary>
        public static RSAParameters LoadTrust()
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("release-public.json"))
            {
                if (s == null) throw new InvalidOperationException("배포 공개키가 빠진 빌드입니다. build.ps1로 다시 빌드하세요.");
                using (var r = new StreamReader(s)) return Crypto.ParsePublic(Json.ParseObject(r.ReadToEnd()), 3072);
            }
        }
    }
}
