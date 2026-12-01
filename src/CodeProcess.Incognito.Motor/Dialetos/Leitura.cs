using System.Diagnostics.CodeAnalysis;

namespace CodeProcess.Incognito.Dialetos;

/// <summary>A consistência que a configuração pede à leitura (<c>politica.consistencia</c>).</summary>
[Experimental(ContratoExperimental.Diagnostico)]
public enum ModoConsistencia
{
    /// <summary>O instante único quando o banco oferece; senão, a leitura por tabela (padrão).</summary>
    MelhorEsforco = 0,

    /// <summary>Só o instante único: o banco que não o oferece recusa a sessão.</summary>
    Exigir = 1,
}

/// <summary>A consistência que a sessão de leitura obteve.</summary>
[Experimental(ContratoExperimental.Diagnostico)]
public enum ConsistenciaObtida
{
    /// <summary>Não informada: o motor recusa a sessão.</summary>
    Indefinida = 0,

    /// <summary>Todas as leituras da sessão veem o mesmo instante do banco.</summary>
    Instantaneo = 1,

    /// <summary>Cada tabela é lida no seu instante (o SQL Server sem o isolamento por snapshot).</summary>
    PorTabela = 2,
}

/// <summary>O que a sessão de leitura precisa: quantos leitores, a consistência pedida e as tabelas protegidas.</summary>
[Experimental(ContratoExperimental.Diagnostico)]
public sealed class PedidoLeitura
{
    /// <summary>O maior número de leitores de uma sessão (o paralelismo máximo da configuração).</summary>
    public const int MaximoDeLeitores = 64;

    private readonly int _leitores;
    private readonly ModoConsistencia _modo;
    private readonly IReadOnlyList<NomeObjeto> _travadas = [];

    /// <summary>Quantos leitores, cada um numa conexão: de 1 a <see cref="MaximoDeLeitores"/>.</summary>
    public required int Leitores
    {
        get => _leitores;
        init => _leitores = value is >= 1 and <= MaximoDeLeitores
            ? value
            : throw new ArgumentOutOfRangeException(nameof(Leitores), $"Uma sessão de leitura tem de 1 a {MaximoDeLeitores} leitores.");
    }

    /// <summary>A consistência pedida.</summary>
    public required ModoConsistencia Modo
    {
        get => _modo;
        init => _modo = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(Modo), "Modo de consistência desconhecido.");
    }

    /// <summary>
    /// As tabelas protegidas, da abertura ao descarte, contra o que não respeita o instante (esvaziar, reescrever, apagar),
    /// como o catálogo as guarda; sem repetidas. Só na origem: no destino, vazia.
    /// </summary>
    public IReadOnlyList<NomeObjeto> Travadas
    {
        get => _travadas;
        init
        {
            var copia = Lista.Copiar(value, nameof(Travadas));
            if (copia.Distinct().Count() != copia.Count)
            {
                throw new ArgumentException("A lista das tabelas travadas tem tabela repetida.", nameof(Travadas));
            }

            _travadas = copia;
        }
    }

    /// <summary>O número de leitores, o modo e quantas tabelas travadas, sem os nomes.</summary>
    /// <returns>O texto.</returns>
    public override string ToString() => $"{nameof(PedidoLeitura)} ({Leitores} leitores, {Modo}, {Travadas.Count} travadas)";
}

/// <summary>
/// Uma sessão de leitura consistente: o coordenador (que segura o instante e as travas, relê o esquema e mede a idade) e
/// os leitores, cada um numa conexão própria. O ciclo de vida é da base: o descarte fecha tudo, uma vez só, e nunca lança;
/// a sessão descartada recusa uso, também pelos leitores.
/// </summary>
/// <remarks>
/// <para>
/// Regras do contrato. Na suíte de conformidade: todas as leituras de dados e as consultas do catálogo que seguem o
/// instante veem o mesmo instante (nada confirmado depois da abertura aparece, em nenhum leitor nem no esquema relido),
/// quando a consistência obtida é <see cref="ConsistenciaObtida.Instantaneo"/>; uma tabela travada nunca é lida vazia em
/// silêncio (o banco impede o esvaziamento, ou a leitura seguinte falha); a segurança por linha nunca filtra uma leitura
/// em silêncio; um leitor segue utilizável, no mesmo instante, depois de uma leitura que falhou; o descarte, e o descarte
/// do dialeto com a sessão viva, fecham as conexões da sessão. Na base, provadas pelo teste do contrato: o descarte único
/// que nunca lança, a recusa de uso depois do descarte, os leitores fixos e distintos, o mesmo leitor nunca em paralelo
/// consigo mesmo e o coordenador uma chamada por vez. No teste de cada dialeto: nenhuma conexão da sessão escreve.
/// </para>
/// <para>
/// Fora da garantia do instante: as permissões do login (<see cref="EsquemaBanco.Acesso"/>) e o que o servidor resolve
/// pelo catálogo atual, como os nomes dos tipos.
/// </para>
/// </remarks>
[Experimental(ContratoExperimental.Diagnostico)]
public abstract class SessaoLeitura : IAsyncDisposable
{
    private readonly IReadOnlyList<LeitorDaSessao> _leitores;
    private int _descartada;
    private int _coordenadorOcupado;

