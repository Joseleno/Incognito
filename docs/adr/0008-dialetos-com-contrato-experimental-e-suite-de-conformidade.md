# ADR 0008 — Dialetos em pacotes separados, com contrato experimental e suíte de conformidade

- Status: aceito
- Data: 2026-10-18
- Relacionados: [ADR 0011](0011-nucleo-sem-dependencias.md) (dialetos isolados, cada um com o próprio driver), [ADR 0017](0017-contratos-de-extensao-e-tipos-do-modelo.md) (contratos de extensão como classes abstratas)

## Contexto

O Incognito copia bases PostgreSQL e SQL Server, e outros bancos (MySQL, MariaDB, Oracle) ficam abertos a
contribuição. Cada banco tem catálogo, carga em lote, leitura consistente, bloqueio e restrições próprios; o motor
precisa do mesmo comportamento de todos eles. O ADR 0011 já separou os dialetos em pacotes, cada um com o próprio
driver, sem que um referencie o outro.

Faltava decidir três coisas: a forma do contrato que o motor usa para falar com um banco, como provar que um
dialeto o cumpre e o que acontece com o contrato até a `1.0.0`, quando o primeiro dialeto ainda nem existe e o segundo
só chega depois.

Os bancos não têm os mesmos recursos: partição é tabela no PostgreSQL e esquema de partição no SQL Server; herança e
large objects só existem no PostgreSQL; tabela temporal com histórico, máscara dinâmica e CDC só no SQL Server. Uma
suíte que pulasse o que um banco não tem esconderia justamente o leitor que inventa um recurso.

## Decisão

1. **Contrato no motor, experimental até a `1.0`.** O contrato fica no namespace `CodeProcess.Incognito.Dialetos` do
   pacote `CodeProcess.Incognito.Motor`, com todos os tipos públicos marcados `[Experimental("INCX001")]`. Quem
   implementa ou consome o contrato suprime o `INCX001` no próprio projeto, nunca num arquivo de configuração geral.
   Nenhum tipo estável do motor expõe tipo do contrato.
2. **Classes abstratas, como todo contrato de extensão (ADR 0017).** O ponto de entrada é o `ProvedorDialeto` (o nome
   usado na configuração e a conexão); a origem e o destino são tipos separados (`DialetoOrigem` e `DialetoDestino`),
   para o uso errado ser erro de compilação, sobre uma base comum (`DialetoBanco`: esquema, identidade e sintaxe). O
   descarte é um método-modelo (`DisposeAsync` chama `DisposeAsyncCore` uma vez só).
3. **O contrato cresce com cada parte implementada.** Entra agora o que a suíte já confere: a leitura do esquema (com o
   modelo do esquema), a identidade do banco e a citação de nomes. Bloqueio, marcador, diário, restrições, leitura dos
   dados e gravação entram com a tarefa que os implementa, junto com os testes da suíte que os provam. A leitura do
   esquema devolve tabelas, sequences e objetos residuais em ordem ordinal de esquema e nome, para o plano e o relatório
   saírem iguais entre leituras.
4. **A string de conexão é um `SegredoConexao`.** O `ToString` nunca a mostra, o depurador não a mostra na exibição
   padrão, e `Revelar` é o único ponto de leitura, para o dialeto entregá-la ao driver. Quando o motor passar a chamar
   os dialetos, uma exceção de dialeto que não seja `IncognitoException` será tratada como falha sem mensagem: as do
   driver podem trazer a string de conexão ou valores.
5. **Uma conexão de controle por banco.** O dialeto abre na conexão uma conexão de controle (metadados e, quando
   entrarem no contrato, bloqueio e diário) e não usa as partes de metadados em paralelo; as operações sobre dados,
   quando entrarem no contrato, abrirão as próprias conexões.
6. **Suíte de conformidade herdada, para os dialetos do repositório.** A suíte é a classe abstrata
   `ConformidadeDialetoTestes<TFixture>`, numa biblioteca de testes sem testes próprios e que não vira pacote; cada
   dialeto do repositório a herda numa classe concreta vazia do próprio projeto de testes e passa em tudo, sem teste
   pulado. Publicar a suíte para dialetos de fora é decisão futura.
7. **Catálogo de casos declarado pela fixture.** O que o esquema de conformidade tem é declarado pela fixture de cada
   dialeto (`EsquemaDeConformidade`), caso a caso: o recurso existe (com o que se espera ler) ou não existe (com o
   motivo). Inexistente é conferido: a suíte exige que o leitor não invente o recurso. Todo caso é obrigatório, então
   um caso novo obriga todo dialeto a declará-lo. Além dos casos, a suíte exige o esquema lido consistente (pai e
   histórico existentes, chave estrangeira balanceada e com colunas que existem, nomes sem repetição, tipo canônico só
   em coluna suportada), a mesma checagem que o motor fará ao receber o esquema.
8. **A suíte é provada contra um dialeto falso em todo pull request.** Os testes do motor rodam a suíte por reflexão
   contra um dialeto em memória: o falso certo passa em tudo, e cada defeito injetado derruba exatamente os testes que
   precisam pegá-lo, por asserção e com a mensagem do defeito. A suíte só tem fatos sem parâmetros, sem pulo nem
   execução explícita, na categoria de testes de banco.

## Alternativas consideradas

