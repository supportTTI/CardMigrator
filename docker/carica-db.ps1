<#
  Carica backup\<nome>.fbk nel Firebird del container come dati\<nome>.fdb.
  Se il database c'e' gia' viene SOSTITUITO: cosi' si riparte da capo prima di ogni prova di migrazione.

  esempio:
    .\carica-db.ps1 -Nome card
#>
param(
    [Parameter(Mandatory = $true)][string]$Nome
)
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

if (-not (Test-Path "backup\$Nome.fbk")) {
    Write-Host "Non trovo backup\$Nome.fbk: prima .\copia-db.ps1 (oppure copia li' un .fbk)." -ForegroundColor Red
    exit 1
}
if ((docker ps --filter "name=^card-firebird$" --format "{{.Names}}") -ne "card-firebird") {
    Write-Host "Il container card-firebird non e' avviato: lancia prima 'docker compose up -d' in questa cartella." -ForegroundColor Red
    exit 1
}
$pwdLocale = ((Get-Content .env | Where-Object { $_ -match '^FIREBIRD_ROOT_PASSWORD=' }) -replace '^FIREBIRD_ROOT_PASSWORD=', '').Trim()
$fdb = "/var/lib/firebird/data/$Nome.fdb"

Write-Host "Caricamento di backup\$Nome.fbk in dati\$Nome.fdb..."
# gbak non sovrascrive il file di log (-y): si toglie quello del tentativo precedente
Remove-Item "backup\$Nome-carica.log" -ErrorAction SilentlyContinue
docker exec -e ISC_USER=SYSDBA -e ISC_PASSWORD=$pwdLocale card-firebird `
    gbak -c -rep -v -y /backup/$Nome-carica.log /backup/$Nome.fbk $fdb
if ($LASTEXITCODE -ne 0) {
    Write-Host "Caricamento NON riuscito (codice $LASTEXITCODE): guarda backup\$Nome-carica.log" -ForegroundColor Red
    exit $LASTEXITCODE
}

$conn = "DataSource=localhost;Port=3051;Database=$fdb;user=SYSDBA;password=$pwdLocale"
Write-Host ""
Write-Host "Fatto. Stringa di connessione per il migrator:" -ForegroundColor Green
Write-Host "  $conn"
Write-Host ""
Write-Host "Prova (non scrive):   dotnet run --project .. -- --conn `"$conn`""
Write-Host "Migrazione vera:      dotnet run --project .. -- --conn `"$conn`" --apply"
