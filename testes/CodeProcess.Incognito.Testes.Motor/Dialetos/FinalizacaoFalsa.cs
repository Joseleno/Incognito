using CodeProcess.Incognito.Dialetos;
using CodeProcess.Incognito.Testes.Conformidade;

namespace CodeProcess.Incognito.Testes.Motor.Dialetos;

/// <summary>
/// A finalização falsa: exige a concessão viva, ajusta as sequences do estado do banco como o contrato diz (no sentido do
/// incremento, na faixa e só as que o login lê e ajusta), recusa o objeto que não existe, não faz nada com o cancelamento
/// já pedido e limpa só na variante completa (onde também limpa antes de refazer).
/// </summary>
internal sealed class FinalizacaoFalsa(BloqueioFalso bloqueio, EstadoDaFinalizacaoFalsa estado, bool limpa, Defeito defeito) : FinalizacaoDestino
{
    // Com o defeito, o dialeto limpa e diz que o banco não limpa.
    public override bool LimpaEstatisticas => limpa && defeito != Defeito.LimpezaNaoDeclarada;

    protected override Task<bool> AjustarSequenceAsyncCore(NomeObjeto sequence, long valor, bool chamada, bool podeBaixar, CancellationToken cancelamento) =>
        Fazer(() => estado.Ajustar(sequence, valor, chamada, podeBaixar, defeito), cancelamento);

    protected override Task<LoteApagado> ApagarObjetosGrandesAsyncCore(long? depoisDe, CancellationToken cancelamento) =>
        Fazer(() => estado.ApagarObjetosGrandes(depoisDe, limpa, defeito), cancelamento);

    protected override Task<SituacaoVisao> AtualizarVisaoAsyncCore(NomeObjeto visao, bool comDados, CancellationToken cancelamento) =>
        Fazer(() => estado.AtualizarVisao(visao, comDados, defeito), cancelamento);

    protected override Task<EstatisticasAtualizadas> AtualizarEstatisticasAsyncCore(NomeObjeto alvo, CancellationToken cancelamento) =>
        Fazer(() => estado.AtualizarEstatisticas(alvo, limpa, defeito), cancelamento);

    protected override Task<IReadOnlyList<NomeObjeto>> LimparEstatisticasAsyncCore(NomeObjeto alvo, AlcanceLimpeza alcance, CancellationToken cancelamento) =>
        Fazer(() => estado.LimparEstatisticas(alvo, alcance, defeito), cancelamento);

    internal static IncognitoException Inexistente() => new("INC3399", "O objeto não existe no destino.");

    private Task<T> Fazer<T>(Func<T> operacao, CancellationToken cancelamento)
    {
        try
        {
            var concessao = bloqueio.Viva;
            if (concessao is null && defeito != Defeito.FinalizacaoSemConcessao)
            {
                throw new InvalidOperationException("A finalização só trabalha com a concessão viva.");
            }

            if (concessao is { Viva: false } && defeito != Defeito.FinalizacaoNaoPercebeQueda)
            {
                concessao.MarcarPerda();
                throw new IncognitoException("INC3399", "O bloqueio se perdeu.");
            }

            // O cancelamento pedido antes: nada é feito.
            if (cancelamento.IsCancellationRequested && defeito != Defeito.FinalizacaoIgnoraCancelamento)
            {
                return Task.FromCanceled<T>(cancelamento);
            }

            return Task.FromResult(operacao());
        }
        catch (Exception excecao)
        {
            return Task.FromException<T>(excecao);
        }
    }
}

/// <summary>As sequences de um banco falso, como o banco da finalização da suíte as deixa: o estado muda com o ajuste.</summary>
internal sealed class EstadoDaFinalizacaoFalsa
{
    /// <summary>A ascendente, já chamada.</summary>
    internal static readonly SequenceDoAjuste Ascendente = new(new NomeObjeto("fin", "seq_sobe"), 500, true, 1, 1, 100_000);

    /// <summary>A descendente, já chamada.</summary>
    internal static readonly SequenceDoAjuste Descendente = new(new NomeObjeto("fin", "seq_desce"), -500, true, -5, -100_000, -1);

    /// <summary>A que recomeçou.</summary>
    internal static readonly SequenceDoAjuste Recomecada = new(new NomeObjeto("fin", "seq_recomecada"), 700, false, 1, 1, 100_000);

    /// <summary>A que o login nem lê nem ajusta.</summary>
    internal static readonly NomeObjeto SemPermissao = new("fin", "seq_alheia");

