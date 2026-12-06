using System.Globalization;
using CodeProcess.Incognito.Dialetos;
using CodeProcess.Incognito.Transformadores;

namespace CodeProcess.Incognito.Testes.Conformidade;

/// <summary>
/// As leituras que a finalização do destino usa (o valor atual das sequences da origem e os extremos das colunas) e a
/// finalização, num banco próprio, de outro dono.
/// </summary>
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

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task O_ajuste_deixa_a_sequence_no_valor_pedido_no_sentido_do_incremento()
    {
        if (!Esperado.Ajustes.Existe)
        {
            return;
        }

        var cancelamento = TestContext.Current.CancellationToken;
        var casos = Esperado.Ajustes.Valor;
        await using var banco = await Fixtura.CriarBancoDaFinalizacaoAsync(cancelamento);
        await using var concessao = await AdquirirAsync(banco.Destino);
        var finalizacao = banco.Destino.Finalizacao;
        foreach (var caso in new[] { casos.Ascendente, casos.Descendente })
        {
            await ConferirSequenceAsync(banco, caso.Sequence, caso.Valor, caso.Chamada, "como o banco a deixou");

            // Adiante, com o valor ainda por sair: o próximo é ele.
            var adiante = caso.Valor + (10 * caso.Incremento);
            Assert.True(await finalizacao.AjustarSequenceAsync(caso.Sequence, adiante, chamada: false, podeBaixar: false, cancelamento), $"Ajuste: {caso.Sequence} não foi ajustada adiante.");
            await ConferirSequenceAsync(banco, caso.Sequence, adiante, false, "depois do ajuste adiante sem a chamada");

            // Atrás, quando se pode baixar: o valor da origem que já saiu.
            var atras = caso.Valor - caso.Incremento;
            Assert.True(await finalizacao.AjustarSequenceAsync(caso.Sequence, atras, chamada: true, podeBaixar: true, cancelamento), $"Ajuste: {caso.Sequence} não foi ajustada atrás podendo baixar.");
            await ConferirSequenceAsync(banco, caso.Sequence, atras, true, "depois do ajuste atrás podendo baixar");
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task O_ajuste_sem_poder_baixar_nunca_volta_a_sequence_atras()
    {
        if (!Esperado.Ajustes.Existe)
        {
            return;
        }

        var cancelamento = TestContext.Current.CancellationToken;
        var casos = Esperado.Ajustes.Valor;
        await using var banco = await Fixtura.CriarBancoDaFinalizacaoAsync(cancelamento);
        await using var concessao = await AdquirirAsync(banco.Destino);
        var finalizacao = banco.Destino.Finalizacao;
        foreach (var caso in new[] { casos.Ascendente, casos.Descendente })
        {
            // A ordem é a do próximo valor que sairia. Atrás no sentido do incremento; o mesmo valor ainda por sair, que é atrás
            // do que já saiu; o mesmo próximo valor por outro caminho; e, onde o passo é maior que um, um valor entre dois passos
            // ainda por sair, que fica atrás do próximo.
            var umaUnidade = caso.Valor + Math.Sign(caso.Incremento);
            foreach (var (valor, chamada) in new[] { (caso.Valor - caso.Incremento, true), (caso.Valor, false), (caso.Valor, true), (caso.Valor + caso.Incremento, false), (umaUnidade, false) })
            {
                Assert.False(await finalizacao.AjustarSequenceAsync(caso.Sequence, valor, chamada, podeBaixar: false, cancelamento), $"Ajuste: {caso.Sequence} foi ajustada sem estar adiante.");
                await ConferirSequenceAsync(banco, caso.Sequence, caso.Valor, caso.Chamada, "depois de um ajuste que não estava adiante");
            }
        }

        // Na que recomeçou, o mesmo valor ainda por sair não muda nada, e o mesmo valor já saído está adiante.
        var recomecada = casos.Recomecada;
        Assert.False(await finalizacao.AjustarSequenceAsync(recomecada.Sequence, recomecada.Valor, chamada: false, podeBaixar: false, cancelamento), $"Ajuste: {recomecada.Sequence} foi ajustada para o próprio estado.");
        await ConferirSequenceAsync(banco, recomecada.Sequence, recomecada.Valor, false, "depois do ajuste para o próprio estado");
        Assert.True(await finalizacao.AjustarSequenceAsync(recomecada.Sequence, recomecada.Valor, chamada: true, podeBaixar: false, cancelamento), $"Ajuste: {recomecada.Sequence} não foi ajustada para o valor já saído.");
        await ConferirSequenceAsync(banco, recomecada.Sequence, recomecada.Valor, true, "depois do ajuste para o valor já saído");
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task O_ajuste_fora_da_faixa_ou_sem_permissao_falha_com_codigo_e_sem_o_valor()
    {
        if (!Esperado.Ajustes.Existe)
        {
            return;
        }

        var cancelamento = TestContext.Current.CancellationToken;
        var casos = Esperado.Ajustes.Valor;
        await using var banco = await Fixtura.CriarBancoDaFinalizacaoAsync(cancelamento);
        await using var concessao = await AdquirirAsync(banco.Destino);
        var finalizacao = banco.Destino.Finalizacao;

        // O valor que nenhuma saída pode trazer: 18 dígitos, sem forma de documento, fora da faixa das duas.
        const long Sentinela = 739_051_826_473_905_182;
        var asc = casos.Ascendente;
        var desc = casos.Descendente;
        (SequenceDoAjuste Caso, long Valor)[] foraDaFaixa = [(asc, Sentinela), (asc, asc.Maximo + 1), (asc, asc.Minimo - 1), (desc, -Sentinela), (desc, desc.Minimo - 1), (desc, desc.Maximo + 1)];
        foreach (var (caso, valor) in foraDaFaixa)
        {
            foreach (var podeBaixar in new[] { false, true })
            {
                await ConferirRecusaDoAjusteAsync(finalizacao, caso.Sequence, valor, podeBaixar, "fora da faixa", [Sentinela]);
                await ConferirSequenceAsync(banco, caso.Sequence, caso.Valor, caso.Chamada, "depois do ajuste fora da faixa");
            }
        }

        var inexistente = new NomeObjeto(asc.Sequence.Esquema, "sequence_que_nao_existe");
        foreach (var recusada in new[] { casos.SemPermissao, casos.SoAtualiza, inexistente })
        {
            foreach (var podeBaixar in new[] { false, true })
            {
                await ConferirRecusaDoAjusteAsync(finalizacao, recusada, asc.Valor + 1, podeBaixar, "sem permissão ou inexistente", [Sentinela]);
            }
        }

        // A recusada não mudou, e a falha não impede o ajuste seguinte.
        foreach (var recusada in new[] { casos.SemPermissao, casos.SoAtualiza })
        {
            var (valor, _) = await Fixtura.LerSequenceAsync(banco, recusada, cancelamento);
            Assert.True(valor != asc.Valor + 1, $"Ajuste: {recusada} foi ajustada sem a permissão.");
        }

        Assert.True(await finalizacao.AjustarSequenceAsync(asc.Sequence, asc.Valor + asc.Incremento, chamada: true, podeBaixar: false, cancelamento), "Ajuste: depois das recusas, o ajuste seguinte não passou.");
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task Os_objetos_grandes_sao_apagados_em_lotes_e_o_que_sobra_falha()
    {
        if (!Esperado.ObjetosGrandes.Existe)
        {
            return;
        }

        var cancelamento = TestContext.Current.CancellationToken;
        var casos = Esperado.ObjetosGrandes.Valor;
        Assert.True(casos.Quantos > casos.MaximoPorLote, "Objetos grandes: a fixture declara menos objetos que um lote.");
        await using var banco = await Fixtura.CriarBancoDaFinalizacaoAsync(cancelamento);
        await using var concessao = await AdquirirAsync(banco.Destino);
        var finalizacao = banco.Destino.Finalizacao;

        await Fixtura.CriarObjetosGrandesAsync(banco, casos.Quantos, alheios: false, cancelamento);
        var (apagados, lotes, limpa) = await ApagarObjetosGrandesAsync(finalizacao, casos.MaximoPorLote);
        Assert.True(apagados == casos.Quantos, $"Objetos grandes: a soma dos lotes ({apagados}) não é o número criado ({casos.Quantos}).");
        Assert.True(lotes > 1, $"Objetos grandes: {casos.Quantos} apagados em {lotes} lote, acima da cota de {casos.MaximoPorLote}.");
        Assert.True(await Fixtura.ContarObjetosGrandesAsync(banco, cancelamento) == 0, "Objetos grandes: sobraram objetos depois do fim da varredura.");

        // O fim diz se a estatística do conteúdo deles foi limpa: o motor avisa quando ela pode ter ficado.
        Assert.True(
            limpa == casos.LimpaEstatistica,
            casos.LimpaEstatistica
                ? "Objetos grandes: o fim da varredura não disse que limpou a estatística, e a fixture espera a limpeza."
                : "Objetos grandes: o fim da varredura disse que limpou a estatística, e a fixture espera que ela fique.");
        Assert.True(!limpa || finalizacao.LimpaEstatisticas, "Objetos grandes: o fim da varredura disse que limpou a estatística, e o dialeto diz que o banco não limpa.");

        // A varredura de novo, sem nada: o fim, sem lote.
        var vazio = await finalizacao.ApagarObjetosGrandesAsync(null, cancelamento);
        Assert.True(vazio.Apagados == 0 && vazio.Ultimo is null, "Objetos grandes: a varredura num banco sem objetos não terminou no primeiro lote.");
        Assert.True(vazio.EstatisticaLimpa == casos.LimpaEstatistica, "Objetos grandes: a varredura num banco sem objetos disse outra coisa da limpeza da estatística.");

        // O de outro papel o login não apaga: a varredura apaga os dele e termina em falha, com código, e o alheio fica.
        await Fixtura.CriarObjetosGrandesAsync(banco, 3, alheios: false, cancelamento);
        await Fixtura.CriarObjetosGrandesAsync(banco, 1, alheios: true, cancelamento);
        var sobra = await Record.ExceptionAsync(() => ApagarObjetosGrandesAsync(finalizacao, casos.MaximoPorLote));
        Assert.True(sobra is not null, "Objetos grandes: a varredura com um objeto alheio terminou sem falhar.");
        Assert.True(
            sobra is IncognitoException { Codigo: var codigo } && DaFaixaDosDialetos(codigo),
            $"Objetos grandes: o alheio saiu como {sobra.GetType().Name}, sem um código da faixa dos dialetos.");
        var restantes = await Fixtura.ContarObjetosGrandesAsync(banco, cancelamento);
        Assert.True(restantes == 1, $"Objetos grandes: depois da falha, sobraram {restantes}, e só o alheio devia ficar.");
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task A_visao_esvaziada_fica_sem_dado_e_a_atualizada_so_tem_o_dado_de_agora()
    {
        if (!Esperado.Visoes.Existe)
        {
            return;
        }

        var cancelamento = TestContext.Current.CancellationToken;
        var casos = Esperado.Visoes.Valor;
        await using var banco = await Fixtura.CriarBancoDaFinalizacaoAsync(cancelamento);
        await using var concessao = await AdquirirAsync(banco.Destino);
        var finalizacao = banco.Destino.Finalizacao;
        var antes = await Fixtura.LerVisaoAsync(banco, casos.Base, cancelamento);
        Assert.True(antes is not null && antes.Any(linha => linha.Contains(casos.Sentinela, StringComparison.Ordinal)), $"Visões: {casos.Base} sem o sentinela antes: o teste não provaria nada.");

        // Sem dados, duas vezes: fica sem dado nenhum.
        for (var vez = 1; vez <= 2; vez++)
        {
            Assert.True(await finalizacao.AtualizarVisaoAsync(casos.Base, comDados: false, cancelamento) == SituacaoVisao.Atualizada, $"Visões: {casos.Base} não foi esvaziada (vez {vez}).");
            Assert.True(await Fixtura.LerVisaoAsync(banco, casos.Base, cancelamento) is null, $"Visões: {casos.Base} continua populada depois de esvaziada (vez {vez}).");
        }

        // Com dados, depois da troca: só o dado de agora.
        await Fixtura.TrocarFonteDasVisoesAsync(banco, cancelamento);
        Assert.True(await finalizacao.AtualizarVisaoAsync(casos.Base, comDados: true, cancelamento) == SituacaoVisao.Atualizada, $"Visões: {casos.Base} não foi atualizada com dados.");
        var depois = await Fixtura.LerVisaoAsync(banco, casos.Base, cancelamento);
        Assert.True(depois is not null && depois.Count > 0, $"Visões: {casos.Base} sem dados depois de atualizada com dados.");
        Assert.True(depois.All(linha => !linha.Contains(casos.Sentinela, StringComparison.Ordinal)), $"Visões: {casos.Base} continua com o dado anterior.");
        Assert.True(depois.All(linha => linha.Contains(casos.Marcador, StringComparison.Ordinal)), $"Visões: {casos.Base} sem o dado de agora.");
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task A_visao_que_le_outra_vazia_e_adiada_e_depois_atualizada()
    {
        if (!Esperado.Visoes.Existe)
        {
            return;
        }

        var cancelamento = TestContext.Current.CancellationToken;
        var casos = Esperado.Visoes.Valor;
        await using var banco = await Fixtura.CriarBancoDaFinalizacaoAsync(cancelamento);
        await using var concessao = await AdquirirAsync(banco.Destino);
        var finalizacao = banco.Destino.Finalizacao;
        var topoAntes = await Fixtura.LerVisaoAsync(banco, casos.Topo, cancelamento);
        Assert.True(topoAntes is not null, $"Visões: {casos.Topo} não está populada antes: o teste não provaria nada.");

        Assert.True(await finalizacao.AtualizarVisaoAsync(casos.Base, comDados: false, cancelamento) == SituacaoVisao.Atualizada, $"Visões: {casos.Base} não foi esvaziada.");
        SituacaoVisao? adiada = null;
        var erroDoAdiamento = await Record.ExceptionAsync(async () => adiada = await finalizacao.AtualizarVisaoAsync(casos.Topo, comDados: true, cancelamento));
        Assert.True(
            erroDoAdiamento is null && adiada == SituacaoVisao.Adiada,
            $"Visões: {casos.Topo}, que lê uma view vazia, saiu {(erroDoAdiamento is null ? adiada.ToString() : erroDoAdiamento.GetType().Name)}, e não adiada.");
        var topoAdiado = await Fixtura.LerVisaoAsync(banco, casos.Topo, cancelamento);
        Assert.True(topoAdiado is not null && topoAdiado.SequenceEqual(topoAntes), $"Visões: {casos.Topo} mudou com a atualização adiada.");

        Assert.True(await finalizacao.AtualizarVisaoAsync(casos.Base, comDados: true, cancelamento) == SituacaoVisao.Atualizada, $"Visões: {casos.Base} não foi atualizada com dados.");
        Assert.True(await finalizacao.AtualizarVisaoAsync(casos.Topo, comDados: true, cancelamento) == SituacaoVisao.Atualizada, $"Visões: {casos.Topo} não foi atualizada depois da que ela lê.");
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task A_falha_ao_atualizar_a_visao_sai_com_codigo_e_sem_o_valor()
    {
        if (!Esperado.Visoes.Existe)
        {
            return;
        }

        var cancelamento = TestContext.Current.CancellationToken;
        var casos = Esperado.Visoes.Valor;
        await using var banco = await Fixtura.CriarBancoDaFinalizacaoAsync(cancelamento);
        await using var concessao = await AdquirirAsync(banco.Destino);
        var finalizacao = banco.Destino.Finalizacao;
        var inexistente = new NomeObjeto(casos.Base.Esquema, "visao_que_nao_existe");
        foreach (var (visao, comDados) in new[] { (casos.ComFalha, true), (casos.Alheia, true), (casos.Alheia, false), (casos.Remota, true), (casos.Remota, false), (inexistente, true) })
        {
            var erro = await Record.ExceptionAsync(() => finalizacao.AtualizarVisaoAsync(visao, comDados, cancelamento));
            Assert.True(erro is not null, $"Visões: {visao} foi atualizada{(comDados ? "" : " sem dados")} em vez de falhar.");
            Assert.True(
                erro is IncognitoException { Codigo: var codigo } && DaFaixaDosDialetos(codigo),
                $"Visões: a falha de {visao} saiu como {erro.GetType().Name}, sem um código da faixa dos dialetos.");
            Assert.True(!erro.ToString().Contains(casos.Sentinela, StringComparison.Ordinal), $"Visões: a falha de {visao} traz o valor da linha.");
        }

        Assert.True(await Fixtura.LerVisaoAsync(banco, casos.ComFalha, cancelamento) is null, $"Visões: {casos.ComFalha} ficou populada depois da falha.");
        Assert.True(await Fixtura.LerVisaoAsync(banco, casos.Remota, cancelamento) is null, $"Visões: {casos.Remota} ficou populada com o dado de outro servidor.");
        Assert.True(await finalizacao.AtualizarVisaoAsync(casos.Base, comDados: true, cancelamento) == SituacaoVisao.Atualizada, "Visões: depois das falhas, a atualização seguinte não passou.");
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task As_estatisticas_sao_refeitas_e_dizem_o_que_ficou_sem_linhas_e_sem_refazer()
    {
        if (!Esperado.Estatisticas.Existe)
        {
            return;
        }

        var cancelamento = TestContext.Current.CancellationToken;
        var casos = Esperado.Estatisticas.Valor;
        await using var banco = await Fixtura.CriarBancoDaFinalizacaoAsync(cancelamento);
        await using var concessao = await AdquirirAsync(banco.Destino);
        var finalizacao = banco.Destino.Finalizacao;
        var antes = await Fixtura.LerEstatisticasAsync(banco, casos.Comum, cancelamento);
        Assert.True(antes.Contains(casos.Sentinela, StringComparison.Ordinal), $"Estatísticas: {casos.Comum} sem o sentinela antes: o teste não provaria nada.");

        await Fixtura.TrocarLinhasDasEstatisticasAsync(banco, cancelamento);
        var comum = await finalizacao.AtualizarEstatisticasAsync(casos.Comum, cancelamento);
        var depois = await Fixtura.LerEstatisticasAsync(banco, casos.Comum, cancelamento);
        Assert.True(!depois.Contains(casos.Sentinela, StringComparison.Ordinal), $"Estatísticas: {casos.Comum} continua com o conteúdo anterior.");
        Assert.True(depois.Contains(casos.Marcador, StringComparison.Ordinal), $"Estatísticas: {casos.Comum} sem o conteúdo de agora.");
        Assert.True(comum.SemLinhas.Count == 0, $"Estatísticas: {casos.Comum}, com linhas, saiu sem linhas: [{string.Join(", ", comum.SemLinhas)}].");

        // Onde o banco limpa, a coluna e o índice ficaram sem estatística: só a estendida guarda o conteúdo anterior.
        ReferenciaColuna[] colunas = finalizacao.LimpaEstatisticas ? [] : [casos.ColunaDesligada];
        NomeObjeto[] objetos = finalizacao.LimpaEstatisticas ? [casos.EstendidaDesligada] : [casos.EstendidaDesligada, casos.IndiceDesligado];
        Assert.True(
            comum.ColunasNaoRefeitas.ToHashSet().SetEquals(colunas),
            $"Estatísticas: colunas não refeitas de {casos.Comum} [{string.Join(", ", comum.ColunasNaoRefeitas)}], esperadas [{string.Join(", ", colunas.AsEnumerable())}].");
        Assert.True(
            comum.ObjetosNaoRefeitos.ToHashSet().SetEquals(objetos),
            $"Estatísticas: objetos não refeitos de {casos.Comum} [{string.Join(", ", comum.ObjetosNaoRefeitos)}], esperados [{string.Join(", ", objetos.AsEnumerable())}].");

        foreach (var (alvo, semLinhas) in new[] { (casos.Vazia, new[] { casos.Vazia }), (casos.Particionada, [casos.ParticaoVazia]), (casos.Visao, []) })
        {
            var atualizadas = await finalizacao.AtualizarEstatisticasAsync(alvo, cancelamento);
            Assert.True(
                atualizadas.SemLinhas.ToHashSet().SetEquals(semLinhas),
                $"Estatísticas: {alvo} saiu com [{string.Join(", ", atualizadas.SemLinhas)}] sem linhas, esperado [{string.Join(", ", semLinhas)}].");
            Assert.True(atualizadas.ColunasNaoRefeitas.Count == 0 && atualizadas.ObjetosNaoRefeitos.Count == 0, $"Estatísticas: {alvo} saiu com o que não refaz, e não tem nada desligado.");
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task A_estatistica_que_o_login_nao_atualiza_falha_e_nunca_e_pulada_em_silencio()
    {
        if (!Esperado.Estatisticas.Existe)
        {
            return;
        }

        var cancelamento = TestContext.Current.CancellationToken;
        var casos = Esperado.Estatisticas.Valor;
        await using var banco = await Fixtura.CriarBancoDaFinalizacaoAsync(cancelamento);
        await using var concessao = await AdquirirAsync(banco.Destino);
        var finalizacao = banco.Destino.Finalizacao;
        var inexistente = new NomeObjeto(casos.Comum.Esquema, "tabela_que_nao_existe");
        foreach (var alvo in new[] { casos.Alheia, casos.Remota, inexistente })
        {
            var erro = await Record.ExceptionAsync(() => finalizacao.AtualizarEstatisticasAsync(alvo, cancelamento));
            Assert.True(erro is not null, $"Estatísticas: {alvo} saiu atualizada em vez de falhar.");
            Assert.True(
                erro is IncognitoException { Codigo: var codigo } && DaFaixaDosDialetos(codigo),
                $"Estatísticas: a falha de {alvo} saiu como {erro.GetType().Name}, sem um código da faixa dos dialetos.");
        }

        var depois = await Record.ExceptionAsync(() => finalizacao.AtualizarEstatisticasAsync(casos.Vazia, cancelamento));
        Assert.True(depois is null, $"Estatísticas: depois das falhas, a atualização seguinte falhou ({depois?.GetType().Name}).");
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task Onde_o_banco_limpa_a_atualizacao_nao_deixa_o_conteudo_anterior_no_que_nao_refaz()
    {
        if (!Esperado.Estatisticas.Existe)
        {
            return;
        }

        var cancelamento = TestContext.Current.CancellationToken;
        var casos = Esperado.Estatisticas.Valor;
        await using var banco = await Fixtura.CriarBancoDaFinalizacaoAsync(cancelamento);
        await using var concessao = await AdquirirAsync(banco.Destino);
        var finalizacao = banco.Destino.Finalizacao;
        if (!finalizacao.LimpaEstatisticas)
        {
            return;
        }

        // A coluna de alvo zero, o índice de expressão de alvo zero, a tabela e a partição esvaziadas e a herdada da ex-mãe.
        NomeObjeto[] residuais = [casos.Comum, casos.IndiceDesligado, casos.Vazia, casos.ParticaoVazia, casos.ExMae];
        foreach (var objeto in residuais)
        {
            var antes = await Fixtura.LerEstatisticasAsync(banco, objeto, cancelamento);
            Assert.True(antes.Contains(casos.Residual, StringComparison.Ordinal), $"Limpeza: {objeto} sem o residual antes: o teste não provaria nada.");
        }

        foreach (var alvo in new[] { casos.Comum, casos.Vazia, casos.Particionada, casos.ExMae })
        {
            await finalizacao.AtualizarEstatisticasAsync(alvo, cancelamento);
        }

        foreach (var objeto in residuais)
        {
            var depois = await Fixtura.LerEstatisticasAsync(banco, objeto, cancelamento);
            Assert.True(!depois.Contains(casos.Residual, StringComparison.Ordinal), $"Limpeza: {objeto} continua com o conteúdo anterior depois da atualização.");
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task A_limpeza_recria_as_estendidas_iguais_sem_o_conteudo_e_diz_o_que_nao_limpou()
    {
        if (!Esperado.Estatisticas.Existe)
        {
            return;
        }

        var cancelamento = TestContext.Current.CancellationToken;
        var casos = Esperado.Estatisticas.Valor;
        await using var banco = await Fixtura.CriarBancoDaFinalizacaoAsync(cancelamento);
        await using var concessao = await AdquirirAsync(banco.Destino);
        var finalizacao = banco.Destino.Finalizacao;
        if (!finalizacao.LimpaEstatisticas)
        {
            return;
        }

        var definicoes = new Dictionary<NomeObjeto, string?>();
        foreach (var objeto in new[] { casos.Comum, casos.IndiceDesligado, casos.EstendidaDesligada, casos.Vazia, casos.EstendidaDaVazia })
        {
            var antes = await Fixtura.LerEstatisticasAsync(banco, objeto, cancelamento);
            Assert.True(antes.Contains(casos.Residual, StringComparison.Ordinal), $"Limpeza: {objeto} sem o residual antes: o teste não provaria nada.");
        }

        foreach (var estendida in new[] { casos.EstendidaDesligada, casos.EstendidaDaVazia })
        {
            definicoes[estendida] = await Fixtura.LerDefinicaoDaEstendidaAsync(banco, estendida, cancelamento);
            Assert.True(definicoes[estendida] is not null, $"Limpeza: {estendida} não existe antes: o teste não provaria nada.");
        }

        var daComum = await finalizacao.LimparEstatisticasAsync(casos.Comum, AlcanceLimpeza.SoONaoRefeito, cancelamento);
        Assert.True(daComum.Count == 0, $"Limpeza: {casos.Comum} saiu com [{string.Join(", ", daComum)}] não limpos, e tudo nela se limpa.");
        var comum = await Fixtura.LerEstatisticasAsync(banco, casos.Comum, cancelamento);
        Assert.True(comum.Contains(casos.Sentinela, StringComparison.Ordinal), $"Limpeza: só o que não se refaz devia sair de {casos.Comum}, e saiu o resto.");

        var daVazia = await finalizacao.LimparEstatisticasAsync(casos.Vazia, AlcanceLimpeza.Tudo, cancelamento);
        Assert.True(
            daVazia.ToHashSet().SetEquals([casos.EstendidaComExpressao]),
            $"Limpeza: {casos.Vazia} saiu com [{string.Join(", ", daVazia)}] não limpos, esperado [{casos.EstendidaComExpressao}].");

        foreach (var objeto in new[] { casos.Comum, casos.IndiceDesligado, casos.EstendidaDesligada, casos.Vazia, casos.EstendidaDaVazia })
        {
            var depois = await Fixtura.LerEstatisticasAsync(banco, objeto, cancelamento);
            Assert.True(!depois.Contains(casos.Residual, StringComparison.Ordinal), $"Limpeza: {objeto} continua com o conteúdo anterior.");
        }

        foreach (var (estendida, antes) in definicoes)
        {
            var depois = await Fixtura.LerDefinicaoDaEstendidaAsync(banco, estendida, cancelamento);
            Assert.True(depois == antes, $"Limpeza: {estendida} foi recriada diferente: [{antes}] virou [{depois ?? "nenhuma"}].");
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task A_limpeza_que_o_login_nao_faz_falha_com_codigo_e_nunca_em_silencio()
    {
        if (!Esperado.Estatisticas.Existe)
        {
            return;
        }

        var cancelamento = TestContext.Current.CancellationToken;
        var casos = Esperado.Estatisticas.Valor;
        await using var banco = await Fixtura.CriarBancoDaFinalizacaoAsync(cancelamento);
        await using var concessao = await AdquirirAsync(banco.Destino);
        var finalizacao = banco.Destino.Finalizacao;
        if (!finalizacao.LimpaEstatisticas)
        {
            return;
        }

        var inexistente = new NomeObjeto(casos.Comum.Esquema, "tabela_que_nao_existe");
        foreach (var alvo in new[] { casos.Alheia, casos.Remota, inexistente })
        {
            var erro = await Record.ExceptionAsync(() => finalizacao.LimparEstatisticasAsync(alvo, AlcanceLimpeza.Tudo, cancelamento));
            Assert.True(erro is not null, $"Limpeza: {alvo} saiu limpa em vez de falhar.");
            Assert.True(
                erro is IncognitoException { Codigo: var codigo } && DaFaixaDosDialetos(codigo),
                $"Limpeza: a falha de {alvo} saiu como {erro.GetType().Name}, sem um código da faixa dos dialetos.");
        }

        var depois = await Record.ExceptionAsync(() => finalizacao.LimparEstatisticasAsync(casos.Vazia, AlcanceLimpeza.Tudo, cancelamento));
        Assert.True(depois is null, $"Limpeza: depois das falhas, a limpeza seguinte falhou ({depois?.GetType().Name}).");
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task A_existencia_de_estatisticas_conta_a_herdada_e_o_que_o_login_nao_ve_e_nulo()
    {
        if (!Esperado.Estatisticas.Existe)
        {
            return;
        }

        var cancelamento = TestContext.Current.CancellationToken;
        var casos = Esperado.Estatisticas.Valor;
        await using var banco = await Fixtura.CriarBancoDaFinalizacaoAsync(cancelamento);
        foreach (var (tabela, esperada) in new (NomeObjeto, bool?)[]
        {
            (casos.Comum, true),
            (casos.Vazia, true),
            (casos.SoHerdada, true),
            (casos.SemEstatistica, false),
            (casos.Alheia, null),
        })
        {
            var lida = await banco.Destino.Dados.TemEstatisticasAsync(tabela, cancelamento);
            Assert.True(lida == esperada, $"Estatísticas: a existência em {tabela} lida {Texto(lida)}, esperada {Texto(esperada)}.");
        }

        static string Texto(bool? valor) => valor?.ToString() ?? "nula";
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task A_finalizacao_so_trabalha_com_a_concessao_viva()
    {
        if (!(Esperado.Ajustes.Existe && Esperado.Visoes.Existe && Esperado.Estatisticas.Existe))
        {
            return;
        }

        var cancelamento = TestContext.Current.CancellationToken;
        var operacoes = OperacoesDaFinalizacao(
            finalizacao => finalizacao.AjustarSequenceAsync(Esperado.Ajustes.Valor.Ascendente.Sequence, Esperado.Ajustes.Valor.Ascendente.Valor + 1, chamada: true, podeBaixar: false, cancelamento),
            finalizacao => finalizacao.ApagarObjetosGrandesAsync(null, cancelamento),
            finalizacao => finalizacao.AtualizarVisaoAsync(Esperado.Visoes.Valor.Base, comDados: true, cancelamento),
            finalizacao => finalizacao.AtualizarEstatisticasAsync(Esperado.Estatisticas.Valor.Comum, cancelamento),
            finalizacao => finalizacao.LimparEstatisticasAsync(Esperado.Estatisticas.Valor.Vazia, AlcanceLimpeza.Tudo, cancelamento));
        foreach (var (nome, operacao) in operacoes)
        {
            await using var banco = await Fixtura.CriarBancoDaFinalizacaoAsync(cancelamento);
            var finalizacao = banco.Destino.Finalizacao;
            var semConcessao = await Record.ExceptionAsync(() => operacao(finalizacao));
            Assert.True(semConcessao is InvalidOperationException, $"Finalização: {nome} sem a concessão viva {Descrever(semConcessao)}, e não InvalidOperationException.");
            if (nome == nameof(FinalizacaoDestino.LimparEstatisticasAsync) && !finalizacao.LimpaEstatisticas)
            {
                continue;
            }

            await using var concessao = await AdquirirAsync(banco.Destino);
            await Fixtura.DerrubarBloqueioAsync(banco, cancelamento);
            var depoisDaQueda = await Record.ExceptionAsync(() => operacao(finalizacao));
            Assert.True(depoisDaQueda is not null, $"Finalização: {nome} passou depois da queda do bloqueio.");
            Assert.True(concessao.Perdido.IsCancellationRequested, $"Finalização: {nome}, recusado pela queda do bloqueio, não marcou a perda.");
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task Nenhuma_falha_da_finalizacao_traz_o_sentinela_nem_a_excecao_do_banco()
    {
        if (!(Esperado.Ajustes.Existe && Esperado.ObjetosGrandes.Existe && Esperado.Visoes.Existe && Esperado.Estatisticas.Existe))
        {
            return;
        }

        const long Numero = 739_051_826_473_905_182;
        var cancelamento = TestContext.Current.CancellationToken;
        var estatisticas = Esperado.Estatisticas.Valor;
        var visoes = Esperado.Visoes.Valor;
        await using var banco = await Fixtura.CriarBancoDaFinalizacaoAsync(cancelamento);
        await using var concessao = await AdquirirAsync(banco.Destino);

        // O identificador do large object alheio também é sentinela: o contrato não o mostra em exceção.
        var alheios = await Fixtura.CriarObjetosGrandesAsync(banco, 1, alheios: true, cancelamento);
        string[] sentinelas =
        [
            Numero.ToString(CultureInfo.InvariantCulture), visoes.Sentinela, estatisticas.Sentinela, estatisticas.Residual,
            .. alheios.Select(identificador => identificador.ToString(CultureInfo.InvariantCulture)),
        ];

        // Cada operação numa falha que o banco provoca: fora da faixa, objeto alheio que sobra, chave repetida com o
        // sentinela, tabela de outro dono.
        var operacoes = OperacoesDaFinalizacao(
            finalizacao => finalizacao.AjustarSequenceAsync(Esperado.Ajustes.Valor.Ascendente.Sequence, Numero, chamada: true, podeBaixar: true, cancelamento),
            finalizacao => finalizacao.ApagarObjetosGrandesAsync(null, cancelamento),
            finalizacao => finalizacao.AtualizarVisaoAsync(visoes.ComFalha, comDados: true, cancelamento),
            finalizacao => finalizacao.AtualizarEstatisticasAsync(estatisticas.Alheia, cancelamento),
            finalizacao => finalizacao.LimparEstatisticasAsync(estatisticas.Alheia, AlcanceLimpeza.Tudo, cancelamento));
        foreach (var (nome, operacao) in operacoes)
        {
            var erro = await Record.ExceptionAsync(() => operacao(banco.Destino.Finalizacao));
            Assert.True(erro is not null, $"Finalização: {nome} passou onde devia falhar.");
            Assert.True(!sentinelas.Any(sentinela => TextoDaFalha(erro).Contains(sentinela, StringComparison.Ordinal)), $"Finalização: a falha de {nome} traz um sentinela (no texto, numa interna ou nos dados).");
            Assert.True(erro.InnerException is null, $"Finalização: a falha de {nome} traz uma exceção interna.");
            var assembly = erro.GetType().Assembly.GetName().Name ?? "";
            Assert.True(
                assembly.StartsWith("CodeProcess.Incognito", StringComparison.Ordinal) || assembly == typeof(object).Assembly.GetName().Name,
                $"Finalização: a falha de {nome} sai como {erro.GetType().Name}, um tipo de fora do Incognito e da biblioteca base.");
        }
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task A_finalizacao_ja_cancelada_volta_como_cancelamento_e_nao_muda_nada()
    {
        if (!(Esperado.Ajustes.Existe && Esperado.ObjetosGrandes.Existe && Esperado.Visoes.Existe && Esperado.Estatisticas.Existe))
        {
            return;
        }

        var cancelamento = TestContext.Current.CancellationToken;
        var cancelado = new CancellationToken(canceled: true);
        var ajuste = Esperado.Ajustes.Valor.Ascendente;
        var visao = Esperado.Visoes.Valor.Base;
        await using var banco = await Fixtura.CriarBancoDaFinalizacaoAsync(cancelamento);
        await using var concessao = await AdquirirAsync(banco.Destino);
        var finalizacao = banco.Destino.Finalizacao;
        var objetosGrandes = await Fixtura.ContarObjetosGrandesAsync(banco, cancelamento);
        var linhasDaVisao = await Fixtura.LerVisaoAsync(banco, visao, cancelamento);
        foreach (var (nome, operacao) in OperacoesDaFinalizacao(
            finalizacao => finalizacao.AjustarSequenceAsync(ajuste.Sequence, ajuste.Valor + (10 * ajuste.Incremento), chamada: true, podeBaixar: false, cancelado),
            finalizacao => finalizacao.ApagarObjetosGrandesAsync(null, cancelado),
            finalizacao => finalizacao.AtualizarVisaoAsync(visao, comDados: false, cancelado),
            finalizacao => finalizacao.AtualizarEstatisticasAsync(Esperado.Estatisticas.Valor.Comum, cancelado),
            finalizacao => finalizacao.LimparEstatisticasAsync(Esperado.Estatisticas.Valor.Comum, AlcanceLimpeza.Tudo, cancelado)))
        {
            if (nome == nameof(FinalizacaoDestino.LimparEstatisticasAsync) && !finalizacao.LimpaEstatisticas)
            {
                continue;
            }

            var erro = await Record.ExceptionAsync(() => operacao(finalizacao));
            Assert.True(erro is OperationCanceledException, $"Finalização: {nome} com o cancelamento já pedido {Descrever(erro)}, e não OperationCanceledException.");
        }

        await ConferirSequenceAsync(banco, ajuste.Sequence, ajuste.Valor, ajuste.Chamada, "depois do ajuste cancelado");
        Assert.True(await Fixtura.ContarObjetosGrandesAsync(banco, cancelamento) == objetosGrandes, "Finalização: o apagamento cancelado apagou large objects.");
        var depois = await Fixtura.LerVisaoAsync(banco, visao, cancelamento);
        Assert.True(
            depois is not null && linhasDaVisao is not null && depois.SequenceEqual(linhasDaVisao, StringComparer.Ordinal),
            $"Finalização: a atualização cancelada mudou {visao}.");
        var finalizado = await Record.ExceptionAsync(() => finalizacao.AtualizarVisaoAsync(visao, comDados: false, cancelamento));
        Assert.True(finalizado is null, $"Finalização: depois dos cancelamentos, a operação seguinte {Descrever(finalizado)}.");
    }

    [Fact]
    [Trait(CategoriaDaSuite.Nome, CategoriaDaSuite.Valor)]
    public async Task O_objeto_segurado_por_outra_sessao_falha_com_codigo_e_fica_como_estava()
    {
        if (!(Esperado.Visoes.Existe && Esperado.Estatisticas.Existe))
        {
            return;
        }

        var cancelamento = TestContext.Current.CancellationToken;
        var visao = Esperado.Visoes.Valor.Base;
        var tabela = Esperado.Estatisticas.Valor.Comum;
        await using var banco = await Fixtura.CriarBancoDaFinalizacaoAsync(cancelamento);
        await using var concessao = await AdquirirAsync(banco.Destino);
        var finalizacao = banco.Destino.Finalizacao;
        foreach (var (objeto, operacao) in new (NomeObjeto, Func<Task>)[]
        {
            (visao, () => finalizacao.AtualizarVisaoAsync(visao, comDados: false, cancelamento)),
            (tabela, () => finalizacao.AtualizarEstatisticasAsync(tabela, cancelamento)),
        })
        {
            Exception? erro;
            await using (await Fixtura.SegurarAsync(banco, objeto, cancelamento))
            {
                erro = await Record.ExceptionAsync(operacao);
            }

            Assert.True(
                erro is IncognitoException { Codigo: var codigo } && DaFaixaDosDialetos(codigo),
                $"Finalização: {objeto}, segurado por outra sessão, {Descrever(erro)} sem um código da faixa dos dialetos.");
        }

        Assert.True(await Fixtura.LerVisaoAsync(banco, visao, cancelamento) is not null, $"Finalização: {visao}, segurada, ficou sem dados.");
        Assert.True(await finalizacao.AtualizarVisaoAsync(visao, comDados: false, cancelamento) == SituacaoVisao.Atualizada, $"Finalização: {visao}, solta, não foi atualizada.");
    }

    // As operações da finalização, pelo nome; confere que são todas as públicas da parte (uma nova reprova até ter o caso).
    private static (string Nome, Func<FinalizacaoDestino, Task> Operacao)[] OperacoesDaFinalizacao(
        Func<FinalizacaoDestino, Task> ajustar, Func<FinalizacaoDestino, Task> apagar, Func<FinalizacaoDestino, Task> visao, Func<FinalizacaoDestino, Task> atualizar, Func<FinalizacaoDestino, Task> limpar)
    {
        (string, Func<FinalizacaoDestino, Task>)[] operacoes =
        [
            (nameof(FinalizacaoDestino.AjustarSequenceAsync), ajustar),
            (nameof(FinalizacaoDestino.ApagarObjetosGrandesAsync), apagar),
            (nameof(FinalizacaoDestino.AtualizarVisaoAsync), visao),
            (nameof(FinalizacaoDestino.AtualizarEstatisticasAsync), atualizar),
            (nameof(FinalizacaoDestino.LimparEstatisticasAsync), limpar),
        ];
        var publicas = typeof(FinalizacaoDestino).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly)
            .Where(metodo => typeof(Task).IsAssignableFrom(metodo.ReturnType))
            .Select(metodo => metodo.Name)
            .Order(StringComparer.Ordinal);
        Assert.Equal(publicas, operacoes.Select(operacao => operacao.Item1).Order(StringComparer.Ordinal));
        return operacoes;
    }

    // A varredura inteira, como o motor fará: cada lote a partir do anterior, até o fim; sem progresso, falha.
    private static async Task<(int Apagados, int Lotes, bool Limpa)> ApagarObjetosGrandesAsync(FinalizacaoDestino finalizacao, int maximoPorLote)
    {
        var (apagados, lotes) = (0, 0);
        long? depoisDe = null;
        while (true)
        {
            var lote = await finalizacao.ApagarObjetosGrandesAsync(depoisDe, TestContext.Current.CancellationToken);
            Assert.True(lote.Apagados <= maximoPorLote, $"Objetos grandes: um lote apagou {lote.Apagados}, acima da cota de {maximoPorLote}.");
            apagados += lote.Apagados;
            if (lote.Ultimo is null)
            {
                return (apagados, lotes, lote.EstatisticaLimpa);
            }

            Assert.True(!lote.EstatisticaLimpa, "Objetos grandes: um lote antes do fim disse que limpou a estatística.");
            Assert.True(depoisDe is null || lote.Ultimo > depoisDe, "Objetos grandes: um lote não avançou.");
            Assert.True(++lotes < 10_000, "Objetos grandes: a varredura não terminou.");
            depoisDe = lote.Ultimo;
        }
    }

    private async Task ConferirSequenceAsync(BancoDaFinalizacao banco, NomeObjeto sequence, long valor, bool chamada, string quando)
    {
        var (lido, lida) = await Fixtura.LerSequenceAsync(banco, sequence, TestContext.Current.CancellationToken);
        Assert.True(lido == valor, $"Ajuste: {sequence} {quando} com outro valor.");
        Assert.True(lida == chamada, $"Ajuste: {sequence} {quando} com a chamada {lida}, esperada {chamada}.");
    }

    private static async Task ConferirRecusaDoAjusteAsync(FinalizacaoDestino finalizacao, NomeObjeto sequence, long valor, bool podeBaixar, string caso, long[] proibidos)
    {
        var erro = await Record.ExceptionAsync(() => finalizacao.AjustarSequenceAsync(sequence, valor, chamada: true, podeBaixar, TestContext.Current.CancellationToken));
        Assert.True(erro is not null, $"Ajuste: o ajuste {caso} de {sequence} foi aplicado em vez de falhar.");
        Assert.True(
            erro is IncognitoException { Codigo: var codigo } && DaFaixaDosDialetos(codigo),
            $"Ajuste: o ajuste {caso} de {sequence} saiu como {erro.GetType().Name}, sem um código da faixa dos dialetos.");
        var texto = erro.ToString();
        Assert.True(
            !proibidos.Any(numero => texto.Contains(numero.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)),
            $"Ajuste: a falha do ajuste {caso} de {sequence} traz o valor pedido.");
    }

    private static PedidoExtremos Extremos(NomeObjeto tabela, params ExtremoDeColuna[] itens) => new() { Tabela = tabela, Itens = itens };

    private static ExtremoDeColuna Item(ReferenciaColuna coluna, Extremo extremo, long minimo = long.MinValue, long maximo = long.MaxValue) =>
        new() { Coluna = coluna.Coluna, Extremo = extremo, Faixa = new FaixaInteira { Minimo = minimo, Maximo = maximo } };
}
