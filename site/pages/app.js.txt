// The page talks only to /kiosk/api. Text from the computer is always added as text, never as HTML.
const app = document.getElementById("app"), toastBox = document.getElementById("toast");
const state = { computers: [], backups: [], device: localStorage.kioskDevice ?? "", page: "home", timer: 0, turn: 0 };

const ERRORS = {
  auth: "הפרטים אינם נכונים.", attempts: "יותר מדי ניסיונות. נסו שוב בעוד רבע שעה.", offline: "המחשב אינו מחובר כעת. ודאו שהוא דולק ומחובר לאינטרנט.",
  timeout: "המחשב לא ענה בזמן. בדקו אם הפעולה בוצעה לפני שמנסים שוב.", denied: "הפעולה חסומה בהגדרות שבמחשב עצמו.", duplicate: "כבר קיים לקוח עם הפרטים האלה.",
  missing: "הפריט כבר לא קיים.", argument: "אחד הפרטים אינו תקין.",
};
class ApiError extends Error { constructor(code) { super(ERRORS[code] ?? "הפעולה נכשלה. נסו שוב."); this.code = code; } }

async function api(path, body = {}) {
  let r;
  try { r = await fetch("/kiosk/api/" + path, { method: "POST", headers: { "content-type": "application/json" }, body: JSON.stringify(body) }); }
  catch { const e = new ApiError("network"); e.message = "אין חיבור לאינטרנט."; throw e; }
  const answer = await r.json().catch(() => ({}));
  if (r.ok) return answer;
  if (answer.error === "auth" && path !== "login") showLogin();
  throw new ApiError(answer.error);
}
const call = async (method, args = {}) => (await api("call", { device: state.device, method, args })).result;

// ---- small helpers ----
function el(tag, props = {}, ...children) {
  const e = document.createElement(tag);
  for (const [k, v] of Object.entries(props)) {
    if (k.startsWith("on")) e.addEventListener(k.slice(2), v);
    else if (k in e && k !== "list") e[k] = v;
    else e.setAttribute(k, v);
  }
  e.append(...children.flat(Infinity).filter((c) => c != null && c !== false && c !== ""));
  return e;
}
const row = (...c) => el("div", { className: "row" }, c), mid = (...c) => el("div", { className: "row mid" }, c);
const card = (title, ...c) => el("section", { className: "card" }, title && el("h2", {}, title), c);
const muted = (t) => el("p", { className: "muted" }, t);
const field = (label, input) => el("label", {}, label, input);
const check = (label, on) => { const input = el("input", { type: "checkbox", checked: !!on }); return [el("label", { className: "check" }, input, label), input]; };
const money = (a) => el("span", { className: "sum" }, (a < 0 ? "-" : "") + "₪" + (Math.abs(a) / 100).toFixed(2));
const when = (t) => new Date(t).toLocaleString("he-IL", { dateStyle: "short", timeStyle: "short" });
const time = (s) => (s >= 3600 ? Math.floor(s / 3600) + ":" : "") + String(Math.floor(s / 60) % 60).padStart(2, "0") + ":" + String(Math.floor(s % 60)).padStart(2, "0");
const parseMoney = (t) => (/^\d{1,6}(\.\d{1,2})?$/.test(t.trim()) ? Math.round(Number(t) * 100) : null);

let toastTimer;
function toast(text) { toastBox.textContent = text; clearTimeout(toastTimer); toastTimer = setTimeout(() => (toastBox.textContent = ""), 6000); }

/** A button that cannot be pressed twice while its action is still running. */
function button(text, action, kind = "") {
  const b = el("button", { type: "button", className: kind }, text);
  b.onclick = async () => {
    b.disabled = true;
    try { await action(); } catch (e) { if (!(e instanceof ApiError)) console.error(e); toast(e instanceof ApiError ? e.message : "הפעולה נכשלה."); }
    b.disabled = false;
  };
  return b;
}

/** Opens a form in a dialog. The action may throw to keep it open. */
function ask(title, about, inputs, ok, action, kind = "main") {
  const d = el("dialog"), error = el("p", { className: "bad" }), submit = el("button", { className: kind }, ok);
  const form = el("form", { onsubmit: async (e) => {
    e.preventDefault();
    submit.disabled = true;
    try { await action(); d.close(); } catch (x) { error.textContent = x.message; }
    submit.disabled = false;
  } }, el("h2", {}, title), about && muted(about), inputs, error, mid(submit, el("button", { type: "button", onclick: () => d.close() }, "ביטול")));
  d.append(form);
  d.onclose = () => d.remove();
  document.body.append(d);
  d.showModal();
}
const need = (ok, text) => { if (!ok) throw new Error(text); };

