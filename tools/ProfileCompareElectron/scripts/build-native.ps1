# Builds the NativeAOT library and copies it into the Electron app's native/ folder.
# The NativeAOT linker finds the compiler through vswhere.exe, which lives in the Visual Studio Installer folder.
$ErrorActionPreference = 'Stop'
$repo = Resolve-Path (Join-Path $PSScriptRoot '..\..\..')
$installer = 'C:\Program Files (x86)\Microsoft Visual Studio\Installer'
if (Test-Path (Join-Path $installer 'vswhere.exe')) { $env:Path += ";$installer" }

$project = Join-Path $repo 'tools\ProfileCompareNative\ProfileCompareNative.csproj'
$publish = Join-Path $repo 'tools\ProfileCompareElectron\native-publish'
$target = Join-Path $repo 'tools\ProfileCompareElectron\native'

dotnet publish $project -c Release -r win-x64 --self-contained -p:PublishAot=true -o $publish
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

New-Item -ItemType Directory -Force -Path $target | Out-Null
Copy-Item (Join-Path $publish 'ProfileCompareNative.dll') $target -Force
Remove-Item -Recurse -Force $publish
Write-Host "Native library: $(Join-Path $target 'ProfileCompareNative.dll')"
