"""학생 PC 런처 배포 후보 준비·승인 (지시서 042, 관리 모드는 043).

서버 PC에서 실행합니다. 배포 개인키는 승인하는 순간에만 파일에서 읽습니다.

    uv run launcher_release.py keygen                       배포 키 만들기 (한 번만, 덮어쓰지 않음)
    uv run launcher_release.py prepare [--notes 내용] [--exclude game] [--apps-from <releaseId>]
    uv run launcher_release.py list                         후보·승인 이력
    uv run launcher_release.py approve <releaseId> [--yes]  승인 (LAUNCHER_ADMIN_CODE 필요, 처음 한 번)
    uv run launcher_release.py verify                       승인 이력 서명·파일 해시 확인
    uv run launcher_release.py backup [--to 폴더]           비공개 백업 (승인 때마다 자동으로도 함)
    uv run launcher_release.py restore <백업 폴더>          서버 PC 이전: 같은 배포 키로 검증 후 복원

데이터: data/launcher/ (releases/{releaseId}/ 후보 묶음, approved/{revision}.json 서명 목록, state.json 현재 포인터)
"""

from __future__ import annotations

import argparse
import base64
import contextlib
import hashlib
import json
import os
import re
import secrets
import shutil
import subprocess
import sys
import time
import zipfile
from datetime import datetime, timezone
from pathlib import Path

from cryptography.exceptions import InvalidSignature
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import padding, rsa

from paintapp_dist import GameClientDist, PaintAppDist

SCHEMA = 1
MANAGEMENT_PROTOCOL = 1  # 043 관리 통신을 지원하는 런처의 프로토콜 번호 (launcher-build.json)
MANIFEST_PREFIX = b"launcher-manifest-v1\n"
LAUNCHER_EXE = "PaintWorldLauncher.exe"
KEY_BITS = 3072
ROOT = Path(__file__).resolve().parents[1]  # 3D_Paninting
DEFAULT_LAUNCHER_DIR = ROOT / "Builds" / "Launcher"
DEFAULT_PAINTAPP_DIR = ROOT / "Builds" / "PaintApp"
DEFAULT_GAMECLIENT_DIR = ROOT.parent / "PaintWorld" / "Builds" / "WindowsClient"
DEFAULT_TRUST_FILE = ROOT / "Launcher" / "trust" / "release-public.json"
DEFAULT_DATA_DIR = Path(__file__).parent / "data"
KEY_DIR = Path(os.environ.get("USERPROFILE") or Path.home()) / ".paintworld"
RELEASE_ID_RE = re.compile(r"^[0-9A-Za-z-]{1,40}$")
FILE_RE = re.compile(r"^[A-Za-z0-9_.-]{1,64}$")
GAME_ARGS = ("-client -serverIp {serverHost} -httpPort {httpPort} -characterId {pcId} "
             "-screen-fullscreen 0 -screen-width 1600 -screen-height 900")
APPS = (
    {"id": "paint", "name": "캐릭터 꾸미기", "dist": PaintAppDist, "file": "PaintApp_base.zip", "args": ""},
    {"id": "game", "name": "월드 탐험하기", "dist": GameClientDist, "file": "GameClient_base.zip", "args": GAME_ARGS},
)


class ReleaseError(Exception):
    """운영자에게 그대로 보여 줄 배포 오류."""


# ───────────────────────── 서명 ─────────────────────────

def b64(data: bytes) -> str:
    return base64.b64encode(data).decode("ascii")


