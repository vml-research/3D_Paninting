using System;
using System.Collections;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Networking;
using UnityEngine.UI;

namespace Wonju.PaintApp.UI
{
    public sealed class PhotoDialog : MonoBehaviour
    {
        [Serializable]
        sealed class Reply
        {
            public string status, group, wifi, photo;
            public int number, count;
        }

        AppConfig config;
        string key, fingerprint, shownGroup, lastPhoto, lastWifi;
        Text title, message, wifiNote;
        RawImage wifi, photo;
        RectTransform steps;
        Action closed;

        public static PhotoDialog Create(Transform canvas, UIFactory ui, Action onClose)
        {
            var root = UIFactory.Stretch("PhotoDialog", canvas);
            root.gameObject.AddComponent<Image>().color = UIStyle.Dim;
            var dialog = root.gameObject.AddComponent<PhotoDialog>();
            dialog.closed = onClose;
            var center = new Vector2(.5f, .5f);
            var panel = UIFactory.Rect("Panel", root, center, center, Vector2.zero, new Vector2(860, 700));
            ui.RoundedImage(panel, Color.white, 28);
            RectTransform Box(string name, Transform parent, float x, float y, float w, float h) =>
                UIFactory.Rect(name, parent, center, center, new Vector2(x,y), new Vector2(w,h));

            dialog.title = ui.Label(Box("Title", panel, 0, 287, 800, 54), "내 사진 받기", 36, true, UIStyle.Ink);
            dialog.steps = UIFactory.Stretch("Steps", panel);
            RawImage Step(string label, float x)
            {
                var card = Box(label, dialog.steps, x, 42, 368, 386);
                ui.RoundedImage(card, UIStyle.Hover, 20);
                ui.Label(Box("Step", card, 0, 150, 346, 44), label, 25, true, UIStyle.Accent);
                var image = Box("QR", card, 0, -28, 292, 292).gameObject.AddComponent<RawImage>();
                image.raycastTarget = false;
                return image;
            }
            dialog.wifi = Step("1   행사 Wi-Fi 연결", -196);
            dialog.photo = Step("2   내 사진 받기", 196);
            dialog.wifiNote = ui.Label(Box("NoWifi", dialog.steps, -196, 14, 340, 110),
                "Wi-Fi 연결 방법은\n선생님께 물어보세요.", 22, true, UIStyle.Quiet);
            dialog.message = ui.Label(Box("Message", panel, 0, -204, 800, 84), "", 22, false, UIStyle.Quiet);
            var close = Box("Close", panel, 0, -286, 208, 64);
            var button = close.gameObject.AddComponent<IconButton>();
            button.Init(ui.RoundedImage(close, UIStyle.Accent), null,
                ui.Label(UIFactory.Stretch("Label", close), "닫기", 24, true, Color.white), "색칠 화면으로 돌아가기");
            button.SetNormalColors(UIStyle.Accent, Color.white);
            button.Clicked += dialog.Close;
            root.gameObject.SetActive(false);
            return dialog;
        }

        // 키는 이 Windows 계정에만 보관한다. 설정 파일과 배포 ZIP에는 넣지 않는다.
        public IEnumerator Register(AppConfig settings)
        {
            config = settings;
            if (config.Id < 1 || config.Id > 99) yield break;
            const string pref = "Paint.PhotoStation";
            key = PlayerPrefs.GetString(pref);
            if (string.IsNullOrEmpty(key))
            {
                key = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
                PlayerPrefs.SetString(pref, key);
                PlayerPrefs.Save();
            }
            using (var hash = SHA256.Create())
                fingerprint = BitConverter.ToString(hash.ComputeHash(Encoding.ASCII.GetBytes(key)), 0, 3).Replace("-", "");

            while (this != null)
            {
                if (!gameObject.activeSelf) yield return Request(false);
                yield return new WaitForSecondsRealtime(20f);
            }
        }

