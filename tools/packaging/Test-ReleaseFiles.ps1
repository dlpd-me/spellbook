<#
.SYNOPSIS
  Get-ReleaseFiles.ps1 が、正しい配布物だけを通すことを確かめる。

.DESCRIPTION
  中身の無い見本を一時フォルダに作って試す。ビルドも発行も要らない。
  期待と違う結果が 1 つでもあれば失敗する。
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$script = Join-Path $PSScriptRoot 'Get-ReleaseFiles.ps1'
$work = Join-Path ([IO.Path]::GetTempPath()) "spellbook-release-$([Guid]::NewGuid().ToString('N'))"

$required = @(
    'win-x64/Spellbook-v1.2.3-win-x64.zip', 'win-x64/Spellbook-Setup-v1.2.3-win-x64.exe',
    'win-arm64/Spellbook-v1.2.3-win-arm64.zip', 'win-arm64/Spellbook-Setup-v1.2.3-win-arm64.exe'
)
$updates = 'win-x64/Spellbook-Update-v1.2.3-win-x64.zip', 'win-arm64/Spellbook-Update-v1.2.3-win-arm64.zip'
$zip = $required[0]
$others = $required[1..3]

# Expect は通るときの件数。0 は止まるべきもの。
$cases = @(
    @{ Name = '必須の 4 件'; Files = $required; Expect = 4 }
    @{ Name = '差分更新版が片方だけ'; Files = $required + $updates[0]; Expect = 5 }
    @{ Name = '差分更新版が両方'; Files = $required + $updates; Expect = 6 }
    @{ Name = '空のフォルダ'; Files = @(); Expect = 0 }
    @{ Name = '必須が 1 件足りない'; Files = $others; Expect = 0 }
    @{ Name = 'Lite の ZIP が混ざっている'; Files = $required + 'win-x64/Spellbook-Lite-v1.2.3-win-x64.zip'; Expect = 0 }
    @{ Name = 'Lite のインストーラーが混ざっている'; Files = $required + 'win-arm64/Spellbook-Lite-Setup-v1.2.3-win-arm64.exe'; Expect = 0 }
    @{ Name = '片方のアーキテクチャが無い'; Files = $required[0..1]; Expect = 0 }
    @{ Name = '必須と同じ名前のフォルダに、同じ名前のファイル'; Files = $others + "$zip/$(Split-Path $zip -Leaf)"; Expect = 0 }
    @{ Name = '必須と同じ名前の空のフォルダ'; Files = $others; Folders = @($zip); Expect = 0 }
    @{ Name = '差分更新版が下の階層にある'; Files = $required + 'win-x64/sub/Spellbook-Update-v1.2.3-win-x64.zip'; Expect = 0 }
    @{ Name = '配布物が上の階層にある'; Files = $required + 'Spellbook-Update-v1.2.3-win-x64.zip'; Expect = 0 }
    @{ Name = '知らないファイル'; Files = $required + 'win-x64/extra.exe'; Expect = 0 }
    @{ Name = '知らない成果物のフォルダ'; Files = $required; Folders = @('win-x86'); Expect = 0 }
    @{ Name = '別のアーキテクチャに同じ名前'; Files = $required + 'win-arm64/Spellbook-v1.2.3-win-x64.zip'; Expect = 0 }
    @{ Name = '版が違う'; Files = $others + 'win-x64/Spellbook-v1.2.4-win-x64.zip'; Expect = 0 }
    @{ Name = '大文字小文字が違う'; Files = $others + 'win-x64/spellbook-v1.2.3-win-x64.zip'; Expect = 0 }
    @{ Name = '中身が空'; Files = $others; Empty = @($zip); Expect = 0 }
    @{ Name = 'タグの形が違う'; Files = $required; Tag = 'v1.2.3-alpha'; Expect = 0 }
    @{ Name = '試走で、開発版の番号'; Files = $required -replace 'v1\.2\.3', 'v1.2.3-alpha.0.4'; Tag = 'v1.2.3-alpha.0.4'; Rehearsal = $true; Expect = 4 }
    @{ Name = '試走で、Lite が混ざっている'; Files = $required + 'win-x64/Spellbook-Lite-v1.2.3-win-x64.zip'; Rehearsal = $true; Expect = 0 }
    @{ Name = '試走で、タグの形が違う'; Files = $required; Tag = 'v1.2.3/x'; Rehearsal = $true; Expect = 0 }
)

$failed = 0
try {
    for ($i = 0; $i -lt $cases.Count; $i++) {
        $case = $cases[$i]
        $root = Join-Path $work $i
        [void][IO.Directory]::CreateDirectory($root)
        foreach ($folder in $case.Folders) { [void][IO.Directory]::CreateDirectory((Join-Path $root $folder)) }
        foreach ($file in @($case.Files) + @($case.Empty) | Where-Object { $_ }) {
            $path = Join-Path $root $file
            [void][IO.Directory]::CreateDirectory((Split-Path $path))
            [IO.File]::WriteAllText($path, $(if ($file -in $case.Empty) { '' } else { 'x' }))
        }

        $tag = if ($case.Tag) { $case.Tag } else { 'v1.2.3' }
        $message = ''
        try { $result = @(& $script -Root $root -Tag $tag -Rehearsal:([bool]$case.Rehearsal)) } catch { $result = @(); $message = $_.Exception.Message }

        # 通ったときは、返したパスがすべて実在するファイルで、置いたものと過不足なく一致すること。
        $ok = $result.Count -eq $case.Expect
        if ($case.Expect -gt 0) {
            $want = $case.Files | ForEach-Object { "$($root.Replace('\', '/'))/$_" }
            $ok = $ok -and -not (Compare-Object $want $result -CaseSensitive) -and
                -not ($result | Where-Object { -not (Test-Path -LiteralPath $_ -PathType Leaf) })
        }
        else { $ok = $ok -and $message -match '配布物が想定と違います|リリース用のタグの形' }

        if (-not $ok) { $failed++ }
        Write-Host ("{0} {1}{2}" -f $(if ($ok) { 'OK' } else { 'NG' }), $case.Name, $(if ($message) { " … $(($message -split "`n")[-1])" }))
    }
}
finally {
    if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
}

if ($failed) { throw "$failed 件が期待と違います" }
Write-Host "$($cases.Count) 件すべて期待どおり"
