-- =========================================================
-- US #193: grava o tipo do vídeo (VideoType do Domain). Antes só existia em memória durante a ingestão:
-- não dava pra auditar por que um vídeo virou relevante=false (a regra do Instituto exige tipo = live) e
-- o vídeo relido do banco voltava como Upload (valor padrão falso).
-- NULL = tipo desconhecido (linhas antigas até o backfill manual — ver runbook, não é migration).
-- TEXT + CHECK (mesmo estilo de canal_ingestao.privacy_status_filtro) em vez de ENUM: PostgREST/JSON lida
-- com texto direto e novos tipos não exigem ALTER TYPE.
-- =========================================================
ALTER TABLE video ADD COLUMN IF NOT EXISTS tipo TEXT;

ALTER TABLE video DROP CONSTRAINT IF EXISTS video_tipo_check;
ALTER TABLE video ADD CONSTRAINT video_tipo_check
    CHECK (tipo IS NULL OR tipo IN ('live', 'premiere', 'short', 'upload'));
