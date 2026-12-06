using System.Globalization;
using Npgsql;

namespace CodeProcess.Incognito.Dialetos.PostgreSql;

/// <summary>
/// A finalização do destino PostgreSQL, na conexão de controle: cada operação numa transação com <c>lock_timeout</c> de 5 s,
/// depois de conferir no <c>pg_locks</c> o lock da sessão do bloqueio desta instância (<see cref="TransacaoNoControle"/>).
/// </summary>
/// <remarks>
/// A falha sai com um código e o nome do objeto pedido, nunca com o texto do servidor (que traz o valor da sequence ou o da
/// linha) nem com a exceção dele como interna. O cancelamento de quem chama sai como está: o motor o traduz.
/// </remarks>
internal sealed class FinalizacaoPostgreSql(ConexaoPostgreSql conexao, BloqueioPostgreSql bloqueio, Action lancarSeDescartado) : FinalizacaoDestino
{
    // A sequence pelo nome: o oid e se o valor cabe na faixa dela.
    private const string Sequence = """
        SELECT c.oid, $3 BETWEEN q.seqmin AND q.seqmax
        FROM pg_catalog.pg_class c
        JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
        JOIN pg_catalog.pg_sequence q ON q.seqrelid = c.oid
        WHERE n.nspname = $1 AND c.relname = $2 AND c.relkind = 'S'
        """;

    // Um lote dos large objects que o login apaga (sem o filtro de dono quando o servidor dá a todos o direito), em ordem, a
    // partir do anterior: quantos e até onde foi. Cada um é uma trava; o lote fica abaixo da cota de travas da transação.
    private const string LoteDeObjetosGrandes = """
        WITH lote AS MATERIALIZED (
            SELECT m.oid
            FROM pg_catalog.pg_largeobject_metadata m
            WHERE m.oid::pg_catalog.int8 > $1
              AND (pg_catalog.current_setting('lo_compat_privileges')::boolean OR pg_catalog.pg_has_role(m.lomowner, 'USAGE'))
            ORDER BY m.oid
            LIMIT $2),
        apagados AS MATERIALIZED (
            SELECT pg_catalog.lo_unlink(l.oid) AS situacao
            FROM lote l)
        SELECT (SELECT pg_catalog.count(a.situacao) FROM apagados a)::integer, (SELECT u.oid::pg_catalog.int8 FROM lote u ORDER BY u.oid DESC LIMIT 1)
        """;

    // A estatística do armazenamento dos large objects, que guarda o conteúdo deles mesmo depois de apagados (as colunas são
    // as do catálogo, fixas): só o dono do banco a limpa, e só do 18 em diante. Nenhum valor volta.
    private const string LimparEstatisticaDosObjetosGrandes = """
        SELECT pg_catalog.count(pg_catalog.pg_clear_attribute_stats('pg_catalog', 'pg_largeobject', c.coluna, false))
        FROM (VALUES ('loid'), ('pageno'), ('data')) AS c (coluna)
        WHERE pg_catalog.pg_has_role((SELECT d.datdba FROM pg_catalog.pg_database d WHERE d.datname = pg_catalog.current_database()), 'USAGE')
        """;

    // A materialized view pelo nome, se existe, se ela lê, direto ou por uma view comum, uma tabela estrangeira ou uma
    // particionada ou mãe de herança com uma estrangeira embaixo, e se ela lê outra materialized view ainda não populada. A
    // outra materialized view lida é só os dados guardados nela: o que ela lê fica de fora, como no leitor de esquema. Só a
    // regra de SELECT de cada view comum (as de escrita não são lidas). O que uma função lê não aparece aqui: a recusa do
    // servidor (RecusarEstrangeiraAsync) cobre a estrangeira.
    private const string Visao = """
        WITH RECURSIVE lidas (oid, inicio) AS (
            SELECT c.oid, true
            FROM pg_catalog.pg_class c
            JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = $1 AND c.relname = $2 AND c.relkind = 'm'
            UNION
            SELECT p.oid, false
            FROM lidas l, LATERAL (
                SELECT d.refobjid
                FROM pg_catalog.pg_rewrite r
                JOIN pg_catalog.pg_depend d ON d.classid = 'pg_catalog.pg_rewrite'::pg_catalog.regclass AND d.objid = r.oid
                WHERE r.ev_class = l.oid AND r.ev_type = '1' AND d.refclassid = 'pg_catalog.pg_class'::pg_catalog.regclass AND d.refobjid <> l.oid
                  AND (l.inicio OR EXISTS (SELECT FROM pg_catalog.pg_class v WHERE v.oid = l.oid AND v.relkind = 'v'))
                UNION ALL
                SELECT i.inhrelid FROM pg_catalog.pg_inherits i WHERE i.inhparent = l.oid) p (oid))
        SELECT EXISTS (SELECT FROM lidas), EXISTS (SELECT FROM lidas l JOIN pg_catalog.pg_class c ON c.oid = l.oid WHERE c.relkind = 'f'),
               EXISTS (SELECT FROM lidas l JOIN pg_catalog.pg_class c ON c.oid = l.oid JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
                       WHERE c.relkind = 'm' AND NOT c.relispopulated AND NOT (n.nspname = $1 AND c.relname = $2))
        """;

