"""031 · 실제 발급 정보와 분리된 임시 행사로 검증한다."""
import io
import json
import re
import zipfile

import pytest
from fastapi.testclient import TestClient

import photo_pages
from main import create_app

JPEG = b"\xff\xd8\xff\xe0" + b"0" * 100


def local(app):
    return TestClient(app, client=("127.0.0.1", 1234))


def change(admin, action):
    page = admin.get("/photos/cards")
    token = re.search('name="confirmation" value="([^"]+)"', page.text)[1]
    response = admin.post("/photos/cards", data={"action": action, "confirmation": token}, follow_redirects=False)
    assert response.status_code == 303


@pytest.fixture
def admin(tmp_path):
    client = local(create_app(tmp_path))
    change(client, "issue")
    return client


def start(admin, key="am"):
    change(admin, key)
    result = admin.get("/api/photos/session").json()
    assert set(result) == {"sessionId", "group"}
    return result["sessionId"]


def post(client, session, number=7, data=JPEG, device="quest-1a2b3c4d"):
    fields = {"device": device, "characterId": number}
    if session is not None:
        fields["sessionId"] = session
    return client.post("/api/photos", data=fields, files={"file": ("photo.jpg", data, "image/jpeg")})


def header(root, key="am", n=7):
    code = json.loads((root / "photo_sessions.json").read_text("utf8"))["groups"][key]["cards"][n-1]
    return {"X-Photo-Code": code}


def test_isolation_late_upload_and_restart(admin, tmp_path, caplog):
    phone = TestClient(admin.app)
    assert phone.get("/api/photos/session").json()["sessionId"] == ""
    am = start(admin)
    first = post(phone, am).json()["file"]
    other = post(phone, am, 8).json()["file"]
    change(admin, "pause")
    assert not phone.get("/api/photos/session").json()["sessionId"]
    pm = start(admin, "pm")
    assert pm != am
    afternoon = post(phone, pm, data=JPEG+b"pm").json()["file"]
    late = post(phone, am, data=JPEG+b"late").json()["file"]
    assert first != late
    legacy = tmp_path / "photos" / "07번_20261101-110000_quest-ff.jpg"
    legacy.write_bytes(JPEG)
    assert len(admin.get("/api/photos").json()["photos"]) == 5
    restarted = create_app(tmp_path)
    phone = TestClient(restarted)
    assert phone.get("/api/photos/session").json()["sessionId"] == pm
    for key, n, expected in [("am", 7, {first: JPEG, late: JPEG+b"late"}),
                             ("am", 8, {other: JPEG}), ("pm", 7, {afternoon: JPEG+b"pm"}), ("pm", 8, {})]:
        headers = header(tmp_path, key, n)
        listing = phone.get("/api/photos/view", headers=headers)
        assert listing.json()["group"] == ("오전" if key == "am" else "오후")
        assert listing.json()["number"] == n
        assert set(listing.json()["files"]) == set(expected)
        for name in {first, late, other, afternoon, legacy.name}:
            response = phone.get("/photos/file/"+name, headers=headers)
            if name in expected:
                assert response.content == expected[name]
            else:
                assert response.status_code == 404
            assert response.headers["cache-control"] == "no-store"
        response = phone.get("/photos/all.zip", headers=headers)
        with zipfile.ZipFile(io.BytesIO(response.content)) as archive:
            assert {name: archive.read(name) for name in archive.namelist()} == expected
        assert headers["X-Photo-Code"] not in caplog.text
    assert phone.get("/photos/7").status_code == phone.get("/photos/7.zip").status_code == 404
    change(local(restarted), "close")
    assert post(phone, pm).status_code == 403
    old = header(tmp_path)
    for bad in ({}, {"X-Photo-Code": am}, {"X-Photo-Code": "x"*32}, old):
        for path in ("/api/photos/view", "/photos/file/"+first, "/photos/all.zip"):
            r = phone.get(path, headers=bad)
            assert r.status_code == 404 and old["X-Photo-Code"].encode() not in r.content
    change(local(restarted), "issue")
    assert header(tmp_path) != old
    assert phone.get("/api/photos/view", headers=old).status_code == 404
    assert post(phone, am).status_code == 403
    assert legacy.read_bytes() == JPEG