| Alternativa | Por que não |
| --- | --- |
| Interfaces (`IDialetoBanco`) | Contraria o ADR 0017: um membro novo quebra quem implementa, e cada dialeto reescreveria o descarte |
| Um tipo só para origem e destino, com as partes de destino lançando exceção na origem | O erro só aparece na execução, e um dialeto de fora fica com metade das partes lançando exceção |
| Declarar agora todas as partes, com os membros que a especificação já descreve | O modelo que cada parte precisa (permissões, semântica de colação, estados das restrições) só se conhece ao implementá-la; o contrato ficaria adivinhado e seria reescrito |
| Uma descrição neutra única do esquema de teste | Partição, herança, temporal, segurança por linha e máscara não se representam igual nos dois bancos; viraria um pulo por banco |
| Provar a suíte com um projeto de testes do falso fora do CI | A prova deixaria de rodar em todo pull request |
| Publicar a suíte como pacote já na `1.0.0` | Ainda não há dialeto de fora; o pacote viraria contrato antes de a suíte se estabilizar com o segundo dialeto |
| Contrato sem ordem na leitura do esquema | Cada consumidor ordenaria por conta própria, e um banco sem `ORDER BY` daria plano e relatório diferentes entre execuções |
| `string` para a conexão | O segredo apareceria em qualquer `ToString`, interpolação ou depurador |

## Consequências

- Um dialeto do repositório implementa as classes abstratas e herda a suíte; a fixture dele declara o que o banco tem.
  Um dialeto de fora implementa o mesmo contrato, mas ainda não tem a suíte como pacote.
- Quem consome o contrato antes da `1.0` aceita acompanhar as mudanças (`INCX001`).
- Cada tarefa que acrescenta uma parte ao contrato acrescenta também os testes da suíte e os defeitos do falso que os
  provam.
- O falso e o mapa de defeitos viram manutenção: um teste novo na suíte sem defeito que o derrube quebra o mapa.
- O congelamento da API (antes da `1.0.0`) decide se o contrato sai de experimental.

## Evidência e verificação

- `SuiteDeConformidadeTestes` (nos testes do motor): o falso certo passa em tudo, nas variantes com e sem os recursos
  opcionais; cada defeito derruba exatamente os testes dele, por asserção; todo teste da suíte é derrubado por algum
  defeito; a suíte só tem fatos sem parâmetros, sem pulo, na categoria de banco.
- `RegrasDeArquiteturaTestes.O_contrato_de_dialeto_e_experimental_e_so_tem_classes_seladas_ou_abstratas` e
  `Nenhum_tipo_estavel_do_motor_expoe_o_contrato_de_dialeto`.
- `ProjetosDeTesteTestes.A_suite_de_conformidade_e_biblioteca_com_classes_de_teste_abstratas`,
  `O_INCX001_so_e_suprimido_nos_projetos_que_consomem_o_contrato_de_dialeto` e
  `So_os_dialetos_usam_a_suite_de_conformidade` (com a exceção dos testes do motor, para o falso).
- `ContratoDeDialetoTestes`: o segredo nunca aparece no texto, nomes comparados sem ignorar a caixa, modelo imutável.
- `PublicAPI.Unshipped.txt` do motor, com o prefixo `[INCX001]` em cada membro do contrato.
- O compilador acusa `INCX001` em código não experimental que use o contrato, inclusive dentro do motor, fora da pasta
  interna dele (`Motor/Interno/`, só tipos internos, com o pragma justificado em cada arquivo, conferida por
  `A_pasta_interna_do_motor_so_tem_tipos_internos_do_namespace_dela`): um tipo do contrato sem `[Experimental]` ou um
  tipo estável que exponha o contrato não compila.
- A sanitização das exceções de dialeto (item 4) e a conexão de controle (item 5) são verificadas pelas tarefas
  que as implementam: os testes do motor que chamam os dialetos e os da suíte para bloqueio e diário.

## Gatilho de revisão

- O primeiro dialeto real (PostgreSQL) e o segundo (SQL Server): o contrato e o catálogo de casos são revistos em
  cada um.
- O congelamento da API pública antes da `1.0.0` (o contrato sai ou não de experimental).
- O primeiro dialeto de fora que não consiga declarar um caso do catálogo.
- O primeiro pedido de um dialeto de fora para usar a suíte (publicá-la como pacote).

## Atualizações

- 2026-10-19: o primeiro dialeto, `CodeProcess.Incognito.PostgreSql` (PostgreSQL 15 em diante), implementa o contrato
  e herda a suíte numa classe selada. Os testes de arquitetura
  `Cada_dialeto_implementado_herda_a_suite_numa_unica_classe_selada` e `Os_projetos_de_dialeto_so_tem_testes_de_banco`
  exigem exatamente uma classe dessas por dialeto implementado e só testes de banco no projeto do dialeto. A fixture
  sobe um contêiner por execução (fixture de assembly), com três logins (o administrador monta; a origem é lida por um
  login sem superusuário que nunca é dono; o destino é de um dono sem superusuário), e clona um banco-modelo por teste.
  O dialeto impõe por cima da string de conexão o que o Incognito exige (sem detalhe de erro do servidor, sem registro
  de parâmetros, sem pool na conexão de controle, em UTF-8, sem senha em claro, só o `pg_catalog` no caminho de busca
  e, na origem, transações só de leitura), confere a sessão depois de abrir e recusa mais de um servidor. Os testes do
  dialeto rodam no job `integracao` do CI, nas versões suportadas, e no release.