    // O alvo das estatísticas e a árvore dele (as partições e as herdeiras, por pg_inherits): o tipo do alvo, se a árvore
    // chega a uma estrangeira, e as relações que a análise trata (numa particionada, as folhas; nas outras, o próprio alvo),
    // com a permissão de analisar cada uma (MAINTAIN do 17 em diante, dono antes; o dono do banco sempre); por fim, as que
    // guardam estatística dela (numa particionada, a árvore toda; nas outras, o próprio alvo).
    private const string AlvoDasEstatisticas = """
        WITH RECURSIVE arvore (oid) AS (
            SELECT c.oid
            FROM pg_catalog.pg_class c
            JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = $1 AND c.relname = $2 AND c.relkind IN ('r', 'p', 'm')
            UNION
            SELECT i.inhrelid FROM pg_catalog.pg_inherits i JOIN arvore a ON a.oid = i.inhparent),
        alvo AS (
            SELECT c.oid, c.relkind FROM arvore a JOIN pg_catalog.pg_class c ON c.oid = a.oid
            JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = $1 AND c.relname = $2)
        SELECT (SELECT t.relkind FROM alvo t) = 'p',
               EXISTS (SELECT FROM arvore a JOIN pg_catalog.pg_class c ON c.oid = a.oid WHERE c.relkind = 'f'),
               ARRAY(SELECT c.oid FROM arvore a JOIN pg_catalog.pg_class c ON c.oid = a.oid
                     WHERE CASE WHEN (SELECT t.relkind FROM alvo t) = 'p' THEN c.relkind = 'r' ELSE c.oid = (SELECT t.oid FROM alvo t) END),
               NOT EXISTS (SELECT FROM arvore a JOIN pg_catalog.pg_class c ON c.oid = a.oid
                           WHERE (c.oid = (SELECT t.oid FROM alvo t) OR (SELECT t.relkind FROM alvo t) = 'p')
                             AND NOT ({{PodeAnalisar}})),
               (SELECT t.relkind FROM alvo t) = 'r',
               ARRAY(SELECT a.oid FROM arvore a WHERE (SELECT t.relkind FROM alvo t) = 'p' OR a.oid = (SELECT t.oid FROM alvo t))
        WHERE EXISTS (SELECT FROM alvo)
        """;

    // A limpeza, do 18 em diante: as estatísticas das colunas das relações (as próprias e as herdadas, porque a mãe sem filhas
    // guarda as herdadas de antes) e as dos índices de expressão delas; com $2 falso, só as de alvo zero e as dos índices que
    // a análise não refaz, pela regra do NaoRefeitos (o reltuples 0 vale só para o índice de verdade: o de uma particionada
    // fica sempre com 0 e nunca guarda estatística). Nenhum valor volta: só a contagem.
    private const string LimparColunas = """
        SELECT pg_catalog.count(pg_catalog.pg_clear_attribute_stats(n.nspname, c.relname, a.attname, h.herdada))
        FROM pg_catalog.pg_class c
        JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
        JOIN pg_catalog.pg_attribute a ON a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped
        CROSS JOIN (VALUES (false), (true)) AS h (herdada)
        WHERE (c.oid = ANY ($1) AND ($2 OR a.attstattarget = 0))
           OR c.oid IN (SELECT x.indexrelid
                        FROM pg_catalog.pg_index x
                        JOIN pg_catalog.pg_class ix ON ix.oid = x.indexrelid
                        WHERE x.indrelid = ANY ($1) AND x.indexprs IS NOT NULL
                          AND ($2 OR NOT x.indisready OR (ix.relkind = 'i' AND ix.reltuples = 0)
                               OR EXISTS (SELECT FROM pg_catalog.pg_attribute i WHERE i.attrelid = x.indexrelid AND i.attstattarget = 0)))
        """;

    // A estatística das relações (linhas e páginas), antes da análise: a que o banco pular fica com reltuples -1, e a prova
    // por estado a pega.
    private const string LimparRelacoes = """
        SELECT pg_catalog.count(pg_catalog.pg_clear_relation_stats(n.nspname, c.relname))
        FROM pg_catalog.pg_class c
        JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
        WHERE c.oid = ANY ($1)
        """;