    /// <summary>Fixa os leitores da sessão, na ordem.</summary>
    /// <param name="leitores">Os leitores, distintos, nenhum de outra sessão.</param>
    /// <exception cref="ArgumentNullException">Lista nula ou com leitor nulo.</exception>
    /// <exception cref="ArgumentException">Lista vazia, leitor repetido ou já de outra sessão.</exception>
    protected SessaoLeitura(IReadOnlyList<LeitorDaSessao> leitores)
    {
        var copia = Lista.Copiar(leitores, nameof(leitores));
        if (copia.Count == 0)
        {
            throw new ArgumentException("Uma sessão de leitura tem ao menos um leitor.", nameof(leitores));
        }

        if (copia.Distinct(ReferenceEqualityComparer.Instance).Count() != copia.Count)
        {
            throw new ArgumentException("A sessão de leitura tem um leitor repetido.", nameof(leitores));
        }

        if (copia.Any(leitor => leitor.Ligado))
        {
            throw new ArgumentException("Um dos leitores já é de outra sessão de leitura.", nameof(leitores));
        }

        foreach (var leitor in copia)
        {
            leitor.Ligar(this);
        }

        _leitores = copia;
    }

    /// <summary>Os leitores, um por conexão, na ordem da abertura.</summary>
    public IReadOnlyList<LeitorDaSessao> Leitores => _leitores;

    /// <summary>A consistência obtida.</summary>
    public abstract ConsistenciaObtida Obtida { get; }

    /// <summary>Se a sessão já foi descartada.</summary>
    internal bool Descartada => Volatile.Read(ref _descartada) != 0;

    /// <summary>
    /// Relê o esquema pelo coordenador, no instante da sessão, com as mesmas regras de <see cref="LeitorEsquema.LerAsync"/>.
    /// Uma chamada do coordenador por vez (a base recusa a outra); em paralelo com os leitores.
    /// </summary>
    /// <param name="cancelamento">Cancela a leitura.</param>
    /// <returns>O esquema relido.</returns>
    /// <exception cref="ObjectDisposedException">Sessão descartada.</exception>
    /// <exception cref="InvalidOperationException">O coordenador está em outra chamada.</exception>
    public Task<EsquemaBanco> LerEsquemaAsync(CancellationToken cancelamento) => NoCoordenadorAsync(LerEsquemaAsyncCore, cancelamento);

    /// <summary>
    /// A idade do instante da sessão, em transações do banco (no PostgreSQL, a idade do xmin): cresce enquanto a sessão
    /// vive, e pode ser lida várias vezes. Pelo coordenador, uma chamada dele por vez (a base recusa a outra).
    /// </summary>
    /// <param name="cancelamento">Cancela a leitura.</param>
    /// <returns>A idade; nula quando o banco não a mede.</returns>
    /// <exception cref="ObjectDisposedException">Sessão descartada.</exception>
    /// <exception cref="InvalidOperationException">O coordenador está em outra chamada.</exception>
    public Task<long?> LerIdadeAsync(CancellationToken cancelamento) => NoCoordenadorAsync(LerIdadeAsyncCore, cancelamento);

