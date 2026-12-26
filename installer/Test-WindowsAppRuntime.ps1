# Lite 版の起動に要る Windows App Runtime が揃っているかを調べる。
#
# Spellbook.iss（Lite）が Setup.exe に埋め込み、Windows PowerShell 5.1 で動かす。
# 5.1 は BOM の無いファイルを ANSI として読むので、このファイルは UTF-8 の BOM 付きで保存する。
#
# 公式のインストーラーが入れる次の 4 つが揃っているかを見る。
# 初期化（Bootstrap）は、OS の動的依存関係の機能を使える Windows 11 ではフレームワークだけで通るが、
# 使えないときは DDLM を探して失敗する。どちらの PC でも起動できるよう、4 つを求める。
#   フレームワーク / Main / Singleton / DDLM
# 同じメジャー版で MinVersion 以上なら、新しいものでもよい。
#
# 終了コード: 0 = 揃っている、1 = 足りない、2 = 調べられなかった。
param(
    [Parameter(Mandatory = $true)] [ValidateSet('x64', 'arm64')] [string] $Arch,
    [Parameter(Mandatory = $true)] [version] $MinVersion,
    # すべてのユーザー向けに用意されている（プロビジョニング済み）ものを見る。管理者権限が要る。
    [switch] $AllUsers,
    # 調べる前に、導入済みのパッケージをすべてのユーザー向けに用意する。
    # 公式のインストーラーは、実行した本人に導入済みのものを飛ばし、この用意もしない。
    # 入れ直させる --repair は、ほかのアプリがランタイムを使っていると失敗するので使わない。
    [switch] $Provision
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

function Add-Provisioned([string] $FamilyName) {
    $manager = New-Object Windows.Management.Deployment.PackageManager
    $asTask = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
        $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and
        $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperationWithProgress`2'
    }
    $types = [Windows.Management.Deployment.DeploymentResult], [Windows.Management.Deployment.DeploymentProgress]
    $task = $asTask.MakeGenericMethod($types).Invoke($null, @($manager.ProvisionPackageForAllUsersAsync($FamilyName)))
    if (-not $task.Wait(60000)) { throw '時間内に終わらなかった' }
}

try {
    $major = $MinVersion.Major
    if ($Provision) {
        Add-Type -AssemblyName System.Runtime.WindowsRuntime
        [void][Windows.Management.Deployment.PackageManager, Windows.Management.Deployment, ContentType = WindowsRuntime]
        # フレームワークは対象にできない。ほかのパッケージの依存として、必要なユーザーに入る。
        Get-AppxPackage -AllUsers | Where-Object {
            ($_.Name -eq "MicrosoftCorporationII.WinAppRuntime.Main.$major" -and [version]$_.Version -ge $MinVersion) -or
            ($_.Name -eq 'MicrosoftCorporationII.WinAppRuntime.Singleton' -and ([version]$_.Version).Major -ge 8000 + $major) -or
            ($_.Name -like "Microsoft.WinAppRuntime.DDLM.$major.*" -and [version]$_.Version -ge $MinVersion)
        } | Select-Object -ExpandProperty PackageFamilyName -Unique | ForEach-Object {
            # 用意できなくても続ける。足りているかは、この後で調べる。
            $family = $_
            try { Add-Provisioned $_; Write-Output "provisioned: $_" }
            catch { Write-Output "provision failed: $family : $($_.Exception.GetBaseException().Message)" }
        }
    }
    if ($AllUsers) {
        # フレームワークはプロビジョニングの対象にならないので、いずれかのユーザーに入っているものを見る。
        $installed = @(Get-AppxPackage -AllUsers -Name "Microsoft.WindowsAppRuntime.$major" | ForEach-Object {
            [pscustomobject]@{ Name = $_.Name; Version = [version]$_.Version; Architecture = "$($_.Architecture)" }
        })
        $installed += @(Get-AppxProvisionedPackage -Online | ForEach-Object {
            [pscustomobject]@{ Name = $_.DisplayName; Version = [version]$_.Version; Architecture = "$($_.Architecture)" }
        })
        # プロビジョニングの一覧では、アーキテクチャが番号で返ることがある（9 = x64、12 = ARM64）。
        $archNames = @{ x64 = @('x64', '9'); arm64 = @('arm64', '12') }[$Arch]
    }
    else {
        $installed = @(Get-AppxPackage | ForEach-Object {
            [pscustomobject]@{ Name = $_.Name; Version = [version]$_.Version; Architecture = "$($_.Architecture)" }
        })
        $archNames = @($Arch)
    }

    function Test-Package([string] $Name, [version] $Minimum, [bool] $MatchArch) {
        [bool]($installed | Where-Object {
            $_.Name -like $Name -and $_.Version -ge $Minimum -and
            (-not $MatchArch -or $archNames -contains $_.Architecture)
        })
    }

    # Singleton の版だけは、メジャー番号に 8000 を足した別の体系になっている。
    $singleton = New-Object version (8000 + $major), $MinVersion.Minor, $MinVersion.Build, $MinVersion.Revision
    $missing = @()
    if (-not (Test-Package "Microsoft.WindowsAppRuntime.$major" $MinVersion $true)) { $missing += 'Framework' }
    if (-not (Test-Package "MicrosoftCorporationII.WinAppRuntime.Main.$major" $MinVersion $false)) { $missing += 'Main' }
    if (-not (Test-Package 'MicrosoftCorporationII.WinAppRuntime.Singleton' $singleton $false)) { $missing += 'Singleton' }
    if (-not (Test-Package "Microsoft.WinAppRuntime.DDLM.$major.*" $MinVersion $true)) { $missing += 'DDLM' }
}
catch {
    Write-Output "error: $_"
    exit 2
}

if ($missing.Count -gt 0) {
    Write-Output "missing: $($missing -join ', ')"
    exit 1
}
Write-Output 'ok'
exit 0
