using System.Text;
using System.Text.RegularExpressions;
using FirebirdSql.Data.FirebirdClient;

/// <summary>
/// unisce i clienti doppi (stesso CODFISCALE o PIVA, maiuscole ignorate, nello stesso esercente) che bloccano gli indici
/// UQ_ANAGDAT_ESE_*: per ogni gruppo tiene un'anagrafica, sposta su quella tutte le righe che puntavano alle altre
/// (card, clienti cloud/gestionale, ogni colonna IDANA), completa i suoi campi vuoti con quelli dei doppioni e segna i
/// doppioni come cancellati (CANCELLATA = 1, non vengono eliminati)
/// </summary>
static class UnisciDoppioni
{
    public record Membro(int IdAna, string Valore, string Nome, string Cognome, int CardAttive);

    // campi copiati dal doppione solo se nell'anagrafica tenuta sono vuoti (PIVA e CODFISCALE esclusi: sono le chiavi dei doppioni)
    static readonly string[] CampiDaCompletare = { "INDIRIZZO1", "INDIRIZZO2", "CITTA", "PROV", "CAP", "EMAIL", "CEL", "TEL", "FACEBOOK" };

    /// <summary>
    /// solo un codice fiscale (16 caratteri, omocodia compresa, o 11 cifre) o una partita iva (11 cifre) veri identificano una
    /// persona: valori come "ND", "M", "X" sono segnaposti messi a clienti diversi e quei clienti non vanno uniti
    /// </summary>
    public static bool ValoreValido(string campo, string valore)
    {
        string v = (valore ?? "").Trim().ToUpperInvariant();
        if (campo == "PIVA") return Regex.IsMatch(v, @"^(IT)?\d{11}$");
        return Regex.IsMatch(v, @"^[A-Z]{6}[0-9LMNPQRSTUV]{2}[A-EHLMPRST][0-9LMNPQRSTUV]{2}[A-Z][0-9LMNPQRSTUV]{3}[A-Z]$") ||
               Regex.IsMatch(v, @"^\d{11}$");
    }

    /// <summary>
    /// quale anagrafica tenere: quella col valore tutto maiuscolo; a parita' quella con piu' card attive, poi la piu' recente (IdAna piu' alto)
    /// </summary>
    public static (Membro Tenuta, string Motivo) Scegli(IReadOnlyList<Membro> gruppo)
    {
        bool Maiuscolo(Membro m) => m.Valore == m.Valore.ToUpperInvariant();
        var ordinati = gruppo.OrderByDescending(Maiuscolo).ThenByDescending(m => m.CardAttive).ThenByDescending(m => m.IdAna).ToList();
        var t = ordinati[0];
        int maiuscoli = gruppo.Count(Maiuscolo);
        string motivo = maiuscoli == 1 && Maiuscolo(t) ? "valore in maiuscolo"
            : (maiuscoli > 1 ? "valore in maiuscolo, " : "nessun valore tutto maiuscolo, ") +
              (gruppo.Count(m => m.CardAttive == t.CardAttive) == 1 ? "piu' card attive" : "IdAna piu' recente");
        return (t, motivo);
    }

