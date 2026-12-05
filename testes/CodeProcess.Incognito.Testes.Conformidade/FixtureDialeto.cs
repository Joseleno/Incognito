using CodeProcess.Incognito.Dialetos;

namespace CodeProcess.Incognito.Testes.Conformidade;

/// <summary>
/// O que cada dialeto fornece à suíte: um par de bancos por teste, os dois com o esquema de conformidade, e a declaração
/// do que a suíte deve ler dele. Uma por classe de teste (<c>IClassFixture</c>); o servidor (contêiner) fica numa
/// fixture de assembly do projeto do dialeto.
/// </summary>
/// <remarks>
/// A origem é aberta com um usuário só de leitura e o destino com o dono do banco (dono também dos objetos do esquema,
/// fora os de um terceiro papel), nunca com o administrador do servidor, que passaria em tudo sem provar segurança por
/// linha, máscara nem dono.
/// </remarks>
public abstract class FixtureDialeto
{
    /// <summary>O que o esquema de conformidade deste dialeto e versão tem.</summary>
    public abstract EsquemaDeConformidade Esperado { get; }

    /// <summary>
    /// Cria um par de bancos novo (origem e destino com o esquema de conformidade; a origem lida por um usuário só de
    /// leitura, o destino pelo dono) e os conecta. Nomes únicos, que nunca vêm do nome do teste.
    /// </summary>
    /// <param name="cancelamento">Cancela a criação.</param>
    /// <returns>O par, que o teste descarta.</returns>
    public abstract ValueTask<ParDeBancos> CriarParAsync(CancellationToken cancelamento);

    /// <summary>
    /// Cria um par como o de <see cref="CriarParAsync"/>, mas lido nos dois lados pelo administrador do servidor, que vê
    /// canais do catálogo que o leitor e o dono não veem. Só o fato do sentinela o usa.
    /// </summary>
    /// <param name="cancelamento">Cancela a criação.</param>
    /// <returns>O par, que o teste descarta.</returns>
    public abstract ValueTask<ParDeBancos> CriarParPrivilegiadoAsync(CancellationToken cancelamento);

    /// <summary>O dialeto, para a suíte conectar com uma string que ele recusa.</summary>
    public abstract ProvedorDialeto Provedor { get; }

    /// <summary>
    /// Uma string de conexão que o dialeto recusa ao conectar, nos dois lados, com <see cref="DialetoRecusouException"/>
    /// (uma opção que o Incognito não aceita, por exemplo), com o sentinela dentro: a suíte confere que a recusa não o traz.
    /// </summary>
    /// <param name="sentinela">O texto que a recusa nunca pode trazer.</param>
    /// <returns>A string de conexão.</returns>
    public abstract SegredoConexao ConexaoRecusada(string sentinela);

    /// <summary>
    /// Conecta outra instância do destino do par, com o mesmo login: a exclusividade e a persistência do bloqueio valem
    /// entre instâncias, nunca só dentro de uma.
    /// </summary>
    /// <param name="par">O par do teste.</param>
    /// <param name="cancelamento">Cancela a conexão.</param>
    /// <returns>O destino conectado, que o teste descarta.</returns>
    public abstract Task<DialetoDestino> ConectarOutroDestinoAsync(ParDeBancos par, CancellationToken cancelamento);

    /// <summary>
    /// Grava no lugar do marcador de um banco do par, como administrador e sem passar pelo dialeto: um comentário alheio ou
    /// um inválido (o prefixo do marcador do dialeto) com o sentinela, ou um marcador válido com o identificador e a data.
    /// </summary>
    /// <param name="par">O par do teste.</param>
    /// <param name="destino">Se é o banco do destino; senão, o da origem.</param>
    /// <param name="comentario">O que gravar.</param>
    /// <param name="sentinela">O texto que nenhuma saída pode trazer (no alheio e no inválido).</param>
    /// <param name="identificador">O identificador do marcador válido.</param>
    /// <param name="gravadoEm">A data do marcador válido, em UTC e sem fração de segundo.</param>
    /// <param name="cancelamento">Cancela a gravação.</param>
    /// <returns>A tarefa.</returns>
    public abstract Task ComentarAsync(
        ParDeBancos par, bool destino, ComentarioDoBanco comentario, string sentinela, Guid identificador, DateTimeOffset gravadoEm, CancellationToken cancelamento);

