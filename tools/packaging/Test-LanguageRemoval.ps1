#Requires -Version 7
<#
.SYNOPSIS
  旧版が入れた言語リソースを、インストーラーが正しい条件でだけ消すことを確かめる。

.DESCRIPTION
  消すのは、全言語を入れていた版（0.9.2 まで）を同じ場所で更新したときだけ。
  新規の導入・別の場所・本体が無い・アンインストーラーが無い・新しい版からの更新では、同じ名前のファイルを残す。
  リンク（ジャンクション・シンボリックリンク）の先は、どの場合も変えない。
  更新が途中で失敗したときは残し、やり直して成功したら消す。

  旧版は、今のインストーラーで導入してから、登録の版を 0.9.2 に書き換え、言語リソースを置いて再現する。
  **実行した PC へ、本物の AppId で「現在のユーザーのみ」に導入して消す。**GitHub が用意する使い捨てのランナーだけで動く。
  Spellbook の登録・導入先・設定と履歴のどれかがあれば、何も変えずに止まる。
  アプリは起動しないので、設定と履歴は作らない。

.PARAMETER Setup
  インストーラー。実行する PC と同じアーキテクチャのもの。
#>
param([Parameter(Mandatory)] [string] $Setup)

$ErrorActionPreference = 'Stop'

if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'GitHub が用意する使い捨てのランナー以外では実行しない（導入済みの Spellbook を上書きし、消してしまうため）'
}

$uninstall = 'Microsoft\Windows\CurrentVersion\Uninstall\{8F3C1D6A-2B44-4E7A-9C15-6D0A7B2E9F31}_is1'
$key = "HKCU:\Software\$uninstall"

# 導入済みの Spellbook と、使っている設定・履歴を壊さないよう、最初の導入より前に止める。
# 登録は 32 ビットと 64 ビットの両方を、この PC とサインイン中の全ユーザーについて見る。
$hives = @('HKEY_LOCAL_MACHINE') + @(Get-ChildItem Registry::HKEY_USERS -ErrorAction Ignore | ForEach-Object Name)
$existing = @(
    foreach ($hive in $hives) {
        foreach ($software in 'Software', 'Software\WOW6432Node') { "Registry::$hive\$software\$uninstall" }
    }
    "$env:ProgramFiles\Spellbook"
    "${env:ProgramFiles(x86)}\Spellbook"
    "$env:LOCALAPPDATA\Programs\Spellbook"
    "$env:LOCALAPPDATA\Spellbook"
) | Where-Object { Test-Path -LiteralPath $_ }
if ($existing) { throw "Spellbook が導入済みか、使われているので実行しない（何も変えていない）:`n$($existing -join "`n")" }

$Setup = (Resolve-Path $Setup).Path

$root = Join-Path ([IO.Path]::GetTempPath()) "spellbook-lang-$([guid]::NewGuid().ToString('N').Substring(0, 12))"
$muiNames = 'Microsoft.ui.xaml.dll.mui', 'Microsoft.UI.Xaml.Phone.dll.mui'
$languages = Get-Content (Join-Path $PSScriptRoot '..\..\installer\removed-languages.txt') |
    ForEach-Object Trim | Where-Object { $_ -and -not $_.StartsWith(';') }

function Assert([bool] $Condition, [string] $What) {
    if (-not $Condition) { throw "確認に失敗: $What" }
    Write-Host "  合格: $What"
}

function Invoke-Setup([string] $Dir) {
    $log = Join-Path $root "setup-$([guid]::NewGuid().ToString('N')).log"
    # /NOCLOSEAPPLICATIONS が無いと、使用中のファイルをつかんでいる、この試験のプロセスを終了させてしまう。
    $process = Start-Process $Setup -PassThru -ArgumentList @(
        '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/NOCLOSEAPPLICATIONS', '/CURRENTUSER', '/NOICONS', "/DIR=`"$Dir`"", "/LOG=`"$log`"")
    if (-not $process.WaitForExit(300000)) { $process.Kill($true); throw '導入が終わらない' }
    $process.ExitCode
}

