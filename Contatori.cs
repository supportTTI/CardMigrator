using System.Globalization;
using FirebirdSql.Data.FirebirdClient;

/// <summary>
/// campi di CARDDETTAGLIO da cui dipendono i contatori della card
/// </summary>
class DettaglioContatori
{
    public string IsPrepagata = "0", IsPostpagata = "0", Autoricarica = "0";
    public string PuntiPerEuro = "0:0", PuntiPerScontrino = "0:0";
    public string TipoSconto = "Percentuale", PercentualeSconto = "0", ValoreSconto = "0";
    public double Sconto;
    public string LimiteInPunti = "0";
    public double Limite;
}

/// <summary>
/// contatori mancanti delle card, con le regole di /SistemaContatoriCard di wsCard (ContatoriPerDettaglio, LimitiPerContatori,
/// AggiungiContatoriMancanti): aggiunge a 0 i contatori che il dettaglio chiede e la card non ha, sia per ogni
/// esercente sia per ogni circuito che ha gia' contatori sulla card.
/// Non toglie niente: rilanciarlo non cambia nulla
/// </summary>
static class Contatori
{
    public const int STANDARD = 0, EURO = 1, PUNTI = 4, SCONTO = 5;

    public static string Nome(int tipo) => tipo switch
    {
        STANDARD => "Standard", EURO => "Euro", PUNTI => "Punti", SCONTO => "Sconto", _ => tipo.ToString()
    };

    /// <summary>
    /// contatori che servono a una card con questo dettaglio: il primo e' il principale (Euro per prepagata,
    /// postpagata e autoricarica, Standard altrimenti), piu' Punti se raccoglie punti e Sconto se fa uno sconto
    /// </summary>
    public static int[] PerDettaglio(DettaglioContatori d)
    {
        var tipi = new List<int> { d.IsPrepagata == "1" || d.IsPostpagata == "1" || d.Autoricarica == "1" ? EURO : STANDARD };
        if (RapportoAttivo(d.PuntiPerEuro) || RapportoAttivo(d.PuntiPerScontrino)) tipi.Add(PUNTI);
        if (ScontoAttivo(d) != null) tipi.Add(SCONTO);
        return tipi.ToArray();
    }

    /// <summary>"Percentuale", "Valore" o "Tipologia"; null se la card non fa sconti</summary>
    public static string ScontoAttivo(DettaglioContatori d)
    {
        if (d.TipoSconto == "Tipologia") return "Tipologia";
        if (d.Sconto <= 0) return null;
        if (d.ValoreSconto == "1") return "Valore";
        if (d.PercentualeSconto == "1") return "Percentuale";
        return null;
    }

    /// <summary>rapporto "punti:euro" (es. "12:8"), spento se vuoto o "0:0"</summary>
    public static bool RapportoAttivo(string rapporto) =>
        (rapporto ?? "").Split(':').Any(parte =>
            float.TryParse(parte, NumberStyles.Float, CultureInfo.InvariantCulture, out float n) && n > 0);

    /// <summary>
    /// limite di ogni contatore, nell'ordine di tipi: sul principale quello del principale che c'era,
    /// sui punti la soglia del premio se e' in punti, sugli altri nessuno
    /// </summary>
    public static float?[] Limiti(DettaglioContatori d, int[] tipi, float? limitePrincipale) =>
        tipi.Select((tipo, i) =>
            i == 0 ? limitePrincipale
            : tipo == PUNTI && d.LimiteInPunti == "1" ? (float?)d.Limite
            : null).ToArray();

    /// <summary>contatore che puo' essere quello del saldo: non punti ne' sconto</summary>
    static bool DelSaldo(int tipo) => tipo != PUNTI && tipo != SCONTO;

    public const int ASSOC_ESERCENTE = 1, ASSOC_CIRCUITO = 2;

    /// <summary>contatori aggiunti a un gruppo della card: IdCir null = contatori dell'esercente, altrimenti del circuito</summary>
    public record Aggiunta(int IdCard, string Codice, int IdEse, int? IdCir, int[] Tipi);

    /// <summary>
    /// contatori che mancano a un gruppo (esercente o circuito) della card, con il loro limite, come
    /// AggiungiContatoriMancanti di wsCard; esistenti in ordine di creazione (IdConta)
    /// </summary>
    public static (int Tipo, float? Limite)[] Mancanti(DettaglioContatori d, IReadOnlyList<(int Tipo, float? Limite)> esistenti)
    {
        int[] tipi = PerDettaglio(d);
        // senza principale FirstOrDefault da' Limite null: il nuovo principale nasce senza limite
        var principale = esistenti.FirstOrDefault(c => DelSaldo(c.Tipo));
        float?[] limiti = Limiti(d, tipi, principale.Limite);
        return Enumerable.Range(0, tipi.Length)
            .Where(i => !esistenti.Any(c => c.Tipo == tipi[i]))
            .Select(i => (tipi[i], limiti[i]))
            .ToArray();
    }