    /// <summary>Fecha o coordenador e os leitores, uma vez só; nunca lança.</summary>
    /// <returns>A tarefa do descarte.</returns>
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "O descarte nunca toma o lugar da exceção de quem o chama; a sessão já está perdida.")]
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _descartada, 1) == 0)
        {
            try
            {
                await DisposeAsyncCore().ConfigureAwait(false);
            }
            catch
            {
            }
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>A releitura do esquema pelo coordenador; chamada uma por vez.</summary>
    /// <param name="cancelamento">Cancela a leitura.</param>
    /// <returns>O esquema relido.</returns>
    protected abstract Task<EsquemaBanco> LerEsquemaAsyncCore(CancellationToken cancelamento);

    /// <summary>A idade do instante pelo coordenador; chamada uma por vez.</summary>
    /// <param name="cancelamento">Cancela a leitura.</param>
    /// <returns>A idade, ou nula.</returns>
    protected abstract Task<long?> LerIdadeAsyncCore(CancellationToken cancelamento);

    /// <summary>Fecha o coordenador e os leitores; chamado uma vez só.</summary>
    /// <returns>A tarefa.</returns>
    protected abstract ValueTask DisposeAsyncCore();

    /// <summary>Lança se a sessão já foi descartada.</summary>
    /// <exception cref="ObjectDisposedException">Sessão descartada.</exception>
    protected void LancarSeDescartado() => ObjectDisposedException.ThrowIf(Descartada, this);

    // Uma chamada do coordenador por vez: a conexão dele não aceita dois comandos juntos.
    private async Task<T> NoCoordenadorAsync<T>(Func<CancellationToken, Task<T>> chamada, CancellationToken cancelamento)
    {
        LancarSeDescartado();
        if (Interlocked.Exchange(ref _coordenadorOcupado, 1) != 0)
        {
            throw new InvalidOperationException("O coordenador da sessão já está numa chamada: o esquema e a idade são lidos um por vez.");
        }

        try
        {
            return await chamada(cancelamento).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _coordenadorOcupado, 0);
        }
    }
}

/// <summary>Qual extremo de uma coluna.</summary>
[Experimental(ContratoExperimental.Diagnostico)]
public enum Extremo
{
    /// <summary>O maior valor.</summary>
    Maior = 0,

    /// <summary>O menor valor.</summary>
    Menor = 1,
}

/// <summary>Um extremo pedido de uma coluna <c>Inteiro</c>.</summary>
[Experimental(ContratoExperimental.Diagnostico)]
public sealed class ExtremoDeColuna
{
    private readonly string _coluna = null!;
    private readonly Extremo _extremo;
    private readonly FaixaInteira _faixa = null!;

    /// <summary>A coluna, como o catálogo a guarda.</summary>
    public required string Coluna { get => _coluna; init => _coluna = Lista.Texto(value, nameof(Coluna)); }

    /// <summary>O extremo.</summary>
    public required Extremo Extremo
    {
        get => _extremo;
        init => _extremo = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(Extremo), "Extremo desconhecido.");
    }

    /// <summary>
    /// A faixa dos valores que contam, com as duas pontas: a de uma sequence, que só gera valores nela. Pode ser maior que a da
    /// coluna.
    /// </summary>
    /// <exception cref="ArgumentNullException">Nula.</exception>
    /// <exception cref="ArgumentException">O mínimo acima do máximo.</exception>
    public required FaixaInteira Faixa
    {
        get => _faixa;
        init
        {
            ArgumentNullException.ThrowIfNull(value, nameof(Faixa));
            _faixa = value.Minimo <= value.Maximo ? value : throw new ArgumentException("A faixa do extremo tem o mínimo acima do máximo.", nameof(Faixa));
        }
    }

    /// <inheritdoc/>
    public override string ToString() => $"{nameof(ExtremoDeColuna)} ({Extremo})";
}

/// <summary>Os extremos pedidos de uma tabela, lidos numa consulta só.</summary>
[Experimental(ContratoExperimental.Diagnostico)]
public sealed class PedidoExtremos
{
    private readonly NomeObjeto _tabela = null!;
    private readonly IReadOnlyList<ExtremoDeColuna> _itens = [];

    /// <summary>A tabela, como o catálogo a guarda; numa particionada, a raiz.</summary>
    public required NomeObjeto Tabela { get => _tabela; init => _tabela = value ?? throw new ArgumentNullException(nameof(Tabela)); }

    /// <summary>Os extremos, na ordem em que saem; ao menos um. A mesma coluna pode vir mais de uma vez.</summary>
    /// <exception cref="ArgumentNullException">Lista nula ou com item nulo.</exception>
    /// <exception cref="ArgumentException">Lista vazia.</exception>
    public required IReadOnlyList<ExtremoDeColuna> Itens
    {
        get => _itens;
        init
        {
            var copia = Lista.Copiar(value, nameof(Itens));
            _itens = copia.Count > 0 ? copia : throw new ArgumentException("O pedido dos extremos de uma tabela tem ao menos um.", nameof(Itens));
        }
    }