    /// <summary>A que o login ajusta e não lê.</summary>
    internal static readonly NomeObjeto SoAtualiza = new("fin", "seq_so_atualiza");

    /// <summary>A view sobre a tabela.</summary>
    internal static readonly NomeObjeto Base = new("fin", "v_base");

    /// <summary>A view que lê a base.</summary>
    internal static readonly NomeObjeto Topo = new("fin", "v_topo");

    /// <summary>A view cuja atualização falha.</summary>
    internal static readonly NomeObjeto ComFalha = new("fin", "v_unica");

    /// <summary>A view que o login não atualiza.</summary>
    internal static readonly NomeObjeto Alheia = new("fin", "v_alheia");

    /// <summary>A view que lê uma tabela de outro servidor.</summary>
    internal static readonly NomeObjeto Remota = new("fin", "v_remota");

    /// <summary>O texto da tabela das views antes da troca.</summary>
    internal const string SentinelaDaVisao = "SentinelaVisao7f3a";

    /// <summary>O começo do texto da tabela das views depois da troca.</summary>
    internal const string MarcadorDaVisao = "MarcadorNovo";

    // A tabela das views e o conteúdo de cada view populada (nulo: sem dados).
    private readonly List<string> _fonte = [SentinelaDaVisao + "1", SentinelaDaVisao + "2"];
    private readonly Dictionary<NomeObjeto, List<string>?> _visoes = new()
    {
        [Base] = [SentinelaDaVisao + "1", SentinelaDaVisao + "2"],
        [Topo] = [SentinelaDaVisao + "1"],
        [ComFalha] = null,
        [Alheia] = ["1"],
        [Remota] = null,
    };

    /// <summary>A tabela com linhas, o sentinela e o que o banco não refaz.</summary>
    internal static readonly NomeObjeto EstComum = new("fin", "est_comum");

    /// <summary>A estendida de colunas da vazia, com alvo zero.</summary>
    internal static readonly NomeObjeto EstVaziaColunas = new("fin", "est_vazia_colunas");

    /// <summary>A estendida com expressão da vazia, que não se recria.</summary>
    internal static readonly NomeObjeto EstVaziaExpressao = new("fin", "est_vazia_expressao");

    /// <summary>A tabela com linhas que já foi mãe.</summary>
    internal static readonly NomeObjeto EstExMae = new("fin", "est_ex_mae");

    /// <summary>A tabela sem linha que só guarda a herdada.</summary>
    internal static readonly NomeObjeto EstSoHerdada = new("fin", "est_so_herdada");

    /// <summary>A tabela nunca analisada.</summary>
    internal static readonly NomeObjeto EstNunca = new("fin", "est_nunca");

    /// <summary>O texto que as estatísticas guardam onde a análise não as refaz.</summary>
    internal const string Residual = "residual7c2d9e";

    /// <summary>A estendida desligada da comum.</summary>
    internal static readonly NomeObjeto EstEstendida = new("fin", "est_desligada");

    /// <summary>O índice de expressão de alvo zero da comum.</summary>
    internal static readonly NomeObjeto EstIndice = new("fin", "est_expressao");

    /// <summary>A tabela sem linhas.</summary>
    internal static readonly NomeObjeto EstVazia = new("fin", "est_vazia");

    /// <summary>A particionada.</summary>
    internal static readonly NomeObjeto EstParticionada = new("fin", "est_particionada");

    /// <summary>A partição vazia.</summary>
    internal static readonly NomeObjeto EstParteVazia = new("fin", "est_parte_vazia");

    /// <summary>A tabela de outro papel.</summary>
    internal static readonly NomeObjeto EstAlheia = new("fin", "est_alheia");

    /// <summary>A mãe com uma filha estrangeira.</summary>
    internal static readonly NomeObjeto EstMae = new("fin", "est_mae");

    /// <summary>O texto das estatísticas da comum antes da troca.</summary>
    internal const string SentinelaDaEstatistica = "SentinelaEstat5b1e";

    /// <summary>O texto da comum depois da troca.</summary>
    internal const string MarcadorDaEstatistica = "MarcadorEstat";

