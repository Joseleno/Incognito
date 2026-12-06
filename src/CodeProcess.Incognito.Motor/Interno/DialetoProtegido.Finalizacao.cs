// O envoltório da finalização chama o contrato experimental de dialeto que o motor declara; nada daqui é público.
#pragma warning disable INCX001

using CodeProcess.Incognito.Dialetos;
using CodeProcess.Incognito.Execucao;

namespace CodeProcess.Incognito.Interno;

/// <summary>
/// A finalização pelo envoltório, só com a concessão viva, como o diário: o dialeto recebe o token do chamador ligado à perda do
/// bloqueio, e a perda sai como <c>INC4001</c>. Nenhuma mensagem do dialeto sai (<see cref="TraduzirSemMensagem"/>): o texto do
/// servidor traz o valor da sequence ou o da linha que falhou. O nome do objeto na falha é o que o motor pediu, escapado. A recusa
/// é falha (saída 1), porque a finalização só existe na execução.
/// </summary>
internal sealed partial class DialetoProtegido
{
    /// <summary>Se o banco do destino limpa estatísticas; sem concessão, porque só diz o que o banco sabe fazer.</summary>
    /// <returns>Se limpa.</returns>
    /// <exception cref="InvalidOperationException">O banco é a origem (defeito do motor).</exception>
    /// <exception cref="FalhaDialetoException">O dialeto falhou.</exception>
    internal bool LimpaEstatisticas()
    {
        const string Operacao = "dizer se limpa estatísticas";
        var destino = Destino("a finalização só existe no destino");
        bool? limpa;
        try
        {
            limpa = destino.Finalizacao?.LimpaEstatisticas;
        }
        catch (Exception excecao)
        {
            throw TraduzirSemMensagem(excecao, _provedor, Operacao, _lado, CancellationToken.None);
        }

        return limpa ?? throw SemResultado(_provedor, Operacao, _lado);
    }

    /// <summary>Ajusta o valor atual de uma sequence do destino. Podendo baixar, não ter ajustado é falha: o valor anterior ficaria.</summary>
    /// <param name="concessao">A concessão viva do bloqueio deste destino.</param>
    /// <param name="sequence">A sequence, como o catálogo do destino a guarda.</param>
    /// <param name="valor">O valor, que pode ser o maior de uma coluna: nunca sai em mensagem.</param>
    /// <param name="chamada">Se o valor já saiu da sequence.</param>
    /// <param name="podeBaixar">Se o valor pode ficar atrás do atual.</param>
    /// <param name="cancelamento">Cancela o ajuste.</param>
    /// <returns>Se a sequence foi ajustada.</returns>
    /// <exception cref="BloqueioDestinoException">O bloqueio se perdeu (<c>INC4001</c>).</exception>
    /// <exception cref="FalhaDialetoException">O dialeto falhou, recusou (saída 1) ou não ajustou podendo baixar.</exception>
    /// <exception cref="OperationCanceledException">Cancelado pelo chamador.</exception>
    internal async Task<bool> AjustarSequenceAsync(ConcessaoProtegida concessao, NomeObjeto sequence, long valor, bool chamada, bool podeBaixar, CancellationToken cancelamento)
    {
        ArgumentNullException.ThrowIfNull(sequence);
        var operacao = $"ajustar a sequence {Escapado(sequence)}";
        var ajustou = await NaFinalizacaoAsync(
            concessao, operacao, (finalizacao, token) => finalizacao.AjustarSequenceAsync(sequence, valor, chamada, podeBaixar, token), cancelamento).ConfigureAwait(false);
        return ajustou || !podeBaixar ? ajustou : throw Incoerente(operacao);
    }

    /// <summary>
    /// Apaga um lote dos large objects do destino. O lote sem progresso é falha: o laço de quem chama não acabaria. A estatística
    /// só se limpa no fim e onde o banco limpa: o lote que segue e diz que a limpou se contradiz, e o fim que diz isso num banco
    /// que não limpa também.
    /// </summary>
    /// <param name="concessao">A concessão viva do bloqueio deste destino.</param>
    /// <param name="depoisDe">Até onde o lote anterior foi; nulo no primeiro.</param>
    /// <param name="cancelamento">Cancela o lote.</param>
    /// <returns>O que o lote apagou e até onde foi.</returns>
    /// <exception cref="BloqueioDestinoException">O bloqueio se perdeu (<c>INC4001</c>).</exception>
    /// <exception cref="FalhaDialetoException">O dialeto falhou, recusou (saída 1) ou devolveu um lote que se contradiz.</exception>
    /// <exception cref="OperationCanceledException">Cancelado pelo chamador.</exception>
    internal async Task<LoteApagado> ApagarObjetosGrandesAsync(ConcessaoProtegida concessao, long? depoisDe, CancellationToken cancelamento)
    {
        const string Operacao = "apagar os large objects";
        if (depoisDe is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(depoisDe), "O identificador não pode ser negativo.");
        }

