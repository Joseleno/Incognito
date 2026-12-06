using CodeProcess.Incognito.Dialetos;
using CodeProcess.Incognito.Dialetos.PostgreSql;
using CodeProcess.Incognito.Testes.Conformidade;

namespace CodeProcess.Incognito.Testes.PostgreSql;

/// <summary>
/// A finalização no PostgreSQL, além da suíte (que só exige um código da faixa dos dialetos): o código exato de cada recusa
/// do ajuste da sequence, da atualização da view e das estatísticas, o ajuste nas bordas de 64 bits, a view que chega à
/// estrangeira por outro caminho, o índice de expressão da particionada e o parcial sem linha no predicado, a sequence
/// segurada por outra sessão, os large objects com os privilégios antigos, e a limpeza do 18 (a estendida que não se
/// recria, a partição e a view não populada).
/// </summary>
/// <param name="servidor">O servidor (fixture de assembly).</param>
public sealed class FinalizacaoPostgreSqlTestes(ServidorPostgreSql servidor)
{
    // O texto que o banco da finalização guarda onde a análise não refaz.
    private const string Residual = "residual7c2d9e";

    // O texto que o servidor poria na mensagem das falhas: nunca sai na do Incognito.
    private const string SentinelaDaFalha = "SentinelaFin8a3f";

    private readonly ProvedorPostgreSql _provedor = new();