    // As estendidas das relações (com $2 falso, só as que a análise não refaz), com o que é preciso para recriá-las iguais a
    // partir do catálogo, nunca da definição: os tipos, as colunas em ordem e o alvo. Só se recria a que é só de colunas, do
    // próprio login, sobre tabela dele, em esquema em que ele cria, fora de extensão e sem comentário (que se perderia).
    private const string Estendidas = """
        SELECT n.nspname, s.stxname, t.nspname, c.relname,
               'd' = ANY (s.stxkind), 'f' = ANY (s.stxkind), 'm' = ANY (s.stxkind),
               ARRAY(SELECT a.attname
                     FROM pg_catalog.unnest(s.stxkeys::pg_catalog.int2[]) WITH ORDINALITY AS k (coluna, ordem)
                     JOIN pg_catalog.pg_attribute a ON a.attrelid = s.stxrelid AND a.attnum = k.coluna
                     ORDER BY k.ordem),
               s.stxstattarget,
               NOT 'e' = ANY (s.stxkind)
                 AND s.stxowner = (SELECT r.oid FROM pg_catalog.pg_roles r WHERE r.rolname = CURRENT_USER)
                 AND pg_catalog.pg_has_role(c.relowner, 'USAGE')
                 AND pg_catalog.has_schema_privilege(s.stxnamespace, 'CREATE')
                 AND NOT EXISTS (SELECT FROM pg_catalog.pg_depend d
                                 WHERE d.classid = 'pg_catalog.pg_statistic_ext'::pg_catalog.regclass AND d.objid = s.oid AND d.deptype = 'e')
                 AND NOT EXISTS (SELECT FROM pg_catalog.pg_description d WHERE d.classoid = 'pg_catalog.pg_statistic_ext'::pg_catalog.regclass AND d.objoid = s.oid)
        FROM pg_catalog.pg_statistic_ext s
        JOIN pg_catalog.pg_namespace n ON n.oid = s.stxnamespace
        JOIN pg_catalog.pg_class c ON c.oid = s.stxrelid
        JOIN pg_catalog.pg_namespace t ON t.oid = c.relnamespace
        WHERE s.stxrelid = ANY ($1)
          AND ($2 OR s.stxstattarget = 0 OR EXISTS (SELECT FROM pg_catalog.pg_attribute a
                                                    WHERE a.attrelid = s.stxrelid AND a.attnum = ANY (s.stxkeys::pg_catalog.int2[]) AND a.attstattarget = 0))
        ORDER BY n.nspname, s.stxname
        """;

    // A prova por estado, depois da análise: o reltuples sai de -1 (o TRUNCATE da cópia o deixa assim; no 18, a limpeza antes
    // também) para 0 ou mais. No 15 a 17, a relação que a cópia não esvaziou, ou que o autovacuum analisou depois do TRUNCATE,
    // já não está em -1, e a prova não pega o pulo nela: lá vale a permissão conferida antes.
    private const string Analisadas = """
        SELECT n.nspname, c.relname, c.reltuples < 0, c.reltuples = 0
        FROM pg_catalog.pg_class c
        JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
        WHERE c.oid = ANY ($1)
        """;

    // As particionadas da árvore (a raiz e as do meio) com todas as folhas sem linhas depois da análise, ou sem folha: a análise
    // não grava nada nelas, e elas ficam com o que tinham.
    private const string ParticionadasSemLinhas = """
        SELECT n.nspname, c.relname
        FROM pg_catalog.pg_class c
        JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
        WHERE c.oid = ANY ($1) AND c.relkind = 'p'
          AND NOT EXISTS (SELECT FROM pg_catalog.pg_partition_tree(c.oid) t JOIN pg_catalog.pg_class f ON f.oid = t.relid
                          WHERE t.isleaf AND f.reltuples <> 0)
        """;

    // O que a análise não refaz, com a relação de cada um (o que é de relação sem linhas fica de fora): as colunas de alvo
    // zero, as estendidas com alvo zero ou sobre uma coluna de alvo zero, e os índices de expressão com uma coluna de alvo zero,
    // que não estão prontos, ou parciais sem nenhuma linha da amostra no predicado (a análise os deixa com reltuples 0 e não
    // grava nada neles; sonda s15). O índice de uma particionada fica de fora: o reltuples dele é sempre 0, e a estatística fica
    // no índice de cada partição (sonda s17). Com $2 (o banco limpou antes), as colunas e os índices ficaram sem estatística, e
    // só as estendidas, que a limpeza não alcança, guardam o conteúdo anterior.
    private const string NaoRefeitos = """
        SELECT 'c', n.nspname, c.relname, NULL, a.attname
        FROM pg_catalog.pg_attribute a
        JOIN pg_catalog.pg_class c ON c.oid = a.attrelid
        JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
        WHERE NOT $2 AND a.attrelid = ANY ($1) AND a.attnum > 0 AND NOT a.attisdropped AND a.attstattarget = 0
        UNION ALL
        SELECT 'o', n.nspname, c.relname, e.nspname, s.stxname
        FROM pg_catalog.pg_statistic_ext s
        JOIN pg_catalog.pg_namespace e ON e.oid = s.stxnamespace
        JOIN pg_catalog.pg_class c ON c.oid = s.stxrelid
        JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
        WHERE s.stxrelid = ANY ($1)
          AND (s.stxstattarget = 0 OR EXISTS (SELECT FROM pg_catalog.pg_attribute a
                                              WHERE a.attrelid = s.stxrelid AND a.attnum = ANY (s.stxkeys::pg_catalog.int2[]) AND a.attstattarget = 0))
        UNION ALL
        SELECT 'o', n.nspname, c.relname, n.nspname, i.relname
        FROM pg_catalog.pg_index x
        JOIN pg_catalog.pg_class i ON i.oid = x.indexrelid
        JOIN pg_catalog.pg_class c ON c.oid = x.indrelid
        JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
        WHERE NOT $2 AND x.indrelid = ANY ($1) AND x.indexprs IS NOT NULL AND i.relkind = 'i'
          AND (NOT x.indisready OR i.reltuples = 0 OR EXISTS (SELECT FROM pg_catalog.pg_attribute a WHERE a.attrelid = x.indexrelid AND a.attstattarget = 0))
        """;

