"""Conta as mensagens da fila local (visíveis, em retry e adiadas). Com --dlq, conta só as DLQ."""
import re
import sys
import urllib.parse
import urllib.request

BASE = "http://127.0.0.1:9324/"


def chamar(**parametros):
    url = BASE + "?" + urllib.parse.urlencode(parametros)
    abrir = urllib.request.build_opener(urllib.request.ProxyHandler({})).open
    with abrir(url, timeout=5) as resposta:
        return resposta.read().decode()


total = 0
for fila in re.findall(r"<QueueUrl>([^<]+)</QueueUrl>", chamar(Action="ListQueues")):
    if fila.endswith("-dlq") != ("--dlq" in sys.argv):
        continue
    xml = chamar(Action="GetQueueAttributes", QueueUrl=fila, **{"AttributeName.1": "All"})
    total += sum(int(n) for n in re.findall(r"<Name>ApproximateNumberOfMessages\w*</Name>\s*<Value>(\d+)</Value>", xml))
print(total)