def test_local_management(admin, tmp_path):
    phone = TestClient(admin.app)
    for path in ("/photos/cards", "/photos/cards?group=am", "/api/photos"):
        assert phone.get(path).status_code == 403
    for client, expected in [(phone, 403), (admin, 409)]:
        assert client.post("/photos/cards", data={"action":"am", "confirmation":"wrong"}).status_code == expected
    assert admin.get("/photos/cards?action=am").status_code == 200
    assert not phone.get("/api/photos/session").json()["sessionId"]
    assert post(phone, None).status_code == 422
    assert post(phone, "wrong").status_code == 403
    never_started = json.loads((tmp_path/"photo_sessions.json").read_text())["groups"]["pm"]["upload"]
    assert post(phone, never_started).status_code == 403
    am = start(admin)
    for token in (am, "x"*32):
        assert phone.get("/api/photos/view", headers={"X-Photo-Code":token}).status_code == 404
    assert post(phone, header(tmp_path)["X-Photo-Code"]).status_code == 403


def test_cards(admin, tmp_path, monkeypatch):
    monkeypatch.setenv("EVENT_WIFI_SSID", "event")
    monkeypatch.setenv("EVENT_WIFI_PASSWORD", "pw")
    monkeypatch.setenv("EVENT_PUBLIC_HOST", "192.168.50.100:8081")
    am = start(admin)
    for key, label in (("am", "오전"), ("pm", "오후")):
        path = "/photos/cards?group="+key
        page = admin.get(path)
        assert page.status_code == 200 and page.headers["cache-control"] == "no-store"
        assert page.text.count("<svg") == 40
        assert page.text.count('class="card"') == 20
        assert page.text.count('class="page"') == 5
        assert f"{label} 7번" in page.text
        assert page.text == local(create_app(tmp_path)).get(path).text
    assert admin.get("/api/photos/session").json()["sessionId"] == am
    import segno
    urls = []
    make = segno.make
    monkeypatch.setattr(segno, "make", lambda text, **kw: urls.append(text) or make(text, **kw))
    admin.get("/photos/cards?group=am&from=7&to=7")
    assert urls[1] == "http://192.168.50.100:8081/photos/view#" + header(tmp_path)["X-Photo-Code"]
    assert admin.get("/photos/view").headers["referrer-policy"] == "no-referrer"


@pytest.mark.parametrize("missing", ["EVENT_WIFI_SSID", "EVENT_WIFI_PASSWORD"])
def test_missing_wifi(admin, monkeypatch, missing):
    monkeypatch.setenv("EVENT_WIFI_SSID", "event")
    monkeypatch.setenv("EVENT_WIFI_PASSWORD", "pw")
    monkeypatch.setenv(missing, "")
    page = admin.get("/photos/cards?group=am&to=2")
    assert page.text.count("<svg") == 2 and missing in page.text and "설정 안 됨" in page.text


def test_upload_validation(admin, tmp_path):
    am = start(admin)
    for device in ("../x", "Quest-1", "quest-1\n"):
        assert post(admin, am, device=device).status_code == 400
    for n in (-1, 0, 100):
        assert post(admin, am, n).status_code == 400
    assert post(admin, am, data=b"bad").status_code == 400
    assert post(admin, am, data=JPEG + bytes(4*1024*1024)).status_code == 413
    for name in ("..%2Fpoints.json", "07번_x.jpg", "points.json", "..\\x.jpg"):
        assert admin.get("/photos/file/"+name, headers=header(tmp_path)).status_code == 404


def test_failed_write_preserves_event(admin, tmp_path, monkeypatch):
    am = start(admin)
    def fail(*args):
        raise OSError("disk full")
    monkeypatch.setattr("photo_sessions._write_json_atomic", fail)
    with pytest.raises(OSError):
        change(admin, "pm")
    for client in (admin, local(create_app(tmp_path))):
        assert client.get("/api/photos/session").json()["sessionId"] == am


