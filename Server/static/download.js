"use strict";

const $ = id => document.getElementById(id);
const dialog = $("instructions");
const packages = {
  exe: { title: "런처 설치 안내", prefix: "PaintWorldLauncher", ext: "exe", source: "launcher" },
  launcher: { title: "런처 ZIP", prefix: "Launcher", ext: "zip", source: "launcher" },
  paint: { title: "색칠 앱 ZIP", prefix: "PaintApp", ext: "zip", source: "paint" },
  game: { title: "게임(PC) ZIP", prefix: "GameClient", ext: "zip", source: "game" },
};
const sources = {
  launcher: { api: "/api/launcher", missing: "런처가 아직 승인되지 않았어요." },
  paint: { api: "/api/paintapp", missing: "색칠 앱 빌드가 없어요." },
  game: { api: "/api/gameclient", missing: "게임 빌드가 없어요." },
};
const pad = n => String(n).padStart(2, "0");
const filename = item => item.prefix + "_" + pad(pc) + "." + item.ext;
let pc = null;
let active = "exe";

function selectPc(value) {
  const input = $("custom");
  const text = value.trim();
  pc = /^[0-9]{1,2}$/.test(text) && Number(text) >= 1 ? Number(text) : null;
  const invalid = !!text && !pc;
  input.setAttribute("aria-invalid", String(invalid));
  $("error").textContent = invalid ? "PC 번호는 1부터 99까지의 숫자로 입력하세요." : "";
  for (const button of $("numbers").children)
    button.setAttribute("aria-pressed", String(Number(button.value) === pc));
  render();
}

for (let n = 1; n <= 20; n++) {
  const button = document.createElement("button");
  button.type = "button";
  button.value = n;
  button.textContent = pad(n);
  button.setAttribute("aria-label", "PC " + n + "번");
  button.onclick = () => {
    $("custom").value = "";
    selectPc(button.value);
  };
  $("numbers").append(button);
}
$("custom").oninput = e => selectPc(e.target.value);
$("custom").onkeydown = e => {
  if (e.key === "Enter" && pc && $("get").hasAttribute("href")) $("get").focus();
};

// 파일 이름과 링크는 이 PC에서 고른 번호와 미리 정해진 경로로만 만든다.
function updateLink(link, item) {
  const ready = !!pc && sources[item.source].state === "ready";
  link.setAttribute("aria-disabled", String(!ready));
  if (ready) {
    link.href = "/download/" + item.prefix + "_" + pc + "." + item.ext;
    link.download = filename(item);
  } else {
    link.removeAttribute("href");
    link.removeAttribute("download");
  }
}

function render() {
  $("choice").textContent = pc ? "PC " + pad(pc) + "번" : "PC 번호를 선택하세요";
  $("file").textContent = pc ? filename(packages.exe) : "선택한 번호로 설치 파일을 준비해요.";
  updateLink($("get"), packages.exe);
  const launcher = sources.launcher;
  $("availability").textContent = launcher.state === "ready" ? "Windows용 설치 파일 · EXE" : launcher.info;
  $("availability").classList.toggle("warn", ["missing", "error"].includes(launcher.state));
  for (const [key, source] of Object.entries(sources)) {
    const label = $(key + "Info");
    label.textContent = source.info;
    label.classList.toggle("missing", ["missing", "error"].includes(source.state));
  }
  if (dialog.open) renderGuide();
}

async function readSource(source) {
  const controller = new AbortController();
  const timeout = setTimeout(() => controller.abort(), 10000);
  try {
    const response = await fetch(source.api, { cache: "no-store", signal: controller.signal });
    const launcher = source === sources.launcher;
    if (launcher && response.status === 404) {
      source.state = "missing";
      source.info = source.missing;
      return;
    }
    if (!response.ok) throw new Error("HTTP " + response.status);
    const data = await response.json();
    if (launcher) {
      // 이 화면은 배포 여부만 확인한다. 실제 서명 검증은 설치 마법사가 맡는다.
      if (!data?.payload || !data.signature) throw new Error("Invalid manifest");
      source.info = "설정 파일 포함";
    } else {
      if (typeof data?.available !== "boolean") throw new Error("Invalid build response");
      if (!data.available) {
        source.state = "missing";
        source.info = source.missing;
        return;
      }
      const built = new Date(data.builtAt);
      source.info = data.sizeMB > 0 ? "약 " + data.sizeMB + " MB" : "1 MB 미만";
      if (Number.isFinite(built.getTime())) source.info += " · " + built.toLocaleDateString("ko-KR");
    }
    source.state = "ready";
  } catch {
    source.state = "error";
    source.info = "확인 실패 · 새로고침하세요.";
  } finally {
    clearTimeout(timeout);
    render();
  }
}