    /// <summary>
    /// Derruba, como administrador, a conexão do bloqueio de execução do destino do par: a queda que a concessão precisa
    /// perceber.
    /// </summary>
    /// <param name="par">O par do teste.</param>
    /// <param name="cancelamento">Cancela a operação.</param>
    /// <returns>A tarefa.</returns>
    public abstract Task DerrubarBloqueioAsync(ParDeBancos par, CancellationToken cancelamento);

    /// <summary>
    /// Como administrador, sem passar pelo dialeto e confirmado na hora: aumenta o maior valor da coluna comum
    /// (<see cref="MaioresValoresEsperados.Comum"/>) num banco do par.
    /// </summary>
    /// <param name="par">O par do teste.</param>
    /// <param name="destino">Se é o banco do destino; senão, o da origem.</param>
    /// <param name="cancelamento">Cancela a operação.</param>
    /// <returns>O novo maior valor.</returns>
    public abstract Task<long> AumentarMaiorValorAsync(ParDeBancos par, bool destino, CancellationToken cancelamento);

    /// <summary>Como administrador, confirmado na hora: cria uma tabela nova na origem do par.</summary>
    /// <param name="par">O par do teste.</param>
    /// <param name="cancelamento">Cancela a operação.</param>
    /// <returns>O nome da tabela criada, como o catálogo o guarda.</returns>
    public abstract Task<NomeObjeto> CriarTabelaAsync(ParDeBancos par, CancellationToken cancelamento);

    /// <summary>
    /// Como administrador: tenta esvaziar uma tabela da origem do par por um meio que não respeita o instante da leitura (no
    /// PostgreSQL, <c>TRUNCATE</c>), desistindo em cerca de um segundo se ela estiver presa.
    /// </summary>
    /// <param name="par">O par do teste.</param>
    /// <param name="tabela">A tabela.</param>
    /// <param name="cancelamento">Cancela a operação.</param>
    /// <returns>Se esvaziou.</returns>
    public abstract Task<bool> TentarEsvaziarAsync(ParDeBancos par, NomeObjeto tabela, CancellationToken cancelamento);

    /// <summary>
    /// Como administrador, confirmado na hora: anexa à particionada da origem do par
    /// (<see cref="MaioresValoresEsperados.Particionada"/>) uma partição nova com uma linha de valor maior que o declarado.
    /// </summary>
    /// <param name="par">O par do teste.</param>
    /// <param name="cancelamento">Cancela a operação.</param>
    /// <returns>O valor da linha da partição anexada.</returns>
    public abstract Task<long> AnexarParticaoAsync(ParDeBancos par, CancellationToken cancelamento);

    /// <summary>
    /// Como administrador, confirmado na hora: cria na origem do par uma tabela longa, com uma coluna inteira de 1 até o
    /// número de linhas e linhas largas o bastante para a leitura das linhas ainda estar no meio quando o primeiro lote chega
    /// (no PostgreSQL, megabytes ainda no servidor). O login de leitura a lê; o destino tem a mesma tabela, com as mesmas
    /// linhas, que o login do destino grava (as colunas dela estão em <see cref="GravacaoEsperada.Colunas"/>).
    /// </summary>
    /// <param name="par">O par do teste.</param>
    /// <param name="cancelamento">Cancela a operação.</param>
    /// <returns>A coluna inteira e o número de linhas.</returns>
    public abstract Task<TabelaLonga> CriarTabelaLongaAsync(ParDeBancos par, CancellationToken cancelamento);

    /// <summary>
    /// Quanto a leitura das linhas interrompida no meio (descartada ou cancelada) pode levar para voltar, com o descarte.
    /// Padrão: 30 s.
    /// </summary>
    public virtual TimeSpan PrazoDaInterrupcao => TimeSpan.FromSeconds(30);

