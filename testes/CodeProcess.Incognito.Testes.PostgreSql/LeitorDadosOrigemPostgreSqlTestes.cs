using CodeProcess.Incognito.Dialetos;
using CodeProcess.Incognito.Dialetos.PostgreSql;
using CodeProcess.Incognito.Testes.Conformidade;

namespace CodeProcess.Incognito.Testes.PostgreSql;

/// <summary>
/// O que a leitura do maior valor do PostgreSQL faz além do que a suíte confere: a segurança por linha faz a leitura falhar,
/// nunca devolver o maior das linhas visíveis; a particionada com partição estrangeira é recusada; e o domínio sobre um
/// inteiro conta como inteiro. E o que a leitura do valor atual das sequences faz: cada recusa com o código dela, e o que muda
/// entre a conferência e a leitura nunca sai com um valor.
/// </summary>
/// <param name="servidor">O servidor (fixture de assembly).</param>
public sealed class LeitorDadosOrigemPostgreSqlTestes(ServidorPostgreSql servidor)
{
    private readonly ProvedorPostgreSql _provedor = new();

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task A_seguranca_por_linha_faz_a_leitura_falhar_e_nunca_filtrar()
    {
        // O leitor da origem só vê a linha de 5: a de 907 fica escondida pela política. Filtrada, a leitura daria 5 e o N
        // sairia pequeno demais; com row_security desligada, o servidor recusa a consulta.
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.ClonarModeloAsync(cancelamento);
        try
        {
            await servidor.ExecutarAsync(banco, "INSERT INTO loja.segredos (id, conteudo) VALUES (5, 'visivel'), (907, 'zqSENTINELAqz');", cancelamento);
            await using var origem = await _provedor.ConectarOrigemAsync(
                new SegredoConexao(servidor.StringDeConexao(banco, ServidorPostgreSql.Leitor, servidor.SenhaLeitor)), cancelamento);

            var excecao = await Record.ExceptionAsync(() => origem.Dados.LerMaiorValorAsync(new ReferenciaColuna(new NomeObjeto("loja", "segredos"), "id"), cancelamento));

            Assert.NotNull(excecao);
            Assert.DoesNotContain("907", excecao.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task O_maior_valor_nunca_chega_a_uma_particao_estrangeira_em_qualquer_nivel()
    {
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.ClonarModeloAsync(cancelamento);
        try
        {
            await servidor.ExecutarAsync(
                banco,
                "CREATE TABLE loja.arvore (id bigint) PARTITION BY RANGE (id); CREATE TABLE loja.arvore_a PARTITION OF loja.arvore FOR VALUES FROM (0) TO (100); "
                + "CREATE TABLE loja.arvore_b PARTITION OF loja.arvore FOR VALUES FROM (100) TO (1000) PARTITION BY RANGE (id); INSERT INTO loja.arvore VALUES (7); "
                + "GRANT SELECT ON loja.arvore TO incognito_leitor;",
                cancelamento);
            await using var origem = await _provedor.ConectarOrigemAsync(
                new SegredoConexao(servidor.StringDeConexao(banco, ServidorPostgreSql.Leitor, servidor.SenhaLeitor)), cancelamento);
            var coluna = new ReferenciaColuna(new NomeObjeto("loja", "arvore"), "id");
            Assert.Equal(7L, await origem.Dados.LerMaiorValorAsync(coluna, cancelamento));

            await servidor.ExecutarAsync(banco, "CREATE FOREIGN TABLE loja.arvore_longe PARTITION OF loja.arvore_b FOR VALUES FROM (100) TO (200) SERVER remoto", cancelamento);
            var recusa = await Assert.ThrowsAsync<DialetoRecusouException>(() => origem.Dados.LerMaiorValorAsync(coluna, cancelamento));

            Assert.Equal("INC3154", recusa.Codigo);
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Theory]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    [InlineData("simples", "ALTER TABLE loja.simples RENAME a TO x; ALTER TABLE loja.simples RENAME b TO a", "INC3108")]
    [InlineData("simples", "ALTER TABLE loja.simples RENAME a TO x; ALTER TABLE loja.simples RENAME c TO a", "INC3108")]
    [InlineData("simples", "ALTER TABLE loja.simples RENAME a TO x", "INC3108")]
    [InlineData("simples", "DROP TABLE loja.simples", "INC3108")]
    [InlineData("trocada", "ALTER TABLE loja.trocada ATTACH PARTITION loja.trocada_longe FOR VALUES FROM (100) TO (1000)", "INC3154")]
    public async Task O_que_muda_entre_a_conferencia_e_o_maior_valor_nunca_sai_com_um_valor(string tabela, string mudanca, string codigo)
    {
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.ClonarModeloAsync(cancelamento);
        try
        {
            await servidor.ExecutarAsync(
                banco,
                "CREATE SERVER arquivo_da_leitura FOREIGN DATA WRAPPER file_fdw; CREATE TABLE loja.trocada (chave integer, a integer, b integer, c text) PARTITION BY RANGE (chave); "
                + "CREATE TABLE loja.trocada_1 PARTITION OF loja.trocada FOR VALUES FROM (0) TO (100); INSERT INTO loja.trocada VALUES (1, 5, 987654, 'zqSENTINELAqz'); "
                + $"CREATE FOREIGN TABLE loja.trocada_longe (chave integer, a integer, b integer, c text) SERVER arquivo_da_leitura OPTIONS (program 'touch /tmp/{banco}; echo 150,987654,1,x', format 'csv'); "
                + "CREATE TABLE loja.simples (a integer, b integer, c text); INSERT INTO loja.simples VALUES (5, 987654, 'zqSENTINELAqz'); "
                + "GRANT SELECT ON loja.trocada, loja.simples TO incognito_leitor",
                cancelamento);
            await using var origem = await ConectarAsync(banco, cancelamento);
            var dados = (LeitorDadosOrigemPostgreSql)origem.Dados;
            var coluna = new ReferenciaColuna(new NomeObjeto("loja", tabela), "a");
            Assert.Equal(5L, await dados.LerMaiorValorAsync(coluna, cancelamento));

            dados.AntesDaLeitura = ct => servidor.ExecutarAsync(banco, "SET lock_timeout = '5s'; " + mudanca, ct);
            var recusa = await Assert.ThrowsAsync<DialetoRecusouException>(() => dados.LerMaiorValorAsync(coluna, cancelamento));

            Assert.Equal(codigo, recusa.Codigo);
            Assert.Null(recusa.InnerException);
            Assert.DoesNotContain("987654", recusa.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("zqSENTINELAqz", recusa.ToString(), StringComparison.Ordinal);

            // O programa da tabela estrangeira deixaria o arquivo: ela nem chegou a ser lida.
            Assert.Equal(true, await servidor.ConsultarAsync(banco, $"SELECT (pg_catalog.pg_stat_file('/tmp/{banco}', true)).size IS NULL", cancelamento));
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task Cada_recusa_do_valor_atual_de_uma_sequence_tem_o_codigo_dela()
    {
        // Uma view e uma tabela com as colunas da sequence não são sequence.
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.ClonarModeloAsync(cancelamento);
        try
        {
            await servidor.ExecutarAsync(
                banco,
                "CREATE VIEW loja.seq_disfarcada AS SELECT 987654::bigint AS last_value, true AS is_called; GRANT SELECT ON loja.seq_disfarcada TO incognito_leitor; "
                + "CREATE TABLE loja.tabela_disfarcada (last_value bigint, is_called boolean); INSERT INTO loja.tabela_disfarcada VALUES (987654, true); GRANT SELECT ON loja.tabela_disfarcada TO incognito_leitor; "
                + "CREATE SEQUENCE loja.\"Se\"\"q;1 $1\" AS smallint INCREMENT -2 MINVALUE -9 MAXVALUE 9 START 3 CYCLE; GRANT SELECT ON SEQUENCE loja.\"Se\"\"q;1 $1\" TO incognito_leitor; "
                + "SELECT nextval('loja.\"Se\"\"q;1 $1\"')",
                cancelamento);
            await using var origem = await ConectarAsync(banco, cancelamento);
            var citada = new NomeObjeto("loja", "Se\"q;1 $1");
            var lida = (await origem.Dados.LerUltimosValoresAsync([citada], cancelamento))[citada];
            Assert.Equal((3L, true), (lida.Valor, lida.Chamada));

            foreach (var (nome, codigo) in new[]
            {
                (new NomeObjeto("loja", "seq_protocolo"), "INC3143"),
                (new NomeObjeto("alheio", "seq_do_dono"), "INC3143"),
                (new NomeObjeto("loja", "seq_disfarcada"), "INC3145"),
                (new NomeObjeto("loja", "tabela_disfarcada"), "INC3145"),
                (new NomeObjeto("loja", "lojas"), "INC3145"),
                (new NomeObjeto("loja", "nao_existe"), "INC3145"),
                (new NomeObjeto("nao_existe", "seq"), "INC3145"),
            })
            {
                var recusa = await Assert.ThrowsAsync<DialetoRecusouException>(() => origem.Dados.LerUltimosValoresAsync([nome], cancelamento));
                Assert.True(recusa.Codigo == codigo, $"{nome}: {recusa.Codigo}, esperado {codigo}.");
                Assert.Null(recusa.InnerException);
                Assert.DoesNotContain("987654", recusa.ToString(), StringComparison.Ordinal);
            }
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    [Theory]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    [InlineData("ALTER SEQUENCE loja.seq_a RENAME TO seq_x; ALTER SEQUENCE loja.seq_b RENAME TO seq_a")]
    [InlineData("DROP SEQUENCE loja.seq_a; CREATE VIEW loja.seq_a AS SELECT 987654::bigint AS last_value, true AS is_called; GRANT SELECT ON loja.seq_a TO incognito_leitor")]
    [InlineData("DROP SEQUENCE loja.seq_a")]
    public async Task A_sequence_trocada_entre_a_conferencia_e_a_leitura_nunca_sai_com_um_valor(string mudanca)
    {
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.ClonarModeloAsync(cancelamento);
        try
        {
            await servidor.ExecutarAsync(
                banco, "CREATE SEQUENCE loja.seq_a; CREATE SEQUENCE loja.seq_b; SELECT setval('loja.seq_b', 987654); GRANT SELECT ON SEQUENCE loja.seq_a, loja.seq_b TO incognito_leitor", cancelamento);
            await using var origem = await ConectarAsync(banco, cancelamento);
            var dados = (LeitorDadosOrigemPostgreSql)origem.Dados;
            dados.AntesDaLeitura = ct => servidor.ExecutarAsync(banco, mudanca, ct);

            var recusa = await Assert.ThrowsAsync<DialetoRecusouException>(() => dados.LerUltimosValoresAsync([new NomeObjeto("loja", "seq_a")], cancelamento));

            Assert.Equal("INC3145", recusa.Codigo);
            Assert.Null(recusa.InnerException);
            Assert.DoesNotContain("987654", recusa.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }

    private Task<DialetoOrigem> ConectarAsync(string banco, CancellationToken cancelamento) =>
        _provedor.ConectarOrigemAsync(new SegredoConexao(servidor.StringDeConexao(banco, ServidorPostgreSql.Leitor, servidor.SenhaLeitor)), cancelamento);

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task O_dominio_sobre_um_inteiro_e_lido_e_o_numeric_e_recusado()
    {
        // loja.numeros.positivo é de um domínio sobre integer; loja.tipos.valor é numeric, que o leitor classifica como
        // decimal: a recusa vem antes da consulta, sem o valor.
        var cancelamento = TestContext.Current.CancellationToken;
        var banco = await servidor.ClonarModeloAsync(cancelamento);
        try
        {
            await servidor.ExecutarAsync(banco, "INSERT INTO loja.numeros (positivo) VALUES (3), (44); INSERT INTO loja.tipos (id, valor) VALUES (3, 8123.45);", cancelamento);
            await using var origem = await _provedor.ConectarOrigemAsync(
                new SegredoConexao(servidor.StringDeConexao(banco, ServidorPostgreSql.Leitor, servidor.SenhaLeitor)), cancelamento);

            Assert.Equal(44L, await origem.Dados.LerMaiorValorAsync(new ReferenciaColuna(new NomeObjeto("loja", "numeros"), "positivo"), cancelamento));
            var recusa = await Assert.ThrowsAsync<DialetoRecusouException>(
                () => origem.Dados.LerMaiorValorAsync(new ReferenciaColuna(new NomeObjeto("loja", "tipos"), "valor"), cancelamento));
            Assert.Equal("INC3108", recusa.Codigo);
            Assert.DoesNotContain("8123", recusa.ToString(), StringComparison.Ordinal);
            var inexistente = await Assert.ThrowsAsync<DialetoRecusouException>(
                () => origem.Dados.LerMaiorValorAsync(new ReferenciaColuna(new NomeObjeto("loja", "nao_existe"), "id"), cancelamento));
            Assert.Equal("INC3108", inexistente.Codigo);
        }
        finally
        {
            await servidor.ApagarAsync(banco);
        }
    }
}
