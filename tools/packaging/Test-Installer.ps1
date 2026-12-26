#Requires -Version 7
<#
.SYNOPSIS
  インストーラーを実際に動かし、「すべてのユーザー」と「現在のユーザーのみ」の両方を確かめる。

.DESCRIPTION
  それぞれの対象で、導入先・登録先・起動・対象の取り違えの拒否・アンインストールを確かめる。
  **実行した PC へ本物の AppId で導入して消す**ので、GitHub が用意する使い捨てのランナーだけで動く。
  管理者として動いていることが前提。Spellbook が導入済みなら、何も変えずに止まる。
  標準ユーザーを一時的に作り、その人の「現在のユーザーのみ」の導入を、別の管理者として動く
  「すべてのユーザー」のインストーラーが見つけることも確かめる（別の資格情報で昇格したときと同じ状態）。

.PARAMETER Setup
  インストーラー（Spellbook-Setup-v{版}-win-{arch}.exe）。実行する PC と同じアーキテクチャのもの。
#>
param([Parameter(Mandatory)] [string] $Setup)

$ErrorActionPreference = 'Stop'

if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'GitHub が用意する使い捨てのランナー以外では実行しない（導入済みの Spellbook を上書きし、消してしまうため）'
}

$Setup = (Resolve-Path $Setup).Path
$uninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{8F3C1D6A-2B44-4E7A-9C15-6D0A7B2E9F31}_is1'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

function Assert([bool] $Condition, [string] $What) {
    if (-not $Condition) { throw "確認に失敗: $What" }
    Write-Host "  合格: $What"
}

function Invoke-Setup([string] $Path, [string[]] $Arguments) {
    $process = Start-Process $Path -ArgumentList (@('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART') + $Arguments) -PassThru
    if (-not $process.WaitForExit(300000)) { $process.Kill($true); throw "終わらない: $Path $Arguments" }
    $process.ExitCode
}

function New-TestPassword { ConvertTo-SecureString "Aa1!$([guid]::NewGuid().ToString('N'))" -AsPlainText -Force }

