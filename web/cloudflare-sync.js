/**
 * Cloudflare 同期（モバイル Web）。
 */
(function () {
  const PREFS_KEY = "keirohi-cloudflare-sync-v1";
  const PROVIDER_KEY = "keirohi-sync-provider";

  function loadPrefs() {
    try {
      return JSON.parse(localStorage.getItem(PREFS_KEY) || "{}");
    } catch {
      return {};
    }
  }

  function savePrefs(prefs) {
    localStorage.setItem(PREFS_KEY, JSON.stringify(prefs));
  }

  function apiBase() {
    const typed = loadPrefs().apiBaseUrl || "";
    const configured = window.KEIROHI_CLOUDFLARE?.apiBaseUrl?.trim() || "";
    return (typed || configured).replace(/\/$/, "");
  }

  function authHeaders(json) {
    const headers = { Authorization: `Bearer ${loadPrefs().token || ""}` };
    if (json) {
      headers["Content-Type"] = "application/json";
    }
    return headers;
  }

  async function readError(response) {
    try {
      const body = await response.json();
      return body.error || `通信に失敗しました（${response.status}）`;
    } catch {
      return `通信に失敗しました（${response.status}）`;
    }
  }

  async function sha256(text) {
    const bits = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(text));
    return [...new Uint8Array(bits)].map((b) => b.toString(16).padStart(2, "0")).join("");
  }

  function resolve(localHash, lastLocal, remoteHash, lastRemote) {
    const localDirty = !lastLocal || lastLocal !== localHash;
    const remoteExists = Boolean(remoteHash);
    const remoteDirty = remoteExists && (!lastRemote || lastRemote.toLowerCase() !== remoteHash.toLowerCase());
    if (!remoteExists) {
      return localDirty ? "upload" : "same";
    }
    if (localDirty && remoteDirty) {
      return "conflict";
    }
    if (remoteDirty) {
      return "download";
    }
    if (localDirty) {
      return "upload";
    }
    return "same";
  }

  window.KeirohiCloudflareSync = {
    loadPrefs,
    savePrefs,
    provider() {
      return localStorage.getItem(PROVIDER_KEY) === "google" ? "google" : "cloudflare";
    },
    setProvider(provider) {
      localStorage.setItem(PROVIDER_KEY, provider === "google" ? "google" : "cloudflare");
    },
    async setup(email, password, setupToken) {
      const base = apiBase();
      if (!base) {
        throw new Error("API の URL を入力してください。");
      }
      const response = await fetch(`${base}/setup`, {
        method: "POST",
        headers: { "Content-Type": "application/json", "X-Setup-Token": setupToken },
        body: JSON.stringify({ email, password }),
      });
      if (!response.ok) {
        throw new Error(await readError(response));
      }
    },
    async login(email, password) {
      const base = apiBase();
      if (!base) {
        throw new Error("API の URL を入力してください。");
      }
      const response = await fetch(`${base}/login`, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ email, password }),
      });
      if (!response.ok) {
        throw new Error(await readError(response));
      }
      const body = await response.json();
      const prefs = loadPrefs();
      prefs.token = body.token;
      prefs.email = body.email;
      prefs.role = body.role;
      savePrefs(prefs);
    },
    async logout() {
      const prefs = loadPrefs();
      const base = apiBase();
      if (prefs.token && base) {
        await fetch(`${base}/logout`, { method: "POST", headers: authHeaders(false) }).catch(() => {});
      }
      delete prefs.token;
      delete prefs.email;
      delete prefs.role;
      savePrefs(prefs);
    },
    statusLine() {
      const prefs = loadPrefs();
      const when = prefs.lastSyncedAt
        ? new Date(prefs.lastSyncedAt).toLocaleString("ja-JP", { hour12: false })
        : "未同期";
      if (!prefs.token) {
        return `未ログイン · 前回同期: ${when}`;
      }
      return `ログイン: ${prefs.email}（${prefs.role}） · 前回同期: ${when}`;
    },
    async sync(hooks, direction) {
      const base = apiBase();
      const prefs = loadPrefs();
      if (!base) {
        throw new Error("API の URL を入力してください。");
      }
      if (!prefs.token) {
        throw new Error("先にログインしてください。");
      }
      const metaResponse = await fetch(`${base}/sync`, { headers: authHeaders(false) });
      if (!metaResponse.ok) {
        throw new Error(await readError(metaResponse));
      }
      const meta = await metaResponse.json();
      const localJson = hooks.getShareJson();
      const localHash = await sha256(localJson);
      const resolution = resolve(localHash, prefs.lastLocalHash, meta.sha256, prefs.lastRemoteHash);
      const hint =
        resolution === "upload"
          ? "目安: この端末だけ内容が変わっています。"
          : resolution === "download"
            ? "目安: クラウドだけ内容が変わっています。"
            : resolution === "conflict"
              ? "目安: この端末とクラウドの両方が変わっています。"
              : "目安: 前回同期した内容と同じです。";
      if (!direction) {
        return {
          needsChoice: true,
          remoteExists: Boolean(meta.exists),
          modifiedTime: meta.updatedAt,
          hint,
        };
      }
      if (hooks.createPreSyncBackup) {
        hooks.createPreSyncBackup();
      }
      if (direction === "remote") {
        if (!meta.exists) {
          throw new Error("クラウドに同期ファイルがありません。");
        }
        const fileResponse = await fetch(`${base}/sync/file`, { headers: authHeaders(false) });
        if (!fileResponse.ok) {
          throw new Error(await readError(fileResponse));
        }
        const text = await fileResponse.text();
        hooks.applyShareJson(text);
        prefs.lastLocalHash = await sha256(text);
        prefs.lastRemoteHash = meta.sha256;
        prefs.lastSyncedAt = new Date().toISOString();
        savePrefs(prefs);
        return { ok: true, reloaded: true, message: "クラウドからデータを取り込みました。" };
      }
      const put = await fetch(`${base}/sync`, {
        method: "PUT",
        headers: authHeaders(true),
        body: localJson,
      });
      if (!put.ok) {
        throw new Error(await readError(put));
      }
      const uploaded = await put.json();
      prefs.lastLocalHash = localHash;
      prefs.lastRemoteHash = uploaded.sha256;
      prefs.lastSyncedAt = new Date().toISOString();
      savePrefs(prefs);
      return { ok: true, reloaded: false, message: "クラウドにデータを送りました。" };
    },
  };
})();