    private static readonly NomeObjeto _objetosGrandes = new("pg_catalog", "pg_largeobject");

    private int _porLote;

    // O pg_clear_attribute_stats e o pg_clear_relation_stats existem do 18 em diante.
    public override bool LimpaEstatisticas => conexao.Versao >= 180000;

    // O "nunca baixar" fica no mesmo comando, no servidor: o valor atual não chega ao processo, e a janela entre ler e
    // ajustar é a menor possível. A ordem é a do próximo valor que sairia (o valor, mais um passo se já saiu), dos dois
    // lados, no sentido do incremento lido no mesmo comando, em numeric (sem estouro); o mesmo ponto não muda nada. O valor
    // vai como parâmetro; o setval devolve só se ajustou.
    protected override Task<bool> AjustarSequenceAsyncCore(NomeObjeto sequence, long valor, bool chamada, bool podeBaixar, CancellationToken cancelamento) =>
        NaTransacaoAsync(
            sequence,
            ErroDoAjuste,
            async transacao =>
            {
                uint oid;
                await using (var ler = TransacaoNoControle.Comando(conexao, Sequence, transacao, sequence.Esquema, sequence.Nome, valor))
                {
                    await using var leitor = await ler.ExecuteReaderAsync(cancelamento).ConfigureAwait(false);
                    if (!await leitor.ReadAsync(cancelamento).ConfigureAwait(false))
                    {
                        throw new IncognitoException(CodigosPostgreSql.SequenceInexistente, $"A sequence {sequence} não existe no destino, ou o nome é de outro objeto.");
                    }

                    if (!leitor.GetBoolean(1))
                    {
                        throw new IncognitoException(CodigosPostgreSql.AjusteForaDaFaixa, $"O valor pedido para a sequence {sequence} não cabe na faixa dela: ela ficou como estava.");
                    }

                    oid = leitor.GetFieldValue<uint>(0);
                }

                var citada = CitacaoPostgreSql.Citar(sequence);
                await using var ajustar = TransacaoNoControle.Comando(
                    conexao,
                    $"SELECT pg_catalog.setval($1::pg_catalog.regclass, $2, $3) IS NOT NULL FROM {citada} s, pg_catalog.pg_sequence q WHERE q.seqrelid = $1 AND ($4 OR ($2::pg_catalog.numeric + CASE WHEN $3 THEN q.seqincrement ELSE 0 END - s.last_value - CASE WHEN s.is_called THEN q.seqincrement ELSE 0 END) * q.seqincrement > 0)",
                    transacao,
                    oid,
                    valor,
                    chamada,
                    podeBaixar);
                return await ajustar.ExecuteScalarAsync(cancelamento).ConfigureAwait(false) is true;
            },
            cancelamento);

    // O lote vazio é o fim da varredura: aí, sem filtro, confere que não sobrou nenhum, nem de outro dono; e, onde o banco
    // limpa e o login é o dono do banco, limpa a estatística do armazenamento deles (no resto, ela fica: política do motor).
    protected override Task<LoteApagado> ApagarObjetosGrandesAsyncCore(long? depoisDe, CancellationToken cancelamento) =>
        NaTransacaoAsync(
            _objetosGrandes,
            ErroDosObjetosGrandes,
            async transacao =>
            {
                if (_porLote == 0)
                {
                    await using var cota = TransacaoNoControle.Comando(conexao, "SELECT pg_catalog.current_setting('max_locks_per_transaction')::integer", transacao);
                    _porLote = Math.Clamp((int)(await cota.ExecuteScalarAsync(cancelamento).ConfigureAwait(false))! - 16, 1, 1000);
                }

                await using (var apagar = TransacaoNoControle.Comando(conexao, LoteDeObjetosGrandes, transacao, depoisDe ?? 0L, _porLote))
                {
                    await using var leitor = await apagar.ExecuteReaderAsync(cancelamento).ConfigureAwait(false);
                    await leitor.ReadAsync(cancelamento).ConfigureAwait(false);
                    var apagados = leitor.GetInt32(0);
                    if (apagados > 0)
                    {
                        return new LoteApagado { Apagados = apagados, Ultimo = leitor.GetInt64(1), EstatisticaLimpa = false };
                    }
                }

                await using (var sobra = TransacaoNoControle.Comando(conexao, "SELECT EXISTS (SELECT 1 FROM pg_catalog.pg_largeobject_metadata)", transacao))
                {
                    if (await sobra.ExecuteScalarAsync(cancelamento).ConfigureAwait(false) is true)
                    {
                        throw new IncognitoException(CodigosPostgreSql.ObjetoGrandeQueSobra, "Sobrou large object no destino que o login não apaga: de outro dono, ou criado durante a finalização.");
                    }
                }

                // As três colunas limpas, ou nenhuma (o login não é dono do banco): a contagem diz qual.
                var limpa = false;
                if (LimpaEstatisticas)
                {
                    await using var limpar = TransacaoNoControle.Comando(conexao, LimparEstatisticaDosObjetosGrandes, transacao);
                    limpa = await limpar.ExecuteScalarAsync(cancelamento).ConfigureAwait(false) is 3L;
                }

                return new LoteApagado { Apagados = 0, Ultimo = null, EstatisticaLimpa = limpa };
            },
            cancelamento);

