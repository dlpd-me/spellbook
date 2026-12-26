; Spellbook のインストーラー定義。
;
; 発行済みフォルダ（dotnet publish の出力）を入力に取り、1 アーキテクチャぶんの
; Setup.exe を 1 本作る。ZIP と同じ発行成果物を包むだけで、中身は変えない。
;
; 使い方（x64 の例）。SourceDir の既定値は CI と同じ artifacts/win-x64/Spellbook。
;
;   iscc /DAppVersion=0.1.13 /DArch=x64 installer\Spellbook.iss
;
; ランタイム非同梱版（Lite）は /DLite を足す。発行フォルダの既定値は artifacts/lite/win-x64/Spellbook-Lite。
; 同梱版から入れ替えたときに消すファイルを求めるため、同梱版の発行フォルダも要る（/DBundledDir）。
;
;   iscc /DAppVersion=0.1.13 /DArch=x64 /DLite installer\Spellbook.iss
;
; AppVersion は発行した Spellbook.exe の製品バージョン（git のタグから MinVer が決めた版）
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
  #error AppVersion を /DAppVersion=x.y.z で渡すこと（発行した Spellbook.exe の製品バージョンと合わせる）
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

#ifndef BundledDir
  #define BundledDir "..\artifacts\win-" + Arch + "\Spellbook"
#endif

#ifndef SourceDir
  #ifdef Lite
    #define SourceDir "..\artifacts\lite\win-" + Arch + "\Spellbook-Lite"
  #else
    #define SourceDir BundledDir
  #endif
#endif

#ifndef OutputDir
  #define OutputDir "..\artifacts"
#endif

#define AppName "Spellbook"
; 同梱版から Lite へ入れ替えるとき、同梱版の DLL をいったんこの名前に変える。
#define RetiredSuffix ".spellbook-old"
; 登録の値を覚えるときに、数値だったことを表す印。
#define NumberMark "<number>"
; Windows API の宣言に使う DLL。「関数名@DLL 名」と続けて書くとメールアドレスと紛らわしいので、分けて定義する。
#define Kernel32 "kernel32.dll stdcall"
#define AppGuid "8F3C1D6A-2B44-4E7A-9C15-6D0A7B2E9F31"

; アーキテクチャの取り違えは、動かないインストーラーを配ることに直結する。
; 実行ファイルが無い状態でのコンパイルもここで止める。
#if Arch == "x64"
  #define ArchIdentifier "x64os"
  #define ArchLabel "x64"
  #define RuntimeSha256 "868f590fb7c3d714f00de4131b2c2b7108147fe3f52e4c6cb00a343918305f4f"
#elif Arch == "arm64"
  #define ArchIdentifier "arm64"
  #define ArchLabel "ARM64"
  #define RuntimeSha256 "84bc06b877b72ff94cd3c8ab9b6864258cfc7d30a27989d47df712a27cd3d7d5"
#else
  #error Arch は x64 か arm64 のいずれか
#endif

; Lite が使う共有の Windows App Runtime。版は Directory.Packages.props の Microsoft.WindowsAppSDK と
; 同じにし、上げたら上の RuntimeSha256 も取り直す（値は winget の公開マニフェスト
; Microsoft.WindowsAppRuntime.2 の InstallerSha256）。食い違うとダウンロードの検証で止まる。
#define RuntimeVersion "2.7.2"
; 揃っているとみなす最低の版。試験用のインストーラーだけが /DRuntimeMinVersion で変え、
; 「導入は成功したのに足りない」「調べられない」を起こす。
#ifndef RuntimeMinVersion
  #define RuntimeMinVersion RuntimeVersion + ".0"
#endif
#define RuntimeMajorMinor Copy(RuntimeVersion, 1, RPos(".", RuntimeVersion) - 1)
#define RuntimeUrl "https://aka.ms/windowsappsdk/" + RuntimeMajorMinor + "/" + RuntimeVersion + "/windowsappruntimeinstall-" + Arch + ".exe"

#ifdef Lite
  #define EditionLabel ArchLabel + ", Lite"
  #define FilePrefix "Spellbook-Lite"
  #define RunCheck "; Check: SwitchSucceeded"
#else
  #define EditionLabel ArchLabel
  #define FilePrefix "Spellbook"
  #define RunCheck ""
#endif

#if !FileExists(SourcePath + SourceDir + "\Spellbook.exe")
  #error 発行フォルダに Spellbook.exe が無い。先に dotnet publish を実行すること
#endif

; Native AOT の発行物に Spellbook.dll は無い。あれば、前の発行の残りが混ざったフォルダを包もうとしている。
#if FileExists(SourcePath + SourceDir + "\Spellbook.dll")
  #error 発行フォルダに Spellbook.dll がある。フォルダを消してから dotnet publish をやり直すこと
#endif

; 同梱版と Lite の発行フォルダを取り違えると、起動しないインストーラーができる。
#ifdef Lite
  #if FileExists(SourcePath + SourceDir + "\Microsoft.ui.xaml.dll")
    #error Lite の発行フォルダに Windows App SDK の DLL がある。-p:SpellbookLite=true で発行し直すこと
  #endif
  #if !FileExists(SourcePath + BundledDir + "\Microsoft.ui.xaml.dll")
    #error 同梱版の発行フォルダが無い。入れ替えたときに消すファイルを求めるのに要る
  #endif
#else
  #if !FileExists(SourcePath + SourceDir + "\Microsoft.ui.xaml.dll")
    #error 発行フォルダに Windows App SDK の DLL が無い。Lite の発行物なら /DLite を付けること
  #endif
#endif