    // O texto da comum e o das estatísticas dela que a análise refaz; o residual de cada lugar que ela não refaz (na comum, a
    // coluna de alvo zero; na particionada, a herdada da raiz; vazio depois de limpo); e a definição de cada estendida.
    private string _linhasDaComum = SentinelaDaEstatistica;
    private string _estatisticasDaComum = SentinelaDaEstatistica;
    private readonly Dictionary<NomeObjeto, string> _residuais = new[] { EstComum, EstIndice, EstEstendida, EstVazia, EstVaziaColunas, EstVaziaExpressao, EstParteVazia, EstParticionada, EstExMae }
        .ToDictionary(objeto => objeto, _ => Residual);

    private readonly Dictionary<NomeObjeto, (string Corpo, int Alvo)?> _definicoes = new()
    {
        [EstEstendida] = ("mcv (nome, desligada)", 50),
        [EstVaziaColunas] = ("mcv, dependencies (a, b)", 0),
        [EstVaziaExpressao] = ("(lower(a))", -1),
    };

    /// <summary>O máximo que um lote apaga no banco falso.</summary>
    internal const int PorLote = 7;

    private readonly Lock _trava = new();

    // Os objetos segurados por outra sessão.
    private readonly HashSet<NomeObjeto> _seguradas = [];

    // Os large objects, pelo identificador, e se são de outro papel.
    private readonly SortedDictionary<long, bool> _objetosGrandes = [];
    private long _proximoObjeto = 16_384;
    private readonly Dictionary<NomeObjeto, Atual> _sequences = new()
    {
        [Ascendente.Sequence] = new(Ascendente, ajustavel: true),
        [Descendente.Sequence] = new(Descendente, ajustavel: true),
        [Recomecada.Sequence] = new(Recomecada, ajustavel: true),
        [SemPermissao] = new(new SequenceDoAjuste(SemPermissao, 30, true, 1, 1, 100_000), ajustavel: false),
        [SoAtualiza] = new(new SequenceDoAjuste(SoAtualiza, 40, true, 1, 1, 100_000), ajustavel: false),
    };

    /// <summary>O valor atual e a chamada, como o administrador os lê.</summary>
    internal (long Valor, bool Chamada) Ler(NomeObjeto sequence)
    {
        lock (_trava)
        {
            var atual = _sequences[sequence];
            return (atual.Valor, atual.Chamada);
        }
    }

    /// <summary>Cria large objects, do login ou de outro papel, e devolve os identificadores.</summary>
    internal IReadOnlyList<long> CriarObjetosGrandes(int quantos, bool alheios)
    {
        lock (_trava)
        {
            var criados = new List<long>();
            for (var i = 0; i < quantos; i++)
            {
                criados.Add(_proximoObjeto);
                _objetosGrandes.Add(_proximoObjeto++, alheios);
            }

            return criados;
        }
    }

    /// <summary>Quantos large objects o banco tem, de qualquer dono.</summary>
    internal int ContarObjetosGrandes()
    {
        lock (_trava)
        {
            return _objetosGrandes.Count;
        }
    }

    /// <summary>
    /// Um lote dos large objects do login depois do anterior; no fim, confere que não sobrou nenhum e, na variante que limpa,
    /// diz que limpou a estatística. Com os defeitos.
    /// </summary>
    internal LoteApagado ApagarObjetosGrandes(long? depoisDe, bool limpa, Defeito defeito)
    {
        lock (_trava)
        {
            var lote = _objetosGrandes.Where(objeto => objeto.Key > (depoisDe ?? 0) && (!objeto.Value || defeito == Defeito.LoteApagaAlheio))
                .Select(objeto => objeto.Key).Take(PorLote).ToArray();
            if (lote.Length == 0)
            {
                return _objetosGrandes.Count > 0 && defeito != Defeito.LoteSemConferenciaFinal
                    ? throw new IncognitoException(
                        "INC3399",
                        defeito == Defeito.LoteSobraComIdentificador
                            ? $"Sobrou o large object {_objetosGrandes.Keys.First()} no destino, que o login não apaga."
                            : "Sobrou large object no destino que o login não apaga.")
                    : new LoteApagado
                    {
                        Apagados = 0,
                        Ultimo = null,
                        EstatisticaLimpa = defeito switch { Defeito.LoteNaoDizALimpeza => false, Defeito.LoteDizALimpezaSemLimpar => true, _ => limpa },
                    };
            }

            foreach (var objeto in lote)
            {
                _objetosGrandes.Remove(objeto);
            }

            return new LoteApagado
            {
                Apagados = lote.Length + (defeito == Defeito.LoteContaAMais && lote.Length < PorLote ? 1 : 0),
                Ultimo = lote[^1],
                EstatisticaLimpa = defeito == Defeito.LoteLimpaNoMeio,
            };
        }
    }

