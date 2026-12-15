"""Quest 손 카메라 사진 저장 (POST /api/photos). 운영자가 data/photos 폴더에서 꺼내 쓴다."""
from __future__ import annotations  # PhotoStore.list 메서드가 list 타입 이름을 가린다

import io
import re
import threading
import zipfile
from datetime import datetime
from pathlib import Path

from fastapi import HTTPException

from logs import DEVICE_RE

MAX_PHOTO = 4 * 1024 * 1024
# save()가 만드는 이름만 내준다 (경로 문자·다른 파일 거부)
PHOTO_NAME_RE = r"(?:\d{2}번|번호없음)_\d{8}-\d{6}_[a-z]+-[0-9a-f]{1,16}(?:_\d+)?\.jpg"
JPEG_SIGNATURE = b"\xff\xd8\xff"


class PhotoStore:
    def __init__(self, photos_dir: Path, clock=datetime.now, *, lock=None):
        self.photos_dir = photos_dir
        self.clock = clock
        self.lock = lock or threading.Lock()

    def save(self, data: bytes, device: str, character_id: int) -> str:
        if re.fullmatch(DEVICE_RE, device) is None:
            raise HTTPException(400, "잘못된 기기 이름입니다.")
        if len(data) > MAX_PHOTO:
            raise HTTPException(413, "사진이 4MB를 넘습니다.")
        if not data.startswith(JPEG_SIGNATURE):
            raise HTTPException(400, "JPEG 사진이 아닙니다.")
        if not 1 <= character_id <= 99:
            raise HTTPException(400, "캐릭터 번호가 올바르지 않습니다.")
        who = f"{character_id:02d}번"
        stem = f"{who}_{self.clock().strftime('%Y%m%d-%H%M%S')}_{device}"
        with self.lock:
            self.photos_dir.mkdir(parents=True, exist_ok=True)
            path = self.photos_dir / f"{stem}.jpg"
            n = 2
            while path.exists():  # 같은 기기가 1초에 여러 장
                path = self.photos_dir / f"{stem}_{n}.jpg"
                n += 1
            path.write_bytes(data)
        return path.name

    def list(self) -> list[str]:
        if not self.photos_dir.exists():
            return []
        files = sorted(self.photos_dir.glob("*.jpg"), key=lambda p: p.stat().st_mtime, reverse=True)
        return [p.name for p in files if p.is_file() and not p.is_symlink() and re.fullmatch(PHOTO_NAME_RE, p.name)]

    def list_all(self) -> list[str]:
        files = sorted(self.photos_dir.rglob("*.jpg"), key=lambda p: p.stat().st_mtime, reverse=True)
        return [p.relative_to(self.photos_dir).as_posix() for p in files if p.is_file() and not p.is_symlink()]

    def list_for(self, character_id: int) -> list[str]:
        """한 번호(학생 PC)의 사진만, 최신 먼저."""
        prefix = f"{character_id:02d}번_"
        return [name for name in self.list() if name.startswith(prefix)]

    def path_of(self, name: str) -> Path:
        """사진 파일 경로. 이름 규칙에 안 맞거나 없으면 404."""
        if re.fullmatch(PHOTO_NAME_RE, name) is None:
            raise HTTPException(404, "사진이 없습니다.")
        path = self.photos_dir / name
        if not path.is_file() or path.is_symlink():
            raise HTTPException(404, "사진이 없습니다.")
        return path

    def zip_for(self, character_id: int) -> bytes:
        """한 번호의 사진 모두를 zip으로 (JPEG라 압축하지 않음)."""
        buffer = io.BytesIO()
        with zipfile.ZipFile(buffer, "w", zipfile.ZIP_STORED) as archive:
            for name in self.list_for(character_id):
                archive.write(self.path_of(name), name)
        return buffer.getvalue()