    /// <summary>Quanto esperar, no máximo, que as conexões fechadas saiam do servidor (a saída é assíncrona). Padrão: 10 s.</summary>
    public virtual TimeSpan PrazoDasConexoes => TimeSpan.FromSeconds(10);

    /// <summary>
    /// O conteúdo de uma tabela de um banco do par como texto, lido pelo administrador, uma linha por linha da tabela, numa
    /// ordem fixa (a mesma nos dois bancos para o mesmo conteúdo): para conferir que a gravação trouxe as colunas como vieram.
    /// </summary>
    /// <param name="par">O par do teste.</param>
    /// <param name="destino">Se é o banco do destino; senão, o da origem.</param>
    /// <param name="tabela">A tabela (numa particionada, a raiz, com as partições).</param>
    /// <param name="cancelamento">Cancela a leitura.</param>
    /// <returns>As linhas, em texto.</returns>
    public abstract Task<IReadOnlyList<string>> LerTextoAsync(ParDeBancos par, bool destino, NomeObjeto tabela, CancellationToken cancelamento);

    /// <summary>Segura uma tabela do destino do par em outra sessão, sem deixar ninguém mais tocá-la, até o descarte.</summary>
    /// <param name="par">O par do teste.</param>
    /// <param name="tabela">A tabela.</param>
    /// <param name="cancelamento">Cancela a operação.</param>
    /// <returns>O que solta a tabela.</returns>
    public abstract Task<IAsyncDisposable> SegurarNoDestinoAsync(ParDeBancos par, NomeObjeto tabela, CancellationToken cancelamento);

    /// <summary>Quantas conexões da gravação estão abertas no destino do par, lido como administrador.</summary>
    /// <param name="par">O par do teste.</param>
    /// <param name="cancelamento">Cancela a leitura.</param>
    /// <returns>O número de conexões.</returns>
    public abstract Task<int> ContarConexoesDeGravacaoAsync(ParDeBancos par, CancellationToken cancelamento);

    /// <summary>Quantas conexões das sessões de leitura estão abertas num banco do par, lido como administrador.</summary>
    /// <param name="par">O par do teste.</param>
    /// <param name="destino">Se é o banco do destino; senão, o da origem.</param>
    /// <param name="cancelamento">Cancela a leitura.</param>
    /// <returns>O número de conexões.</returns>
    public abstract Task<int> ContarConexoesDeLeituraAsync(ParDeBancos par, bool destino, CancellationToken cancelamento);

    /// <summary>Derruba, como administrador, as conexões das sessões de leitura num banco do par.</summary>
    /// <param name="par">O par do teste.</param>
    /// <param name="destino">Se é o banco do destino; senão, o da origem.</param>
    /// <param name="cancelamento">Cancela a operação.</param>
    /// <returns>A tarefa.</returns>
    public abstract Task DerrubarSessoesAsync(ParDeBancos par, bool destino, CancellationToken cancelamento);

    /// <summary>
    /// Cria um banco do diário novo (os casos de <see cref="CasosDoDiario"/>, sem o esquema do diário), de outro dono, com os
    /// objetos e o direito de criar esquema dados ao login do destino, e o conecta com esse login. Nome único.
    /// </summary>
    /// <param name="cancelamento">Cancela a criação.</param>
    /// <returns>O banco, que o teste descarta.</returns>
    public abstract ValueTask<BancoDoDiario> CriarBancoDoDiarioAsync(CancellationToken cancelamento);

    /// <summary>Conecta outra instância do destino ao banco do diário, com o mesmo login.</summary>
    /// <param name="banco">O banco do diário.</param>
    /// <param name="cancelamento">Cancela a conexão.</param>
    /// <returns>O destino conectado, que o teste descarta.</returns>
    public abstract Task<DialetoDestino> ConectarOutroAsync(BancoDoDiario banco, CancellationToken cancelamento);

