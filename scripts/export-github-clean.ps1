#Requires -Version 5.1
<#
.SYNOPSIS
    Exports a sanitized, single-commit, zero-history open-source Git repository of GPT Pulse.

.DESCRIPTION
    Copies clean source code, documentation, screenshots, and build scripts to an external target
    directory (-OutDir), optionally stamps a GitHub "<owner>/<repo>" slug across updater manifests
    and documentation (-GitHubRepo), performs a SHA-256 digest-based internal-token leak scan across
    both UTF-8 text and ASCII/UTF-16LE binaries (without embedding any company strings in this script),
    and initializes a fresh single-commit 'main' Git repository with zero historical commits or tags.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\scripts\export-github-clean.ps1 `
        -OutDir "C:\dev\gpt-pulse-github" `
        -GitHubRepo "my-org/gpt-pulse"
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$OutDir,

    [Parameter(Mandatory = $false)]
    [string]$GitHubRepo = "",

    [Parameter(Mandatory = $false)]
    [switch]$IncludeBinaries,

    [Parameter(Mandatory = $false)]
    [string]$GitAuthorName = "GPT Pulse Contributors",

    [Parameter(Mandatory = $false)]
    [string]$GitAuthorEmail = "noreply@users.noreply.github.com"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Definition
$RepoRoot = [System.IO.Path]::GetFullPath((Join-Path $ScriptDir ".."))

if ([string]::IsNullOrWhiteSpace($OutDir)) {
    throw "Parameter -OutDir must not be empty."
}

$ResolvedOut = [System.IO.Path]::GetFullPath($OutDir)
$RepoRootWithSep = $RepoRoot.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
$OutWithSep = $ResolvedOut.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar

