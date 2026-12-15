"""런처 배포·관리 테스트 공용: 가짜 빌드, 테스트 배포 키, 서명한 기기 요청."""
import base64
import json
import os
import secrets
from functools import lru_cache
from pathlib import Path

from cryptography.hazmat.primitives.asymmetric import rsa
from fastapi.testclient import TestClient

import launcher_management as lm
import launcher_release as lr
from main import create_app


@lru_cache(maxsize=None)
def rsa_key(n: int = 0):
    """테스트용 RSA 3072 (생성이 느려 번호별로 한 번만 만든다)."""
    return rsa.generate_private_key(public_exponent=65537, key_size=3072)


def make_builds(root: Path, protocol: int = 1, fingerprint: str = "") -> dict:
    paint = root / "PaintApp"
    (paint / "PaintApp_Data").mkdir(parents=True)
    (paint / "PaintApp.exe").write_bytes(b"paint-exe")
    (paint / "UnityPlayer.dll").write_bytes(b"dll")
    (paint / "PaintApp_Data" / "level0").write_bytes(b"paint data")
    (paint / "config.json").write_text('{"serverUrl": "http://old", "studentId": "01", "healthCheckSeconds": 10}', encoding="utf-8")
    game = root / "WindowsClient"
    (game / "JobExperienceClient_Data").mkdir(parents=True)
    (game / "JobExperienceClient.exe").write_bytes(b"game-exe")
    (game / "UnityPlayer.dll").write_bytes(b"dll")
    (game / "JobExperienceClient_Data" / "level0").write_bytes(b"game data")
    launcher = root / "Launcher"
    launcher.mkdir()
    write_launcher(launcher, b"launcher-v1", protocol, fingerprint)
    return {"paintapp_dir": paint, "gameclient_dir": game, "launcher_dir": launcher}


def write_launcher(folder: Path, content: bytes, protocol: int, fingerprint: str) -> None:
    (folder / lr.LAUNCHER_EXE).write_bytes(content)
    (folder / "release-key.fingerprint").write_text(fingerprint, encoding="utf-8")
    (folder / "launcher-build.json").write_text(json.dumps({"managementProtocol": protocol}), encoding="utf-8")


def make_key(root: Path, key_no: int = 99) -> Path:
    """keygen과 같은 파일 배치 (생성이 느려 캐시한 키를 쓴다)."""
    path = root / "keys" / "release.pem"
    key = rsa_key(key_no)
    lr.write_private_key(path, key)
    lr.write_json_atomic(path.with_name(path.stem + ".public.json"), lr.public_jwk(key.public_key()))
    return path


class Env:
    """임시 서버 하나: 데이터 폴더·배포 키·가짜 빌드·모의 시계."""

    def __init__(self, tmp_path: Path, protocol: int = 1):
        self.tmp = tmp_path
        self.key = make_key(tmp_path)
        self.fingerprint = lr.load_public(self.key)["fingerprint"]
        self.dirs = make_builds(tmp_path / "builds", protocol, self.fingerprint)
        self.data = tmp_path / "data"
        self.now = [1000.0]
        self.backup = tmp_path / "backups"
        self.restart()

    def restart(self):
        self.app = create_app(self.data, launcher_key=self.key, launcher_clock=lambda: self.now[0],
                              launcher_backup=self.backup, **self.dirs)
        self.client = TestClient(self.app, base_url="http://192.168.0.10:8081")
        self.local = TestClient(self.app, base_url="http://127.0.0.1:8081", client=("127.0.0.1", 50000))

    def prepare(self, **kw):
        return lr.prepare(self.data, key_path=self.key, log=lambda _m: None, **{**self.dirs, **kw})

    def approve(self, release_id, **kw):
        kw.setdefault("admin_code", "1234")
        return lr.approve(self.data, release_id, key_path=self.key, backup_root=self.backup, log=lambda _m: None, **kw)

    def act(self, **body):
        csrf = self.local.get("/api/launcher/manage/status").json()["csrf"]
        return self.local.post("/api/launcher/manage/action", json=body, headers={"X-CSRF-Token": csrf})

    def manifest(self):
        doc = self.client.get("/api/launcher").json()
        raw = base64.b64decode(doc["payload"])
        assert lr.verify(lr.key_from_jwk(lr.load_public(self.key)), lr.MANIFEST_PREFIX, raw, base64.b64decode(doc["signature"]))
        return json.loads(raw)


def envelope(key, prefix: bytes, data: dict) -> dict:
    raw = json.dumps(data, separators=(",", ":")).encode()
    return {"payload": base64.b64encode(raw).decode(), "signature": base64.b64encode(lr.sign(key, prefix, raw)).decode()}


def open_response(doc: dict, manifest: dict) -> dict:
    """런처처럼 승인 목록의 managementKey로 응답 서명을 확인하고 내용을 돌려준다."""
    raw = base64.b64decode(doc["payload"])
    key = lr.key_from_jwk(manifest["managementKey"])
    assert lr.verify(key, lm.RESPONSE_PREFIX, raw, base64.b64decode(doc["signature"]))
    return json.loads(raw)


class Device:
    def __init__(self, env: Env, pc_id: int, key_no: int = 0, device_id: str | None = None):
        self.env = env
        self.pc_id = pc_id
        self.key = rsa_key(key_no)
        self.device_id = device_id or secrets.token_hex(16)
        self.session = secrets.token_hex(16)
        self.seq = 0
        self.launcher_sha = "0" * 64
        self.apps = {}
        self.running = []
        self.job = None
        self.requests = []

    def register(self):
        jwk = lr.public_jwk(self.key.public_key())
        body = {"deviceId": self.device_id, "pcId": self.pc_id, "nonce": secrets.token_hex(8),
                "publicKey": {"n": jwk["n"], "e": jwk["e"]}, "protocol": 1}
        response = self.env.client.post("/api/launcher/register", json=envelope(self.key, lm.REGISTER_PREFIX, body))
        assert response.status_code == 200, response.text
        result = open_response(response.json(), self.env.manifest())
        assert result["nonce"] == body["nonce"]
        return result

    def report(self, expect=200, **extra):
        self.seq += 1
        body = {"deviceId": self.device_id, "sessionId": self.session, "seq": self.seq, "nonce": secrets.token_hex(8),
                "pcId": self.pc_id, "revision": None, "launcher": {"sha256": self.launcher_sha}, "apps": self.apps,
                "running": self.running, "freeBytes": 10**10, "job": self.job, "requests": self.requests, **extra}
        response = self.env.client.post("/api/launcher/report", json=envelope(self.key, lm.REPORT_PREFIX, body))
        assert response.status_code == expect, response.text
        return open_response(response.json(), self.env.manifest()) if expect == 200 else response

    def install_all(self, manifest):
        self.launcher_sha = manifest["launcher"]["sha256"]
        self.apps = {a["id"]: {"sha256": a["sha256"], "version": a["version"], "run": "verified"}
                     for a in manifest["apps"] if a.get("available")}


def management_env(tmp_path) -> tuple[Env, dict]:
    env = Env(tmp_path)
    assert env.act(action="enable_management").status_code == 200
    rid = env.prepare(notes="관리")["releaseId"]
    assert env.act(action="approve", releaseId=rid, adminCode="1234").status_code == 200
    manifest = env.manifest()
    assert manifest["managementRequired"] is True
    return env, manifest


os.environ.pop("LAUNCHER_ADMIN_CODE", None)
