using System.Globalization;
using CodeProcess.Incognito.Dialetos;
using CodeProcess.Incognito.Transformadores;

namespace CodeProcess.Incognito.Testes.Conformidade;

/// <summary>As leituras que a finalização do destino usa: o valor atual das sequences da origem e os extremos das colunas.</summary>
public abstract partial class ConformidadeDialetoTestes<TFixture>
{
    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task Os_ultimos_valores_da_origem_sao_lidos_com_a_chamada()
    {
        if (!Esperado.UltimosValores.Existe)
        {
            return;
        }

        var cancelamento = TestContext.Current.CancellationToken;
        var casos = Esperado.UltimosValores.Valor;
        var acesso = (await LerOrigemAsync()).Acesso;
        var legiveis = acesso?.Sequences.Where(permissoes => permissoes.PodeLerUltimoValor == true).Select(permissoes => permissoes.Nome).ToHashSet() ?? [];
        Assert.True(
            legiveis.Contains(casos.Chamada.Sequence) && legiveis.Contains(casos.Recomecada.Sequence) && !legiveis.Contains(casos.SemPermissao),
            "Últimos valores: as sequences declaradas não são as que o leitor lê e não lê.");

        // Duas vezes: a leitura não avança a sequence.
        for (var vez = 1; vez <= 2; vez++)
        {
            var lidos = await Par.Origem.Dados.LerUltimosValoresAsync([casos.Recomecada.Sequence, casos.Chamada.Sequence], cancelamento);
            Assert.True(lidos.Count == 2, $"Últimos valores: lidas {lidos.Count} sequences, pedidas 2.");
            foreach (var (esperada, chamada) in new[] { (casos.Chamada, true), (casos.Recomecada, false) })
            {
                Assert.True(lidos.TryGetValue(esperada.Sequence, out var lido), $"Últimos valores: {esperada.Sequence} não foi lida.");
                Assert.True(lido.Valor == esperada.Valor, $"Últimos valores: {esperada.Sequence} lida com outro valor (leitura {vez}).");
                Assert.True(lido.Chamada == chamada, $"Últimos valores: {esperada.Sequence} lida com a chamada {lido.Chamada}, esperada {chamada} (leitura {vez}).");
            }
        }

        // A que não se lê falha, com um código, e sem o valor da que foi lida antes dela; nunca sai com um valor.
        var inexistente = new NomeObjeto(casos.Chamada.Sequence.Esquema, "sequence_que_nao_existe");
        foreach (var recusada in new[] { casos.SemPermissao, casos.Tabela, inexistente })
        {
            var erro = await Record.ExceptionAsync(() => Par.Origem.Dados.LerUltimosValoresAsync([casos.Chamada.Sequence, recusada], cancelamento));
            Assert.True(erro is not null, $"Últimos valores: {recusada} foi lida em vez de falhar.");
            Assert.True(
                erro is IncognitoException { Codigo: var codigo } && DaFaixaDosDialetos(codigo),
                $"Últimos valores: a falha de {recusada} saiu como {erro.GetType().Name}, sem um código da faixa dos dialetos.");
            Assert.True(
                !erro.ToString().Contains(casos.Chamada.Valor.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal) && !TemSentinela(erro.ToString()),
                $"Últimos valores: a falha de {recusada} traz um valor lido.");
        }

        var depois = await Par.Origem.Dados.LerUltimosValoresAsync([casos.Chamada.Sequence], cancelamento);
        Assert.True(depois[casos.Chamada.Sequence].Valor == casos.Chamada.Valor, "Últimos valores: depois de uma falha, a sequence foi lida com outro valor.");
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task Os_extremos_sao_lidos_como_a_copia_le()
    {
        var cancelamento = TestContext.Current.CancellationToken;
        var maiores = Esperado.MaioresValores;
        MaiorValorEsperado[] casos =
        [
            maiores.Comum,
            maiores.SemValor,
            maiores.SoNegativos,
            .. maiores.Particionada.Existe ? [maiores.Particionada.Valor] : Array.Empty<MaiorValorEsperado>(),
            .. maiores.MaeDeHeranca.Existe ? [maiores.MaeDeHeranca.Valor] : Array.Empty<MaiorValorEsperado>(),
        ];
        await using var sessao = await Par.Origem.AbrirLeituraAsync(Pedido(1), cancelamento);
        var leitor = sessao.Leitores[0];
        foreach (var caso in casos)
        {
            var extremos = await leitor.LerExtremosAsync(Extremos(caso.Coluna.Tabela, Item(caso.Coluna, Extremo.Maior), Item(caso.Coluna, Extremo.Menor)), cancelamento);
            Assert.True(extremos[0] == caso.Valor, $"Extremos: o maior de {caso.Coluna} lido {(extremos[0] is null ? "nulo" : "com outro valor")}, diferente do declarado.");
            Assert.True(extremos[1] == caso.Menor, $"Extremos: o menor de {caso.Coluna} lido {(extremos[1] is null ? "nulo" : "com outro valor")}, diferente do declarado.");
        }

        // Cada extremo na sua faixa, com as duas pontas, e na ordem do pedido; também na sessão do destino.
        var comum = maiores.Comum.Coluna;
        long[] valores = [.. Esperado.LeituraDasLinhas.ValoresDaComum.Order()];
        Assert.True(
            valores.Length > 1 && valores[^1] == maiores.Comum.Valor && valores[0] == maiores.Comum.Menor,
            $"Extremos: os valores declarados de {comum} não têm o maior e o menor declarados.");
        (ExtremoDeColuna Item, long? Esperado)[] faixas =
        [
            (Item(comum, Extremo.Maior, maximo: valores[^1] - 1), valores[^2]),
            (Item(comum, Extremo.Menor, minimo: valores[0] + 1), valores[1]),
            (Item(comum, Extremo.Maior, valores[0], valores[0]), valores[0]),
            (Item(comum, Extremo.Menor, valores[^1], valores[^1]), valores[^1]),
            (Item(comum, Extremo.Maior, minimo: valores[^1] + 1), null),
            (Item(comum, Extremo.Menor, maximo: valores[0] - 1), null),
            (Item(comum, Extremo.Menor), valores[0]),
        ];
        await using var doDestino = await Par.Destino.AbrirLeituraAsync(Pedido(1), cancelamento);
        foreach (var (lado, deste) in new[] { ("origem", leitor), ("destino", doDestino.Leitores[0]) })
        {
            var lidos = await deste.LerExtremosAsync(Extremos(comum.Tabela, [.. faixas.Select(faixa => faixa.Item)]), cancelamento);
            for (var i = 0; i < faixas.Length; i++)
            {
                Assert.True(lidos[i] == faixas[i].Esperado, $"Extremos: {lado}: o item {i} de {comum} saiu de outra faixa ou fora da ordem.");
            }
        }

        // A coluna de texto é recusada também depois de uma inteira, sem trazer o texto das linhas, e o leitor continua.
        var texto = maiores.ColunaDeTexto;
        var inteira = (await LerOrigemAsync()).Tabelas.Single(tabela => tabela.Nome.Equals(texto.Tabela)).Colunas.FirstOrDefault(coluna => coluna.Tipo == TipoColuna.Inteiro);
        Assert.True(inteira is not null, $"Extremos: a tabela {texto.Tabela} não tem coluna inteira ao lado da de texto.");
        var recusa = await Record.ExceptionAsync(() => leitor.LerExtremosAsync(
            Extremos(texto.Tabela, Item(new ReferenciaColuna(texto.Tabela, inteira.Nome), Extremo.Maior), Item(texto, Extremo.Menor)), cancelamento));
        Assert.True(recusa is not null, $"Extremos: a coluna de texto {texto} foi lida como inteira.");
        Assert.True(
            recusa is IncognitoException { Codigo: var codigo } && DaFaixaDosDialetos(codigo),
            $"Extremos: a recusa da coluna de texto {texto} saiu como {recusa.GetType().Name}, sem um código da faixa dos dialetos.");
        Assert.True(!TemSentinela(recusa.ToString()), $"Extremos: a recusa da coluna de texto {texto} traz o valor das linhas.");
        var depois = await Record.ExceptionAsync(() => leitor.LerExtremosAsync(Extremos(comum.Tabela, Item(comum, Extremo.Maior)), cancelamento));
        Assert.True(depois is null, $"Extremos: o leitor não leu depois da recusa da coluna de texto ({depois?.GetType().Name}).");
    }

    private static PedidoExtremos Extremos(NomeObjeto tabela, params ExtremoDeColuna[] itens) => new() { Tabela = tabela, Itens = itens };

    private static ExtremoDeColuna Item(ReferenciaColuna coluna, Extremo extremo, long minimo = long.MinValue, long maximo = long.MaxValue) =>
        new() { Coluna = coluna.Coluna, Extremo = extremo, Faixa = new FaixaInteira { Minimo = minimo, Maximo = maximo } };
}
