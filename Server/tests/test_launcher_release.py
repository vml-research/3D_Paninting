"""지시서 042: 배포 키·후보 준비·승인·공개 API·백업 복원."""
import io
import json
import os
import shutil
import zipfile

import pytest

import launcher_release as lr
from launcher_helpers import Env, make_key, write_launcher


@pytest.fixture
def env(tmp_path):
    return Env(tmp_path, protocol=0)


def test_keygen_writes_trust_file_and_refuses_overwrite(tmp_path):
    key = tmp_path / "k" / "release.pem"
    jwk = lr.keygen(key, trust_file=tmp_path / "trust.json")
    trust = json.loads((tmp_path / "trust.json").read_text(encoding="utf-8"))
    assert trust == jwk and set(jwk) == {"kty", "n", "e", "fingerprint"} and len(jwk["fingerprint"]) == 16
    assert lr.fingerprint_of(jwk) == jwk["fingerprint"]
    with pytest.raises(lr.ReleaseError):
        lr.keygen(key, trust_file=tmp_path / "trust.json")


def test_nothing_public_before_approval(env):
    rid = env.prepare()["releaseId"]
    assert env.client.get("/api/launcher").status_code == 404
    assert env.client.get(f"/download/launcher/{rid}/PaintApp_base.zip").status_code == 404
    assert env.client.get("/download/Launcher_7.zip").status_code == 404


def test_approve_serves_signed_manifest_and_files(env):
    rid = env.prepare(notes="리허설")["releaseId"]
    result = env.approve(rid)
    assert result["revision"] == 1 and result["installCode"] == lr.short_code(result["launcherSha256"])
    assert "backup" in result
    response = env.client.get("/api/launcher")
    assert response.headers["cache-control"] == "no-store"
    m = env.manifest()
    assert m["schema"] == 1 and m["revision"] == 1 and m["managementRequired"] is False and m["notes"] == "리허설"
    assert m["adminCodeHash"] == lr.hashlib.sha256(b"1234").hexdigest()
    paint, game = m["apps"]
    assert paint["config"] == {"characterId": "base", "serverUrl": "{serverUrl}", "studentId": "{pcId2}", "backupFolder": "{dataDir}\\Backups"}
    assert all(isinstance(v, str) for v in paint["config"].values())  # 숫자 설정(healthCheckSeconds)은 빼고 앱 기본값
    assert "{serverHost}" in game["args"] and game["exe"] == "JobExperienceClient.exe"
    for entry in [m["launcher"], paint, game]:
        got = env.client.get(entry["url"])
        assert got.status_code == 200 and int(got.headers["content-length"]) == entry["bytes"]
        assert lr.hashlib.sha256(got.content).hexdigest() == entry["sha256"]
    with zipfile.ZipFile(io.BytesIO(env.client.get(paint["url"]).content)) as z:
        assert z.read("PaintApp/version.txt").decode() == paint["version"]
        assert "PaintApp/config.json" not in z.namelist()
    assert env.client.get(f"/download/launcher/{rid}/release.json").status_code == 404
    assert env.client.get(f"/download/launcher/{rid}/..%2Fstate.json").status_code == 404
    assert env.client.get("/download/GameClient_base.zip").status_code in (404, 422)


def test_launcher_zip(env):
    env.approve(env.prepare()["releaseId"])
    response = env.client.get("/download/Launcher_7.zip")
    assert response.status_code == 200 and 'filename="Launcher_07.zip"' in response.headers["content-disposition"]
    with zipfile.ZipFile(io.BytesIO(response.content)) as z:
        assert sorted(z.namelist()) == ["PaintWorldLauncher/PaintWorldLauncher.exe", "PaintWorldLauncher/launcher.json"]
        config = json.loads(z.read("PaintWorldLauncher/launcher.json"))
        assert z.read("PaintWorldLauncher/PaintWorldLauncher.exe") == b"launcher-v1"
    assert config == {"serverUrl": "http://192.168.0.10:8081", "pcId": 7, "adminCodeHash": env.manifest()["adminCodeHash"],
                      "installRoot": ""}
    assert "deviceId" not in config and "installConfirmed" not in config
    assert env.client.get("/download/Launcher_0.zip").status_code == 400
    assert env.client.get("/download/Launcher_100.zip").status_code == 400


def test_candidates_do_not_change_approved_release(env):
    a = env.prepare()["releaseId"]
    env.approve(a)
    before = env.manifest()
    (env.dirs["paintapp_dir"] / "PaintApp_Data" / "level0").write_bytes(b"changed build")
    write_launcher(env.dirs["launcher_dir"], b"launcher-v2", 0, env.fingerprint)
    b = env.prepare(notes="B")["releaseId"]
    assert env.manifest() == before  # 준비만으로는 바뀌지 않는다
    assert env.client.get(before["apps"][0]["url"]).status_code == 200
    env.approve(b)
    after = env.manifest()
    assert after["revision"] == 2 and after["apps"][0]["sha256"] != before["apps"][0]["sha256"]
    assert env.client.get(before["apps"][0]["url"]).status_code == 200  # 이전 승인 묶음도 그대로
    env.approve(a)  # 이전 배포 재승인 = 새 번호
    again = env.manifest()
    assert again["revision"] == 3 and again["apps"][0]["sha256"] == before["apps"][0]["sha256"]
    env.restart()  # 서버 재시작 후에도 같은 목록
    assert env.manifest() == again
    state = lr.load_state(lr.launcher_root(env.data))
    assert (state["current"], state["previous"], state["maxRevision"]) == (3, 2, 3)


