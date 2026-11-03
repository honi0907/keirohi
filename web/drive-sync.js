/**
 * Google Drive 同期（モバイル Web）。google-config.js の clientId が必要です。
 */
(function () {
  const DRIVE_SCOPE = "https://www.googleapis.com/auth/drive.file";
  const TOKEN_KEY = "keirohi-google-access-token";
  const TOKEN_EXP_KEY = "keirohi-google-access-token-exp";
  const SYNC_FILES = [
    "entry-sets.json",
    "patterns.json",
    "fare-memory.json",
    "settings.json",
  ];

  function getClientId() {
    return window.KEIROHI_GOOGLE?.clientId?.trim() || "";
  }

  function loadToken() {
    const token = sessionStorage.getItem(TOKEN_KEY);
    const exp = Number(sessionStorage.getItem(TOKEN_EXP_KEY) || "0");
    if (!token || Date.now() > exp - 60000) {
      return null;
    }
    return token;
  }

  function saveToken(accessToken, expiresInSec) {
    sessionStorage.setItem(TOKEN_KEY, accessToken);
    sessionStorage.setItem(
      TOKEN_EXP_KEY,
      String(Date.now() + Number(expiresInSec || 3600) * 1000)
    );
  }

  function clearToken() {
    sessionStorage.removeItem(TOKEN_KEY);
    sessionStorage.removeItem(TOKEN_EXP_KEY);
  }

  function waitForGoogleIdentity() {
    return new Promise((resolve, reject) => {
      if (window.google?.accounts?.oauth2) {
        resolve();
        return;
      }
      let tries = 0;
      const t = setInterval(() => {
        tries++;
        if (window.google?.accounts?.oauth2) {
          clearInterval(t);
          resolve();
        } else if (tries > 50) {
          clearInterval(t);
          reject(new Error("Google Identity Services を読み込めませんでした。"));
        }
      }, 100);
    });
  }

  async function requestAccessToken() {
    const clientId = getClientId();
    if (!clientId) {
      throw new Error("google-config.js に Web 用 clientId を設定してください。");
    }
    await waitForGoogleIdentity();
    return new Promise((resolve, reject) => {
      const client = google.accounts.oauth2.initTokenClient({
        client_id: clientId,
        scope: DRIVE_SCOPE,
        callback: (resp) => {
          if (resp.error) {
            reject(new Error(resp.error));
            return;
          }
          saveToken(resp.access_token, resp.expires_in);
          resolve(resp.access_token);
        },
      });
      client.requestAccessToken({ prompt: loadToken() ? "" : "consent" });
    });
  }

  async function getAccessToken() {
    const existing = loadToken();
    if (existing) {
      return existing;
    }
    return requestAccessToken();
  }

  async function driveFetch(path, options = {}) {
    const token = await getAccessToken();
    const res = await fetch(`https://www.googleapis.com/drive/v3${path}`, {
      ...options,
      headers: {
        Authorization: `Bearer ${token}`,
        ...(options.headers || {}),
      },
    });
    if (!res.ok) {
      const text = await res.text();
      throw new Error(`Drive API ${res.status}: ${text.slice(0, 200)}`);
    }
    return res;
  }

  async function findFolderByName(name) {
    const q = encodeURIComponent(
      `mimeType='application/vnd.google-apps.folder' and name='${name.replace(/'/g, "\\'")}' and trashed=false`
    );
    const res = await driveFetch(`/files?q=${q}&fields=files(id,name)&spaces=drive`);
    const data = await res.json();
    return data.files?.[0] || null;
  }

  async function createFolder(name) {
    const res = await driveFetch("/files", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        name,
        mimeType: "application/vnd.google-apps.folder",
      }),
    });
    return res.json();
  }

  async function findFileInFolder(folderId, fileName) {
    const q = encodeURIComponent(
      `name='${fileName.replace(/'/g, "\\'")}' and '${folderId}' in parents and trashed=false`
    );
    const res = await driveFetch(
      `/files?q=${q}&fields=files(id,name,modifiedTime,md5Checksum)&spaces=drive`
    );
    const data = await res.json();
    return data.files?.[0] || null;
  }

  async function downloadFile(fileId) {
    const res = await driveFetch(`/files/${fileId}?alt=media`);
    return res.text();
  }

  async function uploadFile(folderId, fileName, content, existingId) {
    const token = await getAccessToken();
    const metadata = { name: fileName, mimeType: "application/json" };
    if (!existingId) {
      metadata.parents = [folderId];
    }
    const form = new FormData();
    form.append(
      "metadata",
      new Blob([JSON.stringify(metadata)], { type: "application/json" })
    );
    form.append("file", new Blob([content], { type: "application/json" }));

    const url = existingId
      ? `https://www.googleapis.com/upload/drive/v3/files/${existingId}?uploadType=multipart`
      : "https://www.googleapis.com/upload/drive/v3/files?uploadType=multipart";
    const method = existingId ? "PATCH" : "POST";
    const res = await fetch(url, {
      method,
      headers: { Authorization: `Bearer ${token}` },
      body: form,
    });
    if (!res.ok) {
      throw new Error(`アップロード失敗 (${res.status})`);
    }
    return res.json();
  }

  const DRIVE_PREFS_KEY = "keirohi-drive-sync-v1";
  const SYNC_FILE_NAME = "keirohi-sync.json";

  function loadDrivePrefs() {
    try {
      const raw = localStorage.getItem(DRIVE_PREFS_KEY);
      if (!raw) {
        return { folderName: "通勤経路費", lastSyncedLocalContentHash: "", lastSyncedRemoteMd5: "", lastSyncedAt: "" };
      }
      return { folderName: "通勤経路費", lastSyncedLocalContentHash: "", lastSyncedRemoteMd5: "", lastSyncedAt: "", ...JSON.parse(raw) };
    } catch {
      return { folderName: "通勤経路費", lastSyncedLocalContentHash: "", lastSyncedRemoteMd5: "", lastSyncedAt: "" };
    }
  }

  function saveDrivePrefs(prefs) {
    localStorage.setItem(DRIVE_PREFS_KEY, JSON.stringify(prefs));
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

  function describeSyncHint(action) {
    if (action === "upload") {
      return "目安: 前回同期以降、この端末だけ内容が変わっています。";
    }
    if (action === "download") {
      return "目安: 前回同期以降、Drive だけ内容が変わっています。";
    }
    if (action === "conflict") {
      return "目安: この端末と Drive の両方が前回同期から変わっています。";
    }
    return "目安: 前回同期した内容と同じです。";
  }

  function resolveSyncAction(localHash, prefs, remoteMd5) {
    const lastLocal = prefs.lastSyncedLocalContentHash || null;
    const lastRemote = prefs.lastSyncedRemoteMd5 || null;
    const localDirty = !lastLocal || lastLocal !== localHash;
    const remoteExists = !!remoteMd5;
    const remoteDirty =
      remoteExists && (!lastRemote || lastRemote.toLowerCase() !== remoteMd5.toLowerCase());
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

  async function fetchAccountEmail(token) {
    try {
      const res = await fetch("https://www.googleapis.com/drive/v3/about?fields=user", {
        headers: { Authorization: `Bearer ${token}` },
      });
      if (!res.ok) {
        return null;
      }
      const data = await res.json();
      return data.user?.emailAddress || null;
    } catch {
      return null;
    }
  }

  async function persistAccountEmailFromToken(token) {
    const email = await fetchAccountEmail(token);
    if (!email) {
      return;
    }
    const prefs = loadDrivePrefs();
    prefs.accountEmail = email;
    saveDrivePrefs(prefs);
  }

  function isLoggedIn() {
    return Boolean(loadToken());
  }

  function formatLoginStatus(prefs) {
    if (!isLoggedIn()) {
      return "未ログイン";
    }
    if (prefs.accountEmail) {
      return `ログイン: ${prefs.accountEmail}`;
    }
    return "ログイン済み";
  }

  function formatDriveSyncTime(iso) {
    if (!iso) {
      return "未同期";
    }
    return new Date(iso).toLocaleString("ja-JP", {
      year: "numeric",
      month: "2-digit",
      day: "2-digit",
      hour: "2-digit",
      minute: "2-digit",
    });
  }

  window.KeirohiDriveSync = {
    isConfigured: () => Boolean(getClientId()),
    loadPrefs: loadDrivePrefs,
    savePrefs: saveDrivePrefs,
    formatSyncTime: formatDriveSyncTime,
    describeSyncHint,
    isLoggedIn,
    formatLoginStatus,
    signIn: async () => {
      const token = await requestAccessToken();
      await persistAccountEmailFromToken(token);
      return true;
    },
    signOut: () => {
      clearToken();
      const prefs = loadDrivePrefs();
      delete prefs.accountEmail;
      saveDrivePrefs(prefs);
      return Promise.resolve();
    },
    /**
     * @param {object} hooks
     * @param {(folderId:string)=>Promise<Record<string,string>>} hooks.buildUploadPayload fileName -> JSON text
     * @param {(files:Record<string,string>)=>void} hooks.applyDownloaded
     */
    async syncFolder(folderName, hooks) {
      let folder = await findFolderByName(folderName);
      if (!folder) {
        folder = await createFolder(folderName);
      }
      const folderId = folder.id;
      const uploads = await hooks.buildUploadPayload(folderId);
      const syncFileNames = hooks.syncFileNames || SYNC_FILES;
      let downloadedAny = false;
      const names = new Set([...syncFileNames, ...Object.keys(uploads)]);

      for (const fileName of names) {
        if (!syncFileNames.includes(fileName)) {
          continue;
        }
        const remote = await findFileInFolder(folderId, fileName);
        const localText = uploads[fileName];
        const localRevisionMs = hooks.getFileLocalRevisionMs
          ? hooks.getFileLocalRevisionMs(fileName)
          : hooks.getLocalRevisionMs
            ? hooks.getLocalRevisionMs()
            : 0;
        const remoteMod = remote?.modifiedTime ? Date.parse(remote.modifiedTime) : 0;

        if (remote && remoteMod > localRevisionMs) {
          const text = await downloadFile(remote.id);
          hooks.applyDownloaded({ [fileName]: text });
          downloadedAny = true;
        } else if (localText) {
          await uploadFile(folderId, fileName, localText, remote?.id);
        }
      }

      return { folderId, downloadedAny };
    },

    /**
     * keirohi-sync.json 1 ファイル同期（PC 版と同じ）。
     * @param {object} hooks getShareJson, applyShareJson, createPreSyncBackup
     */
    async syncManualShare(folderName, hooks, conflictChoice) {
      if (!getClientId()) {
        throw new Error("google-config.js に Web 用 clientId を設定してください。");
      }
      const prefs = loadDrivePrefs();
      prefs.folderName = folderName || prefs.folderName || "通勤経路費";
      const token = await getAccessToken();
      await persistAccountEmailFromToken(token);

      let folder = await findFolderByName(prefs.folderName);
      if (!folder) {
        folder = await createFolder(prefs.folderName);
      }
      const remote = await findFileInFolder(folder.id, SYNC_FILE_NAME);
      const localJson = hooks.getShareJson();
      const localHash = await hashShareJson(localJson);
      let action = resolveSyncAction(localHash, prefs, remote?.md5Checksum || null);

      if (conflictChoice === "local" || conflictChoice === "remote") {
        action = conflictChoice === "local" ? "upload" : "download";
      } else if (!conflictChoice) {
        return {
          ok: false,
          needsChoice: true,
          remoteExists: Boolean(remote),
          modifiedTime: remote?.modifiedTime || null,
          hint: describeSyncHint(action),
          message: "送るか受け取るか選んでください。",
        };
      }

      hooks.createPreSyncBackup();

      if (action === "conflict" && !conflictChoice) {
        return { ok: false, needsConflict: true, message: "PC と Drive の両方でデータが変更されています。" };
      }
      if (action === "conflict") {
        action = conflictChoice === "local" ? "upload" : "download";
      }
      if (action === "noop") {
        prefs.lastSyncedAt = new Date().toISOString();
        saveDrivePrefs(prefs);
        return { ok: true, message: "Drive と既に同期済みです。" };
      }
      if (action === "download") {
        if (!remote?.id) {
          throw new Error("Drive に同期ファイルがありません。");
        }
        const text = await downloadFile(remote.id);
        hooks.applyShareJson(text);
        const hash = await hashShareJson(text);
        prefs.lastSyncedLocalContentHash = hash;
        prefs.lastSyncedRemoteMd5 = remote.md5Checksum || "";
        prefs.lastSyncedAt = new Date().toISOString();
        saveDrivePrefs(prefs);
        return { ok: true, message: "Drive からデータを取り込みました。", reloaded: true };
      }
      const uploaded = await uploadFile(folder.id, SYNC_FILE_NAME, localJson, remote?.id);
      prefs.lastSyncedLocalContentHash = localHash;
      prefs.lastSyncedRemoteMd5 = uploaded.md5Checksum || "";
      prefs.lastSyncedAt = new Date().toISOString();
      saveDrivePrefs(prefs);
      return { ok: true, message: "Drive にデータをアップロードしました。" };
    },
  };
})();