    /// <summary>O conteúdo de uma view; nulo sem dados.</summary>
    internal IReadOnlyList<string>? LerVisao(NomeObjeto visao)
    {
        lock (_trava)
        {
            return _visoes[visao] is { } linhas ? [.. linhas] : null;
        }
    }

    /// <summary>A troca do texto da tabela das views.</summary>
    internal void TrocarFonte()
    {
        lock (_trava)
        {
            for (var i = 0; i < _fonte.Count; i++)
            {
                _fonte[i] = MarcadorDaVisao + (i + 1);
            }
        }
    }

    /// <summary>A atualização de uma view, com os defeitos.</summary>
    internal SituacaoVisao AtualizarVisao(NomeObjeto visao, bool comDados, Defeito defeito)
    {
        lock (_trava)
        {
            ConferirSegurado(visao, defeito);
            if (!_visoes.ContainsKey(visao) || visao.Equals(Alheia) || (visao.Equals(Remota) && defeito != Defeito.VisaoRemotaAtualizada))
            {
                throw new IncognitoException("INC3399", "A view não existe, o login não a atualiza ou ela lê de outro servidor.");
            }

            if (!comDados)
            {
                if (defeito != Defeito.VisaoEsvaziadaComDado)
                {
                    _visoes[visao] = null;
                }

                return SituacaoVisao.Atualizada;
            }

            if (visao.Equals(Topo) && _visoes[Base] is null)
            {
                return defeito == Defeito.VisaoAdiadaComoErro ? throw new IncognitoException("INC3399", "A view lida está sem dados.") : SituacaoVisao.Adiada;
            }

            if (visao.Equals(ComFalha))
            {
                throw new IncognitoException("INC3399", defeito == Defeito.VisaoFalhaComValor ? $"Chave repetida: {_fonte[0]}." : "A consulta da view falhou.");
            }

            _visoes[visao] = visao.Equals(Topo) ? [_visoes[Base]!.Min(StringComparer.Ordinal)!] : visao.Equals(Base) ? [.. _fonte] : ["1"];
            return SituacaoVisao.Atualizada;
        }
    }

    /// <summary>O conteúdo das estatísticas de uma tabela, de um índice ou de uma estendida.</summary>
    internal string LerEstatisticas(NomeObjeto objeto)
    {
        lock (_trava)
        {
            var residual = _residuais.GetValueOrDefault(objeto, "");
            return objeto.Equals(EstComum) ? $"{_estatisticasDaComum} {residual}" : residual;
        }
    }

    /// <summary>Se a tabela guarda estatística, como o login a vê, com os defeitos: a alheia ele não enxerga.</summary>
    internal bool? TemEstatisticas(NomeObjeto tabela, Defeito defeito)
    {
        lock (_trava)
        {
            if (tabela.Equals(EstAlheia))
            {
                return defeito == Defeito.EstatisticasInvisiveisComoAusentes ? false : null;
            }

            if (tabela.Equals(EstNunca))
            {
                return defeito == Defeito.EstatisticasInventadas;
            }

            if (tabela.Equals(EstSoHerdada))
            {
                return defeito != Defeito.EstatisticasHerdadasIgnoradas;
            }

            if (tabela.Equals(EstVazia))
            {
                return defeito != Defeito.EstatisticasDaVaziaIgnoradas && (_residuais[EstVazia].Length > 0 || _residuais[EstVaziaColunas].Length > 0 || _residuais[EstVaziaExpressao].Length > 0);
            }

            return tabela.Equals(EstComum) || tabela.Equals(EstExMae) || tabela.Equals(EstParticionada) || tabela.Equals(EstParteVazia)
                ? true
                : throw new DialetoRecusouException("INC3399", "A tabela não existe no destino.");
        }
    }

    /// <summary>A definição de uma estendida; nula se não existe.</summary>
    internal string? LerDefinicao(NomeObjeto estatistica)
    {
        lock (_trava)
        {
            return _definicoes.GetValueOrDefault(estatistica) is { } definicao ? $"{definicao.Corpo} alvo {definicao.Alvo}" : null;
        }
    }

    /// <summary>A troca do texto da comum.</summary>
    internal void TrocarLinhasDasEstatisticas()
    {
        lock (_trava)
        {
            _linhasDaComum = MarcadorDaEstatistica;
        }
    }