    /// <summary>
    /// O estado de uma chave estrangeira, lido como administrador e sem passar pelo dialeto: um texto opaco que muda quando a
    /// definição, a validação ou a imposição mudam.
    /// </summary>
    /// <param name="banco">O banco do diário.</param>
    /// <param name="tabela">A tabela da chave.</param>
    /// <param name="chave">O nome.</param>
    /// <param name="cancelamento">Cancela a leitura.</param>
    /// <returns>O estado; nulo quando a chave não existe.</returns>
    public abstract Task<string?> LerChaveAsync(BancoDoDiario banco, NomeObjeto tabela, string chave, CancellationToken cancelamento);

    /// <summary>
    /// O estado de todas as triggers de usuário de uma tabela e das partições dela, lido como administrador: um texto opaco
    /// que muda quando o estado de qualquer uma muda.
    /// </summary>
    /// <param name="banco">O banco do diário.</param>
    /// <param name="tabela">A tabela (numa particionada, a raiz).</param>
    /// <param name="cancelamento">Cancela a leitura.</param>
    /// <returns>O estado.</returns>
    public abstract Task<string> LerTriggersAsync(BancoDoDiario banco, NomeObjeto tabela, CancellationToken cancelamento);

    /// <summary>
    /// Cria, como administrador e sem a conferência da chave, uma linha órfã em <see cref="CasosDoDiario.ComOrfao"/>, com o
    /// sentinela no valor da chave.
    /// </summary>
    /// <param name="banco">O banco do diário.</param>
    /// <param name="sentinela">O texto que nenhuma saída pode trazer.</param>
    /// <param name="cancelamento">Cancela a criação.</param>
    /// <returns>A tarefa.</returns>
    public abstract Task CriarOrfaoAsync(BancoDoDiario banco, string sentinela, CancellationToken cancelamento);

    /// <summary>Segura a tabela em outra sessão, sem deixar ninguém mais tocá-la, até o descarte.</summary>
    /// <param name="banco">O banco do diário.</param>
    /// <param name="tabela">A tabela.</param>
    /// <param name="cancelamento">Cancela a operação.</param>
    /// <returns>O que solta a tabela.</returns>
    public abstract Task<IAsyncDisposable> SegurarAsync(BancoDoDiario banco, NomeObjeto tabela, CancellationToken cancelamento);

    /// <summary>
    /// Faz falhar, até o descarte, toda alteração de tabela no banco depois de feita e antes do fim da transação (no
    /// PostgreSQL, um gatilho de evento no fim do comando): a prova de que o registro e a alteração andam juntos.
    /// </summary>
    /// <param name="banco">O banco do diário.</param>
    /// <param name="cancelamento">Cancela a operação.</param>
    /// <returns>O que tira a falha.</returns>
    public abstract Task<IAsyncDisposable> FalharNoFimDoDdlAsync(BancoDoDiario banco, CancellationToken cancelamento);

    /// <summary>Cria, como administrador, uma chave com o nome dado e outra definição (a mesma tabela, outras colunas ou ações).</summary>
    /// <param name="banco">O banco do diário.</param>
    /// <param name="tabela">A tabela.</param>
    /// <param name="chave">O nome.</param>
    /// <param name="cancelamento">Cancela a criação.</param>
    /// <returns>A tarefa.</returns>
    public abstract Task RecriarComOutraDefinicaoAsync(BancoDoDiario banco, NomeObjeto tabela, string chave, CancellationToken cancelamento);

    /// <summary>Adultera o diário criado, como administrador e sem passar pelo dialeto.</summary>
    /// <param name="banco">O banco do diário.</param>
    /// <param name="adulteracao">O que fazer.</param>
    /// <param name="sentinela">O texto que nenhuma saída pode trazer.</param>
    /// <param name="cancelamento">Cancela a operação.</param>
    /// <returns>A tarefa.</returns>
    public abstract Task AdulterarAsync(BancoDoDiario banco, Adulteracao adulteracao, string sentinela, CancellationToken cancelamento);

