; Spellbook のインストーラー定義。
;
; 発行済みフォルダ（dotnet publish の出力）を入力に取り、1 アーキテクチャぶんの
; Setup.exe を 1 本作る。ZIP と同じ発行成果物を包むだけで、中身は変えない。
;
; 使い方（x64 の例）。SourceDir の既定値は CI と同じ artifacts/win-x64/Spellbook。
;
;   iscc /DAppVersion=0.1.13 /DArch=x64 installer\Spellbook.iss
;
; AppVersion は発行した Spellbook.dll の製品バージョン（git のタグから MinVer が決めた版）
; を渡す。CI もそこから読む。
;
; Inno Setup 6.3 以降が要る。arm64 のアーキテクチャ識別子と x64os の名称が
; 6.3 で入ったため、6.2 以前ではコンパイルできない。
;
; 版の判定はここで行う。ISCC.exe はバージョン情報を持たず（FileVersion は 0.0.0.0）、
; 実行時の表示にも版が出ないため、呼び出し側では確認できない。

#if Ver < 0x06030000
  #error Inno Setup 6.3 以降が必要（arm64 / x64os の識別子を使うため）
#endif

#ifndef AppVersion
  #error AppVersion を /DAppVersion=x.y.z で渡すこと（発行した Spellbook.dll の製品バージョンと合わせる）
#endif

; VersionInfoVersion は数字 4 つまでしか受け付けない。タグの無いコミットの開発版
; （0.1.13-alpha.0.3 の形）は「-」より前の 0.1.13 だけを入れる。
; 表示用の AppVersion は完全な版のまま。
#if Pos("-", AppVersion) > 0
  #define NumericVersion Copy(AppVersion, 1, Pos("-", AppVersion) - 1)
#else
  #define NumericVersion AppVersion
#endif

#ifndef Arch
  #define Arch "x64"
#endif

#ifndef SourceDir
  #define SourceDir "..\artifacts\win-" + Arch + "\Spellbook"
#endif

#ifndef OutputDir
  #define OutputDir "..\artifacts"
#endif

#define AppName "Spellbook"

; アーキテクチャの取り違えは、動かないインストーラーを配ることに直結する。
; 実行ファイルが無い状態でのコンパイルもここで止める。
#if Arch == "x64"
  #define ArchIdentifier "x64os"
  #define ArchLabel "x64"
#elif Arch == "arm64"
  #define ArchIdentifier "arm64"
  #define ArchLabel "ARM64"
#else
  #error Arch は x64 か arm64 のいずれか
#endif

#if !FileExists(SourcePath + SourceDir + "\Spellbook.exe")
  #error 発行フォルダに Spellbook.exe が無い。先に dotnet publish を実行すること
#endif

