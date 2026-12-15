"""손 카메라 사진을 휴대폰으로 받는 페이지와 인쇄용 QR 카드 (지시서 021, PaintWorld 저장소).

- GET /photos/{n}       번호별 사진 격자 (휴대폰용)
- GET /photos/cards     A4 인쇄 카드: ① 행사 Wi-Fi QR ② 사진 페이지 QR
Wi-Fi 이름·비밀번호는 환경 변수 EVENT_WIFI_SSID·EVENT_WIFI_PASSWORD에서만 읽는다 (저장소·문서에 쓰지 않음).
"""
import html
import ipaddress
import os
import socket
from urllib.parse import quote

LOOPBACK_HOSTS = {"localhost", "127.0.0.1", "::1"}
CARDS_PER_PAGE = 4


def wifi_qr_text(ssid: str, password: str) -> str:
    """휴대폰 카메라가 읽는 Wi-Fi QR 문자열. 특수문자 \\ ; , : " 는 앞에 \\ 를 붙인다."""
    def escape(value: str) -> str:
        for ch in ("\\", ";", ",", ":", '"'):
            value = value.replace(ch, "\\" + ch)
        return value

    return f"WIFI:T:WPA;S:{escape(ssid)};P:{escape(password)};;"


def lan_ip() -> str:
    """기본 경로가 나가는 어댑터의 IP (패킷은 보내지 않음). 못 찾으면 127.0.0.1."""
    try:
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as probe:
            probe.connect(("192.168.50.1", 9))
            return probe.getsockname()[0]
    except OSError:
        return "127.0.0.1"


def public_host(request_host: str, port: int | None) -> str:
    """카드 QR에 넣을 서버 주소. 관제 PC에서 127.0.0.1로 열면 휴대폰이 못 쓰므로 EVENT_PUBLIC_HOST → LAN IP로 바꾼다."""
    host = (request_host or "").strip("[]").lower()
    is_loopback = host in LOOPBACK_HOSTS
    if not is_loopback:
        try:
            is_loopback = ipaddress.ip_address(host).is_loopback
        except ValueError:
            pass
    if not is_loopback:
        return f"{request_host}:{port}" if port else request_host
    configured = os.environ.get("EVENT_PUBLIC_HOST", "").strip()
    if configured:
        return configured
    return f"{lan_ip()}:{port}" if port else lan_ip()


_PAGE_STYLE = """
body { font-family: sans-serif; margin: 0; padding: 16px; background: #f4f1ea; color: #222; }
h1 { font-size: 22px; margin: 0 0 6px; }
p.hint { color: #555; font-size: 14px; margin: 0 0 14px; }
a.all { display: inline-block; background: #2f6fde; color: #fff; padding: 10px 16px; border-radius: 8px; text-decoration: none; margin-bottom: 14px; }
.grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(150px, 1fr)); gap: 10px; }
.grid a { display: block; background: #fff; border-radius: 8px; overflow: hidden; color: #2f6fde; text-decoration: none; font-size: 14px; text-align: center; }
.grid img { width: 100%; display: block; }
.grid span { display: block; padding: 6px; }
.empty { font-size: 18px; margin-top: 40px; text-align: center; }
"""


def photos_page(character_id: int, names: list[str]) -> str:
    title = f"{character_id}번 사진"
    if names:
        items = "\n".join(
            f'<a href="/photos/file/{quote(name)}" download="{html.escape(name)}">'
            f'<img loading="lazy" src="/photos/file/{quote(name)}" alt="사진 {i + 1}"><span>받기</span></a>'
            for i, name in enumerate(names))
        body = (f'<p class="hint">사진 {len(names)}장 · 아이폰은 사진을 길게 눌러 "사진 앱에 저장"을 누르세요.</p>'
                f'<a class="all" href="/photos/{character_id}.zip">모두 받기 (zip)</a>'
                f'<div class="grid">{items}</div>')
    else:
        body = '<p class="empty">아직 사진이 없어요.<br>VR에서 손 카메라로 찍으면 여기에 나와요.</p>'
    return (f'<!DOCTYPE html><html lang="ko"><head><meta charset="utf-8">'
            f'<meta name="viewport" content="width=device-width, initial-scale=1">'
            f'<title>{title}</title><style>{_PAGE_STYLE}</style></head>'
            f'<body><h1>{title}</h1>{body}</body></html>')


_CARD_STYLE = """
@page { size: A4; margin: 8mm; }
body { font-family: sans-serif; margin: 0; }
.page { display: grid; grid-template-columns: 1fr 1fr; grid-template-rows: 1fr 1fr; width: 194mm; height: 281mm; gap: 4mm; page-break-after: always; }
.card { border: 1px dashed #999; border-radius: 4mm; padding: 5mm; display: flex; flex-direction: column; align-items: center; }
.num { font-size: 22mm; font-weight: bold; line-height: 1; }
.qrs { display: flex; gap: 4mm; margin: 4mm 0; }
.qr { text-align: center; font-size: 4mm; font-weight: bold; }
.qr svg { width: 42mm; height: 42mm; display: block; }
.qr .missing { width: 42mm; height: 42mm; display: flex; align-items: center; justify-content: center; border: 1px solid #c33; color: #c33; font-size: 4mm; }
.note { font-size: 3.6mm; text-align: center; line-height: 1.5; }
.warn { background: #fee; color: #c33; padding: 6px 10px; margin: 8px; font-size: 14px; }
@media print { .warn { display: none; } }
"""


def cards_page(ids: list[int], page_base: str, ssid: str, password: str, make_svg) -> str:
    """make_svg(text) → <svg> 문자열 (segno). 번호마다 카드 한 장, A4 한 장에 4장(2×2)."""
    wifi_svg = make_svg(wifi_qr_text(ssid, password)) if ssid else None
    warn = "" if ssid else '<p class="warn">EVENT_WIFI_SSID·EVENT_WIFI_PASSWORD 환경 변수가 없어 Wi-Fi QR을 만들지 못했습니다.</p>'
    cards = []
    for number in ids:
        url = f"http://{page_base}/photos/{number}"
        wifi = wifi_svg if wifi_svg else '<div class="missing">설정 안 됨</div>'
        cards.append(
            f'<div class="card"><div class="num">{number}번</div>'
            f'<div class="qrs"><div class="qr">{wifi}① 와이파이 연결</div>'
            f'<div class="qr">{make_svg(url)}② 사진 받기</div></div>'
            f'<div class="note">휴대폰 카메라로 ①을 찍어 와이파이에 연결하고,<br>②를 찍어 내 사진을 받아요.<br>'
            f'"인터넷 없음"이 떠도 연결을 유지하세요.</div></div>')
    pages = "".join(
        f'<div class="page">{"".join(cards[i:i + CARDS_PER_PAGE])}</div>' for i in range(0, len(cards), CARDS_PER_PAGE))
    return (f'<!DOCTYPE html><html lang="ko"><head><meta charset="utf-8"><title>사진 카드</title>'
            f'<style>{_CARD_STYLE}</style></head><body>{warn}{pages}</body></html>')