    /// <summary>Derruba, como administrador, a conexão do bloqueio de execução no banco do diário.</summary>
    /// <param name="banco">O banco do diário.</param>
    /// <param name="cancelamento">Cancela a operação.</param>
    /// <returns>A tarefa.</returns>
    public abstract Task DerrubarBloqueioAsync(BancoDoDiario banco, CancellationToken cancelamento);

    /// <summary>
    /// Cria um banco da finalização novo (os casos de <see cref="EsquemaDeConformidade.Ajustes"/>), de outro dono, com os
    /// objetos do login do destino salvo os que os casos dizem, e o conecta com esse login. Nome único.
    /// </summary>
    /// <param name="cancelamento">Cancela a criação.</param>
    /// <returns>O banco, que o teste descarta.</returns>
    public abstract ValueTask<BancoDaFinalizacao> CriarBancoDaFinalizacaoAsync(CancellationToken cancelamento);

    /// <summary>O valor atual de uma sequence do banco da finalização e se ele já saiu dela, lidos como administrador.</summary>
    /// <param name="banco">O banco da finalização.</param>
    /// <param name="sequence">A sequence.</param>
    /// <param name="cancelamento">Cancela a leitura.</param>
    /// <returns>O valor e a chamada.</returns>
    public abstract Task<(long Valor, bool Chamada)> LerSequenceAsync(BancoDaFinalizacao banco, NomeObjeto sequence, CancellationToken cancelamento);

    /// <summary>Cria, como administrador, large objects no banco da finalização: do login, ou de outro papel.</summary>
    /// <param name="banco">O banco da finalização.</param>
    /// <param name="quantos">Quantos.</param>
    /// <param name="alheios">Se são de outro papel, que o login não apaga.</param>
    /// <param name="cancelamento">Cancela a criação.</param>
    /// <returns>Os identificadores criados: a suíte os procura nas falhas.</returns>
    public abstract Task<IReadOnlyList<long>> CriarObjetosGrandesAsync(BancoDaFinalizacao banco, int quantos, bool alheios, CancellationToken cancelamento);

    /// <summary>Quantos large objects o banco da finalização tem, de qualquer dono, contados como administrador.</summary>
    /// <param name="banco">O banco da finalização.</param>
    /// <param name="cancelamento">Cancela a contagem.</param>
    /// <returns>A contagem.</returns>
    public abstract Task<int> ContarObjetosGrandesAsync(BancoDaFinalizacao banco, CancellationToken cancelamento);

    /// <summary>O conteúdo de uma materialized view do banco da finalização, como texto, lido como administrador.</summary>
    /// <param name="banco">O banco da finalização.</param>
    /// <param name="visao">A view.</param>
    /// <param name="cancelamento">Cancela a leitura.</param>
    /// <returns>As linhas, como texto; nulo quando a view não está populada.</returns>
    public abstract Task<IReadOnlyList<string>?> LerVisaoAsync(BancoDaFinalizacao banco, NomeObjeto visao, CancellationToken cancelamento);

    /// <summary>
    /// Troca, como administrador, o texto da tabela das views do banco da finalização: o sentinela sai, e entra o
    /// <see cref="VisoesEsperadas.Marcador"/>.
    /// </summary>
    /// <param name="banco">O banco da finalização.</param>
    /// <param name="cancelamento">Cancela a troca.</param>
    /// <returns>A tarefa.</returns>
    public abstract Task TrocarFonteDasVisoesAsync(BancoDaFinalizacao banco, CancellationToken cancelamento);

    /// <summary>
    /// O conteúdo das estatísticas de uma tabela (as próprias e as herdadas), de um índice ou de uma estatística estendida, como
    /// texto, lido como administrador.
    /// </summary>
    /// <param name="banco">O banco da finalização.</param>
    /// <param name="tabela">A tabela, o índice ou a estatística.</param>
    /// <param name="cancelamento">Cancela a leitura.</param>
    /// <returns>O texto; vazio sem estatística.</returns>
    public abstract Task<string> LerEstatisticasAsync(BancoDaFinalizacao banco, NomeObjeto tabela, CancellationToken cancelamento);