- 2026-10-19: a fixture declara também o **inventário** do esquema de conformidade, escrito à mão a partir do script
  que o cria (nunca copiado da saída do leitor): toda tabela, com tipo, pais, chave de partição, estrangeira, extensão,
  segurança por linha, colunas na ordem (tipo nativo, anulável, identity, geração, tipo base), chave primária e chaves
  estrangeiras inteiras (colunas, tabela e colunas referenciadas), e toda sequence com as colunas que a usam. O fato
  `O_esquema_e_lido_sem_perdas` compara a leitura por nome, nos dois lados: **origem e destino têm o mesmo esquema**
  (dois bancos-modelo; no do destino a posse passa ao dono, conferida por uma guarda que não depende do leitor, e um
  terceiro papel sem login fica com alguns objetos), a origem lida pelo usuário só de leitura e o destino pelo dono, e o
  destino tem de sair igual à origem em tudo o que o modelo diz (a situação dos tipos inclusive, que o inventário não
  traz: ela fica para o modelo semântico). A consistência confere também as outras mães e o tipo delas, a chave de
  partição (sem coluna, só marcada incompleta) e chaves estrangeiras sem repetição; a leitura estável compara as duas
  leituras pelas propriedades públicas do modelo; e a classe derivada da suíte precisa ser selada e de primeiro nível. O
  projeto de testes do dialeto confere no próprio assembly compilado a classe da suíte e a categoria de cada teste (a
  regra de arquitetura lê o texto, que um `<Compile Remove>` ou um comentário enganam), e o banco-modelo confere,
  antes dos testes, que o sentinela está em cada lugar do esquema que o declara. Além do mapa de defeitos, os testes do
  motor alteram **cada propriedade de cada tipo do modelo** do esquema, por reflexão, num objeto do banco falso completo,
  e reordenam as listas cuja ordem é do contrato, exigindo que algum fato da suíte falhe citando o objeto: um campo novo
  do modelo sem fato que o confira quebra sozinho, e a reconstrução sem alteração passa em tudo.
- 2026-10-19: o modelo do esquema ganha a **semântica** que o `planejar` usa para decidir se um pseudônimo cabe na
  coluna e se a unicidade continua valendo: colação efetiva da coluna, as marcas do próprio tipo (ignora a caixa, ignora
  os espaços finais), comprimento declarado na unidade do banco, precisão e escala, faixa do inteiro, as colunas que uma
  coluna gerada cita e se uma restrição do tipo vale para a coluna, e as propriedades do banco (versão, codificação,
  colação padrão). Três princípios valem para todo campo novo: **nulo é o pior caso** (propriedade nova em tipo que já
  existe é anulável ou lista, e uma regra de arquitetura congela as antigas); **nenhum texto opaco sai do servidor**
  (só nomes de catálogo, números e marcas; uma regra de arquitetura exige uma lista aprovada para toda propriedade que é
  ou contém texto, e outra proíbe no dialeto PostgreSQL as funções e colunas do catálogo que devolvem definição,
  locale, comentário, estatística, opção ou segredo); e **o modelo não tem dicionário nem lista de valor** (a linhagem
  da identidade é a exceção nomeada). O comportamento de uma colação não determinística é **medido no servidor** com
  textos sintéticos, nunca deduzido do locale (que o próprio dono grava como texto livre e que regras de ordenação
  contradizem), e só quando a medida não pode abortar a leitura; as marcas medidas são o mínimo garantido, não o limite.
  Na suíte: o inventário passa a ser **total** (a situação, o tipo canônico e a semântica de toda coluna, declarados à
  mão a partir do script, e os objetos residuais), a lista de tipos escolhidos dá lugar à **cobertura da matriz** (todo
  valor de situação, tipo canônico e unidade aparece em alguma coluna ou é declarado inexistente com o motivo), entram
  os fatos das propriedades do banco e do **sentinela** (que deixa o projeto do dialeto e procura, nos dois lados e
  também com o administrador do servidor lendo, as formas literal, em bytes decimais e em hexadecimal), e a
  consistência separa as regras de coerência, que o motor repetirá tratando o nulo como pior caso, das de presença, que
  valem só para os dialetos do repositório. A perturbação do modelo gera sempre um valor válido e diferente (o `bool?`
  em três estados, os objetos pela anulabilidade declarada) e calcula a alteração antes de rodar a suíte.
- 2026-10-20: o modelo do esquema ganha os **objetos da tabela** que um pseudônimo pode fazer colidir ou violar. Os
  índices únicos entram **inclusive o da chave primária** (marcado) e o inválido ou em construção: o motor exige que os
  pseudônimos não colidam em todo índice listado, e não há campo de imposição, porque o único consumidor trata todos
  como impostos (um índice que só o pai tem, criado com `ON ONLY`, não impõe nada e mesmo assim é listado). Cada
  elemento da chave traz a coluna (nula num elemento de expressão) e a **colação do índice**, que pode diferir da
  coluna; das expressões e do predicado, só as colunas citadas. Os `CHECK`s, as exclusões (também a chave com
  sobreposição proibida) e as triggers de usuário entram com as colunas citadas e as marcas (imposto, ligada, herdada);
  o estado exato de uma trigger fica para o diário do dialeto. A chave estrangeira diz se o banco a confere agora e se
  as linhas que existiam quando a conferência foi ligada foram validadas, pela **família** dela (a original e as cópias
  nas partições, dos dois lados); nenhuma das duas marcas prova que não há linha órfã, o que só a verificação depois da
  carga confere. O objeto residual diz as materialized views que lê, passando pelas regras de leitura das views, se a
  leitura passa por função ou operador de usuário e se tem dados, tudo pelas dependências do catálogo, nunca pelo texto
  das regras; um ciclo entre materialized views (que o banco aceita, por views) sai das dependências e as deixa
  incompletas, para a atualização se repetir até nada mudar. Numa particionada, o índice anexado, o `CHECK` e a
  exclusão copiados numa partição ficam no pai, onde valem. As listas novas ficam vazias quando não há, o caso
  otimista; a suíte confere as dos dialetos do repositório pelo inventário, **inteiras e na ordem de nome**. A
  consistência confere a coerência, que o motor repetirá (no máximo um índice primário, igual à chave primária; colunas
  citadas que existem, na ordem da tabela; trigger herdada só em partição; dependências só de materialized views do
  esquema, em ordem e sem ciclo; nenhuma dependência nem marca de materialized view em outro residual), e, só nos
  dialetos do repositório, a presença (a chave primária tem índice primário, salvo numa partição ou com sobreposição
  proibida; o elemento de coluna de texto tem colação; o elemento de expressão tem as colunas citadas).