# 標準ユーザー $name を作って自分用に導入し、別の管理者の /ALLUSERS が断ることを確かめる。
# 後始末では、ここで作れたもの（$sid・$created が入ったもの）だけを消す。同じ名前がすでにあれば、作れずに止まる。
function Test-OtherUserInstallation([string] $name, [string] $shared) {
    $password = New-TestPassword
    $holder = $null
    $sid = $null
    $created = $false
    try {
        $sid = (New-LocalUser $name -Password $password).SID.Value
        # 組み込みの Users グループ。名前は言語で変わるので SID で指す。
        Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $name -ErrorAction Ignore
        $credential = [pscredential]::new("$env:COMPUTERNAME\$name", $password)
        New-Item $shared -ItemType Directory | Out-Null
        $created = $true
        $userSetup = Copy-Item $Setup $shared -PassThru
        $userTemp = Join-Path $shared 'temp'
        New-Item $userTemp -ItemType Directory | Out-Null
        icacls $shared /grant "*${sid}:(OI)(CI)M" /T /Q | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "共有フォルダの権限を付けられない（icacls $LASTEXITCODE）" }
        # このユーザーのレジストリを読み込んだままにする（サインイン中と同じ状態）。
        $holder = Start-Process "$env:SystemRoot\System32\cmd.exe" -ArgumentList '/c ping -n 900 127.0.0.1 >nul' `
            -Credential $credential -LoadUserProfile -WorkingDirectory $shared -PassThru

        # 環境変数は、呼び出し元の管理者のものが渡る。USERPROFILE が違うと、導入先のフォルダを求める段階で失敗する。
        $userProfile = (Get-ItemProperty "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$sid").ProfileImagePath
        $userLog = Join-Path $shared 'setup.log'
        $command = Join-Path $shared 'install.cmd'
        Set-Content $command -Encoding ascii -Value @(
            '@echo off'
            "set USERPROFILE=$userProfile"
            "set LOCALAPPDATA=$userProfile\AppData\Local"
            "set APPDATA=$userProfile\AppData\Roaming"
            "set USERNAME=$name"
            "set TEMP=$userTemp"
            "set TMP=$userTemp"
            "`"$($userSetup.FullName)`" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CURRENTUSER `"/LOG=$userLog`""
            'exit /b %ERRORLEVEL%'
        )
        $process = Start-Process "$env:SystemRoot\System32\cmd.exe" -ArgumentList "/c `"$command`"" `
            -Credential $credential -LoadUserProfile -WorkingDirectory $shared -PassThru
        [void]$process.Handle
        if (-not $process.WaitForExit(300000)) { $process.Kill($true); throw '標準ユーザーの導入が終わらない' }
        if ($process.ExitCode -ne 0) {
            Get-Content $userLog -Tail 30 -ErrorAction Ignore | Write-Host
            throw "標準ユーザーの導入が失敗（終了コード $($process.ExitCode)）"
        }

        $userKey = "Registry::HKEY_USERS\$sid\$uninstallKey"
        Assert (Test-Path $userKey) '標準ユーザーが自分用に導入できる'
        Assert (Test-Path "$userProfile\AppData\Local\Programs\Spellbook\Spellbook.exe") '導入先が標準ユーザー自身のフォルダになる'
        Assert (-not (Test-Path "HKCU:\$uninstallKey")) '管理者の HKCU には登録が無い'

        $log = Join-Path $env:RUNNER_TEMP 'other-user.log'
        Assert ((Invoke-Setup $Setup @('/ALLUSERS', "/LOG=`"$log`"")) -ne 0) '別の管理者の /ALLUSERS では重ねて導入できない'
        Assert ((Get-Content $log -Raw).Contains($name)) '断る理由に、導入しているユーザーの名前が出る'
        Assert (-not (Test-Path "HKLM:\$uninstallKey") -and -not (Test-Path "$env:ProgramFiles\Spellbook")) '断ったときに何も導入しない'
        Assert (Test-Path $userKey) '標準ユーザーの導入は残る'
    }
    finally {
        if ($holder -and -not $holder.HasExited) { $holder.Kill($true); [void]$holder.WaitForExit(30000) }
        if ($sid) {
            Get-CimInstance Win32_UserProfile -Filter "SID='$sid'" -ErrorAction Ignore | Remove-CimInstance -ErrorAction Ignore
            Remove-LocalUser -SID $sid -ErrorAction Ignore
        }
        if ($created) { Remove-Item $shared -Recurse -Force -ErrorAction Ignore }
    }
}

$modes = @(
    @{ Name = 'すべてのユーザー'; Switch = '/ALLUSERS'; Other = '/CURRENTUSER'
       Dir = "$env:ProgramFiles\Spellbook"; Key = "HKLM:\$uninstallKey"; OtherKey = "HKCU:\$uninstallKey"
       Menu = "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\Spellbook.lnk" }
    @{ Name = '現在のユーザーのみ'; Switch = '/CURRENTUSER'; Other = '/ALLUSERS'
       Dir = "$env:LOCALAPPDATA\Programs\Spellbook"; Key = "HKCU:\$uninstallKey"; OtherKey = "HKLM:\$uninstallKey"
       Menu = "$env:APPDATA\Microsoft\Windows\Start Menu\Programs\Spellbook.lnk" }
)

# 導入済みの Spellbook を上書きして消さないよう、最初の導入より前に止める。
$data = "$env:LOCALAPPDATA\Spellbook"
$existing = @(
    $modes | ForEach-Object { $_.Dir; $_.Key; $_.Menu } | Where-Object { Test-Path $_ }
    Get-ChildItem Registry::HKEY_USERS -ErrorAction Ignore |
        ForEach-Object { "Registry::$($_.Name)\$uninstallKey" } | Where-Object { Test-Path $_ }
    if ($null -ne (Get-ItemProperty $runKey -Name Spellbook -ErrorAction Ignore)) { "$runKey の Spellbook" }
    if (Test-Path $data) { $data }
)
if ($existing) { throw "Spellbook が導入済みなので実行しない（何も変えていない）:`n$($existing -join "`n")" }

foreach ($mode in $modes) {
    Write-Host "== $($mode.Name)"
    $exe = Join-Path $mode.Dir 'Spellbook.exe'

    Assert ((Invoke-Setup $Setup $mode.Switch) -eq 0) '導入できる'
    Assert (Test-Path $exe) "導入先が $($mode.Dir)"
    Assert ((Test-Path $mode.Key) -and -not (Test-Path $mode.OtherKey)) 'アンインストールの登録先が対象と合う'
    Assert (Test-Path $mode.Menu) 'スタートメニューの項目がある'

    $app = Start-Process $exe -PassThru
    Start-Sleep -Seconds 15
    Assert (-not $app.HasExited) '起動して動き続ける'
    $app.Kill()
    $app.WaitForExit()

    Assert ((Invoke-Setup $Setup $mode.Other) -ne 0) "$($mode.Other) では重ねて導入できない"
    Assert (-not (Test-Path $mode.OtherKey)) '断ったときに何も登録しない'
    Assert ((Invoke-Setup $Setup @()) -eq 0) '指定なしの更新は、前回と同じ対象になる'
    Assert (-not (Test-Path $mode.OtherKey)) '更新で対象が変わらない'

    # アプリが設定画面から登録する値と同じ形。
    New-Item $runKey -Force | Out-Null
    Set-ItemProperty $runKey -Name Spellbook -Value "`"$exe`""

    # アンインストーラーは自分の写しを起動して先に終わることがあるので、消えるまで待つ。
    [void](Invoke-Setup (Join-Path $mode.Dir 'unins000.exe') @())
    foreach ($i in 1..60) { if (-not (Test-Path $mode.Key) -and -not (Test-Path $mode.Dir)) { break }; Start-Sleep -Seconds 1 }
    Assert (-not (Test-Path $mode.Dir)) '導入先が消える'
    Assert (-not (Test-Path $mode.Key)) 'アンインストールの登録が消える'
    Assert (-not (Test-Path $mode.Menu)) 'スタートメニューの項目が消える'
    Assert ($null -eq (Get-ItemProperty $runKey -Name Spellbook -ErrorAction Ignore)) 'ログイン時起動の登録が消える'
}

$suffix = [guid]::NewGuid().ToString('N').Substring(0, 12)
$name = "sbtest-$suffix"
$shared = Join-Path $env:PUBLIC "spellbook-test-$suffix"

Write-Host '== 標準ユーザーが導入済みのとき、別の管理者の「すべてのユーザー」'
Test-OtherUserInstallation $name $shared
Assert (-not (Get-LocalUser $name -ErrorAction Ignore) -and -not (Test-Path $shared)) '作ったユーザーとフォルダを消す'

Write-Host '== 同じ名前のユーザーやフォルダがすでにあるとき'
$existingUser = $null
$existingDir = "$shared-existing"
$existingFile = Join-Path $existingDir 'keep.txt'
try {
    $existingUser = New-LocalUser "sbkeep-$suffix" -Password (New-TestPassword)
    $failed = $false
    try { Test-OtherUserInstallation $existingUser.Name $shared } catch { $failed = $true; Write-Host "  止まった理由: $_" }
    Assert $failed '同じ名前のユーザーがあれば止まる'
    Assert ((Get-LocalUser -SID $existingUser.SID -ErrorAction Ignore).Name -eq $existingUser.Name) '前からあるユーザーは残る'
    Assert (-not (Test-Path $shared)) 'フォルダは作らない'

    New-Item $existingDir -ItemType Directory | Out-Null
    Set-Content $existingFile 'keep'
    $failed = $false
    try { Test-OtherUserInstallation $name $existingDir } catch { $failed = $true; Write-Host "  止まった理由: $_" }
    Assert $failed '同じ名前のフォルダがあれば止まる'
    Assert ((Get-Content $existingFile) -eq 'keep') '前からあるフォルダの中身は残る'
    Assert (-not (Get-LocalUser $name -ErrorAction Ignore)) '途中まで作ったユーザーは消す'
}
finally {
    if ($existingUser) { Remove-LocalUser -SID $existingUser.SID -ErrorAction Ignore }
    if (Test-Path $existingFile) { Remove-Item $existingDir -Recurse -Force -ErrorAction Ignore }
}

# 起動の確認でできた設定と履歴。始める前に無かったことは確かめてある。
if (Test-Path $data) { Remove-Item $data -Recurse -Force }

Write-Host 'インストーラーの確認はすべて合格'
