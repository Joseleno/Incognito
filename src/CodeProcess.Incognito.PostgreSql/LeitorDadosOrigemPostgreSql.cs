using Npgsql;
using Npgsql.Schema;
using NpgsqlTypes;

namespace CodeProcess.Incognito.Dialetos.PostgreSql;

/// <summary>
/// A leitura agregada da origem, fora da sessão: o maior valor de uma coluna inteira e o valor atual das sequences, as únicas
/// consultas desta classe sobre relações do usuário (teste de arquitetura). Numa transação só de leitura em
/// <c>REPEATABLE READ</c>; no maior valor, com <c>row_security = off</c>: se a segurança por linha valer para o login, a
/// consulta falha em vez de devolver o maior valor das linhas visíveis.
/// </summary>
/// <remarks>
/// A tabela e a coluna são conferidas antes pelo catálogo (tabela comum ou particionada, coluna <c>smallint</c>,
/// <c>integer</c> ou <c>bigint</c>, também por domínio): nenhum cast de outro tipo chega a falhar com o valor na
/// mensagem do servidor. A particionada é lida pela raiz (com as partições); as outras com <c>ONLY</c>, sem as herdeiras,
/// como a cópia lê. A sequence é conferida pelo catálogo antes (uma view com o nome dela rodaria código do banco) e de novo
/// depois, e lida direto: a <c>pg_sequences</c> não diz de onde ela recomeça nem separa a que o login não lê. O valor nunca
/// entra em exceção nem mensagem do dialeto.
/// </remarks>
internal sealed class LeitorDadosOrigemPostgreSql(ConexaoPostgreSql conexao, Action lancarSeDescartado) : LeitorDadosOrigem
{
    /// <summary>Gancho dos testes do dialeto, entre a conferência pelo catálogo e a leitura.</summary>
    internal Func<CancellationToken, Task>? AntesDaLeitura { get; set; }

    // O tipo base pela cadeia de domínios, a forma da tabela e o oid; nada se lê se a tabela ou a coluna não existem.
    internal const string ConsultaColuna = """
        WITH RECURSIVE coluna AS (
            SELECT c.oid, c.relkind, a.atttypid, a.attnum
            FROM pg_catalog.pg_class c
            JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
            JOIN pg_catalog.pg_attribute a ON a.attrelid = c.oid
            WHERE n.nspname = $1 AND c.relname = $2 AND a.attname = $3 AND a.attnum > 0 AND NOT a.attisdropped
              AND c.relkind IN ('r', 'p')),
        cadeia AS (
            SELECT t.oid, t.typbasetype
            FROM pg_catalog.pg_type t
            JOIN coluna ON t.oid = coluna.atttypid
            UNION ALL
            SELECT t.oid, t.typbasetype
            FROM pg_catalog.pg_type t
            JOIN cadeia ON t.oid = cadeia.typbasetype)
        SELECT coluna.relkind = 'p', (SELECT cadeia.oid FROM cadeia WHERE cadeia.typbasetype = 0) IN (20, 21, 23), coluna.oid, coluna.attnum
        FROM coluna
        """;

    // Uma partição estrangeira na árvore da particionada: o agregado pela raiz leria o servidor remoto. A árvore é a atual; a
    // partição criada depois do instante da transação, que o catálogo do instante não tem, conta como estrangeira.
    private const string ParticaoEstrangeira = """
        SELECT EXISTS (
            SELECT 1
            FROM pg_catalog.pg_partition_tree($1) t
            LEFT JOIN pg_catalog.pg_class c ON c.oid = t.relid
            WHERE c.relkind = 'f' OR c.oid IS NULL)
        """;

    // A sequence pelo catálogo: o oid e se ela se lê aqui (a UNLOGGED não se lê numa réplica). A permissão quem diz é o servidor,
    // ao ler.
    private const string ConsultaSequence = """
        SELECT c.oid, NOT (c.relpersistence = 'u' AND pg_catalog.pg_is_in_recovery())
        FROM pg_catalog.pg_class c
        JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
        WHERE n.nspname = $1 AND c.relname = $2 AND c.relkind = 'S'
        """;

