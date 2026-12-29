param(
    [string[]]$Languages = @(),
    [switch]$ListOnly
)

$ErrorActionPreference = "Stop"

Write-Host "=== CustomTouchpad - Windows OCR Language Pack Helper ==="
Write-Host ""
Write-Host "IMPORTANT: Windows downloads OCR language packs through Windows Update."
Write-Host "If Windows Update is disabled or paused by policy, installation will fail"
Write-Host "with error 0x800F081F (-2146498529)."
Write-Host ""

$wuSvc = Get-Service -Name "wuauserv" -ErrorAction SilentlyContinue
if ($null -ne $wuSvc -and $wuSvc.StartType -eq "Disabled") {
    Write-Warning "Windows Update service (wuauserv) is currently DISABLED. Enable it before installing OCR packs to avoid error 0x800F081F (-2146498529)."
    Write-Host ""
}

Write-Host "Checking installed OCR language packs..."
try {
    $installed = @(Get-WindowsCapability -Online | Where-Object { $_.Name -like 'Language.OCR*' -and $_.State -eq 'Installed' })
    if ($installed.Count -eq 0) {
        Write-Host "  (None installed yet)"
    }
    else {
        foreach ($cap in $installed) {
            Write-Host "  [Installed] $($cap.Name)"
        }
    }
}
catch {
    Write-Warning "Could not query installed OCR capabilities (run PowerShell as Administrator to install/inspect): $($_.Exception.Message)"
}

if ($ListOnly) {
    exit 0
}

$Presets = @(
    @{ Tag = "en-US"; Label = "English (United States)" },
    @{ Tag = "tr-TR"; Label = "Turkish (Turkiye)" },
    @{ Tag = "de-DE"; Label = "German (Germany)" },
    @{ Tag = "fr-FR"; Label = "French (France)" },
    @{ Tag = "es-ES"; Label = "Spanish (Spain)" },
    @{ Tag = "ru-RU"; Label = "Russian (Russia)" },
    @{ Tag = "ar-SA"; Label = "Arabic (Saudi Arabia)" }
)

$SelectedTags = New-Object System.Collections.Generic.List[string]
if ($Languages.Count -gt 0) {
    foreach ($tag in $Languages) {
        $clean = $tag.Trim()
        if ($clean) { $SelectedTags.Add($clean) }
    }
}
else {
    Write-Host ""
    Write-Host "Select OCR language packs to install:"
    for ($i = 0; $i -lt $Presets.Count; $i++) {
        Write-Host ("  [{0}] {1} ({2})" -f ($i + 1), $Presets[$i].Label, $Presets[$i].Tag)
    }
    Write-Host ""
    $rawChoice = Read-Host "Enter comma-separated numbers or BCP-47 tags (leave blank to skip)"
    if ([string]::IsNullOrWhiteSpace($rawChoice)) {
        Write-Host "No language packs selected. Exiting."
        exit 0
    }
    foreach ($part in $rawChoice.Split(",")) {
        $token = $part.Trim()
        if (-not $token) { continue }
        $num = 0
        if ([int]::TryParse($token, [ref]$num) -and $num -ge 1 -and $num -le $Presets.Count) {
            $SelectedTags.Add($Presets[$num - 1].Tag)
        }
        else {
            $SelectedTags.Add($token)
        }
    }
}

if ($SelectedTags.Count -eq 0) {
    Write-Host "No valid language tags provided. Exiting."
    exit 0
}

$Identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$Principal = New-Object Security.Principal.WindowsPrincipal($Identity)
if (-not $Principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Error "Administrator privileges are required to install Windows OCR language packs. Re-run this script in an elevated PowerShell window."
    exit 1
}

foreach ($tag in $SelectedTags) {
    $capName = "Language.OCR~~~$tag~0.0.1.0"
    Write-Host "Installing $capName ..."
    try {
        Add-WindowsCapability -Online -Name $capName | Out-Null
        Write-Host "  [OK] Installed $tag"
    }
    catch {
        $msg = $_.Exception.Message
        if ($msg -match "0x800F081F" -or $msg -match "-2146498529") {
            Write-Warning "Failed to install $tag (error 0x800F081F / -2146498529). Make sure Windows Update is enabled, not paused, and not blocked by policy, then retry."
        }
        else {
            Write-Warning "Failed to install $tag : $msg"
        }
    }
}

Write-Host ""
Write-Host "Done. Restart CustomTouchpad if open so newly installed OCR languages appear."
