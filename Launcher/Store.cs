using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace PaintWorld.Launcher
{
    /// <summary>런처 폴더(= 설정·상태·로그) + 설치 루트(apps/, data/).</summary>
    public sealed class Paths
    {
        public string LauncherDir { get; }
        public string Root { get; private set; }

        public Paths(string launcherDir, string installRoot = null)
        {
            LauncherDir = Path.GetFullPath(launcherDir);
            SetRoot(installRoot);
        }

        public void SetRoot(string installRoot) =>
            Root = string.IsNullOrWhiteSpace(installRoot) ? LauncherDir : Path.GetFullPath(installRoot);

        public string ConfigPath => Path.Combine(LauncherDir, "launcher.json");
        public string StatePath => Path.Combine(LauncherDir, "state.json");
        public string LogsDir => Path.Combine(LauncherDir, "logs");
        public string KeyPath => Path.Combine(LauncherDir, "keys", "device.key");
        public string AppsDir => Path.Combine(Root, "apps");
        public string DownloadDir => Path.Combine(AppsDir, ".download");
        public string DataDir => Path.Combine(Root, "data");
        public string AppDir(string folder) => Path.Combine(AppsDir, folder);
        public string NewDir(string folder) => Path.Combine(AppsDir, folder + ".new");
        public string PrevDir(string folder) => Path.Combine(AppsDir, folder + ".prev");
        public string OldDir(string folder) => Path.Combine(AppsDir, folder + ".old");
        public string JournalPath(string folder) => Path.Combine(AppsDir, ".journal-" + folder + ".json");
        public string AppDataDir(string folder) => Path.Combine(DataDir, folder);
    }

    /// <summary>임시 파일 + 직전 정상 사본(.bak)으로 저장·복구.</summary>
    public static class AtomicFile
    {
        public static void Write(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var tmp = path + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var bytes = new UTF8Encoding(false).GetBytes(text);
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true);
            }
            if (File.Exists(path)) File.Replace(tmp, path, path + ".bak", true);
            else File.Move(tmp, path);
        }

        /// <summary>본 파일 → .bak 순서로 읽고 parse가 통과한 첫 값을 돌려준다. 둘 다 안 되면 default.</summary>
        public static T Read<T>(string path, Func<string, T> parse, Action<string> warn = null) where T : class
        {
            foreach (var candidate in new[] { path, path + ".bak" })
            {
                if (!File.Exists(candidate)) continue;
                try { return parse(File.ReadAllText(candidate, Encoding.UTF8)); }
                catch (Exception e) when (e is FormatException || e is IOException || e is InvalidCastException)
                {
                    warn?.Invoke($"{Path.GetFileName(candidate)}을(를) 읽지 못했습니다: {e.Message}");
                }
            }
            return null;
        }
    }

    /// <summary>launcher.json: 접속 주소·번호·관리자 잠금·설치 ID·설치 확인.</summary>
    public sealed class LauncherConfig
    {
        public string ServerUrl = "";
        public int PcId;
        public string AdminCodeHash = "";
        public string DeviceId = "";
        public string InstallRoot = "";
        public string ConfirmedCode = "", ConfirmedServer = "";
        public int ConfirmedPcId;
        public bool ShortcutsCreated, BackupsImported;

        public bool IsConfirmed(string ownCode) =>
            ConfirmedCode == ownCode && ConfirmedServer == ServerUrl && ConfirmedPcId == PcId;

        public bool IsValid => PcId >= 1 && PcId <= 99 && ServerAddress.TryNormalize(ServerUrl, out _, out _);

        public static LauncherConfig Parse(string text)
        {
            var d = Json.ParseObject(text);
            var c = new LauncherConfig
            {
                ServerUrl = d.OptStr("serverUrl") ?? "",
                PcId = (int)d.OptLong("pcId"),
                AdminCodeHash = d.OptStr("adminCodeHash") ?? "",
                DeviceId = d.OptStr("deviceId") ?? "",
                InstallRoot = d.OptStr("installRoot") ?? "",
                ShortcutsCreated = d.OptBool("shortcutsCreated"),
                BackupsImported = d.OptBool("backupsImported"),
            };
            var confirmed = d.OptObj("installConfirmed");
            if (confirmed != null)
            {
                c.ConfirmedCode = confirmed.OptStr("code") ?? "";
                c.ConfirmedServer = confirmed.OptStr("serverUrl") ?? "";
                c.ConfirmedPcId = (int)confirmed.OptLong("pcId");
            }
            return c;
        }

        public string ToJson() => Json.Write(new Dictionary<string, object>
        {
            ["serverUrl"] = ServerUrl, ["pcId"] = (long)PcId, ["adminCodeHash"] = AdminCodeHash, ["deviceId"] = DeviceId,
            ["installRoot"] = InstallRoot, ["shortcutsCreated"] = ShortcutsCreated, ["backupsImported"] = BackupsImported,
            ["installConfirmed"] = new Dictionary<string, object> { ["code"] = ConfirmedCode, ["serverUrl"] = ConfirmedServer, ["pcId"] = (long)ConfirmedPcId },
        }, true);

        public static LauncherConfig Load(string path, Action<string> warn) => AtomicFile.Read(path, Parse, warn);
        public void Save(string path) => AtomicFile.Write(path, ToJson());
    }

    /// <summary>설치한 앱 한 벌의 기록.</summary>
    public sealed class InstallRecord
    {
        public string ZipSha = "", Version = "", RunStatus = "unverified"; // unverified | verified | restored
        public long Revision;
        public Dictionary<string, string> Files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, object> ToJson() => new Dictionary<string, object>
        {
            ["zipSha"] = ZipSha, ["version"] = Version, ["run"] = RunStatus, ["revision"] = Revision,
            ["files"] = Files.ToDictionary(kv => kv.Key, kv => (object)kv.Value),
        };

        public static InstallRecord From(Dictionary<string, object> d)
        {
            if (d == null) return null;
            var r = new InstallRecord { ZipSha = d.OptStr("zipSha") ?? "", Version = d.OptStr("version") ?? "", RunStatus = d.OptStr("run") ?? "unverified", Revision = d.OptLong("revision") };
            var files = d.OptObj("files");
            if (files != null) foreach (var kv in files) r.Files[kv.Key] = kv.Value as string ?? "";
            return r;
        }
    }

    public sealed class AppState
    {
        public string Root = "";
        public InstallRecord Current, Prev;
        public string FailedSha = ""; // 복구한 실패본: 새 승인·명시적 재시도 전까지 자동 재설치 안 함

        public Dictionary<string, object> ToJson() => new Dictionary<string, object>
        {
            ["root"] = Root, ["current"] = Current?.ToJson(), ["prev"] = Prev?.ToJson(), ["failedSha"] = FailedSha,
        };

        public static AppState From(Dictionary<string, object> d) => new AppState
        {
            Root = d.OptStr("root") ?? "", Current = InstallRecord.From(d.OptObj("current")), Prev = InstallRecord.From(d.OptObj("prev")),
            FailedSha = d.OptStr("failedSha") ?? "",
        };
    }

    public sealed class StudentRequest
    {
        public string RequestId, Action, AppId, Status = "pending"; // pending | queued | granted | completed | cancelled | rejected
        public long Revision;
        public bool Final => Status == "completed" || Status == "cancelled" || Status == "rejected";
    }

    /// <summary>state.json: 마지막 수락 목록·관리 정책·설치 기록·학생 요청.</summary>
    public sealed class LauncherState
    {
        public long AcceptedRevision;
        public string AcceptedPayloadSha, AcceptedDocument, InstalledDocument;
        public bool ManagementRequired;
        public long ManagementHoldRevision; // 관리 키가 잘못된 목록을 받은 번호 (더 높은 유효 승인으로만 해제)
        public long PolicyRevision, PolicyNo;
        public string Phase = "prep";
        public long FrozenRevision;
        public bool PolicyReceived;
        public string SelfUpdateFailedSha = "";
        public Dictionary<string, AppState> Apps = new Dictionary<string, AppState>();
        public List<StudentRequest> Requests = new List<StudentRequest>();

        public AppState App(string id)
        {
            if (!Apps.TryGetValue(id, out var s)) Apps[id] = s = new AppState();
            return s;
        }

        public string ToJson() => Json.Write(new Dictionary<string, object>
        {
            ["acceptedRevision"] = AcceptedRevision, ["acceptedPayloadSha"] = AcceptedPayloadSha, ["acceptedDocument"] = AcceptedDocument,
            ["installedDocument"] = InstalledDocument, ["managementRequired"] = ManagementRequired,
            ["managementHoldRevision"] = ManagementHoldRevision,
            ["policy"] = new Dictionary<string, object>
            {
                ["received"] = PolicyReceived, ["revision"] = PolicyRevision, ["policyNo"] = PolicyNo, ["phase"] = Phase, ["frozenRevision"] = FrozenRevision,
            },
            ["selfUpdateFailedSha"] = SelfUpdateFailedSha,
            ["apps"] = Apps.ToDictionary(kv => kv.Key, kv => (object)kv.Value.ToJson()),
            ["requests"] = Requests.Select(r => (object)new Dictionary<string, object>
            {
                ["requestId"] = r.RequestId, ["action"] = r.Action, ["appId"] = r.AppId, ["revision"] = r.Revision, ["status"] = r.Status,
            }).ToList(),
        }, true);

        public static LauncherState Parse(string text)
        {
            var d = Json.ParseObject(text);
            var s = new LauncherState
            {
                AcceptedRevision = d.OptLong("acceptedRevision"), AcceptedPayloadSha = d.OptStr("acceptedPayloadSha"),
                AcceptedDocument = d.OptStr("acceptedDocument"), InstalledDocument = d.OptStr("installedDocument"),
                ManagementRequired = d.OptBool("managementRequired"), ManagementHoldRevision = d.OptLong("managementHoldRevision"),
                SelfUpdateFailedSha = d.OptStr("selfUpdateFailedSha") ?? "",
            };
            var p = d.OptObj("policy");
            if (p != null)
            {
                s.PolicyReceived = p.OptBool("received");
                s.PolicyRevision = p.OptLong("revision");
                s.PolicyNo = p.OptLong("policyNo");
                s.Phase = p.OptStr("phase") ?? "prep";
                s.FrozenRevision = p.OptLong("frozenRevision");
            }
            var apps = d.OptObj("apps");
            if (apps != null) foreach (var kv in apps) s.Apps[kv.Key] = AppState.From(kv.Value as Dictionary<string, object> ?? new Dictionary<string, object>());
            if (d.TryGetValue("requests", out var reqs) && reqs is List<object> list)
                foreach (var item in list.OfType<Dictionary<string, object>>())
                    s.Requests.Add(new StudentRequest
                    {
                        RequestId = item.OptStr("requestId"), Action = item.OptStr("action"), AppId = item.OptStr("appId"),
                        Revision = item.OptLong("revision"), Status = item.OptStr("status") ?? "pending",
                    });
            return s;
        }

        public static LauncherState Load(string path, Action<string> warn) => AtomicFile.Read(path, Parse, warn) ?? new LauncherState();
        public void Save(string path) => AtomicFile.Write(path, ToJson());
    }
}