// ---- sign in ----
async function derive(user, password) {
  // The same as CloudCrypto.Derive in the program. The password itself never leaves the browser.
  const e = new TextEncoder(), key = await crypto.subtle.importKey("raw", e.encode(password), "PBKDF2", false, ["deriveBits"]);
  const bits = await crypto.subtle.deriveBits({ name: "PBKDF2", hash: "SHA-256", salt: e.encode(`kiosk:${user}:auth`), iterations: 300000 }, key, 256);
  return [...new Uint8Array(bits)].map((b) => b.toString(16).padStart(2, "0")).join("");
}

function showLogin() {
  clearTimeout(state.timer);
  state.turn++;
  const user = el("input", { name: "username", autocomplete: "username", dir: "ltr", required: true, autocapitalize: "none" });
  const password = el("input", { name: "password", type: "password", autocomplete: "current-password", dir: "ltr", required: true });
  const error = el("p", { className: "bad", role: "alert" }), submit = el("button", { className: "main" }, "כניסה");
  app.replaceChildren(el("div", { className: "login" }, el("form", { className: "card", onsubmit: async (e) => {
    e.preventDefault();
    submit.disabled = true;
    try {
      const name = user.value.trim().toLowerCase();
      await api("login", { user: name, auth: await derive(name, password.value) });
      await start();
    } catch (x) { error.textContent = x.message; }
    submit.disabled = false;
  } }, el("h1", {}, "ניהול הקיוסק"), field("שם משתמש", user), field("סיסמה", password), error, submit,
    muted("את החשבון פותחים בתוכנה, במחשב עצמו: ניהול ← הגדרות ← חיבור לאתר הניהול."))));
  user.focus();
}

// ---- layout ----
const PAGES = { home: ["ראשי", home], customers: ["לקוחות", customers], coupons: ["קופונים", coupons], apps: ["תוכנות", apps], report: ["דוח", report], settings: ["הגדרות", settings], computer: ["המחשב", computer] };

async function start() {
  await refreshComputers();
  if (!state.computers.some((c) => c.id === state.device)) state.device = (state.computers.find((c) => c.online) ?? state.computers[0])?.id ?? "";
  open("home");
}
async function refreshComputers() { Object.assign(state, await api("computers")); }
const current = () => state.computers.find((c) => c.id === state.device);

async function open(page) {
  clearTimeout(state.timer);
  state.page = page;
  const turn = ++state.turn, main = el("main", {}, muted("טוען..."));
  const pick = el("select", { "aria-label": "מחשב", onchange: () => { state.device = localStorage.kioskDevice = pick.value; open(state.page); } },
    state.computers.map((c) => el("option", { value: c.id, selected: c.id === state.device }, (c.online ? "● " : "○ ") + c.name)));
  app.replaceChildren(el("div", { className: "shell" }, el("nav", {}, el("strong", {}, "ניהול הקיוסק"), pick,
    Object.entries(PAGES).map(([id, [name]]) => el("button", { onclick: () => open(id), ...(id === page ? { "aria-current": "page" } : {}) }, name)),
    el("div", { className: "space" }), el("button", { onclick: async () => { await api("logout").catch(() => {}); showLogin(); } }, "יציאה")), main));
  const show = (...c) => { if (turn === state.turn) main.replaceChildren(...c.flat(Infinity).filter(Boolean)); };
  const title = el("h1", {}, PAGES[page][0]);
  if (!current()) return show(title, muted("אין עדיין מחשבים בחשבון."));
  try { await PAGES[page][1](show, title, () => turn === state.turn); }
  catch (e) {
    if (!(e instanceof ApiError)) console.error(e);
    show(title, card("", el("p", {}, e instanceof ApiError ? e.message : "הטעינה נכשלה."), e.code === "offline" && muted("נראה לאחרונה: " + when(current().seen)),
      mid(button("ניסיון נוסף", async () => { await refreshComputers(); open(page); }, "main"))));
  }
}

