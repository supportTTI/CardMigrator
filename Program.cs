using System.Text;
using FirebirdSql.Data.FirebirdClient;

// uso:
//   CardDettaglioMigrator --selftest
//   CardDettaglioMigrator --conn "DataSource=...;Database=...;user=...;password=..."          (prova: non scrive)
//   CardDettaglioMigrator --conn "..." --apply [--converti-gift] [--solo-schema]              (scrive)
// opzioni:
//   --apply            crea lo schema mancante (fino a v400 di aggiornamento.sql, VERDB compreso), salva un backup di CardDat.Dati e converte; senza, e' solo una prova
//   --solo-schema      con --apply: si ferma dopo lo schema (nessuna conversione)
//   --converti-gift    converte in card Celiaci (ex gift card) le card con Dati = "GIFT" (altrimenti restano scartate e riportate)
//   --accetta-perdite  prosegue anche se la conversione perde dati (oggi nessun campo viene perso)
//   --report <file>    dettaglio delle card scartate/con avvisi (default report.csv)
//   --backup-dati <f>  file del backup di CardDat.Dati (default dati_backup_<data>.csv), scritto prima di ogni modifica
//   --senza-contatori  non aggiunge i contatori mancanti alle card (vedi sotto)
//   --report-contatori <file>  elenco dei contatori aggiunti (default contatori.csv)
//   --report-anagrafiche <file>  clienti doppi nello stesso esercente (default doppioni_anagrafiche.csv)
//   --unisci-doppioni  prima dello schema unisce i clienti doppi (stesso CODFISCALE/PIVA nello stesso esercente): tiene
//                      quello col valore in maiuscolo, gli sposta card e ogni riga con il suo IDANA, completa i suoi campi
//                      vuoti e segna l'altro come cancellato; senza --apply mostra solo cosa farebbe
//   --report-uniti <file>  elenco dei clienti uniti, con le righe spostate (default doppioni_uniti_<data>.csv)
// passi bloccati dai dati (clienti doppi per UQ_ANAGDAT_ESE_*, circuiti non in EserCircDat per le chiavi v390): il
// migrator non corregge nulla (tranne i clienti doppi con --unisci-doppioni), salta solo quel passo, lo segnala e lascia VERDB alla versione precedente; sistemati
// i dati si rilancia con --apply
// contatori: dopo la conversione (e anche su un database gia' convertito) aggiunge a tutte le card con un dettaglio
// i contatori che il dettaglio chiede e che mancano, per ogni esercente e per ogni circuito che ha gia' contatori
// sulla card, con le regole di /SistemaContatoriCard di wsCard; non toglie niente
// la connessione puo' anche stare nella variabile d'ambiente CARD_CONN

