(function () {
  const PREFS_KEY = "keirohi-box-sync-v1";
  const OAUTH_SESSION_KEY = "keirohi-box-oauth-session";

  const FOLDER_NAME = "Keirohi";
  const SYNC_FILE_NAME = "keirohi-sync.json";
  const OAUTH_AUTHORIZE = "https://account.box.com/api/oauth2/authorize";
  const OAUTH_TOKEN = "https://api.box.com/oauth2/token";
  const API_BASE = "https://api.box.com/2.0";
  const UPLOAD_BASE = "https://upload.box.com/api/2.0";
  const WEB_REDIRECT_URI = "https://honi0907.github.io/keirohi/";

  /** @type {{ getShareJson: () => string, applyShareJson: (json: string) => void, createPreSyncBackup: () => void, askConflict: () => Promise<'remote'|'local'|'cancel'> } | null} */
  let hooks = null;

  function loadPrefs() {
    try {
      const raw = localStorage.getItem(PREFS_KEY);
      if (!raw) {
        return defaultPrefs();
      }
      return { ...defaultPrefs(), ...JSON.parse(raw) };
    } catch {
      return defaultPrefs();
    }
  }

  function defaultPrefs() {
    return {
      clientId: "",
      connected: false,
      refreshToken: "",
      accessToken: "",
      accessTokenExpiresAt: "",
      folderId: "",
      syncFileId: "",
      lastSyncedLocalContentHash: "",
      lastSyncedRemoteSha1: "",
      lastSyncedAt: "",
    };
  }

  function savePrefs(prefs) {
    localStorage.setItem(PREFS_KEY, JSON.stringify(prefs));
  }

  function randomString(byteLength) {
    const bytes = new Uint8Array(byteLength);
    crypto.getRandomValues(bytes);
    return base64UrlEncode(bytes);
  }

  function base64UrlEncode(bytes) {
    let binary = "";
    bytes.forEach((b) => {
      binary += String.fromCharCode(b);
    });
    return btoa(binary).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
  }

  async function sha256Base64Url(text) {
    const data = new TextEncoder().encode(text);
    const hash = await crypto.subtle.digest("SHA-256", data);
    return base64UrlEncode(new Uint8Array(hash));
  }

  async function sha256HexFromData(data) {
    const normalized = {
      entrySets: data.entrySets,
      patterns: data.patterns,
      fareMemory: data.fareMemory,
      selectedPatternId: data.selectedPatternId ?? null,
    };
    const json = JSON.stringify(normalized);
    const bytes = new TextEncoder().encode(json);
    const hash = await crypto.subtle.digest("SHA-256", bytes);
    return Array.from(new Uint8Array(hash))
      .map((b) => b.toString(16).padStart(2, "0"))
      .join("");
  }

  async function hashShareJson(shareJson) {
    const bundle = JSON.parse(shareJson);
    if (!bundle?.data) {
      throw new Error("data が空です。");
    }
    return sha256HexFromData(bundle.data);
  }

  function resolveSyncAction(localHash, prefs, remoteSha1) {
    const lastLocal = prefs.lastSyncedLocalContentHash || null;
    const lastRemote = prefs.lastSyncedRemoteSha1 || null;
    const localDirty = !lastLocal || lastLocal !== localHash;
    const remoteExists = !!remoteSha1;
    const remoteDirty =
      remoteExists && (!lastRemote || lastRemote.toLowerCase() !== remoteSha1.toLowerCase());

    if (!remoteExists) {
      return localDirty ? "upload" : "noop";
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
    return "noop";
  }

  async function ensureAccessToken(prefs) {
    if (
      prefs.accessToken &&
      prefs.accessTokenExpiresAt &&
      new Date(prefs.accessTokenExpiresAt) > new Date()
    ) {
      return prefs.accessToken;
    }
    if (!prefs.refreshToken) {
      throw new Error("Box の refresh token がありません。再ログインしてください。");
    }
    const body = new URLSearchParams({
      grant_type: "refresh_token",
      client_id: prefs.clientId.trim(),
      refresh_token: prefs.refreshToken,
    });
    const res = await fetch(OAUTH_TOKEN, {
      method: "POST",
      headers: { "Content-Type": "application/x-www-form-urlencoded" },
      body,
    });
    const json = await res.json();
    if (!res.ok) {
      throw new Error(json.error_description || json.error || "トークン更新に失敗しました");
    }
    prefs.accessToken = json.access_token;
    prefs.refreshToken = json.refresh_token;
    const expiresIn = Number(json.expires_in) || 3600;
    prefs.accessTokenExpiresAt = new Date(Date.now() + (expiresIn - 60) * 1000).toISOString();
    savePrefs(prefs);
    return prefs.accessToken;
  }

  async function apiGet(prefs, path) {
    const token = await ensureAccessToken(prefs);
    const res = await fetch(`${API_BASE}${path}`, {
      headers: { Authorization: `Bearer ${token}` },
    });
    const text = await res.text();
    if (!res.ok) {
      throw new Error(text || `Box API エラー (${res.status})`);
    }
    return JSON.parse(text);
  }

  async function resolveFolderId(prefs) {
    if (prefs.folderId) {
      return prefs.folderId;
    }
    const listing = await apiGet(
      prefs,
      "/folders/0/items?limit=1000&fields=id,name,type"
    );
    const existing = (listing.entries || []).find(
      (e) => e.type === "folder" && e.name === FOLDER_NAME
    );
    if (existing) {
      prefs.folderId = existing.id;
      savePrefs(prefs);
      return existing.id;
    }
    const token = await ensureAccessToken(prefs);
    const res = await fetch(`${API_BASE}/folders`, {
      method: "POST",
      headers: {
        Authorization: `Bearer ${token}`,
        "Content-Type": "application/json",
      },
      body: JSON.stringify({ name: FOLDER_NAME, parent: { id: "0" } }),
    });
    const json = await res.json();
    if (!res.ok) {
      throw new Error(JSON.stringify(json));
    }
    prefs.folderId = json.id;
    savePrefs(prefs);
    return json.id;
  }

  async function getRemoteFile(prefs, folderId) {
    if (prefs.syncFileId) {
      try {
        const info = await apiGet(
          prefs,
          `/files/${prefs.syncFileId}?fields=sha1,etag,name`
        );
        return { id: info.id, sha1: info.sha1, etag: info.etag };
      } catch {
        /* fall through */
      }
    }
    const listing = await apiGet(
      prefs,
      `/folders/${folderId}/items?limit=1000&fields=id,name,type`
    );
    const match = (listing.entries || []).find(
      (e) => e.type === "file" && e.name === SYNC_FILE_NAME
    );
    if (!match) {
      return null;
    }
    const info = await apiGet(
      prefs,
      `/files/${match.id}?fields=sha1,etag,name`
    );
    return { id: info.id, sha1: info.sha1, etag: info.etag };
  }

  async function downloadFile(prefs, fileId) {
    const token = await ensureAccessToken(prefs);
    const res = await fetch(`${API_BASE}/files/${fileId}/content`, {
      headers: { Authorization: `Bearer ${token}` },
    });
    const text = await res.text();
    if (!res.ok) {
      throw new Error(text || "ダウンロードに失敗しました");
    }
    return text;
  }

  async function uploadFile(prefs, folderId, json, remote) {
    const token = await ensureAccessToken(prefs);
    const form = new FormData();
    const blob = new Blob([json], { type: "application/json" });
    if (!remote) {
      form.append(
        "attributes",
        JSON.stringify({ name: SYNC_FILE_NAME, parent: { id: folderId } })
      );
      form.append("file", blob, SYNC_FILE_NAME);
      const res = await fetch(`${UPLOAD_BASE}/files/content`, {
        method: "POST",
        headers: { Authorization: `Bearer ${token}` },
        body: form,
      });
      return parseUploadResponse(res);
    }
    form.append("attributes", JSON.stringify({ name: SYNC_FILE_NAME }));
    form.append("file", blob, SYNC_FILE_NAME);
    const headers = { Authorization: `Bearer ${token}` };
    if (remote.etag) {
      headers["If-Match"] = remote.etag;
    }
    const res = await fetch(`${UPLOAD_BASE}/files/${remote.id}/content`, {
      method: "POST",
      headers,
      body: form,
    });
    return parseUploadResponse(res);
  }

  async function parseUploadResponse(res) {
    const json = await res.json();
    if (!res.ok) {
      throw new Error(JSON.stringify(json));
    }
    const file = json.entries[0];
    return { id: file.id, sha1: file.sha1, etag: file.etag };
  }

  function buildAuthorizeUrl(clientId, challenge, state) {
    const params = new URLSearchParams({
      response_type: "code",
      client_id: clientId,
      redirect_uri: WEB_REDIRECT_URI,
      state,
      code_challenge: challenge,
      code_challenge_method: "S256",
    });
    return `${OAUTH_AUTHORIZE}?${params.toString()}`;
  }

  async function exchangeCode(clientId, code, verifier) {
    const body = new URLSearchParams({
      grant_type: "authorization_code",
      client_id: clientId,
      code,
      code_verifier: verifier,
      redirect_uri: WEB_REDIRECT_URI,
    });
    const res = await fetch(OAUTH_TOKEN, {
      method: "POST",
      headers: { "Content-Type": "application/x-www-form-urlencoded" },
      body,
    });
    const json = await res.json();
    if (!res.ok) {
      throw new Error(json.error_description || json.error || "トークン取得に失敗しました");
    }
    return json;
  }

  function formatSyncTime(iso) {
    if (!iso) {
      return "未同期";
    }
    const d = new Date(iso);
    return d.toLocaleString("ja-JP", {
      year: "numeric",
      month: "2-digit",
      day: "2-digit",
      hour: "2-digit",
      minute: "2-digit",
    });
  }

  window.KeirohiBoxSync = {
    configure(h) {
      hooks = h;
    },

    loadPrefs,
    savePrefs,
    formatSyncTime,

    saveClientId(clientId) {
      const prefs = loadPrefs();
      prefs.clientId = (clientId || "").trim();
      savePrefs(prefs);
    },

    async tryCompleteOAuthReturn() {
      const params = new URLSearchParams(location.search);
      const code = params.get("code");
      const state = params.get("state");
      if (!code) {
        return null;
      }
      const raw = sessionStorage.getItem(OAUTH_SESSION_KEY);
      sessionStorage.removeItem(OAUTH_SESSION_KEY);
      if (!raw) {
        throw new Error("OAuth セッションが見つかりません。もう一度ログインしてください。");
      }
      const session = JSON.parse(raw);
      if (state !== session.state) {
        throw new Error("OAuth state が一致しません。");
      }
      const prefs = loadPrefs();
      if (!prefs.clientId) {
        throw new Error("Client ID が未設定です。");
      }
      const tokenJson = await exchangeCode(prefs.clientId, code, session.verifier);
      prefs.connected = true;
      prefs.refreshToken = tokenJson.refresh_token;
      prefs.accessToken = tokenJson.access_token;
      const expiresIn = Number(tokenJson.expires_in) || 3600;
      prefs.accessTokenExpiresAt = new Date(Date.now() + (expiresIn - 60) * 1000).toISOString();
      savePrefs(prefs);
      history.replaceState({}, "", location.pathname + location.hash);
      return "Box にログインしました。";
    },

    async signIn(clientId) {
      const id = (clientId || "").trim();
      if (!id) {
        throw new Error("Box Client ID を入力してください。");
      }
      const prefs = loadPrefs();
      prefs.clientId = id;
      savePrefs(prefs);
      const verifier = randomString(48);
      const challenge = await sha256Base64Url(verifier);
      const state = randomString(18);
      sessionStorage.setItem(
        OAUTH_SESSION_KEY,
        JSON.stringify({ verifier, state })
      );
      location.href = buildAuthorizeUrl(id, challenge, state);
    },

    signOut() {
      const prefs = loadPrefs();
      prefs.connected = false;
      prefs.refreshToken = "";
      prefs.accessToken = "";
      prefs.accessTokenExpiresAt = "";
      prefs.folderId = "";
      prefs.syncFileId = "";
      savePrefs(prefs);
    },

    async syncNow(conflictChoice) {
      if (!hooks) {
        throw new Error("Box 同期が初期化されていません。");
      }
      const prefs = loadPrefs();
      if (!prefs.clientId) {
        throw new Error("Box Client ID を設定してください。");
      }
      if (!prefs.connected || !prefs.refreshToken) {
        throw new Error("先に Box でログインしてください。");
      }

      hooks.createPreSyncBackup();

      const folderId = await resolveFolderId(prefs);
      const remote = await getRemoteFile(prefs, folderId);
      const localJson = hooks.getShareJson();
      const localHash = await hashShareJson(localJson);
      let action = resolveSyncAction(localHash, prefs, remote?.sha1 || null);

      if (action === "conflict" && !conflictChoice) {
        return { ok: false, needsConflict: true, message: "PC と Box の両方でデータが変更されています。" };
      }

      if (action === "conflict") {
        action = conflictChoice === "local" ? "upload" : "download";
      }

      if (action === "noop") {
        prefs.lastSyncedAt = new Date().toISOString();
        savePrefs(prefs);
        return { ok: true, message: "Box と既に同期済みです。" };
      }

      if (action === "download") {
        if (!remote) {
          throw new Error("Box に同期ファイルがありません。");
        }
        const downloaded = await downloadFile(prefs, remote.id);
        hooks.applyShareJson(downloaded);
        const hash = await hashShareJson(downloaded);
        prefs.lastSyncedLocalContentHash = hash;
        prefs.lastSyncedRemoteSha1 = remote.sha1;
        prefs.syncFileId = remote.id;
        prefs.lastSyncedAt = new Date().toISOString();
        savePrefs(prefs);
        return { ok: true, message: "Box からデータを取り込みました。", reloaded: true };
      }

      const uploaded = await uploadFile(prefs, folderId, localJson, remote);
      prefs.lastSyncedLocalContentHash = localHash;
      prefs.lastSyncedRemoteSha1 = uploaded.sha1;
      prefs.syncFileId = uploaded.id;
      prefs.lastSyncedAt = new Date().toISOString();
      savePrefs(prefs);
      return { ok: true, message: "Box にデータをアップロードしました。" };
    },
  };
})();
