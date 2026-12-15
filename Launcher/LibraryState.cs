using System;

namespace PaintWorld.Launcher
{
    // 학생이 보는 상태만 계산한다. 실행 시에는 LauncherCore가 현재 정책을 다시 검사한다.
    internal sealed class LibraryState
    {
        public readonly string Status, Hint, Action;
        public readonly int? Percent;
        public readonly bool Cancel, Enabled;

        LibraryState(string status, string hint, string action = null, int? percent = null, bool cancel = false)
        {
            Status = status;
            Hint = hint;
            Cancel = cancel;
            Enabled = cancel || action != null;
            Action = cancel ? "취소" : action ?? status;
            Percent = percent;
        }

        public static LibraryState For(AppRuntime rt, string block, bool installed, bool update,
            bool online, string id, bool starting = false)
        {
            var stage = rt.Stage;
            var total = rt.Total;
            var queue = rt.QueuePosition;
            switch (stage)
            {
                case "waiting":
                    return new LibraryState("순서 대기", queue == 0 ? "곧 다운로드가 시작돼요." :
                        queue.HasValue ? $"앞에 {queue}대가 있어요. 차례가 오면 자동으로 받아요." : "다운로드 순서를 기다리고 있어요.",
                        cancel: rt.StudentStarted);
                case "download":
                    int? pct = total > 0 ? (int?)Math.Max(0, Math.Min(100, rt.Received * 100.0 / total)) : null;
                    return new LibraryState(pct.HasValue ? $"받는 중  {pct}%" : "받는 중",
                        rt.StudentStarted ? "설치가 끝나면 자동으로 열려요." : "선생님이 앱을 준비하고 있어요.",
                        percent: pct, cancel: rt.StudentStarted && rt.Cancel != null);
                case "verify": return new LibraryState("확인 중", "받은 파일을 확인하고 있어요.");
                case "install": return new LibraryState("설치 중", "설치가 끝날 때까지 기다려 주세요.");
                case "running": return new LibraryState("실행 중", "앱을 열고 있어요.");
            }
            if (starting) return new LibraryState("준비 중", "앱을 준비하고 있어요.");
            if (block != null) return new LibraryState("대기 중", block);
            if (!online && (!installed || id == "game"))
                return new LibraryState("연결 대기", "서버에 다시 연결되면 시작할 수 있어요.");
            if (!online && id == "paint")
                return new LibraryState("오프라인", "지금은 그림 보내기가 어려워요. 이 PC에 저장된 앱을 열어요.", "시작하기");
            var hint = rt.Message;
            if (hint == "설치 완료") hint = null;
            if (!installed || update)
                return new LibraryState(installed ? "업데이트 필요" : "설치 전",
                    hint ?? "다운로드와 설치가 끝나면 자동으로 열려요.", installed ? "업데이트 후 시작" : "설치 후 시작");
            return new LibraryState("설치 완료", hint ?? "바로 시작할 수 있어요.", "시작하기");
        }
    }
}
