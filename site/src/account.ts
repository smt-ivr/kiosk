import { DurableObject } from "cloudflare:workers";

export interface Reply { error?: string; status?: number; body?: Record<string, unknown> }

const DAY = 86400_000, CHUNK = 1024 * 1024, KEEP_BACKUPS = 14, MAX_DEVICES = 50, CALL_TIMEOUT = 20_000;

const hex = (b: ArrayBuffer | Uint8Array) => [...new Uint8Array(b)].map((x) => x.toString(16).padStart(2, "0")).join("");
/** Tokens and derived passwords are stored only as hashes, and looked up or compared as hashes. */
const hash = async (s: string) => hex(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(s)));
const newToken = () => hex(crypto.getRandomValues(new Uint8Array(32)));
const equal = (a: string, b: string) => {
  const e = new TextEncoder(), x = e.encode(a), y = e.encode(b);
  return x.byteLength === y.byteLength && crypto.subtle.timingSafeEqual(x, y);
};

/** One owner: the computers, the signed-in browsers and the encrypted backups. */
export class Account extends DurableObject<Env> {
  private sql = this.ctx.storage.sql;
  private waiting = new Map<string, { device: string; done: (r: Reply) => void }>();

  /** Names that nobody registered leave nothing in storage. */
  exists(): boolean { return this.sql.exec("SELECT 1 FROM sqlite_master WHERE name='account'").toArray().length > 0; }

  async create(auth: string, wrap: string, name: string): Promise<Reply> {
    const stored = await hash(auth);
    if (this.exists()) return { error: "taken", status: 409 };
    this.sql.exec(`
      CREATE TABLE account(auth TEXT NOT NULL, wrap TEXT NOT NULL);
      CREATE TABLE device(id TEXT PRIMARY KEY, name TEXT NOT NULL, token TEXT NOT NULL UNIQUE, version TEXT NOT NULL DEFAULT '', seen INTEGER NOT NULL);
      CREATE TABLE session(token TEXT PRIMARY KEY, expires INTEGER NOT NULL);
      CREATE TABLE failure(ip TEXT NOT NULL, at INTEGER NOT NULL);
      CREATE TABLE backup(id TEXT PRIMARY KEY, device TEXT NOT NULL, at INTEGER NOT NULL, size INTEGER NOT NULL);
      CREATE TABLE chunk(backup TEXT NOT NULL, n INTEGER NOT NULL, data BLOB NOT NULL, PRIMARY KEY(backup, n));`);
    this.sql.exec("INSERT INTO account VALUES(?,?)", stored, wrap);
    return this.addDevice(name, wrap);
  }

  async join(auth: string, name: string, ip: string): Promise<Reply> {
    const error = await this.verify(auth, ip);
    if (error) return { error, status: error === "attempts" ? 429 : 401 };
    if (this.sql.exec<{ n: number }>("SELECT COUNT(*) n FROM device").one().n >= MAX_DEVICES) return { error: "full", status: 409 };
    return this.addDevice(name, this.sql.exec<{ wrap: string }>("SELECT wrap FROM account").one().wrap);
  }

  private async addDevice(name: string, wrap: string): Promise<Reply> {
    const id = crypto.randomUUID(), token = newToken();
    this.sql.exec("INSERT INTO device(id,name,token,seen) VALUES(?,?,?,?)", id, name, await hash(token), Date.now());
    return { body: { device: id, token, wrap } };
  }

  /** "" when correct. Guessing is limited for each address, and for all of them together. */
  private async verify(auth: string, ip: string): Promise<string> {
    if (!this.exists()) return "auth";
    const given = await hash(auth), now = Date.now();
    this.sql.exec("DELETE FROM failure WHERE at<?", now - 3600_000);
    const mine = this.sql.exec<{ n: number }>("SELECT COUNT(*) n FROM failure WHERE ip=? AND at>?", ip, now - 900_000).one().n;
    const all = this.sql.exec<{ n: number }>("SELECT COUNT(*) n FROM failure").one().n;
    if (mine >= 8 || all >= 200) return "attempts";
    if (equal(given, this.sql.exec<{ auth: string }>("SELECT auth FROM account").one().auth)) return "";
    this.sql.exec("INSERT INTO failure VALUES(?,?)", ip, now);
    return "auth";
  }

