#Requires -Version 7
<#
.SYNOPSIS
  差分更新版の ZIP を作る。

.DESCRIPTION
  直前の版の完全版 ZIP を展開し、今回の発行フォルダとハッシュで突き合わせて、
  異なるファイルと増えたファイルだけを Spellbook/ の構造で固める。

  - 直前の版から削除されたファイルが 1 件でもあれば作らない（ZIP は削除を表現できず、
    古いファイルが残る）。そのときは理由を出して終了コード 0 で終わり、出力 ZIP は作らない。
  - 作った後に、旧版へ上書き展開した結果が今回の発行フォルダと全ファイルでハッシュ一致することを
    確かめる。一致しなければ ZIP を消して失敗する。

  CI（.github/workflows/ci.yml の publish）と手元の Windows 機の両方で使う。
  エントリ名の区切りは常に「/」で書く（Windows PowerShell 5.1 の Compress-Archive が「\」を
  書くため）。

.PARAMETER PreviousZip
  直前の版の完全版 ZIP（Spellbook-v{前の版}-win-{arch}.zip）。中身は Spellbook/ で始まること。

.PARAMETER PublishDir
  今回の発行フォルダ（README.txt などの同梱ファイルを足した後の Spellbook フォルダ）。

.PARAMETER OutputZip
  出力する差分更新版 ZIP（Spellbook-Update-v{版}-win-{arch}.zip）。

.OUTPUTS
  作ったときは $true、削除があって作らなかったときは $false。
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $PreviousZip,
    [Parameter(Mandatory)] [string] $PublishDir,
    [Parameter(Mandatory)] [string] $OutputZip
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$RootName = 'Spellbook'

function Get-FileHashes([string] $dir) {
    $base = (Resolve-Path $dir).Path.TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)
    $map = @{}
    foreach ($f in Get-ChildItem -LiteralPath $base -Recurse -File -Force) {
        $rel = $f.FullName.Substring($base.Length + 1).Replace('\', '/')
        $map[$rel] = (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash
    }
    return $map
}

function Expand-Zip([string] $zip, [string] $dest) {
    [IO.Compression.ZipFile]::ExtractToDirectory((Resolve-Path $zip).Path, $dest, $true)
    $root = Join-Path $dest $RootName
    if (-not (Test-Path -LiteralPath $root -PathType Container)) {
        throw "ZIP の中に $RootName/ がありません: $zip"
    }
    return $root
}

$work = Join-Path ([IO.Path]::GetTempPath()) ("spellbook-update-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
try {
    $oldRoot = Expand-Zip $PreviousZip (Join-Path $work 'old')
    $old = Get-FileHashes $oldRoot
    $new = Get-FileHashes $PublishDir

    $removed = @($old.Keys | Where-Object { -not $new.ContainsKey($_) } | Sort-Object)
    $added = @($new.Keys | Where-Object { -not $old.ContainsKey($_) } | Sort-Object)
    $changed = @($new.Keys | Where-Object { $old.ContainsKey($_) -and $old[$_] -ne $new[$_] } | Sort-Object)

    Write-Host ("突き合わせ: 旧 {0} 件 / 新 {1} 件。変更 {2}・追加 {3}・削除 {4}" -f `
        $old.Count, $new.Count, $changed.Count, $added.Count, $removed.Count)

    if ($removed.Count -gt 0) {
        Write-Host "削除されたファイルがあるため、差分更新版は作りません:"
        $removed | Select-Object -First 20 | ForEach-Object { Write-Host "  $_" }
        if ($removed.Count -gt 20) { Write-Host "  ...ほか $($removed.Count - 20) 件" }
        return $false
    }

    $entries = @($changed + $added | Sort-Object)
    if ($entries.Count -eq 0) {
        throw "直前の版と同じ中身です。差分更新版にするファイルがありません"
    }

    if (Test-Path -LiteralPath $OutputZip) { Remove-Item -LiteralPath $OutputZip }
    $publishRoot = (Resolve-Path $PublishDir).Path
    $zip = [IO.Compression.ZipFile]::Open([IO.Path]::GetFullPath($OutputZip), [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($rel in $entries) {
            $src = Join-Path $publishRoot ($rel.Replace('/', [IO.Path]::DirectorySeparatorChar))
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $zip, $src, "$RootName/$rel", [IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
    }
    finally {
        $zip.Dispose()
    }

    # 検証: 旧版へ上書き展開した結果が、今回の発行フォルダと全ファイルで一致すること。
    $checkRoot = Expand-Zip $PreviousZip (Join-Path $work 'check')
    [IO.Compression.ZipFile]::ExtractToDirectory([IO.Path]::GetFullPath($OutputZip), (Join-Path $work 'check'), $true)
    $merged = Get-FileHashes $checkRoot
    $mismatch = @($new.Keys | Where-Object { $merged[$_] -ne $new[$_] }) +
                @($merged.Keys | Where-Object { -not $new.ContainsKey($_) })
    if ($mismatch.Count -gt 0) {
        Remove-Item -LiteralPath $OutputZip
        throw "上書き展開した結果が完全版と一致しません（$($mismatch.Count) 件）: $(($mismatch | Select-Object -First 5) -join ', ')"
    }

    Write-Host ("差分更新版: {0}（{1} ファイル、{2:N1} MB）。上書き展開した結果が完全版の {3} 件とハッシュ一致" -f `
        (Split-Path $OutputZip -Leaf), $entries.Count, ((Get-Item -LiteralPath $OutputZip).Length / 1MB), $new.Count)
    $entries | ForEach-Object { Write-Host "  $_" }
    return $true
}
finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
