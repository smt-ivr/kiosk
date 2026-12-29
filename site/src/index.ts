import type { Reply } from "./account";
import indexHtml from "../pages/index.html";
import styleCss from "../pages/style.css.txt";
import appJs from "../pages/app.js.txt";
export { Account, Registry } from "./account";

// The site relays between the owner's browser and the kiosk computers, and keeps encrypted backups.
// Customers and balances live only on the computer itself.

const USER = /^[a-z0-9-]{3,30}$/, SECRET = /^[0-9a-f]{64}$/;
const MAX_JSON = 64 * 1024, MAX_BACKUP = 10 * 1024 * 1024;

const json = (body: unknown, status = 200, headers: Record<string, string> = {}) =>
  Response.json(body, { status, headers: { "cache-control": "no-store", "x-content-type-options": "nosniff", ...headers } });
const fail = (error: string, status: number) => json({ error }, status);
const send = (r: Reply) => (r.error ? fail(r.error, r.status ?? 400) : json(r.body ?? {}));

/** Reads at most max bytes, whatever the Content-Length header claims. */
async function read(request: Request, max: number): Promise<Uint8Array | null> {
  if (Number(request.headers.get("content-length") ?? 0) > max) return null;
  const parts: Uint8Array[] = [];
  let size = 0;
  for await (const part of request.body ?? []) {
    size += part.byteLength;
    if (size > max) return null;
    parts.push(part);
  }
  const all = new Uint8Array(size);
  let at = 0;
  for (const p of parts) { all.set(p, at); at += p.byteLength; }
  return all;
}

async function readJson(request: Request): Promise<Record<string, unknown> | null> {
  const bytes = await read(request, MAX_JSON);
  if (!bytes) return null;
  try {
    const value: unknown = JSON.parse(new TextDecoder().decode(bytes));
    return value && typeof value === "object" && !Array.isArray(value) ? (value as Record<string, unknown>) : null;
  } catch { return null; }
}

const PAGES: Record<string, [type: string, body: string]> = {
  "/kiosk/": ["text/html", indexHtml], "/kiosk/style.css": ["text/css", styleCss], "/kiosk/app.js": ["text/javascript", appJs],
};

function page(url: URL): Response {
  if (url.pathname === "/kiosk") return Response.redirect(url.origin + "/kiosk/", 307);
  const found = PAGES[url.pathname];
  if (!found) return new Response("Not found", { status: 404 });
  return new Response(found[1], { headers: {
    "content-type": found[0] + "; charset=utf-8", "cache-control": "no-cache",
    "content-security-policy": "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; form-action 'none'; base-uri 'none'; frame-ancestors 'none'",
    "x-content-type-options": "nosniff", "referrer-policy": "no-referrer",
  } });
}

const text = (v: unknown, max: number) => (typeof v === "string" ? v.trim().slice(0, max) : "");

function cookie(value: string, age: number, url: URL) {
  const secure = url.protocol === "https:" ? " Secure;" : ""; // plain http only exists on a developer's computer
  return { "set-cookie": `kiosk=${value}; Path=/kiosk; HttpOnly;${secure} SameSite=Strict; Max-Age=${age}` };
}

export default {
  async fetch(request, env): Promise<Response> {
    const url = new URL(request.url);
    if (!url.pathname.startsWith("/kiosk/api/")) return page(url);
    const path = url.pathname.slice("/kiosk/api/".length);
    const ip = request.headers.get("cf-connecting-ip") ?? "local";
    const account = (user: string) => env.ACCOUNTS.get(env.ACCOUNTS.idFromName(user));

    // ---- a kiosk computer ----
    if (path.startsWith("device/")) {
      if (path === "device/join" && request.method === "POST") {
        const b = await readJson(request);
        const user = text(b?.user, 40), auth = text(b?.auth, 64), wrap = text(b?.wrap, 400), name = text(b?.name, 60) || "מחשב";
        if (!b || !USER.test(user) || !SECRET.test(auth)) return fail("bad", 400);
        if (b.create === true) {
          if (!wrap) return fail("bad", 400);
          if (await account(user).exists()) return fail("taken", 409);
          if (!(await env.REGISTRY.get(env.REGISTRY.idFromName("all")).allow(user, ip))) return fail("busy", 429);
          return send(await account(user).create(auth, wrap, name));
        }
        return send(await account(user).join(auth, name, ip));
      }
      const [user, token] = (request.headers.get("authorization") ?? "").replace(/^Bearer /, "").split(".");
      if (!USER.test(user ?? "") || !SECRET.test(token ?? "")) return fail("auth", 401);
      const a = account(user);
      if (path === "device/connect") {
        if (request.headers.get("upgrade") !== "websocket") return fail("bad", 426);
        return a.fetch(request);
      }
      if (path === "device/backup" && request.method === "PUT") {
        const data = await read(request, MAX_BACKUP);
        return data?.byteLength ? send(await a.saveBackup(token, data)) : fail("size", 413);
      }
      if (path === "device/backups" && request.method === "GET") return send(await a.backupsFor(token));
      const id = path.match(/^device\/backup\/([0-9a-f-]{36})$/)?.[1];
      if (id && request.method === "GET") {
        const data = await a.readBackup(token, id);
        return data ? new Response(data, { headers: { "content-type": "application/octet-stream", "cache-control": "no-store" } }) : fail("missing", 404);
      }
      if (path === "device/password" && request.method === "POST") {
        const b = await readJson(request), auth = text(b?.auth, 64), wrap = text(b?.wrap, 400);
        return SECRET.test(auth) && wrap ? send(await a.setPassword(token, auth, wrap)) : fail("bad", 400);
      }
      if (path === "device/leave" && request.method === "POST") return send(await a.leave(token));
      return fail("missing", 404);
    }

    // ---- the owner's browser ----
    if (request.method !== "POST") return fail("missing", 404);
    // Together with the SameSite cookie, this keeps other sites from acting for a signed-in owner.
    if (request.headers.get("origin") !== url.origin) return fail("origin", 403);
    const b = await readJson(request);
    if (!b) return fail("bad", 400);
    if (path === "login") {
      const user = text(b.user, 40).toLowerCase(), auth = text(b.auth, 64);
      if (!USER.test(user) || !SECRET.test(auth)) return fail("auth", 401);
      const r = await account(user).login(auth, ip);
      return r.token ? json({}, 200, cookie(`${user}.${r.token}`, 7 * 86400, url)) : fail(r.error ?? "auth", r.error === "attempts" ? 429 : 401);
    }
    const [user, token] = (request.headers.get("cookie")?.match(/(?:^|;\s*)kiosk=([^;]+)/)?.[1] ?? "").split(".");
    if (!USER.test(user ?? "") || !SECRET.test(token ?? "")) return fail("auth", 401);
    const a = account(user);
    switch (path) {
      case "logout": await a.logout(token); return json({}, 200, cookie("", 0, url));
      case "computers": return send(await a.computers(token));
      case "call": return send(await a.call(token, text(b.device, 40), text(b.method, 40), JSON.stringify(b.args ?? {})));
      case "remove": return send(await a.remove(token, text(b.device, 40)));
      default: return fail("missing", 404);
    }
  },
} satisfies ExportedHandler<Env>;