    /// <param name="tx">in prova una transazione di sola lettura (nulla viene scritto), con --apply una di scrittura che il chiamante conferma</param>
    /// <returns>anagrafiche unite (o che verrebbero unite in prova)</returns>
    public static int Esegui(FbConnection cn, FbTransaction tx, bool apply, string percorsoLog)
    {
        Console.WriteLine();
        Console.WriteLine("== Unione dei clienti doppi");
        var doppioni = Schema.DoppioniAnagrafica(cn, tx);
        if (doppioni.Count == 0)
        {
            Console.WriteLine("Nessun cliente doppio.");
            return 0;
        }

        var riferimenti = Riferimenti(cn, tx);
        Console.WriteLine("Colonne che puntano a ANAGDAT.IDANA (vengono spostate sull'anagrafica tenuta): " +
            string.Join(", ", riferimenti.Select(r => $"{r.Tabella}.{r.Colonna}")));

        var unitaIn = new Dictionary<int, int>();   // IdAna unita -> IdAna tenuta (un cliente puo' essere doppio sia per CF sia per PIVA)
        var log = new StringBuilder("Campo;IdEse;Valore;IdAnaTenuta;NomeTenuta;IdAnaUnita;NomeUnita;Spostate;CampiCompletati\n");
        string Q(string v) => "\"" + (v ?? "").Replace("\"", "\"\"") + "\"";
        int unite = 0, gruppi = 0, svuotate = 0;

        foreach (var g in doppioni.GroupBy(d => (d.Campo, d.IdEse, Chiave: d.Valore.ToUpperInvariant())))
        {
            var membri = g.Select(d => d.IdAna).Distinct()
                .Select(id => unitaIn.TryGetValue(id, out var nuovo) ? nuovo : id).Distinct()
                .Select(id => Leggi(cn, tx, g.Key.Campo, id)).ToList();
            if (membri.Count < 2) continue;

            Console.WriteLine();
            Console.WriteLine($"  Esercente {g.Key.IdEse}, {g.Key.Campo} {g.Key.Chiave}:");
            if (!ValoreValido(g.Key.Campo, g.Key.Chiave))
            {
                // segnaposto: clienti diversi, non si uniscono; il valore non e' un dato e si toglie (NULL: il vecchio vincolo UNIQUE
                // globale, se c'e' ancora, accetta piu' NULL ma un solo '', e l'indice per esercente ignora entrambi)
                foreach (var m in membri)
                {
                    if (apply)
                    {
                        using var cmd = new FbCommand($"UPDATE ANAGDAT SET {g.Key.Campo} = NULL WHERE IDANA = @id", cn, tx);
                        cmd.Parameters.AddWithValue("@id", m.IdAna);
                        cmd.ExecuteNonQuery();
                    }
                    svuotate++;
                    Console.WriteLine($"    SVUOTO  IdAna {m.IdAna,-6} {Nome(m),-35} {g.Key.Campo} '{m.Valore}' -> vuoto ({g.Key.Campo} non valido: clienti diversi, non uniti)");
                    log.AppendLine($"{g.Key.Campo};{g.Key.IdEse};{Q(g.Key.Chiave)};;;{m.IdAna};{Q(Nome(m))};;{Q($"{g.Key.Campo} svuotato, era '{m.Valore}'")}");
                }
                continue;
            }
            gruppi++;

            var (tenuta, motivo) = Scegli(membri);
            Console.WriteLine($"    TENGO   IdAna {tenuta.IdAna,-6} {Nome(tenuta),-35} {g.Key.Campo} '{tenuta.Valore}', {tenuta.CardAttive} card attive ({motivo})");

            foreach (var doppio in membri.Where(m => m.IdAna != tenuta.IdAna))
            {
                var spostate = new List<string>();
                foreach (var r in riferimenti)
                {
                    var chiavi = Chiavi(cn, tx, r, doppio.IdAna);
                    if (chiavi.Count == 0) continue;
                    if (apply)
                    {
                        using var cmd = new FbCommand($"UPDATE {r.Tabella} SET {r.Colonna} = @nuovo WHERE {r.Colonna} = @vecchio", cn, tx);
                        cmd.Parameters.AddWithValue("@nuovo", tenuta.IdAna);
                        cmd.Parameters.AddWithValue("@vecchio", doppio.IdAna);
                        cmd.ExecuteNonQuery();
                    }
                    spostate.Add($"{r.Tabella}: {chiavi.Count}" + (r.Chiave != null ? $" ({r.Chiave} {string.Join(" ", chiavi)})" : ""));
                }

                var completati = Completa(cn, tx, apply, tenuta.IdAna, doppio.IdAna);

                if (apply)
                {
                    string dataUpd = Schema.Colonna(cn, tx, "ANAGDAT", "DATAUPD") ? ", DATAUPD = CURRENT_TIMESTAMP" : "";
                    using var cmd = new FbCommand($"UPDATE ANAGDAT SET CANCELLATA = 1{dataUpd} WHERE IDANA = @id", cn, tx);
                    cmd.Parameters.AddWithValue("@id", doppio.IdAna);
                    cmd.ExecuteNonQuery();
                }
                unitaIn[doppio.IdAna] = tenuta.IdAna;
                foreach (var k in unitaIn.Where(p => p.Value == doppio.IdAna).Select(p => p.Key).ToList()) unitaIn[k] = tenuta.IdAna;
                unite++;

                Console.WriteLine($"    UNISCO  IdAna {doppio.IdAna,-6} {Nome(doppio),-35} {g.Key.Campo} '{doppio.Valore}' -> {tenuta.IdAna}");
                Console.WriteLine($"            spostate: {(spostate.Count == 0 ? "nessuna riga" : string.Join("; ", spostate))}");
                if (completati.Count > 0)
                    Console.WriteLine($"            completati su {tenuta.IdAna}: {string.Join(", ", completati.Select(c => $"{c.Campo}='{c.Valore}'"))}");
                Console.WriteLine($"            IdAna {doppio.IdAna} segnata come cancellata");
                log.AppendLine($"{g.Key.Campo};{g.Key.IdEse};{Q(g.Key.Chiave)};{tenuta.IdAna};{Q(Nome(tenuta))};{doppio.IdAna};{Q(Nome(doppio))};" +
                    $"{Q(string.Join("; ", spostate))};{Q(string.Join("; ", completati.Select(c => $"{c.Campo}={c.Valore}")))}");
            }

            // il valore tenuto in maiuscolo, come lo scrive wsCard; non se un'altra anagrafica (anche cancellata) ha gia' quel valore:
            // il vecchio vincolo UNIQUE globale, se c'e' ancora, lo rifiuterebbe
            string maiuscolo = tenuta.Valore.ToUpperInvariant();
            if (tenuta.Valore != maiuscolo)
            {
                int occupato;
                using (var cmd = new FbCommand($"SELECT COUNT(*) FROM ANAGDAT WHERE {g.Key.Campo} = @v AND IDANA <> @id", cn, tx))
                {
                    cmd.Parameters.AddWithValue("@v", maiuscolo);
                    cmd.Parameters.AddWithValue("@id", tenuta.IdAna);
                    occupato = Convert.ToInt32(cmd.ExecuteScalar());
                }
                if (occupato > 0)
                    Console.WriteLine($"            {g.Key.Campo} di {tenuta.IdAna} lasciato '{tenuta.Valore}': '{maiuscolo}' e' gia' di un'altra anagrafica");
                else
                {
                    if (apply)
                    {
                        using var cmd = new FbCommand($"UPDATE ANAGDAT SET {g.Key.Campo} = @v WHERE IDANA = @id", cn, tx);
                        cmd.Parameters.AddWithValue("@v", maiuscolo);
                        cmd.Parameters.AddWithValue("@id", tenuta.IdAna);
                        cmd.ExecuteNonQuery();
                    }
                    Console.WriteLine($"            {g.Key.Campo} di {tenuta.IdAna} portato in maiuscolo: '{maiuscolo}'");
                }
            }
        }

        File.WriteAllText(percorsoLog, log.ToString(), new UTF8Encoding(true));
        Console.WriteLine();
        Console.WriteLine(apply
            ? $"Unite {unite} anagrafiche in {gruppi} gruppi, svuotato il valore non valido di {svuotate}. Elenco (per tornare indietro) in {Path.GetFullPath(percorsoLog)}"
            : $"Con --apply verrebbero unite {unite} anagrafiche in {gruppi} gruppi e svuotato il valore non valido di {svuotate}. Elenco in {Path.GetFullPath(percorsoLog)}");
        return unite;
    }