    /// <summary>
    /// Lê, como administrador, a definição de uma estatística estendida (os tipos, as colunas, o alvo e o dono), sem o conteúdo.
    /// </summary>
    /// <param name="banco">O banco.</param>
    /// <param name="estatistica">A estatística.</param>
    /// <param name="cancelamento">Cancela a leitura.</param>
    /// <returns>A definição; nula se a estatística não existe.</returns>
    public abstract Task<string?> LerDefinicaoDaEstendidaAsync(BancoDaFinalizacao banco, NomeObjeto estatistica, CancellationToken cancelamento);

    /// <summary>
    /// Segura, em outra sessão, um objeto do banco da finalização até o descarte: a finalização dele espera a trava e falha.
    /// </summary>
    /// <param name="banco">O banco.</param>
    /// <param name="objeto">A tabela ou a materialized view.</param>
    /// <param name="cancelamento">Cancela a trava.</param>
    /// <returns>O que solta a trava no descarte.</returns>
    public abstract Task<IAsyncDisposable> SegurarAsync(BancoDaFinalizacao banco, NomeObjeto objeto, CancellationToken cancelamento);

    /// <summary>Derruba a sessão que guarda o bloqueio do destino do banco da finalização.</summary>
    /// <param name="banco">O banco.</param>
    /// <param name="cancelamento">Cancela a queda.</param>
    /// <returns>A tarefa.</returns>
    public abstract Task DerrubarBloqueioAsync(BancoDaFinalizacao banco, CancellationToken cancelamento);

    /// <summary>
    /// Troca, como administrador, o texto da <see cref="EstatisticasEsperadas.Comum"/>: o sentinela sai, e entra o
    /// <see cref="EstatisticasEsperadas.Marcador"/>.
    /// </summary>
    /// <param name="banco">O banco da finalização.</param>
    /// <param name="cancelamento">Cancela a troca.</param>
    /// <returns>A tarefa.</returns>
    public abstract Task TrocarLinhasDasEstatisticasAsync(BancoDaFinalizacao banco, CancellationToken cancelamento);
}

/// <summary>O que a fixture faz com o diário criado, para a suíte conferir que o dialeto o recusa sem executar nada.</summary>
public enum Adulteracao
{
    /// <summary>A definição guardada de uma chave removida ganha outra ação do <c>ALTER TABLE</c> depois dela, com o sentinela.</summary>
    DefinicaoComOutraAcao,

    /// <summary>Outro papel ganha o direito de mudar uma coluna do diário.</summary>
    EscritaDeOutroPapel,

    /// <summary>Uma tabela do diário ganha um gatilho, que rodaria código de outro papel a cada gravação.</summary>
    GatilhoNoDiario,

    /// <summary>Uma execução registrada passa a dizer uma versão do diário mais nova que a do dialeto.</summary>
    VersaoMaisNova,
}

/// <summary>Um banco do diário conectado com o login do destino.</summary>
public sealed class BancoDoDiario : IAsyncDisposable
{
    private readonly Func<ValueTask> _aoDescartar;
    private int _descartado;

    /// <summary>Monta o banco.</summary>
    /// <param name="destino">O destino conectado.</param>
    /// <param name="banco">O nome do banco.</param>
    /// <param name="aoDescartar">O que a fixture faz no fim (apagar o banco), depois de descartar o dialeto.</param>
    public BancoDoDiario(DialetoDestino destino, string banco, Func<ValueTask> aoDescartar)
    {
        Destino = destino ?? throw new ArgumentNullException(nameof(destino));
        ArgumentException.ThrowIfNullOrEmpty(banco);
        Banco = banco;
        _aoDescartar = aoDescartar ?? throw new ArgumentNullException(nameof(aoDescartar));
    }

    /// <summary>O destino.</summary>
    public DialetoDestino Destino { get; }

    /// <summary>O nome do banco.</summary>
    public string Banco { get; }

    /// <summary>Descarta o dialeto e apaga o banco; idempotente.</summary>
    /// <returns>A tarefa do descarte.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _descartado, 1) != 0)
        {
            return;
        }