[Setup]
; AppId は x64 / ARM64 で共通にする。1 台の PC に入るのは一方だけで、
; 共通にしておけば載せ替えが上書き更新になる。値は変更しない（変えると別アプリ扱いになる）。
AppId={{8F3C1D6A-2B44-4E7A-9C15-6D0A7B2E9F31}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
VersionInfoVersion={#NumericVersion}
; 製品名は exe と同じく動作環境を付ける。
VersionInfoProductName={#AppName} ({#ArchLabel})
VersionInfoDescription={#AppName} セットアップ
; 発行元は Directory.Build.props の <Company> と同じサイト名。詳細タブの「会社名」にもこの値が出る。
AppPublisher=dlpd.me
; 詳細タブの「著作権」（VersionInfoCopyright の既定値）。Directory.Build.props の <Copyright> と同じ値。
AppCopyright=Copyright (c) 2026 dlpd.me

; 管理者権限を要求しない。lowest のとき {autopf} は
; %LOCALAPPDATA%\Programs へ解決される。
PrivilegesRequired=lowest
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
AllowNoIcons=yes

ArchitecturesAllowed={#ArchIdentifier}
ArchitecturesInstallIn64BitMode={#ArchIdentifier}
MinVersion=10.0.22000

; 常駐中に上書きすると使用中の DLL を置き換えられない。
; アプリの単一起動ガードと同じ名前を見て、終了を促す（SingleInstanceGuard.MutexName）。
; インストールとアンインストールの両方で効く。
AppMutex=Local\Spellbook.SingleInstance
SetupMutex={#AppName}.Setup

Uninstallable=yes
UninstallDisplayName={#AppName}
UninstallDisplayIcon={app}\Spellbook.exe

OutputDir={#OutputDir}
; ファイル名に版を入れる。AppVersion は Directory.Build.props の
; <Version> と同じ値を渡すこと。違う値を渡すと名前と中身の版が食い違う。
OutputBaseFilename={#AppName}-Setup-v{#AppVersion}-win-{#Arch}
SetupIconFile=..\src\Spellbook.App\assets\spellbook.ico

; 発行フォルダは 1 アーキテクチャあたり約 260〜290 MB ある。
; solid + lzma2/max で ZIP と同程度まで縮む。そのぶんコンパイルは数分かかる。
Compression=lzma2/max
SolidCompression=yes

; Inno Setup 7 の SetupArchitecture=x64（64 ビットの Setup 本体）は使わない。
; 実測で 69.07 MB → 69.77 MB と**増える**だけだった。
; このスクリプトは 6.3 以降と 7 系のどちらでもそのままコンパイルできる。
WizardStyle=modern

; 同梱する Windows App SDK の使用許諾条件（Microsoft の原文と、適用対象を分ける日本語の前置き）を
; 同意画面に出す。同意しないと先へ進めない。Spellbook 本体の MIT（LICENSE）は
; 同意を求めるライセンスではないので、ここには出さない。
; /SILENT・/VERYSILENT ではこの画面が出ない。通常のインストールだけが同意を経る。
LicenseFile=..\dist\WindowsAppSDK-LICENSE.txt

[Languages]
Name: "japanese"; MessagesFile: "compiler:Languages\Japanese.isl"

[Files]
; 同梱文書は dist/ を正とする（LICENSE だけはリポジトリ直下）。
; 発行フォルダ側に既にコピーされていてもそちらは除外し、二重登録にならないようにする。
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "README.txt,THIRD-PARTY-NOTICES.txt,LICENSE.txt,WindowsAppSDK-LICENSE.txt,WindowsAppSDK-NOTICE.txt"; Flags: recursesubdirs createallsubdirs ignoreversion
Source: "..\dist\README.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
; インストール後も条件と通知を読めるように、同意画面と同じものを置く。
Source: "..\dist\WindowsAppSDK-LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\WindowsAppSDK-NOTICE.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\Spellbook.exe"

[Registry]
; ログイン時起動の登録はアプリ側が持つ。インストーラーは作らない。
; ここに書くのは「アンインストール時に消す」ためだけ。dontcreatekey と
; ValueType: none により、インストール時には何も書かず、既存の値も消さない。
; これが無いと、フォルダを消したあとも Run の値が残って毎回のログインで
; 存在しない exe を起動しようとする。
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "{#AppName}"; Flags: dontcreatekey uninsdeletevalue

[Run]
Filename: "{app}\Spellbook.exe"; Description: "{#AppName} を起動する"; Flags: nowait postinstall skipifsilent

[Code]
{ 設定と DB は %LOCALAPPDATA%\Spellbook\ にあり、インストール先の外にある。
  黙って消すと履歴まで失われるため、既定は「残す」で確認する。 }
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  if CurUninstallStep <> usPostUninstall then
    Exit;

  if UninstallSilent then
    Exit;

  DataDir := ExpandConstant('{localappdata}\{#AppName}');
  if not DirExists(DataDir) then
    Exit;

  if MsgBox('設定と履歴も削除しますか？' + #13#10 + #13#10
            + DataDir + #13#10 + #13#10
            + '「いいえ」を選ぶと残ります。次に導入したときに引き継がれます。',
            mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
    DelTree(DataDir, True, True, True);
end;