function ledger(list) {
  const kinds = { load: "טעינה", reduce: "הפחתה", refund: "החזר", coupon: "מימוש קופון", issue: "הנפקת קופון", charge: "שימוש" };
  if (!list.length) return muted("עדיין אין פעולות.");
  return el("div", {}, list.map((l) => el("div", { className: "item" }, el("div", {}, el("b", {}, kinds[l.kind] ?? l.kind), muted([l.who, l.note, l.code, when(l.at)].filter(Boolean).join(" · "))),
    el("b", { className: l.sum < 0 ? "" : "good" }, money(l.sum)))));
}
const number = (label, value) => el("div", { className: "card" }, el("span", { className: "muted" }, label), el("b", {}, value));

// ---- main page ----
async function home(show, title, alive) {
  const o = await call("overview");
  const screens = el("div"), draw = (list) => screens.replaceChildren(...(list.length ? list.map((s) => screen(s, o)) : [muted("אין כרגע מסך קיוסק פתוח.")]));
  draw(o.screens);
  show(title, el("div", { className: "numbers" }, number("שימוש היום", money(o.usedToday)), number("נטען היום", money(o.loadedToday)), number("שימוש החודש", money(o.usedMonth)), number("לקוחות", String(o.customers))),
    card("מסכים פעילים", screens), quickLoad(), card("פעולות אחרונות", ledger(o.ledger)));
  const next = () => { state.timer = setTimeout(async () => {
    if (!document.hidden && !document.querySelector("dialog")) try { const list = await call("screens"); if (alive()) draw(list); } catch { /* shown on the next action */ }
    if (alive()) next();
  }, 5000); };
  next();
}

function screen(s, o) {
  const order = (kind, extra) => call("order", { screen: s.id, kind, ...extra });
  const about = [s.customer || "אף לקוח לא נכנס", s.app, s.secondsLeft != null && "נשארו " + time(s.secondsLeft)].filter(Boolean).join(" · ");
  const actions = o.control ? [
    button("הודעה", () => { const t = el("textarea", { maxLength: 300, rows: 3, required: true }); ask("הודעה למסך", "", field("טקסט", t), "שליחה", async () => { await order(0, { text: t.value }); toast("ההודעה נשלחה."); }); }),
    (s.customer || s.app) && button("סיום השימוש", () => ask("לסיים את השימוש?", "התוכנות שהלקוח פתח ייסגרו מיד, ועבודה שלא נשמרה תאבד.", [], "סיום", async () => { await order(1); toast("השימוש הסתיים."); }, "danger")),
    o.room && !s.app && button("פתיחה חינם", () => { const m = el("input", { type: "number", min: 1, max: 1440, value: 30, required: true }); ask("פתיחת המחשב בלי תשלום", "המחשב ייפתח מיד, וינעל שוב בסוף הזמן.", field("דקות", m), "פתיחה", async () => { await order(2, { minutes: Number(m.value) }); toast("המחשב נפתח."); }); }, "main"),
    button("יציאה מהקיוסק", () => ask("לסגור את מסך הקיוסק?", "במשתמש קיוסק נעול המחשב יחזור למסך הכניסה של Windows. בחשבון שלכם ייפתח שולחן העבודה.", [], "יציאה", async () => { await order(3); toast("נשלח."); }, "danger")),
  ] : [];
  return el("div", { className: "item" }, el("div", {}, el("b", {}, el("span", { className: "dot on" }), s.app ? "בשימוש" : "ממתין ללקוח"), muted(about)), mid(actions));
}

function quickLoad() {
  const find = el("input", { type: "search", placeholder: "שם, מספר זהות או טלפון", "aria-label": "חיפוש לקוח" }), results = el("div");
  let timer, turn = 0;
  const search = async () => {
    const mine = ++turn, text = find.value.trim();
    if (text.length < 2) return results.replaceChildren();
    const list = await call("customers", { find: text });
    if (mine === turn) results.replaceChildren(...(list.length ? list.slice(0, 5).map((c) => customerItem(c, search)) : [muted("לא נמצא לקוח מתאים.")]));
  };
  find.oninput = () => { clearTimeout(timer); timer = setTimeout(() => search().catch((e) => toast(e.message)), 350); };
  return card("טעינה מהירה ללקוח", find, results);
}

const ids = (c) => [c.nationalId, c.phone, !c.active && "חסום"].filter(Boolean).join(" · ");
function customerItem(c, reload) {
  const other = el("input", { className: "short", placeholder: "סכום", inputMode: "decimal", "aria-label": "סכום לטעינה" });
  const load = async (sum) => { const fresh = await call("load", { id: c.id, sum }); toast(`נטענו ₪${(sum / 100).toFixed(2)} ל${c.name}. היתרה: ₪${(fresh.balanceAgorot / 100).toFixed(2)}`); await reload(); };
  return el("div", { className: "item" }, el("div", {}, el("b", {}, c.name, " · ", money(c.balanceAgorot)), muted(ids(c))),
    mid([1000, 2000, 5000].map((s) => button("₪" + s / 100, () => load(s))), other,
      button("טעינה", () => { const s = parseMoney(other.value); if (!s) return toast("הסכום אינו תקין."); return load(s); }, "main"), button("פתיחה", () => customer(c.id))));
}