- 2026-10-20: o esquema ganha as **permissões do login** que o leu, numa subárvore só (`EsquemaBanco.Acesso`), a única
  que a comparação entre a origem e o destino deixa de fora: o leitor da origem e o dono do destino veem o mesmo
  esquema com permissões diferentes. As capacidades são **pela operação do motor**, não pelos verbos do banco (ler todas
  as colunas, gravar as da carga, gravar a identidade como veio, esvaziar, referenciar, alterar as restrições, desligar
  as triggers, limpar um objeto residual, ajustar uma sequence, marcar o banco, criar o esquema do diário), cada uma
  exigindo também o acesso ao esquema do objeto, e a **segurança por linha efetiva** para o login (a leitura sai filtrada;
  a carga em massa falha), não o que a tabela declara. As permissões vêm do catálogo atual, não do instante da leitura: o
  objeto que some no meio deixa as capacidades sem resposta, nunca "sim", e a segurança por linha dele é decidida pelo
  instante da leitura. Uma regra de arquitetura mantém os campos do login dentro dessa subárvore, pelo tipo e pelos
  nomes. A identidade passa a dizer o **transporte**: cifrado só quando a conexão exige a cifra (o que o servidor diz
  só rebaixa), o servidor verificado só com o nome conferido e se o servidor está na própria máquina, por endereço de
  loopback, `localhost` ou socket, nunca por prefixo do nome. O formato monetário da sessão passa a ser imposto (`C`) e
  conferido na abertura, em vez de lido: o modelo não ganha o único texto livre que o login poderia gravar. Na suíte, um fato confere as
  permissões de cada lado contra um padrão com exceções por objeto, toda tabela, todo objeto residual e toda sequence
  na ordem do esquema, e outro confere o transporte.
- 2026-10-20: o motor consome o contrato numa pasta interna (`Motor/Interno/`, namespace `CodeProcess.Incognito.Interno`),
  a única do motor, fora do contrato, em que o `INCX001` é suprimido, só por pragma justificado em cada arquivo; todo tipo dali é
  interno, e a constante do diagnóstico não é usada fora do contrato (ela marcaria um tipo como experimental e fugiria
  da busca pelo texto). Ali, um envoltório é o único que chama os pontos de extensão e traduz o que o dialeto lança (ADR
  0017, item 8). O contrato ganha `DialetoRecusouException`, para o dialeto recusar a configuração ou o ambiente pelo tipo
  (saída 2), nunca pela faixa do código; a suíte ganha um fato que conecta, nos dois lados, com uma string que o dialeto
  recusa (dada pela fixture, com um sentinela) e confere o tipo, a faixa do código e que a recusa não traz o que estava na
  string (a falta da interna é garantia do tipo, que não tem construtor com ela). O `ProvedorDialeto`
  passa a selar `ToString`, `Equals` e `GetHashCode` (texto do tipo e igualdade por referência): o motor guarda o
  provedor, e a leitura do IL não vê o receptor de uma chamada herdada de `Object`, então nenhum dialeto pode pôr código
  ali. O motor repete a coerência do esquema lido (`INC3002`, falha do dialeto), e um teste
  diferencial classifica cada defeito do falso que a consistência da suíte pega: coerência (o motor também recusa) ou só
  presença e formato (o motor trata o campo nulo como o pior caso).
- 2026-10-21: o contrato ganha `DialetoSql.CompararNome`, que diz, pela regra do banco daquela conexão, se um nome
  escrito na configuração designa um nome do catálogo (`CorrespondenciaNome`: corresponde, não corresponde ou
  indeterminada). É um predicado, e não uma dobra canônica, porque no SQL Server a igualdade segue a colação do catálogo;
  a resposta indeterminada deixa o dialeto falhar fechado quando a dobra depende do locale do servidor (o motor recusa o
  nome, nunca escolhe), e o casamento exato nunca vence. O motor também a usa para parear a origem com o destino (o nome
  de um lado, entre aspas, contra o do outro) e com nomes fixos, como os esquemas reservados, que podem não existir no
  catálogo. O motor só a chama pelo envoltório, que transforma um valor fora do enum em falha do dialeto. O contrato ganha também `EsquemaBanco.ObjetosNoEsquemaReservado`, os objetos do esquema
  `incognito`, cujas tabelas continuam fora das tabelas lidas: nulo é o pior caso (o dialeto não informa) e vazio quer
  dizer que não há nada, ao contrário das listas dos objetos da tabela, porque aqui o vazio otimista esconderia tabela ou
  dado no esquema reservado. Na suíte, um fato confere as comparações de nome que a fixture declara (com pelo menos um
  "corresponde" e um "não corresponde"), o inventário passa a conferir os objetos do esquema reservado na ordem e o fato do esquema
  `incognito` exige a lista; o falso ganha os defeitos `DobraComToLowerInvariant`, `IgnoraAspas` e
  `EscondeEsquemaReservado`.
- 2026-10-22: o contrato ganha `TabelaEsquema.Publicada`, se a tabela física está numa publicação de replicação
  lógica que replica a inserção ou o esvaziamento dela (pela própria tabela, por uma acima dela na árvore, pelo esquema
  ou pela publicação de todas as tabelas). Vale para cada tabela da árvore, porque uma partição pode ser publicada
  sozinha, com a raiz fora de qualquer publicação, e o que se grava pela raiz chega ao assinante dela; nulo é o pior
  caso. O PostgreSQL lê os catálogos base das publicações, nunca a `pg_publication_tables`, que traz o texto do filtro
  de linha. Na suíte, a fixture declara as tabelas publicadas, o inventário confere a marca de cada tabela e um fato a
  confere nos dois lados; o falso ganha os defeitos `PublicacaoAusente` e `PublicacaoVazia`.
