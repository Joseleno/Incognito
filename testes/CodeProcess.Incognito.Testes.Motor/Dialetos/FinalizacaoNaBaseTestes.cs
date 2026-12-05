using System.Diagnostics;
using System.Reflection;
using CodeProcess.Incognito.Dialetos;

namespace CodeProcess.Incognito.Testes.Motor.Dialetos;

/// <summary>
/// As regras da finalização que a base do contrato garante, sem depender do dialeto: os argumentos conferidos antes dele, uma
/// operação por vez, a limpeza recusada onde o banco não limpa, e os resultados que não aceitam o impossível nem mostram nomes.
/// </summary>
public sealed class FinalizacaoNaBaseTestes
{
    private static readonly NomeObjeto _objeto = new("loja", "segredo");

    // Cada operação, com argumentos válidos.
    private static readonly Dictionary<string, Func<FinalizacaoDestino, CancellationToken, Task>> _operacoes = new()
    {
        ["AjustarSequence"] = (finalizacao, token) => finalizacao.AjustarSequenceAsync(_objeto, 7, chamada: true, podeBaixar: false, token),
        ["ApagarObjetosGrandes"] = (finalizacao, token) => finalizacao.ApagarObjetosGrandesAsync(null, token),
        ["AtualizarVisao"] = (finalizacao, token) => finalizacao.AtualizarVisaoAsync(_objeto, comDados: true, token),
        ["AtualizarEstatisticas"] = (finalizacao, token) => finalizacao.AtualizarEstatisticasAsync(_objeto, token),
        ["LimparEstatisticas"] = (finalizacao, token) => finalizacao.LimparEstatisticasAsync(_objeto, AlcanceLimpeza.Tudo, token),
    };

    public static TheoryData<string> Operacoes => [.. _operacoes.Keys];

