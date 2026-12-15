"""학생 PC용 색칠 앱·게임 클라이언트 배포 zip.

빌드 폴더(Builds/PaintApp)를 한 번 압축해 두고(base), PC 번호마다 그 zip을 복사한 뒤 config.json만 덧붙입니다.
다시 압축하지 않으므로 번호별 zip은 금방 만들어집니다. 빌드가 바뀌면(파일 크기·수정 시각) base부터 다시 만듭니다.

자동 업데이트: base zip에 빌드 서명(version.txt)을 넣고, 색칠 앱 zip의 시작 bat가 실행할 때마다
/api/paintapp의 version과 비교해 다르면 /download/PaintApp_base.zip을 받아 덮어씁니다 (config.json·Backups는 base에 없어 남음).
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
SKIP_TOP = {"config.json", "Backups", "version.txt"}  # PC마다 다른 설정, 그 PC의 그림 백업, base에 새로 쓰는 서명
VERSION_FILE = "version.txt"
LAUNCHER = "색칠앱_시작.bat"
UPDATER = "update.ps1"

# 시작 bat: 업데이트를 먼저 해 보고(실패해도) 지금 폴더의 exe를 실행한다. cmd 코드 페이지와 무관하게 ASCII만.
LAUNCHER_BAT = (
    '@echo off\r\n'
    'cd /d "%~dp0"\r\n'
    'powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0update.ps1"\r\n'
    'start "" "%~dp0PaintApp.exe"\r\n'
)

# Windows PowerShell 5.1은 BOM 없는 UTF-8을 ANSI로 읽으므로 BOM을 붙여 쓴다(_pc_files).
UPDATER_PS1 = r"""# 색칠 앱 자동 업데이트: 서버 빌드가 바뀌었으면 받아서 덮어쓴다. 실패하면 지금 버전 그대로 둔다.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'  # 진행 표시가 켜져 있으면 Invoke-WebRequest가 매우 느리다
$dir = $PSScriptRoot
try {
    $cfg = Get-Content -Raw -Encoding UTF8 (Join-Path $dir 'config.json') | ConvertFrom-Json
    $server = ([string]$cfg.serverUrl).TrimEnd('/')
    $verFile = Join-Path $dir 'version.txt'
    $local = ''
    if (Test-Path $verFile) { $local = (Get-Content -Raw $verFile).Trim() }
    $info = Invoke-RestMethod "$server/api/paintapp" -TimeoutSec 5
    if (-not $info.available -or -not $info.version -or $info.version -eq $local) { exit 0 }
    if (Get-Process PaintApp -ErrorAction SilentlyContinue) {
        Write-Host '색칠 앱이 켜져 있어 업데이트를 건너뜁니다.'
        exit 0
    }
    Write-Host "새 버전을 받는 중입니다 (약 $($info.sizeMB) MB). 창을 닫지 마세요..."
    $tmp = Join-Path $env:TEMP 'PaintApp_update'
    if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
    New-Item -ItemType Directory $tmp | Out-Null
    $zip = Join-Path $tmp 'base.zip'
    Invoke-WebRequest "$server/download/PaintApp_base.zip" -OutFile $zip -UseBasicParsing -TimeoutSec 900
    Expand-Archive $zip (Join-Path $tmp 'x') -Force
    # robocopy: 폴더를 합쳐 덮어쓴다. 종료 코드 8 이상만 실패. version.txt는 base 안에 있어 받은 빌드와 항상 같다.
    robocopy (Join-Path $tmp 'x\PaintApp') $dir /E /R:2 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "파일 복사 실패 (robocopy $LASTEXITCODE)" }
    Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host '업데이트 완료.'
} catch {
    Write-Host "업데이트하지 못해 지금 버전으로 실행합니다: $($_.Exception.Message)"
    Start-Sleep -Seconds 3
}
exit 0
"""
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
            "version": self._signature(files),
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

    def _base_locked(self) -> Path:
        """지금 빌드의 base zip (self.lock 안에서 부른다). 빌드 서명을 version.txt로 함께 넣는다."""
        files = self._files()
        sig = self._signature(files)
        base = self.cache_dir / sig / "base.zip"
        if not base.exists():
            if self.cache_dir.exists():
                shutil.rmtree(self.cache_dir, ignore_errors=True)  # 이전 빌드의 zip (받는 중인 파일은 남을 수 있음)
            base.parent.mkdir(parents=True, exist_ok=True)
            tmp = base.with_suffix(".tmp")
            with zipfile.ZipFile(tmp, "w", zipfile.ZIP_DEFLATED, compresslevel=6) as z:
                for p in files:
                    z.write(p, f"{self.folder_name}/{p.relative_to(self.build_dir).as_posix()}")
                z.writestr(f"{self.folder_name}/{VERSION_FILE}", sig)
            tmp.replace(base)
        return base

    def base_zip(self) -> Path | None:
        """자동 업데이트용 공용 zip (PC별 파일 없음). 빌드가 없으면 None."""
        if not (self.build_dir / self.exe_name).is_file():
            return None
        with self.lock:
            return self._base_locked()

    def zip_for(self, pc_id: int, server_url: str) -> Path | None:
        """PC 번호용 zip 경로. 빌드가 없으면 None."""
        if not (self.build_dir / self.exe_name).is_file():
            return None
        with self.lock:
            base = self._base_locked()
            folder = base.parent
            url_key = hashlib.sha1(server_url.encode()).hexdigest()[:8]
            target = folder / f"{self.folder_name}_{pc_id:02d}_{url_key}.zip"
            if not target.exists():
                tmp = target.with_suffix(".tmp")
                shutil.copyfile(base, tmp)
                with zipfile.ZipFile(tmp, "a") as z:
                    for name, content in self._pc_files(pc_id, server_url).items():
                        z.writestr(f"{self.folder_name}/{name}", content)
                tmp.replace(target)
            return target

    def _pc_files(self, pc_id: int, server_url: str) -> dict[str, str | bytes]:
        """PC 번호마다 base zip에 덧붙일 파일 (zip 안 폴더 기준 경로 → 내용)."""
        config = {**self._base_config(), "serverUrl": server_url, "studentId": f"{pc_id:02d}"}
        return {
            "config.json": json.dumps(config, ensure_ascii=False, indent=4),
            LAUNCHER: LAUNCHER_BAT,
            UPDATER: "\ufeff".encode() + UPDATER_PS1.replace("\n", "\r\n").encode(),
        }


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
