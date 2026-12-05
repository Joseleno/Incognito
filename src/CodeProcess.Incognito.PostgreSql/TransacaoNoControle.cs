using Npgsql;
using NpgsqlTypes;

namespace CodeProcess.Incognito.Dialetos.PostgreSql;

/// <summary>
/// A transação das partes do destino que só trabalham com a concessão viva (o diário e a finalização), na conexão de
/// controle: <c>lock_timeout</c> de 5 s, e o lock conferido no <c>pg_locks</c>, na sessão do bloqueio desta instância, antes
/// do trabalho. O lock que sumiu marca a perda e sai com <c>INC3110</c>, sem tocar em nada.
/// </summary>
internal static class TransacaoNoControle
{
    // O lock da sessão do bloqueio desta instância (a forma de dois int4 é a de objsubid = 2).
    private const string Bloqueio = """
        SELECT EXISTS (
            SELECT FROM pg_catalog.pg_locks l
            WHERE l.locktype = 'advisory' AND l.pid = $1 AND l.granted
              AND l.database = (SELECT d.oid FROM pg_catalog.pg_database d WHERE d.datname = pg_catalog.current_database())
              AND l.classid = $2::pg_catalog.oid AND l.objid = $3::pg_catalog.oid AND l.objsubid = 2)
        """;

    /// <summary>Roda o trabalho numa transação, depois do tempo-limite e da conferência do lock, e confirma.</summary>
    /// <typeparam name="T">O resultado.</typeparam>
    /// <param name="conexao">A conexão de controle.</param>
    /// <param name="bloqueio">O bloqueio desta instância.</param>
    /// <param name="parte">Quem pede, no começo da frase (por exemplo "O diário").</param>
    /// <param name="perdido">A mensagem da perda, sem a mensagem do servidor.</param>
    /// <param name="trabalho">O trabalho.</param>
    /// <param name="cancelamento">Cancela a transação.</param>
    /// <returns>O resultado do trabalho.</returns>
    /// <exception cref="InvalidOperationException">Sem a concessão viva.</exception>
    /// <exception cref="IncognitoException">O lock sumiu (<c>INC3110</c>).</exception>
    internal static async Task<T> ExecutarAsync<T>(
        ConexaoPostgreSql conexao, BloqueioPostgreSql bloqueio, string parte, string perdido, Func<NpgsqlTransaction, Task<T>> trabalho, CancellationToken cancelamento)
    {
        var concessao = bloqueio.Viva;
        if (concessao is null || concessao.Perdida)
        {
            throw new InvalidOperationException($"{parte} só trabalha com a concessão viva do bloqueio desta instância do destino.");
        }

        var transacao = await conexao.Conexao.BeginTransactionAsync(cancelamento).ConfigureAwait(false);
        await using (transacao.ConfigureAwait(false))
        {
            await using (var limite = new NpgsqlCommand("SET LOCAL lock_timeout = '5s'", conexao.Conexao, transacao))
            {
                await limite.ExecuteNonQueryAsync(cancelamento).ConfigureAwait(false);
            }

            await using (var conferir = Comando(conexao, Bloqueio, transacao, concessao.Pid, BloqueioPostgreSql.Classe, BloqueioPostgreSql.Execucao))
            {
                if (await conferir.ExecuteScalarAsync(cancelamento).ConfigureAwait(false) is not true)
                {
                    concessao.MarcarPerda();
                    throw new IncognitoException(CodigosPostgreSql.BloqueioPerdido, perdido);
                }
            }

            var resultado = await trabalho(transacao).ConfigureAwait(false);
            await transacao.CommitAsync(cancelamento).ConfigureAwait(false);
            return resultado;
        }
    }

    /// <summary>Um comando com parâmetros posicionais (<c>$1</c>, <c>$2</c>...): o texto nunca é reescrito pelo driver.</summary>
    /// <param name="conexao">A conexão de controle.</param>
    /// <param name="sql">O comando.</param>
    /// <param name="transacao">A transação.</param>
    /// <param name="valores">Os parâmetros, na ordem; <c>uint</c> e <c>uint[]</c> vão como <c>oid</c>.</param>
    /// <returns>O comando, que quem chama descarta.</returns>
    internal static NpgsqlCommand Comando(ConexaoPostgreSql conexao, string sql, NpgsqlTransaction transacao, params object[] valores)
    {
        var comando = new NpgsqlCommand(sql, conexao.Conexao, transacao);
        foreach (var valor in valores)
        {
            comando.Parameters.Add(valor switch
            {
                uint oid => new NpgsqlParameter { Value = oid, NpgsqlDbType = NpgsqlDbType.Oid },
                uint[] oids => new NpgsqlParameter { Value = oids, NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Oid },
                _ => new NpgsqlParameter { Value = valor },
            });
        }

        return comando;
    }
}
