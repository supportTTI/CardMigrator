# Database di prova in Docker

Un Firebird 3.0 (la stessa versione del server) gira sul tuo PC dentro Docker. Ci carichi una copia del database
di produzione di wsCard e lanci la migrazione sulla copia. La produzione non viene mai toccata: il backup la legge
soltanto.

Tutti i comandi si lanciano in PowerShell da questa cartella (`CardDettaglioMigrator\docker`).
Docker Desktop deve essere aperto.

## 1. Avviare il Firebird

```powershell
docker compose up -d
```

Il Firebird risponde sulla porta **3051** del PC. La 3050 resta al Firebird installato su Windows.
La password di SYSDBA è quella del file `.env` (`masterkey`) e vale solo su questo PC.

## 2. Copiare il database di produzione

```powershell
.\copia-db.ps1 -Server <indirizzo del server> -Database <DBNOME di produzione> -Nome card
```

- `-Database` è quello che wsCard usa in produzione nella variabile `DBNOME`: un alias (es. `CARD`) oppure il
  percorso completo (es. `/var/lib/firebird/3.0/data/CARD.FDB`).
- Lo script chiede la password del server a video e non la salva da nessuna parte.
- Il risultato è `backup\card.fbk`. Se qualcosa va storto, guarda `backup\card.log`.

## 3. Caricarlo nel Firebird di Docker

```powershell
.\carica-db.ps1 -Nome card
```

Il comando crea `dati\card.fdb` e alla fine stampa la stringa di connessione e i comandi del migrator.
**Se il database c'è già, lo sostituisce**: rilancialo ogni volta che vuoi ripartire da capo.

## 4. Lanciare la migrazione sulla copia

```powershell
# prova: non scrive niente, dice cosa farebbe
dotnet run --project .. -- --conn "DataSource=localhost;Port=3051;Database=/var/lib/firebird/data/card.fdb;user=SYSDBA;password=masterkey"

# migrazione vera, sulla copia
dotnet run --project .. -- --conn "DataSource=localhost;Port=3051;Database=/var/lib/firebird/data/card.fdb;user=SYSDBA;password=masterkey" --apply
```

I file `report.csv`, `contatori.csv` e `dati_backup_*.csv` finiscono nella cartella da cui lanci il comando.
Lanciando `--apply` una seconda volta deve comparire "Nessun contatore da aggiungere".

Per guardare i dati puoi collegarti con DBeaver o FlameRobin a `localhost:3051`, database
`/var/lib/firebird/data/card.fdb`, utente `SYSDBA`, password `masterkey`.

## Fermare e pulire

```powershell
docker compose down          # ferma il Firebird (i file in dati\ e backup\ restano)
Remove-Item -Recurse dati, backup   # cancella le copie del database
```

Le cartelle `dati\` e `backup\` contengono i dati dei clienti: sono escluse da git (`.gitignore`) e non vanno
mandate in giro.
