param(
    [string]$BaseUrl = "http://localhost:8205",
    [switch]$RequireFresh
)

$ErrorActionPreference = "Stop"
$base = $BaseUrl.TrimEnd('/')

$result = Invoke-RestMethod -Method Post -Uri "$base/admin/seed"

if (-not $result.success) {
    throw "Seed failed: $($result.reason)"
}

$status = Invoke-RestMethod -Method Get -Uri "$base/admin/seed/status"

Write-Host "Korisnici: $($status.userCount) / 11"
Write-Host "Dronovi: $($status.droneCount) / 12"
Write-Host "Slobodni dronovi: $($status.availableDroneCount) / 12"
Write-Host "Narudzbine u OrderService-u: $($status.orderCount)"
Write-Host "Seed ispravan: $($status.isSeeded)"
Write-Host "Pocetno stanje: $($status.isFresh)"

if (-not $status.isSeeded) {
    throw "Ocekivani podaci nisu pronadjeni."
}

if ($RequireFresh -and -not $status.isFresh) {
    throw "Sistem nije u pocetnom stanju. Postojeci podaci nisu resetovani."
}
