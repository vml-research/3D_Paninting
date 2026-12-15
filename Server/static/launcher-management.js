// 학생 PC 관리 화면 (지시서 043). 서버 PC 루프백에서만 열린다. 사용자 입력·기기 값은 모두 textContent로 표시한다.
"use strict";

let state = null;
let page = "overview";
let sending = false;
let revision = 0;
const expanded = new Set();
const dirtyFields = new Set();
const actionButton = id => document.querySelector(`[data-act="${id}"]`);
const selected = new Set();
const $ = id => document.getElementById(id);

function el(tag, text, cls) {
  const node = document.createElement(tag);
  if (text !== undefined && text !== null) node.textContent = String(text);
  if (cls) node.className = cls;
  return node;
}

function say(text, bad) {
  $("message").textContent = text || "";
  $("message").className = "message" + (bad ? " bad" : "");
}

async function act(body, confirmText) {
  if (!state || sending || (confirmText && !confirm(confirmText))) return null;
  const draftedTargets = $("targets").value;
  sending = true;
  try {
    const response = await fetch("/api/launcher/manage/action", {
      method: "POST", headers: { "Content-Type": "application/json", "X-CSRF-Token": state.csrf },
      body: JSON.stringify(body),
    });
    const data = await response.json();
    if (!response.ok) { say(typeof data.detail === "string" ? data.detail : "실패했습니다.", true); return null; }
    if (body.action === "preview_update") return data;
    if (body.action === "set_targets" && draftedTargets === $("targets").value) dirtyFields.delete("targets");
    if (body.action === "set_concurrency" && body.value === +$("concurrency").value) dirtyFields.delete("concurrency");
    const result = body.action === "retry" ? `재시도 요청 ${data.count}건` :
      body.action === "approve_window" ? `등록 승인 ${data.approved.length}대` :
      body.action === "update" ? `업데이트 요청 ${data.count}건` : "완료했습니다.";
    say(data.message || result);
    await refresh();
    return data;
  } catch (e) {
    say(`요청 결과를 확인하지 못했습니다. PC 상태를 확인하세요. (${e.message})`, true);
    return null;
  } finally {
    sending = false;
  }
}

function parsePcs(text) {
  const result = new Set();
  for (const part of text.split(",").map(s => s.trim()).filter(Boolean)) {
    const m = part.match(/^(\d+)(?:-(\d+))?$/);
    if (!m) throw new Error(`번호를 읽지 못했습니다: ${part}`);
    const a = +m[1], b = m[2] ? +m[2] : a;
    if (!(a >= 1 && b >= 1 && a <= 99 && b <= 99)) throw new Error("PC 번호는 1~99 사이로 입력하세요.");
    for (let n = Math.min(a, b); n <= Math.max(a, b); n++) result.add(n);
  }
  return [...result].sort((x, y) => x - y);
}

function formatPcs(list) {
  const out = [];
  for (let i = 0; i < list.length; i++) {
    let j = i;
    while (j + 1 < list.length && list[j + 1] === list[j] + 1) j++;
    out.push(i === j ? `${list[i]}` : `${list[i]}-${list[j]}`);
    i = j;
  }
  return out.join(",");
}

const pad = n => String(n).padStart(2, "0");
const mb = b => `${(b / 1e6).toFixed(0)} MB`;

function appCell(row, id) {
  const td = el("td");
  const app = row.apps[id];
  if (!app) { td.textContent = "—"; return td; }
  if (app.state === "granted") {
    td.textContent = app.progress !== null ? `받는 중 ${app.progress}% ` : "받는 중 ";
    if (app.progress !== null) { const p = el("progress"); p.max = 100; p.value = app.progress; td.append(p); }
  } else if (app.state === "queued") {
    td.textContent = app.queue === null ? "순서 대기" : `순서 대기 (앞에 ${app.queue}대)`;
  } else if (app.match) {
    td.textContent = app.run === "verified" ? "일치·실행 확인" : "일치";
    td.className = "ok";
  } else if (app.installed) {
    td.textContent = `다름 (${app.installed})`;
    td.className = "bad";
  } else {
    td.textContent = row.lastReport === null ? "—" : "미설치";
  }
  return td;
}

function matchesFilter(row, filter) {
  if (filter === "pending") return row.devices.some(d => d.status !== "approved");
  if (filter === "unchecked") return row.inTargets && !row.runVerified;
  if (filter === "progress") return Object.values(row.apps).some(a => a.state);
  if (filter === "failed") return row.errors.length > 0;
  if (filter === "offline") return !row.online;
  if (filter === "duplicate") return row.duplicate;
  return true;
}