def _int_bytes(value: int) -> bytes:
    return value.to_bytes((value.bit_length() + 7) // 8, "big")


def public_jwk(public_key) -> dict:
    """런처(net48)가 RSAParameters로 읽는 공개키 형식. fingerprint = DER(SubjectPublicKeyInfo) SHA-256 앞 16자."""
    numbers = public_key.public_numbers()
    der = public_key.public_bytes(serialization.Encoding.DER, serialization.PublicFormat.SubjectPublicKeyInfo)
    return {"kty": "RSA", "n": b64(_int_bytes(numbers.n)), "e": b64(_int_bytes(numbers.e)),
            "fingerprint": hashlib.sha256(der).hexdigest()[:16]}


def key_from_jwk(jwk: dict, min_bits: int = 2048):
    """검증한 RSA 공개키. 형식이 틀리면 ValueError."""
    if not isinstance(jwk, dict) or jwk.get("kty", "RSA") != "RSA":
        raise ValueError("RSA 공개키가 아닙니다.")
    try:
        n = int.from_bytes(base64.b64decode(jwk["n"], validate=True), "big")
        e = int.from_bytes(base64.b64decode(jwk["e"], validate=True), "big")
    except (KeyError, TypeError, ValueError) as err:
        raise ValueError("공개키 n·e를 읽지 못했습니다.") from err
    if n.bit_length() < min_bits or n.bit_length() > 8192 or e < 3 or e > 2**32:
        raise ValueError("공개키 크기가 맞지 않습니다.")
    return rsa.RSAPublicNumbers(e, n).public_key()


def fingerprint_of(jwk: dict) -> str:
    return public_jwk(key_from_jwk(jwk))["fingerprint"]


def short_code(hex_text: str) -> str:
    """사람이 대조하는 8자리 (ABCD-1234)."""
    head = hex_text[:8].upper()
    return f"{head[:4]}-{head[4:]}"


def sign(private_key, prefix: bytes, data: bytes) -> bytes:
    return private_key.sign(prefix + data, padding.PKCS1v15(), hashes.SHA256())


def verify(public_key, prefix: bytes, data: bytes, signature: bytes) -> bool:
    try:
        public_key.verify(signature, prefix + data, padding.PKCS1v15(), hashes.SHA256())
        return True
    except InvalidSignature:
        return False


def load_private_key(path: Path):
    try:
        return serialization.load_pem_private_key(path.read_bytes(), password=None)
    except FileNotFoundError as e:
        raise ReleaseError(f"키 파일이 없습니다: {path}") from e


def write_private_key(path: Path, key) -> None:
    """새 파일로만 씁니다(덮어쓰지 않음). Windows에서는 현재 사용자만 읽도록 상속 권한을 끊습니다."""
    path.parent.mkdir(parents=True, exist_ok=True)
    pem = key.private_bytes(serialization.Encoding.PEM, serialization.PrivateFormat.PKCS8, serialization.NoEncryption())
    fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
    with os.fdopen(fd, "wb") as f:
        f.write(pem)
    if os.name == "nt" and os.environ.get("USERNAME"):
        subprocess.run(["icacls", str(path), "/inheritance:r", "/grant:r", f"{os.environ['USERNAME']}:F"],
                       capture_output=True, check=False)


def key_paths(key_path: Path | str | None = None) -> tuple[Path, Path]:
    """(배포 개인키, 같은 폴더의 공개키 사본). 공개키 사본은 prepare가 개인키를 열지 않고 지문을 확인하는 데 씁니다."""
    private = Path(key_path or os.environ.get("LAUNCHER_RELEASE_KEY") or KEY_DIR / "launcher-release-key.pem")
    return private, private.with_name(private.stem + ".public.json")


def load_public(key_path=None) -> dict:
    _, public_path = key_paths(key_path)
    try:
        return json.loads(public_path.read_text(encoding="utf-8"))
    except FileNotFoundError as e:
        raise ReleaseError(f"배포 키가 없습니다 ({public_path}). 먼저 launcher_release.py keygen을 실행하세요.") from e


# ───────────────────────── 파일 ─────────────────────────

def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest()


def write_json_atomic(path: Path, data) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_name(path.name + f".{secrets.token_hex(4)}.tmp")
    with tmp.open("w", encoding="utf-8") as f:
        json.dump(data, f, ensure_ascii=False, indent=2)
        f.flush()
        os.fsync(f.fileno())
    os.replace(tmp, path)


@contextlib.contextmanager
def file_lock(path: Path, timeout: float = 30.0):
    """CLI와 서버(웹 승인)가 같은 승인 기록을 동시에 바꾸지 않게 합니다."""
    path.parent.mkdir(parents=True, exist_ok=True)
    deadline = time.monotonic() + timeout
    while True:
        try:
            fd = os.open(path, os.O_CREAT | os.O_EXCL | os.O_WRONLY)
            os.write(fd, str(os.getpid()).encode())
            os.close(fd)
            break
        except FileExistsError:
            with contextlib.suppress(FileNotFoundError):
                if time.time() - path.stat().st_mtime > 600:  # 강제 종료로 남은 잠금
                    path.unlink()
                    continue
            if time.monotonic() > deadline:
                raise ReleaseError("다른 승인 작업이 진행 중입니다. 잠시 뒤 다시 하세요.") from None
            time.sleep(0.2)
    try:
        yield
    finally:
        with contextlib.suppress(FileNotFoundError):
            path.unlink()


def launcher_root(data_dir: Path) -> Path:
    return Path(data_dir) / "launcher"


# ───────────────────────── 승인 기록 ─────────────────────────

def load_state(root: Path) -> dict:
    """현재 포인터와 발급한 최대 번호. 기록이 어긋나면 승인하지 않도록 ReleaseError."""
    revisions = sorted(int(p.stem) for p in (root / "approved").glob("*.json") if p.stem.isdigit())
    path = root / "state.json"
    if not path.exists():
        if revisions:
            raise ReleaseError("승인 기록(state.json)이 없는데 승인 파일이 있습니다. 백업에서 복원하세요.")
        return {"current": None, "previous": None, "maxRevision": 0, "adminCodeHash": None}
    state = json.loads(path.read_text(encoding="utf-8"))
    if revisions and revisions[-1] > state.get("maxRevision", 0):
        raise ReleaseError("승인 파일 번호가 기록된 최대 번호보다 큽니다. 승인을 멈추고 백업과 대조하세요.")
    for key in ("current", "previous"):
        if state.get(key) and state[key] not in revisions:
            raise ReleaseError(f"{key} 승인 파일(r{state[key]})이 없습니다. 백업에서 복원하세요.")
    return state


def approved_record(root: Path, revision: int) -> dict:
    return json.loads((root / "approved" / f"{revision:06d}.json").read_text(encoding="utf-8"))


def decode_payload(record: dict) -> dict:
    return json.loads(base64.b64decode(record["payload"]))


def release_dir(root: Path, release_id: str) -> Path:
    if not RELEASE_ID_RE.fullmatch(release_id or ""):
        raise ReleaseError(f"잘못된 후보 ID입니다: {release_id!r}")
    return root / "releases" / release_id


def load_release(root: Path, release_id: str) -> dict:
    path = release_dir(root, release_id) / "release.json"
    try:
        return json.loads(path.read_text(encoding="utf-8"))
    except FileNotFoundError as e:
        raise ReleaseError(f"후보가 없습니다: {release_id}") from e


def release_files(release: dict) -> list[dict]:
    """후보 묶음의 배포 파일 목록 (런처 + 사용하는 앱)."""
    return [release["launcher"]] + [a for a in release["apps"] if a.get("available")]


def verify_release_files(root: Path, release: dict) -> None:
    folder = release_dir(root, release["releaseId"])
    for entry in release_files(release):
        path = folder / entry["file"]
        if not path.is_file() or path.stat().st_size != entry["bytes"] or sha256_file(path) != entry["sha256"]:
            raise ReleaseError(f"후보 파일이 바뀌었거나 없습니다: {release['releaseId']}/{entry['file']}")


def list_releases(root: Path) -> list[dict]:
    result = []
    for path in sorted((root / "releases").glob("*/release.json")):
        with contextlib.suppress(OSError, ValueError):
            result.append(json.loads(path.read_text(encoding="utf-8")))
    return sorted(result, key=lambda r: r.get("createdAt", ""), reverse=True)


def history(root: Path) -> list[dict]:
    rows = []
    for path in sorted((root / "approved").glob("*.json"), reverse=True):
        record = json.loads(path.read_text(encoding="utf-8"))
        rows.append({k: record.get(k) for k in ("revision", "releaseId", "approvedAt", "launcherSha256", "installCode",
                                                 "notes", "managementRequired")})
    return rows


# ───────────────────────── 준비 ─────────────────────────

def check_app_zip(path: Path, folder: str, exe: str, version: str) -> int:
    """공용 ZIP이 런처가 풀 수 있는 모양인지 확인하고 압축을 푼 크기를 돌려줍니다."""
    with zipfile.ZipFile(path) as z:
        infos = z.infolist()
        names = [i.filename for i in infos]
        if len(set(n.lower() for n in names)) != len(names):
            raise ReleaseError(f"{path.name}에 같은 이름 파일이 있습니다.")
        for name in names:
            parts = name.split("/")
            if not name.startswith(folder + "/") or "\\" in name or ".." in parts or ":" in name:
                raise ReleaseError(f"{path.name}에 허용하지 않는 경로가 있습니다: {name}")
        needed = {f"{folder}/{exe}", f"{folder}/UnityPlayer.dll", f"{folder}/version.txt"}
        missing = needed - set(names)
        if missing or not any(n.startswith(f"{folder}/{Path(exe).stem}_Data/") for n in names):
            raise ReleaseError(f"{path.name}에 실행 파일이 빠졌습니다: {sorted(missing) or exe[:-4] + '_Data/'}")
        if z.read(f"{folder}/version.txt").decode().strip() != version:
            raise ReleaseError(f"{path.name}의 version.txt가 빌드 버전과 다릅니다.")
        return sum(i.file_size for i in infos)


def paint_config(dist: PaintAppDist) -> dict:
    """색칠 앱 config.json 틀. 값은 모두 문자열 (숫자·불리언 설정은 앱 기본값을 쓴다)."""
    config = {k: v for k, v in dist._base_config().items() if isinstance(v, str)}
    config.update(serverUrl="{serverUrl}", studentId="{pcId2}", backupFolder="{dataDir}\\Backups")
    return config


def _build_app(spec: dict, build_dir: Path, tmp: Path, log) -> dict:
    dist = spec["dist"](Path(build_dir), tmp / f".cache-{spec['id']}")
    before = dist.info()
    if not before.get("available"):
        raise ReleaseError(f"{spec['name']} 빌드가 없습니다: {build_dir}")
    log(f"{spec['name']} 묶는 중 ({before['sizeMB']} MB)…")
    zip_path = dist.base_zip()
    after = dist.info()
    if after.get("version") != before["version"] or zip_path.parent.name != before["version"]:
        raise ReleaseError(f"{spec['name']} 빌드가 준비 중에 바뀌었습니다. 빌드가 끝난 뒤 다시 하세요.")
    installed = check_app_zip(zip_path, dist.folder_name, dist.exe_name, before["version"])
    dest = tmp / spec["file"]
    shutil.move(str(zip_path), dest)
    entry = {"id": spec["id"], "name": spec["name"], "available": True, "version": before["version"],
             "file": spec["file"], "sha256": sha256_file(dest), "bytes": dest.stat().st_size,
             "installedBytes": installed, "folder": dist.folder_name, "exe": dist.exe_name, "args": spec["args"]}
    if spec["id"] == "paint":
        entry["config"] = paint_config(dist)
    return entry


def prepare(data_dir: Path, *, paintapp_dir=DEFAULT_PAINTAPP_DIR, gameclient_dir=DEFAULT_GAMECLIENT_DIR,
            launcher_dir=DEFAULT_LAUNCHER_DIR, notes: str = "", exclude=(), apps_from: str | None = None,
            key_path=None, log=print) -> dict:
    """빌드 폴더를 읽어 후보 묶음을 만듭니다. 학생에게는 승인 전까지 보이지 않습니다."""
    root = launcher_root(data_dir)
    public = load_public(key_path)
    launcher_dir = Path(launcher_dir)
    exe = launcher_dir / LAUNCHER_EXE
    if not exe.is_file():
        raise ReleaseError(f"런처 빌드가 없습니다: {exe} (Launcher/build.ps1)")
    fingerprint_file = launcher_dir / "release-key.fingerprint"
    built_with = fingerprint_file.read_text(encoding="utf-8").strip() if fingerprint_file.is_file() else ""
    if built_with != public["fingerprint"]:
        raise ReleaseError(f"런처가 다른 배포 키로 빌드됐습니다 (빌드 {built_with or '지문 없음'}, 서버 {public['fingerprint']}).")
    build_info = {}
    with contextlib.suppress(OSError, ValueError):
        build_info = json.loads((launcher_dir / "launcher-build.json").read_text(encoding="utf-8-sig"))
    unknown = set(exclude) - {a["id"] for a in APPS}
    if unknown:
        raise ReleaseError(f"모르는 앱 ID: {', '.join(sorted(unknown))}")
    if notes and len(notes) > 500:
        raise ReleaseError("변경 내용은 500자 이하로 적어 주세요.")

    release_id = datetime.now().strftime("%Y%m%d-%H%M%S") + "-" + secrets.token_hex(2)
    tmp = root / "releases" / f".tmp-{release_id}"
    tmp.mkdir(parents=True)
    try:
        launcher_sha = sha256_file(exe)
        if build_info.get("sha256") and build_info["sha256"].lower() != launcher_sha:
            raise ReleaseError("launcher-build.json의 해시와 런처 EXE가 다릅니다. build.ps1을 다시 실행하세요.")
        shutil.copyfile(exe, tmp / LAUNCHER_EXE)
        if sha256_file(tmp / LAUNCHER_EXE) != launcher_sha:
            raise ReleaseError("런처 EXE가 준비 중에 바뀌었습니다.")
        source = load_release(root, apps_from) if apps_from else None
        apps = []
        for spec in APPS:
            if spec["id"] in exclude:
                apps.append({"id": spec["id"], "name": spec["name"], "available": False})
            elif source is not None:
                entry = next((a for a in source["apps"] if a["id"] == spec["id"] and a.get("available")), None)
                if entry is None:
                    raise ReleaseError(f"{apps_from}에 {spec['name']}이(가) 없습니다.")
                shutil.copyfile(release_dir(root, apps_from) / entry["file"], tmp / entry["file"])
                if sha256_file(tmp / entry["file"]) != entry["sha256"]:
                    raise ReleaseError(f"{apps_from}/{entry['file']} 해시가 다릅니다.")
                apps.append(dict(entry))
            else:
                apps.append(_build_app(spec, paintapp_dir if spec["id"] == "paint" else gameclient_dir, tmp, log))
        if not any(a["available"] for a in apps):
            raise ReleaseError("앱이 하나도 없습니다.")
        release = {
            "releaseId": release_id, "createdAt": datetime.now(timezone.utc).isoformat(timespec="seconds"),
            "notes": notes, "keyFingerprint": public["fingerprint"], "appsFrom": apps_from,
            "launcher": {"file": LAUNCHER_EXE, "sha256": launcher_sha, "bytes": (tmp / LAUNCHER_EXE).stat().st_size,
                         "version": launcher_sha[:12], "protocol": int(build_info.get("managementProtocol", 0))},
            "apps": apps,
        }
        for cache in tmp.glob(".cache-*"):
            shutil.rmtree(cache, ignore_errors=True)
        write_json_atomic(tmp / "release.json", release)
        os.replace(tmp, root / "releases" / release_id)
    except BaseException:
        shutil.rmtree(tmp, ignore_errors=True)
        raise
    log(f"후보 {release_id} 준비 완료")
    return release


# ───────────────────────── 승인 ─────────────────────────

def summary(release: dict, revision: int) -> str:
    lines = [f"후보 {release['releaseId']} → 승인 번호 r{revision}", f"변경 내용: {release.get('notes') or '(없음)'}",
             f"런처 {release['launcher']['version']} ({release['launcher']['bytes'] / 1e6:.1f} MB)"]
    for app in release["apps"]:
        lines.append(f"{app['name']}: " + (f"{app['version']} ({app['bytes'] / 1e6:.1f} MB, 설치 {app['installedBytes'] / 1e6:.0f} MB)"
                                          if app.get("available") else "제외"))
    return "\n".join(lines)


def approval_policy(data_dir: Path) -> dict:
    """관리 모드(043) 상태에 따른 승인 조건. 서버가 꺼져 있어도 파일에서 읽습니다."""
    import launcher_management  # 순환 import 방지
    return launcher_management.approval_policy(Path(data_dir))


def approve(data_dir: Path, release_id: str, *, key_path=None, admin_code: str | None = None, policy: dict | None = None,
            confirm=None, backup_root: Path | None = None, log=print) -> dict:
    """후보를 승인 목록으로 서명합니다. 실패하면 기존 승인이 그대로 유효합니다."""
    root = launcher_root(data_dir)
    with file_lock(root / "approve.lock"):
        state = load_state(root)
        release = load_release(root, release_id)
        verify_release_files(root, release)
        private_path, _ = key_paths(key_path)
        public = load_public(key_path)
        if release["keyFingerprint"] != public["fingerprint"]:
            raise ReleaseError("후보를 만든 배포 키와 지금 배포 키가 다릅니다.")
        policy = approval_policy(data_dir) if policy is None else policy
        if policy.get("frozen"):
            raise ReleaseError("행사 버전 고정 중에는 새로 승인할 수 없습니다. 고정을 먼저 푸세요.")
        if policy.get("blocked"):
            raise ReleaseError(policy["blocked"])
        management = bool(policy.get("managementRequired"))
        if management and release["launcher"].get("protocol", 0) < MANAGEMENT_PROTOCOL:
            raise ReleaseError("관리 모드에서는 관리 기능이 없는 런처를 승인할 수 없습니다. "
                               "지금 런처로 prepare --apps-from <이전 후보>를 만들어 승인하세요.")
        code = admin_code if admin_code is not None else os.environ.get("LAUNCHER_ADMIN_CODE", "")
        admin_hash = hashlib.sha256(code.encode("utf-8")).hexdigest() if code else state.get("adminCodeHash")
        if not admin_hash:
            raise ReleaseError("관리자 잠금 코드가 없습니다. 환경 변수 LAUNCHER_ADMIN_CODE를 정하고 다시 승인하세요.")

        revision = state["maxRevision"] + 1
        rid = release["releaseId"]
        launcher = release["launcher"]
        payload = {
            "schema": SCHEMA, "revision": revision, "releaseId": rid, "notes": release.get("notes", ""),
            "approvedAt": datetime.now(timezone.utc).isoformat(timespec="seconds"),
            "managementRequired": management,
            "launcher": {"version": launcher["version"], "url": f"/download/launcher/{rid}/{launcher['file']}",
                         "sha256": launcher["sha256"], "bytes": launcher["bytes"], "protocol": launcher.get("protocol", 0)},
            "adminCodeHash": admin_hash,
            "apps": [],
        }
        if management:
            payload["managementKey"] = policy["managementKey"]
        for app in release["apps"]:
            if not app.get("available"):
                payload["apps"].append({"id": app["id"], "name": app["name"], "available": False})
                continue
            entry = {k: v for k, v in app.items() if k != "file"}
            entry["url"] = f"/download/launcher/{rid}/{app['file']}"
            payload["apps"].append(entry)
        if confirm is not None and not confirm(summary(release, revision)):
            raise ReleaseError("승인을 취소했습니다.")

        raw = json.dumps(payload, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
        private_key = load_private_key(private_path)
        if public_jwk(private_key.public_key())["fingerprint"] != public["fingerprint"]:
            raise ReleaseError("개인키와 공개키 사본이 서로 다릅니다.")
        signature = sign(private_key, MANIFEST_PREFIX, raw)
        del private_key
        if not verify(key_from_jwk(public), MANIFEST_PREFIX, raw, signature):
            raise ReleaseError("서명 확인에 실패했습니다.")
        install_code = short_code(launcher["sha256"])
        record = {"payload": b64(raw), "signature": b64(signature), "revision": revision, "releaseId": rid,
                  "approvedAt": payload["approvedAt"], "launcherSha256": launcher["sha256"], "installCode": install_code,
                  "notes": payload["notes"], "managementRequired": management}
        write_json_atomic(root / "approved" / f"{revision:06d}.json", record)
        write_json_atomic(root / "state.json", {**state, "previous": state.get("current"), "current": revision,
                                                "maxRevision": revision, "adminCodeHash": admin_hash})
        result = {"revision": revision, "releaseId": rid, "launcherSha256": launcher["sha256"], "installCode": install_code}
        try:
            result["backup"] = str(backup(data_dir, backup_root))
        except (OSError, ReleaseError) as e:
            result["backupError"] = str(e)
            log(f"경고: 비공개 백업 실패 — {e}. 서버 PC 이전 전에 launcher_release.py backup을 다시 실행하세요.")
        return result


# ───────────────────────── 검증·백업·복원 ─────────────────────────

def verify_history(root: Path, public: dict, *, check_files=True) -> dict:
    """모든 승인 목록의 서명과 현재·직전 묶음 파일을 확인합니다."""
    state = load_state(root)
    key = key_from_jwk(public)
    for path in sorted((root / "approved").glob("*.json")):
        record = json.loads(path.read_text(encoding="utf-8"))
        raw = base64.b64decode(record["payload"])
        if not verify(key, MANIFEST_PREFIX, raw, base64.b64decode(record["signature"])):
            raise ReleaseError(f"{path.name} 서명이 이 배포 키와 맞지 않습니다.")
        if json.loads(raw)["revision"] != int(path.stem):
            raise ReleaseError(f"{path.name}의 승인 번호가 파일 이름과 다릅니다.")
    if check_files:
        for key_name in ("current", "previous"):
            if state.get(key_name):
                verify_release_files(root, load_release(root, approved_record(root, state[key_name])["releaseId"]))
    return state


def backup(data_dir: Path, backup_root: Path | None = None) -> Path:
    """승인 기록·현재·직전 묶음·관리 상태를 웹 경로 밖에 복사합니다 (관리 응답 키·개인키 제외)."""
    root = launcher_root(data_dir)
    state = load_state(root)
    backup_root = Path(backup_root or KEY_DIR / "launcher-backups")
    target = backup_root / f"r{state['maxRevision']:06d}"
    tmp = backup_root / f".tmp-{secrets.token_hex(4)}"
    tmp.mkdir(parents=True)
    try:
        shutil.copy2(root / "state.json", tmp / "state.json")
        shutil.copytree(root / "approved", tmp / "approved")
        for key in ("current", "previous"):
            if state.get(key):
                rid = approved_record(root, state[key])["releaseId"]
                if not (tmp / "releases" / rid).exists():
                    shutil.copytree(release_dir(root, rid), tmp / "releases" / rid)
        management = root / "management" / "state.json"
        if management.is_file():
            (tmp / "management").mkdir()
            shutil.copy2(management, tmp / "management" / "state.json")
        if target.exists():
            shutil.rmtree(target)
        os.replace(tmp, target)
    except BaseException:
        shutil.rmtree(tmp, ignore_errors=True)
        raise
    return target


def restore(data_dir: Path, source: Path, *, key_path=None) -> dict:
    """서버 PC 이전: 같은 배포 키로 백업을 검증하고 data/launcher로 복원합니다."""
    source = Path(source)
    public = load_public(key_path)
    state = verify_history(source, public)
    root = launcher_root(data_dir)
    with file_lock(root / "approve.lock"):
        if (root / "state.json").exists():
            here = load_state(root)
            if here["maxRevision"] > state["maxRevision"]:
                raise ReleaseError(f"이 서버의 승인 번호(r{here['maxRevision']})가 백업(r{state['maxRevision']})보다 큽니다.")
        for rel in ("approved", "releases"):
            for path in (source / rel).glob("*"):
                dest = root / rel / path.name
                if path.is_dir():
                    if not dest.exists():
                        shutil.copytree(path, dest)
                else:
                    dest.parent.mkdir(parents=True, exist_ok=True)
                    shutil.copy2(path, dest)
        management = source / "management" / "state.json"
        if management.is_file():
            data = json.loads(management.read_text(encoding="utf-8"))
            data["window"] = None  # 열린 등록 창·허가는 넘기지 않는다
            write_json_atomic(root / "management" / "state.json", data)
        shutil.copy2(source / "state.json", root / "state.json")
    verify_history(root, public)
    return state


def keygen(key_path=None, trust_file: Path = DEFAULT_TRUST_FILE) -> dict:
    private_path, public_path = key_paths(key_path)
    if private_path.exists():
        raise ReleaseError(f"이미 배포 키가 있습니다: {private_path}\n바꾸려면 파일을 직접 다른 곳으로 옮긴 뒤 다시 실행하세요.")
    key = rsa.generate_private_key(public_exponent=65537, key_size=KEY_BITS)
    write_private_key(private_path, key)
    jwk = public_jwk(key.public_key())
    write_json_atomic(public_path, jwk)
    write_json_atomic(Path(trust_file), jwk)
    return jwk


# ───────────────────────── CLI ─────────────────────────

def main(argv=None) -> int:
    parser = argparse.ArgumentParser(description="학생 PC 런처 배포 준비·승인 (지시서 042)")
    parser.add_argument("--data-dir", type=Path, default=DEFAULT_DATA_DIR)
    parser.add_argument("--key", type=Path, default=None, help="배포 개인키 (기본 %%USERPROFILE%%\\.paintworld\\launcher-release-key.pem)")
    sub = parser.add_subparsers(dest="command", required=True)
    k = sub.add_parser("keygen")
    k.add_argument("--trust-file", type=Path, default=DEFAULT_TRUST_FILE)
    p = sub.add_parser("prepare")
    p.add_argument("--paintapp-dir", type=Path, default=DEFAULT_PAINTAPP_DIR)
    p.add_argument("--gameclient-dir", type=Path, default=DEFAULT_GAMECLIENT_DIR)
    p.add_argument("--launcher-dir", type=Path, default=DEFAULT_LAUNCHER_DIR)
    p.add_argument("--notes", default="")
    p.add_argument("--exclude", action="append", default=[], choices=[a["id"] for a in APPS])
    p.add_argument("--apps-from", default=None, help="앱은 이 후보의 파일을 그대로 쓰고 런처만 새로 (이전 배포 복원)")
    sub.add_parser("list")
    a = sub.add_parser("approve")
    a.add_argument("release_id")
    a.add_argument("--yes", action="store_true", help="확인 질문 없이 승인")
    a.add_argument("--backup-dir", type=Path, default=None)
    sub.add_parser("verify")
    b = sub.add_parser("backup")
    b.add_argument("--to", type=Path, default=None)
    r = sub.add_parser("restore")
    r.add_argument("source", type=Path)
    args = parser.parse_args(argv)
    root = launcher_root(args.data_dir)
    try:
        if args.command == "keygen":
            jwk = keygen(args.key, args.trust_file)
            print(f"배포 키를 만들었습니다. 지문 {jwk['fingerprint']}\n공개키: {args.trust_file} (커밋한 뒤 런처를 빌드하세요)")
        elif args.command == "prepare":
            release = prepare(args.data_dir, paintapp_dir=args.paintapp_dir, gameclient_dir=args.gameclient_dir,
                              launcher_dir=args.launcher_dir, notes=args.notes, exclude=args.exclude,
                              apps_from=args.apps_from, key_path=args.key)
            print(summary(release, load_state(root)["maxRevision"] + 1))
        elif args.command == "list":
            state = load_state(root)
            print(f"현재 r{state['current']} · 직전 r{state['previous']} · 최대 r{state['maxRevision']}")
            for rel in list_releases(root):
                print(f"후보 {rel['releaseId']}  {rel.get('notes', '')}")
            for row in history(root):
                print(f"r{row['revision']}  {row['releaseId']}  {row['approvedAt']}  설치 확인 {row['installCode']}"
                      f"{'  관리' if row.get('managementRequired') else ''}")
        elif args.command == "approve":
            def ask(text):
                print(text)
                return args.yes or input("승인할까요? (y/N) ").strip().lower() == "y"
            result = approve(args.data_dir, args.release_id, key_path=args.key, confirm=ask, backup_root=args.backup_dir)
            print(f"승인 r{result['revision']} 완료\n런처 EXE SHA-256: {result['launcherSha256']}\n"
                  f"설치 확인 코드: {result['installCode']}\n백업: {result.get('backup') or '실패 — ' + result.get('backupError', '')}")
        elif args.command == "verify":
            state = verify_history(root, load_public(args.key))
            print(f"확인 완료: 최대 r{state['maxRevision']}, 현재 r{state['current']}")
        elif args.command == "backup":
            print(f"백업: {backup(args.data_dir, args.to)}")
        elif args.command == "restore":
            state = restore(args.data_dir, args.source, key_path=args.key)
            print(f"복원 완료: 최대 r{state['maxRevision']}, 현재 r{state['current']}. 관리 모드면 관리 키를 새로 만들고 다시 승인하세요.")
    except ReleaseError as e:
        print(f"오류: {e}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