function Uninstall([string] $Dir) {
    $uninstaller = Join-Path $Dir 'unins000.exe'
    if (Test-Path $uninstaller) {
        Start-Process $uninstaller -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait
    }
    # 自分の写しを起動して先に終わることがあるので、登録と本体が消えるまで待つ。
    # unins000.exe は、ARM64 版の Windows が変換の仕組み（XtaCache）でつかみ、しばらく残ることがあるので、待つ条件に入れない。
    # 同じ理由で、導入先のフォルダーは場合ごとに新しくする。
    foreach ($i in 1..240) {
        if (-not (Test-Path $key) -and -not (Test-Path (Join-Path $Dir 'Spellbook.exe'))) { return }
        Start-Sleep -Milliseconds 500
    }
    throw 'アンインストールが終わらない'
}

function Add-Languages([string] $Dir, [string[]] $Names = $languages) {
    foreach ($language in $Names) {
        $folder = New-Item (Join-Path $Dir $language) -ItemType Directory -Force
        foreach ($name in $muiNames) { Set-Content (Join-Path $folder $name) "$language/$name" }
    }
}

# 残っている .mui の数。中身が置いたときのままのものだけを数える。
function Get-LanguageFileCount([string] $Dir) {
    $count = 0
    foreach ($language in $languages) {
        foreach ($name in $muiNames) {
            $file = Join-Path $Dir "$language\$name"
            if ((Test-Path $file) -and (Get-Content $file) -eq "$language/$name") { $count++ }
        }
    }
    $count
}

$case = 0
function New-CaseFolders {
    $script:case++
    (Join-Path $root "$case\app"), (Join-Path $root "$case\other")
}

function Set-RegisteredVersion([string] $Version) { Set-ItemProperty $key -Name DisplayVersion -Value $Version }

