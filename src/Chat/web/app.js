"use strict";
// The chat window: every live session as a tab, each showing its conversation the way the phone app
// does. It talks to the overlay through WebView2's message channel with the same requests a phone
// sends ("chat", "send", "screen", "choose", "keys", "close", ...), plus a few local ones ("terminal",
// "sessions", "open", "title") that only make sense on the PC.

const webview = window.chrome && window.chrome.webview;
const post = (o) => webview && webview.postMessage(JSON.stringify(o));
const $ = (sel) => document.querySelector(sel);

function el(tag, cls, text) {
  const e = document.createElement(tag);
  if (cls) e.className = cls;
  if (text != null) e.textContent = text;
  return e;
}

function button(cls, text, onClick, title) {
  const b = el("button", cls, text);
  b.type = "button";
  if (title) b.title = title;
  if (onClick) b.addEventListener("click", onClick);
  return b;
}

// ---- requests -------------------------------------------------------------------------------

let seq = 0;
const pending = new Map();

function request(action, args) {
  return new Promise((resolve, reject) => {
    const id = ++seq;
    pending.set(id, { resolve, reject });
    post({ id, action, args: args || {} });
    setTimeout(() => { if (pending.delete(id)) reject(new Error("The PC didn't answer.")); }, 30000);
  });
}

const ask = (action, s, extra) => request(action, Object.assign({ session: s.key }, extra || {}));

// ---- state ----------------------------------------------------------------------------------

const app = {
  sessions: [],
  active: null,     // tag of the session shown
  want: null,       // a tag the overlay asked for that hasn't shown up yet
  chats: new Map(), // tag -> conversation loaded so far
  cards: new Map(), // tag -> the terminal's dialog and what you've picked
  drafts: new Map(),// tag -> what's typed in the message box
  last: new Map(),  // tag -> the state, since and attention the chat was last read for
  asks: new Map(),  // tag -> the state and prompt the dialog was last read for
  presets: [],      // [{name, commands}] from the PC's settings
};

const tagOf = (key) => `${key.pid}:${key.procStart}:${key.id}`;
const current = () => app.sessions.find((s) => s.tag === app.active) || null;
const working = (s) => s.state === "Busy";
const waiting = (s) => s.state === "Waiting";

function time(iso) {
  if (!iso) return null;
  let t = String(iso).trim().replace(/(\.\d{3})\d+/, "$1");
  if (!/(Z|[+-]\d\d:?\d\d)$/.test(t)) t += "Z";
  const ms = Date.parse(t);
  return isNaN(ms) ? null : ms;
}

function ago(iso) {
  const t = time(iso);
  if (t == null) return "";
  const s = Math.max(0, Math.floor((Date.now() - t) / 1000));
  if (s < 60) return s + "s";
  if (s < 3600) return Math.floor(s / 60) + "m";
  if (s < 86400) return `${Math.floor(s / 3600)}h ${Math.floor((s % 3600) / 60)}m`;
  return Math.floor(s / 86400) + "d";
}

function clock(iso) {
  const t = time(iso);
  if (t == null) return "";
  const d = new Date(t);
  const opts = Date.now() - t < 20 * 3600e3 ? { hour: "numeric", minute: "2-digit" } : { month: "short", day: "numeric", hour: "numeric", minute: "2-digit" };
  return d.toLocaleString(undefined, opts);
}

function stateClass(s) {
  if (s.paused) return "faint";
  if (s.alert || waiting(s) || s.state === "Asked") return "amber";
  if (working(s)) return "busy";
  if (s.backgroundOnly) return "shell";
  return "ok";
}

function stateText(s) {
  if (s.paused) return s.pauseLabel || "Paused";
  if (s.restarting) return "Restarting…";
  const since = ago(s.since);
  return (s.statusText || s.state) + (since ? " · " + since : "");
}

function bytes(n) {
  return n >= 1 << 30 ? (n / (1 << 30)).toFixed(1) + " GB" : Math.max(1, Math.round(n / (1 << 20))) + " MB";
}

// "412 MB · 3% CPU", CPU once it's 1% or more
function usage(s) {
  if (s.memory == null) return "";
  return bytes(s.memory) + (s.cpu != null && s.cpu >= 1 ? ` · ${Math.floor(s.cpu)}% CPU` : "");
}

const providerColor = (s) => (s.source === "Codex" ? "var(--codex)" : s.source === "Agy" ? "var(--agy)" : "var(--claude)");

function setState(state) {
  const before = app.active;
  const index = app.sessions.findIndex((s) => s.tag === before);
  app.sessions = (state.sessions || []).map((s) => Object.assign(s, { tag: tagOf(s.key) }));
  app.presets = state.presets || [];
  if (app.want && app.sessions.some((s) => s.tag === app.want)) { app.active = app.want; app.want = null; }
  if (!app.sessions.some((s) => s.tag === app.active)) {
    // the shown session ended: its neighbour takes its place
    app.active = app.sessions.length ? app.sessions[Math.min(Math.max(index, 0), app.sessions.length - 1)].tag : null;
  }
  for (const tag of [...app.chats.keys()]) if (!app.sessions.some((s) => s.tag === tag)) { app.chats.delete(tag); app.cards.delete(tag); app.drafts.delete(tag); }
  renderTabs();
  if (app.active !== before || !pane) showSession();
  else updateSession();
}

