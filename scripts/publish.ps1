param([switch]$VerifyUI)
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$output = Join-Path $repoRoot 'ApexTrace-完整版'
$package = Join-Path $repoRoot 'ApexTrace-完整版.zip'
$project = Join-Path $repoRoot 'src\ApexTrace.App\ApexTrace.App.csproj'
$archive = Join-Path $repoRoot 'artifacts\archive'
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$stage = Join-Path $repoRoot "artifacts\publish-$stamp"
$single = Join-Path $stage 'ApexTrace.exe'
$bundle = Join-Path $stage 'ApexTrace.zip'
$installed = Join-Path $output 'ApexTrace.exe'
$previous = Join-Path $stage 'previous.exe'
$backup = Join-Path $archive "ApexTrace-before-$stamp.zip"

& (Join-Path $PSScriptRoot 'bootstrap.ps1') | Out-Host
& (Join-Path $repoRoot '.dotnet\dotnet.exe') restore (Join-Path $repoRoot 'ApexTrace.sln') --locked-mode
if ($LASTEXITCODE -ne 0) { throw "Dependency restore failed ($LASTEXITCODE)" }
New-Item -ItemType Directory -Path $stage | Out-Null
New-Item -ItemType Directory -Force -Path $archive,$output | Out-Null
& (Join-Path $repoRoot '.dotnet\dotnet.exe') publish $project -c Release -r win-x64 --self-contained true -t:Rebuild --no-restore -p:PublishSingleFile=true -p:IncludeAllContentForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o $stage
if ($LASTEXITCODE -ne 0) { throw "Publish failed ($LASTEXITCODE)" }
if (-not (Test-Path -LiteralPath $single -PathType Leaf)) { throw 'The single-file ApexTrace.exe was not produced.' }
if (Get-ChildItem -LiteralPath $stage -File | Where-Object { $_.Name -ne 'ApexTrace.exe' -and $_.Extension -ne '.pdb' }) {
    throw "Unexpected runtime files in $stage"
}

if ($VerifyUI) {
    $screens = Join-Path $repoRoot "artifacts\release-checks\release-$stamp"
    $app = Start-Process -FilePath $single -ArgumentList ('"--capture-ui=' + $screens + '"') -WindowStyle Hidden -PassThru
    if (-not $app.WaitForExit(180000) -or $app.ExitCode -ne 0 -or
        -not (Test-Path -LiteralPath (Join-Path $screens '05_two_lap_compare.png')) -or
        -not (Test-Path -LiteralPath (Join-Path $screens '07_setup_recommendations.png')) -or
        -not (Test-Path -LiteralPath (Join-Path $screens '16_setup_trial.png')) -or
        -not (Test-Path -LiteralPath (Join-Path $screens '17_setup_guide.png')) -or
        -not (Test-Path -LiteralPath (Join-Path $screens '18_setup_values.png')) -or
        -not (Test-Path -LiteralPath (Join-Path $screens '14_track_catalog.png')) -or
        -not (Test-Path -LiteralPath (Join-Path $screens '12_surface_inspector.png'))) {
        throw "UI verification failed before installation. Check $screens"
    }
    Write-Host "UI verified in $screens"
}

function Get-ApexTraceBundleHash([string]$Path) {
    $zip = [IO.Compression.ZipFile]::OpenRead($Path)
    try {
        $entry = $zip.GetEntry('ApexTrace.exe')
        if (-not $entry -or $zip.Entries.Count -ne 1) { throw "Unexpected package contents in $Path" }
        $reader = $entry.Open()
        try { return (Get-FileHash -InputStream $reader -Algorithm SHA256).Hash }
        finally { $reader.Dispose() }
    } finally { $zip.Dispose() }
}
Compress-Archive -LiteralPath $single -DestinationPath $bundle -CompressionLevel Optimal
$hash = (Get-FileHash -LiteralPath $single -Algorithm SHA256).Hash
if ((Get-ApexTraceBundleHash $bundle) -ne $hash) { throw 'ZIP verification failed.' }

# Keep the currently usable release in place until build, UI and archive validation have succeeded.
$hadExe = Test-Path -LiteralPath $installed
$hadZip = Test-Path -LiteralPath $package
$oldInZip = $hadExe -and $hadZip -and (Get-ApexTraceBundleHash $package) -eq (Get-FileHash -LiteralPath $installed).Hash
if ($hadExe) { [IO.File]::Replace($single, $installed, $previous) }
else { [IO.File]::Move($single, $installed) }
try {
    if ($hadZip) { [IO.File]::Replace($bundle, $package, $backup) }
    else { [IO.File]::Move($bundle, $package) }
} catch {
    if ($hadExe) { [IO.File]::Replace($previous, $installed, $single) }
    else { [IO.File]::Move($installed, $single) }
    throw
}
if ($hadExe) {
    $retainPrevious = -not $oldInZip
    if ($oldInZip) {
        try { Remove-Item -LiteralPath $previous -ErrorAction Stop }
        catch [System.UnauthorizedAccessException] { $retainPrevious = $true }
        catch [System.IO.IOException] { $retainPrevious = $true }
    }
    if ($retainPrevious) { Move-Item -LiteralPath $previous -Destination (Join-Path $archive "ApexTrace-before-$stamp.exe") }
}
Get-ChildItem -LiteralPath $stage -File -Filter '*.pdb' | Remove-Item
if (-not (Get-ChildItem -LiteralPath $stage -Force)) { [IO.Directory]::Delete($stage) }
Write-Host "Published $installed"
Write-Host "Portable package $package"
Write-Host "SHA256 $hash"
if ($hadZip) { Write-Host "Previous release $backup" }
