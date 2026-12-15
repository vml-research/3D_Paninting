"""학생 다운로드 페이지의 파일 경계 및 번호별 파일명."""
from fastapi.testclient import TestClient

from launcher_helpers import Env
from main import create_app


def test_download_assets_are_local_and_limited(tmp_path):
    client = TestClient(create_app(tmp_path / "data"))
    page = client.get("/download")
    assert page.status_code == 200
    assert "PaintWorld" in page.text and "런처 받기" in page.text
    for name, mime in [("download.js", "text/javascript"), ("download.css", "text/css"),
                       ("paint.jpg", "image/jpeg"), ("game.jpg", "image/jpeg")]:
        url = f"/download/assets/{name}"
        assert url in page.text
        asset = client.get(url)
        assert asset.status_code == 200 and asset.headers["content-type"].startswith(mime)
        assert asset.content
    for name in ("launcher-management.js", "launcher-management.html", "scan.html", "main.py", "state.json"):
        assert client.get(f"/download/assets/{name}").status_code == 404


def test_numbered_files_before_and_after_approval(tmp_path):
    env = Env(tmp_path)
    assert env.client.get("/api/launcher").status_code == 404
    assert env.client.get("/download/PaintWorldLauncher_7.exe").status_code == 404
    assert env.client.get("/download/PaintApp_7.zip").status_code == 200
    assert env.client.get("/download/GameClient_7.zip").status_code == 200
    env.approve(env.prepare()["releaseId"])
    for prefix, ext in [("PaintWorldLauncher", "exe"), ("Launcher", "zip"), ("PaintApp", "zip"), ("GameClient", "zip")]:
        for n in (1, 7, 20, 99):
            file = env.client.get(f"/download/{prefix}_{n}.{ext}")
            assert file.status_code == 200
            assert f'filename="{prefix}_{n:02d}.{ext}"' in file.headers["content-disposition"]
        for n in (0, 100):
            assert env.client.get(f"/download/{prefix}_{n}.{ext}").status_code == 400