        try
        {
            await Destino.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            await _aoDescartar().ConfigureAwait(false);
        }
    }
}

/// <summary>Um banco da finalização conectado com o login do destino.</summary>
public sealed class BancoDaFinalizacao : IAsyncDisposable
{
    private readonly Func<ValueTask> _aoDescartar;
    private int _descartado;

    /// <summary>Monta o banco.</summary>
    /// <param name="destino">O destino conectado.</param>
    /// <param name="banco">O nome do banco.</param>
    /// <param name="aoDescartar">O que a fixture faz no fim (apagar o banco), depois de descartar o dialeto.</param>
    public BancoDaFinalizacao(DialetoDestino destino, string banco, Func<ValueTask> aoDescartar)
    {
        Destino = destino ?? throw new ArgumentNullException(nameof(destino));
        ArgumentException.ThrowIfNullOrEmpty(banco);
        Banco = banco;
        _aoDescartar = aoDescartar ?? throw new ArgumentNullException(nameof(aoDescartar));
    }

    /// <summary>O destino.</summary>
    public DialetoDestino Destino { get; }

    /// <summary>O nome do banco.</summary>
    public string Banco { get; }

    /// <summary>Descarta o dialeto e apaga o banco; idempotente.</summary>
    /// <returns>A tarefa do descarte.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _descartado, 1) != 0)
        {
            return;
        }

        try
        {
            await Destino.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            await _aoDescartar().ConfigureAwait(false);
        }
    }
}

/// <summary>Os dois bancos de um teste, conectados.</summary>
public sealed class ParDeBancos : IAsyncDisposable
{
    private readonly Func<ValueTask> _aoDescartar;
    private int _descartado;

    /// <summary>Monta o par.</summary>
    /// <param name="origem">A origem conectada.</param>
    /// <param name="destino">O destino conectado.</param>
    /// <param name="bancoOrigem">O nome do banco de origem.</param>
    /// <param name="bancoDestino">O nome do banco de destino.</param>
    /// <param name="aoDescartar">O que a fixture faz no fim (apagar os bancos), depois de descartar os dialetos.</param>
    public ParDeBancos(DialetoOrigem origem, DialetoDestino destino, string bancoOrigem, string bancoDestino, Func<ValueTask> aoDescartar)
    {
        Origem = origem ?? throw new ArgumentNullException(nameof(origem));
        Destino = destino ?? throw new ArgumentNullException(nameof(destino));
        ArgumentException.ThrowIfNullOrEmpty(bancoOrigem);
        ArgumentException.ThrowIfNullOrEmpty(bancoDestino);
        BancoOrigem = bancoOrigem;
        BancoDestino = bancoDestino;
        _aoDescartar = aoDescartar ?? throw new ArgumentNullException(nameof(aoDescartar));
    }

    /// <summary>A origem.</summary>
    public DialetoOrigem Origem { get; }

    /// <summary>O destino.</summary>
    public DialetoDestino Destino { get; }

    /// <summary>O nome do banco de origem.</summary>
    public string BancoOrigem { get; }

    /// <summary>O nome do banco de destino.</summary>
    public string BancoDestino { get; }

    /// <summary>Descarta os dialetos e apaga os bancos; idempotente.</summary>
    /// <returns>A tarefa do descarte.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _descartado, 1) != 0)
        {
            return;
        }

        // Um descarte que falhe não impede os outros: o banco com conexão aberta não seria apagado.
        try
        {
            await Origem.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            try
            {
                await Destino.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                await _aoDescartar().ConfigureAwait(false);
            }
        }
    }
}

/// <summary>A tabela longa da origem (<see cref="FixtureDialeto.CriarTabelaLongaAsync"/>).</summary>
/// <param name="Coluna">A coluna inteira, com os valores de 1 até <paramref name="Linhas"/>, um por linha.</param>
/// <param name="Linhas">O número de linhas.</param>
public sealed record TabelaLonga(ReferenciaColuna Coluna, long Linhas);