    // Nunca CONCURRENTLY. A view que lê outra ainda sem dados não muda e sai adiada: o motor tenta de novo depois.
    protected override Task<SituacaoVisao> AtualizarVisaoAsyncCore(NomeObjeto visao, bool comDados, CancellationToken cancelamento) =>
        NaTransacaoAsync(
            visao,
            ErroDaVisao,
            async transacao =>
            {
                bool leNaoPopulada;
                await using (var ler = TransacaoNoControle.Comando(conexao, Visao, transacao, visao.Esquema, visao.Nome))
                {
                    await using var leitor = await ler.ExecuteReaderAsync(cancelamento).ConfigureAwait(false);
                    await leitor.ReadAsync(cancelamento).ConfigureAwait(false);
                    if (!leitor.GetBoolean(0))
                    {
                        throw new IncognitoException(CodigosPostgreSql.VisaoInexistente, $"A materialized view {visao} não existe no destino.");
                    }

                    if (leitor.GetBoolean(1))
                    {
                        throw new IncognitoException(CodigosPostgreSql.VisaoRemota, $"A materialized view {visao} lê uma tabela estrangeira: atualizá-la traria dado de outro servidor.");
                    }

                    leNaoPopulada = leitor.GetBoolean(2);
                }

                await RecusarEstrangeiraAsync(transacao, cancelamento).ConfigureAwait(false);
                await transacao.SaveAsync("visao", cancelamento).ConfigureAwait(false);
                try
                {
                    await using var atualizar = TransacaoNoControle.Comando(
                        conexao, $"REFRESH MATERIALIZED VIEW {CitacaoPostgreSql.Citar(visao)} WITH {(comDados ? "DATA" : "NO DATA")}", transacao);
                    await atualizar.ExecuteNonQueryAsync(cancelamento).ConfigureAwait(false);
                    return SituacaoVisao.Atualizada;
                }
                // O mesmo SQLSTATE vem de outras causas (o lastval sem valor na sessão, a estrangeira que uma função lê): só é
                // adiamento quando o catálogo mostra uma view lida ainda sem dados.
                catch (PostgresException erro) when (comDados && leNaoPopulada && erro.SqlState == PostgresErrorCodes.ObjectNotInPrerequisiteState)
                {
                    await transacao.RollbackAsync("visao", cancelamento).ConfigureAwait(false);
                    return SituacaoVisao.Adiada;
                }
            },
            cancelamento);

    // A permissão é conferida antes, e a análise provada depois pelo estado: o aviso do banco não decide (a estendida sobre
    // coluna de alvo zero também avisa, com a mesma severidade). Numa particionada, a análise desce às partições; nas
    // tabelas comuns, do 18 em diante, ONLY, para não descer às herdeiras (antes do 18, ela não desce). Onde o banco limpa,
    // limpa antes, na mesma transação, cada relação da árvore (a partição vazia não é limpa pela raiz): o que a análise
    // não refaz fica sem estatística, em vez de com a anterior.
    protected override Task<EstatisticasAtualizadas> AtualizarEstatisticasAsyncCore(NomeObjeto alvo, CancellationToken cancelamento) =>
        NaTransacaoAsync(
            alvo,
            ErroDasEstatisticas,
            async transacao =>
            {
                var (particionada, tabela, analisadas, guardam) = await LerAlvoAsync(alvo, transacao, NaoAtualizadas, cancelamento).ConfigureAwait(false);
                var limpa = LimpaEstatisticas;
                if (limpa)
                {
                    await using var colunasAntes = TransacaoNoControle.Comando(conexao, LimparColunas, transacao, guardam, true);
                    await colunasAntes.ExecuteScalarAsync(cancelamento).ConfigureAwait(false);
                    await using var relacoesAntes = TransacaoNoControle.Comando(conexao, LimparRelacoes, transacao, guardam);
                    await relacoesAntes.ExecuteScalarAsync(cancelamento).ConfigureAwait(false);
                }

                await RecusarEstrangeiraAsync(transacao, cancelamento).ConfigureAwait(false);
                var forma = tabela && conexao.Versao >= 180000 ? "ANALYZE ONLY" : "ANALYZE";
                await using (var analisar = TransacaoNoControle.Comando(conexao, $"{forma} {CitacaoPostgreSql.Citar(alvo)}", transacao))
                {
                    await analisar.ExecuteNonQueryAsync(cancelamento).ConfigureAwait(false);
                }

                var comLinhas = new List<uint>();
                var semLinhas = new List<NomeObjeto>();
                await using (var estado = TransacaoNoControle.Comando(conexao, Analisadas, transacao, analisadas))
                {
                    await using var leitor = await estado.ExecuteReaderAsync(cancelamento).ConfigureAwait(false);
                    var indice = 0;
                    while (await leitor.ReadAsync(cancelamento).ConfigureAwait(false))
                    {
                        if (leitor.GetBoolean(2))
                        {
                            throw NaoAtualizadas(alvo);
                        }

                        if (leitor.GetBoolean(3))
                        {
                            semLinhas.Add(new NomeObjeto(leitor.GetString(0), leitor.GetString(1)));
                        }

                        indice++;
                    }

                    if (indice != analisadas.Length)
                    {
                        throw NaoAtualizadas(alvo);
                    }
                }

                // A particionada (a raiz ou uma do meio) sem linha em nenhuma folha também terminou sem linhas.
                if (particionada)
                {
                    await using var particionadas = TransacaoNoControle.Comando(conexao, ParticionadasSemLinhas, transacao, guardam);
                    await using var leitor = await particionadas.ExecuteReaderAsync(cancelamento).ConfigureAwait(false);
                    while (await leitor.ReadAsync(cancelamento).ConfigureAwait(false))
                    {
                        semLinhas.Add(new NomeObjeto(leitor.GetString(0), leitor.GetString(1)));
                    }
                }

                var colunas = new List<ReferenciaColuna>();
                var objetos = new List<NomeObjeto>();
                await using (var naoRefeitos = TransacaoNoControle.Comando(conexao, NaoRefeitos, transacao, guardam, limpa))
                {
                    await using var leitor = await naoRefeitos.ExecuteReaderAsync(cancelamento).ConfigureAwait(false);
                    while (await leitor.ReadAsync(cancelamento).ConfigureAwait(false))
                    {
                        var relacao = new NomeObjeto(leitor.GetString(1), leitor.GetString(2));
                        if (semLinhas.Contains(relacao))
                        {
                            continue;
                        }

                        if (leitor.GetString(0) == "c")
                        {
                            colunas.Add(new ReferenciaColuna(relacao, leitor.GetString(4)));
                        }
                        else
                        {
                            // Uma estendida e um índice podem ter o mesmo nome no mesmo esquema: o nome vai uma vez.
                            var objeto = new NomeObjeto(leitor.GetString(3), leitor.GetString(4));
                            if (!objetos.Contains(objeto))
                            {
                                objetos.Add(objeto);
                            }
                        }
                    }
                }

                return new EstatisticasAtualizadas { SemLinhas = semLinhas, ColunasNaoRefeitas = colunas, ObjetosNaoRefeitos = objetos };
            },
            cancelamento);

