<#
  Builds, tests, publishes and packages SessionCTRL.
    .\build.ps1                  # tests + self-contained publish + MSI
    .\build.ps1 -SkipTests       # publish + MSI only
    .\build.ps1 -Version 1.2.0
  Output: artifacts\publish (app folder used by the MSI), artifacts\portable\SessionCTRL.exe (single-file,
          no install needed) and artifacts\installer\SessionCTRL-<version>-x64.msi
  Signing: set $env:SESSIONCTRL_SIGN_THUMBPRINT to a code-signing certificate thumbprint (see README).
#>
param([string]$Version = "0.106.0", [switch]$SkipTests)
$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$publish = Join-Path $root "artifacts\publish"
$installer = Join-Path $root "artifacts\installer"
$portable = Join-Path $root "artifacts\portable"

if (-not $SkipTests) {
  dotnet test "$root\tests\SessionCTRL.Tests\SessionCTRL.Tests.csproj" -c Release --artifacts-path "$root\artifacts\test"
  if ($LASTEXITCODE) { throw "Tests failed" }
}

if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
dotnet publish "$root\src\SessionCTRL.App\SessionCTRL.App.csproj" -c Release -r win-x64 --self-contained true `
  -p:Version=$Version -p:DebugType=none -p:PublishReadyToRun=true -o $publish
if ($LASTEXITCODE) { throw "Publish failed" }

function Sign($files) {
  if (-not $env:SESSIONCTRL_SIGN_THUMBPRINT) { return }
  $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" | Sort-Object FullName -Descending | Select-Object -First 1
  if (-not $signtool) { throw "signtool.exe not found (install the Windows SDK)" }
  & $signtool.FullName sign /sha1 $env:SESSIONCTRL_SIGN_THUMBPRINT /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 $files
  if ($LASTEXITCODE) { throw "Signing failed" }
}
Sign (Join-Path $publish "SessionCTRL.exe")

# Standalone SessionCTRL.exe: one self-contained file (it unpacks its runtime files to a temp cache on first start).
if (Test-Path $portable) { Remove-Item $portable -Recurse -Force }
dotnet publish "$root\src\SessionCTRL.App\SessionCTRL.App.csproj" -c Release -r win-x64 --self-contained true `
  -p:Version=$Version -p:DebugType=none -p:PublishReadyToRun=true -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true -p:IncludeAllContentForSelfExtract=true -p:EnableCompressionInSingleFile=true `
  -o $portable
if ($LASTEXITCODE) { throw "Single-file publish failed" }
Sign (Join-Path $portable "SessionCTRL.exe")

dotnet build "$root\installer\SessionCTRL.Installer.wixproj" -c Release -p:ProductVersion=$Version -p:PublishDir="$publish\" -o $installer
if ($LASTEXITCODE) { throw "Installer build failed" }
Sign (Get-ChildItem $installer -Filter *.msi | Select-Object -ExpandProperty FullName)
Get-ChildItem $installer -Filter *.msi | ForEach-Object { "Built $($_.FullName) ($([math]::Round($_.Length / 1MB, 1)) MB)" }
Get-Item (Join-Path $portable "SessionCTRL.exe") | ForEach-Object { "Built $($_.FullName) ($([math]::Round($_.Length / 1MB, 1)) MB)" }
