using System.Globalization;
using System.Xml.Linq;

/// <summary>
/// riga di CARDDETTAGLIO ricavata dall'XML (CardDat.Dati) di cashwork
/// </summary>
class RigaDettaglio
{
    public string Nome, IsStandard, IsPrepagata, IsPostpagata, RicaricaFiscale, DocumentoNoFiscale,
        Autoricarica, ScaricoSuAutoricarica, RicaricaSuScaricoAutoricarica, LimiteInPunti, LimiteInEuro, Buono,
        PuntiPerEuro, PuntiPerScontrino, Decimali, PercentualeSconto, ValoreSconto, InviareResoconto, TipoSconto, Celiaci;
    public double PercentualeSuAutoricarica, Limite, Sconto, ValoreBuono;
    /// <summary>"1" = soglie incrementali (default), "0" = soglie uguali ammesse</summary>
    public string SoglieIncrementali = "1";
    /// <summary>true se la card ha il resoconto via mail o altre opzioni usate solo per dedurre il modello</summary>
    public bool ResocontoMail;
    /// <summary>soglia del premio da scrivere in CARDSOGLIE (una sola, ricavata da Limite/Buono); vuota se il premio e' spento</summary>
    public List<(double Soglia, string Buono)> Soglie = new();
    public int IdListino, Giorni;

    /// <summary>dati dell'XML che CARDDETTAGLIO non puo' contenere (la conversione li perde); oggi nessuno</summary>
    public List<string> Persi = new();
    /// <summary>valori corretti o ricondotti a un default</summary>
    public List<string> Avvisi = new();
}

class ErroreXml : Exception
{
    public ErroreXml(string m) : base(m) { }
}

static class CardXml
{
    static readonly string[] ScaricoValidi = { "Mai", "Pagamento", "Sconto", "Tutti" };
    static readonly string[] TipiSconto = { "Percentuale", "Valore", "Tipologia" };

    /// <summary>
    /// CardDat.Dati valorizzato solo con il marcatore "GIFT" (la vecchia app lo usava per riconoscere le gift card; ora le gift card sono card Celiaci)
    /// </summary>
    public static bool EGift(string dati) => string.Equals(dati.Trim(new[] { (char)0xFEFF, (char)32, (char)13, (char)10, (char)9 }), "GIFT", StringComparison.OrdinalIgnoreCase);

    public static RigaDettaglio Gift() => new RigaDettaglio
    {
        Nome = "Gift card", IsStandard = "0", IsPrepagata = "1", IsPostpagata = "0",
        RicaricaFiscale = "0", DocumentoNoFiscale = "0", Autoricarica = "0", ScaricoSuAutoricarica = "Mai",
        RicaricaSuScaricoAutoricarica = "0", LimiteInPunti = "0", LimiteInEuro = "0", Buono = null,
        PuntiPerEuro = "0:0", PuntiPerScontrino = "0:0", Decimali = "0", PercentualeSconto = "0", ValoreSconto = "0",
        InviareResoconto = "0", TipoSconto = "Percentuale", Celiaci = "1",
    };

