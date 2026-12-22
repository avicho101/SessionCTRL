<#
  Builds, tests, publishes and packages RemoteHub.
    .\build.ps1                  # tests + self-contained publish + MSI
    .\build.ps1 -SkipTests       # publish + MSI only
    .\build.ps1 -Version 1.2.0
  Output: artifacts\publish (app folder used by the MSI), artifacts\portable\RemoteHub.exe (single-file,
          no install needed) and artifacts\installer\RemoteHub-<version>-x64.msi
  Signing: set $env:REMOTEHUB_SIGN_THUMBPRINT to a code-signing certificate thumbprint (see README).
#>
param([string]$Version = "0.90.0", [switch]$SkipTests)
$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$publish = Join-Path $root "artifacts\publish"
$installer = Join-Path $root "artifacts\installer"
$portable = Join-Path $root "artifacts\portable"

if (-not $SkipTests) {
  dotnet test "$root\tests\RemoteHub.Tests\RemoteHub.Tests.csproj" -c Release --artifacts-path "$root\artifacts\test"
  if ($LASTEXITCODE) { throw "Tests failed" }
}

if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
dotnet publish "$root\src\RemoteHub.App\RemoteHub.App.csproj" -c Release -r win-x64 --self-contained true `
  -p:Version=$Version -p:DebugType=none -p:PublishReadyToRun=true -o $publish
if ($LASTEXITCODE) { throw "Publish failed" }

function Sign($files) {
  if (-not $env:REMOTEHUB_SIGN_THUMBPRINT) { return }
  $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" | Sort-Object FullName -Descending | Select-Object -First 1
  if (-not $signtool) { throw "signtool.exe not found (install the Windows SDK)" }
  & $signtool.FullName sign /sha1 $env:REMOTEHUB_SIGN_THUMBPRINT /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 $files
  if ($LASTEXITCODE) { throw "Signing failed" }
}
Sign (Join-Path $publish "RemoteHub.exe")

# Standalone RemoteHub.exe: one self-contained file (it unpacks its runtime files to a temp cache on first start).
if (Test-Path $portable) { Remove-Item $portable -Recurse -Force }
dotnet publish "$root\src\RemoteHub.App\RemoteHub.App.csproj" -c Release -r win-x64 --self-contained true `
  -p:Version=$Version -p:DebugType=none -p:PublishReadyToRun=true -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true -p:IncludeAllContentForSelfExtract=true -p:EnableCompressionInSingleFile=true `
  -o $portable
if ($LASTEXITCODE) { throw "Single-file publish failed" }
Sign (Join-Path $portable "RemoteHub.exe")

dotnet build "$root\installer\RemoteHub.Installer.wixproj" -c Release -p:ProductVersion=$Version -p:PublishDir="$publish\" -o $installer
if ($LASTEXITCODE) { throw "Installer build failed" }
Sign (Get-ChildItem $installer -Filter *.msi | Select-Object -ExpandProperty FullName)
Get-ChildItem $installer -Filter *.msi | ForEach-Object { "Built $($_.FullName) ($([math]::Round($_.Length / 1MB, 1)) MB)" }
Get-Item (Join-Path $portable "RemoteHub.exe") | ForEach-Object { "Built $($_.FullName) ($([math]::Round($_.Length / 1MB, 1)) MB)" }
