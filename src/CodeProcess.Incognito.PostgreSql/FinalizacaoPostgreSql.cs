namespace CodeProcess.Incognito.Dialetos.PostgreSql;

/// <summary>A finalização do destino PostgreSQL.</summary>
// Provisória: o passo seguinte deste PR escreve as operações. Falha fechada, e o motor ainda não a chama.
internal sealed class FinalizacaoPostgreSql : FinalizacaoDestino
{
    public override bool LimpaEstatisticas => false;

    protected override Task<bool> AjustarSequenceAsyncCore(NomeObjeto sequence, long valor, bool chamada, bool podeBaixar, CancellationToken cancelamento) =>
        throw new NotSupportedException();

    protected override Task<LoteApagado> ApagarObjetosGrandesAsyncCore(long? depoisDe, CancellationToken cancelamento) => throw new NotSupportedException();

    protected override Task<SituacaoVisao> AtualizarVisaoAsyncCore(NomeObjeto visao, bool comDados, CancellationToken cancelamento) => throw new NotSupportedException();

    protected override Task<EstatisticasAtualizadas> AtualizarEstatisticasAsyncCore(NomeObjeto alvo, CancellationToken cancelamento) => throw new NotSupportedException();

    protected override Task<IReadOnlyList<NomeObjeto>> LimparEstatisticasAsyncCore(NomeObjeto alvo, AlcanceLimpeza alcance, CancellationToken cancelamento) =>
        throw new NotSupportedException();
}
