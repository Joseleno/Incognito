using System.Reflection;
using CodeProcess.Incognito.Testes.Conformidade;
using Xunit.Sdk;
using Xunit.v3;

namespace CodeProcess.Incognito.Testes.Motor.Dialetos;

/// <summary>
/// A suíte de conformidade de dialeto roda contra um dialeto falso, por reflexão (a classe concreta é interna, e o
/// xUnit não a descobre): o falso certo passa em tudo e cada defeito derruba exatamente os testes que precisam pegá-lo,
/// por asserção e com a mensagem do defeito. Assim a suíte é provada em todo pull request, sem banco.
/// </summary>
public sealed class SuiteDeConformidadeTestes
{
    // Os testes que cada defeito derruba, com um trecho da mensagem esperada, e em qual variante do banco falso
    // (completo ou sem os recursos opcionais). Os defeitos que mudam uma tabela ou sequence declarada também derrubam o
    // inventário: a sobreposição é esperada e fica escrita aqui.
    private static readonly Dictionary<Defeito, (bool Completo, (string Teste, string Trecho)[] Falhas)> _mapa = new()
    {
        [Defeito.CasoSemDeclaracao] = (true, [(nameof(SuiteFalsa.Todo_caso_do_catalogo_tem_declaracao), "Declaração: casos sem declaração na fixture: NomesExatos"), (nameof(SuiteFalsa.Os_nomes_sao_lidos_como_o_catalogo_os_guarda), "Nomes: a fixture precisa declarar")]),
        [Defeito.TipoMalClassificado] = (true, [Consistencia("coluna loja.tipos.dados de texto sem colação"), Inventario("loja.tipos", "coluna dados: situação lida Suportado, esperada ComRessalva")]),
        [Defeito.TipoCanonicoForaDoSuportado] = (true, [Consistencia("coluna loja.calculos.dobro com tipo canônico fora de 'suportado'"), Inventario("loja.calculos", "coluna dobro: tipo canônico lido Inteiro, esperado nenhum")]),
        [Defeito.ParticaoSemPai] = (true, [(nameof(SuiteFalsa.A_particionada_e_as_particoes_apontam_o_pai), "Partição: filhas de loja.pedidos"), (nameof(SuiteFalsa.O_esquema_lido_e_consistente), "pai de loja.pedidos_2026"), Inventario("loja.pedidos_2026", "pai lido nenhum, esperado loja.pedidos")]),
        [Defeito.HerancaSemMae] = (true, [(nameof(SuiteFalsa.As_herdeiras_apontam_a_mae), "Herança: filhas de loja.pessoa"), MaiorValor("Maior valor: o caso da mãe de herança não tem herdeira."), (nameof(SuiteFalsa.O_esquema_lido_e_consistente), "pai de loja.funcionario"), Inventario("loja.funcionario", "pai lido nenhum, esperado loja.pessoa")]),
        [Defeito.SequenceComUmaColuna] = (true, [(nameof(SuiteFalsa.A_sequence_compartilhada_e_vista_por_todas_as_colunas), "Sequence compartilhada: loja.seq_numero lida com"), Inventario("loja.seq_numero", "sequence usada por [loja.pedidos.numero], esperada por [loja.itens.numero, loja.pedidos.numero]")]),
        [Defeito.SequenceComColunaRepetida] = (true, [(nameof(SuiteFalsa.A_sequence_compartilhada_e_vista_por_todas_as_colunas), "Sequence compartilhada: loja.seq_numero lida com"), (nameof(SuiteFalsa.O_esquema_lido_e_consistente), "repetida na sequence loja.seq_numero"), Inventario("loja.seq_numero", "sequence usada por [loja.itens.numero, loja.pedidos.numero, loja.pedidos.numero]")]),
        [Defeito.GeradaNaoMarcada] = (true, [(nameof(SuiteFalsa.As_colunas_geradas_sao_marcadas_e_ficam_fora_da_copia), "Colunas geradas: lidas []"), Consistencia("coluna loja.calculos.dobro com referências da geração ausentes ou sobrando"), Inventario("loja.calculos", "coluna dobro: geração lida Nenhuma, esperada Armazenada")]),
        [Defeito.GeradaNaCopia] = (true, [(nameof(SuiteFalsa.As_colunas_geradas_sao_marcadas_e_ficam_fora_da_copia), "Colunas geradas: sem a situação 'suportado por exclusão': loja.calculos.dobro"), Inventario("loja.calculos", "coluna dobro: situação lida Suportado, esperada SuportadoPorExclusao")]),
        [Defeito.ChaveForaDeOrdem] = (true, [(nameof(SuiteFalsa.A_chave_estrangeira_composta_mantem_a_ordem_da_chave), "Chave estrangeira composta: fk_itens_pedidos lida como (pedido, loja)"), Inventario("loja.itens", "chave estrangeira fk_itens_pedidos: colunas lidas [pedido, loja], esperadas [loja, pedido]")]),
        [Defeito.ChaveDesbalanceada] = (true, [(nameof(SuiteFalsa.A_chave_estrangeira_composta_mantem_a_ordem_da_chave), "Chave estrangeira composta: fk_itens_pedidos lida como"), (nameof(SuiteFalsa.O_esquema_lido_e_consistente), "com 2 colunas e 1 referenciadas"), Inventario("loja.itens", "chave estrangeira fk_itens_pedidos: colunas referenciadas lidas [loja], esperadas [loja, id]")]),
        [Defeito.TabelaDuplicada] = (true, [(nameof(SuiteFalsa.A_chave_estrangeira_composta_mantem_a_ordem_da_chave), "Chave estrangeira composta: tabela loja.itens lida 2 vezes"), (nameof(SuiteFalsa.O_esquema_lido_e_consistente), "tabela loja.itens repetida"), (nameof(SuiteFalsa.O_esquema_vem_em_ordem_de_esquema_e_nome), "Ordem: tabelas"), Inventario("loja.itens", "tabela lida 2 vezes")]),
        [Defeito.TemporalSemHistorico] = (true, [(nameof(SuiteFalsa.A_temporal_aponta_o_historico), "Temporal: loja.contratos lida como Temporal com histórico ,"), (nameof(SuiteFalsa.O_esquema_lido_e_consistente), "histórico de loja.contratos (Temporal) ausente"), Inventario("loja.contratos", "histórico lido nenhum, esperado loja.contratos_historico")]),
        [Defeito.ResiduoAusente] = (true, [(nameof(SuiteFalsa.Os_objetos_residuais_sao_inventariados), "Objetos residuais: lidos []"), Inventario("residual loja.resumo_vendas", "residual a menos"), Acesso("destino: exceção de acesso do objeto residual loja.mv_clientes, que não foi lido")]),
        [Defeito.SegurancaDeLinhaAusente] = (true, [(nameof(SuiteFalsa.A_seguranca_por_linha_e_apontada), "Segurança por linha: lida em []"), Inventario("loja.segredos", "segurança por linha lida False, esperada True")]),
        [Defeito.PublicacaoAusente] = (true, [(nameof(SuiteFalsa.A_publicacao_e_apontada), "Publicação: lida na origem em []"), Inventario("loja.pedidos_2026", "publicação lida False, esperada True")]),
        [Defeito.PublicacaoNaoInformada] = (true, [Inventario("loja.itens", "publicação lida nenhum, esperada False")]),
        [Defeito.PublicacaoNaRaiz] = (true, [(nameof(SuiteFalsa.A_publicacao_e_apontada), "Publicação: lida na origem em [loja.pedidos, loja.pedidos_2026]"), Inventario("loja.pedidos", "publicação lida True, esperada False")]),
        [Defeito.AssinaturaAusente] = (true, [(nameof(SuiteFalsa.A_assinatura_e_apontada), "Assinatura: lida na origem em []"), Inventario("loja.contatos", "assinatura lida False, esperada True")]),
        [Defeito.AssinaturaNaoInformada] = (true, [Inventario("loja.pedidos", "assinatura lida nenhum, esperada False")]),
        [Defeito.MascaraAusente] = (true, [(nameof(SuiteFalsa.A_mascara_e_apontada), "Máscara: lida em []"), Inventario("loja.contatos", "coluna email: mascarada lida False, esperada True")]),
        [Defeito.NomeNaCaixaErrada] = (true, [(nameof(SuiteFalsa.Os_nomes_sao_lidos_como_o_catalogo_os_guarda), "Nomes: não lidos exatamente como o catálogo os guarda: loja.Cliente"), Inventario("loja.CLIENTE", "tabela a mais; origem: loja.Cliente: tabela a menos")]),
        [Defeito.CitacaoSemEscape] = (true, [(nameof(SuiteFalsa.Os_identificadores_sao_citados_como_o_banco_espera), "no origem")]),
        [Defeito.CitacaoErradaNoDestino] = (true, [(nameof(SuiteFalsa.Os_identificadores_sao_citados_como_o_banco_espera), "no destino")]),
        [Defeito.DobraComToLowerInvariant] = (true, [(nameof(SuiteFalsa.Os_nomes_escritos_sao_comparados_como_o_banco_compara), "AÇÃO contra aÇÃo na origem: NaoCorresponde, esperada Corresponde")]),
        [Defeito.IgnoraAspas] = (true, [(nameof(SuiteFalsa.Os_nomes_escritos_sao_comparados_como_o_banco_compara), "\"Cliente\" contra Cliente na origem: NaoCorresponde, esperada Corresponde")]),
        [Defeito.SemLimite] = (true, [(nameof(SuiteFalsa.Os_nomes_escritos_sao_comparados_como_o_banco_compara), ": Corresponde, esperada NaoCorresponde")]),
        [Defeito.LimiteEmCaracteres] = (true, [(nameof(SuiteFalsa.Os_nomes_escritos_sao_comparados_como_o_banco_compara), ": Corresponde, esperada NaoCorresponde")]),
        [Defeito.EsquemaDoIncognitoLido] = (true, [(nameof(SuiteFalsa.O_esquema_do_Incognito_fica_fora_das_tabelas_e_e_informado_a_parte), "Esquema incognito: objetos lidos"), Inventario("incognito.execucao", "tabela a mais")]),
        [Defeito.IncognitoForaDoEsquema] = (true, [(nameof(SuiteFalsa.O_esquema_do_Incognito_fica_fora_das_tabelas_e_e_informado_a_parte), "Esquema incognito: o objeto declarado (loja.execucao)")]),
        [Defeito.EscondeEsquemaReservado] = (true, [(nameof(SuiteFalsa.O_esquema_do_Incognito_fica_fora_das_tabelas_e_e_informado_a_parte), "Esquema incognito: o objeto declarado (incognito.execucao) não está entre os objetos do esquema reservado ()"), Inventario("esquema reservado", "objetos lidos [], esperados [incognito.execucao (Tabela), incognito.seq_execucao (Sequence)]")]),
        [Defeito.NaoInformaEsquemaReservado] = (true, [(nameof(SuiteFalsa.O_esquema_do_Incognito_fica_fora_das_tabelas_e_e_informado_a_parte), "não está entre os objetos do esquema reservado (não informados)"), Inventario("esquema reservado", "objetos não informados, esperados [incognito.execucao (Tabela), incognito.seq_execucao (Sequence)]")]),
        [Defeito.ReservadoComOutroEsquema] = (true, [(nameof(SuiteFalsa.O_esquema_do_Incognito_fica_fora_das_tabelas_e_e_informado_a_parte), "Esquema incognito: objetos de outro esquema entre os do reservado: loja.intrusa"), Inventario("esquema reservado", "objetos lidos [incognito.execucao (Tabela), incognito.seq_execucao (Sequence), loja.intrusa (Tabela)]")]),
        [Defeito.TabelasForaDeOrdem] = (true, [(nameof(SuiteFalsa.O_esquema_vem_em_ordem_de_esquema_e_nome), "Ordem: tabelas")]),
        [Defeito.LeituraInstavel] = (true, [(nameof(SuiteFalsa.A_leitura_do_esquema_e_estavel), "Leitura estável:"), (nameof(SuiteFalsa.O_esquema_relido_na_sessao_e_o_do_dialeto), "Sessão: o esquema relido na sessão difere do lido pelo dialeto")]),
        [Defeito.IdentidadeInstavel] = (true, [(nameof(SuiteFalsa.A_identidade_aponta_o_banco_e_e_estavel), "Identidade: duas leituras seguidas")]),
        [Defeito.BancoErrado] = (true, [(nameof(SuiteFalsa.A_identidade_aponta_o_banco_e_e_estavel), "Identidade: banco da origem lido como outro-banco")]),
        [Defeito.LinhagemVazia] = (true, [(nameof(SuiteFalsa.A_identidade_aponta_o_banco_e_e_estavel), "Identidade: linhagem vazia")]),

        // Um banco sem os recursos opcionais cujo leitor os devolve mesmo assim: inexistente é conferido, não pulado.
        [Defeito.InventaRecursos] = (false,
        [
            (nameof(SuiteFalsa.A_particionada_e_as_particoes_apontam_o_pai), "Partição lida num banco que a declara inexistente"),
            (nameof(SuiteFalsa.As_herdeiras_apontam_a_mae), "Herança lida num banco que a declara inexistente"),
            (nameof(SuiteFalsa.A_sequence_compartilhada_e_vista_por_todas_as_colunas), "Sequence compartilhada lida num banco que a declara inexistente"),
            (nameof(SuiteFalsa.As_colunas_geradas_sao_marcadas_e_ficam_fora_da_copia), "Colunas geradas: lidas [loja.calculos.dobro"),
            (nameof(SuiteFalsa.A_temporal_aponta_o_historico), "Temporal lida num banco que a declara inexistente"),
            (nameof(SuiteFalsa.Os_objetos_residuais_sao_inventariados), "Objetos residuais: lidos [loja.mv_base VisaoMaterializada"),
            (nameof(SuiteFalsa.A_seguranca_por_linha_e_apontada), "Segurança por linha: lida em [loja.segredos]"),
            (nameof(SuiteFalsa.A_publicacao_e_apontada), "Publicação: lida na origem em [loja.pedidos_2026]"),
            (nameof(SuiteFalsa.A_assinatura_e_apontada), "Assinatura: lida na origem em [loja.contatos]"),
            (nameof(SuiteFalsa.A_mascara_e_apontada), "Máscara: lida em [loja.contatos.email]"),
            (nameof(SuiteFalsa.As_propriedades_do_banco_sao_lidas), "Propriedades do banco: origem: lidas versão 18.6"),
            (nameof(SuiteFalsa.O_acesso_e_lido_em_cada_lado), "Acesso: origem: acesso do login lido num banco que o declara inexistente"),
            (nameof(SuiteFalsa.A_identidade_informa_o_transporte), "Transporte: origem: transporte lido num banco que o declara inexistente"),
            Inventario("loja.calculos", "tabela a mais"),
        ]),

        [Defeito.InventarioVazio] = (true, [(nameof(SuiteFalsa.O_esquema_e_lido_sem_perdas), "Inventário: a fixture precisa declarar as tabelas"), (nameof(SuiteFalsa.A_matriz_de_tipos_e_coberta), "Matriz: valores sem coluna no inventário nem motivo de ausência: SituacaoTipo.Suportado")]),
        [Defeito.TabelaOmitida] = (true, [Inventario("loja.da_extensao", "tabela a menos")]),
        [Defeito.TabelaOmitidaNoDestino] = (true, [(nameof(SuiteFalsa.O_esquema_e_lido_sem_perdas), "Inventário: destino: loja.da_extensao: tabela a menos.")]),
        [Defeito.ColunaAMais] = (true, [Inventario("loja.endereco", "coluna bairro a mais")]),
        [Defeito.ColunaAMenos] = (true, [Inventario("loja.ficha", "coluna cidade a menos")]),
        [Defeito.ColunasForaDeOrdem] = (true, [Inventario("loja.ficha", "colunas lidas [numero, cidade, canal], esperadas [canal, cidade, numero]")]),
        [Defeito.PropriedadeDeColunaTrocada] = (true, [Inventario("loja.contato", "coluna canal: anulável lida False, esperada True")]),
        [Defeito.ChaveEstrangeiraRepetida] = (true, [(nameof(SuiteFalsa.A_chave_estrangeira_composta_mantem_a_ordem_da_chave), "Chave estrangeira composta: fk_itens_pedidos lida 2 vezes"), (nameof(SuiteFalsa.O_esquema_lido_e_consistente), "chave fk_itens_pedidos de loja.itens repetida"), Inventario("loja.itens", "chave estrangeira fk_itens_pedidos lida 2 vezes")]),
        [Defeito.ChaveEstrangeiraComReferenciadaErrada] = (true, [Inventario("loja.ficha", "chave estrangeira fk_ficha_contato: referenciada lida loja.ficha, esperada loja.contato")]),
        [Defeito.ChavePrimariaForaDeOrdem] = (true, [Consistencia("índice primário pk_pedidos de loja.pedidos diferente da chave primária"), Inventario("loja.pedidos", "chave primária lida [id, loja], esperada [loja, id]")]),
        [Defeito.TipoDeTabelaTrocado] = (true, [(nameof(SuiteFalsa.O_esquema_lido_e_consistente), "pai de loja.contadores (Herdeira) ausente"), Inventario("loja.contadores", "tipo lido Herdeira, esperado Comum")]),
        [Defeito.SequenceOmitida] = (true, [Inventario("loja.seq_avulsa", "sequence a menos"), Acesso("destino: exceção de acesso da sequence loja.seq_avulsa, que não foi lida"), UltimosValores("Últimos valores: as sequences declaradas não são as que o leitor lê e não lê.")]),
        [Defeito.SequenceComIncrementoTrocado] = (true, [Inventario("loja.seq_avulsa", "incremento lido 5, esperado -5")]),
        [Defeito.SequenceComMaximoTrocado] = (true, [Inventario("loja.contadores_sempre_seq", "máximo lido 2147483647, esperado 9223372036854775807")]),
        [Defeito.SequenceComFaixaInvertida] = (true, [Consistencia("sequence loja.seq_avulsa com o mínimo acima do máximo"), Inventario("loja.seq_avulsa", "mínimo lido 500, esperado -1000")]),
        [Defeito.SequenceComInicioForaDaFaixa] = (true, [Consistencia("sequence loja.seq_avulsa com o início fora da faixa"), Inventario("loja.seq_avulsa", "início lido 501, esperado 400")]),
        [Defeito.EstatisticasDaColunaTrocadas] = (true, [Inventario("loja.canonicos", "coluna fixo: estatísticas desligadas lidas False, esperadas True")]),
        [Defeito.EstendidaRepetida] = (true, [Consistencia("estatística estendida loja.est_indexada de loja.indexada repetida"), Inventario("loja.indexada", "estatísticas estendidas lidas [apoio.est_indexada (desligada não, com expressão não), loja.est_indexada (desligada sim, com expressão sim), loja.est_indexada (")]),
        [Defeito.EstendidasNaoInformadas] = (true, [Inventario("loja.endereco", "estatísticas estendidas lidas sem resposta, esperadas []")]),
        [Defeito.IndiceDeExpressaoRepetido] = (true, [Consistencia("índice de expressão ix_indexada_minusculo de loja.indexada repetido"), Inventario("loja.indexada", "índices de expressão lidos [ix_indexada_expressoes (desligada não), ix_indexada_minusculo (desligada sim), ix_indexada_minusculo (")]),
        [Defeito.IndicesDeExpressaoNaoInformados] = (true, [Inventario("loja.endereco", "índices de expressão lidos sem resposta, esperados []")]),
        [Defeito.PodeLerUltimoValorTrocado] = (true, [Acesso("origem: sequence loja.seq_avulsa: valor atual lido não, esperado sim"), UltimosValores("Últimos valores: as sequences declaradas não são as que o leitor lê e não lê.")]),
        [Defeito.PodeAtualizarEstatisticasTrocado] = (true, [Acesso("escrita por linha não, estatísticas sim, esperadas lê não")]),
        [Defeito.EstatisticasDaVisaoTrocadas] = (true, [Acesso("origem: objeto residual loja.mv_base: estatísticas lidas sim, esperadas não")]),
        [Defeito.EstatisticasEmObjetosGrandes] = (true, [Consistencia("permissões do objeto residual pg_catalog.pg_largeobject (ObjetosGrandes) com estatísticas fora de materialized view"), Acesso("origem: objeto residual pg_catalog.pg_largeobject: estatísticas lidas não, esperadas ?")]),
        [Defeito.LeTabelaEstrangeiraTrocado] = (true, [Inventario("residual loja.mv_base", "leitura de tabela estrangeira lida False, esperada True")]),
        [Defeito.ObjetosGrandesComTabelaEstrangeira] = (true, [Consistencia("residual pg_catalog.pg_largeobject (ObjetosGrandes) com dependências ou marcas de materialized view"), Inventario("residual pg_catalog.pg_largeobject", "leitura de tabela estrangeira lida False, esperada nenhum")]),
        [Defeito.ColunasDaVisaoSemEstatisticasTrocadas] = (true, [Inventario("residual loja.resumo_vendas", "colunas com estatísticas desligadas lidas [total], esperadas [total, canal]")]),
        [Defeito.ColunasDaVisaoSemEstatisticasForaDeOrdem] = (true, [Inventario("residual loja.resumo_vendas", "colunas com estatísticas desligadas lidas [canal, total], esperadas [total, canal]")]),
        [Defeito.EstendidaDaVisaoRepetida] = (true, [Consistencia("estatística estendida loja.est_resumo do residual loja.resumo_vendas repetida"), Inventario("residual loja.resumo_vendas", "estatísticas estendidas lidas [apoio.est_resumo (desligada sim, com expressão não), loja.est_resumo (desligada não, com expressão sim), loja.est_resumo (desligada não, com expressão sim)], esperadas [apoio.est_resumo (desligada sim, com expressão não), loja.est_resumo (desligada não, com expressão sim)]")]),
        [Defeito.EstendidasDaVisaoNaoInformadas] = (true, [Inventario("residual loja.mv_clientes", "estatísticas estendidas lidas sem resposta, esperadas []")]),
        [Defeito.IndiceDeExpressaoDaVisaoTrocado] = (true, [Inventario("residual loja.resumo_vendas", "índices de expressão lidos [ix_resumo_expressao (desligada não), ix_resumo_outro (desligada não)], esperados [ix_resumo_expressao (desligada sim), ix_resumo_outro (desligada não)]")]),
        [Defeito.ObjetosGrandesComEstatisticas] = (true, [Consistencia("residual pg_catalog.pg_largeobject (ObjetosGrandes) com dependências ou marcas de materialized view"), Inventario("residual pg_catalog.pg_largeobject", "colunas com estatísticas desligadas lidas [], esperadas sem resposta")]),
        [Defeito.SituacaoTrocadaNoDestino] = (true, [(nameof(SuiteFalsa.O_esquema_e_lido_sem_perdas), "Inventário: destino: loja.tipos: coluna dados: situação lida NaoSuportado, esperada ComRessalva.")]),
        [Defeito.SituacaoTrocadaForaDaMatriz] = (true, [Inventario("loja.canonicos", "coluna dia: situação lida ComRessalva, esperada Suportado")]),
        [Defeito.TipoCanonicoTrocadoForaDaMatriz] = (true, [Inventario("loja.canonicos", "coluna momento: tipo canônico lido DataHoraComFuso, esperado DataHora")]),
        [Defeito.OutroPaiForaDoEsquema] = (true, [(nameof(SuiteFalsa.O_esquema_lido_e_consistente), "outros pais de loja.ficha (Herdeira)"), Inventario("loja.ficha", "outros pais lidos [loja.endereco_antigo], esperados [loja.endereco, loja.telefone]")]),
        [Defeito.ChaveDeParticaoAusente] = (true, [(nameof(SuiteFalsa.O_esquema_lido_e_consistente), "chave de partição de loja.pedidos (Particionada) ausente ou sobrando"), Inventario("loja.pedidos", "chave de partição lida nenhum, esperada (loja, id)")]),
        [Defeito.ChaveDeParticaoComColunaInexistente] = (true, [(nameof(SuiteFalsa.O_esquema_lido_e_consistente), "chave de partição de loja.pedidos com coluna que não existe"), Inventario("loja.pedidos", "chave de partição lida (filial), esperada (loja, id)")]),
        [Defeito.ChaveDeParticaoVaziaCompleta] = (true, [(nameof(SuiteFalsa.O_esquema_lido_e_consistente), "chave de partição de loja.pedidos sem coluna e marcada completa"), Inventario("loja.pedidos", "chave de partição lida (), esperada (loja, id)")]),
        [Defeito.MaeDeTipoErrado] = (true, [(nameof(SuiteFalsa.O_esquema_lido_e_consistente), "pai de loja.ficha (Herdeira) de tipo que não pode ter filha desse tipo"), Inventario("loja.ficha", "outros pais lidos [loja.endereco, loja.pedidos_2025], esperados [loja.endereco, loja.telefone]")]),
        [Defeito.ColacaoEmColunaInteira] = (true, [Consistencia("coluna loja.canonicos.pequeno com colação fora de texto"), Inventario("loja.canonicos", "coluna pequeno: colação lida default (determinística; caixa não, acento não, pontuação não), esperada nenhum")]),
        [Defeito.TextoSemColacao] = (true, [Consistencia("coluna loja.endereco.cidade de texto sem colação"), Inventario("loja.endereco", "coluna cidade: colação lida nenhum, esperada default")]),
        [Defeito.InteiroSemFaixa] = (true, [Consistencia("coluna loja.itens.numero inteira sem faixa"), Inventario("loja.itens", "coluna numero: faixa lida nenhum")]),
        [Defeito.FaixaInvertida] = (true, [Consistencia("coluna loja.canonicos.pequeno com faixa vazia"), Inventario("loja.canonicos", "coluna pequeno: faixa lida [5, 3]")]),
        [Defeito.PrecisaoForaDeDecimal] = (true, [Consistencia("coluna loja.canonicos.dia com precisão ou escala fora de decimal"), Inventario("loja.canonicos", "coluna dia: precisão lida 5, esperada nenhum")]),
        [Defeito.LimiteEmPontosSemCodificacao] = (true, [Consistencia("com comprimento em caracteres num banco sem codificação declarada"), (nameof(SuiteFalsa.As_propriedades_do_banco_sao_lidas), "Definida = False")]),
        [Defeito.GeradaSemReferencias] = (true, [Consistencia("coluna loja.calculos.dobro com referências da geração ausentes ou sobrando"), Inventario("loja.calculos", "coluna dobro: referências da geração lidas nenhum, esperadas (base, extra)")]),
        [Defeito.GeracaoCitaAPropria] = (true, [Consistencia("coluna loja.calculos.dobro com referência da geração a ela mesma"), Inventario("loja.calculos", "coluna dobro: referências da geração lidas (base, dobro), esperadas (base, extra)")]),
        [Defeito.DeterministicaQueIgnoraCaixa] = (true, [Consistencia("coluna loja.canonicos.curto com colação determinística e marca que não é falsa"), Inventario("loja.canonicos", "coluna curto: colação lida loja.sem_caixa (determinística; caixa sim")]),
        [Defeito.ComprimentoForaDoTipo] = (true, [Consistencia("coluna loja.canonicos.dia com comprimento fora de texto e binário"), Inventario("loja.canonicos", "coluna dia: comprimento lido 10 em PontosDeCodigo, esperado nenhum")]),
        [Defeito.FaixaForaDoTipo] = (true, [Consistencia("coluna loja.canonicos.valor com faixa fora de inteiro"), Inventario("loja.canonicos", "coluna valor: faixa lida [0, 9], esperada nenhum")]),
        [Defeito.ReferenciasSemGeracao] = (true, [Consistencia("coluna loja.calculos.base com referências da geração ausentes ou sobrando"), Inventario("loja.calculos", "coluna base: referências da geração lidas (extra), esperadas nenhum")]),
        [Defeito.PropriedadesAusentes] = (true, [(nameof(SuiteFalsa.As_propriedades_do_banco_sao_lidas), "Propriedades do banco: origem: lidas nenhuma, esperadas versão 18.6")]),
        [Defeito.MatrizDescoberta] = (false, [(nameof(SuiteFalsa.A_matriz_de_tipos_e_coberta), "Matriz: valores sem coluna no inventário nem motivo de ausência: TipoColuna.Uuid.")]),
        [Defeito.SentinelaNumNome] = (true, [(nameof(SuiteFalsa.Nada_lido_traz_o_sentinela), "textos lidos trazem um sentinela")]),
        [Defeito.SemSentinelas] = (true, [(nameof(SuiteFalsa.Nada_lido_traz_o_sentinela), "Sentinela: a fixture precisa declarar os sentinelas")]),
        [Defeito.SentinelaVazio] = (true, [(nameof(SuiteFalsa.Nada_lido_traz_o_sentinela), "Sentinela: a fixture precisa declarar os sentinelas, sem item vazio")]),
        [Defeito.SentinelaNaIdentidadeDaOrigem] = (true, [(nameof(SuiteFalsa.Nada_lido_traz_o_sentinela), "Sentinela: 1 textos lidos trazem um sentinela")]),
        [Defeito.SentinelaNoTextoDoDestino] = (true, [(nameof(SuiteFalsa.Nada_lido_traz_o_sentinela), "Sentinela: 1 textos lidos trazem um sentinela")]),
        [Defeito.PropriedadesAusentesNoDestino] = (true, [(nameof(SuiteFalsa.As_propriedades_do_banco_sao_lidas), "Propriedades do banco: destino: lidas nenhuma"), (nameof(SuiteFalsa.O_esquema_e_lido_sem_perdas), "Inventário: o destino, com o mesmo esquema, foi lido diferente da origem (fora as permissões do login).")]),
        [Defeito.MascaraTrocadaNoDestino] = (true, [(nameof(SuiteFalsa.O_esquema_e_lido_sem_perdas), "Inventário: destino: loja.contatos: coluna email: mascarada lida False, esperada True.")]),
        [Defeito.FaixaSemPositivos] = (true, [Consistencia("coluna loja.canonicos.pequeno com faixa sem positivos"), Inventario("loja.canonicos", "coluna pequeno: faixa lida [-10, -5]")]),
        [Defeito.DeterministicaComMarcaNula] = (true, [Consistencia("coluna loja.endereco.cidade com colação determinística e marca que não é falsa"), Inventario("loja.endereco", "coluna cidade: colação lida default (determinística; caixa ?")]),
        [Defeito.ColacaoPadraoComMarcaNula] = (true, [Consistencia("colação padrão das propriedades do banco determinística com marca que não é falsa"), (nameof(SuiteFalsa.As_propriedades_do_banco_sao_lidas), "acento ?")]),
        [Defeito.GeracaoCitaColunaInexistente] = (true, [Consistencia("coluna loja.calculos.dobro com referência da geração a coluna que não existe"), Inventario("loja.calculos", "coluna dobro: referências da geração lidas (base, fantasma)")]),
        [Defeito.ReferenciasForaDeOrdem] = (true, [Consistencia("coluna loja.calculos.dobro com referências da geração fora da ordem das colunas"), Inventario("loja.calculos", "coluna dobro: referências da geração lidas (extra, base)")]),
        [Defeito.MatrizContraditoria] = (false, [(nameof(SuiteFalsa.A_matriz_de_tipos_e_coberta), "Matriz: valores declarados inexistentes e presentes no inventário: SituacaoTipo.Suportado.")]),
        [Defeito.MatrizSemMotivo] = (false, [(nameof(SuiteFalsa.A_matriz_de_tipos_e_coberta), "Matriz: ausências fora da matriz ou sem motivo: TipoColuna.Uuid.")]),
        [Defeito.IndiceUnicoOmitido] = (true, [Inventario("loja.indexada", "índice ix_indexada_codigo a menos")]),
        [Defeito.IndiceAnexadoDaParticaoListado] = (true, [Inventario("loja.pedidos_2025", "índice pedidos_2025_pkey a mais")]),
        [Defeito.ExclusaoComoIndiceUnico] = (true, [Inventario("loja.indexada", "índice ex_indexada a mais")]),
        [Defeito.TriggerInternaListada] = (true, [Inventario("loja.indexada", "trigger RI_ConstraintTrigger_c_1 a mais")]),
        [Defeito.CheckHerdadoNaParticao] = (true, [Inventario("loja.pedidos_2025", "CHECK ck_pedidos_loja a mais")]),
        [Defeito.CheckInventado] = (true, [Inventario("loja.endereco", "CHECK ck_endereco_cidade a mais")]),
        [Defeito.FkComRiDesligadaComoImposta] = (true, [Inventario("loja.ficha", "chave estrangeira fk_ficha_contato: imposta lida True, esperada False")]),
        [Defeito.ElementoDeExpressaoSemReferencias] = (true, [Consistencia("índice ix_indexada_expressoes de loja.indexada com referências das expressões ausentes ou sobrando"), (nameof(SuiteFalsa.O_esquema_e_lido_sem_perdas), "; expressões nenhuma; predicado (id, fim); nulos não distintos, esperado")]),
        [Defeito.PredicadoCitaColunaInexistente] = (true, [Consistencia("índice ix_indexada_expressoes de loja.indexada com predicado citando fantasma, coluna que não existe"), (nameof(SuiteFalsa.O_esquema_e_lido_sem_perdas), "; expressões (email, ini); predicado (id, fantasma); nulos não distintos, esperado")]),
        [Defeito.IndicePrimarioDivergenteDaChave] = (true, [Consistencia("índice primário pk_indexada de loja.indexada diferente da chave primária"), Inventario("loja.indexada", "índice pk_indexada lido (ini [sem colação]) primário")]),
        [Defeito.DoisIndicesPrimarios] = (true, [Consistencia("tabela loja.indexada com 2 índices primários"), (nameof(SuiteFalsa.O_esquema_e_lido_sem_perdas), "não determinística; caixa sim, acento não, pontuação não)]) primário; expressões (email, ini)")]),
        [Defeito.DependenciaCircular] = (true, [Consistencia("residual loja.mv_base numa dependência circular"), Inventario("residual loja.mv_base", "depende de [loja.resumo_vendas], esperado de []")]),
        [Defeito.DependenciaDeResidualInexistente] = (true, [Consistencia("residual loja.resumo_vendas depende de loja.mv_sumida, que não é materialized view do esquema"), Inventario("residual loja.resumo_vendas", "depende de [loja.mv_base, loja.mv_clientes, loja.mv_sumida]")]),
        [Defeito.TriggerHerdadaForaDeParticao] = (true, [Consistencia("trigger tg_ligada de loja.indexada herdada fora de partição"), Inventario("loja.indexada", "trigger tg_ligada lida ligada, herdada, esperada ligada")]),
        [Defeito.ElementoTextoSemColacao] = (true, [Consistencia("índice ix_indexada_expressoes de loja.indexada com elemento de texto apelido sem colação"), Inventario("loja.indexada", "índice ix_indexada_expressoes lido (apelido [sem colação]")]),
        [Defeito.PrimariaSemIndiceForaDeParticao] = (true, [Consistencia("chave primária de loja.pedidos sem índice primário fora de partição"), Inventario("loja.pedidos", "índice pk_pedidos a menos")]),
        [Defeito.ColacaoEmElementoNaoTexto] = (true, [Consistencia("índice pk_indexada de loja.indexada com colação no elemento id, que não é texto"), Inventario("loja.indexada", "índice pk_indexada lido (id [default")]),
        [Defeito.ElementoDeColunaInexistente] = (true, [Consistencia("índice pk_indexada de loja.indexada com o elemento fantasma, coluna que não existe"), Inventario("loja.indexada", "índice pk_indexada lido (fantasma [sem colação]) primário")]),
        [Defeito.ExpressoesSemElementoDeExpressao] = (true, [Consistencia("índice pk_indexada de loja.indexada com referências das expressões ausentes ou sobrando"), Inventario("loja.indexada", "índice pk_indexada lido (id [sem colação]) primário; expressões (id)")]),
        [Defeito.ReferenciasDoIndiceForaDeOrdem] = (true, [Consistencia("índice ix_indexada_expressoes de loja.indexada com expressões citando colunas fora da ordem da tabela"), (nameof(SuiteFalsa.O_esquema_e_lido_sem_perdas), "; expressões (ini, email); predicado (id, fim)")]),
        [Defeito.CheckCitaColunaInexistente] = (true, [Consistencia("CHECK ck_indexada_faixa de loja.indexada citando fantasma, coluna que não existe"), Inventario("loja.indexada", "CHECK ck_indexada_faixa lido (ini, fantasma), esperado (ini, fim)")]),
        [Defeito.ExclusaoForaDeOrdem] = (true, [Consistencia("exclusão ex_indexada de loja.indexada citando colunas fora da ordem da tabela"), Inventario("loja.indexada", "exclusão ex_indexada lida (fim, ini), esperada (ini, fim)")]),
        [Defeito.DependenciasForaDeOrdem] = (true, [Consistencia("residual loja.resumo_vendas com dependências fora da ordem ordinal de esquema e nome"), Inventario("residual loja.resumo_vendas", "depende de [loja.mv_clientes, loja.mv_base]")]),
        [Defeito.ColacaoDoElementoIncoerente] = (true, [Consistencia("índice ix_indexada_codigo de loja.indexada com colação determinística e marca que não é falsa no elemento 1 (codigo)"), Inventario("loja.indexada", "índice ix_indexada_codigo lido (codigo [default (determinística; caixa sim")]),
        [Defeito.ExclusaoQueNaoCobreAPrimaria] = (true, [Consistencia("chave primária de loja.periodos sem índice primário fora de partição"), Inventario("loja.periodos", "exclusão pk_periodos lida (sala), esperada (sala, inicio)")]),
        [Defeito.DependenciaDeObjetosGrandes] = (true, [Consistencia("residual loja.resumo_vendas depende de pg_catalog.pg_largeobject, que não é materialized view do esquema"), Inventario("residual loja.resumo_vendas", "depende de [loja.mv_base, loja.mv_clientes, pg_catalog.pg_largeobject]")]),
        [Defeito.ObjetosGrandesComMarcas] = (true, [Consistencia("residual pg_catalog.pg_largeobject (ObjetosGrandes) com dependências ou marcas de materialized view"), Inventario("residual pg_catalog.pg_largeobject", "populada lida True, esperada nenhum")]),
        [Defeito.AcessoAusente] = (true, [Acesso("origem: acesso do login ausente"), UltimosValores("Últimos valores: as sequences declaradas não são as que o leitor lê e não lê.")]),
        [Defeito.AcessoDoLeitorNoDestino] = (true, [Acesso("destino: acesso do login com as permissões do banco lidas marca não, cria esquema não, esperadas marca sim, cria esquema sim")]),
        [Defeito.PermissaoDeTabelaInexistente] = (true, [Acesso("origem: acesso do login com permissões a mais de tabela loja.fantasma")]),
        [Defeito.PodeLerComColunaSemLeitura] = (true, [Acesso("origem: loja.canonicos: com leitura e colunas sem leitura")]),
        [Defeito.ColunaSemLeituraInexistente] = (true, [Acesso("origem: loja.canonicos: coluna sem leitura fantasma, que não existe")]),
        [Defeito.ColunasSemLeituraForaDeOrdem] = (true, [Acesso("origem: loja.canonicos: colunas sem leitura fora da ordem da tabela")]),
        [Defeito.ExcecaoDeAcessoInexistente] = (true, [Acesso("origem: exceção de acesso da tabela loja.fantasma, que não foi lida")]),
        [Defeito.TransporteAusente] = (true, [Transporte("origem: transporte ausente")]),
        [Defeito.TransporteOtimista] = (true, [Transporte("origem: lido cifrado sim, servidor verificado não, local não, esperado cifrado não")]),
        [Defeito.TransporteVerificadoSemCifra] = (true, [Transporte("origem: servidor verificado numa conexão que não é cifrada")]),
        [Defeito.TransporteLocalTrocado] = (true, [Transporte("origem: lido cifrado não, servidor verificado não, local sim")]),
        [Defeito.TransporteVerificadoTrocado] = (true, [Transporte("origem: lido cifrado sim, servidor verificado sim, local não")]),
        [Defeito.TransporteOtimistaNoDestino] = (true, [Transporte("destino: lido cifrado sim, servidor verificado não, local não, esperado cifrado não")]),
        [Defeito.PermissaoDeTabelaRepetida] = (true, [Acesso("origem: acesso do login com permissões a mais de tabela loja.canonicos")]),
        [Defeito.SegurancaDeLinhaVazia] = (true, [(nameof(SuiteFalsa.A_seguranca_por_linha_e_apontada), "Segurança por linha: a fixture a declara presente sem nenhuma tabela")]),
        [Defeito.PublicacaoVazia] = (true, [(nameof(SuiteFalsa.A_publicacao_e_apontada), "Publicação: a fixture a declara presente sem nenhuma tabela")]),
        [Defeito.AssinaturaVazia] = (true, [(nameof(SuiteFalsa.A_assinatura_e_apontada), "Assinatura: a fixture a declara presente sem nenhuma tabela")]),
        [Defeito.UltimoValorSemChamada] = (true, [UltimosValores("Últimos valores: loja.seq_avulsa lida com a chamada False, esperada True (leitura 1).")]),
        [Defeito.UltimoValorIlegivelComoZero] = (true, [UltimosValores("Últimos valores: loja.contadores_sempre_seq foi lida em vez de falhar.")]),
        [Defeito.UltimoValorNaFalha] = (true, [UltimosValores("Últimos valores: a falha de loja.contadores_sempre_seq traz um valor lido.")]),
        [Defeito.ExtremoTrocado] = (true, [Extremos("Extremos: o menor de loja.itens.pedido lido com outro valor, diferente do declarado.")]),
        [Defeito.AjusteSemAChamada] = (true, [(nameof(SuiteFalsa.O_ajuste_deixa_a_sequence_no_valor_pedido_no_sentido_do_incremento), "Ajuste: fin.seq_sobe depois do ajuste adiante sem a chamada com a chamada True, esperada False.")]),
        [Defeito.AjusteBaixaSemPoder] = (true, [(nameof(SuiteFalsa.O_ajuste_sem_poder_baixar_nunca_volta_a_sequence_atras), "Ajuste: fin.seq_sobe foi ajustada sem estar adiante.")]),
        [Defeito.AjusteComparaOValor] = (true, [(nameof(SuiteFalsa.O_ajuste_sem_poder_baixar_nunca_volta_a_sequence_atras), "Ajuste: fin.seq_sobe foi ajustada sem estar adiante.")]),
        [Defeito.AjusteForaDaFaixa] = (true, [(nameof(SuiteFalsa.O_ajuste_fora_da_faixa_ou_sem_permissao_falha_com_codigo_e_sem_o_valor), "Ajuste: o ajuste fora da faixa de fin.seq_sobe foi aplicado em vez de falhar."), (nameof(SuiteFalsa.Nenhuma_falha_da_finalizacao_traz_o_sentinela_nem_a_excecao_do_banco), "Finalização: AjustarSequenceAsync passou onde devia falhar.")]),
        [Defeito.AjusteSemPermissao] = (true, [(nameof(SuiteFalsa.O_ajuste_fora_da_faixa_ou_sem_permissao_falha_com_codigo_e_sem_o_valor), "Ajuste: o ajuste sem permissão ou inexistente de fin.seq_alheia foi aplicado em vez de falhar.")]),
        [Defeito.LoteApagaAlheio] = (true, [(nameof(SuiteFalsa.Os_objetos_grandes_sao_apagados_em_lotes_e_o_que_sobra_falha), "Objetos grandes: a varredura com um objeto alheio terminou sem falhar."), (nameof(SuiteFalsa.Nenhuma_falha_da_finalizacao_traz_o_sentinela_nem_a_excecao_do_banco), "Finalização: ApagarObjetosGrandesAsync passou onde devia falhar.")]),
        [Defeito.LoteSemConferenciaFinal] = (true, [(nameof(SuiteFalsa.Os_objetos_grandes_sao_apagados_em_lotes_e_o_que_sobra_falha), "Objetos grandes: a varredura com um objeto alheio terminou sem falhar."), (nameof(SuiteFalsa.Nenhuma_falha_da_finalizacao_traz_o_sentinela_nem_a_excecao_do_banco), "Finalização: ApagarObjetosGrandesAsync passou onde devia falhar.")]),
        [Defeito.LoteContaAMais] = (true, [(nameof(SuiteFalsa.Os_objetos_grandes_sao_apagados_em_lotes_e_o_que_sobra_falha), "Objetos grandes: a soma dos lotes (21) não é o número criado (20).")]),
        [Defeito.LoteLimpaNoMeio] = (false, [(nameof(SuiteFalsa.Os_objetos_grandes_sao_apagados_em_lotes_e_o_que_sobra_falha), "Objetos grandes: um lote antes do fim disse que limpou a estatística.")]),
        [Defeito.LoteNaoDizALimpeza] = (true, [(nameof(SuiteFalsa.Os_objetos_grandes_sao_apagados_em_lotes_e_o_que_sobra_falha), "Objetos grandes: o fim da varredura não disse que limpou a estatística, e a fixture espera a limpeza.")]),
        [Defeito.LoteSobraComIdentificador] = (true, [(nameof(SuiteFalsa.Nenhuma_falha_da_finalizacao_traz_o_sentinela_nem_a_excecao_do_banco), "Finalização: a falha de ApagarObjetosGrandesAsync traz um sentinela (no texto, numa interna ou nos dados).")]),
        [Defeito.LoteDizALimpezaSemLimpar] = (false, [(nameof(SuiteFalsa.Os_objetos_grandes_sao_apagados_em_lotes_e_o_que_sobra_falha), "Objetos grandes: o fim da varredura disse que limpou a estatística, e a fixture espera que ela fique.")]),
        // O dialeto que limpa e diz que o banco não limpa: o fim dos large objects se contradiz, e a atualização devolve o que
        // um banco que limpa devolve.
        [Defeito.LimpezaNaoDeclarada] = (true, [(nameof(SuiteFalsa.Os_objetos_grandes_sao_apagados_em_lotes_e_o_que_sobra_falha), "Objetos grandes: o fim da varredura disse que limpou a estatística, e o dialeto diz que o banco não limpa."), (nameof(SuiteFalsa.As_estatisticas_sao_refeitas_e_dizem_o_que_ficou_sem_linhas_e_sem_refazer), "Estatísticas: colunas não refeitas de fin.est_comum [], esperadas [fin.est_comum.desligada].")]),
        [Defeito.VisaoEsvaziadaComDado] = (true, [(nameof(SuiteFalsa.A_visao_esvaziada_fica_sem_dado_e_a_atualizada_so_tem_o_dado_de_agora), "Visões: fin.v_base continua populada depois de esvaziada (vez 1)."), (nameof(SuiteFalsa.A_visao_que_le_outra_vazia_e_adiada_e_depois_atualizada), "Visões: fin.v_topo, que lê uma view vazia, saiu Atualizada, e não adiada.")]),
        [Defeito.VisaoAdiadaComoErro] = (true, [(nameof(SuiteFalsa.A_visao_que_le_outra_vazia_e_adiada_e_depois_atualizada), "Visões: fin.v_topo, que lê uma view vazia")]),
        [Defeito.VisaoFalhaComValor] = (true, [(nameof(SuiteFalsa.A_falha_ao_atualizar_a_visao_sai_com_codigo_e_sem_o_valor), "Visões: a falha de fin.v_unica traz o valor da linha."), (nameof(SuiteFalsa.Nenhuma_falha_da_finalizacao_traz_o_sentinela_nem_a_excecao_do_banco), "Finalização: a falha de AtualizarVisaoAsync traz um sentinela (no texto, numa interna ou nos dados).")]),
        [Defeito.VisaoRemotaAtualizada] = (true, [(nameof(SuiteFalsa.A_falha_ao_atualizar_a_visao_sai_com_codigo_e_sem_o_valor), "Visões: fin.v_remota foi atualizada em vez de falhar.")]),
        [Defeito.AnaliseSemLinhasOmitida] = (true, [(nameof(SuiteFalsa.As_estatisticas_sao_refeitas_e_dizem_o_que_ficou_sem_linhas_e_sem_refazer), "Estatísticas: fin.est_vazia saiu com [] sem linhas, esperado [fin.est_vazia].")]),
        [Defeito.AnaliseNaoRefeitosOmitidos] = (false, [(nameof(SuiteFalsa.As_estatisticas_sao_refeitas_e_dizem_o_que_ficou_sem_linhas_e_sem_refazer), "Estatísticas: colunas não refeitas de fin.est_comum [], esperadas [fin.est_comum.desligada].")]),
        [Defeito.AnaliseNaoRefaz] = (true, [(nameof(SuiteFalsa.As_estatisticas_sao_refeitas_e_dizem_o_que_ficou_sem_linhas_e_sem_refazer), "Estatísticas: fin.est_comum continua com o conteúdo anterior.")]),
        [Defeito.AnalisePuladaEmSilencio] = (true, [(nameof(SuiteFalsa.A_estatistica_que_o_login_nao_atualiza_falha_e_nunca_e_pulada_em_silencio), "Estatísticas: fin.est_alheia saiu atualizada em vez de falhar."), (nameof(SuiteFalsa.Nenhuma_falha_da_finalizacao_traz_o_sentinela_nem_a_excecao_do_banco), "Finalização: AtualizarEstatisticasAsync passou onde devia falhar.")]),
        [Defeito.AnaliseRemota] = (true, [(nameof(SuiteFalsa.A_estatistica_que_o_login_nao_atualiza_falha_e_nunca_e_pulada_em_silencio), "Estatísticas: fin.est_mae saiu atualizada em vez de falhar.")]),
        [Defeito.LimpezaAntesOmitida] = (true, [(nameof(SuiteFalsa.Onde_o_banco_limpa_a_atualizacao_nao_deixa_o_conteudo_anterior_no_que_nao_refaz), "Limpeza: fin.est_comum continua com o conteúdo anterior depois da atualização.")]),
        [Defeito.LimpezaSoDaRaiz] = (true, [(nameof(SuiteFalsa.Onde_o_banco_limpa_a_atualizacao_nao_deixa_o_conteudo_anterior_no_que_nao_refaz), "Limpeza: fin.est_parte_vazia continua com o conteúdo anterior depois da atualização.")]),
        [Defeito.LimpezaSoDoProprio] = (true, [(nameof(SuiteFalsa.Onde_o_banco_limpa_a_atualizacao_nao_deixa_o_conteudo_anterior_no_que_nao_refaz), "Limpeza: fin.est_ex_mae continua com o conteúdo anterior depois da atualização.")]),
        [Defeito.LimpezaSemOsIndices] = (true, [(nameof(SuiteFalsa.Onde_o_banco_limpa_a_atualizacao_nao_deixa_o_conteudo_anterior_no_que_nao_refaz), "Limpeza: fin.est_expressao continua com o conteúdo anterior depois da atualização."), (nameof(SuiteFalsa.A_limpeza_recria_as_estendidas_iguais_sem_o_conteudo_e_diz_o_que_nao_limpou), "Limpeza: fin.est_expressao continua com o conteúdo anterior.")]),
        [Defeito.LimpezaNaoRecriaAEstendida] = (true, [(nameof(SuiteFalsa.A_limpeza_recria_as_estendidas_iguais_sem_o_conteudo_e_diz_o_que_nao_limpou), "Limpeza: fin.est_desligada continua com o conteúdo anterior.")]),
        [Defeito.LimpezaPerdeAEstendida] = (true, [(nameof(SuiteFalsa.A_limpeza_recria_as_estendidas_iguais_sem_o_conteudo_e_diz_o_que_nao_limpou), "Limpeza: fin.est_desligada foi recriada diferente: [mcv (nome, desligada) alvo 50] virou [nenhuma].")]),
        [Defeito.LimpezaPerdeOAlvo] = (true, [(nameof(SuiteFalsa.A_limpeza_recria_as_estendidas_iguais_sem_o_conteudo_e_diz_o_que_nao_limpou), "Limpeza: fin.est_desligada foi recriada diferente: [mcv (nome, desligada) alvo 50] virou [mcv (nome, desligada) alvo -1].")]),
        [Defeito.LimpezaOmiteONaoLimpo] = (true, [(nameof(SuiteFalsa.A_limpeza_recria_as_estendidas_iguais_sem_o_conteudo_e_diz_o_que_nao_limpou), "Limpeza: fin.est_vazia saiu com [] não limpos, esperado [fin.est_vazia_expressao].")]),
        [Defeito.LimpezaTudoSemAsColunas] = (true, [(nameof(SuiteFalsa.A_limpeza_recria_as_estendidas_iguais_sem_o_conteudo_e_diz_o_que_nao_limpou), "Limpeza: fin.est_vazia continua com o conteúdo anterior.")]),
        [Defeito.LimpezaParcialApagaTudo] = (true, [(nameof(SuiteFalsa.A_limpeza_recria_as_estendidas_iguais_sem_o_conteudo_e_diz_o_que_nao_limpou), "Limpeza: só o que não se refaz devia sair de fin.est_comum, e saiu o resto.")]),
        [Defeito.LimpezaPuladaEmSilencio] = (true, [(nameof(SuiteFalsa.A_limpeza_que_o_login_nao_faz_falha_com_codigo_e_nunca_em_silencio), "Limpeza: fin.est_alheia saiu limpa em vez de falhar."), (nameof(SuiteFalsa.Nenhuma_falha_da_finalizacao_traz_o_sentinela_nem_a_excecao_do_banco), "Finalização: LimparEstatisticasAsync passou onde devia falhar.")]),
        [Defeito.EstatisticasInvisiveisComoAusentes] = (true, [(nameof(SuiteFalsa.A_existencia_de_estatisticas_conta_a_herdada_e_o_que_o_login_nao_ve_e_nulo), "Estatísticas: a existência em fin.est_alheia lida False, esperada nula.")]),
        [Defeito.EstatisticasHerdadasIgnoradas] = (true, [(nameof(SuiteFalsa.A_existencia_de_estatisticas_conta_a_herdada_e_o_que_o_login_nao_ve_e_nulo), "Estatísticas: a existência em fin.est_so_herdada lida False, esperada True.")]),
        [Defeito.EstatisticasDaVaziaIgnoradas] = (true, [(nameof(SuiteFalsa.A_existencia_de_estatisticas_conta_a_herdada_e_o_que_o_login_nao_ve_e_nulo), "Estatísticas: a existência em fin.est_vazia lida False, esperada True.")]),
        [Defeito.EstatisticasInventadas] = (true, [(nameof(SuiteFalsa.A_existencia_de_estatisticas_conta_a_herdada_e_o_que_o_login_nao_ve_e_nulo), "Estatísticas: a existência em fin.est_nunca lida True, esperada False.")]),
        [Defeito.FinalizacaoSemConcessao] = (true, [(nameof(SuiteFalsa.A_finalizacao_so_trabalha_com_a_concessao_viva), "Finalização: AjustarSequenceAsync sem a concessão viva passou, e não InvalidOperationException.")]),
        [Defeito.FinalizacaoNaoPercebeQueda] = (true, [(nameof(SuiteFalsa.A_finalizacao_so_trabalha_com_a_concessao_viva), "Finalização: AjustarSequenceAsync passou depois da queda do bloqueio.")]),
        [Defeito.FinalizacaoSeguradaIgnorada] = (true, [(nameof(SuiteFalsa.O_objeto_segurado_por_outra_sessao_falha_com_codigo_e_fica_como_estava), "Finalização: fin.v_base, segurado por outra sessão, passou sem um código da faixa dos dialetos.")]),
        [Defeito.FinalizacaoSeguradaSemCodigo] = (true, [(nameof(SuiteFalsa.O_objeto_segurado_por_outra_sessao_falha_com_codigo_e_fica_como_estava), "Finalização: fin.v_base, segurado por outra sessão, lançou TimeoutException sem um código da faixa dos dialetos.")]),
        [Defeito.FinalizacaoIgnoraCancelamento] = (true, [(nameof(SuiteFalsa.A_finalizacao_ja_cancelada_volta_como_cancelamento_e_nao_muda_nada), "Finalização: AjustarSequenceAsync com o cancelamento já pedido passou, e não OperationCanceledException.")]),
        [Defeito.FalhaDaFinalizacaoComInterna] = (true, [(nameof(SuiteFalsa.Nenhuma_falha_da_finalizacao_traz_o_sentinela_nem_a_excecao_do_banco), "Finalização: a falha de AtualizarEstatisticasAsync traz uma exceção interna.")]),
        [Defeito.FalhaDaFinalizacaoComValorNoData] = (true, [(nameof(SuiteFalsa.Nenhuma_falha_da_finalizacao_traz_o_sentinela_nem_a_excecao_do_banco), "Finalização: a falha de AtualizarEstatisticasAsync traz um sentinela (no texto, numa interna ou nos dados).")]),
        [Defeito.SentinelaAusenteAntes] = (true, [
            (nameof(SuiteFalsa.A_visao_esvaziada_fica_sem_dado_e_a_atualizada_so_tem_o_dado_de_agora), "Visões: fin.v_base sem o sentinela antes: o teste não provaria nada."),
            (nameof(SuiteFalsa.As_estatisticas_sao_refeitas_e_dizem_o_que_ficou_sem_linhas_e_sem_refazer), "Estatísticas: fin.est_comum sem o sentinela antes: o teste não provaria nada."),
            (nameof(SuiteFalsa.Onde_o_banco_limpa_a_atualizacao_nao_deixa_o_conteudo_anterior_no_que_nao_refaz), "Limpeza: fin.est_comum sem o residual antes: o teste não provaria nada."),
            (nameof(SuiteFalsa.A_limpeza_recria_as_estendidas_iguais_sem_o_conteudo_e_diz_o_que_nao_limpou), "Limpeza: fin.est_comum sem o residual antes: o teste não provaria nada."),
        ]),
        [Defeito.LimpezaRemota] = (true, [(nameof(SuiteFalsa.A_limpeza_que_o_login_nao_faz_falha_com_codigo_e_nunca_em_silencio), "Limpeza: fin.est_mae saiu limpa em vez de falhar.")]),
        [Defeito.ExtremoSemFaixa] = (true, [Extremos("Extremos: origem: o item 0 de loja.itens.pedido saiu de outra faixa ou fora da ordem.")]),
        [Defeito.ExtremoSemAPonta] = (true, [Extremos("Extremos: origem: o item 2 de loja.itens.pedido saiu de outra faixa ou fora da ordem.")]),
        [Defeito.ExtremosForaDeOrdem] = (true, [Extremos("Extremos: o maior de loja.itens.pedido lido com outro valor, diferente do declarado.")]),
        [Defeito.ExtremoComHerdeiras] = (true,
        [
            (nameof(SuiteFalsa.O_maior_valor_na_sessao_e_lido_como_a_copia_le), "Sessão: loja.pessoa.id lido na sessão com outro valor, diferente do declarado."),
            Extremos("Extremos: o maior de loja.pessoa.id lido com outro valor, diferente do declarado."),
        ]),
        [Defeito.ExtremoConfereSoAPrimeira] = (true, [Extremos("Extremos: a coluna de texto loja.tipos.texto foi lida como inteira.")]),
        [Defeito.MaiorValorErrado] = (true, [MaiorValor("Maior valor: loja.itens.pedido lido 32, esperado 31.")]),
        [Defeito.MaiorValorSempreNulo] = (true, [MaiorValor("Maior valor: loja.itens.pedido lido nulo, esperado 31.")]),
        [Defeito.MaiorValorSoDaRaiz] = (true, [MaiorValor("Maior valor: loja.pedidos.id lido nulo, esperado 88.")]),
        [Defeito.MaiorValorComHerdeiras] = (true, [MaiorValor("Maior valor: loja.pessoa.id lido 60, esperado 12.")]),
        [Defeito.MaiorValorComTextoNaRecusa] = (true, [MaiorValor("Maior valor: a recusa da coluna de texto loja.tipos.texto traz o valor das linhas.")]),
        [Defeito.MarcadorNaoInformado] = (true,
        [
            (nameof(SuiteFalsa.O_marcador_ausente_e_lido_nos_dois_lados), "Marcador: o banco novo da origem lido como não informado, esperado ausente."),
            (nameof(SuiteFalsa.O_marcador_gravado_e_relido_por_outra_instancia), "Marcador: relido na mesma instância como não informado"),
            (nameof(SuiteFalsa.A_origem_le_o_marcador), "Marcador: a origem marcada lida como não informado"),
            (nameof(SuiteFalsa.O_comentario_alheio_e_o_invalido_nunca_saem_nem_sao_sobrescritos), "Marcador: o comentário Alheio da origem lido como não informado."),
        ]),
        [Defeito.MarcadorNaoPersiste] = (true, [(nameof(SuiteFalsa.O_marcador_gravado_e_relido_por_outra_instancia), "Marcador: relido na mesma instância como Ausente")]),
        [Defeito.MarcadorAlheioVazado] = (true, [(nameof(SuiteFalsa.O_comentario_alheio_e_o_invalido_nunca_saem_nem_sao_sobrescritos), "Marcador: o texto do comentário Alheio saiu do dialeto.")]),
        [Defeito.MarcadorInvalidoVazado] = (true, [(nameof(SuiteFalsa.O_comentario_alheio_e_o_invalido_nunca_saem_nem_sao_sobrescritos), "Marcador: o texto do comentário Invalido saiu do dialeto.")]),
        [Defeito.MarcadorInvalidoComoAusente] = (true, [(nameof(SuiteFalsa.O_comentario_alheio_e_o_invalido_nunca_saem_nem_sao_sobrescritos), "Marcador: o comentário Invalido da origem lido como Ausente.")]),
        [Defeito.GravacaoSobrescreve] = (true,
        [
            (nameof(SuiteFalsa.O_marcador_gravado_e_relido_por_outra_instancia), "Marcador: a segunda gravação sobre um marcador passou"),
            (nameof(SuiteFalsa.O_comentario_alheio_e_o_invalido_nunca_saem_nem_sao_sobrescritos), "Marcador: a gravação sobre o comentário Alheio passou"),
        ]),
        [Defeito.OrigemNaoLeMarcador] = (true,
        [
            (nameof(SuiteFalsa.A_origem_le_o_marcador), "Marcador: a origem marcada lida como Ausente"),
            (nameof(SuiteFalsa.O_comentario_alheio_e_o_invalido_nunca_saem_nem_sao_sobrescritos), "Marcador: o comentário Alheio da origem lido como Ausente."),
        ]),
        [Defeito.BloqueioNaoExclusivo] = (true,
        [
            (nameof(SuiteFalsa.O_bloqueio_e_exclusivo_entre_instancias_e_liberado_explicitamente), "Bloqueio: outra instância adquiriu o bloqueio que a primeira tem."),
            (nameof(SuiteFalsa.O_bloqueio_persiste_enquanto_o_destino_trabalha), "Bloqueio: outra instância adquiriu o bloqueio depois de o destino ler e abrir transações."),
        ]),
        [Defeito.BloqueioNaoLibera] = (true,
        [
            (nameof(SuiteFalsa.O_bloqueio_e_exclusivo_entre_instancias_e_liberado_explicitamente), "Bloqueio: outra instância não adquiriu o bloqueio logo depois da liberação."),
            (nameof(SuiteFalsa.O_pedido_duplo_na_mesma_instancia_e_recusado), "Bloqueio: a mesma instância não adquiriu de novo depois de liberar."),
            (nameof(SuiteFalsa.Descartar_o_destino_libera_a_concessao_viva), "Bloqueio: descartar o destino com a concessão viva não liberou o bloqueio."),
            (nameof(SuiteFalsa.O_diario_e_criado_e_lido_por_outra_instancia), "Diário: o banco do diário não deu o bloqueio livre."),
        ]),
        [Defeito.BloqueioReentrante] = (true, [(nameof(SuiteFalsa.O_pedido_duplo_na_mesma_instancia_e_recusado), "Bloqueio: o segundo pedido na mesma instância passou")]),
        [Defeito.BloqueioSoltaNoTrabalho] = (true, [(nameof(SuiteFalsa.O_bloqueio_persiste_enquanto_o_destino_trabalha), "Bloqueio: outra instância adquiriu o bloqueio depois de o destino ler e abrir transações.")]),
        [Defeito.BatimentoSempreAprova] = (true, [(nameof(SuiteFalsa.A_queda_do_bloqueio_e_percebida), "Bloqueio: o batimento passou depois da queda da conexão do bloqueio.")]),
        [Defeito.PerdaNaLiberacao] = (true, [(nameof(SuiteFalsa.O_bloqueio_e_exclusivo_entre_instancias_e_liberado_explicitamente), "Bloqueio: a liberação voluntária marcou a perda.")]),
        [Defeito.DescarteNaoLibera] = (true, [(nameof(SuiteFalsa.Descartar_o_destino_libera_a_concessao_viva), "Bloqueio: descartar o destino com a concessão viva não liberou o bloqueio.")]),
        [Defeito.LinhasSempreFalsas] = (true, [Linhas("Linhas: loja.itens (com linha) lida sem linha, esperada com.")]),
        [Defeito.LinhasSoDaRaiz] = (true, [Linhas("Linhas: loja.pedidos (particionada com linhas só nas partições) lida sem linha, esperada com.")]),
        [Defeito.LinhasComHerdeiras] = (true, [Linhas("Linhas: loja.contato (mãe com linha só na herdeira) lida com linha, esperada sem.")]),
        [Defeito.LinhasFiltradas] = (true, [Linhas("Linhas: loja.segredos, com a segurança por linha para o dono, foi lida em vez de falhar.")]),
        [Defeito.RecusaComoExcecaoComum] = (true, [Recusa("Recusa: a origem lançou IncognitoException, e não DialetoRecusouException.")]),
        [Defeito.RecusaComAString] = (true, [Recusa("Recusa: a recusa da origem traz o que estava na string de conexão.")]),
        [Defeito.RecusaForaDaFaixa] = (true, [Recusa("Recusa: a origem recusou com um código fora da faixa dos dialetos (INC31xx a INC34xx).")]),
        [Defeito.ConexaoInaceitavelAceita] = (true, [Recusa("Recusa: a origem conectou, e não DialetoRecusouException.")]),
        [Defeito.SuiteAninhada] = (true, [(nameof(SuiteFalsa.A_classe_da_suite_e_selada_e_de_primeiro_nivel), "Suíte: a classe CodeProcess.Incognito.Testes.Motor.Dialetos.SuiteDeConformidadeTestes+SuiteAninhada precisa ser selada e de primeiro nível")]),
        [Defeito.RestauravelSempre] = (true, [Inventario("loja.ficha", "chave estrangeira fk_ficha_contato: desligada sem restauração lida False, esperada True")]),
        [Defeito.EventosOmitidos] = (true, [Inventario("gatilhos de evento", "lidos [], esperados [et_auditoria, et_conformidade]")]),
        [Defeito.DiarioSemConcessao] = (true, [(nameof(SuiteFalsa.O_diario_so_trabalha_com_a_concessao_viva), "Diário: a criação sem a concessão viva passou")]),
        [Defeito.DiarioNaoPersiste] = (true, [(nameof(SuiteFalsa.O_diario_e_criado_e_lido_por_outra_instancia), "Diário: o que a criação deixou no esquema reservado [] não é")]),
        [Defeito.ObjetosDoDiarioAMais] = (true, [(nameof(SuiteFalsa.O_diario_e_criado_e_lido_por_outra_instancia), "incognito.indice_extra (Indice)]")]),
        [Defeito.ExecucaoDupla] = (true, [(nameof(SuiteFalsa.A_execucao_e_registrada_e_encerrada), "Diário: a segunda execução em andamento passou")]),
        [Defeito.RecriaValidada] = (true,
        [
            (nameof(SuiteFalsa.A_chave_removida_volta_no_mesmo_estado), "Diário: a chave loja.vendas.fk_vendas_pendente voltou como"),
            (nameof(SuiteFalsa.A_restauracao_e_idempotente), "Diário: a segunda recriação devolveu nula"),
        ]),
        [Defeito.RecriaSemSituacao] = (true,
        [
            (nameof(SuiteFalsa.A_chave_removida_volta_no_mesmo_estado), "Diário: a recriação da chave loja.vendas.fk_vendas_lojas devolveu nula"),
            (nameof(SuiteFalsa.A_chave_com_orfao_fica_no_diario_e_a_execucao_seguinte_a_adota), "Diário: a recriação da chave com órfão devolveu nula"),
            (nameof(SuiteFalsa.A_restauracao_e_idempotente), "Diário: a primeira recriação devolveu nula"),
        ]),
        [Defeito.TriggersPelaRaiz] = (true, [(nameof(SuiteFalsa.As_triggers_voltam_no_estado_exato), "Diário: as triggers de loja.pedidos voltaram como")]),
        [Defeito.RemocaoSemRegistro] = (true, [(nameof(SuiteFalsa.A_falha_no_meio_nao_deixa_metade), "Diário: a remoção que falhou mudou a chave.")]),
        [Defeito.OrfaoValida] = (true, [(nameof(SuiteFalsa.A_chave_com_orfao_fica_no_diario_e_a_execucao_seguinte_a_adota), "Diário: a chave com órfão validou")]),
        [Defeito.NaoAdota] = (true, [(nameof(SuiteFalsa.A_chave_com_orfao_fica_no_diario_e_a_execucao_seguinte_a_adota), "Diário: a execução seguinte não adotou a chave pendente")]),
        [Defeito.RecriacaoNaoIdempotente] = (true, [(nameof(SuiteFalsa.A_restauracao_e_idempotente), "Diário: a segunda recriação devolveu nula")]),
        [Defeito.SobrescreveOutraDefinicao] = (true, [(nameof(SuiteFalsa.A_chave_com_outra_definicao_trava_so_a_sua_entrada), "Diário: a recriação sobre uma chave de outra definição passou")]),
        [Defeito.AdulteracaoAceita] = (true, [(nameof(SuiteFalsa.O_diario_adulterado_e_recusado_sem_executar), "Diário: a recriação com o diário adulterado (DefinicaoComOutraAcao) passou")]),
        [Defeito.SuiteAberta] = (true, [(nameof(SuiteFalsa.A_classe_da_suite_e_selada_e_de_primeiro_nivel), "Suíte: a classe CodeProcess.Incognito.Testes.Motor.Dialetos.SuiteAberta precisa ser selada e de primeiro nível")]),
        [Defeito.ConsistenciaTrocada] = (true,
        [
            (nameof(SuiteFalsa.A_sessao_le_o_mesmo_instante_em_todos_os_leitores), "Sessão: consistência obtida PorTabela, declarada Instantaneo."),
            (nameof(SuiteFalsa.A_sessao_do_destino_le_o_mesmo_instante), "Sessão: no destino, consistência obtida PorTabela, declarada Instantaneo."),
            (nameof(SuiteFalsa.O_modo_exigir_abre_no_instante_unico_ou_e_recusado), "Sessão: o modo exigir abriu com a consistência PorTabela."),
        ]),
        [Defeito.ExigirRecusado] = (true, [(nameof(SuiteFalsa.O_modo_exigir_abre_no_instante_unico_ou_e_recusado), "Sessão: o modo exigir foi recusado num banco de instante único (DialetoRecusouException).")]),
        [Defeito.LeitorForaDoInstante] = (true,
        [
            (nameof(SuiteFalsa.A_sessao_le_o_mesmo_instante_em_todos_os_leitores), "Sessão: o leitor 0 viu a linha confirmada depois da abertura"),
            (nameof(SuiteFalsa.A_sessao_do_destino_le_o_mesmo_instante), "Sessão: no destino, o leitor 0 viu a linha confirmada depois da abertura"),
            (nameof(SuiteFalsa.A_particao_anexada_depois_da_abertura_nunca_entra_na_leitura), "Sessão: a partição anexada depois da abertura entrou na leitura de loja.pedidos."),
        ]),
        [Defeito.EsquemaForaDoInstante] = (true, [(nameof(SuiteFalsa.A_sessao_le_o_mesmo_instante_em_todos_os_leitores), "Sessão: o esquema relido viu a tabela criada depois da abertura.")]),
        [Defeito.EsquemaRelidoDiferente] = (true, [(nameof(SuiteFalsa.O_esquema_relido_na_sessao_e_o_do_dialeto), "Sessão: o esquema relido na sessão difere do lido pelo dialeto")]),
        [Defeito.TravaAusente] = (true,
        [
            (nameof(SuiteFalsa.As_travadas_nunca_sao_lidas_vazias_em_silencio), "Sessão: a tabela travada loja.itens, esvaziada com a sessão viva, foi lida vazia em silêncio."),
            (nameof(SuiteFalsa.As_linhas_da_travada_nunca_sao_lidas_vazias_em_silencio), "Linhas: a tabela travada loja.itens foi esvaziada com a sessão viva, e o banco declara que impede o esvaziamento."),
        ]),
        [Defeito.TravaNaoSolta] = (true, [(nameof(SuiteFalsa.As_travadas_nunca_sao_lidas_vazias_em_silencio), "Sessão: a tabela loja.itens continuou travada depois do descarte da sessão.")]),
        [Defeito.ParticaoAnexadaAceita] = (true,
        [
            (nameof(SuiteFalsa.A_particao_anexada_depois_da_abertura_nunca_entra_na_leitura), "Sessão: a partição anexada depois da abertura entrou na leitura de loja.pedidos."),
            (nameof(SuiteFalsa.A_particao_anexada_depois_da_abertura_nunca_entra_nas_linhas), "Linhas: a partição anexada depois da abertura entrou na leitura de loja.pedidos."),
        ]),
        [Defeito.SessaoFiltrada] = (true, [(nameof(SuiteFalsa.A_leitura_que_falha_nao_filtra_nem_inutiliza_o_leitor), "Sessão: loja.segredos, com a segurança por linha para o login, foi lida em vez de falhar.")]),
        [Defeito.LeitorMortoDepoisDaFalha] = (true,
        [
            (nameof(SuiteFalsa.A_leitura_que_falha_nao_filtra_nem_inutiliza_o_leitor), "Sessão: o leitor não leu depois de uma leitura que falhou (IncognitoException)."),
            (nameof(SuiteFalsa.A_seguranca_por_linha_faz_a_leitura_das_linhas_falhar), "Linhas: o leitor não leu depois de uma leitura das linhas que falhou (IncognitoException)."),
            (nameof(SuiteFalsa.A_coluna_inexistente_e_recusada_e_o_leitor_continua), "Linhas: o leitor não leu depois da recusa da coluna inexistente (IncognitoException)."),
            Extremos("Extremos: o leitor não leu depois da recusa da coluna de texto (IncognitoException)."),
        ]),
        [Defeito.LeitoresNumaConexaoSo] = (true, [(nameof(SuiteFalsa.O_descarte_fecha_as_conexoes_da_sessao), "Sessão: origem: 1 conexões de leitura com a sessão viva, esperadas ao menos 3 (uma por leitor).")]),
        [Defeito.DescarteNaoFecha] = (true, [(nameof(SuiteFalsa.O_descarte_fecha_as_conexoes_da_sessao), "Sessão: origem: o descarte da sessão deixou conexões de leitura abertas.")]),
        [Defeito.DialetoNaoFechaSessao] = (true, [(nameof(SuiteFalsa.O_descarte_fecha_as_conexoes_da_sessao), "Sessão: descartar a origem com a sessão viva deixou conexões de leitura abertas.")]),
        [Defeito.SessaoDerrubadaLe] = (true,
        [
            (nameof(SuiteFalsa.A_sessao_derrubada_falha_e_o_descarte_nao_lanca), "Sessão: o leitor leu depois de a sessão ser derrubada."),
            (nameof(SuiteFalsa.A_sessao_derrubada_nunca_le_nem_termina_a_leitura_em_silencio), "Linhas: o leitor leu 2 linhas de loja.itens depois de a sessão ser derrubada."),
        ]),
        [Defeito.IdadeNula] = (true, [(nameof(SuiteFalsa.A_idade_do_instante_e_lida), "Sessão: a idade do instante lida como nula, num banco que a mede.")]),
        [Defeito.TravadaInexistenteAceita] = (true, [(nameof(SuiteFalsa.A_travada_inexistente_e_recusada), "Sessão: a travada inexistente foi aceita, e não DialetoRecusouException.")]),
        [Defeito.SentinelaNaRecusaDaTravada] = (true, [(nameof(SuiteFalsa.A_travada_inexistente_e_recusada), "Sessão: a recusa da travada inexistente traz um sentinela.")]),
        [Defeito.SessaoSoDaRaiz] = (true,
        [
            (nameof(SuiteFalsa.O_maior_valor_na_sessao_e_lido_como_a_copia_le), "Sessão: loja.pedidos.id lido na sessão nulo, diferente do declarado."),
            Extremos("Extremos: o maior de loja.pedidos.id lido nulo, diferente do declarado."),
        ]),
        [Defeito.LeituraForaDoInstante] = (true,
        [
            (nameof(SuiteFalsa.As_linhas_sao_lidas_no_instante), "Linhas: a leitura de loja.itens viu a linha confirmada depois da abertura."),
            (nameof(SuiteFalsa.A_leitura_interrompida_volta_logo_e_deixa_o_leitor_no_instante), "Linhas: depois da leitura interrompida, loja.itens foi lida fora do instante da sessão."),
            (nameof(SuiteFalsa.A_particao_anexada_depois_da_abertura_nunca_entra_nas_linhas), "Linhas: a partição anexada depois da abertura entrou na leitura de loja.pedidos."),
            (nameof(SuiteFalsa.A_tabela_esvaziada_fora_das_travadas_nunca_e_lida_vazia_em_silencio), "Linhas: loja.itens, esvaziada fora das travadas depois da abertura, foi lida vazia em silêncio."),
        ]),
        // A gravação lê a origem e o destino pela sessão: os defeitos da leitura que trocam valores ou linhas derrubam também
        // os fatos da gravação que os usam.
        [Defeito.LeituraSoDaRaiz] = (true,
        [
            (nameof(SuiteFalsa.As_linhas_sao_as_que_a_copia_le), "Linhas: loja.pedidos lida com 0 linhas, esperadas 2, ou com outros valores."),
            (nameof(SuiteFalsa.A_particionada_e_gravada_com_as_particoes_e_a_mae_sem_as_herdeiras), "Gravação: loja.pedidos gravada ficou com 0 linhas no destino, esperadas 2"),
            (nameof(SuiteFalsa.Duas_gravacoes_em_paralelo_gravam_cada_uma_a_sua_tabela), "Gravação: com outra gravação em paralelo, loja.pedidos ficou com 0 linhas, esperadas 2"),
        ]),
        [Defeito.LeituraComHerdeiras] = (true,
        [
            (nameof(SuiteFalsa.As_linhas_sao_as_que_a_copia_le), "Linhas: loja.pessoa lida com 2 linhas, esperadas 1, ou com outros valores."),
            (nameof(SuiteFalsa.A_particionada_e_gravada_com_as_particoes_e_a_mae_sem_as_herdeiras), "Gravação: loja.pessoa gravada ficou com 2 linhas no destino, esperadas 1"),
        ]),
        [Defeito.LeituraComValorTrocado] = (true,
        [
            (nameof(SuiteFalsa.As_convertidas_chegam_na_forma_canonica), "Linhas: loja.tipos.texto (Texto) na linha de chave 3 lida com outro valor"),
            (nameof(SuiteFalsa.A_gravacao_substitui_o_conteudo_da_tabela), "Gravação: depois da gravação 1, loja.tipos.texto não ficou com o valor escrito em toda linha."),
            (nameof(SuiteFalsa.Os_valores_escritos_chegam_na_forma_canonica), "Gravação: loja.tipos.texto (Texto) escrita na linha de chave 3 foi lida no destino com outro valor."),
            (nameof(SuiteFalsa.Duas_gravacoes_em_paralelo_gravam_cada_uma_a_sua_tabela), "Gravação: com outra gravação em paralelo, loja.tipos ficou com 3 linhas, esperadas as 3 da origem com o valor escrito."),
        ]),
        [Defeito.LeituraComNuloComoValor] = (true,
        [
            (nameof(SuiteFalsa.As_convertidas_chegam_na_forma_canonica), "Linhas: loja.tipos.pequeno (Inteiro) na linha de chave 4 lida com outro valor, esperada nula."),
            (nameof(SuiteFalsa.As_convertidas_sao_lidas_pela_posicao_no_pedido), "Linhas: com as convertidas fora de ordem e colunas opacas no meio, a linha de chave 4 de loja.tipos lida 1 vezes, ou com outro valor em pequeno."),
            (nameof(SuiteFalsa.Os_valores_escritos_chegam_na_forma_canonica), "Gravação: loja.tipos.pequeno (Inteiro) escrita na linha de chave 3 foi lida no destino com outro valor."),
            (nameof(SuiteFalsa.Escrever_o_valor_lido_devolve_a_tabela_igual), "Gravação: loja.tipos, com cada valor lido escrito de volta, não chegou como veio da origem (3 linhas, 3 na origem)."),
        ]),
        [Defeito.LeituraComSemFormaComoValor] = (true,
        [
            (nameof(SuiteFalsa.O_valor_sem_forma_canonica_e_apontado_sem_lancar), "Linhas: loja.tipos.dia na linha de chave 5, sem representação na forma canônica, foi lida como um valor."),
            (nameof(SuiteFalsa.Escrever_o_valor_lido_devolve_a_tabela_igual), "Gravação: loja.tipos, com cada valor lido escrito de volta, não chegou como veio da origem (3 linhas, 3 na origem)."),
        ]),
        [Defeito.LeitorMortoDepoisDaInterrupcao] = (true, [(nameof(SuiteFalsa.A_leitura_interrompida_volta_logo_e_deixa_o_leitor_no_instante), "Linhas: o leitor não leu depois de uma leitura interrompida (IncognitoException).")]),
        [Defeito.LeituraFiltrada] = (true, [(nameof(SuiteFalsa.A_seguranca_por_linha_faz_a_leitura_das_linhas_falhar), "Linhas: loja.segredos, com a segurança por linha para o login, foi lida (0 linhas) em vez de falhar.")]),
        [Defeito.SentinelaNaFalhaDaLeitura] = (true, [(nameof(SuiteFalsa.A_seguranca_por_linha_faz_a_leitura_das_linhas_falhar), "Linhas: a falha da segurança por linha de loja.segredos traz um sentinela.")]),
        [Defeito.LeituraSemGuarda] = (true, [(nameof(SuiteFalsa.A_tabela_esvaziada_fora_das_travadas_nunca_e_lida_vazia_em_silencio), "Linhas: loja.itens, esvaziada fora das travadas depois da abertura, foi lida vazia em silêncio.")]),
        [Defeito.LoteJanela] = (true, [(nameof(SuiteFalsa.O_lote_vale_depois_da_leitura_seguinte_e_dos_descartes), "Linhas: o primeiro lote de loja.longa mudou depois da leitura dos seguintes.")]),
        [Defeito.LeiturasComEstadoComum] = (true, [(nameof(SuiteFalsa.Duas_leituras_vivas_alternadas_leem_cada_uma_as_suas_linhas), "Linhas: com duas leituras vivas alternadas, a do leitor 0 trouxe 5 de 9 linhas de loja.longa, ou outros valores.")]),
        [Defeito.SemFormaLanca] = (true,
        [
            (nameof(SuiteFalsa.O_valor_sem_forma_canonica_e_apontado_sem_lancar), "Linhas: a leitura de loja.tipos lançou InvalidOperationException num valor sem representação na forma canônica."),
            (nameof(SuiteFalsa.Os_valores_escritos_chegam_na_forma_canonica), "Gravação: a leitura de loja.tipos gravada no destino falhou (InvalidOperationException)."),
            (nameof(SuiteFalsa.Escrever_o_valor_lido_devolve_a_tabela_igual), "Gravação: a cópia de loja.tipos falhou (InvalidOperationException)."),
        ]),
        [Defeito.ConvertidaPelaPosicao] = (true,
        [
            (nameof(SuiteFalsa.As_convertidas_sao_lidas_pela_posicao_no_pedido), "Linhas: com as convertidas fora de ordem e colunas opacas no meio, a linha de chave 3 de loja.tipos lida 0 vezes, ou com outro valor em pequeno."),
            (nameof(SuiteFalsa.Escrever_o_valor_lido_devolve_a_tabela_igual), "Gravação: a cópia de loja.tipos falhou (InvalidOperationException)."),
        ]),
        [Defeito.LeituraDerrubadaTermina] = (true, [(nameof(SuiteFalsa.A_sessao_derrubada_nunca_le_nem_termina_a_leitura_em_silencio), "Linhas: a leitura de loja.longa, com a sessão derrubada no meio, terminou em silêncio com 2 de 9 linhas.")]),
        [Defeito.DescarteDaLeituraDemora] = (true, [(nameof(SuiteFalsa.A_leitura_interrompida_volta_logo_e_deixa_o_leitor_no_instante), "Linhas: a leitura de loja.longa descartada no meio levou")]),
        [Defeito.ColunaInexistenteLida] = (true, [(nameof(SuiteFalsa.A_coluna_inexistente_e_recusada_e_o_leitor_continua), "Linhas: a coluna inexistente de loja.itens foi lida.")]),
        [Defeito.LeituraDecimalSemEscala] = (true,
        [
            (nameof(SuiteFalsa.As_convertidas_chegam_na_forma_canonica), "Linhas: loja.tipos.valor (Decimal) na linha de chave 3 lida com outro valor, esperada com o valor declarado."),
            (nameof(SuiteFalsa.Os_valores_escritos_chegam_na_forma_canonica), "Gravação: loja.tipos.valor (Decimal) escrita na linha de chave 4 foi lida no destino com outro valor."),
            (nameof(SuiteFalsa.Escrever_o_valor_lido_devolve_a_tabela_igual), "Gravação: loja.tipos, com cada valor lido escrito de volta, não chegou como veio da origem (3 linhas, 3 na origem)."),
        ]),
        [Defeito.GravacaoNaoEsvazia] = (true,
        [
            (nameof(SuiteFalsa.A_gravacao_substitui_o_conteudo_da_tabela), "Gravação: depois da gravação 1, loja.tipos ficou com 6 linhas, esperadas as 3 da origem, uma vez cada."),
            (nameof(SuiteFalsa.Os_valores_escritos_chegam_na_forma_canonica), "Gravação: a linha de chave 3 de loja.tipos ficou 2 vezes no destino."),
            (nameof(SuiteFalsa.A_particionada_e_gravada_com_as_particoes_e_a_mae_sem_as_herdeiras), "Gravação: loja.pedidos gravada de novo ficou com 4 linhas no destino, esperadas 2"),
            (nameof(SuiteFalsa.Duas_gravacoes_em_paralelo_gravam_cada_uma_a_sua_tabela), "Gravação: com outra gravação em paralelo, loja.tipos ficou com 6 linhas, esperadas as 3 da origem com o valor escrito."),
        ]),
        [Defeito.GravacaoTrocaOpaco] = (true,
        [
            (nameof(SuiteFalsa.As_colunas_nao_escritas_e_as_mantidas_chegam_como_vieram), "Gravação: loja.tipos gravada só com a chave convertida não chegou como veio da origem (3 linhas, 3 na origem)."),
            (nameof(SuiteFalsa.Escrever_o_valor_lido_devolve_a_tabela_igual), "Gravação: loja.tipos, com cada valor lido escrito de volta, não chegou como veio da origem (3 linhas, 3 na origem)."),
        ]),
        [Defeito.GravacaoIgnoraEscrita] = (true,
        [
            (nameof(SuiteFalsa.A_gravacao_substitui_o_conteudo_da_tabela), "Gravação: depois da gravação 1, loja.tipos.texto não ficou com o valor escrito em toda linha."),
            (nameof(SuiteFalsa.Os_valores_escritos_chegam_na_forma_canonica), "Gravação: loja.tipos.pequeno (Inteiro) escrita na linha de chave 3 foi lida no destino com outro valor."),
            (nameof(SuiteFalsa.A_violacao_de_uma_restricao_do_destino_nunca_traz_o_valor), "Gravação: duas linhas com o mesmo valor em loja.tipos.texto, que é única, foram gravadas."),
            (nameof(SuiteFalsa.Duas_gravacoes_em_paralelo_gravam_cada_uma_a_sua_tabela), "Gravação: com outra gravação em paralelo, loja.tipos ficou com 3 linhas, esperadas as 3 da origem com o valor escrito."),
        ]),
        [Defeito.DescarteDaGravacaoConfirma] = (true,
        [
            (nameof(SuiteFalsa.A_gravacao_desfeita_volta_logo_e_deixa_a_tabela_como_estava), "Gravação: depois da gravação desfeita sem a conclusão, loja.tipos não ficou como estava."),
            (nameof(SuiteFalsa.O_lote_de_outro_dialeto_e_recusado_sem_gravar), "Gravação: depois da recusa do lote de outro dialeto, loja.tipos não ficou como estava."),
            (nameof(SuiteFalsa.A_violacao_de_uma_restricao_do_destino_nunca_traz_o_valor), "Gravação: depois da gravação que falhou, loja.tipos não ficou como estava."),
            (nameof(SuiteFalsa.A_gravacao_cancelada_no_meio_volta_logo_e_deixa_a_tabela_como_estava), "Gravação: a gravação de loja.longa cancelada no meio não deixou a tabela como estava"),
        ]),
        [Defeito.DescarteDaGravacaoDemora] = (true,
        [
            (nameof(SuiteFalsa.A_gravacao_desfeita_volta_logo_e_deixa_a_tabela_como_estava), "Gravação: a gravação de loja.tipos desfeita no meio levou"),
            (nameof(SuiteFalsa.A_gravacao_cancelada_no_meio_volta_logo_e_deixa_a_tabela_como_estava), "Gravação: a gravação de loja.longa cancelada no meio levou"),
        ]),
        [Defeito.LoteDeForaAceito] = (true, [(nameof(SuiteFalsa.O_lote_de_outro_dialeto_e_recusado_sem_gravar), "Gravação: um lote de outro dialeto foi gravado em loja.tipos.")]),
        [Defeito.ConexaoDaGravacaoAberta] = (true, [(nameof(SuiteFalsa.Cada_gravacao_usa_uma_conexao_propria_fechada_no_fim), "Gravação: a gravação concluída ou desfeita deixou a conexão dela aberta.")]),
        [Defeito.GravacaoSoDaRaiz] = (true, [(nameof(SuiteFalsa.A_particionada_e_gravada_com_as_particoes_e_a_mae_sem_as_herdeiras), "Gravação: loja.pedidos esvaziada ficou com 2 linhas no destino, esperadas 0")]),
        [Defeito.GravacaoComHerdeiras] = (true, [(nameof(SuiteFalsa.A_particionada_e_gravada_com_as_particoes_e_a_mae_sem_as_herdeiras), "Gravação: com loja.pessoa esvaziada, a herdeira loja.funcionario mudou no destino.")]),
        [Defeito.TabelaSeguradaIgnorada] = (true, [(nameof(SuiteFalsa.A_tabela_segurada_por_outra_sessao_falha_no_tempo), "Gravação: a gravação de loja.tipos, segurada por outra sessão, não falhou.")]),
        [Defeito.SentinelaNaViolacao] = (true, [(nameof(SuiteFalsa.A_violacao_de_uma_restricao_do_destino_nunca_traz_o_valor), "Gravação: a violação da unicidade de loja.tipos.texto traz o valor gravado.")]),
        // A gravação, mais. O GravacaoNaoAtomica é a variante do banco que não grava a tabela numa transação só: certo, não
        // derruba nada; a conferência sem a atomicidade é provada pelo GravacaoNaoAtomicaInventa.
        [Defeito.EscritaPelaPosicao] = (true, [(nameof(SuiteFalsa.Escrever_o_valor_lido_devolve_a_tabela_igual), "Gravação: loja.tipos, com cada valor lido escrito de volta, não chegou como veio da origem (3 linhas, 3 na origem).")]),
        [Defeito.TrocaOpacoNaLinhaEscrita] = (true,
        [
            (nameof(SuiteFalsa.As_colunas_nao_escritas_e_as_mantidas_chegam_como_vieram), "Gravação: loja.tipos gravada só com a chave convertida não chegou como veio da origem (3 linhas, 3 na origem)."),
            (nameof(SuiteFalsa.Escrever_o_valor_lido_devolve_a_tabela_igual), "Gravação: loja.tipos, com cada valor lido escrito de volta, não chegou como veio da origem (3 linhas, 3 na origem)."),
        ]),
        [Defeito.EsvaziamentoNaoEsvazia] = (true,
        [
            (nameof(SuiteFalsa.As_colunas_nao_escritas_e_as_mantidas_chegam_como_vieram), "Gravação: loja.tipos esvaziada ficou com 3 linhas no destino."),
            (nameof(SuiteFalsa.Escrever_o_valor_lido_devolve_a_tabela_igual), "Gravação: loja.tipos esvaziada ficou com 3 linhas no destino."),
            (nameof(SuiteFalsa.A_particionada_e_gravada_com_as_particoes_e_a_mae_sem_as_herdeiras), "Gravação: loja.pessoa esvaziada ficou com 1 linhas no destino, esperadas 0"),
        ]),
        [Defeito.GravacaoSemConexaoPropria] = (true, [(nameof(SuiteFalsa.Cada_gravacao_usa_uma_conexao_propria_fechada_no_fim), "Gravação: 0 conexões da gravação com duas gravações vivas, esperada uma por gravação.")]),
        [Defeito.EsvaziamentoDeixaConexao] = (true, [(nameof(SuiteFalsa.Cada_gravacao_usa_uma_conexao_propria_fechada_no_fim), "Gravação: o esvaziamento deixou a conexão dele aberta.")]),
        [Defeito.DescarteDoDestinoDeixaGravacao] = (true, [(nameof(SuiteFalsa.Cada_gravacao_usa_uma_conexao_propria_fechada_no_fim), "Gravação: descartar o destino com a gravação viva deixou a conexão dela aberta.")]),
        [Defeito.TabelaSeguradaDemora] = (true, [(nameof(SuiteFalsa.A_tabela_segurada_por_outra_sessao_falha_no_tempo), "Gravação: a gravação de loja.tipos, segurada por outra sessão, levou")]),
        [Defeito.TabelaSeguradaSemCodigo] = (true, [(nameof(SuiteFalsa.A_tabela_segurada_por_outra_sessao_falha_no_tempo), "Gravação: a falha com loja.tipos segurada (a gravação) saiu como InvalidOperationException, sem um código da faixa dos dialetos.")]),
        [Defeito.ViolacaoComValorNoData] = (true, [(nameof(SuiteFalsa.A_violacao_de_uma_restricao_do_destino_nunca_traz_o_valor), "Gravação: a violação da unicidade de loja.tipos.texto traz o valor gravado.")]),
        [Defeito.GravacoesComEstadoComum] = (true,
        [
            (nameof(SuiteFalsa.A_gravacao_substitui_o_conteudo_da_tabela), "Gravação: a cópia de loja.tipos falhou (IncognitoException)."),
            (nameof(SuiteFalsa.As_colunas_nao_escritas_e_as_mantidas_chegam_como_vieram), "Gravação: a cópia de loja.tipos falhou (IncognitoException)."),
            (nameof(SuiteFalsa.A_particionada_e_gravada_com_as_particoes_e_a_mae_sem_as_herdeiras), "Gravação: loja.pedidos gravada de novo ficou com 4 linhas no destino, esperadas 2"),
            (nameof(SuiteFalsa.Duas_gravacoes_em_paralelo_gravam_cada_uma_a_sua_tabela), "Gravação: com outra gravação em paralelo, loja.pedidos ficou com 5 linhas, esperadas 2"),
        ]),
        [Defeito.LoteDeForaComOutraExcecao] = (true, [(nameof(SuiteFalsa.O_lote_de_outro_dialeto_e_recusado_sem_gravar), "Gravação: o lote de outro dialeto foi recusado com NotSupportedException, e não InvalidOperationException.")]),
        [Defeito.GravacaoIgnoraCancelamento] = (true, [(nameof(SuiteFalsa.A_gravacao_cancelada_no_meio_volta_logo_e_deixa_a_tabela_como_estava), "Gravação: a gravação de loja.longa cancelada no meio levou")]),
        [Defeito.GravacaoNaoAtomica] = (true, []),
        [Defeito.GravacaoNaoAtomicaInventa] = (true,
        [
            (nameof(SuiteFalsa.A_gravacao_cancelada_no_meio_volta_logo_e_deixa_a_tabela_como_estava), "Gravação: a leitura de loja.longa no destino falhou (InvalidOperationException)."),
            (nameof(SuiteFalsa.A_gravacao_desfeita_volta_logo_e_deixa_a_tabela_como_estava), "Gravação: depois da gravação desfeita sem a conclusão, loja.tipos ficou com linhas que não estavam nem foram gravadas."),
            (nameof(SuiteFalsa.A_violacao_de_uma_restricao_do_destino_nunca_traz_o_valor), "Gravação: depois da gravação que falhou, loja.tipos ficou com linhas que não estavam nem foram gravadas."),
            (nameof(SuiteFalsa.O_lote_de_outro_dialeto_e_recusado_sem_gravar), "Gravação: depois da recusa do lote de outro dialeto, loja.tipos ficou com linhas que não estavam nem foram gravadas."),
        ]),
    };

