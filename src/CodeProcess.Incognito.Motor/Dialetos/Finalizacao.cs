using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace CodeProcess.Incognito.Dialetos;

/// <summary>O que aconteceu com a materialized view que se pediu para atualizar.</summary>
[Experimental(ContratoExperimental.Diagnostico)]
public enum SituacaoVisao
{
    /// <summary>Não informada: o motor recusa o resultado.</summary>
    Indefinida = 0,

    /// <summary>A view foi atualizada, com os dados ou sem eles, como se pediu.</summary>
    Atualizada = 1,

    /// <summary>A view lê outra ainda sem dados e ficou como estava: o motor tenta de novo depois. Só quando se pediu com dados.</summary>
    Adiada = 2,
}

/// <summary>Quais estatísticas de uma tabela ou materialized view se limpam.</summary>
[Experimental(ContratoExperimental.Diagnostico)]
public enum AlcanceLimpeza
{
    /// <summary>Todas: o alvo terminou sem linhas.</summary>
    Tudo = 0,

    /// <summary>Só as que a atualização não refaz, num alvo que tem linhas.</summary>
    SoONaoRefeito = 1,
}

/// <summary>O que um lote de large objects apagou. O identificador não aparece no texto do objeto, no depurador nem em exceção.</summary>
[Experimental(ContratoExperimental.Diagnostico)]
[DebuggerDisplay(nameof(LoteApagado))]
public sealed class LoteApagado
{
    private readonly int _apagados;

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    private readonly long? _ultimo;

    /// <summary>Quantos o lote apagou.</summary>
    public required int Apagados
    {
        get => _apagados;
        init => _apagados = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(Apagados), "A contagem não pode ser negativa.");
    }

    /// <summary>
    /// Até onde o lote foi, para o seguinte continuar; nulo no fim da varredura, quando não sobra nenhum no banco. Obrigatório:
    /// o fim é dito pelo dialeto, nunca herdado do padrão.
    /// </summary>
    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    public required long? Ultimo
    {
        get => _ultimo;
        init => _ultimo = value is not < 0 ? value : throw new ArgumentOutOfRangeException(nameof(Ultimo), "O identificador não pode ser negativo.");
    }

    /// <summary>
    /// Se o dialeto limpou a estatística que o banco guarda do conteúdo dos large objects. Só no fim da varredura (<see cref="Ultimo"/>
    /// nulo) pode ser verdadeiro; falso quando ela pode ter ficado (o banco não limpa, ou o login não pode), e o motor avisa.
    /// Obrigatório: a limpeza é dita pelo dialeto, nunca herdada do padrão.
    /// </summary>
    public required bool EstatisticaLimpa { get; init; }

    /// <summary>A contagem, sem o identificador.</summary>
    /// <returns>O texto.</returns>
    public override string ToString() => $"{nameof(LoteApagado)} ({Apagados} apagados)";
}

/// <summary>
/// O que a atualização das estatísticas deixou por refazer: só nomes, nunca o conteúdo. As três listas são obrigatórias: a vazia
/// é dita pelo dialeto, nunca herdada do padrão. Onde o banco limpa (<see cref="FinalizacaoDestino.LimpaEstatisticas"/>), o
/// que a atualização limpou antes e não refez fica sem estatística e não entra nas listas de não refeitos: só entra o que ainda
/// guarda o conteúdo anterior (no PostgreSQL 18, as estendidas, que a limpeza das colunas não alcança).
/// </summary>
[Experimental(ContratoExperimental.Diagnostico)]
public sealed class EstatisticasAtualizadas
{
    private readonly IReadOnlyList<NomeObjeto> _semLinhas = [];
    private readonly IReadOnlyList<ReferenciaColuna> _colunasNaoRefeitas = [];
    private readonly IReadOnlyList<NomeObjeto> _objetosNaoRefeitos = [];

    /// <summary>
    /// O alvo, as partições (também as particionadas do meio da árvore) e as filhas dele que terminaram sem linha, cada um uma
    /// vez: a análise não grava nada neles, e eles ficam com o que tinham.
    /// </summary>
    public required IReadOnlyList<NomeObjeto> SemLinhas { get => _semLinhas; init => _semLinhas = Lista.Copiar(value, nameof(SemLinhas)); }

