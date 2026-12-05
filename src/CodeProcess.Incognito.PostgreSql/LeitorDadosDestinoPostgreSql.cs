using Npgsql;
using NpgsqlTypes;

namespace CodeProcess.Incognito.Dialetos.PostgreSql;

/// <summary>
/// A leitura de existência de linhas no destino, a segunda consulta do dialeto sobre uma tabela do usuário (teste de
/// arquitetura): <c>SELECT EXISTS (SELECT FROM [ONLY] tabela)</c>, que nunca traz um valor. Numa transação só de leitura em
/// <c>REPEATABLE READ</c>, com <c>row_security = off</c> (a segurança por linha faz a consulta falhar, nunca esconder
/// linhas) e <c>lock_timeout</c> de 5 s (um <c>TRUNCATE</c> alheio não a prende).
/// </summary>
/// <remarks>
/// A tabela é conferida antes pelo catálogo (comum ou particionada). A particionada é lida pela raiz (com as partições);
/// as outras com <c>ONLY</c>, sem as herdeiras, como a cópia lê. A existência de estatísticas é só do catálogo, pela
/// existência das linhas das views de estatística, nunca pelo conteúdo delas, numa transação só de leitura sem o
/// <c>row_security</c> e o <c>lock_timeout</c> da leitura de linhas (o catálogo não tem segurança por linha nem espera).
/// </remarks>
internal sealed class LeitorDadosDestinoPostgreSql(ConexaoPostgreSql conexao, Action lancarSeDescartado) : LeitorDadosDestino
{
    private const string ConsultaTabela = """
        SELECT c.relkind = 'p'
        FROM pg_catalog.pg_class c
        JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
        WHERE n.nspname = $1 AND c.relname = $2 AND c.relkind IN ('r', 'p')
        """;

    // A relação e o que o banco guarda do conteúdo dela, só pela existência: se o login vê alguma estatística (a própria ou a
    // herdada, a de um índice de expressão, a de uma estendida), e se ele vê todas (lê cada coluna, sem segurança por linha
    // que valha para ele, e é o dono quando há índice de expressão ou estendida, que as views só mostram ao dono). A
    // pg_stats_ext só tem a linha da estendida com conteúdo (inclusive a de expressões); a pg_stats_ext_exprs mostra a de
    // expressões também sem conteúdo, nunca analisada ou recriada pela limpeza, e por isso fica de fora (sonda s14).
    private const string ConsultaEstatisticas = """
        SELECT EXISTS (SELECT FROM pg_catalog.pg_stats s WHERE s.schemaname = n.nspname AND s.tablename = c.relname)
                 OR EXISTS (SELECT FROM pg_catalog.pg_index x JOIN pg_catalog.pg_class i ON i.oid = x.indexrelid
                            WHERE x.indrelid = c.oid AND x.indexprs IS NOT NULL
                              AND EXISTS (SELECT FROM pg_catalog.pg_stats s WHERE s.schemaname = n.nspname AND s.tablename = i.relname))
                 OR EXISTS (SELECT FROM pg_catalog.pg_stats_ext e WHERE e.schemaname = n.nspname AND e.tablename = c.relname),
               NOT EXISTS (SELECT FROM pg_catalog.pg_attribute a
                           WHERE a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped
                             AND NOT pg_catalog.has_column_privilege(c.oid, a.attnum, 'SELECT'))
                 AND NOT (c.relrowsecurity AND pg_catalog.row_security_active(c.oid))
                 AND (pg_catalog.pg_has_role(c.relowner, 'USAGE')
                      OR NOT EXISTS (SELECT FROM pg_catalog.pg_index x WHERE x.indrelid = c.oid AND x.indexprs IS NOT NULL)
                         AND NOT EXISTS (SELECT FROM pg_catalog.pg_statistic_ext t WHERE t.stxrelid = c.oid))
        FROM pg_catalog.pg_class c
        JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
        WHERE n.nspname = $1 AND c.relname = $2 AND c.relkind IN ('r', 'p', 'm')
        """;

