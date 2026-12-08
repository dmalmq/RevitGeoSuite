<#
.SYNOPSIS
    Where Revit loads machine-wide (all users) add-ins, per Revit year.
.DESCRIPTION
    Dot-source this file. install.ps1, uninstall.ps1 and build-release.ps1 share it, and
    RevitGeoSuite.iss mirrors the same rule for the setup EXE.

    Revit 2026 and earlier read C:\ProgramData\Autodesk\Revit\Addins\<majorYear>.
    Revit 2027 and later read C:\Program Files\Autodesk\Revit\Addins\<majorYear> and no longer read
    ProgramData, so an add-in left there for 2027 silently never loads.

    Point releases that changed the host .NET runtime (2025.5 and 2026.5 on .NET 10) deploy from
    separate bin\Deploy\<RevitYear>\ folders and require .NET 10 payloads, while installing into
    the host major year's Addins\<majorYear> folder (2025 or 2026).
#>

$FirstProgramFilesAddinsYear = 2027

function Get-ProgramFilesRoot {
    if (-not [string]::IsNullOrWhiteSpace($env:ProgramFiles)) {
        return $env:ProgramFiles
    }

    return "C:\Program Files"
}

function Get-ProgramDataRoot {
    if (-not [string]::IsNullOrWhiteSpace($env:ProgramData)) {
        return $env:ProgramData
    }

    return "C:\ProgramData"
}

function Get-RevitMajorYear {
    param([Parameter(Mandatory = $true)][string]$RevitYear)

    $trimmed = $RevitYear.Trim()
    if ($trimmed -match '^(\d{4})(?:\.\d+)?$') {
        return [int]$Matches[1]
    }

    throw "Unsupported RevitYear '$RevitYear'. Expected a four-digit year or point release (e.g. 2024, 2025, 2025.5, 2026, 2026.5, 2027)."
}

function Get-RevitAddinsRoot {
    param([Parameter(Mandatory = $true)][string]$RevitYear)

    $majorYear = Get-RevitMajorYear -RevitYear $RevitYear
    if ($majorYear -ge $FirstProgramFilesAddinsYear) {
        return Join-Path (Get-ProgramFilesRoot) "Autodesk\Revit\Addins\$majorYear"
    }

    return Join-Path (Get-ProgramDataRoot) "Autodesk\Revit\Addins\$majorYear"
}

function Get-StaleRevitAddinsRoot {
    <# The machine-wide folder the selected year does not read, where an earlier install may have left a copy. #>
    param([Parameter(Mandatory = $true)][string]$RevitYear)

    $majorYear = Get-RevitMajorYear -RevitYear $RevitYear
    if ($majorYear -ge $FirstProgramFilesAddinsYear) {
        return Join-Path (Get-ProgramDataRoot) "Autodesk\Revit\Addins\$majorYear"
    }

    return Join-Path (Get-ProgramFilesRoot) "Autodesk\Revit\Addins\$majorYear"
}

function Get-RevitDeployDirectory {
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [Parameter(Mandatory = $true)][string]$RevitYear
    )

    $trimmed = $RevitYear.Trim()
    $null = Get-RevitMajorYear -RevitYear $trimmed
    return Join-Path $RepoRoot "bin\Deploy\$trimmed"
}

function Get-ExpectedTargetFramework {
    param([Parameter(Mandatory = $true)][string]$RevitYear)

    $trimmed = $RevitYear.Trim()
    if ($trimmed -eq '2024') {
        return ".NETFramework,Version=v4.8"
    }
    if ($trimmed -eq '2025' -or $trimmed -eq '2026') {
        return ".NETCoreApp,Version=v8.0"
    }
    if ($trimmed -eq '2025.5' -or $trimmed -eq '2026.5' -or $trimmed -eq '2027') {
        return ".NETCoreApp,Version=v10.0"
    }

    $majorYear = Get-RevitMajorYear -RevitYear $trimmed
    if ($majorYear -le 2024) {
        return ".NETFramework,Version=v4.8"
    }

    throw "Unsupported RevitYear '$RevitYear'. Add its expected target framework in install/RevitAddinPaths.ps1."
}