// ---- customers ----
async function customers(show, title) {
  const find = el("input", { type: "search", placeholder: "חיפוש לפי שם, מספר זהות או טלפון", "aria-label": "חיפוש" }), list = el("div");
  let turn = 0, timer;
  const fill = async () => {
    const mine = ++turn, found = await call("customers", { find: find.value });
    if (mine === turn) list.replaceChildren(...(found.length ? found.map((c) => customerItem(c, fill)) : [muted("אין לקוחות להצגה.")]));
  };
  find.oninput = () => { clearTimeout(timer); timer = setTimeout(() => fill().catch((e) => toast(e.message)), 350); };
  await fill();
  show(title, mid(find, button("לקוח חדש", newCustomer, "main")), card("", list));
}

function newCustomer() {
  const name = el("input", { required: true, maxLength: 60 }), id = el("input", { inputMode: "numeric", dir: "ltr" }), phone = el("input", { type: "tel", dir: "ltr" }), password = el("input", { type: "password", autocomplete: "new-password", required: true, minLength: 4 });
  ask("לקוח חדש", "ממלאים מספר זהות או טלפון, לפי שיטת הכניסה שבהגדרות.", [field("שם מלא", name), field("מספר זהות", id), field("טלפון", phone), field("סיסמה", password)], "יצירה",
    async () => { const c = await call("addCustomer", { name: name.value, nationalId: id.value, phone: phone.value, password: password.value }); customer(c.id); });
}

async function customer(id) {
  if (state.page !== "customers") await open("customers");
  const main = document.querySelector("main"), { customer: c, ledger: l } = await call("customer", { id });
  const reload = () => customer(id), amount = el("input", { className: "short", placeholder: "סכום", inputMode: "decimal", "aria-label": "סכום" });
  const change = (method, text) => async () => { const sum = parseMoney(amount.value); if (!sum) return toast("הסכום אינו תקין."); await call(method, { id, sum }); toast(text); await reload(); };
  main.replaceChildren(el("h1", {}, c.name), mid(button("חזרה לרשימה", () => open("customers"))), muted(ids(c)),
    card("יתרה", el("h1", {}, money(c.balanceAgorot)), mid(amount, button("טעינה", change("load", "היתרה נטענה."), "main"), button("הפחתה", change("reduce", "היתרה הופחתה.")))),
    card("חשבון", mid(
      button("איפוס סיסמה", () => { const p = el("input", { type: "password", autocomplete: "new-password", minLength: 4, required: true }); ask("סיסמה חדשה ללקוח", "", field("לפחות 4 תווים", p), "שמירה", async () => { await call("setPassword", { id, password: p.value }); toast("הסיסמה הוחלפה."); }); }),
      button(c.active ? "חסימת הלקוח" : "שחרור הלקוח", async () => { await call("blockCustomer", { id, on: c.active }); await reload(); }),
      button("מחיקת הלקוח", () => ask("למחוק את הלקוח?", "החשבון והיתרה יימחקו. אי אפשר לשחזר אותם.", [], "מחיקה", async () => { await call("deleteCustomer", { id }); open("customers"); }, "danger"), "danger"))),
    card("פעולות אחרונות", ledger(l)));
}

// ---- coupons ----
async function coupons(show, title, alive, fresh = "") {
  const list = await call("coupons");
  const sum = el("input", { inputMode: "decimal", placeholder: "20" }), count = el("input", { type: "number", min: 1, max: 200, value: 1 }), made = el("textarea", { readOnly: true, hidden: !fresh, value: fresh, rows: 4, dir: "ltr", "aria-label": "הקופונים שנוצרו" });
  show(title, card("יצירת קופונים", muted("קופון חד-פעמי, שהלקוח מממש באזור האישי."), row(field("סכום בש\"ח", sum), field("כמות", count),
    button("יצירה", async () => {
      const s = parseMoney(sum.value), n = Number(count.value);
      if (!s || !(n >= 1 && n <= 200)) return toast("הסכום או הכמות אינם תקינים.");
      const codes = await call("addCoupons", { sum: s, count: n });
      toast("הקופונים נוצרו.");
      if (alive()) await coupons(show, title, alive, codes.join("\n"));
    }, "main")), made),
    card("קופונים", list.length ? el("div", {}, list.map((v) => el("div", { className: "item" }, el("div", {}, el("b", { className: "sum" }, v.code), muted(v.balanceAgorot ? (v.active ? "פעיל" : "חסום") : "נוצל")),
      v.balanceAgorot > 0 && mid(money(v.balanceAgorot), button(v.active ? "חסימה" : "שחרור", async () => { await call("blockCoupon", { code: v.code, on: v.active }); open("coupons"); }))))) : muted("עדיין אין קופונים.")));
}

