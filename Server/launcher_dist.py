"""학생 PC 런처 공개 배포 (지시서 042): 승인 목록·승인된 묶음 파일·처음 설치용 ZIP.

요청마다 압축·폴더 순회·서명을 하지 않고, launcher_release.py approve가 만든 파일만 읽습니다.
"""

from __future__ import annotations

import base64
import io
import json
import threading
import zipfile
from pathlib import Path

from launcher_release import FILE_RE, LAUNCHER_EXE, RELEASE_ID_RE, launcher_root


class LauncherDist:
    def __init__(self, data_dir: Path):
        self.root = launcher_root(data_dir)
        self.lock = threading.Lock()
        self._key = None
        self._snapshot = None

    def _load(self) -> dict | None:
        """state.json이 바뀌었을 때만 승인 기록을 다시 읽습니다 (CLI 승인도 바로 반영)."""
        path = self.root / "state.json"
        try:
            key = path.stat().st_mtime_ns
        except FileNotFoundError:
            return None
        with self.lock:
            if key == self._key:
                return self._snapshot
            state = json.loads(path.read_text(encoding="utf-8"))
            allowed: dict[str, set[str]] = {}
            current = None
            for record_path in (self.root / "approved").glob("*.json"):
                record = json.loads(record_path.read_text(encoding="utf-8"))
                payload = json.loads(base64.b64decode(record["payload"]))
                urls = [payload["launcher"]["url"]] + [a["url"] for a in payload["apps"] if a.get("available")]
                allowed.setdefault(payload["releaseId"], set()).update(u.rsplit("/", 1)[1] for u in urls)
                if payload["revision"] == state.get("current"):
                    current = {"doc": {"payload": record["payload"], "signature": record["signature"]},
                               "payload": payload, "record": record}
            self._snapshot = {"state": state, "allowed": allowed, "current": current}
            self._key = key
            return self._snapshot

    def manifest(self) -> dict | None:
        snap = self._load()
        return snap["current"]["doc"] if snap and snap["current"] else None

    def current(self) -> dict | None:
        """현재 승인 payload (검증된 서버 자신의 기록)."""
        snap = self._load()
        return snap["current"]["payload"] if snap and snap["current"] else None

    def current_record(self) -> dict | None:
        snap = self._load()
        return snap["current"]["record"] if snap and snap["current"] else None

    def file_path(self, release_id: str, name: str) -> Path | None:
        """승인 이력에 있는 묶음의 지정 파일만. 현재 빌드로 대신하지 않습니다."""
        if not RELEASE_ID_RE.fullmatch(release_id) or not FILE_RE.fullmatch(name):
            return None
        snap = self._load()
        if snap is None or name not in snap["allowed"].get(release_id, ()):
            return None
        path = self.root / "releases" / release_id / name
        return path if path.is_file() else None

    def launcher_exe(self) -> Path | None:
        """지금 승인된 런처 EXE (설치 마법사로 바로 실행하는 파일)."""
        payload = self.current()
        if payload is None:
            return None
        rid, name = payload["launcher"]["url"].rsplit("/", 2)[-2:]
        return self.file_path(rid, name)

    def launcher_zip(self, pc_id: int, server_url: str) -> bytes | None:
        """처음 설치용: 승인된 런처 EXE + launcher.json(주소·번호·관리자 잠금). 설치 확인 상태·설치 ID는 넣지 않습니다."""
        payload = self.current()
        exe = self.launcher_exe()
        if payload is None or exe is None:
            return None
        config = {"serverUrl": server_url, "pcId": pc_id, "adminCodeHash": payload["adminCodeHash"], "installRoot": ""}
        buffer = io.BytesIO()
        with zipfile.ZipFile(buffer, "w", zipfile.ZIP_DEFLATED) as z:
            z.write(exe, f"PaintWorldLauncher/{LAUNCHER_EXE}")
            z.writestr("PaintWorldLauncher/launcher.json", json.dumps(config, ensure_ascii=False, indent=2))
        return buffer.getvalue()