function select(tag) {
  if (!tag || tag === app.active) return;
  saveDraft();
  app.active = tag;
  renderTabs();
  showSession();
}

// ---- tabs -----------------------------------------------------------------------------------

const tabEls = new Map();
let tools = null;

function renderTabs() {
  const strip = $("#tabs");
  const keep = new Set();
  for (const s of app.sessions) {
    keep.add(s.tag);
    let t = tabEls.get(s.tag);
    if (!t) {
      t = button("tab");
      t.setAttribute("role", "tab");
      t.append(el("span", "mark"), el("span", "dot"), el("span", "title"));
      const x = button("x", "×", (e) => { e.stopPropagation(); confirmClose(app.sessions.find((v) => v.tag === s.tag)); }, "Close this session");
      t.append(x);
      t.addEventListener("click", () => select(s.tag));
      t.addEventListener("auxclick", (e) => { if (e.button === 1) confirmClose(app.sessions.find((v) => v.tag === s.tag)); });
      tabEls.set(s.tag, t);
    }
    t.classList.toggle("active", s.tag === app.active);
    t.classList.toggle("closing", !!s.closing);
    t.setAttribute("aria-selected", s.tag === app.active);
    t.querySelector(".mark").style.background = providerColor(s);
    t.querySelector(".dot").className = "dot " + stateClass(s);
    t.querySelector(".title").textContent = s.title;
    t.title = [s.title, `${s.product} · ${s.project}`, stateText(s), usage(s)].filter(Boolean).join("\n");
    strip.append(t);
  }
  for (const [tag, t] of tabEls) if (!keep.has(tag)) { t.remove(); tabEls.delete(tag); }
  if (!tools) {
    tools = [el("span", "tabs-gap"),
      button("tab-tool", "+", () => post({ local: "sessions", find: false }), "Start a new session"),
      button("tab-tool", "⌕", () => post({ local: "sessions", find: true }), "Find a past session")];
  }
  for (const t of tools) strip.append(t);
  const active = tabEls.get(app.active);
  if (active) active.scrollIntoView({ block: "nearest", inline: "nearest" });
}

$("#tabs").addEventListener("wheel", (e) => {
  if (Math.abs(e.deltaY) > Math.abs(e.deltaX)) { $("#tabs").scrollLeft += e.deltaY; e.preventDefault(); }
}, { passive: false });

// ---- the session pane -----------------------------------------------------------------------

let pane = null;

function showSession() {
  const main = $("#main");
  main.replaceChildren();
  pane = null;
  const s = current();
  post({ local: "title", text: s ? s.title : "" });
  if (!s) {
    const empty = el("div", "empty");
    empty.append(el("div", "big", "No sessions are running."));
    const row = el("div", "row");
    row.append(button("btn primary", "New session…", () => post({ local: "sessions", find: false })),
      button("btn", "Find a session…", () => post({ local: "sessions", find: true })));
    empty.append(row);
    main.append(empty);
    return;
  }
  pane = {
    tag: s.tag,
    head: el("div", "head"),
    card: el("div", "card"),
    pauseError: el("div", "pause-error"),
    chat: el("div", "chat"),
    list: el("div", "list"),
    composer: composer(s),
  };
  pane.chat.append(pane.list);
  pane.chat.addEventListener("scroll", () => { if (pane && pane.chat.scrollTop < 300) loadOlder(); });
  // the question sits under the conversation, just above the message box, where a terminal's prompt would be
  main.append(pane.head, pane.pauseError, pane.chat, pane.card, pane.composer.root);
  renderHead();
  renderCard();
  renderChat(true);
  updateComposer();
  pollChat(true);
  pollCard();
  if (!document.querySelector(".modal:not([hidden]), .viewer:not([hidden])")) pane.composer.text.focus();
}

// The same session got new state: header, card and message box follow; the chat re-reads when
// the session moved on.
function updateSession() {
  const s = current();
  if (!s || !pane) return;
  post({ local: "title", text: s.title });
  renderHead();
  updateComposer();
  pane.pauseError.textContent = s.pauseError || "";
  pane.pauseError.hidden = !s.pauseError;
  // the chat re-reads when the session moves on; the terminal's dialog only when what it waits on changes
  const mark = [s.state, s.since, s.attentionKey].join("|");
  if (app.last.get(s.tag) !== mark) { app.last.set(s.tag, mark); pollChat(true); }
  const asks = [s.state, s.alert, s.attentionKey].join("|");
  if (app.asks.get(s.tag) !== asks) { app.asks.set(s.tag, asks); pollCard(); }
  renderCard();
}

let menuOpen = false;