    public override async Task<bool?> TemEstatisticasAsync(NomeObjeto tabela, CancellationToken cancelamento)
    {
        ArgumentNullException.ThrowIfNull(tabela);
        lancarSeDescartado();
        var transacao = await TransacaoDeLeitura.AbrirAsync(conexao.Conexao, cancelamento).ConfigureAwait(false);
        await using (transacao.ConfigureAwait(false))
        {
            await using var conferir = new NpgsqlCommand(ConsultaEstatisticas, conexao.Conexao);
            conferir.Parameters.Add(new NpgsqlParameter { Value = tabela.Esquema, NpgsqlDbType = NpgsqlDbType.Text });
            conferir.Parameters.Add(new NpgsqlParameter { Value = tabela.Nome, NpgsqlDbType = NpgsqlDbType.Text });
            await using var leitor = await conferir.ExecuteReaderAsync(cancelamento).ConfigureAwait(false);
            if (!await leitor.ReadAsync(cancelamento).ConfigureAwait(false))
            {
                throw new DialetoRecusouException(
                    CodigosPostgreSql.TabelaDoDestinoInvalida,
                    "A existência de estatísticas só se lê de uma tabela ou materialized view do destino: a tabela não existe, ou é de outra forma.");
            }

            return leitor.GetBoolean(0) ? true : leitor.GetBoolean(1) ? false : null;
        }
    }

    public override async Task<bool> TemLinhasAsync(NomeObjeto tabela, CancellationToken cancelamento)
    {
        ArgumentNullException.ThrowIfNull(tabela);
        lancarSeDescartado();
        var transacao = await TransacaoDeLeitura.AbrirAsync(conexao.Conexao, cancelamento).ConfigureAwait(false);
        await using (transacao.ConfigureAwait(false))
        {
            await using (var ajustar = new NpgsqlCommand("SET LOCAL row_security = off; SET LOCAL lock_timeout = '5s'", conexao.Conexao))
            {
                await ajustar.ExecuteNonQueryAsync(cancelamento).ConfigureAwait(false);
            }

            bool particionada;
            await using (var conferir = new NpgsqlCommand(ConsultaTabela, conexao.Conexao))
            {
                conferir.Parameters.Add(new NpgsqlParameter { Value = tabela.Esquema, NpgsqlDbType = NpgsqlDbType.Text });
                conferir.Parameters.Add(new NpgsqlParameter { Value = tabela.Nome, NpgsqlDbType = NpgsqlDbType.Text });
                await using var leitor = await conferir.ExecuteReaderAsync(cancelamento).ConfigureAwait(false);
                if (!await leitor.ReadAsync(cancelamento).ConfigureAwait(false))
                {
                    throw new DialetoRecusouException(
                        CodigosPostgreSql.TabelaDoDestinoInvalida,
                        "A existência de linhas só se lê de uma tabela comum ou particionada do destino: a tabela não existe, ou é de outra forma.");
                }

                particionada = leitor.GetBoolean(0);
            }

            var citada = (particionada ? "" : "ONLY ") + CitacaoPostgreSql.Citar(tabela);
            await using var comando = new NpgsqlCommand($"SELECT EXISTS (SELECT FROM {citada})", conexao.Conexao);
            try
            {
                return await comando.ExecuteScalarAsync(cancelamento).ConfigureAwait(false) is true;
            }
            catch (PostgresException erro) when (erro.SqlState == PostgresErrorCodes.InsufficientPrivilege)
            {
                throw new DialetoRecusouException(
                    CodigosPostgreSql.LeituraDoDestinoRecusada,
                    "O login do destino não lê a tabela, ou a segurança por linha vale para ele: a existência de linhas não pôde ser conferida.");
            }
        }
    }
}