if ($ResolvedOut.Equals($RepoRoot, [System.StringComparison]::OrdinalIgnoreCase) -or
    $OutWithSep.StartsWith($RepoRootWithSep, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "Target -OutDir ('$ResolvedOut') must be outside the source repository ('$RepoRoot')."
}

if ([string]::IsNullOrWhiteSpace($GitHubRepo)) {
    $GitHubRepo = ""
} else {
    $GitHubRepo = $GitHubRepo.Trim()
    if ($GitHubRepo.EndsWith(".git", [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Invalid -GitHubRepo '$GitHubRepo'. Omit the trailing '.git' suffix and pass '<owner>/<repo>' (e.g. 'myname/gpt-pulse')."
    }
    $repoSegments = $GitHubRepo.Split('/')
    if ($repoSegments.Count -ne 2 -or
        $GitHubRepo -notmatch '^[A-Za-z0-9][A-Za-z0-9_.-]*/[A-Za-z0-9][A-Za-z0-9_.-]*$' -or
        $GitHubRepo.Contains("..") -or
        $repoSegments[0] -eq "." -or $repoSegments[0] -eq ".." -or
        $repoSegments[1] -eq "." -or $repoSegments[1] -eq ".." -or
        $repoSegments[0].EndsWith(".", [System.StringComparison]::Ordinal) -or
        $repoSegments[1].EndsWith(".", [System.StringComparison]::Ordinal) -or
        $repoSegments[0].Length -gt 100 -or $repoSegments[1].Length -gt 100) {
        throw "Invalid -GitHubRepo '$GitHubRepo'. Expected '<owner>/<repo>' without '.' / '..' segments, '..' substrings, or trailing '.' (e.g. 'myname/gpt-pulse')."
    }
}

if (Test-Path -LiteralPath $ResolvedOut) {
    $existingItems = @(Get-ChildItem -LiteralPath $ResolvedOut -Force)
    if ($existingItems.Count -gt 0) {
        throw "Target directory '$ResolvedOut' already exists and is not empty. Please specify a new or empty directory."
    }
} else {
    New-Item -ItemType Directory -Path $ResolvedOut -Force | Out-Null
}

$Sha256 = [System.Security.Cryptography.SHA256]::Create()
function Get-LowerSha256 {
    param([string]$Text)
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($Text.ToLowerInvariant())
    return ([System.BitConverter]::ToString($Sha256.ComputeHash($bytes))).Replace("-", "").ToLowerInvariant()
}

$ExcludedDirNames = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
foreach ($d in @(
    ".git", ".vs", ".idea", ".vscode", ".build", "DerivedData",
    "dist", "releases", "xcuserdata", "testhome"
)) {
    [void]$ExcludedDirNames.Add($d)
}

$ExcludedDirSha256 = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
[void]$ExcludedDirSha256.Add("7b92c68600471f349d3404101fd3f26f78beb9ce861d7e41efe6cc792f587818")

$ObsoletePathSha256 = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
foreach ($digest in @(
    "fae4968cef472d191975d968cd17494ba1678588025eeab79ccf09083636c4f1",
    "09a94070feb3bb7e87f9d7a599b2dc9beb8a88b4184414f5760cbfec9c14aa38",
    "af9ca63ef6141487f44505e2ea5cecb28ac849b7883b8f80f95ee92dc582a35c",
    "465bcab0fc91eb91ecc710ddaf8fbc636a5730f86c7d4094654c57fec3ccb1e8",
    "0ab5e7573a9449e53bce6e3a749261a48bd02ca518962e7caf6301e83e1f1e4d",
    "5f41cdbac4a3788f077672d7470a805549ec47cddea45718d74f5f742612fec2",
    "9292fbd5fda22e34ee2d3a3a8e9d0e1c437a7ea315cef53e096ed4ee8c9903c7",
    "46a70c60cd3caeb32e85eefb7958f03e89ce89430c4451dd92973d98cd33148a"
)) {
    [void]$ObsoletePathSha256.Add($digest)
}

$AllowedReleaseExes = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
[void]$AllowedReleaseExes.Add("windows/Pulse/ChatGPTPulse.exe")
[void]$AllowedReleaseExes.Add("windows/Pulse/PulseWatch.exe")

function Test-ShouldSkipFile {
    param([string]$RelUnix)

    if ($ObsoletePathSha256.Contains((Get-LowerSha256 -Text $RelUnix))) { return $true }

    $fileName = [System.IO.Path]::GetFileName($RelUnix)
    $ext = [System.IO.Path]::GetExtension($RelUnix)

    if ($fileName -ieq ".DS_Store" -or $fileName -ieq "Thumbs.db") { return $true }
    if ($ext -ieq ".old" -or $ext -ieq ".pdb" -or $ext -ieq ".user") { return $true }

    if ($RelUnix -imatch '^windows/[^/]+\.(exe|png)$') { return $true }
    if ($RelUnix -imatch '^windows/Pulse/[^/]+\.png$') { return $true }

    if ($ext -ieq ".exe") {
        if ($IncludeBinaries -and $AllowedReleaseExes.Contains($RelUnix)) {
            return $false
        }
        return $true
    }

    return $false
}

function Copy-CleanTree {
    param(
        [string]$SourceDir,
        [string]$DestDir,
        [string]$RelPrefix
    )

    $entries = Get-ChildItem -LiteralPath $SourceDir -Force
    foreach ($entry in $entries) {
        $relUnix = if ([string]::IsNullOrEmpty($RelPrefix)) { $entry.Name } else { "$RelPrefix/$($entry.Name)" }

        if ($entry.PSIsContainer) {
            if ($ExcludedDirNames.Contains($entry.Name)) { continue }
            if ($ExcludedDirSha256.Contains((Get-LowerSha256 -Text $entry.Name))) { continue }
            if ($entry.Name.EndsWith(".app", [System.StringComparison]::OrdinalIgnoreCase)) { continue }

            $nextDest = Join-Path $DestDir $entry.Name
            New-Item -ItemType Directory -Path $nextDest -Force | Out-Null
            Copy-CleanTree -SourceDir $entry.FullName -DestDir $nextDest -RelPrefix $relUnix
        } else {
            if (Test-ShouldSkipFile -RelUnix $relUnix) { continue }
            $destFile = Join-Path $DestDir $entry.Name
            Copy-Item -LiteralPath $entry.FullName -Destination $destFile -Force
        }
    }
}

Write-Host "[1/4] Copying sanitized workspace files to '$ResolvedOut'..."
Copy-CleanTree -SourceDir $RepoRoot -DestDir $ResolvedOut -RelPrefix ""

$allDirs = @(Get-ChildItem -LiteralPath $ResolvedOut -Directory -Recurse -Force | Sort-Object { $_.FullName.Length } -Descending)
foreach ($dir in $allDirs) {
    if (@(Get-ChildItem -LiteralPath $dir.FullName -Force).Count -eq 0) {
        Remove-Item -LiteralPath $dir.FullName -Force
    }
}

$Utf8NoBom = New-Object System.Text.UTF8Encoding($false)

if (-not [string]::IsNullOrWhiteSpace($GitHubRepo)) {
    Write-Host "[2/4] Stamping GitHub repository slug '$GitHubRepo'..."

    $stampExtensions = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($e in @(".md", ".json", ".cs", ".swift", ".sh")) {
        [void]$stampExtensions.Add($e)
    }

    $filesToCheck = Get-ChildItem -LiteralPath $ResolvedOut -File -Recurse -Force
    foreach ($f in $filesToCheck) {
        $rel = $f.FullName.Substring($ResolvedOut.Length).TrimStart('\', '/').Replace('\', '/')
        if ($rel -ieq "scripts/export-github-clean.ps1") { continue }
        if (-not $stampExtensions.Contains($f.Extension)) { continue }

        $content = [System.IO.File]::ReadAllText($f.FullName, [System.Text.Encoding]::UTF8)
        $updated = $content

        $updated = $updated.Replace("<your-org>/gpt-pulse", $GitHubRepo)
        $updated = $updated.Replace("<owner>/gpt-pulse", $GitHubRepo)

        if ($rel -ieq "windows/Pulse/Updater.cs") {
            $updated = [System.Text.RegularExpressions.Regex]::Replace(
                $updated,
                '(public\s+(?:static|const)\s+string\s+(?:Default)?GitHubRepo\s*=\s*)"[^"]*"',
                ('${1}"' + $GitHubRepo + '"')
            )
        }

        if ($rel -ieq "macos/GPTPulse/Sources/GPTPulse/UpdateFormat.swift") {
            $updated = [System.Text.RegularExpressions.Regex]::Replace(
                $updated,
                '(static\s+let\s+(?:defaultGitHubRepo|githubRepo)(?:\s*:\s*String)?\s*=\s*)"[^"]*"',
                ('${1}"' + $GitHubRepo + '"')
            )
        }

        if ($rel -ieq "release-manifest.json") {
            $updated = [System.Text.RegularExpressions.Regex]::Replace(
                $updated,
                '("ChatGPTPulse\.exe"\s*:\s*\{[^}]*?"url"\s*:\s*)""',
                ('${1}"https://github.com/' + $GitHubRepo + '/releases/latest/download/ChatGPTPulse.exe"')
            )
            $updated = [System.Text.RegularExpressions.Regex]::Replace(
                $updated,
                '("PulseWatch\.exe"\s*:\s*\{[^}]*?"url"\s*:\s*)""',
                ('${1}"https://github.com/' + $GitHubRepo + '/releases/latest/download/PulseWatch.exe"')
            )
        }

        if ($updated -cne $content) {
            [System.IO.File]::WriteAllText($f.FullName, $updated, $Utf8NoBom)
        }
    }
} else {
    Write-Host "[2/4] No -GitHubRepo provided; keeping neutral '<your-org>/gpt-pulse' placeholders and default updateMode='off'."
}

# Normalize all exported *.sh scripts to pure Unix LF (\n, zero \r bytes) so macOS /bin/bash executes cleanly
$ExportedShellScripts = @(Get-ChildItem -LiteralPath $ResolvedOut -Filter "*.sh" -File -Recurse -Force)
foreach ($shFile in $ExportedShellScripts) {
    $shText = [System.IO.File]::ReadAllText($shFile.FullName, [System.Text.Encoding]::UTF8)
    $lfText = $shText.Replace("`r`n", "`n").Replace("`r", "`n")
    [System.IO.File]::WriteAllText($shFile.FullName, $lfText, $Utf8NoBom)
}

if ($IncludeBinaries) {
    $exportedBuildScript = Join-Path $ResolvedOut "windows\Pulse\build.ps1"
    if (-not (Test-Path -LiteralPath $exportedBuildScript)) {
        throw "Expected Windows build script not found at '$exportedBuildScript'."
    }
    Write-Host "      Rebuilding release binaries via windows\Pulse\build.ps1 so stamped configuration and release-manifest.json SHA-256 digests match..."
    Push-Location $ResolvedOut
    try {
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $exportedBuildScript
        if ($LASTEXITCODE -ne 0) {
            throw "Rebuilding Windows binaries via '$exportedBuildScript' failed with exit code $LASTEXITCODE."
        }
    } finally {
        Pop-Location
    }

    $pulseOutDir = Join-Path $ResolvedOut "windows\Pulse"
    foreach ($extra in @(Get-ChildItem -LiteralPath $pulseOutDir -File -Force)) {
        $relExtra = "windows/Pulse/" + $extra.Name
        if ($extra.Extension -ieq ".old" -or $extra.Extension -ieq ".pdb" -or $extra.Extension -ieq ".user" -or
            $extra.Extension -ieq ".png" -or
            ($extra.Extension -ieq ".exe" -and -not $AllowedReleaseExes.Contains($relExtra))) {
            Remove-Item -LiteralPath $extra.FullName -Force
        }
    }

    foreach ($reqExe in @("windows\Pulse\ChatGPTPulse.exe", "windows\Pulse\PulseWatch.exe")) {
        $reqExePath = Join-Path $ResolvedOut $reqExe
        if (-not (Test-Path -LiteralPath $reqExePath)) {
            throw "Expected rebuilt binary '$reqExePath' was not produced by build.ps1."
        }
    }
}

Write-Host "[3/4] Running SHA-256 forbidden-token leak scan across '$ResolvedOut'..."

# SHA-256 digests of lowercase internal identifiers/domains/endpoints (zero plaintext literals in source)
$ForbiddenSha256 = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
foreach ($h in @(
    "b33c4cc8a483fa7f2eeac607f8da3123afa22bafbeb7eb38af2e9c7d8cb8e4cb",
    "29d12f084bf32454fa835b7596815cc70f857499182a30e57fedc955095b9cb0",
    "7c2c0d890a1a4ea9a4c8c4398d863980552a1dd3d5de72d4d1c08806cfaf171e",
    "9d96d9d5b1addd7e7e6119a23b1e5b5f68545312bfecb21d1cdc6af22b8628b8",
    "920aa435622218809e9eeaa6b09df009d50477fe000fa8add21d709b010e3f76",
    "f78dad229c33cd07280b98664f09099422e30705b5d0791e4f42a536b407de0c",
    "e0c2686066de09b0931ab07093fa6c989ec635f494877084ae1a0e3c7a9089a1",
    "30a6cfe3348b60944c35142e1a3fc4dbf7ea979869d29fd66f312ee1197b1867",
    "e9c038cd1573f021ff49297e5d00ac3c069ba3ba7edaa910b47b4d2c703948df",
    "dee3281e6f462ee26dc4c2ae05adb796f1b47ac291ef3128ddb7ea4971188d56",
    "f52ddfbedea4490862cad2d278413b783a83d5f1a2ba3af27ac34cf6b1d00f6d",
    "7b92c68600471f349d3404101fd3f26f78beb9ce861d7e41efe6cc792f587818",
    "0363ac3e3d1d0a55d9d9d524f55dd85bb6064fac36d1f5f14f6e547b158a7f73",
    "9970db73533bbfe9099e854eba7699851d42e27b800b119ce04bbbfd78606725",
    "99a107fe1d235475f0c05875ff690123a9191ac61d7de2b067e05901ad401cd1",
    "d36b8325dd9ad60ca3e6c22c1412268c00a94d89ce40323f4ee1722aa38afa00",
    "c69f1cfa6714573b8905be94940e258b6746db1e7f35ec5c1384f01907dc5d14"
)) {
    [void]$ForbiddenSha256.Add($h)
}

$RxIdentUnderscore = New-Object System.Text.RegularExpressions.Regex('[A-Za-z0-9_]{3,40}', [System.Text.RegularExpressions.RegexOptions]::Compiled)
$RxIdentAlphaNum   = New-Object System.Text.RegularExpressions.Regex('[A-Za-z0-9]{3,40}', [System.Text.RegularExpressions.RegexOptions]::Compiled)
$RxIdentHyphen     = New-Object System.Text.RegularExpressions.Regex('[A-Za-z0-9_-]{3,48}', [System.Text.RegularExpressions.RegexOptions]::Compiled)
$RxDotPair         = New-Object System.Text.RegularExpressions.Regex('([A-Za-z0-9_]{2,30})(?=\.([A-Za-z0-9_]{2,24}))', [System.Text.RegularExpressions.RegexOptions]::Compiled)
$RxDotPairHyphen   = New-Object System.Text.RegularExpressions.Regex('([A-Za-z0-9_-]{2,36})(?=\.([A-Za-z0-9_-]{2,24}))', [System.Text.RegularExpressions.RegexOptions]::Compiled)
$RxSlashPair       = New-Object System.Text.RegularExpressions.Regex('/([A-Za-z0-9_]{2,24})(?=/([A-Za-z0-9_]{2,24}))', [System.Text.RegularExpressions.RegexOptions]::Compiled)
$RxSlashPairHyphen = New-Object System.Text.RegularExpressions.Regex('/([A-Za-z0-9_-]{2,30})(?=/([A-Za-z0-9_-]{2,30}))', [System.Text.RegularExpressions.RegexOptions]::Compiled)

function Find-LeakedCandidates {
    param([string]$Text)

    $candidates = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::Ordinal)
    foreach ($m in $RxIdentUnderscore.Matches($Text)) {
        [void]$candidates.Add($m.Value.ToLowerInvariant())
    }
    foreach ($m in $RxIdentAlphaNum.Matches($Text)) {
        [void]$candidates.Add($m.Value.ToLowerInvariant())
    }
    foreach ($m in $RxIdentHyphen.Matches($Text)) {
        [void]$candidates.Add($m.Value.ToLowerInvariant())
    }
    foreach ($m in $RxDotPair.Matches($Text)) {
        [void]$candidates.Add(($m.Groups[1].Value + "." + $m.Groups[2].Value).ToLowerInvariant())
    }
    foreach ($m in $RxDotPairHyphen.Matches($Text)) {
        [void]$candidates.Add(($m.Groups[1].Value + "." + $m.Groups[2].Value).ToLowerInvariant())
    }
    foreach ($m in $RxSlashPair.Matches($Text)) {
        [void]$candidates.Add(("/" + $m.Groups[1].Value + "/" + $m.Groups[2].Value).ToLowerInvariant())
    }
    foreach ($m in $RxSlashPairHyphen.Matches($Text)) {
        [void]$candidates.Add(("/" + $m.Groups[1].Value + "/" + $m.Groups[2].Value).ToLowerInvariant())
    }

    $hits = New-Object 'System.Collections.Generic.List[string]'
    foreach ($cand in $candidates) {
        if ($cand.Length -eq 64 -and $cand -match '^[0-9a-f]{64}$') { continue }
        $digest = Get-LowerSha256 -Text $cand
        if ($ForbiddenSha256.Contains($digest)) {
            $hits.Add($cand)
        }
    }
    return $hits
}

function Expand-ZlibText {
    param([byte[]]$Data, [int]$Offset, [int]$Count)
    if ($Count -le 2) { return "" }
    try {
        $ms = New-Object System.IO.MemoryStream($Data, ($Offset + 2), ($Count - 2), $false)
        $ds = New-Object System.IO.Compression.DeflateStream($ms, [System.IO.Compression.CompressionMode]::Decompress)
        $sr = New-Object System.IO.StreamReader($ds, [System.Text.Encoding]::UTF8)
        try {
            return $sr.ReadToEnd()
        } finally {
            $sr.Dispose()
            $ds.Dispose()
            $ms.Dispose()
        }
    } catch {
        return ""
    }
}

function Get-PngMetadataTexts {
    param([byte[]]$Bytes)
    $texts = New-Object 'System.Collections.Generic.List[string]'
    if ($null -eq $Bytes -or $Bytes.Length -lt 8) { return $texts }
    if ($Bytes[0] -ne 0x89 -or $Bytes[1] -ne 0x50 -or $Bytes[2] -ne 0x4E -or $Bytes[3] -ne 0x47 -or
        $Bytes[4] -ne 0x0D -or $Bytes[5] -ne 0x0A -or $Bytes[6] -ne 0x1A -or $Bytes[7] -ne 0x0A) {
        return $texts
    }
    $pos = 8
    while ($pos + 12 -le $Bytes.Length) {
        $len = ([int]$Bytes[$pos] -shl 24) -bor ([int]$Bytes[$pos + 1] -shl 16) -bor ([int]$Bytes[$pos + 2] -shl 8) -bor [int]$Bytes[$pos + 3]
        if ($len -lt 0 -or ($pos + 12 + $len) -gt $Bytes.Length) { break }
        $type = [System.Text.Encoding]::ASCII.GetString($Bytes, $pos + 4, 4)
        $dataStart = $pos + 8
        if ($type -ceq "tEXt" -and $len -gt 0) {
            $texts.Add([System.Text.Encoding]::GetEncoding("ISO-8859-1").GetString($Bytes, $dataStart, $len))
        } elseif ($type -ceq "zTXt" -and $len -gt 2) {
            $nulIdx = [Array]::IndexOf($Bytes, [byte]0, $dataStart, $len)
            if ($nulIdx -ge $dataStart -and ($nulIdx + 2) -lt ($dataStart + $len)) {
                $texts.Add([System.Text.Encoding]::GetEncoding("ISO-8859-1").GetString($Bytes, $dataStart, ($nulIdx - $dataStart)))
                $compOffset = $nulIdx + 2
                $compLen = ($dataStart + $len) - $compOffset
                $expanded = Expand-ZlibText -Data $Bytes -Offset $compOffset -Count $compLen
                if (-not [string]::IsNullOrEmpty($expanded)) { $texts.Add($expanded) }
            }
        } elseif ($type -ceq "iTXt" -and $len -gt 3) {
            $nul1 = [Array]::IndexOf($Bytes, [byte]0, $dataStart, $len)
            if ($nul1 -ge $dataStart -and ($nul1 + 3) -le ($dataStart + $len)) {
                $texts.Add([System.Text.Encoding]::UTF8.GetString($Bytes, $dataStart, ($nul1 - $dataStart)))
                $compFlag = $Bytes[$nul1 + 1]
                $remStart = $nul1 + 3
                $remLen = ($dataStart + $len) - $remStart
                $nul2 = if ($remLen -gt 0) { [Array]::IndexOf($Bytes, [byte]0, $remStart, $remLen) } else { -1 }
                if ($nul2 -ge $remStart) {
                    $rem2Start = $nul2 + 1
                    $rem2Len = ($dataStart + $len) - $rem2Start
                    $nul3 = if ($rem2Len -gt 0) { [Array]::IndexOf($Bytes, [byte]0, $rem2Start, $rem2Len) } else { -1 }
                    if ($nul3 -ge $rem2Start) {
                        $txtStart = $nul3 + 1
                        $txtLen = ($dataStart + $len) - $txtStart
                        if ($txtLen -gt 0) {
                            if ($compFlag -eq 1) {
                                $expanded = Expand-ZlibText -Data $Bytes -Offset $txtStart -Count $txtLen
                                if (-not [string]::IsNullOrEmpty($expanded)) { $texts.Add($expanded) }
                            } else {
                                $texts.Add([System.Text.Encoding]::UTF8.GetString($Bytes, $txtStart, $txtLen))
                            }
                        }
                    }
                }
            }
        }
        $pos += 12 + $len
        if ($type -ceq "IEND") { break }
    }
    return $texts
}

$BinaryExtensions = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
foreach ($be in @(".png", ".jpg", ".jpeg", ".gif", ".ico", ".icns", ".exe", ".dll", ".tar", ".zip", ".gz", ".pdf")) {
    [void]$BinaryExtensions.Add($be)
}

$Leaks = New-Object 'System.Collections.Generic.List[string]'
$ExportedFiles = Get-ChildItem -LiteralPath $ResolvedOut -File -Recurse -Force

foreach ($ef in $ExportedFiles) {
    $relPath = $ef.FullName.Substring($ResolvedOut.Length).TrimStart('\', '/').Replace('\', '/')
    $bytes = [System.IO.File]::ReadAllBytes($ef.FullName)

    if (-not $BinaryExtensions.Contains($ef.Extension)) {
        $text = [System.Text.Encoding]::UTF8.GetString($bytes)
        foreach ($hit in (Find-LeakedCandidates -Text $text)) {
            $Leaks.Add("$relPath (matched '$hit')")
        }
    } else {
        $binHits = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
        $asciiText = [System.Text.Encoding]::ASCII.GetString($bytes)
        $utf8Text = [System.Text.Encoding]::UTF8.GetString($bytes)
        $utf16EvenText = [System.Text.Encoding]::Unicode.GetString($bytes)
        foreach ($hit in (Find-LeakedCandidates -Text $asciiText)) { [void]$binHits.Add($hit) }
        foreach ($hit in (Find-LeakedCandidates -Text $utf8Text)) { [void]$binHits.Add($hit) }
        foreach ($hit in (Find-LeakedCandidates -Text $utf16EvenText)) { [void]$binHits.Add($hit) }
        if ($bytes.Length -gt 1) {
            $utf16OddText = [System.Text.Encoding]::Unicode.GetString($bytes, 1, ($bytes.Length - 1))
            foreach ($hit in (Find-LeakedCandidates -Text $utf16OddText)) { [void]$binHits.Add($hit) }
        }
        if ($ef.Extension -ieq ".png") {
            foreach ($chunkText in (Get-PngMetadataTexts -Bytes $bytes)) {
                foreach ($hit in (Find-LeakedCandidates -Text $chunkText)) { [void]$binHits.Add($hit) }
            }
        }
        foreach ($hit in $binHits) {
            $Leaks.Add("$relPath [binary] (matched '$hit')")
        }
    }
}

if ($Leaks.Count -gt 0) {
    $report = ($Leaks | ForEach-Object { "  - $_" }) -join [Environment]::NewLine
    throw ("Forbidden internal keyword leak scan FAILED! Found $($Leaks.Count) match(es):`n$report")
}

Write-Host "      Leak scan passed (0 matches across $($ExportedFiles.Count) files)."

Write-Host "[4/4] Initializing fresh single-commit Git repository on branch 'main'..."

Push-Location $ResolvedOut
try {
    & git init -b main 2>$null | Out-Null
    if ($LASTEXITCODE -ne 0) {
        & git init | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "git init failed." }
        & git checkout -b main | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "git checkout -b main failed." }
    }

    & git config user.name $GitAuthorName
    if ($LASTEXITCODE -ne 0) { throw "git config user.name failed." }
    & git config user.email $GitAuthorEmail
    if ($LASTEXITCODE -ne 0) { throw "git config user.email failed." }
    & git config core.autocrlf false
    if ($LASTEXITCODE -ne 0) { throw "git config core.autocrlf failed." }

    & git add -A
    if ($LASTEXITCODE -ne 0) { throw "git add -A failed." }

    foreach ($shFile in $ExportedShellScripts) {
        $relSh = $shFile.FullName.Substring($ResolvedOut.Length).TrimStart('\', '/').Replace('\', '/')
        & git update-index --chmod=+x -- $relSh
        if ($LASTEXITCODE -ne 0) { throw "git update-index --chmod=+x failed for '$relSh'." }
    }

    & git commit -m "Initial open-source release of GPT Pulse" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "git commit failed." }

    $commitCount = (& git rev-list --count HEAD).Trim()
    if ($commitCount -ne "1") {
        throw "Expected exactly 1 commit in clean repository, found '$commitCount'."
    }

    $dirtyStatus = @(& git status --porcelain)
    if ($dirtyStatus.Count -gt 0) {
        throw "Expected clean git status in exported repository, found: $($dirtyStatus -join '; ')"
    }
} finally {
    Pop-Location
}

$targetRemoteUrl = if ([string]::IsNullOrWhiteSpace($GitHubRepo)) {
    "https://github.com/<owner>/gpt-pulse.git"
} else {
    "https://github.com/$GitHubRepo.git"
}

Write-Host ""
Write-Host "Clean GitHub export completed successfully!"
Write-Host "  Output directory : $ResolvedOut"
Write-Host "  Commit count     : 1 (zero historical commits, zero tags, zero remotes)"
if ($IncludeBinaries) {
    Write-Host "  Release binaries : rebuilt in windows\Pulse\ with matching release-manifest.json SHA-256 (git-ignored per .gitignore; attach to GitHub Releases)"
}
Write-Host ""
Write-Host "Next steps to publish:"
Write-Host "  cd `"$ResolvedOut`""
Write-Host "  git remote add origin $targetRemoteUrl"
Write-Host "  git push -u origin main"