    private Task<DialetoDestino> ConectarAsync(string banco) =>
        _provedor.ConectarDestinoAsync(new SegredoConexao(servidor.StringDeConexao(banco, ServidorPostgreSql.Dono, servidor.SenhaDono)), TestContext.Current.CancellationToken);

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task Cada_recusa_do_ajuste_tem_o_codigo_dela()
    {
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.CriarBancoDaFinalizacaoAsync(cancelamento);
        try
        {
            await using var destino = await _provedor.ConectarDestinoAsync(new SegredoConexao(servidor.StringDeConexao(banco, ServidorPostgreSql.Dono, servidor.SenhaDono)), cancelamento);
            await using var concessao = (await destino.Bloqueio.TentarAdquirirAsync(cancelamento))!;
            (NomeObjeto Sequence, long Valor, string Codigo)[] casos =
            [
                (new("fin", "seq_sobe"), 100_001, "INC3144"),
                (new("fin", "seq_desce"), 0, "INC3144"),
                (new("fin", "sequence_que_nao_existe"), 501, "INC3145"),
                (new("fin", "seq_alheia"), 501, "INC3155"),
                (new("fin", "seq_so_atualiza"), 501, "INC3155"),
            ];
            foreach (var (sequence, valor, codigo) in casos)
            {
                foreach (var podeBaixar in new[] { false, true })
                {
                    var falha = await Assert.ThrowsAsync<IncognitoException>(() => destino.Finalizacao.AjustarSequenceAsync(sequence, valor, chamada: true, podeBaixar, cancelamento));
                    Assert.Equal((sequence, podeBaixar, codigo), (sequence, podeBaixar, falha.Codigo));
                    Assert.Null(falha.InnerException);
                }
            }

            // As bordas exatas da faixa cabem, no sentido de cada uma.
            Assert.True(await destino.Finalizacao.AjustarSequenceAsync(new("fin", "seq_sobe"), 100_000, chamada: true, podeBaixar: false, cancelamento));
            Assert.True(await destino.Finalizacao.AjustarSequenceAsync(new("fin", "seq_desce"), -100_000, chamada: true, podeBaixar: false, cancelamento));
            Assert.Equal(
                new object?[] { "100000 true", "-100000 true" },
                [await servidor.ConsultarAsync(banco, "SELECT last_value || ' ' || is_called FROM fin.seq_sobe", cancelamento), await servidor.ConsultarAsync(banco, "SELECT last_value || ' ' || is_called FROM fin.seq_desce", cancelamento)]);
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task O_ajuste_nas_bordas_de_64_bits_compara_sem_estourar()
    {
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.CriarBancoDaFinalizacaoAsync(cancelamento);
        try
        {
            // As faixas padrão de bigint, a um passo do fim; e um passo tão longo que a diferença vezes o passo passa de 64 bits.
            await servidor.ExecutarAsync(
                banco,
                """
                SET ROLE incognito_dono;
                CREATE SEQUENCE fin.seq_borda_sobe;
                CREATE SEQUENCE fin.seq_borda_desce INCREMENT BY -1;
                CREATE SEQUENCE fin.seq_passo_longo INCREMENT BY 1000000000000;
                SELECT pg_catalog.setval('fin.seq_borda_sobe', 9223372036854775806, true);
                SELECT pg_catalog.setval('fin.seq_borda_desce', -9223372036854775807, true);
                RESET ROLE;
                """,
                cancelamento);
            await using var destino = await ConectarAsync(banco);
            await using var concessao = (await destino.Bloqueio.TentarAdquirirAsync(cancelamento))!;

            // O próximo valor pedido passa do fim da faixa: está adiante do atual, que é o último.
            Assert.True(await destino.Finalizacao.AjustarSequenceAsync(new("fin", "seq_borda_sobe"), long.MaxValue, chamada: true, podeBaixar: false, cancelamento));
            Assert.True(await destino.Finalizacao.AjustarSequenceAsync(new("fin", "seq_borda_desce"), long.MinValue, chamada: true, podeBaixar: false, cancelamento));
            Assert.False(await destino.Finalizacao.AjustarSequenceAsync(new("fin", "seq_borda_sobe"), 5, chamada: true, podeBaixar: false, cancelamento));
            Assert.True(await destino.Finalizacao.AjustarSequenceAsync(new("fin", "seq_passo_longo"), 10_000_000_000_000_000, chamada: false, podeBaixar: false, cancelamento));
            Assert.Equal(
                new object?[] { "9223372036854775807 true", "-9223372036854775808 true", "10000000000000000 false" },
                [
                    await servidor.ConsultarAsync(banco, "SELECT last_value || ' ' || is_called FROM fin.seq_borda_sobe", cancelamento),
                    await servidor.ConsultarAsync(banco, "SELECT last_value || ' ' || is_called FROM fin.seq_borda_desce", cancelamento),
                    await servidor.ConsultarAsync(banco, "SELECT last_value || ' ' || is_called FROM fin.seq_passo_longo", cancelamento),
                ]);
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task A_permissao_de_ajustar_lida_e_a_que_o_ajuste_aceita()
    {
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.CriarBancoDaFinalizacaoAsync(cancelamento);
        try
        {
            // O ajuste compara com o valor atual: a sequence que o login só atualiza não se ajusta, e o plano não pode contar com
            // ela. Cada uma ajustada adiante, dentro da faixa.
            await using var destino = await ConectarAsync(banco);
            var acesso = (await destino.Esquema.LerAsync(cancelamento)).Acesso;
            Assert.NotNull(acesso);
            await using var concessao = (await destino.Bloqueio.TentarAdquirirAsync(cancelamento))!;
            (string Sequence, long Valor, bool Ajusta)[] casos =
            [
                ("seq_sobe", 50_000, true),
                ("seq_desce", -50_000, true),
                ("seq_recomecada", 50_000, true),
                ("seq_alheia", 50_000, false),
                ("seq_so_atualiza", 50_000, false),
            ];
            foreach (var (nome, valor, ajusta) in casos)
            {
                var sequence = new NomeObjeto("fin", nome);
                var lida = Assert.Single(acesso.Sequences, permissao => permissao.Nome.Equals(sequence)).PodeAjustar;
                var ajustou = await Record.ExceptionAsync(() => destino.Finalizacao.AjustarSequenceAsync(sequence, valor, chamada: true, podeBaixar: false, cancelamento)) is null;
                Assert.Equal((nome, (bool?)ajusta, ajusta), (nome, lida, ajustou));
            }
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task Cada_recusa_da_visao_tem_o_codigo_dela()
    {
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.CriarBancoDaFinalizacaoAsync(cancelamento);
        try
        {
            // A estrangeira lida por uma função não aparece no catálogo da view: só o servidor a recusa. O lastval sem valor na
            // sessão falha com o mesmo SQLSTATE da view que lê outra não populada, e não é adiamento. A função com nome sem
            // esquema no corpo não acha a tabela com o caminho de busca fixo; a que levanta uma exceção não tem tradução própria.
            await servidor.ExecutarAsync(
                banco,
                $$"""
                SET ROLE incognito_dono;
                SET search_path = fin, pg_catalog;
                CREATE FUNCTION fin.conta_remota() RETURNS bigint LANGUAGE sql STABLE AS 'SELECT pg_catalog.count(*) FROM fin.remota';
                CREATE MATERIALIZED VIEW fin.v_por_funcao AS SELECT fin.conta_remota() AS n WITH NO DATA;
                CREATE MATERIALIZED VIEW fin.v_lastval AS SELECT pg_catalog.lastval() AS n WITH NO DATA;
                CREATE FUNCTION fin.conta_sem_esquema() RETURNS bigint LANGUAGE sql STABLE AS 'SELECT pg_catalog.count(*) FROM est_comum';
                CREATE MATERIALIZED VIEW fin.v_sem_esquema AS SELECT fin.conta_sem_esquema() AS n WITH NO DATA;
                CREATE FUNCTION fin.falha_com_texto() RETURNS integer LANGUAGE plpgsql AS $f$BEGIN RAISE EXCEPTION '{{SentinelaDaFalha}}'; END$f$;
                CREATE MATERIALIZED VIEW fin.v_que_falha AS SELECT fin.falha_com_texto() AS n WITH NO DATA;
                RESET search_path;
                RESET ROLE;
                """,
                cancelamento);
            await using var destino = await ConectarAsync(banco);
            await using var concessao = (await destino.Bloqueio.TentarAdquirirAsync(cancelamento))!;
            (string Visao, bool ComDados, string Codigo)[] casos =
            [
                ("v_unica", true, "INC3149"),
                ("v_alheia", true, "INC3147"),
                ("v_alheia", false, "INC3147"),
                ("v_remota", true, "INC3157"),
                ("v_remota", false, "INC3157"),
                ("visao_que_nao_existe", true, "INC3156"),
                ("v_por_funcao", true, "INC3149"),
                ("v_lastval", true, "INC3149"),
                ("v_sem_esquema", true, "INC3148"),
                ("v_que_falha", true, "INC3153"),
            ];
            foreach (var (visao, comDados, codigo) in casos)
            {
                var falha = await Assert.ThrowsAsync<IncognitoException>(() => destino.Finalizacao.AtualizarVisaoAsync(new("fin", visao), comDados, cancelamento));
                Assert.Equal((visao, comDados, codigo), (visao, comDados, falha.Codigo));
                Assert.Null(falha.InnerException);
                Assert.DoesNotContain(SentinelaDaFalha, falha.Message, StringComparison.Ordinal);
            }

            // Sem dados, nada é lido.
            Assert.Equal(SituacaoVisao.Atualizada, await destino.Finalizacao.AtualizarVisaoAsync(new("fin", "v_por_funcao"), comDados: false, cancelamento));
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task A_view_que_le_outra_materialized_view_so_le_os_dados_guardados_nela()
    {
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.CriarBancoDaFinalizacaoAsync(cancelamento);
        try
        {
            // A atualização lê os dados guardados na materialized view lida, nunca o que ela lê. A v_sobre_remota lê a v_remota
            // (que lê a estrangeira e está sem dados): espera por ela, e sem dados nada é lido. A v_lastval_sobre lê a v_meio,
            // populada, sobre a v_fundo, esvaziada depois: o lastval sem valor na sessão é falha dela, não adiamento. A
            // v_sobre_comum lê uma view comum que só escreve na estrangeira, por uma regra de INSERT que a atualização não usa.
            await servidor.ExecutarAsync(
                banco,
                """
                SET ROLE incognito_dono;
                CREATE MATERIALIZED VIEW fin.v_sobre_remota AS SELECT a FROM fin.v_remota WITH NO DATA;
                CREATE MATERIALIZED VIEW fin.v_fundo AS SELECT id FROM fin.fonte;
                CREATE MATERIALIZED VIEW fin.v_meio AS SELECT id FROM fin.v_fundo;
                REFRESH MATERIALIZED VIEW fin.v_fundo WITH NO DATA;
                CREATE MATERIALIZED VIEW fin.v_lastval_sobre AS SELECT pg_catalog.lastval() AS n, (SELECT pg_catalog.count(*) FROM fin.v_meio) AS m WITH NO DATA;
                CREATE VIEW fin.v_comum AS SELECT id, nome FROM fin.fonte;
                CREATE RULE v_comum_insere AS ON INSERT TO fin.v_comum DO INSTEAD INSERT INTO fin.remota VALUES (NEW.nome);
                CREATE MATERIALIZED VIEW fin.v_sobre_comum AS SELECT id FROM fin.v_comum WITH NO DATA;
                RESET ROLE;
                """,
                cancelamento);
            await using var destino = await ConectarAsync(banco);
            await using var concessao = (await destino.Bloqueio.TentarAdquirirAsync(cancelamento))!;
            Assert.Equal(SituacaoVisao.Adiada, await destino.Finalizacao.AtualizarVisaoAsync(new("fin", "v_sobre_remota"), comDados: true, cancelamento));
            Assert.Equal(SituacaoVisao.Atualizada, await destino.Finalizacao.AtualizarVisaoAsync(new("fin", "v_sobre_remota"), comDados: false, cancelamento));
            var falha = await Assert.ThrowsAsync<IncognitoException>(() => destino.Finalizacao.AtualizarVisaoAsync(new("fin", "v_lastval_sobre"), comDados: true, cancelamento));
            Assert.Equal("INC3149", falha.Codigo);
            Assert.Null(falha.InnerException);
            Assert.Equal(SituacaoVisao.Atualizada, await destino.Finalizacao.AtualizarVisaoAsync(new("fin", "v_sobre_comum"), comDados: true, cancelamento));
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task A_view_que_chega_a_estrangeira_por_view_comum_por_particao_ou_por_heranca_e_recusada()
    {
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.CriarBancoDaFinalizacaoAsync(cancelamento);
        try
        {
            // Pelo catálogo, com ou sem dados: a v_via_comum lê uma view comum sobre a estrangeira; a v_via_particionada, uma
            // particionada com uma partição estrangeira; a v_via_heranca, a est_mae, que tem uma filha estrangeira.
            await servidor.ExecutarAsync(
                banco,
                """
                CREATE TABLE fin.part_remota (id integer, a text) PARTITION BY LIST (id);
                CREATE FOREIGN TABLE fin.part_remota_1 PARTITION OF fin.part_remota FOR VALUES IN (1) SERVER arquivos OPTIONS (filename '/dev/null');
                GRANT SELECT ON fin.part_remota TO incognito_dono;
                SET ROLE incognito_dono;
                CREATE VIEW fin.comum_remota AS SELECT a FROM fin.remota;
                CREATE MATERIALIZED VIEW fin.v_via_comum AS SELECT a FROM fin.comum_remota WITH NO DATA;
                CREATE MATERIALIZED VIEW fin.v_via_particionada AS SELECT a FROM fin.part_remota WITH NO DATA;
                CREATE MATERIALIZED VIEW fin.v_via_heranca AS SELECT pg_catalog.count(*) AS n FROM fin.est_mae WITH NO DATA;
                RESET ROLE;
                """,
                cancelamento);
            await using var destino = await ConectarAsync(banco);
            await using var concessao = (await destino.Bloqueio.TentarAdquirirAsync(cancelamento))!;
            foreach (var visao in new[] { "v_via_comum", "v_via_particionada", "v_via_heranca" })
            {
                foreach (var comDados in new[] { true, false })
                {
                    var falha = await Assert.ThrowsAsync<IncognitoException>(() => destino.Finalizacao.AtualizarVisaoAsync(new("fin", visao), comDados, cancelamento));
                    Assert.Equal((visao, comDados, "INC3157"), (visao, comDados, falha.Codigo));
                    Assert.Null(falha.InnerException);
                }
            }
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task Cada_recusa_das_estatisticas_tem_o_codigo_dela_e_a_particao_alheia_e_recusada()
    {
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.CriarBancoDaFinalizacaoAsync(cancelamento);
        try
        {
            // Já analisada: o estado não acusaria a partição pulada, e só a conferência da permissão a pega.
            await servidor.ExecutarAsync(banco, $"ANALYZE fin.est_parte_vazia; ALTER TABLE fin.est_parte_vazia OWNER TO {ServidorPostgreSql.Outro}", cancelamento);

            // O índice de expressão cuja função lê uma estrangeira: a análise a calcularia nas linhas da amostra, e só o servidor
            // a recusa. As estendidas só se calculam na análise: a conversão que falha pelo dado (que o servidor poria na
            // mensagem), a função com nome sem esquema no corpo e a que levanta uma exceção.
            await servidor.ExecutarAsync(
                banco,
                $$"""
                SET ROLE incognito_dono;
                SET search_path = fin, pg_catalog;
                CREATE FUNCTION fin.remota_imutavel(text) RETURNS bigint LANGUAGE sql IMMUTABLE AS 'SELECT pg_catalog.count(*) FROM fin.remota';
                CREATE TABLE fin.indice_remoto (a text) WITH (autovacuum_enabled = false);
                INSERT INTO fin.indice_remoto SELECT 'x' FROM pg_catalog.generate_series(1, 10) g;
                CREATE INDEX indice_remoto_expressao ON fin.indice_remoto (fin.remota_imutavel(a));
                CREATE FUNCTION fin.dobro(integer) RETURNS integer LANGUAGE sql IMMUTABLE AS 'SELECT $1 * 2';
                CREATE FUNCTION fin.dobro_sem_esquema(text) RETURNS integer LANGUAGE sql IMMUTABLE AS 'SELECT dobro(pg_catalog.length($1))';
                CREATE FUNCTION fin.falha_imutavel(text) RETURNS integer LANGUAGE plpgsql IMMUTABLE AS $f$BEGIN RAISE EXCEPTION '{{SentinelaDaFalha}}'; END$f$;
                CREATE TABLE fin.estendida_invalida (a text) WITH (autovacuum_enabled = false);
                CREATE TABLE fin.estendida_sem_esquema (a text) WITH (autovacuum_enabled = false);
                CREATE TABLE fin.estendida_que_falha (a text) WITH (autovacuum_enabled = false);
                INSERT INTO fin.estendida_invalida SELECT '{{SentinelaDaFalha}}' FROM pg_catalog.generate_series(1, 10) g;
                INSERT INTO fin.estendida_sem_esquema SELECT 'x' FROM pg_catalog.generate_series(1, 10) g;
                INSERT INTO fin.estendida_que_falha SELECT 'x' FROM pg_catalog.generate_series(1, 10) g;
                CREATE STATISTICS fin.estendida_invalida_e ON ((a)::integer) FROM fin.estendida_invalida;
                CREATE STATISTICS fin.estendida_sem_esquema_e ON (fin.dobro_sem_esquema(a)) FROM fin.estendida_sem_esquema;
                CREATE STATISTICS fin.estendida_que_falha_e ON (fin.falha_imutavel(a)) FROM fin.estendida_que_falha;
                RESET search_path;
                RESET ROLE;
                """,
                cancelamento);
            await using var destino = await ConectarAsync(banco);
            await using var concessao = (await destino.Bloqueio.TentarAdquirirAsync(cancelamento))!;
            (string Alvo, string Codigo)[] casos =
            [
                ("est_alheia", "INC3150"),
                ("est_particionada", "INC3150"),
                ("est_mae", "INC3159"),
                ("tabela_que_nao_existe", "INC3158"),
                ("seq_sobe", "INC3158"),
                ("indice_remoto", "INC3150"),
                ("estendida_invalida", "INC3150"),
                ("estendida_sem_esquema", "INC3148"),
                ("estendida_que_falha", "INC3153"),
            ];
            foreach (var (alvo, codigo) in casos)
            {
                var falha = await Assert.ThrowsAsync<IncognitoException>(() => destino.Finalizacao.AtualizarEstatisticasAsync(new("fin", alvo), cancelamento));
                Assert.Equal((alvo, codigo), (alvo, falha.Codigo));
                Assert.Null(falha.InnerException);
                Assert.DoesNotContain(SentinelaDaFalha, falha.Message, StringComparison.Ordinal);
            }
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task O_que_termina_vazio_sai_sem_linhas_e_sem_o_que_nao_se_refaz()
    {
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.CriarBancoDaFinalizacaoAsync(cancelamento);
        try
        {
            await servidor.ExecutarAsync(banco, "TRUNCATE fin.est_particionada, fin.est_comum", cancelamento);
            await using var destino = await ConectarAsync(banco);
            await using var concessao = (await destino.Bloqueio.TentarAdquirirAsync(cancelamento))!;

            // A particionada sem linha em nenhuma partição também terminou sem linhas.
            var particionada = await destino.Finalizacao.AtualizarEstatisticasAsync(new("fin", "est_particionada"), cancelamento);
            Assert.Equal(
                ["fin.est_parte_cheia", "fin.est_parte_vazia", "fin.est_particionada"],
                particionada.SemLinhas.Select(nome => nome.ToString()).Order(StringComparer.Ordinal));

            // A vazia não diz o que não se refaz: sem linha, nada se refaz, e o motor a trata pelo "sem linhas".
            var comum = await destino.Finalizacao.AtualizarEstatisticasAsync(new("fin", "est_comum"), cancelamento);
            Assert.Equal(["fin.est_comum"], comum.SemLinhas.Select(nome => nome.ToString()));
            Assert.Empty(comum.ColunasNaoRefeitas);
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task A_particionada_do_meio_com_as_folhas_vazias_tambem_sai_sem_linhas()
    {
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.CriarBancoDaFinalizacaoAsync(cancelamento);
        try
        {
            // A raiz tem uma particionada no meio, com duas folhas que tiveram o residual e ficaram vazias, e uma folha com linhas.
            await servidor.ExecutarAsync(
                banco,
                """
                SET ROLE incognito_dono;
                CREATE TABLE fin.sub_raiz (id integer, nome text) PARTITION BY RANGE (id);
                CREATE TABLE fin.sub_meio PARTITION OF fin.sub_raiz FOR VALUES FROM (0) TO (1000) PARTITION BY RANGE (id);
                CREATE TABLE fin.sub_folha_um PARTITION OF fin.sub_meio FOR VALUES FROM (0) TO (500) WITH (autovacuum_enabled = false);
                CREATE TABLE fin.sub_folha_dois PARTITION OF fin.sub_meio FOR VALUES FROM (500) TO (1000) WITH (autovacuum_enabled = false);
                CREATE TABLE fin.sub_folha_tres PARTITION OF fin.sub_raiz FOR VALUES FROM (1000) TO (2000) WITH (autovacuum_enabled = false);
                INSERT INTO fin.sub_raiz SELECT g, 'residual7c2d9e' FROM pg_catalog.generate_series(0, 999) g;
                INSERT INTO fin.sub_raiz SELECT g, 'x' FROM pg_catalog.generate_series(1000, 1099) g;
                ANALYZE fin.sub_raiz;
                TRUNCATE fin.sub_meio;
                RESET ROLE;
                """,
                cancelamento);
            await using var destino = await ConectarAsync(banco);
            await using var concessao = (await destino.Bloqueio.TentarAdquirirAsync(cancelamento))!;
            var atualizadas = await destino.Finalizacao.AtualizarEstatisticasAsync(new("fin", "sub_raiz"), cancelamento);

            Assert.Equal(
                ["fin.sub_folha_dois", "fin.sub_folha_um", "fin.sub_meio"],
                atualizadas.SemLinhas.Select(nome => nome.ToString()).Order(StringComparer.Ordinal));

            // A razão: a análise da raiz não grava nada na do meio, que fica com o que tinha (no 18, a limpeza antes a esvazia).
            Assert.Equal(servidor.Versao < 180000, (await LerEstatisticasAsync(banco, "sub_meio")).Contains(Residual, StringComparison.Ordinal));
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task A_estendida_e_o_indice_com_o_mesmo_nome_saem_uma_vez_na_lista()
    {
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.CriarBancoDaFinalizacaoAsync(cancelamento);
        try
        {
            // A estendida e o índice vivem em catálogos diferentes: o mesmo nome no mesmo esquema é permitido. Os dois de alvo zero.
            await servidor.ExecutarAsync(
                banco,
                """
                SET ROLE incognito_dono;
                CREATE TABLE fin.homonimos (a text, b text) WITH (autovacuum_enabled = false);
                INSERT INTO fin.homonimos SELECT 'x' || g, 'y' || g FROM pg_catalog.generate_series(1, 50) g;
                CREATE STATISTICS fin.homonimo ON a, b FROM fin.homonimos;
                CREATE INDEX homonimo ON fin.homonimos (pg_catalog.lower(a));
                ANALYZE fin.homonimos;
                ALTER STATISTICS fin.homonimo SET STATISTICS 0;
                ALTER INDEX fin.homonimo ALTER COLUMN 1 SET STATISTICS 0;
                RESET ROLE;
                """,
                cancelamento);
            await using var destino = await ConectarAsync(banco);
            await using var concessao = (await destino.Bloqueio.TentarAdquirirAsync(cancelamento))!;

            // No 18 o índice foi limpo e só a estendida entra; antes, entram os dois, com o nome uma vez.
            var atualizadas = await destino.Finalizacao.AtualizarEstatisticasAsync(new("fin", "homonimos"), cancelamento);

            Assert.Equal(["fin.homonimo"], atualizadas.ObjetosNaoRefeitos.Select(nome => nome.ToString()));
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task O_indice_de_expressao_parcial_sem_linha_no_predicado_nao_e_refeito_e_sai_na_lista()
    {
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.CriarBancoDaFinalizacaoAsync(cancelamento);
        try
        {
            // O parcial guarda o residual de quando tinha linhas no predicado; agora nenhuma o satisfaz. O total é refeito.
            await servidor.ExecutarAsync(
                banco,
                """
                SET ROLE incognito_dono;
                CREATE TABLE fin.parcial (a text, b integer) WITH (autovacuum_enabled = false);
                INSERT INTO fin.parcial SELECT 'residual7c2d9e', 1 FROM pg_catalog.generate_series(1, 100) g;
                CREATE INDEX parcial_expressao ON fin.parcial (pg_catalog.lower(a)) WHERE b = 1;
                CREATE INDEX parcial_total ON fin.parcial (pg_catalog.lower(a));
                ANALYZE fin.parcial;
                UPDATE fin.parcial SET a = 'novo', b = 2;
                RESET ROLE;
                """,
                cancelamento);
            await using var destino = await ConectarAsync(banco);
            await using var concessao = (await destino.Bloqueio.TentarAdquirirAsync(cancelamento))!;
            var atualizadas = await destino.Finalizacao.AtualizarEstatisticasAsync(new("fin", "parcial"), cancelamento);

            // No 18 a limpeza antes o deixa sem nada, e ele não entra na lista; antes do 18, guarda o residual e entra.
            var limpa = servidor.Versao >= 180000;
            string[] esperados = limpa ? [] : ["fin.parcial_expressao"];
            Assert.Equal(esperados, atualizadas.ObjetosNaoRefeitos.Select(nome => nome.ToString()));
            Assert.Equal(!limpa, (await LerEstatisticasAsync(banco, "parcial_expressao")).Contains(Residual, StringComparison.Ordinal));
            Assert.DoesNotContain(Residual, await LerEstatisticasAsync(banco, "parcial_total"), StringComparison.Ordinal);
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task O_indice_de_expressao_da_particionada_so_guarda_estatistica_nas_particoes_e_nao_sai_na_lista()
    {
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.CriarBancoDaFinalizacaoAsync(cancelamento);
        try
        {
            // O índice da raiz nunca guarda estatística (o reltuples dele fica 0); o de cada partição guarda, e a análise o refaz.
            await servidor.ExecutarAsync(
                banco,
                """
                SET ROLE incognito_dono;
                CREATE TABLE fin.part_expressao (id integer, nome text) PARTITION BY RANGE (id);
                CREATE TABLE fin.part_expressao_1 PARTITION OF fin.part_expressao FOR VALUES FROM (0) TO (1000) WITH (autovacuum_enabled = false);
                INSERT INTO fin.part_expressao SELECT g, 'residual7c2d9e' FROM pg_catalog.generate_series(1, 100) g;
                CREATE INDEX part_expressao_lower ON fin.part_expressao (pg_catalog.lower(nome));
                ANALYZE fin.part_expressao;
                UPDATE fin.part_expressao SET nome = 'novo';
                RESET ROLE;
                """,
                cancelamento);
            await using var destino = await ConectarAsync(banco);
            await using var concessao = (await destino.Bloqueio.TentarAdquirirAsync(cancelamento))!;
            var atualizadas = await destino.Finalizacao.AtualizarEstatisticasAsync(new("fin", "part_expressao"), cancelamento);
            Assert.Empty(atualizadas.ObjetosNaoRefeitos);
            Assert.Empty(atualizadas.SemLinhas);
            var daParticao = await LerEstatisticasAsync(banco, "part_expressao_1_lower_idx");
            Assert.DoesNotContain(Residual, daParticao, StringComparison.Ordinal);
            Assert.Contains("novo", daParticao, StringComparison.Ordinal);

            // No 18, as duas limpezas passam pelo índice da raiz sem falhar.
            if (servidor.Versao >= 180000)
            {
                Assert.Empty(await destino.Finalizacao.LimparEstatisticasAsync(new("fin", "part_expressao"), AlcanceLimpeza.SoONaoRefeito, cancelamento));
                Assert.Contains("novo", await LerEstatisticasAsync(banco, "part_expressao_1_lower_idx"), StringComparison.Ordinal);
                Assert.Empty(await destino.Finalizacao.LimparEstatisticasAsync(new("fin", "part_expressao"), AlcanceLimpeza.Tudo, cancelamento));
                Assert.Equal("", await LerEstatisticasAsync(banco, "part_expressao_1_lower_idx"));
            }
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task No_18_a_limpeza_do_que_nao_se_refaz_alcanca_o_indice_parcial_sem_linha_no_predicado()
    {
        Assert.SkipWhen(servidor.Versao < 180000, "Antes do 18, o banco não limpa estatísticas.");
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.CriarBancoDaFinalizacaoAsync(cancelamento);
        try
        {
            // Analisado de novo depois que nenhuma linha satisfaz o predicado: o parcial fica com reltuples 0 e com o residual.
            await servidor.ExecutarAsync(
                banco,
                """
                SET ROLE incognito_dono;
                CREATE TABLE fin.parcial (a text, b integer) WITH (autovacuum_enabled = false);
                INSERT INTO fin.parcial SELECT 'residual7c2d9e', 1 FROM pg_catalog.generate_series(1, 100) g;
                CREATE INDEX parcial_expressao ON fin.parcial (pg_catalog.lower(a)) WHERE b = 1;
                CREATE INDEX parcial_total ON fin.parcial (pg_catalog.lower(a));
                ANALYZE fin.parcial;
                UPDATE fin.parcial SET a = 'novo', b = 2;
                ANALYZE fin.parcial;
                RESET ROLE;
                """,
                cancelamento);
            Assert.Contains(Residual, await LerEstatisticasAsync(banco, "parcial_expressao"), StringComparison.Ordinal);
            await using var destino = await ConectarAsync(banco);
            await using var concessao = (await destino.Bloqueio.TentarAdquirirAsync(cancelamento))!;
            Assert.Empty(await destino.Finalizacao.LimparEstatisticasAsync(new("fin", "parcial"), AlcanceLimpeza.SoONaoRefeito, cancelamento));
            Assert.Equal("", await LerEstatisticasAsync(banco, "parcial_expressao"));
            Assert.Contains("novo", await LerEstatisticasAsync(banco, "parcial_total"), StringComparison.Ordinal);
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task O_cancelamento_no_meio_sai_como_cancelamento_novo_sem_a_excecao_do_banco()
    {
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.CriarBancoDaFinalizacaoAsync(cancelamento);
        try
        {
            await using var destino = await ConectarAsync(banco);
            await using var concessao = (await destino.Bloqueio.TentarAdquirirAsync(cancelamento))!;
            (string Segurar, Func<CancellationToken, Task> Operacao)[] casos =
            [
                ("LOCK TABLE fin.est_comum IN ACCESS EXCLUSIVE MODE", token => destino.Finalizacao.AtualizarEstatisticasAsync(new("fin", "est_comum"), token)),
                ("SELECT FROM fin.v_base LIMIT 0", token => destino.Finalizacao.AtualizarVisaoAsync(new("fin", "v_base"), comDados: true, token)),
            ];
            foreach (var (segurar, operacao) in casos)
            {
                await using var outra = await servidor.AbrirComoAdministradorAsync(banco, cancelamento);
                await using (var comando = new Npgsql.NpgsqlCommand("BEGIN; " + segurar, outra))
                {
                    await comando.ExecuteNonQueryAsync(cancelamento);
                }

                // O servidor cancela o comando que espera, e a falha dele (com o texto e o contexto) nunca sai junto.
                using var parar = CancellationTokenSource.CreateLinkedTokenSource(cancelamento);
                parar.CancelAfter(TimeSpan.FromSeconds(1));
                var cancelada = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operacao(parar.Token));
                Assert.Equal((segurar, (string?)null), (segurar, cancelada.InnerException?.GetType().Name));
                await using var soltar = new Npgsql.NpgsqlCommand("ROLLBACK", outra);
                await soltar.ExecuteNonQueryAsync(cancelamento);
            }
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task O_tempo_limite_de_transacao_do_login_nao_derruba_a_finalizacao()
    {
        Assert.SkipWhen(servidor.Versao < 170000, "O transaction_timeout existe do 17 em diante.");
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.CriarBancoDaFinalizacaoAsync(cancelamento);
        try
        {
            // Posto no login, só neste banco: sem o zero na conexão de controle, mataria a sessão (e o bloqueio) no meio da espera.
            await servidor.ExecutarAsync(banco, $"ALTER ROLE {ServidorPostgreSql.Dono} IN DATABASE \"{banco}\" SET transaction_timeout = '1s'", cancelamento);
            await using var destino = await ConectarAsync(banco);
            await using var concessao = (await destino.Bloqueio.TentarAdquirirAsync(cancelamento))!;
            await using var outra = await servidor.AbrirComoAdministradorAsync(banco, cancelamento);
            await using (var comando = new Npgsql.NpgsqlCommand("BEGIN; LOCK TABLE fin.est_comum IN ACCESS EXCLUSIVE MODE", outra))
            {
                await comando.ExecuteNonQueryAsync(cancelamento);
            }

            var falha = await Assert.ThrowsAsync<IncognitoException>(() => destino.Finalizacao.AtualizarEstatisticasAsync(new("fin", "est_comum"), cancelamento));
            Assert.Equal("INC3152", falha.Codigo);
            await using (var soltar = new Npgsql.NpgsqlCommand("ROLLBACK", outra))
            {
                await soltar.ExecuteNonQueryAsync(cancelamento);
            }

            Assert.Empty((await destino.Finalizacao.AtualizarEstatisticasAsync(new("fin", "est_nunca"), cancelamento)).SemLinhas);
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task No_18_a_mae_de_heranca_e_analisada_sem_descer_as_herdeiras()
    {
        Assert.SkipWhen(servidor.Versao < 180000, "Antes do 18, o ANALYZE da mãe não desce às herdeiras, e não há ONLY.");
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.CriarBancoDaFinalizacaoAsync(cancelamento);
        try
        {
            await servidor.ExecutarAsync(
                banco,
                $"SET ROLE {ServidorPostgreSql.Dono}; CREATE TABLE fin.mae (a integer); CREATE TABLE fin.herdeira () INHERITS (fin.mae); INSERT INTO fin.mae VALUES (1); INSERT INTO fin.herdeira VALUES (2); RESET ROLE",
                cancelamento);
            await using var destino = await ConectarAsync(banco);
            await using var concessao = (await destino.Bloqueio.TentarAdquirirAsync(cancelamento))!;

            await destino.Finalizacao.AtualizarEstatisticasAsync(new("fin", "mae"), cancelamento);

            await using var conexao = await servidor.AbrirComoAdministradorAsync(banco, cancelamento);
            await using var comando = new Npgsql.NpgsqlCommand("SELECT c.reltuples < 0 FROM pg_catalog.pg_class c WHERE c.oid = 'fin.herdeira'::pg_catalog.regclass", conexao);
            Assert.Equal(true, await comando.ExecuteScalarAsync(cancelamento));
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task O_objeto_grande_alheio_sai_com_o_codigo_e_com_os_privilegios_antigos_tudo_e_apagado()
    {
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.CriarBancoDaFinalizacaoAsync(cancelamento);
        try
        {
            await servidor.ExecutarAsync(banco, $"SET ROLE {ServidorPostgreSql.Outro}; SELECT pg_catalog.lo_create(0) FROM pg_catalog.generate_series(1, 2); RESET ROLE", cancelamento);
            await using (var destino = await ConectarAsync(banco))
            await using (var concessao = (await destino.Bloqueio.TentarAdquirirAsync(cancelamento))!)
            {
                var sobra = await Assert.ThrowsAsync<IncognitoException>(() => destino.Finalizacao.ApagarObjetosGrandesAsync(null, cancelamento));
                Assert.Equal("INC3146", sobra.Codigo);
                Assert.Null(sobra.InnerException);
            }

            // Com o lo_compat_privileges, o servidor deixa qualquer um apagar: o filtro de dono sai, e não sobra nenhum.
            await servidor.ExecutarAsync("postgres", $"ALTER DATABASE {banco} SET lo_compat_privileges = on", cancelamento);
            await using (var destino = await ConectarAsync(banco))
            await using (var concessao = (await destino.Bloqueio.TentarAdquirirAsync(cancelamento))!)
            {
                var lote = await destino.Finalizacao.ApagarObjetosGrandesAsync(null, cancelamento);
                Assert.Equal(2, lote.Apagados);
                var fim = await destino.Finalizacao.ApagarObjetosGrandesAsync(lote.Ultimo, cancelamento);
                Assert.Equal((0, (long?)null), (fim.Apagados, fim.Ultimo));
            }
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task A_sequence_segurada_por_outra_sessao_falha_no_tempo_e_fica_como_estava()
    {
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.CriarBancoDaFinalizacaoAsync(cancelamento);
        try
        {
            await using var destino = await _provedor.ConectarDestinoAsync(new SegredoConexao(servidor.StringDeConexao(banco, ServidorPostgreSql.Dono, servidor.SenhaDono)), cancelamento);
            await using var concessao = (await destino.Bloqueio.TentarAdquirirAsync(cancelamento))!;
            // A sequence não aceita LOCK TABLE: o ALTER SEQUENCE aberto trava o setval.
            await using var outra = await servidor.AbrirComoAdministradorAsync(banco, cancelamento);
            await using (var segurar = new Npgsql.NpgsqlCommand("BEGIN; ALTER SEQUENCE fin.seq_sobe CACHE 1", outra))
            {
                await segurar.ExecuteNonQueryAsync(cancelamento);
            }

            var inicio = TimeProvider.System.GetTimestamp();
            var falha = await Assert.ThrowsAsync<IncognitoException>(() => destino.Finalizacao.AjustarSequenceAsync(new("fin", "seq_sobe"), 900, chamada: true, podeBaixar: false, cancelamento));
            var decorrido = TimeProvider.System.GetElapsedTime(inicio);

            Assert.Equal("INC3152", falha.Codigo);
            Assert.InRange(decorrido, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(30));
            await using (var soltar = new Npgsql.NpgsqlCommand("ROLLBACK", outra))
            {
                await soltar.ExecuteNonQueryAsync(cancelamento);
            }

            Assert.True(await destino.Finalizacao.AjustarSequenceAsync(new("fin", "seq_sobe"), 900, chamada: true, podeBaixar: false, cancelamento));
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task A_limpeza_existe_do_18_em_diante_e_antes_e_recusada()
    {
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.CriarBancoDaFinalizacaoAsync(cancelamento);
        try
        {
            await using var destino = await ConectarAsync(banco);
            await using var concessao = (await destino.Bloqueio.TentarAdquirirAsync(cancelamento))!;
            Assert.Equal(servidor.Versao >= 180000, destino.Finalizacao.LimpaEstatisticas);
            if (servidor.Versao < 180000)
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => destino.Finalizacao.LimparEstatisticasAsync(new("fin", "est_vazia"), AlcanceLimpeza.Tudo, cancelamento));
                Assert.Contains(Residual, await LerEstatisticasAsync(banco, "est_vazia"), StringComparison.Ordinal);
            }
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task No_18_cada_recusa_da_limpeza_tem_o_codigo_dela_e_a_particao_alheia_e_recusada()
    {
        Assert.SkipWhen(servidor.Versao < 180000, "Antes do 18, o banco não limpa estatísticas.");
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.CriarBancoDaFinalizacaoAsync(cancelamento);
        try
        {
            await servidor.ExecutarAsync(banco, $"ALTER TABLE fin.est_parte_vazia OWNER TO {ServidorPostgreSql.Outro}", cancelamento);
            await using var destino = await ConectarAsync(banco);
            await using var concessao = (await destino.Bloqueio.TentarAdquirirAsync(cancelamento))!;
            (string Alvo, string Codigo)[] casos =
            [
                ("est_alheia", "INC3151"),
                ("est_particionada", "INC3151"),
                ("est_mae", "INC3159"),
                ("tabela_que_nao_existe", "INC3158"),
                ("seq_sobe", "INC3158"),
            ];
            foreach (var (alvo, codigo) in casos)
            {
                foreach (var alcance in new[] { AlcanceLimpeza.Tudo, AlcanceLimpeza.SoONaoRefeito })
                {
                    var falha = await Assert.ThrowsAsync<IncognitoException>(() => destino.Finalizacao.LimparEstatisticasAsync(new("fin", alvo), alcance, cancelamento));
                    Assert.Equal((alvo, alcance, codigo), (alvo, alcance, falha.Codigo));
                    Assert.Null(falha.InnerException);
                }
            }

            // A recusa vem antes de tudo: a partição alheia ficou como estava.
            Assert.Contains(Residual, await LerEstatisticasAsync(banco, "est_parte_vazia"), StringComparison.Ordinal);
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task No_18_a_estendida_que_nao_se_recria_volta_na_lista_e_fica_como_estava()
    {
        Assert.SkipWhen(servidor.Versao < 180000, "Antes do 18, o banco não limpa estatísticas.");
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.CriarBancoDaFinalizacaoAsync(cancelamento);
        try
        {
            // Uma com comentário (que a recriação perderia) e uma de outro dono (que a recriação trocaria).
            await servidor.ExecutarAsync(
                banco,
                $"COMMENT ON STATISTICS fin.est_vazia_colunas IS 'comentario de teste'; CREATE STATISTICS fin.est_vazia_alheia (ndistinct) ON a, b FROM fin.est_vazia; ALTER STATISTICS fin.est_vazia_alheia OWNER TO {ServidorPostgreSql.Outro}",
                cancelamento);
            await using var destino = await ConectarAsync(banco);
            await using var concessao = (await destino.Bloqueio.TentarAdquirirAsync(cancelamento))!;

            var naoLimpas = await destino.Finalizacao.LimparEstatisticasAsync(new("fin", "est_vazia"), AlcanceLimpeza.Tudo, cancelamento);

            Assert.Equal(
                ["fin.est_vazia_alheia", "fin.est_vazia_colunas", "fin.est_vazia_expressao"],
                naoLimpas.Select(nome => nome.ToString()).Order(StringComparer.Ordinal));
            Assert.Contains(Residual, await LerEstatisticasAsync(banco, "est_vazia_colunas"), StringComparison.Ordinal);
            Assert.Equal(
                "comentario de teste",
                await servidor.ConsultarAsync(banco, "SELECT pg_catalog.obj_description(s.oid, 'pg_statistic_ext') FROM pg_catalog.pg_statistic_ext s WHERE s.stxname = 'est_vazia_colunas'", cancelamento));
            Assert.DoesNotContain(Residual, await LerEstatisticasAsync(banco, "est_vazia"), StringComparison.Ordinal);
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task No_18_a_limpeza_de_tudo_alcanca_cada_particao_e_a_visao_nao_populada()
    {
        Assert.SkipWhen(servidor.Versao < 180000, "Antes do 18, o banco não limpa estatísticas.");
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.CriarBancoDaFinalizacaoAsync(cancelamento);
        try
        {
            await servidor.ExecutarAsync(banco, "ANALYZE fin.v_base", cancelamento);
            await using var destino = await ConectarAsync(banco);
            await using var concessao = (await destino.Bloqueio.TentarAdquirirAsync(cancelamento))!;
            Assert.Contains(Residual, await LerEstatisticasAsync(banco, "est_parte_vazia"), StringComparison.Ordinal);
            Assert.Contains(Residual, await LerEstatisticasAsync(banco, "est_particionada"), StringComparison.Ordinal);
            Assert.Contains("SentinelaVisao7f3a", await LerEstatisticasAsync(banco, "v_base"), StringComparison.Ordinal);

            Assert.Empty(await destino.Finalizacao.LimparEstatisticasAsync(new("fin", "est_particionada"), AlcanceLimpeza.Tudo, cancelamento));
            Assert.Equal(SituacaoVisao.Atualizada, await destino.Finalizacao.AtualizarVisaoAsync(new("fin", "v_base"), comDados: false, cancelamento));
            Assert.Empty(await destino.Finalizacao.LimparEstatisticasAsync(new("fin", "v_base"), AlcanceLimpeza.Tudo, cancelamento));

            Assert.Equal("", await LerEstatisticasAsync(banco, "est_parte_vazia"));
            Assert.Equal("", await LerEstatisticasAsync(banco, "est_particionada"));
            Assert.Equal("", await LerEstatisticasAsync(banco, "v_base"));
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task O_fim_dos_large_objects_limpa_a_estatistica_deles_no_18_quando_o_login_e_dono_do_banco()
    {
        var cancelamento = TestContext.Current.CancellationToken;
        var doDono = await servidor.CriarVazioAsync("objetos", ServidorPostgreSql.Dono, cancelamento);
        var deOutro = await servidor.CriarBancoDaFinalizacaoAsync(cancelamento);
        try
        {
            foreach (var (banco, limpa) in new[] { (doDono, servidor.Versao >= 180000), (deOutro, false) })
            {
                await servidor.ExecutarAsync(
                    banco,
                    $"SET ROLE {ServidorPostgreSql.Dono}; SELECT pg_catalog.lo_from_bytea(0, pg_catalog.convert_to('SentinelaLo4e9b' || g, 'UTF8')) FROM pg_catalog.generate_series(1, 30) g; RESET ROLE; ANALYZE pg_catalog.pg_largeobject",
                    cancelamento);
                Assert.True(await ContarEstatisticasDosObjetosGrandesAsync(banco) > 0, $"{banco}: sem estatística antes: o teste não provaria nada.");

                await using var destino = await ConectarAsync(banco);
                await using var concessao = (await destino.Bloqueio.TentarAdquirirAsync(cancelamento))!;
                LoteApagado lote;
                long? depoisDe = null;
                do
                {
                    lote = await destino.Finalizacao.ApagarObjetosGrandesAsync(depoisDe, cancelamento);
                    depoisDe = lote.Ultimo;
                }
                while (depoisDe is not null);

                // O lote do fim diz o mesmo que o catálogo: o motor avisa quando a estatística ficou.
                Assert.Equal((banco, limpa, limpa), (banco, await ContarEstatisticasDosObjetosGrandesAsync(banco) == 0, lote.EstatisticaLimpa));
            }
        }
        finally
        {
            await servidor.ApagarAsync(doDono);
            await servidor.ApagarAsync(deOutro);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task A_existencia_de_estatisticas_e_nula_onde_o_login_nao_ve_tudo_e_recusa_o_que_nao_e_tabela()
    {
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.CriarBancoDaFinalizacaoAsync(cancelamento);
        try
        {
            // Todas de outro dono, com SELECT para o login: o que ele vê decide.
            var outro = ServidorPostgreSql.Outro;
            var dono = ServidorPostgreSql.Dono;
            await servidor.ExecutarAsync(
                banco,
                $"""
                CREATE TABLE fin.vista (a text); INSERT INTO fin.vista VALUES ('x'); ANALYZE fin.vista;
                CREATE TABLE fin.vista_sem (a text);
                CREATE TABLE fin.com_indice (a text); CREATE INDEX com_indice_minusculo ON fin.com_indice (pg_catalog.lower(a));
                CREATE TABLE fin.com_estendida (a text, b text); CREATE STATISTICS fin.com_estendida_ab ON a, b FROM fin.com_estendida;
                CREATE TABLE fin.coluna_oculta (a text, b text);
                CREATE TABLE fin.por_linha (a text); ALTER TABLE fin.por_linha ENABLE ROW LEVEL SECURITY;
                ALTER TABLE fin.vista OWNER TO {outro}; ALTER TABLE fin.vista_sem OWNER TO {outro}; ALTER TABLE fin.com_indice OWNER TO {outro};
                ALTER TABLE fin.com_estendida OWNER TO {outro}; ALTER TABLE fin.coluna_oculta OWNER TO {outro}; ALTER TABLE fin.por_linha OWNER TO {outro};
                GRANT SELECT ON fin.vista, fin.vista_sem, fin.com_indice, fin.com_estendida, fin.por_linha TO {dono};
                GRANT SELECT (a) ON fin.coluna_oculta TO {dono};
                CREATE TABLE fin.so_indice (a text); ALTER TABLE fin.so_indice ALTER COLUMN a SET STATISTICS 0; CREATE INDEX so_indice_minusculo ON fin.so_indice (pg_catalog.lower(a));
                INSERT INTO fin.so_indice SELECT 'x' || g FROM pg_catalog.generate_series(1, 50) g; ANALYZE fin.so_indice; ALTER TABLE fin.so_indice OWNER TO {dono};
                CREATE TABLE fin.so_expressao_nunca (a text) WITH (autovacuum_enabled = false); INSERT INTO fin.so_expressao_nunca VALUES ('x');
                CREATE STATISTICS fin.so_expressao_nunca_e ON (pg_catalog.lower(a)) FROM fin.so_expressao_nunca; ALTER TABLE fin.so_expressao_nunca OWNER TO {dono};
                CREATE TABLE fin.so_estendida (a text) WITH (autovacuum_enabled = false);
                CREATE STATISTICS fin.so_estendida_e ON (pg_catalog.lower(a)) FROM fin.so_estendida;
                INSERT INTO fin.so_estendida SELECT 'x' || g FROM pg_catalog.generate_series(1, 50) g; ANALYZE fin.so_estendida; ALTER TABLE fin.so_estendida OWNER TO {dono};
                DELETE FROM pg_catalog.pg_statistic WHERE starelid = 'fin.so_estendida'::pg_catalog.regclass;
                CREATE TABLE fin.raiz_nunca (id integer) PARTITION BY RANGE (id);
                CREATE TABLE fin.raiz_nunca_parte PARTITION OF fin.raiz_nunca FOR VALUES FROM (0) TO (100) WITH (autovacuum_enabled = false);
                INSERT INTO fin.raiz_nunca SELECT g FROM pg_catalog.generate_series(1, 50) g; ANALYZE fin.raiz_nunca_parte;
                ALTER TABLE fin.raiz_nunca OWNER TO {dono}; ALTER TABLE fin.raiz_nunca_parte OWNER TO {dono};
                """,
                cancelamento);
            await using var destino = await ConectarAsync(banco);
            (string Tabela, bool? Esperada)[] casos =
            [
                ("vista", true),
                ("vista_sem", false),
                ("com_indice", null),
                ("com_estendida", null),
                ("coluna_oculta", null),
                ("por_linha", null),
                ("v_base", false),
                ("so_indice", true),

                // A estendida com expressão nunca analisada não guarda nada (a view das expressões mostra a linha mesmo assim);
                // a analisada, depois de apagada a estatística das colunas, é a única que guarda.
                ("so_expressao_nunca", false),
                ("so_estendida", true),

                // A raiz particionada guarda a estatística da árvore só depois de analisada ela mesma: a da partição é da partição.
                ("est_particionada", true),
                ("raiz_nunca", false),
                ("raiz_nunca_parte", true),
            ];
            foreach (var (tabela, esperada) in casos)
            {
                Assert.Equal((tabela, esperada), (tabela, await destino.Dados.TemEstatisticasAsync(new("fin", tabela), cancelamento)));
            }

            foreach (var tabela in new[] { "tabela_que_nao_existe", "seq_sobe", "remota" })
            {
                var recusa = await Assert.ThrowsAsync<DialetoRecusouException>(() => destino.Dados.TemEstatisticasAsync(new("fin", tabela), cancelamento));
                Assert.Equal((tabela, "INC3111"), (tabela, recusa.Codigo));
            }
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task A_tabela_e_a_visao_seguradas_por_outra_sessao_falham_no_tempo_com_o_codigo()
    {
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.CriarBancoDaFinalizacaoAsync(cancelamento);
        try
        {
            await using var destino = await ConectarAsync(banco);
            await using var concessao = (await destino.Bloqueio.TentarAdquirirAsync(cancelamento))!;
            (string Segurar, Func<Task> Operacao)[] casos =
            [
                ("LOCK TABLE fin.est_comum IN ACCESS EXCLUSIVE MODE", () => destino.Finalizacao.AtualizarEstatisticasAsync(new("fin", "est_comum"), cancelamento)),

                // O LOCK não aceita materialized view: a leitura aberta prende o REFRESH.
                ("SELECT FROM fin.v_base LIMIT 0", () => destino.Finalizacao.AtualizarVisaoAsync(new("fin", "v_base"), comDados: true, cancelamento)),
            ];
            foreach (var (segurar, operacao) in casos)
            {
                await using var outra = await servidor.AbrirComoAdministradorAsync(banco, cancelamento);
                await using (var comando = new Npgsql.NpgsqlCommand("BEGIN; " + segurar, outra))
                {
                    await comando.ExecuteNonQueryAsync(cancelamento);
                }

                var inicio = TimeProvider.System.GetTimestamp();
                var falha = await Assert.ThrowsAsync<IncognitoException>(operacao);
                var decorrido = TimeProvider.System.GetElapsedTime(inicio);

                Assert.Equal((segurar, "INC3152"), (segurar, falha.Codigo));
                Assert.Null(falha.InnerException);
                Assert.InRange(decorrido, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(30));
                await using var soltar = new Npgsql.NpgsqlCommand("ROLLBACK", outra);
                await soltar.ExecuteNonQueryAsync(cancelamento);
            }

            Assert.Equal(SituacaoVisao.Atualizada, await destino.Finalizacao.AtualizarVisaoAsync(new("fin", "v_base"), comDados: true, cancelamento));
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    private async Task<long> ContarEstatisticasDosObjetosGrandesAsync(string banco) =>
        (long)(await servidor.ConsultarAsync(
            banco,
            "SELECT pg_catalog.count(*) FROM pg_catalog.pg_stats s WHERE s.schemaname = 'pg_catalog' AND s.tablename = 'pg_largeobject'",
            TestContext.Current.CancellationToken))!;

    // O conteúdo das estatísticas de uma relação do esquema fin (as próprias e as herdadas) ou de uma estendida, lido como
    // administrador.
    private async Task<string> LerEstatisticasAsync(string banco, string objeto) =>
        (string)(await servidor.ConsultarAsync(
            banco,
            $"""
            SELECT coalesce(pg_catalog.string_agg(t.texto, ' | '), '')
            FROM (SELECT coalesce(s.most_common_vals::text, '') || ' ' || coalesce(s.histogram_bounds::text, '') AS texto
                  FROM pg_catalog.pg_stats s WHERE s.schemaname = 'fin' AND s.tablename = '{objeto}'
                  UNION ALL
                  SELECT coalesce(e.most_common_vals::text, '') FROM pg_catalog.pg_stats_ext e WHERE e.statistics_schemaname = 'fin' AND e.statistics_name = '{objeto}') t
            """,
            TestContext.Current.CancellationToken))!;
}