    // Analisar: MAINTAIN do 17 em diante (o dono e o pg_maintain o têm); antes, ser o dono; o dono do banco sempre.
    private string PodeAnalisar => conexao.Versao >= 170000
        ? "pg_catalog.has_table_privilege(c.oid, 'MAINTAIN') OR pg_catalog.pg_has_role((SELECT d.datdba FROM pg_catalog.pg_database d WHERE d.datname = pg_catalog.current_database()), 'USAGE')"
        : "pg_catalog.pg_has_role(c.relowner, 'USAGE') OR pg_catalog.pg_has_role((SELECT d.datdba FROM pg_catalog.pg_database d WHERE d.datname = pg_catalog.current_database()), 'USAGE')";

    // Só do 18 em diante (a base recusa antes). As colunas e os índices de expressão, pelo pg_clear_attribute_stats; as
    // estendidas, que ele não alcança, recriadas iguais e sem conteúdo (DROP e CREATE na mesma transação), a partir do
    // catálogo. A que não se recria (com expressão, de outro dono, com comentário) volta na lista, com o conteúdo anterior.
    protected override Task<IReadOnlyList<NomeObjeto>> LimparEstatisticasAsyncCore(NomeObjeto alvo, AlcanceLimpeza alcance, CancellationToken cancelamento) =>
        NaTransacaoAsync<IReadOnlyList<NomeObjeto>>(
            alvo,
            ErroDaLimpeza,
            async transacao =>
            {
                var (_, _, _, guardam) = await LerAlvoAsync(alvo, transacao, NaoLimpas, cancelamento).ConfigureAwait(false);
                var tudo = alcance == AlcanceLimpeza.Tudo;
                await using (var colunas = TransacaoNoControle.Comando(conexao, LimparColunas, transacao, guardam, tudo))
                {
                    await colunas.ExecuteScalarAsync(cancelamento).ConfigureAwait(false);
                }

                var recriar = new List<(NomeObjeto Estatistica, NomeObjeto Tabela, string Tipos, string Colunas, short? Alvo)>();
                var naoLimpas = new List<NomeObjeto>();
                await using (var estendidas = TransacaoNoControle.Comando(conexao, Estendidas, transacao, guardam, tudo))
                {
                    await using var leitor = await estendidas.ExecuteReaderAsync(cancelamento).ConfigureAwait(false);
                    while (await leitor.ReadAsync(cancelamento).ConfigureAwait(false))
                    {
                        var estatistica = new NomeObjeto(leitor.GetString(0), leitor.GetString(1));
                        if (!leitor.GetBoolean(9))
                        {
                            naoLimpas.Add(estatistica);
                            continue;
                        }

                        string[] tipos = [.. new[] { (leitor.GetBoolean(4), "ndistinct"), (leitor.GetBoolean(5), "dependencies"), (leitor.GetBoolean(6), "mcv") }
                            .Where(tipo => tipo.Item1).Select(tipo => tipo.Item2)];
                        recriar.Add((
                            estatistica,
                            new NomeObjeto(leitor.GetString(2), leitor.GetString(3)),
                            string.Join(", ", tipos),
                            string.Join(", ", leitor.GetFieldValue<string[]>(7).Select(CitacaoPostgreSql.Citar)),
                            leitor.IsDBNull(8) ? null : leitor.GetInt16(8)));
                    }
                }

                foreach (var (estatistica, tabela, tipos, colunas, alvoDaEstendida) in recriar)
                {
                    var citada = CitacaoPostgreSql.Citar(estatistica);
                    await using (var apagar = TransacaoNoControle.Comando(conexao, $"DROP STATISTICS {citada}", transacao))
                    {
                        await apagar.ExecuteNonQueryAsync(cancelamento).ConfigureAwait(false);
                    }

                    await using (var criar = TransacaoNoControle.Comando(conexao, $"CREATE STATISTICS {citada} ({tipos}) ON {colunas} FROM {CitacaoPostgreSql.Citar(tabela)}", transacao))
                    {
                        await criar.ExecuteNonQueryAsync(cancelamento).ConfigureAwait(false);
                    }

                    // O alvo é um número do catálogo; o padrão (nulo) é o que o CREATE já deixa.
                    if (alvoDaEstendida is { } numero)
                    {
                        await using var alvoDeNovo = TransacaoNoControle.Comando(
                            conexao, $"ALTER STATISTICS {citada} SET STATISTICS {numero.ToString(CultureInfo.InvariantCulture)}", transacao);
                        await alvoDeNovo.ExecuteNonQueryAsync(cancelamento).ConfigureAwait(false);
                    }
                }

                return naoLimpas;
            },
            cancelamento);

