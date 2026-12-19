const ITERATIONS = 100000;

export default {
  async fetch(request, env) {
    if (request.method === "OPTIONS") {
      return cors(new Response(null, { status: 204 }));
    }

    const url = new URL(request.url);
    try {
      const response = await route(request, env, url);
      return cors(response);
    } catch (err) {
      return cors(json({ ok: false, error: err.message || "error" }, 500));
    }
  },
};

async function route(request, env, url) {
  const path = url.pathname.replace(/\/$/, "") || "/";

  if (request.method === "POST" && path === "/setup") {
    return setup(request, env);
  }
  if (request.method === "POST" && path === "/signup") {
    return signup(request, env);
  }
  if (request.method === "POST" && path === "/login") {
    return login(request, env);
  }
  if (request.method === "POST" && path === "/logout") {
    return logout(request, env);
  }

  const user = await requireUser(request, env);
  if (user instanceof Response) {
    return user;
  }

  if (request.method === "GET" && path === "/me") {
    return json({ ok: true, email: user.email, role: user.role });
  }
  if (request.method === "GET" && path === "/sync") {
    return syncMeta(env, user);
  }
  if (request.method === "GET" && path === "/sync/file") {
    return syncFile(env, user);
  }
  if (request.method === "PUT" && path === "/sync") {
    return putSync(request, env, user);
  }
  if (path.startsWith("/admin/")) {
    return admin(request, env, user, path);
  }

  return json({ ok: false, error: "not found" }, 404);
}

async function setup(request, env) {
  const token = request.headers.get("X-Setup-Token") || "";
  if (!env.SETUP_TOKEN || token !== env.SETUP_TOKEN) {
    return json({ ok: false, error: "セットアップトークンが違います。" }, 401);
  }
  const count = await env.DB.prepare("SELECT COUNT(*) AS n FROM users").first();
  if (Number(count?.n || 0) > 0) {
    return json({ ok: false, error: "管理者は既に作成済みです。" }, 409);
  }
  const body = await request.json();
  const email = normalizeEmail(body.email);
  const password = String(body.password || "");
  if (!email || password.length < 8) {
    return json({ ok: false, error: "メールと8文字以上のパスワードが必要です。" }, 400);
  }
  await insertUser(env, email, password, "admin");
  return json({ ok: true });
}

async function signup(request, env) {
  const body = await request.json();
  const email = normalizeEmail(body.email);
  const password = String(body.password || "");
  if (!email || password.length < 8) {
    return json({ ok: false, error: "メールと8文字以上のパスワードが必要です。" }, 400);
  }
  const existing = await env.DB.prepare("SELECT id FROM users WHERE email = ?").bind(email).first();
  if (existing) {
    return json({ ok: false, error: "そのメールは既にあります。" }, 409);
  }
  const id = await insertUser(env, email, password, "user");
  const token = crypto.randomUUID() + crypto.randomUUID().replaceAll("-", "");
  await env.DB.prepare(
    "INSERT INTO sessions (token, user_id, created_at) VALUES (?, ?, ?)"
  ).bind(token, id, new Date().toISOString()).run();
  return json({ ok: true, token, email, role: "user" });
}

async function login(request, env) {
  const body = await request.json();
  const email = normalizeEmail(body.email);
  const password = String(body.password || "");
  const row = await env.DB.prepare(
    "SELECT id, email, password_hash, role, disabled FROM users WHERE email = ?"
  ).bind(email).first();
  if (!row || row.disabled) {
    return json({ ok: false, error: "メールまたはパスワードが違います。" }, 401);
  }
  if (!(await verifyPassword(password, row.password_hash))) {
    return json({ ok: false, error: "メールまたはパスワードが違います。" }, 401);
  }
  const token = crypto.randomUUID() + crypto.randomUUID().replaceAll("-", "");
  await env.DB.prepare(
    "INSERT INTO sessions (token, user_id, created_at) VALUES (?, ?, ?)"
  ).bind(token, row.id, new Date().toISOString()).run();
  return json({ ok: true, token, email: row.email, role: row.role });
}

async function logout(request, env) {
  const token = bearer(request);
  if (token) {
    await env.DB.prepare("DELETE FROM sessions WHERE token = ?").bind(token).run();
  }
  return json({ ok: true });
}

async function requireUser(request, env) {
  const token = bearer(request);
  if (!token) {
    return json({ ok: false, error: "ログインしてください。" }, 401);
  }
  const row = await env.DB.prepare(
    `SELECT u.id, u.email, u.role, u.disabled
     FROM sessions s JOIN users u ON u.id = s.user_id
     WHERE s.token = ?`
  ).bind(token).first();
  if (!row || row.disabled) {
    return json({ ok: false, error: "ログインしてください。" }, 401);
  }
  return row;
}

function objectKey(userId) {
  return `${userId}/keirohi-sync.json`;
}

async function syncMeta(env, user) {
  const obj = await env.BUCKET.head(objectKey(user.id));
  if (!obj) {
    return json({ ok: true, exists: false, updatedAt: null, sha256: null });
  }
  return json({
    ok: true,
    exists: true,
    updatedAt: obj.customMetadata?.updatedAt || obj.uploaded.toISOString(),
    sha256: obj.customMetadata?.sha256 || null,
  });
}

async function syncFile(env, user) {
  const obj = await env.BUCKET.get(objectKey(user.id));
  if (!obj) {
    return json({ ok: false, error: "同期ファイルがありません。" }, 404);
  }
  return new Response(obj.body, {
    headers: { "Content-Type": "application/json; charset=utf-8" },
  });
}

