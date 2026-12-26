<#
.SYNOPSIS
  Release に載せる配布物を検証し、載せてよいファイルのパスだけを返す。

.DESCRIPTION
  発行ジョブの成果物を、アーキテクチャごとに別のフォルダ（<Root>/win-x64 と <Root>/win-arm64）へ
  取り出したものを受け取る。それぞれの直下に、同梱版の ZIP とインストーラーが
  1 つずつあること。
  差分更新版は作らない回があるので、無くてもよい。
  Lite は正式に配布していないので、混ざっていれば止める。

  名前だけでなく、フォルダからの相対パス（大文字小文字を含む）と、ファイルであることを見る。
  想定した名前のフォルダ、階層の違うファイル、別のアーキテクチャのファイル、空のファイル、
  知らないものが 1 つでもあれば止める。

.OUTPUTS
  検証したファイルのパス（<Root> から始まり、区切りは /）。呼び出し側はこれをそのまま添付する。
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Root,
    [Parameter(Mandatory)] [string] $Tag,
    # タグを打たない試走。開発版の番号（v1.2.3-alpha.0.4）も受け付ける。ほかの検証は変えない。
    [switch] $Rehearsal
)

$ErrorActionPreference = 'Stop'

$pattern = if ($Rehearsal) { '\Av\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?\z' } else { '\Av\d+\.\d+\.\d+\z' }
if ($Tag -cnotmatch $pattern) { throw "リリース用のタグの形ではありません: $Tag" }
if (-not (Test-Path -LiteralPath $Root -PathType Container)) { throw "成果物のフォルダがありません: $Root" }

$required = foreach ($rid in 'win-x64', 'win-arm64') {
    "$rid/Spellbook-$Tag-$rid.zip"
    "$rid/Spellbook-Setup-$Tag-$rid.exe"
}
$optional = foreach ($rid in 'win-x64', 'win-arm64') { "$rid/Spellbook-Update-$Tag-$rid.zip" }

$rootPath = (Resolve-Path -LiteralPath $Root).ProviderPath
$files = @()
$problems = @()
foreach ($item in Get-ChildItem -LiteralPath $rootPath -Recurse -Force) {
    $relative = [IO.Path]::GetRelativePath($rootPath, $item.FullName).Replace('\', '/')
    if ($item.PSIsContainer) {
        if ($relative -cnotin 'win-x64', 'win-arm64') { $problems += "想定していないフォルダ: $relative" }
    }
    elseif ($relative -cnotin ($required + $optional)) { $problems += "想定していないファイル: $relative" }
    elseif ($item.LinkType) { $problems += "リンク: $relative" }
    elseif ($item.Length -eq 0) { $problems += "空のファイル: $relative" }
    else { $files += $relative }
}
$problems += $required | Where-Object { $_ -cnotin $files } | ForEach-Object { "必須の配布物が無い: $_" }
if ($problems) { throw "配布物が想定と違います。`n$($problems -join "`n")" }

$prefix = $Root.Replace('\', '/').TrimEnd('/')
$files | Sort-Object | ForEach-Object { "$prefix/$_" }