// Redrawn only when something it shows changes: a redraw under the pointer can swallow a click.
function renderHead() {
  const s = current();
  if (!s || !pane) return;
  const head = pane.head;
  const sig = [s.tag, s.title, s.product, s.project, s.state, s.statusText, s.paused, s.pauseLabel, s.restarting, usage(s), s.cpu >= 25,
    s.processes, s.alert, s.canRestart, s.closing, menuOpen, s.model, s.effort, s.preset, s.switching, s.takesPrompt,
    app.presets.map((p) => p.name + "=" + p.commands.join(";")).join(",")].join("|");
  if (head.dataset.sig === sig) return;
  head.dataset.sig = sig;
  head.replaceChildren();
  const text = el("div", "head-text");
  text.append(el("div", "head-title", s.title));
  const sub = el("div", "head-sub");
  const state = el("span", "state ago", stateText(s));
  state.style.color = `var(--${{ ok: "ok", busy: "accent", amber: "amber", shell: "shell", faint: "faint" }[stateClass(s)]})`;
  const model = s.model ? ` · ${s.model}${s.effort ? " · " + s.effort : ""}` : "";
  sub.append(`${s.product}${model} · `, state, s.project ? ` · ${s.project}` : "");
  text.append(sub);
  head.append(text);
  if (s.source === "Claude" && app.presets.length) head.append(presetSwitch(s));
  const u = usage(s);
  if (u) {
    const use = el("span", "head-usage" + (s.cpu >= 25 ? " hot" : ""), u);
    use.title = `${u} across ${s.processes || "its"} processes: the CLI, its MCP servers and the shells its tools start`;
    head.append(use);
  }
  if (s.alert && !waiting(s)) head.append(button("btn", "Dismiss", () => run(() => ask("dismiss", s)), "Clear this alert"));
  head.append(button("btn", "Terminal", () => post({ local: "terminal", session: s.key }), "Go to its Windows Terminal tab"));
  const stop = button("btn danger", "Stop", () => run(() => ask("stop", s), "Stopped"), "Press Esc in its terminal");
  stop.disabled = !working(s);
  head.append(stop);
  const wrap = el("div", "menu-wrap");
  const more = button("btn", "⋯", (e) => { e.stopPropagation(); menuOpen = !menuOpen; renderHead(); }, "More");
  wrap.append(more);
  if (menuOpen) {
    const menu = el("div", "menu");
    const item = (label, enabled, act) => { const b = button(null, label, () => { menuOpen = false; renderHead(); act(); }); b.disabled = !enabled; menu.append(b); };
    item("Reload chat", true, () => pollChat(true));
    item("Restart…", s.canRestart, () => confirm(`Restart ${s.title}?`,
      "Exits Claude in that terminal and starts it again with --resume, so the conversation carries on. Use it after switching logins or to pick up a new version.",
      "Restart", false, () => run(() => ask("restart", s), "Restarting")));
    item(s.closing ? "Closing…" : "Close session…", !s.closing, () => confirmClose(s));
    wrap.append(menu);
  }
  head.append(wrap);
}

document.addEventListener("click", () => { if (menuOpen) { menuOpen = false; renderHead(); } });

// One button per model preset; the session's current one is lit. A click types that preset's
// commands into the terminal, so it only goes while the session is idle.
function presetSwitch(s) {
  const box = el("div", "presets");
  const idle = s.takesPrompt && !s.paused && !s.switching && !s.closing && !s.restarting;
  for (const p of app.presets) {
    const on = p.name === s.preset;
    const b = button("preset" + (on ? " on" : ""), p.name, () => run(() => ask("preset", s, { name: p.name }), `Switched to ${p.name}`),
      (idle ? "" : s.switching ? "Switching…\n" : "Switch once it's idle.\n") + p.commands.join("\n"));
    b.disabled = !idle;
    box.append(b);
  }
  return box;
}

function confirmClose(s) {
  if (!s || s.closing) return;
  const first = working(s) ? "It's working: the turn is stopped first. " : s.alert ? "It's waiting on you: that's dismissed first. " : "";
  const u = usage(s);
  confirm(`Close ${s.title}?`,
    `${first}${s.product} quits and its terminal tab closes${u ? ", freeing " + u : ""}. You can resume it later from Find a session.`,
    "Close", true, () => run(() => ask("close", s), `Closing ${s.title}`));
}

// Runs a request; a refusal shows as a toast with the PC's reason.
async function run(fn, done) {
  try {
    const r = await fn();
    if (done) toast(done);
    return r;
  } catch (e) {
    toast(e.message || "That didn't work.");
    return undefined;
  }
}

// ---- the conversation -----------------------------------------------------------------------

const MACHINE = new Set(["tool", "result", "system"]);

function chatOf(tag) {
  let c = app.chats.get(tag);
  if (!c) app.chats.set(tag, (c = { messages: [], cursor: null, loaded: false, note: null, error: null, expanded: new Set(), older: false, sig: "" }));
  return c;
}

let chatTimer = 0, chatRun = 0;