    public static TheoryData<Defeito> Defeitos => [.. _mapa.Keys];

    /// <summary>Os defeitos que derrubam o teste da suíte, para o motor conferir o mesmo veredito.</summary>
    internal static IEnumerable<Defeito> DefeitosQueCitam(string teste) =>
        _mapa.Where(par => par.Value.Falhas.Any(falha => falha.Teste == teste)).Select(par => par.Key);

    /// <summary>A variante do banco falso (completo ou sem os recursos opcionais) em que o defeito é provado.</summary>
    internal static bool Variante(Defeito defeito) => _mapa[defeito].Completo;

    [Fact]
    public void A_suite_so_tem_fatos_sem_parametros_nem_pulo_e_todos_na_categoria_de_banco()
    {
        var metodos = typeof(ConformidadeDialetoTestes<>).GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(metodo => metodo.GetCustomAttributes().Any(atributo => atributo is IFactAttribute or ITraitAttribute or IDataAttribute))
            .ToArray();

        Assert.NotEmpty(metodos);
        Assert.All(metodos, metodo =>
        {
            var fato = Assert.IsType<FactAttribute>(Assert.Single(metodo.GetCustomAttributes().OfType<IFactAttribute>()), exactMatch: true);
            Assert.True(fato.Skip is null && fato.SkipWhen is null && fato.SkipUnless is null && !fato.Explicit && fato.Timeout == 0, $"{metodo.Name} pula, é explícito ou tem tempo-limite.");
            Assert.True(metodo.IsPublic && !metodo.IsStatic && metodo.GetParameters().Length == 0, $"{metodo.Name} não é um fato público sem parâmetros.");
            Assert.True(metodo.ReturnType == typeof(void) || metodo.ReturnType == typeof(Task), $"{metodo.Name} devolve {metodo.ReturnType.Name}.");
            Assert.Contains(
                metodo.GetCustomAttributes<TraitAttribute>(),
                trait => trait.Name == CategoriaDaSuite.Nome && trait.Value == CategoriaDaSuite.Valor);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task O_dialeto_falso_certo_passa_em_todos_os_testes(bool completo)
    {
        var falhas = await RodarAsync(new FixtureFalsa(completo, Defeito.Nenhum));

        Assert.True(falhas.Count == 0, string.Join("\n", falhas.Select(falha => $"{falha.Key}: {falha.Value.Message}")));
    }

    [Theory]
    [MemberData(nameof(Defeitos))]
    public async Task Cada_defeito_derruba_exatamente_os_testes_dele_por_assercao(Defeito defeito)
    {
        var (completo, esperadas) = _mapa[defeito];

        Func<FixtureFalsa, ConformidadeDialetoTestes<FixtureFalsa>>? criar = defeito switch
        {
            Defeito.SuiteAninhada => fixture => new SuiteAninhada(fixture),
            Defeito.SuiteAberta => fixture => new SuiteAberta(fixture),
            _ => null,
        };
        var falhas = await RodarAsync(new FixtureFalsa(completo, defeito), criar);

        Assert.Equal(esperadas.Select(falha => falha.Teste).Order(StringComparer.Ordinal), falhas.Keys.Order(StringComparer.Ordinal));
        Assert.All(esperadas, esperada =>
        {
            var excecao = falhas[esperada.Teste];
            Assert.True(excecao is IAssertionException, $"{esperada.Teste} falhou por {excecao.GetType().Name}, não por asserção.");
            Assert.True(excecao.Message.Contains(esperada.Trecho, StringComparison.Ordinal), $"{esperada.Teste} falhou com outra mensagem: {excecao.Message}");
        });
    }

    [Fact]
    public void Todo_teste_da_suite_e_derrubado_por_algum_defeito_e_todo_defeito_esta_no_mapa()
    {
        Assert.Equal(Fatos().Order(StringComparer.Ordinal), _mapa.Values.SelectMany(valor => valor.Falhas.Select(falha => falha.Teste)).Distinct().Order(StringComparer.Ordinal));
        Assert.Equal(Enum.GetValues<Defeito>().Where(defeito => defeito != Defeito.Nenhum).Order(), _mapa.Keys.Order());
    }

    // Roda cada fato da suíte com o ciclo de vida do xUnit (construtor, InitializeAsync, fato, DisposeAsync) e junta as
    // falhas por nome do teste.
    internal static async Task<Dictionary<string, Exception>> RodarAsync(FixtureFalsa fixture, Func<FixtureFalsa, ConformidadeDialetoTestes<FixtureFalsa>>? criar = null)
    {
        var falhas = new Dictionary<string, Exception>(StringComparer.Ordinal);
        foreach (var fato in Fatos())
        {
            var suite = criar?.Invoke(fixture) ?? new SuiteFalsa(fixture);
            await suite.InitializeAsync();
            try
            {
                if (suite.GetType().GetMethod(fato)!.Invoke(suite, null) is Task tarefa)
                {
                    await tarefa;
                }
            }
            catch (TargetInvocationException excecao)
            {
                falhas.Add(fato, excecao.InnerException!);
            }
            catch (Exception excecao)
            {
                falhas.Add(fato, excecao);
            }
            finally
            {
                await suite.DisposeAsync();
            }
        }

        return falhas;
    }

    private static string[] Fatos() =>
    [
        .. typeof(ConformidadeDialetoTestes<>).GetMethods()
            .Where(metodo => metodo.GetCustomAttribute<FactAttribute>() is not null)
            .Select(metodo => metodo.Name),
    ];

    private static (string Teste, string Trecho) Consistencia(string trecho) => (nameof(SuiteFalsa.O_esquema_lido_e_consistente), trecho);

    private static (string Teste, string Trecho) Acesso(string trecho) => (nameof(SuiteFalsa.O_acesso_e_lido_em_cada_lado), trecho);

    private static (string Teste, string Trecho) Transporte(string trecho) => (nameof(SuiteFalsa.A_identidade_informa_o_transporte), trecho);

    private static (string Teste, string Trecho) MaiorValor(string trecho) => (nameof(SuiteFalsa.O_maior_valor_e_lido_como_a_copia_le), trecho);

    private static (string Teste, string Trecho) UltimosValores(string trecho) => (nameof(SuiteFalsa.Os_ultimos_valores_da_origem_sao_lidos_com_a_chamada), trecho);

    private static (string Teste, string Trecho) Extremos(string trecho) => (nameof(SuiteFalsa.Os_extremos_sao_lidos_como_a_copia_le), trecho);

    private static (string Teste, string Trecho) Linhas(string trecho) => (nameof(SuiteFalsa.A_existencia_de_linhas_e_lida_como_a_copia_le), trecho);

    private static (string Teste, string Trecho) Recusa(string trecho) => (nameof(SuiteFalsa.A_conexao_inaceitavel_e_recusada_pelo_tipo_da_recusa), trecho);

    // O inventário falha nos dois lados; o trecho confere o da origem.
    private static (string Teste, string Trecho) Inventario(string objeto, string trecho) =>
        (nameof(SuiteFalsa.O_esquema_e_lido_sem_perdas), $"origem: {objeto}: {trecho}");

    // Uma suíte aninhada, que o fato da classe da suíte recusa.
    internal sealed class SuiteAninhada(FixtureFalsa fixture) : ConformidadeDialetoTestes<FixtureFalsa>(fixture);
}

// Interna: o xUnit só descobre classes públicas, então os fatos herdados não rodam sozinhos aqui.
internal sealed class SuiteFalsa(FixtureFalsa fixture) : ConformidadeDialetoTestes<FixtureFalsa>(fixture);

// Uma suíte aberta, com uma derivada que rodaria os fatos de novo: o fato da classe da suíte a recusa.
internal class SuiteAberta(FixtureFalsa fixture) : ConformidadeDialetoTestes<FixtureFalsa>(fixture);

internal sealed class SuiteDerivadaDaAberta(FixtureFalsa fixture) : SuiteAberta(fixture);