async function putSync(request, env, user) {
  const text = await request.text();
  if (!text.trim()) {
    return json({ ok: false, error: "空のデータは保存できません。" }, 400);
  }
  const sha256 = await sha256Hex(text);
  const updatedAt = new Date().toISOString();
  await env.BUCKET.put(objectKey(user.id), text, {
    httpMetadata: { contentType: "application/json; charset=utf-8" },
    customMetadata: { updatedAt, sha256 },
  });
  return json({ ok: true, updatedAt, sha256 });
}

async function admin(request, env, user, path) {
  if (user.role !== "admin") {
    return json({ ok: false, error: "管理者だけが実行できます。" }, 403);
  }
  if (request.method === "GET" && path === "/admin/users") {
    const rows = await env.DB.prepare(
      "SELECT id, email, role, disabled, created_at FROM users ORDER BY created_at"
    ).all();
    return json({ ok: true, users: rows.results || [] });
  }
  if (request.method === "POST" && path === "/admin/users") {
    const body = await request.json();
    const email = normalizeEmail(body.email);
    const password = String(body.password || "");
    const role = body.role === "admin" ? "admin" : "user";
    if (!email || password.length < 8) {
      return json({ ok: false, error: "メールと8文字以上のパスワードが必要です。" }, 400);
    }
    const existing = await env.DB.prepare("SELECT id FROM users WHERE email = ?").bind(email).first();
    if (existing) {
      return json({ ok: false, error: "そのメールは既にあります。" }, 409);
    }
    await insertUser(env, email, password, role);
    return json({ ok: true });
  }

  const disable = path.match(/^\/admin\/users\/([^/]+)\/disable$/);
  if (request.method === "POST" && disable) {
    if (disable[1] === user.id) {
      return json({ ok: false, error: "自分のアカウントは停止できません。" }, 400);
    }
    await env.DB.prepare("UPDATE users SET disabled = 1 WHERE id = ?").bind(disable[1]).run();
    await env.DB.prepare("DELETE FROM sessions WHERE user_id = ?").bind(disable[1]).run();
    return json({ ok: true });
  }

  const passwordPath = path.match(/^\/admin\/users\/([^/]+)\/password$/);
  if (request.method === "POST" && passwordPath) {
    const body = await request.json();
    const password = String(body.password || "");
    if (password.length < 8) {
      return json({ ok: false, error: "パスワードは8文字以上です。" }, 400);
    }
    const target = await env.DB.prepare("SELECT id FROM users WHERE id = ?").bind(passwordPath[1]).first();
    if (!target) {
      return json({ ok: false, error: "ユーザーが見つかりません。" }, 404);
    }
    const hash = await hashPassword(password);
    await env.DB.prepare(
      "UPDATE users SET password_hash = ? WHERE id = ?"
    ).bind(hash, passwordPath[1]).run();
    await env.DB.prepare("DELETE FROM sessions WHERE user_id = ?").bind(passwordPath[1]).run();
    return json({ ok: true });
  }

  return json({ ok: false, error: "not found" }, 404);
}

async function insertUser(env, email, password, role) {
  const id = crypto.randomUUID();
  const hash = await hashPassword(password);
  await env.DB.prepare(
    "INSERT INTO users (id, email, password_hash, role, disabled, created_at) VALUES (?, ?, ?, ?, 0, ?)"
  ).bind(id, email, hash, role, new Date().toISOString()).run();
  return id;
}

function normalizeEmail(value) {
  return String(value || "").trim().toLowerCase();
}

function bearer(request) {
  const header = request.headers.get("Authorization") || "";
  const match = header.match(/^Bearer\s+(.+)$/i);
  return match ? match[1].trim() : "";
}

async function hashPassword(password) {
  const salt = crypto.getRandomValues(new Uint8Array(16));
  const bits = await pbkdf2(password, salt);
  return `${ITERATIONS}:${hex(salt)}:${hex(new Uint8Array(bits))}`;
}

async function verifyPassword(password, stored) {
  const [iterText, saltHex, hashHex] = String(stored || "").split(":");
  const iterations = Number(iterText);
  if (!iterations || !saltHex || !hashHex) {
    return false;
  }
  const salt = fromHex(saltHex);
  const bits = await pbkdf2(password, salt, iterations);
  return hex(new Uint8Array(bits)) === hashHex;
}

function pbkdf2(password, salt, iterations = ITERATIONS) {
  return crypto.subtle
    .importKey("raw", new TextEncoder().encode(password), "PBKDF2", false, ["deriveBits"])
    .then((key) =>
      crypto.subtle.deriveBits(
        { name: "PBKDF2", salt, iterations, hash: "SHA-256" },
        key,
        256
      )
    );
}

async function sha256Hex(text) {
  const bits = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(text));
  return hex(new Uint8Array(bits));
}

function hex(bytes) {
  return [...bytes].map((b) => b.toString(16).padStart(2, "0")).join("");
}

function fromHex(text) {
  const out = new Uint8Array(text.length / 2);
  for (let i = 0; i < out.length; i++) {
    out[i] = Number.parseInt(text.slice(i * 2, i * 2 + 2), 16);
  }
  return out;
}

function json(body, status = 200) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { "Content-Type": "application/json; charset=utf-8" },
  });
}

function cors(response) {
  const headers = new Headers(response.headers);
  headers.set("Access-Control-Allow-Origin", "*");
  headers.set("Access-Control-Allow-Headers", "Authorization, Content-Type, X-Setup-Token");
  headers.set("Access-Control-Allow-Methods", "GET, POST, PUT, OPTIONS");
  return new Response(response.body, { status: response.status, headers });
}
