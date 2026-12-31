// AI Hub phone app: pairs with an AI Hub through this relay, then shows its chats live and sends messages.
// Everything from the hub is untrusted text: it only ever reaches the page through textContent / DOM nodes.

const $app = document.getElementById("app");
const KEY = "aihub.token";
const standalone = matchMedia("(display-mode: standalone)").matches || navigator.standalone === true;

// A token can arrive in the address (#k=...) so "Add to Home Screen" after pairing in Safari keeps the link.
(() => {
    const m = /[#&]k=([\w.-]+)/.exec(location.hash);
    if (m) {
        if (!localStorage.getItem(KEY)) localStorage.setItem(KEY, m[1]);
        if (standalone) history.replaceState(null, "", "/");
    }
})();

const state = {
    token: localStorage.getItem(KEY),
    online: false, connected: false, hubName: "AI Hub",
    overview: null,                  // {projects, agents}
    view: { name: "home" },          // home | chat {chat} | settings
    chat: null,                      // {id, name, project, items, more, agents}
    messagesOnly: localStorage.getItem("aihub.msgonly") !== "0",   // hide tool steps, status lines, helper starts
    agentMode: localStorage.getItem("aihub.agents") === "all" ? "all" : "working",
    unread: 0,                       // messages for you not read yet
    notes: null,                     // the notifications list (when open)
    to: {},                          // chat id -> agent name
    todos: {},                       // chat id -> {items, main}: the chat's task list
    usage: [],                       // plan usage windows [{provider, label, used, reset}]
    taskOpen: 0,                     // task whose actions are shown
    taskParent: 0,                   // "Add a sub task" picked on this task
};

// ---------------------------------------------------------------------------------------------- dom helpers
function h(tag, props, ...kids) {
    const el = document.createElement(tag);
    if (props) for (const [k, v] of Object.entries(props)) {
        if (v == null || v === false) continue;
        if (k === "class") el.className = v;
        else if (k.startsWith("on")) el.addEventListener(k.slice(2), v);
        else if (k === "text") el.textContent = v;
        else el.setAttribute(k, v === true ? "" : v);
    }
    for (const k of kids.flat(9)) if (k != null && k !== false) el.append(k instanceof Node ? k : document.createTextNode(String(k)));
    return el;
}
function toast(msg) {
    const t = h("div", { class: "toast", text: msg });
    document.body.append(t);
    setTimeout(() => t.remove(), 2600);
}
const ago = (iso) => {
    const s = (Date.now() - new Date(iso).getTime()) / 1000;
    if (!isFinite(s)) return "";
    if (s < 60) return "now";
    if (s < 3600) return Math.floor(s / 60) + " min";
    if (s < 86400) return Math.floor(s / 3600) + " h";
    return new Date(iso).toLocaleDateString();
};
const clock = (iso) => new Date(iso).toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" });

// Small Markdown: code fences, headings, lists, **bold**, *italic*, `code`, http(s) links. Built as DOM nodes.
function inline(text) {
    const out = [];
    const rx = /(`[^`]+`)|(\*\*[^*]+\*\*)|(\*[^*\s][^*]*\*)|(\[[^\]]+\]\((https?:\/\/[^)\s]+)\))|(https?:\/\/[^\s<>()]+)/g;
    let last = 0, m;
    while ((m = rx.exec(text))) {
        if (m.index > last) out.push(text.slice(last, m.index));
        if (m[1]) out.push(h("code", { text: m[1].slice(1, -1) }));
        else if (m[2]) out.push(h("b", { text: m[2].slice(2, -2) }));
        else if (m[3]) out.push(h("i", { text: m[3].slice(1, -1) }));
        else if (m[4]) out.push(h("a", { href: m[5], target: "_blank", rel: "noopener noreferrer", text: m[4].slice(1, m[4].indexOf("]")) }));
        else if (m[6]) out.push(h("a", { href: m[6], target: "_blank", rel: "noopener noreferrer", text: m[6] }));
        last = rx.lastIndex;
    }
    if (last < text.length) out.push(text.slice(last));
    return out;
}
function markdown(md) {
    const box = h("div");
    const lines = (md || "").replace(/\r/g, "").split("\n");
    let para = [], list = null;
    const flush = () => {
        if (para.length) { box.append(h("p", null, para.map((l, i) => [i ? h("br") : null, inline(l)]))); para = []; }
        if (list) { box.append(list); list = null; }
    };
    for (let i = 0; i < lines.length; i++) {
        const l = lines[i];
        if (/^```/.test(l)) {
            flush();
            const code = [];
            for (i++; i < lines.length && !/^```/.test(lines[i]); i++) code.push(lines[i]);
            box.append(h("pre", null, h("code", { text: code.join("\n") })));
            continue;
        }
        let m;
        if ((m = /^#{1,6}\s+(.*)/.exec(l))) { flush(); box.append(h("h3", null, inline(m[1]))); continue; }
        if ((m = /^\s*(?:[-*+]|(\d+)[.)])\s+(.*)/.exec(l))) {
            if (para.length) { const keep = list; list = null; flush(); list = keep; }
            const tag = m[1] ? "ol" : "ul";
            if (!list || list.tagName.toLowerCase() !== tag) { if (list) box.append(list); list = h(tag); }
            list.append(h("li", null, inline(m[2])));
            continue;
        }
        if (!l.trim()) { flush(); continue; }
        if (list) { box.append(list); list = null; }
        para.push(l);
    }
    flush();
    return box;
}

// ---------------------------------------------------------------------------------------------- api
async function call(path, body, auth = true) {
    const headers = { "Content-Type": "application/json" };
    if (auth && state.token) headers.Authorization = "Device " + state.token;
    const r = await fetch("/api/" + path, { method: "POST", headers, body: JSON.stringify(body || {}) });
    let data = {};
    try { data = await r.json(); } catch { }
    if (r.status === 401 && auth) { unlinked(); throw new Error(data.error || "Not linked"); }
    if (!r.ok) throw new Error(data.error || "Error " + r.status);
    return data;
}
const rpc = (op, args) => call("rpc", { op, args });

function unlinked() {
    localStorage.removeItem(KEY);
    state.token = null;
    stopStream();
    render();
}

// ---------------------------------------------------------------------------------------------- live stream
let streamCtl = null, retry = 1000, retryTimer = null;
function stopStream() { if (streamCtl) streamCtl.abort(); streamCtl = null; clearTimeout(retryTimer); }
async function startStream() {
    stopStream();
    if (!state.token) return;
    const ctl = streamCtl = new AbortController();
    try {
        const r = await fetch("/api/stream", { headers: { Authorization: "Device " + state.token }, signal: ctl.signal, cache: "no-store" });
        if (r.status === 401) return unlinked();
        if (!r.ok || !r.body) throw new Error("stream " + r.status);
        state.connected = true; retry = 1000;
        const reader = r.body.getReader();
        const dec = new TextDecoder();
        let buf = "";
        for (;;) {
            const { value, done } = await reader.read();
            if (done) break;
            buf += dec.decode(value, { stream: true });
            let nl;
            while ((nl = buf.indexOf("\n")) >= 0) {
                const line = buf.slice(0, nl); buf = buf.slice(nl + 1);
                if (line.trim()) try { onEvent(JSON.parse(line)); } catch (e) { console.warn(e); }
            }
        }
    } catch (e) {
        if (ctl.signal.aborted) return;
    }
    if (streamCtl !== ctl) return;
    state.connected = false; state.online = false; renderBar();
    retryTimer = setTimeout(startStream, retry);
    retry = Math.min(retry * 2, 15000);
}
document.addEventListener("visibilitychange", () => {
    if (document.visibilityState === "visible" && state.token) { startStream(); }
});

function onEvent(e) {
    switch (e.t) {
        case "hello":
            state.hubName = e.hubName || state.hubName;
            setOnline(e.online);
            break;
        case "hub":
            state.hubName = e.name || state.hubName;
            setOnline(e.online);
            break;
        case "revoked":
            toast("This phone was removed in AI Hub.");
            unlinked();
            break;
        case "ev":
            for (const ev of e.events || []) onHubEvent(ev);
            break;
    }
}
function setOnline(on) {
    const was = state.online;
    state.online = !!on;
    if (on && !was) refresh();
    else renderBar();
}
async function refresh() {
    if (!state.online) return render();
    try {
        state.overview = await rpc("overview");
        state.hubName = state.overview.hubName || state.hubName;
        state.unread = state.overview.unreadNotes || 0;
        state.usage = state.overview.usage || [];
        if (state.view.name === "chat") await loadChat(state.view.chat, true, state.view.around);
        if (state.view.name === "tasks") await loadTodos(state.view.chat);
        if (state.view.name === "notes") await loadNotes();
    } catch (e) { toast(e.message); }
    render();
    if (state.view.name === "chat" && state.view.around) { jumpTo(state.view.around); state.view.around = 0; }
}

let overviewTimer = null;
function onHubEvent(ev) {
    if (ev.k === "agent" && state.overview) {
        const list = state.overview.agents;
        const i = list.findIndex((a) => a.name === ev.agent.name);
        if (i >= 0) list[i] = ev.agent; else list.push(ev.agent);
        if (state.chat && ev.agent.chat === state.chat.id) {
            const j = state.chat.agents.findIndex((a) => a.name === ev.agent.name);
            if (j >= 0) state.chat.agents[j] = ev.agent; else state.chat.agents.push(ev.agent);
        }
        scheduleRender();
    } else if (ev.k === "overview") {
        clearTimeout(overviewTimer);
        overviewTimer = setTimeout(async () => { try { state.overview = await rpc("overview"); state.usage = state.overview.usage || []; scheduleRender(); } catch { } }, 300);
    } else if ((ev.k === "item" || ev.k === "itemChanged") && state.chat && ev.chat === state.chat.id) {
        const items = state.chat.items;
        const i = items.findIndex((x) => x.id === ev.item.id);
        if (i >= 0) items[i] = ev.item; else items.push(ev.item);
        if (state.view.name === "chat") appendOrUpdate(ev.item, i < 0);
    }
    if (ev.k === "todos") {
        state.todos[ev.chat] = { items: ev.items, main: ev.main };
        setTaskCount(ev.chat, ev.items.filter((t) => t.depth === 0 && isOpenTask(t)).length);
        if (state.view.name === "tasks" && state.view.chat === ev.chat) render();
    } else if (ev.k === "usage") {
        state.usage = ev.usage || [];
        if (state.view.name === "home") render();
    }
    if (ev.k === "note") {
        const here = state.view.name === "chat" && state.chat && state.chat.id === ev.chat && $timeline && $timeline.scrollHeight - $timeline.scrollTop - $timeline.clientHeight < 120 && document.visibilityState === "visible";
        if (here) rpc("noteRead", { chat: ev.chat, item: ev.item.id }).catch(() => {});
        else { state.unread++; banner(ev); }
        if (state.notes) state.notes.unshift({ chat: ev.chat, chatName: ev.chatName, unread: !here, item: ev.item });
        updateBells();
        if (state.view.name === "notes") render();
    } else if (ev.k === "notesChanged") {
        refreshUnread();
    }
    if (ev.k === "item" && state.overview) {
        for (const p of state.overview.projects) for (const c of p.chats) if (c.id === ev.chat) c.last = ev.item.time;
    }
}
let renderQueued = false;
function scheduleRender() {
    if (renderQueued) return;
    renderQueued = true;
    requestAnimationFrame(() => { renderQueued = false; if (state.view.name === "chat") { renderBar(); renderAgents(); } else render(); });
}

// ---------------------------------------------------------------------------------------------- views
function render() {
    $app.replaceChildren();
    if (!state.token) return renderPair();
    if (state.view.name === "chat") return renderChat();
    if (state.view.name === "settings") return renderSettings();
    if (state.view.name === "notes") return renderNotes();
    if (state.view.name === "tasks") return renderTasks();
    renderHome();
}

let $bar = null;
function bar(title, left, right) {
    $bar = h("div", { class: "bar" }, left, h("h1", { text: title }), right);
    return $bar;
}
function onlineBadge(compact) {
    const on = state.online, label = on ? "PC online" : state.connected ? "PC offline" : "Connecting…";
    return h("span", { class: "status" + (compact ? " compact" : ""), title: label, "aria-label": label }, h("span", { class: "dot " + (on ? "online" : "offline") }), compact ? null : label);
}
function renderBar() {
    const s = $app.querySelector(".bar .status");
    if (s) s.replaceWith(onlineBadge(s.classList.contains("compact")));
    const b = $app.querySelector(".banner");
    const want = state.token && !state.online;
    if (want && !b && $bar) $bar.after(h("div", { class: "banner", text: state.connected ? "Your PC is offline: AI Hub is closed or the PC is asleep." : "Connecting to the relay…" }));
    else if (b && !want) b.remove();
    else if (b) b.textContent = state.connected ? "Your PC is offline: AI Hub is closed or the PC is asleep." : "Connecting to the relay…";
}

function renderPair() {
    const input = h("input", { class: "code", inputmode: "numeric", autocomplete: "one-time-code", maxlength: "7", placeholder: "000000", "aria-label": "Code" });
    const err = h("div", { class: "err" });
    const go = h("button", { class: "primary", text: "Link this phone" });
    const submit = async () => {
        const code = input.value.replace(/\D/g, "");
        if (code.length !== 6) { err.textContent = "The code has 6 digits."; return; }
        go.disabled = true; err.textContent = "";
        try {
            const name = /iPhone/.test(navigator.userAgent) ? "iPhone" : /iPad/.test(navigator.userAgent) ? "iPad" : /Android/.test(navigator.userAgent) ? "Android phone" : "Browser";
            const r = await call("pair", { code, name }, false);
            localStorage.setItem(KEY, r.token);
            state.token = r.token; state.hubName = r.hubName || "AI Hub";
            if (!standalone) history.replaceState(null, "", "/#k=" + r.token);
            render(); startStream();
        } catch (e) { err.textContent = e.message; go.disabled = false; }
    };
    input.addEventListener("input", () => { if (input.value.replace(/\D/g, "").length === 6) submit(); });
    input.addEventListener("keydown", (e) => { if (e.key === "Enter") submit(); });
    go.addEventListener("click", submit);
    $app.append(h("div", { class: "pair" },
        h("div", { class: "logo" }, h("i"), h("i")),
        h("h2", { text: "Link to your AI Hub" }),
        h("p", { text: "In AI Hub on your PC, open Phone, connect to " + location.host + " and press \"Link a phone\". Enter the code it shows." }),
        input, err, go,
        !standalone && /iPhone|iPad/.test(navigator.userAgent) ? h("div", { class: "steps" },
            "To open it like an app:",
            h("ol", null, h("li", { text: "Tap Share, then \"Add to Home Screen\"." }), h("li", { text: "Open AI Hub from your Home Screen." }))) : null));
    setTimeout(() => input.focus(), 50);
}

function chatInfo(chat) {
    const agents = (state.overview?.agents || []).filter((a) => a.chat === chat.id);
    const running = agents.filter((a) => a.status === "running").length;
    const queued = agents.filter((a) => a.status === "queued").length;
    return { agents, running, queued };
}

function renderHome() {
    const list = h("div", { class: "scroll" });
    $app.append(bar(state.hubName, null, h("span", { class: "baracts" }, bell(), h("button", { class: "act", text: "Settings", onclick: () => go({ name: "settings" }) }))));
    $app.append(list);
    renderBar();
    const ov = state.overview;
    if (!ov) { list.append(h("div", { class: "empty", text: state.online ? "Loading…" : "Your chats show here when the PC is online." })); return; }
    if (state.usage.length) list.append(usageBlock());
    for (const p of ov.projects) {
        list.append(h("div", { class: "section" }, h("span", { text: p.name }), p.paused ? h("span", { class: "status" }, h("span", { class: "dot paused" }), "paused") : null,
            h("span", { class: "grow" }),
            h("button", { text: p.paused ? "Resume" : "Pause", onclick: () => pauseProject(p) })));
        for (const c of p.chats) {
            const info = chatInfo(c);
            const meta = (c.tasks ? c.tasks + (c.tasks === 1 ? " task · " : " tasks · ") : "") + (info.running ? info.running + " working" : info.queued ? info.queued + " waiting" : c.last ? ago(c.last) : "");
            list.append(h("button", { class: "row", onclick: () => go({ name: "chat", chat: c.id }) },
                h("span", { class: "dot " + (info.running ? "running" : info.queued ? "queued" : p.paused ? "paused" : "") }),
                h("span", { class: "name", text: c.name }),
                h("span", { class: "meta", text: meta }),
                h("span", { class: "chev", text: "›" })));
        }
    }
    if (!ov.projects.length) list.append(h("div", { class: "empty", text: "No projects yet." }));
}

async function pauseProject(p) {
    const op = p.paused ? "resume" : "pause";
    if (op === "pause" && !confirm("Pause every agent of " + p.name + "?")) return;
    try { await rpc(op, { project: p.id }); p.paused = !p.paused; toast(op === "pause" ? "Paused" : "Resumed"); render(); }
    catch (e) { toast(e.message); }
}

function renderSettings() {
    $app.append(bar("Settings", h("button", { class: "back", text: "‹", onclick: () => go({ name: "home" }) }), null));
    const steps = h("button", { class: "row", onclick: () => { setMessagesOnly(!state.messagesOnly); render(); } },
        h("span", { class: "name", text: "Messages only (hide agent steps)" }), h("span", { class: "meta", text: state.messagesOnly ? "On" : "Off" }));
    const unpair = h("button", { class: "row", onclick: async () => {
        if (!confirm("Unlink this phone from " + state.hubName + "?")) return;
        try { await call("unpair"); } catch { }
        unlinked();
    } }, h("span", { class: "name danger", text: "Unlink this phone" }));
    $app.append(h("div", { class: "scroll" }, h("div", { class: "sheet" },
        h("div", { class: "section", text: "Linked to" }),
        h("div", { class: "row" }, h("span", { class: "name", text: state.hubName }), onlineBadge()),
        h("div", { class: "row" }, h("span", { class: "name", text: "Relay" }), h("span", { class: "meta", text: location.host })),
        h("div", { class: "section", text: "Chat" }), steps,
        h("div", { class: "section", text: "This phone" }), unpair)));
}

function go(view) {
    state.view = view;
    if (view.name === "chat") {
        state.chat = null;
        render();
        loadChat(view.chat, false, view.around).then(() => {
            if (state.view.chat !== view.chat) return;
            render();
            if (view.around) jumpTo(view.around);
        });
    } else if (view.name === "notes") { state.chat = null; render(); loadNotes(); }
    else if (view.name === "tasks") { state.taskOpen = 0; state.taskParent = 0; render(); loadTodos(view.chat); }
    else { state.chat = null; render(); }
}
window.addEventListener("popstate", () => { if (state.view.name !== "home") go({ name: "home" }); });

async function loadChat(id, keep, around) {
    if (!state.online) return;
    try {
        const r = await rpc("chat", { chat: id, limit: 80, around: around || 0 });
        if (state.view.chat !== id) return;
        state.chat = { id, ...r };
    } catch (e) { toast(e.message); if (!keep) state.chat = null; }
}

// ---------------------------------------------------------------------------------------------- chat view
let $timeline = null, $agents = null, $to = null;
function renderChat() {
    const c = state.chat;
    const ovChat = state.overview?.projects.flatMap((p) => p.chats.map((x) => ({ ...x, project: p }))).find((x) => x.id === state.view.chat);
    const title = c?.name || ovChat?.name || "Chat";
    $app.append(bar(title, h("button", { class: "back", text: "‹", onclick: () => go({ name: "home" }) }), h("span", { class: "baracts" }, onlineBadge(true), tasksButton(state.view.chat), bell())));
    renderBar();
    $agents = h("div", { class: "agents" });
    $timeline = h("div", { class: "timeline" });
    $app.append($agents, $timeline, composer());
    if (!c) { $timeline.append(h("div", { class: "empty", text: state.online ? "Loading…" : "The chat shows here when the PC is online." })); return; }
    renderAgents();
    if (c.more) $timeline.append(h("button", { class: "more", text: "Earlier messages", onclick: loadEarlier }));
    for (const it of c.items) { const el = itemEl(it); if (el) $timeline.append(el); }
    requestAnimationFrame(() => { $timeline.scrollTop = $timeline.scrollHeight; });
}

const isActive = (a) => a.status === "running" || a.status === "queued" || a.status === "paused";
function renderAgents() {
    if (!$agents || !state.chat) return;
    const to = currentTo();
    const all = state.chat.agents;
    const working = all.filter(isActive);
    const shown = state.agentMode === "all" ? all : all.filter((a) => isActive(a) || a.name === to);
    const sw = (key, label) => h("button", { class: "seg" + (state.agentMode === key ? " on" : ""), onclick: () => { state.agentMode = key; localStorage.setItem("aihub.agents", key); renderAgents(); } }, label);
    $agents.replaceChildren(
        h("button", { class: "chip toggle" + (state.messagesOnly ? " on" : ""), onclick: () => { setMessagesOnly(!state.messagesOnly); render(); } }, state.messagesOnly ? "✓ Messages only" : "Messages only"),
        all.length ? h("span", { class: "segs" }, sw("working", "Working " + working.length), sw("all", "All " + all.length)) : null,
        ...shown.map((a) => h("button", { class: "chip" + (a.name === to ? " on" : ""), onclick: () => { state.to[state.chat.id] = a.name; renderAgents(); syncTo(); } },
            h("span", { class: "dot " + a.status }), a.name, a.tokens ? h("span", { class: "tok", text: shortTok(a.tokens) }) : null)),
        all.some((a) => a.tokens) ? h("span", { class: "none", text: "Chat: " + shortTok(all.reduce((n, a) => n + (a.tokens || 0), 0)) + " tokens" }) : null,
        all.length && state.agentMode === "working" && !working.length ? h("span", { class: "none", text: "No agent is working" }) : null);
}
const shortTok = (n) => n >= 1e9 ? (n / 1e9).toFixed(n >= 1e10 ? 0 : 1) + "B" : n >= 1e6 ? (n / 1e6).toFixed(n >= 1e7 ? 0 : 1) + "M" : n >= 1e3 ? (n / 1e3).toFixed(n >= 1e4 ? 0 : 1) + "k" : String(n);
function setMessagesOnly(on) { state.messagesOnly = on; localStorage.setItem("aihub.msgonly", on ? "1" : "0"); }

function currentTo() {
    const c = state.chat;
    if (!c || !c.agents.length) return null;
    const pick = state.to[c.id];
    if (pick && c.agents.some((a) => a.name === pick)) return pick;
    // whoever the user wrote to last in this chat
    for (let i = c.items.length - 1; i >= 0; i--) {
        const it = c.items[i];
        if (it.type === "user" && it.agent && c.agents.some((a) => a.name === it.agent)) return it.agent;
    }
    const top = c.agents.filter((a) => a.parent === "user");
    return (top.find((a) => a.status === "running") || top[top.length - 1] || c.agents[0]).name;
}
function syncTo() {
    if (!$to || !state.chat) return;
    const to = currentTo();
    $to.replaceChildren(...state.chat.agents.map((a) => h("option", { value: a.name, selected: a.name === to, text: a.name })));
}

function composer() {
    $to = h("select", { onchange: () => { state.to[state.chat.id] = $to.value; renderAgents(); } });
    const ta = h("textarea", { rows: "1", placeholder: "Message… (@name to reach others)", enterkeyhint: "send" });
    const btn = h("button", { class: "send", text: "↑", disabled: true });
    const grow = () => { ta.style.height = "auto"; ta.style.height = Math.min(ta.scrollHeight, 140) + "px"; btn.disabled = !ta.value.trim(); };
    ta.addEventListener("input", grow);
    const submit = async () => {
        const text = ta.value.trim();
        if (!text || !state.chat) return;
        const to = currentTo();
        if (!to && !text.startsWith("@")) { toast("No agent in this chat yet: start one in AI Hub, or use @name."); return; }
        btn.disabled = true;
        try {
            await rpc("send", { chat: state.chat.id, to, text });
            ta.value = ""; grow();
        } catch (e) { toast(e.message); btn.disabled = false; }
    };
    btn.addEventListener("click", submit);
    const box = h("div", { class: "composer" },
        h("div", { class: "to" }, "To", $to),
        h("div", { class: "inrow" }, ta, btn));
    queueMicrotask(syncTo);
    return box;
}

async function loadEarlier() {
    const c = state.chat;
    if (!c || !c.items.length) return;
    try {
        const r = await rpc("chat", { chat: c.id, before: c.items[0].id, limit: 80 });
        const h0 = $timeline.scrollHeight;
        c.items = r.items.concat(c.items); c.more = r.more;
        render();
        $timeline.scrollTop = $timeline.scrollHeight - h0;
    } catch (e) { toast(e.message); }
}

function appendOrUpdate(it, isNew) {
    if (!$timeline) return;
    const old = $timeline.querySelector(`[data-id="${it.id}"]`);
    const el = itemEl(it);
    if (old) { if (el) old.replaceWith(el); else old.remove(); return; }
    if (!el) return;
    const near = $timeline.scrollHeight - $timeline.scrollTop - $timeline.clientHeight < 120;
    $timeline.querySelector(".empty")?.remove();
    $timeline.append(el);
    if (near || it.type === "user") $timeline.scrollTop = $timeline.scrollHeight;
}

function kindOf(name) {
    const a = state.chat?.agents.find((x) => x.name === name) || state.overview?.agents.find((x) => x.name === name);
    return a ? a.kind : "";
}

function itemEl(it) {
    const t = it.type;
    if (state.messagesOnly && (t === "tool" || t === "status" || t === "spawn")) return null;
    if (t === "tool") {
        return h("div", { class: "item tool", "data-id": it.id, text: (it.agent ? it.agent + "  " : "") + it.text });
    }
    if (t === "status" || t === "spawn" || t === "file") {
        return h("div", { class: "item small", "data-id": it.id }, (it.agent ? it.agent + " · " : "") + firstLine(it.text), files(it));
    }
    const cls = t === "user" ? "user" : t === "msg" ? "msg" : t === "error" ? "error" : "agent";
    const who = t === "user"
        ? h("div", { class: "who" }, "You → " + (it.to || it.agent || ""), h("span", { text: clock(it.time) }))
        : h("div", { class: "who" }, h("b", { class: kindOf(it.agent), text: it.agent || "hub" }), t === "msg" && it.to ? "→ " + it.to : null, h("span", { text: clock(it.time) }));
    const body = markdown(it.text);
    const bubble = h("div", { class: "bubble" }, body, files(it));
    const long = (it.text || "").length > 900 || (it.text || "").split("\n").length > 14;
    const parts = [who, bubble];
    if (long && t !== "user") {
        body.classList.add("clamp");
        const more = h("button", { class: "showall", text: "Show all" });
        more.addEventListener("click", () => { body.classList.toggle("clamp"); more.textContent = body.classList.contains("clamp") ? "Show all" : "Show less"; });
        parts.push(more);
    }
    if (t === "user") {
        const acts = h("div", { class: "acts" });
        if (it.cancelled?.length) acts.append(h("span", { class: "note", text: "Cancelled" }));
        else if (it.unread?.length) {
            acts.append(h("span", { class: "note", text: "Not read yet" }),
                h("button", { text: "Send now", onclick: () => itemAction("sendNow", it) }),
                h("button", { text: "Cancel", onclick: () => itemAction("cancel", it) }));
        }
        if (acts.childNodes.length) parts.push(acts);
    }
    return h("div", { class: "item " + cls, "data-id": it.id }, parts);
}
const firstLine = (s) => { const l = (s || "").split("\n")[0]; return l.length > 160 ? l.slice(0, 160) + "…" : l; };

async function itemAction(op, it) {
    try { const r = await rpc(op, { chat: state.chat.id, item: it.id }); toast(op === "cancel" ? "Cancelled" : "Sent now to " + (r.agents || []).join(", ")); }
    catch (e) { toast(e.message); }
}

function files(it) {
    if (!it.files?.length) return null;
    return h("div", { class: "files" }, it.files.map((f) => {
        if (!f.image) return h("span", { class: "file", text: f.name });
        const img = h("img", { class: "thumb", alt: f.name });
        loadImage(it, f, false).then((url) => { if (url) img.src = url; });
        img.addEventListener("click", () => openViewer(it, f));
        return img;
    }));
}

const imageCache = new Map();
async function loadImage(it, f, full) {
    const key = state.chat?.id + ":" + it.id + ":" + f.i + (full ? ":full" : "");
    if (imageCache.has(key)) return imageCache.get(key);
    const p = rpc("file", { chat: state.chat.id, item: it.id, i: f.i, full }).then((r) => {
        const bin = atob(r.data);
        const bytes = new Uint8Array(bin.length);
        for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
        return URL.createObjectURL(new Blob([bytes], { type: r.mime || "image/png" }));
    }).catch(() => null);
    imageCache.set(key, p);
    return p;
}
async function openViewer(it, f) {
    const img = h("img", { alt: f.name });
    const v = h("div", { class: "viewer", onclick: (e) => { if (e.target === v) v.remove(); } }, img, h("button", { class: "close", text: "×", onclick: () => v.remove() }));
    document.body.append(v);
    img.src = (await loadImage(it, f, false)) || "";
    const full = await loadImage(it, f, true);
    if (full) img.src = full;
}

// ---------------------------------------------------------------------------------------------- notifications
function bell() {
    const b = h("button", { class: "bell", "aria-label": "Messages for you", onclick: () => go({ name: "notes" }) },
        h("span", { class: "bellicon" }), h("span", { class: "badge" }));
    queueMicrotask(updateBells);
    return b;
}
function updateBells() {
    for (const b of document.querySelectorAll(".bell .badge")) { b.textContent = state.unread > 99 ? "99+" : String(state.unread); b.style.display = state.unread > 0 ? "" : "none"; }
}
async function refreshUnread() {
    try { const r = await rpc("notes", { limit: 10 }); state.unread = r.unread; updateBells(); if (state.view.name === "notes") loadNotes(); } catch { }
}
async function loadNotes() {
    if (!state.online) return render();
    try { const r = await rpc("notes", { limit: 100 }); state.notes = r.notes; state.unread = r.unread; } catch (e) { toast(e.message); }
    if (state.view.name === "notes") render();
}
const snippet = (it) => { let t = (it.text || "").replace(/[#*`>|_]+/g, "").replace(/\s+/g, " ").trim(); if (!t && it.files?.length) t = it.files[0].name; return t.length > 200 ? t.slice(0, 200) + "…" : t; };
function renderNotes() {
    const notes = state.notes;
    const anyUnread = notes?.some((n) => n.unread);
    $app.append(bar("Messages for you", h("button", { class: "back", text: "‹", onclick: () => go({ name: "home" }) }),
        anyUnread ? h("button", { class: "act", text: "Mark all read", onclick: async () => { try { await rpc("notesAllRead"); state.unread = 0; notes.forEach((n) => n.unread = false); updateBells(); render(); } catch (e) { toast(e.message); } } }) : null));
    renderBar();
    const list = h("div", { class: "scroll" });
    $app.append(list);
    if (!notes) { list.append(h("div", { class: "empty", text: state.online ? "Loading…" : "Shows when the PC is online." })); return; }
    if (!notes.length) { list.append(h("div", { class: "empty", text: "No message for you yet. Agents' answers to you show here." })); return; }
    for (const n of notes) list.append(noteRow(n));
}
function noteRow(n) {
    const it = n.item;
    return h("button", { class: "note" + (n.unread ? " unread" : ""), onclick: () => openNote(n) },
        h("span", { class: "ndot" }),
        h("span", { class: "nbody" },
            h("span", { class: "ntop" }, h("b", { class: kindOf(it.agent), text: it.agent || "hub" }), h("span", { class: "nchat", text: " · " + (n.chatName || "") }), h("span", { class: "nwhen", text: ago(it.time) })),
            h("span", { class: "ntext", text: snippet(it) })));
}
async function openNote(n) {
    if (n.unread) { n.unread = false; state.unread = Math.max(0, state.unread - 1); updateBells(); rpc("noteRead", { chat: n.chat, item: n.item.id }).catch(() => {}); }
    go({ name: "chat", chat: n.chat, around: n.item.id });
}
function jumpTo(id) {
    requestAnimationFrame(() => {
        const el = $timeline?.querySelector(`[data-id="${id}"]`);
        if (!el) return;
        el.scrollIntoView({ block: "center" });
        el.classList.add("flash");
        setTimeout(() => el.classList.remove("flash"), 2200);
    });
}
let bannerTimer = null;
function banner(ev) {
    document.querySelector(".notebanner")?.remove();
    const b = h("button", { class: "notebanner", onclick: () => { b.remove(); openNote({ chat: ev.chat, chatName: ev.chatName, unread: true, item: ev.item }); } },
        h("span", { class: "ntop" }, h("b", { class: kindOf(ev.item.agent), text: ev.item.agent || "hub" }), h("span", { class: "nchat", text: " · " + (ev.chatName || "") })),
        h("span", { class: "ntext", text: snippet(ev.item) }));
    document.body.append(b);
    clearTimeout(bannerTimer);
    bannerTimer = setTimeout(() => b.remove(), 6000);
}

