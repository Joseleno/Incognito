using CodeProcess.Incognito.Dialetos;
using CodeProcess.Incognito.Execucao;
using CodeProcess.Incognito.Interno;

namespace CodeProcess.Incognito.Testes.Motor.Planejamento;

/// <summary>
/// A finalização pelo envoltório: só no destino e com a concessão viva; a perda do bloqueio, antes ou durante a operação, sai
/// como <c>INC4001</c> (saída 1), nunca como cancelamento; nenhuma mensagem do dialeto sai (o nome do objeto, escapado, é o que
/// o motor pediu), e a recusa é falha; o que o dialeto devolve e se contradiz é falha, nunca aceito.
/// </summary>
public sealed class FinalizacaoNoEnvoltorioTestes
{
    private const string Sentinela = ProvedorDoPlanejar.Sentinela;

    // O valor da sequence, que nenhuma saída pode trazer: 18 dígitos, sem forma de documento.
    private const long Valor = 739051826473905182;

    // O nome vem do catálogo: o ESC e a troca de direção saem escapados.
    private static readonly NomeObjeto _objeto = new("loja", "pedidos\u001b[2J\u202E");

    // O nome que o dialeto devolve não foi o motor que pediu: não sai em falha nenhuma.
    private static readonly NomeObjeto _devolvido = new("loja", Sentinela);

    private const string Escapado = @"loja.pedidos\u001B[2J\u202E";

    // Cada operação da finalização pelo envoltório, com a operação do dialeto que ela chama.
    private static readonly Dictionary<Operacao, Func<DialetoProtegido, DialetoProtegido.ConcessaoProtegida, CancellationToken, Task>> _operacoes = new()
    {
        [Operacao.AjustarSequence] = (destino, concessao, token) => destino.AjustarSequenceAsync(concessao, _objeto, Valor, chamada: true, podeBaixar: true, token),
        [Operacao.ApagarObjetosGrandes] = (destino, concessao, token) => destino.ApagarObjetosGrandesAsync(concessao, Valor, token),
        [Operacao.AtualizarVisao] = (destino, concessao, token) => destino.AtualizarVisaoAsync(concessao, _objeto, comDados: true, token),
        [Operacao.AtualizarEstatisticas] = (destino, concessao, token) => destino.AtualizarEstatisticasAsync(concessao, _objeto, token),
        [Operacao.LimparEstatisticas] = (destino, concessao, token) => destino.LimparEstatisticasAsync(concessao, _objeto, AlcanceLimpeza.Tudo, token),
    };

    public static TheoryData<Operacao> Operacoes => [.. _operacoes.Keys];

    [Theory]
    [MemberData(nameof(Operacoes))]
    public async Task Com_o_bloqueio_perdido_a_operacao_sai_com_INC4001_sem_chamar_o_dialeto(Operacao operacao)
    {
        // A leitura da parte e a da capacidade também lançariam, e a perda vem antes delas.
        var provedor = new ProvedorDoPlanejar
        {
            Lancar = (chamada, _) => chamada is Operacao.ObterFinalizacao or Operacao.LimpaEstatisticas ? new InvalidOperationException(Sentinela) : null,
        };
        await using var destino = await ConectarAsync(provedor);
        await using var concessao = await AdquirirAsync(destino);
        provedor.Concessoes[0].Perder();

        var perda = await Assert.ThrowsAsync<BloqueioDestinoException>(() => _operacoes[operacao](destino, concessao, TestContext.Current.CancellationToken));

        SemVazamento(perda);
        Assert.Equal(("INC4001", 1), (perda.Codigo, ClassificadorDeSaida.De(perda)));
        Assert.DoesNotContain($"{operacao}:destino", provedor.Chamadas);
    }

