#!/usr/bin/env bash
# Publica o último commit da master com CI verde (as migrations já foram aplicadas pelo CI).
set -euo pipefail
cd "$(dirname "$0")"
exec 9>.rodando.lock
flock -n 9 || { echo "Rodada em andamento; tento na próxima."; exit 0; }

sha=$(curl -fsS "https://api.github.com/repos/maurofneto/GiomCaptionVideos/actions/workflows/ci-cd.yml/runs?branch=master&event=push&status=success&per_page=1" \
  | python3 -I -c 'import json,sys; r=json.load(sys.stdin)["workflow_runs"]; print(r[0]["head_sha"] if r else "")')
[[ "$sha" =~ ^[0-9a-f]{40}$ ]] || { echo "Sem CI verde para publicar."; exit 0; }
[ "$sha" != "$(cat .publicado 2>/dev/null || true)" ] || exit 0

git fetch -q origin master
git cat-file -e "$sha:infra/homelab/docker-compose.yml" 2>/dev/null || { echo "$sha ainda não tem infra/homelab; nada a fazer."; exit 0; }
git checkout -q --detach "$sha"

export GIOM_TAG=${sha:0:12} COMPOSE_PARALLEL_LIMIT=1
docker compose --profile pipeline build
touch .env
sed -i '/^GIOM_TAG=/d' .env && echo "GIOM_TAG=$GIOM_TAG" >> .env
# Só reinicia o bot se ele já foi ligado aqui: antes da virada, quem atende é a AWS.
[ -z "$(docker compose ps -q bot)" ] || docker compose up -d --no-build bot
echo "$sha" > .publicado
echo "Publicado $GIOM_TAG"