def test_wifi_escape():
    assert photo_pages.wifi_qr_text('a;b,c', 'p:q"\\') == r'WIFI:T:WPA;S:a\;b\,c;P:p\:q\"\\;;'


def test_public_host(monkeypatch):
    monkeypatch.setenv("EVENT_PUBLIC_HOST", "192.168.50.100:8081")
    assert photo_pages.public_host("127.0.0.1", 8081) == "192.168.50.100:8081"
    assert photo_pages.public_host("10.0.0.5", 8081) == "10.0.0.5:8081"


def station(client, number=7, key="a"*64, show=True):
    return client.post("/api/photos/station", data={"studentId": number, "show": show},
                       headers={"X-Photo-Station": key})


def test_screen_qr_is_bound_to_approved_pc(admin, tmp_path, monkeypatch):
    import base64
    import segno

    monkeypatch.setenv("EVENT_WIFI_SSID", "event")
    monkeypatch.setenv("EVENT_WIFI_PASSWORD", "pw")
    monkeypatch.setenv("EVENT_PUBLIC_HOST", "192.168.50.100:8081")
    pc = TestClient(admin.app, base_url="http://10.0.0.2:8081")
    assert station(pc, key="").status_code == 400
    assert station(pc, number=0).status_code == 400
    assert station(pc).json() == {"status": "pending"}
    assert station(pc, 8).json() == {"status": "conflict"}
    assert station(pc, 8, "b"*64).json() == {"status": "pending"}
    assert "승인 대기 2대" in admin.get("/photos/cards").text
    change(admin, "approve")
    assert station(pc).json() == {"status": "idle"}
    am = start(admin)
    post(pc, am)
    post(pc, am, 8)
    assert station(pc, show=False).json() == {"status": "approved"}
    assert station(pc, key="b"*64).json() == {"status": "conflict"}
    assert station(pc, 8).json() == {"status": "conflict"}
    assert station(pc, key="c"*64).json() == {"status": "conflict"}
    response = station(pc)
    data = response.json()
    assert response.headers["cache-control"] == "no-store"
    assert (data["group"], data["number"], data["count"]) == ("오전", 7, 1)
    assert "pw" not in data.keys() and am not in response.text
    def expected(text):
        png = io.BytesIO()
        segno.make_qr(text, error="m").save(png, kind="png", scale=6, border=4)
        return png.getvalue()
    url = "http://192.168.50.100:8081/photos/view#" + header(tmp_path)["X-Photo-Code"]
    assert base64.b64decode(data["photo"]) == expected(url)
    assert base64.b64decode(data["wifi"]) == expected(photo_pages.wifi_qr_text("event", "pw"))
    assert station(pc, 8, "b"*64).json()["photo"] != data["photo"]
    assert station(TestClient(create_app(tmp_path))).json() == data
    assert "a"*64 not in (tmp_path/"photo_sessions.json").read_text("utf8")
    change(admin, "pause")
    assert station(pc).json() == {"status": "idle"}
    start(admin, "pm")
    monkeypatch.delenv("EVENT_WIFI_PASSWORD")
    afternoon = station(pc).json()
    assert afternoon["group"] == "오후" and afternoon["count"] == 0
    assert afternoon["photo"] != data["photo"] and not afternoon["wifi"]
    change(admin, "remove-7")
    assert station(pc).json() == {"status": "pending"}
    change(admin, "close")
    assert station(pc).json() == {"status": "closed"}
    change(admin, "issue")
    assert station(pc).json() == {"status": "pending"}


def test_station_approval_requires_review_of_current_requests(admin):
    page = admin.get("/photos/cards")
    token = re.search('name="confirmation" value="([^"]+)"', page.text)[1]
    pc = TestClient(admin.app)
    station(pc)
    fields = {"action": "approve", "confirmation": token}
    assert pc.post("/photos/cards", data=fields).status_code == 403
    assert admin.post("/photos/cards", data=fields).status_code == 409
    assert station(pc).json() == {"status": "pending"}