- 2026-10-22: o contrato ganha `TabelaEsquema.Assinada`, se a tabela física está numa assinatura de replicação do
  próprio banco, ligada ou não: o que chega da publicação assinada grava ao lado do que o Incognito gravou, e a
  assinatura desligada aplica, ao ser ligada, o que se acumulou no publicador. Vale para cada tabela da árvore, como a
  publicação; nulo é o pior caso. O PostgreSQL lê o `pg_subscription_rel` e só o banco de cada assinatura no
  `pg_subscription`, que é do servidor inteiro (o banco clonado leva as linhas da assinatura do original, que não grava
  nele), nunca o texto da conexão; sem permissão de ler as assinaturas, nenhuma tabela tem resposta. Na suíte, a
  fixture declara as tabelas assinadas, o inventário confere a marca de cada tabela e um fato a confere nos dois lados;
  o falso ganha os defeitos `AssinaturaAusente`, `AssinaturaNaoInformada` e `AssinaturaVazia`.
- 2026-10-24: a origem ganha a parte `DialetoOrigem.Dados` (`LeitorDados`), com `LerMaiorValorAsync`: o maior valor não
  nulo de uma coluna inteira, nas linhas que a cópia lê (a particionada pela raiz, com as partições; as outras só com as
  próprias linhas, sem as herdeiras de herança clássica), ou nulo sem valor. É a primeira leitura de linhas do contrato e
  serve ao `id.permutar`, que calcula pelo maior identificador da origem o tamanho do domínio permutado. **Exceção ao item
  5:** como é uma leitura agregada do `planejar`, de uma linha só, ela usa a conexão de controle, numa transação só de
  leitura e sem paralelo; as operações que leem ou gravam linhas continuam com as próprias conexões. O valor lido é de
  coluna tratada: o motor traduz qualquer exceção dessa parte só com o código ou o tipo, nunca com a mensagem, nem a de
  uma recusa. A segurança por linha nunca filtra a leitura: o dialeto falha se ela vale para o login. No PostgreSQL, é a
  única consulta sobre tabela do usuário (teste de arquitetura), conferida antes pelo catálogo (coluna `smallint`,
  `integer` ou `bigint`, também por domínio), com `row_security = off`. Na suíte, um fato confere o caso comum, a coluna
  sem valor, a coluna só com negativos, a particionada, a mãe de herança e a recusa de uma coluna de texto sem o texto das
  linhas.
- 2026-10-24: o destino ganha a proteção dele no contrato. A parte de dados da origem passa a se
  chamar `LeitorDadosOrigem`, e o destino ganha três partes:
  - `DialetoDestino.Bloqueio` (`BloqueioExecucao`, `TentarAdquirirAsync`), o bloqueio exclusivo de execução, que devolve
    uma `ConcessaoBloqueio` (abstrata, com o ciclo de vida na base: o descarte libera uma vez e nunca lança; o token
    `Perdido` marca a queda; `ConferirAsync` é o batimento);
  - `DialetoDestino.Marcador` (`MarcadorDestino`, `GravarAsync`), a gravação do marcador do Incognito, que nunca
    sobrescreve um comentário do banco; a leitura vem nos dois lados pela identidade (`IdentidadeLida.Marcador`, com a
    situação `Ausente`, `Valido`, `Invalido` ou `Alheio`, e o texto de um comentário alheio nunca chega ao modelo);
  - `DialetoDestino.Dados` (`LeitorDadosDestino`, `TemLinhasAsync`), se uma tabela do destino tem linha, como a cópia a
    trataria, sem ler valor.

  **Mudança do item 5:** o bloqueio vive numa **conexão dedicada**, sem pool, do mesmo servidor e banco da conexão de
  controle (conferido na aquisição, numa primária), e não na conexão de controle, como este item dizia: a concessão
  precisa sobreviver às transações e ao DDL da conexão de controle, e a queda dela precisa ser percebida sem derrubar
  outra operação. A gravação do marcador e a existência de linhas usam a conexão de controle, em transação. O motor
  traduz a identidade, a gravação, a existência de linhas e o bloqueio só com o código ou o tipo (o comentário do banco e
  o destino restaurado podem ter dado real); a concessão volta protegida, e a perda sai como `INC4001` (saída 1), nunca
  como cancelamento do chamador. No PostgreSQL: `pg_try_advisory_lock(int4, int4)` de sessão com a chave do Incognito
  (positiva, documentada), com os keepalives TCP da sessão dedicada em minutos e um batimento com tempo-limite curto,
  repetido por um temporizador; o marcador em `COMMENT ON DATABASE` (só o dono do banco; não segue `CREATE DATABASE ...
  TEMPLATE` nem `pg_dump` sem `--create`), classificado no servidor; `SELECT EXISTS (SELECT FROM [ONLY] tabela)`, a
  segunda consulta permitida sobre tabela do usuário, com `row_security = off` e `lock_timeout`. Na suíte, fatos para o
  marcador (ausente, gravado e relido por outra instância, lido na origem, alheio e inválido nunca saem nem são
  sobrescritos), para o bloqueio (exclusivo entre instâncias e liberado na hora, pedido duplo recusado, persistente
  enquanto o destino trabalha, queda percebida, liberado no descarte do destino) e para a existência de linhas, cada um
  derrubado por um defeito do falso; a fixture ganha os ganchos para reconectar o destino, comentar o banco como
  administrador e derrubar a conexão do bloqueio.
