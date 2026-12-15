using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PaintWorld.Launcher
{
    public sealed class InstallException : Exception
    {
        /// <summary>서버 보고용 오류 분류 (영문 소문자, 원문은 로컬 로그에만).</summary>
        public string Code { get; }
        public InstallException(string code, string message) : base(message) { Code = code; }
    }

    /// <summary>서버 원점 안의 지정 경로만 요청한다. 리디렉션은 따라가지 않는다.</summary>
    public sealed class Http : IDisposable
    {
        readonly HttpClient _client;
        public string Origin { get; set; }

        public Http(string origin)
        {
            Origin = origin;
            var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false };
            _client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        }

        Uri Url(string pathAndQuery)
        {
            if (!pathAndQuery.StartsWith("/", StringComparison.Ordinal) || pathAndQuery.StartsWith("//", StringComparison.Ordinal) || pathAndQuery.Contains(".."))
                throw new InstallException("bad_url", "허용하지 않는 주소입니다.");
            return new Uri(Origin + pathAndQuery);
        }

        public async Task<(int status, string body)> GetString(string path, TimeSpan timeout, CancellationToken ct = default)
        {
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(timeout);
                using (var response = await _client.GetAsync(Url(path), cts.Token).ConfigureAwait(false))
                    return ((int)response.StatusCode, await response.Content.ReadAsStringAsync().ConfigureAwait(false));
            }
        }

        public async Task<(int status, string body)> PostJson(string path, string json, TimeSpan timeout, CancellationToken ct = default)
        {
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(timeout);
                using (var content = new StringContent(json, Encoding.UTF8, "application/json"))
                using (var response = await _client.PostAsync(Url(path), content, cts.Token).ConfigureAwait(false))
                    return ((int)response.StatusCode, await response.Content.ReadAsStringAsync().ConfigureAwait(false));
            }
        }

        /// <summary>파일 받기: 연결 10초, 무응답 30초. 크기 헤더·실제 크기·전체 SHA-256 대조. 일시적 실패만 한 번 재시도.</summary>
        public async Task Download(string path, string dest, long bytes, string sha256, IProgress<long> progress, CancellationToken ct)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    await DownloadOnce(path, dest, bytes, sha256, progress, ct).ConfigureAwait(false);
                    return;
                }
                catch (Exception e) when (attempt == 0 && !ct.IsCancellationRequested && Transient(e))
                {
                    TryDelete(dest);
                    await Task.Delay(1000, ct).ConfigureAwait(false);
                }
                catch
                {
                    TryDelete(dest);
                    throw;
                }
            }
        }

        static bool Transient(Exception e) =>
            e is HttpRequestException || e is IOException || e is TaskCanceledException || e is OperationCanceledException
            || (e is InstallException ie && (ie.Code == "busy" || ie.Code == "timeout"));

        async Task DownloadOnce(string path, string dest, long bytes, string sha256, IProgress<long> progress, CancellationToken ct)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            using (var connect = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                connect.CancelAfter(TimeSpan.FromSeconds(10));
                HttpResponseMessage response;
                try { response = await _client.GetAsync(Url(path), HttpCompletionOption.ResponseHeadersRead, connect.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new InstallException("timeout", "서버가 응답하지 않습니다."); }
                using (response)
                {
                    int code = (int)response.StatusCode;
                    if (code >= 300 && code < 400) throw new InstallException("redirect", "다른 주소로 보내는 응답은 따르지 않습니다.");
                    if (code == 429 || code == 503) throw new InstallException("busy", "서버가 바빠요.");
                    if (code == 403) throw new InstallException("forbidden", "다운로드 허가가 없습니다.");
                    if (code != 200) throw new InstallException("download_failed", $"파일을 받지 못했습니다 (HTTP {code}).");
                    var length = response.Content.Headers.ContentLength;
                    if (length == null || length.Value != bytes) throw new InstallException("size_mismatch", "파일 크기 정보가 승인 목록과 다릅니다.");
                    using (var sha = SHA256.Create())
                    using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var output = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                    {
                        var buffer = new byte[1 << 16];
                        long total = 0;
                        while (true)
                        {
                            int n;
                            using (var idle = CancellationTokenSource.CreateLinkedTokenSource(ct))
                            {
                                idle.CancelAfter(TimeSpan.FromSeconds(30));
                                var read = input.ReadAsync(buffer, 0, buffer.Length, idle.Token);
                                var done = await Task.WhenAny(read, Task.Delay(Timeout.Infinite, idle.Token)).ConfigureAwait(false);
                                if (done != read)
                                {
                                    ct.ThrowIfCancellationRequested();
                                    throw new InstallException("timeout", "30초 동안 받은 데이터가 없습니다.");
                                }
                                n = await read.ConfigureAwait(false);
                            }
                            if (n == 0) break;
                            total += n;
                            if (total > bytes) throw new InstallException("size_mismatch", "승인 목록보다 큰 파일입니다.");
                            sha.TransformBlock(buffer, 0, n, null, 0);
                            await output.WriteAsync(buffer, 0, n, ct).ConfigureAwait(false);
                            progress?.Report(total);
                        }
                        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                        if (total != bytes) throw new IOException("전송이 중간에 끊겼습니다.");
                        if (Crypto.Hex(sha.Hash) != sha256) throw new InstallException("hash_mismatch", "받은 파일의 SHA-256이 승인 목록과 다릅니다.");
                    }
                }
            }
        }

        static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        public void Dispose() => _client.Dispose();
    }
}
