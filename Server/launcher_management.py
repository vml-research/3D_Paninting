"""학생 PC 중앙 관리 (지시서 043): 등록·상태 보고·다운로드 순서·행사 고정·체험 단계.

- 런처는 설치별 키로 서명한 보고를 5초마다 보내고, 서버는 관리 응답 키로 서명한 정책·작업·다운로드 허가를 돌려준다.
- 관리 응답 키(data/launcher/management-key.pem)는 승인된 목록의 managementKey로 신뢰가 이어진다. 배포 개인키는 들고 있지 않는다.
- 다운로드 허가는 작업·기기·파일에 묶이고 30초 동안 보고가 없으면 만료된다. 서버 재시작 때 허가는 모두 버린다.
- 상태: data/launcher/management/state.json (등록·대상·고정·단계·작업·요청). 온라인 여부·허가는 메모리.
"""

from __future__ import annotations

import base64
import json
import re
import secrets
import threading
import time
from datetime import datetime, timezone
from pathlib import Path

from fastapi import HTTPException

import launcher_release as release
from launcher_release import ReleaseError, b64, key_from_jwk, public_jwk, short_code, write_json_atomic

REGISTER_PREFIX = b"launcher-register-v1\n"   # 런처 기기 키 → 서버 (등록)
REPORT_PREFIX = b"launcher-report-v1\n"       # 런처 기기 키 → 서버 (보고)
RESPONSE_PREFIX = b"launcher-management-v1\n"  # 서버 관리 응답 키 → 런처
PHASES = {"prep": ("준비 시간", set()), "paint": ("색칠 시간", {"paint"}),
          "game": ("게임 시간", {"game"}), "free": ("자유 체험", {"paint", "game"})}
OFFLINE_AFTER = 20.0
GRANT_TTL = 30.0
WINDOW_SECONDS = 600.0
CLONE_WINDOW = 12.0  # 같은 설치 ID의 다른 실행 세션이 이 안에 함께 보고하면 복제로 본다
MAX_BODY = 64 * 1024
MAX_ITEMS = 3000
DEVICE_RE = re.compile(r"^[0-9a-f]{32}$")
HEX64 = re.compile(r"^[0-9a-f]{64}$")
TOKEN_RE = re.compile(r"^[A-Za-z0-9_-]{8,64}$")
RUN_STATES = {"none", "unverified", "verified", "restored", "failed"}
STAGES = {"download", "verify", "install", "done", "failed"}
ERROR_RE = re.compile(r"^[a-z_]{1,32}$")
ACTIVE = {"queued", "granted"}
DEFAULT_STATE = {"management": False, "targets": list(range(1, 21)), "concurrency": 4, "freeze": None, "phase": "prep",
                 "policyNo": 1, "window": None, "devices": {}, "items": [], "requests": {}, "jobs": {},
                 "connectivity": {}, "itemCounter": 0}


def _now_iso() -> str:
    return datetime.now(timezone.utc).isoformat(timespec="seconds")


def _is_int(value) -> bool:
    return isinstance(value, int) and not isinstance(value, bool)


def state_path(data_dir: Path) -> Path:
    return release.launcher_root(data_dir) / "management" / "state.json"


def key_path_of(data_dir: Path) -> Path:
    return release.launcher_root(data_dir) / "management-key.pem"


def load_state_file(data_dir: Path) -> dict:
    path = state_path(data_dir)
    data = json.loads(path.read_text(encoding="utf-8")) if path.is_file() else {}
    return {**json.loads(json.dumps(DEFAULT_STATE)), **data}


def _current_revision(data_dir: Path) -> int | None:
    path = release.launcher_root(data_dir) / "state.json"
    return json.loads(path.read_text(encoding="utf-8")).get("current") if path.is_file() else None


def _policy_from(state: dict, data_dir: Path, current_revision: int | None) -> dict:
    blocked = None
    active = [i for i in state["items"] if i["status"] in ACTIVE and i["revision"] == current_revision]
    if active:
        blocked = f"대기·전송 중인 작업이 {len(active)}건 있어 승인할 수 없습니다. 작업이 끝나거나 취소한 뒤 승인하세요."
    policy = {"frozen": bool(state.get("freeze")), "blocked": blocked, "managementRequired": bool(state["management"])}
    if state["management"]:
        path = key_path_of(data_dir)
        if not path.is_file():
            policy["blocked"] = blocked or "관리 응답 키가 없습니다. 관리 화면에서 [관리 모드 켜기]를 다시 누르세요."
        else:
            policy["managementKey"] = public_jwk(release.load_private_key(path).public_key())
    return policy


def approval_policy(data_dir: Path) -> dict:
    """CLI 승인용 (서버가 꺼져 있어도 파일에서 읽음)."""
    return _policy_from(load_state_file(data_dir), data_dir, _current_revision(data_dir))