string Arg(string nome) { int i = Array.IndexOf(args, nome); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
bool Has(string nome) => Array.IndexOf(args, nome) >= 0;

if (Has("--selftest")) return SelfTest.Esegui();

string conn = Arg("--conn") ?? Environment.GetEnvironmentVariable("CARD_CONN");
if (string.IsNullOrEmpty(conn))
{
    Console.WriteLine("manca --conn (o la variabile CARD_CONN)");
    return 2;
}
bool apply = Has("--apply");
bool accettaPerdite = Has("--accetta-perdite");
bool convertiGift = Has("--converti-gift");
bool soloSchemaRichiesto = Has("--solo-schema");
bool soloSchema = soloSchemaRichiesto;

var csb = new FbConnectionStringBuilder(conn);
Console.WriteLine($"Database: {csb.DataSource} / {csb.Database}");
Console.WriteLine(apply ? "MODO: SCRITTURA" : "MODO: PROVA (nessuna scrittura)");

using var cn = new FbConnection(conn);
cn.Open();

// in prova la transazione e' READ ONLY: il database non puo' essere scritto nemmeno per errore
FbTransaction TxLettura() => cn.BeginTransaction(new FbTransactionOptions
{
    TransactionBehavior = FbTransactionBehavior.Read | FbTransactionBehavior.ReadCommitted | FbTransactionBehavior.RecVersion | FbTransactionBehavior.NoWait
});

// in scrittura un lock tenuto da un'altra transazione (wsCard, cashwork, un client SQL) diventa un errore dopo 30 secondi invece di un'attesa infinita
// tabelleProtette: riservate in scrittura per tutta la transazione (gli altri leggono ma non scrivono), cosi' MAX(Id)
// non puo' cambiare sotto: wsCard calcola anche lui l'Id di CardDettaglio come MAX(Id) + 1
FbTransaction TxScrittura(params string[] tabelleProtette) => cn.BeginTransaction(new FbTransactionOptions
{
    TransactionBehavior = FbTransactionBehavior.Write | FbTransactionBehavior.Concurrency | FbTransactionBehavior.Wait,
    WaitTimeout = TimeSpan.FromSeconds(30),
    LockTables = tabelleProtette.ToDictionary(t => t, _ => FbTransactionBehavior.LockWrite | FbTransactionBehavior.Protected)
});

#region Doppioni
if (Has("--unisci-doppioni"))
{
    string logUniti = Arg("--report-uniti") ?? $"doppioni_uniti_{DateTime.Now:yyyyMMdd_HHmmss}.csv";
    if (!apply)
    {
        using var tx = TxLettura();
        UnisciDoppioni.Esegui(cn, tx, false, logUniti);
    }
    else
    {
        FbTransaction txAperta;
        try { txAperta = TxScrittura("ANAGDAT"); }
        catch (FbException ex)
        {
            Console.WriteLine("ERRORE: non riesco a riservare ANAGDAT: " + ex.Message);
            Console.WriteLine("Un'altra transazione ci sta scrivendo: ferma wsCard e cashwork (o chiudi le transazioni aperte nei client SQL) e rilancia.");
            return 1;
        }
        // tutto in una transazione: o vengono uniti tutti i doppioni o nessuno
        using var tx = txAperta;
        try
        {
            UnisciDoppioni.Esegui(cn, tx, true, logUniti);
            tx.Commit();
        }
        catch (Exception ex)
        {
            tx.Rollback();
            Console.WriteLine("ERRORE nell'unione dei clienti doppi, nessuna anagrafica e' stata modificata: " + ex.Message);
            return 1;
        }
    }
}
#endregion Doppioni

#region Schema
Console.WriteLine();
Console.WriteLine("== Schema");
var passi = Schema.Passi();
var daFare = new List<PassoSchema>();
bool datiPresente;
using (var tx = TxLettura())
{
    var prerequisiti = Schema.Prerequisiti(cn, tx);
    if (prerequisiti.Count > 0)
    {
        Console.WriteLine("ERRORE: database precedente alla v280, mancano: " + string.Join(", ", prerequisiti));
        Console.WriteLine("Applica prima i blocchi piu' vecchi di dba/aggiornamento.sql. Nulla e' stato scritto.");
        return 1;
    }
    foreach (var p in passi)
    {
        bool ok = p.Presente(cn, tx);
        string blocco = ok ? null : p.Blocco?.Invoke(cn, tx);
        Console.WriteLine($"  [{(ok ? "presente" : blocco != null ? "BLOCCATO" : "MANCA   ")}] {p.Nome}");
        if (ok) continue;
        if (blocco != null) { Console.WriteLine($"             {blocco}"); continue; }
        // i comandi ricavati dal database si mostrano: dal log si sa quale vincolo e' stato tolto
        foreach (var comando in p.Comandi?.Invoke(cn, tx) ?? Array.Empty<string>()) Console.WriteLine($"             {comando}");
        daFare.Add(p);
    }
    datiPresente = Schema.Colonna(cn, tx, "CARDDAT", "DATI");
    foreach (var avviso in Schema.Avvisi(cn, tx)) Console.WriteLine("  AVVISO: " + avviso);
    ScriviDoppioni(tx);
}

if (!datiPresente)
{
    // CardDat.Dati gia' eliminata (rimuoviDatiCard.sql): non c'e' piu' nulla da convertire, ma lo schema mancante si applica lo stesso
    Console.WriteLine("CARDDAT.DATI non esiste piu': nulla da convertire.");
    if (!apply || daFare.Count == 0)
    {
        if (apply) AllineaVersione();
        StampaBloccati();
        return soloSchemaRichiesto || PassoContatori() ? 0 : 1;
    }
    soloSchema = true;
}

string backupPath = Arg("--backup-dati") ?? $"dati_backup_{DateTime.Now:yyyyMMdd_HHmmss}.csv";
if (apply && datiPresente)
{
    // il backup di tutto l'XML viene scritto prima di qualunque modifica: con questo CardDat.Dati si puo' sempre ricostruire
    ScriviBackup(backupPath);
}

if (daFare.Count == 0)
{
    Console.WriteLine("Schema completo.");
    if (apply) AllineaVersione();
}
else if (!apply)
{
    Console.WriteLine($"Passi di schema che con --apply verrebbero eseguiti: {daFare.Count}");
}
else
{
    Console.WriteLine($"Esecuzione dello schema mancante ({daFare.Count} passi, piu' quelli che dipendono dalle tabelle da creare)...");
    foreach (var p in passi)
    {
        // rivaluto tutti i passi subito prima: uno precedente puo' averlo reso inutile, oppure necessario (tabella appena creata)
        bool ancoraDaFare;
        using (var tx = TxLettura()) ancoraDaFare = !p.Presente(cn, tx) && p.Blocco?.Invoke(cn, tx) == null;
        if (!ancoraDaFare) continue;
        try
        {
            Schema.Esegui(cn, p);
            Console.WriteLine($"  fatto: {p.Nome}");
        }
        catch (Exception ex)
        {
            // un dato scritto nel frattempo (es. un doppione inserito da wsCard) blocca solo questo passo
            string blocco;
            using (var tx = TxLettura()) blocco = p.Blocco?.Invoke(cn, tx);
            if (blocco != null)
            {
                Console.WriteLine($"  saltato: {p.Nome}: {blocco}");
                using (var tx = TxLettura()) ScriviDoppioni(tx);
                continue;
            }
            Console.WriteLine($"ERRORE sul passo '{p.Nome}': {ex.Message}");
            Console.WriteLine("Se l'errore parla di oggetto in uso, ferma wsCard e cashwork e rilancia: i passi gia' fatti vengono saltati.");
            return 1;
        }
    }
    using (var tx = TxLettura())
    {
        var mancanti = passi.Where(p => !p.Presente(cn, tx) && p.Blocco?.Invoke(cn, tx) == null).Select(p => p.Nome).ToList();
        if (mancanti.Count > 0)
        {
            Console.WriteLine("ERRORE: dopo l'esecuzione mancano ancora: " + string.Join(", ", mancanti));
            return 1;
        }
    }
    Console.WriteLine("Schema aggiornato e verificato.");
    AllineaVersione();
}
if (apply) StampaBloccati();

if (apply && soloSchema)
{
    if (soloSchemaRichiesto)
    {
        Console.WriteLine("--solo-schema: conversione e contatori non eseguiti.");
        return 0;
    }
    // CardDat.Dati non c'e' piu': dopo lo schema restano solo i contatori
    return PassoContatori() ? 0 : 1;
}
#endregion Schema

#region Controlli
Console.WriteLine();
Console.WriteLine("== Controlli sui dati");
var daConvertire = new List<(int IdCard, string Codice, string Dati)>();
FbTransaction txDatiAperta;
try
{
    txDatiAperta = apply ? TxScrittura("CARDDETTAGLIO", "CARDSOGLIE") : TxLettura();
}
catch (FbException ex)
{
    Console.WriteLine("ERRORE: non riesco a riservare CARDDETTAGLIO/CARDSOGLIE: " + ex.Message);
    Console.WriteLine("Un'altra transazione ci sta scrivendo: ferma wsCard e cashwork (o chiudi le transazioni aperte nei client SQL) e rilancia.");
    return 1;
}
using var txDati = txDatiAperta;

bool colonnaDettaglio = Schema.Colonna(cn, txDati, "CARDDAT", "IDCARDDETTAGLIO");
string filtroDettaglio = colonnaDettaglio ? "IdCardDettaglio IS NULL AND " : "";
using (var cmd = new FbCommand(
    $"SELECT IdCard, Codice, Dati FROM CardDat WHERE {filtroDettaglio}Dati IS NOT NULL AND TRIM(Dati) <> '' ORDER BY IdCard", cn, txDati))
using (var dr = cmd.ExecuteReader())
{
    while (dr.Read())
        daConvertire.Add((dr.GetInt32(0), dr.GetString(1), dr.GetString(2)));
}
Console.WriteLine($"Card con XML e senza dettaglio: {daConvertire.Count}");

using (var cmd = new FbCommand(
    "SELECT COUNT(*) FROM ANAGDAT WHERE 'string' IN (CODFISCALE, PIVA, INDIRIZZO1, INDIRIZZO2, CITTA, PROV, CAP, EMAIL, CEL, TEL, FACEBOOK)", cn, txDati))
{
    int conString = Convert.ToInt32(cmd.ExecuteScalar());
    Console.WriteLine($"Anagrafiche con il valore di prova \"string\" in qualche campo: {conString}" +
        (conString > 0 ? " (da ripulire con NULLIF su quei campi)" : ""));
}

// profili predefiniti comuni (IdEse NULL, uno per modello): li crea wsCard; se mancano le card restano senza profilo
var predefiniti = new Dictionary<string, int>();
if (Schema.Colonna(cn, txDati, "CARDDETTAGLIO", "ISPREDEFINITO") && Schema.Colonna(cn, txDati, "CARDDETTAGLIO", "MODELLO") &&
    Schema.Colonna(cn, txDati, "CARDDETTAGLIO", "ISCANCELLATO") && Schema.Colonna(cn, txDati, "CARDDETTAGLIO", "ISPROFILO"))
{
    using var cmd = new FbCommand(
        "SELECT Modello, MIN(Id) FROM CardDettaglio WHERE IsProfilo = '1' AND IsPredefinito = '1' AND IdEse IS NULL AND IsCancellato = '0' AND Modello IS NOT NULL GROUP BY Modello",
        cn, txDati);
    using var dr = cmd.ExecuteReader();
    while (dr.Read()) predefiniti[dr.GetString(0)] = dr.GetInt32(1);
}
Console.WriteLine("Profili predefiniti comuni trovati: " + (predefiniti.Count == 0 ? "nessuno (le card restano senza profilo)" : string.Join(", ", predefiniti.Keys)));

var convertite = new List<(int IdCard, string Codice, RigaDettaglio Riga)>();
var scartate = new List<(int IdCard, string Codice, string Motivo)>();
var testIgnorati = new List<int>();
int gift = 0;
foreach (var c in daConvertire)
{
    if (c.Dati.TrimStart('﻿', ' ').StartsWith("Dati test", StringComparison.OrdinalIgnoreCase))
    {
        testIgnorati.Add(c.IdCard);
        continue;
    }
    if (CardXml.EGift(c.Dati))
    {
        gift++;
        if (convertiGift) convertite.Add((c.IdCard, c.Codice, CardXml.Gift()));
        else scartate.Add((c.IdCard, c.Codice, "marcatore GIFT (usa --converti-gift per convertirla in card Celiaci)"));
        continue;
    }
    try { convertite.Add((c.IdCard, c.Codice, CardXml.Converti(c.Dati))); }
    catch (ErroreXml ex) { scartate.Add((c.IdCard, c.Codice, ex.Message)); }
}

var conPerdite = convertite.Where(c => c.Riga.Persi.Count > 0).ToList();
var conAvvisi = convertite.Where(c => c.Riga.Avvisi.Count > 0).ToList();

Console.WriteLine($"Convertibili: {convertite.Count}" + (gift > 0 && convertiGift ? $" (di cui ex gift card, ora Celiaci: {gift})" : ""));
Console.WriteLine($"Marcatore GIFT: {gift}" + (gift > 0 && !convertiGift ? " (non convertite)" : ""));
Console.WriteLine($"Ignorate (segnaposto \"Dati test\"): {testIgnorati.Count}" +
    (testIgnorati.Count > 0 ? $" (IdCard da {testIgnorati.Min()} a {testIgnorati.Max()})" : ""));
Console.WriteLine($"Scartate (XML non leggibile o GIFT): {scartate.Count}");
Console.WriteLine($"Con dati persi: {conPerdite.Count}");
Console.WriteLine($"Con avvisi: {conAvvisi.Count}");
Console.WriteLine("Per tipo: " + string.Join(", ", convertite
    .GroupBy(c => c.Riga.IsPostpagata == "1" ? "Postpagata" : c.Riga.IsPrepagata == "1" ? "Prepagata" : "Standard")
    .Select(g => $"{g.Key}={g.Count()}")));
Console.WriteLine("Scarico: " + string.Join(", ", convertite.GroupBy(c => c.Riga.ScaricoSuAutoricarica).Select(g => $"{g.Key}={g.Count()}")));
Console.WriteLine("Tipo sconto: " + string.Join(", ", convertite.GroupBy(c => c.Riga.TipoSconto).Select(g => $"{g.Key}={g.Count()}")));
Console.WriteLine("Profilo predefinito: " + string.Join(", ", convertite
    .GroupBy(c => predefiniti.ContainsKey(CardXml.Modello(c.Riga)) ? CardXml.Modello(c.Riga) : "nessuno")
    .Select(g => $"{g.Key}={g.Count()}")));
Console.WriteLine($"Con soglie del premio: {convertite.Count(c => c.Riga.Soglie.Count > 0)}");
Console.WriteLine($"Con Giorni > 0: {convertite.Count(c => c.Riga.Giorni > 0)}, con Celiaci: {convertite.Count(c => c.Riga.Celiaci == "1")}");

var report = new StringBuilder("IdCard;Codice;Esito;Dettaglio\n");
foreach (var s in scartate) report.AppendLine($"{s.IdCard};{s.Codice};SCARTATA;{s.Motivo.Replace(';', ',').Replace("\n", " ")}");
foreach (var c in conPerdite) report.AppendLine($"{c.IdCard};{c.Codice};PERSI;{string.Join(" | ", c.Riga.Persi)}");
foreach (var c in conAvvisi) report.AppendLine($"{c.IdCard};{c.Codice};AVVISO;{string.Join(" | ", c.Riga.Avvisi)}");
string reportPath = Arg("--report") ?? "report.csv";
File.WriteAllText(reportPath, report.ToString(), new UTF8Encoding(true));
Console.WriteLine($"Dettaglio in {reportPath}");
#endregion Controlli

if (!apply)
{
    txDati.Rollback();
    PassoContatori();
    StampaBloccati();
    Console.WriteLine();
    Console.WriteLine("Prova terminata, nulla e' stato scritto.");
    return 0;
}
if (conPerdite.Count > 0 && !accettaPerdite)
{
    txDati.Rollback();
    Console.WriteLine("Ci sono card con dati persi: controlla il report e rilancia con --accetta-perdite se va bene. Nessuna conversione scritta (lo schema si').");
    return 3;
}
if (scartate.Count > 0)
{
    Console.WriteLine("Le card scartate restano con il solo XML (non vengono toccate).");
}

#region Conversione
int primoId;
using (var cmd = new FbCommand("SELECT COALESCE(MAX(Id), 0) FROM CardDettaglio", cn, txDati))
    primoId = Convert.ToInt32(cmd.ExecuteScalar()) + 1;

const string insertSql =
    "INSERT INTO CardDettaglio (Id, Nome, IsStandard, IsPrepagata, IsPostpagata, RicaricaFiscale, DocumentoNoFiscale, " +
    "Autoricarica, PercentualeSuAutoricarica, ScaricoSuAutoricarica, RicaricaSuScaricoAutoricarica, LimiteInPunti, LimiteInEuro, " +
    "Limite, Buono, ValoreBuono, PuntiPerEuro, PuntiPerScontrino, Decimali, IdListino, PercentualeSconto, ValoreSconto, Sconto, TipoSconto, Giorni, Celiaci, " +
    "InviareResoconto, Colore, IsProfilo, IdEse, IdProfilo, SoglieIncrementali, IsPredefinito, Modello, IsCancellato) VALUES (@Id, @Nome, @IsStandard, @IsPrepagata, @IsPostpagata, @RicaricaFiscale, " +
    "@DocumentoNoFiscale, @Autoricarica, @PercentualeSuAutoricarica, @ScaricoSuAutoricarica, @RicaricaSuScaricoAutoricarica, " +
    "@LimiteInPunti, @LimiteInEuro, @Limite, @Buono, 0, @PuntiPerEuro, @PuntiPerScontrino, @Decimali, @IdListino, @PercentualeSconto, " +
    "@ValoreSconto, @Sconto, @TipoSconto, @Giorni, @Celiaci, @InviareResoconto, NULL, '0', NULL, @IdProfilo, @SoglieIncrementali, '0', NULL, '0')";

var inserite = new Dictionary<int, (int IdDettaglio, RigaDettaglio Riga)>();
try
{
    int id = primoId;
    foreach (var c in convertite)
    {
        var r = c.Riga;
        using (var ins = new FbCommand(insertSql, cn, txDati))
        {
            ins.Parameters.AddWithValue("@Id", id);
            ins.Parameters.AddWithValue("@Nome", r.Nome);
            ins.Parameters.AddWithValue("@IsStandard", r.IsStandard);
            ins.Parameters.AddWithValue("@IsPrepagata", r.IsPrepagata);
            ins.Parameters.AddWithValue("@IsPostpagata", r.IsPostpagata);
            ins.Parameters.AddWithValue("@RicaricaFiscale", r.RicaricaFiscale);
            ins.Parameters.AddWithValue("@DocumentoNoFiscale", r.DocumentoNoFiscale);
            ins.Parameters.AddWithValue("@Autoricarica", r.Autoricarica);
            ins.Parameters.AddWithValue("@PercentualeSuAutoricarica", r.PercentualeSuAutoricarica);
            ins.Parameters.AddWithValue("@ScaricoSuAutoricarica", r.ScaricoSuAutoricarica);
            ins.Parameters.AddWithValue("@RicaricaSuScaricoAutoricarica", r.RicaricaSuScaricoAutoricarica);
            ins.Parameters.AddWithValue("@LimiteInPunti", r.LimiteInPunti);
            ins.Parameters.AddWithValue("@LimiteInEuro", r.LimiteInEuro);
            ins.Parameters.AddWithValue("@Limite", r.Limite);
            ins.Parameters.AddWithValue("@Buono", (object)r.Buono ?? DBNull.Value);
            ins.Parameters.AddWithValue("@PuntiPerEuro", r.PuntiPerEuro);
            ins.Parameters.AddWithValue("@PuntiPerScontrino", r.PuntiPerScontrino);
            ins.Parameters.AddWithValue("@Decimali", r.Decimali);
            ins.Parameters.AddWithValue("@IdListino", r.IdListino);
            ins.Parameters.AddWithValue("@PercentualeSconto", r.PercentualeSconto);
            ins.Parameters.AddWithValue("@ValoreSconto", r.ValoreSconto);
            ins.Parameters.AddWithValue("@Sconto", r.Sconto);
            ins.Parameters.AddWithValue("@TipoSconto", r.TipoSconto);
            ins.Parameters.AddWithValue("@Giorni", r.Giorni);
            ins.Parameters.AddWithValue("@Celiaci", r.Celiaci);
            ins.Parameters.AddWithValue("@InviareResoconto", r.InviareResoconto);
            ins.Parameters.AddWithValue("@IdProfilo", predefiniti.TryGetValue(CardXml.Modello(r), out var idProfilo) ? idProfilo : DBNull.Value);
            ins.Parameters.AddWithValue("@SoglieIncrementali", r.SoglieIncrementali);
            ins.ExecuteNonQuery();
        }
        foreach (var (soglia, buono) in r.Soglie)
        {
            using var sg = new FbCommand("INSERT INTO CardSoglie (IdCardDettaglio, Soglia, Buono) VALUES (@Id, @Soglia, @Buono)", cn, txDati);
            sg.Parameters.AddWithValue("@Id", id);
            sg.Parameters.AddWithValue("@Soglia", soglia);
            sg.Parameters.AddWithValue("@Buono", (object)buono ?? DBNull.Value);
            sg.ExecuteNonQuery();
        }
        using (var upd = new FbCommand("UPDATE CardDat SET IdCardDettaglio = @Det WHERE IdCard = @IdCard AND IdCardDettaglio IS NULL", cn, txDati))
        {
            upd.Parameters.AddWithValue("@Det", id);
            upd.Parameters.AddWithValue("@IdCard", c.IdCard);
            if (upd.ExecuteNonQuery() != 1) throw new Exception($"CardDat {c.IdCard} non aggiornata");
        }
        inserite[c.IdCard] = (id, r);
        id++;
        if (inserite.Count % 500 == 0) Console.WriteLine($"  convertite {inserite.Count}/{convertite.Count}...");
    }

    Console.WriteLine($"Verifica di {inserite.Count} card in corso...");
    // verifica nella stessa transazione: se qualcosa non torna non si conferma nulla
    var errori = Verifica(primoId, inserite);
    if (errori.Count > 0)
    {
        txDati.Rollback();
        Console.WriteLine($"VERIFICA FALLITA ({errori.Count} differenze), annullato tutto:");
        foreach (var e in errori.Take(20)) Console.WriteLine("  " + e);
        return 1;
    }
    txDati.Commit();
    Console.WriteLine($"Fatto: {convertite.Count} card collegate a un nuovo dettaglio (verificate riga per riga).");
}
catch (Exception ex)
{
    txDati.Rollback();
    Console.WriteLine("ERRORE, annullato tutto: " + ex.Message);
    Console.WriteLine("Se l'errore parla di lock o di update conflict, ferma wsCard e cashwork (o chiudi le transazioni aperte nei client SQL) e rilancia.");
    return 1;
}
#endregion Conversione

if (!PassoContatori()) return 1;

#region Riepilogo
using (var tx = TxLettura())
{
    int Conta(string sql) { using var c = new FbCommand(sql, cn, tx); return Convert.ToInt32(c.ExecuteScalar()); }
    Console.WriteLine();
    Console.WriteLine("== Stato finale");
    Console.WriteLine($"Card totali: {Conta("SELECT COUNT(*) FROM CardDat")}");
    Console.WriteLine($"Con dettaglio: {Conta("SELECT COUNT(*) FROM CardDat WHERE IdCardDettaglio IS NOT NULL")}");
    Console.WriteLine($"Con XML e senza dettaglio (scartate, segnaposto, o create da wsCard vecchio dopo la conversione): " +
        $"{Conta("SELECT COUNT(*) FROM CardDat WHERE IdCardDettaglio IS NULL AND Dati IS NOT NULL AND TRIM(Dati) <> ''")}");
}
Console.WriteLine();
Console.WriteLine($"Backup di CardDat.Dati: {Path.GetFullPath(backupPath)}");
Console.WriteLine("Prossimi passi: rilascia il nuovo wsCard; rilancia questo programma con --apply per le card create nel frattempo");
Console.WriteLine("dal wsCard vecchio; solo dopo esegui dba/rimuoviDatiCard.sql.");
StampaBloccati();
return 0;
#endregion Riepilogo

#region Funzioni
// contatori mancanti di tutte le card con un dettaglio (Contatori.Sistema): in prova solo il conteggio,
// con --apply in una transazione sola. false = errore (annullato tutto)
bool PassoContatori()
{
    Console.WriteLine();
    Console.WriteLine("== Contatori");
    if (Has("--senza-contatori"))
    {
        Console.WriteLine("--senza-contatori: saltato.");
        return true;
    }
    using (var tx = TxLettura())
    {
        if (!Schema.Tabella(cn, tx, "CARDDETTAGLIO") || !Schema.Colonna(cn, tx, "CARDDAT", "IDCARDDETTAGLIO"))
        {
            Console.WriteLine("Schema senza CARDDETTAGLIO o CARDDAT.IDCARDDETTAGLIO: contatori non controllati.");
            return true;
        }
    }

    List<Contatori.Aggiunta> aggiunte;
    using (var tx = apply ? TxScrittura() : TxLettura())
    {
        try
        {
            aggiunte = Contatori.Sistema(cn, tx, apply);
            if (apply) tx.Commit(); else tx.Rollback();
        }
        catch (Exception ex)
        {
            tx.Rollback();
            Console.WriteLine("ERRORE sui contatori, annullato tutto: " + ex.Message);
            return false;
        }
    }

    if (aggiunte.Count == 0)
    {
        Console.WriteLine("Nessun contatore da aggiungere.");
        return true;
    }
    Console.WriteLine((apply ? "Contatori aggiunti" : "Contatori che con --apply verrebbero aggiunti") +
        $": {aggiunte.Sum(a => a.Tipi.Length)} su {aggiunte.Select(a => a.IdCard).Distinct().Count()} card");
    void Riga(string titolo, List<Contatori.Aggiunta> parte, string chi)
    {
        if (parte.Count == 0) { Console.WriteLine($"  {titolo}: nessuno"); return; }
        Console.WriteLine($"  {titolo}: {parte.Sum(a => a.Tipi.Length)} su {parte.Select(a => a.IdCard).Distinct().Count()} card, {chi} " +
            "(" + string.Join(", ", parte.SelectMany(a => a.Tipi).GroupBy(t => t).OrderBy(g => g.Key)
                .Select(g => $"{Contatori.Nome(g.Key)}={g.Count()}")) + ")");
    }
    var diEsercente = aggiunte.Where(a => a.IdCir == null).ToList();
    var diCircuito = aggiunte.Where(a => a.IdCir != null).ToList();
    Riga("contatori di esercente", diEsercente, $"{diEsercente.Select(a => a.IdEse).Distinct().Count()} esercenti");
    Riga("contatori di circuito", diCircuito, $"{diCircuito.Select(a => a.IdCir).Distinct().Count()} circuiti");

    var righe = new StringBuilder("IdCard;Codice;IdEse;IdCir;Contatori\n");
    foreach (var a in aggiunte)
        righe.AppendLine($"{a.IdCard};{a.Codice};{a.IdEse};{a.IdCir};{string.Join(" ", a.Tipi.Select(Contatori.Nome))}");
    string percorso = Arg("--report-contatori") ?? "contatori.csv";
    File.WriteAllText(percorso, righe.ToString(), new UTF8Encoding(true));
    Console.WriteLine($"Elenco in {percorso}");
    return true;
}

// passi saltati per via dei dati: ripetuti in coda perche' non si perdano nel log
void StampaBloccati()
{
    using var tx = TxLettura();
    var bloccati = passi.Where(p => !p.Presente(cn, tx))
        .Select(p => (p.Nome, Motivo: p.Blocco?.Invoke(cn, tx))).Where(p => p.Motivo != null).ToList();
    if (bloccati.Count == 0) return;
    Console.WriteLine();
    Console.WriteLine($"ATTENZIONE: {bloccati.Count} passi di schema NON eseguibili con i dati attuali:");
    foreach (var (nome, motivo) in bloccati) Console.WriteLine($"  {nome}: {motivo}");
    Console.WriteLine("Il migrator non modifica quei dati: sistemali a mano e rilancia con --apply" +
        (bloccati.Any(b => b.Nome.Contains("UQ_ANAGDAT_ESE_")) ? " (i clienti doppi li unisce --unisci-doppioni)." : "."));
}

// elenco dei clienti doppi con le loro card attive, per decidere a mano quale tenere
void ScriviDoppioni(FbTransaction tx)
{
    var doppioni = Schema.DoppioniAnagrafica(cn, tx);
    if (doppioni.Count == 0) return;
    string Q(string v) => "\"" + v.Replace("\"", "\"\"") + "\"";
    var righe = new StringBuilder("Campo;IdEse;Valore;IdAna;Nome;Cognome;CardAttive;Codici\n");
    foreach (var d in doppioni)
    {
        var codici = new List<string>();
        using (var cmd = new FbCommand("SELECT Codice FROM CardDat WHERE IdAna = @IdAna AND Cancellata = 0 ORDER BY IdCard", cn, tx))
        {
            cmd.Parameters.AddWithValue("@IdAna", d.IdAna);
            using var dr = cmd.ExecuteReader();
            while (dr.Read()) codici.Add(dr.GetString(0));
        }
        righe.AppendLine($"{d.Campo};{d.IdEse};{Q(d.Valore)};{d.IdAna};{Q(d.Nome)};{Q(d.Cognome)};{codici.Count};{Q(string.Join(" ", codici))}");
    }
    string percorso = Arg("--report-anagrafiche") ?? "doppioni_anagrafiche.csv";
    File.WriteAllText(percorso, righe.ToString(), new UTF8Encoding(true));
    Console.WriteLine($"  Clienti doppi nello stesso esercente: {doppioni.Count} anagrafiche, elenco in {percorso}");
}

// VERDB fino a 400 solo con lo schema completo (un passo saltato la lascia alla versione precedente) e senza i
// predefiniti per esercente della v360-v370 (da unificare con la v380 di aggiornamento.sql)
void AllineaVersione()
{
    int versione, obiettivo, vecchiPredefiniti = 0;
    using (var tx = TxLettura())
    {
        versione = Schema.Versione(cn, tx);
        obiettivo = passi.Where(p => !p.Presente(cn, tx)).Select(p => p.VersioneSeBloccato).Append(Schema.VersioneDb).Min();
        if (Schema.Colonna(cn, tx, "CARDDETTAGLIO", "ISPREDEFINITO"))
        {
            using var cmd = new FbCommand("SELECT COUNT(*) FROM CardDettaglio WHERE IsProfilo = '1' AND IsPredefinito = '1' AND IdEse IS NOT NULL", cn, tx);
            vecchiPredefiniti = Convert.ToInt32(cmd.ExecuteScalar());
        }
    }
    if (versione == 0) { Console.WriteLine("VERDB non presente: versione non aggiornata."); return; }
    if (versione >= obiettivo) return;
    if (vecchiPredefiniti > 0)
    {
        Console.WriteLine($"VERDB resta {versione}: ci sono {vecchiPredefiniti} profili predefiniti per esercente, esegui il passo v380 di dba/aggiornamento.sql.");
        return;
    }
    Schema.ImpostaVersione(cn, obiettivo);
    Console.WriteLine($"VERDB portato da {versione} a {obiettivo}.");
}

void ScriviBackup(string percorso)
{
    int n = 0;
    using var tx = TxLettura();
    using var cmd = new FbCommand("SELECT IdCard, Codice, Cancellata, Dati FROM CardDat WHERE Dati IS NOT NULL ORDER BY IdCard", cn, tx);
    using var dr = cmd.ExecuteReader();
    using var w = new StreamWriter(percorso, false, new UTF8Encoding(true));
    w.WriteLine("IdCard;Codice;Cancellata;Dati");
    string Q(string v) => "\"" + v.Replace("\"", "\"\"") + "\"";
    while (dr.Read())
    {
        w.WriteLine($"{dr.GetInt32(0)};{Q(dr.GetString(1))};{dr.GetInt32(2)};{Q(dr.GetString(3))}");
        n++;
    }
    Console.WriteLine($"Backup di CardDat.Dati: {n} righe in {Path.GetFullPath(percorso)}");
}

List<string> Verifica(int daId, Dictionary<int, (int IdDettaglio, RigaDettaglio Riga)> attese)
{
    var errori = new List<string>();
    bool Uguali(double a, double b) => Math.Abs(a - b) < 1e-9;
    int trovate = 0;
    using var cmd = new FbCommand(
        "SELECT c.IdCard, d.Id, d.Nome, d.IsStandard, d.IsPrepagata, d.IsPostpagata, d.RicaricaFiscale, d.DocumentoNoFiscale, " +
        "d.Autoricarica, d.PercentualeSuAutoricarica, d.ScaricoSuAutoricarica, d.RicaricaSuScaricoAutoricarica, d.LimiteInPunti, d.LimiteInEuro, " +
        "d.Limite, d.Buono, d.PuntiPerEuro, d.PuntiPerScontrino, d.Decimali, d.IdListino, d.PercentualeSconto, d.ValoreSconto, d.Sconto, " +
        "d.TipoSconto, d.Giorni, d.Celiaci, d.InviareResoconto, d.IsProfilo, d.IdProfilo, d.SoglieIncrementali, d.ValoreBuono " +
        "FROM CardDat c JOIN CardDettaglio d ON d.Id = c.IdCardDettaglio WHERE d.Id >= @Da", cn, txDati);
    cmd.Parameters.AddWithValue("@Da", daId);
    using var dr = cmd.ExecuteReader();
    while (dr.Read())
    {
        trovate++;
        int idCard = dr.GetInt32(0);
        if (!attese.TryGetValue(idCard, out var a)) { errori.Add($"CardDat {idCard}: collegata a un dettaglio non previsto"); continue; }
        var r = a.Riga;
        void Conf(string campo, bool ok) { if (!ok) errori.Add($"CardDat {idCard}: {campo} diverso"); }
        Conf("Id", dr.GetInt32(1) == a.IdDettaglio);
        Conf("Nome", dr.GetString(2) == r.Nome);
        Conf("IsStandard", dr.GetString(3) == r.IsStandard);
        Conf("IsPrepagata", dr.GetString(4) == r.IsPrepagata);
        Conf("IsPostpagata", dr.GetString(5) == r.IsPostpagata);
        Conf("RicaricaFiscale", dr.GetString(6) == r.RicaricaFiscale);
        Conf("DocumentoNoFiscale", dr.GetString(7) == r.DocumentoNoFiscale);
        Conf("Autoricarica", dr.GetString(8) == r.Autoricarica);
        Conf("PercentualeSuAutoricarica", Uguali(dr.GetDouble(9), r.PercentualeSuAutoricarica));
        Conf("ScaricoSuAutoricarica", dr.GetString(10) == r.ScaricoSuAutoricarica);
        Conf("RicaricaSuScaricoAutoricarica", dr.GetString(11) == r.RicaricaSuScaricoAutoricarica);
        Conf("LimiteInPunti", dr.GetString(12) == r.LimiteInPunti);
        Conf("LimiteInEuro", dr.GetString(13) == r.LimiteInEuro);
        Conf("Limite", Uguali(dr.GetDouble(14), r.Limite));
        Conf("Buono", (dr.IsDBNull(15) ? null : dr.GetString(15)) == r.Buono);
        Conf("PuntiPerEuro", dr.GetString(16) == r.PuntiPerEuro);
        Conf("PuntiPerScontrino", dr.GetString(17) == r.PuntiPerScontrino);
        Conf("Decimali", dr.GetString(18) == r.Decimali);
        Conf("IdListino", !dr.IsDBNull(19) && dr.GetInt32(19) == r.IdListino);
        Conf("PercentualeSconto", dr.GetString(20) == r.PercentualeSconto);
        Conf("ValoreSconto", dr.GetString(21) == r.ValoreSconto);
        Conf("Sconto", Uguali(dr.GetDouble(22), r.Sconto));
        Conf("TipoSconto", dr.GetString(23) == r.TipoSconto);
        Conf("Giorni", dr.GetInt32(24) == r.Giorni);
        Conf("Celiaci", dr.GetString(25) == r.Celiaci);
        Conf("InviareResoconto", dr.GetString(26) == r.InviareResoconto);
        Conf("IsProfilo", dr.GetString(27) == "0");
        Conf("IdProfilo", (dr.IsDBNull(28) ? (int?)null : dr.GetInt32(28)) == (predefiniti.TryGetValue(CardXml.Modello(r), out var ip) ? ip : (int?)null));
        Conf("SoglieIncrementali", dr.GetString(29) == r.SoglieIncrementali);
        Conf("ValoreBuono", Uguali(dr.GetDouble(30), 0));
        var soglieAttese = r.Soglie.Select(x => (x.Soglia, Buono: x.Buono ?? "")).ToList();
        var lette = new List<(double Soglia, string Buono)>();
        using (var sc = new FbCommand("SELECT Soglia, Buono FROM CardSoglie WHERE IdCardDettaglio = @Id ORDER BY Id", cn, txDati))
        {
            sc.Parameters.AddWithValue("@Id", a.IdDettaglio);
            using var sd = sc.ExecuteReader();
            while (sd.Read()) lette.Add((sd.GetDouble(0), sd.IsDBNull(1) ? "" : sd.GetString(1)));
        }
        Conf("Soglie", lette.Count == soglieAttese.Count && lette.Zip(soglieAttese).All(z => Uguali(z.First.Soglia, z.Second.Soglia) && z.First.Buono == z.Second.Buono));
    }
    if (trovate != attese.Count) errori.Add($"righe collegate {trovate}, attese {attese.Count}");
    return errori;
}
#endregion Funzioni
