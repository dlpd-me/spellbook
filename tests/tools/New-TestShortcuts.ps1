<#
.SYNOPSIS
    全件走査の所要時間を測るための .lnk を大量に生成する。

.DESCRIPTION
    性能目標「起動時の全件走査（.lnk 2,000 件）3 秒以内」を手で計測するための道具。
    自動テストではない。実際の Recent フォルダは汚さず、指定したフォルダへ作る。

    生成した .lnk は Spellbook の RecentFolderScanner に読ませる。
    監視対象フォルダは注入できるので、計測時はここで作ったフォルダを渡す。

.PARAMETER Path
    生成先のフォルダ。既定は %TEMP%\spellbook-perf\Recent。

.PARAMETER Count
    生成する件数。既定は 2000。

.PARAMETER TargetRoot
    .lnk が指す対象を置くフォルダ。既定は %TEMP%\spellbook-perf\targets。
    対象が実在しないと Windows は LinkInfo を作らず、Spellbook から読めない .lnk になる。
    そのため実体も作る。

.EXAMPLE
    .\New-TestShortcuts.ps1
    .\New-TestShortcuts.ps1 -Count 5000 -Path D:\perf\Recent
#>

[CmdletBinding()]
param(
    [string] $Path = (Join-Path $env:TEMP 'spellbook-perf\Recent'),
    [int] $Count = 2000,
    [string] $TargetRoot = (Join-Path $env:TEMP 'spellbook-perf\targets')
)

$ErrorActionPreference = 'Stop'

New-Item -ItemType Directory -Force -Path $Path, $TargetRoot | Out-Null

# 拡張子とフォルダを混ぜる。種別ごとの絞り込みや拡張子ごとのアイコン取得も効かせるため。
$extensions = @('txt', 'docx', 'xlsx', 'pptx', 'pdf', 'md', 'png', 'zip')
$shell = New-Object -ComObject WScript.Shell

Write-Host "対象を $TargetRoot に作成しています..."

# 対象はサブフォルダへ分散させる。1 フォルダに数千件置くと列挙自体が遅くなる。
$folderCount = [Math]::Max(1, [int]($Count / 50))
for ($i = 0; $i -lt $folderCount; $i++) {
    New-Item -ItemType Directory -Force -Path (Join-Path $TargetRoot ('dir{0:D3}' -f $i)) | Out-Null
}

$stopwatch = [Diagnostics.Stopwatch]::StartNew()

for ($i = 0; $i -lt $Count; $i++) {
    $folder = Join-Path $TargetRoot ('dir{0:D3}' -f ($i % $folderCount))

    # 10 件に 1 件はフォルダを対象にする。
    if ($i % 10 -eq 0) {
        $target = Join-Path $folder ('folder{0:D5}' -f $i)
        New-Item -ItemType Directory -Force -Path $target | Out-Null
        $linkName = 'folder{0:D5}.lnk' -f $i
    }
    else {
        $extension = $extensions[$i % $extensions.Length]
        $target = Join-Path $folder ('item{0:D5}.{1}' -f $i, $extension)
        Set-Content -Path $target -Value "perf test $i" -Encoding utf8
        $linkName = 'item{0:D5}.{1}.lnk' -f $i, $extension
    }

    $link = $shell.CreateShortcut((Join-Path $Path $linkName))
    $link.TargetPath = $target
    $link.Save()

    if (($i + 1) % 200 -eq 0) {
        Write-Host ("  {0} / {1} 件" -f ($i + 1), $Count)
    }
}

$stopwatch.Stop()

$actual = (Get-ChildItem $Path -Filter *.lnk | Measure-Object).Count
Write-Host ""
Write-Host ("生成しました: {0} 件 / {1:N1} 秒" -f $actual, $stopwatch.Elapsed.TotalSeconds)
Write-Host "  ショートカット: $Path"
Write-Host "  対象:           $TargetRoot"
Write-Host ""
Write-Host "計測のしかた:"
Write-Host "  1. アプリケーションを終了し、%LOCALAPPDATA%\Spellbook\recent.db を削除する"
Write-Host "  2. Spellbook.exe を起動する"
Write-Host "  3. %LOCALAPPDATA%\Spellbook\logs\ の『全件走査が完了しました』の行を見る"
Write-Host ""
Write-Host "後始末:"
Write-Host ("  Remove-Item '{0}' -Recurse -Force" -f (Split-Path $Path -Parent))