// Re-reads the shown session's chat now (or soon), then every 3 s while it works, 12 s when not.
function pollChat(now) {
  clearTimeout(chatTimer);
  const run = ++chatRun;
  const tick = async () => {
    const s = current();
    if (!s || run !== chatRun) return;
    await refreshChat(s);
    const after = current();
    if (run === chatRun && after) chatTimer = setTimeout(tick, working(after) ? 3000 : 12000);
  };
  chatTimer = setTimeout(tick, now ? 0 : 3000);
}

async function refreshChat(s) {
  const c = chatOf(s.tag);
  try {
    const p = await ask("chat", s);
    const page = p || {};
    const messages = page.messages || [];
    c.note = page.note || null;
    const first = messages.length ? messages[0].id : null;
    const at = first == null ? -1 : c.messages.findIndex((m) => m.id === first);
    if (at >= 0) c.messages = c.messages.slice(0, at).concat(messages);
    else { c.messages = messages; c.cursor = page.before ?? null; }
    if (!c.loaded) c.cursor = page.before ?? null;
    c.loaded = true;
    c.error = null;
  } catch (e) {
    c.error = e.message;
  }
  if (app.active === s.tag) renderChat(false);
}

async function loadOlder() {
  const s = current();
  if (!s) return;
  const c = chatOf(s.tag);
  if (c.cursor == null || c.older) return;
  c.older = true;
  renderChat(false);
  try {
    const p = (await ask("chat", s, { before: c.cursor })) || {};
    const have = new Set(c.messages.map((m) => m.id));
    c.messages = (p.messages || []).filter((m) => !have.has(m.id)).concat(c.messages);
    c.cursor = p.before ?? null;
  } catch (e) {
    c.error = e.message;
  } finally {
    c.older = false;
  }
  if (app.active === s.tag) renderChat(false);
}

// Tool calls, their output and system notes are for the machine; a run of them folds into one line.
function foldSteps(messages) {
  const rows = [];
  let run = [];
  const flush = () => { if (run.length) { rows.push({ steps: run, key: "steps-" + run[0].id }); run = []; } };
  for (const m of messages) {
    if (MACHINE.has(m.role)) run.push(m);
    else { flush(); rows.push({ said: m, key: m.id }); }
  }
  flush();
  return rows;
}

function renderChat(fresh) {
  const s = current();
  if (!s || !pane) return;
  const c = chatOf(s.tag);
  const sig = [c.messages.map((m) => `${m.id}:${m.text ? m.text.length : 0}:${(m.media || []).length}`).join("|"),
    [...c.expanded].join(","), c.loaded, c.cursor, c.older, c.note, c.error, s.hasChat].join("#");
  if (!fresh && sig === c.sig) return;
  c.sig = sig;

  const box = pane.chat, list = pane.list;
  const fromBottom = box.scrollHeight - box.scrollTop - box.clientHeight;
  const firstBefore = list.dataset.first;
  list.replaceChildren();
  if (c.error) list.append(el("div", "chat-error", c.error));
  if (!s.hasChat && !c.messages.length) list.append(el("div", "center-note", "No conversation file for this session yet."));
  else if (!c.loaded) { const w = el("div", "center-note"); w.append(el("span", "spinner")); list.append(w); }
  else if (!c.messages.length) list.append(el("div", "center-note", c.note || "Nothing said yet."));
  else {
    list.append(el("div", "list-edge", c.older ? "Loading earlier messages…" : c.cursor == null ? "Start of conversation" : "Scroll up for earlier messages"));
    for (const row of foldSteps(c.messages)) list.append(row.steps ? stepsEl(row, c) : messageEl(row.said, c));
  }
  list.dataset.first = c.messages.length ? c.messages[0].id : "";

  if (fresh || fromBottom < 80) box.scrollTop = box.scrollHeight;
  else if (firstBefore && firstBefore !== list.dataset.first) box.scrollTop = box.scrollHeight - box.clientHeight - fromBottom;
}

function toggle(c, key) {
  if (c.expanded.has(key)) c.expanded.delete(key); else c.expanded.add(key);
  renderChat(false);
}

function stepsEl(row, c) {
  const open = c.expanded.has(row.key);
  const calls = row.steps.filter((m) => m.role === "tool");
  const names = [...new Set(calls.map((m) => m.tool).filter(Boolean))];
  const failed = row.steps.some((m) => m.error);
  const media = row.steps.flatMap((m) => m.media || []);
  let summary = calls.length
    ? `${calls.length} step${calls.length === 1 ? "" : "s"}`
    : `${row.steps.length} note${row.steps.length === 1 ? "" : "s"}`;
  if (names.length) summary += " · " + names.slice(0, 4).join(", ") + (names.length > 4 ? ` +${names.length - 4}` : "");
  if (failed) summary += " · failed";

  const wrap = el("div", "steps");
  const head = button("steps-head" + (failed ? " failed" : ""), (open ? "▾ " : "▸ ") + summary, () => toggle(c, row.key));
  wrap.append(head);
  if (open) {
    const body = el("div", "steps-body");
    for (const m of row.steps) body.append(messageEl(m, c));
    wrap.append(body);
  } else if (media.length) {
    // pictures stay in view even when the steps that made them are folded
    wrap.append(thumbs(media));
  }
  return wrap;
}