    /// <summary>A atualização das estatísticas, limpando antes onde o banco limpa, com os defeitos.</summary>
    internal EstatisticasAtualizadas AtualizarEstatisticas(NomeObjeto alvo, bool limpa, Defeito defeito)
    {
        lock (_trava)
        {
            if (alvo.Equals(EstAlheia) && defeito == Defeito.AnalisePuladaEmSilencio)
            {
                return Atualizadas([], [], []);
            }

            if (alvo.Equals(EstMae) && defeito == Defeito.AnaliseRemota)
            {
                return Atualizadas([], [], []);
            }

            if (!(alvo.Equals(EstComum) || alvo.Equals(EstVazia) || alvo.Equals(EstParticionada) || alvo.Equals(EstExMae) || alvo.Equals(Base)))
            {
                const string Mensagem = "O alvo não existe, o login não o analisa ou ele chega a outro servidor.";
                var recusa = defeito == Defeito.FalhaDaFinalizacaoComInterna
                    ? new IncognitoException("INC3399", Mensagem, new InvalidOperationException("O banco recusou."))
                    : new IncognitoException("INC3399", Mensagem);
                if (defeito == Defeito.FalhaDaFinalizacaoComValorNoData)
                {
                    recusa.Data["valor"] = SentinelaDaEstatistica;
                }

                throw recusa;
            }

            ConferirSegurado(alvo, defeito);

            var antes = limpa && defeito != Defeito.LimpezaAntesOmitida;
            if (alvo.Equals(EstComum))
            {
                if (defeito != Defeito.AnaliseNaoRefaz)
                {
                    _estatisticasDaComum = _linhasDaComum;
                }

                if (antes)
                {
                    Limpar(EstComum);
                    if (defeito != Defeito.LimpezaSemOsIndices)
                    {
                        Limpar(EstIndice);
                    }
                }

                return limpa
                    ? Atualizadas([], [], [EstEstendida])
                    : Atualizadas([], [new ReferenciaColuna(EstComum, "desligada")], [EstEstendida, EstIndice]);
            }

            if (alvo.Equals(EstParticionada))
            {
                Limpar(EstParticionada);
                if (antes && defeito != Defeito.LimpezaSoDaRaiz)
                {
                    Limpar(EstParteVazia);
                }
            }

            if (antes && (alvo.Equals(EstVazia) || (alvo.Equals(EstExMae) && defeito != Defeito.LimpezaSoDoProprio)))
            {
                Limpar(alvo);
            }

            return Atualizadas(alvo.Equals(EstVazia) ? [EstVazia] : alvo.Equals(EstParticionada) ? [EstParteVazia] : [], [], []);

            EstatisticasAtualizadas Atualizadas(NomeObjeto[] semLinhas, ReferenciaColuna[] colunas, NomeObjeto[] objetos) => new()
            {
                SemLinhas = defeito == Defeito.AnaliseSemLinhasOmitida ? [] : semLinhas,
                ColunasNaoRefeitas = defeito == Defeito.AnaliseNaoRefeitosOmitidos ? [] : colunas,
                ObjetosNaoRefeitos = defeito == Defeito.AnaliseNaoRefeitosOmitidos ? [] : objetos,
            };
        }
    }

