param(
    [ValidateSet("fast", "accept", "release")]
    [string]$Mode = "fast",
    [switch]$SkipBuild
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $RepoRoot

$Steps = @()
$Overall = "PASS"
$RunSw = [System.Diagnostics.Stopwatch]::StartNew()

function Write-Verdict {
    param([string]$Status)
    $RunSw.Stop()
    $VerdictDir = Join-Path $RepoRoot "audit"
    if (-not (Test-Path $VerdictDir)) {
        New-Item -ItemType Directory -Path $VerdictDir -Force | Out-Null
    }
    $VerdictPath = Join-Path $VerdictDir "qa_verdict.json"
    $Obj = [ordered]@{
        mode = $Mode
        overall = $Status
        timestamp_utc = [DateTime]::UtcNow.ToString("o")
        total_ms = $RunSw.ElapsedMilliseconds
        steps = $Steps
    }
    $Json = $Obj | ConvertTo-Json -Depth 6
    [System.IO.File]::WriteAllText($VerdictPath, $Json, (New-Object System.Text.UTF8Encoding($false)))
    Write-Host "VERDICT: $Status ($($RunSw.ElapsedMilliseconds) ms) -> $VerdictPath"
}

function Invoke-Gate {
    param(
        [string]$Name,
        [scriptblock]$Action
    )
    Write-Host "=== [$Name] ==="
    $Sw = [System.Diagnostics.Stopwatch]::StartNew()
    $Ok = $true
    $Detail = ""
    try {
        $Result = & $Action
        if ($Result -is [string] -and $Result.Length -gt 0) {
            $Detail = $Result
        }
    }
    catch {
        $Ok = $false
        $Detail = $_.Exception.Message
        Write-Host "FAIL [$Name]: $Detail" -ForegroundColor Red
    }
    $Sw.Stop()
    $script:Steps += [ordered]@{
        name = $Name
        passed = $Ok
        elapsed_ms = $Sw.ElapsedMilliseconds
        detail = $Detail
    }
    if (-not $Ok) {
        $script:Overall = "FAIL"
        Write-Verdict -Status "FAIL"
        Pop-Location
        exit 1
    }
    Write-Host "PASS [$Name] ($($Sw.ElapsedMilliseconds) ms) $Detail" -ForegroundColor Green
}

try {
    # 1. Static ConfigureAwait(false) gate in UI layers
    Invoke-Gate "static_configure_await_gate" {
        $Dirs = @("src\UiBridge", "src\UiHost", "src\Overlay") | ForEach-Object { Join-Path $RepoRoot $_ } | Where-Object { Test-Path $_ }
        $Hits = @()
        foreach ($d in $Dirs) {
            $Matches = Select-String -Path (Join-Path $d "*.cs") -Pattern 'ConfigureAwait\(false\)' -ErrorAction SilentlyContinue
            if ($Matches) {
                $Hits += $Matches | ForEach-Object { "$($_.Filename):$($_.LineNumber)" }
            }
        }
        if ($Hits.Count -gt 0) {
            throw "Forbidden ConfigureAwait(false) found: $($Hits -join ', ')"
        }
        "0 hits"
    }

    # 2. Protected files gate
    Invoke-Gate "static_protected_files_gate" {
        $Protected = @("src/Core/tusmakrosu.cs", "src/Core/makro.cs", "CustomTouchpad.csproj", "ayarlar.json", "src/Core/kopru.cs", "calisma-hafizasi.md")
        $Changed = @(git diff --name-only 2>$null)
        if ($LASTEXITCODE -ne 0) {
            throw "git diff failed with exit code $LASTEXITCODE"
        }
        $Violations = @()
        foreach ($f in $Changed) {
            $Norm = $f.Trim().Replace("\", "/")
            if ($Protected -contains $Norm) {
                $Violations += $Norm
            }
        }
        if ($Violations.Count -gt 0) {
            throw "Protected files modified: $($Violations -join ', ')"
        }
        "0 protected files touched"
    }

    # 3. UTF-8 hygiene gate (no U+FFFD in modified/new text source files)
    Invoke-Gate "static_utf8_hygiene_gate" {
        $StatusLines = @(git status --porcelain 2>$null)
        $Bad = @()
        $Checked = 0
        foreach ($line in $StatusLines) {
            if ($line.Length -lt 4) { continue }
            $PathPart = $line.Substring(3).Trim().Trim('"')
            if ($PathPart -match ' -> ') {
                $PathPart = ($PathPart -split ' -> ')[-1].Trim().Trim('"')
            }
            if ($PathPart -notmatch '\.(cs|ts|tsx|ps1)$') { continue }
            $Full = Join-Path $RepoRoot $PathPart
            if (-not (Test-Path $Full -PathType Leaf)) { continue }
            $Checked++
            $Text = [System.IO.File]::ReadAllText($Full, [System.Text.Encoding]::UTF8)
            if ($Text.IndexOf([char]0xFFFD) -ge 0) {
                $Bad += $PathPart
            }
        }
        if ($Bad.Count -gt 0) {
            throw "U+FFFD replacement char found in: $($Bad -join ', ')"
        }
        "$Checked files clean"
    }

    $ExePath = Join-Path $RepoRoot "bin\codex\CustomTouchpad.exe"
    $ManifestPath = Join-Path $RepoRoot "web-ui\src\bridge\manifest.generated.ts"

    function Invoke-WinExe {
        param([string[]]$Arguments)
        $TmpOut = [System.IO.Path]::GetTempFileName()
        $TmpErr = [System.IO.Path]::GetTempFileName()
        try {
            $Proc = Start-Process -FilePath $ExePath -ArgumentList $Arguments -NoNewWindow -Wait -PassThru -RedirectStandardOutput $TmpOut -RedirectStandardError $TmpErr
            $OutText = ""
            $ErrText = ""
            if (Test-Path $TmpOut) { $OutText = [System.IO.File]::ReadAllText($TmpOut, [System.Text.Encoding]::UTF8) }
            if (Test-Path $TmpErr) { $ErrText = [System.IO.File]::ReadAllText($TmpErr, [System.Text.Encoding]::UTF8) }
            return [PSCustomObject]@{
                ExitCode = $Proc.ExitCode
                StdOut = $OutText
                StdErr = $ErrText
            }
        }
        finally {
            Remove-Item $TmpOut, $TmpErr -Force -ErrorAction SilentlyContinue
        }
    }

    # 4. Web UI typecheck and build
    if (-not $SkipBuild) {
        Invoke-Gate "webui_typecheck_and_build" {
            Push-Location (Join-Path $RepoRoot "web-ui")
            try {
                $TscOut = & npx tsc --noEmit 2>&1
                if ($LASTEXITCODE -ne 0) {
                    $TscMsg = ($TscOut | Select-Object -First 20 | Out-String).Trim()
                    throw "tsc --noEmit failed (exit $LASTEXITCODE): $TscMsg"
                }
                $BuildOut = & npm run build 2>&1
                if ($LASTEXITCODE -ne 0) {
                    $BuildMsg = ($BuildOut | Select-Object -Last 20 | Out-String).Trim()
                    throw "npm run build failed (exit $LASTEXITCODE): $BuildMsg"
                }
            }
            finally {
                Pop-Location
            }
            "tsc + vite build ok"
        }

        # 5. .NET Release build to bin\codex
        Invoke-Gate "dotnet_release_build" {
            Get-Process -Name @("CustomTouchpad", "N") -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
            Start-Sleep -Milliseconds 300
            $BuildOut = & dotnet build (Join-Path $RepoRoot "CustomTouchpad.csproj") -c Release -o (Join-Path $RepoRoot "bin\codex") --no-incremental --nologo -v minimal 2>&1
            if ($LASTEXITCODE -ne 0) {
                $Errs = ($BuildOut | Select-String -Pattern "error CS|error " | Select-Object -First 15 | Out-String).Trim()
                throw "dotnet build failed (exit $LASTEXITCODE): $Errs"
            }
            "bin\codex\CustomTouchpad.exe built"
        }
    }

    # 6. Bridge manifest sync gate
    Invoke-Gate "bridge_manifest_sync_gate" {
        if (-not (Test-Path $ExePath)) { throw "Missing executable: $ExePath" }
        $Res = Invoke-WinExe -Arguments @("--check-bridge-manifest", $ManifestPath)
        $Text = ($Res.StdOut + "`n" + $Res.StdErr).Trim()
        if ($Res.ExitCode -ne 0) { throw "Manifest check failed (exit $($Res.ExitCode)): $Text" }
        $Text
    }

    # 7. Layer 1: --self-test
    Invoke-Gate "layer1_self_test" {
        $Res = Invoke-WinExe -Arguments @("--self-test")
        $Lines = @($Res.StdOut -split "`r?`n" | Where-Object { $_ -ne "" })
        $Summary = if ($Lines.Count -gt 0) { $Lines[-1].Trim() } else { "" }
        if ($Res.ExitCode -ne 0) {
            $Fails = (@($Lines | Where-Object { $_ -match '^FAIL ' }) -join " | ")
            if (-not $Fails) { $Fails = ($Res.StdErr).Trim() }
            throw "self-test failed (exit $($Res.ExitCode)): $Fails"
        }
        $Summary
    }

    # 8. Layer 2A: --sta-lifecycle-test
    Invoke-Gate "layer2a_sta_lifecycle" {
        $Res = Invoke-WinExe -Arguments @("--sta-lifecycle-test")
        $Lines = @($Res.StdOut -split "`r?`n" | Where-Object { $_ -ne "" })
        $Summary = if ($Lines.Count -gt 0) { $Lines[-1].Trim() } else { "" }
        if ($Res.ExitCode -ne 0) {
            $Fails = (@($Lines | Where-Object { $_ -match '^FAIL ' }) -join " | ")
            if (-not $Fails) { $Fails = ($Res.StdErr).Trim() }
            throw "sta-lifecycle-test failed (exit $($Res.ExitCode)): $Fails"
        }
        $Summary
    }

    # 8A. Layer 2B: WebView2 CDP smoke & geometric invariants
    Invoke-Gate "layer2b_webview2_cdp_smoke" {
        $CdpScript = Join-Path $RepoRoot "tools\cdp_smoke.mjs"
        $Out = & node $CdpScript --exe $ExePath --port 9333 2>&1
        $Code = $LASTEXITCODE
        $Lines = @($Out | ForEach-Object { [string]$_ } | Where-Object { $_ -ne "" })
        $Summary = if ($Lines.Count -gt 0) { $Lines[-1].Trim() } else { "" }
        if ($Code -ne 0) {
            $Fails = (@($Lines | Where-Object { $_ -match '^FAIL ' }) -join " | ")
            if (-not $Fails) { $Fails = ($Lines | Out-String).Trim() }
            throw "cdp_smoke failed (exit $Code): $Fails"
        }
        $Summary
    }

    # 8B. Layer 3: --os-gauntlet (accept & release)
    if ($Mode -eq "accept" -or $Mode -eq "release") {
        Invoke-Gate "layer3_os_gauntlet" {
            Write-Host "Starting OS Gauntlet in 2 seconds (press Esc to abort)..." -ForegroundColor Yellow
            Start-Sleep -Seconds 2
            $Res = Invoke-WinExe -Arguments @("--os-gauntlet")
            $Lines = @($Res.StdOut -split "`r?`n" | Where-Object { $_ -ne "" })
            $Summary = if ($Lines.Count -gt 0) { $Lines[-1].Trim() } else { "" }
            if ($Res.ExitCode -eq 2) {
                throw "ABORTED by user (Esc): $Summary"
            }
            if ($Res.ExitCode -ne 0) {
                $Fails = (@($Lines | Where-Object { $_ -match '^FAIL ' }) -join " | ")
                if (-not $Fails) { $Fails = ($Res.StdErr).Trim() }
                throw "os-gauntlet failed (exit $($Res.ExitCode)): $Fails"
            }
            $Summary
        }
    }

    # 9. Release-only full suites
    if ($Mode -eq "release") {
        foreach ($Suite in @("--clipboard-self-test", "--sound-self-test", "--image-self-test", "--windows-self-test")) {
            $GateName = "release_" + $Suite.TrimStart("-").Replace("-", "_")
            Invoke-Gate $GateName {
                $Res = Invoke-WinExe -Arguments @($Suite)
                $Lines = @($Res.StdOut -split "`r?`n" | Where-Object { $_ -ne "" })
                $Summary = if ($Lines.Count -gt 0) { $Lines[-1].Trim() } else { "" }
                if ($Res.ExitCode -ne 0) { throw "$Suite failed (exit $($Res.ExitCode)): $Summary" }
                $Summary
            }
        }
    }

    Write-Verdict -Status "PASS"
    Pop-Location
    exit 0
}
catch {
    Write-Host "FATAL: $($_.Exception.Message)" -ForegroundColor Red
    Write-Verdict -Status "FAIL"
    Pop-Location
    exit 1
}
