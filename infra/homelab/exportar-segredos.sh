#!/usr/bin/env bash
# Copia os segredos de prod do SSM para segredos/*.json, sem mostrar nenhum valor.
# Pede login da AWS no navegador. A sessão fica só no contêiner e some no fim.
set -euo pipefail
cd "$(dirname "$0")"
umask 077
mkdir -p segredos
tmp=$(mktemp -d); trap 'rm -rf "$tmp"' EXIT

docker run --rm -it --entrypoint bash -v "$tmp:/saida" -e DONO="$(id -u):$(id -g)" amazon/aws-cli:2.44.11 -c '
  set -e
  umask 077
  export AWS_REGION=us-east-1 AWS_PAGER=
  aws login --remote
  for p in agenteinstituto canais pipeline; do
    aws ssm get-parameters-by-path --path "/giom/prod/$p/" --recursive --with-decryption --output json > "/saida/$p.json"
  done
  chown -R "$DONO" /saida'

python3 -I - "$tmp" segredos <<'PY'
import json, os, sys
origem, destino = sys.argv[1:]
conf = {}
for p in ("agenteinstituto", "canais", "pipeline"):
    prefixo = f"/giom/prod/{p}/"
    params = json.load(open(f"{origem}/{p}.json"))["Parameters"]
    if not params:
        sys.exit(f"Nenhum segredo encontrado em {prefixo}")
    conf[p] = {x["Name"][len(prefixo):].replace("/", ":"): x["Value"] for x in params}
conf["transcricao"] = {**conf["pipeline"], **conf["canais"]}  # mesma ordem de Secrets:Aws:Paths
for nome, valores in conf.items():
    caminho = f"{destino}/{nome}.json"
    with open(caminho + ".novo", "w") as f:
        json.dump(valores, f, ensure_ascii=False, indent=1)
    os.replace(caminho + ".novo", caminho)
    print(f"{caminho}: {len(valores)} chaves ({', '.join(sorted(valores))})")
PY