function messageEl(m, c) {
  const user = m.role === "user";
  const tool = MACHINE.has(m.role) || m.tool != null;
  const row = el("div", "msg " + (user ? "msg-user" : tool ? "msg-tool" : "msg-ai"));
  if (tool) {
    const box = el("div", "tool" + (m.error ? " tool-error" : ""));
    const head = el("div", "tool-head", (m.error ? "✗ " : "▸ ") + (m.tool || (m.role === "system" ? "note" : "output")));
    box.append(head);
    if (m.text) {
      const open = c.expanded.has(m.id);
      const lines = m.text.split("\n").length;
      const pre = el("pre", "tool-text" + (open ? " open" : ""), m.text);
      if (lines > 6 || m.text.length > 600) head.append(el("span", "more", open ? "show less" : `${lines} lines · show all`));
      head.addEventListener("click", () => toggle(c, m.id));
      box.append(pre);
    }
    if (m.media && m.media.length) box.append(thumbs(m.media));
    row.append(box);
  } else if (user) {
    const bubble = el("div", "bubble", m.text || "");
    if (m.media && m.media.length) bubble.append(thumbs(m.media));
    row.append(bubble);
  } else {
    const ai = el("div", "ai");
    if (m.text) ai.append(Markdown.render(m.text, (url) => post({ local: "open", url })));
    if (m.media && m.media.length) ai.append(thumbs(m.media));
    row.append(ai);
  }
  if (m.at && !tool) row.append(el("div", "time", clock(m.at)));
  return row;
}

const mediaUrl = (ref) => "/media/" + encodeURIComponent(ref);

function thumbs(media) {
  const row = el("div", "thumbs");
  for (const x of media) {
    const t = button("thumb", null, () => openViewer(x), x.name);
    if (x.kind === "image") {
      const img = el("img");
      img.src = mediaUrl(x.ref);
      img.alt = x.name;
      img.loading = "lazy";
      t.append(img);
    } else {
      const v = el("video");
      v.src = mediaUrl(x.ref) + "#t=0.1";
      v.preload = "metadata";
      v.muted = true;
      t.append(v, el("span", "play", "▶"));
    }
    t.append(el("span", "name", x.name));
    row.append(t);
  }
  return row;
}

// every picture in the shown chat, oldest first, then the question's own
function pictures() {
  const s = current();
  if (!s) return [];
  const all = chatOf(s.tag).messages.flatMap((m) => m.media || []).concat((cardOf(s.tag).dialog || {}).media || []);
  const seen = new Set();
  return all.filter((m) => m.kind === "image" && !seen.has(m.ref) && seen.add(m.ref));
}

// ---- the question card ----------------------------------------------------------------------

const HEADINGS = { permission: "Permission needed", question: "Question for you", plan: "Plan to approve", input: "Needs your input", asked: "Asked you" };

function cardOf(tag) {
  let d = app.cards.get(tag);
  if (!d) app.cards.set(tag, (d = { dialog: null, error: null, key: null, pick: null, keysOpen: false, open: true, answer: "", queue: [], sending: false }));
  return d;
}

let cardTimer = 0, cardRun = 0;

// While it needs you, keep the terminal's dialog fresh: options, highlight, pictures it names.
function pollCard() {
  clearTimeout(cardTimer);
  const run = ++cardRun;
  const tick = async () => {
    const s = current();
    if (!s || run !== cardRun || !(s.alert || waiting(s))) return;
    const d = cardOf(s.tag);
    try { d.dialog = await ask("screen", s); d.error = null; }
    catch (e) { d.error = e.message; }
    if (run !== cardRun) return;
    renderCard();
    const after = current();
    if (after && (after.alert || waiting(after))) cardTimer = setTimeout(tick, waiting(after) ? 2500 : 10000);
  };
  tick();
}

