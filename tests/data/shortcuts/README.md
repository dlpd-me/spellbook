# `.lnk` テストデータ

`ShellLinkReader`（`Spellbook.Core`）の単体テストで使う固定バイナリ。

実環境の Recent フォルダに依存させないため、すべて**リポジトリに固定したバイト列**を置いている。
テストの実行結果が環境で揺れない。

ファイルは出どころの違う 2 群に分かれる。**この区別は重要**なので、追加するときは必ずどちらかに分類すること。

| 群 | 見分け方 | 出どころ | 役割 |
| --- | --- | --- | --- |
| 実物（エクスプローラー） | `<対象名>.lnk` | **エクスプローラーの「ショートカットの作成」** | Recent フォルダと生成元が同じ。最も忠実な検証材料 |
| 実物（スクリプト） | `real-` | `WScript.Shell`（`IShellLink`） | エクスプローラー製で不足する形（フォルダ・日本語パス・メタデータ）を補う |
| 合成 | 上記以外 | `ShellLinkBinaryBuilder` が組み立てたもの | 実物では作れない異常系・境界を網羅する |

合成データだけでは不十分な理由は、書き手（ビルダー）と読み手（パーサ）が同じ解釈を共有しているため、
**両方が同じように間違っていても検出できない**こと。実物を第三者の基準として併用する。

なお合成データは Windows のシェルからは読めない（`WScript.Shell` の `TargetPath` が空になる）。
シェルは対象の解決に `LinkTargetIDList` を使うが、合成データはそこにダミーしか持たないため。
Spellbook は `LinkInfo` だけを見る設計なので、これで支障はない。

### 実物から消した値

実物（エクスプローラー製とスクリプト製の 14 本）は、生成した端末の値を公開前に消してある（2026-12-08）。
長さを変えずに書き換えたので、構造とほかの値は Windows が書いたまま。

| 値 | 置き換え後 |
| --- | --- |
| パスに入っていた Windows のユーザー名（ANSI と UTF-16 の両方） | `user`（同じ字数） |
| NAS の IP アドレス | `198.51.100.10`（文書用に予約されたアドレス。同じ字数） |
| `LinkInfo` → `VolumeID` の DriveSerialNumber（ローカル向け 9 本。`NAS_*` は VolumeID を持たない） | `0x12345678` |
| `TrackerDataBlock` の MachineID（NetBIOS 名） | ゼロ埋め |
| `TrackerDataBlock` の Droid / DroidBirth（MAC アドレス由来の GUID 4 つ） | ゼロ埋め |

`TrackerDataBlock` は Spellbook が読まない。作り直すときは、個人の値が入らない端末で作るか、同じように消す。

## 生成と更新

### 合成データ

バイト列の唯一の情報源は `tests/Spellbook.Core.Tests/ShellLinks/ShellLinkFixtures.cs`。
定義とファイルが食い違うと `ShellLinkFixtureTests.CommittedFiles_MatchDefinitions` が失敗する。

定義を変えたときは次で再生成する。

```bash
SPELLBOOK_UPDATE_FIXTURES=1 dotnet test tests/Spellbook.Core.Tests/Spellbook.Core.Tests.csproj
```

### 実物・エクスプローラー製

`tests/data/targetfiles/` に対象を置き、エクスプローラーで右クリック →「ショートカットの作成」で作る。
作られた `.lnk` をこのディレクトリへ移動して名前を `<対象名>.lnk` にする。

### 実物・スクリプト製

Windows 上で `WScript.Shell` に作らせる。**対象が実在しないと `LinkInfo` が作られない**
（実在しない対象だと `LinkFlags` が `HasLinkTargetIDList | HasRelativePath | IsUnicode` だけになる）ため、
先に対象を作ってから生成する。

対象パスを `C:\SpellbookFixtures\` 配下にしているのは、生成した端末のユーザー名やリポジトリの場所が
バイト列に混ざらないようにするため。一度生成したら再生成の必要はない。

```powershell
$root = "C:\SpellbookFixtures"
New-Item -ItemType Directory -Force -Path "$root\Documents\会議", "$root\Program" | Out-Null
Set-Content "$root\Documents\議事録.docx" -Value fixture
Set-Content "$root\Documents\report.txt"  -Value fixture
Set-Content "$root\Program\tool.exe"      -Value fixture

$sh = New-Object -ComObject WScript.Shell
$s = $sh.CreateShortcut("real-with-metadata.lnk")
$s.TargetPath = "$root\Program\tool.exe"
$s.Description = "説明コメント"
$s.WorkingDirectory = "$root\Program"
$s.Arguments = "--flag value"
$s.IconLocation = "$root\Program\tool.exe,3"
$s.Save()
```

## 構造

MS-SHLLINK に従う。並びは常に次の順で、`[]` の部分は `ShellLinkHeader.LinkFlags` で有無が決まる。

```text
ShellLinkHeader（76 バイト固定）
  [ LinkTargetIDList ]      HasLinkTargetIDList
  [ LinkInfo ]              HasLinkInfo
  [ StringData × 5 ]        HasName / HasRelativePath / HasWorkingDir / HasArguments / HasIconLocation