function detailRow(row) {
  const tr = el("tr", null, "detail-row");
  const td = el("td");
  td.colSpan = 9;
  const lines = [];
  for (const [id, app] of Object.entries(row.apps)) {
    lines.push(`${id}: 목표 ${app.target} / 설치 ${app.installed || "없음"} / 실행 확인 ${app.run}`);
  }
  if (row.freeBytes !== null && row.freeBytes !== undefined) lines.push(`디스크 여유 ${mb(row.freeBytes)}`);
  for (const e of row.errors) lines.push(`오류 ${e.target}: ${e.error} (작업 ${e.jobId}) → [PC 현황]에서 실패 전체 재시도를 선택하세요.`);
  if (row.gameHttps) lines.push("게임은 HTTP 서버 주소가 필요해요: 런처 설정의 서버 주소를 http://로 바꾸세요.");
  td.append(el("div", lines.join("\n"), "detail"));
  for (const d of row.devices) {
    const line = el("div", `설치 ${d.short} · ${d.status === "approved" ? "승인됨" : "등록 대기"} · 지문 ${d.fingerprint} · 첫 신청 ${d.firstSeen}`
      + (d.inWindow ? " · 등록 창 안" : " · 등록 창 밖") + (d.reRegistration ? " · 재설치/번호 변경" : ""), "bar");
    if (d.status !== "approved") {
      const b = el("button", "지문 대조 후 승인");
      b.onclick = () => act({ action: "approve_device", deviceId: d.deviceId },
        `${pad(row.pcId)}번 PC 런처 화면의 지문이 ${d.fingerprint}과(와) 같습니까?`);
      line.append(b);
    }
    const r = el("button", "연결 해제");
    r.onclick = () => act({ action: "revoke_device", deviceId: d.deviceId }, `${pad(row.pcId)}번 설치 ${d.short}의 연결을 해제할까요?`);
    line.append(r);
    td.append(line);
  }
  const conn = el("div", "게임 접속 (운영자가 실제 PC에서 확인): ", "bar");
  for (const [state, label] of [["ok", "접속 확인"], ["fail", "접속 실패"], ["unknown", "미확인으로"]]) {
    const b = el("button", label);
    b.onclick = () => act({ action: "connectivity", pcId: row.pcId, state });
    conn.append(b);
  }
  td.append(conn);
  tr.append(td);
  return tr;
}

