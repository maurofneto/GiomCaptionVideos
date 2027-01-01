-- DOWN de 20261206120000: remove a coluna (reverter o código antes — o repositório lê/grava video.tipo).
ALTER TABLE video DROP CONSTRAINT IF EXISTS video_tipo_check;
ALTER TABLE video DROP COLUMN IF EXISTS tipo;