    static string Nome(Membro m)
    {
        string n = (m.Nome ?? "").Trim(), c = (m.Cognome ?? "").Trim();
        return "\"" + (string.Equals(n, c, StringComparison.OrdinalIgnoreCase) || c == "" ? n : $"{n} {c}") + "\"";
    }

    static Membro Leggi(FbConnection cn, FbTransaction tx, string campo, int idAna)
    {
        using var cmd = new FbCommand(
            $"SELECT a.{campo}, a.Nome, a.Cognome, (SELECT COUNT(*) FROM CardDat c WHERE c.IdAna = a.IdAna AND c.Cancellata = 0) " +
            "FROM AnagDat a WHERE a.IdAna = @id", cn, tx);
        cmd.Parameters.AddWithValue("@id", idAna);
        using var dr = cmd.ExecuteReader();
        dr.Read();
        return new Membro(idAna, dr.IsDBNull(0) ? "" : dr.GetString(0), dr.GetString(1), dr.GetString(2), Convert.ToInt32(dr.GetValue(3)));
    }

    record Riferimento(string Tabella, string Colonna, string Chiave);

    /// <summary>colonne con una chiave esterna verso ANAGDAT, piu' ogni colonna IDANA di altre tabelle anche senza chiave esterna</summary>
    static List<Riferimento> Riferimenti(FbConnection cn, FbTransaction tx)
    {
        var lista = new List<(string, string)>();
        using (var cmd = new FbCommand(
            "SELECT TRIM(fk.RDB$RELATION_NAME), TRIM(s.RDB$FIELD_NAME) FROM RDB$RELATION_CONSTRAINTS fk " +
            "JOIN RDB$REF_CONSTRAINTS r ON r.RDB$CONSTRAINT_NAME = fk.RDB$CONSTRAINT_NAME " +
            "JOIN RDB$RELATION_CONSTRAINTS pk ON pk.RDB$CONSTRAINT_NAME = r.RDB$CONST_NAME_UQ " +
            "JOIN RDB$INDEX_SEGMENTS s ON s.RDB$INDEX_NAME = fk.RDB$INDEX_NAME " +
            "WHERE fk.RDB$CONSTRAINT_TYPE = 'FOREIGN KEY' AND pk.RDB$RELATION_NAME = 'ANAGDAT' " +
            "UNION " +
            "SELECT TRIM(rf.RDB$RELATION_NAME), TRIM(rf.RDB$FIELD_NAME) FROM RDB$RELATION_FIELDS rf " +
            "JOIN RDB$RELATIONS rel ON rel.RDB$RELATION_NAME = rf.RDB$RELATION_NAME " +
            "WHERE rf.RDB$FIELD_NAME = 'IDANA' AND rf.RDB$RELATION_NAME <> 'ANAGDAT' " +
            "AND COALESCE(rel.RDB$SYSTEM_FLAG, 0) = 0 AND rel.RDB$VIEW_BLR IS NULL", cn, tx))
        using (var dr = cmd.ExecuteReader())
            while (dr.Read()) lista.Add((dr.GetString(0), dr.GetString(1)));

        return lista.Distinct().OrderBy(r => r.Item1).ThenBy(r => r.Item2)
            .Select(r => new Riferimento(r.Item1, r.Item2, ChiavePrimaria(cn, tx, r.Item1))).ToList();
    }

