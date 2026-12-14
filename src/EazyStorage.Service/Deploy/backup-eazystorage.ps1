<#
.SYNOPSIS
    Creates a consistent single-node backup of EazyStorage (MariaDB + /app/data + DataProtection-Keys).
.EXAMPLE
    .\backup-eazystorage.ps1 -OutputDir "D:\Backups\EazyStorage" -DataDir "C:\EazyStorage\data" -DbHost "127.0.0.1" -DbPassword "secret"
#>
param(
    [Parameter(Mandatory = $true)][string]$OutputDir,
    [Parameter(Mandatory = $true)][string]$DataDir,
    [string]$DbHost = "127.0.0.1",
    [int]$DbPort = 3306,
    [string]$DbName = "eazystorage",
    [string]$DbUser = "root",
    [Parameter(Mandatory = $true)][string]$DbPassword,
    [string]$MariaDbDumpPath = "mariadb-dump"
)

$ErrorActionPreference = "Stop"
$timestamp = (Get-Date).ToUniversalTime().ToString("yyyyMMddTHHmmssZ")
$backupPath = Join-Path $OutputDir "eazystorage-backup-$timestamp"
New-Item -ItemType Directory -Path $backupPath -Force | Out-Null

Write-Host "[1/3] Dumping MariaDB database '$DbName'..."
$sqlFile = Join-Path $backupPath "database.sql"
$env:MYSQL_PWD = $DbPassword
try {
    & $MariaDbDumpPath --host=$DbHost --port=$DbPort --user=$DbUser --single-transaction --routines --triggers --databases $DbName --result-file=$sqlFile
    if ($LASTEXITCODE -ne 0) { throw "mariadb-dump failed with exit code $LASTEXITCODE" }
}
finally {
    Remove-Item Env:MYSQL_PWD -ErrorAction SilentlyContinue
}

Write-Host "[2/3] Copying storage data and DataProtection-Keys from '$DataDir'..."
$dataBackup = Join-Path $backupPath "data"
if (-not (Test-Path $DataDir)) { throw "DataDir '$DataDir' does not exist." }
robocopy $DataDir $dataBackup /E /R:2 /W:2 /NFL /NDL /NJH /NJS | Out-Null
if ($LASTEXITCODE -ge 8) { throw "robocopy failed with exit code $LASTEXITCODE" }

Write-Host "[3/3] Writing checksum manifest..."
$dpKeys = Get-ChildItem -Path (Join-Path $dataBackup "DataProtection-Keys") -Filter "key-*.xml" -ErrorAction SilentlyContinue
$manifest = [ordered]@{
    CreatedUtc            = (Get-Date).ToUniversalTime().ToString("O")
    Database              = $DbName
    DatabaseDumpBytes     = (Get-Item $sqlFile).Length
    DatabaseDumpSha256    = (Get-FileHash -Path $sqlFile -Algorithm SHA256).Hash
    DataProtectionKeys    = $dpKeys.Count
    Reminder              = "Also back up Storage__Encryption__MasterKey in your secret manager if SSE-S3 is enabled."
}
$manifest | ConvertTo-Json -Depth 4 | Set-Content -Path (Join-Path $backupPath "backup-manifest.json") -Encoding UTF8

Write-Host "Backup complete: $backupPath"