    /// <summary>
    /// card non cancellate con un dettaglio: per ogni gruppo di contatori della card (ogni esercente, TipoAssociazione 1,
    /// e ogni circuito, TipoAssociazione 2) calcola i contatori mancanti e, con scrivi, li inserisce in tx.
    /// Quelli di un circuito prendono l'IdEse del primo contatore gia' presente di quel circuito
    /// </summary>
    public static List<Aggiunta> Sistema(FbConnection cn, FbTransaction tx, bool scrivi)
    {
        // dettaglio di ogni card
        var dettagli = new Dictionary<int, (string Codice, DettaglioContatori D)>();
        using (var cmd = new FbCommand(
            "SELECT c.IdCard, c.Codice, d.IsPrepagata, d.IsPostpagata, d.Autoricarica, d.PuntiPerEuro, d.PuntiPerScontrino, " +
            "d.TipoSconto, d.PercentualeSconto, d.ValoreSconto, d.Sconto, d.LimiteInPunti, d.Limite " +
            "FROM CardDat c JOIN CardDettaglio d ON d.Id = c.IdCardDettaglio WHERE c.Cancellata = 0", cn, tx))
        using (var dr = cmd.ExecuteReader())
        {
            string S(int i, string def) => dr.IsDBNull(i) ? def : dr.GetString(i).Trim();
            while (dr.Read())
            {
                dettagli[dr.GetInt32(0)] = (dr.GetString(1).Trim(), new DettaglioContatori
                {
                    IsPrepagata = S(2, "0"),
                    IsPostpagata = S(3, "0"),
                    Autoricarica = S(4, "0"),
                    PuntiPerEuro = S(5, "0:0"),
                    PuntiPerScontrino = S(6, "0:0"),
                    TipoSconto = S(7, "Percentuale"),
                    PercentualeSconto = S(8, "0"),
                    ValoreSconto = S(9, "0"),
                    Sconto = dr.IsDBNull(10) ? 0 : Convert.ToDouble(dr.GetValue(10)),
                    LimiteInPunti = S(11, "0"),
                    Limite = dr.IsDBNull(12) ? 0 : Convert.ToDouble(dr.GetValue(12)),
                });
            }
        }

        // contatori di quelle card raggruppati per esercente (TipoAssociazione 1, chiave IdEse) e per circuito
        // (TipoAssociazione 2, chiave IdCir), in ordine di creazione
        var gruppi = new Dictionary<(int IdCard, int Assoc, int Id), (int IdEse, List<(int Tipo, float? Limite)> Contatori)>();
        var maxConta = new Dictionary<int, int>();
        using (var cmd = new FbCommand(
            "SELECT cc.IdCard, cc.IdEse, cc.TipoContatore, cc.Limite, cc.IdConta, cc.TipoAssociazione, cc.IdCir FROM CardContDat cc " +
            "JOIN CardDat c ON c.IdCard = cc.IdCard WHERE c.Cancellata = 0 AND c.IdCardDettaglio IS NOT NULL " +
            "ORDER BY cc.IdCard, cc.IdConta", cn, tx))
        using (var dr = cmd.ExecuteReader())
        {
            while (dr.Read())
            {
                int idCard = dr.GetInt32(0);
                int idConta = dr.GetInt32(4);
                maxConta[idCard] = Math.Max(maxConta.GetValueOrDefault(idCard), idConta);
                if (dr.IsDBNull(1) || dr.IsDBNull(5)) continue;
                int idEse = dr.GetInt32(1);
                int assoc = Convert.ToInt32(dr.GetValue(5));
                int id;
                if (assoc == ASSOC_ESERCENTE) id = idEse;
                else if (assoc == ASSOC_CIRCUITO && !dr.IsDBNull(6)) id = dr.GetInt32(6);
                else continue;
                var chiave = (idCard, assoc, id);
                if (!gruppi.TryGetValue(chiave, out var gruppo)) gruppi[chiave] = gruppo = (idEse, new());
                gruppo.Contatori.Add((dr.GetInt32(2), dr.IsDBNull(3) ? null : Convert.ToSingle(dr.GetValue(3))));
            }
        }

        var aggiunte = new List<Aggiunta>();
        foreach (var ((idCard, assoc, id), (idEse, contatori)) in gruppi
            .OrderBy(g => g.Key.IdCard).ThenBy(g => g.Key.Assoc).ThenBy(g => g.Key.Id))
        {
            if (!dettagli.TryGetValue(idCard, out var card)) continue;
            var mancanti = Mancanti(card.D, contatori);
            if (mancanti.Length == 0) continue;
            int? idCir = assoc == ASSOC_CIRCUITO ? id : null;

            if (scrivi)
            {
                foreach (var (tipo, limite) in mancanti)
                {
                    int idConta = maxConta.GetValueOrDefault(idCard) + 1;
                    using var ins = new FbCommand(
                        "INSERT INTO CardContDat (IdCard, IdConta, TipoAssociazione, TipoContatore, IdEse, IdCir, Conta, Limite, Dati) " +
                        "VALUES (@IdCard, @IdConta, @Assoc, @Tipo, @IdEse, @IdCir, 0, @Limite, NULL)", cn, tx);
                    ins.Parameters.AddWithValue("@IdCard", idCard);
                    ins.Parameters.AddWithValue("@IdConta", idConta);
                    ins.Parameters.AddWithValue("@Assoc", assoc);
                    ins.Parameters.AddWithValue("@Tipo", tipo);
                    ins.Parameters.AddWithValue("@IdEse", idEse);
                    ins.Parameters.AddWithValue("@IdCir", idCir.HasValue ? idCir.Value : DBNull.Value);
                    ins.Parameters.AddWithValue("@Limite", limite.HasValue ? limite.Value : DBNull.Value);
                    ins.ExecuteNonQuery();
                    maxConta[idCard] = idConta;
                }
            }
            aggiunte.Add(new Aggiunta(idCard, card.Codice, idEse, idCir, mancanti.Select(m => m.Tipo).ToArray()));
        }
        return aggiunte;
    }
}