        public void Open()
        {
            transform.SetAsLastSibling();
            gameObject.SetActive(true);
            if (string.IsNullOrEmpty(key))
            {
                Notice("이 PC의 학생 번호를 확인해 주세요.");
                return;
            }
            Notice("사진을 확인하고 있어요.");
            StartCoroutine(Refresh());
        }

        public void Close()
        {
            if (!gameObject.activeSelf) return;
            gameObject.SetActive(false);
            closed();
        }

        void Update()
        {
            if (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame) Close();
        }

        void OnDisable()
        {
            ClearImages();
            shownGroup = null;
        }

        IEnumerator Refresh()
        {
            while (true)
            {
                yield return Request(true);
                yield return new WaitForSecondsRealtime(5f);
            }
        }

        IEnumerator Request(bool show)
        {
            var form = new WWWForm();
            form.AddField("studentId", config.Id);
            form.AddField("show", show ? "true" : "false");
            using var request = UnityWebRequest.Post(config.serverUrl + "/api/photos/station", form);
            request.SetRequestHeader("X-Photo-Station", key);
            request.redirectLimit = 0;
            request.timeout = 5;
            yield return request.SendWebRequest();
            if (!show) yield break;

            Reply reply = null;
            if (request.result == UnityWebRequest.Result.Success)
            {
                try { reply = JsonUtility.FromJson<Reply>(request.downloadHandler.text); }
                catch (ArgumentException) { }
            }
            if (reply?.status != "ready" || reply.number != config.Id || string.IsNullOrEmpty(reply.photo))
            {
                Notice(reply?.status switch
                {
                    "pending" => $"선생님의 PC 승인을 기다리고 있어요.\n자리 {config.Id}번   ·   확인 번호 {fingerprint}",
                    "conflict" => $"이 PC의 자리 번호를 선생님께 확인해 주세요.\n자리 {config.Id}번   ·   확인 번호 {fingerprint}",
                    "closed" => "지금은 사진 수령 시간이 아니에요.",
                    "idle" => "선생님이 촬영을 시작하면 QR이 나타나요.",
                    _ => "사진 서버에 연결할 수 없어요. 잠시 후 다시 확인할게요."
                });
                yield break;
            }
            if (shownGroup != null && shownGroup != reply.group)
            {
                Close();
                yield break;
            }
            shownGroup = reply.group;
            if (lastPhoto != reply.photo || lastWifi != reply.wifi)
            {
                ClearImages();
                if (!ReadQr(photo, reply.photo) || (!string.IsNullOrEmpty(reply.wifi) && !ReadQr(wifi, reply.wifi)))
                {
                    Notice("QR을 불러오지 못했어요. 잠시 후 다시 확인할게요.");
                    yield break;
                }
                lastPhoto = reply.photo;
                lastWifi = reply.wifi;
            }

            title.text = $"{reply.group} {reply.number}번   ·   내 사진 {reply.count}장";
            steps.gameObject.SetActive(true);
            wifi.enabled = wifi.texture != null;
            wifiNote.enabled = !wifi.enabled;
            message.rectTransform.anchoredPosition = new Vector2(0, -204);
            message.text = "휴대폰 카메라로 왼쪽부터 차례로 찍어 주세요.\n‘인터넷 없음’이 떠도 Wi-Fi 연결을 유지하세요.";
        }

        void Notice(string text)
        {
            ClearImages();
            title.text = "내 사진 받기";
            message.rectTransform.anchoredPosition = Vector2.zero;
            message.text = text;
        }

        static bool ReadQr(RawImage image, string encoded)
        {
            byte[] bytes;
            try { bytes = Convert.FromBase64String(encoded); }
            catch (FormatException) { return false; }
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
            if (!texture.LoadImage(bytes, true))
            {
                Destroy(texture);
                return false;
            }
            image.texture = texture;
            return true;
        }

        void ClearImages()
        {
            steps.gameObject.SetActive(false);
            if (photo.texture != null) Destroy(photo.texture);
            if (wifi.texture != null) Destroy(wifi.texture);
            photo.texture = wifi.texture = null;
            lastPhoto = lastWifi = null;
        }
    }
}
