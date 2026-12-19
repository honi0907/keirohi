# Cloudflare 同期

PC とスマホ Web が、同じメールアドレスの `keirohi-sync.json` を Cloudflare に読み書きします。管理者はアカウントの追加、停止、パスワード再発行だけができ、他人の交通費は見ません。

Google Drive に戻す手順は [google-drive-setup.md](./google-drive-setup.md) の先頭です。

## 1. Cloudflare に入る

1. [Cloudflare](https://dash.cloudflare.com/) でアカウントを作る（無料枠で足ります）。
2. リポジトリの `cloudflare` で、Node.js がある PC からログインする。

```powershell
cd cloudflare
npx wrangler login
```

## 2. 置き場を作る

```powershell
npx wrangler d1 create keirohi-sync
npx wrangler r2 bucket create keirohi-sync
```

D1 作成時に出る `database_id` を [cloudflare/wrangler.toml](../cloudflare/wrangler.toml) の `database_id` に書き、スキーマを入れる。

```powershell
npx wrangler d1 execute keirohi-sync --remote --file=schema.sql
```

## 3. 公開する

```powershell
npx wrangler deploy
```

表示された `https://keirohi-sync.<アカウント>.workers.dev` を控える。

## 4. アプリで登録する

PC 版の **設定 → 同期**。

1. API の URL に Worker の URL を入れる。
2. メールとパスワード（8文字以上）を入れ、確認用も同じにする。
3. **新規登録**。登録できた時点でログイン済みになる。
4. **今すぐ同期** で、送るか受け取るかを選ぶ。

同じメールが既にあるときは登録できない。別の端末では、メールとパスワードだけで **ログイン** する。

最初の管理者をトークンで作る `POST /setup` はコードに残してある。画面には出さない。

## 5. 2台目・スマホ

同じ API の URL と、同じメール・パスワードでログインして **今すぐ同期**。新規の人は、その端末で **新規登録** する。

スマホ Web の「データの同期」にも同じ入力があります。URL を `web/cloudflare-config.js` の `apiBaseUrl` に書いておくと、入力を省略できます。

## 6. 利用者を止める

管理者でログインした PC の設定に「ユーザー管理」が出ます。

- **ユーザーを追加**: メールとパスワード。追加された人は自分のデータだけを同期します。
- **停止**: 一覧の ID を入れて停止。その人はログインできなくなります。
- **パスワード再発行**: 同じ ID と、上のパスワード欄の新しいパスワード。

自分のアカウントは停止できません。