// ---- apps ----
const PRICING = ["ללא תשלום", "לפי דקה", "לפתיחה"];
async function apps(show, title) {
  const list = await call("apps");
  show(title, muted("תוכנה חדשה מוסיפים במחשב עצמו, כדי שאיש לא יוכל להפעיל דרך האתר תוכנה זרה."),
    card("", list.length ? el("div", {}, list.map((a) => el("div", { className: "item" }, el("div", {}, el("b", {}, a.name), muted([PRICING[a.pricing], a.rules && "עם חסימות", !a.enabled && "מוסתרת"].filter(Boolean).join(" · "))),
      mid(a.pricing > 0 && money(a.priceAgorot), button("עריכה", () => editApp(a)))))) : muted("עדיין אין תוכנות.")));
}

function editApp(a) {
  const r = a.rules ?? {}, name = el("input", { value: a.name, required: true, maxLength: 40 }), price = el("input", { value: (a.priceAgorot / 100).toFixed(2), inputMode: "decimal" });
  const pricing = el("select", {}, PRICING.map((p, i) => el("option", { value: i, selected: i === a.pricing }, p))), max = el("input", { type: "number", min: 0, max: 1440, value: r.maxMinutes ?? 0 });
  const titles = el("input", { value: r.windowTitles ?? "", placeholder: "אפשרויות, Options" }), [shown, enabled] = check("מוצגת ללקוחות", a.enabled);
  const rules = Object.entries({ fileDialogs: "חלונות קבצים", save: "קיצורי שמירה", print: "קיצור הדפסה", clipboard: "העתקה והדבקה", rightClick: "לחצן ימני", devTools: "כלי מפתחים", otherPrograms: "פתיחת תוכנות אחרות" }).map(([k, t]) => [k, ...check("לחסום " + t, r[k])]);
  ask("עריכת " + a.name, "", [field("שם", name), row(field("תשלום", pricing), field("מחיר בש\"ח", price)), field("זמן מרבי בדקות (0 = ללא)", max), shown, rules.map((x) => x[1]), field("סגירת חלונות שבכותרת שלהם מופיע", titles),
    button("מחיקת התוכנה מהתפריט", () => ask("למחוק את התוכנה מהתפריט?", "התוכנה עצמה תישאר מותקנת במחשב.", [], "מחיקה", async () => { await call("deleteApp", { id: a.id }); document.querySelectorAll("dialog").forEach((d) => d.close()); open("apps"); }, "danger"), "danger")], "שמירה", async () => {
    const cost = parseMoney(price.value) ?? 0;
    need(pricing.value === "0" || cost > 0, "המחיר אינו תקין.");
    await call("saveApp", { id: a.id, name: name.value, pricing: Number(pricing.value), price: cost, enabled: enabled.checked, rules: { ...Object.fromEntries(rules.map((x) => [x[0], x[2].checked])), windowTitles: titles.value.trim(), maxMinutes: Number(max.value) } });
    open("apps");
  });
}

async function report(show, title) {
  const [o, l] = await Promise.all([call("overview"), call("ledger")]);
  show(title, el("div", { className: "numbers" }, number("שימוש היום", money(o.usedToday)), number("שימוש החודש", money(o.usedMonth)), number("שימוש השנה", money(o.usedYear)), number("נטען החודש", money(o.loadedMonth))), card("200 הפעולות האחרונות", ledger(l)));
}

