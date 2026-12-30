// AI Hub relay: lets phones follow and drive an AI Hub that runs on a PC at home, through a server both can reach.
// One relay serves many AI Hubs (each friend links their own). The AI Hub connects out to the relay (nothing is
// opened on the PC), shows a pairing code, and a phone that enters the code is linked to that AI Hub for good
// (until it is removed in AI Hub). No dependencies: Node 18+ only.
//
//   node server.mjs [--port 4100] [--host 127.0.0.1] [--data /var/lib/aihub-relay]
//
// Hub API   (Authorization: Hub <hubId>.<secret>)
//   POST /api/hub/register {name}          -> {hubId, secret}        (no auth; rate limited)
//   GET  /api/hub/stream                   -> event stream: rpc, linked, unlinked, ping
//   POST /api/hub/push   {events:[...]}    -> fanned out to the hub's phones
//   POST /api/hub/reply  {id, ok, result | error}
//   POST /api/hub/code                     -> {code, expiresIn}
//   GET  /api/hub/devices                  -> {devices:[...]}
//   POST /api/hub/unlink {device}
//   POST /api/hub/name   {name}
// Phone API (Authorization: Device <deviceId>.<secret>)
//   POST /api/pair {code, name}            -> {token, hubName}       (no auth; rate limited)
//   GET  /api/stream                       -> event stream: hello, hub, ev, revoked, ping
//   POST /api/rpc  {op, args}              -> whatever the hub answers (503 while the PC is offline)
//   POST /api/unpair
// Event streams are newline-delimited JSON ({"t": type, ...}\n), read with fetch() streaming.
import http from "node:http";
import crypto from "node:crypto";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const VERSION = 1;
const arg = (name, def) => { const i = process.argv.indexOf("--" + name); return i > 0 ? process.argv[i + 1] : def; };
const PORT = Number(arg("port", process.env.PORT || 4100));
const HOST = arg("host", "127.0.0.1");
const DATA_DIR = arg("data", process.env.AIHUB_RELAY_DATA || path.join(path.dirname(fileURLToPath(import.meta.url)), "data"));
const PUBLIC_DIR = path.join(path.dirname(fileURLToPath(import.meta.url)), "public");
const DATA_FILE = path.join(DATA_DIR, "relay.json");

const MAX_HUBS = 200;
const MAX_DEVICES_PER_HUB = 20;
const CODE_TTL_MS = 5 * 60 * 1000;
const RPC_TIMEOUT_MS = 30 * 1000;
const MAX_BODY = 40 * 1024 * 1024;
const PING_MS = 20 * 1000;

// ------------------------------------------------------------------------------------------------ storage
// hubs[id] = {secretHash, name, created, lastSeen, devices: {id: {tokenHash, name, created, lastSeen}}}
let db = { hubs: {} };
try { db = JSON.parse(fs.readFileSync(DATA_FILE, "utf8")); if (!db.hubs) db.hubs = {}; } catch { }
let saveTimer = null;
function save() {
    if (saveTimer) return;
    saveTimer = setTimeout(() => {
        saveTimer = null;
        try {
            fs.mkdirSync(DATA_DIR, { recursive: true });
            fs.writeFileSync(DATA_FILE + ".tmp", JSON.stringify(db, null, 1), { mode: 0o600 });
            fs.renameSync(DATA_FILE + ".tmp", DATA_FILE);
        } catch (e) { console.error("save failed:", e.message); }
    }, 500);
}

const sha = (s) => crypto.createHash("sha256").update(s).digest("hex");
const rid = (n) => crypto.randomBytes(n).toString("base64url");
const same = (a, b) => { const x = Buffer.from(a), y = Buffer.from(b); return x.length === y.length && crypto.timingSafeEqual(x, y); };

// ------------------------------------------------------------------------------------------------ live state
const hubStreams = new Map();     // hubId -> res
const deviceStreams = new Map();  // hubId -> Set<{deviceId, res}>
const pending = new Map();        // rpc id -> {hubId, resolve, timer}
const codes = new Map();          // code -> {hubId, expires}
const limits = new Map();         // key -> {count, reset}

function limited(key, max, windowMs) {
    const now = Date.now();
    let l = limits.get(key);
    if (!l || l.reset < now) { l = { count: 0, reset: now + windowMs }; limits.set(key, l); }
    l.count++;
    return l.count > max;
}
setInterval(() => {
    const now = Date.now();
    for (const [k, l] of limits) if (l.reset < now) limits.delete(k);
    for (const [c, v] of codes) if (v.expires < now) codes.delete(c);
}, 60 * 1000).unref();

