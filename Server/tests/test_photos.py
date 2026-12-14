"""손 카메라 사진 업로드 API를 검증합니다."""
import pytest
from fastapi.testclient import TestClient
from main import create_app

JPEG = b"\xff\xd8\xff\xe0" + b"0" * 100


@pytest.fixture
def client(tmp_path):
    return TestClient(create_app(tmp_path))


def post(client, data=JPEG, device="quest-1a2b3c4d", character_id="7"):
    return client.post("/api/photos", data={"device": device, "characterId": character_id},
                       files={"file": ("photo.jpg", data, "image/jpeg")})


def test_save_and_list(client, tmp_path):
    first = post(client)
    second = post(client)
    assert first.status_code == 200 and second.status_code == 200
    names = {first.json()["file"], second.json()["file"]}
    assert len(names) == 2 and all(n.startswith("07번_") and n.endswith(".jpg") for n in names)
    assert (tmp_path / "photos" / first.json()["file"]).read_bytes() == JPEG
    assert set(client.get("/api/photos").json()["photos"]) == names


def test_no_character(client):
    assert post(client, character_id="-1").json()["file"].startswith("번호없음_")


@pytest.mark.parametrize("device", ["../x", "Quest-1", "quest-1\n"])
def test_bad_device(client, device):
    assert post(client, device=device).status_code == 400


def test_not_jpeg(client):
    assert post(client, data=b"\x89PNG\r\n\x1a\n").status_code == 400


def test_too_big(client):
    assert post(client, data=JPEG + b"0" * (4 * 1024 * 1024)).status_code == 413


# ───────────── 휴대폰으로 받기 (지시서 021) ─────────────

import io
import zipfile

import photo_pages


def test_list_for_number(client):
    seven = post(client, character_id="7").json()["file"]
    post(client, character_id="17")
    post(client, character_id="-1")
    page = client.get("/photos/7")
    assert page.status_code == 200 and seven in page.text and "17번_" not in page.text


def test_empty_page(client):
    assert "아직 사진이 없어요" in client.get("/photos/3").text


def test_file_served(client):
    name = post(client).json()["file"]
    response = client.get(f"/photos/file/{name}")
    assert response.status_code == 200 and response.content == JPEG


@pytest.mark.parametrize("name", ["..%2Fpoints.json", "07번_x.jpg", "points.json", "..\\x.jpg"])
def test_file_rejects_other_names(client, tmp_path, name):
    (tmp_path / "points.json").write_text("{}")
    assert client.get(f"/photos/file/{name}").status_code == 404


def test_zip(client):
    names = {post(client).json()["file"], post(client).json()["file"]}
    post(client, character_id="8")
    response = client.get("/photos/7.zip")
    assert response.status_code == 200
    with zipfile.ZipFile(io.BytesIO(response.content)) as archive:
        assert set(archive.namelist()) == names
        assert all(archive.read(n) == JPEG for n in names)


def test_cards_have_two_qr_each(client, monkeypatch):
    monkeypatch.setenv("EVENT_WIFI_SSID", "event")
    monkeypatch.setenv("EVENT_WIFI_PASSWORD", "pw")
    monkeypatch.setenv("EVENT_PUBLIC_HOST", "192.168.50.100:8081")
    page = client.get("/photos/cards?from=1&to=5")
    assert page.status_code == 200
    assert page.text.count("<svg") == 2 * 5
    assert page.text.count('class="card"') == 5


def test_cards_without_wifi(client, monkeypatch):
    monkeypatch.delenv("EVENT_WIFI_SSID", raising=False)
    page = client.get("/photos/cards?from=1&to=2")
    assert page.text.count("<svg") == 2 and "설정 안 됨" in page.text


def test_wifi_escape():
    assert photo_pages.wifi_qr_text('a;b,c', 'p:q"\\') == 'WIFI:T:WPA;S:a\;b\\,c;P:p\\:q\\"\\\;;'


def test_public_host(monkeypatch):
    monkeypatch.setenv("EVENT_PUBLIC_HOST", "192.168.50.100:8081")
    assert photo_pages.public_host("127.0.0.1", 8081) == "192.168.50.100:8081"
    assert photo_pages.public_host("10.0.0.5", 8081) == "10.0.0.5:8081"