    // O alvo das estatísticas, conferido: existe, não chega a outro servidor e o login o trata, com as partições numa
    // particionada. Devolve se é particionada, se é tabela comum, as relações que a análise trata e as que guardam
    // estatística dele.
    private async Task<(bool Particionada, bool Tabela, uint[] Analisadas, uint[] Guardam)> LerAlvoAsync(
        NomeObjeto alvo, NpgsqlTransaction transacao, Func<NomeObjeto, IncognitoException> semPermissao, CancellationToken cancelamento)
    {
        await using var ler = TransacaoNoControle.Comando(conexao, AlvoDasEstatisticas.Replace("{{PodeAnalisar}}", PodeAnalisar, StringComparison.Ordinal), transacao, alvo.Esquema, alvo.Nome);
        await using var leitor = await ler.ExecuteReaderAsync(cancelamento).ConfigureAwait(false);
        if (!await leitor.ReadAsync(cancelamento).ConfigureAwait(false))
        {
            throw new IncognitoException(CodigosPostgreSql.AlvoDasEstatisticasInexistente, $"A tabela ou a materialized view {alvo} não existe no destino.");
        }

        if (leitor.GetBoolean(1))
        {
            throw new IncognitoException(CodigosPostgreSql.AlvoDasEstatisticasRemoto, $"{alvo} tem uma descendente estrangeira: tratar as estatísticas dela traria ou deixaria dado de outro servidor.");
        }

        if (!leitor.GetBoolean(3))
        {
            throw semPermissao(alvo);
        }

        return (leitor.GetBoolean(0), leitor.GetBoolean(4), leitor.GetFieldValue<uint[]>(2), leitor.GetFieldValue<uint[]>(5));
    }

    private static IncognitoException? ErroDoAjuste(PostgresException erro, NomeObjeto sequence) => erro.SqlState switch
    {
        PostgresErrorCodes.InsufficientPrivilege => new(CodigosPostgreSql.SequenceNaoAjustada, $"O login do destino não lê e ajusta a sequence {sequence}: faltam o SELECT e o UPDATE nela, ou o USAGE no esquema."),
        PostgresErrorCodes.UndefinedTable => new(CodigosPostgreSql.SequenceInexistente, $"A sequence {sequence} não existe mais no destino."),
        _ => null,
    };

    private static IncognitoException? ErroDosObjetosGrandes(PostgresException erro, NomeObjeto objeto) => erro.SqlState switch
    {
        PostgresErrorCodes.OutOfMemory => new(CodigosPostgreSql.TravasDemais, "A tabela de travas (max_locks_per_transaction) ou a memória do servidor se esgotou num lote de large objects."),
        PostgresErrorCodes.InsufficientPrivilege => new(CodigosPostgreSql.ObjetoGrandeQueSobra, "O login não apaga um large object do destino."),
        _ => null,
    };