function renderCard() {
  const s = current();
  if (!s || !pane) return;
  const card = pane.card;
  if (!(s.alert || waiting(s))) { card.hidden = true; card.replaceChildren(); card.dataset.sig = ""; return; }
  const d = cardOf(s.tag);
  if (d.key !== s.attentionKey) { Object.assign(d, { key: s.attentionKey, pick: null, keysOpen: false, open: true, answer: "" }); }
  const sig = JSON.stringify([s.tag, s.state, s.alert, s.attention, s.attentionKind, s.attentionKey, d.dialog, d.error, d.pick, d.keysOpen, d.open, d.sending]);
  if (card.dataset.sig === sig && !card.hidden) return;
  card.dataset.sig = sig;
  // keep what's typed, and where, across the rebuild
  const typing = card.querySelector("input");
  const focused = typing && document.activeElement === typing;
  if (typing) d.answer = typing.value;

  card.hidden = false;
  card.replaceChildren();
  const dialog = d.dialog;
  const kind = s.attentionKind;
  const text = (kind === "question" || kind === "asked" ? s.attention || (dialog && dialog.text) : (dialog && dialog.text && dialog.text.trim()) || s.attention) || "Waiting for you";

  const head = el("div", "card-head");
  head.append(el("span", "label", "✋ " + (HEADINGS[kind] || "Waiting for you")), el("span", "chev", d.open ? "▴" : "▾"));
  head.addEventListener("click", () => { d.open = !d.open; renderCard(); });
  card.append(head);
  if (!d.open) { card.append(el("div", "card-peek", text)); return; }

  const body = el("div", "card-body");
  body.append(el("div", "card-text", text));
  if (dialog && dialog.media && dialog.media.length) body.append(thumbs(dialog.media));

  const options = waiting(s) && dialog && dialog.options && dialog.options.length ? dialog.options : null;
  if (options) {
    body.append(el("div", "card-help", "Pick an answer, then Send. Double-click sends it at once."));
    // in Claude's questions the last option is the free-text one: it goes to the answer box
    const freeText = kind === "question" ? options[options.length - 1].n : null;
    const list = el("div", "options");
    for (const o of options) {
      const b = button("option" + (d.pick === o.n ? " picked" : ""));
      const label = el("div");
      label.append(el("div", "label", o.n === freeText ? "Your own answer" : o.label));
      if (o.n === freeText) label.append(el("div", "desc", "Type it in the box below."));
      if (o.description && o.description.trim()) label.append(el("div", "desc", o.description));
      if (o.selected) label.append(el("div", "lit", "highlighted in the terminal"));
      b.append(el("span", "n", String(o.n)), label);
      b.addEventListener("click", () => {
        if (o.n === freeText) { d.pick = null; renderCard(); const i = pane.card.querySelector("input"); if (i) i.focus(); return; }
        d.pick = d.pick === o.n ? null : o.n;
        renderCard();
      });
      if (o.n !== freeText) b.addEventListener("dblclick", () => choose(s, { n: o.n }, `Sent option ${o.n}`));
      list.append(b);
    }
    body.append(list);
  }

  if (waiting(s) && kind === "question") {
    const row = el("div", "answer-row");
    const input = el("input");
    input.placeholder = "Or type your own answer";
    input.maxLength = 2000;
    input.value = d.answer;
    input.addEventListener("input", () => { d.answer = input.value; send.disabled = !input.value.trim(); });
    input.addEventListener("keydown", (e) => { if (e.key === "Enter" && input.value.trim()) choose(s, { text: input.value.trim() }, "Sent your answer"); });
    const send = button("btn amber", "Send answer", () => choose(s, { text: input.value.trim() }, "Sent your answer"));
    send.disabled = !d.answer.trim();
    row.append(input, send);
    body.append(row);
    if (focused) setTimeout(() => { input.focus(); input.setSelectionRange(input.value.length, input.value.length); });
  }

  if (waiting(s)) {
    const none = !options;
    if (!none) body.append(button("link-btn", d.keysOpen ? "Hide terminal and keys" : "Show terminal and keys", () => { d.keysOpen = !d.keysOpen; renderCard(); }));
    if (d.keysOpen || none) body.append(keysEl(s, d));
  }
  if (d.error) body.append(el("div", "card-error", d.error));
  card.append(body);

  if (d.pick != null && options) {
    const o = options.find((x) => x.n === d.pick);
    card.append(button("btn amber send-pick", `Send ${d.pick}${o ? ": " + o.label : ""}`, () => choose(s, { n: d.pick }, `Sent option ${d.pick}`)));
  }
}

// The dialog as the terminal draws it, with the keys to drive it. Each press comes back with the
// screen after it, so you see the highlight move.
function keysEl(s, d) {
  const wrap = el("div");
  wrap.style.display = "flex";
  wrap.style.flexDirection = "column";
  wrap.style.gap = "6px";
  if (d.dialog && d.dialog.lines && d.dialog.lines.length) wrap.append(el("pre", "screen", d.dialog.lines.join("\n")));
  else if (d.dialog && d.dialog.hint) wrap.append(el("div", "card-help", d.dialog.hint));
  const keys = el("div", "keys");
  const k = (label, name) => keys.append(button("btn", label, () => press(s, [name])));
  k("↑", "up"); k("↓", "down"); k("←", "left"); k("→", "right"); k("Enter", "enter"); k("Esc", "esc");
  k("Tab", "tab"); k("⇧Tab", "shifttab"); k("Space", "space"); k("⌫", "backspace");
  for (const n of ["1", "2", "3", "4", "y", "n"]) k(n, n);
  if (d.sending) keys.append(el("span", "spinner busy"));
  wrap.append(keys);
  return wrap;
}

// Keys go through a queue, so quick presses are sent in order instead of being dropped.
async function press(s, keys) {
  const d = cardOf(s.tag);
  d.queue.push(keys);
  if (d.sending) return;
  d.sending = true;
  renderCard();
  while (d.queue.length) {
    const batch = d.queue.shift();
    try { const r = await ask("keys", s, { keys: batch }); if (r) d.dialog = r; d.error = null; }
    catch (e) { d.error = e.message; }
    if (app.active === s.tag) renderCard();
  }
  d.sending = false;
  if (app.active === s.tag) renderCard();
}