function streamOpen(req, res) {
    res.writeHead(200, {
        "Content-Type": "application/x-ndjson; charset=utf-8",
        "Cache-Control": "no-store",
        "X-Accel-Buffering": "no",
        "Connection": "keep-alive",
    });
    res.socket?.setNoDelay(true);
    res.socket?.setKeepAlive(true, PING_MS);
}
const send = (res, obj) => { try { res.write(JSON.stringify(obj) + "\n"); } catch { } };

setInterval(() => {
    for (const res of hubStreams.values()) send(res, { t: "ping" });
    for (const set of deviceStreams.values()) for (const d of set) send(d.res, { t: "ping" });
}, PING_MS).unref();

function toDevices(hubId, obj, onlyDevice) {
    const set = deviceStreams.get(hubId);
    if (!set) return;
    for (const d of set) if (!onlyDevice || d.deviceId === onlyDevice) send(d.res, obj);
}

// ------------------------------------------------------------------------------------------------ http helpers
function json(res, code, obj) {
    const body = JSON.stringify(obj);
    res.writeHead(code, { "Content-Type": "application/json; charset=utf-8", "Cache-Control": "no-store" });
    res.end(body);
}
function readBody(req) {
    return new Promise((resolve, reject) => {
        const chunks = []; let size = 0;
        req.on("data", (c) => { size += c.length; if (size > MAX_BODY) { reject(new Error("too large")); req.destroy(); } else chunks.push(c); });
        req.on("end", () => {
            if (!chunks.length) return resolve({});
            try { resolve(JSON.parse(Buffer.concat(chunks).toString("utf8"))); } catch { reject(new Error("bad json")); }
        });
        req.on("error", reject);
    });
}
const ipOf = (req) => (req.headers["x-real-ip"] || req.socket.remoteAddress || "?").toString();

function authHub(req) {
    const m = /^Hub ([\w-]+)\.([\w-]+)$/.exec(req.headers.authorization || "");
    if (!m) return null;
    const hub = db.hubs[m[1]];
    if (!hub || !same(hub.secretHash, sha(m[2]))) return null;
    hub.lastSeen = new Date().toISOString();
    return { hubId: m[1], hub };
}
function authDevice(req) {
    const m = /^Device ([\w-]+)\.([\w-]+)\.([\w-]+)$/.exec(req.headers.authorization || "");
    if (!m) return null;
    const hub = db.hubs[m[1]];
    const dev = hub && hub.devices[m[2]];
    if (!dev || !same(dev.tokenHash, sha(m[3]))) return null;
    dev.lastSeen = new Date().toISOString();
    return { hubId: m[1], hub, deviceId: m[2], dev };
}

const devicesOf = (hub) => Object.entries(hub.devices).map(([id, d]) => ({ id, name: d.name, created: d.created, lastSeen: d.lastSeen }));