        var lote = await NaFinalizacaoAsync<LoteApagado?>(
            concessao, Operacao, async (finalizacao, token) => await finalizacao.ApagarObjetosGrandesAsync(depoisDe, token).ConfigureAwait(false), cancelamento).ConfigureAwait(false);
        return lote is null ? throw SemResultado(_provedor, Operacao, _lado)
            : lote.Ultimo is { } ultimo ? (depoisDe is null || ultimo > depoisDe) && !lote.EstatisticaLimpa ? lote : throw Incoerente(Operacao)
            : lote.Apagados == 0 && (!lote.EstatisticaLimpa || LimpaEstatisticas()) ? lote
            : throw Incoerente(Operacao);
    }

    /// <summary>Atualiza uma materialized view do destino, com os dados de agora ou sem dados.</summary>
    /// <param name="concessao">A concessão viva do bloqueio deste destino.</param>
    /// <param name="visao">A view, como o catálogo do destino a guarda.</param>
    /// <param name="comDados">Se fica com os dados de agora.</param>
    /// <param name="cancelamento">Cancela a atualização.</param>
    /// <returns>Se foi atualizada ou adiada (só com dados).</returns>
    /// <exception cref="BloqueioDestinoException">O bloqueio se perdeu (<c>INC4001</c>).</exception>
    /// <exception cref="FalhaDialetoException">O dialeto falhou, recusou (saída 1) ou devolveu uma situação desconhecida ou impossível.</exception>
    /// <exception cref="OperationCanceledException">Cancelado pelo chamador.</exception>
    internal async Task<SituacaoVisao> AtualizarVisaoAsync(ConcessaoProtegida concessao, NomeObjeto visao, bool comDados, CancellationToken cancelamento)
    {
        ArgumentNullException.ThrowIfNull(visao);
        var operacao = $"atualizar a materialized view {Escapado(visao)}";
        var situacao = await NaFinalizacaoAsync(
            concessao, operacao, (finalizacao, token) => finalizacao.AtualizarVisaoAsync(visao, comDados, token), cancelamento).ConfigureAwait(false);
        return situacao == SituacaoVisao.Atualizada || (situacao == SituacaoVisao.Adiada && comDados) ? situacao : throw Incoerente(operacao);
    }

    /// <summary>Refaz as estatísticas de uma tabela ou materialized view do destino.</summary>
    /// <param name="concessao">A concessão viva do bloqueio deste destino.</param>
    /// <param name="alvo">A tabela ou a view, como o catálogo do destino a guarda.</param>
    /// <param name="cancelamento">Cancela a atualização.</param>
    /// <returns>O que não foi refeito.</returns>
    /// <exception cref="BloqueioDestinoException">O bloqueio se perdeu (<c>INC4001</c>).</exception>
    /// <exception cref="FalhaDialetoException">O dialeto falhou, recusou (saída 1) ou devolveu um resultado que se contradiz.</exception>
    /// <exception cref="OperationCanceledException">Cancelado pelo chamador.</exception>
    internal async Task<EstatisticasAtualizadas> AtualizarEstatisticasAsync(ConcessaoProtegida concessao, NomeObjeto alvo, CancellationToken cancelamento)
    {
        ArgumentNullException.ThrowIfNull(alvo);
        var operacao = $"atualizar as estatísticas de {Escapado(alvo)}";
        var atualizadas = await NaFinalizacaoAsync<EstatisticasAtualizadas?>(
            concessao, operacao, async (finalizacao, token) => await finalizacao.AtualizarEstatisticasAsync(alvo, token).ConfigureAwait(false), cancelamento).ConfigureAwait(false);
        return atualizadas is null ? throw SemResultado(_provedor, operacao, _lado)
            : SemRepeticao(atualizadas.SemLinhas) && SemRepeticao(atualizadas.ColunasNaoRefeitas) && SemRepeticao(atualizadas.ObjetosNaoRefeitos) ? atualizadas
            : throw Incoerente(operacao);
    }

    /// <summary>Limpa as estatísticas de uma tabela ou materialized view do destino, só onde o banco limpa.</summary>
    /// <param name="concessao">A concessão viva do bloqueio deste destino.</param>
    /// <param name="alvo">A tabela ou a view, como o catálogo do destino a guarda.</param>
    /// <param name="alcance">Quais estatísticas.</param>
    /// <param name="cancelamento">Cancela a limpeza.</param>
    /// <returns>O que não pôde ser limpo.</returns>
    /// <exception cref="InvalidOperationException">O banco não limpa estatísticas, ou é a origem (defeito do motor).</exception>
    /// <exception cref="BloqueioDestinoException">O bloqueio se perdeu (<c>INC4001</c>).</exception>
    /// <exception cref="FalhaDialetoException">O dialeto falhou, recusou (saída 1) ou devolveu uma lista que se contradiz.</exception>
    /// <exception cref="OperationCanceledException">Cancelado pelo chamador.</exception>
    internal async Task<IReadOnlyList<NomeObjeto>> LimparEstatisticasAsync(ConcessaoProtegida concessao, NomeObjeto alvo, AlcanceLimpeza alcance, CancellationToken cancelamento)
    {
        ArgumentNullException.ThrowIfNull(concessao);
        ArgumentNullException.ThrowIfNull(alvo);
        if (!Enum.IsDefined(alcance))
        {
            throw new ArgumentOutOfRangeException(nameof(alcance));
        }

        // Conferida aqui, antes da operação: limpar sem a capacidade é defeito do motor, e não falha do dialeto.
        _ = Destino("a finalização só existe no destino");
        concessao.LancarSePerdida();
        var operacao = $"limpar as estatísticas de {Escapado(alvo)}";
        if (!LimpaEstatisticas())
        {
            throw new InvalidOperationException("O banco do destino não limpa estatísticas.");
        }

        var sobras = await NaFinalizacaoAsync<IReadOnlyList<NomeObjeto>?>(
            concessao,
            operacao,
            async (finalizacao, token) =>
            {
                // A cópia, dentro da tradução: a lista é do dialeto, e enumerá-la roda código dele.
                var devolvidas = await finalizacao.LimparEstatisticasAsync(alvo, alcance, token).ConfigureAwait(false);
                return devolvidas is null ? null : Array.AsReadOnly(devolvidas.ToArray());
            },
            cancelamento).ConfigureAwait(false);
        return sobras is null ? throw SemResultado(_provedor, operacao, _lado)
            : sobras.All(sobra => sobra is not null) && SemRepeticao(sobras) ? sobras
            : throw Incoerente(operacao);
    }

    private static string Escapado(NomeObjeto nome) => TextoSeguro.Nome(nome.ToString());

    private static bool SemRepeticao<T>(IReadOnlyList<T> lista) => lista.Distinct().Count() == lista.Count;

    // Uma operação da finalização, com as regras do diário: só com a concessão viva, e a perda do bloqueio antes do cancelamento
    // do chamador. A parte é lida dentro da tradução (o getter é código do dialeto), e a nula é falha, nunca uma referência nula.
    private async Task<T> NaFinalizacaoAsync<T>(
        ConcessaoProtegida concessao, string operacao, Func<FinalizacaoDestino, CancellationToken, Task<T>> chamar, CancellationToken cancelamento)
    {
        ArgumentNullException.ThrowIfNull(concessao);
        var destino = Destino("a finalização só existe no destino");
        concessao.LancarSePerdida();
        using var ligado = CancellationTokenSource.CreateLinkedTokenSource(cancelamento, concessao.Perdido);
        try
        {
            if (destino.Finalizacao is { } finalizacao)
            {
                return await chamar(finalizacao, ligado.Token).ConfigureAwait(false);
            }
        }
        catch (Exception excecao)
        {
            concessao.LancarSePerdida();
            throw TraduzirSemMensagem(excecao, _provedor, operacao, _lado, cancelamento);
        }

        throw SemResultado(_provedor, operacao, _lado);
    }
}
