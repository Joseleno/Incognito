using CodeProcess.Incognito.Dialetos;

namespace CodeProcess.Incognito.Testes.Motor.Dialetos;

/// <summary>
/// A finalização falsa, num banco sem sequence, view, large object nem estatística para finalizar: exige a concessão viva,
/// recusa o objeto que não existe e limpa só na variante completa.
/// </summary>
internal sealed class FinalizacaoFalsa(BloqueioFalso bloqueio, bool limpa) : FinalizacaoDestino
{
    public override bool LimpaEstatisticas => limpa;

    protected override Task<bool> AjustarSequenceAsyncCore(NomeObjeto sequence, long valor, bool chamada, bool podeBaixar, CancellationToken cancelamento) =>
        Fazer<bool>(() => throw Inexistente());

    protected override Task<LoteApagado> ApagarObjetosGrandesAsyncCore(long? depoisDe, CancellationToken cancelamento) =>
        Fazer(() => new LoteApagado { Apagados = 0, Ultimo = null });

    protected override Task<SituacaoVisao> AtualizarVisaoAsyncCore(NomeObjeto visao, bool comDados, CancellationToken cancelamento) =>
        Fazer<SituacaoVisao>(() => throw Inexistente());

    protected override Task<EstatisticasAtualizadas> AtualizarEstatisticasAsyncCore(NomeObjeto alvo, CancellationToken cancelamento) =>
        Fazer<EstatisticasAtualizadas>(() => throw Inexistente());

    protected override Task<IReadOnlyList<NomeObjeto>> LimparEstatisticasAsyncCore(NomeObjeto alvo, AlcanceLimpeza alcance, CancellationToken cancelamento) =>
        Fazer<IReadOnlyList<NomeObjeto>>(() => throw Inexistente());

    private static IncognitoException Inexistente() => new("INC3399", "O objeto não existe no destino.");

    private Task<T> Fazer<T>(Func<T> operacao)
    {
        try
        {
            var concessao = bloqueio.Viva ?? throw new InvalidOperationException("A finalização só trabalha com a concessão viva.");
            if (!concessao.Viva)
            {
                concessao.MarcarPerda();
                throw new IncognitoException("INC3399", "O bloqueio se perdeu.");
            }

            return Task.FromResult(operacao());
        }
        catch (Exception excecao)
        {
            return Task.FromException<T>(excecao);
        }
    }
}
