using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace PaintWorld.Launcher
{
    /// <summary>해시·RSA 서명 확인 (서버와 같은 RSA PKCS#1 v1.5 / SHA-256, 용도별 접두사).</summary>
    public static class Crypto
    {
        public const string ManifestPrefix = "launcher-manifest-v1\n";
        public const string RegisterPrefix = "launcher-register-v1\n";
        public const string ReportPrefix = "launcher-report-v1\n";
        public const string ResponsePrefix = "launcher-management-v1\n";
        static readonly string Sha256Oid = CryptoConfig.MapNameToOID("SHA256");

        public static string Hex(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            foreach (var b in bytes) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        public static string Sha256Hex(byte[] data)
        {
            using (var sha = SHA256.Create()) return Hex(sha.ComputeHash(data));
        }

        public static string Sha256File(string path)
        {
            using (var sha = SHA256.Create())
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
                return Hex(sha.ComputeHash(stream));
        }

        public static bool IsSha256(string text)
        {
            if (text == null || text.Length != 64) return false;
            foreach (char c in text) if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
            return true;
        }

        /// <summary>사람이 대조하는 8자리 (ABCD-1234).</summary>
        public static string ShortCode(string hex)
        {
            var head = hex.Substring(0, 8).ToUpperInvariant();
            return head.Substring(0, 4) + "-" + head.Substring(4);
        }

        static byte[] WithPrefix(string prefix, byte[] data)
        {
            var p = Encoding.UTF8.GetBytes(prefix);
            var all = new byte[p.Length + data.Length];
            Buffer.BlockCopy(p, 0, all, 0, p.Length);
            Buffer.BlockCopy(data, 0, all, p.Length, data.Length);
            return all;
        }

        /// <summary>서버 공개키 형식 {"n","e"} (Base64 빅엔디언).</summary>
        public static RSAParameters ParsePublic(Dictionary<string, object> jwk, int minBits = 2048)
        {
            if (jwk == null) throw new FormatException("공개키가 없습니다.");
            byte[] n, e;
            try
            {
                n = Convert.FromBase64String(jwk.Str("n"));
                e = Convert.FromBase64String(jwk.Str("e"));
            }
            catch (FormatException) { throw new FormatException("공개키 n·e를 읽지 못했습니다."); }
            n = TrimZeros(n);
            if (n.Length * 8 < minBits || n.Length > 1024 || e.Length == 0 || e.Length > 4)
                throw new FormatException("공개키 크기가 맞지 않습니다.");
            return new RSAParameters { Modulus = n, Exponent = TrimZeros(e) };
        }

        static byte[] TrimZeros(byte[] b)
        {
            int i = 0;
            while (i < b.Length - 1 && b[i] == 0) i++;
            if (i == 0) return b;
            var r = new byte[b.Length - i];
            Buffer.BlockCopy(b, i, r, 0, r.Length);
            return r;
        }

        public static bool Verify(RSAParameters key, string prefix, byte[] data, byte[] signature)
        {
            try
            {
                using (var rsa = new RSACryptoServiceProvider())
                {
                    rsa.PersistKeyInCsp = false;
                    rsa.ImportParameters(key);
                    return rsa.VerifyData(WithPrefix(prefix, data), Sha256Oid, signature);
                }
            }
            catch (CryptographicException) { return false; }
        }

        /// <summary>{payload, signature} 문서의 원문 바이트를 서명 확인한 뒤에만 돌려준다 (다시 직렬화한 값으로 확인하지 않음).</summary>
        public static byte[] OpenSigned(string document, RSAParameters key, string prefix)
        {
            var doc = Json.ParseObject(document);
            byte[] raw, sig;
            try
            {
                raw = Convert.FromBase64String(doc.Str("payload"));
                sig = Convert.FromBase64String(doc.Str("signature"));
            }
            catch (FormatException) { throw new SignatureException("서명 문서 형식이 잘못됐습니다."); }
            if (!Verify(key, prefix, raw, sig)) throw new SignatureException("서명이 맞지 않습니다.");
            return raw;
        }

        public static string Envelope(byte[] raw, byte[] signature) =>
            Json.Write(new Dictionary<string, object> { ["payload"] = Convert.ToBase64String(raw), ["signature"] = Convert.ToBase64String(signature) });

        /// <summary>DER(SubjectPublicKeyInfo) SHA-256 앞 16자 = 서버 fingerprint와 같은 값.</summary>
        public static string Fingerprint(RSAParameters key)
        {
            var rsaKey = DerSeq(DerInt(key.Modulus), DerInt(key.Exponent));
            var algorithm = DerSeq(new byte[] { 0x06, 0x09, 0x2a, 0x86, 0x48, 0x86, 0xf7, 0x0d, 0x01, 0x01, 0x01 }, new byte[] { 0x05, 0x00 });
            var bits = new byte[rsaKey.Length + 1];
            Buffer.BlockCopy(rsaKey, 0, bits, 1, rsaKey.Length);
            var spki = DerSeq(algorithm, Der(0x03, bits));
            return Sha256Hex(spki).Substring(0, 16);
        }

        static byte[] DerInt(byte[] value)
        {
            value = TrimZeros(value);
            if ((value[0] & 0x80) != 0)
            {
                var padded = new byte[value.Length + 1];
                Buffer.BlockCopy(value, 0, padded, 1, value.Length);
                value = padded;
            }
            return Der(0x02, value);
        }

        static byte[] DerSeq(params byte[][] parts)
        {
            using (var ms = new MemoryStream())
            {
                foreach (var p in parts) ms.Write(p, 0, p.Length);
                return Der(0x30, ms.ToArray());
            }
        }

        static byte[] Der(byte tag, byte[] content)
        {
            using (var ms = new MemoryStream())
            {
                ms.WriteByte(tag);
                int len = content.Length;
                if (len < 0x80) ms.WriteByte((byte)len);
                else if (len < 0x100) { ms.WriteByte(0x81); ms.WriteByte((byte)len); }
                else { ms.WriteByte(0x82); ms.WriteByte((byte)(len >> 8)); ms.WriteByte((byte)len); }
                ms.Write(content, 0, content.Length);
                return ms.ToArray();
            }
        }

        public static Dictionary<string, object> PublicJwk(RSAParameters key) => new Dictionary<string, object>
        {
            ["kty"] = "RSA", ["n"] = Convert.ToBase64String(TrimZeros(key.Modulus)), ["e"] = Convert.ToBase64String(TrimZeros(key.Exponent)),
        };
    }

    public sealed class SignatureException : Exception
    {
        public SignatureException(string message) : base(message) { }
    }

    /// <summary>설치별 관리 키 (043). 개인키는 DPAPI(현재 Windows 사용자)로 암호화해 저장한다.</summary>
    public sealed class DeviceKey : IDisposable
    {
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("PaintWorldLauncher.DeviceKey.v1");
        readonly RSACryptoServiceProvider _rsa;
        public RSAParameters Public { get; }
        public string Fingerprint { get; }

        DeviceKey(RSACryptoServiceProvider rsa)
        {
            _rsa = rsa;
            Public = rsa.ExportParameters(false);
            Fingerprint = Crypto.Fingerprint(Public);
        }

        public static DeviceKey LoadOrCreate(string path, out bool created)
        {
            created = false;
            if (File.Exists(path))
            {
                try
                {
                    var blob = System.Security.Cryptography.ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser);
                    var rsa = new RSACryptoServiceProvider { PersistKeyInCsp = false };
                    rsa.ImportCspBlob(blob);
                    return new DeviceKey(rsa);
                }
                catch (CryptographicException) { } // 다른 PC·다른 사용자로 복사된 키: 새로 만든다 (서버가 새 ID를 요구)
            }
            var fresh = new RSACryptoServiceProvider(3072) { PersistKeyInCsp = false };
            var protectedBlob = System.Security.Cryptography.ProtectedData.Protect(fresh.ExportCspBlob(true), Entropy, DataProtectionScope.CurrentUser);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var tmp = path + ".tmp";
            File.WriteAllBytes(tmp, protectedBlob);
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
            created = true;
            return new DeviceKey(fresh);
        }

        public byte[] Sign(string prefix, byte[] data)
        {
            var p = Encoding.UTF8.GetBytes(prefix);
            var all = new byte[p.Length + data.Length];
            Buffer.BlockCopy(p, 0, all, 0, p.Length);
            Buffer.BlockCopy(data, 0, all, p.Length, data.Length);
            lock (_rsa) return _rsa.SignData(all, CryptoConfig.MapNameToOID("SHA256"));
        }

        public void Dispose() => _rsa.Dispose();
    }
}
