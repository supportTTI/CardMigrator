using FirebirdSql.Data.FirebirdClient;

/// <summary>
/// un passo dello schema richiesto dal nuovo wsCard: si esegue solo se manca
/// </summary>
class PassoSchema
{
    public string Nome;
    public Func<FbConnection, FbTransaction, bool> Presente;
    public string[] Ddl;
    /// <summary>al posto di Ddl quando i comandi dipendono dal database (nomi dei vincoli generati da Firebird)</summary>
    public Func<FbConnection, FbTransaction, string[]> Comandi;
    /// <summary>motivo per cui i dati attuali impediscono il passo (null = si puo' eseguire): il passo si salta e si segnala</summary>
    public Func<FbConnection, FbTransaction, string> Blocco;
    /// <summary>versione massima di VERDB finche' il passo resta saltato</summary>
    public int VersioneSeBloccato = Schema.VersioneDb;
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

        // ID prenotazione PMS (5Stelle), v280: wsCard legge e scrive RESERVATION_ID (aggiornamento.sql scrive ReservationId)
        passi.Add(new PassoSchema
        {
            Nome = "colonna CARDDAT.RESERVATION_ID",
            Presente = (cn, tx) => Schema.Colonna(cn, tx, "CARDDAT", "RESERVATION_ID"),
            Ddl = new[] { "ALTER TABLE CARDDAT ADD RESERVATION_ID VARCHAR(100)" }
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

        // richieste di pagamento con card dall'app (richiestePagamentoCard.sql)
        passi.Add(new PassoSchema
        {
            Nome = "tabella RICHIESTAPAGAMENTOCARD (pagamento con QR dall'app)",
            Presente = (cn, tx) => Tabella(cn, tx, "RICHIESTAPAGAMENTOCARD"),
            Ddl = new[]
            {
                "CREATE TABLE RichiestaPagamentoCard (" +
                "IdRichiesta VARCHAR(32) NOT NULL, IdEse INT NOT NULL, IdCir INT, Importo FLOAT NOT NULL, " +
                "IdDocumento VARCHAR(50) CHARACTER SET UTF8, Stato INT DEFAULT 0 NOT NULL, Letta INT DEFAULT 0 NOT NULL, " +
                "IdCard INT, SaldoResiduo FLOAT, Motivo VARCHAR(200) CHARACTER SET UTF8, " +
                "DataIns TIMESTAMP DEFAULT CURRENT_TIMESTAMP NOT NULL, DataScadenza TIMESTAMP NOT NULL, " +
                "PRIMARY KEY (IdRichiesta), " +
                "FOREIGN KEY (IdEse) REFERENCES EserDat (IdEse), " +
                "FOREIGN KEY (IdCir) REFERENCES CircDat (IdCir))",
                "CREATE INDEX IDX_RICHPAGCARD_ESE_STATO ON RichiestaPagamentoCard (IdEse, Stato)",
            }
        });

        // IVA della riga di movimento: wsCard la scrive e la legge (in schemaTest.sql, non in aggiornamento.sql)
        passi.Add(new PassoSchema
        {
            Nome = "colonna CARDMOVRIGDAT.ARTICOLOIVA",
            Presente = (cn, tx) => Schema.Colonna(cn, tx, "CARDMOVRIGDAT", "ARTICOLOIVA"),
            Ddl = new[] { "ALTER TABLE CARDMOVRIGDAT ADD ARTICOLOIVA FLOAT" }
        });

        // ricerca delle card per codice (v230)
        passi.Add(new PassoSchema
        {
            Nome = "indice IX_CARDDAT_CODCAN",
            Presente = (cn, tx) => Indice(cn, tx, "IX_CARDDAT_CODCAN"),
            Ddl = new[] { "CREATE INDEX IX_CARDDAT_CODCAN ON CARDDAT (CODICE, CANCELLATA)" }
        });

        // clienti e card legati all'esercente e al circuito (v390). IdCir resta NULL: il riempimento dei dati
        // esistenti in aggiornamento.sql e' facoltativo e non viene eseguito
        foreach (var tabella in new[] { "ANAGDAT", "CARDDAT" })
        {
            var tab = tabella;
            passi.Add(new PassoSchema
            {
                Nome = $"colonna {tab}.IDCIR",
                Presente = (cn, tx) => Schema.Colonna(cn, tx, tab, "IDCIR"),
                Ddl = new[] { $"ALTER TABLE {tab} ADD IDCIR INTEGER" }
            });
        }
        foreach (var (tabella, vincolo) in new[]
        {
            ("ANAGDAT", "FK_ANAGDAT_ESERCIRC"), ("CARDDAT", "FK_CARDDAT_ESERCIRC"), ("CARDCONTDAT", "FK_CARDCONTDAT_ESERCIRC")
        })
        {
            var (tab, fk) = (tabella, vincolo);
            passi.Add(new PassoSchema
            {
                Nome = $"vincolo {fk} ({tab} -> ESERCIRCDAT)",
                Presente = (cn, tx) => Vincolo(cn, tx, fk),
                Ddl = new[] { $"ALTER TABLE {tab} ADD CONSTRAINT {fk} FOREIGN KEY (IDESE, IDCIR) REFERENCES ESERCIRCDAT (IDESE, IDCIR)" },
                Blocco = (cn, tx) =>
                {
                    var fuori = CoppieFuoriCircuito(cn, tx, tab);
                    return fuori.Count == 0 ? null : $"righe di {tab} con un circuito a cui l'esercente non appartiene (EserCircDat): " +
                        string.Join(", ", fuori.Take(20).Select(f => $"IdEse {f.IdEse}/IdCir {f.IdCir} ({f.Righe} righe)")) +
                        (fuori.Count > 20 ? $" e altre {fuori.Count - 20} coppie" : "");
                },
                VersioneSeBloccato = 380
            });
        }
        // attivazione dell'esercente: aggiunta solo se manca, nullable, nessun valore riempito
        passi.Add(new PassoSchema
        {
            Nome = "colonna ESERDAT.ATTIVAZIONE",
            Presente = (cn, tx) => Schema.Colonna(cn, tx, "ESERDAT", "ATTIVAZIONE"),
            Ddl = new[] { "ALTER TABLE ESERDAT ADD ATTIVAZIONE VARCHAR(10)" }
        });

        passi.Add(new PassoSchema
        {
            Nome = "indice IDX_CARDDAT_ESE_CIR_COD",
            Presente = (cn, tx) => Indice(cn, tx, "IDX_CARDDAT_ESE_CIR_COD"),
            Ddl = new[] { "CREATE INDEX IDX_CARDDAT_ESE_CIR_COD ON CARDDAT (IDESE, IDCIR, CODICE, CANCELLATA)" }
        });

        // anagrafiche separate per esercente (v400): codice fiscale e partita iva unici tra i clienti non cancellati
        // dello stesso esercente. I nuovi indici nascono prima di togliere i vincoli globali
        foreach (var (colonna, indice) in IndiciAnagrafica)
        {
            var (col, ix) = (colonna, indice);
            passi.Add(new PassoSchema
            {
                Nome = $"indice univoco {ix} ({col} per esercente)",
                Presente = (cn, tx) => Indice(cn, tx, ix),
                Ddl = new[]
                {
                    $"CREATE UNIQUE INDEX {ix} ON ANAGDAT COMPUTED BY (CASE WHEN CANCELLATA = 0 AND {col} <> '' THEN IDESE || '|' || UPPER({col}) END)"
                },
                Blocco = (cn, tx) =>
                {
                    int doppi = Doppioni(cn, tx, col).Count;
                    return doppi == 0 ? null : $"{doppi} anagrafiche attive hanno lo stesso {col} di un'altra dello stesso esercente";
                },
                VersioneSeBloccato = 390
            });
        }
        // i nomi dei vincoli li genera Firebird e cambiano da un database all'altro (INTEG_171/172 sono di CARD_TEST)
        foreach (var (colonna, _) in IndiciAnagrafica)
        {
            var col = colonna;
            passi.Add(new PassoSchema
            {
                Nome = $"rimozione del vincolo UNIQUE globale su ANAGDAT.{col}",
                Presente = (cn, tx) => VincoliUnici(cn, tx, "ANAGDAT", col).Count == 0,
                Comandi = (cn, tx) => VincoliUnici(cn, tx, "ANAGDAT", col)
                    .Select(v => $"ALTER TABLE ANAGDAT DROP CONSTRAINT \"{v}\"").ToArray()
            });
        }

        return passi;
    }

    public const int VersioneDb = 400;

    static readonly (string Colonna, string Indice)[] IndiciAnagrafica =
    {
        ("CODFISCALE", "UQ_ANAGDAT_ESE_CF"), ("PIVA", "UQ_ANAGDAT_ESE_PIVA")
    };

    /// <summary>VERDB corrente (0 se la tabella o la riga mancano)</summary>
    public static int Versione(FbConnection cn, FbTransaction tx) =>
        Tabella(cn, tx, "VERDB") ? Conta(cn, tx, "SELECT COALESCE(MAX(VERDB), 0) FROM VERDB") : 0;

    /// <summary>porta VERDB alla versione indicata (mai all'indietro); da chiamare solo con lo schema completo fino a quella</summary>
    public static void ImpostaVersione(FbConnection cn, int versione)
    {
        using var tx = cn.BeginTransaction();
        using (var cmd = new FbCommand("UPDATE VERDB SET VERDB = @v WHERE VERDB < @v", cn, tx))
        {
            cmd.Parameters.AddWithValue("@v", versione);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>esegue il passo con una transazione propria (DDL confermata subito)</summary>
    public static void Esegui(FbConnection cn, PassoSchema passo)
    {
        using var tx = cn.BeginTransaction();
        foreach (var ddl in passo.Comandi?.Invoke(cn, tx) ?? passo.Ddl)
        {
            using var cmd = new FbCommand(ddl, cn, tx);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }
    #endregion Passi

    #region Controlli sui dati dello schema
    /// <summary>vincoli UNIQUE di una sola colonna (quelli composti non contano)</summary>
    public static List<string> VincoliUnici(FbConnection cn, FbTransaction tx, string tabella, string colonna) =>
        Nomi(cn, tx,
            "SELECT TRIM(rc.RDB$CONSTRAINT_NAME) FROM RDB$RELATION_CONSTRAINTS rc " +
            "JOIN RDB$INDEX_SEGMENTS s ON s.RDB$INDEX_NAME = rc.RDB$INDEX_NAME " +
            "WHERE rc.RDB$RELATION_NAME = @t AND rc.RDB$CONSTRAINT_TYPE = 'UNIQUE' AND s.RDB$FIELD_NAME = @c " +
            "AND (SELECT COUNT(*) FROM RDB$INDEX_SEGMENTS x WHERE x.RDB$INDEX_NAME = rc.RDB$INDEX_NAME) = 1", tabella, colonna);

    /// <summary>indici univoci di una sola colonna creati a mano (non da un vincolo): il migrator li segnala e non li tocca</summary>
    static List<string> IndiciUniciManuali(FbConnection cn, FbTransaction tx, string tabella, string colonna) =>
        Nomi(cn, tx,
            "SELECT TRIM(i.RDB$INDEX_NAME) FROM RDB$INDICES i JOIN RDB$INDEX_SEGMENTS s ON s.RDB$INDEX_NAME = i.RDB$INDEX_NAME " +
            "WHERE i.RDB$RELATION_NAME = @t AND s.RDB$FIELD_NAME = @c AND i.RDB$UNIQUE_FLAG = 1 AND i.RDB$SEGMENT_COUNT = 1 " +
            "AND COALESCE(i.RDB$INDEX_INACTIVE, 0) = 0 " +
            "AND NOT EXISTS (SELECT 1 FROM RDB$RELATION_CONSTRAINTS rc WHERE rc.RDB$INDEX_NAME = i.RDB$INDEX_NAME)", tabella, colonna);

    static List<string> Nomi(FbConnection cn, FbTransaction tx, string sql, string tabella, string colonna)
    {
        var nomi = new List<string>();
        using var cmd = new FbCommand(sql, cn, tx);
        cmd.Parameters.AddWithValue("@t", tabella);
        cmd.Parameters.AddWithValue("@c", colonna);
        using var dr = cmd.ExecuteReader();
        while (dr.Read()) nomi.Add(dr.GetString(0));
        return nomi;
    }

    /// <summary>coppie (IdEse, IdCir) della tabella che non esistono in EserCircDat: impediscono la chiave esterna</summary>
    static List<(int IdEse, int IdCir, int Righe)> CoppieFuoriCircuito(FbConnection cn, FbTransaction tx, string tabella)
    {
        var lista = new List<(int, int, int)>();
        // colonna non ancora creata: nasce tutta NULL, nessuna riga puo' violare la chiave
        if (!Colonna(cn, tx, tabella, "IDCIR")) return lista;
        using var cmd = new FbCommand(
            $"SELECT t.IdEse, t.IdCir, COUNT(*) FROM {tabella} t WHERE t.IdEse IS NOT NULL AND t.IdCir IS NOT NULL " +
            "AND NOT EXISTS (SELECT 1 FROM EserCircDat e WHERE e.IdEse = t.IdEse AND e.IdCir = t.IdCir) GROUP BY t.IdEse, t.IdCir ORDER BY 1, 2",
            cn, tx);
        using var dr = cmd.ExecuteReader();
        while (dr.Read()) lista.Add((dr.GetInt32(0), dr.GetInt32(1), Convert.ToInt32(dr.GetValue(2))));
        return lista;
    }

    public record Doppione(string Campo, int IdEse, int IdAna, string Valore, string Nome, string Cognome);

    /// <summary>anagrafiche attive con lo stesso codice fiscale o partita iva (maiuscole ignorate) nello stesso esercente</summary>
    static List<Doppione> Doppioni(FbConnection cn, FbTransaction tx, string colonna)
    {
        var lista = new List<Doppione>();
        using var cmd = new FbCommand(
            $"SELECT a.IdEse, a.IdAna, a.{colonna}, a.Nome, a.Cognome FROM AnagDat a " +
            $"JOIN (SELECT IdEse, UPPER({colonna}) AS Chiave FROM AnagDat WHERE Cancellata = 0 AND {colonna} <> '' " +
            $"GROUP BY IdEse, UPPER({colonna}) HAVING COUNT(*) > 1) d ON d.IdEse = a.IdEse AND d.Chiave = UPPER(a.{colonna}) " +
            $"WHERE a.Cancellata = 0 ORDER BY a.IdEse, UPPER(a.{colonna}), a.IdAna", cn, tx);
        using var dr = cmd.ExecuteReader();
        while (dr.Read())
            lista.Add(new Doppione(colonna, dr.GetInt32(0), dr.GetInt32(1), dr.GetString(2), dr.GetString(3), dr.GetString(4)));
        return lista;
    }

    /// <summary>doppioni che bloccano gli indici UQ_ANAGDAT_ESE_* non ancora creati</summary>
    public static List<Doppione> DoppioniAnagrafica(FbConnection cn, FbTransaction tx) =>
        IndiciAnagrafica.Where(i => !Indice(cn, tx, i.Indice)).SelectMany(i => Doppioni(cn, tx, i.Colonna)).ToList();

    /// <summary>
    /// colonne e tabelle precedenti alla v280 che il migrator da' per esistenti: se mancano il database e' troppo vecchio
    /// </summary>
    public static List<string> Prerequisiti(FbConnection cn, FbTransaction tx)
    {
        var mancanti = new[] { "ANAGDAT", "CARDDAT", "CARDCONTDAT", "CARDMOVDAT", "CARDMOVRIGDAT", "ESERDAT", "CIRCDAT", "ESERCIRCDAT" }
            .Where(t => !Tabella(cn, tx, t)).Select(t => $"tabella {t}").ToList();
        mancanti.AddRange(new[]
        {
            "ESERDAT.PRECOD", "CARDDAT.IDCARDMASTER", "CARDDAT.RIFERIMENTO", "CARDDAT.NOTE", "CARDCONTDAT.LIMITE", "CARDCONTDAT.DATI",
            "CARDMOVDAT.AGGIORNACONTATORE", "CARDMOVDAT.IDCARDSLAVE", "CARDMOVDAT.NOTE", "CARDMOVDAT.RICARICA"
        }.Where(c => !Colonna(cn, tx, c.Split('.')[0], c.Split('.')[1])).Select(c => $"colonna {c}"));
        return mancanti;
    }

    /// <summary>situazioni da guardare a mano, che non fermano la migrazione</summary>
    public static List<string> Avvisi(FbConnection cn, FbTransaction tx)
    {
        var avvisi = new List<string>();
        foreach (var (colonna, _) in IndiciAnagrafica)
            foreach (var indice in IndiciUniciManuali(cn, tx, "ANAGDAT", colonna))
                avvisi.Add($"l'indice univoco {indice} su ANAGDAT.{colonna} non e' un vincolo e resta: impedisce lo stesso {colonna} su esercenti diversi");
        if (Colonna(cn, tx, "CARDDAT", "RESERVATIONID"))
        {
            int n = Conta(cn, tx, "SELECT COUNT(*) FROM CardDat WHERE ReservationId IS NOT NULL");
            if (n > 0) avvisi.Add($"{n} card hanno un valore in CARDDAT.RESERVATIONID, che wsCard non legge (usa RESERVATION_ID)");
        }
        foreach (var (tabella, cosa) in new[] { ("CARDDAT", "card"), ("ANAGDAT", "clienti") })
        {
            string senza = Colonna(cn, tx, tabella, "IDCIR") ? "t.IdCir IS NULL AND " : "";
            int n = Conta(cn, tx, $"SELECT COUNT(*) FROM {tabella} t WHERE {senza}t.Cancellata = 0 " +
                "AND EXISTS (SELECT 1 FROM EserCircDat e WHERE e.IdEse = t.IdEse)");
            if (n > 0) avvisi.Add($"{n} {cosa} di esercenti in un circuito sono senza IdCir (riempimento facoltativo di aggiornamento.sql v390, non eseguito)");
        }
        return avvisi;
    }
    #endregion Controlli sui dati dello schema
}
