using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace PaintWorld.Launcher
{
    /// <summary>관리 모드(043) 서버 응답: 승인 목록의 managementKey로 서명 확인을 통과한 것만.</summary>
    public sealed class ManagementReply
    {
        public string Status = "", Fingerprint;
        public long Revision, PolicyRevision, PolicyNo, FrozenRevision;
        public string Phase = "prep";
        public List<Dictionary<string, object>> Items = new List<Dictionary<string, object>>();
        public Dictionary<string, object> Grant;
        public List<Dictionary<string, object>> Requests = new List<Dictionary<string, object>>();
    }

    /// <summary>등록·보고 메시지 만들기와 응답 확인. 네트워크·상태 반영은 LauncherCore가 한다.</summary>
    public sealed class ManagementClient
    {
        readonly Http _http;
        readonly Func<DeviceKey> _key;
        public string SessionId { get; } = Guid.NewGuid().ToString("N");
        long _seq;

        public ManagementClient(Http http, Func<DeviceKey> key)
        {
            _http = http;
            _key = key;
        }

        public static string NewId() => Guid.NewGuid().ToString("N");
        static string Nonce() => Guid.NewGuid().ToString("N").Substring(0, 20);

        public async Task<ManagementReply> Register(string deviceId, int pcId, Manifest m)
        {
            var key = _key();
            var jwk = Crypto.PublicJwk(key.Public);
            var nonce = Nonce();
            var body = new Dictionary<string, object>
            {
                ["deviceId"] = deviceId, ["pcId"] = (long)pcId, ["nonce"] = nonce, ["protocol"] = (long)LauncherCore.ManagementProtocol,
                ["publicKey"] = new Dictionary<string, object> { ["n"] = jwk["n"], ["e"] = jwk["e"] },
            };
            return await Send("/api/launcher/register", Crypto.RegisterPrefix, body, deviceId, nonce, m).ConfigureAwait(false);
        }

        public async Task<ManagementReply> Report(Dictionary<string, object> body, string deviceId, Manifest m)
        {
            var nonce = Nonce(); // 네트워크 재시도마다 난수와 순번을 새로
            body["deviceId"] = deviceId;
            body["sessionId"] = SessionId;
            body["seq"] = System.Threading.Interlocked.Increment(ref _seq);
            body["nonce"] = nonce;
            return await Send("/api/launcher/report", Crypto.ReportPrefix, body, deviceId, nonce, m).ConfigureAwait(false);
        }

        async Task<ManagementReply> Send(string path, string prefix, Dictionary<string, object> body, string deviceId, string nonce, Manifest m)
        {
            var raw = Encoding.UTF8.GetBytes(Json.Write(body));
            var (status, text) = await _http.PostJson(path, Crypto.Envelope(raw, _key().Sign(prefix, raw)), TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            if (status != 200) throw new InstallException(status == 503 ? "management_key" : "management_http", $"관리 서버 응답 {status}");
            return Open(text, deviceId, nonce, m);
        }

        /// <summary>기기·요청 난수·승인 번호가 맞는 응답만 받는다.</summary>
        public static ManagementReply Open(string document, string deviceId, string nonce, Manifest m)
        {
            if (m?.ManagementKey == null) throw new SignatureException("관리 키가 없는 목록입니다.");
            var d = Json.ParseObject(Encoding.UTF8.GetString(Crypto.OpenSigned(document, m.ManagementKey.Value, Crypto.ResponsePrefix)));
            if (d.Str("deviceId") != deviceId || d.Str("nonce") != nonce) throw new SignatureException("다른 기기나 요청의 응답입니다.");
            var reply = new ManagementReply { Status = d.Str("status"), Fingerprint = d.OptStr("fingerprint"), Revision = d.Long("revision") };
            var policy = d.Obj("policy");
            reply.PolicyRevision = policy.Long("revision");
            reply.PolicyNo = policy.Long("policyNo");
            reply.Phase = policy.Str("phase");
            reply.FrozenRevision = policy.TryGetValue("frozenRevision", out var fr) && fr is long l ? l : 0;
            if (d.TryGetValue("items", out var items) && items is List<object> list)
                foreach (var i in list) if (i is Dictionary<string, object> o) reply.Items.Add(o);
            reply.Grant = d.OptObj("grant");
            if (d.TryGetValue("requests", out var reqs) && reqs is List<object> rl)
                foreach (var r in rl) if (r is Dictionary<string, object> o) reply.Requests.Add(o);
            return reply;
        }
    }
}
