Spellbook Lite（ランタイム非同梱版）
====================================

Spellbook の機能は通常版（同梱版）と同じです。違いは、Microsoft の Windows App Runtime を
同梱せず、PC に 1 つ入れてほかのアプリと共有する点だけです。使い方は README.txt を参照してください。
導入について README.txt とこの文書が食い違うときは、この文書に従ってください。

迷ったら通常版を選んでください。Lite 版が向くのは、Windows App Runtime がすでに入っている PC や、
配布物を小さくしたい場合です。.NET の導入はどちらの版でも不要です。


前提
----

  Windows 11
  Windows App Runtime 2.7.2 以降の 2.x（PC と同じ x64 または ARM64）


インストーラー版（Spellbook-Lite-Setup-v<版>-win-x64.exe）
----------------------------------------------------------

足りないときだけ、Windows App Runtime を Microsoft から取得し（約 120 MB）、内容を検証してから
導入します。取得にはインターネット接続が要ります。失敗したときは Spellbook を変更せずに終わります。

「すべてのユーザー用」に入れた場合、ほかのユーザーには次のサインインから Windows App Runtime が
使えるようになります。


ZIP 版（Spellbook-Lite-v<版>-win-x64.zip）
------------------------------------------

1. 次の場所から Windows App Runtime を取得して実行します。導入済みなら要りません。
     x64    https://aka.ms/windowsappsdk/2.7/2.7.2/windowsappruntimeinstall-x64.exe
     ARM64  https://aka.ms/windowsappsdk/2.7/2.7.2/windowsappruntimeinstall-arm64.exe
2. ZIP を展開し、Spellbook-Lite フォルダーの Spellbook.exe を実行します。

Windows App Runtime が無いまま起動すると、導入を促す画面が出て終了します。


版の切り替えと更新
------------------

- インストーラー版どうしなら、もう一方のインストーラーを実行すれば入れ替わります。
  設定と履歴は引き継がれます。
- ZIP 版では、別のフォルダーに展開してください。通常版のフォルダーへ上書きすると、
  古い DLL が残って正しく動かないことがあります。
- 差分更新版（Spellbook-Update-…）は通常版専用です。Lite 版には使えません。
  Lite 版の更新には、新しい Lite 版をそのまま使ってください。


アンインストール
----------------

Spellbook を消しても、Windows App Runtime は残します。ほかのアプリが使っている可能性があるためです。