$all = $languages.Count * $muiNames.Count
New-Item $root -ItemType Directory | Out-Null
try {
    $dir, $other = New-CaseFolders
    Write-Host '== 新規の導入先に、ほかのアプリの言語リソースがあるとき'
    Add-Languages $dir
    Assert ((Invoke-Setup $dir) -eq 0) '導入できる'
    Assert ((Get-LanguageFileCount $dir) -eq $all) "新規の導入では $all 件とも残る"
    Assert ((Invoke-Setup $dir) -eq 0) '続けて更新できる'
    Assert ((Get-LanguageFileCount $dir) -eq $all) '全言語を入れていない版からの更新でも残る'

    Write-Host '== 旧版の登録が、別の場所を指すとき'
    Set-RegisteredVersion '0.9.2'
    Add-Languages $other
    Assert ((Invoke-Setup $other) -eq 0) '別の場所へ導入できる'
    Assert ((Get-LanguageFileCount $other) -eq $all) '導入先のファイルは残る'
    Assert ((Get-LanguageFileCount $dir) -eq $all) '登録されていた場所のファイルも残る'
    Uninstall $other
    Assert ((Get-LanguageFileCount $other) -eq $all) 'アンインストールでも残る'

    foreach ($missing in 'Spellbook.exe', 'unins000.exe') {
        $dir, $other = New-CaseFolders
        Write-Host "== 登録はあるが、$missing が無いとき"
        Assert ((Invoke-Setup $dir) -eq 0) '導入できる'
        Set-RegisteredVersion '0.9.2'
        Add-Languages $dir
        Remove-Item (Join-Path $dir $missing)
        Assert ((Invoke-Setup $dir) -eq 0) '入れ直せる'
        Assert ((Get-LanguageFileCount $dir) -eq $all) 'ファイルは残る'
        Uninstall $dir
    }

    Write-Host '== 導入先そのものがジャンクションのとき'
    $dir, $other = New-CaseFolders
    New-Item $other -ItemType Directory -Force | Out-Null
    New-Item $dir -ItemType Junction -Target $other | Out-Null
    # Inno Setup の版によっては、管理者でない人が作ったジャンクションへの導入そのものを断る。
    $code = Invoke-Setup $dir
    Add-Languages $other
    if ($code -eq 0) {
        Set-RegisteredVersion '0.9.2'
        Assert ((Invoke-Setup $dir) -eq 0) '更新できる'
        Uninstall $dir
    }
    else {
        Write-Host '  導入を断られた。ログの終わり:'
        Get-ChildItem $root -Filter *.log | Sort-Object LastWriteTime | Select-Object -Last 1 | Get-Content -Tail 12 |
            ForEach-Object { Write-Host "    $_" }
        Assert (-not (Test-Path $key)) '断ったときに何も登録しない'
    }
    Assert ((Get-LanguageFileCount $other) -eq $all) 'リンクの先のファイルは残る'

    $dir, $other = New-CaseFolders
    Write-Host '== 旧版からの更新が途中で失敗し、やり直すとき'
    Assert ((Invoke-Setup $dir) -eq 0) '導入できる'
    Set-RegisteredVersion '0.9.2'
    $junction, $fileLink, $kept = $languages[0..2]
    Add-Languages $dir $languages[1..($languages.Count - 1)]
    # ジャンクションと、ファイルのシンボリックリンク。先にあるのは、ほかのアプリのもの。
    Add-Languages $other $junction, $fileLink
    New-Item (Join-Path $dir $junction) -ItemType Junction -Target (Join-Path $other $junction) | Out-Null
    foreach ($name in $muiNames) {
        Remove-Item (Join-Path $dir "$fileLink\$name")
        New-Item (Join-Path $dir "$fileLink\$name") -ItemType SymbolicLink -Target (Join-Path $other "$fileLink\$name") | Out-Null
    }
    Set-Content (Join-Path $dir "$kept\user-file.txt") 'keep'
    Set-Content (Join-Path $dir 'my.mui') 'keep'

    # 読めるが置き換えられない状態にして、最後のファイルのコピーで失敗させる。
    $lock = [IO.File]::Open((Join-Path $dir 'Spellbook.exe'), 'Open', 'Read', 'Read')
    try { Assert ((Invoke-Setup $dir) -ne 0) '本体を置き換えられなければ失敗する' } finally { $lock.Dispose() }
    Assert ((Get-LanguageFileCount $dir) -eq $all) '失敗した更新では消えない'
    Assert ((Get-ItemProperty $key).DisplayVersion -eq '0.9.2') '登録は旧版のまま'

    Assert ((Invoke-Setup $dir) -eq 0) 'やり直すと成功する'
    $left = $languages | Where-Object { Test-Path (Join-Path $dir $_) }
    Assert (-not (Compare-Object @($left) @($junction, $fileLink, $kept))) '残るのは、リンクと利用者のファイルがあるフォルダーだけ'
    Assert (-not (Get-ChildItem (Join-Path $dir $kept) -Filter *.mui)) '利用者のファイルがあるフォルダーでも、旧版の .mui は消える'
    Assert ((Get-Content (Join-Path $dir "$kept\user-file.txt")) -eq 'keep') 'フォルダーの中の、利用者のファイルは残る'
    Assert ((Get-Content (Join-Path $dir 'my.mui')) -eq 'keep') '導入先の、無関係の .mui は残る'
    Assert ((Get-Item (Join-Path $dir $junction)).LinkType -eq 'Junction') 'ジャンクションは残る'
    Assert (-not ($muiNames | Where-Object { (Get-Item (Join-Path $dir "$fileLink\$_")).LinkType -ne 'SymbolicLink' })) 'シンボリックリンクは残る'
    Assert ((Get-LanguageFileCount $other) -eq 4) 'リンクの先のファイルは変わらない'
    foreach ($language in 'ja-JP', 'en-us', 'en-GB') {
        Assert (@(Get-ChildItem (Join-Path $dir $language) -Filter *.mui).Count -eq 2) "$language は残る"
    }
    Uninstall $dir
    Assert ((Get-LanguageFileCount $other) -eq 4) 'アンインストールでも、リンクの先は変わらない'
}
finally {
    # 途中で止まったときも、導入したものを消す。
    if (Test-Path $key) {
        $installed = (Get-ItemProperty $key).'Inno Setup: App Path'
        if ($installed -and $installed.StartsWith($root)) { try { Uninstall $installed } catch { Write-Host "後始末に失敗: $_" } }
    }
    # 先にリンクだけを外し、リンクの先をたどって消さないようにする。
    Get-ChildItem $root -Recurse -Force -Attributes ReparsePoint -ErrorAction Ignore | ForEach-Object { $_.Delete() }
    Remove-Item $root -Recurse -Force -ErrorAction Ignore
}

Write-Host '言語リソースの後始末の確認はすべて合格'