  // ---- computers ----
  private async device(token: string): Promise<string | null> {
    const h = await hash(token);
    return this.exists() ? (this.sql.exec<{ id: string }>("SELECT id FROM device WHERE token=?", h).toArray()[0]?.id ?? null) : null;
  }

  /** The permanent connection of a computer. It is opened from the computer, so no router settings are needed. */
  async fetch(request: Request): Promise<Response> {
    const id = await this.device((request.headers.get("authorization") ?? "").split(".")[1] ?? "");
    if (!id) return Response.json({ error: "auth" }, { status: 401 });
    for (const old of this.ctx.getWebSockets(id)) old.close(4000, "replaced");
    const [client, server] = Object.values(new WebSocketPair());
    this.ctx.acceptWebSocket(server, [id]);
    this.sql.exec("UPDATE device SET seen=?, version=? WHERE id=?", Date.now(), (request.headers.get("x-kiosk-version") ?? "").slice(0, 20), id);
    return new Response(null, { status: 101, webSocket: client });
  }

  async webSocketMessage(ws: WebSocket, message: string | ArrayBuffer): Promise<void> {
    if (typeof message !== "string") return;
    let m: { id?: string; error?: string; result?: unknown };
    try { m = JSON.parse(message); } catch { return; }
    const w = m.id ? this.waiting.get(m.id) : undefined;
    if (w && this.ctx.getTags(ws).includes(w.device)) w.done(m.error ? { error: m.error } : { body: { result: m.result } });
  }

  async webSocketClose(ws: WebSocket): Promise<void> { this.gone(ws); }
  async webSocketError(ws: WebSocket): Promise<void> { this.gone(ws); }

  private gone(ws: WebSocket) {
    const id = this.ctx.getTags(ws)[0];
    this.sql.exec("UPDATE device SET seen=? WHERE id=?", Date.now(), id);
    if (this.online(id, ws)) return; // it has already connected again
    for (const w of this.waiting.values()) if (w.device === id) w.done({ error: "offline", status: 503 });
  }

  private online(device: string, except?: WebSocket): WebSocket | undefined {
    return this.ctx.getWebSockets(device).find((w) => w !== except && w.readyState === WebSocket.OPEN);
  }

  async setPassword(token: string, auth: string, wrap: string): Promise<Reply> {
    if (!(await this.device(token))) return { error: "auth", status: 401 };
    const stored = await hash(auth);
    this.sql.exec("UPDATE account SET auth=?, wrap=?", stored, wrap);
    this.sql.exec("DELETE FROM session"); // every browser signs in again
    return {};
  }

  /** Disconnecting keeps the backups, so that they can be restored later. */
  async leave(token: string): Promise<Reply> {
    const id = await this.device(token);
    if (!id) return {};
    this.sql.exec("UPDATE device SET token=? WHERE id=?", await hash(newToken()), id);
    for (const w of this.ctx.getWebSockets(id)) w.close(4001, "left");
    return {};
  }

  // ---- backups ----
  async saveBackup(token: string, data: Uint8Array): Promise<Reply> {
    const device = await this.device(token);
    if (!device) return { error: "auth", status: 401 };
    const id = crypto.randomUUID();
    this.ctx.storage.transactionSync(() => {
      this.sql.exec("INSERT INTO backup VALUES(?,?,?,?)", id, device, Date.now(), data.byteLength);
      for (let n = 0; n * CHUNK < data.byteLength; n++) this.sql.exec("INSERT INTO chunk VALUES(?,?,?)", id, n, data.slice(n * CHUNK, (n + 1) * CHUNK));
      const old = "SELECT id FROM backup WHERE device=? ORDER BY at DESC, rowid DESC LIMIT -1 OFFSET ?";
      this.sql.exec(`DELETE FROM chunk WHERE backup IN (${old})`, device, KEEP_BACKUPS);
      this.sql.exec(`DELETE FROM backup WHERE id IN (${old})`, device, KEEP_BACKUPS);
    });
    return { body: { id } };
  }

  private backups() {
    return this.sql.exec("SELECT b.id, b.device, d.name, b.at, b.size FROM backup b JOIN device d ON d.id=b.device ORDER BY b.at DESC").toArray();
  }

  async backupsFor(token: string): Promise<Reply> {
    return (await this.device(token)) ? { body: { backups: this.backups() } } : { error: "auth", status: 401 };
  }

