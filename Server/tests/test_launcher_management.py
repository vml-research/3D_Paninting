"""지시서 043: 등록·보고·다운로드 순서·학생 시작/취소·고정·단계·권한·재시작."""
import base64
import json

import pytest

import launcher_management as lm
import launcher_release as lr
from launcher_helpers import Device, Env, envelope, management_env, rsa_key


@pytest.fixture
def menv(tmp_path):
    return management_env(tmp_path)


def approve_all(env, devices):
    for d in devices:
        d.register()
    env.act(action="set_targets", pcIds=[d.pc_id for d in devices])
    status = env.local.get("/api/launcher/manage/status").json()
    for row in status["rows"]:
        for dev in row["devices"]:
            assert env.act(action="approve_device", deviceId=dev["deviceId"]).status_code == 200


def test_manage_is_local_only(menv):
    env, _ = menv
    assert env.client.get("/launcher/manage").status_code == 403
    assert env.client.get("/api/launcher/manage/status").status_code == 403
    assert env.client.post("/api/launcher/manage/action", json={"action": "freeze"}).status_code == 403
    assert env.local.get("/launcher/manage").status_code == 200
    assert env.local.get("/launcher/manage.js").status_code == 200
    assert env.local.post("/api/launcher/manage/action", json={"action": "freeze"}).status_code == 403  # CSRF 없음
    csrf = env.local.get("/api/launcher/manage/status").json()["csrf"]
    other = env.local.post("/api/launcher/manage/action", json={"action": "freeze"},
                           headers={"X-CSRF-Token": csrf, "Origin": "http://evil.example"})
    assert other.status_code == 403


def test_management_manifest_carries_key_and_server_holds_no_release_key(menv):
    env, manifest = menv
    assert manifest["managementKey"]["fingerprint"] == lm.public_jwk(
        lr.load_private_key(lm.key_path_of(env.data)).public_key())["fingerprint"]
    mgmt = env.app.state.launcher_management
    assert not any(isinstance(v, lr.rsa.RSAPrivateKey) for v in vars(mgmt).values())  # 배포 키를 들고 있지 않다


def test_registration_window(menv):
    env, _ = menv
    early = Device(env, 7, key_no=1)
    assert early.register()["status"] == "pending"  # 창 밖 신청
    env.act(action="open_window")
    first = env.local.get("/api/launcher/manage/status").json()["window"]
    ok = Device(env, 8, key_no=2)
    dup_a, dup_b = Device(env, 9, key_no=3), Device(env, 9, key_no=4)
    for d in (ok, dup_a, dup_b):
        d.register()
    early.register()  # 창 안에서 다시 보고해도 최초 수신 기준
    env.act(action="open_window")  # 연장은 같은 창
    assert env.local.get("/api/launcher/manage/status").json()["window"]["remaining"] >= first["remaining"]
    result = env.act(action="approve_window").json()
    assert result["approved"] == [8]
    statuses = {d.pc_id: d.register()["status"] for d in (early, ok, dup_a)}
    assert statuses == {7: "pending", 8: "approved", 9: "pending"}
    env.now[0] += lm.WINDOW_SECONDS + 1
    env.act(action="open_window")  # 만료 뒤 새 창
    late = Device(env, 10, key_no=5)
    late.register()
    env.now[0] += 1
    assert env.act(action="approve_window").json()["approved"] == [10]
    assert early.register()["status"] == "pending"  # 이전 창 밖 신청은 여전히 개별 승인
    row = next(r for r in env.local.get("/api/launcher/manage/status").json()["rows"] if r["pcId"] == 7)
    assert env.act(action="approve_device", deviceId=row["devices"][0]["deviceId"]).status_code == 200
    assert early.register()["status"] == "approved"
    # 번호 변경은 기존 연결 해제와 새 개별 승인
    ok.pc_id = 11
    assert ok.register()["status"] == "pending"


def test_clone_and_key_mismatch(menv):
    env, _ = menv
    a = Device(env, 7, key_no=1)
    approve_all(env, [a])
    clone = Device(env, 7, key_no=2, device_id=a.device_id)
    assert clone.register()["status"] == "reissue"  # 같은 ID 다른 키
    twin = Device(env, 7, key_no=1, device_id=a.device_id)
    assert a.report()["status"] == "approved"
    assert twin.report()["status"] == "approved"  # 런처 재시작처럼 보임
    assert a.report()["status"] == "approved"  # 이전 세션이 계속 보고
    assert twin.report()["status"] == "reissue"  # 같은 키로 동시에 다른 세션 = 폴더 복제


