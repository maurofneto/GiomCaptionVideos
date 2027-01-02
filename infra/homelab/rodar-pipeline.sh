#!/usr/bin/env bash
# Rodada diária: ingestão até o fim; se houver vídeo na fila, sobe as etapas, que saem sozinhas.
set -euo pipefail
cd "$(dirname "$0")"
[ -f .env ] && { set -a; . ./.env; set +a; }
exec 9>.rodando.lock
# Espera em vez de desistir: o timer do atualizar.sh dispara no mesmo segundo (08:00 UTC).
flock -w 900 9 || { echo "A trava não liberou em 15 minutos; rodada não executada."; exit 1; }

dc() { docker compose --profile pipeline "$@"; }
pendentes() { python3 -I pendentes.py; } # mensagens em todas as filas, menos as DLQ
etapas=(transcricao resumo categorizacao embedding orquestracao)
inicio=$(date -u +%Y-%m-%dT%H:%M:%SZ) n=0
encerrar() {
  local codigo=$?
  # Com a fila ainda no ar, para contar o que sobrou. O painel nunca derruba a rodada.
  python3 -I estado.py --rodada "$inicio" "$codigo" "$n" || echo "Não gravei o estado para o painel."
  # Para só o pipeline; o bot nunca é tocado aqui.
  dc stop "${etapas[@]}" fila >/dev/null 2>&1 || true
}
trap encerrar EXIT

dc up -d --no-build fila
for _ in $(seq 20); do pendentes >/dev/null 2>&1 && break; sleep 1; done

falhou=0
if [ "${1:-}" != "--so-etapas" ]; then
  dc run --rm --no-deps ingestao || { falhou=1; echo "A ingestão falhou; sigo com o que já está na fila."; }
fi

n=$(pendentes)
echo "Mensagens na fila: $n"
if [ "$n" -gt 0 ]; then
  dc up -d --no-build --no-deps "${etapas[@]}"
  ids=$(dc ps -aq "${etapas[@]}")
  for codigo in $(docker wait $ids); do [ "$codigo" = 0 ] || falhou=1; done
  sobra=$(pendentes)
  [ "$sobra" = 0 ] || echo "Ficaram $sobra mensagens para a próxima rodada."
fi

# Opcional: URL de push do Uptime Kuma, para avisar se a rodada do dia não aconteceu.
if [ "$falhou" = 0 ] && [ -n "${KUMA_PUSH_URL:-}" ]; then curl -fsS -o /dev/null "$KUMA_PUSH_URL" || true; fi
exit "$falhou"
