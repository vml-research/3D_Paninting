"""코인 예산제 (지시서 026): /api/points, 업로드 예산 검사."""

import json

import pytest
from fastapi.testclient import TestClient

from main import DEFAULT_ITEM_IDS, create_app
from test_api_v2 import character, fake_converter, upload_character

LOCAL = ("127.0.0.1", 12345)


@pytest.fixture
def app(tmp_path):
    return create_app(tmp_path, converter=fake_converter)


@pytest.fixture
def client(app):
    return TestClient(app)


@pytest.fixture
def local(app):
    return TestClient(app, client=LOCAL)


def item(item_id):
    return {"itemId": item_id, "bone": "Head", "pos": [0, 0, 0], "rot": [0, 0, 0], "scale": 1}


def add(client, *items):
    return client.post("/api/points", json={"items": list(items)})


def test_points_default_is_base(client):
    assert client.get("/api/points/7").json() == {"id": 7, "base": 100, "earned": 0, "total": 100}


def test_add_and_reset_from_local(tmp_path, local):
    res = add(local, {"id": 7, "add": 15, "reason": "arena"}, {"id": 7, "add": 5})
    assert res.status_code == 200, res.text
    assert local.get("/api/points/7").json()["total"] == 120

    reopened = TestClient(create_app(tmp_path, converter=fake_converter))
    assert reopened.get("/api/points/7").json()["earned"] == 20, "코인이 파일에 저장되지 않았습니다"

    assert local.post("/api/points/reset").status_code == 200
    assert local.get("/api/points/7").json()["earned"] == 0


def test_remote_add_and_reset_forbidden(client, local):
    add(local, {"id": 7, "add": 10})
    assert add(client, {"id": 7, "add": 10}).status_code == 403
    assert client.post("/api/points/reset").status_code == 403
    assert client.get("/api/points/7").json()["earned"] == 10


@pytest.mark.parametrize("bad", [
    {"id": 7, "add": 0},
    {"id": 7, "add": 501},
    {"id": 0, "add": 5},
    {"id": 100, "add": 5},
    {"id": 7, "add": "5"},
    {"id": True, "add": 5},
])
def test_add_rejects_bad_items(local, bad):
    assert add(local, {"id": 7, "add": 5}, bad).status_code == 400, bad
    assert local.get("/api/points/7").json()["earned"] == 0, "잘못된 항목이 있으면 아무것도 적립하지 않습니다"


def test_get_rejects_bad_id(client):
    assert client.get("/api/points/0").status_code == 400
    assert client.get("/api/points/100").status_code == 400


def test_upload_drops_over_budget_from_back(client, local):
    accessories = [item("hat_01"), item("crown_01"), item("sword_01"), item("glasses_01")]  # 20+40+40+10
    res = upload_character(client, 7, character(7, accessories=accessories))
    assert res.status_code == 200, res.text
    assert [w["code"] for w in res.json()["warnings"]] == ["OverBudget"]
    saved = client.get("/characters/7.json").json()
    assert [a["itemId"] for a in saved["accessories"]] == ["hat_01", "crown_01", "sword_01"], "예산과 같은 합은 통과합니다"

    add(local, {"id": 7, "add": 10})
    res = upload_character(client, 7, character(7, accessories=accessories))
    assert res.json()["warnings"] == []
    assert len(client.get("/characters/7.json").json()["accessories"]) == 4


def test_item_ids_without_prices(tmp_path):
    """가격 필드가 없는 옛 item_ids.json은 모두 0으로 읽어 예산이 장식을 막지 않습니다."""
    old = json.loads(DEFAULT_ITEM_IDS.read_text(encoding="utf-8"))
    old.pop("scanPrice", None)
    old.pop("basePoints", None)
    for i in old["items"]:
        i.pop("price", None)
    path = tmp_path / "old_item_ids.json"
    path.write_text(json.dumps(old), encoding="utf-8")
    client = TestClient(create_app(tmp_path / "data", converter=fake_converter, item_ids_path=path))

    res = upload_character(client, 7, character(7, accessories=[item("crown_01")] * 5))
    assert res.json()["warnings"] == []
    assert client.get("/api/points/7").json()["base"] == 0
