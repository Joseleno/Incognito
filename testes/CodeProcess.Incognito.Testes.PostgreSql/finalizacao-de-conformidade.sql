-- O banco da finalização: as sequences que o destino ajusta. O banco é do administrador; o esquema e as sequences, do
-- login do destino, salvo a alheia (do administrador, sem direito nenhum ao login) e a que o login só atualiza (UPDATE
-- sem SELECT: o ajuste compara com o valor atual, e precisa lê-lo). Faixas longe dos valores, nos dois lados.

CREATE SCHEMA fin AUTHORIZATION incognito_dono;

SET ROLE incognito_dono;

CREATE SEQUENCE fin.seq_sobe MINVALUE 1 MAXVALUE 100000;
SELECT pg_catalog.setval('fin.seq_sobe', 500, true);

CREATE SEQUENCE fin.seq_desce INCREMENT BY -5 MINVALUE -100000 MAXVALUE -1;
SELECT pg_catalog.setval('fin.seq_desce', -500, true);

-- Recomeçada: o próximo valor é o próprio 700.
CREATE SEQUENCE fin.seq_recomecada MINVALUE 1 MAXVALUE 100000;
SELECT pg_catalog.setval('fin.seq_recomecada', 700, false);

RESET ROLE;

CREATE SEQUENCE fin.seq_alheia MINVALUE 1 MAXVALUE 100000;
SELECT pg_catalog.setval('fin.seq_alheia', 30, true);

CREATE SEQUENCE fin.seq_so_atualiza MINVALUE 1 MAXVALUE 100000;
SELECT pg_catalog.setval('fin.seq_so_atualiza', 40, true);
GRANT UPDATE ON SEQUENCE fin.seq_so_atualiza TO incognito_dono;

-- As materialized views. A tabela delas guarda o sentinela; a fixture o troca pelo marcador. A v_topo lê a v_base; a v_unica,
-- sem dados, tem um índice único que o texto repetido da tabela viola (o servidor põe a chave no texto do erro); a v_alheia
-- é de outro papel; a v_remota, sem dados, lê uma tabela estrangeira.
CREATE EXTENSION file_fdw;
CREATE SERVER arquivos FOREIGN DATA WRAPPER file_fdw;
CREATE FOREIGN TABLE fin.remota (a text) SERVER arquivos OPTIONS (filename '/dev/null');
GRANT SELECT ON fin.remota TO incognito_dono;

SET ROLE incognito_dono;
CREATE TABLE fin.fonte (id integer PRIMARY KEY, nome text NOT NULL);
INSERT INTO fin.fonte VALUES (1, 'SentinelaVisao7f3a1'), (2, 'SentinelaVisao7f3a2');
CREATE MATERIALIZED VIEW fin.v_base AS SELECT id, nome FROM fin.fonte;
CREATE MATERIALIZED VIEW fin.v_topo AS SELECT pg_catalog.min(nome) AS menor FROM fin.v_base;
CREATE MATERIALIZED VIEW fin.v_unica AS SELECT pg_catalog.left(nome, 18) AS nome FROM fin.fonte WITH NO DATA;
CREATE UNIQUE INDEX v_unica_nome ON fin.v_unica (nome);
CREATE MATERIALIZED VIEW fin.v_remota AS SELECT a FROM fin.remota WITH NO DATA;
RESET ROLE;

CREATE MATERIALIZED VIEW fin.v_alheia AS SELECT 1 AS um;
ALTER MATERIALIZED VIEW fin.v_alheia OWNER TO incognito_outro;