    [Theory]
    [MemberData(nameof(Operacoes))]
    public async Task Com_a_concessao_ja_liberada_ou_nula_a_operacao_e_recusada_sem_chamar_o_dialeto(Operacao operacao)
    {
        var provedor = new ProvedorDoPlanejar();
        await using var destino = await ConectarAsync(provedor);
        var concessao = await AdquirirAsync(destino);
        await concessao.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => _operacoes[operacao](destino, concessao, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentNullException>(() => _operacoes[operacao](destino, null!, TestContext.Current.CancellationToken));

        Assert.DoesNotContain($"{operacao}:destino", provedor.Chamadas);
    }

    [Theory]
    [MemberData(nameof(Operacoes))]
    public async Task A_perda_durante_a_operacao_sai_com_INC4001_e_nao_como_cancelamento(Operacao operacao)
    {
        // O dialeto recebe o token ligado à perda: ele cancela a operação, e o envoltório diz que foi a perda.
        ProvedorDoPlanejar? provedor = null;
        provedor = new ProvedorDoPlanejar
        {
            NaFinalizacao = async (_, token) =>
            {
                provedor!.Concessoes[0].Perder();
                await Task.Delay(Timeout.Infinite, token);
            },
        };
        await using var destino = await ConectarAsync(provedor);
        await using var concessao = await AdquirirAsync(destino);

        // Com prazo: sem o token ligado, a operação esperaria para sempre em vez de falhar.
        var perda = await Assert.ThrowsAsync<BloqueioDestinoException>(() => _operacoes[operacao](destino, concessao, TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));

        SemVazamento(perda);
        Assert.Equal(("INC4001", 1), (perda.Codigo, ClassificadorDeSaida.De(perda)));
    }

    [Theory]
    [MemberData(nameof(Operacoes))]
    public async Task A_operacao_que_termina_bem_com_a_perda_volta_e_a_seguinte_sai_com_INC4001(Operacao operacao)
    {
        // Como no diário: o dialeto confere o bloqueio na própria transação, e quem chama confere a concessão depois da
        // última operação da finalização.
        ProvedorDoPlanejar? provedor = null;
        provedor = new ProvedorDoPlanejar
        {
            NaFinalizacao = (_, _) =>
            {
                provedor!.Concessoes[0].Perder();
                return Task.CompletedTask;
            },
        };
        await using var destino = await ConectarAsync(provedor);
        await using var concessao = await AdquirirAsync(destino);

        await _operacoes[operacao](destino, concessao, TestContext.Current.CancellationToken);

        var perda = await Assert.ThrowsAsync<BloqueioDestinoException>(() => _operacoes[operacao](destino, concessao, TestContext.Current.CancellationToken));
        Assert.Equal("INC4001", perda.Codigo);
        Assert.Single(provedor.Chamadas, chamada => chamada == $"{operacao}:destino");
    }

    [Theory]
    [MemberData(nameof(Operacoes))]
    public async Task A_excecao_que_vem_com_a_perda_nao_sai_nem_na_interna(Operacao operacao)
    {
        ProvedorDoPlanejar? provedor = null;
        provedor = new ProvedorDoPlanejar
        {
            NaFinalizacao = (_, _) =>
            {
                provedor!.Concessoes[0].Perder();
                return Task.FromException(new ExcecaoDoDriver());
            },
        };
        await using var destino = await ConectarAsync(provedor);
        await using var concessao = await AdquirirAsync(destino);

        var perda = await Assert.ThrowsAsync<BloqueioDestinoException>(() => _operacoes[operacao](destino, concessao, TestContext.Current.CancellationToken));

        SemVazamento(perda);
        Assert.Equal("INC4001", perda.Codigo);
    }

    [Theory]
    [MemberData(nameof(Operacoes))]
    public async Task A_perda_vence_o_cancelamento_de_quem_chama(Operacao operacao)
    {
        using var cancelar = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        ProvedorDoPlanejar? provedor = null;
        provedor = new ProvedorDoPlanejar
        {
            NaFinalizacao = async (_, token) =>
            {
                provedor!.Concessoes[0].Perder();
                await cancelar.CancelAsync();
                token.ThrowIfCancellationRequested();
            },
        };
        await using var destino = await ConectarAsync(provedor);
        await using var concessao = await AdquirirAsync(destino);

        await Assert.ThrowsAsync<BloqueioDestinoException>(() => _operacoes[operacao](destino, concessao, cancelar.Token));
    }

    [Theory]
    [MemberData(nameof(Operacoes))]
    public async Task O_cancelamento_de_quem_chama_continua_cancelamento_e_sem_a_interna(Operacao operacao)
    {
        var provedor = new ProvedorDoPlanejar
        {
            NaFinalizacao = async (_, token) =>
            {
                try
                {
                    await Task.Delay(Timeout.Infinite, token);
                }
                catch (OperationCanceledException cancelado)
                {
                    // Como o driver: o erro do servidor, com o comando, vai na interna.
                    throw new OperationCanceledException(Sentinela, new InvalidOperationException(Sentinela, cancelado), token);
                }
            },
        };
        await using var destino = await ConectarAsync(provedor);
        await using var concessao = await AdquirirAsync(destino);
        using var cancelar = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var emCurso = _operacoes[operacao](destino, concessao, cancelar.Token);

        await cancelar.CancelAsync();
        var cancelado = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => emCurso.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));