    // Se o nome ainda é da sequence conferida, pelo catálogo atual (a transação lê o do instante dela).
    private const string MesmaSequence = "SELECT COALESCE(pg_catalog.to_regclass($1)::pg_catalog.oid = $2, false)";

    public override async Task<long?> LerMaiorValorAsync(ReferenciaColuna coluna, CancellationToken cancelamento)
    {
        ArgumentNullException.ThrowIfNull(coluna);
        lancarSeDescartado();
        var transacao = await TransacaoDeLeitura.AbrirAsync(conexao.Conexao, cancelamento).ConfigureAwait(false);
        await using (transacao.ConfigureAwait(false))
        {
            await using (var desligar = new NpgsqlCommand("SET LOCAL row_security = off", conexao.Conexao))
            {
                await desligar.ExecuteNonQueryAsync(cancelamento).ConfigureAwait(false);
            }

            uint oid;
            bool particionada;
            short numero;
            await using (var conferir = new NpgsqlCommand(ConsultaColuna, conexao.Conexao))
            {
                conferir.Parameters.Add(new NpgsqlParameter { Value = coluna.Tabela.Esquema, NpgsqlDbType = NpgsqlDbType.Text });
                conferir.Parameters.Add(new NpgsqlParameter { Value = coluna.Tabela.Nome, NpgsqlDbType = NpgsqlDbType.Text });
                conferir.Parameters.Add(new NpgsqlParameter { Value = coluna.Coluna, NpgsqlDbType = NpgsqlDbType.Text });
                await using var leitor = await conferir.ExecuteReaderAsync(cancelamento).ConfigureAwait(false);
                if (!await leitor.ReadAsync(cancelamento).ConfigureAwait(false) || leitor.IsDBNull(1) || !leitor.GetBoolean(1))
                {
                    throw new DialetoRecusouException(
                        CodigosPostgreSql.ColunaNaoInteira,
                        "O maior valor só se lê de uma coluna smallint, integer ou bigint de uma tabela da origem: a tabela ou a coluna não existe, ou é de outro tipo.");
                }

                particionada = leitor.GetBoolean(0);
                oid = leitor.GetFieldValue<uint>(2);
                numero = leitor.GetInt16(3);
            }

            await ConferirParticoesAsync(conexao.Conexao, oid, particionada, cancelamento).ConfigureAwait(false);
            await (AntesDaLeitura?.Invoke(cancelamento) ?? Task.CompletedTask).ConfigureAwait(false);
            var tabela = (particionada ? "" : "ONLY ") + CitacaoPostgreSql.Citar(coluna.Tabela);
            var citada = CitacaoPostgreSql.Citar(coluna.Coluna);
            try
            {
                await SessaoLeituraPostgreSql.ExecutarAsync(conexao.Conexao, RecusaDeEstrangeira(conexao.Versao), cancelamento).ConfigureAwait(false);
                object? maior;
                await using (var comando = new NpgsqlCommand($"SELECT pg_catalog.max({citada})::pg_catalog.int8 FROM {tabela}", conexao.Conexao))
                {
                    maior = await comando.ExecuteScalarAsync(cancelamento).ConfigureAwait(false);
                }

                // Depois, porque aqui a tabela não fica travada.
                await ConferirParticoesAsync(conexao.Conexao, oid, particionada, cancelamento).ConfigureAwait(false);
                return await SaoAsColunasAsync(conexao.Conexao, tabela, oid, [(coluna.Coluna, numero)], cancelamento).ConfigureAwait(false)
                    ? maior is long valor ? valor : null
                    : throw ColunaTrocada();
            }
            catch (PostgresException erro) when (erro.SqlState == PostgresErrorCodes.ObjectNotInPrerequisiteState)
            {
                throw ComEstrangeira();
            }
            catch (PostgresException erro) when (DeColunaTrocada(erro))
            {
                throw ColunaTrocada();
            }
        }
    }