function render() {
  const s = state;
  const approved = s.approved;
  const freeze = s.settings.freeze;
  $("headline").textContent = [
    approved ? `승인 r${approved.revision}` : "승인 없음",
    freeze ? `행사 고정 r${freeze.revision}` : "행사 고정 꺼짐",
    s.phases[s.settings.phase],
    s.settings.management ? (approved && approved.managementRequired ? "관리 모드" : "관리 모드 전환 대기 (승인 필요)") : "단독 모드",
    s.window ? `등록 창 열림 ${Math.ceil(s.window.remaining / 60)}분` : "등록 창 닫힘",
    `전송 ${s.streams}/${s.settings.concurrency}`,
  ].join(" · ");
  const c = s.summary;
  const counts = $("counts");
  counts.replaceChildren();
  for (const [label, value] of [["대상", c.targets], ["연결", c.connected], ["설치 일치", c.installMatch],
    ["실행 확인", c.runVerified], ["실패", c.failed], ["미접속", c.offline]]) {
    const span = el("span", label);
    if (value) span.className = label === "실패" ? "bad" : ["연결", "실행 확인"].includes(label) ? "good" : "";
    span.append(el("b", value));
    counts.append(span);
  }
  $("pending").textContent = s.rows.filter(row => matchesFilter(row, "pending")).length || "";
  $("windowState").textContent = s.window ? `등록 중 · ${Math.ceil(s.window.remaining / 60)}분 남음` : "등록 종료";
  actionButton("freeze").hidden = !!freeze;
  actionButton("unfreeze").hidden = !freeze;
  actionButton("freeze").disabled = !approved;
  actionButton("approve-window").disabled = actionButton("close-window").disabled = !s.window;
  actionButton("prepare").disabled = s.task.running;
  actionButton("update-all").disabled = !approved || !s.settings.targets.length;
  actionButton("retry").disabled = !s.rows.some(r => r.errors.length);
  const cand = $("candidate");
  const keep = cand.value;
  if (document.activeElement !== cand) {
    cand.replaceChildren(...s.candidates.map(r => {
      const o = el("option", `${r.releaseId} ${r.notes || ""}`);
      o.value = r.releaseId;
      return o;
    }));
    if (s.candidates.some(r => r.releaseId === keep)) cand.value = keep;
    if (!s.candidates.length) cand.append(el("option", "승인할 후보 없음"));
  }
  cand.disabled = actionButton("approve").disabled = !s.candidates.length;
  const phase = $("phase");
  phase.disabled = false;
  if (!phase.options.length) {
    for (const [k, v] of Object.entries(s.phases)) { const o = el("option", v); o.value = k; phase.append(o); }
  }
  phase.value = s.settings.phase;
  if (!dirtyFields.has("targets")) $("targets").value = formatPcs(s.settings.targets);
  if (!dirtyFields.has("concurrency")) $("concurrency").value = s.settings.concurrency;
  $("keyState").textContent = `관리 응답 키: ${s.managementKey}`;
  $("approvedDetail").textContent = approved
    ? `현재 승인 r${approved.revision} (${approved.releaseId})\n런처 EXE SHA-256: ${approved.launcherSha256}\n설치 확인 코드: ${approved.installCode}\n`
      + approved.apps.map(a => `${a.name}: ${a.available ? a.version : "제외"}`).join("\n")
      + "\n\n승인 이력\n" + s.history.map(h => `r${h.revision} ${h.releaseId} ${h.approvedAt} ${h.installCode}${h.managementRequired ? " 관리" : ""}`).join("\n")
    : "승인된 배포가 없습니다.";
  $("task").textContent = s.task.running ? `배포 준비 중…\n${s.task.log.join("\n")}`
    : s.task.error ? `배포 준비 실패: ${s.task.error}` : s.task.result ? `배포 준비 완료: ${s.task.result}` : "";
  $("jobs").textContent = s.jobs.length ? s.jobs.map(j => `${j.jobId} r${j.revision} ${j.createdAt} ${formatPcs(j.pcIds)} `
    + Object.entries(j.counts).map(([k, v]) => `${k} ${v}`).join(", ")).join("\n") : "업데이트 기록이 없습니다.";

  renderRows();
}

function visibleRows() {
  const number = $("search").value.trim();
  return state.rows.filter(row => matchesFilter(row, $("filter").value) &&
    (!number || pad(row.pcId) === number.padStart(2, "0")));
}

function selectable(row) {
  return page === "overview" && row.inTargets && !row.duplicate;
}

function syncSelection(rows) {
  const ids = new Set(rows.filter(selectable).map(row => row.pcId));
  for (const id of selected) if (!ids.has(id)) selected.delete(id);
  const all = $("checkAll");
  all.disabled = !ids.size;
  all.checked = !!ids.size && ids.size === selected.size;
  all.indeterminate = !!selected.size && !all.checked;
  $("visible").textContent = `${rows.length}대 표시`;
  const updateSelected = actionButton("update-selected");
  updateSelected.textContent = `선택 업데이트 (${selected.size})`;
  updateSelected.disabled = !selected.size || !state.approved;
}