class LauncherManagement:
    def __init__(self, data_dir: Path, dist, *, clock=time.time, key_path=None, backup_root=None):
        self.data_dir = Path(data_dir)
        self.dist = dist
        self.clock = clock
        self.release_key_path = key_path
        self.backup_root = backup_root
        self.lock = threading.RLock()
        self.state = load_state_file(self.data_dir)
        self.reports: dict[str, dict] = {}
        self.sessions: dict[str, dict[str, list]] = {}
        self.order = 0
        self.seqs: dict[str, tuple[str, int]] = {}
        self.grants: dict[str, dict] = {}
        self.stream_counts: dict[str, int] = {}
        self.csrf = secrets.token_urlsafe(24)
        self.started = clock()
        self._mkey = None
        self.task = {"running": False, "log": [], "result": None, "error": None}
        # 재시작: 허가는 모두 버리고 받던 작업은 다시 순서를 기다린다.
        for item in self.state["items"]:
            if item["status"] == "granted":
                item["status"] = "queued"

    # ───────────── 저장·공통 ─────────────

    def _save(self) -> None:
        items = self.state["items"]
        if len(items) > MAX_ITEMS:
            keep = [i for i in items if i["status"] in ACTIVE]
            done = [i for i in items if i["status"] not in ACTIVE][-(MAX_ITEMS - len(keep)):]
            self.state["items"] = sorted(keep + done, key=lambda i: i["n"])
        write_json_atomic(state_path(self.data_dir), self.state)

    def required(self) -> bool:
        payload = self.dist.current()
        return bool(payload and payload.get("managementRequired"))

    def _manifest(self) -> dict:
        payload = self.dist.current()
        if not payload or not payload.get("managementRequired"):
            raise HTTPException(409, "관리 모드 배포가 승인되지 않았습니다.")
        return payload

    def _response_key(self, payload: dict):
        """승인 목록의 managementKey와 같은 관리 응답 키. 없거나 다르면 응답하지 않는다 (단독 모드로 열지 않음)."""
        path = key_path_of(self.data_dir)
        try:
            mtime = path.stat().st_mtime_ns
        except FileNotFoundError:
            raise HTTPException(503, "관리 응답 키가 없습니다. 운영자가 관리 키를 만들고 다시 승인해야 합니다.") from None
        if self._mkey is None or self._mkey[0] != mtime:
            key = release.load_private_key(path)
            self._mkey = (mtime, key, public_jwk(key.public_key())["fingerprint"])
        if self._mkey[2] != (payload.get("managementKey") or {}).get("fingerprint"):
            raise HTTPException(503, "관리 응답 키가 승인 목록과 다릅니다. 다시 승인해야 합니다.")
        return self._mkey[1]

    def _signed(self, manifest: dict, body: dict) -> dict:
        key = self._response_key(manifest)
        policy = {"revision": manifest["revision"], "policyNo": self.state["policyNo"], "phase": self.state["phase"],
                  "frozenRevision": (self.state["freeze"] or {}).get("revision")}
        raw = json.dumps({**body, "revision": manifest["revision"], "policy": policy, "serverTime": _now_iso()},
                         ensure_ascii=False, separators=(",", ":")).encode("utf-8")
        return {"payload": b64(raw), "signature": b64(release.sign(key, RESPONSE_PREFIX, raw))}

    @staticmethod
    def _envelope(body: bytes) -> tuple[bytes, bytes, dict]:
        if len(body) > MAX_BODY:
            raise HTTPException(413, "요청이 너무 큽니다.")
        try:
            doc = json.loads(body)
            raw = base64.b64decode(doc["payload"], validate=True)
            sig = base64.b64decode(doc["signature"], validate=True)
            data = json.loads(raw)
        except (ValueError, KeyError, TypeError) as e:
            raise HTTPException(400, "잘못된 요청 형식입니다.") from e
        if not isinstance(data, dict):
            raise HTTPException(400, "잘못된 요청 형식입니다.")
        return raw, sig, data

    @staticmethod
    def _check(cond, message="잘못된 값입니다."):
        if not cond:
            raise HTTPException(400, message)

    def _target_sha(self, manifest: dict, target: str) -> str | None:
        if target == "launcher":
            return manifest["launcher"]["sha256"]
        app = next((a for a in manifest["apps"] if a["id"] == target and a.get("available")), None)
        return app["sha256"] if app else None

    def _target_file(self, manifest: dict, target: str) -> tuple[str, str] | None:
        entry = manifest["launcher"] if target == "launcher" else next(
            (a for a in manifest["apps"] if a["id"] == target and a.get("available")), None)
        return tuple(entry["url"].rsplit("/", 2)[-2:]) if entry else None

    def _online(self, device_id: str) -> bool:
        r = self.reports.get(device_id)
        return r is not None and self.clock() - r["at"] < OFFLINE_AFTER

    def _expire(self) -> None:
        now = self.clock()
        for token, grant in list(self.grants.items()):
            if grant["expires"] <= now:
                del self.grants[token]
                item = self._item(grant["itemId"])
                if item and item["status"] == "granted":
                    item["status"] = "queued"

    def _item(self, item_id: str) -> dict | None:
        return next((i for i in self.state["items"] if i["itemId"] == item_id), None)

    def _release_grants(self, item_id: str) -> None:
        for token, grant in list(self.grants.items()):
            if grant["itemId"] == item_id:
                del self.grants[token]

    def _new_item(self, device_id: str, target: str, revision: int, job_id: str, origin: str) -> dict:
        self.state["itemCounter"] += 1
        item = {"itemId": "i" + secrets.token_hex(6), "jobId": job_id, "deviceId": device_id,
                "pcId": self.state["devices"][device_id]["pcId"], "target": target, "revision": revision,
                "origin": origin, "status": "queued", "n": self.state["itemCounter"], "createdAt": _now_iso(),
                "error": None, "stage": None, "received": 0, "total": 0}
        self.state["items"].append(item)
        return item

    def _active_item(self, device_id: str, target: str, revision: int) -> dict | None:
        return next((i for i in self.state["items"] if i["deviceId"] == device_id and i["target"] == target
                     and i["revision"] == revision and i["status"] in ACTIVE), None)

    def _installed(self, device_id: str, target: str) -> str | None:
        r = self.reports.get(device_id)
        if r is None:
            return None
        data = r["data"]
        if target == "launcher":
            return data.get("launcher", {}).get("sha256")
        return (data.get("apps", {}).get(target) or {}).get("sha256")

    def _queue(self, manifest: dict) -> list[dict]:
        """허가를 기다리는 자리 순서 (온라인·등록·현재 승인, 자리마다 가장 먼저 요청한 작업 하나)."""
        granted = {g["deviceId"] for g in self.grants.values()}
        heads: dict[str, dict] = {}
        for item in sorted(self.state["items"], key=lambda i: i["n"]):
            dev = item["deviceId"]
            if (item["status"] != "queued" or item["revision"] != manifest["revision"] or dev in granted
                    or dev in heads or not self._online(dev)
                    or self.state["devices"].get(dev, {}).get("status") != "approved"):
                continue
            running = self.reports[dev]["data"].get("running", [])
            if item["target"] in running:
                continue  # 실행 중인 앱은 끝날 때까지 보류
            heads[dev] = item
        return sorted(heads.values(), key=lambda i: i["n"])

    # ───────────── 등록 ─────────────

    def register(self, body: bytes) -> dict:
        raw, sig, p = self._envelope(body)
        manifest = self._manifest()
        self._check(isinstance(p.get("deviceId"), str) and DEVICE_RE.fullmatch(p["deviceId"]), "설치 ID가 잘못됐습니다.")
        self._check(_is_int(p.get("pcId")) and 1 <= p["pcId"] <= 99, "PC 번호는 1~99입니다.")
        self._check(isinstance(p.get("nonce"), str) and TOKEN_RE.fullmatch(p["nonce"]), "난수가 잘못됐습니다.")
        try:
            key = key_from_jwk(p.get("publicKey"), min_bits=3072)
        except ValueError as e:
            raise HTTPException(400, str(e)) from e
        if not release.verify(key, REGISTER_PREFIX, raw, sig):
            raise HTTPException(403, "등록 서명이 맞지 않습니다.")
        fingerprint = public_jwk(key)["fingerprint"]
        with self.lock:
            devices = self.state["devices"]
            dev = devices.get(p["deviceId"])
            now = self.clock()
            if dev is None:
                window = self.state["window"]
                in_window = window if window and window["until"] > now else None
                dev = {"pcId": p["pcId"], "publicKey": {"kty": "RSA", "n": p["publicKey"]["n"], "e": p["publicKey"]["e"]},
                       "fingerprint": fingerprint, "status": "pending", "firstSeen": _now_iso(), "firstSeenAt": now,
                       "firstWindow": in_window["id"] if in_window else None, "reRegistration": False, "approvedAt": None}
                devices[p["deviceId"]] = dev
                self._save()
            elif dev["fingerprint"] != fingerprint:
                # 같은 설치 ID에 다른 키: 설치 폴더 복제 또는 키 재생성 → 새 ID로 다시 등록하게 한다
                return self._signed(manifest, {"type": "register", "deviceId": p["deviceId"], "nonce": p["nonce"],
                                               "status": "reissue"})
            elif dev["pcId"] != p["pcId"]:
                dev.update(pcId=p["pcId"], status="pending", firstWindow=None, reRegistration=True, approvedAt=None)
                self._cancel_device_items(p["deviceId"], "번호 변경")
                self._save()
            return self._signed(manifest, {"type": "register", "deviceId": p["deviceId"], "nonce": p["nonce"],
                                           "status": dev["status"], "fingerprint": short_code(dev["fingerprint"])})

    def _cancel_device_items(self, device_id: str, reason: str) -> None:
        for item in self.state["items"]:
            if item["deviceId"] == device_id and item["status"] in ACTIVE:
                item.update(status="cancelled", error=reason)
                self._release_grants(item["itemId"])

    # ───────────── 보고 ─────────────

    def _validate_report(self, p: dict) -> None:
        c = self._check
        c(isinstance(p.get("deviceId"), str) and DEVICE_RE.fullmatch(p["deviceId"]), "설치 ID가 잘못됐습니다.")
        c(isinstance(p.get("sessionId"), str) and DEVICE_RE.fullmatch(p["sessionId"]), "세션 ID가 잘못됐습니다.")
        c(_is_int(p.get("seq")) and 0 <= p["seq"] < 2**53, "보고 순번이 잘못됐습니다.")
        c(isinstance(p.get("nonce"), str) and TOKEN_RE.fullmatch(p["nonce"]), "난수가 잘못됐습니다.")
        c(_is_int(p.get("pcId")) and 1 <= p["pcId"] <= 99, "PC 번호는 1~99입니다.")
        c(p.get("revision") is None or (_is_int(p["revision"]) and p["revision"] >= 0))
        c(_is_int(p.get("freeBytes")) and p["freeBytes"] >= 0)
        launcher = p.get("launcher")
        c(isinstance(launcher, dict) and isinstance(launcher.get("sha256"), str) and HEX64.fullmatch(launcher["sha256"]))
        apps = p.get("apps")
        c(isinstance(apps, dict) and len(apps) <= 8)
        for app_id, app in apps.items():
            c(isinstance(app_id, str) and re.fullmatch(r"^[a-z]{1,16}$", app_id) and isinstance(app, dict))
            c(app.get("sha256") is None or (isinstance(app["sha256"], str) and HEX64.fullmatch(app["sha256"])))
            c(app.get("version") is None or (isinstance(app["version"], str) and len(app["version"]) <= 32))
            c(app.get("run", "none") in RUN_STATES)
        running = p.get("running", [])
        c(isinstance(running, list) and len(running) <= 8 and all(isinstance(r, str) and len(r) <= 16 for r in running))
        job = p.get("job")
        if job is not None:
            c(isinstance(job, dict) and isinstance(job.get("itemId"), str) and len(job["itemId"]) <= 32)
            c(job.get("stage") in STAGES)
            c(_is_int(job.get("received", 0)) and _is_int(job.get("total", 0)))
            c(job.get("error") is None or (isinstance(job["error"], str) and ERROR_RE.fullmatch(job["error"])))
        requests = p.get("requests", [])
        c(isinstance(requests, list) and len(requests) <= 16)
        for r in requests:
            c(isinstance(r, dict) and isinstance(r.get("requestId"), str) and TOKEN_RE.fullmatch(r["requestId"]))
            c(r.get("action") in ("start", "cancel") and isinstance(r.get("appId"), str) and len(r["appId"]) <= 16)
            c(_is_int(r.get("revision")))
        c(isinstance(p.get("gameHttps", False), bool))

    def report(self, body: bytes) -> dict:
        raw, sig, p = self._envelope(body)
        manifest = self._manifest()
        self._validate_report(p)
        device_id = p["deviceId"]
        with self.lock:
            dev = self.state["devices"].get(device_id)
            if dev is None:
                return self._signed(manifest, {"type": "report", "deviceId": device_id, "nonce": p["nonce"], "status": "unregistered"})
            if not release.verify(key_from_jwk(dev["publicKey"]), REPORT_PREFIX, raw, sig):
                raise HTTPException(403, "보고 서명이 맞지 않습니다.")
            last = self.seqs.get(device_id)
            if last and last[0] == p["sessionId"] and p["seq"] <= last[1]:
                raise HTTPException(409, "이미 받은 보고입니다.")
            now = self.clock()
            self.order += 1
            sessions = self.sessions.setdefault(device_id, {})
            mine = sessions.setdefault(p["sessionId"], [self.order, self.order, now])
            mine[1:] = [self.order, now]
            # 먼저 시작한 다른 세션이 내 세션이 시작된 뒤에도 계속 보고하면 설치 폴더 복제 (재시작은 이전 세션이 멈춤)
            if any(o[0] < mine[0] and o[1] > mine[0] and now - o[2] < CLONE_WINDOW
                   for s, o in sessions.items() if s != p["sessionId"]):
                return self._signed(manifest, {"type": "report", "deviceId": device_id, "nonce": p["nonce"], "status": "reissue"})
            self.seqs[device_id] = (p["sessionId"], p["seq"])
            if dev["status"] != "approved" or dev["pcId"] != p["pcId"]:
                return self._signed(manifest, {"type": "report", "deviceId": device_id, "nonce": p["nonce"],
                                               "status": "pending" if dev["pcId"] == p["pcId"] else "register",
                                               "fingerprint": short_code(dev["fingerprint"])})
            self.reports[device_id] = {"at": now, "data": p}
            changed = self._apply_job(device_id, p, manifest)
            changed |= self._settle(device_id, manifest)
            results, req_changed = self._apply_requests(device_id, p, manifest)
            changed |= req_changed
            self._expire()
            grant = self._grant(device_id, manifest)
            records = self.state["requests"].get(device_id, {})
            for result in results:  # 허가 뒤 상태로 회신
                rec = records.get(result["requestId"])
                item = self._item(rec.get("itemId") or "") if rec else None
                if rec and rec["status"] in ACTIVE and item and item["status"] in ACTIVE and result["status"] != "rejected":
                    rec["status"] = result["status"] = item["status"]
            if changed:
                self._save()
            queue = self._queue(manifest)
            items = []
            for item in self.state["items"]:
                if item["deviceId"] == device_id and item["status"] in ACTIVE and item["revision"] == manifest["revision"]:
                    pos = next((k for k, q in enumerate(queue) if q["itemId"] == item["itemId"]), None)
                    items.append({"itemId": item["itemId"], "jobId": item["jobId"], "target": item["target"],
                                  "status": item["status"], "origin": item["origin"], "queuePosition": pos})
            return self._signed(manifest, {"type": "report", "deviceId": device_id, "nonce": p["nonce"], "status": "approved",
                                           "items": items, "grant": grant, "requests": results})

    def _apply_job(self, device_id: str, p: dict, manifest: dict) -> bool:
        job = p.get("job")
        if not job:
            return False
        item = self._item(job["itemId"])
        if item is None or item["deviceId"] != device_id or item["status"] not in ACTIVE:
            return False
        item.update(stage=job["stage"], received=job.get("received", 0), total=job.get("total", 0))
        if job["stage"] == "failed":
            item.update(status="failed", error=job.get("error") or "unknown")
            self._release_grants(item["itemId"])
            return True
        for grant in self.grants.values():  # 보고가 오는 동안 허가 유지
            if grant["itemId"] == item["itemId"]:
                grant["expires"] = self.clock() + GRANT_TTL
        if job["stage"] in ("verify", "install", "done"):
            self._release_grants(item["itemId"])  # 전송이 끝났으니 다음 자리에 넘긴다
        return False

    def _settle(self, device_id: str, manifest: dict) -> bool:
        """보고한 설치 해시가 목표와 같으면 작업 완료."""
        changed = False
        for item in self.state["items"]:
            if item["deviceId"] != device_id or item["status"] not in ACTIVE:
                continue
            if item["revision"] != manifest["revision"]:
                item.update(status="stale")
                self._release_grants(item["itemId"])
                changed = True
            elif self._installed(device_id, item["target"]) == self._target_sha(manifest, item["target"]):
                item.update(status="done", stage="done")
                self._release_grants(item["itemId"])
                changed = True
        if changed:
            for rec in self.state["requests"].get(device_id, {}).values():
                item = self._item(rec.get("itemId") or "")
                if rec["status"] in ("queued", "granted") and item and item["status"] in ("done", "stale", "failed", "cancelled"):
                    rec["status"] = "completed" if item["status"] == "done" else "rejected"
        return changed

    def _apply_requests(self, device_id: str, p: dict, manifest: dict) -> tuple[list[dict], bool]:
        records = self.state["requests"].setdefault(device_id, {})
        results, changed = [], False
        for r in p.get("requests", []):
            rec = records.get(r["requestId"])
            if rec and (rec["appId"] != r["appId"] or rec["revision"] != r["revision"]):
                results.append({"requestId": r["requestId"], "status": "rejected", "jobId": None, "reason": "reused"})
                continue
            if r["action"] == "cancel":
                if rec is None:  # 시작보다 먼저 온 취소도 기록: 뒤늦은 시작으로 되살리지 않는다
                    rec = records[r["requestId"]] = {"appId": r["appId"], "revision": r["revision"], "status": "cancelled",
                                                     "jobId": None, "itemId": None, "at": _now_iso()}
                    changed = True
                elif rec["status"] in ("queued", "granted"):
                    item = self._item(rec.get("itemId") or "")
                    if item and item["origin"] == "student" and item["status"] in ACTIVE:
                        item.update(status="cancelled", error="student_cancel")
                        self._release_grants(item["itemId"])
                    rec["status"] = "cancelled"
                    changed = True
            elif rec is None:
                rec = records[r["requestId"]] = {"appId": r["appId"], "revision": r["revision"], "status": "rejected",
                                                 "jobId": None, "itemId": None, "at": _now_iso()}
                changed = True
                target_sha = self._target_sha(manifest, r["appId"])
                if r["revision"] != manifest["revision"] or target_sha is None:
                    rec["reason"] = "revision"
                elif r["appId"] not in PHASES[self.state["phase"]][1]:
                    rec["reason"] = "phase"
                elif self._installed(device_id, r["appId"]) == target_sha:
                    rec["status"] = "completed"
                else:
                    item = self._active_item(device_id, r["appId"], manifest["revision"])
                    if item is None:
                        item = self._new_item(device_id, r["appId"], manifest["revision"], "req-" + secrets.token_hex(4), "student")
                    rec.update(status="queued", jobId=item["jobId"], itemId=item["itemId"])
            if rec["status"] in ("queued", "granted"):
                item = self._item(rec.get("itemId") or "")
                rec["status"] = item["status"] if item and item["status"] in ACTIVE else rec["status"]
            if len(records) > 64:
                for old in list(records)[:-64]:
                    del records[old]
            results.append({"requestId": r["requestId"], "status": rec["status"], "jobId": rec.get("jobId"),
                            "reason": rec.get("reason")})
        return results, changed

    def _grant(self, device_id: str, manifest: dict) -> dict | None:
        now = self.clock()
        mine = next((g for g in self.grants.values() if g["deviceId"] == device_id), None)
        if mine is None:
            queue = self._queue(manifest)
            free = self.state["concurrency"] - len(self.grants)
            head = next((q for k, q in enumerate(queue) if k < free and q["deviceId"] == device_id), None)
            if head is None:
                return None
            target = self._target_file(manifest, head["target"])
            if target is None:
                head.update(status="stale")
                return None
            token = secrets.token_urlsafe(18)
            mine = self.grants[token] = {"token": token, "itemId": head["itemId"], "deviceId": device_id,
                                         "releaseId": target[0], "file": target[1], "expires": now + GRANT_TTL}
            head["status"] = "granted"
        item = self._item(mine["itemId"])
        return {"itemId": mine["itemId"], "jobId": item["jobId"], "target": item["target"], "token": mine["token"],
                "url": f"/download/launcher/{mine['releaseId']}/{mine['file']}?device={device_id}&grant={mine['token']}"}

    def open_stream(self, device_id: str, token: str, release_id: str, name: str) -> str:
        """관리 모드 파일 다운로드: 유효한 허가 + 동시 전송 수 상한. 허가가 만료되면 끊긴 전송도 세지 않는다."""
        with self.lock:
            self._expire()
            grant = self.grants.get(token or "")
            if (grant is None or grant["deviceId"] != device_id or grant["releaseId"] != release_id
                    or grant["file"] != name):
                raise HTTPException(403, "다운로드 허가가 없습니다.")
            self.stream_counts = {t: c for t, c in self.stream_counts.items() if t in self.grants and c > 0}
            if sum(self.stream_counts.values()) >= self.state["concurrency"]:
                raise HTTPException(429, "동시 다운로드가 가득 찼습니다.")
            self.stream_counts[token] = self.stream_counts.get(token, 0) + 1
            return token

    def close_stream(self, token: str) -> None:
        with self.lock:
            if self.stream_counts.get(token, 0) > 0:
                self.stream_counts[token] -= 1

    # ───────────── 운영자 화면 ─────────────

    def policy_locked(self) -> dict:
        payload = self.dist.current()
        return _policy_from(self.state, self.data_dir, payload["revision"] if payload else None)

    def _device_rows(self) -> dict[int, list[tuple[str, dict]]]:
        rows: dict[int, list[tuple[str, dict]]] = {}
        for device_id, dev in self.state["devices"].items():
            rows.setdefault(dev["pcId"], []).append((device_id, dev))
        return rows

    def status(self) -> dict:
        with self.lock:
            self._expire()
            manifest = self.dist.current()
            record = self.dist.current_record()
            now = self.clock()
            by_pc = self._device_rows()
            targets = set(self.state["targets"])
            queue = self._queue(manifest) if manifest else []
            rows = []
            summary = {"targets": len(targets), "connected": 0, "installMatch": 0, "runVerified": 0, "failed": 0, "offline": 0}
            apps = [a for a in (manifest or {}).get("apps", []) if a.get("available")]
            game = next((a for a in apps if a["id"] == "game"), None)
            for pc in sorted(targets | set(by_pc)):
                devs = by_pc.get(pc, [])
                approved = [(d, v) for d, v in devs if v["status"] == "approved"]
                primary = max(approved, key=lambda dv: self.reports.get(dv[0], {}).get("at", 0), default=None)
                device_id = primary[0] if primary else None
                report = self.reports.get(device_id) if device_id else None
                online = bool(device_id and self._online(device_id))
                items = [i for i in self.state["items"] if i["deviceId"] == device_id and manifest
                         and i["revision"] == manifest["revision"]] if device_id else []
                failed = [i for i in items if i["status"] == "failed"]
                data = report["data"] if report else {}
                row = {"pcId": pc, "inTargets": pc in targets, "duplicate": len(devs) > 1, "online": online,
                       "lastReport": round(now - report["at"]) if report else None, "freeBytes": data.get("freeBytes"),
                       "running": data.get("running", []), "gameHttps": data.get("gameHttps", False),
                       "devices": [{"deviceId": d, "short": d[:8], "status": v["status"], "fingerprint": short_code(v["fingerprint"]),
                                    "firstSeen": v["firstSeen"], "inWindow": bool(v["firstWindow"]),
                                    "reRegistration": v["reRegistration"]} for d, v in devs],
                       "launcher": None, "apps": {}, "errors": [{"target": i["target"], "error": i["error"], "jobId": i["jobId"]}
                                                               for i in failed]}
                if manifest and report:
                    row["launcher"] = data["launcher"]["sha256"] == manifest["launcher"]["sha256"]
                match = bool(manifest and report and row["launcher"]) and len(approved) == 1
                run_ok = match
                for app in apps:
                    info = (data.get("apps") or {}).get(app["id"]) or {}
                    active = next((i for i in items if i["target"] == app["id"] and i["status"] in ACTIVE), None)
                    same = info.get("sha256") == app["sha256"]
                    cell = {"match": same, "installed": info.get("version"), "target": app["version"],
                            "run": info.get("run", "none"), "progress": None, "queue": None, "state": None}
                    if active:
                        cell["state"] = active["status"]
                        if active["total"]:
                            cell["progress"] = int(100 * active["received"] / max(1, active["total"]))
                        cell["queue"] = next((k for k, q in enumerate(queue) if q["itemId"] == active["itemId"]), None)
                    row["apps"][app["id"]] = cell
                    match &= same
                    run_ok &= same and info.get("run") == "verified"
                blocked = bool(game and row["gameHttps"])
                ready = match and online and not failed and not blocked
                row["ready"] = ready
                row["runVerified"] = ready and run_ok
                conn = self.state["connectivity"].get(str(pc))
                row["game"] = conn["state"] if conn and game and conn.get("gameSha") == game["sha256"] else "unknown"
                row["stateText"] = self._state_text(row, devs, approved, items, apps)
                rows.append(row)
                if pc in targets:
                    summary["connected"] += online
                    summary["offline"] += not online
                    summary["installMatch"] += ready
                    summary["runVerified"] += row["runVerified"]
                    summary["failed"] += bool(failed)
            window = self.state["window"]
            return {
                "csrf": self.csrf, "summary": summary, "rows": rows,
                "settings": {k: self.state[k] for k in ("targets", "concurrency", "phase", "freeze", "management", "policyNo")},
                "phases": {k: v[0] for k, v in PHASES.items()},
                "window": {"id": window["id"], "remaining": round(window["until"] - now)} if window and window["until"] > now else None,
                "approved": {"revision": manifest["revision"], "releaseId": manifest["releaseId"],
                             "managementRequired": manifest["managementRequired"],
                             "launcherSha256": manifest["launcher"]["sha256"], "installCode": record["installCode"],
                             "apps": [{"id": a["id"], "name": a["name"], "version": a.get("version"), "available": a.get("available")}
                                      for a in manifest["apps"]]} if manifest else None,
                "managementKey": self._key_state(manifest),
                "candidates": release.list_releases(release.launcher_root(self.data_dir))[:10],
                "history": release.history(release.launcher_root(self.data_dir))[:10],
                "jobs": self._job_rows(manifest), "task": self.task, "grants": len(self.grants), "streams": sum(self.stream_counts.values()),
                "policy": self.policy_locked(), "sinceStart": round(now - self.started),
            }

    def _key_state(self, manifest) -> str:
        path = key_path_of(self.data_dir)
        if not path.is_file():
            return "없음"
        fp = public_jwk(release.load_private_key(path).public_key())["fingerprint"]
        if manifest and manifest.get("managementRequired"):
            return "승인 목록과 일치" if (manifest.get("managementKey") or {}).get("fingerprint") == fp else "승인 목록과 다름 — 다시 승인"
        return "준비됨 (승인 전)"

    def _job_rows(self, manifest) -> list[dict]:
        rows = []
        for job_id, job in sorted(self.state["jobs"].items(), key=lambda kv: kv[1]["createdAt"], reverse=True)[:10]:
            items = [i for i in self.state["items"] if i["jobId"] == job_id]
            counts: dict[str, int] = {}
            for i in items:
                counts[i["status"]] = counts.get(i["status"], 0) + 1
            rows.append({"jobId": job_id, "kind": job["kind"], "revision": job["revision"], "createdAt": job["createdAt"],
                         "pcIds": job["pcIds"], "counts": counts})
        return rows

    @staticmethod
    def _state_text(row, devs, approved, items, apps) -> str:
        if not devs:
            return "미접속 (기록 없음)"
        if len(devs) > 1:
            return "번호 중복 — 확인 필요"
        if not approved:
            return "등록 대기"
        if not row["online"]:
            return "미접속"
        if row["launcher"] is False:
            return "런처 업데이트 필요"
        active = [i for i in items if i["status"] in ACTIVE]
        names = {a["id"]: a["name"] for a in apps}
        names["launcher"] = "런처"
        if active:
            i = active[0]
            if i["status"] == "granted":
                return f"{names.get(i['target'], i['target'])} 업데이트 중"
            if i["target"] in row["running"]:
                return f"{names.get(i['target'], i['target'])} 실행 중 — 업데이트 보류"
            return f"{names.get(i['target'], i['target'])} 순서 대기"
        failed = [i for i in items if i["status"] == "failed"]
        if failed:
            return f"실패: {failed[-1]['error']}"
        if row["gameHttps"] and "game" in names:
            return "게임 주소 확인 필요"
        if row["running"]:
            return f"{', '.join(names.get(r, r) for r in row['running'])} 실행 중"
        if row["ready"] and not row["runVerified"]:
            return "설치 완료·실행 미확인"
        return "준비 완료" if row["ready"] else "목표 버전과 다름"

    def check_csrf(self, token: str) -> None:
        if not secrets.compare_digest(token or "", self.csrf):
            raise HTTPException(403, "요청 위조 방지 토큰이 맞지 않습니다. 화면을 새로 고치세요.")

    def action(self, body: dict) -> dict:
        name = body.get("action")
        handler = getattr(self, f"_act_{name}", None) if isinstance(name, str) and name.isidentifier() else None
        if handler is None:
            raise HTTPException(400, f"모르는 작업입니다: {name!r}")
        with self.lock:
            try:
                result = handler(body) or {}
            except ReleaseError as e:
                raise HTTPException(409, str(e)) from e
            self._save()
            return {"ok": True, **result}

    def _pc_list(self, value) -> list[int]:
        self._check(isinstance(value, list) and len(value) <= 99 and all(_is_int(v) and 1 <= v <= 99 for v in value),
                    "PC 번호 목록은 1~99 정수입니다.")
        return sorted(set(value))

    # 배포 준비·승인 (042 로직 그대로)
    def _act_prepare(self, body):
        if self.task["running"]:
            raise HTTPException(409, "배포 준비가 이미 진행 중입니다.")
        exclude = [x for x in body.get("exclude", []) if isinstance(x, str)]
        notes = str(body.get("notes", ""))[:500]
        apps_from = body.get("appsFrom") or None
        self.task = {"running": True, "log": [], "result": None, "error": None}

        def run():
            try:
                result = release.prepare(self.data_dir, notes=notes, exclude=exclude, apps_from=apps_from,
                                         key_path=self.release_key_path, log=self.task["log"].append, **self.build_dirs)
                self.task["result"] = result["releaseId"]
            except (ReleaseError, OSError) as e:
                self.task["error"] = str(e)
            finally:
                self.task["running"] = False
        threading.Thread(target=run, daemon=True).start()
        return {"started": True}

    build_dirs: dict = {}

    def _act_approve(self, body):
        rid = body.get("releaseId")
        self._check(isinstance(rid, str), "후보 ID가 필요합니다.")
        code = body.get("adminCode") or None
        return release.approve(self.data_dir, rid, key_path=self.release_key_path, admin_code=code,
                               policy=self.policy_locked(), backup_root=self.backup_root, log=lambda _m: None)

    def _act_enable_management(self, body):
        path = key_path_of(self.data_dir)
        if not path.exists():
            release.write_private_key(path, release.rsa.generate_private_key(public_exponent=65537, key_size=release.KEY_BITS))
        self.state["management"] = True
        self.state["policyNo"] += 1
        return {"message": "관리 응답 키를 준비했습니다. 관리 지원 런처가 든 후보를 [배포 승인]하면 관리 모드가 시작됩니다."}

    def _act_rotate_key(self, body):
        if self.state.get("freeze"):
            raise HTTPException(409, "행사 버전 고정 중에는 키를 바꿀 수 없습니다.")
        path = key_path_of(self.data_dir)
        if path.exists():
            path.replace(path.with_name(f"management-key.{datetime.now():%Y%m%d%H%M%S}.old"))
        release.write_private_key(path, release.rsa.generate_private_key(public_exponent=65537, key_size=release.KEY_BITS))
        self._mkey = None
        self.grants.clear()
        return {"message": "관리 응답 키를 새로 만들었습니다. 다시 승인하기 전까지 관리 응답이 멈춥니다."}

    def _act_disable_management(self, body):
        self.state["management"] = False
        self.state["policyNo"] += 1
        return {"message": "관리 끄기를 준비했습니다. 새 후보를 [배포 승인]하면 단독 모드로 돌아갑니다."}

    def _act_set_targets(self, body):
        targets = self._pc_list(body.get("pcIds"))
        self._check(targets, "대상이 비었습니다.")
        self.state["targets"] = targets

    def _act_set_concurrency(self, body):
        n = body.get("value")
        self._check(_is_int(n) and 1 <= n <= 20, "동시 다운로드는 1~20대입니다.")
        self.state["concurrency"] = n

    def _act_open_window(self, body):
        window = self.state["window"]
        now = self.clock()
        if window and window["until"] > now:
            window["until"] = now + WINDOW_SECONDS  # 연장은 같은 창 ID
        else:
            self.state["window"] = {"id": "w" + secrets.token_hex(4), "until": now + WINDOW_SECONDS}

    def _act_close_window(self, body):
        self.state["window"] = None

    def _act_approve_window(self, body):
        window = self.state["window"]
        if not window or window["until"] <= self.clock():
            raise HTTPException(409, "등록 창이 열려 있지 않습니다.")
        by_pc = self._device_rows()
        approved = []
        for device_id, dev in self.state["devices"].items():
            if (dev["status"] == "pending" and dev["firstWindow"] == window["id"] and not dev["reRegistration"]
                    and dev["pcId"] in self.state["targets"] and len(by_pc.get(dev["pcId"], [])) == 1):
                dev.update(status="approved", approvedAt=_now_iso())
                approved.append(dev["pcId"])
        return {"approved": sorted(approved)}

    def _act_approve_device(self, body):
        dev = self.state["devices"].get(body.get("deviceId"))
        if dev is None:
            raise HTTPException(404, "등록 신청이 없습니다.")
        others = [d for d, v in self.state["devices"].items() if v["pcId"] == dev["pcId"] and d != body["deviceId"]
                  and v["status"] == "approved"]
        if others and not body.get("replace"):
            raise HTTPException(409, f"{dev['pcId']}번에 이미 승인된 기기가 있습니다. 기존 연결을 먼저 해제하세요.")
        dev.update(status="approved", approvedAt=_now_iso(), reRegistration=False)

    def _act_revoke_device(self, body):
        device_id = body.get("deviceId")
        if self.state["devices"].pop(device_id, None) is None:
            raise HTTPException(404, "기기가 없습니다.")
        self._cancel_device_items(device_id, "연결 해제")
        self.reports.pop(device_id, None)
        self.state["requests"].pop(device_id, None)

    def _plan(self, pc_ids: list[int]) -> dict:
        manifest = self._manifest()
        by_pc = self._device_rows()
        plan = {"revision": manifest["revision"], "items": [], "bytes": 0, "offline": [], "check": [], "upToDate": []}
        sizes = {"launcher": manifest["launcher"]["bytes"], **{a["id"]: a["bytes"] for a in manifest["apps"] if a.get("available")}}
        for pc in pc_ids:
            devs = by_pc.get(pc, [])
            if len(devs) != 1 or devs[0][1]["status"] != "approved":
                plan["check"].append(pc)
                continue
            device_id = devs[0][0]
            if not self._online(device_id):
                plan["offline"].append(pc)
            todo = [t for t in sizes if self._installed(device_id, t) != self._target_sha(manifest, t)
                    and not self._active_item(device_id, t, manifest["revision"])]
            if not todo:
                plan["upToDate"].append(pc)
            for t in todo:
                plan["items"].append((device_id, t))
                plan["bytes"] += sizes[t]
        return plan

    def _act_preview_update(self, body):
        plan = self._plan(self._pc_list(body.get("pcIds", self.state["targets"])))
        return {"revision": plan["revision"], "count": len(plan["items"]), "bytes": plan["bytes"],
                "offline": plan["offline"], "check": plan["check"], "upToDate": plan["upToDate"]}

    def _act_update(self, body):
        pc_ids = self._pc_list(body.get("pcIds", self.state["targets"]))
        plan = self._plan(pc_ids)
        if not plan["items"]:
            return {"jobId": None, "count": 0}
        job_id = "j" + secrets.token_hex(4)
        self.state["jobs"][job_id] = {"kind": "update", "revision": plan["revision"], "createdAt": _now_iso(), "pcIds": pc_ids}
        for device_id, target in plan["items"]:
            self._new_item(device_id, target, plan["revision"], job_id, "operator")
        return {"jobId": job_id, "count": len(plan["items"])}

    def _act_retry(self, body):
        """실패한 대상만 다시 (취소 건·번호가 바뀐 기기 제외)."""
        manifest = self._manifest()
        job_id = body.get("jobId")
        count = 0
        for item in self.state["items"]:
            dev = self.state["devices"].get(item["deviceId"])
            if (item["status"] == "failed" and (job_id is None or item["jobId"] == job_id) and dev
                    and dev["pcId"] == item["pcId"] and item["revision"] == manifest["revision"]
                    and not self._active_item(item["deviceId"], item["target"], item["revision"])):
                self.state["itemCounter"] += 1
                item.update(status="queued", error=None, stage=None, received=0, total=0, n=self.state["itemCounter"])
                count += 1
        return {"count": count}

    def _act_cancel_job(self, body):
        job_id = body.get("jobId")
        count = 0
        for item in self.state["items"]:
            if item["jobId"] == job_id and item["status"] in ACTIVE:
                item.update(status="cancelled", error="operator_cancel")
                self._release_grants(item["itemId"])
                count += 1
        return {"count": count}

    def _act_freeze(self, body):
        manifest = self._manifest() if self.state["management"] else self.dist.current()
        if manifest is None:
            raise HTTPException(409, "승인된 배포가 없습니다.")
        self.state["freeze"] = {"revision": manifest["revision"], "at": _now_iso()}
        self.state["policyNo"] += 1

    def _act_unfreeze(self, body):
        self._check(body.get("confirm") == "고정 해제", "확인 문구가 필요합니다.")
        self.state["freeze"] = None
        self.state["policyNo"] += 1

    def _act_set_phase(self, body):
        self._check(body.get("phase") in PHASES, "모르는 단계입니다.")
        if self.state["phase"] != body["phase"]:
            self.state["phase"] = body["phase"]
            self.state["policyNo"] += 1

    def _act_connectivity(self, body):
        pc = body.get("pcId")
        self._check(_is_int(pc) and 1 <= pc <= 99 and body.get("state") in ("ok", "fail", "unknown"))
        manifest = self.dist.current() or {"apps": []}
        game = next((a for a in manifest["apps"] if a["id"] == "game" and a.get("available")), None)
        if body["state"] == "unknown" or game is None:
            self.state["connectivity"].pop(str(pc), None)
        else:
            self.state["connectivity"][str(pc)] = {"state": body["state"], "gameSha": game["sha256"], "at": _now_iso()}
