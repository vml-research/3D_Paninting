using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace PaintWorld.Launcher
{
    public sealed class LauncherEntry
    {
        public string Version, Url, Sha256;
        public long Bytes, Protocol;
    }

    public sealed class AppEntry
    {
        public string Id, Name, Version, Url, Sha256, Folder, Exe, Args;
        public bool Available;
        public long Bytes, InstalledBytes;
        public Dictionary<string, string> Config;
        public string ExeStem => Exe.Substring(0, Exe.Length - 4);
    }

    /// <summary>서명 확인을 통과한 승인 목록 (지시서 042 schema 1).</summary>
    public sealed class Manifest
    {
        public const int SupportedSchema = 1;
        public long Revision;
        public string ReleaseId, Notes, AdminCodeHash, PayloadSha, Document;
        public bool ManagementRequired;
        public RSAParameters? ManagementKey;
        public LauncherEntry Launcher;
        public List<AppEntry> Apps = new List<AppEntry>();

        public AppEntry App(string id) => Apps.FirstOrDefault(a => a.Id == id);
        public IEnumerable<AppEntry> AvailableApps => Apps.Where(a => a.Available);

        static readonly Regex SafeName = new Regex(@"^[A-Za-z0-9_.-]{1,64}$");
        static readonly Regex AppId = new Regex(@"^[a-z]{1,16}$");
        static readonly Regex UrlPath = new Regex(@"^/download/launcher/[0-9A-Za-z-]{1,40}/[A-Za-z0-9_.-]{1,64}$");

        /// <summary>원문 서명을 먼저 확인하고 스키마·필수 필드·중복을 검사한다. 관리 키 오류는 ManagementKeyException.</summary>
        public static Manifest Open(string document, RSAParameters trust)
        {
            var raw = Crypto.OpenSigned(document, trust, Crypto.ManifestPrefix);
            var d = Json.ParseObject(Encoding.UTF8.GetString(raw));
            if (d.Long("schema") != SupportedSchema) throw new FormatException($"지원하지 않는 목록 형식입니다 (schema {d.Long("schema")}).");
            var m = new Manifest
            {
                Revision = d.Long("revision"),
                ReleaseId = d.Str("releaseId"),
                Notes = d.OptStr("notes") ?? "",
                ManagementRequired = d.Bool("managementRequired"),
                AdminCodeHash = d.Str("adminCodeHash"),
                PayloadSha = Crypto.Sha256Hex(raw),
                Document = document,
            };
            if (m.Revision < 1) throw new FormatException("승인 번호가 잘못됐습니다.");
            if (!Crypto.IsSha256(m.AdminCodeHash)) throw new FormatException("관리자 잠금 값이 잘못됐습니다.");
            var l = d.Obj("launcher");
            m.Launcher = new LauncherEntry
            {
                Version = l.Str("version"), Url = CheckUrl(l.Str("url")), Sha256 = CheckSha(l.Str("sha256")),
                Bytes = Positive(l.Long("bytes")), Protocol = l.OptLong("protocol"),
            };
            var ids = new HashSet<string>();
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in d.Arr("apps"))
            {
                var a = item as Dictionary<string, object> ?? throw new FormatException("앱 항목이 객체가 아닙니다.");
                var app = new AppEntry { Id = a.Str("id"), Name = a.Str("name"), Available = a.Bool("available") };
                if (!AppId.IsMatch(app.Id) || !ids.Add(app.Id)) throw new FormatException($"앱 ID가 잘못됐거나 중복됩니다: {app.Id}");
                if (app.Available)
                {
                    app.Version = a.Str("version");
                    app.Url = CheckUrl(a.Str("url"));
                    app.Sha256 = CheckSha(a.Str("sha256"));
                    app.Bytes = Positive(a.Long("bytes"));
                    app.InstalledBytes = Positive(a.Long("installedBytes"));
                    app.Folder = a.Str("folder");
                    app.Exe = a.Str("exe");
                    app.Args = a.Str("args");
                    if (!SafeName.IsMatch(app.Folder) || app.Folder.Trim('.').Length == 0 || app.Folder.EndsWith(".new") || app.Folder.EndsWith(".prev")
                        || !folders.Add(app.Folder))
                        throw new FormatException($"앱 폴더 이름이 잘못됐거나 중복됩니다: {app.Folder}");
                    if (!SafeName.IsMatch(app.Exe) || !app.Exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        throw new FormatException($"실행 파일 이름이 잘못됐습니다: {app.Exe}");
                    var config = a.OptObj("config");
                    if (config != null)
                    {
                        app.Config = new Dictionary<string, string>(StringComparer.Ordinal);
                        foreach (var kv in config)
                            app.Config[kv.Key] = kv.Value as string ?? throw new FormatException($"config 값은 문자열이어야 합니다: {kv.Key}");
                    }
                }
                m.Apps.Add(app);
            }
            if (m.ManagementRequired)
            {
                try { m.ManagementKey = Crypto.ParsePublic(d.OptObj("managementKey"), 3072); }
                catch (FormatException e) { throw new ManagementKeyException(m.Revision, e.Message); }
            }
            return m;
        }

        static string CheckSha(string s) => Crypto.IsSha256(s) ? s : throw new FormatException("SHA-256 값이 잘못됐습니다.");
        static long Positive(long v) => v > 0 ? v : throw new FormatException("크기가 잘못됐습니다.");
        static string CheckUrl(string url) => UrlPath.IsMatch(url) ? url : throw new FormatException($"허용하지 않는 파일 주소입니다: {url}");

        /// <summary>마지막 수락 번호보다 낮으면 거부, 같은 번호에 다른 내용도 거부, 같은 번호·같은 내용은 허용.</summary>
        public static string CheckAcceptance(Manifest m, long lastRevision, string lastPayloadSha)
        {
            if (m.Revision < lastRevision) return $"승인 번호가 낮아졌습니다 (r{m.Revision} < r{lastRevision}).";
            if (m.Revision == lastRevision && lastPayloadSha != null && m.PayloadSha != lastPayloadSha)
                return $"같은 승인 번호(r{m.Revision})에 다른 내용입니다.";
            return null;
        }
    }

    /// <summary>서명·번호는 맞지만 관리 키가 없거나 잘못된 관리 필수 목록: 수락하지 않고 실행만 보류.</summary>
    public sealed class ManagementKeyException : Exception
    {
        public long Revision { get; }
        public ManagementKeyException(long revision, string message) : base(message) { Revision = revision; }
    }

    /// <summary>서버 주소 = 호스트와 포트가 있는 HTTP(S) 원점.</summary>
    public static class ServerAddress
    {
        static readonly Regex Origin = new Regex(@"^(https?)://(\[[0-9A-Fa-f:.]+\]|[A-Za-z0-9.-]+):(\d{1,5})/?$");

        public static bool TryNormalize(string text, out string origin, out string error)
        {
            origin = null;
            var m = Origin.Match((text ?? "").Trim());
            if (!m.Success)
            {
                error = "서버 주소는 http://주소:포트 형식이어야 해요 (예: http://192.168.50.100:8081).";
                return false;
            }
            int port = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            if (port < 1 || port > 65535) { error = "포트 번호가 잘못됐어요."; return false; }
            origin = $"{m.Groups[1].Value.ToLowerInvariant()}://{m.Groups[2].Value}:{port}";
            error = null;
            return true;
        }

        public static bool IsHttps(string origin) => origin.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>앱 실행 인수·config.json 자리표시자. 값 단위로 치환하고 모르는 이름은 오류.</summary>
    public static class Placeholders
    {
        static readonly Regex Token = new Regex(@"\{([A-Za-z0-9]+)\}");

        public static Dictionary<string, string> Values(string serverUrl, int pcId, string dataDir)
        {
            var uri = new Uri(serverUrl);
            return new Dictionary<string, string>
            {
                ["serverUrl"] = serverUrl.TrimEnd('/'),
                ["serverHost"] = uri.Host.Trim('[', ']'),
                ["httpPort"] = uri.Port.ToString(CultureInfo.InvariantCulture),
                ["pcId"] = pcId.ToString(CultureInfo.InvariantCulture),
                ["pcId2"] = pcId.ToString("D2", CultureInfo.InvariantCulture),
                ["dataDir"] = dataDir,
            };
        }

        public static string Expand(string template, Dictionary<string, string> values) =>
            Token.Replace(template ?? "", m => values.TryGetValue(m.Groups[1].Value, out var v) ? v
                : throw new FormatException($"모르는 치환값입니다: {{{m.Groups[1].Value}}}"));
    }
}