-- As estatísticas. A est_comum tem o sentinela repetido (vai para os valores mais comuns) e, no que o banco não refaz, o
-- residual: uma coluna de alvo zero, uma estendida sobre ela (com alvo próprio; ndistinct e mcv, e a da est_vazia é de
-- dependencies e mcv, para que cada tipo se distinga na recriação) e um índice de expressão de alvo zero, todos
-- analisados antes de desligados. A est_vazia foi esvaziada depois de analisada, com uma estendida de colunas (desligada
-- depois) e uma com expressão; a est_particionada tem uma partição com linhas e outra esvaziada; a est_ex_mae teve uma
-- filha, e a herdada guarda o residual dela; a est_so_herdada, sem linha, só guarda a herdada de quando teve filha; a
-- est_nunca nunca foi analisada; a est_alheia é de outro papel, já analisada; a est_mae tem uma filha
-- estrangeira. O residual é minúsculo, porque o índice guarda o lower. Sem o autovacuum, que analisaria por conta própria.
SET ROLE incognito_dono;
CREATE TABLE fin.est_comum (id integer, nome text, desligada text) WITH (autovacuum_enabled = false);
INSERT INTO fin.est_comum SELECT g, 'SentinelaEstat5b1e', 'residual7c2d9e' FROM pg_catalog.generate_series(1, 200) g;
CREATE STATISTICS fin.est_desligada (ndistinct, mcv) ON nome, desligada FROM fin.est_comum;
ALTER STATISTICS fin.est_desligada SET STATISTICS 50;
CREATE INDEX est_expressao ON fin.est_comum (pg_catalog.lower(desligada));
ANALYZE fin.est_comum;
ALTER TABLE fin.est_comum ALTER COLUMN desligada SET STATISTICS 0;
ALTER INDEX fin.est_expressao ALTER COLUMN 1 SET STATISTICS 0;
CREATE TABLE fin.est_vazia (a text, b text) WITH (autovacuum_enabled = false);
INSERT INTO fin.est_vazia SELECT 'residual7c2d9e', 'residual7c2d9e' FROM pg_catalog.generate_series(1, 100) g;
CREATE STATISTICS fin.est_vazia_colunas (mcv, dependencies) ON a, b FROM fin.est_vazia;
CREATE STATISTICS fin.est_vazia_expressao ON (pg_catalog.lower(a)) FROM fin.est_vazia;
ANALYZE fin.est_vazia;
ALTER STATISTICS fin.est_vazia_colunas SET STATISTICS 0;
TRUNCATE fin.est_vazia;
CREATE TABLE fin.est_particionada (id integer, nome text) PARTITION BY RANGE (id);
CREATE TABLE fin.est_parte_cheia PARTITION OF fin.est_particionada FOR VALUES FROM (0) TO (1000) WITH (autovacuum_enabled = false);
CREATE TABLE fin.est_parte_vazia PARTITION OF fin.est_particionada FOR VALUES FROM (1000) TO (2000) WITH (autovacuum_enabled = false);
INSERT INTO fin.est_particionada SELECT g, 'x' FROM pg_catalog.generate_series(1, 100) g;
INSERT INTO fin.est_particionada SELECT g, 'residual7c2d9e' FROM pg_catalog.generate_series(1000, 1099) g;
ANALYZE fin.est_particionada;
TRUNCATE fin.est_parte_vazia;
CREATE TABLE fin.est_ex_mae (nome text) WITH (autovacuum_enabled = false);
CREATE TABLE fin.est_ex_filha () INHERITS (fin.est_ex_mae) WITH (autovacuum_enabled = false);
INSERT INTO fin.est_ex_mae SELECT 'x' FROM pg_catalog.generate_series(1, 100) g;
INSERT INTO fin.est_ex_filha SELECT 'residual7c2d9e' FROM pg_catalog.generate_series(1, 100) g;
ANALYZE fin.est_ex_mae;
ALTER TABLE fin.est_ex_filha NO INHERIT fin.est_ex_mae;
CREATE TABLE fin.est_so_herdada (nome text) WITH (autovacuum_enabled = false);
CREATE TABLE fin.est_so_herdada_filha () INHERITS (fin.est_so_herdada) WITH (autovacuum_enabled = false);
INSERT INTO fin.est_so_herdada_filha SELECT 'residual7c2d9e' FROM pg_catalog.generate_series(1, 100) g;
ANALYZE fin.est_so_herdada;
ALTER TABLE fin.est_so_herdada_filha NO INHERIT fin.est_so_herdada;
CREATE TABLE fin.est_nunca (nome text) WITH (autovacuum_enabled = false);
INSERT INTO fin.est_nunca VALUES ('x');
CREATE TABLE fin.est_mae (a text) WITH (autovacuum_enabled = false);
RESET ROLE;

CREATE TABLE fin.est_alheia (id integer) WITH (autovacuum_enabled = false);
INSERT INTO fin.est_alheia SELECT g FROM pg_catalog.generate_series(1, 10) g;
ANALYZE fin.est_alheia;
ALTER TABLE fin.est_alheia OWNER TO incognito_outro;
CREATE FOREIGN TABLE fin.est_filha_remota () INHERITS (fin.est_mae) SERVER arquivos OPTIONS (filename '/dev/null');