    /// <summary>la colonna della chiave primaria, se e' una sola: serve a scrivere nel log quali righe sono state spostate</summary>
    static string ChiavePrimaria(FbConnection cn, FbTransaction tx, string tabella)
    {
        var colonne = new List<string>();
        using var cmd = new FbCommand(
            "SELECT TRIM(s.RDB$FIELD_NAME) FROM RDB$RELATION_CONSTRAINTS rc JOIN RDB$INDEX_SEGMENTS s ON s.RDB$INDEX_NAME = rc.RDB$INDEX_NAME " +
            "WHERE rc.RDB$RELATION_NAME = @t AND rc.RDB$CONSTRAINT_TYPE = 'PRIMARY KEY'", cn, tx);
        cmd.Parameters.AddWithValue("@t", tabella);
        using var dr = cmd.ExecuteReader();
        while (dr.Read()) colonne.Add(dr.GetString(0));
        return colonne.Count == 1 ? colonne[0] : null;
    }

    /// <summary>chiavi delle righe che puntano al doppione (senza chiave primaria semplice: una voce per riga)</summary>
    static List<string> Chiavi(FbConnection cn, FbTransaction tx, Riferimento r, int idAna)
    {
        var chiavi = new List<string>();
        using var cmd = new FbCommand(
            $"SELECT {(r.Chiave ?? "1")} FROM {r.Tabella} WHERE {r.Colonna} = @id" + (r.Chiave != null ? $" ORDER BY {r.Chiave}" : ""), cn, tx);
        cmd.Parameters.AddWithValue("@id", idAna);
        using var dr = cmd.ExecuteReader();
        while (dr.Read()) chiavi.Add(Convert.ToString(dr.GetValue(0)));
        return chiavi;
    }

    /// <summary>copia sull'anagrafica tenuta i campi che ha vuoti e il doppione ha pieni</summary>
    static List<(string Campo, string Valore)> Completa(FbConnection cn, FbTransaction tx, bool apply, int tenuta, int doppio)
    {
        var completati = new List<(string, string)>();
        var campi = CampiDaCompletare.Where(c => Schema.Colonna(cn, tx, "ANAGDAT", c)).ToList();
        string Leggi(int id, string campo)
        {
            using var cmd = new FbCommand($"SELECT {campo} FROM AnagDat WHERE IdAna = @id", cn, tx);
            cmd.Parameters.AddWithValue("@id", id);
            var v = cmd.ExecuteScalar();
            return v == null || v is DBNull ? null : Convert.ToString(v)?.Trim();
        }
        foreach (var campo in campi)
        {
            string valTenuta = Leggi(tenuta, campo), valDoppio = Leggi(doppio, campo);
            // "string" e' il valore di prova del vecchio wsCard: non va copiato
            if (!string.IsNullOrEmpty(valTenuta) || string.IsNullOrEmpty(valDoppio) || valDoppio == "string") continue;
            if (apply)
            {
                using var cmd = new FbCommand($"UPDATE ANAGDAT SET {campo} = @v WHERE IDANA = @id", cn, tx);
                cmd.Parameters.AddWithValue("@v", valDoppio);
                cmd.Parameters.AddWithValue("@id", tenuta);
                cmd.ExecuteNonQuery();
            }
            completati.Add((campo, valDoppio));
        }
        return completati;
    }
}
