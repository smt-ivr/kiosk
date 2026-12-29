// Runs the real site code on this computer and checks it with a simulated kiosk and, unless --quick, a browser and the C# program.
import { spawn } from "node:child_process";
import { mkdtempSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { pbkdf2Sync } from "node:crypto";
import assert from "node:assert/strict";

const port = 8790, base = `http://127.0.0.1:${port}`, dir = mkdtempSync(join(tmpdir(), "kiosk-site-"));
const server = spawn("npx", ["wrangler", "dev", "--port", String(port), "--persist-to", dir], { detached: true, env: { ...process.env, WRANGLER_SEND_METRICS: "false" } });
let log = "";
server.stdout.on("data", (d) => (log += d)); server.stderr.on("data", (d) => (log += d));
const run = (cmd, args, env) => new Promise((done) => spawn(cmd, args, { stdio: "inherit", env: { ...process.env, ...env } }).on("exit", done));
const derive = (user, password) => pbkdf2Sync(password, `kiosk:${user}:auth`, 300000, 32, "sha256").toString("hex");

try {
  for (let i = 0; ; i++) { try { if ((await fetch(base + "/kiosk/")).ok) break; } catch {} assert(i < 120, "the site did not start"); await new Promise((r) => setTimeout(r, 500)); }
  let cookie = "";
  const post = async (path, body = {}, headers = {}) => { const r = await fetch(`${base}/kiosk/api/${path}`, { method: "POST", body: JSON.stringify(body), headers: { origin: base, cookie, ...headers } }); return { status: r.status, set: r.headers.get("set-cookie"), ...(await r.json()) }; };
  const auth = derive("owner", "password1"), other = derive("someone", "password1");

  assert.equal((await fetch(base + "/kiosk", { redirect: "manual" })).status, 307);
  assert.match((await fetch(base + "/kiosk/")).headers.get("content-security-policy"), /default-src 'none'/);
  for (const [file, part] of [["", "<!doctype html>"], ["style.css", "box-sizing"], ["app.js", "function showLogin"]]) assert.ok((await (await fetch(`${base}/kiosk/${file}`)).text()).includes(part), file);
  assert.equal((await post("login", { user: "owner", auth })).error, "auth"); // before anyone registered
  const pc = await post("device/join", { user: "owner", auth, wrap: "w", name: "one", create: true });
  assert.equal(pc.status, 200); assert.match(pc.token, /^[0-9a-f]{64}$/);
  assert.equal((await post("device/join", { user: "owner", auth, wrap: "w", name: "x", create: true })).error, "taken");
  const stranger = await post("device/join", { user: "someone", auth: other, wrap: "w", name: "two", create: true });

  assert.equal((await post("computers")).status, 401);
  assert.equal((await post("login", { user: "owner", auth }, { origin: "https://evil.example" })).error, "origin");
  const signed = await post("login", { user: "owner", auth });
  assert.match(signed.set, /HttpOnly; SameSite=Strict/);
  cookie = signed.set.split(";")[0];
  assert.deepEqual((await post("computers")).computers.map((c) => [c.name, c.online]), [["one", false]]);
  assert.equal((await post("call", { device: pc.device, method: "x" })).error, "offline");
  assert.equal((await post("call", { device: stranger.device, method: "x" })).error, "offline"); // another owner's computer

  const connect = (user, token) => new Promise((ok, no) => { const w = new WebSocket(`ws://127.0.0.1:${port}/kiosk/api/device/connect`, { headers: { authorization: `Bearer ${user}.${token}` } }); w.onopen = () => ok(w); w.onerror = () => no(new Error("refused")); });
  await assert.rejects(connect("owner", stranger.token));
  const ws = await connect("owner", pc.token);
  ws.onmessage = (m) => { const q = JSON.parse(m.data); ws.send(JSON.stringify(q.method === "bad" ? { id: q.id, error: "denied" } : { id: q.id, error: "", result: { got: q.args } })); };
  assert.equal((await post("computers")).computers[0].online, true);
  assert.deepEqual((await post("call", { device: pc.device, method: "ok", args: { a: "שלום" } })).result, { got: { a: "שלום" } });
  assert.equal((await post("call", { device: pc.device, method: "bad" })).error, "denied");

  const bearer = { authorization: `Bearer owner.${pc.token}` }, data = crypto.getRandomValues(new Uint8Array(65536)), big = new Uint8Array(2_500_000).map((_, i) => data[i % 65536]);
  for (let i = 0; i < 16; i++) assert.equal((await fetch(base + "/kiosk/api/device/backup", { method: "PUT", body: i === 15 ? big : data, headers: bearer })).status, 200);
  const { backups } = await (await fetch(base + "/kiosk/api/device/backups", { headers: bearer })).json();
  assert.equal(backups.length, 14); assert.equal(backups[0].size, big.length);
  assert.deepEqual(new Uint8Array(await (await fetch(`${base}/kiosk/api/device/backup/${backups[0].id}`, { headers: bearer })).arrayBuffer()), big);
  assert.equal((await fetch(`${base}/kiosk/api/device/backup/${backups[0].id}`, { headers: { authorization: `Bearer someone.${stranger.token}` } })).status, 404);

  await post("device/password", { auth: derive("owner", "password2"), wrap: "w2" }, bearer);
  assert.equal((await post("computers")).status, 401); // signed out everywhere
  for (let i = 0; i < 8; i++) assert.equal((await post("login", { user: "owner", auth })).error, "auth");
  assert.equal((await post("login", { user: "owner", auth: derive("owner", "password2") })).error, "attempts");
  cookie = (await post("login", { user: "someone", auth: other })).set.split(";")[0];
  assert.equal((await post("remove", { device: stranger.device })).status, 200);
  assert.equal((await post("computers")).computers.length, 0);
  ws.close();
  console.log("ok: site");
  if (!process.argv.includes("--quick")) assert.equal(await run("dotnet", ["test", "../tests/Kiosk.Tests", "--filter", "CloudTests|Customer_and_admin_flow"], { KIOSK_SITE: base + "/kiosk" }), 0);
} catch (e) { console.error(log.slice(-3000)); throw e; }
finally { process.kill(-server.pid); await new Promise((r) => setTimeout(r, 1500)); rmSync(dir, { recursive: true, force: true }); }