  async readBackup(token: string, id: string): Promise<Uint8Array | null> {
    if (!(await this.device(token))) return null;
    const info = this.sql.exec<{ size: number }>("SELECT size FROM backup WHERE id=?", id).toArray()[0];
    if (!info) return null;
    const all = new Uint8Array(info.size);
    let at = 0;
    for (const c of this.sql.exec<{ data: ArrayBuffer }>("SELECT data FROM chunk WHERE backup=? ORDER BY n", id)) { all.set(new Uint8Array(c.data), at); at += c.data.byteLength; }
    return all;
  }

  // ---- the owner's browser ----
  async login(auth: string, ip: string): Promise<{ token?: string; error?: string }> {
    const error = await this.verify(auth, ip);
    if (error) return { error };
    const token = newToken();
    this.sql.exec("DELETE FROM session WHERE expires<?", Date.now());
    this.sql.exec("INSERT INTO session VALUES(?,?)", await hash(token), Date.now() + 7 * DAY);
    return { token };
  }

  private async signedIn(token: string): Promise<boolean> {
    const h = await hash(token);
    return this.exists() && this.sql.exec("SELECT 1 FROM session WHERE token=? AND expires>?", h, Date.now()).toArray().length > 0;
  }

  async logout(token: string): Promise<void> {
    const h = await hash(token);
    if (this.exists()) this.sql.exec("DELETE FROM session WHERE token=?", h);
  }

  async computers(token: string): Promise<Reply> {
    if (!(await this.signedIn(token))) return { error: "auth", status: 401 };
    const list = this.sql.exec<{ id: string; name: string; version: string; seen: number }>("SELECT id,name,version,seen FROM device ORDER BY name").toArray();
    return { body: { computers: list.map((d) => ({ ...d, online: !!this.online(d.id) })), backups: this.backups() } };
  }

  /** Passes a request to the computer and waits for its answer. The computer decides what it allows. */
  async call(token: string, device: string, method: string, args: string): Promise<Reply> {
    if (!(await this.signedIn(token))) return { error: "auth", status: 401 };
    const ws = this.online(device);
    if (!ws) return { error: "offline", status: 503 };
    const id = crypto.randomUUID();
    return new Promise<Reply>((resolve) => {
      const timer = setTimeout(() => done({ error: "timeout", status: 504 }), CALL_TIMEOUT);
      const done = (r: Reply) => { clearTimeout(timer); this.waiting.delete(id); resolve(r); };
      this.waiting.set(id, { device, done });
      try { ws.send(JSON.stringify({ id, method, args: JSON.parse(args) })); } catch { done({ error: "offline", status: 503 }); }
    });
  }

  async remove(token: string, device: string): Promise<Reply> {
    if (!(await this.signedIn(token))) return { error: "auth", status: 401 };
    for (const w of this.ctx.getWebSockets(device)) w.close(4001, "removed");
    this.ctx.storage.transactionSync(() => {
      this.sql.exec("DELETE FROM chunk WHERE backup IN (SELECT id FROM backup WHERE device=?)", device);
      this.sql.exec("DELETE FROM backup WHERE device=?", device);
      this.sql.exec("DELETE FROM device WHERE id=?", device);
    });
    return {};
  }
}

/** Limits how many accounts can be opened, because the program and this site are public. */
export class Registry extends DurableObject<Env> {
  constructor(ctx: DurableObjectState, env: Env) {
    super(ctx, env);
    ctx.storage.sql.exec("CREATE TABLE IF NOT EXISTS opened(user TEXT PRIMARY KEY, ip TEXT NOT NULL, at INTEGER NOT NULL)");
  }

  allow(user: string, ip: string): boolean {
    const sql = this.ctx.storage.sql, now = Date.now();
    sql.exec("UPDATE opened SET ip='' WHERE at<?", now - DAY); // addresses are kept for one day
    const all = sql.exec<{ n: number }>("SELECT COUNT(*) n FROM opened").one().n;
    const mine = sql.exec<{ n: number }>("SELECT COUNT(*) n FROM opened WHERE ip=?", ip).one().n;
    if (all >= 200 || mine >= 5) return false;
    sql.exec("INSERT OR REPLACE INTO opened VALUES(?,?,?)", user, ip, now);
    return true;
  }
}
