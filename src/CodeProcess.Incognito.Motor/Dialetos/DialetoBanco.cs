using System.Diagnostics.CodeAnalysis;

namespace CodeProcess.Incognito.Dialetos;

/// <summary>
/// Um banco conectado, origem ou destino: as partes comuns aos dois (esquema, identidade e SQL). Dono da conexão de
/// controle, aberta na conexão e fechada no descarte.
/// </summary>
/// <remarks>
/// <para>
/// As partes de metadados (<see cref="Esquema"/>, <see cref="Identidade"/>), a leitura agregada da origem
/// (<see cref="DialetoOrigem.Dados"/>), a gravação do marcador e a leitura de existência do destino
/// (<see cref="DialetoDestino.Marcador"/>, <see cref="DialetoDestino.Dados"/>), o diário (<see cref="DialetoDestino.Diario"/>) e a
/// finalização (<see cref="DialetoDestino.Finalizacao"/>) usam a conexão de controle e não são chamadas em paralelo; o bloqueio de execução (<see cref="DialetoDestino.Bloqueio"/>) vive numa conexão dedicada; a
/// sessão de leitura (<see cref="AbrirLeituraAsync"/>) abre as próprias conexões, e a gravação (<see cref="DialetoDestino.Gravador"/>)
/// também, uma por chamada.
/// </para>
/// <para>
/// O motor traduz toda exceção do dialeto: uma <see cref="DialetoRecusouException"/> vira erro do plano (saída 2); uma
/// <see cref="IncognitoException"/> de tipo exato, falha com o código e a mensagem (o texto do autor do dialeto, nunca
/// dado lido nem a string de conexão); uma subclasse dela, falha só com o código; e qualquer outra, falha sem mensagem,
/// só com o tipo, porque as do driver podem trazer a string de conexão ou valores. O código precisa estar na faixa dos
/// dialetos (<c>INC31xx</c> a <c>INC34xx</c>), e a interna nunca sai. O cancelamento pedido pelo chamador sai como
/// cancelamento novo, sem a interna; o que o chamador não pediu é falha. Ao fechar, qualquer falha sai só com o tipo.
/// </para>
/// </remarks>
[Experimental(ContratoExperimental.Diagnostico)]
public abstract class DialetoBanco : IAsyncDisposable
{
    private int _descartado;

    /// <summary>A leitura do esquema do banco.</summary>
    public abstract LeitorEsquema Esquema { get; }

    /// <summary>O banco, o servidor e a linhagem, para conferir o destino e avisar de origem e destino iguais.</summary>
    public abstract IdentidadeBanco Identidade { get; }

    /// <summary>A sintaxe do banco: nomes citados.</summary>
    public abstract DialetoSql Sql { get; }

    /// <summary>
    /// Fecha a conexão de controle e o que mais o dialeto abriu. Só a primeira chamada descarta; uma chamada
    /// concorrente volta sem esperar a primeira terminar.
    /// </summary>
    /// <returns>A tarefa do descarte.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _descartado, 1) == 0)
        {
            await DisposeAsyncCore().ConfigureAwait(false);
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Abre a sessão de leitura consistente (<see cref="SessaoLeitura"/>): o coordenador e os leitores, cada um numa conexão
    /// própria, nenhuma delas a de controle, todas no mesmo banco e servidor dela. As travadas ficam protegidas antes do
    /// instante. Na origem e no destino; no destino, sem travadas. Descartar o dialeto com a sessão viva a fecha.
    /// </summary>
    /// <param name="pedido">Os leitores, o modo e as travadas.</param>
    /// <param name="cancelamento">Cancela a abertura.</param>
    /// <returns>A sessão, que o chamador descarta. Se a abertura falhar, o dialeto fecha o que já abriu.</returns>
    /// <exception cref="ArgumentNullException">Pedido nulo.</exception>
    /// <exception cref="ArgumentException">Travadas no destino.</exception>
    /// <exception cref="ObjectDisposedException">Dialeto descartado.</exception>
    /// <exception cref="DialetoRecusouException">
    /// O banco não cumpre o modo <see cref="ModoConsistencia.Exigir"/>, ou uma travada não existe ou o login não a lê.
    /// </exception>
    public Task<SessaoLeitura> AbrirLeituraAsync(PedidoLeitura pedido, CancellationToken cancelamento)
    {
        ArgumentNullException.ThrowIfNull(pedido);
        LancarSeDescartado();
        if (this is DialetoDestino && pedido.Travadas.Count > 0)
        {
            throw new ArgumentException("A sessão de leitura do destino não trava tabelas: o próprio esvaziamento esperaria por ela.", nameof(pedido));
        }

        return AbrirLeituraAsyncCore(pedido, cancelamento);
    }

    /// <summary>A abertura da sessão de leitura, com o pedido já conferido.</summary>
    /// <param name="pedido">O pedido.</param>
    /// <param name="cancelamento">Cancela a abertura.</param>
    /// <returns>A sessão aberta.</returns>
    protected abstract Task<SessaoLeitura> AbrirLeituraAsyncCore(PedidoLeitura pedido, CancellationToken cancelamento);

    /// <summary>O descarte do dialeto, chamado uma vez só. Padrão: nada.</summary>
    /// <returns>A tarefa do descarte.</returns>
    protected virtual ValueTask DisposeAsyncCore() => ValueTask.CompletedTask;

    /// <summary>Lança se o dialeto já foi descartado: para as partes recusarem uso depois do descarte.</summary>
    /// <exception cref="ObjectDisposedException">Dialeto descartado.</exception>
    protected void LancarSeDescartado() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _descartado) != 0, this);
}

/// <summary>
/// A origem: lida, nunca alterada. Além das partes comuns, a leitura agregada que o <c>planejar</c> precisa
/// (<see cref="Dados"/>), fora de sessão.
/// </summary>
[Experimental(ContratoExperimental.Diagnostico)]
public abstract class DialetoOrigem : DialetoBanco
{
    /// <summary>A leitura agregada dos dados da origem (o maior valor de uma coluna).</summary>
    public abstract LeitorDadosOrigem Dados { get; }
}

/// <summary>
/// O destino: esvaziado e gravado. Além das partes comuns, o bloqueio de execução, a gravação do marcador, a leitura de
/// existência de linhas, o diário (com as restrições e as triggers), a gravação das tabelas e a finalização. Descartar o dialeto
/// fecha as gravações vivas.
/// </summary>
[Experimental(ContratoExperimental.Diagnostico)]
public abstract class DialetoDestino : DialetoBanco
{
    /// <summary>O bloqueio exclusivo de execução, em conexão própria.</summary>
    public abstract BloqueioExecucao Bloqueio { get; }

    /// <summary>A gravação do marcador do Incognito.</summary>
    public abstract MarcadorDestino Marcador { get; }

    /// <summary>Se uma tabela do destino tem linhas, sem ler valor.</summary>
    public abstract LeitorDadosDestino Dados { get; }

    /// <summary>
    /// O diário de execução, por onde passa toda alteração do esquema do destino, salvo a estatística estendida que a finalização
    /// recria igual numa transação só.
    /// </summary>
    public abstract DiarioExecucao Diario { get; }

    /// <summary>O esvaziamento e a gravação das tabelas, cada chamada numa conexão própria.</summary>
    public abstract GravadorEmLote Gravador { get; }

    /// <summary>A finalização: as sequences, os large objects, as materialized views e as estatísticas, depois da cópia.</summary>
    public abstract FinalizacaoDestino Finalizacao { get; }
}
