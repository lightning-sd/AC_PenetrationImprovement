param([string]$GameRoot = $env:AICOMI_GAME_ROOT)
$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($GameRoot)) {
    throw 'Usage: .\Build.ps1 -GameRoot "D:\Games\Aicomi"'
}
$GameRoot = (Resolve-Path -LiteralPath $GameRoot).Path
$project = Join-Path $PSScriptRoot 'src\AC_PenetrationImprovement.csproj'
& dotnet build $project -c Release --nologo "-p:GameRoot=$GameRoot"
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
$dll = Join-Path $PSScriptRoot 'src\bin\Release\net6.0\AC_PenetrationImprovement.dll'
$destination = Join-Path $PSScriptRoot 'artifacts'
New-Item -ItemType Directory -Path $destination -Force | Out-Null
Copy-Item -LiteralPath $dll -Destination (Join-Path $destination 'AC_PenetrationImprovement.dll') -Force
Write-Host 'Build succeeded. DLL: artifacts\AC_PenetrationImprovement.dll'
Write-Host 'Install manually after removing the previous plugin DLL.'

