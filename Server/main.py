"""원주시 직업체험 VR - 로컬 업로드 서버.

학생 PC의 색칠 앱이 캐릭터(PNG + JSON)를, iPad가 스캔 파일을 올리고, Quest 앱이 같은 Wi-Fi에서 받아 갑니다.
인터넷 연결 없이 운영 PC 한 대에서 실행합니다. 데이터 규약: Contract/CONTRACT.md

    uv run main.py --port 8081 [--blender <blender.exe 경로>]

API (규약)
    POST /api/character              multipart: id, json(문자열), file(PNG 1024 또는 2048)
    GET  /api/characters             캐릭터 목록 (id, name, version, png, json URL)
    GET  /characters/{id}.png|.json  최신 파일
    POST /api/scans                  multipart: name(1~12자), file(.usdz .glb .obj .fbx 등) → 변환 작업
    GET  /api/scans/jobs/{jobId}     변환 작업 상태 (queued, converting, done, failed)
    GET  /api/scans                  공유 스캔 목록, max, canManage
    DELETE /api/scans/{itemId}       서버 PC에서 스캔 삭제
    GET  /scans/{file}.glb|.png      스캔 GLB·썸네일
    GET  /scan                       iPad용 스캔 업로드 페이지
    GET  /api/health                 연결 확인
    GET  /api/points/{id}            코인 {id, base, earned, total} (색칠 앱이 5초마다)
    POST /api/points                 서버 PC만: 코인 적립 JSON {"items": [{"id", "add" 1~500, "reason"}]}
    POST /api/points/reset           서버 PC만: 모든 적립 코인 지우기
    POST /api/logs                   기기 로그 수집 (JSON, 최대 256KB/200개)
    GET  /api/logs                   기기 로그 파일 목록
    GET /api/photos/session          촬영 조 조회
    POST /api/photos                 손 카메라 JPEG + sessionId + characterId + device
    GET /api/photos                  관제 전용 전체 목록
    GET /photos/view                 사진 카드 수령 페이지 (열람 코드는 URL 프래그먼트)
    GET/POST /photos/cards           관제 전용 카드 발급·인쇄·전환·종료
    GET  /download                   학생 PC용 런처·색칠 앱·게임 받기 페이지
    GET  /api/paintapp               색칠 앱 빌드 정보 (available, version, sizeMB, builtAt)
    GET  /download/PaintApp_{n}.zip  PC 번호 n용 색칠 앱 (config.json에 serverUrl·studentId가 들어 있음)
    GET  /download/PaintApp_base.zip 자동 업데이트용 공용 색칠 앱 (PC별 파일 없음, version.txt = /api/paintapp version)
    GET  /api/gameclient             게임(데스크톱 클라이언트) 빌드 정보 (available, sizeMB, builtAt)
    GET  /download/GameClient_{n}.zip  PC 번호 n용 게임 (게임_시작.bat에 서버 주소·-characterId n)
    GET  /api/launcher               학생 PC 런처 승인 목록 (서명, 지시서 042). 승인 전 404
    GET  /download/launcher/{releaseId}/{file}  승인 이력의 묶음 파일 (관리 모드는 다운로드 허가 필요)
    GET  /download/Launcher_{n}.zip  처음 설치용 런처 (EXE + launcher.json)
    GET  /download/PaintWorldLauncher_{n}.exe  설치 마법사로 쓰는 승인된 런처 EXE (번호는 파일 이름)
    POST /api/launcher/register|report  관리 모드 런처 등록·상태 보고 (지시서 043, 기기 키 서명)
    GET  /launcher/manage            서버 PC 전용 학생 PC 관리 화면

이전 API (색칠 앱을 /api/character로 옮기면 제거)
    POST /api/texture, GET /textures/{studentId}.png, GET /api/players
"""

from __future__ import annotations

import argparse
import json
import logging
import os
import struct
import threading
import time
from datetime import datetime, timezone
from pathlib import Path
from typing import Annotated

from fastapi import FastAPI, File, Form, HTTPException, Path as PathParam, Query, Request, UploadFile
from fastapi.concurrency import run_in_threadpool
from fastapi.responses import FileResponse, HTMLResponse, JSONResponse, Response, StreamingResponse

import contract
import photo_pages
from photo_sessions import GROUPS, PhotoSessions
from launcher_dist import LauncherDist
from launcher_management import LauncherManagement
from launcher_release import DEFAULT_LAUNCHER_DIR
from logs import DeviceLogs, MAX_BODY
from paintapp_dist import GameClientDist, PaintAppDist
from photos import MAX_PHOTO, PhotoStore
from points import PointsStore
from scans import (MAX_LIBRARY, MAX_PHOTO_BYTES, SCAN_EXTENSIONS, Converter, LibraryFullError,
                   ScanJobs, WorkerClient, WorkerUnavailableError, blender_converter, find_blender)
from storage import CharacterStore, ScanStore