    /// <summary>As colunas cuja estatística a atualização não refez, cada uma uma vez.</summary>
    public required IReadOnlyList<ReferenciaColuna> ColunasNaoRefeitas
    {
        get => _colunasNaoRefeitas;
        init => _colunasNaoRefeitas = Lista.Copiar(value, nameof(ColunasNaoRefeitas));
    }

    /// <summary>
    /// As estatísticas estendidas e os índices de expressão que a atualização não refez (também o parcial sem nenhuma linha da
    /// amostra no predicado), cada um uma vez.
    /// </summary>
    public required IReadOnlyList<NomeObjeto> ObjetosNaoRefeitos
    {
        get => _objetosNaoRefeitos;
        init => _objetosNaoRefeitos = Lista.Copiar(value, nameof(ObjetosNaoRefeitos));
    }

    /// <summary>As contagens, sem os nomes.</summary>
    /// <returns>O texto.</returns>
    public override string ToString() =>
        $"{nameof(EstatisticasAtualizadas)} ({SemLinhas.Count} sem linhas, {ColunasNaoRefeitas.Count} colunas e {ObjetosNaoRefeitos.Count} objetos não refeitos)";
}

/// <summary>
/// A finalização do destino, depois da cópia: as sequences, e o que o banco guarda fora das tabelas copiadas e ainda pode ter
/// dado anterior (os large objects, as materialized views e as estatísticas). A base confere os argumentos e recusa uma operação
/// em paralelo com outra.
/// </summary>
/// <remarks>
/// <para>
/// Regras do contrato: toda operação exige a concessão viva do bloqueio desta instância do destino
/// (<see cref="BloqueioExecucao"/>) e a confere na própria transação; sem ela, lança <see cref="InvalidOperationException"/>.
/// Usa a conexão de controle, espera por uma trava em tempo limitado e responde ao cancelamento. Cada operação é uma transação
/// só, e falha no meio, nada fica; a exceção é o ajuste da sequence, que o banco pode não desfazer.
/// </para>
/// <para>
/// A operação que o banco pula, mesmo em silêncio ou só com um aviso, é falha: o dado anterior nunca passa por refeito ou
/// limpo. Nada se lê de outro servidor: o alvo que chega a uma tabela estrangeira é recusado.
/// </para>
/// <para>
/// O valor da sequence, o texto do servidor, a definição de uma estatística ou de uma view e o conteúdo delas não aparecem em
/// nenhuma exceção (nem na interna ou nos dados dela), mensagem ou registro: a falha diz só o nome do objeto. O motor traduz
/// qualquer exceção desta parte só com o código.
/// </para>
/// </remarks>
[Experimental(ContratoExperimental.Diagnostico)]
public abstract class FinalizacaoDestino
{
    private int _ocupada;

    /// <summary>
    /// Se este banco limpa estatísticas sem alterar as colunas (o PostgreSQL 18). Não usa o banco nem a concessão: o
    /// <c>planejar</c> a lê.
    /// </summary>
    public abstract bool LimpaEstatisticas { get; }

    /// <summary>
    /// Ajusta o valor atual de uma sequence. O valor fora da faixa dela é falha, e a sequence fica como estava. O ajuste pode
    /// não ser transacional: uma falha depois dele não o desfaz.
    /// </summary>
    /// <param name="sequence">A sequence, como o catálogo a guarda.</param>
    /// <param name="valor">O valor, escolhido pelo motor.</param>
    /// <param name="chamada">Se o valor já saiu da sequence: o próximo é o seguinte; senão, o próprio valor.</param>
    /// <param name="podeBaixar">
    /// Se o valor pode ficar atrás do atual, no sentido do incremento. Sem isso, o dialeto compara com o atual (o que exige lê-lo)
    /// e não muda a sequence que já está no mesmo ponto ou adiante. A ordem é a do próximo valor que sairia: o mesmo valor
    /// ainda não chamado fica atrás do mesmo valor já chamado, e o ajuste que só o marca como chamado anda para a frente.
    /// </param>
    /// <param name="cancelamento">Cancela o ajuste.</param>
    /// <returns>
    /// Se a sequence foi ajustada; falso só quando <paramref name="podeBaixar"/> é falso e ela já estava no mesmo ponto ou adiante.
    /// </returns>
    /// <exception cref="ArgumentNullException">Sequence nula.</exception>
    /// <exception cref="InvalidOperationException">Esta instância não tem a concessão viva do bloqueio, ou outra operação está em curso.</exception>
    /// <exception cref="OperationCanceledException">Cancelado pelo chamador.</exception>
    public Task<bool> AjustarSequenceAsync(NomeObjeto sequence, long valor, bool chamada, bool podeBaixar, CancellationToken cancelamento)
    {
        ArgumentNullException.ThrowIfNull(sequence);
        return NaVezAsync(() => AjustarSequenceAsyncCore(sequence, valor, chamada, podeBaixar, cancelamento));
    }

