# Timóteo IA no homelab

Roda o bot e o pipeline de produção em Docker, no servidor de casa, no lugar de ECS, SQS,
EventBridge e SSM. O banco continua no Supabase da nuvem. O código dos workers é o mesmo.

| AWS | Homelab |
|---|---|
| ECS Service do bot | serviço `bot`, sempre ligado |
| ECS Services de etapa + autoscaling | `rodar-pipeline.sh`: sobe as etapas só se houver vídeo na fila |
| SQS + DLQ | ElasticMQ (`fila`), fala o protocolo do SQS; `AWS_ENDPOINT_URL_SQS` aponta pra ele |
| EventBridge (5h) | `giom-pipeline.timer` (08:00 UTC) |
| SSM | `segredos/*.json`, montados como `appsettings.Production.json` |
| ECR + deploy pelo Actions | `giom-atualizar.timer`: compila a master depois do CI verde |

## Instalação

```bash
git clone https://github.com/maurofneto/GiomCaptionVideos ~/opt/giom
cd ~/opt/giom/infra/homelab
./exportar-segredos.sh                       # pede login da AWS; não mostra valores
COMPOSE_PARALLEL_LIMIT=1 docker compose --profile pipeline build
mkdir -p ~/.config/systemd/user && cp systemd/* ~/.config/systemd/user/
systemctl --user daemon-reload
```

Os timers são do usuário: `loginctl show-user $USER -p Linger` precisa dizer `yes`, senão eles
param quando a sessão fecha.

## Virada

O Telegram só aceita um processo por token, e duas ingestões no mesmo banco processariam vídeos em
dobro. **Pare a AWS antes de ligar aqui.**

1. AWS: `giom-agenteinstituto-service` com `desiredCount=0`; schedules `giom-ingestao-daily` e
   `giom-ingestao-dev-daily` em `DISABLED`; filas de prod vazias.
2. Homelab: `docker compose up -d bot` e `docker compose logs -f bot`; mandar uma pergunta ao bot.
3. `./rodar-pipeline.sh` uma vez, à mão.
4. `systemctl --user enable --now giom-pipeline.timer giom-atualizar.timer`

**Voltar:** `docker compose stop bot`, `systemctl --user disable --now giom-pipeline.timer`,
`desiredCount=1` e schedule `ENABLED`. Nada foi apagado na AWS.

Depois da virada, crie a variável de repositório `DEPLOY_AWS=false`: o CI segue aplicando as
migrations e deixa de publicar no ECS.

## Operação

- Painel Giom: `giom-estado.timer` roda `estado.py` a cada 5 minutos e grava serviços, filas, última
  rodada e erros na tabela `homelab_estado` do Supabase (`systemctl --user enable --now giom-estado.timer`)
- Rodada à mão: `./rodar-pipeline.sh`; só o que já está na fila: `./rodar-pipeline.sh --so-etapas`
- Fila: `python3 -I pendentes.py` e `python3 -I pendentes.py --dlq` (com a `fila` no ar)
- DLQ: no fim de cada rodada, `estado.py` apaga as mensagens de vídeos já concluídos; o que sobra é
  vídeo ainda com problema
- Logs: `journalctl --user -u giom-pipeline` e `docker compose --profile pipeline logs <etapa>`
- Aviso se a rodada não acontecer: `KUMA_PUSH_URL=...` no `.env`

**Reconexão do YouTube:** a página `web/reconexao` ainda grava no SSM. Depois de reconectar um canal
ou trocar cookies, rode `./exportar-segredos.sh` de novo.