[Setup]
; AppId は x64 / ARM64、同梱版 / Lite で共通にする。1 台の PC に入るのは一方だけで、
; 共通にしておけば載せ替えが上書き更新になる。値は変更しない（変えると別アプリ扱いになる）。
AppId={{{#AppGuid}}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
VersionInfoVersion={#NumericVersion}
; 製品名は exe と同じく動作環境を付ける。
VersionInfoProductName={#AppName} ({#EditionLabel})
VersionInfoDescription={#AppName} セットアップ
; 発行元は Directory.Build.props の <Company> と同じサイト名。詳細タブの「会社名」にもこの値が出る。
AppPublisher=dlpd.me
; 詳細タブの「著作権」（VersionInfoCopyright の既定値）。Directory.Build.props の <Copyright> と同じ値。
AppCopyright=Copyright (c) 2026 dlpd.me

; 既定は「現在のユーザーのみ」で、管理者権限を要求しない。最初の画面で「すべてのユーザー」を選んだとき
; （または /ALLUSERS）だけ昇格する。{autopf} は前者で %LOCALAPPDATA%\Programs、後者で Program Files になる。
; 導入済みなら前回と同じ対象で更新し、この画面は出ない（UsePreviousPrivileges の既定値）。
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog commandline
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
; ファイル名に版を入れる。違う値を渡すと名前と中身の版が食い違う。
OutputBaseFilename={#FilePrefix}-Setup-v{#AppVersion}-win-{#Arch}
SetupIconFile=..\src\Spellbook.App\assets\spellbook.ico

; 発行フォルダは 1 アーキテクチャあたり約 100 MB ある。
; solid + lzma2/max で ZIP より縮む。
; 試験用のインストーラーは配らないので、/DFastBuild で圧縮を省ける。
#ifdef FastBuild
Compression=none
#else
Compression=lzma2/max
SolidCompression=yes
#endif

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
#ifdef Lite
; 導入前に取り出すので、圧縮の先頭に置く（後ろだと、そこまでの全体を展開することになる）。
Source: "Test-WindowsAppRuntime.ps1"; Flags: dontcopy
Source: "..\dist\README-Lite.txt"; DestDir: "{app}"; Flags: ignoreversion
#endif
; 同梱文書は dist/ を正とする（LICENSE だけはリポジトリ直下）。
; 発行フォルダ側に既にコピーされていてもそちらは除外し、二重登録にならないようにする。
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "\Spellbook.exe,\Spellbook.pri,README.txt,README-Lite.txt,THIRD-PARTY-NOTICES.txt,LICENSE.txt,WindowsAppSDK-LICENSE.txt,WindowsAppSDK-NOTICE.txt"; Flags: recursesubdirs createallsubdirs ignoreversion
Source: "..\dist\README.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
; インストール後も条件と通知を読めるように、同意画面と同じものを置く。
Source: "..\dist\WindowsAppSDK-LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\WindowsAppSDK-NOTICE.txt"; DestDir: "{app}"; Flags: ignoreversion
; 最後に置き換える。0.9.1 からの更新で中身が変わるのはこの 2 つだけなので、
; 強制終了や停電で控えから戻せなくても、ここに来るまでは旧版が動く。
Source: "{#SourceDir}\Spellbook.pri"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\Spellbook.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\Spellbook.exe"

[Registry]
; ログイン時起動の登録はアプリ側が持つ。インストーラーは作らない。
; ここに書くのは「アンインストール時に消す」ためだけ。dontcreatekey と
; ValueType: none により、インストール時には何も書かず、既存の値も消さない。
; これが無いと、フォルダを消したあとも Run の値が残って毎回のログインで
; 存在しない exe を起動しようとする。
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "{#AppName}"; Flags: dontcreatekey uninsdeletevalue; Check: not IsAdminInstallMode

[Run]
Filename: "{app}\Spellbook.exe"; Description: "{#AppName} を起動する"; Flags: nowait postinstall skipifsilent{#RunCheck}

[UninstallDelete]
; 入れ替えのときに改名し、使用中で消せなかった同梱版の DLL。
Type: files; Name: "{app}\*{#RetiredSuffix}"

; managed-files.txt の 1 行を、消す処理の 1 行にする。
; 今の発行物に同じ名前があれば、新版のファイルを消すことになるのでコンパイルを止める。
#define ListFile
#define ListLine
#define Found
#sub EmitRemoval
  #expr ListLine = Trim(FileRead(ListFile))
  #if Len(ListLine) > 0 && Copy(ListLine, 1, 1) != ";"
    #expr Found = FindFirst(SourcePath + SourceDir + "\" + ListLine, 0)
    #if Found
      #error managed-files.txt に、今の発行物にもあるファイルが載っている
    #endif
  RemoveManagedFile('{#ListLine}');
  #endif
#endsub

; removed-languages.txt の 1 行を、消す処理の 1 行にする。
; 今の発行物に同じ名前のフォルダーがあれば、新版のファイルを消すことになるのでコンパイルを止める。
#sub EmitLanguageRemoval
  #expr ListLine = Trim(FileRead(ListFile))
  #if Len(ListLine) > 0 && Copy(ListLine, 1, 1) != ";"
    #if DirExists(SourcePath + SourceDir + "\" + ListLine)
      #error removed-languages.txt に、今の発行物にもある言語が載っている
    #endif
  RemoveLanguage('{#ListLine}');
  #endif
#endsub

; 発行物のすべてのファイルを、控えの要否を見る処理の 1 行ずつにする。下位のフォルダもたどる。
; 中身のハッシュを埋め込むのは、旧版と同じファイルの控えを取らずに済ませるため。
#define ShippedRoot SourcePath + SourceDir + "\"
#dim ShippedDirs[500]
#define ShippedDirCount 1
#define ShippedDirIndex 0
#define ShippedHandle
#define ShippedMore
#define ShippedName
#expr ShippedDirs[0] = ""
#sub EmitBackupEntry
  #expr ShippedName = ShippedDirs[ShippedDirIndex] + FindGetFileName(ShippedHandle)
  #if DirExists(ShippedRoot + ShippedName)
    #if FindGetFileName(ShippedHandle) != "." && FindGetFileName(ShippedHandle) != ".."
      #expr ShippedDirs[ShippedDirCount] = ShippedName + "\", ShippedDirCount = ShippedDirCount + 1
    #endif
  #else
  BackupIfDifferent('{#ShippedName}', '{#GetSHA256OfFile(ShippedRoot + ShippedName)}');
  #endif
#endsub
#sub EmitBackupDir
  #for {ShippedHandle = ShippedMore = FindFirst(ShippedRoot + ShippedDirs[ShippedDirIndex] + "*", faAnyFile); ShippedMore; ShippedMore = FindNext(ShippedHandle)} EmitBackupEntry
  #if ShippedHandle
    #expr FindClose(ShippedHandle)
  #endif
#endsub

; Lite だけが使う。#sub の中身は無効な #ifdef の中でも展開されるので、分岐の外に置く。
; 同梱版にあって Lite に無いファイルを、消す対象の一覧の 1 行ずつにする。
; 同梱文書は発行フォルダの外から入れるので、発行フォルダに無くても消す対象にしない。
#define BundledRoot SourcePath + BundledDir + "\"
#define SharedDocuments "|README.txt|THIRD-PARTY-NOTICES.txt|LICENSE.txt|WindowsAppSDK-LICENSE.txt|WindowsAppSDK-NOTICE.txt|"
#dim BundledDirs[500]
#define BundledDirCount 1
#define BundledDirIndex 0
#define BundledHandle
#define BundledMore
#define BundledName
#expr BundledDirs[0] = ""
#sub EmitBundledEntry
  #expr BundledName = BundledDirs[BundledDirIndex] + FindGetFileName(BundledHandle)
  #if DirExists(BundledRoot + BundledName)
    #if FindGetFileName(BundledHandle) != "." && FindGetFileName(BundledHandle) != ".."
      #expr BundledDirs[BundledDirCount] = BundledName + "\", BundledDirCount = BundledDirCount + 1
    #endif
  #elif !FileExists(ShippedRoot + BundledName) && Pos("|" + BundledName + "|", SharedDocuments) == 0
  BundledFiles.Add('{#BundledName}');
  #endif
#endsub
#sub EmitBundledDir
  #for {BundledHandle = BundledMore = FindFirst(BundledRoot + BundledDirs[BundledDirIndex] + "*", faAnyFile); BundledMore; BundledMore = FindNext(BundledHandle)} EmitBundledEntry
  #if BundledHandle
    #expr FindClose(BundledHandle)
  #endif
#endsub
#sub EmitBundledDirRemoval
  #if !DirExists(ShippedRoot + BundledDirs[BundledDirIndex])
  BundledFolders.Add('{#BundledDirs[BundledDirIndex]}');
  #endif
#endsub

[Code]
const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{{#AppGuid}}_is1';
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  ProfileListKey = 'SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList';

var
  ManagedReleaseFound: Boolean;
  ExistingInstallOwned: Boolean;
  OldLanguagesFound: Boolean;
  BackupNames: TStringList;
  BackupFailed: Boolean;
  InstallCompleted: Boolean;
#ifdef Lite
  RuntimePage: TDownloadWizardPage;
  RuntimeChecked: Boolean;
  RuntimeState: Integer;
  BundledFiles: TStringList;
  BundledFolders: TStringList;
  SwitchFailed: Boolean;
  AddedNames: TStringList;
  RegisteredNames: TArrayOfString;
  RegisteredTexts: array of String;
  RegisteredNumbers: array of Cardinal;
#endif

function GetFileAttributes(FileName: String): DWORD;
external 'GetFileAttributesW@{#Kernel32}';

function IsReparsePoint(const Path: String): Boolean;
var
  Attributes: DWORD;
begin
  Attributes := GetFileAttributes(Path);
  { $FFFFFFFF は取得の失敗（無い）、$400 は FILE_ATTRIBUTE_REPARSE_POINT。 }
  Result := (Attributes <> $FFFFFFFF) and ((Attributes and $400) <> 0);
end;

{ 導入先自身か、そこから Name までのどこかの階層がリンク（ジャンクション・シンボリックリンク）なら真。
  リンクの先にあるのは、ほかのアプリのファイルかもしれない。 }
function HasReparsePoint(const Name: String): Boolean;
var
  Root, Path: String;
begin
  Root := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
  Result := IsReparsePoint(Root);
  Path := Root + '\' + Name;
  while not Result and (Length(Path) > Length(Root)) do
  begin
    Result := IsReparsePoint(Path);
    Path := RemoveBackslashUnlessRoot(ExtractFilePath(Path));
  end;
end;

{ 導入先が、登録された Spellbook そのものなら真。導入先に同じ名前のファイルがあるだけでは、
  ほかのアプリのものかもしれない。登録された場所と、旧版の本体・アンインストーラーの有無で判断する。
  コピーと登録の書き換えより前に呼ぶ。 }
function IsOwnInstallation: Boolean;
var
  Dir, Registered, Uninstaller: String;
begin
  Result := False;
  Dir := RemoveBackslashUnlessRoot(ExpandFileName(ExpandConstant('{app}')));
  if not RegQueryStringValue(HKEY_AUTO, UninstallKey, 'Inno Setup: App Path', Registered)
     or not RegQueryStringValue(HKEY_AUTO, UninstallKey, 'UninstallString', Uninstaller) then
    Exit;
  if (Registered = '') or (CompareText(RemoveBackslashUnlessRoot(ExpandFileName(Registered)), Dir) <> 0) then
    Exit;
  Uninstaller := RemoveQuotes(Uninstaller);
  Result := (CompareText(RemoveBackslashUnlessRoot(ExtractFileDir(Uninstaller)), Dir) = 0)
    and FileExists(Uninstaller) and FileExists(Dir + '\Spellbook.exe');
end;

{ 「現在のユーザーのみ」で導入しているユーザーの名前を、改行でつないで返す。
  HKEY_CURRENT_USER は見ない。標準ユーザーが別の管理者の資格情報で昇格すると、管理者のものになり、
  起動した本人の導入を見落とす。HKEY_USERS にはサインイン中の全員が並び、起動した本人も必ず入る。
  サインインしていないユーザーの分は、レジストリが読み込まれていないので調べない。 }
function PerUserInstallations: String;
var
  Users: TArrayOfString;
  I: Integer;
  Profile: String;
begin
  Result := '';
  if not RegGetSubkeyNames(HKEY_USERS, '', Users) then
    Exit;
  for I := 0 to GetArrayLength(Users) - 1 do
    if RegKeyExists(HKEY_USERS, Users[I] + '\' + UninstallKey) then
    begin
      if RegQueryStringValue(HKEY_LOCAL_MACHINE, ProfileListKey + '\' + Users[I], 'ProfileImagePath', Profile) then
        Profile := ExtractFileName(Profile)
      else
        Profile := Users[I];
      Result := Result + '  ' + Profile + #13#10;
    end;
end;

{ 対象の違う版が両方入ると、スタートメニューとアンインストールの項目が 2 つずつ並び、
  どちらを更新したのか分からなくなる。ALLUSERS や CURRENTUSER の指定でここへ来る。 }
function InitializeSetup: Boolean;
var
  Message, Users: String;
begin
  Message := '';
  if IsAdminInstallMode then
  begin
    Users := PerUserInstallations;
    if Users <> '' then
      Message := '次のユーザーが、自分だけを対象に Spellbook をインストールしています。' + #13#10 + #13#10
        + Users + #13#10
        + '「すべてのユーザー」を対象にするには、先にそのユーザーでアンインストールしてください。'
        + '設定と履歴は、削除の確認で「いいえ」を選ぶと引き継がれます。';
  end
  else if RegKeyExists(HKEY_LOCAL_MACHINE, UninstallKey) then
    Message := 'すべてのユーザーを対象に、Spellbook がインストールされています。' + #13#10 + #13#10
      + '「現在のユーザーのみ」へ変えるには、先にアンインストールしてください。';
  Result := Message = '';
  if not Result then
    SuppressibleMsgBox(Message, mbError, MB_OK, IDOK);
end;

#ifdef Lite
const
  RuntimePresent = 0;
  RuntimeMissing = 1;

procedure InitializeWizard;
begin
  RuntimePage := CreateDownloadPage('Windows App Runtime の準備',
    'Spellbook Lite に必要な Windows App Runtime {#RuntimeVersion} を Microsoft から取得しています。', nil);
end;

{ 共有のランタイムが揃っているかを調べる。Provision なら、その前に、導入済みのものをすべてのユーザー向けに用意する。
  0 = 揃っている、1 = 足りない、それ以外 = 調べられなかった。 }
function DetectRuntime(const Provision: Boolean): Integer;
var
  Arguments: String;
begin
  ExtractTemporaryFile('Test-WindowsAppRuntime.ps1');
  Arguments := '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "'
    + ExpandConstant('{tmp}\Test-WindowsAppRuntime.ps1') + '" -Arch {#Arch} -MinVersion {#RuntimeMinVersion}';
  if IsAdminInstallMode then
    Arguments := Arguments + ' -AllUsers';
  if Provision then
    Arguments := Arguments + ' -Provision';
  { 足りないものや調べられなかった理由は、スクリプトの出力としてログに残す。
    作業フォルダを省くと sysnative の下になる。64 ビットの PowerShell からは無いフォルダなので、
    Get-AppxProvisionedPackage が失敗する。 }
  if not ExecAndLogOutput(ExpandConstant('{sysnative}\WindowsPowerShell\v1.0\powershell.exe'), Arguments,
    ExpandConstant('{win}'), SW_HIDE, ewWaitUntilTerminated, Result, nil) then
    Result := -1;
  Log('Windows App Runtime の確認: ' + IntToStr(Result));
end;

function CurrentRuntimeState: Integer;
begin
  if not RuntimeChecked then
  begin
    RuntimeState := DetectRuntime(False);
    RuntimeChecked := True;
  end;
  Result := RuntimeState;
end;

function RuntimeGuidance(const Reason: String): String;
begin
  Result := Reason + #13#10 + #13#10
    + 'Spellbook は変更していません。次のどちらかを試してください。' + #13#10 + #13#10
    + '・次の場所から Windows App Runtime を取得して実行し、このインストーラーをやり直す' + #13#10
    + '  {#RuntimeUrl}' + #13#10
    + '・ランタイムの導入が要らない同梱版（Spellbook-Setup-v{#AppVersion}-win-{#Arch}.exe）を使う';
end;

{ 足りないときだけ Microsoft から取得し、SHA-256 を照合してから実行する。Spellbook のファイルを
  1 つも書き換えないうちに終えるので、失敗しても導入済みの版はそのまま使える。 }
function EnsureRuntime: String;
var
  Code, State: Integer;
begin
  Result := '';
  if CurrentRuntimeState = RuntimePresent then
    Exit;
  if CurrentRuntimeState <> RuntimeMissing then
  begin
    { 導入しても、揃ったことを確かめられない。 }
    RuntimeChecked := False;
    Result := RuntimeGuidance('Windows App Runtime が導入されているかを確認できませんでした。');
    Exit;
  end;

  { 自分だけで使っていた PC では、すでに導入済みのものを用意するだけで足りる。 }
  if IsAdminInstallMode then
  begin
    RuntimeState := DetectRuntime(True);
    if RuntimeState = RuntimePresent then
      Exit;
  end;

  RuntimePage.Clear;  RuntimePage.Add('{#RuntimeUrl}', 'WindowsAppRuntimeInstall.exe', '{#RuntimeSha256}');
  RuntimePage.Show;
  try
    try
      RuntimePage.Download;
    except
      Log('Windows App Runtime を取得できなかった: ' + GetExceptionMessage);
      if RuntimePage.AbortedByUser then
        Result := RuntimeGuidance('Windows App Runtime の取得を中止しました。')
      else
        Result := RuntimeGuidance('Windows App Runtime を取得できないか、内容を確認できませんでした。'
          + #13#10 + GetExceptionMessage);
      Exit;
    end;
    RuntimePage.SetText('Windows App Runtime を導入しています。', '');
    { 使用中のアプリを閉じる --force は付けない。 }
    if not Exec(ExpandConstant('{tmp}\WindowsAppRuntimeInstall.exe'), '--quiet', '',
      SW_HIDE, ewWaitUntilTerminated, Code) then
    begin
      Result := RuntimeGuidance('Windows App Runtime のインストーラーを起動できませんでした。'
        + #13#10 + SysErrorMessage(Code));
      Exit;
    end;
  finally
    RuntimePage.Hide;
  end;

  Log('Windows App Runtime のインストーラーの終了コード: ' + Format('0x%.8x', [Code]));
  State := DetectRuntime(IsAdminInstallMode);
  { 終了コードではなく、実際に揃ったかで決める。成功を返しても足りなければ Lite は起動しないので、
    導入済みの版を置き換えない。失敗を返しても、揃っていればよい。 }
  RuntimeState := State;
  if State = RuntimePresent then
    Exit;
  { 案内に従って導入した後の再試行では、調べ直す。 }
  RuntimeChecked := False;
  if State = RuntimeMissing then
    Result := RuntimeGuidance('Windows App Runtime を導入しましたが、必要なものが揃っていません（'
      + Format('0x%.8x', [Code]) + '）。')
  else
    Result := RuntimeGuidance('Windows App Runtime が揃ったことを確認できませんでした（'
      + Format('0x%.8x', [Code]) + '）。');
end;

function CreateFile(FileName: String; Access, ShareMode: DWORD; Security: Integer;
  Disposition, Flags: DWORD; Template: Integer): Integer;
  external 'CreateFileW@{#Kernel32}';
function CloseHandle(Handle: Integer): Boolean;
  external 'CloseHandle@{#Kernel32}';

{ 改名や削除ができるか。DELETE の権限で開いてみるだけで、ファイルは変えない。 }
function CanRemove(const Path: String): Boolean;
var
  Handle: Integer;
begin
  { DELETE、共有は読み書き削除のすべて、OPEN_EXISTING、FILE_FLAG_OPEN_REPARSE_POINT }
  Handle := CreateFile(Path, $00010000, 7, 0, 3, $00200000, 0);
  Result := Handle <> -1;
  if Result then
    CloseHandle(Handle);
end;

procedure ListBundledRuntime;
begin
  if BundledFiles <> nil then
    Exit;
  BundledFiles := TStringList.Create;
  BundledFolders := TStringList.Create;
#for {BundledDirIndex = 0; BundledDirIndex < BundledDirCount; BundledDirIndex++} EmitBundledDir
  { 深いフォルダから並べる。 }
#for {BundledDirIndex = BundledDirCount - 1; BundledDirIndex > 0; BundledDirIndex--} EmitBundledDirRemoval
end;

{ exe の隣に Windows App SDK の DLL が残ると、共有のランタイムより先に読み込まれ、版の違う DLL が混ざる。
  残さずに済むことを、何も書き換えないうちに確かめる。 }
function CheckBundledRuntime: String;
var
  I: Integer;
  Path: String;
begin
  Result := '';
  ListBundledRuntime;
  for I := 0 to BundledFiles.Count - 1 do
  begin
    Path := ExpandConstant('{app}\') + BundledFiles[I];
    if not FileExists(Path) then
      Continue;
    if not ExistingInstallOwned then
      Result := '選んだフォルダに、Spellbook のインストーラーが入れたものではない Windows App SDK のファイルがあります。'
        + '一緒に置くと Spellbook Lite が起動しないため、別のフォルダを選んでください。'
    else if HasReparsePoint(BundledFiles[I]) then
      Result := '導入先に、別の場所を指すリンクがあります。リンク先のファイルを消さないよう、入れ替えを中止しました。'
        + '先に Spellbook をアンインストールしてください。'
    else if not CanRemove(Path) then
      Result := '使用中のファイルがあるため、同梱版から入れ替えられません。'
        + 'Spellbook を終了するか PC を再起動して、もう一度実行してください。';
    if Result <> '' then
    begin
      Log('同梱版から入れ替えられない: ' + BundledFiles[I]);
      Result := Result + #13#10 + #13#10 + Path + #13#10 + #13#10 + 'Spellbook は変更していません。';
      Exit;
    end;
  end;
end;

{ 同梱版の DLL を片付ける。すべてを改名できてから消すので、途中で失敗しても元の名前へ戻せる。
  使用中で消せなくても、名前が変わっていれば読み込まれない。 }
function RetireBundledRuntime: Boolean;
var
  I: Integer;
  Path: String;
  Retired: TStringList;
begin
  Result := True;
  if not ExistingInstallOwned then
    Exit;
  Retired := TStringList.Create;
  try
    for I := 0 to BundledFiles.Count - 1 do
    begin
      Path := ExpandConstant('{app}\') + BundledFiles[I];
      if HasReparsePoint(BundledFiles[I]) then
        Result := not FileExists(Path)
      else
      begin
        { 前の入れ替えで消せなかったもの。 }
        DeleteFile(Path + '{#RetiredSuffix}');
        if FileExists(Path) then
        begin
          Result := RenameFile(Path, Path + '{#RetiredSuffix}');
          if Result then
            Retired.Add(Path);
        end;
      end;
      if not Result then
      begin
        Log('同梱版のファイルを片付けられなかった: ' + BundledFiles[I]);
        Break;
      end;
    end;
    for I := 0 to Retired.Count - 1 do
      if Result then
      begin
        if not DeleteFile(Retired[I] + '{#RetiredSuffix}') then
          Log('使用中のため、名前を変えて残した: ' + Retired[I]);
      end
      else if not RenameFile(Retired[I] + '{#RetiredSuffix}', Retired[I]) then
        Log('元の名前へ戻せなかった: ' + Retired[I]);
  finally
    Retired.Free;
  end;
  if Result then
    for I := 0 to BundledFolders.Count - 1 do
      { 空でなければ残る。リンクは、それ自体を消さない。 }
      if not HasReparsePoint(BundledFolders[I]) then
        RemoveDir(ExpandConstant('{app}\') + BundledFolders[I]);
end;

function SwitchSucceeded: Boolean;
begin
  Result := not SwitchFailed;
end;

{ 入れ替えに失敗して旧版へ戻したことを、呼び出し側にも伝える。Setup 自身は 8 までを使う。 }
function GetCustomSetupExitCode: Integer;
begin
  Result := 0;
  if SwitchFailed then
    Result := 20;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if (CurPageID = wpFinished) and SwitchFailed then
  begin
    WizardForm.FinishedHeadingLabel.Caption := 'Spellbook Lite へ入れ替えられませんでした';
    WizardForm.FinishedLabel.Caption := '元の版に戻しました。Spellbook を終了するか PC を再起動して、もう一度実行してください。';
  end;
end;
#endif
{ 更新では対象を選ぶ画面が出ないので、今の対象と変え方を、インストール直前の画面に出す。 }
function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo,
  MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
begin
  Result := '';
  if MemoDirInfo <> '' then
    Result := MemoDirInfo + NewLine + NewLine;
  Result := Result + '対象:' + NewLine + Space;
  if IsAdminInstallMode then
    Result := Result + 'すべてのユーザー'
  else
    Result := Result + '現在のユーザーのみ';
  if RegKeyExists(HKEY_AUTO, UninstallKey) then
    Result := Result + NewLine + Space + '（対象を変えるには、先にアンインストールしてください）';
#ifdef Lite
  Result := Result + NewLine + NewLine + 'Windows App Runtime {#RuntimeVersion}（ほかのアプリと共有）:' + NewLine + Space;
  if CurrentRuntimeState = RuntimePresent then
    Result := Result + '導入済み'
  else
    Result := Result + 'Microsoft から取得して導入します（約 120 MB）';
#endif
end;

{ 登録された版が、WinUI の言語リソースを全言語ぶん入れていた 0.9.2 までなら真。
  新版で導入したフォルダーは、もともとほかのアプリのものだったかもしれないので、
  その後の更新で、そのアプリの言語リソースを消さないために見る。 }
function IsFullLanguageRelease: Boolean;
var
  DisplayVersion: String;
  Current, LastFull: Int64;
begin
  Result := False;
  if not RegQueryStringValue(HKEY_AUTO, UninstallKey, 'DisplayVersion', DisplayVersion) then
    Exit;
  { 開発版（0.9.3-alpha.0.1 の形）は「-」より前で比べる。 }
  if Pos('-', DisplayVersion) > 0 then
    DisplayVersion := Copy(DisplayVersion, 1, Pos('-', DisplayVersion) - 1);
  if StrToVersion(DisplayVersion, Current) and StrToVersion('0.9.2', LastFull) then
    Result := ComparePackedVersion(Current, LastFull) <= 0;
end;

function BackupPath(const Index: Integer): String;
begin
  Result := ExpandConstant('{tmp}\previous-') + IntToStr(Index);
end;

function SameContent(const FileName, Sha256: String): Boolean;
begin
  try
    Result := CompareText(GetSHA256OfFile(FileName), Sha256) = 0;
  except
    { 読めなければ違うものとして扱い、控えの複製で成否を決める。 }
    Result := False;
  end;
end;

{ 上書きすると中身が変わるファイルの控えを取る。無いファイルと、同じ中身のファイルは要らない。 }
procedure BackupIfDifferent(const Name, NewSha256: String);
var
  Current: String;
begin
  Current := ExpandConstant('{app}\') + Name;
#ifdef Lite
  if not FileExists(Current) then
    AddedNames.Add(Name);
#endif
  if BackupFailed or not FileExists(Current) or SameContent(Current, NewSha256) then
    Exit;
  if FileCopy(Current, BackupPath(BackupNames.Count), False) then
    BackupNames.Add(Name)
  else
  begin
    Log('控えを取れなかった: ' + Name);
    BackupFailed := True;
  end;
end;

procedure BackupReplacedFiles;
begin
#for {ShippedDirIndex = 0; ShippedDirIndex < ShippedDirCount; ShippedDirIndex++} EmitBackupDir
  { 発行フォルダの外から入れる同梱文書。 }
#ifdef Lite
  BackupIfDifferent('README-Lite.txt', '{#GetSHA256OfFile(SourcePath + "..\dist\README-Lite.txt")}');
#endif
  BackupIfDifferent('README.txt', '{#GetSHA256OfFile(SourcePath + "..\dist\README.txt")}');
  BackupIfDifferent('THIRD-PARTY-NOTICES.txt', '{#GetSHA256OfFile(SourcePath + "..\dist\THIRD-PARTY-NOTICES.txt")}');
  BackupIfDifferent('LICENSE.txt', '{#GetSHA256OfFile(SourcePath + "..\LICENSE")}');
  BackupIfDifferent('WindowsAppSDK-LICENSE.txt', '{#GetSHA256OfFile(SourcePath + "..\dist\WindowsAppSDK-LICENSE.txt")}');
  BackupIfDifferent('WindowsAppSDK-NOTICE.txt', '{#GetSHA256OfFile(SourcePath + "..\dist\WindowsAppSDK-NOTICE.txt")}');
end;

#ifdef Lite
{ 「インストールされているアプリ」への登録を覚える。値は文字列と 32 ビットの数値だけ。 }
procedure RememberRegistration;
var
  I: Integer;
begin
  SetArrayLength(RegisteredNames, 0);
  if not RegGetValueNames(HKEY_AUTO, UninstallKey, RegisteredNames) then
    Exit;
  SetArrayLength(RegisteredTexts, GetArrayLength(RegisteredNames));
  SetArrayLength(RegisteredNumbers, GetArrayLength(RegisteredNames));
  for I := 0 to GetArrayLength(RegisteredNames) - 1 do
    if not RegQueryDWordValue(HKEY_AUTO, UninstallKey, RegisteredNames[I], RegisteredNumbers[I]) then
    begin
      RegisteredNumbers[I] := 0;
      if not RegQueryStringValue(HKEY_AUTO, UninstallKey, RegisteredNames[I], RegisteredTexts[I]) then
        RegisteredTexts[I] := '';
    end
    else
      RegisteredTexts[I] := '{#NumberMark}';
end;

{ 入れ替えに失敗したときは、登録はもう新しい版に書き換わっている。戻さないと、入っている版と食い違い、
  やり直したときに、旧版が残したファイルも見分けられない。 }
procedure RestoreRegistration;
var
  I, J: Integer;
  Current: TArrayOfString;
  Found: Boolean;
begin
  if GetArrayLength(RegisteredNames) = 0 then
    Exit;
  for I := 0 to GetArrayLength(RegisteredNames) - 1 do
    if RegisteredTexts[I] = '{#NumberMark}' then
      RegWriteDWordValue(HKEY_AUTO, UninstallKey, RegisteredNames[I], RegisteredNumbers[I])
    else
      RegWriteStringValue(HKEY_AUTO, UninstallKey, RegisteredNames[I], RegisteredTexts[I]);
  if not RegGetValueNames(HKEY_AUTO, UninstallKey, Current) then
    Exit;
  for I := 0 to GetArrayLength(Current) - 1 do
  begin
    Found := False;
    for J := 0 to GetArrayLength(RegisteredNames) - 1 do
      Found := Found or (CompareText(Current[I], RegisteredNames[J]) = 0);
    if not Found then
      RegDeleteValue(HKEY_AUTO, UninstallKey, Current[I]);
  end;
end;
#endif

{ 何も書き換えないうちに、旧版の有無を見て控えを取る。取れなければ更新を始めない。
  旧版によって中身の違うファイルは変わる（0.9.1 からは 2 つ、Windows App SDK の版が違う
  0.9.0 以前からは 300 近く）ので、対象は決め打ちにせず、その場で突き合わせる。 }
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  ExistingInstallOwned := IsOwnInstallation;
  OldLanguagesFound := ExistingInstallOwned and IsFullLanguageRelease;
#ifdef Lite
  RememberRegistration;
  if AddedNames = nil then
    AddedNames := TStringList.Create
  else
    AddedNames.Clear;
  Result := CheckBundledRuntime;
  if Result <> '' then
    Exit;
  Result := EnsureRuntime;
  if Result <> '' then
    Exit;
#endif
  ManagedReleaseFound := FileExists(ExpandConstant('{app}\Spellbook.dll'));
  BackupFailed := False;
  if BackupNames = nil then
    BackupNames := TStringList.Create
  else
    BackupNames.Clear;
  BackupReplacedFiles;
  if BackupFailed then
  begin
    BackupNames.Clear;
    Result := '更新前のファイルの控えを取れませんでした。ディスクの空きを確かめて、もう一度実行してください。';
    Exit;
  end;
  Log('更新前のファイルの控え: ' + IntToStr(BackupNames.Count) + ' 件');
end;

procedure RemoveManagedFile(const Name: String);
begin
  { 名前にはワイルドカードを含むものがある。フォルダは対象にしない。 }
  if not DelTree(ExpandConstant('{app}\') + Name, False, True, False) then
    Log('消せなかった: ' + Name);
end;

{ 0.9.1 までは .NET のランタイムとアセンブリを DLL のまま入れていた。Native AOT の版は使わないが、
  上書きの導入では消えずに残り、約 160 MB を占めるので、名指しで消す。
  InstallDelete の節は使わない。新しいファイルのコピーより前に消すので、
  更新が途中で止まると、旧版が DLL を失って起動できなくなる。 }
procedure RemoveManagedRelease;
begin
#for {ListFile = FileOpen(SourcePath + "managed-files.txt"); ListFile && !FileEof(ListFile); ""} EmitRemoval
#if !ListFile
  #error managed-files.txt を開けない
#endif
#expr FileClose(ListFile)
end;

procedure RemoveLanguageFile(const Name: String);
begin
  if FileExists(ExpandConstant('{app}\') + Name) and not HasReparsePoint(Name)
     and not DeleteFile(ExpandConstant('{app}\') + Name) then
    Log('消せなかった: ' + Name);
end;

{ 中の .mui だけを名指しで消す。RemoveDir は空のフォルダーしか消さないので、ほかのファイルがあれば残る。 }
procedure RemoveLanguage(const Name: String);
var
  Dir: String;
begin
  Dir := ExpandConstant('{app}\') + Name;
  if not DirExists(Dir) or HasReparsePoint(Name) then
    Exit;
  RemoveLanguageFile(Name + '\Microsoft.ui.xaml.dll.mui');
  RemoveLanguageFile(Name + '\Microsoft.UI.Xaml.Phone.dll.mui');
  if not RemoveDir(Dir) then
    Log('消せなかった: ' + Name);
end;

{ 0.9.2 までは WinUI の言語リソースを全言語ぶん入れていた。使わなくなった言語は、上書きの導入では残る。 }
procedure RemoveOldLanguages;
begin
#for {ListFile = FileOpen(SourcePath + "removed-languages.txt"); ListFile && !FileEof(ListFile); ""} EmitLanguageRemoval
#if !ListFile
  #error removed-languages.txt を開けない
#endif
#expr FileClose(ListFile)
end;

{ 控えを取ったファイルを、更新前の中身へ戻す。 }
procedure RestoreReplacedFiles;
var
  I, Failed: Integer;
  Current: String;
begin
  Failed := 0;
  for I := 0 to BackupNames.Count - 1 do
  begin
    Current := ExpandConstant('{app}\') + BackupNames[I];
    { まだ上書きしていなかったファイルには触らない。 }
    if SameContent(Current, GetSHA256OfFile(BackupPath(I))) then
      Continue;
    if not FileCopy(BackupPath(I), Current, False) then
    begin
      Log('更新前のファイルへ戻せなかった: ' + BackupNames[I]);
      Failed := Failed + 1;
    end;
  end;
  Log('更新前のファイルへ戻した。戻せなかったもの: ' + IntToStr(Failed) + ' 件');
  if Failed > 0 then
    SuppressibleMsgBox('更新を取り消しましたが、元に戻せないファイルがありました。'
      + 'Spellbook が起動しないときは、このインストーラーをもう一度実行してください。',
      mbError, MB_OK, IDOK);
end;

procedure CurStepChanged(CurStep: TSetupStep);
#ifdef Lite
var
  I: Integer;
#endif
begin
  { ここまで来たら、すべてのファイルを置き終えていて、取り消しも効かない。 }
  if CurStep = ssPostInstall then
  begin
    InstallCompleted := True;
#ifdef Lite
    { 元の版へ戻すかもしれないので、旧版のファイルを消すより先に決める。 }
    SwitchFailed := not RetireBundledRuntime;
    if SwitchFailed then
    begin
      RestoreReplacedFiles;
      { 元の版には無かったファイル。 }
      for I := 0 to AddedNames.Count - 1 do
        if not HasReparsePoint(AddedNames[I]) and not DeleteFile(ExpandConstant('{app}\') + AddedNames[I]) then
          Log('消せなかった: ' + AddedNames[I]);
      RestoreRegistration;
      SuppressibleMsgBox('使用中のファイルがあり、Spellbook Lite へ入れ替えられませんでした。元の版に戻しました。'
        + #13#10 + #13#10 + 'Spellbook を終了するか PC を再起動して、もう一度実行してください。', mbError, MB_OK, IDOK);
      Exit;
    end;
#else
    { Lite から入れ替えたときに残る、Lite だけの説明。 }
    if ExistingInstallOwned and not HasReparsePoint('README-Lite.txt') then
      DeleteFile(ExpandConstant('{app}\README-Lite.txt'));
#endif
    if ManagedReleaseFound then
      RemoveManagedRelease;
    if OldLanguagesFound then
      RemoveOldLanguages;
  end;
end;

{ 取り消しやコピーの失敗では、Setup は新しく置いたファイルを消すが、上書きしたファイルは戻さない。 }
procedure DeinitializeSetup;
begin
  if not InstallCompleted and (BackupNames <> nil) then
    RestoreReplacedFiles;
end;

{ ログイン時起動の登録は利用者ごとにある。「すべてのユーザー」では、ログイン中の利用者のうち、
  この導入先を指すものだけを消す。ログインしていない利用者のものは、レジストリが読み込まれて
  いないので消せない（残っても、存在しない exe を指すだけで何も起動しない）。 }
procedure RemoveRunValues;
var
  Users: TArrayOfString;
  I: Integer;
  Value: String;
begin
  if not RegGetSubkeyNames(HKEY_USERS, '', Users) then
    Exit;
  for I := 0 to GetArrayLength(Users) - 1 do
    if RegQueryStringValue(HKEY_USERS, Users[I] + '\' + RunKey, '{#AppName}', Value)
       and (Pos(Lowercase(ExpandConstant('{app}\Spellbook.exe')), Lowercase(Value)) > 0) then
      RegDeleteValue(HKEY_USERS, Users[I] + '\' + RunKey, '{#AppName}');
end;

{ 設定と DB は %LOCALAPPDATA%\Spellbook\ にあり、インストール先の外にある。
  黙って消すと履歴まで失われるため、既定は「残す」で確認する。 }
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  if CurUninstallStep <> usPostUninstall then
    Exit;

  if IsAdminInstallMode then
  begin
    { 昇格した利用者が、使っている本人とは限らない。設定と履歴には触らず、消し方は README で案内する。 }
    RemoveRunValues;
    Exit;
  end;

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