function renderRows() {
  if (!state || $("devices").hidden) return;
  const rows = visibleRows();
  syncSelection(rows);
  const tbody = $("rows");
  const focus = document.activeElement;
  const focusKey = tbody.contains(focus) ? focus.dataset.focus : null;
  const fragment = document.createDocumentFragment();
  if (!rows.length) {
    const tr = el("tr");
    const td = el("td", "조건에 맞는 PC가 없습니다.", "empty");
    td.colSpan = 9;
    tr.append(td);
    fragment.append(tr);
  }
  for (const row of rows) {
    const tr = el("tr");
    const check = el("input");
    check.type = "checkbox";
    check.disabled = !selectable(row);
    check.checked = selected.has(row.pcId);
    tr.classList.toggle("chosen", check.checked);
    check.dataset.focus = "select-" + row.pcId;
    check.setAttribute("aria-label", `${pad(row.pcId)}번 선택`);
    check.onchange = () => {
      check.checked ? selected.add(row.pcId) : selected.delete(row.pcId);
      tr.classList.toggle("chosen", check.checked);
      syncSelection(rows);
    };
    const tdc = el("td");
    if (page === "overview") tdc.append(check);
    tr.append(tdc, el("td", pad(row.pcId) + (row.inTargets ? "" : " (대상 밖)")));
    const launcher = el("td", row.launcher === null ? "—" : row.launcher ? "일치" : "다름", row.launcher ? "ok" : row.launcher === false ? "bad" : "");
    tr.append(launcher, appCell(row, "paint"), appCell(row, "game"));
    tr.append(el("td", row.game === "ok" ? "접속 확인" : row.game === "fail" ? "접속 실패" : "미확인", row.game === "ok" ? "ok" : row.game === "fail" ? "bad" : ""));
    const stateCell = el("td", row.stateText, row.errors.length || row.duplicate ? "bad" : row.ready ? "ok" : "");
    tr.append(stateCell, el("td", row.lastReport === null ? "기록 없음" : `${row.lastReport}초 전`));
    const more = el("button", expanded.has(row.pcId) ? "접기" : "자세히");
    more.dataset.focus = "detail-" + row.pcId;
    more.setAttribute("aria-expanded", String(expanded.has(row.pcId)));
    more.onclick = () => {
      expanded.has(row.pcId) ? expanded.delete(row.pcId) : expanded.add(row.pcId);
      renderRows();
    };
    const tdm = el("td");
    tdm.append(more);
    tr.append(tdm);
    fragment.append(tr);
    if (expanded.has(row.pcId)) {
      const detail = detailRow(row);
      detail.querySelectorAll("button").forEach((b, i) => b.dataset.focus = `action-${row.pcId}-${i}`);
      fragment.append(detail);
    }
  }
  tbody.replaceChildren(fragment);
  if (focusKey) tbody.querySelector(`[data-focus="${focusKey}"]`)?.focus({ preventScroll: true });
}

async function refresh() {
  const request = ++revision;
  try {
    const response = await fetch("/api/launcher/manage/status", { cache: "no-store" });
    if (!response.ok) throw new Error((await response.json().catch(() => ({}))).detail || response.status);
    const next = await response.json();
    if (request !== revision) return;
    state = next;
    render();
    $("live").className = "";
    $("live").textContent = "서버 연결됨";
  } catch (e) {
    if (request !== revision) return;
    $("live").className = "bad";
    $("live").textContent = `갱신 실패 · 재연결 중 (${e.message})`;
  }
}

async function update(pcIds) {
  if (!pcIds.length) { say("선택한 PC가 없습니다.", true); return; }
  const plan = await act({ action: "preview_update", pcIds });
  if (!plan) return;
  const text = `r${plan.revision}로 ${formatPcs(pcIds)}번을 업데이트합니다.\n받을 파일 ${plan.count}개, 약 ${mb(plan.bytes)}`
    + (plan.upToDate.length ? `\n이미 최신: ${formatPcs(plan.upToDate)}` : "")
    + (plan.offline.length ? `\n연결 대기: ${formatPcs(plan.offline)}` : "")
    + (plan.check.length ? `\n확인 필요(중복·미등록, 제외): ${formatPcs(plan.check)}` : "")
    + "\n실행 중인 앱은 끝날 때까지 보류합니다. 저장할까요?";
  if (plan.count === 0) { say("받을 파일이 없습니다 (모두 최신이거나 확인 필요)."); return; }
  await act({ action: "update", pcIds }, text);
}

