using FirebirdSql.Data.FirebirdClient;

/// <summary>
/// un passo dello schema richiesto dal nuovo wsCard: si esegue solo se manca
/// </summary>
class PassoSchema
{
    public string Nome;
    public Func<FbConnection, FbTransaction, bool> Presente;
    public string[] Ddl;
}

static class Schema
{
    #region Metadati
    static int Conta(FbConnection cn, FbTransaction tx, string sql, params (string Nome, object Valore)[] parametri)
    {
        using var cmd = new FbCommand(sql, cn, tx);
        foreach (var p in parametri) cmd.Parameters.AddWithValue(p.Nome, p.Valore);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    public static bool Tabella(FbConnection cn, FbTransaction tx, string tabella) =>
        Conta(cn, tx, "SELECT COUNT(*) FROM RDB$RELATIONS WHERE RDB$RELATION_NAME = @t AND RDB$VIEW_BLR IS NULL", ("@t", tabella)) > 0;

    public static bool Colonna(FbConnection cn, FbTransaction tx, string tabella, string colonna) =>
        Conta(cn, tx, "SELECT COUNT(*) FROM RDB$RELATION_FIELDS WHERE RDB$RELATION_NAME = @t AND RDB$FIELD_NAME = @c",
            ("@t", tabella), ("@c", colonna)) > 0;

    public static bool Vincolo(FbConnection cn, FbTransaction tx, string nome) =>
        Conta(cn, tx, "SELECT COUNT(*) FROM RDB$RELATION_CONSTRAINTS WHERE RDB$CONSTRAINT_NAME = @n", ("@n", nome)) > 0;

    public static bool Indice(FbConnection cn, FbTransaction tx, string nome) =>
        Conta(cn, tx, "SELECT COUNT(*) FROM RDB$INDICES WHERE RDB$INDEX_NAME = @n", ("@n", nome)) > 0;

    /// <summary>codice tipo Firebird della colonna (8 = INTEGER, 27 = DOUBLE PRECISION)</summary>
    public static int TipoColonna(FbConnection cn, FbTransaction tx, string tabella, string colonna) =>
        Conta(cn, tx,
            "SELECT f.RDB$FIELD_TYPE FROM RDB$RELATION_FIELDS rf JOIN RDB$FIELDS f ON f.RDB$FIELD_NAME = rf.RDB$FIELD_SOURCE " +
            "WHERE rf.RDB$RELATION_NAME = @t AND rf.RDB$FIELD_NAME = @c", ("@t", tabella), ("@c", colonna));

    public static bool NotNull(FbConnection cn, FbTransaction tx, string tabella, string colonna) =>
        Conta(cn, tx,
            "SELECT COUNT(*) FROM RDB$RELATION_FIELDS rf JOIN RDB$FIELDS f ON f.RDB$FIELD_NAME = rf.RDB$FIELD_SOURCE " +
            "WHERE rf.RDB$RELATION_NAME = @t AND rf.RDB$FIELD_NAME = @c " +
            "AND (COALESCE(rf.RDB$NULL_FLAG, 0) = 1 OR COALESCE(f.RDB$NULL_FLAG, 0) = 1)", ("@t", tabella), ("@c", colonna)) > 0;
    #endregion Metadati

    #region Passi
    const string Dettaglio = "CARDDETTAGLIO";

    public static List<PassoSchema> Passi()
    {
        var passi = new List<PassoSchema>();

        passi.Add(new PassoSchema
        {
            Nome = "tabella ANAGDAT_CLOUD (clienti del cloud)",
            Presente = (cn, tx) => Tabella(cn, tx, "ANAGDAT_CLOUD"),
            Ddl = new[]
            {
                "CREATE TABLE ANAGDAT_CLOUD (" +
                "IDCLIENTE INTEGER NOT NULL, CODESERCENTE VARCHAR(20) NOT NULL, IDANA INTEGER NOT NULL, " +
                "DATAINS TIMESTAMP DEFAULT CURRENT_TIMESTAMP NOT NULL, " +
                "CONSTRAINT PK_ANAGDAT_CLOUD PRIMARY KEY (IDCLIENTE, CODESERCENTE), " +
                "CONSTRAINT FK_ANAGDAT_CLOUD_ANA FOREIGN KEY (IDANA) REFERENCES ANAGDAT (IDANA))",
                "CREATE INDEX IX_ANAGDAT_CLOUD_IDANA ON ANAGDAT_CLOUD (IDANA)",
            }
        });

        passi.Add(new PassoSchema
        {
            Nome = "tabella CARDDETTAGLIO",
            Presente = (cn, tx) => Tabella(cn, tx, Dettaglio),
            Ddl = new[]
            {
                "CREATE TABLE CARDDETTAGLIO (" +
                "ID INTEGER NOT NULL, NOME VARCHAR(80) NOT NULL, " +
                "ISSTANDARD CHAR(1) DEFAULT '0' NOT NULL, ISPREPAGATA CHAR(1) DEFAULT '0' NOT NULL, " +
                "ISPOSTPAGATA CHAR(1) DEFAULT '0' NOT NULL, " +
                "RICARICAFISCALE CHAR(1) DEFAULT '0' NOT NULL, DOCUMENTONOFISCALE CHAR(1) DEFAULT '0' NOT NULL, " +
                "AUTORICARICA CHAR(1) DEFAULT '0' NOT NULL, PERCENTUALESUAUTORICARICA DOUBLE PRECISION DEFAULT 0 NOT NULL, " +
                "SCARICOSUAUTORICARICA VARCHAR(80) DEFAULT 'Mai' NOT NULL, RICARICASUSCARICOAUTORICARICA CHAR(1) DEFAULT '0' NOT NULL, " +
                "LIMITEINPUNTI CHAR(1) DEFAULT '0' NOT NULL, LIMITEINEURO CHAR(1) DEFAULT '0' NOT NULL, " +
                "LIMITE DOUBLE PRECISION DEFAULT 0 NOT NULL, BUONO VARCHAR(2000), VALOREBUONO DOUBLE PRECISION DEFAULT 0 NOT NULL, " +
                "PUNTIPEREURO VARCHAR(12) DEFAULT '0:0' NOT NULL, PUNTIPERSCONTRINO VARCHAR(12) DEFAULT '0:0' NOT NULL, " +
                "DECIMALI CHAR(1) DEFAULT '0' NOT NULL, IDLISTINO INTEGER, " +
                "PERCENTUALESCONTO CHAR(1) DEFAULT '0' NOT NULL, VALORESCONTO CHAR(1) DEFAULT '0' NOT NULL, " +
                "SCONTO DOUBLE PRECISION DEFAULT 0 NOT NULL, " +
                "TIPOSCONTO VARCHAR(20) DEFAULT 'Percentuale' NOT NULL, GIORNI INTEGER DEFAULT 0 NOT NULL, CELIACI CHAR(1) DEFAULT '0' NOT NULL, " +
                "INVIARERESOCONTO CHAR(1) DEFAULT '0' NOT NULL, COLORE VARCHAR(100), " +
                "ISPROFILO CHAR(1) DEFAULT '0' NOT NULL, IDESE INTEGER, IDPROFILO INTEGER, ISCANCELLATO CHAR(1) DEFAULT '0' NOT NULL, " +
                "SOGLIEINCREMENTALI CHAR(1) DEFAULT '1' NOT NULL, ISPREDEFINITO CHAR(1) DEFAULT '0' NOT NULL, MODELLO VARCHAR(20), " +
                "CONSTRAINT PK_CARDDETTAGLIO PRIMARY KEY (ID), " +
                "CONSTRAINT CK_CARDDETTAGLIO_TIPOSCONTO CHECK (TIPOSCONTO IN ('Percentuale', 'Valore', 'Tipologia')))",
            }
        });

        // colonne e vincoli per un CARDDETTAGLIO gia' esistente ma vecchio (se la tabella manca la crea il passo sopra)
        void Colonna(string colonna, string definizione)
        {
            passi.Add(new PassoSchema
            {
                Nome = $"colonna CARDDETTAGLIO.{colonna}",
                Presente = (cn, tx) => !Tabella(cn, tx, Dettaglio) || Schema.Colonna(cn, tx, Dettaglio, colonna),
                Ddl = new[] { $"ALTER TABLE CARDDETTAGLIO ADD {colonna} {definizione}" }
            });
        }
        Colonna("TIPOSCONTO", "VARCHAR(20) DEFAULT 'Percentuale' NOT NULL");
        Colonna("GIORNI", "INTEGER DEFAULT 0 NOT NULL");
        Colonna("CELIACI", "CHAR(1) DEFAULT '0' NOT NULL");
        Colonna("ISPROFILO", "CHAR(1) DEFAULT '0' NOT NULL");
        Colonna("IDESE", "INTEGER");
        Colonna("VALOREBUONO", "DOUBLE PRECISION DEFAULT 0 NOT NULL");
        Colonna("IDPROFILO", "INTEGER");
        Colonna("ISCANCELLATO", "CHAR(1) DEFAULT '0' NOT NULL");
        Colonna("SOGLIEINCREMENTALI", "CHAR(1) DEFAULT '1' NOT NULL");
        Colonna("ISPREDEFINITO", "CHAR(1) DEFAULT '0' NOT NULL");
        Colonna("MODELLO", "VARCHAR(20)");

        passi.Add(new PassoSchema
        {
            Nome = "vincolo CK_CARDDETTAGLIO_TIPOSCONTO",
            Presente = (cn, tx) => !Tabella(cn, tx, Dettaglio) || Vincolo(cn, tx, "CK_CARDDETTAGLIO_TIPOSCONTO"),
            Ddl = new[] { "ALTER TABLE CARDDETTAGLIO ADD CONSTRAINT CK_CARDDETTAGLIO_TIPOSCONTO CHECK (TIPOSCONTO IN ('Percentuale', 'Valore', 'Tipologia'))" }
        });
        passi.Add(new PassoSchema
        {
            Nome = "vincolo FK_CARDDETTAGLIO_ESE",
            Presente = (cn, tx) => !Tabella(cn, tx, Dettaglio) || Vincolo(cn, tx, "FK_CARDDETTAGLIO_ESE"),
            Ddl = new[] { "ALTER TABLE CARDDETTAGLIO ADD CONSTRAINT FK_CARDDETTAGLIO_ESE FOREIGN KEY (IDESE) REFERENCES ESERDAT (IDESE)" }
        });
        passi.Add(new PassoSchema
        {
            Nome = "indice IX_CARDDETTAGLIO_PROFILO",
            Presente = (cn, tx) => !Tabella(cn, tx, Dettaglio) || Indice(cn, tx, "IX_CARDDETTAGLIO_PROFILO"),
            Ddl = new[] { "CREATE INDEX IX_CARDDETTAGLIO_PROFILO ON CARDDETTAGLIO (IDESE, ISPROFILO)" }
        });

        passi.Add(new PassoSchema
        {
            Nome = "vincolo FK_CARDDETTAGLIO_PROFILO",
            Presente = (cn, tx) => !Tabella(cn, tx, Dettaglio) || Vincolo(cn, tx, "FK_CARDDETTAGLIO_PROFILO"),
            Ddl = new[] { "ALTER TABLE CARDDETTAGLIO ADD CONSTRAINT FK_CARDDETTAGLIO_PROFILO FOREIGN KEY (IDPROFILO) REFERENCES CARDDETTAGLIO (ID) ON DELETE SET NULL" }
        });
        passi.Add(new PassoSchema
        {
            Nome = "indice IX_CARDDETTAGLIO_IDPROFILO",
            Presente = (cn, tx) => !Tabella(cn, tx, Dettaglio) || Indice(cn, tx, "IX_CARDDETTAGLIO_IDPROFILO"),
            Ddl = new[] { "CREATE INDEX IX_CARDDETTAGLIO_IDPROFILO ON CARDDETTAGLIO (IDPROFILO)" }
        });

        // soglie del premio (v340): una riga per soglia
        passi.Add(new PassoSchema
        {
            Nome = "tabella CARDSOGLIE (soglie del premio)",
            Presente = (cn, tx) => Tabella(cn, tx, "CARDSOGLIE"),
            Ddl = new[]
            {
                "CREATE TABLE CARDSOGLIE (" +
                "ID INTEGER GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, IDCARDDETTAGLIO INTEGER NOT NULL, " +
                "SOGLIA DOUBLE PRECISION NOT NULL, BUONO VARCHAR(2000) CHARACTER SET UTF8, " +
                "CONSTRAINT FK_CARDSOGLIE_DETTAGLIO FOREIGN KEY (IDCARDDETTAGLIO) REFERENCES CARDDETTAGLIO (ID) ON DELETE CASCADE)",
                "CREATE INDEX IX_CARDSOGLIE_DETTAGLIO ON CARDSOGLIE (IDCARDDETTAGLIO)",
            }
        });

        // la soglia che c'era gia' in Limite/Buono diventa la prima riga (come aggiornamento.sql v340): si rifa' finche' c'e' qualcuno senza
        passi.Add(new PassoSchema
        {
            Nome = "popolamento CARDSOGLIE dalle soglie gia' presenti in CARDDETTAGLIO",
            Presente = (cn, tx) => !Tabella(cn, tx, "CARDSOGLIE") || !Tabella(cn, tx, Dettaglio) || Conta(cn, tx,
                "SELECT COUNT(*) FROM CARDDETTAGLIO d WHERE (d.LIMITEINPUNTI = '1' OR d.LIMITEINEURO = '1') AND d.LIMITE > 0 " +
                "AND NOT EXISTS (SELECT 1 FROM CARDSOGLIE s WHERE s.IDCARDDETTAGLIO = d.ID)") == 0,
            Ddl = new[]
            {
                "INSERT INTO CARDSOGLIE (IDCARDDETTAGLIO, SOGLIA, BUONO) SELECT d.ID, d.LIMITE, d.BUONO FROM CARDDETTAGLIO d " +
                "WHERE (d.LIMITEINPUNTI = '1' OR d.LIMITEINEURO = '1') AND d.LIMITE > 0 " +
                "AND NOT EXISTS (SELECT 1 FROM CARDSOGLIE s WHERE s.IDCARDDETTAGLIO = d.ID)"
            }
        });

        // sconto, limite e percentuale di autoricarica sono Double in cashwork: con INTEGER i decimali si perdono
        foreach (var colonna in new[] { "SCONTO", "LIMITE", "PERCENTUALESUAUTORICARICA" })
        {
            var c = colonna;
            passi.Add(new PassoSchema
            {
                Nome = $"tipo CARDDETTAGLIO.{c} DOUBLE PRECISION",
                Presente = (cn, tx) => !Tabella(cn, tx, Dettaglio) || TipoColonna(cn, tx, Dettaglio, c) == 27,
                Ddl = new[] { $"ALTER TABLE CARDDETTAGLIO ALTER COLUMN {c} TYPE DOUBLE PRECISION" }
            });
        }

        passi.Add(new PassoSchema
        {
            Nome = "colonna CARDDAT.IDCARDDETTAGLIO",
            Presente = (cn, tx) => Schema.Colonna(cn, tx, "CARDDAT", "IDCARDDETTAGLIO"),
            Ddl = new[] { "ALTER TABLE CARDDAT ADD IDCARDDETTAGLIO INTEGER" }
        });
        // la chiave esterna crea da sola il suo indice
        passi.Add(new PassoSchema
        {
            Nome = "vincolo CARDDAT_CARDDETTAGLIO_FK",
            Presente = (cn, tx) => Vincolo(cn, tx, "CARDDAT_CARDDETTAGLIO_FK"),
            Ddl = new[] { "ALTER TABLE CARDDAT ADD CONSTRAINT CARDDAT_CARDDETTAGLIO_FK FOREIGN KEY (IDCARDDETTAGLIO) REFERENCES CARDDETTAGLIO (ID)" }
        });

        // card smarrita e rigenerata (/RigeneraCardEsercente): valorizzato = card sostituita, il suo codice non si puo' piu' riusare
        passi.Add(new PassoSchema
        {
            Nome = "colonna CARDDAT.IDCARDSOSTITUTA (card smarrita rigenerata)",
            Presente = (cn, tx) => Schema.Colonna(cn, tx, "CARDDAT", "IDCARDSOSTITUTA"),
            Ddl = new[] { "ALTER TABLE CARDDAT ADD IDCARDSOSTITUTA INTEGER" }
        });

        // card "libera" (cliente disassociato) = IDANA nullo
        passi.Add(new PassoSchema
        {
            Nome = "CARDDAT.IDANA nullabile (disassociazione cliente)",
            Presente = (cn, tx) => !NotNull(cn, tx, "CARDDAT", "IDANA"),
            Ddl = new[] { "ALTER TABLE CARDDAT ALTER COLUMN IDANA DROP NOT NULL" }
        });

        // GiftCard sostituita da Celiaci (v300): le righe gift diventano Celiaci, poi la colonna non serve piu'
        passi.Add(new PassoSchema
        {
            Nome = "eliminazione CARDDETTAGLIO.ISGIFTCARD (le gift diventano Celiaci)",
            Presente = (cn, tx) => !Tabella(cn, tx, Dettaglio) || !Schema.Colonna(cn, tx, Dettaglio, "ISGIFTCARD"),
            Ddl = new[]
            {
                "UPDATE CARDDETTAGLIO SET CELIACI = '1' WHERE ISGIFTCARD = '1'",
                "ALTER TABLE CARDDETTAGLIO DROP ISGIFTCARD",
            }
        });

        // ID prenotazione PMS (5Stelle), v280
        passi.Add(new PassoSchema
        {
            Nome = "colonna CARDDAT.RESERVATIONID",
            Presente = (cn, tx) => Schema.Colonna(cn, tx, "CARDDAT", "RESERVATIONID"),
            Ddl = new[] { "ALTER TABLE CARDDAT ADD RESERVATIONID VARCHAR(100)" }
        });
        passi.Add(new PassoSchema
        {
            Nome = "colonna CREDITICARD.INVIATOA5STELLE",
            Presente = (cn, tx) => !Tabella(cn, tx, "CREDITICARD") || Schema.Colonna(cn, tx, "CREDITICARD", "INVIATOA5STELLE"),
            Ddl = new[] { "ALTER TABLE CREDITICARD ADD INVIATOA5STELLE SMALLINT DEFAULT 0 NOT NULL" }
        });
        passi.Add(new PassoSchema
        {
            Nome = "tabella API_CALL_5STELLE",
            Presente = (cn, tx) => Tabella(cn, tx, "API_CALL_5STELLE"),
            Ddl = new[] { "CREATE TABLE API_CALL_5STELLE (ID INTEGER GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, CHIAMATA_TS TIMESTAMP DEFAULT CURRENT_TIMESTAMP NOT NULL, CARD_CODE VARCHAR(80))" }
        });

        // movimenti: indice sulla card slave (v370) e idempotenza (idempotenzaMovimenti.sql)
        passi.Add(new PassoSchema
        {
            Nome = "indice IDX_CARDMOVDAT_IDCARDSLAVE",
            Presente = (cn, tx) => Indice(cn, tx, "IDX_CARDMOVDAT_IDCARDSLAVE"),
            Ddl = new[] { "CREATE INDEX IDX_CARDMOVDAT_IDCARDSLAVE ON CARDMOVDAT (IDCARDSLAVE)" }
        });
        passi.Add(new PassoSchema
        {
            Nome = "colonna CARDMOVDAT.IDOPERAZIONE",
            Presente = (cn, tx) => Schema.Colonna(cn, tx, "CARDMOVDAT", "IDOPERAZIONE"),
            Ddl = new[] { "ALTER TABLE CARDMOVDAT ADD IDOPERAZIONE VARCHAR(50)" }
        });
        passi.Add(new PassoSchema
        {
            Nome = "indice univoco IDX_CARDMOVDAT_IDOPERAZIONE",
            Presente = (cn, tx) => Indice(cn, tx, "IDX_CARDMOVDAT_IDOPERAZIONE"),
            Ddl = new[] { "CREATE UNIQUE INDEX IDX_CARDMOVDAT_IDOPERAZIONE ON CARDMOVDAT COMPUTED BY (IIF(IDOPERAZIONE IS NULL, NULL, CAST(IDESE AS VARCHAR(11)) || ':' || IDOPERAZIONE))" }
        });
        passi.Add(new PassoSchema
        {
            Nome = "indice IDX_CARDMOVDAT_ESE_IDOP",
            Presente = (cn, tx) => Indice(cn, tx, "IDX_CARDMOVDAT_ESE_IDOP"),
            Ddl = new[] { "CREATE INDEX IDX_CARDMOVDAT_ESE_IDOP ON CARDMOVDAT (IDESE, IDOPERAZIONE)" }
        });

        // clienti del gestionale (clientiEsercente.sql)
        passi.Add(new PassoSchema
        {
            Nome = "tabella ANAGDAT_ESERCENTE (clienti del gestionale)",
            Presente = (cn, tx) => Tabella(cn, tx, "ANAGDAT_ESERCENTE"),
            Ddl = new[]
            {
                "CREATE TABLE ANAGDAT_ESERCENTE (" +
                "IDCLIENTE INTEGER NOT NULL, CODESERCENTE VARCHAR(20) NOT NULL, IDANA INTEGER NOT NULL, " +
                "DATAINS TIMESTAMP DEFAULT CURRENT_TIMESTAMP NOT NULL, " +
                "CONSTRAINT PK_ANAGDAT_ESERCENTE PRIMARY KEY (IDCLIENTE, CODESERCENTE), " +
                "CONSTRAINT FK_ANAGDAT_ESERCENTE_ANA FOREIGN KEY (IDANA) REFERENCES ANAGDAT (IDANA))",
                "CREATE INDEX IX_ANAGDAT_ESERCENTE_IDANA ON ANAGDAT_ESERCENTE (IDANA)",
            }
        });

        return passi;
    }

    public const int VersioneDb = 380;

    /// <summary>VERDB corrente (0 se la tabella o la riga mancano)</summary>
    public static int Versione(FbConnection cn, FbTransaction tx) =>
        Tabella(cn, tx, "VERDB") ? Conta(cn, tx, "SELECT COALESCE(MAX(VERDB), 0) FROM VERDB") : 0;

    /// <summary>porta VERDB a VersioneDb (mai all'indietro); da chiamare solo con lo schema completo</summary>
    public static void ImpostaVersione(FbConnection cn)
    {
        using var tx = cn.BeginTransaction();
        using (var cmd = new FbCommand("UPDATE VERDB SET VERDB = @v WHERE VERDB < @v", cn, tx))
        {
            cmd.Parameters.AddWithValue("@v", VersioneDb);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>esegue il passo con una transazione propria (DDL confermata subito)</summary>
    public static void Esegui(FbConnection cn, PassoSchema passo)
    {
        using var tx = cn.BeginTransaction();
        foreach (var ddl in passo.Ddl)
        {
            using var cmd = new FbCommand(ddl, cn, tx);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }
    #endregion Passi
}