async function refresh() {
  $("refresh").disabled = true;
  $("live").textContent = "서버 확인 중";
  $("live").className = "";
  const list = Object.values(sources);
  for (const source of list) {
    source.state = "loading";
    source.info = "확인 중…";
  }
  render();
  await Promise.all(list.map(readSource));
  const errors = list.filter(s => s.state === "error").length;
  $("live").textContent = !errors ? "서버 연결됨" : errors === list.length ? "서버 확인 실패" : "일부 확인 실패";
  $("live").className = errors ? "warn" : "ok";
  $("refresh").disabled = false;
}

function renderGuide() {
  const item = packages[active];
  const source = sources[item.source];
  $("heading").textContent = item.title;
  $("description").textContent = pc ? "PC " + pad(pc) + "번 · " + filename(item) : "먼저 이 자리의 PC 번호를 선택하세요.";
  for (const key of Object.keys(packages)) $(key + "Steps").hidden = key !== active;
  $("verify").hidden = item.source !== "launcher";
  $("unzip").hidden = active !== "launcher";
  $("commandRow").hidden = !pc;
  const exe = active === "launcher" ? "PaintWorldLauncher.exe" : filename(packages.exe);
  $("command").textContent = pc ? "Get-FileHash -Algorithm SHA256 -LiteralPath .\\" + exe : "";
  $("zipAction").hidden = active === "exe";
  if (active === "exe") return;
  $("pick").hidden = !!pc;
  $("zip").hidden = !pc;
  $("zipFile").textContent = source.state === "ready" && active !== "launcher" ?
    source.info + " · 처음 받을 때는 압축하는 데 시간이 걸릴 수 있어요." : source.info;
  if (source.state === "missing") {
    const action = { paint: "Tools/Build/Paint App (Windows)", game: "Tools/Build/Build Windows Client" };
    $("zipFile").textContent += active === "launcher" ? " 선생님께 배포 승인을 요청하세요." :
      " 선생님이 " + action[active] + "에서 빌드한 뒤 다시 확인하세요.";
  }
  updateLink($("zip"), item);
}

function showGuide(key) {
  active = key;
  $("request").textContent = $("copyState").textContent = "";
  renderGuide();
  dialog.showModal();
  dialog.scrollTop = 0;
}

$("guide").onclick = () => showGuide("exe");
for (const card of document.querySelectorAll("[data-package]"))
  card.onclick = () => showGuide(card.dataset.package);
$("pick").onclick = () => {
  dialog.close();
  $("numbers").firstElementChild.focus();
};
$("get").onclick = e => {
  if (!e.currentTarget.hasAttribute("href")) return;
  showGuide("exe");
};
$("zip").onclick = e => {
  if (e.currentTarget.hasAttribute("href"))
    $("request").textContent = "브라우저 다운로드 목록에서 진행 상황을 확인하세요.";
};
$("copy").onclick = async () => {
  const command = $("command");
  try {
    await navigator.clipboard.writeText(command.textContent);
    $("copyState").textContent = "명령을 복사했습니다.";
  } catch {
    // 행사장 HTTP 주소에서는 클립보드 API를 사용할 수 없는 경우가 있다.
    const range = document.createRange();
    range.selectNodeContents(command);
    const selection = window.getSelection();
    selection.removeAllRanges();
    selection.addRange(range);
    $("copyState").textContent = "선택된 명령을 Ctrl+C로 복사하세요.";
  }
};

$("local").hidden = !["localhost", "127.0.0.1", "[::1]"].includes(location.hostname);
$("origin").textContent = location.origin;
$("refresh").onclick = refresh;
$("custom").value = "";
selectPc("");
refresh();
