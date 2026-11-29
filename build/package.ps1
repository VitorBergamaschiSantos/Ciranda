<#
.SYNOPSIS
  Builds the Ciranda installers: self-contained publish per architecture + Inno Setup installer with the engines.

.DESCRIPTION
  1. Makes sure the bundled engines exist (engines\fetch.ps1, pinned and SHA-256 checked).
  2. Downloads the Inno Setup compiler from NuGet (Tools.InnoSetup, pinned and SHA-256 checked) into
     artifacts\tools - nothing is installed on the machine.
  3. For each architecture: dotnet publish (self-contained, ReadyToRun) to artifacts\publish\win-<arch>, then
     ISCC to artifacts\installer\Ciranda-Setup-<version>-<arch>.exe.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File build\package.ps1
  powershell -ExecutionPolicy Bypass -File build\package.ps1 -Arch x64
#>
param(
    [string[]] $Arch = @('x64', 'arm64'),
    [string] $Version = '1.0.0'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

# 1. Engines
if (-not (Test-Path (Join-Path $root 'engines\ffmpeg\ffmpeg.exe'))) {
    & (Join-Path $root 'engines\fetch.ps1')
}

# 2. Inno Setup compiler (NuGet package Tools.InnoSetup by Vaclav Slavik and Jordan Russell)
$innoVersion = '6.7.3'
$innoSha256 = 'F780898E402FF80612CC8D9FCB8C6E02932BD1CB4C900FFDAA31F9341CFB49F4'
$innoDir = Join-Path $root "artifacts\tools\innosetup-$innoVersion"
$iscc = Join-Path $innoDir 'tools\ISCC.exe'
if (-not (Test-Path $iscc)) {
    New-Item -ItemType Directory -Force $innoDir | Out-Null
    $package = Join-Path $innoDir 'tools.innosetup.zip'
    if (-not (Test-Path $package)) {
        $url = "https://api.nuget.org/v3-flatcontainer/tools.innosetup/$innoVersion/tools.innosetup.$innoVersion.nupkg"
        Write-Host "Downloading Inno Setup $innoVersion from NuGet"
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -Uri $url -OutFile $package -UseBasicParsing
    }
    $hash = (Get-FileHash -Path $package -Algorithm SHA256).Hash
    if ($hash -ne $innoSha256) {
        Remove-Item $package -Force
        throw "Tools.InnoSetup $innoVersion has an unexpected SHA-256 ($hash)."
    }
    Expand-Archive -Path $package -DestinationPath $innoDir -Force
}

# 3. Publish and build one installer per architecture
$project = Join-Path $root 'src\Ciranda.App\Ciranda.App.csproj'
$script = Join-Path $root 'installer\Ciranda.iss'
foreach ($a in $Arch) {
    $publishDir = Join-Path $root "artifacts\publish\win-$a"
    if (Test-Path $publishDir) {
        Remove-Item -Recurse -Force $publishDir
    }

    Write-Host "Publishing win-$a"
    & dotnet publish $project -c Release -r "win-$a" --self-contained true -p:PublishReadyToRun=true -p:Version=$Version -o $publishDir -nologo -v minimal
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed for win-$a"
    }

    Write-Host "Building the installer for $a"
    & $iscc /Q "/DArch=$a" "/DAppVersion=$Version" $script
    if ($LASTEXITCODE -ne 0) {
        throw "ISCC failed for $a"
    }
}

Get-ChildItem (Join-Path $root 'artifacts\installer') -Filter 'Ciranda-Setup-*.exe' |
    ForEach-Object { '{0}  {1:N0} MB' -f $_.Name, ($_.Length / 1MB) }