    /// <summary>A limpeza das estatísticas, com os defeitos: a estendida com expressão não se recria.</summary>
    internal IReadOnlyList<NomeObjeto> LimparEstatisticas(NomeObjeto alvo, AlcanceLimpeza alcance, Defeito defeito)
    {
        lock (_trava)
        {
            if ((alvo.Equals(EstAlheia) && defeito == Defeito.LimpezaPuladaEmSilencio) || (alvo.Equals(EstMae) && defeito == Defeito.LimpezaRemota))
            {
                return [];
            }

            if (!(alvo.Equals(EstComum) || alvo.Equals(EstVazia) || alvo.Equals(EstParticionada) || alvo.Equals(EstParteVazia) || alvo.Equals(EstExMae) || alvo.Equals(Base)))
            {
                throw new IncognitoException("INC3399", "O alvo não existe, o login não o limpa ou ele chega a outro servidor.");
            }

            var tudo = alcance == AlcanceLimpeza.Tudo;
            var naoLimpos = new List<NomeObjeto>();
            if (alvo.Equals(EstComum))
            {
                Limpar(EstComum);
                if (tudo || defeito == Defeito.LimpezaParcialApagaTudo)
                {
                    _estatisticasDaComum = "";
                }

                if (defeito != Defeito.LimpezaSemOsIndices)
                {
                    Limpar(EstIndice);
                }

                Recriar(EstEstendida);
            }
            else if (alvo.Equals(EstVazia))
            {
                if (tudo && defeito != Defeito.LimpezaTudoSemAsColunas)
                {
                    Limpar(EstVazia);
                }

                Recriar(EstVaziaColunas);
                if (tudo)
                {
                    naoLimpos.Add(EstVaziaExpressao);
                }
            }
            else if (tudo)
            {
                Limpar(alvo);
                if (alvo.Equals(EstParticionada))
                {
                    Limpar(EstParteVazia);
                }
            }

            return defeito == Defeito.LimpezaOmiteONaoLimpo ? [] : naoLimpos;

            void Recriar(NomeObjeto estendida)
            {
                switch (defeito)
                {
                    case Defeito.LimpezaNaoRecriaAEstendida:
                        return;
                    case Defeito.LimpezaPerdeAEstendida:
                        _definicoes[estendida] = null;
                        _residuais.Remove(estendida);
                        return;
                    case Defeito.LimpezaPerdeOAlvo:
                        _definicoes[estendida] = _definicoes[estendida]!.Value with { Alvo = -1 };
                        break;
                    default:
                        break;
                }

                Limpar(estendida);
            }
        }
    }

    private void Limpar(NomeObjeto objeto) => _residuais[objeto] = "";

    /// <summary>Segura ou solta um objeto, como outra sessão.</summary>
    internal void Segurar(NomeObjeto objeto, bool segurar)
    {
        lock (_trava)
        {
            _ = segurar ? _seguradas.Add(objeto) : _seguradas.Remove(objeto);
        }
    }

    // O objeto segurado por outra sessão: a operação falha com código, sem mudar nada.
    private void ConferirSegurado(NomeObjeto objeto, Defeito defeito)
    {
        if (_seguradas.Contains(objeto) && defeito != Defeito.FinalizacaoSeguradaIgnorada)
        {
            throw defeito == Defeito.FinalizacaoSeguradaSemCodigo
                ? new TimeoutException("A espera pela trava se esgotou.")
                : new IncognitoException("INC3399", "O objeto estava em uso por outra sessão.");
        }
    }

    /// <summary>O ajuste, com os defeitos.</summary>
    internal bool Ajustar(NomeObjeto sequence, long valor, bool chamada, bool podeBaixar, Defeito defeito)
    {
        lock (_trava)
        {
            if (!_sequences.TryGetValue(sequence, out var atual))
            {
                throw new IncognitoException("INC3399", "A sequence não existe no destino.");
            }

            if (!atual.Ajustavel && defeito != Defeito.AjusteSemPermissao)
            {
                throw new IncognitoException("INC3399", "O login não lê e ajusta a sequence.");
            }

            var faixa = atual.Faixa;
            if ((valor < faixa.Minimo || valor > faixa.Maximo) && defeito != Defeito.AjusteForaDaFaixa)
            {
                throw new IncognitoException("INC3399", "O ajuste não cabe na faixa da sequence.");
            }

            // A ordem é a do próximo valor que sairia: o valor, mais um passo se já saiu.
            var proximo = (Int128)atual.Valor + (atual.Chamada ? faixa.Incremento : 0);
            var pedido = (Int128)valor + (chamada ? faixa.Incremento : 0);
            var adiante = defeito == Defeito.AjusteComparaOValor
                ? (faixa.Incremento > 0 ? atual.Valor < valor : atual.Valor > valor) || (atual.Valor == valor && chamada && !atual.Chamada)
                : faixa.Incremento > 0 ? pedido > proximo : pedido < proximo;
            if (!podeBaixar && defeito != Defeito.AjusteBaixaSemPoder && !adiante)
            {
                return false;
            }

            atual.Valor = valor;
            atual.Chamada = chamada || defeito == Defeito.AjusteSemAChamada;
            return true;
        }
    }

    private sealed class Atual(SequenceDoAjuste faixa, bool ajustavel)
    {
        internal SequenceDoAjuste Faixa { get; } = faixa;

        internal bool Ajustavel { get; } = ajustavel;

        internal long Valor { get; set; } = faixa.Valor;

        internal bool Chamada { get; set; } = faixa.Chamada;
    }
}