    private static IncognitoException? ErroDaVisao(PostgresException erro, NomeObjeto visao) => erro.SqlState switch
    {
        PostgresErrorCodes.InsufficientPrivilege => new(CodigosPostgreSql.VisaoNaoAtualizada, $"O login do destino não atualiza a materialized view {visao}, ou o dono dela não lê uma tabela que ela lê."),
        PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.UndefinedFunction or PostgresErrorCodes.UndefinedObject or PostgresErrorCodes.InvalidSchemaName =>
            new(CodigosPostgreSql.FuncaoDependeDoCaminho, $"A materialized view {visao} chama uma função que o caminho de busca fixo não acha, ou um objeto que ela lê sumiu no meio: qualifique os nomes no corpo dela."),
        { } estado when estado.StartsWith("22", StringComparison.Ordinal) || estado.StartsWith("23", StringComparison.Ordinal)
            || estado is PostgresErrorCodes.ProgramLimitExceeded or PostgresErrorCodes.DiskFull or PostgresErrorCodes.ObjectNotInPrerequisiteState =>
            new(CodigosPostgreSql.ConsultaDaVisaoFalhou, $"A consulta da materialized view {visao} falhou no servidor (por um dado, uma restrição, um limite, um estado da sessão, ou uma tabela estrangeira lida por uma função): ela ficou como estava."),
        _ => null,
    };

    private static IncognitoException NaoAtualizadas(NomeObjeto alvo) =>
        new(CodigosPostgreSql.EstatisticasNaoAtualizadas, $"As estatísticas de {alvo} não foram atualizadas: o login não analisa a tabela ou uma partição dela, ou o banco a pulou.");

    private static IncognitoException NaoLimpas(NomeObjeto alvo) =>
        new(CodigosPostgreSql.EstatisticasNaoLimpas, $"As estatísticas de {alvo} não foram limpas: o login não as trata na tabela ou numa partição dela.");

    private static IncognitoException? ErroDaLimpeza(PostgresException erro, NomeObjeto alvo) => erro.SqlState switch
    {
        PostgresErrorCodes.InsufficientPrivilege => NaoLimpas(alvo),
        { } estado when estado.StartsWith("22", StringComparison.Ordinal) => NaoLimpas(alvo),
        _ => null,
    };

    private static IncognitoException? ErroDasEstatisticas(PostgresException erro, NomeObjeto alvo) => erro.SqlState switch
    {
        PostgresErrorCodes.InsufficientPrivilege => NaoAtualizadas(alvo),
        PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.UndefinedFunction or PostgresErrorCodes.UndefinedObject or PostgresErrorCodes.InvalidSchemaName =>
            new(CodigosPostgreSql.FuncaoDependeDoCaminho, $"Um índice de expressão, uma estendida ou o tipo de uma coluna de {alvo} chama uma função que o caminho de busca fixo não acha, ou um objeto dela sumiu no meio: qualifique os nomes."),
        { } estado when estado.StartsWith("22", StringComparison.Ordinal) || estado is PostgresErrorCodes.ObjectNotInPrerequisiteState =>
            new(CodigosPostgreSql.EstatisticasNaoAtualizadas, $"As estatísticas de {alvo} não foram atualizadas: uma expressão de índice ou de estendida falhou no servidor (por um dado, ou por uma tabela estrangeira lida por uma função)."),
        _ => null,
    };

    // Do 15.8, do 16.4 e do 17 em diante, o servidor recusa até o fim da transação a tabela estrangeira que uma função lê (no
    // corpo da view ou na expressão de um índice ou de uma estendida), que o catálogo não mostra; a recusa sai com 55000.
    private async Task RecusarEstrangeiraAsync(NpgsqlTransaction transacao, CancellationToken cancelamento)
    {
        var recusa = LeitorDadosOrigemPostgreSql.RecusaDeEstrangeira(conexao.Versao);
        if (recusa.Length > 0)
        {
            await using var comando = TransacaoNoControle.Comando(conexao, recusa, transacao);
            await comando.ExecuteNonQueryAsync(cancelamento).ConfigureAwait(false);
        }
    }

    // Uma operação: a transação comum e a tradução por SQLSTATE, com o que é próprio dela antes. O cancelamento de quem chama
    // sai como cancelamento novo, sem a falha do banco (que traz o texto e o contexto do servidor).
    private async Task<T> NaTransacaoAsync<T>(
        NomeObjeto objeto, Func<PostgresException, NomeObjeto, IncognitoException?> erros, Func<NpgsqlTransaction, Task<T>> trabalho, CancellationToken cancelamento)
    {
        lancarSeDescartado();
        try
        {
            return await TransacaoNoControle.ExecutarAsync(
                conexao, bloqueio, "A finalização", "O bloqueio de execução do destino se perdeu: a finalização não foi feita.", trabalho, cancelamento).ConfigureAwait(false);
        }
        catch (Exception erro) when (cancelamento.IsCancellationRequested && erro is OperationCanceledException or NpgsqlException or IOException)
        {
            throw new OperationCanceledException(cancelamento);
        }
        catch (PostgresException erro)
        {
            throw erros(erro, objeto) ?? erro.SqlState switch
            {
                PostgresErrorCodes.LockNotAvailable or PostgresErrorCodes.DeadlockDetected =>
                    new IncognitoException(CodigosPostgreSql.ObjetoEmUso, $"{objeto} estava em uso por outra sessão, e a finalização não esperou mais de 5 s: nada da operação ficou."),
                _ => Falhou(objeto),
            };
        }
        catch (NpgsqlException)
        {
            throw Falhou(objeto);
        }
    }

    private static IncognitoException Falhou(NomeObjeto objeto) =>
        new(CodigosPostgreSql.FinalizacaoFalhou, $"A finalização de {objeto} falhou no servidor, ou a conexão caiu.");
}