- 2026-10-29: a leitura consistente entra no contrato, na base comum (`DialetoBanco.AbrirLeituraAsync`, origem e
  destino): um `PedidoLeitura` (leitores, `ModoConsistencia`, tabelas a travar) abre uma `SessaoLeitura`, abstrata, com o
  ciclo de vida na base como a concessão do bloqueio, dona de um coordenador e de N leitores (`LeitorDaSessao`, cada um
  numa conexão, explícitos para quem copia em paralelo dar um leitor a cada trabalhador). A sessão relê o esquema no
  instante (a comparação com a carga do plano é do executor) e mede a idade do instante.

  **Mudança do item 5:** a sessão abre N + 1 conexões próprias, do mesmo banco e servidor da conexão de controle,
  conferidas como ela; na origem, sem exigir primária (a réplica é o caso recomendado). No PostgreSQL, o coordenador
  segura o instante exportado e as travas `ACCESS SHARE` das tabelas copiadas, tomadas antes do instante: sem elas, um
  `TRUNCATE` ou uma reescrita confirmada depois do instante deixaria a leitura vazia, sem erro (eles não respeitam o
  instante). Cada leitura trava a sua tabela no leitor sem esperar e confere, pelo instante e pelo catálogo atual, o oid e
  os arquivos da tabela e das partições: um DDL na fila derruba a leitura na hora em vez de prendê-la, e a queda do
  coordenador, que solta as travas, nunca deixa uma leitura vazia em silêncio. A leitura roda num ponto de salvamento: a
  falha não inutiliza o leitor. O maior valor pelo leitor da sessão é a terceira consulta permitida sobre tabela do
  usuário (teste de arquitetura), com as regras do da origem; a idade do xmin, só do próprio processo, é a forma
  permitida do `pg_stat_activity`. O motor traduz as leituras dos leitores só com o código. Na suíte, fatos para o mesmo
  instante (na origem e no destino), o modo exigir, as travadas nunca lidas vazias em silêncio, a partição anexada depois
  da abertura, a leitura que falha sem filtrar nem inutilizar o leitor, o fechamento das conexões (também pelo descarte do
  dialeto), a sessão derrubada, a idade, a travada inexistente e o esquema relido, cada um derrubado por um defeito do
  falso; a fixture ganha operações de administrador para aumentar um valor, criar uma tabela, tentar esvaziar, anexar uma
  partição, contar e derrubar as conexões da sessão. A trava na primária tem custo (um DDL numa tabela copiada espera a
  cópia), e a documentação do guia o explica.
- 2026-11-02: a leitura das linhas entra no contrato, no leitor da sessão (`LeitorDaSessao.AbrirTabelaAsync`, nos dois
  lados): um `PedidoLeituraTabela` (a tabela, as colunas na ordem e as `ColunaConvertida` lidas na forma canônica de um
  `TipoColuna`) abre uma `LeituraTabela`, que entrega lotes (`LoteLinhas`) até o fim; o leitor fica ocupado até o
  descarte da leitura. O lote é do dialeto: as colunas não convertidas passam opacas, e só um gravador do mesmo dialeto
  o grava (a origem e o destino são sempre do mesmo banco). As regras são da base, como na sessão: o valor lido e o
  escrito estão na forma canônica exata (o tipo .NET da spec, a data e hora sem fuso, a com fuso no deslocamento zero, o
  decimal com a escala da coluna, o texto sem NUL nem surrogate isolado), o binário escrito é copiado, o valor sem
  representação na forma canônica (uma data `infinity`, um `numeric` grande demais, um texto mal formado) é apontado sem
  lançar, uma célula se escreve uma vez e não se lê depois de escrita (o dialeto pode apagar o original), o lote de outra
  leitura é recusado, e os lotes são numerados pela linha. O lote vale sozinho, depois da leitura seguinte e dos
  descartes da leitura e da sessão; a leitura que falhou ou foi cancelada no meio de uma chamada fica quebrada e só se
  descarta; o dialeto que falha ao escrever invalida o lote.

  No PostgreSQL, a leitura é um `COPY (SELECT ...) TO STDOUT` em texto, num ponto de salvamento que dura a leitura,
  depois da trava sem espera e da guarda de sempre, lido em bytes crus pela `BaseStream` do `BeginTextExport` (o
  `BeginRawBinaryCopy` recusa texto, e o `TextReader` trocaria bytes) em lotes de até mil linhas ou 256 KiB (o lote
  fecha antes de o buffer crescer; só uma linha maior que ele cresce, sozinha), num pool só da sessão, com o trecho usado
  limpo a cada devolução (o pool solta sujo o que passa do maior tamanho dele). O token do chamador nunca vai ao fluxo do
  `COPY` (deixaria a conexão inutilizável): o cancelamento pede ao servidor que pare e, sem resposta em 10 s, desiste da
  conexão; o descarte no meio drena o que ainda vem e volta ao ponto de salvamento sob o mesmo prazo, ou fecha a conexão,
  e o leitor passa a falhar com o código próprio. Os parâmetros que mudam o texto do `COPY` (data ISO, estilo do
  intervalo, fuso UTC também pelo parâmetro de início próprio, que vence o `PGTZ`, dígitos do `float`, `bytea` em
  hexadecimal, NULL de array reconhecido, `xml` como fragmento) vão no pacote de início, nos dois lados, e são conferidos
  na abertura e antes e depois de cada leitura, com o caminho de busca e o papel; o destino passa a abrir transações de
  escrita por padrão. A conversão para a forma canônica é sempre por `TryParse` sobre os bytes, e o `decimal` só vale
  quando a ida e volta reproduz o texto (ele arredonda acima de 28 dígitos sem falhar). A leitura das linhas pelo `COPY`
  entra na regra de arquitetura das consultas sobre tabela do usuário, que passa a pegar também `COPY` e `TABLE`. Erros
  novos do dialeto: `INC3132` (parâmetro trocado por código do banco no meio da transação), `INC3133` (a leitura das
  linhas falhou, sem a mensagem do servidor), `INC3134` (a tabela pedida não existe) e `INC3135` (a conexão do leitor
  caiu, ou foi fechada por uma leitura interrompida sem resposta). Na suíte, fatos para o instante, as linhas que a cópia
  lê (a particionada com as partições, a mãe sem as herdeiras), as convertidas na forma canônica (uma coluna de cada tipo,
  com NULL e bordas) e pela posição no pedido, os valores sem forma, a leitura interrompida que volta no prazo, o lote que
  vale depois dos descartes, duas leituras vivas alternadas, a tabela travada, a esvaziada fora das travadas, a partição
  anexada, a sessão derrubada antes e no meio, a coluna inexistente e a segurança por linha, cada um derrubado por um
  defeito do falso, que ganha as linhas das tabelas; a fixture ganha a tabela longa e o prazo da interrupção, e a
  declaração do esquema de conformidade, as linhas esperadas.
