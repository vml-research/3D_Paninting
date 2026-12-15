using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace PaintWorld.Launcher
{
    /// <summary>로컬 회전 로그(1 MB → launcher.1.log) + 서버로 보낼 경고·오류 묶음.</summary>
    public sealed class Logger
    {
        const long MaxFile = 1024 * 1024;
        const int MaxPending = 200;
        readonly string _dir;
        readonly object _lock = new object();
        readonly List<Dictionary<string, object>> _pending = new List<Dictionary<string, object>>();
        readonly List<string> _hide = new List<string>();
        int _dropped;

        public Logger(string dir)
        {
            _dir = dir;
            // 서버로 보내는 줄에서 개인 경로를 가린다
            foreach (var p in new[] { Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.UserName })
                if (!string.IsNullOrEmpty(p) && p.Length > 2) _hide.Add(p);
        }

        public string FilePath => Path.Combine(_dir, "launcher.log");

        public void Info(string message) => Write("Log", message);
        public void Warn(string message) => Write("Warning", message);
        public void Error(string message) => Write("Error", message);

        void Write(string level, string message)
        {
            var now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            lock (_lock)
            {
                try
                {
                    Directory.CreateDirectory(_dir);
                    var info = new FileInfo(FilePath);
                    if (info.Exists && info.Length > MaxFile)
                    {
                        var old = Path.Combine(_dir, "launcher.1.log");
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(FilePath, old);
                    }
                    File.AppendAllText(FilePath, $"{now} [{level}] {message}\r\n", Encoding.UTF8);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                if (level == "Log") return;
                if (_pending.Count >= MaxPending) { _pending.RemoveAt(0); _dropped++; }
                var safe = message;
                foreach (var h in _hide) safe = safe.Replace(h, "~");
                _pending.Add(new Dictionary<string, object>
                {
                    ["t"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture), ["level"] = level,
                    ["msg"] = safe.Length > 500 ? safe.Substring(0, 500) : safe,
                });
            }
        }

        /// <summary>보낼 묶음을 꺼낸다. 실패하면 Requeue로 되돌린다 (제한된 분량만 보관).</summary>
        public List<Dictionary<string, object>> Take(out int dropped)
        {
            lock (_lock)
            {
                var batch = new List<Dictionary<string, object>>(_pending);
                _pending.Clear();
                dropped = _dropped;
                _dropped = 0;
                return batch;
            }
        }

        public void Requeue(List<Dictionary<string, object>> batch, int dropped)
        {
            lock (_lock)
            {
                _pending.InsertRange(0, batch);
                _dropped += dropped;
                while (_pending.Count > MaxPending) { _pending.RemoveAt(0); _dropped++; }
            }
        }
    }
}
