"""조별 사진 카드 인쇄·관리와 휴대폰 수령 화면."""
import ipaddress
import os
import socket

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
button { border:none; font-size:16px; background: #2f6fde; color: #fff; padding: 10px 16px; border-radius: 8px; text-decoration: none; margin-bottom: 14px; }
.grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(150px, 1fr)); gap: 10px; }
.grid a { display: block; background: #fff; border-radius: 8px; overflow: hidden; color: #2f6fde; text-decoration: none; font-size: 14px; text-align: center; }
.grid img { width: 100%; display: block; }
.grid span { display: block; padding: 6px; }
.empty { font-size: 18px; margin-top: 40px; text-align: center; }
"""


def photos_page() -> str:
    # 프래그먼트는 HTTP 요청에 포함되지 않는다. 파일 요청에도 코드는 헤더로만 전달한다.
    return """<!DOCTYPE html><html lang="ko"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>내 사진</title><style>""" + _PAGE_STYLE + """</style></head>
<body><h1>내 사진</h1><p id="hint">사진을 확인하고 있어요.</p>
<button id="all" hidden>모두 받기 (ZIP)</button><div class="grid"></div>
<noscript>사진을 받으려면 브라우저에서 자바스크립트를 켜 주세요.</noscript>
<script>
window.addEventListener('hashchange', () => location.reload());
const code = location.hash.slice(1);
const hint = document.querySelector('#hint'), all = document.querySelector('#all');
async function get(path) {
  if (!/^[A-Za-z0-9_-]{32}$/.test(code)) throw Error();
  const response = await fetch(path, {headers:{'X-Photo-Code':code},cache:'no-store',redirect:'error'});
  if (!response.ok) throw Error();
  return response;
}
function failed() {
  hint.textContent='사진을 열 수 없어요. 행사 Wi-Fi와 카드, 수령 시간을 확인하고 다시 시도해 주세요.';
}
async function load() {
  const data = await (await get('/api/photos/view')).json();
  document.querySelector('h1').textContent=data.group+' '+data.number+'번 사진';
  hint.textContent=data.files.length ? '사진 '+data.files.length+'장 · 아이폰은 사진을 길게 눌러 저장하세요.' :
    '아직 사진이 없어요. 촬영 후 새로고침해 주세요.';
  all.hidden=!data.files.length;
  all.onclick=async()=>{
    try {
      const link=document.createElement('a');
      link.href=URL.createObjectURL(await (await get('/photos/all.zip')).blob());
      link.download=data.group+'_'+data.number+'.zip';
      link.click();
      setTimeout(()=>URL.revokeObjectURL(link.href),60000);
    } catch { failed(); }
  };
  for (const name of data.files) {
    const link=document.createElement('a'), img=document.createElement('img');
    link.download=name;
    link.href=img.src=URL.createObjectURL(await (await get('/photos/file/'+encodeURIComponent(name))).blob());
    img.alt='사진 받기';
    link.append(img,'받기');
    document.querySelector('.grid').append(link);
  }
}
load().catch(failed);
</script></body></html>"""


def wifi_warning(ssid, password):
    missing = [name for name, value in (("EVENT_WIFI_SSID", ssid), ("EVENT_WIFI_PASSWORD", password))
               if not value.strip()]
    return '<p class="warn">설정 누락 · ' + ', '.join(missing) + ' — Wi-Fi QR이 생성되지 않습니다.</p>' if missing else ""


def screen_qrs(code: str, port: int | None) -> tuple[str, str]:
    """학생 PC에는 인쇄 카드와 같은 내용의 PNG만 돌려준다."""
    import base64
    import io
    import segno

    def png(text):
        stream = io.BytesIO()
        segno.make_qr(text, error="m").save(stream, kind="png", scale=6, border=4)
        return base64.b64encode(stream.getvalue()).decode("ascii")

    ssid = os.getenv("EVENT_WIFI_SSID", "")
    password = os.getenv("EVENT_WIFI_PASSWORD", "")
    wifi = "" if wifi_warning(ssid, password) else png(wifi_qr_text(ssid, password))
    return wifi, png(f"http://{public_host('127.0.0.1', port)}/photos/view#{code}")


def management(event, confirmation, ssid, password, pending):
    from photo_sessions import GROUPS

    active = event and event["active"]
    opened = event and not event["closed"]
    status = "수령 가능" if opened else ("수령 종료" if event else "미발급")
    def button(action, label):
        return f'<button name="action" value="{action}">{label}</button>'

    controls = ""
    if opened:
        controls += '<section><h3>색칠 앱 · 내 사진 받기</h3>'
        controls += '<p>앱을 켠 뒤 이 화면을 새로고침하세요. 준비한 자리와 확인 번호가 맞는지 확인하고 승인하세요.</p>'
        approved = event.get("stations", {})
        for label, seats in (("승인 대기", pending), ("승인됨", approved)):
            controls += f'<p><b>{label} {len(seats)}대</b></p>'
            for seat in sorted(seats, key=int):
                controls += f'<span>{int(seat)}번 · {seats[seat][:6].upper()} '
                controls += button("remove-" + seat, "해제") + '</span> '
        controls += '<a href="/photos/cards">새로고침</a>'
        if pending:
            controls += button("approve", "대기 중인 PC 일괄 승인")
        controls += '</section>'
        for key, group in GROUPS.items():
            controls += (f'<section><b>{group}</b> <a href="/photos/cards?group={key}">1~20번 인쇄</a>'
                         + button(key, f"{group} 촬영 시작·전환") + "</section>")
        controls += button("pause", "촬영 중지") + button("close", "수령 종료 · 모든 카드 만료")
    else:
        controls = button("issue", "새 행사 카드 발급 · 오전과 오후")
    return f"""<!DOCTYPE html><html lang="ko"><meta charset="utf-8"><title>사진 카드 관제</title>
<style>body{{font:18px/1.6 sans-serif;max-width:720px;margin:5vh auto;padding:20px;color:#18364a}}
section{{border-top:1px solid #ccc;padding:16px 0}}a,button{{font:inherit;margin:8px;padding:10px 16px}}
button{{border:none;border-radius:6px;background:#145755;color:white;cursor:pointer}}
button[value=close],.warn{{color:#a12323;background:#fff0ed}}</style>
<h1>사진 카드 관제</h1><h2>현재 촬영 · {GROUPS.get(active, "중지")}　 /　 {status}</h2>
{wifi_warning(ssid, password)}
<p>촬영 중인 조의 QR이 승인된 색칠 앱에 표시됩니다. 종이 카드는 필요할 때만 인쇄하세요.</p>
<form method="post" action="/photos/cards" onsubmit="return confirm(event.submitter.textContent+' 작업을 진행할까요?')">
<input type="hidden" name="confirmation" value="{confirmation}">{controls}</form>
<p>교대 전 모든 기기의 미전송 사진을 확인하고 카메라를 닫으세요. 조를 바꾼 뒤 다시 열어 주세요.</p>
<p>카드 소지자는 사진을 받을 수 있습니다. 수령을 종료하면 기존 카드와 미전송 업로드가 만료됩니다.</p></html>"""


_CARD_STYLE = """
@page { size: A4; margin: 8mm; }
body { font-family: sans-serif; margin: 0; }
.page { display: grid; grid-template-columns: 1fr 1fr; grid-template-rows: 1fr 1fr; width: 194mm; height: 280mm; gap: 4mm; page-break-after: always; }
.card { border: 1px dashed #999; border-radius: 4mm; padding: 4mm 2mm; display: flex; flex-direction: column; align-items: center; }
.num { font-size: 14mm; font-weight: bold; line-height: 1; }
.qrs { display: flex; gap: 4mm; margin: 4mm 0; }
.qr { text-align: center; font-size: 4mm; font-weight: bold; }
.qr svg { width: 42mm; height: 42mm; display: block; }
.qr .missing { width: 42mm; height: 42mm; display: flex; align-items: center; justify-content: center; border: 1px solid #c33; color: #c33; font-size: 4mm; }
.note { font-size: 3.6mm; text-align: center; line-height: 1.5; }
.warn { background: #fee; color: #c33; padding: 6px 10px; margin: 8px; font-size: 14px; }
.page:last-child { page-break-after: auto; }
@media print { .warn, nav { display: none; } }
"""


def cards_page(ids: range, page_base: str, ssid: str, password: str, make_svg, group: str, codes: list[str]) -> str:
    """make_svg(text) → <svg> 문자열 (segno). 번호마다 카드 한 장, A4 한 장에 4장(2×2)."""
    warn = wifi_warning(ssid, password)
    wifi_svg = None if warn else make_svg(wifi_qr_text(ssid, password))
    cards = []
    for number in ids:
        url = f"http://{page_base}/photos/view#{codes[number - 1]}"
        wifi = wifi_svg if wifi_svg else '<div class="missing">설정 안 됨</div>'
        cards.append(
            f'<div class="card"><div class="num">{group} {number}번</div>'
            f'<div class="qrs"><div class="qr">{wifi}① 와이파이 연결</div>'
            f'<div class="qr">{make_svg(url)}② 사진 받기</div></div>'
            f'<div class="note">휴대폰 카메라로 ①을 찍어 와이파이에 연결하고,<br>②를 찍어 내 사진을 받아요.<br>'
            f'"인터넷 없음"이 떠도 연결을 유지하세요.<br>카드를 다른 사람과 공유하지 마세요.</div></div>')
    pages = "".join(
        f'<div class="page">{"".join(cards[i:i + CARDS_PER_PAGE])}</div>' for i in range(0, len(cards), CARDS_PER_PAGE))
    return (f'<!DOCTYPE html><html lang="ko"><head><meta charset="utf-8"><title>사진 카드</title>'
            f'<style>{_CARD_STYLE}</style></head><body><nav><a href="/photos/cards">관제로</a> '
            f'<button onclick="window.print()">{group} 카드 인쇄</button></nav>{warn}{pages}</body></html>')
