using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PaintWorld.Launcher
{
    /// <summary>ZIP 안전하게 풀기: 최상위 폴더 한 겹만 벗기고 경로 탈출·중복·링크·선언 크기 초과를 막는다.</summary>
    public static class SafeZip
    {
        public static void Extract(string zipPath, string target, string topFolder, long maxBytes)
        {
            var root = Path.GetFullPath(target).TrimEnd('\\') + "\\";
            Directory.CreateDirectory(root);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                foreach (var entry in zip.Entries)
                {
                    var name = entry.FullName;
                    if (name.Contains("\\") || name.Contains(":") || !name.StartsWith(topFolder + "/", StringComparison.Ordinal))
                        throw new InstallException("bad_zip", $"허용하지 않는 ZIP 경로: {name}");
                    var rel = name.Substring(topFolder.Length + 1);
                    if (rel.Length == 0) continue;
                    bool isDir = rel.EndsWith("/", StringComparison.Ordinal);
                    var parts = rel.TrimEnd('/').Split('/');
                    if (parts.Any(p => p.Length == 0 || p == "." || p == "..") || !seen.Add(rel.TrimEnd('/')))
                        throw new InstallException("bad_zip", $"허용하지 않는 ZIP 경로: {name}");
                    if (((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                        throw new InstallException("bad_zip", $"ZIP 안 링크는 허용하지 않습니다: {name}");
                    var dest = Path.GetFullPath(Path.Combine(root, rel.TrimEnd('/').Replace('/', '\\')));
                    if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        throw new InstallException("bad_zip", $"폴더 밖으로 나가는 경로: {name}");
                    if (isDir) { Directory.CreateDirectory(dest); continue; }
                    total += entry.Length;
                    if (total > maxBytes) throw new InstallException("bad_zip", "압축을 푼 크기가 승인 목록보다 큽니다.");
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    entry.ExtractToFile(dest, false);
                }
            }
        }
    }

    public sealed class InstallProgress
    {
        public string Stage; // download | verify | install
        public long Received, Total;
    }

    /// <summary>앱 설치·교체·복구. 교체는 기록(journal)을 남기고 단계별로 진행해 전원이 꺼져도 마지막 정상본을 되살린다.</summary>
    public sealed class Installer
    {
        static readonly HashSet<string> RuntimeFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "config.json" };
        readonly Paths _paths;
        readonly Logger _log;
        public Func<int, Task> Delay = ms => Task.Delay(ms);

        public Installer(Paths paths, Logger log)
        {
            _paths = paths;
            _log = log;
        }

        public static long FreeBytes(string path)
        {
            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(path));
                return new DriveInfo(root).AvailableFreeSpace;
            }
            catch (Exception e) when (e is ArgumentException || e is IOException) { return long.MaxValue; }
        }

        /// <summary>받기 → 검증 → .new에 풀기. 교체는 Swap에서 따로 한다 (그 사이에 승인·실행 여부를 다시 확인).</summary>
        public async Task<InstallRecord> Prepare(Http http, AppEntry app, long revision, string urlQuery, IProgress<InstallProgress> progress, CancellationToken ct)
        {
            Directory.CreateDirectory(_paths.DownloadDir);
            long need = app.Bytes + app.InstalledBytes + 64L * 1024 * 1024;
            if (FreeBytes(_paths.AppsDir) < need)
                throw new InstallException("disk_full", $"디스크 공간이 부족합니다 (필요 약 {need / 1_000_000} MB).");
            var zip = Path.Combine(_paths.DownloadDir, app.Id + ".zip");
            var newDir = _paths.NewDir(app.Folder);
            try
            {
                progress?.Report(new InstallProgress { Stage = "download", Total = app.Bytes });
                await http.Download(app.Url + (urlQuery ?? ""), zip, app.Bytes, app.Sha256,
                    new Progress<long>(n => progress?.Report(new InstallProgress { Stage = "download", Received = n, Total = app.Bytes })), ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                progress?.Report(new InstallProgress { Stage = "verify", Received = app.Bytes, Total = app.Bytes });
                DeleteDir(newDir);
                await Task.Run(() => SafeZip.Extract(zip, newDir, app.Folder, app.InstalledBytes), ct).ConfigureAwait(false);
                Validate(newDir, app);
                var record = new InstallRecord { ZipSha = app.Sha256, Version = app.Version, Revision = revision, RunStatus = "unverified" };
                foreach (var file in Directory.EnumerateFiles(newDir, "*", SearchOption.AllDirectories))
                {
                    var rel = file.Substring(newDir.Length + 1);
                    if (!RuntimeFiles.Contains(rel)) record.Files[rel] = Crypto.Sha256File(file);
                }
                return record;
            }
            catch
            {
                DeleteDir(newDir);
                throw;
            }
            finally
            {
                TryDeleteFile(zip);
            }
        }

        public static void Validate(string dir, AppEntry app)
        {
            if (!File.Exists(Path.Combine(dir, app.Exe)) || !File.Exists(Path.Combine(dir, "UnityPlayer.dll"))
                || !Directory.Exists(Path.Combine(dir, app.ExeStem + "_Data")))
                throw new InstallException("missing_files", "실행 파일이나 Unity 필수 파일이 없습니다.");
            var versionFile = Path.Combine(dir, "version.txt");
            if (!File.Exists(versionFile) || File.ReadAllText(versionFile).Trim() != app.Version)
                throw new InstallException("missing_files", "version.txt가 승인 버전과 다릅니다.");
        }

        /// <summary>.new를 현재 위치로. 현재본이 실행 확인된 정상본이면 .prev로 보관하고, 아니면 .prev(마지막 정상본)를 그대로 둔다.</summary>
        public async Task Swap(string folder, bool keepCurrentAsPrev)
        {
            var journal = _paths.JournalPath(folder);
            AtomicFile.Write(journal, Json.Write(new Dictionary<string, object> { ["folder"] = folder, ["keepCurrentAsPrev"] = keepCurrentAsPrev }));
            var cur = _paths.AppDir(folder);
            var prev = _paths.PrevDir(folder);
            var old = _paths.OldDir(folder);
            DeleteDir(old);
            if (Directory.Exists(cur))
            {
                if (keepCurrentAsPrev)
                {
                    if (Directory.Exists(prev)) await Move(prev, old).ConfigureAwait(false);
                    await Move(cur, prev).ConfigureAwait(false);
                }
                else await Move(cur, old).ConfigureAwait(false);
            }
            await Move(_paths.NewDir(folder), cur).ConfigureAwait(false);
            DeleteDir(old);
            TryDeleteFile(journal);
            TryDeleteFile(journal + ".bak");
        }

        /// <summary>시작할 때: 끝나지 않은 교체를 기록대로 마무리하거나 되돌린다. 되돌렸으면 true.</summary>
        public bool Recover(string folder)
        {
            var journal = _paths.JournalPath(folder);
            var data = AtomicFile.Read(journal, Json.ParseObject);
            if (data == null) return false;
            var cur = _paths.AppDir(folder);
            var prev = _paths.PrevDir(folder);
            var old = _paths.OldDir(folder);
            var newDir = _paths.NewDir(folder);
            bool rolledBack = false;
            if (!Directory.Exists(cur))
            {
                // 설치 기록은 교체가 끝난 뒤에 저장하므로, 기록과 맞게 교체 전 상태로 되돌린다
                if (data.OptBool("keepCurrentAsPrev") && Directory.Exists(prev))
                {
                    Directory.Move(prev, cur);
                    if (Directory.Exists(old)) Directory.Move(old, prev);
                    rolledBack = true;
                }
                else if (Directory.Exists(old)) { Directory.Move(old, cur); rolledBack = true; }
                else if (Directory.Exists(newDir)) Directory.Move(newDir, cur); // 처음 설치: 되돌릴 것이 없음 (기록이 없어 다음에 다시 받음)
            }
            if (data.OptBool("keepCurrentAsPrev") && !Directory.Exists(prev) && Directory.Exists(old)) Directory.Move(old, prev);
            DeleteDir(old);
            DeleteDir(newDir);
            TryDeleteFile(journal);
            TryDeleteFile(journal + ".bak");
            _log.Warn($"{folder}: 끝나지 않은 교체를 {(rolledBack ? "되돌렸습니다" : "마무리했습니다")}.");
            return rolledBack;
        }

        /// <summary>이전 버전으로 복구: 현재본을 버리고 .prev(마지막 정상본)를 현재로.</summary>
        public async Task RestorePrevious(string folder)
        {
            var prev = _paths.PrevDir(folder);
            if (!Directory.Exists(prev)) throw new InstallException("no_previous", "되돌릴 이전 버전이 없습니다.");
            var cur = _paths.AppDir(folder);
            var old = _paths.OldDir(folder);
            DeleteDir(old);
            var journal = _paths.JournalPath(folder);
            AtomicFile.Write(journal, Json.Write(new Dictionary<string, object> { ["folder"] = folder, ["keepCurrentAsPrev"] = false }));
            if (Directory.Exists(cur)) await Move(cur, old).ConfigureAwait(false);
            await Move(prev, cur).ConfigureAwait(false);
            DeleteDir(old);
            TryDeleteFile(journal);
            TryDeleteFile(journal + ".bak");
        }

        /// <summary>[파일 검사]: 설치 기록과 다른·빠진 파일 (런타임 설정·로그 제외).</summary>
        public static List<string> CheckFiles(string dir, InstallRecord record)
        {
            var problems = new List<string>();
            if (record == null) { problems.Add("설치 기록 없음"); return problems; }
            foreach (var kv in record.Files)
            {
                var path = Path.Combine(dir, kv.Key);
                if (!File.Exists(path)) problems.Add("없음: " + kv.Key);
                else if (Crypto.Sha256File(path) != kv.Value) problems.Add("바뀜: " + kv.Key);
            }
            return problems;
        }

        /// <summary>잠긴 파일은 1초 간격 3번 다시 시도.</summary>
        async Task Move(string from, string to)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    Directory.Move(from, to);
                    return;
                }
                catch (IOException) when (attempt < 3) { await Delay(1000).ConfigureAwait(false); }
                catch (UnauthorizedAccessException) when (attempt < 3) { await Delay(1000).ConfigureAwait(false); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    throw new InstallException("locked", $"폴더를 바꾸지 못했습니다 (사용 중): {Path.GetFileName(from)}");
                }
            }
        }

        public static void DeleteDir(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        static void TryDeleteFile(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
