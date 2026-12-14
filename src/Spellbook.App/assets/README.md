# assets

配布物に同梱するアイコン。

## 必要なもの

| ファイル | 用途 |
| --- | --- |
| `spellbook.ico` | 実行ファイルのアイコン、通常の一覧のモードアイコン |
| `spellbook-app-mode.ico` | アプリモードのモードアイコン |
| `spellbook-favorites-mode.ico` | お気に入りモードのモードアイコン |
| `spellbook-tray-on-light.ico` | トレイアイコン（**明るいタスクバー用**。絵柄は暗い） |
| `spellbook-tray-on-dark.ico` | トレイアイコン（**暗いタスクバー用**。絵柄は明るい） |

**16 / 20 / 24 / 32 / 48 px を 1 つの `.ico` に収める。**
高 DPI 環境では 24 px と 48 px が使われるため、16 と 32 だけでは足りない。

## 実行ファイルのアイコン

`spellbook.ico` は **v19（`app-icon-concept-v19-update-vector`）の
`spellbook-app-icon-v19.ico`** をそのまま置いたもの（同一バイト）。
**14 寸法（16〜256 px）すべてが PNG フレーム。**v18 がマスター 1 枚を全寸法へ縮小していたのに対し、
**v19 は Sketch 原本のサイズ別ページで寸法ごとに描き分けている**（小さい寸法で六芒星と円がつぶれないように）。

出所は `doc/mockups/app-icon-concept-v19-update-vector/`。同じフォルダに寸法ごとの PNG と、
原本の `Spellbook Main Icon Vector.sketch` がある。差し替えるときは全寸法が揃った `.ico` を作り直してから
置くこと。一部の寸法だけを入れ替えると、表示される大きさによって絵柄が食い違う。
## モードのアイコン

**入力欄の左のアイコンをモードで差し替える。**モードの切り替えは同じ場所の文字でも
示しているが、文字は読まないと分からない。アイコンが変われば目を動かさずに気づける。

| モード | ファイル | 出所 |
| --- | --- | --- |
| 通常の一覧 | `spellbook.ico` | `app-icon-concept-v19-update-vector` |
| アプリ | `spellbook-app-mode.ico` | `generic-app-icon-concept-v1-magic-manuscript` |
| お気に入り | `spellbook-favorites-mode.ico` | `favorite-bookmark-icon-concept-v3-double-bookmark` |

**この要素はウィンドウの掴み代を兼ねている**。差し替えは `Source` の入れ替えだけに
して、要素を作り直さない。モード用が見つからなければ `spellbook.ico` へ落とす。

**トレイアイコンは差し替えない。**あちらは常駐していることを示すもので、
いま何のモードを見ているかとは関係が無い。

## トレイアイコン

**通知領域は単色で揃える。**色付きのアイコンは 16 px まで縮むと形が読めなくなり、
Windows 11 の通知領域の見た目からも浮く。

**明暗の 2 つを持つのは、タスクバーの背景に対して明暗差が要るため。**
`TrayIconHost` がシステムのテーマ（`SystemUsesLightTheme`）を見て選び、
テーマの切り替え（`WM_SETTINGCHANGE` の `ImmersiveColorSet`）で読み直す。

| タスクバー | 使うファイル | 絵柄 |
| --- | --- | --- |
| 明るい | `spellbook-tray-on-light.ico` | 暗い |
| 暗い（Windows 11 の既定） | `spellbook-tray-on-dark.ico` | 明るい |

出所は `doc/mockups/tray-icon-concept-v8-pixel-aligned-vector/` の 2 つの `.ico`（同一バイト）。
**v8 は Sketch 原本（`Spellbook Tray Icon Vector.sketch`）のサイズ別ページで寸法ごとに描き分けている**
（画素の格子に揃えた形。v7 は 1 つの描画を各寸法へ縮めていた）。同じフォルダに、原本の slice を
`sketchtool export slices --formats=png --scales=1` で書き出した寸法ごとの PNG と、それを `.ico` と
見本へまとめる `build_icons.py` がある。直すときは Sketch で描き直して PNG を書き出し、`build_icons.py` を通す。
以前の v7（`tray-icon-concept-v7-antialiased-book-cover`）は 0.1.10 まで使っていた。

**片方だけ差し替えない。**テーマを切り替えたときに意匠が変わって見える。

## 未配置のときの挙動

- 実行ファイルのアイコン … `.csproj` の `ApplicationIcon` が解決できずビルドが失敗する
- トレイアイコン … テーマに合う `.ico` が無ければ `spellbook.ico` へ落ち、
  それも無ければ `LoadIcon(IDI_APPLICATION)`（システム既定）を使う。
  **色は揃わなくなるが、アイコンが消えて常駐に気づけなくなるよりはよい**
