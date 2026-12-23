; Spellbook のインストーラー定義。
;
; 発行済みフォルダ（dotnet publish の出力）を入力に取り、1 アーキテクチャぶんの
; Setup.exe を 1 本作る。ZIP と同じ発行成果物を包むだけで、中身は変えない。
;
; 使い方（x64 の例）。SourceDir の既定値は CI と同じ artifacts/win-x64/Spellbook。
;
;   iscc /DAppVersion=0.1.13 /DArch=x64 installer\Spellbook.iss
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

#ifndef SourceDir
  #define SourceDir "..\artifacts\win-" + Arch + "\Spellbook"
#endif

#ifndef OutputDir
  #define OutputDir "..\artifacts"
#endif

#define AppName "Spellbook"
#define AppGuid "8F3C1D6A-2B44-4E7A-9C15-6D0A7B2E9F31"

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

; Native AOT の発行物に Spellbook.dll は無い。あれば、前の発行の残りが混ざったフォルダを包もうとしている。
#if FileExists(SourcePath + SourceDir + "\Spellbook.dll")
  #error 発行フォルダに Spellbook.dll がある。フォルダを消してから dotnet publish をやり直すこと
#endif

[Setup]
; AppId は x64 / ARM64 で共通にする。1 台の PC に入るのは一方だけで、
; 共通にしておけば載せ替えが上書き更新になる。値は変更しない（変えると別アプリ扱いになる）。
AppId={{{#AppGuid}}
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
OutputBaseFilename={#AppName}-Setup-v{#AppVersion}-win-{#Arch}
SetupIconFile=..\src\Spellbook.App\assets\spellbook.ico

; 発行フォルダは 1 アーキテクチャあたり約 100 MB ある。
; solid + lzma2/max で ZIP より縮む。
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
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "\Spellbook.exe,\Spellbook.pri,README.txt,THIRD-PARTY-NOTICES.txt,LICENSE.txt,WindowsAppSDK-LICENSE.txt,WindowsAppSDK-NOTICE.txt"; Flags: recursesubdirs createallsubdirs ignoreversion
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
Filename: "{app}\Spellbook.exe"; Description: "{#AppName} を起動する"; Flags: nowait postinstall skipifsilent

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

[Code]
const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{{#AppGuid}}_is1';
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  ProfileListKey = 'SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList';

var
  ManagedReleaseFound: Boolean;
  BackupNames: TStringList;
  BackupFailed: Boolean;
  InstallCompleted: Boolean;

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
  BackupIfDifferent('README.txt', '{#GetSHA256OfFile(SourcePath + "..\dist\README.txt")}');
  BackupIfDifferent('THIRD-PARTY-NOTICES.txt', '{#GetSHA256OfFile(SourcePath + "..\dist\THIRD-PARTY-NOTICES.txt")}');
  BackupIfDifferent('LICENSE.txt', '{#GetSHA256OfFile(SourcePath + "..\LICENSE")}');
  BackupIfDifferent('WindowsAppSDK-LICENSE.txt', '{#GetSHA256OfFile(SourcePath + "..\dist\WindowsAppSDK-LICENSE.txt")}');
  BackupIfDifferent('WindowsAppSDK-NOTICE.txt', '{#GetSHA256OfFile(SourcePath + "..\dist\WindowsAppSDK-NOTICE.txt")}');
end;

{ 何も書き換えないうちに、旧版の有無を見て控えを取る。取れなければ更新を始めない。
  旧版によって中身の違うファイルは変わる（0.9.1 からは 2 つ、Windows App SDK の版が違う
  0.9.0 以前からは 300 近く）ので、対象は決め打ちにせず、その場で突き合わせる。 }
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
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

procedure CurStepChanged(CurStep: TSetupStep);
begin
  { ここまで来たら、すべてのファイルを置き終えていて、取り消しも効かない。 }
  if CurStep = ssPostInstall then
  begin
    InstallCompleted := True;
    if ManagedReleaseFound then
      RemoveManagedRelease;
  end;
end;

{ 取り消しやコピーの失敗では、Setup は新しく置いたファイルを消すが、上書きしたファイルは戻さない。 }
procedure DeinitializeSetup;
var
  I, Failed: Integer;
  Current: String;
begin
  if InstallCompleted or (BackupNames = nil) then
    Exit;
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
