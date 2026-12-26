#Requires -Version 7
<#
.SYNOPSIS
  ランタイム非同梱版（Lite）のインストーラーを実際に動かして確かめる。

.DESCRIPTION
  Windows App Runtime が揃っていない状態から始め、起動しないこと、取得に失敗したときに何も変えないこと、
  取得と導入、同梱版との入れ替え、入れ替えられないときに元の版を保つこと、
  アンインストール後にランタイムが残ることを確かめる。
  **実行した PC へ本物の AppId で導入して消し、hosts ファイルを一時的に書き換え、Windows App Runtime を
  入れたままにする**ので、GitHub が用意する使い捨てのランナーだけで動く。管理者として動いていることが前提。

.PARAMETER LiteSetup
  Lite のインストーラー（Spellbook-Lite-Setup-v{版}-win-{arch}.exe）。実行する PC と同じアーキテクチャのもの。
.PARAMETER BundledSetup
  同じ版の同梱版のインストーラー（Spellbook-Setup-v{版}-win-{arch}.exe）。
.PARAMETER ShortageSetup
  /DRuntimeMinVersion に、まだ無い版（2.7.60000.0）を渡して作った Lite のインストーラー。
  公式のインストーラーが成功しても「足りない」と判定する。
.PARAMETER UnknownSetup
  /DRuntimeMinVersion に、解釈できない版（2.0）を渡して作った Lite のインストーラー。必ず「調べられない」と判定する。
.PARAMETER ManagedSetup
  公開済みの 0.9.1 のインストーラー。.NET の DLL を同梱していた最後の版で、入れ替えに失敗したときに元へ戻ることを確かめる。
.PARAMETER LiteDir
  Lite の発行フォルダ（Spellbook-Lite）。
.PARAMETER LiteZip
  Lite の ZIP。
#>
param(
    [Parameter(Mandatory)] [string] $LiteSetup,
    [Parameter(Mandatory)] [string] $BundledSetup,
    [Parameter(Mandatory)] [string] $LiteDir,
    [Parameter(Mandatory)] [string] $LiteZip,
    [Parameter(Mandatory)] [string] $ShortageSetup,
    [Parameter(Mandatory)] [string] $UnknownSetup,
    [Parameter(Mandatory)] [string] $ManagedSetup,
    [Parameter(Mandatory)] [ValidateSet('x64', 'arm64')] [string] $Arch
)

$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'GitHub が用意する使い捨てのランナー以外では実行しない（導入済みの Spellbook を上書きし、消してしまうため）'
}

$LiteSetup = (Resolve-Path $LiteSetup).Path
$BundledSetup = (Resolve-Path $BundledSetup).Path
$LiteDir = (Resolve-Path $LiteDir).Path
$LiteZip = (Resolve-Path $LiteZip).Path
$ShortageSetup = (Resolve-Path $ShortageSetup).Path
$UnknownSetup = (Resolve-Path $UnknownSetup).Path
$ManagedSetup = (Resolve-Path $ManagedSetup).Path
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$app = "$env:LOCALAPPDATA\Programs\Spellbook"
$appAll = "$env:ProgramFiles\Spellbook"
$uninstall = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{8F3C1D6A-2B44-4E7A-9C15-6D0A7B2E9F31}_is1'
$work = Join-Path $env:RUNNER_TEMP "lite-$([guid]::NewGuid().ToString('N'))"
New-Item $work -ItemType Directory | Out-Null

function Assert([bool] $Condition, [string] $What) {
    if (-not $Condition) { throw "確認に失敗: $What" }
    Write-Host "  合格: $What"
}

