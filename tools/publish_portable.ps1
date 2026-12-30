param(
    [switch]$SkipWebBuild,
    [string]$OutputDir = "dist"
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot

if (-not $SkipWebBuild) {
    Write-Host "=== [1/5] Building WebView2 UI (web-ui -> wwwroot) ==="
    Push-Location (Join-Path $RepoRoot "web-ui")
    try {
        & npx tsc --noEmit
        if ($LASTEXITCODE -ne 0) {
            throw "tsc --noEmit failed with exit code $LASTEXITCODE"
        }
        & npm run build
        if ($LASTEXITCODE -ne 0) {
            throw "npm run build failed with exit code $LASTEXITCODE"
        }
    }
    finally {
        Pop-Location
    }
}
else {
    Write-Host "=== [1/5] Skipping web-ui build (-SkipWebBuild) ==="
}

$RepoWwwRoot = Join-Path $RepoRoot "wwwroot"
$RepoIndex = Join-Path $RepoWwwRoot "index.html"
$RepoAssets = Join-Path $RepoWwwRoot "assets"
if (-not (Test-Path $RepoIndex -PathType Leaf)) {
    throw "Missing wwwroot\index.html at $RepoIndex"
}
if (-not (Test-Path $RepoAssets -PathType Container)) {
    throw "Missing wwwroot\assets directory at $RepoAssets"
}

if ([System.IO.Path]::IsPathRooted($OutputDir)) {
    $OutRoot = $OutputDir
}
else {
    $OutRoot = Join-Path $RepoRoot $OutputDir
}

$StageParent = Join-Path $OutRoot "staging"
$StageDir = Join-Path $StageParent "CustomTouchpad"
$ZipPath = Join-Path $OutRoot "CustomTouchpad-win-x64-portable.zip"

if (Test-Path $StageParent) {
    Remove-Item -Path $StageParent -Recurse -Force
}
if (Test-Path $ZipPath) {
    Remove-Item -Path $ZipPath -Force
}
New-Item -ItemType Directory -Path $StageDir -Force | Out-Null

Write-Host "=== [2/5] Publishing self-contained win-x64 package ==="
$Csproj = Join-Path $RepoRoot "CustomTouchpad.csproj"
& dotnet publish $Csproj -c Release -r win-x64 --self-contained true -o $StageDir
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

Write-Host "=== [3/5] Ensuring wwwroot and offline docs are present ==="
$StageWwwRoot = Join-Path $StageDir "wwwroot"
if (-not (Test-Path (Join-Path $StageWwwRoot "index.html") -PathType Leaf) -or -not (Test-Path (Join-Path $StageWwwRoot "assets") -PathType Container)) {
    if (Test-Path $StageWwwRoot) {
        Remove-Item -Path $StageWwwRoot -Recurse -Force
    }
    Copy-Item -Path $RepoWwwRoot -Destination $StageWwwRoot -Recurse -Force
}

$StageJs = @(Get-ChildItem -Path (Join-Path $StageWwwRoot "assets") -Filter "*.js" -File -ErrorAction SilentlyContinue)
$StageCss = @(Get-ChildItem -Path (Join-Path $StageWwwRoot "assets") -Filter "*.css" -File -ErrorAction SilentlyContinue)
if (-not (Test-Path (Join-Path $StageWwwRoot "index.html") -PathType Leaf) -or $StageJs.Count -lt 1 -or $StageCss.Count -lt 1) {
    throw "Published wwwroot is incomplete (index.html, *.js, or *.css missing)."
}

$ReadmeSrc = Join-Path $RepoRoot "README.md"
if (Test-Path $ReadmeSrc -PathType Leaf) {
    Copy-Item -Path $ReadmeSrc -Destination (Join-Path $StageDir "README.md") -Force
}
foreach ($RootDoc in @("LICENSE", "GPL-EXCEPTION.md", "THIRD-PARTY-NOTICES.md", "SECURITY.md", "CODE_SIGNING_POLICY.md")) {
    $RootDocSrc = Join-Path $RepoRoot $RootDoc
    if (Test-Path $RootDocSrc -PathType Leaf) {
        Copy-Item -Path $RootDocSrc -Destination (Join-Path $StageDir $RootDoc) -Force
    }
}
$DocsSrc = Join-Path $RepoRoot "docs"
if (Test-Path $DocsSrc -PathType Container) {
    $StageDocs = Join-Path $StageDir "docs"
    if (Test-Path $StageDocs) {
        Remove-Item -Path $StageDocs -Recurse -Force
    }
    Copy-Item -Path $DocsSrc -Destination $StageDocs -Recurse -Force
}
$OcrHelperSrc = Join-Path $RepoRoot "tools\install_ocr_languages.ps1"
if (Test-Path $OcrHelperSrc -PathType Leaf) {
    Copy-Item -Path $OcrHelperSrc -Destination (Join-Path $StageDir "install_ocr_languages.ps1") -Force
}

Write-Host "=== [4/5] Sanitizing staging folder ==="
$ForbiddenDirs = @(
    "gunluk",
    "sesler",
    "electron-fixture",
    "gorsel-sablonlar",
    "audit",
    ".tmp.driveupload",
    ".tmp.drivedownload"
)
foreach ($d in Get-ChildItem -Path $StageDir -Recurse -Directory -Force -ErrorAction SilentlyContinue) {
    if ($ForbiddenDirs -contains $d.Name.ToLowerInvariant()) {
        Remove-Item -Path $d.FullName -Recurse -Force
    }
}

$ForbiddenFilePatterns = @(
    "^ayarlar\.json",
    "\.windows\.json$",
    "\.notepad\.json$",
    "^profil\.json$",
    "\.bak$",
    "\.lock$",
    "\.tmp$",
    "\.pdb$",
    "^createdump\.exe$",
    "^microsoft\.web\.webview2\..*\.xml$",
    "^previewmock-.*\.js$",
    "^electronfixture\.html$",
    "^electronframefixture\.html$"
)
foreach ($f in Get-ChildItem -Path $StageDir -Recurse -File -Force -ErrorAction SilentlyContinue) {
    $lowName = $f.Name.ToLowerInvariant()
    foreach ($pat in $ForbiddenFilePatterns) {
        if ($lowName -match $pat) {
            Remove-Item -Path $f.FullName -Force
            break
        }
    }
}

Write-Host "=== [5/5] Creating and verifying portable zip ==="
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory(
    $StageDir,
    $ZipPath,
    [System.IO.Compression.CompressionLevel]::Optimal,
    $true
)

$ForbiddenEntryPatterns = @(
    "(^|/)ayarlar\.json",
    "\.windows\.json$",
    "\.notepad\.json$",
    "\.bak$",
    "\.lock$",
    "\.pdb$",
    "(^|/)createdump\.exe$",
    "(^|/)microsoft\.web\.webview2\.[^/]*\.xml$",
    "(^|/)previewmock-[^/]*\.js$",
    "(^|/)gunluk/",
    "(^|/)sesler/",
    "(^|/)electron-fixture/",
    "(^|/)gorsel-sablonlar/",
    "(^|/)audit/"
)

$EntryCount = 0
$HasExe = $false
$HasIndex = $false
$HasJs = $false
$HasCss = $false
$HasReadme = $false
$HasLicense = $false
$HasThirdPartyNotices = $false
$HasQuickStart = $false
$HasBlockMap = $false
$HasOcrHelper = $false
$HasDocImages = $false
$ForbiddenHits = @()

$Zip = [System.IO.Compression.ZipFile]::OpenRead($ZipPath)
try {
    $EntryCount = $Zip.Entries.Count
    foreach ($entry in $Zip.Entries) {
        $norm = $entry.FullName.Replace("\", "/")
        $low = $norm.ToLowerInvariant()
        if ($low -eq "customtouchpad/customtouchpad.exe") { $HasExe = $true }
        if ($low -eq "customtouchpad/wwwroot/index.html") { $HasIndex = $true }
        if ($low -match "^customtouchpad/wwwroot/assets/.*\.js$") { $HasJs = $true }
        if ($low -match "^customtouchpad/wwwroot/assets/.*\.css$") { $HasCss = $true }
        if ($low -eq "customtouchpad/readme.md") { $HasReadme = $true }
        if ($low -eq "customtouchpad/license") { $HasLicense = $true }
        if ($low -eq "customtouchpad/third-party-notices.md") { $HasThirdPartyNotices = $true }
        if ($low -eq "customtouchpad/docs/quick-start.md") { $HasQuickStart = $true }
        if ($low -eq "customtouchpad/docs/block-map.md") { $HasBlockMap = $true }
        if ($low -eq "customtouchpad/install_ocr_languages.ps1") { $HasOcrHelper = $true }
        if ($low -match "^customtouchpad/docs/img/.*\.png$") { $HasDocImages = $true }
        foreach ($pat in $ForbiddenEntryPatterns) {
            if ($low -match $pat) {
                $ForbiddenHits += $norm
                break
            }
        }
    }
}
finally {
    $Zip.Dispose()
}

if (-not $HasExe) { throw "Zip verification failed: CustomTouchpad/CustomTouchpad.exe missing." }
if (-not $HasIndex) { throw "Zip verification failed: CustomTouchpad/wwwroot/index.html missing." }
if (-not $HasJs) { throw "Zip verification failed: CustomTouchpad/wwwroot/assets/*.js missing." }
if (-not $HasCss) { throw "Zip verification failed: CustomTouchpad/wwwroot/assets/*.css missing." }
if (-not $HasReadme) { throw "Zip verification failed: CustomTouchpad/README.md missing." }
if (-not $HasLicense) { throw "Zip verification failed: CustomTouchpad/LICENSE missing." }
if (-not $HasThirdPartyNotices) { throw "Zip verification failed: CustomTouchpad/THIRD-PARTY-NOTICES.md missing." }
if (-not $HasQuickStart) { throw "Zip verification failed: CustomTouchpad/docs/quick-start.md missing." }
if (-not $HasBlockMap) { throw "Zip verification failed: CustomTouchpad/docs/BLOCK-MAP.md missing." }
if (-not $HasOcrHelper) { throw "Zip verification failed: CustomTouchpad/install_ocr_languages.ps1 missing." }
if (-not $HasDocImages) { throw "Zip verification failed: CustomTouchpad/docs/img/*.png missing." }
if ($ForbiddenHits.Count -gt 0) {
    throw "Zip verification failed: forbidden entries found: $($ForbiddenHits -join ', ')"
}

if (Test-Path $StageParent) {
    Remove-Item -Path $StageParent -Recurse -Force
}

$SizeMb = [Math]::Round((Get-Item $ZipPath).Length / 1MB, 2)
Write-Host "PASS: $ZipPath ($SizeMb MB, $EntryCount entries, wwwroot ok, docs ok, block-map ok, ocr ok, doc imgs ok, 0 forbidden files)"
