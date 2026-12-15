using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PaintWorld.Launcher
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            if (args.Contains("--update-helper")) return UpdateHelper.Run(args);
            var exe = Assembly.GetExecutingAssembly().Location;
            var dir = Path.GetDirectoryName(exe);
            var name = InstanceName(dir);
            string run = Arg(args, "--run"), updated = Arg(args, "--updated");
            using (var mutex = new Mutex(true, "Local\\" + name, out bool created))
            {
                if (!created)
                {
                    Ipc.Send(name, run != null ? "run:" + run : "show"); // 두 번째 실행의 --run은 기존 창으로
                    return 0;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += (s, e) => Crash(dir, e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (s, e) => Crash(dir, e.ExceptionObject as Exception);
                RSAParameters trust;
                try { trust = LauncherCore.LoadTrust(); }
                catch (Exception e)
                {
                    MessageBox.Show(e.Message, "PaintWorld 런처", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return 1;
                }
                if (run == null && updated == null && SelfInstall.IsFreshDownload(dir))
                {
                    Application.Run(new SetupWizard(exe, trust)); // 방금 받은 EXE: 설치 마법사 (받은 폴더에는 아무것도 만들지 않음)
                    return 0;
                }
                using (var core = new LauncherCore(dir, exe, trust))
                {
                    core.Load();
                    core.PendingRunArg = run;
                    Application.Run(new LauncherContext(core, name, run, updated));
                }
                GC.KeepAlive(mutex);
            }
            return 0;
        }

        static int _crashed;

        /// <summary>예상 못 한 오류: 기록하고 알린 뒤 끝낸다. 보이는 창 없이 남아 있으면 다시 실행해도 안 뜨고 지울 수도 없다.</summary>
        static void Crash(string dir, Exception e)
        {
            if (Interlocked.Exchange(ref _crashed, 1) != 0) return;
            try { new Logger(Path.Combine(dir, "logs")).Error($"처리하지 못한 오류로 런처를 끝냅니다: {e}"); } catch (Exception) { }
            try { MessageBox.Show("런처에 오류가 나서 끕니다. 다시 실행해 주세요.\n" + e?.Message, "PaintWorld 런처", MessageBoxButtons.OK, MessageBoxIcon.Error); } catch (Exception) { }
            Environment.Exit(1);
        }

        public static string InstanceName(string dir) =>
            "PaintWorldLauncher-" + Crypto.Sha256Hex(Encoding.UTF8.GetBytes(Path.GetFullPath(dir).TrimEnd('\\').ToLowerInvariant())).Substring(0, 16);

        public static string Arg(string[] args, string key)
        {
            int i = Array.IndexOf(args, key);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
    }

    /// <summary>같은 사용자의 두 번째 실행 → 기존 런처로 한 줄 전달.</summary>
    static class Ipc
    {
        public static void Send(string name, string message)
        {
            try
            {
                using (var pipe = new NamedPipeClientStream(".", name, PipeDirection.Out))
                {
                    pipe.Connect(3000);
                    var bytes = Encoding.UTF8.GetBytes(message + "\n");
                    pipe.Write(bytes, 0, bytes.Length);
                }
            }
            catch (Exception e) when (e is IOException || e is TimeoutException || e is UnauthorizedAccessException) { }
        }

        public static void Listen(string name, Action<string> onMessage, CancellationToken ct)
        {
            new Thread(() =>
            {
                while (!ct.IsCancellationRequested)
                {
                    try
                    {
                        using (var pipe = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
                        {
                            pipe.WaitForConnectionAsync(ct).Wait(ct);
                            using (var reader = new StreamReader(pipe, Encoding.UTF8))
                            {
                                var line = reader.ReadLine();
                                if (!string.IsNullOrEmpty(line) && line.Length < 64) onMessage(line.Trim());
                            }
                        }
                    }
                    catch (OperationCanceledException) { return; }
                    catch (Exception e) when (e is IOException || e is AggregateException) { Thread.Sleep(200); }
                }
            }) { IsBackground = true, Name = "launcher-ipc" }.Start();
        }
    }

    /// <summary>자기 업데이트 도우미: 임시 폴더의 이전 런처 사본으로 실행돼 지정 경로의 런처만 교체한다.</summary>
    static class UpdateHelper
    {
        public static int Run(string[] args)
        {
            string target = Program.Arg(args, "--target"), fresh = Program.Arg(args, "--new"), evt = Program.Arg(args, "--event"),
                   sha = Program.Arg(args, "--sha"), run = Program.Arg(args, "--run");
            int.TryParse(Program.Arg(args, "--pid"), out int pid);
            var dir = Path.GetDirectoryName(target);
            var log = new Logger(Path.Combine(dir, "logs"));
            if (!string.Equals(Path.GetFileName(target), "PaintWorldLauncher.exe", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetDirectoryName(fresh), dir, StringComparison.OrdinalIgnoreCase) || !File.Exists(fresh))
            {
                log.Error("업데이트 도우미: 잘못된 경로라 멈춥니다.");
                return 2;
            }
            try { if (pid > 0) Process.GetProcessById(pid).WaitForExit(60000); } catch (ArgumentException) { }
            using (var m = new Mutex(false, "Local\\" + Program.InstanceName(dir)))
            {
                try { if (m.WaitOne(30000)) m.ReleaseMutex(); } catch (AbandonedMutexException) { m.ReleaseMutex(); }
            }
            var old = target + ".old";
            try
            {
                if (Crypto.Sha256File(fresh) != sha) throw new IOException("새 런처 해시가 다릅니다.");
                if (File.Exists(old)) File.Delete(old);
                Retry(() => File.Move(target, old));
                Retry(() => File.Move(fresh, target));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                log.Error("런처 교체 실패: " + e.Message);
                if (!File.Exists(target) && File.Exists(old)) File.Move(old, target);
                StartLauncher(target, null, run);
                return 1;
            }
            using (var signal = new EventWaitHandle(false, EventResetMode.ManualReset, "Local\\" + evt))
            {
                var started = StartLauncher(target, evt, run);
                if (signal.WaitOne(30000))
                {
                    try { File.Delete(old); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                    log.Info("런처 업데이트 완료");
                    return 0;
                }
                log.Error("새 런처가 30초 안에 준비되지 않아 이전 런처로 되돌립니다.");
                try { if (started != null && !started.HasExited) { started.Kill(); started.WaitForExit(5000); } } catch (Exception) { }
                try
                {
                    var failed = target + ".failed";
                    if (File.Exists(failed)) File.Delete(failed);
                    Retry(() => File.Move(target, failed));
                    Retry(() => File.Move(old, target));
                    File.WriteAllText(Path.Combine(dir, "selfupdate-failed.txt"), sha); // 같은 버전으로 반복 재시작하지 않게
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { log.Error("되돌리기 실패: " + e.Message); }
                StartLauncher(target, null, run);
                return 1;
            }
        }

        static Process StartLauncher(string exe, string evt, string run)
        {
            var args = (evt != null ? $"--updated {evt} " : "") + (run != null ? $"--run {run}" : "");
            try { return Process.Start(new ProcessStartInfo(exe, args.Trim()) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) }); }
            catch (System.ComponentModel.Win32Exception) { return null; }
        }

        static void Retry(Action action)
        {
            for (int i = 0; ; i++)
            {
                try { action(); return; }
                catch (IOException) when (i < 3) { Thread.Sleep(1000); }
            }
        }
    }

    /// <summary>창·트레이·바로가기 실행을 묶는다. 관리 모드에서는 창을 닫아도 트레이에서 보고를 계속한다.</summary>
    sealed class LauncherContext : ApplicationContext
    {
        readonly LauncherCore _core;
        readonly MainForm _main;
        readonly NotifyIcon _tray;
        readonly CancellationTokenSource _ipcStop = new CancellationTokenSource();
        readonly SynchronizationContext _ui;
        bool _exiting;

        public LauncherContext(LauncherCore core, string name, string run, string updatedEvent)
        {
            _core = core;
            _main = new MainForm(core);
            _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            _tray = new NotifyIcon { Icon = _main.Icon ?? SystemIcons.Application, Text = "PaintWorld 런처", Visible = false };
            _tray.DoubleClick += (s, e) => ShowMain();
            _tray.ContextMenu = new ContextMenu(new[] { new MenuItem("열기", (s, e) => ShowMain()) });
            _main.FormClosing += OnClosing;
            _main.ExitRequested += () => Exit();
            core.ExitRequested += why => _ui.Post(_ => Exit(), null);
            core.Changed += () => _ui.Post(_ => _tray.Visible = core.ManagementMode, null);
            Ipc.Listen(name, msg => _ui.Post(_ => OnMessage(msg), null), _ipcStop.Token);
            _main.HandleCreated += (s, e) =>
            {
                if (updatedEvent == null) return;
                try { using (var h = EventWaitHandle.OpenExisting("Local\\" + updatedEvent)) h.Set(); } // 설정 읽기·창 준비 완료
                catch (WaitHandleCannotBeOpenedException) { }
            };
            _ = Startup(run);
        }

        async Task Startup(string run)
        {
            if (run != null && !_core.NeedsSetup && !_core.NeedsConfirm)
            {
                using (var progress = new RunForm(_core, run))
                {
                    progress.Show();
                    await _core.FirstCheck();
                    _core.StartLoops();
                    bool ok = await progress.WaitDone(Task.Run(() => _core.StartApp(run)));
                    _core.PendingRunArg = null;
                    progress.Close();
                    if (!ok) { ShowMain(); return; }
                }
                if (!_core.ManagementMode) { await WaitIdle(); Exit(); }
                else _tray.Visible = true;
                return;
            }
            _core.PendingRunArg = null;
            ShowMain();
            await _core.FirstCheck();
            _core.StartLoops();
        }

        async Task WaitIdle()
        {
            while (_core.Busy || (_core.Accepted?.AvailableApps.Any(a => _core.Runtime(a.Id).Stage != null) ?? false))
                await Task.Delay(500);
        }

        void OnMessage(string msg)
        {
            if (msg.StartsWith("run:", StringComparison.Ordinal))
            {
                var id = msg.Substring(4);
                _ = _core.StartApp(id).ContinueWith(t => { if (!t.Result) _ui.Post(_ => ShowMain(), null); }, TaskScheduler.Default);
            }
            else ShowMain();
        }

        void ShowMain()
        {
            if (_exiting || _main.IsDisposed) return;
            if (!_main.Visible) _main.Show();
            if (_main.WindowState == FormWindowState.Minimized) _main.WindowState = FormWindowState.Normal;
            _main.Activate();
        }

        void OnClosing(object sender, FormClosingEventArgs e)
        {
            if (_exiting) return; // Exit()이 부른 Close
            if (e.CloseReason == CloseReason.WindowsShutDown || e.CloseReason == CloseReason.TaskManagerClosing)
            {
                Shutdown();
                ExitThread();
                return; // 닫기를 그대로 진행
            }
            e.Cancel = true;
            if (_core.ManagementMode)
            {
                _main.Hide(); // 관리 모드: 트레이에서 상태 보고 계속
                _tray.Visible = true;
                return;
            }
            if (_core.Busy && MessageBox.Show(_main, "앱을 받는 중이에요. 런처를 끌까요?", "PaintWorld 런처", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            _ui.Post(_ => Exit(), null); // FormClosing 안에서 Close를 다시 부르면 닫히는 중인 창이 먼저 정리돼 오류가 난다
        }

        void Shutdown()
        {
            _exiting = true;
            _ipcStop.Cancel();
            _tray.Visible = false;
            _tray.Dispose();
            _core.Dispose();
        }

        void Exit()
        {
            if (_exiting) return;
            Shutdown();
            if (!_main.IsDisposed) _main.Close();
            ExitThread();
        }
    }
}
