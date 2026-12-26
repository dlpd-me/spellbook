#Requires -Version 7
<#
.SYNOPSIS
  ビルドに使った .NET SDK と、復元されたパッケージ・ランタイムの版を記録する。

.DESCRIPTION
  復元の結果（project.assets.json）から、直接・推移的なパッケージと、SDK が取り寄せる
  ランタイムの一式（packages.lock.json には載らない）の版を読み、表にして出す。
  GitHub Actions ではジョブの概要（GITHUB_STEP_SUMMARY）にも書く。
  配布した版に後から脆弱性が見つかったとき、影響するかをここから判断する。

.PARAMETER AssetsFile
  復元済みのプロジェクトの project.assets.json。

.PARAMETER Title
  表の見出し。
#>
[CmdletBinding()]
param(
    [string] $AssetsFile = 'src/Spellbook.App/obj/project.assets.json',
    [string] $Title = '使った版'
)

$ErrorActionPreference = 'Stop'

$sdk = dotnet --version
if ($LASTEXITCODE -ne 0) { throw "dotnet --version が失敗しました（終了コード $LASTEXITCODE）" }

$assets = Get-Content $AssetsFile -Raw | ConvertFrom-Json -AsHashtable
$rows = [Collections.Generic.List[object]]::new()
$rows.Add([pscustomobject]@{ 種別 = 'SDK'; 名前 = '.NET SDK'; 版 = $sdk })

# SDK が取り寄せるもの。版は「[10.0.16, 10.0.16]」の形で入っている。
foreach ($framework in $assets.project.frameworks.Values) {
    foreach ($item in @($framework['downloadDependencies'] | Where-Object { $_ })) {
        $version = $item.version.Trim('[', ']').Split(',')[0].Trim()
        $rows.Add([pscustomobject]@{ 種別 = 'ランタイムなど'; 名前 = $item.name; 版 = $version })
    }
}

foreach ($key in $assets.libraries.Keys) {
    if ($assets.libraries[$key].type -ne 'package') { continue }
    $name, $version = $key.Split('/')
    $rows.Add([pscustomobject]@{ 種別 = 'パッケージ'; 名前 = $name; 版 = $version })
}

# 復元に成功していれば必ず入っている。無ければ読み方が壊れている。
if (-not ($rows | Where-Object 名前 -eq 'Microsoft.WindowsAppSDK')) {
    throw "$AssetsFile からパッケージの版を読めません"
}

$table = @("### $Title", '', '| 種別 | 名前 | 版 |', '| --- | --- | --- |')
$table += $rows | Sort-Object { @('SDK', 'ランタイムなど', 'パッケージ').IndexOf($_.種別) }, 名前, 版 -Unique |
    ForEach-Object { "| $($_.種別) | $($_.名前) | $($_.版) |" }
$table += ''

$table | Write-Host
if ($env:GITHUB_STEP_SUMMARY) {
    $table | Out-File -FilePath $env:GITHUB_STEP_SUMMARY -Append -Encoding utf8
}