- 2026-11-03: a gravação entra no contrato, numa parte nova do destino (`DialetoDestino.Gravador`, um `GravadorEmLote`
  seguro entre threads): `EsvaziarAsync` esvazia uma tabela e `AbrirAsync(PedidoGravacao)` (a tabela, as colunas do
  destino na ordem das lidas e as tratadas, cada uma com o tipo em que foi lida) abre uma `GravacaoTabela`, que grava
  lotes lidos da origem e conclui; cada chamada usa uma conexão própria, fechada no fim, e o descarte do dialeto fecha as
  gravações vivas (o descarte espera as chamadas em curso: quem chama cancela antes). O conteúdo anterior sai da tabela
  (não do disco nem das cópias do banco; numa particionada, com as partições; nas outras, sem as herdeiras), e a tabela
  que outra sessão segura falha em tempo limitado. As regras são da base: o lote passado pela primeira vez é da gravação,
  que o descarta sempre, também quando o recusa ou falha, e o já passado a uma gravação é recusado sem ser descartado (a
  outra chamada ainda o lê); antes do dialeto, a base confere a forma do lote (vivo e válido, as mesmas colunas do pedido
  da gravação, pelos nomes e na mesma ordem, cada tratada convertida com o mesmo tipo e escrita ou mantida em toda linha),
  e o lote fora dela é recusado sem gravar nada, sem quebrar a gravação; as tratadas são obrigatórias no pedido (a tabela
  sem tratada passa uma lista vazia); uma chamada por vez; a gravação que falhou depois de começar uma chamada fica
  quebrada e só se descarta; a concluída recusa outra chamada; o descarte é único, nunca lança, espera a chamada em curso
  e, sem a conclusão, desfaz o que o banco deixa desfazer. Ao dialeto, fica recusar o lote de outro dialeto (com
  `InvalidOperationException`, o que quebra a gravação) e gravar as células sem escrita como vieram.

  No PostgreSQL, a gravação esvazia e grava numa transação só: `TRUNCATE` (com `ONLY` fora da particionada) e
  `COPY ... FROM STDIN` em texto, com `FREEZE` fora da particionada, escrito em bytes crus pela `BaseStream` do
  `BeginTextImport`, numa conexão própria pela mesma fonte da de controle, conferida e numa primária, com o tempo da
  trava de 5 s. A linha sem célula escrita vai em bytes, como veio da leitura; na que tem, as escritas são formatadas com
  os parâmetros impostos (NULL como `\N`, a barra, a tabulação e as quebras escapadas, o `bytea` em hexadecimal, a data
  e hora com os microssegundos) e o resto vai como veio, num buffer de um pool só do destino, limpo a cada envio e na
  devolução. A conclusão fecha o `COPY`, antecipa as restrições adiadas, confere de novo os parâmetros do texto, o caminho
  de busca e o papel (código do banco pode trocá-los no meio da gravação, e a troca desfaz a tabela) e confirma; ela
  responde ao cancelamento: o `COMMIT` recebe o token (o servidor confirma o que já recebeu; a dúvida, com a conexão
  caída, fica com o diário), e o fechamento do `COPY`, que o driver não deixa cancelar, é abandonado sem confirmar nada
  se o servidor não responder 10 s depois do cancelamento (a conexão só fecha quando ele terminar). O descarte sem a
  conclusão põe o prazo de 10 s nas leituras e escritas do fluxo (com o tempo-limite de comando desligado, um servidor que
  para de responder prenderia o cancelamento e o fechamento da conexão para sempre), cancela o `COPY`, desfaz e fecha a
  conexão. O token do chamador nunca vai ao fluxo do `COPY`. A segurança por linha que vale para o login é recusada antes
  do esvaziamento (o `COPY FROM` não a aceita), e a partição estrangeira na árvore da particionada, depois dele e antes da
  gravação (o esvaziamento e a gravação chegariam a outro banco); nada é confirmado. A abertura das conexões próprias
  compara o banco com o da conexão de controle, lido uma vez na abertura do dialeto: gravações em paralelo nunca usam a
  conexão de controle juntas. Os erros saem pelo SQLSTATE, com texto fixo e só nomes, também na abertura da conexão
  (`INC3126` para o servidor que recusa mais conexões): `INC3136` (a conexão da gravação chegou a
  outro banco ou a uma réplica), `INC3137` (a tabela em uso por outra sessão, ou pelo autovacuum contra o wraparound),
  `INC3138` (uma linha recusada por uma restrição do destino, com a restrição e a coluna que o servidor dá em campos
  próprios, nunca o texto, o detalhe ou o contexto, que trazem o valor), `INC3139` (o login não esvazia ou não grava),
  `INC3140` (uma função do destino chamada na gravação depende do caminho de busca, que o Incognito fixa em
  `pg_catalog`), `INC3141` (a gravação falhou no servidor, ou a conexão caiu) e `INC3142` (a tabela não aceita o
  esvaziamento e a gravação: referenciada por uma chave estrangeira, com uma partição estrangeira, ou com uma coluna
  gerada na lista). A escala de um `numeric` menor no destino arredonda o valor escrito, e a fração abaixo do microssegundo
  se perde: o motor confere o valor pelo contexto da coluna. A gravação só escreve: a regra das
  consultas sobre tabela do usuário passa a aceitar, no arquivo dela, só o `COPY ... FROM STDIN`. Na suíte, fatos para o
  conteúdo substituído, as colunas não escritas e as mantidas que chegam como vieram (comparadas em texto pelo
  administrador, depois de esvaziar), o valor lido escrito de volta que devolve a tabela igual (as convertidas espalhadas
  entre colunas opacas), os valores escritos na forma canônica, a gravação desfeita e a cancelada no meio que voltam no
  prazo e deixam a tabela como estava (num banco que não grava a tabela numa transação só, contida no que estava e no que
  foi gravado), o lote de outro dialeto recusado, a conexão própria fechada no fim, duas gravações em paralelo, a
  particionada com as partições e a mãe sem as herdeiras, a tabela segurada que falha no prazo e a violação de uma
  restrição sem o valor (nem nas internas nem nos dados da falha), cada um derrubado por um defeito do falso, que passa a
  guardar as linhas gravadas e tem uma variante não atômica; a fixture ganha a leitura de uma tabela em texto, a tabela
  segurada no destino, a contagem das conexões da gravação e a tabela longa também no destino, e a declaração, os casos da
  gravação.