    /// <summary>
    /// O comando que faz o servidor recusar, até o fim da transação, a leitura de uma tabela estrangeira, nas versões que o têm
    /// (as corrigidas do 15 e do 16, e do 17 em diante); vazio nas outras, em que só a conferência depois da leitura vale.
    /// </summary>
    /// <param name="versao">A versão do servidor.</param>
    /// <param name="valor">O que recusar.</param>
    internal static string RecusaDeEstrangeira(int versao, string valor = "'foreign-table'") =>
        versao >= 170000 || (versao is >= 160004 and < 170000) || (versao is >= 150008 and < 160000) ? $"SET LOCAL restrict_nonsystem_relation_kind = {valor}" : "";

    /// <summary>
    /// Se as colunas, pelo catálogo atual, são as conferidas e ainda são inteiras: renomear não troca os arquivos da tabela, e o
    /// catálogo do instante continua dizendo o nome antigo.
    /// </summary>
    /// <param name="conexao">A conexão da leitura.</param>
    /// <param name="tabela">A tabela citada, com o <c>ONLY</c> da leitura.</param>
    /// <param name="oid">O oid da tabela conferida.</param>
    /// <param name="colunas">O nome e o número de cada coluna conferida.</param>
    /// <param name="cancelamento">Cancela a conferência.</param>
    /// <returns>Se são as mesmas.</returns>
    internal static async Task<bool> SaoAsColunasAsync(NpgsqlConnection conexao, string tabela, uint oid, IReadOnlyList<(string Nome, short Numero)> colunas, CancellationToken cancelamento)
    {
        // Só a descrição das colunas: nenhuma linha.
        var citadas = string.Join(", ", colunas.Select(coluna => CitacaoPostgreSql.Citar(coluna.Nome)));
        await using var comando = new NpgsqlCommand($"SELECT {citadas} FROM {tabela} LIMIT 0", conexao);
        await using var leitor = await comando.ExecuteReaderAsync(cancelamento).ConfigureAwait(false);
        var atuais = await leitor.GetColumnSchemaAsync(cancelamento).ConfigureAwait(false);
        return atuais.Count == colunas.Count
            && atuais.Cast<NpgsqlDbColumn>().Zip(colunas).All(par => par.First.TableOID == oid && par.First.ColumnAttributeNumber == par.Second.Numero && par.First.TypeOID is 20 or 21 or 23);
    }

    /// <summary>Se a falha é a de uma coluna que deixou de ser a conferida; o texto dela pode trazer o valor.</summary>
    /// <param name="erro">A falha do servidor.</param>
    internal static bool DeColunaTrocada(PostgresException erro) =>
        erro.SqlState.StartsWith("22", StringComparison.Ordinal)
        || erro.SqlState is PostgresErrorCodes.UndefinedColumn or PostgresErrorCodes.UndefinedFunction or PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.DatatypeMismatch;

    /// <summary>A recusa da particionada com partição estrangeira.</summary>
    internal static DialetoRecusouException ComEstrangeira() => new(
        CodigosPostgreSql.ParticaoEstrangeiraNaLeitura, "O maior e o menor valor não se leem de uma particionada com partição estrangeira: a leitura chegaria a outro servidor.");

    private static DialetoRecusouException ColunaTrocada() => new(
        CodigosPostgreSql.ColunaNaoInteira, "A coluna do maior valor mudou no meio da leitura: não existe mais, é outra, ou não é mais smallint, integer ou bigint.");

    protected override async Task<IReadOnlyDictionary<NomeObjeto, UltimoValor>> LerUltimosValoresAsyncCore(IReadOnlyList<NomeObjeto> sequences, CancellationToken cancelamento)
    {
        lancarSeDescartado();
        var transacao = await TransacaoDeLeitura.AbrirAsync(conexao.Conexao, cancelamento).ConfigureAwait(false);
        await using (transacao.ConfigureAwait(false))
        {
            // A view posta no lugar da sequence não chega a rodar.
            await SessaoLeituraPostgreSql.ExecutarAsync(conexao.Conexao, RecusaDeEstrangeira(conexao.Versao, "'foreign-table, view'"), cancelamento).ConfigureAwait(false);
            var valores = new Dictionary<NomeObjeto, UltimoValor>();
            foreach (var sequence in sequences)
            {
                try
                {
                    valores.Add(sequence, await LerUltimoValorAsync(sequence, cancelamento).ConfigureAwait(false));
                }
                catch (PostgresException erro) when (erro.SqlState == PostgresErrorCodes.InsufficientPrivilege)
                {
                    throw NaoLida(sequence);
                }
                catch (PostgresException erro) when (erro.SqlState is PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.UndefinedColumn or PostgresErrorCodes.ObjectNotInPrerequisiteState)
                {
                    throw Inexistente(sequence);
                }
            }

            return valores;
        }
    }

