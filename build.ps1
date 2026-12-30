<#
  Builds, tests, publishes and packages SessionCTRL.
    .\build.ps1                  # tests + self-contained publish + MSI
    .\build.ps1 -SkipTests       # publish + MSI only
    .\build.ps1 -Version 1.2.0
  Output: artifacts\publish (app folder used by the MSI), artifacts\portable\SessionCTRL.exe (single-file,
          no install needed), artifacts\installer\SessionCTRL-<version>-x64.msi, and
          artifacts\sessionctrl<digits>.zip (installer + portable folders) copied to H:\ when available.
  Signing: set $env:SESSIONCTRL_SIGN_THUMBPRINT to a code-signing certificate thumbprint (see README).
#>
param([string]$Version = "0.7.0", [switch]$SkipTests, [string]$ZipDestination = "H:\")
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
$portableExe = Join-Path $portable "SessionCTRL.exe"
Get-Item $portableExe | ForEach-Object { "Built $($_.FullName) ($([math]::Round($_.Length / 1MB, 1)) MB)" }

# --- Release hand-off zip: installer/ + portable/ folders as sessionctrl<version digits>.zip ---
$msi = Get-ChildItem $installer -Filter "SessionCTRL-$Version-x64.msi" | Select-Object -First 1
if (-not $msi) { throw "MSI for version $Version was not found in $installer" }
$portableHash = (Get-FileHash $portableExe -Algorithm SHA256).Hash.ToLowerInvariant()
$msiHash = (Get-FileHash $msi.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
$sums = "$portableHash  SessionCTRL-$Version-win-x64-portable.exe`n$msiHash  SessionCTRL-$Version-x64.msi`n"
Set-Content -Path (Join-Path $installer "SHA256SUMS.txt") -Value $sums -Encoding ascii -NoNewline
# The installer folder may contain leftovers from older builds; zip only files for this version plus the sums file.
$installerFiles = Get-ChildItem $installer -File | Where-Object { $_.Name -like "*$Version*" -or $_.Name -eq "SHA256SUMS.txt" }
$zipVersion = ($Version -replace '[^0-9A-Za-z]', '')
$zipName = "sessionctrl$zipVersion.zip"
$zipPath = Join-Path $root "artifacts\$zipName"
$stage = Join-Path ([IO.Path]::GetTempPath()) ("sessionctrl-zip-" + [Guid]::NewGuid().ToString("N"))
try {
  New-Item -ItemType Directory -Force (Join-Path $stage "installer"), (Join-Path $stage "portable") | Out-Null
  foreach ($f in $installerFiles) { Copy-Item $f.FullName (Join-Path $stage "installer") -Force }
  # Use the published portable name inside the zip folder so automation can find SessionCTRL.exe clearly.
  Copy-Item $portableExe (Join-Path $stage "portable\SessionCTRL.exe") -Force
  Remove-Item $zipPath -Force -ErrorAction SilentlyContinue
  Add-Type -AssemblyName System.IO.Compression.FileSystem
  [IO.Compression.ZipFile]::CreateFromDirectory($stage, $zipPath, [IO.Compression.CompressionLevel]::Optimal, $false)
} finally {
  Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
}
"Built $zipPath ($([math]::Round((Get-Item $zipPath).Length / 1MB, 1)) MB)"
if ($ZipDestination) {
  if (Test-Path $ZipDestination) {
    $zipDest = Join-Path $ZipDestination $zipName
    Copy-Item $zipPath $zipDest -Force
    "Copied $zipDest"
  } else {
    Write-Warning "Zip destination $ZipDestination is not available; the zip is in $zipPath"
  }
}
