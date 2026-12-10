<#
.SYNOPSIS
    Runs the full test suite with coverage and prints merged line coverage.

.DESCRIPTION
    Each source line counts once, covered if any test project covered it.
    Coverage is collected per test project (coverlet.collector via
    `dotnet test --collect:"XPlat Code Coverage"`) and merged by source
    line, so Core code exercised by both projects is not double-counted.

.EXAMPLE
    pwsh tools/coverage.ps1
#>
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path $PSScriptRoot -Parent

Get-ChildItem -Path (Join-Path $repoRoot 'tests') -Recurse -Directory -Filter 'TestResults' |
    Remove-Item -Recurse -Force -ErrorAction SilentlyContinue

Push-Location $repoRoot
try {
    dotnet test --collect:"XPlat Code Coverage" 2>&1 |
        Select-String -Pattern 'Passed!|Failed!|error'

    $files = Get-ChildItem -Path (Join-Path $repoRoot 'tests') -Recurse -Filter 'coverage.cobertura.xml'
    if (-not $files) { throw 'No coverage.cobertura.xml produced.' }

    $merged = @{}
    foreach ($file in $files) {
        [xml]$xml = Get-Content $file.FullName
        foreach ($package in $xml.coverage.packages.package) {
            foreach ($class in $package.classes.class) {
                $segments = $class.filename -split '\\'
                $key = if ($segments.Count -ge 2) { $segments[-2] + '\' + $segments[-1] } else { $class.filename }
                if (-not $merged.ContainsKey($key)) { $merged[$key] = @{} }
                foreach ($line in $class.lines.line) {
                    $number = [int]$line.number
                    $hits = [int]$line.hits
                    if (-not $merged[$key].ContainsKey($number) -or $merged[$key][$number] -lt $hits) {
                        $merged[$key][$number] = $hits
                    }
                }
            }
        }
    }

    $total = 0; $covered = 0
    foreach ($fileLines in $merged.Values) {
        foreach ($hits in $fileLines.Values) {
            $total++
            if ($hits -gt 0) { $covered++ }
        }
    }

    Write-Host ('MERGED LINE COVERAGE: {0}/{1} = {2:P1}' -f $covered, $total, ($covered / $total))
}
finally {
    Pop-Location
}