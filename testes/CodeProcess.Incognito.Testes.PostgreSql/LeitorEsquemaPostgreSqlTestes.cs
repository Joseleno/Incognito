using CodeProcess.Incognito.Dialetos;
using CodeProcess.Incognito.Dialetos.PostgreSql;
using CodeProcess.Incognito.Testes.Conformidade;
using Npgsql;

namespace CodeProcess.Incognito.Testes.PostgreSql;

/// <summary>
/// O que a leitura do esquema do PostgreSQL faz além do que a suíte confere, com bancos montados no meio do teste: a recusa
/// da partição com detach pendente, a codificação de um banco sem os caracteres da medida de colação ou sem codificação
/// declarada, e a colação que o leitor não pode medir. O resto (esquemas lidos, colunas, chaves, sequences, partição,
/// herança e a semântica das colunas) a suíte confere pelo inventário.
/// </summary>
/// <param name="servidor">O servidor (fixture de assembly).</param>
public sealed class LeitorEsquemaPostgreSqlTestes(ServidorPostgreSql servidor)
{
    private readonly ProvedorPostgreSql _provedor = new();

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task Particao_com_detach_concurrently_interrompido_e_recusada_com_os_nomes_citados()
    {
        // A leitura pelo pai já não enxerga as linhas da partição pendente: copiada pelo pai, elas sumiriam. O nome com
        // maiúscula mostra que o comando sugerido cita os nomes.
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.ClonarModeloAsync(cancelamento);
        try
        {
            await servidor.ExecutarAsync(banco, """CREATE TABLE loja.p (id integer) PARTITION BY LIST (id); CREATE TABLE loja."P1" PARTITION OF loja.p FOR VALUES IN (1);""", cancelamento);

            // Um snapshot antigo segura o DETACH CONCURRENTLY, que é cancelado no meio e deixa a partição pendente.
            await using (var antiga = await servidor.AbrirComoAdministradorAsync(banco, cancelamento))
            {
                await using (var comando = new NpgsqlCommand("BEGIN ISOLATION LEVEL REPEATABLE READ; SELECT count(*) FROM loja.p;", antiga))
                {
                    await comando.ExecuteNonQueryAsync(cancelamento);
                }

                // Comandos separados: o DETACH CONCURRENTLY não roda dentro de um bloco de transação.
                await using var outra = await servidor.AbrirComoAdministradorAsync(banco, cancelamento);
                await using (var limite = new NpgsqlCommand("SET statement_timeout = '1s'", outra))
                {
                    await limite.ExecuteNonQueryAsync(cancelamento);
                }

                await using var detach = new NpgsqlCommand("""ALTER TABLE loja.p DETACH PARTITION loja."P1" CONCURRENTLY""", outra);
                var erro = await Assert.ThrowsAsync<PostgresException>(() => detach.ExecuteNonQueryAsync(cancelamento));
                Assert.Equal(PostgresErrorCodes.QueryCanceled, erro.SqlState);
            }

            await using var origem = await _provedor.ConectarOrigemAsync(
                new SegredoConexao(servidor.StringDeConexao(banco, ServidorPostgreSql.Leitor, servidor.SenhaLeitor)), cancelamento);
            var recusa = await Assert.ThrowsAsync<DialetoRecusouException>(() => origem.Esquema.LerAsync(cancelamento));

            Assert.Equal("INC3105", recusa.Codigo);
            Assert.Contains("""ALTER TABLE "loja"."p" DETACH PARTITION "loja"."P1" FINALIZE""", recusa.Message, StringComparison.Ordinal);
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task A_tabela_que_some_durante_a_leitura_fica_sem_permissoes_e_com_a_seguranca_por_linha_do_instante_da_leitura()
    {
        // As permissões vêm do catálogo atual, e a tabela vem do instante da transação: apagada no meio por outra sessão, ela
        // continua na leitura, e as capacidades ficam sem resposta (nunca "sim"); as colunas, todas sem leitura; e a
        // segurança por linha, ligada pelo instante da transação, também para o dono quando ela é forçada. A materialized view
        // do leitor que some também fica sem resposta (no 15 e no 16, a posse continuaria dizendo "sim"), e a sequence que ele lia.
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.ClonarModeloAsync(cancelamento);
        try
        {
            await servidor.ExecutarAsync(
                banco,
                "CREATE TABLE loja.sumida (id bigint, nota text); ALTER TABLE loja.sumida ENABLE ROW LEVEL SECURITY; GRANT SELECT (id) ON loja.sumida TO incognito_leitor; "
                + "CREATE TABLE loja.sumida_propria (id bigint); ALTER TABLE loja.sumida_propria OWNER TO incognito_leitor; "
                + "ALTER TABLE loja.sumida_propria ENABLE ROW LEVEL SECURITY; ALTER TABLE loja.sumida_propria FORCE ROW LEVEL SECURITY; "
                + "CREATE MATERIALIZED VIEW loja.mv_sumida AS SELECT 1 AS um; ALTER MATERIALIZED VIEW loja.mv_sumida OWNER TO incognito_leitor; "
                + "CREATE SEQUENCE loja.seq_sumida; GRANT SELECT ON SEQUENCE loja.seq_sumida TO incognito_leitor;",
                cancelamento);
            await using var conexao = new NpgsqlConnection(servidor.StringDeConexao(banco, ServidorPostgreSql.Leitor, servidor.SenhaLeitor));
            await conexao.OpenAsync(cancelamento);
            await using var transacao = await conexao.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, cancelamento);
            await using (var instante = new NpgsqlCommand("SELECT pg_catalog.count(*) FROM pg_catalog.pg_class", conexao, transacao))
            {
                await instante.ExecuteScalarAsync(cancelamento);
            }

            await servidor.ExecutarAsync(banco, "DROP TABLE loja.sumida, loja.sumida_propria; DROP MATERIALIZED VIEW loja.mv_sumida; DROP SEQUENCE loja.seq_sumida", cancelamento);
            var acesso = await LeitorEsquemaPostgreSql.LerAcessoAsync(conexao, servidor.Versao, cancelamento);
            var sumida = acesso.Tabelas[new NomeObjeto("loja", "sumida")];

            Assert.True(
                sumida is
                {
                    PodeLer: null, PodeInserir: null, PodeGravarIdentidade: null, PodeEsvaziar: null, PodeReferenciar: null, PodeAlterarRestricoes: null,
                    PodeDesligarTriggers: null, LeituraFiltradaPorLinha: true, EscritaRestritaPorLinha: true, PodeAtualizarEstatisticas: null,
                },
                "A tabela apagada no meio da leitura saiu com permissões.");
            Assert.Equal(["id", "nota"], sumida.ColunasSemLeitura);
            Assert.True(
                acesso.Tabelas[new NomeObjeto("loja", "sumida_propria")] is { PodeLer: null, LeituraFiltradaPorLinha: true, PodeAtualizarEstatisticas: null },
                "A tabela forçada do leitor saiu sem a segurança por linha, ou com a estatística dela.");
            Assert.True(
                acesso.Objetos.TryGetValue((new NomeObjeto("loja", "mv_sumida"), false), out var visao) && visao is { Pode: null, Estatisticas: null },
                "A materialized view apagada no meio da leitura saiu com resposta.");
            Assert.True(
                acesso.Objetos.TryGetValue((new NomeObjeto("loja", "seq_sumida"), true), out var sequence) && sequence is { Pode: null, LeUltimoValor: null },
                "A sequence apagada no meio da leitura saiu com resposta.");
            Assert.True(acesso.Tabelas[new NomeObjeto("loja", "parcial")] is { PodeLer: false, ColunasSemLeitura: ["nota"] }, "A tabela que continua mudou de permissões.");
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task O_membro_sem_heranca_do_dono_da_tabela_nao_altera_as_restricoes_dela()
    {
        // Membro sem herança precisaria trocar de papel para agir como dono, e o motor não troca.
        Assert.SkipWhen(servidor.Versao < 160000, "A concessão sem herança (WITH INHERIT FALSE) só existe do PostgreSQL 16 em diante.");
        var cancelamento = TestContext.Current.CancellationToken;
        var papel = $"inc_dono_{Guid.NewGuid():N}";
        var banco = await servidor.ClonarModeloAsync(cancelamento);
        try
        {
            await servidor.ExecutarAsync("postgres", $"CREATE ROLE {papel} NOLOGIN; GRANT {papel} TO {ServidorPostgreSql.Leitor} WITH INHERIT FALSE;", cancelamento);
            await servidor.ExecutarAsync(banco, $"CREATE TABLE loja.do_papel (id bigint); ALTER TABLE loja.do_papel OWNER TO {papel}; GRANT SELECT ON loja.do_papel TO {ServidorPostgreSql.Leitor};", cancelamento);
            await using var origem = await _provedor.ConectarOrigemAsync(new SegredoConexao(servidor.StringDeConexao(banco, ServidorPostgreSql.Leitor, servidor.SenhaLeitor)), cancelamento);
            var tabela = (await origem.Esquema.LerAsync(cancelamento)).Acesso!.Tabelas.Single(lida => lida.Tabela.Equals(new NomeObjeto("loja", "do_papel")));

            Assert.True(tabela is { PodeLer: true, PodeAlterarRestricoes: false, PodeDesligarTriggers: false }, "O membro sem herança ficou com a posse da tabela.");
        }
        finally
        {
            await servidor.ApagarAsync(banco);
            await servidor.ExecutarAsync("postgres", $"DROP ROLE IF EXISTS {papel}", CancellationToken.None);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task O_administrador_do_servidor_ignora_a_seguranca_por_linha_e_apaga_os_large_objects()
    {
        // Superusuário: nenhuma política vale para ele, nem a forçada, e os large objects de qualquer dono são dele.
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.ClonarModeloAsync(cancelamento);
        try
        {
            await using var origem = await _provedor.ConectarOrigemAsync(new SegredoConexao(servidor.StringDeConexaoDoAdministrador(banco)), cancelamento);
            var acesso = (await origem.Esquema.LerAsync(cancelamento)).Acesso!;
            var forcada = acesso.Tabelas.Single(tabela => tabela.Tabela.Equals(new NomeObjeto("loja", "forcada")));

            Assert.True(forcada is { PodeLer: true, LeituraFiltradaPorLinha: false, EscritaRestritaPorLinha: false }, "O administrador ficou com a segurança por linha.");
            Assert.True(acesso.Residuais.Single(residual => residual.Tipo == TipoObjetoResidual.ObjetosGrandes).PodeLimpar);
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task O_dono_de_todos_os_large_objects_pode_apaga_los()
    {
        // No esquema de conformidade, um large object é do terceiro papel, e o dono do destino não os apaga; dono de todos,
        // apaga.
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.CriarDestinoAsync(cancelamento);
        try
        {
            await servidor.ExecutarAsync(
                banco,
                """
                DO $$
                DECLARE
                    objeto oid;
                BEGIN
                    FOR objeto IN SELECT oid FROM pg_catalog.pg_largeobject_metadata WHERE lomowner <> 'incognito_dono'::regrole LOOP
                        EXECUTE format('ALTER LARGE OBJECT %s OWNER TO incognito_dono', objeto);
                    END LOOP;
                END
                $$;
                """,
                cancelamento);
            await using var destino = await _provedor.ConectarDestinoAsync(new SegredoConexao(servidor.StringDeConexao(banco, ServidorPostgreSql.Dono, servidor.SenhaDono)), cancelamento);
            var acesso = (await destino.Esquema.LerAsync(cancelamento)).Acesso!;

            Assert.True(acesso.Residuais.Single(residual => residual.Tipo == TipoObjetoResidual.ObjetosGrandes).PodeLimpar);
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task Banco_sem_codificacao_declarada_mede_o_texto_em_bytes()
    {
        // No SQL_ASCII o banco guarda bytes, e o Incognito grava UTF-8 cru: até 4 bytes por caractere.
        var colunas = await LerBancoAvulsoAsync(
            "ENCODING 'SQL_ASCII' LC_COLLATE 'C' LC_CTYPE 'C'",
            "CREATE TABLE public.t (curto varchar(3), livre text, nome name)",
            TestContext.Current.CancellationToken);

        var codificacao = colunas.Propriedades!.Codificacao;
        Assert.Equal(("SQL_ASCII", false, false, 4), (codificacao.Nome, codificacao.Definida, codificacao.Unicode, codificacao.BytesPorCaractereMaximo));
        var tabela = Assert.Single(colunas.Tabelas);
        Assert.Equal(
            [(3, UnidadeComprimento.Bytes), (null, UnidadeComprimento.Bytes), (63, UnidadeComprimento.Bytes)],
            tabela.Colunas.Select(coluna => (coluna.Comprimento!.Valor, coluna.Comprimento.Unidade)));
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task Banco_com_regras_na_colacao_padrao_tem_a_padrao_marcada_com_regras()
    {
        // Regras ICU na colação do banco só existem do 16 em diante; a padrão continua determinística, e as marcas, falsas.
        Assert.SkipWhen(servidor.Versao < 160000, "Regras de colação só existem do PostgreSQL 16 em diante.");
        var esquema = await LerBancoAvulsoAsync(
            "ENCODING 'UTF8' LC_COLLATE 'C' LC_CTYPE 'C' LOCALE_PROVIDER icu ICU_LOCALE 'und' ICU_RULES '&a < b'",
            "CREATE TABLE public.t (v text)",
            TestContext.Current.CancellationToken);

        var padrao = esquema.Propriedades!.Colacao;
        Assert.Equal(("default", true, true), (padrao.Nome, padrao.Deterministica, padrao.TemRegras));
        Assert.Equal<bool?[]>([false, false, false], [padrao.IgnoraCaixa, padrao.IgnoraAcento, padrao.IgnoraPontuacao]);
        Assert.Same(padrao, Assert.Single(Assert.Single(esquema.Tabelas).Colunas).Colacao);
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task Colacao_num_banco_sem_os_caracteres_da_medida_fica_sem_marcas_e_a_leitura_nao_falha()
    {
        // O acento da medida não existe no ISO_8859_5: medida, a conversão abortaria a transação da leitura.
        var esquema = await LerBancoAvulsoAsync(
            "ENCODING 'ISO_8859_5' LC_COLLATE 'C' LC_CTYPE 'C'",
            "CREATE COLLATION public.ci (provider = icu, locale = 'und-u-ks-level2', deterministic = false); CREATE TABLE public.t (v text COLLATE public.ci)",
            TestContext.Current.CancellationToken);

        var codificacao = esquema.Propriedades!.Codificacao;
        Assert.Equal(("ISO_8859_5", true, false, 1), (codificacao.Nome, codificacao.Definida, codificacao.Unicode, codificacao.BytesPorCaractereMaximo));
        var colacao = Assert.Single(Assert.Single(esquema.Tabelas).Colunas).Colacao!;
        Assert.Equal(("ci", "public", false, false), (colacao.Nome, colacao.Esquema, colacao.Deterministica, colacao.TemRegras));
        Assert.Equal<bool?[]>([null, null, null], [colacao.IgnoraCaixa, colacao.IgnoraAcento, colacao.IgnoraPontuacao]);
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task Colacao_num_esquema_sem_USAGE_para_o_leitor_fica_sem_marcas_na_origem()
    {
        // Sem USAGE no esquema da colação, o COLLATE da medida falharia e abortaria a transação; o administrador, que tem,
        // mede.
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.ClonarModeloAsync(cancelamento);
        try
        {
            await servidor.ExecutarAsync(
                banco,
                "CREATE SCHEMA fechado; CREATE COLLATION fechado.ci (provider = icu, locale = 'und-u-ks-level2', deterministic = false); "
                + "CREATE TABLE loja.fechada (v text COLLATE fechado.ci); GRANT SELECT ON loja.fechada TO incognito_leitor;",
                cancelamento);

            var doLeitor = await ColacaoDeAsync(servidor.StringDeConexao(banco, ServidorPostgreSql.Leitor, servidor.SenhaLeitor), cancelamento);
            var doAdministrador = await ColacaoDeAsync(servidor.StringDeConexaoDoAdministrador(banco), cancelamento);

            Assert.Equal<bool?[]>([null, null, null], [doLeitor.IgnoraCaixa, doLeitor.IgnoraAcento, doLeitor.IgnoraPontuacao]);
            Assert.Equal<bool?[]>([true, false, false], [doAdministrador.IgnoraCaixa, doAdministrador.IgnoraAcento, doAdministrador.IgnoraPontuacao]);
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }

        async Task<ColacaoEsquema> ColacaoDeAsync(string conexao, CancellationToken cancelamento)
        {
            await using var origem = await _provedor.ConectarOrigemAsync(new SegredoConexao(conexao), cancelamento);
            var tabela = (await origem.Esquema.LerAsync(cancelamento)).Tabelas.Single(lida => lida.Nome.Equals(new NomeObjeto("loja", "fechada")));
            return Assert.Single(tabela.Colunas).Colacao!;
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task A_recusa_da_medida_da_colacao_nao_traz_nada_do_erro_do_banco()
    {
        // A mensagem, o detalhe, o contexto e a consulta interna do erro podem trazer valores; o nome da colação vai citado e
        // com os caracteres de controle escapados.
        var erro = new PostgresException(
            messageText: ServidorPostgreSql.Sentinela + "-mensagem",
            severity: "ERROR",
            invariantSeverity: "ERROR",
            sqlState: PostgresErrorCodes.InvalidTextRepresentation,
            detail: ServidorPostgreSql.Sentinela + "-detalhe",
            internalQuery: ServidorPostgreSql.Sentinela + "-consulta",
            where: ServidorPostgreSql.Sentinela + "-contexto");
        var nome = "Caixa\"Alta" + (char)10 + "INC0000";

        var recusa = await Assert.ThrowsAsync<IncognitoException>(() => LeitorEsquemaPostgreSql.SemErroDoBancoAsync<bool>("Idioma\"X", nome, () => throw erro));

        Assert.Equal("INC3106", recusa.Codigo);
        Assert.Null(recusa.InnerException);
        Assert.Contains("\"Idioma\"\"X\".\"Caixa\"\"Alta", recusa.Message, StringComparison.Ordinal);
        Assert.DoesNotContain((char)10, recusa.Message);
        Assert.DoesNotContain(ServidorPostgreSql.Sentinela, recusa.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task A_publicacao_do_esquema_marca_as_tabelas_dele_e_as_particoes_de_fora_e_nao_a_unlogged()
    {
        // A partição de outro esquema é publicada pela raiz; a unlogged e a de outro esquema solta, não. Só o esvaziamento
        // replicado já conta.
        var esquema = await LerBancoAvulsoAsync(
            "",
            "CREATE SCHEMA a; CREATE SCHEMA b; CREATE TABLE a.comum (id integer); CREATE UNLOGGED TABLE a.rapida (id integer); "
            + "CREATE TABLE a.raiz (id integer) PARTITION BY LIST (id); CREATE TABLE b.parte PARTITION OF a.raiz FOR VALUES IN (1); "
            + "CREATE TABLE b.solta (id integer); CREATE PUBLICATION do_esquema FOR TABLES IN SCHEMA a WITH (publish = 'truncate');",
            TestContext.Current.CancellationToken);

        Assert.Equal<(string, bool?)>(
            [("a.comum", true), ("a.raiz", true), ("a.rapida", false), ("b.parte", true), ("b.solta", false)],
            esquema.Tabelas.Select(tabela => (tabela.Nome.ToString(), tabela.Publicada)).Order().ToArray());
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task A_particionada_publicada_marca_as_particoes_e_o_esquema_conta_so_pela_publicacao_dele()
    {
        // A partição não entra na pg_publication_rel quando a raiz é publicada; o esquema publicado sem inserção nem
        // esvaziamento não conta, mesmo com outra publicação que os replica.
        var esquema = await LerBancoAvulsoAsync(
            "",
            "CREATE TABLE public.raiz (id integer) PARTITION BY LIST (id); CREATE TABLE public.parte PARTITION OF public.raiz FOR VALUES IN (1); "
            + "CREATE SCHEMA c; CREATE TABLE c.x (id integer); CREATE TABLE public.solta (id integer); "
            + "CREATE PUBLICATION da_raiz FOR TABLE public.raiz WITH (publish = 'insert'); "
            + "CREATE PUBLICATION do_esquema FOR TABLES IN SCHEMA c WITH (publish = 'update, delete');",
            TestContext.Current.CancellationToken);

        Assert.Equal<(string, bool?)>(
            [("c.x", false), ("public.parte", true), ("public.raiz", true), ("public.solta", false)],
            esquema.Tabelas.Select(tabela => (tabela.Nome.ToString(), tabela.Publicada)).Order().ToArray());
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task A_tabela_estrangeira_nunca_e_publicada()
    {
        var esquema = await LerBancoAvulsoAsync(
            "",
            "CREATE EXTENSION file_fdw; CREATE SERVER arquivos FOREIGN DATA WRAPPER file_fdw; "
            + "CREATE FOREIGN TABLE public.remota (linha text) SERVER arquivos OPTIONS (filename '/dev/null'); CREATE TABLE public.t (id integer); "
            + "CREATE PUBLICATION todas FOR ALL TABLES WITH (publish = 'insert');",
            TestContext.Current.CancellationToken);

        Assert.Equal<(string, bool?)>(
            [("public.remota", false), ("public.t", true)],
            esquema.Tabelas.Select(tabela => (tabela.Nome.ToString(), tabela.Publicada)).Order().ToArray());
    }

    [Theory]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    [InlineData("insert", true)]
    [InlineData("update, delete", false)]
    public async Task A_publicacao_de_todas_as_tabelas_marca_cada_uma_se_replica_a_insercao_ou_o_esvaziamento(string publica, bool publicada)
    {
        var esquema = await LerBancoAvulsoAsync(
            "",
            "CREATE TABLE public.t (id integer); CREATE TABLE public.p (id integer) PARTITION BY LIST (id); CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1); "
            + $"CREATE PUBLICATION todas FOR ALL TABLES WITH (publish = '{publica}');",
            TestContext.Current.CancellationToken);

        Assert.All(esquema.Tabelas, tabela => Assert.Equal(publicada, tabela.Publicada));
        Assert.Equal(3, esquema.Tabelas.Count);
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task A_assinatura_deste_banco_marca_as_tabelas_dela_e_a_do_banco_clonado_nao()
    {
        // A assinatura desligada conta e lista a partição (o publicador não publica pela raiz). O clone leva as linhas do
        // pg_subscription_rel, mas a assinatura continua do original, o único em que ela grava. Lido pelo leitor, que não é
        // dono de nada nos três bancos.
        var cancelamento = TestContext.Current.CancellationToken;
        const string Tabelas = "CREATE TABLE public.t (id integer PRIMARY KEY); CREATE TABLE public.solta (id integer); "
            + "CREATE TABLE public.p (id integer) PARTITION BY LIST (id); CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1);";
        var publicador = $"inc_avulso_{Guid.NewGuid():N}";
        var assinante = $"inc_avulso_{Guid.NewGuid():N}";
        var clone = $"inc_avulso_{Guid.NewGuid():N}";
        try
        {
            await servidor.ExecutarAsync("postgres", $"CREATE DATABASE {publicador} TEMPLATE template0", cancelamento);
            await servidor.ExecutarAsync(publicador, Tabelas + "CREATE PUBLICATION da_carga FOR TABLE public.t, public.p WITH (publish = 'update');", cancelamento);
            await servidor.ExecutarAsync("postgres", $"CREATE DATABASE {assinante} TEMPLATE template0", cancelamento);
            await servidor.ExecutarAsync(assinante, Tabelas, cancelamento);
            await servidor.AssinarAsync(assinante, publicador, "da_carga", cancelamento);
            await servidor.ExecutarAsync("postgres", $"CREATE DATABASE {clone} TEMPLATE {assinante}", cancelamento);

            var doAssinante = await LerComoLeitorAsync(assinante, cancelamento);
            var doClone = await LerComoLeitorAsync(clone, cancelamento);

            Assert.Equal<(string, bool?)>(
                [("public.p", false), ("public.p1", true), ("public.solta", false), ("public.t", true)],
                doAssinante.Tabelas.Select(tabela => (tabela.Nome.ToString(), tabela.Assinada)).Order().ToArray());
            Assert.All(doClone.Tabelas, tabela => Assert.False(tabela.Assinada));
            Assert.Equal(4, doClone.Tabelas.Count);
        }
        finally
        {
            await servidor.ApagarAsync(clone);
            await servidor.ApagarAsync(assinante);
            await servidor.ApagarAsync(publicador);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task Sem_poder_ler_as_assinaturas_nenhuma_tabela_tem_resposta()
    {
        // O pg_subscription_rel é de cada banco: revogado só neste, o leitor não sabe o que está assinado.
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = $"inc_avulso_{Guid.NewGuid():N}";
        try
        {
            await servidor.ExecutarAsync("postgres", $"CREATE DATABASE {banco} TEMPLATE template0", cancelamento);
            await servidor.ExecutarAsync(banco, "CREATE TABLE public.t (id integer); REVOKE SELECT ON pg_catalog.pg_subscription_rel FROM PUBLIC;", cancelamento);

            var esquema = await LerComoLeitorAsync(banco, cancelamento);

            Assert.Null(Assert.Single(esquema.Tabelas).Assinada);
            Assert.False(esquema.Tabelas[0].Publicada);
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task As_sequences_sao_lidas_com_sentido_faixa_inicio_e_ciclo()
    {
        // A faixa de cada tipo, o padrão da descendente (do -1 ao menor do tipo), o início fora da ponta, a faixa de dois valores
        // só, a identity e as bordas do bigint. Lidas pelo leitor, que não tem privilégio em nenhuma.
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = $"inc_avulso_{Guid.NewGuid():N}";
        try
        {
            await servidor.ExecutarAsync("postgres", $"CREATE DATABASE {banco} TEMPLATE template0", cancelamento);
            await servidor.ExecutarAsync(
                banco,
                "CREATE SEQUENCE public.a_padrao; CREATE SEQUENCE public.b_pequena AS smallint; CREATE SEQUENCE public.c_inteira AS integer INCREMENT 10 START 70; "
                + "CREATE SEQUENCE public.d_descendente INCREMENT -1; CREATE SEQUENCE public.e_descendente_pequena AS smallint INCREMENT -3 CYCLE; "
                + "CREATE SEQUENCE public.f_meio MINVALUE -50 MAXVALUE 50 START 7 CYCLE; CREATE SEQUENCE public.g_dois_so MINVALUE 9 MAXVALUE 10 START 10 CYCLE; "
                + "CREATE SEQUENCE public.h_bordas MINVALUE -9223372036854775808 MAXVALUE 9223372036854775807 START -9223372036854775808 INCREMENT 9223372036854775807; "
                + "CREATE TABLE public.t (i_identity smallint GENERATED ALWAYS AS IDENTITY (INCREMENT -2 MINVALUE -90 MAXVALUE -10 START -20)); "
                + "SELECT nextval('public.f_meio');",
                cancelamento);

            var esquema = await LerComoLeitorAsync(banco, cancelamento);

            Assert.Equal<(string, long?, long?, long?, long?, bool?)>(
                [
                    ("a_padrao", 1, 1, long.MaxValue, 1, false),
                    ("b_pequena", 1, 1, short.MaxValue, 1, false),
                    ("c_inteira", 10, 1, int.MaxValue, 70, false),
                    ("d_descendente", -1, long.MinValue, -1, -1, false),
                    ("e_descendente_pequena", -3, short.MinValue, -1, -1, true),
                    ("f_meio", 1, -50, 50, 7, true),
                    ("g_dois_so", 1, 9, 10, 10, true),
                    ("h_bordas", long.MaxValue, long.MinValue, long.MaxValue, long.MinValue, false),
                    ("t_i_identity_seq", -2, -90, -10, -20, false),
                ],
                esquema.Sequences.Select(sequence => (sequence.Nome.Nome, sequence.Incremento, sequence.Minimo, sequence.Maximo, sequence.Inicio, sequence.Ciclica)).ToArray());
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Theory]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task O_que_sai_desligado_e_o_que_o_ANALYZE_nao_refaz(bool visao)
    {
        // O lido contra o banco: o que, pelo alvo ou pelo índice pela metade, guarda o valor antigo depois de trocar as linhas e
        // analisar é o que sai desligado, na tabela e na materialized view.
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = $"inc_avulso_{Guid.NewGuid():N}";
        var trocar = " SELECT 'novo', 'novo', 'novo' FROM generate_series(1, 300); ";
        try
        {
            await servidor.ExecutarAsync("postgres", $"CREATE DATABASE {banco} TEMPLATE template0", cancelamento);
            await servidor.ExecutarAsync(
                banco,
                "CREATE TABLE public.base (a text, b text, c text) WITH (autovacuum_enabled = off); "
                + "INSERT INTO public.base SELECT 'antigo', 'antigo', 'antigo' FROM generate_series(1, 300); "
                + (visao ? "CREATE MATERIALIZED VIEW public.alvo AS SELECT a, b, c FROM public.base; " : "ALTER TABLE public.base RENAME TO alvo; ")
                + "CREATE STATISTICS public.s_coluna (mcv) ON a, b FROM public.alvo; CREATE STATISTICS public.s_coluna_com_alvo (mcv) ON a, b FROM public.alvo; "
                + "CREATE STATISTICS public.s_desligada (mcv) ON b, c FROM public.alvo; CREATE STATISTICS public.s_expressao (mcv) ON b, (lower(a)) FROM public.alvo; "
                + "CREATE STATISTICS public.s_mista (mcv) ON a, (lower(b)) FROM public.alvo; CREATE STATISTICS public.s_outra (mcv) ON b, c FROM public.alvo; "
                + "CREATE INDEX i_desligado ON public.alvo (lower(b)); CREATE INDEX i_ligado ON public.alvo (lower(a)); CREATE INDEX i_morto ON public.alvo (reverse(reverse(a))); "
                + "CREATE INDEX i_nao_pronto ON public.alvo (reverse(reverse(b))); CREATE INDEX i_so_invalido ON public.alvo (reverse(reverse(c))); "
                + "ANALYZE public.alvo; "
                + (visao ? "ALTER MATERIALIZED VIEW" : "ALTER TABLE") + " public.alvo ALTER COLUMN a SET STATISTICS 0; "
                + "ALTER STATISTICS public.s_coluna_com_alvo SET STATISTICS 50; ALTER STATISTICS public.s_desligada SET STATISTICS 0; "
                + "ALTER INDEX public.i_desligado ALTER COLUMN 1 SET STATISTICS 0; "
                + (visao
                    ? $"TRUNCATE public.base; INSERT INTO public.base{trocar}REFRESH MATERIALIZED VIEW public.alvo; "
                    : $"TRUNCATE public.alvo; INSERT INTO public.alvo{trocar}")
                + "UPDATE pg_catalog.pg_index SET indisvalid = false, indisready = relname = 'i_so_invalido', indislive = relname <> 'i_morto' "
                + "FROM pg_catalog.pg_class c WHERE c.oid = indexrelid AND relname IN ('i_morto', 'i_nao_pronto', 'i_so_invalido'); "
                + (visao ? "ALTER MATERIALIZED VIEW" : "ALTER TABLE") + " public.alvo SET (autovacuum_enabled = off);",
                cancelamento);

            // Em outra transação: no 15, o alvo do índice ainda não vale para o ANALYZE da transação que o trocou.
            await servidor.ExecutarAsync(banco, "ANALYZE public.alvo", cancelamento);

            var antigas = (string[]?)await servidor.ConsultarAsync(
                banco,
                "SELECT array_agg(e.nome ORDER BY e.nome COLLATE \"C\") FROM ("
                + "SELECT 'coluna ' || s.attname, s.most_common_vals::text FROM pg_catalog.pg_stats s WHERE s.schemaname = 'public' AND s.tablename = 'alvo' "
                + "UNION ALL SELECT 'indice ' || s.tablename, s.most_common_vals::text FROM pg_catalog.pg_stats s WHERE s.schemaname = 'public' AND starts_with(s.tablename, 'i_') "
                + "UNION ALL SELECT 'estendida ' || s.statistics_name, s.most_common_vals::text FROM pg_catalog.pg_stats_ext s WHERE s.statistics_schemaname = 'public') AS e (nome, valores) "
                + "WHERE e.valores LIKE '%antigo%'",
                cancelamento);
            var esquema = await LerComoLeitorAsync(banco, cancelamento);
            var tabela = esquema.Tabelas.SingleOrDefault(lida => lida.Nome.Nome == "alvo");
            var residual = esquema.ObjetosResiduais.SingleOrDefault(lido => lido.Nome.Nome == "alvo");
            var colunas = visao ? residual!.ColunasComEstatisticasDesligadas : [.. tabela!.Colunas.Where(coluna => coluna.EstatisticasDesligadas == true).Select(coluna => coluna.Nome)];
            var estendidas = visao ? residual!.EstatisticasEstendidas : tabela!.EstatisticasEstendidas;
            var indices = visao ? residual!.IndicesDeExpressao : tabela!.IndicesDeExpressao;

            Assert.NotNull(antigas);
            Assert.NotNull(colunas);
            Assert.Equal(6, estendidas?.Count);
            Assert.Equal(5, indices?.Count);
            var desligadas = colunas.Select(coluna => $"coluna {coluna}")
                .Concat(estendidas!.Where(estendida => estendida.Desligada == true).Select(estendida => $"estendida {estendida.Nome.Nome}"))
                .Concat(indices!.Where(indice => indice.Desligada == true).Select(indice => $"indice {indice.Nome}"));
            Assert.Equal(["coluna a", "estendida s_coluna", "estendida s_coluna_com_alvo", "estendida s_desligada", "estendida s_mista", "indice i_desligado", "indice i_morto", "indice i_nao_pronto"], antigas);
            Assert.Equal(antigas, desligadas.Order(StringComparer.Ordinal));
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task O_alvo_padrao_e_o_zero_sao_lidos_iguais_em_toda_versao()
    {
        // O padrão é -1 até o 16 e nulo do 17 em diante (também o que voltou a ele): só o zero desliga. Lido pelo leitor, que
        // não tem privilégio em nada.
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = $"inc_avulso_{Guid.NewGuid():N}";
        try
        {
            await servidor.ExecutarAsync("postgres", $"CREATE DATABASE {banco} TEMPLATE template0", cancelamento);
            await servidor.ExecutarAsync(
                banco,
                "CREATE TABLE public.t (padrao text, zero text, um text, maximo text, de_volta text, gerada text GENERATED ALWAYS AS (upper(zero)) STORED); "
                + "ALTER TABLE public.t ALTER COLUMN zero SET STATISTICS 0, ALTER COLUMN um SET STATISTICS 1, ALTER COLUMN maximo SET STATISTICS 10000, ALTER COLUMN de_volta SET STATISTICS 0, ALTER COLUMN gerada SET STATISTICS 0; "
                + "ALTER TABLE public.t ALTER COLUMN de_volta SET STATISTICS -1; "
                + "CREATE INDEX i_padrao ON public.t (upper(padrao)); CREATE INDEX i_zero ON public.t (padrao, upper(zero)); CREATE INDEX i_um ON public.t (upper(um)); "
                + "CREATE INDEX i_de_volta ON public.t (upper(de_volta), lower(de_volta)) INCLUDE (um); CREATE INDEX i_sem_expressao ON public.t (zero) WHERE upper(zero) <> ''; "
                + "ALTER INDEX public.i_zero ALTER COLUMN 2 SET STATISTICS 0; ALTER INDEX public.i_um ALTER COLUMN 1 SET STATISTICS 1; "
                + "ALTER INDEX public.i_de_volta ALTER COLUMN 1 SET STATISTICS 0; ALTER INDEX public.i_de_volta ALTER COLUMN 1 SET STATISTICS -1; "
                + "CREATE STATISTICS public.s_padrao ON padrao, zero FROM public.t; CREATE STATISTICS public.s_zero ON padrao, um FROM public.t; "
                + "CREATE STATISTICS public.s_um ON (upper(um)) FROM public.t; CREATE STATISTICS public.s_de_volta (mcv) ON um, (upper(zero)) FROM public.t; "
                + "ALTER STATISTICS public.s_zero SET STATISTICS 0; ALTER STATISTICS public.s_um SET STATISTICS 1; "
                + "ALTER STATISTICS public.s_de_volta SET STATISTICS 0; ALTER STATISTICS public.s_de_volta SET STATISTICS -1; CREATE TABLE public.vazia (id integer);",
                cancelamento);

            var esquema = await LerComoLeitorAsync(banco, cancelamento);
            var t = esquema.Tabelas.Single(tabela => tabela.Nome.Nome == "t");
            var vazia = esquema.Tabelas.Single(tabela => tabela.Nome.Nome == "vazia");

            Assert.Equal<(string, bool?)>(
                [("padrao", false), ("zero", true), ("um", false), ("maximo", false), ("de_volta", false), ("gerada", true)],
                t.Colunas.Select(coluna => (coluna.Nome, coluna.EstatisticasDesligadas)).ToArray());
            Assert.Equal<(string, bool?)>(
                [("i_de_volta", false), ("i_padrao", false), ("i_um", false), ("i_zero", true)],
                t.IndicesDeExpressao!.Select(indice => (indice.Nome, indice.Desligada)).ToArray());
            Assert.Equal<(string, bool?, bool?)>(
                [("public.s_de_volta", false, true), ("public.s_padrao", true, false), ("public.s_um", false, true), ("public.s_zero", true, false)],
                t.EstatisticasEstendidas!.Select(estendida => (estendida.Nome.ToString(), estendida.Desligada, estendida.TemExpressao)).ToArray());
            Assert.True(vazia is { EstatisticasEstendidas: [], IndicesDeExpressao: [] }, "A tabela sem objeto que guarda estatística saiu sem resposta.");
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task A_materialized_view_que_le_tabela_estrangeira_e_marcada_por_qualquer_caminho()
    {
        // Tudo criado sem dado: nada é lido. As views do "sim": direto, numa junção, por view de view, pela raiz de dois níveis
        // de partição, por uma subpartição, pela avó de uma filha estrangeira (também com ONLY, o pior caso) e por uma view que
        // volta à própria materialized view. As do "não": a tabela comum, a partição comum ao lado da estrangeira, a mãe e a
        // irmã comuns, outra materialized view que lê a estrangeira (marcada ela mesma), a função (dependência incompleta), a
        // regra de INSERT de uma view (que a atualização não usa) e a partição que foi desanexada.
        var esquema = await LerBancoAvulsoAsync(
            "",
            "CREATE EXTENSION file_fdw; CREATE SERVER arquivos FOREIGN DATA WRAPPER file_fdw; "
            + "CREATE FOREIGN TABLE public.remota (id integer) SERVER arquivos OPTIONS (filename '/dev/null'); CREATE TABLE public.comum (id integer); "
            + "CREATE TABLE public.raiz (id integer, parte integer) PARTITION BY LIST (id); CREATE TABLE public.raiz_1 PARTITION OF public.raiz FOR VALUES IN (1); "
            + "CREATE TABLE public.raiz_2 PARTITION OF public.raiz FOR VALUES IN (2) PARTITION BY LIST (parte); "
            + "CREATE FOREIGN TABLE public.raiz_2_remota PARTITION OF public.raiz_2 FOR VALUES IN (1) SERVER arquivos OPTIONS (filename '/dev/null'); "
            + "CREATE TABLE public.avo (id integer); CREATE TABLE public.filha () INHERITS (public.avo); CREATE TABLE public.irma () INHERITS (public.avo); "
            + "CREATE FOREIGN TABLE public.neta () INHERITS (public.filha) SERVER arquivos OPTIONS (filename '/dev/null'); "
            + "CREATE TABLE public.solta (id integer) PARTITION BY LIST (id); CREATE FOREIGN TABLE public.desanexada PARTITION OF public.solta FOR VALUES IN (1) SERVER arquivos OPTIONS (filename '/dev/null'); "
            + "ALTER TABLE public.solta DETACH PARTITION public.desanexada; "
            + "CREATE VIEW public.v1 AS SELECT id FROM public.remota; CREATE VIEW public.v2 AS SELECT c.id FROM public.comum c WHERE c.id IN (SELECT id FROM public.v1); "
            + "CREATE VIEW public.v_volta AS SELECT 1 AS id; "
            + "CREATE MATERIALIZED VIEW public.sim_volta AS SELECT id FROM public.v_volta WITH NO DATA; "
            + "CREATE OR REPLACE VIEW public.v_volta AS SELECT s.id FROM public.sim_volta s CROSS JOIN public.remota r; "
            + "CREATE VIEW public.v_regra AS SELECT id FROM public.comum; CREATE RULE r_regra AS ON INSERT TO public.v_regra DO INSTEAD INSERT INTO public.comum SELECT id FROM public.remota; "
            + "CREATE FUNCTION public.le_remota() RETURNS bigint STABLE LANGUAGE sql AS 'SELECT count(*) FROM public.remota'; "
            + "CREATE MATERIALIZED VIEW public.sim_direta AS SELECT count(*) AS total FROM public.remota WITH NO DATA; "
            + "CREATE MATERIALIZED VIEW public.sim_juncao AS SELECT c.id FROM public.comum c LEFT JOIN public.remota r ON r.id = c.id WITH NO DATA; "
            + "CREATE MATERIALIZED VIEW public.sim_por_views AS SELECT id FROM public.v2 WITH NO DATA; "
            + "CREATE MATERIALIZED VIEW public.sim_raiz AS SELECT id FROM public.raiz WITH NO DATA; "
            + "CREATE MATERIALIZED VIEW public.sim_subparticao AS SELECT id FROM public.raiz_2 WITH NO DATA; "
            + "CREATE MATERIALIZED VIEW public.sim_avo AS SELECT id FROM public.avo WITH NO DATA; "
            + "CREATE MATERIALIZED VIEW public.sim_so_avo AS SELECT id FROM ONLY public.avo WITH NO DATA; "
            + "CREATE MATERIALIZED VIEW public.nao_comum AS SELECT id FROM public.comum WITH NO DATA; "
            + "CREATE MATERIALIZED VIEW public.nao_particao AS SELECT id FROM public.raiz_1 WITH NO DATA; "
            + "CREATE MATERIALIZED VIEW public.nao_irma AS SELECT id FROM public.irma WITH NO DATA; "
            + "CREATE MATERIALIZED VIEW public.nao_outra AS SELECT total FROM public.sim_direta WITH NO DATA; "
            + "CREATE MATERIALIZED VIEW public.nao_funcao AS SELECT public.le_remota() AS total WITH NO DATA; "
            + "CREATE MATERIALIZED VIEW public.nao_regra AS SELECT id FROM public.v_regra WITH NO DATA; "
            + "CREATE MATERIALIZED VIEW public.nao_desanexada AS SELECT id FROM public.solta WITH NO DATA;",
            TestContext.Current.CancellationToken);

        Assert.Equal<(string, bool?)>(
            [
                ("nao_comum", false), ("nao_desanexada", false), ("nao_funcao", false), ("nao_irma", false), ("nao_outra", false), ("nao_particao", false), ("nao_regra", false),
                ("sim_avo", true), ("sim_direta", true), ("sim_juncao", true), ("sim_por_views", true), ("sim_raiz", true), ("sim_so_avo", true), ("sim_subparticao", true), ("sim_volta", true),
            ],
            esquema.ObjetosResiduais.Select(residual => (residual.Nome.Nome, residual.LeTabelaEstrangeira)).ToArray());

        // As dependências entre as materialized views continuam as de antes.
        Assert.Equal(["nao_funcao", "sim_volta"], esquema.ObjetosResiduais.Where(residual => residual.DependenciasIncompletas == true).Select(residual => residual.Nome.Nome));
        Assert.Equal([("nao_outra", "public.sim_direta")], esquema.ObjetosResiduais.SelectMany(residual => residual.DependeDe.Select(lida => (residual.Nome.Nome, lida.ToString()))));
    }

    [Theory]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_permissao_de_estatistica_vale_pela_tabela_pelo_banco_e_pelo_MAINTAIN(bool donoDoBanco)
    {
        // Cada relação com o que o login tem nela: nada, a posse (também por papel), a posse ou o privilégio num esquema sem
        // USAGE, o MAINTAIN concedido, o tirado do próprio dono e o do papel do sistema (do 17 em diante). A resposta é a do
        // próprio servidor: o ANALYZE do login, pulado com aviso ou recusado, é "não".
        var cancelamento = TestContext.Current.CancellationToken;
        var dezessete = servidor.Versao >= 170000;
        var login = $"inc_login_{Guid.NewGuid():N}";
        var papel = $"inc_papel_{Guid.NewGuid():N}";
        var senha = ServidorPostgreSql.NovaSenha();
        var banco = $"inc_avulso_{Guid.NewGuid():N}";
        string[] todas = ["public.alheia", "public.propria", "public.do_papel", "fechado.propria", "public.mantida", "public.revogada", "fechado.mantida"];
        string[] proprias = ["public.propria", "fechado.propria", "public.revogada"];
        string[] mantidas = ["public.mantida", "fechado.mantida"];
        string[] publicas = donoDoBanco ? ["public.alheia", "public.propria", "public.do_papel", "public.mantida", "public.revogada"]
            : dezessete ? ["public.propria", "public.do_papel", "public.mantida"]
            : ["public.propria", "public.do_papel", "public.revogada"];
        await servidor.ExecutarAsync("postgres", $"CREATE ROLE {login} LOGIN PASSWORD '{senha}'; CREATE ROLE {papel}; GRANT {papel} TO {login};", cancelamento);
        try
        {
            await servidor.ExecutarAsync("postgres", $"CREATE DATABASE {banco} TEMPLATE template0{(donoDoBanco ? $" OWNER {login}" : "")}", cancelamento);
            await servidor.ExecutarAsync(
                banco,
                "CREATE SCHEMA fechado; GRANT USAGE ON SCHEMA public TO PUBLIC; "
                + string.Concat(todas.Select(nome => $"CREATE TABLE {nome} (id integer); CREATE MATERIALIZED VIEW {nome}_mv AS SELECT 1 AS um; "))
                + string.Concat(proprias.Select(nome => $"ALTER TABLE {nome} OWNER TO {login}; ALTER MATERIALIZED VIEW {nome}_mv OWNER TO {login}; "))
                + $"ALTER TABLE public.do_papel OWNER TO {papel}; ALTER MATERIALIZED VIEW public.do_papel_mv OWNER TO {papel}; "
                + (dezessete
                    ? string.Concat(mantidas.Select(nome => $"GRANT MAINTAIN ON {nome}, {nome}_mv TO {login}; "))
                      + $"REVOKE MAINTAIN ON public.revogada, public.revogada_mv FROM {login};"
                    : ""),
                cancelamento);
            var conexao = new NpgsqlConnection(servidor.StringDeConexao(banco, login, senha) + ";Pooling=false");
            await using (conexao)
            {
                await conexao.OpenAsync(cancelamento);
                await using var origem = await _provedor.ConectarOrigemAsync(new SegredoConexao(servidor.StringDeConexao(banco, login, senha)), cancelamento);
                var acesso = (await origem.Esquema.LerAsync(cancelamento)).Acesso!;
                var lidas = acesso.Tabelas.Select(permissoes => (Nome: permissoes.Tabela.ToString(), permissoes.PodeAtualizarEstatisticas))
                    .Concat(acesso.Residuais.Select(permissoes => (Nome: permissoes.Nome.ToString(), permissoes.PodeAtualizarEstatisticas)))
                    .OrderBy(par => par.Nome, StringComparer.Ordinal)
                    .ToArray();
                var doServidor = new List<(string, bool?)>();
                foreach (var (nome, _) in lidas)
                {
                    doServidor.Add((nome, await AnalisaAsync(conexao, nome, cancelamento)));
                }

                Assert.Equal(doServidor, lidas.Select(par => (par.Nome, par.PodeAtualizarEstatisticas)).ToList());
                Assert.Equal(
                    publicas.Concat(publicas.Select(nome => nome + "_mv")).Order(StringComparer.Ordinal),
                    lidas.Where(par => par.PodeAtualizarEstatisticas == true).Select(par => par.Nome));
                Assert.Equal(14, lidas.Length);
                Assert.All(lidas, par => Assert.NotNull(par.PodeAtualizarEstatisticas));
            }
        }
        finally
        {
            await servidor.ApagarAsync(banco);
            await servidor.ExecutarAsync("postgres", $"DROP ROLE IF EXISTS {login}, {papel}", CancellationToken.None);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task A_leitura_do_valor_atual_da_sequence_exige_o_SELECT_e_o_esquema()
    {
        // A resposta é a do próprio servidor: a leitura direta do valor pelo login.
        var cancelamento = TestContext.Current.CancellationToken;
        var login = $"inc_login_{Guid.NewGuid():N}";
        var leTudo = $"inc_le_tudo_{Guid.NewGuid():N}";
        var senha = ServidorPostgreSql.NovaSenha();
        var banco = $"inc_avulso_{Guid.NewGuid():N}";
        await servidor.ExecutarAsync(
            "postgres",
            $"CREATE ROLE {login} LOGIN PASSWORD '{senha}'; CREATE ROLE {leTudo} LOGIN PASSWORD '{senha}'; GRANT pg_read_all_data TO {leTudo};",
            cancelamento);
        try
        {
            await servidor.ExecutarAsync("postgres", $"CREATE DATABASE {banco} TEMPLATE template0", cancelamento);
            await servidor.ExecutarAsync(
                banco,
                "CREATE SCHEMA fechado; GRANT USAGE ON SCHEMA public TO PUBLIC; "
                + "CREATE SEQUENCE public.nada; CREATE SEQUENCE public.com_select; CREATE SEQUENCE public.com_usage; CREATE SEQUENCE public.com_update; "
                + "CREATE SEQUENCE public.propria; CREATE SEQUENCE fechado.com_select; "
                + $"GRANT SELECT ON SEQUENCE public.com_select, fechado.com_select TO {login}; GRANT USAGE ON SEQUENCE public.com_usage TO {login}; "
                + $"GRANT UPDATE ON SEQUENCE public.com_update TO {login}; ALTER SEQUENCE public.propria OWNER TO {login};",
                cancelamento);

            Assert.Equal(["public.com_select", "public.propria"], await ConferirAsync(login));
            Assert.Equal(
                ["fechado.com_select", "public.com_select", "public.com_update", "public.com_usage", "public.nada", "public.propria"],
                await ConferirAsync(leTudo));
        }
        finally
        {
            await servidor.ApagarAsync(banco);
            await servidor.ExecutarAsync("postgres", $"DROP ROLE IF EXISTS {login}, {leTudo}", CancellationToken.None);
        }

        // As que o login lê, pela leitura do esquema, iguais às que o servidor deixa ler.
        async Task<string[]> ConferirAsync(string quem)
        {
            await using var conexao = new NpgsqlConnection(servidor.StringDeConexao(banco, quem, senha) + ";Pooling=false");
            await conexao.OpenAsync(cancelamento);
            await using var origem = await _provedor.ConectarOrigemAsync(new SegredoConexao(servidor.StringDeConexao(banco, quem, senha)), cancelamento);
            var lidas = (await origem.Esquema.LerAsync(cancelamento)).Acesso!.Sequences;
            foreach (var sequence in lidas)
            {
                Assert.Equal((sequence.Nome.ToString(), (bool?)await ValeAsync(conexao, $"SELECT s.last_value, s.is_called FROM {sequence.Nome} s", cancelamento)), (sequence.Nome.ToString(), sequence.PodeLerUltimoValor));
            }

            Assert.Equal(6, lidas.Count);
            return [.. lidas.Where(sequence => sequence.PodeLerUltimoValor == true).Select(sequence => sequence.Nome.ToString())];
        }
    }

    // Se o ANALYZE de uma relação vale para o login da conexão: sem recusa e sem aviso (o servidor avisa e pula a que o login
    // não pode analisar).
    private static async Task<bool> AnalisaAsync(NpgsqlConnection conexao, string relacao, CancellationToken cancelamento)
    {
        var avisos = 0;
        void Contar(object remetente, NpgsqlNoticeEventArgs aviso) => avisos += aviso.Notice.InvariantSeverity == "WARNING" ? 1 : 0;
        conexao.Notice += Contar;
        try
        {
            return await ValeAsync(conexao, $"ANALYZE {relacao}", cancelamento) && avisos == 0;
        }
        finally
        {
            conexao.Notice -= Contar;
        }
    }

    // Se o comando passa, ou falha por falta de privilégio (42501).
    private static async Task<bool> ValeAsync(NpgsqlConnection conexao, string sql, CancellationToken cancelamento)
    {
        try
        {
            await using var comando = new NpgsqlCommand(sql, conexao);
            await comando.ExecuteNonQueryAsync(cancelamento);
            return true;
        }
        catch (PostgresException erro) when (erro.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        {
            return false;
        }
    }

    private async Task<EsquemaBanco> LerComoLeitorAsync(string banco, CancellationToken cancelamento)
    {
        await using var origem = await _provedor.ConectarOrigemAsync(new SegredoConexao(servidor.StringDeConexao(banco, ServidorPostgreSql.Leitor, servidor.SenhaLeitor)), cancelamento);
        return await origem.Esquema.LerAsync(cancelamento);
    }

    // Um banco criado do template0, com o esquema dado, lido pelo administrador (o leitor não tem nada nele) e apagado.
    private async Task<EsquemaBanco> LerBancoAvulsoAsync(string opcoes, string esquema, CancellationToken cancelamento)
    {
        var banco = $"inc_avulso_{Guid.NewGuid():N}";
        await servidor.ExecutarAsync("postgres", $"CREATE DATABASE {banco} TEMPLATE template0 {opcoes}", cancelamento);
        try
        {
            await servidor.ExecutarAsync(banco, esquema, cancelamento);
            await using var origem = await _provedor.ConectarOrigemAsync(new SegredoConexao(servidor.StringDeConexaoDoAdministrador(banco)), cancelamento);
            return await origem.Esquema.LerAsync(cancelamento);
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }
}
