<#
  Copia (backup) un database Firebird del server nella cartella backup\, con il gbak del container.
  Il backup LEGGE soltanto: il database del server non viene modificato.

  esempio:
    .\copia-db.ps1 -Server 80.211.78.150 -Database CARD -Nome card
    .\copia-db.ps1 -Server 80.211.78.150 -Database /var/lib/firebird/3.0/data/CARD.FDB -Nome card

  -Database: alias o percorso sul server, come DBNOME di wsCard (es. CARD oppure /var/lib/firebird/3.0/data/CARD.FDB)
  -Nome:     nome della copia (default: preso da -Database); diventa backup\<nome>.fbk
  La password del server viene chiesta a video e non viene salvata.
#>
param(
    [Parameter(Mandatory = $true)][string]$Server,
    [Parameter(Mandatory = $true)][string]$Database,
    [string]$Utente = "SYSDBA",
    [string]$Nome
)
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

if (-not $Nome) { $Nome = [IO.Path]::GetFileNameWithoutExtension($Database).ToLower() }
if ((docker ps --filter "name=^card-firebird$" --format "{{.Names}}") -ne "card-firebird") {
    Write-Host "Il container card-firebird non e' avviato: lancia prima 'docker compose up -d' in questa cartella." -ForegroundColor Red
    exit 1
}
New-Item -ItemType Directory -Force backup | Out-Null

$sicura = Read-Host "Password di $Utente su $Server" -AsSecureString
$pwdServer = [Runtime.InteropServices.Marshal]::PtrToStringBSTR([Runtime.InteropServices.Marshal]::SecureStringToBSTR($sicura))

Write-Host "Backup di ${Server}:$Database in backup\$Nome.fbk (puo' richiedere qualche minuto)..."
# gbak non sovrascrive il file di log (-y): si toglie quello del tentativo precedente
Remove-Item "backup\$Nome.log" -ErrorAction SilentlyContinue
# -g: niente garbage collection, il backup non appesantisce il server
docker exec -e ISC_USER=$Utente -e ISC_PASSWORD=$pwdServer card-firebird `
    gbak -b -g -v -y /backup/$Nome.log "${Server}:$Database" /backup/$Nome.fbk
$esito = $LASTEXITCODE
$pwdServer = $null

if ($esito -ne 0) {
    Write-Host "Backup NON riuscito (codice $esito): guarda backup\$Nome.log" -ForegroundColor Red
    exit $esito
}
$mb = [math]::Round((Get-Item "backup\$Nome.fbk").Length / 1MB, 1)
Write-Host "Fatto: backup\$Nome.fbk ($mb MB). Ora: .\carica-db.ps1 -Nome $Nome" -ForegroundColor Green
