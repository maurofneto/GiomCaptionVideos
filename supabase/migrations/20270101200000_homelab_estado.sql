-- =========================================================
-- Estado da operação no homelab (#195): uma linha por assunto (servicos, filas, rodada, erros), gravada
-- por infra/homelab/estado.py a cada 5 minutos e lida pelo Painel Giom no lugar de ECS, SQS e CloudWatch.
-- Só o service_role acessa: as mensagens de erro podem citar conteúdo interno.
-- Idempotente: pode já ter sido aplicada à mão em produção.
-- =========================================================
CREATE TABLE IF NOT EXISTS homelab_estado (
    chave         text PRIMARY KEY,
    dados         jsonb NOT NULL,
    atualizado_em timestamptz NOT NULL DEFAULT now()
);

ALTER TABLE homelab_estado ENABLE ROW LEVEL SECURITY;
REVOKE ALL ON homelab_estado FROM anon, authenticated;
GRANT SELECT, INSERT, UPDATE ON homelab_estado TO service_role;

COMMENT ON TABLE homelab_estado IS
    'Último estado do Timóteo IA no homelab (#195). Gravada por infra/homelab/estado.py, lida pelo Painel Giom.';