    [Fact]
    public void Toda_operacao_publica_da_finalizacao_esta_nos_testes()
    {
        var publicas = typeof(FinalizacaoDestino).GetMethods()
            .Where(metodo => metodo.DeclaringType == typeof(FinalizacaoDestino) && !metodo.IsSpecialName)
            .Select(metodo => metodo.Name.Replace("Async", "", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);

        Assert.Equal(publicas, _operacoes.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task O_argumento_invalido_e_recusado_sem_chamar_o_dialeto()
    {
        var token = TestContext.Current.CancellationToken;
        var finalizacao = new FinalizacaoDeTeste();

        await Assert.ThrowsAsync<ArgumentNullException>(() => finalizacao.AjustarSequenceAsync(null!, 7, chamada: true, podeBaixar: true, token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => finalizacao.AtualizarVisaoAsync(null!, comDados: true, token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => finalizacao.AtualizarEstatisticasAsync(null!, token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => finalizacao.LimparEstatisticasAsync(null!, AlcanceLimpeza.Tudo, token));
        SemNumero(await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => finalizacao.ApagarObjetosGrandesAsync(-739051826473905182, token)));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => finalizacao.LimparEstatisticasAsync(_objeto, (AlcanceLimpeza)9, token));

        Assert.Empty(finalizacao.Chamadas);
    }

    [Fact]
    public async Task Limpar_sem_a_capacidade_e_recusado_sem_chamar_o_dialeto()
    {
        var finalizacao = new FinalizacaoDeTeste { Limpa = false };

        await Assert.ThrowsAsync<InvalidOperationException>(() => finalizacao.LimparEstatisticasAsync(_objeto, AlcanceLimpeza.SoONaoRefeito, TestContext.Current.CancellationToken));

        Assert.Empty(finalizacao.Chamadas);
    }

    [Theory]
    [MemberData(nameof(Operacoes))]
    public async Task Cada_operacao_chega_ao_dialeto_com_o_que_foi_pedido(string operacao)
    {
        using var fonte = new CancellationTokenSource();
        var finalizacao = new FinalizacaoDeTeste();

        await _operacoes[operacao](finalizacao, fonte.Token);

        var chamada = Assert.Single(finalizacao.Chamadas);
        Assert.Equal(fonte.Token, chamada.Token);
        Assert.Equal(
            operacao switch
            {
                "AjustarSequence" => "AjustarSequence loja.segredo 7 True False",
                "ApagarObjetosGrandes" => "ApagarObjetosGrandes ",
                "AtualizarVisao" => "AtualizarVisao loja.segredo True",
                "AtualizarEstatisticas" => "AtualizarEstatisticas loja.segredo",
                _ => "LimparEstatisticas loja.segredo Tudo",
            },
            chamada.Texto);
    }

    [Fact]
    public async Task Cada_valor_do_pedido_chega_ao_dialeto_sem_troca()
    {
        // Os outros valores de cada escolha: com um só, uma constante no lugar do argumento passaria.
        var token = TestContext.Current.CancellationToken;
        var finalizacao = new FinalizacaoDeTeste();

        foreach (var (chamada, podeBaixar) in new[] { (false, false), (false, true), (true, false), (true, true) })
        {
            await finalizacao.AjustarSequenceAsync(_objeto, 7, chamada, podeBaixar, token);
        }

        await finalizacao.ApagarObjetosGrandesAsync(0, token);
        await finalizacao.ApagarObjetosGrandesAsync(12, token);
        await finalizacao.AtualizarVisaoAsync(_objeto, comDados: false, token);
        await finalizacao.LimparEstatisticasAsync(_objeto, AlcanceLimpeza.SoONaoRefeito, token);

        Assert.Equal(
            [
                "AjustarSequence loja.segredo 7 False False",
                "AjustarSequence loja.segredo 7 False True",
                "AjustarSequence loja.segredo 7 True False",
                "AjustarSequence loja.segredo 7 True True",
                "ApagarObjetosGrandes 0",
                "ApagarObjetosGrandes 12",
                "AtualizarVisao loja.segredo False",
                "LimparEstatisticas loja.segredo SoONaoRefeito",
            ],
            finalizacao.Chamadas.Select(chamada => chamada.Texto));
    }

    [Theory]
    [MemberData(nameof(Operacoes))]
    public async Task A_operacao_em_paralelo_e_recusada_e_a_seguinte_passa(string operacao)
    {
        var token = TestContext.Current.CancellationToken;
        var solta = new TaskCompletionSource();
        var finalizacao = new FinalizacaoDeTeste { Antes = () => solta.Task };
        var primeira = finalizacao.AtualizarEstatisticasAsync(_objeto, token);

        // Com prazo: sem a recusa, a segunda operação esperaria para sempre em vez de falhar.
        await Assert.ThrowsAsync<InvalidOperationException>(() => _operacoes[operacao](finalizacao, token).WaitAsync(TimeSpan.FromSeconds(30), token));
        Assert.Single(finalizacao.Chamadas);

        solta.SetResult();
        await primeira;
        await _operacoes[operacao](finalizacao, token);
        Assert.Equal(2, finalizacao.Chamadas.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_operacao_que_falha_libera_a_seguinte(bool sincrona)
    {
        var token = TestContext.Current.CancellationToken;
        var finalizacao = new FinalizacaoDeTeste { Antes = () => sincrona ? throw new IncognitoException("INC3399", "Falhou.") : Task.FromException(new IncognitoException("INC3399", "Falhou.")) };

        foreach (var operacao in _operacoes.Values)
        {
            Assert.Equal("INC3399", (await Assert.ThrowsAsync<IncognitoException>(() => operacao(finalizacao, token))).Codigo);
        }
    }

    [Fact]
    public void O_lote_apagado_recusa_o_impossivel_e_so_mostra_a_contagem()
    {
        SemNumero(Assert.Throws<ArgumentOutOfRangeException>(() => new LoteApagado { Apagados = -739051826, Ultimo = null, EstatisticaLimpa = false }));
        SemNumero(Assert.Throws<ArgumentOutOfRangeException>(() => new LoteApagado { Apagados = 1, Ultimo = -739051826473905182, EstatisticaLimpa = false }));

        Assert.Null(new LoteApagado { Apagados = 0, Ultimo = null, EstatisticaLimpa = true }.Ultimo);
        Assert.Equal("LoteApagado (3 apagados)", new LoteApagado { Apagados = 3, Ultimo = 48213, EstatisticaLimpa = false }.ToString());
    }

    [Theory]
    [InlineData(typeof(LoteApagado), nameof(LoteApagado.Apagados))]
    [InlineData(typeof(LoteApagado), nameof(LoteApagado.Ultimo))]
    [InlineData(typeof(LoteApagado), nameof(LoteApagado.EstatisticaLimpa))]
    [InlineData(typeof(EstatisticasAtualizadas), nameof(EstatisticasAtualizadas.SemLinhas))]
    [InlineData(typeof(EstatisticasAtualizadas), nameof(EstatisticasAtualizadas.ColunasNaoRefeitas))]
    [InlineData(typeof(EstatisticasAtualizadas), nameof(EstatisticasAtualizadas.ObjetosNaoRefeitos))]
    public void O_dialeto_diz_cada_parte_do_resultado_e_nada_aprova_por_omissao(Type tipo, string propriedade)
    {
        // Vazio ou nulo é o caso otimista (tudo refeito, nada sobrou): o dialeto o escreve, nunca o herda do padrão.
        Assert.True(tipo.GetProperty(propriedade)!.IsDefined(typeof(System.Runtime.CompilerServices.RequiredMemberAttribute)));
    }

    [Fact]
    public void O_depurador_nao_mostra_o_identificador_do_lote()
    {
        Assert.Equal(nameof(LoteApagado), typeof(LoteApagado).GetCustomAttribute<DebuggerDisplayAttribute>()?.Value);
        MemberInfo[] comIdentificador =
        [
            typeof(LoteApagado).GetProperty(nameof(LoteApagado.Ultimo))!,
            .. typeof(LoteApagado).GetFields(BindingFlags.Instance | BindingFlags.NonPublic).Where(campo => campo.FieldType == typeof(long?)),
        ];

        Assert.Equal(2, comIdentificador.Length);
        Assert.All(comIdentificador, membro => Assert.Equal(DebuggerBrowsableState.Never, membro.GetCustomAttribute<DebuggerBrowsableAttribute>()?.State));
    }

    [Fact]
    public void As_estatisticas_atualizadas_copiam_as_listas_e_so_mostram_as_contagens()
    {
        Assert.Throws<ArgumentNullException>(() => new EstatisticasAtualizadas { SemLinhas = null!, ColunasNaoRefeitas = [], ObjetosNaoRefeitos = [] });
        Assert.Throws<ArgumentNullException>(() => new EstatisticasAtualizadas { SemLinhas = [null!], ColunasNaoRefeitas = [], ObjetosNaoRefeitos = [] });
        Assert.Throws<ArgumentNullException>(() => new EstatisticasAtualizadas { SemLinhas = [], ColunasNaoRefeitas = null!, ObjetosNaoRefeitos = [] });
        Assert.Throws<ArgumentNullException>(() => new EstatisticasAtualizadas { SemLinhas = [], ColunasNaoRefeitas = [], ObjetosNaoRefeitos = [null!] });

        var semLinhas = new List<NomeObjeto> { _objeto };
        var atualizadas = new EstatisticasAtualizadas
        {
            SemLinhas = semLinhas,
            ColunasNaoRefeitas = [new ReferenciaColuna(_objeto, "senha")],
            ObjetosNaoRefeitos = [new NomeObjeto("loja", "indice"), new NomeObjeto("loja", "estendida")],
        };
        semLinhas.Clear();

        Assert.Equal([_objeto], atualizadas.SemLinhas);
        Assert.Equal("EstatisticasAtualizadas (1 sem linhas, 1 colunas e 2 objetos não refeitos)", atualizadas.ToString());
    }

    [Fact]
    public void A_situacao_da_visao_nao_informada_e_o_padrao()
    {
        Assert.Equal(SituacaoVisao.Indefinida, default);
        Assert.Equal(AlcanceLimpeza.Tudo, default);
    }

    // O número pode ser o identificador de um large object: nem a mensagem nem o valor da exceção o levam.
    private static void SemNumero(ArgumentOutOfRangeException recusa)
    {
        Assert.Null(recusa.ActualValue);
        Assert.DoesNotContain("739051826", recusa.ToString(), StringComparison.Ordinal);
    }

    private sealed class FinalizacaoDeTeste : FinalizacaoDestino
    {
        internal List<(string Texto, CancellationToken Token)> Chamadas { get; } = [];

        internal bool Limpa { get; init; } = true;

        internal Func<Task> Antes { get; init; } = () => Task.CompletedTask;

        public override bool LimpaEstatisticas => Limpa;

        protected override Task<bool> AjustarSequenceAsyncCore(NomeObjeto sequence, long valor, bool chamada, bool podeBaixar, CancellationToken cancelamento) =>
            Fazer($"AjustarSequence {sequence} {valor} {chamada} {podeBaixar}", true, cancelamento);

        protected override Task<LoteApagado> ApagarObjetosGrandesAsyncCore(long? depoisDe, CancellationToken cancelamento) =>
            Fazer($"ApagarObjetosGrandes {depoisDe}", new LoteApagado { Apagados = 0, Ultimo = null, EstatisticaLimpa = false }, cancelamento);

        protected override Task<SituacaoVisao> AtualizarVisaoAsyncCore(NomeObjeto visao, bool comDados, CancellationToken cancelamento) =>
            Fazer($"AtualizarVisao {visao} {comDados}", SituacaoVisao.Atualizada, cancelamento);

        protected override Task<EstatisticasAtualizadas> AtualizarEstatisticasAsyncCore(NomeObjeto alvo, CancellationToken cancelamento) =>
            Fazer($"AtualizarEstatisticas {alvo}", new EstatisticasAtualizadas { SemLinhas = [], ColunasNaoRefeitas = [], ObjetosNaoRefeitos = [] }, cancelamento);

        protected override Task<IReadOnlyList<NomeObjeto>> LimparEstatisticasAsyncCore(NomeObjeto alvo, AlcanceLimpeza alcance, CancellationToken cancelamento) =>
            Fazer<IReadOnlyList<NomeObjeto>>($"LimparEstatisticas {alvo} {alcance}", [], cancelamento);

        // Síncrona até o Antes: a falha síncrona sai antes da tarefa, como um dialeto pode fazer.
        private Task<T> Fazer<T>(string texto, T resultado, CancellationToken cancelamento)
        {
            Chamadas.Add((texto, cancelamento));
            var antes = Antes();
            return Depois();

            async Task<T> Depois()
            {
                await antes;
                return resultado;
            }
        }
    }
}