const handlers = {
  "prepare": () => {
    const notes = prompt("변경 내용 (학생에게 보이지 않음, 500자까지)", "");
    if (notes === null) return;
    const appsFrom = prompt("이전 후보의 앱을 그대로 쓰려면 후보 ID (보통은 비움)", "");
    if (appsFrom === null) return;
    act({ action: "prepare", notes, appsFrom });
  },
  "approve": () => {
    const id = $("candidate").value;
    if (!id) { say("승인할 후보가 없습니다.", true); return; }
    const c = state.candidates.find(r => r.releaseId === id);
    if (!c) { say("배포 후보를 다시 선택해 주세요.", true); return; }
    const text = `후보 ${id}를 승인합니다.\n변경 내용: ${c.notes || "(없음)"}\n런처 ${c.launcher.version} ${mb(c.launcher.bytes)}\n`
      + c.apps.map(a => `${a.name}: ${a.available ? `${a.version} ${mb(a.bytes)}` : "제외"}`).join("\n")
      + "\n\n먼저 임시 서버·시험 PC에서 확인했습니까?";
    if (!confirm(text)) return;
    const body = { action: "approve", releaseId: id };
    if (!state.history.length) {
      const code = prompt("처음 승인: 학생 PC 관리자 잠금 코드를 정하세요 (비우면 서버 환경 변수 LAUNCHER_ADMIN_CODE)", "");
      if (code === null) return;
      if (code) body.adminCode = code;
    }
    act(body).then(r => { if (r) say(`승인 r${r.revision} 완료 · 설치 확인 코드 ${r.installCode}` + (r.backupError ? ` · 백업 실패: ${r.backupError}` : "")); });
  },
  "update-all": () => update(state.settings.targets),
  "update-selected": () => update([...selected].sort((a, b) => a - b)),
  "retry": () => act({ action: "retry", jobId: null }, "현재 필터와 관계없이 모든 실패 건을 재시도합니다. 학생이 취소한 건은 제외합니다."),
  "freeze": () => {
    const notReady = state.rows.filter(r => r.inTargets && (!r.online || r.errors.length || !r.runVerified || r.game !== "ok"));
    act({ action: "freeze" }, `현재 승인본으로 고정합니다.\n미접속·실패·실행 미확인·게임 접속 미확인 자리: ${formatPcs(notReady.map(r => r.pcId)) || "없음"}\n계속할까요?`);
  },
  "unfreeze": () => {
    const answer = prompt("고정을 풀려면 '고정 해제'라고 입력하세요.");
    if (answer !== null) act({ action: "unfreeze", confirm: answer });
  },
  "window": () => act({ action: "open_window" }),
  "close-window": () => act({ action: "close_window" }),
  "approve-window": () => act({ action: "approve_window" }, "등록 창 안에서 처음 신청했고 번호가 겹치지 않는 자리만 승인합니다."),
  "targets": () => { try { act({ action: "set_targets", pcIds: parsePcs($("targets").value) }); } catch (e) { say(e.message, true); } },
  "concurrency": () => act({ action: "set_concurrency", value: +$("concurrency").value }),
  "enable-management": () => act({ action: "enable_management" }, "관리 모드를 준비합니다. 관리 지원 런처를 단독 모드로 먼저 배포·확인했습니까?"),
  "disable-management": () => act({ action: "disable_management" }, "관리 모드 끄기를 준비합니다. 새로 승인해야 적용됩니다."),
  "rotate-key": () => act({ action: "rotate_key" }, "관리 응답 키를 새로 만듭니다. 다시 승인할 때까지 관리 응답이 멈춥니다. 계속할까요?"),
};

function showPage(next) {
  if (page === next) return;
  page = next;
  for (const tab of document.querySelectorAll("[data-page]")) {
    const active = tab.dataset.page === page;
    $(tab.dataset.page).hidden = !active;
    if (active) tab.setAttribute("aria-current", "page");
    else tab.removeAttribute("aria-current");
  }
  $("devices").hidden = !["overview", "registration"].includes(page);
  $("updates").hidden = $("checkAll").hidden = $("event").hidden = page !== "overview";
  $("filter").value = page === "registration" ? "pending" : "all";
  $("search").value = "";
  selected.clear();
  expanded.clear();
  if (page === "registration" && state) {
    for (const row of visibleRows()) expanded.add(row.pcId);
  }
  renderRows();
}

document.addEventListener("DOMContentLoaded", () => {
  for (const button of document.querySelectorAll("[data-page]"))
    button.onclick = () => showPage(button.dataset.page);
  for (const button of document.querySelectorAll("button[data-act]")) {
    button.onclick = () => {
      if (!state) { say("서버 연결을 기다려 주세요.", true); return; }
      if (!sending) handlers[button.dataset.act]();
    };
  }
  for (const id of ["targets", "concurrency"]) $(id).oninput = () => dirtyFields.add(id);
  $("phase").onchange = async e => {
    const phase = e.target.value;
    e.target.value = state.settings.phase;
    await act({ action: "set_phase", phase },
      `체험 단계를 '${state.phases[phase]}'(으)로 바꿉니다. 실행 중인 앱은 끄지 않습니다.`);
    e.target.value = state.settings.phase;
  };
  $("filter").onchange = $("search").oninput = renderRows;
  $("checkAll").onchange = e => {
    if (!state) return;
    selected.clear();
    if (e.target.checked) for (const row of visibleRows().filter(selectable)) selected.add(row.pcId);
    renderRows();
  };
  refresh();
  setInterval(() => { if (!document.hidden && !sending) refresh(); }, 2000);
});
