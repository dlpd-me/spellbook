# Spellbook

Windows 11 の「最近使った項目」から、ファイルやフォルダーをすばやく探して開くためのツールです。
タスクトレイに常駐し、ホットキーで呼び出して、キーボードだけで検索から起動まで済ませられます。

紹介ページ: [dlpd.me/spellbook](https://dlpd.me/spellbook)

![Spellbook のメイン画面](doc/screenshots/v0.1.7/dark/01-main.png)

## 特長

- **最近使ったファイル・フォルダーを検索する。**Windows が `Recent` フォルダーに残すショートカットを読み取り、
  手元の SQLite データベースへ同期します。常駐中は追加・更新を監視して取り込みます。
- **ホットキー 1 つで呼び出す。**既定は `Ctrl + Alt + Space`。入力するとすぐに絞り込まれ、
  `Enter` で既定のアプリ、`Ctrl + Enter` で親フォルダーを開きます。
- **検索の書き方を選べる。**空白区切りの AND、`*` / `?` のワイルドカード、先頭 `-` の除外、引用符による完全な文字列。
  スラッシュコマンドで種類・拡張子・日付を絞り込めます。
- **モードを切り替えられる。**最近使ったファイルのほかに、アプリランチャー（`/app`）とお気に入り（`/favorites`）があります。
- **フォルダーの中を覗ける。**フォルダーパネルで階層をたどり、その場で開けます。詳細パネルではパスや日時を確認できます。
- **見せたくない項目を隠せる。**ファイル・フォルダー単位で非表示にできます。
- **配色を選べる。**Windows の設定に従うほか、ライト・ダークと追加のテーマから選べます。
- **対象ファイルには手を触れない。**読み取りと「開く」だけを行い、編集・移動・削除はしません。
- **x64 と ARM64 の両方に対応。**.NET や Windows App SDK の導入は不要です（自己完結の配布物）。

## 画面

| 検索 | フォルダーパネル |
| --- | --- |
| ![キーワードで絞り込んだ検索結果](doc/screenshots/v0.1.7/dark/02-search.png) | ![フォルダーパネルで階層をたどる画面](doc/screenshots/v0.1.7/dark/04-folder-panel.png) |
| **アプリランチャー** | **お気に入り** |
| ![アプリランチャー](doc/screenshots/v0.1.7/dark/05-app-launcher.png) | ![お気に入り](doc/screenshots/v0.1.7/dark/09-favorites.png) |
| **詳細パネル** | **コマンドで絞り込み** |
| ![詳細パネル](doc/screenshots/v0.1.7/dark/06-detail-panel.png) | ![拡張子を指定するコマンドで絞り込んだ検索結果](doc/screenshots/v0.1.7/dark/03-command-type.png) |

## 動作環境

- Windows 11（x64 または ARM64）

## インストール

### 使う前に（Windows App SDK の使用許諾条件）

Spellbook 本体は MIT ライセンスです。配布物に同梱する Windows App SDK には、[Microsoft の使用許諾条件](https://www.nuget.org/packages/Microsoft.WindowsAppSDK/2.7.2/License)が別途適用されます。条件を読み、同意する場合のみ使用してください。同じ条件は配布物の `WindowsAppSDK-LICENSE.txt`（リポジトリでは [dist/WindowsAppSDK-LICENSE.txt](dist/WindowsAppSDK-LICENSE.txt)）にもあります。

- **インストーラー版**: インストールの途中で条件の全文を表示します。同意しないとインストールできません。
- **ZIP 版**: 同意画面はありません。ZIP 版の `Spellbook.exe` を起動すると、この条件に同意したものとみなします。同意しない場合は起動しないでください。

[Releases](../../releases) から、お使いの PC のアーキテクチャに合ったものを 1 つ選んでダウンロードしてください。
中身は同じです。

| ファイル | 形式 |
| --- | --- |
| `Spellbook-Setup-v<版>-win-x64.exe` | インストーラー。スタートメニューへの登録とアンインストールまで行います。自分だけに入れるなら、管理者権限は要りません |
| `Spellbook-v<版>-win-x64.zip` | 展開して使う形式。好きな場所に置けます |

ARM64 の PC では、ファイル名が `-win-arm64` のものを使ってください。x64 版と ARM64 版は入れ替えて使えません。

### 「Windows によって PC が保護されました」と表示される場合

コード署名をしていないため、初回の実行時に SmartScreen の警告が出ます。
「詳細情報」を押してから「実行」を選んでください。

ZIP の場合は、展開する前に ZIP ファイルのプロパティを開き、「許可する」にチェックを入れてから展開すると、
展開後の各ファイルに警告が残りません。

## 使い方

起動するとタスクトレイに常駐します。`Ctrl + Alt + Space` で検索画面が開きます。

### キー操作

| キー | 動作 |
| --- | --- |
| `Ctrl + Alt + Space` | 検索画面を開く（設定で変更できます） |
| `Enter` | 選んだ項目を既定のアプリで開く |
| `Ctrl + Enter` | 選んだ項目の親フォルダーを開く |
| `Alt + 1` 〜 `Alt + 5` | 上から 1〜5 番目の項目を開く |
| `↑` / `↓` | 選択を移動する |
| `Ctrl + Alt + C` | 選んだ項目のパスをクリップボードへ写す |
| `Ctrl + →` | 詳細パネルを開く |
| `Ctrl + ←` | フォルダーパネルを開く（詳細パネルを開いているときは閉じる） |
| `Ctrl + ,` | 設定画面を開く |
| `Esc` | 開いているパネルを閉じる。何も無ければ検索画面を閉じる（常駐は続きます）。設定で、先にキーワードを消すようにもできます |

### スラッシュコマンド

検索欄の先頭に入力します。コマンドと検索語は組み合わせられます（例: `/type xlsx 予算`）。

| コマンド | 別名 | 動作 |
| --- | --- | --- |
| `/recent` | `/r` `//` | 最近使ったファイルのモードへ切り替える |
| `/app` | `/a` | アプリランチャーへ切り替える |
| `/favorites` | `/f` | お気に入りへ切り替える |
| `/file` | `/fl` `/fi` | ファイルだけを対象にする |
| `/folder` | `/fd` `/dir` | フォルダーだけを対象にする |
| `/type xlsx` | `/t` `/ext` | 拡張子で絞り込む |
| `/date 20260811` | `/d` | 使った日で絞り込む（`20260801-20260811` で期間） |
| `/missing` | `/m` | 見つからなくなった項目だけを表示する |
| `/all` | | 非表示の指定を無視する |
| `/reveal` | `/hidden` | 非表示の項目だけを表示する |
| `/setting` | `/s` `/settings` | 設定画面を開く |

### データの保存先

設定と履歴は `%LOCALAPPDATA%\Spellbook\` に保存します。アプリケーションのフォルダーには書き込みません。

| パス | 内容 |
| --- | --- |
| `settings.json` | 設定 |
| `recent.db` | 履歴のデータベース（SQLite） |
| `logs\` | ログ |

更新・アンインストールの手順は、配布物に同梱している [README.txt](dist/README.txt) にあります。

## ソースからビルドする

ビルドとテストは **Windows** で行います。WinUI 3 の XAML コンパイラが Windows 専用のため、
macOS や Linux ではビルドできません。

必要なもの。

- Windows（CI は GitHub Actions の `windows-latest`）
- .NET 10 SDK（[`global.json`](global.json) に書いてある版そのもの）
- 配布用の発行をする場合は、Visual Studio または Build Tools の C++ ビルドツール（Native AOT のリンクに使います）
- インストーラーを作る場合は [Inno Setup](https://jrsoftware.org/isinfo.php) 6.3 以降

```bash
dotnet build Spellbook.sln -c Debug
```

```bash
dotnet test Spellbook.sln -c Debug --filter "Category!=Performance"
```

性能テスト（`Category=Performance`）は他のテストと CPU を奪い合って閾値が揺れるため、一括実行から外しています。

配布用の発行は Native AOT で行います。ランタイム識別子を必ず指定してください。指定しないと自己完結と Native AOT の設定が効きません。
出力先に前の発行の結果が残っているときは、先にフォルダーを消してください。

```bash
dotnet publish src/Spellbook.App/Spellbook.App.csproj -c Release -r win-x64 -o artifacts/win-x64/Spellbook
```

インストーラーの版は、発行した `Spellbook.exe` の製品バージョンから取って渡します（PowerShell）。

```powershell
$version = (Get-Item artifacts/win-x64/Spellbook/Spellbook.exe).VersionInfo.ProductVersion
iscc "/DAppVersion=$version" /DArch=x64 installer/Spellbook.iss
```

ARM64 版は `-r win-arm64`・`artifacts/win-arm64`・`/DArch=arm64` に置き換えます。版は git のタグ（`v0.1.7` の形）から
[MinVer](https://github.com/adamralph/minver) がビルド時に決めます。タグの無いコミットでは `0.1.8-alpha.0.3` のような開発版の番号になります。

### ランタイム非同梱版（Lite）

Windows App Runtime を同梱しない小さな版です。**配布はしていません。**試すときは自分でビルドしてください。
起動に必要なものは [README-Lite.txt](dist/README-Lite.txt) にあります。

`-p:SpellbookLite=true` で発行し、`/DLite` でインストーラーを作ります。同梱版の発行フォルダー（`artifacts/win-x64/Spellbook`）も要ります。

```powershell
dotnet publish src/Spellbook.App/Spellbook.App.csproj -c Release -r win-x64 -p:SpellbookLite=true -o artifacts/lite/win-x64/Spellbook-Lite
iscc "/DAppVersion=$version" /DArch=x64 /DLite installer/Spellbook.iss
```

## リポジトリの構成

| パス | 内容 |
| --- | --- |
| `src/Spellbook.Core` | Windows に依存しないロジック（検索、コマンド解析、`.lnk` の解析、CSV）。`net10.0` |
| `src/Spellbook.Data` | SQLite のスキーマ・移行・リポジトリ |
| `src/Spellbook.Platform.Windows` | Windows 固有の処理（Recent フォルダーの監視、シェル、ホットキー、トレイ） |
| `src/Spellbook.App` | WinUI 3 のアプリケーション本体 |
| `tests/` | 上の 4 プロジェクトに対応するテスト |
| `installer/` | Inno Setup の定義 |
| `dist/` | 配布物に同梱する説明と第三者ライセンス |
| `doc/` | 画面のスクリーンショット |

## ライセンス

[MIT License](LICENSE)。Copyright (c) 2026 [dlpd.me](https://dlpd.me/)

同梱している他のソフトウェアのライセンスは [dist/THIRD-PARTY-NOTICES.txt](dist/THIRD-PARTY-NOTICES.txt) にあります。
Windows App SDK には MIT ではなく Microsoft の使用許諾条件（[dist/WindowsAppSDK-LICENSE.txt](dist/WindowsAppSDK-LICENSE.txt)）が適用され、その第三者通知は [dist/WindowsAppSDK-NOTICE.txt](dist/WindowsAppSDK-NOTICE.txt) にあります。