- 2026-11-12: o motor consome a leitura das linhas e a gravação pelo envoltório (`DialetoProtegido`), inclusive as
  chamadas por célula do lote e os descartes, com a tradução sem mensagem; a guarda de fronteira passa a vigiar
  `LeituraTabela`, `LoteLinhas`, `GravadorEmLote` e `GravacaoTabela`. O batimento do bloqueio é serializado no envoltório
  e conferido antes de abrir ou esvaziar cada tabela e logo antes de concluí-la, nunca por lote; a perda cancela a cópia,
  nenhuma tabela conclui depois de a perda ser percebida, e a restauração não roda. O executor cancela o token da cópia antes de descartar o destino (o descarte do dialeto espera as
  chamadas em curso). Na ponta a ponta, num esquema próprio e pequeno (o de conformidade não passa no `planejar`), o
  PostgreSQL 15 e o 18 provam os opacos byte a byte pelo `COPY TO` dos dois lados, a mudança na origem durante a cópia
  que não chega ao destino, a trigger `AFTER TRUNCATE` que não dispara, a segunda execução simultânea que sai com 1 sem
  tocar o destino, os erros do destino na carga (restrição, função que lança, parâmetro trocado no meio do `COPY`) sem
  nenhum valor, e a memória estável com 200 mil linhas largas (`ExecucaoPostgreSqlTestes`,
  `MemoriaDaExecucaoPostgreSqlTestes`).
- 2026-12-05: a finalização do destino entra no contrato (`FinalizacaoDestino`), com a leitura dos últimos valores
  das sequences e dos extremos na origem e a existência de estatísticas no destino. A suíte ganha um banco próprio da
  finalização (montado pelo administrador, num esquema do dono do destino), as operações de fixture que o leem e o
  provocam (a sequence, os large objects, o conteúdo da view, as estatísticas de tabela, índice e estendida, a definição
  de uma estendida, o objeto segurado em outra sessão, o bloqueio derrubado) e a declaração dos casos (`UltimosValores`,
  `Ajustes`, `ObjetosGrandes`, `Visoes`, `Estatisticas`). Os fatos de cada operação provam o efeito pelo estado do banco,
  com o conteúdo presente antes e um marcador novo depois; os transversais (a concessão viva e a falha sem sentinela)
  conferem por reflexão que cobrem todos os métodos públicos da `FinalizacaoDestino`. Cada fato é derrubado por um
  defeito do falso, que ganha o estado da finalização nas duas variantes (a que limpa estatísticas e a que não). O que
  muda por versão do PostgreSQL fica no dialeto e nos testes próprios dele: a limpeza de estatísticas e o
  `ANALYZE ONLY` só no 18; a recusa do servidor à tabela estrangeira que uma função lê, do 15.8, do 16.4 e do 17 em diante
  (nas versões menores anteriores, uma função na view ou num índice ainda alcança uma estrangeira: registrado, sem
  cobertura); e o `transaction_timeout` do login desligado na conexão de controle, do 17 em diante. As guardas de
  arquitetura ganham as formas de catálogo da finalização, cada uma só no arquivo e no número de usos esperados; na
  finalização, só os comandos aprovados são montados com interpolação (outro texto interpolado, verbatim ou cru, que
  comece como comando, um comando emendado por concatenação ou montado de outro jeito reprova, em qualquer caixa); e
  `CONCURRENTLY` não aparece no dialeto fora da mensagem do `DETACH`. Verificado por
  `ConformidadeDialetoTestes.Finalizacao.cs`, `SuiteDeConformidadeTestes`, `FinalizacaoPostgreSqlTestes` e
  `RegrasDeArquiteturaTestes`.