TEXTURE_SIZE = 1024
MAX_UPLOAD_BYTES = 8 * 1024 * 1024
MAX_CHARACTER_PNG_BYTES = 16 * 1024 * 1024
MAX_SCAN_UPLOAD_BYTES = 200 * 1024 * 1024
DEFAULT_ITEM_IDS = Path(__file__).resolve().parents[1] / "Contract" / "item_ids.json"
STATIC_DIR = Path(__file__).parent / "static"
DEFAULT_PAINTAPP_DIR = Path(__file__).resolve().parents[1] / "Builds" / "PaintApp"
# 두 저장소를 나란히 둔다: <폴더>/3D_Paninting/Server, <폴더>/PaintWorld/Builds/WindowsClient (지시서 022)
DEFAULT_GAMECLIENT_DIR = Path(__file__).resolve().parents[2] / "PaintWorld" / "Builds" / "WindowsClient"
MAX_PC_ID = 99
MAX_POINTS_ADD = 500
MAX_POINTS_ITEMS = 100
HEADER_ISSUES = {contract.BAD_ID, contract.BAD_NAME, contract.BAD_TEXTURE}
ID_PATTERN = r"^[A-Za-z0-9_-]{1,32}$"
PNG_SIGNATURE = b"\x89PNG\r\n\x1a\n"

log = logging.getLogger("paint-server")


def read_png_size(data: bytes) -> tuple[int, int] | None:
    """PNG 헤더(IHDR)에서 가로·세로를 읽습니다. PNG가 아니면 None."""
    if len(data) < 24 or not data.startswith(PNG_SIGNATURE) or data[12:16] != b"IHDR":
        return None
    return struct.unpack(">II", data[16:24])


class PlayerStore:
    """학생별 최신 텍스처와 매니페스트(players.json)를 관리합니다.

    텍스처는 업로드마다 새 파일(textures/{studentId}/{version}.png)로 저장합니다.
    Windows에서는 다운로드 중인 파일을 덮어쓸 수 없기 때문입니다.
    """

    def __init__(self, data_dir: Path):
        self.data_dir = data_dir
        self.textures_dir = data_dir / "textures"
        self.manifest_path = data_dir / "players.json"
        self.lock = threading.Lock()
        self.textures_dir.mkdir(parents=True, exist_ok=True)
        self.players: dict[str, dict] = self._load()
        self._cleanup_old_versions()

    def _load(self) -> dict[str, dict]:
        if not self.manifest_path.exists():
            return {}
        with self.manifest_path.open(encoding="utf-8") as f:
            return {p["studentId"]: p for p in json.load(f)["players"]}

    def _save(self) -> None:
        tmp = self.manifest_path.with_suffix(".json.tmp")
        with tmp.open("w", encoding="utf-8") as f:
            json.dump({"players": self.list()}, f, ensure_ascii=False, indent=2)
        os.replace(tmp, self.manifest_path)

    def _cleanup_old_versions(self, student_id: str | None = None) -> None:
        ids = [student_id] if student_id else list(self.players)
        for sid in ids:
            current = f"{self.players[sid]['version']}.png"
            for f in (self.textures_dir / sid).glob("*.png"):
                if f.name != current:
                    try:
                        f.unlink()
                    except OSError:
                        pass  # 다운로드 중이면 다음 정리 때 지움

    def texture_path(self, student_id: str) -> Path | None:
        player = self.players.get(student_id)
        if player is None:
            return None
        return self.textures_dir / student_id / f"{player['version']}.png"

    def read_texture(self, student_id: str, attempts: int = 3) -> bytes | None:
        """최신 텍스처를 읽습니다. 경로를 받은 직후 새 업로드가 이전 파일을 지웠으면 새 경로로 다시 읽습니다."""
        for _ in range(attempts):
            path = self.texture_path(student_id)
            if path is None:
                return None
            try:
                return path.read_bytes()
            except FileNotFoundError:
                continue
        return None

    def list(self) -> list[dict]:
        return sorted(self.players.values(), key=lambda p: (len(p["studentId"]), p["studentId"]))

    def save_texture(self, student_id: str, character_id: str, png: bytes) -> dict:
        with self.lock:
            previous = self.players.get(student_id)
            version = previous["version"] + 1 if previous else 1
            folder = self.textures_dir / student_id
            folder.mkdir(exist_ok=True)
            (folder / f"{version}.png").write_bytes(png)

            player = {
                "studentId": student_id,
                "characterId": character_id,
                "version": version,
                "textureUrl": f"/textures/{student_id}.png?v={version}",
                "updatedAt": datetime.now(timezone.utc).isoformat(timespec="seconds"),
            }
            self.players[student_id] = player
            self._save()
            self._cleanup_old_versions(student_id)
            return player


def _is_int(value) -> bool:
    return isinstance(value, int) and not isinstance(value, bool)


