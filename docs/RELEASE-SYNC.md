# Release 同期（Win Setup / Mac DMG）

**正:** [Keirohi.Avalonia/Keirohi.Avalonia.csproj](../Keirohi.Avalonia/Keirohi.Avalonia.csproj) の `<Version>` = GitHub [keirohi-avalonia](https://github.com/honi0907/keirohi-avalonia) の tag `vX.Y.Z`  
**ソース:** [honi0907/keirohi](https://github.com/honi0907/keirohi) の `main`（遅れている側は先に `git pull`）

**自動更新:** `Build-Release-Avalonia.ps1`（Win）と `upload-avalonia-macos-release.sh`（Mac 実機）がこの表と「次にやること」を更新します。Mac DMG は GitHub Actions の **Build Mac DMG** でも作れます（通常の main push では走らない）。Actions 成功後は Windows で `.\scripts\Update-ReleaseSync.ps1 -Set MacDmg -Value Synced -RefreshTodos` を実行。Version 変更時は `.\scripts\Update-ReleaseSync.ps1 -EnsureRow -RefreshTodos` を実行。

| Version | main push | Win Setup | Mac DMG | メモ |
|---------|-----------|-----------|---------|------|
| 1.2.3   | 済         | 済         | 未         | 自動同期・取り消し・PDF取込 |
| 1.2.2   | 済         | 済         | 未         | Cloudflare 同期 |
| 1.2.1   | 済         | 済         | 未         | 乗換案内の WebView2 を AppData へ |
| 1.2.0   | 済         | 済         | 未         | デスクトップ OAuth を同梱 |
| 1.1.9   | 未         | 済         | 未         | Release pending |
| 1.1.8   | 済         | 済         | 済         | オンライン更新の進捗表示 |
| 1.1.7   | 済         | 済         | 済         | PDF取込チェック・目的地まとめ・区間履歴・明細UI |
| 1.1.5   | 済         | 済         | 未         | 通経アイコン・通勤経路費・WinUI 凍結・bat 整理 |
| 1.1.4   | 済         | 済         | 済         | Mac 側機能（履歴・外観等） |

詳細な変更内容は GitHub Release の notes と `git log` を参照。WinUI 凍結メモは [avalonia-mac-changes-for-winui.md](./avalonia-mac-changes-for-winui.md)。

## Next steps
- [ ] **Mac:** GitHub Actions **Build Mac DMG** を実行するか、Mac 実機で DMG を作って upload (tag **v1.2.3**)
- [ ] After the steps above, skim the table (Release scripts update it automatically)

## ルール（3 行）

1. **先行** = `main` に push 済み & csproj `Version` が新しい（Release タグと一致）。
2. **遅れ側** = `git pull` → 同じ Version でビルド → 同じ tag に Setup または DMG を載せる。Mac は Actions の **Build Mac DMG** でもよい。
3. **Version を上げるのは Release を出す側だけ**（もう一方は pull して追従）。

新しい PC で Release する前: [windows-release-checklist.md](./windows-release-checklist.md)

## Cursor に渡す文言

**遅れている側（Win / Mac どちらでも）**

> `honi0907/keirohi` の main と csproj Version を確認し、先行している Release（Win / Mac の vX.Y.Z）に合わせて pull・ビルド・不足している Setup/DMG を同じ tag に載せて。[docs/RELEASE-SYNC.md](./RELEASE-SYNC.md) の表も更新して。

**Windows で改良して Release まで**

> 変更を commit & push して Version を上げ、Setup Release（表は Build-Release-Avalonia.ps1 が自動更新）。

**Mac だけ先行したあと**

> main の Version X.Y.Z に合わせて Windows Setup が無ければ Release に upload（Mac upload 後は表が自動更新）。