    /// <inheritdoc/>
    public override string ToString() => $"{nameof(PedidoExtremos)} ({Itens.Count})";
}

/// <summary>
/// Um leitor da sessão: uma conexão no instante da sessão. Leitores diferentes podem ser chamados em paralelo; o mesmo,
/// nunca (a base recusa). Uma leitura que falha não inutiliza o leitor: a seguinte lê no mesmo instante.
/// </summary>
/// <remarks>
/// Toda leitura vê a tabela como ela era no instante: o dialeto falha se a tabela foi esvaziada, reescrita ou trocada
/// depois dele, ou se há uma alteração dela pendente que faria a leitura esperar. A segurança por linha nunca filtra a
/// leitura em silêncio: o dialeto falha se ela valer para o login. O valor lido é de coluna: nenhuma exceção, mensagem ou
/// registro do dialeto o traz, e o motor traduz qualquer exceção do leitor só com o código.
/// </remarks>
[Experimental(ContratoExperimental.Diagnostico)]
public abstract class LeitorDaSessao
{
    private static readonly FaixaInteira _semLimite = new() { Minimo = long.MinValue, Maximo = long.MaxValue };

    private SessaoLeitura? _sessao;
    private int _ocupado;

    /// <summary>
    /// O maior valor não nulo de uma coluna <c>Inteiro</c>, com as regras de <see cref="LeitorDadosOrigem.LerMaiorValorAsync"/>
    /// (as linhas que a cópia lê da tabela), no instante da sessão; nos dois lados.
    /// </summary>
    /// <param name="coluna">A tabela e a coluna, como o catálogo as guarda.</param>
    /// <param name="cancelamento">Cancela a leitura.</param>
    /// <returns>O maior valor; nulo quando nenhuma linha tem valor na coluna.</returns>
    /// <exception cref="ObjectDisposedException">Sessão descartada.</exception>
    /// <exception cref="InvalidOperationException">O leitor está em outra leitura, ou não é de uma sessão.</exception>
    public async Task<long?> LerMaiorValorAsync(ReferenciaColuna coluna, CancellationToken cancelamento)
    {
        ArgumentNullException.ThrowIfNull(coluna);
        var pedido = new PedidoExtremos
        {
            Tabela = coluna.Tabela,
            Itens = [new ExtremoDeColuna { Coluna = coluna.Coluna, Extremo = Extremo.Maior, Faixa = _semLimite }],
        };
        return (await LerExtremosAsync(pedido, cancelamento).ConfigureAwait(false))[0];
    }

    /// <summary>
    /// Os extremos não nulos de colunas <c>Inteiro</c> de uma tabela, cada um na faixa dele, com as regras do maior valor (as
    /// linhas que a cópia lê; a tabela como era no instante; a segurança por linha que falha em vez de filtrar), numa consulta
    /// só; nos dois lados. A tabela com partição estrangeira é recusada: lê-la chegaria a outro servidor.
    /// </summary>
    /// <param name="pedido">A tabela e os extremos.</param>
    /// <param name="cancelamento">Cancela a leitura.</param>
    /// <returns>Os extremos, na ordem do pedido; nulo onde nenhuma linha tem valor na faixa.</returns>
    /// <exception cref="ArgumentNullException">Pedido nulo.</exception>
    /// <exception cref="ObjectDisposedException">Sessão descartada.</exception>
    /// <exception cref="InvalidOperationException">O leitor está em outra leitura, não é de uma sessão, ou o dialeto devolveu outra quantidade de extremos.</exception>
    public async Task<IReadOnlyList<long?>> LerExtremosAsync(PedidoExtremos pedido, CancellationToken cancelamento)
    {
        ArgumentNullException.ThrowIfNull(pedido);
        var sessao = Volatile.Read(ref _sessao) ?? throw new InvalidOperationException("O leitor não é de uma sessão de leitura.");
        ObjectDisposedException.ThrowIf(sessao.Descartada, sessao);
        if (Interlocked.Exchange(ref _ocupado, 1) != 0)
        {
            throw new InvalidOperationException("O leitor já está numa leitura: o mesmo leitor nunca é chamado em paralelo consigo mesmo.");
        }

        try
        {
            var extremos = await LerExtremosAsyncCore(pedido, cancelamento).ConfigureAwait(false);
            return extremos is not null && extremos.Count == pedido.Itens.Count
                ? extremos
                : throw new InvalidOperationException("O dialeto não devolveu um extremo por item do pedido.");
        }
        finally
        {
            Volatile.Write(ref _ocupado, 0);
        }
    }