def test_signature_replay_and_validation(menv):
    env, _ = menv
    d = Device(env, 7, key_no=1)
    approve_all(env, [d])
    d.report()
    d.seq -= 1
    d.report(expect=409)
    raw = json.dumps({"deviceId": d.device_id}).encode()
    forged = {"payload": base64.b64encode(raw).decode(), "signature": base64.b64encode(b"x" * 384).decode()}
    assert env.client.post("/api/launcher/report", json=forged).status_code == 400
    other = envelope(rsa_key(9), lm.REPORT_PREFIX, {**json.loads(base64.b64decode(
        envelope(d.key, lm.REPORT_PREFIX, {"x": 1})["payload"]))})
    assert env.client.post("/api/launcher/report", json=other).status_code == 400
    d.seq += 5
    body = {"deviceId": d.device_id, "sessionId": d.session, "seq": d.seq, "nonce": "abcdefgh12", "pcId": 7, "revision": None,
            "launcher": {"sha256": "0" * 64}, "apps": {}, "running": [], "freeBytes": 1, "job": None, "requests": []}
    assert env.client.post("/api/launcher/report", json=envelope(rsa_key(9), lm.REPORT_PREFIX, body)).status_code == 403
    d.report(expect=400, freeBytes=-1)


def test_queue_limits_and_expiry(menv):
    env, manifest = menv
    devices = [Device(env, n, key_no=1) for n in range(1, 7)]
    approve_all(env, devices)
    for d in devices:
        d.report()
    plan = env.act(action="preview_update", pcIds=[1, 2, 3, 4, 5, 6]).json()
    assert plan["count"] == 18 and plan["bytes"] > 0
    job = env.act(action="update", pcIds=[1, 2, 3, 4, 5, 6]).json()["jobId"]
    grants = {}
    for d in devices:
        grants[d.pc_id] = d.report()
    granted = [pc for pc, r in grants.items() if r["grant"]]
    assert granted == [1, 2, 3, 4]  # 기본 4대, 먼저 요청한 순서
    assert grants[5]["items"][0]["queuePosition"] == 0 and grants[6]["items"][0]["queuePosition"] == 1
    url = grants[1]["grant"]["url"]
    assert env.client.get(url.split("?")[0]).status_code == 403  # 허가 없이 못 받음
    assert env.client.get(url.replace(devices[0].device_id, devices[1].device_id)).status_code == 403
    assert env.client.get(url).status_code == 200
    # 1번은 30초 넘게 보고가 없으면 허가 회수 → 5번 차례
    env.now[0] += lm.GRANT_TTL + 1
    for d in devices[1:]:
        d.report()
    r5 = devices[4].report()
    assert r5["grant"] is not None
    # 1번이 설치를 끝내고 보고하면 완료
    item = grants[2]["grant"]["itemId"]
    devices[1].job = {"itemId": item, "stage": "failed", "received": 0, "total": 0, "error": "disk_full"}
    devices[1].report()
    devices[1].job = None
    status = env.local.get("/api/launcher/manage/status").json()
    row2 = next(r for r in status["rows"] if r["pcId"] == 2)
    assert row2["errors"][0]["error"] == "disk_full" and status["summary"]["failed"] == 1
    assert env.act(action="retry", jobId=job).json()["count"] == 1
    devices[0].install_all(manifest)
    devices[0].report()
    status = env.local.get("/api/launcher/manage/status").json()
    row1 = next(r for r in status["rows"] if r["pcId"] == 1)
    assert row1["ready"] and row1["runVerified"] and row1["stateText"] == "준비 완료"
    assert set(row1["apps"]) == {"paint", "game"} and row1["apps"]["paint"]["match"]  # 관리 화면 앱 칸
    assert "승인할 수 없습니다" in env.act(action="approve", releaseId=manifest["releaseId"]).json()["detail"]
    env.act(action="cancel_job", jobId=job)
    assert env.act(action="approve", releaseId=manifest["releaseId"]).status_code == 200


def test_running_app_is_held(menv):
    env, manifest = menv
    d = Device(env, 3, key_no=1)
    approve_all(env, [d])
    d.launcher_sha = manifest["launcher"]["sha256"]
    d.apps = {"game": {"sha256": manifest["apps"][1]["sha256"], "version": "x", "run": "verified"}}
    d.running = ["paint"]
    d.report()
    env.act(action="update", pcIds=[3])
    assert d.report()["grant"] is None
    d.running = []
    assert d.report()["grant"]["target"] == "paint"


