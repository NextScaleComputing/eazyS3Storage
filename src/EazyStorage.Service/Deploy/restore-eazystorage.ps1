<#
.SYNOPSIS
    Restores a single-node EazyStorage backup (MariaDB + /app/data + DataProtection-Keys).
    Stop the EazyStorage service before running this script!
#>
param(
    [Parameter(Mandatory = $true)][string]$BackupDir,
    [Parameter(Mandatory = $true)][string]$DataDir,
    [string]$DbHost = "127.0.0.1",
    [int]$DbPort = 3306,
    [string]$DbUser = "root",
    [Parameter(Mandatory = $true)][string]$DbPassword,
    [string]$MariaDbClientPath = "mariadb"
)

$ErrorActionPreference = "Stop"
$sqlFile = Join-Path $BackupDir "database.sql"
$dataSource = Join-Path $BackupDir "data"
if (-not (Test-Path $sqlFile)) { throw "Missing database.sql in '$BackupDir'." }
if (-not (Test-Path $dataSource)) { throw "Missing data/ directory in '$BackupDir'." }

Write-Host "[1/2] Restoring MariaDB database from '$sqlFile'..."
$env:MYSQL_PWD = $DbPassword
try {
    Get-Content -Path $sqlFile -Raw | & $MariaDbClientPath --host=$DbHost --port=$DbPort --user=$DbUser
    if ($LASTEXITCODE -ne 0) { throw "mariadb restore failed with exit code $LASTEXITCODE" }
}
finally {
    Remove-Item Env:MYSQL_PWD -ErrorAction SilentlyContinue
}

Write-Host "[2/2] Restoring storage data and DataProtection-Keys to '$DataDir'..."
New-Item -ItemType Directory -Path $DataDir -Force | Out-Null
robocopy $dataSource $DataDir /MIR /R:2 /W:2 /NFL /NDL /NJH /NJS | Out-Null
if ($LASTEXITCODE -ge 8) { throw "robocopy restore failed with exit code $LASTEXITCODE" }

Write-Host "Restore complete. Start EazyStorage and run an Integrity Scrub via /Dashboard/Operations or POST /api/operations/scrub."
