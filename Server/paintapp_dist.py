"""학생 PC용 색칠 앱·게임 클라이언트 배포 zip.

빌드 폴더(Builds/PaintApp)를 한 번 압축해 두고(base), PC 번호마다 그 zip을 복사한 뒤 config.json만 덧붙입니다.
다시 압축하지 않으므로 번호별 zip은 금방 만들어집니다. 빌드가 바뀌면(파일 크기·수정 시각) base부터 다시 만듭니다.
"""

from __future__ import annotations

import hashlib
import json
import shutil
import threading
import zipfile
from datetime import datetime, timezone
from pathlib import Path
from urllib.parse import urlsplit

EXE_NAME = "PaintApp.exe"
SKIP_TOP = {"config.json", "Backups"}  # PC마다 다른 설정, 그 PC의 그림 백업
DEFAULT_CONFIG = {"characterId": "base", "healthCheckSeconds": 10, "backupFolder": "Backups"}


class PaintAppDist:
    exe_name = EXE_NAME
    folder_name = "PaintApp"  # zip 안 최상위 폴더
    skip_top = SKIP_TOP

    def __init__(self, build_dir: Path, cache_dir: Path):
        self.build_dir = build_dir
        self.cache_dir = cache_dir
        self.lock = threading.Lock()

    def _files(self) -> list[Path]:
        return sorted(p for p in self.build_dir.rglob("*")
                      if p.is_file() and not self._skip(p.relative_to(self.build_dir)))

    def _skip(self, relative: Path) -> bool:
        return relative.parts[0] in self.skip_top

    def _signature(self, files: list[Path]) -> str:
        h = hashlib.sha1()
        for p in files:
            st = p.stat()
            h.update(f"{p.relative_to(self.build_dir).as_posix()}|{st.st_size}|{st.st_mtime_ns}\n".encode())
        return h.hexdigest()[:12]

    def info(self) -> dict:
        exe = self.build_dir / self.exe_name
        if not exe.is_file():
            return {"available": False, "buildDir": str(self.build_dir)}
        files = self._files()
        return {
            "available": True,
            "sizeMB": round(sum(p.stat().st_size for p in files) / (1024 * 1024)),
            # exe는 Unity가 원본 시각을 남기기도 해서 가장 최근 파일 시각을 쓴다
            "builtAt": datetime.fromtimestamp(max(p.stat().st_mtime for p in files), timezone.utc).isoformat(timespec="seconds"),
        }

    def _base_config(self) -> dict:
        path = self.build_dir / "config.json"
        try:
            return {**DEFAULT_CONFIG, **json.loads(path.read_text(encoding="utf-8-sig"))}
        except (OSError, ValueError):
            return dict(DEFAULT_CONFIG)

    def zip_for(self, pc_id: int, server_url: str) -> Path | None:
        """PC 번호용 zip 경로. 빌드가 없으면 None."""
        if not (self.build_dir / self.exe_name).is_file():
            return None
        with self.lock:
            files = self._files()
            sig = self._signature(files)
            folder = self.cache_dir / sig
            base = folder / "base.zip"
            if not base.exists():
                if self.cache_dir.exists():
                    shutil.rmtree(self.cache_dir, ignore_errors=True)  # 이전 빌드의 zip (받는 중인 파일은 남을 수 있음)
                folder.mkdir(parents=True, exist_ok=True)
                tmp = base.with_suffix(".tmp")
                with zipfile.ZipFile(tmp, "w", zipfile.ZIP_DEFLATED, compresslevel=6) as z:
                    for p in files:
                        z.write(p, f"{self.folder_name}/{p.relative_to(self.build_dir).as_posix()}")
                tmp.replace(base)

            url_key = hashlib.sha1(server_url.encode()).hexdigest()[:8]
            target = folder / f"{self.folder_name}_{pc_id:02d}_{url_key}.zip"
            if not target.exists():
                tmp = target.with_suffix(".tmp")
                shutil.copyfile(base, tmp)
                with zipfile.ZipFile(tmp, "a") as z:
                    for name, text in self._pc_files(pc_id, server_url).items():
                        z.writestr(f"{self.folder_name}/{name}", text)
                tmp.replace(target)
            return target

    def _pc_files(self, pc_id: int, server_url: str) -> dict[str, str]:
        """PC 번호마다 base zip에 덧붙일 파일 (zip 안 폴더 기준 경로 → 내용)."""
        config = {**self._base_config(), "serverUrl": server_url, "studentId": f"{pc_id:02d}"}
        return {"config.json": json.dumps(config, ensure_ascii=False, indent=4)}


class GameClientDist(PaintAppDist):
    """학생 PC용 게임(데스크톱 클라이언트, 지시서 022). PaintWorld Builds/WindowsClient를 묶고 PC마다 실행 bat를 넣는다.
    서버 주소·캐릭터 번호는 실행 인수로 넘긴다 (실행 인수가 config.json보다 우선)."""
    exe_name = "JobExperienceClient.exe"
    folder_name = "PaintWorldGame"
    LAUNCHER = "게임_시작.bat"

    def _skip(self, relative: Path) -> bool:
        top = relative.parts[0]
        return (top.endswith("_DoNotShip") or relative.suffix in (".bat", ".log")
                or top == "RuntimeActionBindings.json")

    def _pc_files(self, pc_id: int, server_url: str) -> dict[str, str]:
        url = urlsplit(server_url)
        args = (f"-client -serverIp {url.hostname} -httpPort {url.port or 80} -characterId {pc_id} "
                "-screen-fullscreen 0 -screen-width 1600 -screen-height 900")
        bat = f'@echo off\r\ncd /d "%~dp0"\r\nstart "" "{self.exe_name}" {args}\r\n'
        return {self.LAUNCHER: bat}