def test_same_size_and_mtime_content_change_gets_new_hash(env):
    first = env.prepare()["apps"][0]
    level = env.dirs["paintapp_dir"] / "PaintApp_Data" / "level0"
    stat = level.stat()
    level.write_bytes(b"PAINT DATA")  # 같은 크기
    os.utime(level, ns=(stat.st_atime_ns, stat.st_mtime_ns))
    second = env.prepare()["apps"][0]
    assert first["version"] == second["version"] and first["sha256"] != second["sha256"]


def test_prepare_refuses_other_key_and_broken_builds(env):
    (env.dirs["launcher_dir"] / "release-key.fingerprint").write_text("0" * 16, encoding="utf-8")
    with pytest.raises(lr.ReleaseError, match="다른 배포 키"):
        env.prepare()
    (env.dirs["launcher_dir"] / "release-key.fingerprint").write_text(env.fingerprint, encoding="utf-8")
    (env.dirs["gameclient_dir"] / "UnityPlayer.dll").unlink()
    with pytest.raises(lr.ReleaseError, match="빠졌습니다"):
        env.prepare()
    assert not list((lr.launcher_root(env.data) / "releases").glob(".tmp-*"))  # 실패한 후보는 남기지 않는다
    rid = env.prepare(exclude=["game"])["releaseId"]
    env.approve(rid)
    game = env.manifest()["apps"][1]
    assert game == {"id": "game", "name": "월드 탐험하기", "available": False}


def test_approve_checks(env, tmp_path):
    rid = env.prepare()["releaseId"]
    with pytest.raises(lr.ReleaseError, match="LAUNCHER_ADMIN_CODE"):
        env.approve(rid, admin_code="")
    folder = lr.launcher_root(env.data) / "releases" / rid
    original = (folder / "PaintApp_base.zip").read_bytes()
    (folder / "PaintApp_base.zip").write_bytes(original[:-1] + b"x")
    with pytest.raises(lr.ReleaseError, match="바뀌었거나"):
        env.approve(rid)
    (folder / "PaintApp_base.zip").write_bytes(original)
    with pytest.raises(lr.ReleaseError, match="관리 기능이 없는"):
        env.approve(rid, policy={"managementRequired": True, "managementKey": {}})
    with pytest.raises(lr.ReleaseError, match="고정"):
        env.approve(rid, policy={"frozen": True})
    env.approve(rid)
    env.approve(rid, admin_code="")  # 두 번째부터는 이전 잠금 코드를 이어 쓴다
    other = make_key(tmp_path / "other", key_no=98)
    with pytest.raises(lr.ReleaseError, match="배포 키가 다릅니다"):
        lr.approve(env.data, rid, key_path=other, admin_code="1", policy={})
    (lr.launcher_root(env.data) / "state.json").unlink()
    with pytest.raises(lr.ReleaseError, match="state.json"):
        env.approve(rid)


def test_backup_restore_keeps_revision_numbers(env, tmp_path):
    rid = env.prepare()["releaseId"]
    for _ in range(3):
        env.approve(rid)
    backup = lr.backup(env.data, tmp_path / "private")
    new_data = tmp_path / "newserver"
    lr.restore(new_data, backup, key_path=env.key)
    result = lr.approve(new_data, rid, key_path=env.key, admin_code="", policy={}, backup_root=tmp_path / "b2")
    assert result["revision"] == 4
    with pytest.raises(lr.ReleaseError):  # 다른 배포 키로는 복원하지 않는다
        lr.restore(tmp_path / "third", backup, key_path=make_key(tmp_path / "other", key_no=98))
    broken = tmp_path / "broken"
    shutil.copytree(backup, broken)
    (broken / "state.json").unlink()
    with pytest.raises(lr.ReleaseError):
        lr.restore(tmp_path / "fourth", broken, key_path=env.key)


def test_launcher_setup_exe(env):
    assert env.client.get("/download/PaintWorldLauncher_7.exe").status_code == 404
    env.approve(env.prepare()["releaseId"])
    response = env.client.get("/download/PaintWorldLauncher_7.exe")
    assert response.status_code == 200 and 'filename="PaintWorldLauncher_07.exe"' in response.headers["content-disposition"]
    import hashlib
    assert hashlib.sha256(response.content).hexdigest() == env.manifest()["launcher"]["sha256"]  # 승인본 그대로
    assert env.client.get("/download/PaintWorldLauncher_100.exe").status_code == 400