function Get-AssemblyTargetFramework {
    <# Reads TargetFrameworkAttribute from a .NET PE assembly without loading it into the current runtime. #>
    param([Parameter(Mandatory = $true)][string]$AssemblyPath)

    if (-not (Test-Path -LiteralPath $AssemblyPath)) {
        throw "Assembly not found: $AssemblyPath"
    }

    $bytes = [System.IO.File]::ReadAllBytes($AssemblyPath)
    $ascii = [System.Text.Encoding]::ASCII.GetString($bytes)
    $regexMatches = [System.Text.RegularExpressions.Regex]::Matches(
        $ascii,
        '\x01\x00[\s\S](\.(?:NETFramework|NETCoreApp|NETStandard),Version=v\d+\.\d+(?:\.\d+)?)'
    )

    foreach ($match in $regexMatches) {
        $index = $match.Index
        $tfm = $match.Groups[1].Value
        if ($bytes[$index + 2] -ne $tfm.Length) {
            continue
        }

        $after = $index + 3 + $tfm.Length
        $hasNoNamedArgs = ($after + 1 -lt $bytes.Length) -and ($bytes[$after] -eq 0x00) -and ($bytes[$after + 1] -eq 0x00)
        $hasNamedStringArg = ($after + 3 -lt $bytes.Length) -and ($bytes[$after] -eq 0x01) -and ($bytes[$after + 1] -eq 0x00) -and ($bytes[$after + 2] -eq 0x54) -and ($bytes[$after + 3] -eq 0x0E)
        if ($hasNoNamedArgs -or $hasNamedStringArg) {
            return $tfm
        }
    }

    return $null
}

function Write-RevitYearStamp {
    param(
        [Parameter(Mandatory = $true)][string]$Directory,
        [Parameter(Mandatory = $true)][string]$RevitYear
    )

    $trimmed = $RevitYear.Trim()
    $null = Get-RevitMajorYear -RevitYear $trimmed
    $stampPath = Join-Path $Directory "RevitYear.txt"
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText($stampPath, "$trimmed", $utf8NoBom)
    return $stampPath
}

function Assert-RevitPayloadMatchesYear {
    param(
        [Parameter(Mandatory = $true)][string]$SourceDirectory,
        [Parameter(Mandatory = $true)][string]$RevitYear,
        [switch]$RequireYearStamp
    )

    $trimmedYear = $RevitYear.Trim()
    $shellDll = Join-Path $SourceDirectory "RevitGeoSuite.Shell.dll"
    if (-not (Test-Path -LiteralPath $shellDll)) {
        throw "Expected build output was not found at $shellDll. Build with -p:RevitYear=$trimmedYear first, or pass -SourceDirectory to a matching build output folder."
    }

    $stampPath = Join-Path $SourceDirectory "RevitYear.txt"
    if (Test-Path -LiteralPath $stampPath) {
        $rawStamp = Get-Content -LiteralPath $stampPath -Raw
        $stampedYear = if ($null -ne $rawStamp) { $rawStamp.Trim() } else { "" }
        if ($stampedYear -ne $trimmedYear) {
            throw "Payload in '$SourceDirectory' is stamped for Revit $stampedYear (RevitYear.txt), not Revit $trimmedYear. Build or stage the payload for Revit $trimmedYear first."
        }
    }
    elseif ($RequireYearStamp) {
        throw "Payload in '$SourceDirectory' is missing RevitYear.txt. Run build-release.ps1 -RevitYear $trimmedYear first."
    }

    $expectedTfm = Get-ExpectedTargetFramework -RevitYear $trimmedYear
    $actualTfm = Get-AssemblyTargetFramework -AssemblyPath $shellDll
    if ([string]::IsNullOrWhiteSpace($actualTfm)) {
        throw "Could not read TargetFrameworkAttribute from '$shellDll'. Refusing to package or install an unverified payload for Revit $trimmedYear."
    }
    if ($actualTfm -ne $expectedTfm) {
        throw "Payload target framework mismatch in '$shellDll': found '$actualTfm', but Revit $trimmedYear requires '$expectedTfm'. Build with -p:RevitYear=$trimmedYear."
    }
}

function Get-AddinManifestContents {
    param(
        [Parameter(Mandatory = $true)][string]$TemplatePath,
        [Parameter(Mandatory = $true)][string]$RevitYear
    )

    if (-not (Test-Path -LiteralPath $TemplatePath)) {
        throw "Cannot find .addin template at $TemplatePath."
    }

    return (Get-Content -LiteralPath $TemplatePath -Raw).Replace("__ADDINS_ROOT__", (Get-RevitAddinsRoot -RevitYear $RevitYear))
}
