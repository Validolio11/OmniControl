# Builds the installer of a version and signs it. Leaves OmniControl-Setup-<version>.exe and .sig in the folder "release".
# -Version and -Out make another one for a test of updating; -Broken leaves a part of the program out.
# Such a build is never signed: the signature would make every installed copy trust it.
param([string]$Version, [string]$Out, [switch]$Broken)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot; $dotnet = "$env:USERPROFILE\.dotnet\dotnet.exe"; if (-not $Out) { $Out = Join-Path $root 'release' }; $work = Join-Path $Out 'work'
function Step($what, [scriptblock]$do) { Write-Output $what; & $do; if ($LASTEXITCODE) { throw "$what failed" } }
if (-not $Version) { $Version = ([xml](Get-Content "$root\src\OmniControl.App\OmniControl.App.csproj")).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1 }
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item "$work\payload" -ItemType Directory -Force | Out-Null
# With .NET inside, as plain files: nothing is unpacked into a temporary folder at the start.
Step 'program' { & $dotnet publish "$root\src\OmniControl.App" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:PublishReadyToRun=true -p:DebugType=none -p:SatelliteResourceLanguages=uk -o "$work\payload\app" -p:Version=$Version -v q --nologo }
Step 'remover' { & $dotnet build "$root\src\OmniControl.Setup" -c Release -p:Version=$Version -o "$work\remover" -v q --nologo }
Copy-Item "$work\remover\Uninstall.exe" "$work\payload\Uninstall.exe"
if ($Broken) { Remove-Item "$work\payload\app\OmniControl.dll" }
Add-Type -AssemblyName System.IO.Compression.FileSystem, System.IO.Compression
$zip = [IO.Compression.ZipFile]::Open("$work\payload.zip", 'Create')
Get-ChildItem "$work\payload" -Recurse -File | ForEach-Object { [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $_.FullName, $_.FullName.Substring("$work\payload\".Length).Replace('\', '/'), 'Optimal') }
$zip.Dispose()
Step 'installer' { & $dotnet build "$root\src\OmniControl.Setup" -c Release -p:Version=$Version "-p:Payload=$work\payload.zip" -o "$work\setup" -v q --nologo }
$setup = "$Out\OmniControl-Setup-$Version.exe"
Copy-Item "$work\setup\OmniControl-Setup.exe" $setup -Force
if ($Out -eq (Join-Path $root 'release')) {
    Step 'signature' { & $dotnet run --project "$root\tools\Signer" -c Release -- sign $setup $Version }
    Step 'check' { & $dotnet run --project "$root\tools\Signer" -c Release -- check $setup $Version }
}
'{0}: {1:N1} MB' -f (Split-Path $setup -Leaf), ((Get-Item $setup).Length / 1MB)
