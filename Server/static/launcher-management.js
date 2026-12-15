// 학생 PC 관리 화면 (지시서 043). 서버 PC 루프백에서만 열린다. 사용자 입력·기기 값은 모두 textContent로 표시한다.
"use strict";

let state = null;
const open = new Set();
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
  if (confirmText && !confirm(confirmText)) return null;
  const response = await fetch("/api/launcher/manage/action", {
    method: "POST", headers: { "Content-Type": "application/json", "X-CSRF-Token": state ? state.csrf : "" },
    body: JSON.stringify(body),
  });
  const data = await response.json().catch(() => ({}));
  if (!response.ok) { say(typeof data.detail === "string" ? data.detail : "실패했습니다.", true); return null; }
  say(data.message || "완료했습니다.");
  await refresh();
  return data;
}

function parsePcs(text) {
  const result = new Set();
  for (const part of text.split(",").map(s => s.trim()).filter(Boolean)) {
    const m = part.match(/^(\d+)(?:-(\d+))?$/);
    if (!m) throw new Error(`번호를 읽지 못했습니다: ${part}`);
    const a = +m[1], b = m[2] ? +m[2] : a;
    for (let n = Math.min(a, b); n <= Math.max(a, b); n++) if (n >= 1 && n <= 99) result.add(n);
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
  if (!app) { td.textContent = row.online ? "—" : "—"; return td; }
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
  for (const e of row.errors) lines.push(`오류 ${e.target}: ${e.error} (작업 ${e.jobId}) → [실패 재시도]로 다시 받습니다.`);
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
    span.append(el("b", value));
    counts.append(span);
  }
  const cand = $("candidate");
  const keep = cand.value;
  cand.replaceChildren(...s.candidates.map(r => {
    const o = el("option", `${r.releaseId} ${r.notes || ""}`);
    o.value = r.releaseId;
    return o;
  }));
  if (keep) cand.value = keep;
  const phase = $("phase");
  if (!phase.options.length) {
    for (const [k, v] of Object.entries(s.phases)) { const o = el("option", v); o.value = k; phase.append(o); }
  }
  if (document.activeElement !== phase) phase.value = s.settings.phase;
  if (document.activeElement !== $("targets")) $("targets").value = formatPcs(s.settings.targets);
  if (document.activeElement !== $("concurrency")) $("concurrency").value = s.settings.concurrency;
  $("keyState").textContent = `관리 응답 키: ${s.managementKey}`;
  $("approvedDetail").textContent = approved
    ? `현재 승인 r${approved.revision} (${approved.releaseId})\n런처 EXE SHA-256: ${approved.launcherSha256}\n설치 확인 코드: ${approved.installCode}\n`
      + approved.apps.map(a => `${a.name}: ${a.available ? a.version : "제외"}`).join("\n")
      + "\n\n승인 이력\n" + s.history.map(h => `r${h.revision} ${h.releaseId} ${h.approvedAt} ${h.installCode}${h.managementRequired ? " 관리" : ""}`).join("\n")
    : "승인된 배포가 없습니다.";
  $("task").textContent = s.task.running ? `배포 준비 중…\n${s.task.log.join("\n")}`
    : s.task.error ? `배포 준비 실패: ${s.task.error}` : s.task.result ? `배포 준비 완료: ${s.task.result}` : "";
  $("jobs").textContent = s.jobs.length ? "작업\n" + s.jobs.map(j => `${j.jobId} r${j.revision} ${j.createdAt} ${formatPcs(j.pcIds)} `
    + Object.entries(j.counts).map(([k, v]) => `${k} ${v}`).join(", ")).join("\n") : "";

  const filter = document.querySelector("input[name=filter]:checked").value;
  const tbody = $("rows");
  tbody.replaceChildren();
  for (const row of s.rows) {
    if (!matchesFilter(row, filter)) continue;
    const tr = el("tr");
    const check = el("input");
    check.type = "checkbox";
    check.checked = selected.has(row.pcId);
    check.setAttribute("aria-label", `${pad(row.pcId)}번 선택`);
    check.onchange = () => { check.checked ? selected.add(row.pcId) : selected.delete(row.pcId); };
    const tdc = el("td");
    tdc.append(check);
    tr.append(tdc, el("td", pad(row.pcId) + (row.inTargets ? "" : " (대상 밖)")));
    const launcher = el("td", row.launcher === null ? "—" : row.launcher ? "일치" : "다름", row.launcher ? "ok" : row.launcher === false ? "bad" : "");
    tr.append(launcher, appCell(row, "paint"), appCell(row, "game"));
    tr.append(el("td", row.game === "ok" ? "접속 확인" : row.game === "fail" ? "접속 실패" : "미확인", row.game === "ok" ? "ok" : row.game === "fail" ? "bad" : ""));
    const stateCell = el("td", row.stateText, row.ready ? "ok" : row.errors.length || row.duplicate ? "bad" : "");
    tr.append(stateCell, el("td", row.lastReport === null ? "기록 없음" : `${row.lastReport}초 전`));
    const more = el("button", open.has(row.pcId) ? "접기" : "자세히");
    more.onclick = () => { open.has(row.pcId) ? open.delete(row.pcId) : open.add(row.pcId); render(); };
    const tdm = el("td");
    tdm.append(more);
    tr.append(tdm);
    tbody.append(tr);
    if (open.has(row.pcId)) tbody.append(detailRow(row));
  }
}

async function refresh() {
  try {
    const response = await fetch("/api/launcher/manage/status", { cache: "no-store" });
    if (!response.ok) throw new Error((await response.json().catch(() => ({}))).detail || response.status);
    state = await response.json();
    render();
  } catch (e) {
    say(`상태를 받지 못했습니다: ${e.message}`, true);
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
    const appsFrom = prompt("이전 후보의 앱을 그대로 쓰려면 후보 ID (보통은 비움)", "") || null;
    act({ action: "prepare", notes, appsFrom });
  },
  "approve": () => {
    const id = $("candidate").value;
    if (!id) { say("승인할 후보가 없습니다.", true); return; }
    const c = state.candidates.find(r => r.releaseId === id);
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
  "update-selected": () => update([...selected]),
  "retry": () => act({ action: "retry", jobId: null }, "실패한 대상만 다시 받습니다 (학생이 취소한 건 제외)."),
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

document.addEventListener("DOMContentLoaded", () => {
  for (const button of document.querySelectorAll("button[data-act]")) {
    button.addEventListener("click", () => handlers[button.dataset.act]());
  }
  $("phase").addEventListener("change", e => act({ action: "set_phase", phase: e.target.value },
    `체험 단계를 '${state.phases[e.target.value]}'(으)로 바꿉니다. 실행 중인 앱은 끄지 않습니다.`));
  for (const radio of document.querySelectorAll("input[name=filter]")) radio.addEventListener("change", render);
  $("checkAll").addEventListener("change", e => {
    for (const row of state.rows) e.target.checked ? selected.add(row.pcId) : selected.delete(row.pcId);
    render();
  });
  refresh();
  setInterval(() => { if (!document.hidden) refresh(); }, 2000);
});