    /// <summary>
    /// Apaga um lote dos large objects do banco e confirma. O tamanho do lote é do dialeto. No fim da varredura o dialeto confere
    /// que não sobrou nenhum, nem de outro dono: se sobrou, é falha. Onde o banco limpa (<see cref="LimpaEstatisticas"/>) e o
    /// login pode, o fim da varredura também limpa a estatística que o banco guarda do conteúdo deles; senão, ela fica. O lote do
    /// fim diz qual dos dois (<see cref="LoteApagado.EstatisticaLimpa"/>).
    /// </summary>
    /// <param name="depoisDe">Até onde o lote anterior foi; nulo no primeiro.</param>
    /// <param name="cancelamento">Cancela o lote.</param>
    /// <returns>O que o lote apagou e até onde foi.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="depoisDe"/> negativo.</exception>
    /// <exception cref="InvalidOperationException">Esta instância não tem a concessão viva do bloqueio, ou outra operação está em curso.</exception>
    /// <exception cref="OperationCanceledException">Cancelado pelo chamador.</exception>
    public Task<LoteApagado> ApagarObjetosGrandesAsync(long? depoisDe, CancellationToken cancelamento)
    {
        // Texto constante: o número é o identificador de um large object.
        if (depoisDe is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(depoisDe), "O identificador não pode ser negativo.");
        }

