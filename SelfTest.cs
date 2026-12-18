static class SelfTest
{
    const string Testata = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<Card xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\">\n";

    static string Xml(string nome, string prep, string post, string sconto, string auto, string valAuto, string scarico, string extra = "") =>
        Testata + $"  <ID>1</ID>\n  <Nome>{nome}</Nome>\n  <Prepagata>{prep}</Prepagata>\n  <Postpagata>{post}</Postpagata>\n" +
        $"  <LimiteInPunti>false</LimiteInPunti>\n  <LimiteInEuro>false</LimiteInEuro>\n  <Sconto>{sconto}</Sconto>\n" +
        $"  <Autoricarica>{auto}</Autoricarica>\n  <PuntiPerEuro>0:0</PuntiPerEuro>\n  <Limite>0</Limite>\n  <Giorni>0</Giorni>\n" +
        $"  <ValoreAutoricarica>{valAuto}</ValoreAutoricarica>\n  <Decimali>false</Decimali>\n  <Buono />\n  <Celiaci>false</Celiaci>\n" +
        $"  <RicaricaFiscale>false</RicaricaFiscale>\n  <IdListino>0</IdListino>\n  <PuntiPerScontrino>0:0</PuntiPerScontrino>\n" +
        $"  <ScaricoSuAutoricarica>{scarico}</ScaricoSuAutoricarica>\n  <RicaricaSuScaricoAutoricarica>false</RicaricaSuScaricoAutoricarica>\n" +
        $"  <ScaricoNonFiscaleCreditoPrepagata>false</ScaricoNonFiscaleCreditoPrepagata>\n{extra}</Card>";

    static int errori;
    static void Verifica(bool ok, string nome)
    {
        Console.WriteLine((ok ? "OK     " : "ERRORE ") + nome);
        if (!ok) errori++;
    }

    public static int Esegui()
    {
        var a = CardXml.Converti(Xml("PREPAGATA", "true", "false", "10", "false", "0", "Mai"));
        Verifica(a.Nome == "PREPAGATA" && a.IsPrepagata == "1" && a.IsPostpagata == "0" && a.IsStandard == "0", "prepagata");
        Verifica(a.Sconto == 10 && a.PercentualeSconto == "1" && a.ValoreSconto == "0", "sconto 10 senza TipoSconto = percentuale");
        Verifica(a.ScaricoSuAutoricarica == "Mai" && a.Persi.Count == 0 && a.Avvisi.Count == 0, "scarico Mai, nessuna perdita");

        var b = CardXml.Converti(Xml("AUTORICARICA", "false", "false", "0", "true", "5", "Pagamento"));
        Verifica(b.IsStandard == "1" && b.Autoricarica == "1" && b.PercentualeSuAutoricarica == 5 && b.ScaricoSuAutoricarica == "Pagamento", "autoricarica standard");
        Verifica(b.PercentualeSconto == "0" && b.ValoreSconto == "0", "sconto 0 senza flag");

        var c = CardXml.Converti(Xml("X", "false", "true", "7.50", "false", "2.5", "99", "  <TipoSconto>Valore</TipoSconto>\n"));
        Verifica(c.Sconto == 7.5 && c.ValoreSconto == "1" && c.PercentualeSconto == "0" && c.TipoSconto == "Valore", "sconto decimale e TipoSconto Valore");
        Verifica(c.PercentualeSuAutoricarica == 2.5 && c.ScaricoSuAutoricarica == "Tutti" && c.IsPostpagata == "1", "decimali autoricarica, scarico numerico 99");

        var d = CardXml.Converti(Xml("Y", "false", "false", "3", "false", "0", "Mai", "  <TipoSconto>Tipologia</TipoSconto>\n")
            .Replace("<Giorni>0</Giorni>", "<Giorni>30</Giorni>").Replace("<Celiaci>false</Celiaci>", "<Celiaci>true</Celiaci>"));
        Verifica(d.Persi.Count == 0 && d.Giorni == 30 && d.Celiaci == "1" && d.TipoSconto == "Tipologia" && d.PercentualeSconto == "0" && d.ValoreSconto == "0", "Giorni, Celiaci e TipoSconto Tipologia copiati, nessuna perdita");

        var e = CardXml.Converti(Xml("Bar & Co", "false", "false", "0", "false", "0", "Boh"));
        Verifica(e.ScaricoSuAutoricarica == "Mai" && e.Avvisi.Count == 1, "scarico sconosciuto = Mai con avviso; '&' gestita");

        var f = CardXml.Converti(Xml("Premio", "false", "false", "0", "false", "0", "Mai", "  <ValoreBuono>5</ValoreBuono>\n  <SoglieIncrementali>false</SoglieIncrementali>\n")
            .Replace("<LimiteInEuro>false</LimiteInEuro>", "<LimiteInEuro>true</LimiteInEuro>").Replace("<Limite>0</Limite>", "<Limite>100</Limite>"));
        Verifica(f.Soglie.Count == 1 && f.Soglie[0].Soglia == 100 && f.Soglie[0].Buono.StartsWith("Buono fedelt") && f.SoglieIncrementali == "0" && f.ValoreBuono == 0,
            "soglia da Limite/Buono, ValoreBuono nel testo, SoglieIncrementali");
        Verifica(CardXml.Converti(Xml("S", "false", "false", "0", "false", "0", "Mai")).Soglie.Count == 0, "premio spento: nessuna soglia");

        Verifica(CardXml.Modello(a) == "prepagata" || CardXml.Modello(a) == "sconto", "modello prepagata con sconto");
        Verifica(CardXml.Modello(CardXml.Converti(Xml("S", "false", "false", "0", "false", "0", "Mai"))) == "standard", "modello standard");
        Verifica(CardXml.Modello(b) == "autoricaricabile", "modello autoricaricabile");
        Verifica(CardXml.Modello(d) == "personalizzata", "modello personalizzata (celiaci)");

        // contatori per dettaglio, come ContatoriPerDettaglio / LimitiPerContatori di wsCard
        bool Tipi(DettaglioContatori dc, params int[] attesi) => Contatori.PerDettaglio(dc).SequenceEqual(attesi);
        Verifica(Tipi(new DettaglioContatori(), Contatori.STANDARD), "contatori standard: solo Standard");
        Verifica(Tipi(new DettaglioContatori { IsPrepagata = "1", PuntiPerEuro = "1:1" }, Contatori.EURO, Contatori.PUNTI), "contatori prepagata a punti: Euro e Punti");
        Verifica(Tipi(new DettaglioContatori { Autoricarica = "1", PuntiPerScontrino = "0.5:0" }, Contatori.EURO, Contatori.PUNTI), "contatori autoricarica, punti per scontrino decimali");
        Verifica(Tipi(new DettaglioContatori { TipoSconto = "Tipologia" }, Contatori.STANDARD, Contatori.SCONTO), "contatori sconto Tipologia: Sconto anche a 0");
        Verifica(Tipi(new DettaglioContatori { PercentualeSconto = "1", Sconto = 0 }, Contatori.STANDARD), "contatori sconto 0 col flag: niente Sconto");
        Verifica(Tipi(new DettaglioContatori { ValoreSconto = "1", Sconto = 2.5 }, Contatori.STANDARD, Contatori.SCONTO), "contatori sconto a valore");
        var dp = new DettaglioContatori { PuntiPerEuro = "1:1", LimiteInPunti = "1", Limite = 100, TipoSconto = "Tipologia" };
        var lim = Contatori.Limiti(dp, Contatori.PerDettaglio(dp), 50);
        Verifica(lim.Length == 3 && lim[0] == 50 && lim[1] == 100 && lim[2] == null, "limiti: principale dal vecchio, soglia in punti sul contatore Punti");
        var prepSconto = new DettaglioContatori { IsPrepagata = "1", PercentualeSconto = "1", Sconto = 10 };
        var m1 = Contatori.Mancanti(prepSconto, new List<(int, float?)> { (Contatori.STANDARD, null), (Contatori.EURO, null) });
        Verifica(m1.Length == 1 && m1[0].Tipo == Contatori.SCONTO && m1[0].Limite == null, "mancanti: Standard+Euro con prepagata e sconto -> solo Sconto (es. card di circuito)");
        var m2 = Contatori.Mancanti(prepSconto, new List<(int, float?)> { (Contatori.STANDARD, 30f) });
        Verifica(m2.Length == 2 && m2[0] == (Contatori.EURO, 30f) && m2[1].Tipo == Contatori.SCONTO, "mancanti: solo Standard -> Euro col suo limite e Sconto");
        Verifica(Contatori.Mancanti(prepSconto, new List<(int, float?)> { (1, null), (5, null) }).Length == 0, "mancanti: niente se c'e' gia' tutto");

        try { CardXml.Converti("non e xml"); Verifica(false, "xml non valido scartato"); }
        catch (ErroreXml) { Verifica(true, "xml non valido scartato"); }

        UnisciDoppioni.Membro M(int id, string v, int card) => new(id, v, "n", "c", card);
        Verifica(UnisciDoppioni.Scegli(new[] { M(1086, "lrsgrl74s02c424o", 3), M(1986, "LRSGRL74S02C424O", 0) }).Tenuta.IdAna == 1986,
            "doppioni: tiene quella in maiuscolo anche con meno card");
        Verifica(UnisciDoppioni.Scegli(new[] { M(1840, "mrrnlg76d13f205x", 1), M(2531, "MRRNLG76d13f205x", 2) }).Tenuta.IdAna == 2531,
            "doppioni: nessuna in maiuscolo, tiene quella con piu' card");
        Verifica(UnisciDoppioni.Scegli(new[] { M(10, "ABC", 1), M(20, "ABC", 1), M(5, "abc", 9) }).Tenuta.IdAna == 20,
            "doppioni: piu' in maiuscolo con le stesse card, tiene la piu' recente");

        Verifica(UnisciDoppioni.ValoreValido("CODFISCALE", "mrrnlg76d13f205x") && UnisciDoppioni.ValoreValido("CODFISCALE", "01234567890") &&
            !UnisciDoppioni.ValoreValido("CODFISCALE", "ND") && !UnisciDoppioni.ValoreValido("CODFISCALE", "M"), "doppioni: codici fiscali segnaposto non uniti");

        Console.WriteLine(errori == 0 ? "Tutti i test passati" : $"{errori} test falliti");
        return errori == 0 ? 0 : 1;
    }
}