    /// <summary>Recusa a particionada com partição estrangeira em qualquer nível.</summary>
    /// <param name="conexao">A conexão da leitura.</param>
    /// <param name="oid">O oid da tabela.</param>
    /// <param name="particionada">Se ela é particionada.</param>
    /// <param name="cancelamento">Cancela a conferência.</param>
    /// <returns>A tarefa.</returns>
    /// <exception cref="DialetoRecusouException">Há partição estrangeira.</exception>
    internal static async Task ConferirParticoesAsync(NpgsqlConnection conexao, uint oid, bool particionada, CancellationToken cancelamento)
    {
        if (!particionada)
        {
            return;
        }

        await using var estrangeira = new NpgsqlCommand(ParticaoEstrangeira, conexao);
        estrangeira.Parameters.Add(new NpgsqlParameter { Value = oid, NpgsqlDbType = NpgsqlDbType.Oid });
        if (await estrangeira.ExecuteScalarAsync(cancelamento).ConfigureAwait(false) is not false)
        {
            throw ComEstrangeira();
        }
    }

    private static DialetoRecusouException NaoLida(NomeObjeto sequence) => new(
        CodigosPostgreSql.SequenceNaoLida, $"O login da origem não lê a sequence {sequence}: falta o SELECT nela ou o USAGE no esquema, ou ela é UNLOGGED e a origem é uma réplica.");

    private static DialetoRecusouException Inexistente(NomeObjeto sequence) => new(
        CodigosPostgreSql.SequenceInexistente, $"A sequence {sequence} não existe na origem, foi trocada no meio da leitura, ou o nome é de outro objeto.");

    private async Task<UltimoValor> LerUltimoValorAsync(NomeObjeto sequence, CancellationToken cancelamento)
    {
        uint oid;
        await using (var conferir = new NpgsqlCommand(ConsultaSequence, conexao.Conexao))
        {
            conferir.Parameters.Add(new NpgsqlParameter { Value = sequence.Esquema, NpgsqlDbType = NpgsqlDbType.Text });
            conferir.Parameters.Add(new NpgsqlParameter { Value = sequence.Nome, NpgsqlDbType = NpgsqlDbType.Text });
            await using var leitor = await conferir.ExecuteReaderAsync(cancelamento).ConfigureAwait(false);
            if (!await leitor.ReadAsync(cancelamento).ConfigureAwait(false))
            {
                throw Inexistente(sequence);
            }

            if (!leitor.GetBoolean(1))
            {
                throw NaoLida(sequence);
            }

            oid = leitor.GetFieldValue<uint>(0);
        }

        await (AntesDaLeitura?.Invoke(cancelamento) ?? Task.CompletedTask).ConfigureAwait(false);
        var citada = CitacaoPostgreSql.Citar(sequence);
        UltimoValor valor;
        await using (var comando = new NpgsqlCommand($"SELECT s.last_value, s.is_called FROM {citada} s", conexao.Conexao))
        {
            await using var leitor = await comando.ExecuteReaderAsync(cancelamento).ConfigureAwait(false);
            await leitor.ReadAsync(cancelamento).ConfigureAwait(false);
            valor = new UltimoValor { Valor = leitor.GetInt64(0), Chamada = leitor.GetBoolean(1) };
        }

        await using var mesma = new NpgsqlCommand(MesmaSequence, conexao.Conexao);
        mesma.Parameters.Add(new NpgsqlParameter { Value = citada, NpgsqlDbType = NpgsqlDbType.Text });
        mesma.Parameters.Add(new NpgsqlParameter { Value = oid, NpgsqlDbType = NpgsqlDbType.Oid });
        return await mesma.ExecuteScalarAsync(cancelamento).ConfigureAwait(false) is true ? valor : throw Inexistente(sequence);
    }
}
