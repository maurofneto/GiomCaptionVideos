"""Grava no Supabase (tabela homelab_estado) o estado que o Painel Giom mostra: serviços, filas, última
rodada e erros dos logs. Roda a cada 5 minutos (giom-estado.timer) e no fim de cada rodada, com
--rodada INICIO CODIGO MENSAGENS. No fim da rodada também tira das DLQs as mensagens de vídeos que já
foram concluídos, para que DLQ com mensagem signifique vídeo ainda com problema. Guarda o que precisa lembrar em .estado.json."""
import datetime
import fcntl
import json
import os
import re
import subprocess
import sys
import urllib.parse
import urllib.request
import xml.etree.ElementTree as ET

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


def chamar(**p):
    with direto(SQS + "?" + urllib.parse.urlencode(p), timeout=5) as r:
        return r.read().decode()


def concluidos(ids):
    """Quais destes vídeos já passaram por todas as etapas (video.processed_at)."""
    feitos, ids = set(), sorted(ids)
    for i in range(0, len(ids), 100):
        caminho = "/rest/v1/video?select=id&processed_at=not.is.null&id=in.(%s)" % ",".join(ids[i:i + 100])
        with urllib.request.urlopen(supabase(caminho), timeout=30) as r:
            feitos.update(v["id"] for v in json.load(r))
    return feitos


def id_do_video(corpo):
    try:
        v = json.loads(corpo)["Video"]["Id"]
    except (ValueError, KeyError, TypeError):
        return None
    return v if isinstance(v, str) and re.fullmatch(r"[\w-]+", v, re.ASCII) else None


def limpar_dlq():
    """Apaga das DLQs só o que é de vídeo concluído; o resto fica onde está."""
    removidas = 0
    for url in re.findall(r"<QueueUrl>([^<]+)</QueueUrl>", chamar(Action="ListQueues")):
        if not url.endswith("-dlq"):
            continue
        lidas = {}  # recibo -> id do vídeo (None se a mensagem não for reconhecida)
        try:
            # Escondidas por 2 minutos, para cada uma ser lida uma vez só.
            for _ in range(200):
                xml = ET.fromstring(chamar(Action="ReceiveMessage", QueueUrl=url, MaxNumberOfMessages=10,
                                           VisibilityTimeout=120))
                novas = [{c.tag.split("}")[-1]: c.text for c in m} for m in xml.iter()
                         if m.tag.split("}")[-1] == "Message"]
                if not novas:
                    break
                lidas.update((m["ReceiptHandle"], id_do_video(m["Body"])) for m in novas)
            feitos = concluidos({v for v in lidas.values() if v}) if lidas else set()
            for recibo, video in list(lidas.items()):
                if video in feitos:
                    chamar(Action="DeleteMessage", QueueUrl=url, ReceiptHandle=recibo)
                    del lidas[recibo]
                    removidas += 1
        finally:
            for recibo in lidas:  # devolve o que ficou, já visível para a contagem
                chamar(Action="ChangeMessageVisibility", QueueUrl=url, ReceiptHandle=recibo, VisibilityTimeout=0)
    return removidas


def filas():
    """None com a fila desligada: o painel segue com a última contagem."""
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


def supabase(caminho, dados=None, **cabecalhos):
    with open(os.path.join(AQUI, "segredos", "agenteinstituto.json")) as f:
        chave = json.load(f)["Supabase:SecretKey"]
    return urllib.request.Request(URL + caminho, data=dados,
                                  headers={"apikey": chave, "Authorization": "Bearer " + chave, **cabecalhos})


def gravar(linhas):
    pedido = supabase("/rest/v1/homelab_estado?on_conflict=chave", json.dumps(linhas).encode(),
                      **{"Content-Type": "application/json", "Prefer": "resolution=merge-duplicates,return=minimal"})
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
    if sys.argv[1:2] == ["--rodada"]:
        try:
            print("DLQ: removidas", limpar_dlq(), "mensagens de vídeos concluídos.")
        except (OSError, ValueError, KeyError, ET.ParseError) as e:
            print("Não limpei a DLQ:", type(e).__name__)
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