    /// <summary>
    /// Começa a ler as linhas de uma tabela no instante da sessão, com as regras do maior valor (as linhas que a cópia lê;
    /// a tabela como era no instante; a segurança por linha que falha em vez de filtrar); nos dois lados. O leitor fica
    /// ocupado até o descarte da leitura.
    /// </summary>
    /// <param name="pedido">A tabela, as colunas e as convertidas.</param>
    /// <param name="cancelamento">Cancela a abertura da leitura.</param>
    /// <returns>A leitura, que quem chama descarta.</returns>
    /// <exception cref="ArgumentNullException">Pedido nulo.</exception>
    /// <exception cref="ArgumentException">Convertida fora das colunas do pedido.</exception>
    /// <exception cref="ObjectDisposedException">Sessão descartada.</exception>
    /// <exception cref="InvalidOperationException">O leitor está em outra leitura, não é de uma sessão, ou o dialeto devolveu uma leitura inválida.</exception>
    /// <exception cref="OperationCanceledException">Cancelado pelo chamador.</exception>
    public async Task<LeituraTabela> AbrirTabelaAsync(PedidoLeituraTabela pedido, CancellationToken cancelamento)
    {
        ArgumentNullException.ThrowIfNull(pedido);
        pedido.Conferir();
        var sessao = Volatile.Read(ref _sessao) ?? throw new InvalidOperationException("O leitor não é de uma sessão de leitura.");
        ObjectDisposedException.ThrowIf(sessao.Descartada, sessao);
        if (Interlocked.Exchange(ref _ocupado, 1) != 0)
        {
            throw new InvalidOperationException("O leitor já está numa leitura: o mesmo leitor nunca é chamado em paralelo consigo mesmo.");
        }

        LeituraTabela? leitura;
        try
        {
            leitura = await AbrirTabelaAsyncCore(pedido, cancelamento).ConfigureAwait(false);
        }
        catch
        {
            LiberarDaLeitura();
            throw;
        }

        // A leitura nula, já descartada ou ligada a outro leitor é defeito do dialeto; a de outro leitor não se descarta
        // daqui, que liberaria aquele.
        if (leitura is null || leitura.Descartada || !leitura.Ligar(this, sessao, pedido))
        {
            LiberarDaLeitura();
            throw new InvalidOperationException("O dialeto não devolveu uma leitura nova para este leitor.");
        }

        return leitura;
    }

    /// <summary>A leitura dos extremos de uma tabela; nunca em paralelo neste leitor.</summary>
    /// <param name="pedido">A tabela e os extremos.</param>
    /// <param name="cancelamento">Cancela a leitura.</param>
    /// <returns>Um extremo por item, na ordem do pedido, ou nulo.</returns>
    protected abstract Task<IReadOnlyList<long?>> LerExtremosAsyncCore(PedidoExtremos pedido, CancellationToken cancelamento);

    /// <summary>A abertura da leitura das linhas; nunca em paralelo neste leitor.</summary>
    /// <param name="pedido">O pedido, conferido.</param>
    /// <param name="cancelamento">Cancela a abertura.</param>
    /// <returns>Uma leitura nova, que a base liga a este leitor.</returns>
    protected abstract Task<LeituraTabela> AbrirTabelaAsyncCore(PedidoLeituraTabela pedido, CancellationToken cancelamento);

    /// <summary>Se o leitor já é de uma sessão.</summary>
    internal bool Ligado => Volatile.Read(ref _sessao) is not null;

    /// <summary>Libera o leitor para a próxima leitura (o descarte da leitura das linhas).</summary>
    internal void LiberarDaLeitura() => Volatile.Write(ref _ocupado, 0);

    /// <summary>Liga o leitor à sessão que o fixou.</summary>
    /// <param name="sessao">A sessão.</param>
    /// <exception cref="ArgumentException">O leitor já é de outra sessão.</exception>
    internal void Ligar(SessaoLeitura sessao)
    {
        if (Interlocked.CompareExchange(ref _sessao, sessao, null) is not null)
        {
            throw new ArgumentException("O leitor já é de outra sessão de leitura.", nameof(sessao));
        }
    }
}