// ------------------------------------------------------------------------------------------------ routes
async function api(req, res, route) {
    const ip = ipOf(req);
    if (route === "ping") return json(res, 200, { ok: true, app: "aihub-relay", version: VERSION });

    // ---------------------------------------------------------------- hub side
    if (route === "hub/register" && req.method === "POST") {
        if (limited("reg:" + ip, 10, 60 * 60 * 1000)) return json(res, 429, { error: "Too many new links from this address. Try again in an hour." });
        if (Object.keys(db.hubs).length >= MAX_HUBS) return json(res, 507, { error: "This relay is full." });
        const body = await readBody(req);
        const hubId = rid(12), secret = rid(24);
        db.hubs[hubId] = { secretHash: sha(secret), name: String(body.name || "AI Hub").slice(0, 60), created: new Date().toISOString(), devices: {} };
        save();
        return json(res, 200, { hubId, secret });
    }
    if (route.startsWith("hub/")) {
        const a = authHub(req);
        if (!a) return json(res, 401, { error: "This AI Hub is not known to the relay (it may have been reset). Connect again." });
        const { hubId, hub } = a;
        switch (route) {
            case "hub/stream": {
                const old = hubStreams.get(hubId);
                if (old) { send(old, { t: "replaced" }); old.end(); }
                streamOpen(req, res);
                hubStreams.set(hubId, res);
                send(res, { t: "hello", name: hub.name, devices: devicesOf(hub) });
                toDevices(hubId, { t: "hub", online: true, name: hub.name });
                save();
                req.on("close", () => {
                    if (hubStreams.get(hubId) !== res) return;
                    hubStreams.delete(hubId);
                    toDevices(hubId, { t: "hub", online: false, name: hub.name });
                    for (const [id, p] of pending) if (p.hubId === hubId) { clearTimeout(p.timer); pending.delete(id); p.resolve({ code: 503, body: { error: "The PC went offline." } }); }
                });
                return;
            }
            case "hub/push": {
                const body = await readBody(req);
                const events = Array.isArray(body.events) ? body.events : [];
                if (events.length) toDevices(hubId, { t: "ev", events }, body.device || null);
                return json(res, 200, { ok: true, devices: deviceStreams.get(hubId)?.size || 0 });
            }
            case "hub/reply": {
                const body = await readBody(req);
                const p = pending.get(body.id);
                if (p && p.hubId === hubId) {
                    clearTimeout(p.timer); pending.delete(body.id);
                    p.resolve(body.ok === false ? { code: 400, body: { error: body.error || "Failed" } } : { code: 200, body: body.result ?? {} });
                }
                return json(res, 200, { ok: true });
            }
            case "hub/code": {
                if (limited("code:" + hubId, 30, 60 * 60 * 1000)) return json(res, 429, { error: "Too many codes. Wait a little." });
                for (const [c, v] of codes) if (v.hubId === hubId) codes.delete(c);
                let code;
                do code = String(crypto.randomInt(0, 1000000)).padStart(6, "0"); while (codes.has(code));
                codes.set(code, { hubId, expires: Date.now() + CODE_TTL_MS });
                return json(res, 200, { code, expiresIn: CODE_TTL_MS / 1000 });
            }
            case "hub/devices":
                return json(res, 200, { devices: devicesOf(hub) });
            case "hub/unlink": {
                const body = await readBody(req);
                if (hub.devices[body.device]) {
                    delete hub.devices[body.device]; save();
                    toDevices(hubId, { t: "revoked" }, body.device);
                    const set = deviceStreams.get(hubId);
                    if (set) for (const d of [...set]) if (d.deviceId === body.device) { d.res.end(); set.delete(d); }
                }
                return json(res, 200, { ok: true, devices: devicesOf(hub) });
            }
            case "hub/name": {
                const body = await readBody(req);
                hub.name = String(body.name || hub.name).slice(0, 60); save();
                return json(res, 200, { ok: true });
            }
            case "hub/forget": {
                for (const c of [...codes.keys()]) if (codes.get(c).hubId === hubId) codes.delete(c);
                toDevices(hubId, { t: "revoked" });
                delete db.hubs[hubId]; save();
                hubStreams.get(hubId)?.end();
                return json(res, 200, { ok: true });
            }
        }
        return json(res, 404, { error: "Unknown call" });
    }

    // ---------------------------------------------------------------- phone side
    if (route === "pair" && req.method === "POST") {
        if (limited("pair:" + ip, 12, 10 * 60 * 1000)) return json(res, 429, { error: "Too many tries. Wait 10 minutes." });
        const body = await readBody(req);
        const code = String(body.code || "").replace(/\D/g, "");
        const c = codes.get(code);
        if (!c || c.expires < Date.now()) return json(res, 400, { error: "That code is wrong or has expired. Make a new one in AI Hub." });
        const hub = db.hubs[c.hubId];
        if (!hub) return json(res, 400, { error: "That AI Hub is gone." });
        if (Object.keys(hub.devices).length >= MAX_DEVICES_PER_HUB) return json(res, 400, { error: "Too many phones linked. Remove one in AI Hub." });
        codes.delete(code);
        const deviceId = rid(9), secret = rid(24);
        const name = String(body.name || "Phone").slice(0, 40);
        hub.devices[deviceId] = { tokenHash: sha(secret), name, created: new Date().toISOString(), lastSeen: new Date().toISOString() };
        save();
        const hs = hubStreams.get(c.hubId);
        if (hs) send(hs, { t: "linked", device: { id: deviceId, name }, devices: devicesOf(hub) });
        return json(res, 200, { token: `${c.hubId}.${deviceId}.${secret}`, hubName: hub.name });
    }

    const d = authDevice(req);
    if (!d) return json(res, 401, { error: "This phone is not linked (or was removed). Enter a new code." });
    const { hubId, hub, deviceId } = d;
    switch (route) {
        case "stream": {
            streamOpen(req, res);
            let set = deviceStreams.get(hubId);
            if (!set) deviceStreams.set(hubId, set = new Set());
            const entry = { deviceId, res };
            set.add(entry);
            send(res, { t: "hello", hubName: hub.name, online: hubStreams.has(hubId), device: deviceId });
            const hs = hubStreams.get(hubId);
            if (hs) send(hs, { t: "watch", device: deviceId, on: true });
            req.on("close", () => {
                set.delete(entry);
                const h = hubStreams.get(hubId);
                if (h) send(h, { t: "watch", device: deviceId, on: false });
            });
            return;
        }
        case "rpc": {
            const body = await readBody(req);
            const hs = hubStreams.get(hubId);
            if (!hs) return json(res, 503, { error: "The PC is offline (AI Hub is closed or the PC is asleep)." });
            const id = rid(9);
            const result = await new Promise((resolve) => {
                const timer = setTimeout(() => { pending.delete(id); resolve({ code: 504, body: { error: "AI Hub did not answer in time." } }); }, RPC_TIMEOUT_MS);
                pending.set(id, { hubId, resolve, timer });
                send(hs, { t: "rpc", id, device: deviceId, op: String(body.op || ""), args: body.args || {} });
            });
            return json(res, result.code, result.body);
        }
        case "unpair": {
            delete hub.devices[deviceId]; save();
            const hs = hubStreams.get(hubId);
            if (hs) send(hs, { t: "unlinked", device: deviceId, devices: devicesOf(hub) });
            return json(res, 200, { ok: true });
        }
    }
    return json(res, 404, { error: "Unknown call" });
}

