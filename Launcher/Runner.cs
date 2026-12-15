using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace PaintWorld.Launcher
{
    public enum LaunchResult
    {
        Verified,      // 10초 넘게 살아 있고 60초 안에 창이 보임
        Unverified,    // 살아 있지만 60초 안에 창이 안 보임, 또는 종료 코드 0으로 바로 끝남
        StartError,    // Process.Start 예외 → 복구
        Crashed,       // 10초 안에 0이 아닌 코드로 끝남 → 복구
    }

    /// <summary>앱 실행: 앱 폴더 안 지정 EXE만, 셸 없이. config.json은 실행 직전에 안전하게 교체한다.</summary>
    public static class Runner
    {
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hWnd);

        public static string ExePath(Paths paths, AppEntry app)
        {
            var dir = Path.GetFullPath(paths.AppDir(app.Folder)).TrimEnd('\\') + "\\";
            var exe = Path.GetFullPath(Path.Combine(dir, app.Exe));
            if (!exe.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) throw new InstallException("bad_path", "앱 폴더 밖의 실행 파일입니다.");
            return exe;
        }

        public static Process FindRunning(Paths paths, AppEntry app)
        {
            string exe;
            try { exe = ExePath(paths, app); } catch (InstallException) { return null; }
            foreach (var p in Process.GetProcessesByName(app.ExeStem))
            {
                try
                {
                    if (string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase)) return p;
                }
                catch (Win32Exception) { }
                catch (InvalidOperationException) { }
                p.Dispose();
            }
            return null;
        }

        public static bool IsRunning(Paths paths, AppEntry app)
        {
            using (var p = FindRunning(paths, app)) return p != null;
        }

        public static void BringToFront(Process p)
        {
            p.Refresh();
            var h = p.MainWindowHandle;
            if (h == IntPtr.Zero) return;
            if (IsIconic(h)) ShowWindow(h, 9); // SW_RESTORE
            SetForegroundWindow(h);
        }

        public static void WriteConfig(Paths paths, AppEntry app, Dictionary<string, string> values)
        {
            if (app.Config == null) return;
            var data = new Dictionary<string, object>();
            foreach (var kv in app.Config) data[kv.Key] = Placeholders.Expand(kv.Value, values);
            AtomicFile.Write(Path.Combine(paths.AppDir(app.Folder), "config.json"), Json.Write(data, true));
        }

        public static Process Start(Paths paths, AppEntry app, Dictionary<string, string> values)
        {
            var exe = ExePath(paths, app);
            Directory.CreateDirectory(paths.AppDataDir(app.Folder));
            WriteConfig(paths, app, values);
            var info = new ProcessStartInfo(exe, Placeholders.Expand(app.Args, values))
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(exe),
            };
            return Process.Start(info) ?? throw new InstallException("start_failed", "앱을 시작하지 못했습니다.");
        }

        /// <summary>새로 설치한 버전의 첫 실행 판정 (런처가 시작한 프로세스에서만).</summary>
        public static async Task<(LaunchResult result, int? exitCode)> Watch(Process p, Func<int, Task> delay = null)
        {
            delay = delay ?? (ms => Task.Delay(ms));
            var started = DateTime.UtcNow;
            while ((DateTime.UtcNow - started).TotalSeconds < 10)
            {
                if (p.HasExited)
                    return p.ExitCode == 0 ? (LaunchResult.Unverified, 0) : (LaunchResult.Crashed, p.ExitCode);
                await delay(250).ConfigureAwait(false);
            }
            while ((DateTime.UtcNow - started).TotalSeconds < 60)
            {
                if (p.HasExited) return (LaunchResult.Unverified, p.ExitCode);
                p.Refresh();
                if (p.MainWindowHandle != IntPtr.Zero) return (LaunchResult.Verified, null);
                await delay(500).ConfigureAwait(false);
            }
            return (LaunchResult.Unverified, null);
        }
    }

    /// <summary>바로가기(WScript.Shell COM, 외부 DLL 없음).</summary>
    public static class Shortcuts
    {
        public static string Desktop => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        public static string StartupLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "PaintWorld 런처.lnk");

        public static void Create(string path, string target, string args, string workDir, string icon)
        {
            var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell을 쓸 수 없습니다.");
            dynamic shell = Activator.CreateInstance(type);
            try
            {
                dynamic link = shell.CreateShortcut(path);
                link.TargetPath = target;
                link.Arguments = args ?? "";
                link.WorkingDirectory = workDir;
                if (icon != null) link.IconLocation = icon;
                link.Save();
                Marshal.FinalReleaseComObject(link);
            }
            finally { Marshal.FinalReleaseComObject(shell); }
        }

        public static IEnumerable<(string path, string args, string name)> Planned(Manifest m, string exe)
        {
            yield return (Path.Combine(Desktop, "PaintWorld 런처.lnk"), "", "PaintWorld 런처");
            if (m == null) yield break;
            foreach (var app in m.AvailableApps)
                yield return (Path.Combine(Desktop, app.Name + ".lnk"), "--run " + app.Id, app.Name);
        }

        public static void CreateAll(Manifest m, string exe)
        {
            foreach (var (path, args, _) in Planned(m, exe)) Create(path, exe, args, Path.GetDirectoryName(exe), exe + ",0");
        }

        public static void RemoveAll(Manifest m, string exe)
        {
            foreach (var (path, _, _) in Planned(m, exe)) if (File.Exists(path)) File.Delete(path);
        }

        public static bool AutoStart
        {
            get => File.Exists(StartupLink);
        }

        public static void SetAutoStart(bool on, string exe)
        {
            if (on) Create(StartupLink, exe, "", Path.GetDirectoryName(exe), exe + ",0");
            else if (File.Exists(StartupLink)) File.Delete(StartupLink);
        }
    }

    /// <summary>예전 색칠 앱 백업 가져오기: 원본은 남기고, 같은 파일은 건너뛰고, 이름이 같고 내용이 다르면 PNG·JSON 쌍에 같은 새 이름.</summary>
    public static class BackupImport
    {
        public static (int copied, int skipped, int renamed) Import(string source, string target)
        {
            int copied = 0, skipped = 0, renamed = 0;
            if (!Directory.Exists(source)) return (0, 0, 0);
            Directory.CreateDirectory(target);
            var src = Path.GetFullPath(source).TrimEnd('\\');
            var dst = Path.GetFullPath(target).TrimEnd('\\');
            if (string.Equals(src, dst, StringComparison.OrdinalIgnoreCase)) return (0, 0, 0);
            foreach (var group in Directory.EnumerateFiles(src).GroupBy(f => Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase))
            {
                var files = group.ToList();
                bool conflict = false;
                var toCopy = new List<string>();
                foreach (var f in files)
                {
                    var existing = Path.Combine(dst, Path.GetFileName(f));
                    if (!File.Exists(existing)) toCopy.Add(f);
                    else if (Same(f, existing)) skipped++;
                    else conflict = true;
                }
                string stem = group.Key;
                if (conflict)
                {
                    toCopy = files; // 쌍이 갈라지지 않게 묶음 전체를 같은 새 이름으로
                    for (int n = 1; ; n++)
                    {
                        var candidate = $"{group.Key}_가져옴{n}";
                        if (files.All(f => !File.Exists(Path.Combine(dst, candidate + Path.GetExtension(f))))) { stem = candidate; break; }
                    }
                    renamed += toCopy.Count;
                }
                foreach (var f in toCopy)
                {
                    File.Copy(f, Path.Combine(dst, stem + Path.GetExtension(f)), false);
                    if (!conflict) copied++;
                }
            }
            return (copied, skipped, renamed);
        }

        static bool Same(string a, string b) =>
            new FileInfo(a).Length == new FileInfo(b).Length && Crypto.Sha256File(a) == Crypto.Sha256File(b);
    }
}