    public static RigaDettaglio Converti(string dati)
    {
        XDocument doc;
        string pulito = dati.Trim('﻿', ' ', '\r', '\n', '\t');
        try
        {
            doc = XDocument.Parse(pulito);
        }
        catch (Exception)
        {
            // come GetAnagCardDaDati di cashwork: '&' non valido e simbolo euro
            try
            {
                doc = XDocument.Parse(pulito.Replace("&", "e").Replace("€", ""));
            }
            catch (Exception ex)
            {
                throw new ErroreXml("XML non valido: " + ex.Message);
            }
        }
        if (doc.Root == null || doc.Root.Name.LocalName != "Card")
            throw new ErroreXml("la radice non e' <Card>");

        var r = new RigaDettaglio();
        var e = doc.Root;

        string Testo(string nome) => e.Elements().FirstOrDefault(x => x.Name.LocalName == nome)?.Value.Trim();
        bool Esiste(string nome) => e.Elements().Any(x => x.Name.LocalName == nome);
        bool Bool(string nome) => string.Equals(Testo(nome), "true", StringComparison.OrdinalIgnoreCase) || Testo(nome) == "1";
        string Flag(string nome) => Bool(nome) ? "1" : "0";
        double Num(string nome)
        {
            var t = Testo(nome);
            if (string.IsNullOrEmpty(t)) return 0;
            if (!double.TryParse(t.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                throw new ErroreXml($"valore non numerico in <{nome}>: '{t}'");
            return d;
        }

        r.Nome = Testo("Nome");
        if (string.IsNullOrEmpty(r.Nome))
        {
            r.Nome = "Senza nome";
            r.Avvisi.Add("Nome vuoto");
        }
        if (r.Nome.Length > 80)
        {
            r.Nome = r.Nome.Substring(0, 80);
            r.Avvisi.Add("Nome troncato a 80 caratteri");
        }

        r.IsPrepagata = Flag("Prepagata");
        r.IsPostpagata = Flag("Postpagata");
        r.IsStandard = r.IsPrepagata == "0" && r.IsPostpagata == "0" ? "1" : "0";
        r.RicaricaFiscale = Flag("RicaricaFiscale");
        r.DocumentoNoFiscale = Flag("ScaricoNonFiscaleCreditoPrepagata");
        r.Autoricarica = Flag("Autoricarica");

        r.PercentualeSuAutoricarica = Num("ValoreAutoricarica");
        if (r.PercentualeSuAutoricarica < 0 || r.PercentualeSuAutoricarica > 100)
        {
            r.Avvisi.Add($"ValoreAutoricarica {r.PercentualeSuAutoricarica} fuori da 0-100 (wsCard lo rifiuterebbe in modifica)");
        }

        // l'XML scrive il nome dell'enum (Mai, Pagamento, ...); accetto anche il numero
        var scarico = Testo("ScaricoSuAutoricarica");
        string scaricoNorm = null;
        if (!string.IsNullOrEmpty(scarico))
        {
            scaricoNorm = ScaricoValidi.FirstOrDefault(v => string.Equals(v, scarico, StringComparison.OrdinalIgnoreCase));
            if (scaricoNorm == null)
            {
                scaricoNorm = scarico switch { "0" => "Mai", "1" => "Pagamento", "2" => "Sconto", "99" => "Tutti", _ => null };
            }
        }
        if (scaricoNorm == null)
        {
            if (!string.IsNullOrEmpty(scarico)) r.Avvisi.Add($"ScaricoSuAutoricarica '{scarico}' sconosciuto, usato Mai");
            scaricoNorm = "Mai";
        }
        r.ScaricoSuAutoricarica = scaricoNorm;
        r.RicaricaSuScaricoAutoricarica = Flag("RicaricaSuScaricoAutoricarica");

        r.LimiteInPunti = Flag("LimiteInPunti");
        r.LimiteInEuro = Flag("LimiteInEuro");
        r.Limite = Num("Limite");
        if (r.Limite < 0) { r.Avvisi.Add("Limite negativo"); }

        r.Buono = string.IsNullOrEmpty(Testo("Buono")) ? null : Testo("Buono");
        // Buono vuoto con ValoreBuono: come cashwork usa il testo fisso del buono fedelta'
        double valoreBuono = Num("ValoreBuono");
        if (r.Buono == null && valoreBuono > 0) r.Buono = TestoBuonoFedelta(valoreBuono);
        if (r.Buono != null && r.Buono.Length > 2000)
        {
            r.Buono = r.Buono.Substring(0, 2000);
            r.Avvisi.Add("Buono troncato a 2000 caratteri");
        }
        // ValoreBuono non si usa piu' (wsCard v340): resta a 0, il valore e' nel testo del buono
        r.ValoreBuono = 0;
        r.SoglieIncrementali = Esiste("SoglieIncrementali") && !Bool("SoglieIncrementali") ? "0" : "1";

        r.PuntiPerEuro = RapportoPunti(Testo("PuntiPerEuro"), "PuntiPerEuro", r);
        r.PuntiPerScontrino = RapportoPunti(Testo("PuntiPerScontrino"), "PuntiPerScontrino", r);
        r.Decimali = Flag("Decimali");
        r.IdListino = (int)Num("IdListino");

        // sconto: TipoSconto manca negli XML vecchi (default cashwork: Percentuale)
        r.Sconto = Num("Sconto");
        var tipo = Esiste("TipoSconto") ? Testo("TipoSconto") : "Percentuale";
        r.TipoSconto = TipiSconto.FirstOrDefault(v => string.Equals(v, tipo, StringComparison.OrdinalIgnoreCase))
            ?? tipo switch { "0" => "Percentuale", "1" => "Valore", "2" => "Tipologia", _ => null };
        if (r.TipoSconto == null)
        {
            r.Avvisi.Add($"TipoSconto '{tipo}' sconosciuto, usato Percentuale");
            r.TipoSconto = "Percentuale";
        }
        // i due flag restano per TSM: Tipologia non ha un flag
        r.PercentualeSconto = r.Sconto != 0 && r.TipoSconto == "Percentuale" ? "1" : "0";
        r.ValoreSconto = r.Sconto != 0 && r.TipoSconto == "Valore" ? "1" : "0";
        r.InviareResoconto = Flag("ResocontoMail");

        r.Giorni = (int)Num("Giorni");
        if (r.Giorni < 0) { r.Avvisi.Add($"Giorni negativo ({r.Giorni}), usato 0"); r.Giorni = 0; }
        r.Celiaci = Flag("Celiaci");
        r.ResocontoMail = r.InviareResoconto == "1";

        // soglia del premio (CARDSOGLIE): quella che c'e' in Limite/Buono, come la migrazione v340 di wsCard
        if ((r.LimiteInPunti == "1" || r.LimiteInEuro == "1") && r.Limite > 0) r.Soglie.Add((r.Limite, r.Buono));

        return r;
    }

    /// <summary>testo fisso del buono fedelta' (Card.TestoBuonoFedelta di cashwork)</summary>
    static string TestoBuonoFedelta(double valore) =>
        "Buono fedeltà da " + valore.ToString("0.00", CultureInfo.GetCultureInfo("it-IT")) + " € valido sul prossimo acquisto";

    /// <summary>
    /// chiave del modello predefinito che descrive la card (ModelliCard.Deduci di cashwork):
    /// standard, prepagata, conto, punti, autoricaricabile, sconto, personalizzata
    /// </summary>
    public static string Modello(RigaDettaglio c)
    {
        bool prepagata = c.IsPrepagata == "1", postpagata = c.IsPostpagata == "1", autoricarica = c.Autoricarica == "1";
        bool limitePunti = c.LimiteInPunti == "1", limiteEuro = c.LimiteInEuro == "1";
        bool punti = c.PuntiPerEuro != "0:0" || c.PuntiPerScontrino != "0:0";
        bool sconto = c.Sconto != 0 || c.TipoSconto == "Tipologia";
        bool soglia = limitePunti || limiteEuro;
        bool fiscale = c.RicaricaFiscale == "1" || c.DocumentoNoFiscale == "1";

        if (c.Celiaci == "1" || (prepagata && postpagata)) return "personalizzata";
        if (postpagata)
        {
            if (autoricarica || punti || fiscale || !limiteEuro || limitePunti) return "personalizzata";
            return sconto ? "sconto" : "conto";
        }
        if (c.ResocontoMail || (fiscale && !prepagata)) return "personalizzata";
        if (!autoricarica && !punti && !sconto && !soglia) return prepagata ? "prepagata" : "standard";
        if (autoricarica) return !punti && !sconto && !soglia ? "autoricaricabile" : "personalizzata";
        if (punti && !sconto && limitePunti && !limiteEuro) return "punti";
        if (sconto && !punti && !soglia) return "sconto";
        if (!prepagata) return "standard";
        return "personalizzata";
    }

    // formato "a:b"; se manca o e' troppo lungo per VARCHAR(12) uso 0:0
    static string RapportoPunti(string v, string nome, RigaDettaglio r)
    {
        if (string.IsNullOrEmpty(v)) return "0:0";
        if (v.Length > 12 || !v.Contains(':'))
        {
            r.Avvisi.Add($"{nome} '{v}' non valido, usato 0:0");
            return "0:0";
        }
        return v;
    }
}
