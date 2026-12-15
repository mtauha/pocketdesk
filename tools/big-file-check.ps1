<#
.SYNOPSIS
  Success criterion 8: a 500 MB file survives download to the phone and upload back (SHA-256 match).

.DESCRIPTION
  1. -Create writes connector-500MB-test.bin (500 MiB of random bytes, the upload limit) into an allowed
     read & write folder and remembers its SHA-256 next to it.
  2. On the iPhone, inside the Home Screen app: download it (Save to Files), then upload that saved copy back
     into the same folder. Connector names it "connector-500MB-test (2).bin".
  3. -Verify hashes every connector-500MB-test*.bin there and compares each with the original.
  4. -Clean removes the test files (only files this script created or the round trip produced).

.EXAMPLE
  .\tools\big-file-check.ps1 -Create -Folder $env:USERPROFILE\Documents
  .\tools\big-file-check.ps1 -Verify -Folder $env:USERPROFILE\Documents
  .\tools\big-file-check.ps1 -Clean  -Folder $env:USERPROFILE\Documents
#>
param(
    [Parameter(Mandatory)][string]$Folder,
    [switch]$Create,
    [switch]$Verify,
    [switch]$Clean,
    [long]$SizeBytes = 500MB
)

$ErrorActionPreference = 'Stop'
$name = 'connector-500MB-test'
$original = Join-Path $Folder "$name.bin"
$hashFile = Join-Path $Folder "$name.sha256"

if ($Create) {
    if (Test-Path $original) { throw "$original already exists. Run -Clean first." }
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    $buffer = New-Object byte[] (4MB)
    $stream = [System.IO.File]::Open($original, 'CreateNew')
    try {
        $remaining = $SizeBytes
        while ($remaining -gt 0) {
            $rng.GetBytes($buffer)
            $count = [int][math]::Min($buffer.Length, $remaining)
            $stream.Write($buffer, 0, $count)
            $remaining -= $count
        }
    } finally { $stream.Dispose() }
    $hash = (Get-FileHash $original -Algorithm SHA256).Hash
    Set-Content -Path $hashFile -Value $hash -Encoding ascii
    Write-Host "Created $original ($SizeBytes bytes)`nSHA-256 $hash" -ForegroundColor Green
}

if ($Verify) {
    if (-not (Test-Path $hashFile)) { throw "No $hashFile. Run -Create first." }
    $expected = (Get-Content $hashFile -Raw).Trim()
    $copies = Get-ChildItem $Folder -Filter "$name*.bin" | Where-Object { $_.FullName -ne $original }
    if (-not $copies) { Write-Host "No uploaded copy yet (expected '$name (2).bin')." -ForegroundColor Yellow }
    foreach ($copy in $copies) {
        $actual = (Get-FileHash $copy.FullName -Algorithm SHA256).Hash
        $ok = $actual -eq $expected
        Write-Host ("{0}  {1} bytes  {2}" -f $copy.Name, $copy.Length, $(if ($ok) { 'MATCH' } else { "MISMATCH ($actual)" })) `
            -ForegroundColor $(if ($ok) { 'Green' } else { 'Red' })
    }
}

if ($Clean) {
    Get-ChildItem $Folder -Filter "$name*" | Where-Object { $_.Name -match "^$name( \(\d+\))?\.(bin|sha256)$" } | ForEach-Object {
        Remove-Item $_.FullName -Confirm:$false
        Write-Host "Removed $($_.Name)"
    }
}