def test_student_start_and_cancel(menv):
    env, manifest = menv
    d = Device(env, 4, key_no=1)
    approve_all(env, [d])
    rev = manifest["revision"]
    d.requests = [{"requestId": "req0000001", "action": "start", "appId": "paint", "revision": rev}]
    assert d.report()["requests"][0]["status"] == "rejected"  # 준비 시간
    env.act(action="set_phase", phase="paint")
    d.requests = [{"requestId": "req0000002", "action": "cancel", "appId": "paint", "revision": rev}]
    assert d.report()["requests"][0]["status"] == "cancelled"  # 시작보다 먼저 온 취소
    d.requests = [{"requestId": "req0000002", "action": "start", "appId": "paint", "revision": rev}]
    assert d.report()["requests"][0]["status"] == "cancelled"  # 되살리지 않는다
    d.requests = [{"requestId": "req0000003", "action": "start", "appId": "paint", "revision": rev}]
    r = d.report()
    assert r["requests"][0]["status"] == "granted" and r["grant"]["target"] == "paint"
    d.requests = [{"requestId": "req0000003", "action": "start", "appId": "game", "revision": rev}]
    assert d.report()["requests"][0]["status"] == "rejected"  # 같은 ID를 다른 앱에
    d.requests = [{"requestId": "req0000003", "action": "cancel", "appId": "paint", "revision": rev}]
    r = d.report()
    assert r["requests"][0]["status"] == "cancelled" and r["grant"] is None
    env.restart()  # 재시작 뒤에도 취소 기록 유지
    d.requests = [{"requestId": "req0000003", "action": "start", "appId": "paint", "revision": rev}]
    assert d.report()["requests"][0]["status"] == "cancelled"
    d.requests = [{"requestId": "req0000004", "action": "start", "appId": "paint", "revision": rev}]
    d.report()
    d.install_all(manifest)
    d.requests = [{"requestId": "req0000004", "action": "start", "appId": "paint", "revision": rev}]
    assert d.report()["requests"][0]["status"] == "completed"
    d.requests = [{"requestId": "req0000005", "action": "start", "appId": "paint", "revision": rev - 1}]
    assert d.report()["requests"][0]["status"] == "rejected"


def test_freeze_phase_and_restart(menv):
    env, manifest = menv
    d = Device(env, 5, key_no=1)
    approve_all(env, [d])
    first = d.report()["policy"]
    env.act(action="freeze")
    env.act(action="set_phase", phase="game")
    policy = d.report()["policy"]
    assert policy["frozenRevision"] == manifest["revision"] and policy["phase"] == "game"
    assert policy["policyNo"] > first["policyNo"]
    assert "고정" in env.act(action="approve", releaseId=manifest["releaseId"]).json()["detail"]
    with pytest.raises(lr.ReleaseError, match="고정"):  # CLI도 같은 제한
        lr.approve(env.data, manifest["releaseId"], key_path=env.key, admin_code="1")
    env.act(action="update", pcIds=[5])
    env.restart()
    status = env.local.get("/api/launcher/manage/status").json()
    assert status["settings"]["freeze"]["revision"] == manifest["revision"] and status["settings"]["phase"] == "game"
    row = next(r for r in status["rows"] if r["pcId"] == 5)
    assert row["devices"][0]["status"] == "approved" and not row["online"]  # 재시작 직후 연결 미확정
    assert env.act(action="unfreeze", confirm="아니요").status_code == 400
    assert env.act(action="unfreeze", confirm="고정 해제").status_code == 200


def test_key_rotation_requires_reapproval(menv):
    env, manifest = menv
    d = Device(env, 6, key_no=1)
    approve_all(env, [d])
    env.act(action="rotate_key")
    response = env.client.post("/api/launcher/report", json=envelope(d.key, lm.REPORT_PREFIX, {"deviceId": d.device_id}))
    assert response.status_code in (400, 503)
    d.seq += 1
    assert d.report(expect=503).status_code == 503  # 관리 키가 목록과 다르면 응답 중지 (단독 모드로 열지 않음)
    assert env.act(action="approve", releaseId=manifest["releaseId"]).status_code == 200
    new = env.manifest()
    assert new["managementKey"] != manifest["managementKey"] and new["revision"] == manifest["revision"] + 1
    assert d.report()["status"] == "approved"


def test_standalone_server_rejects_management_calls(tmp_path):
    env = Env(tmp_path, protocol=1)
    env.approve(env.prepare()["releaseId"])
    d = Device(env, 7, key_no=1)
    body = envelope(d.key, lm.REGISTER_PREFIX, {"deviceId": d.device_id})
    assert env.client.post("/api/launcher/register", json=body).status_code == 409
    assert env.client.get(env.manifest()["apps"][0]["url"]).status_code == 200  # 단독 모드는 허가 없이


def test_restore_older_launcher_refused_in_management(menv):
    env, manifest = menv
    from launcher_helpers import write_launcher
    write_launcher(env.dirs["launcher_dir"], b"old-launcher", 0, env.fingerprint)
    old = env.prepare()["releaseId"]
    assert "관리 기능이 없는" in env.act(action="approve", releaseId=old).json()["detail"]
    write_launcher(env.dirs["launcher_dir"], b"launcher-v3", 1, env.fingerprint)
    mixed = env.prepare(apps_from=old)["releaseId"]
    assert env.act(action="approve", releaseId=mixed).status_code == 200
    assert env.manifest()["managementRequired"] is True