$script:run = 0
function Invoke-Setup([string] $Path, [string[]] $Mode) {
    $script:run++
    $script:log = Join-Path $work "$script:run.log"
    $process = Start-Process $Path -PassThru -ArgumentList (@('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=`"$script:log`"") + $Mode)
    if (-not $process.WaitForExit(600000)) { $process.Kill($true); throw "終わらない: $Path $Mode" }
    Get-Content $script:log | Select-String 'Runtime|missing: |provision|error: |消せなかった|控え|同梱版|片付け|使用中|戻' | ForEach-Object { Write-Host "    $($_.Line)" }
    $process.ExitCode
}

function Get-LogText { Get-Content $script:log -Raw }

# Windows PowerShell で動かす（インストーラーと同じ条件）。
function Get-RuntimeState {
    $output = & "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive `
        -ExecutionPolicy Bypass -File "$repo\installer\Test-WindowsAppRuntime.ps1" -Arch $Arch -MinVersion $runtimeVersion
    Write-Host "    ランタイム: $output"
    $script:runtimeOutput = "$output"
    $LASTEXITCODE
}

# Bootstrap を抜けてアプリ本体まで進むと、単一起動のミューテックスができる。
# 導入を促す画面で止まっているだけのプロセスを「起動した」と数えないために、これで見分ける。
function Test-AppStarts([string] $Exe) {
    $process = Start-Process $Exe -PassThru
    try {
        foreach ($i in 1..20) {
            Start-Sleep -Seconds 1
            if ($process.HasExited) { return $false }
            $mutex = $null
            if ([Threading.Mutex]::TryOpenExisting('Local\Spellbook.SingleInstance', [ref]$mutex)) {
                $mutex.Dispose()
                Start-Sleep -Seconds 5
                return -not $process.HasExited
            }
        }
        return $false
    }
    finally {
        if (-not $process.HasExited) { $process.Kill($true); [void]$process.WaitForExit(30000) }
    }
}

function Get-Hashes([string] $Dir) {
    @(Get-ChildItem $Dir -Recurse -File | Where-Object Name -notlike 'unins*' | Sort-Object FullName |
        ForEach-Object { "$($_.FullName.Substring($Dir.Length)) $((Get-FileHash $_.FullName).Hash)" }) -join "`n"
}

function Get-Registration {
    $key = Get-Item "HKCU:\$uninstall"
    @($key.GetValueNames() | Sort-Object | ForEach-Object { "$_ $($key.GetValueKind($_)) $($key.GetValue($_))" }) -join "`n"
}

# 導入の前からあったフォルダ（-KeepsDir）は、空でも残るのが正しい。
function Invoke-Uninstall([string] $Dir, [string] $Key, [switch] $KeepsDir) {
    [void](Start-Process (Join-Path $Dir 'unins000.exe') -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -PassThru).WaitForExit(300000)
    # アンインストーラーは自分の写しを起動して先に終わり、登録を消した後にフォルダを消す。両方を待つ。
    foreach ($i in 1..60) { if (-not (Test-Path $Key) -and -not (Get-ChildItem $Dir -Recurse -File -ErrorAction Ignore) -and ($KeepsDir -or -not (Test-Path $Dir))) { break }; Start-Sleep -Seconds 1 }
    if (Test-Path $Dir) { Get-ChildItem $Dir -Recurse -Force | ForEach-Object { Write-Host "    残り: $($_.FullName)" } }
    Assert (-not (Test-Path $Key)) 'アンインストールの登録が消える'
    Assert (-not (Get-ChildItem $Dir -Recurse -File -ErrorAction Ignore)) '導入したファイルが残らない'
    if (-not $KeepsDir) { Assert (-not (Test-Path $Dir)) '導入先が消える' }
}

$iss = Get-Content "$repo\installer\Spellbook.iss" -Raw
if ($iss -notmatch '#define RuntimeVersion "([\d.]+)"') { throw 'Spellbook.iss から RuntimeVersion を読めない' }
$runtimeVersion = "$($Matches[1]).0"

# 導入済みの Spellbook や、使っている設定と履歴があれば、最初の導入より前に止める。
$data = "$env:LOCALAPPDATA\Spellbook"
$wow = $uninstall -replace '^Software\\', 'Software\WOW6432Node\'
$existing = @(
    @($app, $appAll, $data, "HKLM:\$uninstall", "HKLM:\$wow") | Where-Object { Test-Path $_ }
    Get-ChildItem Registry::HKEY_USERS -ErrorAction Ignore |
        ForEach-Object { "Registry::$($_.Name)\$uninstall"; "Registry::$($_.Name)\$wow" } | Where-Object { Test-Path $_ }
    Get-Process Spellbook -ErrorAction Ignore | ForEach-Object { "実行中の Spellbook（$($_.Id)）" }
)
if ($existing) { throw "Spellbook が導入済みなので実行しない（何も変えていない）:`n$($existing -join "`n")" }

Write-Host "== $((Get-CimInstance Win32_OperatingSystem).Caption)（$Arch）"

# 入れ替えを断り、導入済みの版にも、指定した場所にも触らないことを確かめる。
function Assert-Refused([string] $Setup, [string[]] $Mode, [string] $Reason, [string] $What, [string] $Dir = $app) {
    $kept = Get-Hashes $Dir
    Assert ((Invoke-Setup $Setup $Mode) -ne 0) "$What、導入しない"
    Assert ((Get-LogText).Contains($Reason)) "理由を案内する（$Reason）"
    Assert ((Get-Hashes $Dir) -eq $kept) '1 ファイルも変わらない'
}

# 標準ユーザーを一時的に作り、その人として Lite を導入する。公式のインストーラーも昇格せずに動く。
function Test-StandardUser {
    $name = "sblite-$([guid]::NewGuid().ToString('N').Substring(0, 12))"
    $shared = Join-Path $env:PUBLIC $name
    $password = ConvertTo-SecureString "Aa1!$([guid]::NewGuid().ToString('N'))" -AsPlainText -Force
    $sid = $null
    try {
        $sid = (New-LocalUser $name -Password $password).SID.Value
        Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $name -ErrorAction Ignore
        New-Item (Join-Path $shared 'temp') -ItemType Directory -Force | Out-Null
        Copy-Item $LiteSetup (Join-Path $shared 'setup.exe')
        icacls $shared /grant "*${sid}:(OI)(CI)M" /T /Q | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "共有フォルダの権限を付けられない（icacls $LASTEXITCODE）" }
        $credential = [pscredential]::new("$env:COMPUTERNAME\$name", $password)
        $cmd = "$env:SystemRoot\System32\cmd.exe"
        # 1 回目のログオンでプロファイルを作り、その場所を環境変数として渡す（呼び出し元の管理者のものが渡るため）。
        [void](Start-Process $cmd -ArgumentList '/c exit' -Credential $credential -LoadUserProfile -WorkingDirectory $shared -PassThru).WaitForExit(60000)
        $home1 = (Get-ItemProperty "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$sid").ProfileImagePath
        $log = Join-Path $shared 'setup.log'
        Set-Content (Join-Path $shared 'install.cmd') -Encoding ascii -Value @(
            '@echo off'
            "set USERPROFILE=$home1"
            "set LOCALAPPDATA=$home1\AppData\Local"
            "set APPDATA=$home1\AppData\Roaming"
            "set USERNAME=$name"
            "set TEMP=$shared\temp"
            "set TMP=$shared\temp"
            "`"$shared\setup.exe`" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CURRENTUSER `"/LOG=$log`""
            'exit /b %ERRORLEVEL%'
        )
        $process = Start-Process $cmd -ArgumentList "/c `"$shared\install.cmd`"" -Credential $credential -LoadUserProfile -WorkingDirectory $shared -PassThru
        [void]$process.Handle
        if (-not $process.WaitForExit(600000)) { $process.Kill($true); throw '標準ユーザーの導入が終わらない' }
        Get-Content $log | Select-String 'Runtime|missing|error|ok$' | ForEach-Object { Write-Host "    $($_.Line)" }
        Assert ($process.ExitCode -eq 0) '標準ユーザーが、昇格せずにランタイムを取得して導入できる'
        Assert ((Get-Content $log -Raw).Contains('終了コード: 0x00000000')) '公式のインストーラーが昇格なしで成功する'
        Assert (Test-Path "$home1\AppData\Local\Programs\Spellbook\Spellbook.exe") '導入先が標準ユーザー自身のフォルダになる'
    }
    finally {
        if ($sid) {
            Get-CimInstance Win32_UserProfile -Filter "SID='$sid'" -ErrorAction Ignore | Remove-CimInstance -ErrorAction Ignore
            Remove-LocalUser -SID $sid -ErrorAction Ignore
        }
        Remove-Item $shared -Recurse -Force -ErrorAction Ignore
    }
}

Write-Host '== ランタイムが無い状態'
Assert ((Get-RuntimeState) -eq 1) 'ランタイムが足りないと判定する'
# フレームワークだけは入っているランナーがある。Windows 11 では、それだけで起動することがある。
if ($script:runtimeOutput -match 'Framework') {
    Assert (-not (Test-AppStarts (Join-Path $LiteDir 'Spellbook.exe'))) 'Lite はアプリ本体まで進まない'
}
else { Write-Host '  省略: フレームワークが入っているので、起動しないことは確かめられない' }

Write-Host '== ほかのアプリのフォルダを選んだとき'
$other = Join-Path $work 'other app'
New-Item "$other\ja-JP" -ItemType Directory | Out-Null
'Microsoft.ui.xaml.dll', 'ja-JP\Microsoft.ui.xaml.dll.mui', 'README-Lite.txt' | ForEach-Object { Set-Content "$other\$_" "other $_" }
Assert-Refused $LiteSetup @('/CURRENTUSER', "/DIR=`"$other`"") '別のフォルダを選んで' '同じ名前の DLL がある場所には' $other
Assert (-not (Test-Path "HKCU:\$uninstall")) '断ったときに何も登録しない'
Remove-Item "$other\*" -Recurse -Exclude 'README-Lite.txt'
Assert ((Invoke-Setup $BundledSetup @('/CURRENTUSER', "/DIR=`"$other`"")) -eq 0) '同梱版を、README-Lite.txt がある場所へ導入できる'
Assert ((Get-Content "$other\README-Lite.txt") -eq 'other README-Lite.txt') 'ほかのアプリの README-Lite.txt は残る'
Remove-Item "$other\README-Lite.txt"
Invoke-Uninstall $other "HKCU:\$uninstall" -KeepsDir

Write-Host '== 標準ユーザー'
Test-StandardUser
Assert ((Get-RuntimeState) -eq 1) 'ほかのユーザーには、まだランタイムが無い'

Write-Host '== 同梱版から入れ替えられないとき'
Assert ((Invoke-Setup $BundledSetup '/CURRENTUSER') -eq 0) '同梱版を導入できる'
Assert (Test-AppStarts "$app\Spellbook.exe") '同梱版は起動する'

New-Item "$other\ja-JP" -ItemType Directory -Force | Out-Null
Set-Content "$other\Microsoft.ui.xaml.dll" 'other'
Assert-Refused $LiteSetup @('/CURRENTUSER', "/DIR=`"$other`"") '別のフォルダを選んで' '登録と違う場所には' $other

Move-Item "$app\Spellbook.exe" "$work\Spellbook.exe"
Assert-Refused $LiteSetup '/CURRENTUSER' '別のフォルダを選んで' '本体の無い場所には'
Move-Item "$work\Spellbook.exe" "$app\Spellbook.exe"

$linked = Get-ChildItem $app -Directory | Where-Object { -not (Test-Path (Join-Path $LiteDir $_.Name)) } | Select-Object -First 1
$outside = Join-Path $work 'outside'
Move-Item $linked.FullName $outside
New-Item $linked.FullName -ItemType Junction -Target $outside | Out-Null
$outsideBefore = Get-Hashes $outside
Assert ($outsideBefore.Length -gt 0) "リンク先にファイルがある（$($linked.Name)）"
Assert-Refused $LiteSetup '/CURRENTUSER' '別の場所を指すリンク' 'フォルダがリンクのとき'
Assert ((Get-Hashes $outside) -eq $outsideBefore) 'リンク先のファイルは残る'
[IO.Directory]::Delete($linked.FullName)
Move-Item $outside $linked.FullName

$lock = [IO.File]::Open("$app\Microsoft.ui.xaml.dll", 'Open', 'Read', 'Read')
try { Assert-Refused $LiteSetup '/CURRENTUSER' '使用中のファイルがある' '使用中の DLL があるとき' }
finally { $lock.Dispose() }
Assert (Test-AppStarts "$app\Spellbook.exe") '断った後も同梱版が起動する'
Write-Host '== ランタイムを取得できないとき'
$before = Get-Hashes $app
$hosts = "$env:SystemRoot\System32\drivers\etc\hosts"
$original = [IO.File]::ReadAllBytes($hosts)
try {
    [IO.File]::AppendAllText($hosts, "`r`n127.0.0.1 aka.ms`r`n")
    Clear-DnsClientCache
    Assert ((Invoke-Setup $LiteSetup '/CURRENTUSER') -ne 0) '取得に失敗したら導入しない'
    Assert ((Get-LogText).Contains('Spellbook は変更していません')) '次にすることを案内する'
    Assert ((Get-Hashes $app) -eq $before) '導入済みの同梱版は 1 ファイルも変わらない'
}
finally {
    [IO.File]::WriteAllBytes($hosts, $original)
    Clear-DnsClientCache
}

Write-Host '== 同梱版から Lite へ'
Set-Content "$app\user-file.dll" 'keep'
Assert ((Invoke-Setup $LiteSetup '/CURRENTUSER') -eq 0) 'ランタイムを取得して導入できる'
Assert ((Get-LogText).Contains('Windows App Runtime のインストーラーの終了コード: 0x00000000')) '公式のインストーラーが成功する'
Assert ((Get-RuntimeState) -eq 0) 'ランタイムが揃う'
Assert ((Get-Content "$app\user-file.dll") -eq 'keep') '利用者が置いたファイルは残る'
Remove-Item "$app\user-file.dll"
$extra = @(Compare-Object (Get-ChildItem $LiteDir -Recurse -File -Name) (Get-ChildItem $app -Recurse -File -Name | Where-Object { $_ -notlike 'unins*' }))
if ($extra) { $extra | Out-String | Write-Host }
Assert ($extra.Count -eq 0) '導入先が Lite の発行物と同じ構成になる（同梱版の DLL が残らない）'
$extraDirs = @(Compare-Object @(Get-ChildItem $LiteDir -Recurse -Directory -Name) @(Get-ChildItem $app -Recurse -Directory -Name))
if ($extraDirs) { $extraDirs | Out-String | Write-Host }
Assert ($extraDirs.Count -eq 0) '空になったフォルダも残らない'
Assert (Test-AppStarts "$app\Spellbook.exe") 'Lite が起動する'

Write-Host '== Lite の更新と、同梱版への切り替え'
Assert ((Invoke-Setup $LiteSetup '/CURRENTUSER') -eq 0) 'Lite を重ねて導入できる'
Assert (-not (Get-LogText).Contains('インストーラーの終了コード')) 'ランタイムがあれば取得しない'
Assert ((Invoke-Setup $BundledSetup '/CURRENTUSER') -eq 0) '同梱版へ戻せる'
Assert ((Get-Hashes $app) -eq $before) '同梱版だけを入れたときと全ファイルが一致する'
Assert (Test-AppStarts "$app\Spellbook.exe") '戻した同梱版が起動する'

Write-Host '== ランタイムが揃ったことを確かめられないとき'
Assert-Refused $ShortageSetup '/CURRENTUSER' '必要なものが揃っていません' '公式のインストーラーが成功しても足りないとき'
Assert ((Get-LogText).Contains('終了コード: 0x00000000')) '公式のインストーラーは成功を返している'
Assert-Refused $UnknownSetup '/CURRENTUSER' '導入されているかを確認できませんでした' '調べられないとき'

Write-Host '== 入れ替えの途中で片付けられなくなったとき'
# 改名先と同じ名前のフォルダがあると、事前の確認は通り、コピーの後の改名だけが失敗する。
$blocker = "$app\Microsoft.ui.xaml.dll.spellbook-old"
New-Item $blocker -ItemType Directory | Out-Null
# 0.9.1 以前が残す .NET のファイルと、0.9.2 以前が残す言語リソースがある状態にする。
$old = 'Spellbook.dll', 'Microsoft.CSharp.dll', 'af-ZA\Microsoft.ui.xaml.dll.mui', 'af-ZA\Microsoft.UI.Xaml.Phone.dll.mui'
New-Item "$app\af-ZA" -ItemType Directory -Force | Out-Null
$old | ForEach-Object { Set-Content "$app\$_" 'old' }
Set-ItemProperty "HKCU:\$uninstall" DisplayVersion '0.9.1'
$registered = Get-Registration
$before = Get-Hashes $app
Assert ((Invoke-Setup $LiteSetup '/CURRENTUSER') -eq 20) '成功扱いにしない'
Assert ((Get-Hashes $app) -eq $before) '元の同梱版へ全ファイルが戻る'
Assert ((Get-Registration) -eq $registered) '登録も元に戻る'
Assert (Test-AppStarts "$app\Spellbook.exe") '戻した同梱版が起動する'
[IO.Directory]::Delete($blocker)

Write-Host '== ほかのプロセスが DLL を読み込んだままのとき'
$ready = Join-Path $work 'loaded'
$load = @"
`$type = Add-Type -PassThru -Name Loader -MemberDefinition '[DllImport("kernel32", CharSet = CharSet.Unicode)] public static extern System.IntPtr LoadLibraryEx(string name, System.IntPtr file, uint flags);'
if (`$type::LoadLibraryEx('$app\Microsoft.ui.xaml.dll', [IntPtr]::Zero, 1) -ne [IntPtr]::Zero) { Set-Content '$ready' 1 }
Start-Sleep -Seconds 900
"@
$holder = Start-Process pwsh -PassThru -ArgumentList '-NoProfile', '-EncodedCommand', ([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($load)))
try {
    foreach ($i in 1..60) { if (Test-Path $ready) { break }; Start-Sleep -Seconds 1 }
    Assert (Test-Path $ready) 'DLL を読み込んだ'
    Assert ((Invoke-Setup $LiteSetup '/CURRENTUSER') -eq 0) 'もう一度 Lite にする'
    Assert (-not ($old | Where-Object { Test-Path "$app\$_" }) -and -not (Test-Path "$app\af-ZA")) '旧版が残したファイルも消える'
    Assert (-not (Test-Path "$app\Microsoft.ui.xaml.dll")) '元の名前の DLL は残らない'
    Assert (Test-Path $blocker) '消せない DLL は、読み込まれない名前で残る'
    Assert (Test-AppStarts "$app\Spellbook.exe") 'Lite が起動する'
}
finally { $holder.Kill($true); [void]$holder.WaitForExit(30000) }
Assert ((Invoke-Setup $LiteSetup '/CURRENTUSER') -eq 0) '次の更新は成功する'
Assert (-not (Test-Path $blocker)) '残っていた DLL が消える'

Write-Host '== アンインストール'
Invoke-Uninstall $app "HKCU:\$uninstall"
Assert ((Get-RuntimeState) -eq 0) '共有のランタイムは残る'

Write-Host '== .NET の DLL を同梱していた版（0.9.1）から Lite へ'
foreach ($retry in $false, $true) {
    Assert ((Invoke-Setup $ManagedSetup '/CURRENTUSER') -eq 0) '0.9.1 を導入できる'
    Assert ((Test-Path "$app\Spellbook.dll") -and (Get-ItemPropertyValue "HKCU:\$uninstall" DisplayVersion) -eq '0.9.1') '.NET の DLL を同梱した 0.9.1 が入っている'
    $before = Get-Hashes $app
    $registered = Get-Registration
    New-Item $blocker -ItemType Directory | Out-Null
    Assert ((Invoke-Setup $LiteSetup '/CURRENTUSER') -eq 20) '途中で失敗したら、成功扱いにしない'
    [IO.Directory]::Delete($blocker)
    $after = Get-Hashes $app
    if ($after -ne $before) { Compare-Object ($before -split "`n") ($after -split "`n") | Out-String | Write-Host }
    Assert ($after -eq $before) '0.9.1 の全ファイルが戻り、Lite のファイルは残らない'
    Assert ((Get-Registration) -eq $registered) '登録も 0.9.1 に戻る'
    Assert (Test-AppStarts "$app\Spellbook.exe") '戻した 0.9.1 が起動する'
    if ($retry) {
        Assert ((Invoke-Setup $LiteSetup '/CURRENTUSER') -eq 0) 'やり直すと Lite になる'
        $extra = @(Compare-Object (Get-ChildItem $LiteDir -Recurse -File -Name) (Get-ChildItem $app -Recurse -File -Name | Where-Object { $_ -notlike 'unins*' }))
        if ($extra) { $extra | Out-String | Write-Host }
        Assert ($extra.Count -eq 0) '0.9.1 のファイルが残らず、Lite の発行物と同じ構成になる'
        Assert (Test-AppStarts "$app\Spellbook.exe") 'Lite が起動する'
    }
    Invoke-Uninstall $app "HKCU:\$uninstall"
}

Write-Host '== すべてのユーザー'
# 昇格せずにランタイムを入れた PC と同じく、本人には導入済みで、全ユーザー向けの用意だけが無い状態にする。
$state = & "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -Command {
    $ProgressPreference = 'SilentlyContinue'
    function Get-Provisioned { @(Get-AppxProvisionedPackage -Online | Where-Object DisplayName -like '*WinAppRuntime*') }
    Get-Provisioned | ForEach-Object { [void](Remove-AppxProvisionedPackage -Online -PackageName $_.PackageName) }
    "残り $((Get-Provisioned).Count)"
}
Assert ("$state" -eq '残り 0') '全ユーザー向けの用意を外した'
Assert ((Get-RuntimeState) -eq 0) '本人にはランタイムが導入済み'
Assert ((Invoke-Setup $LiteSetup '/ALLUSERS') -eq 0) 'Lite をすべてのユーザー向けに導入できる'
Assert ((Get-LogText).Contains('provisioned: MicrosoftCorporationII.WinAppRuntime.Main')) '本人に導入済みのランタイムを、全ユーザー向けに用意する'
Assert (-not (Get-LogText).Contains('インストーラーの終了コード')) '用意だけで足りれば取得しない'
Assert ((Invoke-Setup $LiteSetup '/ALLUSERS') -eq 0) 'もう一度導入できる'
Assert (-not (Get-LogText).Contains('インストーラーの終了コード')) '全ユーザー向けに用意済みなら取得しない'
Assert (Test-AppStarts "$appAll\Spellbook.exe") '起動する'
Invoke-Uninstall $appAll "HKLM:\$uninstall"
Assert ((Get-RuntimeState) -eq 0) '共有のランタイムは残る'

Write-Host '== 差分更新版を取り違えないこと'
$expanded = Join-Path $work 'zip'
Expand-Archive $LiteZip $expanded
Assert (((Get-ChildItem $expanded).Name -join ',') -eq 'Spellbook-Lite') 'ZIP の中のフォルダが同梱版（Spellbook）と違う'
Assert (Test-AppStarts "$expanded\Spellbook-Lite\Spellbook.exe") '展開した Lite が起動する'
$refused = $false
try { & "$PSScriptRoot\New-UpdatePackage.ps1" -PreviousZip $LiteZip -PublishDir $LiteDir -OutputZip (Join-Path $work 'update.zip') }
catch { $refused = $true }
Assert $refused 'Lite からは差分更新版を作れない'

# 起動の確認でできた設定と履歴。始める前に無かったことは確かめてある。
if (Test-Path $data) { Remove-Item $data -Recurse -Force }

Write-Host 'Lite の確認はすべて合格'