let choosing = false;

async function choose(s, args, done) {
  if (choosing) return;
  choosing = true;
  const d = cardOf(s.tag);
  const r = await run(() => ask("choose", s, args), done);
  choosing = false;
  if (r !== undefined) {
    if (r) d.dialog = r;
    d.pick = null;
    d.answer = "";
    const input = pane && pane.card.querySelector("input");
    if (input) input.value = "";
    setTimeout(() => pollChat(true), 800);
  }
  if (app.active === s.tag) renderCard();
}

// ---- the message box ------------------------------------------------------------------------

function composer(s) {
  const root = el("div", "composer");
  const box = el("div", "composer-box");
  const text = el("textarea");
  text.rows = 1;
  text.maxLength = 8000;
  text.value = app.drafts.get(s.tag) || "";
  const send = button("btn primary", "Send", () => sendMessage());
  const fit = () => { text.style.height = "auto"; text.style.height = Math.min(text.scrollHeight + 2, 220) + "px"; };
  text.addEventListener("input", () => { fit(); updateComposer(); });
  text.addEventListener("keydown", (e) => {
    if (e.key === "Enter" && !e.shiftKey && !e.ctrlKey && !e.altKey) { e.preventDefault(); sendMessage(); }
  });
  box.append(text, send);
  root.append(box);
  setTimeout(fit);
  return { root, text, send, busy: false };
}

function saveDraft() {
  if (pane) app.drafts.set(pane.tag, pane.composer.text.value);
}

function updateComposer() {
  const s = current();
  if (!s || !pane) return;
  const c = pane.composer;
  c.text.placeholder = s.paused ? "Paused. Press Play first"
    : s.takesPrompt ? `Message ${s.title}`
    : s.takesQueued ? "Queue a message for after this turn"
    : waiting(s) ? "Answer the prompt above first"
    : "Working… stop it to type";
  const open = (s.takesPrompt || s.takesQueued) && !s.paused;
  c.send.textContent = s.takesPrompt || !s.takesQueued ? "Send" : "Queue";
  c.send.disabled = !open || c.busy || !c.text.value.trim();
}

async function sendMessage() {
  const s = current();
  if (!s || !pane) return;
  const c = pane.composer;
  const t = c.text.value.trim();
  if (!t || c.busy || !(s.takesPrompt || s.takesQueued) || s.paused) return;
  c.busy = true;
  updateComposer();
  const r = await run(() => ask("send", s, { text: t }));
  c.busy = false;
  if (r !== undefined) {
    c.text.value = "";
    c.text.style.height = "auto";
    app.drafts.delete(s.tag);
    if (r && r.queued !== undefined ? r.queued : !s.takesPrompt) toast("Queued. Claude sends it when this turn ends.");
    setTimeout(() => pollChat(true), 800);
    if (pane) pane.chat.scrollTop = pane.chat.scrollHeight;
  }
  updateComposer();
}

// ---- viewer ---------------------------------------------------------------------------------

let viewer = null;

function openViewer(m) {
  const list = m.kind === "image" ? pictures() : [m];
  let i = Math.max(0, list.findIndex((x) => x.ref === m.ref));
  if (!list.length) list.push(m);
  const root = $("#viewer");
  root.hidden = false;
  viewer = { list, i, zoom: 1, x: 0, y: 0 };

  const show = () => {
    const x = viewer.list[viewer.i];
    root.replaceChildren();
    const bar = el("div", "viewer-bar");
    bar.append(el("span", "name", x.name), el("span", null, viewer.list.length > 1 ? `${viewer.i + 1} of ${viewer.list.length}` : ""),
      button("btn", "Close", closeViewer, "Esc"));
    const stage = el("div", "viewer-stage");
    if (x.kind === "image") {
      const img = el("img");
      img.src = mediaUrl(x.ref);
      img.alt = x.name;
      img.draggable = false;
      zoomable(stage, img);
      stage.append(img);
    } else {
      const v = el("video");
      v.src = mediaUrl(x.ref);
      v.controls = true;
      v.autoplay = true;
      stage.append(v);
    }
    if (viewer.list.length > 1) {
      const prev = button("viewer-step prev", "‹", () => step(-1), "Previous (←)");
      const next = button("viewer-step next", "›", () => step(1), "Next (→)");
      prev.disabled = viewer.i === 0;
      next.disabled = viewer.i === viewer.list.length - 1;
      stage.append(prev, next);
    }
    root.append(bar, stage);
  };
  const step = (d) => {
    const n = viewer.i + d;
    if (n < 0 || n >= viewer.list.length) return;
    viewer.i = n;
    show();
  };
  viewer.step = step;
  show();
}

