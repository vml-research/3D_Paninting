"""행사별 사진 발급 정보. 변경본을 먼저 저장한 뒤 메모리 상태를 교체한다."""
import copy
import hashlib
import re
import json
import secrets
import threading
from pathlib import Path

from fastapi import HTTPException

from photos import PhotoStore
from storage import _write_json_atomic

GROUPS = {"am": "오전", "pm": "오후"}


class PhotoSessions:
    def __init__(self, root: Path):
        self.path = root / "photo_sessions.json"
        self.root = root / "photos"
        self.lock = threading.Lock()
        self.confirmation = secrets.token_urlsafe(24)
        self.pending: dict[str, str] = {}
        self.state = json.loads(self.path.read_text("utf-8")) if self.path.exists() else None

    def change(self, action: str, confirmation: str):
        with self.lock:
            if confirmation != self.confirmation:
                raise HTTPException(409, "관리 화면을 새로 열고 확인해 주세요.")
            event = copy.deepcopy(self.state)
            if action == "issue":
                if event and not event["closed"]:
                    raise HTTPException(409, "기존 행사의 수령을 먼저 종료하세요.")
                event = {"event": secrets.token_hex(12), "closed": False, "active": None, "groups": {
                    key: {"upload": secrets.token_urlsafe(24), "started": False,
                          "cards": [secrets.token_urlsafe(24) for _ in range(99)]}
                    for key in GROUPS}}
            elif not event or event["closed"]:
                raise HTTPException(409, "진행 중인 행사가 없습니다.")
            elif action == "approve":
                event.setdefault("stations", {}).update(self.pending)
            elif action.startswith("remove-"):
                seat = action.removeprefix("remove-")
                event.get("stations", {}).pop(seat, None)
            elif action in GROUPS:
                event["active"] = action
                event["groups"][action]["started"] = True
            elif action in ("pause", "close"):
                event["active"] = None
                event["closed"] = action == "close"
            else:
                raise HTTPException(400, "잘못된 작업입니다.")
            _write_json_atomic(self.path, event)
            if action in ("issue", "approve", "close"):
                self.pending.clear()
            elif action.startswith("remove-"):
                self.pending.pop(seat, None)
            self.state = event
            self.confirmation = secrets.token_urlsafe(24)

    def station(self, number: int, token: str, show: bool, port: int | None):
        if not 1 <= number <= 99 or not re.fullmatch(r"[0-9a-f]{64}", token):
            raise HTTPException(400, "자리 번호와 PC 등록 정보를 확인하세요.")
        digest = hashlib.sha256(token.encode("ascii")).hexdigest()
        seat = str(number)
        with self.lock:
            event = self.state
            if not event or event["closed"]:
                return {"status": "closed"}
            approved = event.get("stations", {})
            if seat not in approved:
                if digest in approved.values() or (digest in self.pending.values() and self.pending.get(seat) != digest):
                    return {"status": "conflict"}
                if seat not in self.pending:
                    self.pending[seat] = digest
                    self.confirmation = secrets.token_urlsafe(24)
                return {"status": "pending" if self.pending[seat] == digest else "conflict"}
            if not secrets.compare_digest(approved[seat], digest):
                return {"status": "conflict"}
            key = event["active"]
            if not key or not show:
                return {"status": "idle" if not key else "approved"}
            code = event["groups"][key]["cards"][number-1]

        # QR을 만드는 동안 다른 자리의 등록과 사진 저장을 막지 않는다.
        from photo_pages import screen_qrs
        wifi, photo = screen_qrs(code, port)
        count = len(self._store(event, key).list_for(number))
        if self.state is not event:
            return {"status": "idle"}
        return {"status": "ready", "group": GROUPS[key], "number": number, "count": count,
                "wifi": wifi, "photo": photo}

    def current(self):
        event = self.state
        key = event and event["active"]
        if not key:
            return {"group": "", "sessionId": ""}
        return {"group": GROUPS[key], "sessionId": event["groups"][key]["upload"]}

    def _store(self, event, key):
        return PhotoStore(self.root / event["event"] / key, lock=self.lock)

    def upload_store(self, session_id: str):
        event = self.state
        if event and not event["closed"]:
            for key, group in event["groups"].items():
                if group["started"] and group["upload"] == session_id:
                    return self._store(event, key)
        raise HTTPException(403, "촬영 조가 없거나 수령이 종료됐습니다.")

    def resolve(self, code: str):
        event = self.state
        if event and not event["closed"] and len(code) == 32:
            for key, group in event["groups"].items():
                if code in group["cards"]:
                    return self._store(event, key), GROUPS[key], group["cards"].index(code) + 1
        raise HTTPException(404, "유효한 사진 카드가 아니거나 수령이 종료됐습니다.")