```

### `ShellLinkHeader`（0x00〜0x4B）

| 位置 | 長さ | 内容 |
| --- | --- | --- |
| 0x00 | 4 | `HeaderSize`。常に `0x0000004C`。ここが違えばシグネチャ不正 |
| 0x04 | 16 | `LinkCLSID`。`00021401-0000-0000-C000-000000000046` |
| 0x14 | 4 | `LinkFlags`。後続構造の有無と文字列の Unicode / ANSI を決める |
| 0x18 | 4 | `FileAttributes`。`0x10`（`FILE_ATTRIBUTE_DIRECTORY`）があればフォルダ |
| 0x1C | 8 | `CreationTime`（FILETIME）。**対象**の日時のスナップショット。0 は「値なし」 |
| 0x24 | 8 | `AccessTime`（同上） |
| 0x2C | 8 | `WriteTime`（同上） |
| 0x34 | 4 | `FileSize`。使わない |
| 0x38 | 4 | `IconIndex` |
| 0x3C | 4 | `ShowCommand`。使わない |
| 0x40 | 2 | `HotKey`。上位 8 bit が修飾キー（`SHIFT=0x01` / `CONTROL=0x02` / `ALT=0x04`）、下位 8 bit が仮想キーコード |
| 0x42 | 10 | `Reserved1`〜`Reserved3`。すべて 0 |

### `LinkInfo`

対象パスの出どころ。先頭 4 バイトが `LinkInfoSize`、次の 4 バイトが `LinkInfoHeaderSize`。
`LinkInfoHeaderSize` が **0x24 以上のときだけ** Unicode 版のオフセット 2 つが続く。
オフセットはすべて `LinkInfo` の先頭から数える。

**実物の Recent の `.lnk` は `LinkInfoHeaderSize = 0x1C`**、つまり Unicode 版オフセットを持たず、
対象パスを**システム既定のコードページ**（日本語環境なら CP932）で格納する。
`ShellLinkReader` に正しい ANSI エンコーディングを渡さないと、非 ASCII のパスが壊れる。
`Spellbook.Platform.Windows` から注入する必要があるのはこのため（`RealShellLinkTests` で検証している）。

| `LinkInfoFlags` | 対象パスの組み立て |
| --- | --- |
| `0x1` `VolumeIDAndLocalBasePath` | `LocalBasePath` + `CommonPathSuffix` |
| `0x2` `CommonNetworkRelativeLinkAndPathSuffix` | `CommonNetworkRelativeLink.NetName` + `\` + `CommonPathSuffix` |

`CommonNetworkRelativeLink` の `NetNameOffset` が **0x14 を超えるときだけ** Unicode 版の
`NetNameOffset` が存在する。

### `StringData`

先頭 2 バイトが `CountCharacters`、続いて文字列本体。
`LinkFlags` に立っているものだけが**この順で**並ぶため、1 つでも読み飛ばすと後続がずれる。

| `CountCharacters` の解釈 | |
| --- | --- |
| `IsUnicode` あり | 文字数。バイト数はその 2 倍。UTF-16LE |
| `IsUnicode` なし | バイト数として扱う。MS-SHLLINK の「文字数」は多バイト文字で一意に定まらず、実装上の通例に合わせている |

## ファイル一覧

### 実物・エクスプローラー製

対象の実体は `tests/data/targetfiles/` にある。検証は `RealShellLinkTests`。

| ファイル | 対象 |
| --- | --- |
| `Excel.xlsx.lnk` | `tests/data/targetfiles/Excel.xlsx` |
| `PowerPoint.pptx.lnk` | `tests/data/targetfiles/PowerPoint.pptx` |
| `Text.txt.lnk` | `tests/data/targetfiles/Text.txt` |
| `Word.docx.lnk` | `tests/data/targetfiles/Word.docx` |
| `Zip.zip.lnk` | `tests/data/targetfiles/Zip.zip` |

`LinkFlags` は `HasLinkTargetIDList | HasLinkInfo | HasRelativePath | IsUnicode`（`Zip.zip.lnk` 以外は
`HasWorkingDir` も立つ）。`RELATIVE_PATH` を持つため、`StringData` を順どおりに消費できているかの検証になる。

対象パスには生成した端末の絶対パスが埋まっている。テストは末尾 3 セグメント
（`tests\data\targetfiles\<対象名>`）で判定しているので、リポジトリの置き場所が変わっても通る。
別の場所で作り直した場合はこのファイル群を差し替えるだけでよい。

### 実物・スクリプト製

検証は `RealShellLinkTests`。すべて `LinkInfoHeaderSize = 0x1C`（ANSI の `LocalBasePath`）。

| ファイル | ねらい | 期待される解析結果 |
| --- | --- | --- |
| `real-local-file-ascii.lnk` | 実物の基本形。ASCII なのでエンコーディングに依存しない | `C:\SpellbookFixtures\Documents\report.txt` |
| `real-local-file-japanese.lnk` | ANSI コードページの注入が要ることの根拠 | `C:\SpellbookFixtures\Documents\議事録.docx` |
| `real-local-folder.lnk` | 実物でのフォルダ判定 | `C:\SpellbookFixtures\Documents\会議` / フォルダ |
| `real-with-metadata.lnk` | 実物での `StringData` の並び（コメント・作業フォルダー・引数・アイコン） | 引数 `--flag value` / アイコン索引 3 |

### 実物・エクスプローラー製（NAS 上の対象）

ネットワークドライブ（`N:`）に割り当てた NAS の共有上のファイルへのショートカット。
`LinkInfo` が `CommonNetworkRelativeLink` を持つ経路の唯一の実物。

| ファイル | 対象 |
| --- | --- |
| `NAS_Excel.xlsx.lnk` | 共有上の `TestData\Excel.xlsx` |
| `NAS_PowerPoint.pptx.lnk` | 共有上の `TestData\PowerPoint.pptx` |
| `NAS_Text.txt.lnk` | 共有上の `TestData\Text.txt` |
| `NAS_Word.docx.lnk` | 共有上の `TestData\Word.docx` |
| `NAS_Zip.zip.lnk` | 共有上の `TestData\Zip.zip` |

構造は次のとおり。`LocalBasePath` を持たないため、`CommonNetworkRelativeLink` を解析できないと
対象パスがまったく取れない。

| 項目 | 値 |
| --- | --- |
| `LinkInfoHeaderSize` | `0x1C`（Unicode 版オフセットなし） |
| `LinkInfoFlags` | `0x2`（`CommonNetworkRelativeLinkAndPathSuffix` のみ） |
| `CommonNetworkRelativeLinkFlags` | `0x3`（`ValidDevice` と `ValidNetType`） |
| `NetNameOffset` | `0x14`（この値のときは Unicode 版の `NetName` を持たない） |
| `DeviceName` | 割り当てたドライブレター |

**エクスプローラーは対象を `N:\TestData\...` の形で読み戻すが、Spellbook は
`NetName` + `CommonPathSuffix` の UNC 形式を採用する**。
ドライブレターの割り当ては端末ごとに違い、解除されると意味を失うため。

テストは NAS のホスト名に依存しないよう、UNC の形（`\\` で始まる）と末尾のセグメントで判定している。

到達できない UNC 先へのショートカットは、これらとは構造が異なる。`LinkInfo` 自体が作られず、
`LinkFlags` が `IsUnicode | HasExpString` になる。`ShellLinkReader` は `NoTargetPath` を返す。

### 合成（`ShellLinkBinaryBuilder` が生成）

検証は `ShellLinkReaderTests` と `ShellLinkFixtureTests`。

| ファイル | ねらい | 期待される解析結果 |
| --- | --- | --- |
| `local-file.lnk` | 標準的なローカルファイル。`LinkTargetIDList` を読み飛ばせるか | `C:\Users\taro\Documents\議事録.docx` / ファイル |
| `local-folder.lnk` | `FileAttributes` からフォルダを判定できるか | `C:\Users\taro\Documents\会議` / フォルダ |
| `unc-file.lnk` | `CommonNetworkRelativeLink` から UNC パスを組み立てられるか | `\\fileserver\keiri\2026\予算.xlsx` |
| `with-icon-location.lnk` | `ICON_LOCATION` と `IconIndex` を取れるか | アイコン元 `C:\Program Files\Tool\icons.dll` / 索引 3 |
| `partial-string-data.lnk` | `StringData` が飛び飛び（`RELATIVE_PATH` と `COMMAND_LINE_ARGUMENTS` のみ）でも後続がずれないか | 引数 `--only-arguments`、その他は空 |
| `ansi.lnk` | `IsUnicode` なし。Shift-JIS（CP932）で読めるか | `C:\データ\報告書.txt` / コメント「コメント」 |
| `with-hotkey.lnk` | `HotKey` を生値で保持できるか | `0x0641`（Ctrl + Alt + A） |
| `zero-timestamps.lnk` | ヘッダ日時 0 を `NULL` にできるか | 3 つの日時がすべて `null` |
| `no-link-info.lnk` | `LinkInfo` が無く対象パスを取り出せない場合 | `NoTargetPath` で失敗 |
| `invalid-signature.lnk` | CLSID を壊した場合 | `InvalidSignature` で失敗 |

日時を持つファイルの FILETIME は `2026-08-09T04:12:33.120Z` に固定している。