        Assert.Equal(130, ClassificadorDeSaida.De(cancelado));
        SemVazamento(cancelado);
    }

    [Theory]
    [MemberData(nameof(Operacoes))]
    public async Task Nenhuma_mensagem_do_dialeto_sai_e_a_recusa_e_falha_com_o_nome_escapado(Operacao operacao)
    {
        var lancadas = new Exception[]
        {
            new IncognitoException("INC3399", Sentinela),
            new DialetoRecusouException("INC3399", Sentinela),
            new IncognitoHostil("INC3399", lancaAoLer: true),
            new InvalidOperationException(Sentinela),
            new ExcecaoDoDriver(),
        };
        foreach (var sincrono in new[] { false, true })
        {
            foreach (var lancada in lancadas)
            {
                var provedor = new ProvedorDoPlanejar { Sincrono = sincrono, Lancar = (chamada, _) => chamada == operacao ? lancada : null };
                await using var destino = await ConectarAsync(provedor);
                await using var concessao = await AdquirirAsync(destino);

                var falha = await Assert.ThrowsAsync<FalhaDialetoException>(() => _operacoes[operacao](destino, concessao, TestContext.Current.CancellationToken));

                SemVazamento(falha);
                Assert.Equal(lancada is IncognitoException ? "INC3399" : "INC3001", falha.Codigo);
                Assert.Equal(1, ClassificadorDeSaida.De(falha));
                Assert.Equal(operacao != Operacao.ApagarObjetosGrandes, falha.Message.Contains(Escapado, StringComparison.Ordinal));
            }
        }
    }

    [Theory]
    [MemberData(nameof(Operacoes))]
    public async Task A_parte_que_falha_ao_ser_obtida_ou_que_nao_existe_e_falha(Operacao operacao)
    {
        var provedores = new ProvedorDoPlanejar[]
        {
            new() { Lancar = (chamada, _) => chamada == Operacao.ObterFinalizacao ? new InvalidOperationException(Sentinela) : null },
            new() { SemFinalizacao = true },
        };
        foreach (var provedor in provedores)
        {
            await using var destino = await ConectarAsync(provedor);
            await using var concessao = await AdquirirAsync(destino);

            var falha = await Assert.ThrowsAsync<FalhaDialetoException>(() => _operacoes[operacao](destino, concessao, TestContext.Current.CancellationToken));

            SemVazamento(falha);
            Assert.Equal("INC3001", falha.Codigo);
            Assert.DoesNotContain(nameof(NullReferenceException), falha.Message, StringComparison.Ordinal);
            Assert.DoesNotContain($"{operacao}:destino", provedor.Chamadas);
        }
    }

    [Theory]
    [MemberData(nameof(Operacoes))]
    public async Task Na_origem_a_finalizacao_e_defeito_do_motor(Operacao operacao)
    {
        var provedor = new ProvedorDoPlanejar();
        await using var origem = await DialetoProtegido.ConectarAsync(provedor, "postgresql", LadoBanco.Origem, new SegredoConexao("origem"), TestContext.Current.CancellationToken);
        await using var destino = await ConectarAsync(provedor);
        await using var concessao = await AdquirirAsync(destino);

        await Assert.ThrowsAsync<InvalidOperationException>(() => _operacoes[operacao](origem, concessao, TestContext.Current.CancellationToken));
        Assert.Throws<InvalidOperationException>(() => origem.LimpaEstatisticas());
    }

    [Fact]
    public async Task O_argumento_invalido_e_defeito_do_motor_e_nao_falha_do_dialeto()
    {
        var token = TestContext.Current.CancellationToken;
        var provedor = new ProvedorDoPlanejar();
        await using var destino = await ConectarAsync(provedor);
        await using var concessao = await AdquirirAsync(destino);
        var antes = provedor.Chamadas.Count;

        await Assert.ThrowsAsync<ArgumentNullException>(() => destino.AjustarSequenceAsync(concessao, null!, Valor, chamada: true, podeBaixar: true, token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => destino.AtualizarVisaoAsync(concessao, null!, comDados: true, token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => destino.AtualizarEstatisticasAsync(concessao, null!, token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => destino.LimparEstatisticasAsync(concessao, null!, AlcanceLimpeza.Tudo, token));
        var recusa = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => destino.ApagarObjetosGrandesAsync(concessao, -Valor, token));
        SemVazamento(recusa);
        Assert.Null(recusa.ActualValue);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => destino.LimparEstatisticasAsync(concessao, _objeto, (AlcanceLimpeza)9, token));

        Assert.Equal(antes, provedor.Chamadas.Count);
    }

    [Theory]
    [InlineData(Operacao.ApagarObjetosGrandes)]
    [InlineData(Operacao.AtualizarEstatisticas)]
    [InlineData(Operacao.LimparEstatisticas)]
    public async Task O_resultado_nulo_e_falha(Operacao operacao)
    {
        await using var destino = await ConectarAsync(new ProvedorDoPlanejar { Nulo = operacao });
        await using var concessao = await AdquirirAsync(destino);

        var falha = await Assert.ThrowsAsync<FalhaDialetoException>(() => _operacoes[operacao](destino, concessao, TestContext.Current.CancellationToken));

        SemVazamento(falha);
        Assert.Equal("INC3001", falha.Codigo);
        Assert.DoesNotContain(nameof(NullReferenceException), falha.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, true)]
    [InlineData(false, false, true)]

    // Podendo baixar, nada justifica não ajustar: o valor anterior, que pode ser o da origem, ficaria na sequence.
    [InlineData(false, true, false)]
    public async Task O_ajuste_devolve_se_mudou_e_o_que_nao_mudou_podendo_baixar_e_falha(bool mudou, bool podeBaixar, bool aceito)
    {
        await using var destino = await ConectarAsync(new ProvedorDoPlanejar { Ajustou = mudou });
        await using var concessao = await AdquirirAsync(destino);
        var emCurso = destino.AjustarSequenceAsync(concessao, _objeto, Valor, chamada: false, podeBaixar, TestContext.Current.CancellationToken);

        if (aceito)
        {
            Assert.Equal(mudou, await emCurso);
        }
        else
        {
            var falha = await Assert.ThrowsAsync<FalhaDialetoException>(() => emCurso);
            SemVazamento(falha);
            Assert.Equal("INC3002", falha.Codigo);
            Assert.Contains(Escapado, falha.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task O_argumento_invalido_sai_na_tarefa_e_nao_na_chamada()
    {
        await using var destino = await ConectarAsync(new ProvedorDoPlanejar());
        await using var concessao = await AdquirirAsync(destino);
        var token = TestContext.Current.CancellationToken;

        Task[] tarefas =
        [
            destino.AjustarSequenceAsync(concessao, null!, Valor, chamada: true, podeBaixar: true, token),
            destino.ApagarObjetosGrandesAsync(concessao, -1, token),
            destino.AtualizarVisaoAsync(concessao, null!, comDados: true, token),
            destino.AtualizarEstatisticasAsync(concessao, null!, token),
            destino.LimparEstatisticasAsync(concessao, null!, AlcanceLimpeza.Tudo, token),
        ];

        Assert.All(tarefas, tarefa => Assert.IsAssignableFrom<ArgumentException>(tarefa.Exception?.InnerException));
    }

    [Fact]
    public async Task Cada_valor_do_pedido_chega_ao_dialeto_sem_troca()
    {
        // Os dois valores de cada escolha: com um só, uma constante no lugar do argumento passaria.
        var token = TestContext.Current.CancellationToken;
        var provedor = new ProvedorDoPlanejar();
        await using var destino = await ConectarAsync(provedor);
        await using var concessao = await AdquirirAsync(destino);
        var outro = new NomeObjeto("loja", "itens");

        foreach (var (chamada, podeBaixar) in new[] { (false, false), (false, true), (true, false), (true, true) })
        {
            await destino.AjustarSequenceAsync(concessao, _objeto, Valor, chamada, podeBaixar, token);
        }

        await destino.AtualizarVisaoAsync(concessao, _objeto, comDados: true, token);
        await destino.AtualizarVisaoAsync(concessao, outro, comDados: false, token);
        await destino.AtualizarEstatisticasAsync(concessao, _objeto, token);
        await destino.AtualizarEstatisticasAsync(concessao, outro, token);
        await destino.LimparEstatisticasAsync(concessao, _objeto, AlcanceLimpeza.Tudo, token);
        await destino.LimparEstatisticasAsync(concessao, outro, AlcanceLimpeza.SoONaoRefeito, token);

        Assert.Equal([(_objeto, Valor, false, false), (_objeto, Valor, false, true), (_objeto, Valor, true, false), (_objeto, Valor, true, true)], provedor.Ajustes);
        Assert.Equal([(_objeto, true), (outro, false)], provedor.Atualizadas);
        Assert.Equal([_objeto, outro], provedor.Analisados);
        Assert.Equal([(_objeto, AlcanceLimpeza.Tudo), (outro, AlcanceLimpeza.SoONaoRefeito)], provedor.Limpezas);
    }

    public static TheoryData<int, bool, bool> Visoes => new()
    {
        { (int)SituacaoVisao.Atualizada, true, true },
        { (int)SituacaoVisao.Atualizada, false, true },
        { (int)SituacaoVisao.Adiada, true, true },

        // Sem dados nada se lê: não há o que adiar.
        { (int)SituacaoVisao.Adiada, false, false },
        { (int)SituacaoVisao.Indefinida, true, false },
        { (int)SituacaoVisao.Indefinida, false, false },
        { 7, true, false },
    };

    [Theory]
    [MemberData(nameof(Visoes))]
    public async Task A_situacao_da_visao_desconhecida_ou_impossivel_e_falha(int situacao, bool comDados, bool aceita)
    {
        await using var destino = await ConectarAsync(new ProvedorDoPlanejar { Visao = (SituacaoVisao)situacao });
        await using var concessao = await AdquirirAsync(destino);
        var emCurso = destino.AtualizarVisaoAsync(concessao, _objeto, comDados, TestContext.Current.CancellationToken);

        if (aceita)
        {
            Assert.Equal((SituacaoVisao)situacao, await emCurso);
        }
        else
        {
            var falha = await Assert.ThrowsAsync<FalhaDialetoException>(() => emCurso);
            SemVazamento(falha);
            Assert.Equal("INC3002", falha.Codigo);
        }
    }

    public static TheoryData<long?, int, long?, bool, bool> Lotes => new()
    {
        // O fim da varredura, no começo e no meio, com a estatística limpa ou não.
        { null, 0, null, false, true },
        { 10L, 0, null, false, true },
        { null, 0, null, true, true },
        { 10L, 0, null, true, true },
        { null, 3, 12L, false, true },
        { 10L, 3, 12L, false, true },

        // Os do lote sumiram entre a leitura e o apagar: nada apagado, e a varredura avança.
        { 10L, 0, 12L, false, true },

        // A estatística só se limpa no fim: o lote que segue e diz que limpou se contradiz.
        { null, 3, 12L, true, false },
        { 10L, 0, 12L, true, false },

        // Sem progresso, o laço do motor não acabaria.
        { Valor, 3, Valor, false, false },
        { Valor + 1, 3, Valor, false, false },
        { Valor, 0, Valor - 1, false, false },

        // Apagou, e não diz até onde.
        { null, 3, null, false, false },
        { Valor, 3, null, true, false },
    };

    [Theory]
    [MemberData(nameof(Lotes))]
    public async Task O_lote_sem_progresso_ou_que_se_contradiz_e_falha(long? depoisDe, int apagados, long? ultimo, bool limpa, bool aceito)
    {
        var provedor = new ProvedorDoPlanejar { Lote = new LoteApagado { Apagados = apagados, Ultimo = ultimo, EstatisticaLimpa = limpa } };
        await using var destino = await ConectarAsync(provedor);
        await using var concessao = await AdquirirAsync(destino);
        var emCurso = destino.ApagarObjetosGrandesAsync(concessao, depoisDe, TestContext.Current.CancellationToken);

        if (aceito)
        {
            var lote = await emCurso;
            Assert.Equal((apagados, ultimo, limpa), (lote.Apagados, lote.Ultimo, lote.EstatisticaLimpa));
            Assert.Equal([depoisDe], provedor.DepoisDe);
        }
        else
        {
            var falha = await Assert.ThrowsAsync<FalhaDialetoException>(() => emCurso);
            SemVazamento(falha);
            Assert.Equal("INC3002", falha.Codigo);
        }
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task O_fim_que_diz_que_limpou_num_banco_que_nao_limpa_se_contradiz(bool limpa, bool aceito)
    {
        var provedor = new ProvedorDoPlanejar { LimpaEstatisticas = false, Lote = new LoteApagado { Apagados = 0, Ultimo = null, EstatisticaLimpa = limpa } };
        await using var destino = await ConectarAsync(provedor);
        await using var concessao = await AdquirirAsync(destino);
        var emCurso = destino.ApagarObjetosGrandesAsync(concessao, 10L, TestContext.Current.CancellationToken);

        if (aceito)
        {
            Assert.False((await emCurso).EstatisticaLimpa);
        }
        else
        {
            var falha = await Assert.ThrowsAsync<FalhaDialetoException>(() => emCurso);
            SemVazamento(falha);
            Assert.Equal("INC3002", falha.Codigo);
        }
    }

    // O resultado do ANALYZE com um nome repetido, por lista.
    private static readonly Dictionary<string, EstatisticasAtualizadas> _repetidas = new()
    {
        ["sem linhas"] = new() { SemLinhas = [_devolvido, new NomeObjeto(_devolvido.Esquema, _devolvido.Nome)], ColunasNaoRefeitas = [], ObjetosNaoRefeitos = [] },
        ["colunas"] = new() { SemLinhas = [], ColunasNaoRefeitas = [new ReferenciaColuna(_devolvido, Sentinela), new ReferenciaColuna(_devolvido, Sentinela)], ObjetosNaoRefeitos = [] },
        ["objetos"] = new() { SemLinhas = [], ColunasNaoRefeitas = [], ObjetosNaoRefeitos = [_devolvido, _devolvido] },
    };

    public static TheoryData<string> Repetidas => [.. _repetidas.Keys];

    [Theory]
    [MemberData(nameof(Repetidas))]
    public async Task As_estatisticas_com_nome_repetido_sao_falha(string lista)
    {
        await using var destino = await ConectarAsync(new ProvedorDoPlanejar { Estatisticas = _repetidas[lista] });
        await using var concessao = await AdquirirAsync(destino);

        var falha = await Assert.ThrowsAsync<FalhaDialetoException>(() => destino.AtualizarEstatisticasAsync(concessao, _objeto, TestContext.Current.CancellationToken));

        SemVazamento(falha);
        Assert.Equal("INC3002", falha.Codigo);
    }

    [Fact]
    public async Task As_estatisticas_coerentes_passam_como_o_dialeto_as_devolveu()
    {
        var atualizadas = new EstatisticasAtualizadas
        {
            SemLinhas = [_objeto],
            ColunasNaoRefeitas = [new ReferenciaColuna(_objeto, "a"), new ReferenciaColuna(_objeto, "A")],
            ObjetosNaoRefeitos = [_objeto],
        };
        await using var destino = await ConectarAsync(new ProvedorDoPlanejar { Estatisticas = atualizadas });
        await using var concessao = await AdquirirAsync(destino);

        Assert.Same(atualizadas, await destino.AtualizarEstatisticasAsync(concessao, _objeto, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task O_que_nao_se_limpou_volta_copiado_e_a_lista_impossivel_e_falha()
    {
        var token = TestContext.Current.CancellationToken;
        var sobras = new List<NomeObjeto> { _objeto };
        await using (var destino = await ConectarAsync(new ProvedorDoPlanejar { NaoLimpas = sobras }))
        {
            await using var concessao = await AdquirirAsync(destino);
            var devolvidas = await destino.LimparEstatisticasAsync(concessao, _objeto, AlcanceLimpeza.SoONaoRefeito, token);
            sobras.Clear();
            Assert.Equal([_objeto], devolvidas);
        }

        foreach (var impossivel in new IReadOnlyList<NomeObjeto>[] { [null!], [_devolvido, null!], [_devolvido, _devolvido] })
        {
            await using var destino = await ConectarAsync(new ProvedorDoPlanejar { NaoLimpas = impossivel });
            await using var concessao = await AdquirirAsync(destino);
            var recusada = await Assert.ThrowsAsync<FalhaDialetoException>(() => destino.LimparEstatisticasAsync(concessao, _objeto, AlcanceLimpeza.Tudo, token));
            SemVazamento(recusada);
            Assert.Equal("INC3002", recusada.Codigo);
        }

        // A lista é do dialeto, e enumerá-la roda código dele.
        await using var hostil = await ConectarAsync(new ProvedorDoPlanejar { NaoLimpas = new ListaHostil() });
        await using var viva = await AdquirirAsync(hostil);
        var falha = await Assert.ThrowsAsync<FalhaDialetoException>(() => hostil.LimparEstatisticasAsync(viva, _objeto, AlcanceLimpeza.Tudo, token));
        SemVazamento(falha);
        Assert.Equal("INC3001", falha.Codigo);
    }

    [Fact]
    public async Task A_capacidade_de_limpar_e_lida_sem_concessao_e_a_limpeza_sem_ela_e_defeito_do_motor()
    {
        var token = TestContext.Current.CancellationToken;
        await using (var limpa = await ConectarAsync(new ProvedorDoPlanejar()))
        {
            Assert.True(limpa.LimpaEstatisticas());
        }

        var provedor = new ProvedorDoPlanejar { LimpaEstatisticas = false };
        await using var destino = await ConectarAsync(provedor);
        Assert.False(destino.LimpaEstatisticas());
        await using var concessao = await AdquirirAsync(destino);
        await Assert.ThrowsAsync<InvalidOperationException>(() => destino.LimparEstatisticasAsync(concessao, _objeto, AlcanceLimpeza.Tudo, token));
        Assert.DoesNotContain($"{Operacao.LimparEstatisticas}:destino", provedor.Chamadas);
    }

    [Fact]
    public async Task A_capacidade_que_falha_ou_a_parte_que_nao_existe_sai_traduzida()
    {
        var provedores = new ProvedorDoPlanejar[]
        {
            new() { Lancar = (chamada, _) => chamada == Operacao.ObterFinalizacao ? new ExcecaoDoDriver() : null },
            new() { Lancar = (chamada, _) => chamada == Operacao.LimpaEstatisticas ? new DialetoRecusouException("INC2001", Sentinela) : null },
            new() { SemFinalizacao = true },
        };
        foreach (var provedor in provedores)
        {
            await using var destino = await ConectarAsync(provedor);

            var falha = Assert.Throws<FalhaDialetoException>(() => destino.LimpaEstatisticas());

            SemVazamento(falha);
            Assert.Equal("INC3001", falha.Codigo);
        }
    }

    private static void SemVazamento(Exception falha)
    {
        var texto = falha.ToString();
        Assert.Null(falha.InnerException);
        Assert.Empty(falha.Data);
        Assert.DoesNotContain(Sentinela, texto, StringComparison.OrdinalIgnoreCase);

        // O número sem separadores e em hexadecimal também, com o vizinho de um a menos (o outro extremo de um lote).
        var digitos = string.Concat(texto.Where(char.IsAsciiDigit));
        foreach (var numero in new[] { Valor - 1, Valor, Valor + 1 })
        {
            Assert.DoesNotContain(numero.ToString(System.Globalization.CultureInfo.InvariantCulture), digitos, StringComparison.Ordinal);
            Assert.DoesNotContain(numero.ToString("X", System.Globalization.CultureInfo.InvariantCulture), texto, StringComparison.OrdinalIgnoreCase);
        }

        Assert.DoesNotContain(_objeto.Nome, texto, StringComparison.Ordinal);
    }

    private static Task<DialetoProtegido> ConectarAsync(ProvedorDoPlanejar provedor) =>
        DialetoProtegido.ConectarAsync(provedor, "postgresql", LadoBanco.Destino, new SegredoConexao("destino"), TestContext.Current.CancellationToken);

    private static async Task<DialetoProtegido.ConcessaoProtegida> AdquirirAsync(DialetoProtegido destino) =>
        (await destino.TentarAdquirirBloqueioAsync(TestContext.Current.CancellationToken))!;

    // Uma lista cujo conteúdo lança com o sentinela.
    private sealed class ListaHostil : IReadOnlyList<NomeObjeto>
    {
        public int Count => throw new InvalidOperationException(Sentinela);

        public NomeObjeto this[int index] => throw new InvalidOperationException(Sentinela);

        public IEnumerator<NomeObjeto> GetEnumerator() => throw new InvalidOperationException(Sentinela);

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
