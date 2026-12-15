"""코인 (지시서 026): PC 번호(= 캐릭터 id)별로 경기장에서 번 코인을 data/points.json에 모읍니다.

예산 = item_ids.json의 basePoints + earned. 적립·초기화는 서버 PC(게임 서버)만 합니다 (main.py에서 검사).
"""

from __future__ import annotations

import json
import threading
from pathlib import Path

from storage import _now, _write_json_atomic


class PointsStore:
    def __init__(self, data_dir: Path):
        data_dir.mkdir(parents=True, exist_ok=True)
        self.path = data_dir / "points.json"
        self.lock = threading.Lock()
        self.entries: dict[str, dict] = {}
        if self.path.exists():
            self.entries = json.loads(self.path.read_text(encoding="utf-8"))

    def get(self, character_id: int) -> int:
        with self.lock:
            return self.entries.get(str(character_id), {}).get("earned", 0)

    def add_many(self, items: list[tuple[int, int]]) -> dict[int, int]:
        """여러 (id, n)을 한 번에 더하고 한 번 저장합니다. 반환: id → 새 earned."""
        with self.lock:
            for character_id, n in items:
                entry = self.entries.setdefault(str(character_id), {"earned": 0})
                entry["earned"] += n
                entry["updatedAt"] = _now()
            _write_json_atomic(self.path, self.entries)
            return {cid: self.entries[str(cid)]["earned"] for cid, _ in items}

    def add(self, character_id: int, n: int) -> int:
        return self.add_many([(character_id, n)])[character_id]

    def reset(self) -> int:
        with self.lock:
            cleared = len(self.entries)
            self.entries = {}
            _write_json_atomic(self.path, self.entries)
            return cleared