// ---------------------------------------------------------------------------------------------- tasks
const isOpenTask = (t) => t.status === "todo" || t.status === "doing" || t.status === "blocked";
function chatTaskCount(chat) {
    const t = state.todos[chat];
    if (t) return t.items.filter((x) => x.depth === 0 && isOpenTask(x)).length;
    for (const p of state.overview?.projects || []) for (const c of p.chats) if (c.id === chat) return c.tasks || 0;
    return 0;
}
function setTaskCount(chat, n) {
    for (const p of state.overview?.projects || []) for (const c of p.chats) if (c.id === chat) c.tasks = n;
    for (const b of document.querySelectorAll(".tasksbtn[data-chat=\"" + chat + "\"] .count")) { b.textContent = n; b.style.display = n ? "" : "none"; }
}
function tasksButton(chat) {
    const n = chatTaskCount(chat);
    return h("button", { class: "tasksbtn", "data-chat": chat, "aria-label": "Tasks", onclick: () => go({ name: "tasks", chat }) },
        "Tasks", h("span", { class: "count", text: String(n), style: n ? null : "display:none" }));
}
async function loadTodos(chat) {
    if (!state.online) return render();
    try { const r = await rpc("todos", { chat }); state.todos[chat] = { items: r.items, main: r.main }; setTaskCount(chat, r.items.filter((t) => t.depth === 0 && isOpenTask(t)).length); }
    catch (e) { toast(e.message); }
    if (state.view.name === "tasks" && state.view.chat === chat) render();
}
async function todoCall(op, args) {
    try { const r = await rpc(op, { chat: state.view.chat, ...args }); state.todos[state.view.chat] = { items: r.items, main: r.main }; render(); return true; }
    catch (e) { toast(e.message); return false; }
}
const GLYPH = { todo: "○", doing: "◐", done: "✓", blocked: "!", skipped: "–" };
function renderTasks() {
    const chat = state.view.chat;
    const ovChat = state.overview?.projects.flatMap((p) => p.chats).find((x) => x.id === chat);
    const data = state.todos[chat];
    const anyDone = data?.items.some((t) => t.depth === 0 && !isOpenTask(t));
    $app.append(bar("Tasks · " + (ovChat?.name || "Chat"), h("button", { class: "back", text: "‹", onclick: () => go({ name: "chat", chat }) }),
        anyDone ? h("button", { class: "act", text: "Clear done", onclick: () => todoCall("todosClear", {}) }) : null));
    renderBar();
    const list = h("div", { class: "scroll tasks" });
    $app.append(list);
    if (!data) list.append(h("div", { class: "empty", text: state.online ? "Loading…" : "Shows when the PC is online." }));
    else if (!data.items.length) list.append(h("div", { class: "empty", text: "No tasks yet. A task you give this chat lands here, and its agents split it into sub tasks and mark their progress live." }));
    else for (const t of data.items) list.append(taskRow(t));
    // add box
    const parent = state.taskParent && data?.items.find((t) => t.id === state.taskParent);
    const ta = h("textarea", { rows: "1", placeholder: parent ? "Sub task of #" + parent.id + "…" : "Give this chat a task…", enterkeyhint: "send" });
    const btn = h("button", { class: "send", text: "+", disabled: true, "aria-label": "Add task" });
    const grow = () => { ta.style.height = "auto"; ta.style.height = Math.min(ta.scrollHeight, 140) + "px"; btn.disabled = !ta.value.trim(); };
    ta.addEventListener("input", grow);
    const submit = async () => {
        const text = ta.value.trim(); if (!text) return;
        btn.disabled = true;
        if (await todoCall("todoAdd", { text, parent: parent ? parent.id : 0 })) { state.taskParent = 0; }
        else btn.disabled = false;
    };
    btn.addEventListener("click", submit);
    ta.addEventListener("keydown", (e) => { if (e.key === "Enter" && !e.shiftKey) { e.preventDefault(); submit(); } });
    const hint = parent ? h("button", { class: "taskhint", onclick: () => { state.taskParent = 0; render(); } }, "Sub task of #" + parent.id + " " + parent.title + "  ✕")
        : h("div", { class: "taskhint", text: data?.main ? "Sent to " + data.main + ", the chat's main agent." : "No agent in this chat yet: the task waits in the list." });
    $app.append(h("div", { class: "composer" }, hint, h("div", { class: "inrow" }, ta, btn)));
    if (parent) setTimeout(() => ta.focus(), 50);
}
function taskRow(t) {
    const open = state.taskOpen === t.id;
    const showBar = (t.progress > 0 || t.kids > 0) && t.status !== "done" && t.status !== "skipped";
    const row = h("div", { class: "task " + t.status + (t.depth === 0 ? " top" : "") + (open ? " open" : ""), style: "padding-left:" + (14 + Math.min(t.depth, 6) * 18) + "px" },
        h("button", { class: "glyph", "aria-label": "Task " + t.id + " " + t.status, text: GLYPH[t.status] || "○",
            onclick: () => todoCall("todoSet", { id: t.id, status: t.status === "todo" ? "doing" : t.status === "doing" ? "done" : "todo" }) }),
        h("button", { class: "tbody", onclick: () => { state.taskOpen = open ? 0 : t.id; render(); } },
            h("div", { class: "ttitle" }, h("span", { class: "tid", text: "#" + t.id }), " " + t.title),
            t.note && t.note !== t.title ? h("div", { class: "tnote", text: t.note }) : null,
            showBar ? h("div", { class: "tbar" }, h("i", { style: "width:" + t.progress + "%" })) : null),
        h("div", { class: "tmeta" }, t.owner ? h("span", { text: t.owner }) : null, (t.progress > 0 || t.kids > 0) && t.status !== "skipped" ? h("b", { text: t.progress + "%" }) : null));
    if (!open) return row;
    const act = (label, fn, cls) => h("button", { class: cls || "", text: label, onclick: fn });
    return h("div", null, row, h("div", { class: "tacts", style: "padding-left:" + (46 + Math.min(t.depth, 6) * 18) + "px" },
        t.status !== "doing" ? act("Start", () => todoCall("todoSet", { id: t.id, status: "doing" })) : null,
        t.status !== "done" ? act("Done", () => todoCall("todoSet", { id: t.id, status: "done" })) : act("Reopen", () => todoCall("todoSet", { id: t.id, status: "todo" })),
        t.status !== "blocked" ? act("Blocked", () => todoCall("todoSet", { id: t.id, status: "blocked" })) : null,
        act("Sub task", () => { state.taskParent = t.id; state.taskOpen = 0; render(); }),
        act("Remove", () => { if (confirm("Remove task #" + t.id + (t.kids ? " and its sub tasks" : "") + "?")) todoCall("todoRemove", { id: t.id }); }, "danger")));
}
function usageBlock() {
    const box = h("div", { class: "usage" });
    let last = null;
    for (const w of state.usage) {
        const pct = Math.round(w.used * 100);
        const lvl = pct >= 95 ? "hot" : pct >= 80 ? "warm" : "";
        box.append(h("div", { class: "urow" },
            h("span", { class: "uprov " + (w.provider === "Claude" ? "claude" : "gpt"), text: w.provider !== last ? w.provider : "" }),
            h("span", { class: "ulabel", text: w.label }),
            h("span", { class: "ubar " + lvl }, h("i", { style: "width:" + pct + "%" })),
            h("span", { class: "upct " + lvl, text: pct + "%" }),
            h("span", { class: "ureset", text: w.reset || "" })));
        last = w.provider;
    }
    return box;
}

// ---------------------------------------------------------------------------------------------- start
// #c=<chat id> opens that chat (links from AI Hub, tests)
{ const m = /[#&]c=([\w-]+)/.exec(location.hash); const n = /[#&]m=(\d+)/.exec(location.hash); if (m && state.token) state.view = { name: "chat", chat: m[1], around: n ? Number(n[1]) : 0 }; else if (/[#&]notes\b/.test(location.hash) && state.token) state.view = { name: "notes" }; const t = /[#&]tasks=([\w-]+)/.exec(location.hash); if (t && state.token) state.view = { name: "tasks", chat: t[1] }; }
render();
if (state.token) startStream();
