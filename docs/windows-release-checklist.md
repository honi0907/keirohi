# Windows リリース前チェックリスト

新しい PC、または新しい Cursor で Release する前に見る。詳しい Drive 手順は [google-drive-setup.md](./google-drive-setup.md)、版の揃え方は [RELEASE-SYNC.md](./RELEASE-SYNC.md)。

ソースは [honi0907/keirohi](https://github.com/honi0907/keirohi)。Setup の Release は [honi0907/keirohi-avalonia](https://github.com/honi0907/keirohi-avalonia)。

## 初回の PC

- [ ] **.NET 8 SDK** を入れる。新しいターミナルで `dotnet` が無いときは `C:\Program Files\dotnet\dotnet.exe` を使う。PATH はターミナルを開き直すと通ることが多い。
- [ ] 初回の `dotnet build` は NuGet の取得に数分かかる。黒い画面のまま止まったように見える。
- [ ] **Inno Setup 6**。無いと `Build-Release-Avalonia.ps1` は publish のあとで落ちる。

```powershell
winget install --id JRSoftware.InnoSetup -e --accept-package-agreements --accept-source-agreements
```

- [ ] **GitHub CLI**。Git や Cursor のログインとは別。Cursor の対話メニューは崩れるので、この形で入る。

```powershell
$env:Path = "C:\Program Files\GitHub CLI;" + $env:Path
gh auth login --hostname github.com --git-protocol https --web
gh auth status
```

## Google ログイン

v1.2.0 以降、デスクトップ用 OAuth JSON は [Keirohi.Avalonia/Assets/google-oauth-client.json](../Keirohi.Avalonia/Assets/google-oauth-client.json) に同梱済み。各 PC へコピーしない。

- [ ] `%LocalAppData%\Keirohi\google-oauth-client.json` があると、同梱よりそちらが優先される。古い JSON が残っている PC は、そのファイルを消すか上書きする。
- [ ] ログイン成功時、ブラウザは `Received verification code. You may now close this window.` と出る。タブを閉じてアプリに戻る。
- [ ] **403 `access_denied`**（審査プロセス未完了）は、テストユーザーにその Gmail が無い。Google Auth Platform の **対象** → **Add users**。
- [ ] テスト公開の解除は課金スイッチではない。今の利用者だけならテストのままでよい。

シークレットを作り直すときだけ:

- Google は既存シークレットを再表示・再ダウンロードできない。
- クライアント詳細の **+ Add secret** の直後だけ、新規行のダウンロードを押す。
- 新しい JSON でログインできるまで、古いシークレットは無効にしない。**クライアント自体は削除しない。**

## push が秘密情報で拒否されたとき

`google-oauth-client.json` を含む commit は Push protection で拒否される。メッセージにある許可リンクを、**Client ID と Client Secret の両方**開いて許可してから、もう一度 push する。`gh` にログインしているだけでは外れない。

## Release 当日

- [ ] `Keirohi.Avalonia/Keirohi.Avalonia.csproj` の `Version`（と Assembly / File / Informational）を上げる。
- [ ] 同じ版を `Keirohi.Updates/Assets/release-notes.json` の先頭に追加する。
- [ ] 表の行を作る。

```powershell
.\scripts\Update-ReleaseSync.ps1 -EnsureRow -RefreshTodos -Note "短いメモ"
```

- [ ] commit して `git push origin main`。
- [ ] Setup と GitHub Release。`gh auth status` がログイン済みであること。

```powershell
.\scripts\Build-Release-Avalonia.ps1
```

スクリプトがインストーラ作成、`keirohi-avalonia` への `v<Version>` Release、表の Win Setup 更新まで行う。

- [ ] push 後、main 列を更新してその差分も commit する。

```powershell
.\scripts\Update-ReleaseSync.ps1 -Set MainPush -Value Synced -RefreshTodos
```

`-Value` は `Synced` / `Pending` / `Uncertain`。表の表示は 済 / 未 / 要確認。
