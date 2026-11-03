# Google Drive 同期のセットアップ（1 から）

個人の Google アカウントの Drive に **`keirohi-sync.json`** を置き、PC（Avalonia）とモバイル Web で同期します。  
社内 Workspace の「内部アプリ」は **不要** です（個人 Gmail で十分）。

例として **`keisub97@gmail.com`** を使う前提で書いています。別 Gmail なら読み替えてください。

---

## 全体の流れ

1. Google Cloud で **プロジェクト + Drive API + OAuth** を 1 回だけ用意する  
2. **PC 版** にデスクトップ用 JSON を取り込み、ログイン → 同期  
3. （任意）**スマホ Web** 用 Web クライアント ID を `google-config.js` に書く  

**お金:** 個人の JSON 同期だけなら、Cloud の 90 日トライアル後も **実質 0 円** の使い方です（詳細は会話メモ参照）。

---

## ステップ 1 — Google Cloud に入る

1. ブラウザで [Google Cloud Console](https://console.cloud.google.com/) を開く  
2. **`keisub97@gmail.com`** でログイン  
3. 「無料トライアルを試す」が出たら **試してよい**（Drive API だけならクレジットはほぼ減らない）  
4. 画面上部の **プロジェクト選択** → **新しいプロジェクト**  
   - 名前例: `keirohi-drive`  
   - 作成後、そのプロジェクトを選んだ状態にする  

---

## ステップ 2 — Drive API を有効化

1. 左メニュー **API とサービス** → **ライブラリ**  
2. 検索: `Google Drive API`  
3. **有効にする**  

---

## ステップ 3 — OAuth 同意画面

1. **API とサービス** → **OAuth 同意画面**  
2. **外部** を選んで作成（個人 Gmail 向け）  
3. 必須項目の例  
   - アプリ名: `通勤経路費`  
   - ユーザーサポートメール: 自分の Gmail  
   - デベロッパーの連絡先: 自分の Gmail  
4. **スコープ** はこの段階で追加しなくてもよい（後で Drive ログイン時に `drive.file` を使う）  
5. **テストユーザー** → **ユーザーを追加** → **`keisub97@gmail.com`**  
   - テスト公開中は **ここに載った Gmail だけ** がログインできる  
6. 保存  

---

## ステップ 4 — PC 用 OAuth クライアント（デスクトップ）

1. **API とサービス** → **認証情報**  
2. **+ 認証情報を作成** → **OAuth クライアント ID**  
3. 種類: **デスクトップアプリ**  
4. 名前例: `Keirohi Desktop`  
5. **作成** → **JSON をダウンロード**（`client_secret_….json` のようなファイル）  

---

## ステップ 5 — PC 版アプリで設定

1. 通勤経路費（Avalonia）を起動 → **設定**  
2. **Google Drive 同期**  
3. **同期フォルダ名**: `通勤経路費`（PC とスマホで同じ名前にする）  
4. **OAuth JSON を取り込む…** → ステップ 4 で落とした JSON を選択  
   - 成功すると「OAuth JSON: 設定済み」と表示  
5. **Google でログイン**  
   - ブラウザが開く → **`keisub97@gmail.com`** を選び **許可**  
6. **今すぐ同期**  
7. [Google Drive](https://drive.google.com/) を開き、**通勤経路費** フォルダ内に **`keirohi-sync.json`** があることを確認  

手動配置する場合のみ:

```
%LocalAppData%\Keirohi\google-oauth-client.json
```

（例: `C:\Users\あなた\AppData\Local\Keirohi\google-oauth-client.json`）

---

## ステップ 6 — スマホ Web 用 OAuth（任意）

PC だけなら **ここまでで完了**。スマホも同期する場合:

### 6a. Web クライアントを作る

1. 同じ Cloud プロジェクト → **認証情報** → **OAuth クライアント ID** を **もう 1 つ**  
2. 種類: **ウェブアプリケーション**  
3. 名前例: `Keirohi Web`  
4. **承認済みの JavaScript 生成元** に追加:  
   - `https://honi0907.github.io`  
   - ローカルで試すとき: `http://localhost:8765` など  
5. 作成 → **クライアント ID**（`….apps.googleusercontent.com`）をコピー  

### 6b. リポジトリの設定

[`web/google-config.js`](../web/google-config.js) を編集:

```javascript
window.KEIROHI_GOOGLE = {
  clientId: "ここに Web 用クライアント ID",
};
```

GitHub Pages に `web/` を公開している場合、**この変更を push** する。

### 6c. スマホで操作

1. `https://honi0907.github.io/keirohi/` を開く（HTTPS 必須）  
2. ヘッダー **JSON**  
3. **同期フォルダ名** を `通勤経路費`（PC と同じ）  
4. **Google でログイン** → 同じ **`keisub97@gmail.com`**  
5. **Drive 今すぐ同期**  

---

## よくあるエラー

| 症状 | 対処 |
|------|------|
| `access blocked` / テストユーザー | OAuth 同意画面の **テストユーザー** にその Gmail を追加 |
| `Google でログイン` 直後に JSON 未設定 | ステップ 4〜5 の JSON 取り込み |
| スマホで Drive が動かない | `google-config.js` の Client ID、生成元 URL、HTTPS を確認 |
| 403 / API 未有効 | **Drive API** が有効か、正しいプロジェクトか |

---

## 同期の中身・競合

- 同期するもの: 明細・パターン・運賃履歴（手動 JSON と同じ）  
- 含まない: Suica カード名、テーマなど  
- **今すぐ同期** の前に自動バックアップ → 設定の **取り込み前のデータに戻す**  
- PC と Drive の両方で変更 → 取り込むか上げるかを選ぶ  