// ---- settings ----
async function settings(show, title) {
  const { options: o, login, signUp } = await call("settings");
  const text = (v) => el("input", { value: v, maxLength: 80 }), num = (v, min, max) => el("input", { type: "number", value: v, min, max });
  const name = text(o.title), sub = text(o.subtitle), color = el("input", { type: "color", value: o.accent }), idle = num(o.idleMinutes, 1, 60), warn = num(o.warnMinutes, 0, 30);
  const roomPrice = el("input", { value: (o.roomPriceAgorot / 100).toFixed(2), inputMode: "decimal" }), roomMax = num(o.roomMaxMinutes, 0, 1440);
  const mode = el("select", {}, ["מספר זהות או טלפון", "מספר זהות בלבד", "טלפון בלבד"].map((t, i) => el("option", { value: i, selected: i === login }, t)));
  const [clockRow, clock] = check("הצגת שעון", o.clock), [signRow, sign] = check("לקוחות יכולים לפתוח חשבון בעצמם", signUp);
  show(title, card("מראה", el("div", { className: "grid" }, field("כותרת", name), field("שורה שנייה", sub), field("צבע", color)), clockRow),
    card("כניסה וזמנים", el("div", { className: "grid" }, field("כניסה עם סיסמה ועם", mode), field("יציאה אוטומטית ללא שימוש (דקות)", idle), field("אזהרה לפני הסוף (דקות)", warn)), signRow),
    card("חדר מחשבים", o.room ? "" : muted("המחשב פועל כעת כתפריט תוכנות. את האופן מחליפים במחשב עצמו."), el("div", { className: "grid" }, field("מחיר לדקה בש\"ח (0 = חינם)", roomPrice), field("זמן מרבי בדקות (0 = ללא)", roomMax))),
    mid(button("שמירה", async () => {
      const price = parseMoney(roomPrice.value);
      if (price == null) return toast("המחיר אינו תקין.");
      await call("saveSettings", { options: { ...o, title: name.value, subtitle: sub.value, accent: color.value, clock: clock.checked, idleMinutes: Number(idle.value), warnMinutes: Number(warn.value), roomPriceAgorot: price, roomMaxMinutes: Number(roomMax.value) }, login: Number(mode.value), signUp: sign.checked });
      toast("ההגדרות נשמרו.");
    }, "main")));
}

// ---- the computer itself ----
async function computer(show, title) {
  await refreshComputers();
  const c = current(), o = c.online ? await call("overview").catch((e) => { if (e.code === "auth") throw e; return null; }) : null;
  const mine = state.backups.filter((b) => b.device === c.id);
  show(title, card(c.name, el("p", {}, el("span", { className: "dot" + (c.online ? " on" : "") }), c.online ? "מחובר" : "לא מחובר. נראה לאחרונה: " + when(c.seen)), muted("גרסה " + (c.version || "לא ידועה")),
    o && !o.control && muted("שליטה מהאתר כבויה בהגדרות שבמחשב."),
    o?.control && mid(o.canRelease && button("שחרור הנעילה", () => ask("לשחרר את משתמש הקיוסק?", "המשתמש ינותק, ובכניסה הבאה אליו ייפתח שולחן עבודה רגיל בלי קיוסק. כדי לנעול שוב לוחצים במחשב על \"יצירה ונעילה\".", [], "שחרור", async () => { await call("release"); toast("הנעילה שוחררה."); }, "danger"), "danger"),
      o.canRestart && button("הפעלה מחדש", () => ask("להפעיל את המחשב מחדש?", "כל התוכנות הפתוחות ייסגרו, ועבודה שלא נשמרה תאבד.", [], "הפעלה מחדש", async () => { await call("restart"); toast("המחשב מופעל מחדש."); }, "danger")))),
    card("גיבויים", muted("הגיבויים מוצפנים. משחזרים אותם בתוכנה, במחשב עצמו."), o?.manage && mid(button("גיבוי עכשיו", async () => { await call("backup"); toast("הגיבוי נשמר."); open("computer"); }, "main")),
      mine.length ? el("div", {}, mine.map((b) => el("div", { className: "item" }, el("div", {}, when(b.at)), el("span", { className: "sum muted" }, Math.ceil(b.size / 1024) + " KB")))) : muted("עדיין אין גיבויים.")),
    card("הסרה מהחשבון", muted("מסירה את המחשב מהאתר ומוחקת את הגיבויים שלו. התוכנה והנתונים במחשב עצמו נשארים."),
      mid(button("הסרת המחשב", () => ask("להסיר את " + c.name + "?", "גם כל הגיבויים של המחשב הזה יימחקו, בלי אפשרות לשחזר.", [], "הסרה", async () => { await api("remove", { device: c.id }); await start(); }, "danger"), "danger"))));
}

start().catch((e) => { if (e.code !== "auth") { showLogin(); toast(e.message); } });