// ------------------------------------------------------------------------------------------------ static files
const TYPES = { ".html": "text/html; charset=utf-8", ".js": "text/javascript; charset=utf-8", ".css": "text/css; charset=utf-8",
    ".png": "image/png", ".svg": "image/svg+xml", ".webmanifest": "application/manifest+json", ".json": "application/json" };
function serveStatic(req, res, url) {
    let p = decodeURIComponent(url.pathname);
    if (p === "/" || p === "") p = "/index.html";
    const file = path.normalize(path.join(PUBLIC_DIR, p));
    if (!file.startsWith(PUBLIC_DIR + path.sep)) { res.writeHead(403); return res.end(); }
    fs.readFile(file, (err, data) => {
        if (err) {
            // unknown paths open the app (it routes itself)
            if (!path.extname(p)) return serveStatic(req, res, new URL("/index.html", url));
            res.writeHead(404); return res.end("Not found");
        }
        const ext = path.extname(file);
        res.writeHead(200, {
            "Content-Type": TYPES[ext] || "application/octet-stream",
            "Cache-Control": ext === ".png" ? "public, max-age=86400" : "no-cache",
            "X-Content-Type-Options": "nosniff",
            "Referrer-Policy": "no-referrer",
            ...(ext === ".html" ? { "Content-Security-Policy": "default-src 'self'; img-src 'self' data: blob:; style-src 'self' 'unsafe-inline'; connect-src 'self'; frame-ancestors 'none'" } : {}),
        });
        res.end(data);
    });
}

const server = http.createServer(async (req, res) => {
    const url = new URL(req.url, "http://relay");
    try {
        if (url.pathname.startsWith("/api/")) return await api(req, res, url.pathname.slice(5).replace(/\/+$/, ""));
        if (req.method !== "GET" && req.method !== "HEAD") { res.writeHead(405); return res.end(); }
        serveStatic(req, res, url);
    } catch (e) {
        if (!res.headersSent) json(res, e.message === "too large" ? 413 : 400, { error: e.message });
        else try { res.end(); } catch { }
    }
});
server.requestTimeout = 0;      // streams stay open
server.headersTimeout = 30000;
server.keepAliveTimeout = 65000;
server.listen(PORT, HOST, () => console.log(`AI Hub relay v${VERSION} on http://${HOST}:${PORT} (data ${DATA_FILE})`));
const bye = () => { clearTimeout(saveTimer); try { fs.mkdirSync(DATA_DIR, { recursive: true }); fs.writeFileSync(DATA_FILE, JSON.stringify(db, null, 1), { mode: 0o600 }); } catch { } process.exit(0); };
process.on("SIGTERM", bye); process.on("SIGINT", bye);
