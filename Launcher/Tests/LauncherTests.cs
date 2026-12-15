using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace PaintWorld.Launcher.Tests
{
    static class Fx
    {
        public static string Dir => Path.Combine(AppContext.BaseDirectory, "fixtures");
        public static string Text(string name) => File.ReadAllText(Path.Combine(Dir, name), Encoding.UTF8);
        public static Dictionary<string, object> Obj(string name) => Json.ParseObject(Text(name));
        public static System.Security.Cryptography.RSAParameters Trust => Crypto.ParsePublic(Obj("trust.json"), 3072);

        public static string Temp()
        {
            var dir = Path.Combine(Path.GetTempPath(), "pwl-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public class JsonTests
    {
        [Fact]
        public void RoundTripsAndRejectsDuplicates()
        {
            var d = Json.ParseObject("{\"a\":1,\"b\":\"한글\\n\",\"c\":[true,null,2.5],\"d\":{}}");
            Assert.Equal(1L, d["a"]);
            Assert.Equal("한글\n", d["b"]);
            Assert.Equal(Json.Write(d), Json.Write(Json.ParseObject(Json.Write(d))));
            Assert.Throws<FormatException>(() => Json.ParseObject("{\"a\":1,\"a\":2}"));
            Assert.Throws<FormatException>(() => Json.ParseObject("{\"a\":1} x"));
        }
    }

    public class ManifestTests
    {
        [Fact]
        public void PythonSignedManifestVerifies()
        {
            var m = Manifest.Open(Fx.Text("manifest-r1.json"), Fx.Trust);
            Assert.Equal(1, m.Revision);
            Assert.False(m.ManagementRequired);
            Assert.Equal(new[] { "paint", "game" }, m.AvailableApps.Select(a => a.Id).ToArray());
            Assert.Equal("캐릭터 꾸미기", m.App("paint").Name);
            Assert.True(Crypto.IsSha256(m.Launcher.Sha256));
            Assert.StartsWith("/download/launcher/", m.App("game").Url);
        }

        [Fact]
        public void FingerprintMatchesPython()
        {
            Assert.Equal(Fx.Obj("trust.json").Str("fingerprint"), Crypto.Fingerprint(Fx.Trust));
        }

        [Fact]
        public void TamperedPayloadIsRejected()
        {
            var doc = Fx.Obj("manifest-r1.json");
            var raw = Convert.FromBase64String(doc.Str("payload"));
            var text = Encoding.UTF8.GetString(raw).Replace("\"revision\":1", "\"revision\":9");
            doc["payload"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
            Assert.Throws<SignatureException>(() => Manifest.Open(Json.Write(doc), Fx.Trust));
        }

        [Fact]
        public void OtherKeyIsRejected()
        {
            using (var rsa = new System.Security.Cryptography.RSACryptoServiceProvider(3072))
                Assert.Throws<SignatureException>(() => Manifest.Open(Fx.Text("manifest-r1.json"), rsa.ExportParameters(false)));
        }

        [Fact]
        public void ManagedManifestCarriesManagementKey()
        {
            var m = Manifest.Open(Fx.Text("manifest-r2-managed.json"), Fx.Trust);
            Assert.True(m.ManagementRequired);
            Assert.NotNull(m.ManagementKey);
            Assert.Equal(2, m.Revision);
        }

        [Fact]
        public void AcceptanceRules()
        {
            var m = Manifest.Open(Fx.Text("manifest-r2-managed.json"), Fx.Trust);
            Assert.Null(Manifest.CheckAcceptance(m, 1, "x"));          // 높은 번호
            Assert.Null(Manifest.CheckAcceptance(m, 2, m.PayloadSha));  // 같은 번호, 같은 내용
            Assert.NotNull(Manifest.CheckAcceptance(m, 2, "other"));    // 같은 번호, 다른 내용
            Assert.NotNull(Manifest.CheckAcceptance(m, 3, "x"));        // 낮은 번호
        }

        [Fact]
        public void PythonSignedManagementReplyOpens()
        {
            var m = Manifest.Open(Fx.Text("manifest-r2-managed.json"), Fx.Trust);
            var fx = Fx.Obj("register-reply.json");
            var reply = ManagementClient.Open(fx.Str("document"), fx.Str("deviceId"), fx.Str("nonce"), m);
            Assert.Equal("pending", reply.Status);
            Assert.Throws<SignatureException>(() => ManagementClient.Open(fx.Str("document"), fx.Str("deviceId"), "other-nonce", m));
            var r1 = Manifest.Open(Fx.Text("manifest-r1.json"), Fx.Trust);
            Assert.Throws<SignatureException>(() => ManagementClient.Open(fx.Str("document"), fx.Str("deviceId"), fx.Str("nonce"), r1));
        }

        [Fact]
        public void DeviceKeySignsAndVerifies()
        {
            var dir = Fx.Temp();
            var path = Path.Combine(dir, "keys", "device.key");
            using (var key = DeviceKey.LoadOrCreate(path, out bool created))
            {
                Assert.True(created);
                var data = Encoding.UTF8.GetBytes("{\"a\":1}");
                var sig = key.Sign(Crypto.ReportPrefix, data);
                var pub = Crypto.ParsePublic(Crypto.PublicJwk(key.Public), 3072);
                Assert.True(Crypto.Verify(pub, Crypto.ReportPrefix, data, sig));
                Assert.False(Crypto.Verify(pub, Crypto.RegisterPrefix, data, sig)); // 용도 접두어가 다르면 실패
                using (var again = DeviceKey.LoadOrCreate(path, out bool created2))
                {
                    Assert.False(created2);
                    Assert.Equal(key.Fingerprint, again.Fingerprint);
                }
            }
        }
    }

    public class SettingsTests
    {
        [Fact]
        public void PlaceholdersExpandAndRejectUnknown()
        {
            var v = Placeholders.Values("http://10.0.0.5:8081", 7, @"C:\pw\data\PaintApp");
            Assert.Equal("-serverIp 10.0.0.5 -httpPort 8081 -characterId 7", Placeholders.Expand("-serverIp {serverHost} -httpPort {httpPort} -characterId {pcId}", v));
            Assert.Equal("07", Placeholders.Expand("{pcId2}", v));
            Assert.Throws<FormatException>(() => Placeholders.Expand("{nope}", v));
        }

        [Theory]
        [InlineData("http://192.168.50.100:8081", true)]
        [InlineData("http://192.168.50.100:8081/", true)]
        [InlineData("https://host.example:8443", true)]
        [InlineData("http://192.168.50.100", false)]
        [InlineData("ftp://x:1", false)]
        [InlineData("http://x:8081/path", false)]
        public void ServerAddress(string text, bool ok)
        {
            Assert.Equal(ok, PaintWorld.Launcher.ServerAddress.TryNormalize(text, out _, out _));
        }

        [Fact]
        public void ConfigRecoversFromBackup()
        {
            var dir = Fx.Temp();
            var path = Path.Combine(dir, "launcher.json");
            var cfg = new LauncherConfig { ServerUrl = "http://10.0.0.5:8081", PcId = 7, DeviceId = new string('a', 32) };
            cfg.Save(path);
            cfg.PcId = 8;
            cfg.Save(path); // 이제 .bak = 7번
            File.WriteAllText(path, "{ 깨짐");
            var loaded = LauncherConfig.Load(path, _ => { });
            Assert.Equal(7, loaded.PcId);
            File.WriteAllText(path + ".bak", "x");
            Assert.Null(LauncherConfig.Load(path, _ => { }));
        }

        [Fact]
        public void ConfirmationIsTiedToCodeServerAndPc()
        {
            var cfg = new LauncherConfig { ServerUrl = "http://10.0.0.5:8081", PcId = 7, ConfirmedCode = "ABCD-1234", ConfirmedServer = "http://10.0.0.5:8081", ConfirmedPcId = 7 };
            Assert.True(cfg.IsConfirmed("ABCD-1234"));
            Assert.False(cfg.IsConfirmed("ABCD-9999"));
            cfg.PcId = 8;
            Assert.False(cfg.IsConfirmed("ABCD-1234"));
        }
    }

    public class InstallTests
    {
        static string Zip(string dir, params (string name, string text)[] entries)
        {
            var path = Path.Combine(dir, "t.zip");
            using (var z = ZipFile.Open(path, ZipArchiveMode.Create))
                foreach (var (name, text) in entries)
                    using (var w = new StreamWriter(z.CreateEntry(name).Open())) w.Write(text);
            return path;
        }

        [Fact]
        public void SafeZipStripsTopFolder()
        {
            var dir = Fx.Temp();
            var zip = Zip(dir, ("App/a.txt", "1"), ("App/sub/b.txt", "2"));
            SafeZip.Extract(zip, Path.Combine(dir, "out"), "App", 100);
            Assert.Equal("2", File.ReadAllText(Path.Combine(dir, "out", "sub", "b.txt")));
        }

        [Theory]
        [InlineData("App/../evil.txt")]
        [InlineData("Other/a.txt")]
        [InlineData("App/c:x.txt")]
        public void SafeZipRejectsBadPaths(string name)
        {
            var dir = Fx.Temp();
            var zip = Zip(dir, (name, "x"));
            Assert.Throws<InstallException>(() => SafeZip.Extract(zip, Path.Combine(dir, "out"), "App", 100));
        }

        [Fact]
        public void SafeZipRejectsOversize()
        {
            var dir = Fx.Temp();
            var zip = Zip(dir, ("App/a.txt", new string('x', 50)));
            Assert.Throws<InstallException>(() => SafeZip.Extract(zip, Path.Combine(dir, "out"), "App", 10));
        }

        static void Put(string dir, string text)
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "v.txt"), text);
        }

        static string Read(string dir) => File.ReadAllText(Path.Combine(dir, "v.txt"));

        [Fact]
        public async Task SwapKeepsVerifiedAsPrevious()
        {
            var paths = new Paths(Fx.Temp());
            var installer = new Installer(paths, new Logger(paths.LogsDir));
            Put(paths.AppDir("A"), "v1");
            Put(paths.PrevDir("A"), "v0");
            Put(paths.NewDir("A"), "v2");
            await installer.Swap("A", keepCurrentAsPrev: true);
            Assert.Equal("v2", Read(paths.AppDir("A")));
            Assert.Equal("v1", Read(paths.PrevDir("A")));
            Assert.False(Directory.Exists(paths.NewDir("A")));
            Assert.False(File.Exists(paths.JournalPath("A")));

            Put(paths.NewDir("A"), "v3");
            await installer.Swap("A", keepCurrentAsPrev: false); // 미확인본은 이전 정상본을 밀어내지 않는다
            Assert.Equal("v3", Read(paths.AppDir("A")));
            Assert.Equal("v1", Read(paths.PrevDir("A")));

            await installer.RestorePrevious("A");
            Assert.Equal("v1", Read(paths.AppDir("A")));
            Assert.False(Directory.Exists(paths.PrevDir("A")));
        }

        [Fact]
        public void RecoverRollsBackInterruptedSwap()
        {
            var paths = new Paths(Fx.Temp());
            var installer = new Installer(paths, new Logger(paths.LogsDir));
            // keepCurrentAsPrev 교체가 cur→prev 뒤에 멈춤: prev=v1(현재였던 것), old=v0, new=v2, cur 없음
            Put(paths.PrevDir("A"), "v1");
            Put(paths.OldDir("A"), "v0");
            Put(paths.NewDir("A"), "v2");
            AtomicFile.Write(paths.JournalPath("A"), "{\"folder\":\"A\",\"keepCurrentAsPrev\":true}");
            Assert.True(installer.Recover("A"));
            Assert.Equal("v1", Read(paths.AppDir("A")));
            Assert.Equal("v0", Read(paths.PrevDir("A")));
            Assert.False(Directory.Exists(paths.NewDir("A")));
            Assert.False(Directory.Exists(paths.OldDir("A")));
            Assert.False(installer.Recover("A")); // 기록이 없으면 아무것도 안 함
        }

        [Fact]
        public void CheckFilesFindsChanges()
        {
            var dir = Fx.Temp();
            File.WriteAllText(Path.Combine(dir, "a"), "1");
            var record = new InstallRecord();
            record.Files["a"] = Crypto.Sha256File(Path.Combine(dir, "a"));
            record.Files["b"] = new string('0', 64);
            Assert.Equal(new[] { "없음: b" }, Installer.CheckFiles(dir, record).ToArray());
            File.WriteAllText(Path.Combine(dir, "a"), "2");
            Assert.Equal(2, Installer.CheckFiles(dir, record).Count);
        }

        [Fact]
        public async Task WatchClassifiesEarlyExit()
        {
            var crash = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 3") { UseShellExecute = false, CreateNoWindow = true });
            Assert.Equal((LaunchResult.Crashed, 3), await Runner.Watch(crash));
            var quit = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0") { UseShellExecute = false, CreateNoWindow = true });
            Assert.Equal(LaunchResult.Unverified, (await Runner.Watch(quit)).result);
        }

        [Fact]
        public void BackupImportRenamesConflictingPairs()
        {
            var dir = Fx.Temp();
            var src = Path.Combine(dir, "src");
            var dst = Path.Combine(dir, "dst");
            Directory.CreateDirectory(src);
            Directory.CreateDirectory(dst);
            File.WriteAllText(Path.Combine(src, "7.png"), "new");
            File.WriteAllText(Path.Combine(src, "7.json"), "{}");
            File.WriteAllText(Path.Combine(src, "8.png"), "same");
            File.WriteAllText(Path.Combine(dst, "7.png"), "old");
            File.WriteAllText(Path.Combine(dst, "8.png"), "same");
            var (copied, skipped, renamed) = BackupImport.Import(src, dst);
            Assert.Equal((0, 1, 2), (copied, skipped, renamed));
            Assert.Equal("new", File.ReadAllText(Path.Combine(dst, "7_가져옴1.png")));
            Assert.True(File.Exists(Path.Combine(dst, "7_가져옴1.json")));
            Assert.Equal("old", File.ReadAllText(Path.Combine(dst, "7.png")));
            Assert.True(File.Exists(Path.Combine(src, "7.png"))); // 원본 유지
        }
    }

    public class SelfInstallTests
    {
        [Theory]
        [InlineData("PaintWorldLauncher_07.exe", 7)]
        [InlineData(@"C:\Users\x\Downloads\PaintWorldLauncher_12 (1).exe", 12)]
        [InlineData("PaintWorldLauncher.exe", null)]
        [InlineData("PaintWorldLauncher_00.exe", null)]
        public void PcIdFromFileName(string name, int? expected) => Assert.Equal(expected, SelfInstall.PcIdFromName(name));

        [Fact]
        public void OriginFromZoneIdentifier()
        {
            Assert.Equal("http://10.50.119.78:8081", SelfInstall.OriginFromZone("[ZoneTransfer]\r\nZoneId=3\r\nReferrerUrl=http://10.50.119.78:8081/download\r\nHostUrl=http://10.50.119.78:8081/download/PaintWorldLauncher_07.exe\r\n"));
            Assert.Equal("http://host:8081", SelfInstall.OriginFromZone("ZoneId=3\nHostUrl=about:internet\nReferrerUrl=http://host:8081/download"));
            Assert.Null(SelfInstall.OriginFromZone("ZoneId=3"));
            Assert.Null(SelfInstall.OriginFromZone(null));
        }

        [Fact]
        public void InstallCopiesVerifiesAndWritesConfirmedConfig()
        {
            var dir = Fx.Temp();
            var src = Path.Combine(dir, "dl");
            Directory.CreateDirectory(src);
            var exe = Path.Combine(src, "PaintWorldLauncher_07.exe");
            File.WriteAllText(exe, "launcher bytes");
            Assert.True(SelfInstall.IsFreshDownload(src));
            var old = Path.Combine(dir, "old");
            Directory.CreateDirectory(old);
            File.WriteAllText(Path.Combine(old, "1.png"), "art");
            var sha = Crypto.Sha256File(exe);
            var o = new SelfInstall.Options
            {
                Target = Path.Combine(dir, "PaintWorld"), ServerUrl = "http://10.0.0.5:8081", PcId = 7, AdminCodeHash = new string('a', 64),
                OwnCode = Crypto.ShortCode(sha), BackupSource = old, PaintFolder = "PaintApp",
            };
            var dest = SelfInstall.Install(exe, sha, o, out bool existing);
            Assert.False(existing);
            Assert.Equal(sha, Crypto.Sha256File(dest));
            Assert.True(File.Exists(Path.Combine(dir, "PaintWorld", "data", "PaintApp", "Backups", "1.png")));
            var cfg = LauncherConfig.Load(Path.Combine(dir, "PaintWorld", "launcher.json"), _ => { });
            Assert.True(cfg.IsConfirmed(Crypto.ShortCode(sha)) && cfg.IsValid && cfg.DeviceId.Length == 32);
            Assert.False(SelfInstall.IsFreshDownload(Path.Combine(dir, "PaintWorld")));
            SelfInstall.Install(exe, sha, o, out existing); // 두 번째는 그대로 둔다
            Assert.True(existing);
            Assert.Equal(cfg.DeviceId, LauncherConfig.Load(Path.Combine(dir, "PaintWorld", "launcher.json"), _ => { }).DeviceId);
            o.Target = src;
            Assert.Throws<InstallException>(() => SelfInstall.Install(exe, sha, o, out _)); // 받은 폴더 자체에는 설치 안 함
        }
    }

    public class TrustTests
    {
        [Fact]
        public void EmbeddedTrustKeyLoads()
        {
            Assert.Equal(Fx.Obj("trust.json").Str("fingerprint"), Crypto.Fingerprint(LauncherCore.LoadTrust()));
        }
    }
}
