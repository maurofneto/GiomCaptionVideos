"""Grava no Supabase (tabela homelab_estado) o estado que o Painel Giom mostra: serviços, filas, última
rodada e erros dos logs. Roda a cada 5 minutos (giom-estado.timer) e no fim de cada rodada, com
--rodada INICIO CODIGO MENSAGENS. Guarda o que precisa lembrar em .estado.json."""
import datetime
import fcntl
import json
import os
import re
import subprocess
import sys
import urllib.parse
import urllib.request

AQUI = os.path.dirname(os.path.abspath(__file__))
MEMORIA = os.path.join(AQUI, ".estado.json")
SQS = "http://127.0.0.1:9324/"
URL = os.environ.get("SUPABASE_URL", "https://rhjsjfbegtusucunkgav.supabase.co")
SERVICOS = ["bot", "fila", "ingestao", "transcricao", "resumo", "categorizacao", "embedding", "orquestracao"]
MAX_ERROS, DIAS = 300, 30
LINHA_ERRO = re.compile(r"(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d)\S* \[(?:ERR|FTL)\] (.*)")

direto = urllib.request.build_opener(urllib.request.ProxyHandler({})).open


def rodar(*comando):
    r = subprocess.run(comando, capture_output=True, text=True, timeout=60)
    return r.stdout + r.stderr if r.returncode == 0 else ""


def servicos():
    """Um contêiner por serviço; a ingestão roda com --rm, então só existe durante a rodada."""
    ids = rodar("docker", "ps", "-aq", "--filter", "label=com.docker.compose.project=giom").split()
    achados = {}
    for c in json.loads(rodar("docker", "inspect", *ids) or "[]") if ids else []:
        nome, s = c["Config"]["Labels"].get("com.docker.compose.service"), c["State"]
        rodando = s["Running"]
        if nome in achados and not rodando:
            continue
        ligou = not s["StartedAt"].startswith("0001")
        achados[nome] = {"id": c["Id"], "estado": "rodando" if rodando else "parado" if ligou else "nunca ligou",
                         "desde": (s["StartedAt"] if rodando else s["FinishedAt"])[:19] + "Z" if ligou else None,
                         "codigo": None if rodando or not ligou else s["ExitCode"]}
    return achados


def filas():
    """None com a fila desligada: o painel segue com a última contagem."""
    def chamar(**p):
        with direto(SQS + "?" + urllib.parse.urlencode(p), timeout=5) as r:
            return r.read().decode()
    try:
        saida = []
        for url in re.findall(r"<QueueUrl>([^<]+)</QueueUrl>", chamar(Action="ListQueues")):
            xml = chamar(Action="GetQueueAttributes", QueueUrl=url, **{"AttributeName.1": "All"})
            a = dict(re.findall(r"<Name>(\w+)</Name>\s*<Value>(\d+)</Value>", xml))
            nome, n = url.rsplit("/", 1)[-1], "ApproximateNumberOfMessages"
            saida.append({"fila": nome, "dlq": nome.endswith("-dlq"), "visiveis": int(a.get(n, 0)),
                          "em_voo": int(a.get(n + "NotVisible", 0)), "atrasadas": int(a.get(n + "Delayed", 0))})
        return sorted(saida, key=lambda f: f["fila"])
    except OSError:
        return None


def erros(achados, antigos, desde, agora):
    textos = {n: rodar("docker", "logs", "--since", desde, c["id"]) for n, c in achados.items()
              if n in SERVICOS and n not in ("fila", "ingestao")}
    # Os logs da ingestão somem com o contêiner; ficam no journal da rodada.
    textos["ingestao"] = rodar("journalctl", "--user", "-u", "giom-pipeline", "-o", "cat",
                               "--since", desde.replace("T", " ").replace("Z", " UTC"))
    vistos = {(e["servico"], e["em"], e["mensagem"]): e for e in antigos}
    for nome, texto in textos.items():
        for em, msg in LINHA_ERRO.findall(texto):
            e = {"servico": nome, "em": em.replace(" ", "T") + "Z", "mensagem": msg[:600]}
            vistos[(nome, e["em"], e["mensagem"])] = e
    corte = iso(agora - datetime.timedelta(days=DIAS))
    return sorted((e for e in vistos.values() if e["em"] >= corte), key=lambda e: e["em"])[-MAX_ERROS:]


def gravar(linhas):
    with open(os.path.join(AQUI, "segredos", "agenteinstituto.json")) as f:
        chave = json.load(f)["Supabase:SecretKey"]
    pedido = urllib.request.Request(
        URL + "/rest/v1/homelab_estado?on_conflict=chave", data=json.dumps(linhas).encode(), method="POST",
        headers={"apikey": chave, "Authorization": "Bearer " + chave, "Content-Type": "application/json",
                 "Prefer": "resolution=merge-duplicates,return=minimal"})
    urllib.request.urlopen(pedido, timeout=30).close()


def iso(t):
    return t.strftime("%Y-%m-%dT%H:%M:%SZ")


def main():
    trava = open(os.path.join(AQUI, ".estado.lock"), "w")
    fcntl.flock(trava, fcntl.LOCK_EX)
    try:
        with open(MEMORIA) as f:
            memoria = json.load(f)
    except (OSError, ValueError):
        memoria = {}
    agora = datetime.datetime.now(datetime.timezone.utc)
    achados = servicos()
    novo = {"servicos": [{"servico": n, **{k: v for k, v in achados.get(
        n, {"estado": "sem contêiner", "desde": None, "codigo": None}).items() if k != "id"}} for n in SERVICOS]}
    f = filas()
    if f is not None:
        novo["filas"] = f
    if sys.argv[1:2] == ["--rodada"]:
        inicio, codigo, mensagens = sys.argv[2:5]
        novo["rodada"] = {"inicio": inicio, "fim": iso(agora), "codigo": int(codigo), "mensagens": int(mensagens)}
    desde = memoria.get("lido_ate") or iso(agora - datetime.timedelta(days=1))
    # Sobreposição de um minuto: as repetidas caem na chave.
    novo["erros"] = erros(achados, memoria.get("erros", []), desde, agora)

    # "servicos" vai sempre (é o sinal de vida); o resto, só quando muda ou foi medido agora.
    linhas = [{"chave": k, "dados": v, "atualizado_em": iso(agora)} for k, v in novo.items()
              if k != "erros" or v != memoria.get("erros")]
    gravar(linhas)
    memoria = {"lido_ate": iso(agora - datetime.timedelta(minutes=1)), "erros": novo["erros"]}
    with open(MEMORIA + ".novo", "w") as arq:
        json.dump(memoria, arq, ensure_ascii=False)
    os.replace(MEMORIA + ".novo", MEMORIA)
    print("Gravado:", ", ".join(l["chave"] for l in linhas))


if __name__ == "__main__":
    main()
