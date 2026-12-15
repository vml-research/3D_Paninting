"""C# 테스트용 서명 픽스처를 실제 서버 코드로 만든다 (Python 서명 → C# 검증 대조).

실행: cd Server && uv run python ../Launcher/Tests/make_fixtures.py
테스트 키는 임시 폴더에서 만들고 버리며, 공개키·서명한 문서만 fixtures/에 남는다.
"""
import json
import sys
import tempfile
from pathlib import Path

sys.path.insert(0, str(Path.cwd()))
sys.path.insert(0, str(Path.cwd() / "tests"))

import launcher_release as lr  # noqa: E402
from launcher_helpers import Device, Env  # noqa: E402

OUT = Path(__file__).resolve().parent / "fixtures"


def save(name: str, data) -> None:
    (OUT / name).write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def main() -> None:
    OUT.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory() as tmp:
        env = Env(Path(tmp))
        save("trust.json", lr.load_public(env.key))
        rid = env.prepare(notes="첫 배포")["releaseId"]
        env.approve(rid)
        save("manifest-r1.json", env.client.get("/api/launcher").json())

        assert env.act(action="enable_management").status_code == 200
        rid2 = env.prepare(notes="관리 모드")["releaseId"]
        assert env.act(action="approve", releaseId=rid2, adminCode="1234").status_code == 200
        save("manifest-r2-managed.json", env.client.get("/api/launcher").json())

        device = Device(env, 7)
        nonce = "fixture-nonce-0001"
        from launcher_helpers import envelope
        import launcher_management as lm
        jwk = lr.public_jwk(device.key.public_key())
        body = {"deviceId": device.device_id, "pcId": 7, "nonce": nonce,
                "publicKey": {"n": jwk["n"], "e": jwk["e"]}, "protocol": 1}
        response = env.client.post("/api/launcher/register", json=envelope(device.key, lm.REGISTER_PREFIX, body))
        assert response.status_code == 200, response.text
        save("register-reply.json", {"deviceId": device.device_id, "nonce": nonce, "document": response.text})
    print("fixtures written to", OUT)


if __name__ == "__main__":
    main()
