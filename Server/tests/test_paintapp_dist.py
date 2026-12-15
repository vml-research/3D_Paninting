"""색칠 앱 배포 zip: 번호·서버 주소가 config.json에 들어가고, PC별 파일은 빠지고, 빌드가 바뀌면 다시 만든다."""
import json
import zipfile

import pytest
from fastapi.testclient import TestClient
from main import create_app


@pytest.fixture
def build(tmp_path):
    folder = tmp_path / "PaintApp"
    (folder / "PaintApp_Data").mkdir(parents=True)
    (folder / "PaintApp.exe").write_bytes(b"exe")
    (folder / "PaintApp_Data" / "level0").write_bytes(b"data")
    (folder / "config.json").write_text('{"serverUrl": "http://old", "studentId": "01", "backupFolder": "B"}', encoding="utf-8")
    (folder / "Backups").mkdir()
    (folder / "Backups" / "x.png").write_bytes(b"png")
    return folder


def client_for(tmp_path, build):
    return TestClient(create_app(tmp_path / "data", paintapp_dir=build), base_url="http://192.168.0.10:8081")


def read_zip(content: bytes, tmp_path):
    path = tmp_path / "got.zip"
    path.write_bytes(content)
    with zipfile.ZipFile(path) as z:
        return z.namelist(), json.loads(z.read("PaintApp/config.json"))


def test_zip_has_config(tmp_path, build):
    client = client_for(tmp_path, build)
    assert client.get("/api/paintapp").json()["available"] is True
    response = client.get("/download/PaintApp_7.zip")
    assert response.status_code == 200
    assert 'filename="PaintApp_07.zip"' in response.headers["content-disposition"]
    names, config = read_zip(response.content, tmp_path)
    assert config["serverUrl"] == "http://192.168.0.10:8081"
    assert config["studentId"] == "07"
    assert config["backupFolder"] == "B"  # 빌드 폴더 설정의 나머지 값은 유지
    assert "PaintApp/PaintApp.exe" in names and "PaintApp/PaintApp_Data/level0" in names
    assert not any("Backups" in n for n in names)
    assert names.count("PaintApp/config.json") == 1


def test_rebuild_after_change(tmp_path, build):
    client = client_for(tmp_path, build)
    client.get("/download/PaintApp_1.zip")
    (build / "PaintApp_Data" / "level0").write_bytes(b"new data!")
    names, _ = read_zip(client.get("/download/PaintApp_1.zip").content, tmp_path)
    with zipfile.ZipFile(tmp_path / "got.zip") as z:
        assert z.read("PaintApp/PaintApp_Data/level0") == b"new data!"


def test_auto_update_files(tmp_path, build):
    client = client_for(tmp_path, build)
    version = client.get("/api/paintapp").json()["version"]
    read_zip(client.get("/download/PaintApp_3.zip").content, tmp_path)
    with zipfile.ZipFile(tmp_path / "got.zip") as z:
        assert z.read("PaintApp/version.txt").decode() == version
        bat = z.read("PaintApp/색칠앱_시작.bat").decode()
        ps1 = z.read("PaintApp/update.ps1")
    assert bat.isascii() and "update.ps1" in bat and "PaintApp.exe" in bat
    assert ps1.startswith("\ufeff".encode()) and b"/download/PaintApp_base.zip" in ps1  # PowerShell 5.1은 BOM이 있어야 UTF-8로 읽음

    base = client.get("/download/PaintApp_base.zip")
    assert base.status_code == 200
    path = tmp_path / "base.zip"
    path.write_bytes(base.content)
    with zipfile.ZipFile(path) as z:
        names = z.namelist()
        assert z.read("PaintApp/version.txt").decode() == version
    assert "PaintApp/PaintApp.exe" in names
    assert not any(n.endswith(("config.json", ".bat", ".ps1")) or "Backups" in n for n in names)  # 학생 PC 설정·백업을 덮지 않는다

    (build / "PaintApp_Data" / "level0").write_bytes(b"new data!")
    assert client.get("/api/paintapp").json()["version"] != version


def test_base_zip_no_build(tmp_path):
    assert client_for(tmp_path, tmp_path / "missing").get("/download/PaintApp_base.zip").status_code == 404


@pytest.mark.parametrize("pc", [0, 100, -1])
def test_bad_id(tmp_path, build, pc):
    assert client_for(tmp_path, build).get(f"/download/PaintApp_{pc}.zip").status_code == 400


def test_no_build(tmp_path):
    client = client_for(tmp_path, tmp_path / "missing")
    assert client.get("/api/paintapp").json()["available"] is False
    assert client.get("/download/PaintApp_1.zip").status_code == 404
    assert client.get("/download").status_code == 200


def test_server_bundle_download(tmp_path):
    client = TestClient(create_app(tmp_path / "data"))
    assert client.get("/download/PaintWorldServer.zip").status_code == 404
    share = tmp_path / "data" / "share"
    share.mkdir(parents=True)
    (share / "PaintWorldServer.zip").write_bytes(b"PK")
    response = client.get("/download/PaintWorldServer.zip")
    assert response.status_code == 200 and response.content == b"PK"


# ───────────── 게임 클라이언트 (지시서 022) ─────────────

@pytest.fixture
def game_build(tmp_path):
    folder = tmp_path / "WindowsClient"
    (folder / "JobExperienceClient_Data" / "StreamingAssets").mkdir(parents=True)
    (folder / "JobExperienceClient.exe").write_bytes(b"exe")
    (folder / "JobExperienceClient_Data" / "StreamingAssets" / "config.json").write_text("{}", encoding="utf-8")
    (folder / "PaintWorld_BurstDebugInformation_DoNotShip").mkdir()
    (folder / "PaintWorld_BurstDebugInformation_DoNotShip" / "x.pdb").write_bytes(b"pdb")
    (folder / "클라이언트_이PC서버.bat").write_text("old", encoding="utf-8")
    (folder / "client.log").write_text("log", encoding="utf-8")
    return folder


def test_game_zip_has_launcher(tmp_path, game_build):
    client = TestClient(create_app(tmp_path / "data", gameclient_dir=game_build), base_url="http://10.50.119.78:8081")
    assert client.get("/api/gameclient").json()["available"] is True
    response = client.get("/download/GameClient_7.zip")
    assert response.status_code == 200
    assert 'filename="GameClient_07.zip"' in response.headers["content-disposition"]
    path = tmp_path / "game.zip"
    path.write_bytes(response.content)
    with zipfile.ZipFile(path) as z:
        names = z.namelist()
        bat = z.read("PaintWorldGame/게임_시작.bat").decode()
    assert "PaintWorldGame/JobExperienceClient.exe" in names
    assert not any(n.endswith((".log", "_이PC서버.bat")) or "DoNotShip" in n for n in names)
    assert "-serverIp 10.50.119.78 -httpPort 8081 -characterId 7" in bat
    assert bat.startswith("@echo off\r\n") and bat.isascii()  # cmd 코드 페이지와 무관하게 ASCII만


def test_game_zip_missing_build(tmp_path):
    client = TestClient(create_app(tmp_path / "data", gameclient_dir=tmp_path / "none"))
    assert client.get("/api/gameclient").json()["available"] is False
    assert client.get("/download/GameClient_1.zip").status_code == 404