        return NaVezAsync(() => ApagarObjetosGrandesAsyncCore(depoisDe, cancelamento));
    }

    /// <summary>
    /// Atualiza uma materialized view: com dados, lendo-os de novo; sem dados, esvaziando-a. A que falha fica como estava.
    /// </summary>
    /// <param name="visao">A view, como o catálogo a guarda.</param>
    /// <param name="comDados">Se a view fica com os dados de agora; senão, vazia e não populada.</param>
    /// <param name="cancelamento">Cancela a atualização.</param>
    /// <returns>Se foi atualizada, ou adiada por ler outra ainda sem dados.</returns>
    /// <exception cref="ArgumentNullException">View nula.</exception>
    /// <exception cref="InvalidOperationException">Esta instância não tem a concessão viva do bloqueio, ou outra operação está em curso.</exception>
    /// <exception cref="OperationCanceledException">Cancelado pelo chamador.</exception>
    public Task<SituacaoVisao> AtualizarVisaoAsync(NomeObjeto visao, bool comDados, CancellationToken cancelamento)
    {
        ArgumentNullException.ThrowIfNull(visao);
        return NaVezAsync(() => AtualizarVisaoAsyncCore(visao, comDados, cancelamento));
    }

    /// <summary>
    /// Refaz as estatísticas de uma tabela (numa particionada, com as partições) ou de uma materialized view. Onde o banco limpa
    /// (<see cref="LimpaEstatisticas"/>), limpa antes e refaz na mesma transação.
    /// </summary>
    /// <param name="alvo">A tabela ou a view, como o catálogo a guarda.</param>
    /// <param name="cancelamento">Cancela a atualização.</param>
    /// <returns>O que não foi refeito e ainda pode ter o conteúdo anterior.</returns>
    /// <exception cref="ArgumentNullException">Alvo nulo.</exception>
    /// <exception cref="InvalidOperationException">Esta instância não tem a concessão viva do bloqueio, ou outra operação está em curso.</exception>
    /// <exception cref="OperationCanceledException">Cancelado pelo chamador.</exception>
    public Task<EstatisticasAtualizadas> AtualizarEstatisticasAsync(NomeObjeto alvo, CancellationToken cancelamento)
    {
        ArgumentNullException.ThrowIfNull(alvo);
        return NaVezAsync(() => AtualizarEstatisticasAsyncCore(alvo, cancelamento));
    }

    /// <summary>
    /// Limpa as estatísticas de uma tabela ou de uma materialized view, sem refazê-las; só onde o banco limpa
    /// (<see cref="LimpaEstatisticas"/>). As estendidas são recriadas iguais, sem conteúdo.
    /// </summary>
    /// <param name="alvo">A tabela ou a view, como o catálogo a guarda.</param>
    /// <param name="alcance">Quais estatísticas.</param>
    /// <param name="cancelamento">Cancela a limpeza.</param>
    /// <returns>
    /// O que o dialeto não pôde limpar e ainda guarda o conteúdo anterior (no PostgreSQL, só estendidas: o resto é limpo ou a
    /// operação falha), cada um uma vez; vazia se nenhum.
    /// </returns>
    /// <exception cref="ArgumentNullException">Alvo nulo.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Alcance desconhecido.</exception>
    /// <exception cref="InvalidOperationException">
    /// Este banco não limpa estatísticas, esta instância não tem a concessão viva do bloqueio, ou outra operação está em curso.
    /// </exception>
    /// <exception cref="OperationCanceledException">Cancelado pelo chamador.</exception>
    public Task<IReadOnlyList<NomeObjeto>> LimparEstatisticasAsync(NomeObjeto alvo, AlcanceLimpeza alcance, CancellationToken cancelamento)
    {
        ArgumentNullException.ThrowIfNull(alvo);
        if (!Enum.IsDefined(alcance))
        {
            throw new ArgumentOutOfRangeException(nameof(alcance));
        }

        return LimpaEstatisticas
            ? NaVezAsync(() => LimparEstatisticasAsyncCore(alvo, alcance, cancelamento))
            : throw new InvalidOperationException("Este banco não limpa estatísticas.");
    }

    /// <summary>O ajuste da sequence, com o nome conferido; nunca em paralelo.</summary>
    /// <param name="sequence">A sequence.</param>
    /// <param name="valor">O valor.</param>
    /// <param name="chamada">Se o valor já saiu da sequence.</param>
    /// <param name="podeBaixar">Se o valor pode ficar atrás do atual.</param>
    /// <param name="cancelamento">Cancela o ajuste.</param>
    /// <returns>Se a sequence foi ajustada.</returns>
    protected abstract Task<bool> AjustarSequenceAsyncCore(NomeObjeto sequence, long valor, bool chamada, bool podeBaixar, CancellationToken cancelamento);

    /// <summary>Um lote dos large objects; nunca em paralelo.</summary>
    /// <param name="depoisDe">Até onde o lote anterior foi; nulo no primeiro.</param>
    /// <param name="cancelamento">Cancela o lote.</param>
    /// <returns>O que o lote apagou.</returns>
    protected abstract Task<LoteApagado> ApagarObjetosGrandesAsyncCore(long? depoisDe, CancellationToken cancelamento);

    /// <summary>A atualização da view, com o nome conferido; nunca em paralelo.</summary>
    /// <param name="visao">A view.</param>
    /// <param name="comDados">Se fica com os dados de agora.</param>
    /// <param name="cancelamento">Cancela a atualização.</param>
    /// <returns>Se foi atualizada ou adiada.</returns>
    protected abstract Task<SituacaoVisao> AtualizarVisaoAsyncCore(NomeObjeto visao, bool comDados, CancellationToken cancelamento);

    /// <summary>A atualização das estatísticas, com o nome conferido; nunca em paralelo.</summary>
    /// <param name="alvo">A tabela ou a view.</param>
    /// <param name="cancelamento">Cancela a atualização.</param>
    /// <returns>O que não foi refeito.</returns>
    protected abstract Task<EstatisticasAtualizadas> AtualizarEstatisticasAsyncCore(NomeObjeto alvo, CancellationToken cancelamento);

    /// <summary>A limpeza das estatísticas, com os argumentos conferidos e só onde o banco limpa; nunca em paralelo.</summary>
    /// <param name="alvo">A tabela ou a view.</param>
    /// <param name="alcance">Quais estatísticas.</param>
    /// <param name="cancelamento">Cancela a limpeza.</param>
    /// <returns>O que não pôde ser limpo.</returns>
    protected abstract Task<IReadOnlyList<NomeObjeto>> LimparEstatisticasAsyncCore(NomeObjeto alvo, AlcanceLimpeza alcance, CancellationToken cancelamento);

    // Uma operação por vez: a conexão é uma só, e duas em paralelo se misturariam na mesma transação.
    private async Task<T> NaVezAsync<T>(Func<Task<T>> operacao)
    {
        if (Interlocked.Exchange(ref _ocupada, 1) != 0)
        {
            throw new InvalidOperationException("A finalização já está numa operação: uma operação por vez.");
        }

        try
        {
            return await operacao().ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _ocupada, 0);
        }
    }
}