// Wheel zooms toward the pointer; when zoomed, drag pans and double-click goes back to fit.
function zoomable(stage, img) {
  let scale = 0, x = 0, y = 0, drag = null;
  const apply = () => { img.style.transform = `translate(${x}px, ${y}px) scale(${scale})`; };
  const fit = () => { scale = 0; img.classList.remove("zoomed"); img.style.transform = ""; };
  stage.addEventListener("wheel", (e) => {
    e.preventDefault();
    if (!img.naturalWidth) return;
    const r = stage.getBoundingClientRect();
    if (!scale) {
      const shown = img.getBoundingClientRect();
      scale = shown.width / img.naturalWidth;
      x = shown.left - r.left;
      y = shown.top - r.top;
      img.classList.add("zoomed");
    }
    const px = e.clientX - r.left, py = e.clientY - r.top;
    const next = Math.min(8, Math.max(0.05, scale * (e.deltaY < 0 ? 1.15 : 1 / 1.15)));
    x = px - ((px - x) * next) / scale;
    y = py - ((py - y) * next) / scale;
    scale = next;
    apply();
  }, { passive: false });
  img.addEventListener("dblclick", fit);
  img.addEventListener("mousedown", (e) => { if (scale) { drag = { sx: e.clientX - x, sy: e.clientY - y }; e.preventDefault(); } });
  window.addEventListener("mousemove", (e) => { if (drag) { x = e.clientX - drag.sx; y = e.clientY - drag.sy; apply(); } });
  window.addEventListener("mouseup", () => { drag = null; });
}

function closeViewer() {
  const root = $("#viewer");
  root.hidden = true;
  root.replaceChildren();
  viewer = null;
}

// ---- confirm box and toast ------------------------------------------------------------------

function confirm(title, text, ok, danger, act) {
  const modal = $("#modal");
  const box = el("div", "dialog");
  box.append(el("h2", null, title), el("p", null, text));
  const row = el("div", "row");
  const close = () => { modal.hidden = true; modal.replaceChildren(); };
  const yes = button("btn " + (danger ? "danger" : "primary"), ok, () => { close(); act(); });
  row.append(button("btn", "Cancel", close), yes);
  box.append(row);
  modal.replaceChildren(box);
  modal.hidden = false;
  modal.onclick = (e) => { if (e.target === modal) close(); };
  yes.focus();
}

let toastTimer = 0;

function toast(text) {
  const t = $("#toast");
  t.textContent = text;
  t.hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => { t.hidden = true; }, 4000);
}

// ---- keys -----------------------------------------------------------------------------------

document.addEventListener("keydown", (e) => {
  if (viewer) {
    if (e.key === "Escape") closeViewer();
    else if (e.key === "ArrowLeft") viewer.step(-1);
    else if (e.key === "ArrowRight") viewer.step(1);
    return;
  }
  const modal = $("#modal");
  if (!modal.hidden) { if (e.key === "Escape") { modal.hidden = true; modal.replaceChildren(); } return; }
  if (e.key === "Escape" && menuOpen) { menuOpen = false; renderHead(); return; }
  // Ctrl+Tab and Ctrl+Shift+Tab step through tabs; Ctrl+1..9 jump to one, as in Windows Terminal
  if (e.ctrlKey && e.key === "Tab" && app.sessions.length) {
    e.preventDefault();
    const i = app.sessions.findIndex((s) => s.tag === app.active);
    const n = (i + (e.shiftKey ? -1 : 1) + app.sessions.length) % app.sessions.length;
    select(app.sessions[n].tag);
  } else if (e.ctrlKey && !e.shiftKey && !e.altKey && /^[1-9]$/.test(e.key)) {
    const s = e.key === "9" ? app.sessions[app.sessions.length - 1] : app.sessions[Number(e.key) - 1];
    if (s) { e.preventDefault(); select(s.tag); }
  }
});

// the "ago" in the header and tooltips move on every second without a redraw
setInterval(() => {
  const s = current();
  const span = pane && pane.head.querySelector(".ago");
  if (s && span) span.textContent = stateText(s);
}, 1000);

// ---- the overlay's messages -----------------------------------------------------------------

function receive(m) {
  switch (m.t) {
    case "reply": {
      const p = pending.get(m.id);
      if (!p) return;
      pending.delete(m.id);
      if (m.ok) p.resolve(m.data ?? null);
      else p.reject(new Error(m.error || "That didn't work."));
      break;
    }
    case "state":
      setState(m.state || {});
      break;
    case "select": {
      const tag = tagOf(m.key);
      if (app.sessions.some((s) => s.tag === tag)) select(tag);
      else app.want = tag;
      break;
    }
  }
}

if (webview) {
  webview.addEventListener("message", (e) => {
    let m;
    // A process start time is a Windows timestamp past 2^53, which a JS number would round, and a
    // rounded key no longer names the session. Keep it as the exact text; the PC reads either.
    try { m = JSON.parse(e.data.replace(/"procStart":(\d+)/g, '"procStart":"$1"')); } catch { return; }
    receive(m);
  });
  post({ local: "ready" });
}
showSession();