def create_app(data_dir: Path, converter: Converter | None = None, item_ids_path: Path = DEFAULT_ITEM_IDS,
               paintapp_dir: Path = DEFAULT_PAINTAPP_DIR, *, worker=None, clock=time.monotonic,
               gameclient_dir: Path = DEFAULT_GAMECLIENT_DIR, launcher_dir: Path = DEFAULT_LAUNCHER_DIR,
               launcher_key: Path | None = None, launcher_clock=time.time, launcher_backup: Path | None = None) -> FastAPI:
    app = FastAPI(title="Paint Server")
    store = PlayerStore(data_dir)
    characters = CharacterStore(data_dir)
    scan_store = ScanStore(data_dir)
    worker_url, worker_token = os.environ.get("TRELLIS_WORKER_URL", "").strip(), os.environ.get("TRELLIS_WORKER_TOKEN", "").strip()
    if worker is None and worker_url and worker_token:
        worker = WorkerClient(worker_url, worker_token)
    jobs = ScanJobs(scan_store, converter or blender_converter(find_blender()), data_dir / "scan_jobs", worker=worker, clock=clock)
    item_ids = json.loads(item_ids_path.read_text(encoding="utf-8"))
    known_items = {i["itemId"] for i in item_ids["items"]}
    known_bones = set(item_ids["bones"])
    price_of, base_points = contract.load_prices(item_ids)
    points = PointsStore(data_dir)
    app.state.store = store
    app.state.characters = characters
    app.state.scans = scan_store
    app.state.jobs = jobs
    device_logs = DeviceLogs(data_dir / "logs")
    photos = PhotoSessions(data_dir)
    paintapp = PaintAppDist(paintapp_dir, data_dir / "dist")
    gameclient = GameClientDist(gameclient_dir, data_dir / "dist_game")
    launcher = LauncherDist(data_dir)
    management = LauncherManagement(data_dir, launcher, clock=launcher_clock, key_path=launcher_key, backup_root=launcher_backup)
    management.build_dirs = {"paintapp_dir": paintapp_dir, "gameclient_dir": gameclient_dir, "launcher_dir": launcher_dir}
    app.state.launcher_management = management

    @app.post("/api/logs")
    async def append_logs(request: Request):
        body = await request.body()
        if len(body) > MAX_BODY:
            raise HTTPException(413, "로그 본문이 256KB를 넘습니다.")
        try:
            batch = json.loads(body)
        except (ValueError, UnicodeDecodeError) as e:
            raise HTTPException(400, "잘못된 로그 JSON입니다.") from e
        await run_in_threadpool(device_logs.append, batch)
        return {"ok": True, "written": len(batch["entries"])}

    @app.get("/api/logs")
    def list_logs():
        return {"devices": device_logs.list()}

    @app.middleware("http")
    async def photo_headers(request: Request, call_next):
        response = await call_next(request)
        if request.url.path.startswith(("/photos", "/api/photos")):
            response.headers["Cache-Control"] = "no-store"
            response.headers["Referrer-Policy"] = "no-referrer"
            response.headers["Content-Security-Policy"] = (
                "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; "
                "connect-src 'self'; img-src blob:; form-action 'self'; base-uri 'none'; frame-ancestors 'none'")
        return response

    def require_local(request: Request):
        if not can_manage_scans(request):
            raise HTTPException(403, "관제 PC에서만 사용할 수 있습니다.")

    @app.post("/api/photos/station")
    def photo_station(request: Request, studentId: Annotated[int, Form()], show: Annotated[bool, Form()] = False):
        return photos.station(studentId, request.headers.get("X-Photo-Station", ""), show, request.url.port)

    @app.get("/api/photos/session")
    def current_photo_session():
        return photos.current()

    @app.post("/api/photos")
    async def upload_photo_shot(file: Annotated[UploadFile, File()], device: Annotated[str, Form()],
                                characterId: Annotated[int, Form()], sessionId: Annotated[str, Form()]):
        store = photos.upload_store(sessionId)
        data = await file.read(MAX_PHOTO + 1)
        name = await run_in_threadpool(store.save, data, device, characterId)
        return {"ok": True, "file": name}

    @app.get("/api/photos")
    def list_photos(request: Request):
        require_local(request)
        return {"photos": PhotoStore(photos.root).list_all()}

    @app.get("/photos/cards", response_class=HTMLResponse)
    def photo_cards(request: Request, group: str = "", start: Annotated[int, Query(alias="from", ge=1, le=99)] = 1,
                    end: Annotated[int, Query(alias="to", ge=1, le=99)] = 20):
        require_local(request)
        with photos.lock:
            event, confirmation = photos.state, photos.confirmation
            pending = photos.pending.copy()
        ssid, password = os.getenv("EVENT_WIFI_SSID", ""), os.getenv("EVENT_WIFI_PASSWORD", "")
        if not group:
            return photo_pages.management(event, confirmation, ssid, password, pending)
        if group not in GROUPS or not event or event["closed"]:
            raise HTTPException(404, "인쇄할 조가 없습니다.")
        try:
            import segno
        except ImportError:
            return HTMLResponse("<p>QR 모듈(segno)이 없습니다. 서버 폴더에서 uv sync 후 다시 여세요.</p>", status_code=503)
        base = photo_pages.public_host("127.0.0.1", request.url.port)
        return photo_pages.cards_page(range(start, max(start, end) + 1), base, ssid, password,
                                      lambda text: segno.make(text, error="m").svg_inline(scale=4, omitsize=True),
                                      GROUPS[group], event["groups"][group]["cards"])

    @app.post("/photos/cards")
    def change_photos(request: Request, action: Annotated[str, Form()], confirmation: Annotated[str, Form()]):
        require_local(request)
        photos.change(action, confirmation)
        return Response(status_code=303, headers={"Location": "/photos/cards"})

    @app.get("/photos/view", response_class=HTMLResponse)
    def photo_page():
        return photo_pages.photos_page()

    def photo_access(request: Request):
        return photos.resolve(request.headers.get("X-Photo-Code", ""))

    @app.get("/api/photos/view")
    def photo_list(request: Request):
        store, group, number = photo_access(request)
        return {"group": group, "number": number, "files": store.list_for(number)}

    @app.get("/photos/file/{name}")
    def photo_file(request: Request, name: str):
        store, _, number = photo_access(request)
        if name not in store.list_for(number):
            raise HTTPException(404, "사진이 없습니다.")
        return FileResponse(store.path_of(name), media_type="image/jpeg")

    @app.get("/photos/all.zip")
    def photo_zip(request: Request):
        store, _, number = photo_access(request)
        return Response(store.zip_for(number), media_type="application/zip",
                        headers={"Content-Disposition": f'attachment; filename="photos_{number:02d}.zip"'})

    @app.get("/api/health")
    def health():
        return {"status": "ok", "players": len(store.players), "characters": len(characters.index)}

    # ───────────────────────── 캐릭터 (규약) ─────────────────────────

    @app.post("/api/character")
    async def upload_character(
        id: Annotated[str, Form()],
        json_text: Annotated[str, Form(alias="json")],
        file: Annotated[UploadFile, File()],
    ):
        character_id = contract.normalize_id(id)
        if character_id is None:
            raise HTTPException(400, f"id는 1 이상의 정수여야 합니다: {id!r}")
        png = await file.read(MAX_CHARACTER_PNG_BYTES + 1)
        if len(png) > MAX_CHARACTER_PNG_BYTES:
            raise HTTPException(413, "PNG가 너무 큽니다.")
        size = read_png_size(png)
        if size is None:
            raise HTTPException(400, "PNG 파일이 아닙니다.")
        if size[0] != size[1] or size[0] not in contract.TEXTURE_SIZES:
            raise HTTPException(400, f"텍스처는 1024x1024 또는 2048x2048이어야 합니다. (받은 크기 {size[0]}x{size[1]})")
        try:
            data = json.loads(json_text)
        except json.JSONDecodeError as e:
            raise HTTPException(400, f"JSON을 읽지 못했습니다: {e}") from e
        if not isinstance(data, dict) or data.get("id") != character_id:
            raise HTTPException(400, f"JSON의 id가 업로드 id({character_id})와 다릅니다.")

        result = contract.sanitize(
            data, known_items.__contains__, known_bones.__contains__,
            lambda entry: scan_store.is_registered(entry),
        )
        header = [i for i in result.issues if i.code in HEADER_ISSUES]
        if header:
            raise HTTPException(400, {"message": "캐릭터 정보가 규약에 맞지 않습니다.", "issues": [vars(i) for i in header]})
        result.issues += contract.apply_budget(result.data, price_of, base_points + points.get(character_id))

        saved = await run_in_threadpool(characters.save, character_id, png, result.data)
        warnings = [vars(i) for i in result.issues]
        log.info("캐릭터: %d '%s' v%d, 장식 %d개, 경고 %d개", character_id, result.data["name"], saved["version"],
                 len(result.data["accessories"]), len(warnings))
        return {**saved, "accessories": len(result.data["accessories"]), "warnings": warnings}

    @app.get("/api/characters")
    def list_characters():
        return {"characters": characters.list()}

    @app.get("/characters/{character_id}.png")
    def character_png(character_id: int):
        data = characters.read(character_id, ".png")
        if data is None:
            raise HTTPException(404, "캐릭터가 없습니다.")
        return Response(data, media_type="image/png", headers={"Cache-Control": "no-cache"})

    @app.get("/characters/{character_id}.json")
    def character_json(character_id: int):
        data = characters.read(character_id, ".json")
        if data is None:
            raise HTTPException(404, "캐릭터가 없습니다.")
        return Response(data, media_type="application/json; charset=utf-8", headers={"Cache-Control": "no-cache"})

    # ───────────────────────── 스캔 ─────────────────────────

    def scan_name(name):
        name = name.strip()
        if not 1 <= len(name) <= 12:
            raise HTTPException(400, "이름은 앞뒤 공백을 빼고 1~12자로 입력해 주세요.")
        return name

    @app.get("/api/scans/worker")
    def scan_worker():
        return jobs.worker_health()

    @app.post("/api/scans/photo", status_code=202)
    async def upload_photo(image: Annotated[UploadFile, File()], name: Annotated[str, Form()] = ""):
        name = scan_name(name)
        if jobs.worker is None:
            raise HTTPException(503, "3D 생성 PC가 설정되지 않았어요")
        source_name = Path((image.filename or "photo").replace("\\", "/")).name
        if Path(source_name).suffix.lower() not in {".jpg", ".jpeg", ".png"}:
            raise HTTPException(400, "사진은 JPG 또는 PNG로 보내 주세요.")
        data = await image.read(MAX_PHOTO_BYTES + 1)
        if len(data) > MAX_PHOTO_BYTES:
            raise HTTPException(413, "사진이 20MB를 넘습니다.")
        if not (read_png_size(data) or data.startswith(b"\xff\xd8\xff")):
            raise HTTPException(400, "JPG 또는 PNG 사진이 아닙니다.")
        try:
            job = await run_in_threadpool(jobs.submit_photo, name, source_name, data)
        except LibraryFullError as e:
            raise HTTPException(409, str(e)) from e
        except WorkerUnavailableError as e:
            raise HTTPException(503, str(e)) from e
        return {"jobId": job.jobId}

    @app.get("/api/scans/jobs/{job_id}/candidates/{index}.png")
    def candidate_thumbnail(job_id: str, index: int):
        data = jobs.candidate_thumbnail(job_id, index)
        if data is None:
            raise HTTPException(404, "후보가 없습니다.")
        return Response(data, media_type="image/png", headers={"Cache-Control": "no-store"})

    @app.post("/api/scans/jobs/{job_id}/choose")
    async def choose_photo(job_id: str, request: Request):
        try:
            body = await request.json()
        except ValueError as e:
            raise HTTPException(400, "후보 번호를 보내 주세요.") from e
        if not isinstance(body, dict) or type(body.get("index")) is not int:
            raise HTTPException(400, "후보 번호는 정수여야 합니다.")
        return await run_in_threadpool(photo_action, jobs.choose, job_id, body["index"])

    @app.post("/api/scans/jobs/{job_id}/discard")
    def discard_photo(job_id: str):
        return photo_action(jobs.discard, job_id)

    def photo_action(action, *args):
        try:
            return action(*args)
        except KeyError as e:
            raise HTTPException(404, "작업이 없습니다.") from e
        except ValueError as e:
            raise HTTPException(409, str(e)) from e

    @app.post("/api/scans", status_code=202)
    async def upload_scan(file: Annotated[UploadFile, File()], name: Annotated[str, Form()] = ""):
        name = scan_name(name)
        source_name = Path(file.filename or "scan").name
        if Path(source_name).suffix.lower() not in SCAN_EXTENSIONS:
            raise HTTPException(400, f"지원하지 않는 형식입니다. ({', '.join(sorted(SCAN_EXTENSIONS))})")
        data = await file.read(MAX_SCAN_UPLOAD_BYTES + 1)
        if len(data) > MAX_SCAN_UPLOAD_BYTES:
            raise HTTPException(413, "스캔 파일이 200MB를 넘습니다.")
        try:
            job = await run_in_threadpool(jobs.submit, name, source_name, data)
        except LibraryFullError as e:
            raise HTTPException(409, str(e)) from e
        log.info("스캔 접수: %s, %s (%d KB), 작업 %s", name, source_name, len(data) // 1024, job.jobId)
        return jobs.get(job.jobId)

    @app.get("/api/scans/jobs/{job_id}")
    def scan_job(job_id: str):
        job = jobs.get(job_id)
        if job is None:
            raise HTTPException(404, "작업이 없습니다.")
        return job

    @app.get("/api/scans")
    def list_scans(request: Request):
        return {"scans": scan_store.list(), "max": MAX_LIBRARY, "canManage": can_manage_scans(request)}

    def can_manage_scans(request: Request) -> bool:
        return request.client is not None and request.client.host in {"127.0.0.1", "::1"}

    @app.get("/api/points/{character_id}")
    def get_points(character_id: int):
        if not 1 <= character_id <= MAX_PC_ID:
            raise HTTPException(400, f"PC 번호는 1~{MAX_PC_ID}입니다.")
        earned = points.get(character_id)
        return {"id": character_id, "base": base_points, "earned": earned, "total": base_points + earned}

    @app.post("/api/points")
    async def add_points(request: Request):
        if not can_manage_scans(request):
            raise HTTPException(403, "코인은 서버 PC에서만 적립합니다.")
        try:
            body = await request.json()
        except json.JSONDecodeError as e:
            raise HTTPException(400, f"JSON을 읽지 못했습니다: {e}") from e
        items = body.get("items") if isinstance(body, dict) else None
        if not isinstance(items, list) or not 1 <= len(items) <= MAX_POINTS_ITEMS:
            raise HTTPException(400, f"items는 1~{MAX_POINTS_ITEMS}개 목록이어야 합니다.")
        parsed = []
        for entry in items:
            cid = entry.get("id") if isinstance(entry, dict) else None
            n = entry.get("add") if isinstance(entry, dict) else None
            if not _is_int(cid) or not 1 <= cid <= MAX_PC_ID or not _is_int(n) or not 1 <= n <= MAX_POINTS_ADD:
                raise HTTPException(400, f"id는 1~{MAX_PC_ID}, add는 1~{MAX_POINTS_ADD} 정수여야 합니다: {entry!r}")
            parsed.append((cid, n))
        totals = points.add_many(parsed)
        log.info("코인 적립: %s", ", ".join(f"{cid}번 +{n}" for cid, n in parsed))
        return {"points": {str(cid): earned for cid, earned in totals.items()}}

    @app.post("/api/points/reset")
    def reset_points(request: Request):
        if not can_manage_scans(request):
            raise HTTPException(403, "코인은 서버 PC에서만 지울 수 있습니다.")
        cleared = points.reset()
        log.warning("코인 초기화: %d개 PC 번호", cleared)
        return {"cleared": cleared}

    @app.delete("/api/scans/{item_id}", status_code=204)
    def delete_scan(item_id: str, request: Request):
        if not can_manage_scans(request):
            raise HTTPException(403, "스캔은 서버 PC에서만 지울 수 있습니다.")
        if not scan_store.remove(item_id):
            raise HTTPException(404, "스캔이 없습니다.")
        return Response(status_code=204)

    @app.get("/scans/{file_name}")
    def scan_file(file_name: str):
        data = scan_store.read(file_name)
        if data is None:
            raise HTTPException(404, "스캔이 없습니다.")
        # 스캔 파일은 바뀌지 않으므로(ID마다 새 파일) 캐시해도 됩니다.
        media_type = "image/png" if Path(file_name).suffix == ".png" else "model/gltf-binary"
        return Response(data, media_type=media_type, headers={"Cache-Control": "max-age=86400"})

    @app.get("/scan")
    def scan_page():
        return FileResponse(STATIC_DIR / "scan.html", media_type="text/html; charset=utf-8")

    # ───────────────────────── 색칠 앱 배포 ─────────────────────────

    @app.get("/download")
    def download_page():
        return FileResponse(STATIC_DIR / "download.html", media_type="text/html; charset=utf-8",
                            headers={"Cache-Control": "no-cache"})

    # Server/static에는 관리 전용 화면도 있어 다운로드 자산만 공개한다.
    @app.get("/download/assets/{name}")
    def download_asset(name: str):
        types = {"download.css": "text/css", "download.js": "text/javascript",
                 "paint.jpg": "image/jpeg", "game.jpg": "image/jpeg"}
        if name not in types:
            raise HTTPException(404, "없는 파일입니다.")
        return FileResponse(STATIC_DIR / name, media_type=types[name],
                            headers={"Cache-Control": "no-cache", "X-Content-Type-Options": "nosniff"})

    @app.get("/api/paintapp")
    def paintapp_info():
        return paintapp.info()

    # 자동 업데이트: 학생 PC의 색칠앱_시작.bat가 version이 바뀌면 받는다. PaintApp_{pc_id}.zip보다 먼저 등록해야 한다.
    @app.get("/download/PaintApp_base.zip")
    async def paintapp_base_zip():
        path = await run_in_threadpool(paintapp.base_zip)
        if path is None:
            raise HTTPException(404, "색칠 앱 빌드가 없습니다.")
        return FileResponse(path, media_type="application/zip", filename="PaintApp_base.zip")

    @app.get("/download/PaintApp_{pc_id}.zip")
    async def paintapp_zip(pc_id: int, request: Request):
        if not 1 <= pc_id <= MAX_PC_ID:
            raise HTTPException(400, f"PC 번호는 1~{MAX_PC_ID}입니다.")
        # 학생 PC가 이 주소로 접속했으니 앱도 같은 주소로 서버를 찾는다.
        server_url = str(request.base_url).rstrip("/")
        path = await run_in_threadpool(paintapp.zip_for, pc_id, server_url)
        if path is None:
            raise HTTPException(404, "색칠 앱 빌드가 없습니다. 3D_Paninting에서 Tools/Build/Paint App (Windows)를 먼저 실행하세요.")
        log.info("색칠 앱 받기: PC %d, %s", pc_id, server_url)
        return FileResponse(path, media_type="application/zip", filename=f"PaintApp_{pc_id:02d}.zip")

    # 학생 PC에서 게임하기 (지시서 022): VR이 어지러운 학생용 데스크톱 클라이언트
    @app.get("/api/gameclient")
    def gameclient_info():
        return gameclient.info()

    @app.get("/download/GameClient_{pc_id}.zip")
    async def gameclient_zip(pc_id: int, request: Request):
        if not 1 <= pc_id <= MAX_PC_ID:
            raise HTTPException(400, f"PC 번호는 1~{MAX_PC_ID}입니다.")
        server_url = str(request.base_url).rstrip("/")  # 학생 PC가 접속한 주소 = 게임 서버 주소
        path = await run_in_threadpool(gameclient.zip_for, pc_id, server_url)
        if path is None:
            raise HTTPException(404, "게임 클라이언트 빌드가 없습니다. PaintWorld에서 Tools/Build/Build Windows Client를 먼저 실행하세요.")
        log.info("게임 받기: PC %d, %s", pc_id, server_url)
        return FileResponse(path, media_type="application/zip", filename=f"GameClient_{pc_id:02d}.zip")

    # ───────────────────────── 학생 PC 런처 (지시서 042·043) ─────────────────────────

    @app.get("/api/launcher")
    def launcher_manifest():
        doc = launcher.manifest()
        if doc is None:
            raise HTTPException(404, "승인된 런처 배포가 없습니다.")
        return JSONResponse(doc, headers={"Cache-Control": "no-store"})

    @app.get("/download/launcher/{release_id}/{name}")
    def launcher_file(release_id: str, name: str, device: str = "", grant: str = ""):
        path = launcher.file_path(release_id, name)
        if path is None:
            raise HTTPException(404, "승인된 배포 파일이 아닙니다.")
        headers = {"Cache-Control": "no-store", "Content-Length": str(path.stat().st_size)}
        if not management.required():
            return FileResponse(path, media_type="application/octet-stream", headers={"Cache-Control": "no-store"})
        token = management.open_stream(device, grant, release_id, name)

        async def body():
            try:
                with path.open("rb") as f:
                    while chunk := await run_in_threadpool(f.read, 1024 * 1024):
                        yield chunk
            finally:
                management.close_stream(token)
        return StreamingResponse(body(), media_type="application/octet-stream", headers=headers)

    @app.get("/download/Launcher_{pc_id}.zip")
    def launcher_zip(pc_id: int, request: Request):
        if not 1 <= pc_id <= MAX_PC_ID:
            raise HTTPException(400, f"PC 번호는 1~{MAX_PC_ID}입니다.")
        data = launcher.launcher_zip(pc_id, str(request.base_url).rstrip("/"))
        if data is None:
            raise HTTPException(404, "승인된 런처가 없습니다. 서버 PC에서 launcher_release.py approve를 먼저 하세요.")
        log.info("런처 받기: PC %d", pc_id)
        return Response(data, media_type="application/zip", headers={
            "Content-Disposition": f'attachment; filename="Launcher_{pc_id:02d}.zip"', "Cache-Control": "no-store"})

    # 설치 마법사: 승인된 EXE 그대로 (내용을 바꾸지 않아 해시 대조가 그대로 맞음). 번호는 파일 이름으로만 전한다.
    @app.get("/download/PaintWorldLauncher_{pc_id}.exe")
    def launcher_setup_exe(pc_id: int):
        if not 1 <= pc_id <= MAX_PC_ID:
            raise HTTPException(400, f"PC 번호는 1~{MAX_PC_ID}입니다.")
        exe = launcher.launcher_exe()
        if exe is None:
            raise HTTPException(404, "승인된 런처가 없습니다. 서버 PC에서 launcher_release.py approve를 먼저 하세요.")
        log.info("런처 설치 파일 받기: PC %d", pc_id)
        return FileResponse(exe, media_type="application/vnd.microsoft.portable-executable",
                            filename=f"PaintWorldLauncher_{pc_id:02d}.exe", headers={"Cache-Control": "no-store"})

    @app.post("/api/launcher/register")
    async def launcher_register(request: Request):
        return await run_in_threadpool(management.register, await request.body())

    @app.post("/api/launcher/report")
    async def launcher_report(request: Request):
        return await run_in_threadpool(management.report, await request.body())

    def require_manage(request: Request):
        if not can_manage_scans(request):
            raise HTTPException(403, "서버 PC에서만 사용할 수 있습니다.")
        host = (request.headers.get("host") or "").rsplit(":", 1)[0].strip("[]").lower()
        if host not in {"127.0.0.1", "localhost", "::1"}:
            raise HTTPException(403, "서버 PC의 127.0.0.1 주소로 여세요.")

    manage_headers = {"Cache-Control": "no-store", "X-Frame-Options": "DENY", "Referrer-Policy": "no-referrer",
                      "Content-Security-Policy": "default-src 'self'; frame-ancestors 'none'; base-uri 'none'"}

    @app.get("/launcher/manage")
    def launcher_manage_page(request: Request):
        require_manage(request)
        return FileResponse(STATIC_DIR / "launcher-management.html", media_type="text/html; charset=utf-8", headers=manage_headers)

    @app.get("/launcher/manage.{ext}")
    def launcher_manage_asset(ext: str, request: Request):
        require_manage(request)
        types = {"js": "text/javascript; charset=utf-8", "css": "text/css; charset=utf-8"}
        if ext not in types:
            raise HTTPException(404, "없는 파일입니다.")
        return FileResponse(STATIC_DIR / f"launcher-management.{ext}", media_type=types[ext], headers=manage_headers)

    @app.get("/api/launcher/manage/status")
    def launcher_manage_status(request: Request):
        require_manage(request)
        return JSONResponse(management.status(), headers={"Cache-Control": "no-store"})

    @app.post("/api/launcher/manage/action")
    async def launcher_manage_action(request: Request):
        require_manage(request)
        origin = request.headers.get("origin")
        if origin and origin.rstrip("/") != f"{request.url.scheme}://{request.headers.get('host')}":
            raise HTTPException(403, "다른 출처의 요청입니다.")
        management.check_csrf(request.headers.get("x-csrf-token", ""))
        body = await request.body()
        if len(body) > 16 * 1024:
            raise HTTPException(413, "요청이 너무 큽니다.")
        try:
            data = json.loads(body)
        except ValueError as e:
            raise HTTPException(400, "JSON을 읽지 못했습니다.") from e
        if not isinstance(data, dict):
            raise HTTPException(400, "JSON 객체가 필요합니다.")
        result = await run_in_threadpool(management.action, data)
        log.info("런처 관리: %s", data.get("action"))
        return result

    # 서버 PC 이전용 묶음 (VR 저장소 Builds/Dist에서 만든 zip을 data/share/에 둔다). 페이지에 링크하지 않는다: 학생 데이터가 들어 있음.
    @app.get("/download/PaintWorldServer.zip")
    def server_bundle():
        path = data_dir / "share" / "PaintWorldServer.zip"
        if not path.is_file():
            raise HTTPException(404, "서버 묶음이 없습니다.")
        return FileResponse(path, media_type="application/zip", filename=path.name)

    # ───────────────────────── 이전 API ─────────────────────────

    @app.get("/api/players")
    def players():
        return {"players": store.list()}

    @app.post("/api/texture")
    async def upload_texture(
        studentId: Annotated[str, Form(pattern=ID_PATTERN)],
        characterId: Annotated[str, Form(pattern=ID_PATTERN)],
        file: Annotated[UploadFile, File()],
    ):
        data = await file.read(MAX_UPLOAD_BYTES + 1)
        if len(data) > MAX_UPLOAD_BYTES:
            raise HTTPException(413, f"파일이 {MAX_UPLOAD_BYTES // (1024 * 1024)}MB를 넘습니다.")
        size = read_png_size(data)
        if size is None:
            raise HTTPException(400, "PNG 파일이 아닙니다.")
        if size != (TEXTURE_SIZE, TEXTURE_SIZE):
            raise HTTPException(400, f"텍스처는 {TEXTURE_SIZE}x{TEXTURE_SIZE}이어야 합니다. (받은 크기 {size[0]}x{size[1]})")

        player = await run_in_threadpool(store.save_texture, studentId, characterId, data)
        log.info("업로드: 학생 %s, 캐릭터 %s, v%d, %d KB", studentId, characterId, player["version"], len(data) // 1024)
        return player

    @app.get("/textures/{studentId}.png")
    def texture(studentId: Annotated[str, PathParam(pattern=ID_PATTERN)]):
        # 파일을 열어 둔 채 응답하지 않고 바로 메모리로 읽습니다. 응답 도중 새 업로드가 이전 파일을 지워도 안전합니다.
        data = store.read_texture(studentId)
        if data is None:
            raise HTTPException(404, "텍스처가 없습니다.")
        return Response(data, media_type="image/png", headers={"Cache-Control": "no-cache"})

    return app


def main() -> None:
    parser = argparse.ArgumentParser(description="원주시 직업체험 VR 로컬 업로드 서버")
    parser.add_argument("--host", default="0.0.0.0", help="바인드 주소 (기본: 모든 네트워크)")
    parser.add_argument("--port", type=int, default=8081)
    parser.add_argument("--data-dir", type=Path, default=Path(__file__).parent / "data")
    parser.add_argument("--blender", default=None, help="blender.exe 경로 (기본: 환경 변수 BLENDER → 기본 설치 위치 → PATH)")
    parser.add_argument("--paintapp-dir", type=Path, default=DEFAULT_PAINTAPP_DIR, help="/download로 나눠 줄 색칠 앱 빌드 폴더")
    parser.add_argument("--gameclient-dir", type=Path, default=DEFAULT_GAMECLIENT_DIR, help="/download로 나눠 줄 게임(데스크톱 클라이언트) 빌드 폴더")
    parser.add_argument("--launcher-dir", type=Path, default=DEFAULT_LAUNCHER_DIR, help="런처 배포 준비가 읽을 런처 빌드 폴더 (지시서 042)")
    args = parser.parse_args()

    import uvicorn

    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(message)s", datefmt="%H:%M:%S")
    blender = args.blender or find_blender()
    log.info("Blender: %s", blender)
    uvicorn.run(create_app(args.data_dir, blender_converter(blender), paintapp_dir=args.paintapp_dir,
                           gameclient_dir=args.gameclient_dir, launcher_dir=args.launcher_dir), host=args.host, port=args.port)


if __name__ == "__main__":
    main()
