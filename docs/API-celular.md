# API do servidor local (PC → celular)

O app do PC liga um servidor HTTP + WebSocket na rede local quando o usuário marca
**Configurações → Celular → Permitir controlar pelo celular**. JSON em camelCase, enums como texto.

| Item | Valor |
|---|---|
| Porta TCP (HTTP e WebSocket) | 5577 (configurável) |
| Porta UDP de descoberta | 5578 (fixa desde a 3.11; antes era a porta TCP + 1) |
| Autenticação | header `X-Token: <token>` (no WebSocket também `?token=`) |
| Quem pode conectar | só endereços de rede privada (10.x, 172.16–31.x, 192.168.x, link-local) |
| Identidade (3.11+) | toda resposta traz `X-CV-Id` (identidade fixa deste sistema) e `X-CV-Os` (`Windows` ou `Linux`), inclusive o `401` e o WebSocket |

## Identidade do sistema (3.11+)

Cada instalação do programa cria uma vez uma identidade (16 letras/números, guardada no config.json como `RemoteId`).
O Windows e o Linux do mesmo PC usam o mesmo endereço e a mesma porta, mas têm identidades e pareamentos
diferentes. O celular guarda um pareamento por identidade:

- `401` com `X-CV-Id` diferente do PC em uso = o outro sistema (ou outro PC) está respondendo no endereço.
  Se o celular já pareou com ele, usa aquele token sem pedir código; se não, pede o código uma vez.
- Se o PC não responde no endereço guardado, o celular procura pela identidade (`GET /api/info` nos endereços
  conhecidos e `CV_DISCOVER`) e passa a usar o endereço novo (IP mudou, cabo ↔ Wi‑Fi).
- Pareamento antigo (sem identidade): continua valendo pelo endereço; na primeira conexão aceita, o celular
  passa a guardá-lo pela identidade que veio no cabeçalho.
- O pareamento é gravado no config.json na hora (antes esperava 1,5 s: reiniciar logo depois perdia).

## Pareamento

1. O PC mostra um código de 6 dígitos em Configurações → Celular.
2. O app chama `POST /api/pair` com `{"code":"123456","device":"Galaxy S25 Ultra"}`.
3. Resposta `200 {"token":"...","name":"<nome do PC>","id":"<identidade>","os":"Windows|Linux"}`. O app guarda o token (pela identidade).

- Código errado: `401`. Após 5 erros seguidos do mesmo IP: `429` por 60 s.
- Cada código vale para um celular: depois de um pareamento ele muda.
- O PC guarda só o hash SHA-256 do token. "Desconectar todos os celulares" invalida todos.
- `401` em outra rota: veja o `X-CV-Id`. Se for a identidade do PC em uso, o PC esqueceu o celular (pareie de novo);
  se for outra, é o outro sistema do PC ou outro PC no mesmo endereço (veja "Identidade do sistema").

## Rotas HTTP

| Método e rota | Corpo | Resposta |
|---|---|---|
| `GET /api/info` (sem token) | | `{"app":"ControleVentoinhas","version","name","pairingRequired":true,"id","os"}` (`id`/`os` desde a 3.11) |
| `POST /api/pair` (sem token) | `{"code","device"}` | `{"token","name","id","os"}` |
| `GET /api/status` | | Status (abaixo) |
| `POST /api/profile` | `{"name":"Silencioso"}` | Status; `404` se o perfil não existir |
| `POST /api/pause` | `{"paused":true}` | Status |
| `POST /api/fans/{id}/mode` | `{"mode":"Auto\|Manual\|Curva","manualPercent":60}` | Status; `400` modo inválido; `404` ventoinha |
| `POST /api/profile/next` | | Status; `409` se não houver outro perfil (widget) |

`{id}` vai codificado com `encodeURIComponent` (os IDs têm `/`). `manualPercent` é opcional (0–100).
A troca de modo vale para o perfil ativo e é salva na configuração. Erros têm corpo `{"error":"mensagem"}`.

### Status

```json
{
  "app": "ControleVentoinhas", "version": "2.0.0", "name": "MEU-PC",
  "safetyActive": false, "paused": false,
  "activeProfile": "Equilibrado",
  "profiles": ["BIOS (automático)", "Silencioso", "Equilibrado", "Desempenho"],
  "temps": [{ "id": "virtual:cpu", "label": "Processador (CPU)", "value": 52.3 }],
  "fans": [{ "id": "/lpc/nct6798d/control/0", "name": "CPU Fan", "isGpu": false,
             "rpm": 1200, "applied": 45.0, "mode": "Curva", "manualPercent": 50,
             "status": "Curva · 52 °C", "alert": false }]
}
```

`value`, `rpm` e `applied` podem ser `null` (sensor indisponível, ou ventoinha com a BIOS).
Só as ventoinhas visíveis no PC aparecem. Os limites fixos dos SSDs (aviso/crítico) não entram em `temps`.

Desde a versão 3.5.0 o status também traz (todos opcionais; servidor antigo não manda):

```json
"intervalMs": 1000,
"perf": { "cpuLoad": 37.5, "gpuLoad": 82.0, "ramLoad": 55.0, "cpuClockMhz": 4550, "gpuClockMhz": 1733,
          "cpuPowerW": 65.2, "gpuPowerW": 71.0, "pcPowerW": 189, "fps": 143.2, "frameTimeMs": 6.98, "fpsApp": "cs2",
          "gpuMemClockMhz": 3504, "gpuMemUsedMb": 1536, "gpuMemTotalMb": 4096 },
"disks": [{ "id": "/nvme/0", "name": "Samsung SSD 970 EVO", "lifePercent": 92, "writtenTb": 12.31,
            "temp": 41, "health": "Boa", "alert": false, "reason": null }],
"recording": { "name": "Counter-Strike 2", "seconds": 754 },
"hardware": { "cpu": "AMD Ryzen 7 5700X 8-Core Processor", "gpu": "NVIDIA GeForce GTX 1050 Ti",
              "board": "ROG STRIX B550-F GAMING WIFI II", "ram": "32 GB" }
```

E cada item de `fans` ganha `"role": "intake|exhaust|cpu|gpu|other"`.

- `perf`: uso em %, frequência média dos núcleos, watts (CPU/GPU do sensor ou estimados; `pcPowerW` é a
  estimativa do PC na tomada, a mesma da aba Energia). `fps`/`frameTimeMs`/`fpsApp`: média do último 1 s
  do programa em primeiro plano (ou do jogo sendo gravado), medido pelo ETW (DirectX 9 a 12). `null` sem jogo,
  com OpenGL/Vulkan sem DXGI, ou enquanto nenhum celular está conectado pelo WebSocket (o PC só mede com alguém vendo).
  `gpuMemClockMhz`, `gpuMemUsedMb` e `gpuMemTotalMb` (3.29+): clock da memória da placa de vídeo e VRAM em uso/total.
- `disks`: saúde do SMART, lida a cada 5 min. `health` é "Boa", "Atenção" ou "Crítica"; `reason` explica quando não é boa.
  `lifePercent`/`writtenTb` são `null` em HD ou disco que não informa.
- `recording`: sessão (datalog) sendo gravada agora, ou `null`.
- `hardware`: nomes para o gabinete e os títulos. `ram` é só o total. Pode vir `null` nos primeiros segundos.
- `role`: o PC não guarda a posição da ventoinha; ele deduz pelo nome (que o usuário pode trocar) e pelo sensor:
  placa de vídeo → `gpu`; CPU/pump/bomba/AIO → `cpu`; frente/frontal/entrada/baixo → `intake`;
  traseira/topo/saída → `exhaust`; o resto → `other`.

Desde a versão 3.5.1 o status traz também `"uptimeSec": 11520` (há quanto tempo o Windows está ligado).

Desde a versão 3.6.0 o status traz também `"case"`: as ventoinhas do gabinete para o desenho do fluxo de ar
(fluxo de ar, mapa térmico, pressão e CFM). O celular faz a mesma conta do PC com `ControleVentoinhas/Airflow.cs`.
Sem esse campo (PC antigo) o celular usa o gabinete padrão.

```json
"case": { "fans": [ { "name": "Frente RGB", "side": "Frente", "pos": 0.45, "intake": true, "cfm": 50, "maxRpm": 1200,
  "pressureMm": 1.2, "filter": true, "match": null, "sizeMm": 120 }, … ],
  "ambientC": 26, "leakCm2": 60, "volumeL": 45, "filterLoss": 0.15, "otherWatts": 30 }
```
`side`: Frente, Topo, Tras ou Fundo. `match`: parte do nome da ventoinha lida (null = ligada direto no 12 V).

## Tudo o que o PC tem (versão 3.5.0)

Mesma autenticação (`X-Token`). Respostas em JSON camelCase; datas em ISO local (`2026-11-29T20:10:00`).
Corpos de `POST` com campos opcionais: só muda o que vier. Erros: `{"error":"mensagem"}`.

### Energia

| Rota | Corpo | Resposta |
|---|---|---|
| `GET /api/energy` | | Energia (abaixo) |
| `POST /api/energy/settings` | campos de `prefs` | Energia |
| `POST /api/energy/flag/check` | | `202`; o resultado aparece em `tariff` (`flagBusy` enquanto consulta) |
| `POST /api/energy/ai` | | `202`; o texto aparece em `aiTips` (`aiBusy` enquanto pensa); `409` se a IA não estiver configurada no PC |
| `GET /api/energy/states` | | `{"states":[{"uf","name","company","baseKwh","taxesPercent"}],"flags":[{"id","name","kwh"}]}` |

```json
{
  "now":   { "wallW": 189, "cpuW": 65.2, "gpuW": 71.0, "restW": 40, "lossW": 13.0, "monitorW": 0,
             "cpuSource": "sensor", "gpuSource": "estimado pela carga", "hasGpu": true },
  "tariff": { "kwh": 1.18, "state": "MG", "company": "Cemig", "baseKwh": 0.903, "taxesPercent": 23.5,
              "flag": "verde", "flagName": "Verde", "flagKwh": 0, "flagAuto": true, "flagMonth": "2026-11",
              "flagNext": "verde", "flagChecked": "2026-11-29T15:40:00", "flagBusy": false, "flagError": null },
  "today": { "kwh": 1.23, "cost": 1.45, "onHours": 5.2, "lightHours": 3.1, "avgW": 236, "peakW": 260 },
  "month": { "start": "2026-11-01", "end": "2026-11-30", "kwh": 31.4, "cost": 37.05,
             "forecastKwh": 32.5, "forecastCost": 38.35, "forecastRough": false, "goal": 0 },
  "last30": { "kwh": 30.2, "cost": 35.6, "trackedDays": 30, "perDayKwh": 1.0, "perDayCost": 1.19,
              "onHoursPerDay": 6.1, "lightHoursPerDay": 2.0, "lightShare": 0.31, "peakW": 280 },
  "days": [{ "date": "2026-10-31", "kwh": 1.2, "cost": 1.42, "lightKwh": 0.4, "onHours": 4.5, "peakW": 250 }],
  "games": [{ "name": "Counter-Strike 2", "sessions": 3, "hours": 4.2, "kwh": 0.8, "cost": 0.94, "avgW": 190 }],
  "tips": [{ "level": 1, "title": "…", "detail": "…" }],
  "aiTips": "texto da IA ou null", "aiTipsAt": "2026-11-29T18:00:00", "aiBusy": false, "aiError": null,
  "prefs": { "state": "MG", "tariffKwh": 1.18, "flagAuto": true, "flag": "verde", "billingDay": 1, "monthlyGoal": 0,
             "restWatts": 40, "psuEfficiency": 85, "monitorWatts": 0, "cpuMaxWatts": 76, "gpuMaxWatts": 75 }
}
```

`days` tem sempre 30 itens (do mais antigo até hoje; dias sem medição vêm com `kwh` 0 e `onHours` 0).
`now` é `null` até a primeira leitura; `gpuW`/`gpuSource` são `null` sem placa de vídeo. `tariff` também traz `stateName`.
Em `prefs`, `state: null` (ou `""`) volta para a tarifa digitada; `tariffKwh` só é aceito sem estado (com estado é
ignorado, porque a tarifa é calculada); `flag` só vale com `flagAuto: false`. Faixas: `tariffKwh` 0,05 a 5,
`billingDay` 1 a 28, `monthlyGoal` 0 a 10000, `restWatts` 0 a 300, `psuEfficiency` 50 a 98, `monitorWatts` 0 a 500,
`cpuMaxWatts` 10 a 400, `gpuMaxWatts` 10 a 700 (fora da faixa: `400` com o motivo, e nada muda).
`POST /api/energy/flag/check` devolve `409` sem estado escolhido. Os `202` já trazem a Energia (com `flagBusy`/`aiBusy`).
Tudo é estimativa (só CPU e GPU vêm de sensores).

#### Windows + Linux no mesmo PC (3.19+)

| Rota | Corpo | Resposta |
|---|---|---|
| `GET /api/energy/export` | | `{"id","os","updated","since","machine":["mac",…],"days":[EnergyDay],"games":[…]}`: só os dias DESTE sistema (até 120) |
| `POST /api/energy/import` | o `export` do outro sistema | Energia; `409` se for o mesmo sistema, o mesmo tipo (Linux com Linux) ou outro PC (`machine` sem nenhum MAC em comum) |

No dual boot cada sistema só mede o tempo em que está ligado. O app guarda o `export` de cada sistema e, ao conectar
num deles (no máximo a cada 5 min), manda as cópias dos outros sistemas do mesmo PC para `import`. O PC substitui a cópia
anterior daquele sistema (nunca soma em cima; cópia com `updated` mais velho é ignorada) e soma os dias dela em
`today`, `month`, `last30`, `days` e `games`. `systems` diz quanto foi em cada um (o PC mostra isso no cartão "Gasto por sistema" da aba Energia; `todayCost` e `last30Cost` entram desde o 3.30.0). Sem a cópia do outro sistema a lista só tem o sistema conectado:

```json
"systems": [{ "os": "Linux", "self": true, "monthKwh": 1.54, "monthCost": 1.82, "todayKwh": 0.13, "todayCost": 0.15, "last30Kwh": 1.54, "last30Cost": 1.82, "onHours30": 16.2, "updated": null },
            { "os": "Windows", "self": false, "monthKwh": 3.24, "monthCost": 3.82, "todayKwh": 0.12, "todayCost": 0.14, "last30Kwh": 3.24, "last30Cost": 3.82, "onHours30": 27, "updated": "2026-12-01T02:53:22" }]
```

### Gráficos (histórico ao vivo)

`GET /api/history?minutes=5&points=300` (minutos 1 a 60; pontos 30 a 600):

```json
{ "intervalMs": 1000, "stepMs": 1000, "end": "2026-11-29T20:10:00",
  "series": [
    { "key": "cpu", "label": "CPU", "unit": "°C", "group": "temp", "values": [52.1, null, 53.0] },
    { "key": "t:/lpc/nct6798d/temperature/2", "label": "VRM", "unit": "°C", "group": "temp", "values": [] },
    { "key": "rpm:/lpc/nct6798d/control/0", "label": "CPU Fan", "unit": "RPM", "group": "rpm", "values": [] },
    { "key": "pw:wall", "label": "PC na tomada", "unit": "W", "group": "power", "values": [] } ] }
```

Valores do mais antigo para o mais novo, um a cada `stepMs`; `null` onde não houve leitura.
São as mesmas séries dos gráficos do PC (sensores marcados para o gráfico, ventoinhas com RPM e energia).

### Sessões (datalog)

| Rota | Corpo | Resposta |
|---|---|---|
| `GET /api/sessions` | | Sessões (abaixo) |
| `POST /api/sessions/record` | `{"on":true}` / `{"on":false}` | Sessões (gravar agora / parar) |
| `GET /api/sessions/{id}/pdf` | | o PDF (`application/pdf`); gera na hora se faltar |
| `GET /api/sessions/{id}/csv` | | o datalog (`text/csv`, separador `;`, números com vírgula) |
| `POST /api/sessions/{id}/ai` | | `202`; o texto aparece em `aiText` (`aiBusy` enquanto pensa); `409` sem IA |
| `DELETE /api/sessions/{id}` | | `204` |

```json
{ "recording": { "name": "Counter-Strike 2", "seconds": 754 }, "autoRecord": true,
  "sessions": [{ "id": "20261129-120000 Counter-Strike 2", "name": "Counter-Strike 2", "exe": "cs2",
    "start": "2026-11-29T12:00:00", "seconds": 2520, "duration": "42 min", "profile": "Equilibrado → Desempenho",
    "level": 1, "problems": 1, "energyWh": 132.4, "avgW": 189, "peakW": 241, "cost": 0.16,
    "stats": [{ "label": "CPU", "avg": 71, "max": 87, "unit": "°C" }],
    "findings": [{ "level": 1, "title": "…", "detail": "…" }],
    "aiText": null, "aiBusy": false, "aiError": null, "hasPdf": true }] }
```

`{id}` é o nome da pasta da sessão, com `encodeURIComponent`. `level`: 0 tudo certo, 1 atenção, 2 problema.
Lista as 30 sessões mais novas. `POST /api/sessions/{id}/ai` devolve a sessão (`202`); `DELETE` dá `409` enquanto a IA
analisa aquela sessão. Só sessões terminadas aparecem (a que está gravando vem em `recording`).

### Sensores

| Rota | Corpo | Resposta |
|---|---|---|
| `GET /api/sensors` | | `{"sensors":[Sensor]}` |
| `POST /api/sensors/{id}` | `{"name":"VRM","inChart":true,"alertTemp":90,"alertFull":false,"hidden":false}` | `{"sensors":[...]}` |

```json
{ "id": "/lpc/nct6798d/temperature/2", "label": "VRM", "defaultLabel": "Placa-mãe: VRM MOS", "group": "Placa-mãe",
  "value": 61.0, "inChart": true, "alertTemp": 90, "alertFull": false, "hidden": false, "alertActive": false }
```

`name: null` ou `""` volta ao nome automático (até 40 letras); `alertTemp: null` desliga o aviso (40 a 120 °C).
`hidden: true` também tira do gráfico, como no PC. `value` só vem preenchido para sensores que o PC está lendo
(os do gráfico, das curvas e dos avisos; enquanto uma sessão grava, todos).

### Ventoinhas: curvas e ajustes (perfil ativo)

| Rota | Corpo | Resposta |
|---|---|---|
| `GET /api/fans/{id}` | | Ventoinha (abaixo) |
| `PUT /api/fans/{id}/settings` | o objeto `settings` inteiro | Ventoinha; `400` com o motivo se algo estiver fora da faixa |
| `POST /api/fans/{id}/info` | `{"name":"Frontal","visible":true}` | Ventoinha |
| `GET /api/presets` | | `{"presets":[{"name":"Silenciosa","curve":[{"temp":30,"percent":20}]}]}` |

```json
{ "id": "/lpc/nct6798d/control/0", "name": "CPU Fan", "visible": true, "isGpu": false, "profile": "Equilibrado",
  "rpm": 1200, "applied": 45, "status": "Curva · 52 °C", "calibrated": true, "maxRpm": 1650, "stopPercent": 18, "hwMinPercent": 0,
  "settings": { "mode": "Curva", "manualPercent": 50, "tempSource": "virtual:cpu",
    "curve": [{ "temp": 30, "percent": 25 }, { "temp": 60, "percent": 50 }, { "temp": 80, "percent": 100 }],
    "minPercent": 0, "maxPercent": 100, "rampUp": 8, "rampDown": 2, "hysteresis": 2, "smoothingSec": 3,
    "extraCurves": [{ "tempSource": "virtual:gpu", "curve": [] }], "zeroRpmBelow": null },
  "sources": [{ "id": "virtual:cpu", "label": "Processador (CPU)" }] }
```

Regras: 2 a 12 pontos por curva, temperatura 0 a 110 °C (o PC ordena; dois pontos não podem estar a menos de 1 °C),
porcentagem 0 a 100, `minPercent` ≤ `maxPercent`, rampas 0,5 a 100 %/s, histerese 0 a 15 °C, suavização 0 a 30 s,
até 3 curvas extras, `zeroRpmBelow` null ou 25 a 70 °C, `tempSource` precisa ser um `id` de `sources`.
O `PUT` aceita só os campos que mudaram (o resto fica como está); se algo estiver fora da faixa, nada muda.
`hwMinPercent`: abaixo disso a placa não deixa (o PC sobe sozinho). `stopPercent`: da calibração, a ventoinha para abaixo dele.
Vale para o perfil ativo, igual à tela do PC.

### Overclock da placa de vídeo

| Rota | Corpo | Resposta |
|---|---|---|
| `GET /api/gpuoc` | | Overclock (abaixo) |
| `POST /api/gpuoc/apply` | `{"key":"geral"}` | Overclock; `409` se o perfil não tem ajuste estável |
| `POST /api/gpuoc/reset` | | Overclock (volta ao padrão de fábrica) |
| `POST /api/gpuoc/stop` | | Overclock (para o teste em andamento, volta ao último estável) |

```json
{ "available": true, "why": null, "gpu": "NVIDIA GeForce GTX 1050 Ti", "driver": "566.36", "risksAccepted": true,
  "current": { "coreMhz": 0, "memMhz": 0, "powerPercent": 100, "stock": true },
  "phase": "padrao", "activeKey": null, "autoKey": null,
  "testRunning": false, "testText": null, "testStep": null, "testSteps": null, "testProgress": null, "testWaitingLoad": false,
  "limits": { "coreMin": -200, "coreMax": 200, "memMin": -500, "memMax": 1000, "powerMin": 60, "powerMax": 115 },
  "live": { "tempC": 48, "coreMhz": 1392, "memMhz": 3504, "powerW": 22.5, "utilPct": 3 },
  "profiles": [{ "key": "geral", "name": "Uso geral", "priority": "Equilibrado", "status": "Estável", "suspect": false,
                 "stable": { "coreMhz": 120, "memMhz": 450, "powerPercent": 100 },
                 "target": { "coreMhz": 150, "memMhz": 600, "powerPercent": 100 },
                 "updated": "2026-11-28T21:00:00", "canApply": true }] }
```

Sem placa compatível: `{"available":false,"why":"...","gpu":"..."}`. `phase`: `padrao`, `testando` ou `aplicado`.
`limits`: o que o driver deixa, já dentro dos limites fixos do programa (`null` onde o driver não deixa mexer).
`testStep` começa em 1. `apply` devolve `409` com o motivo quando: os riscos não foram aceitos no PC, tem teste rodando,
o perfil não tem valor estável, ou o PC travou da última vez com ele (`suspect`: só o PC aplica, com confirmação).
Começar um teste novo e aceitar os riscos continua só no PC (alguém precisa estar olhando o jogo).

### Configurações

| Rota | Corpo | Resposta |
|---|---|---|
| `GET /api/settings` | | Configurações (abaixo) |
| `POST /api/settings` | os campos que mudam | igual ao GET; `409` se o Windows não deixar mudar a inicialização |

```json
{ "intervalMs": 1000, "safetyTemp": 85, "safetyHysteresis": 5, "chartMinutes": 5, "showHidden": false,
  "notifyHighTemp": true, "notifyFanStop": true, "theme": "Sistema", "autostart": true,
  "aiProvider": "Gemini", "aiName": "Gemini · gemini-flash-lite-latest", "aiConfigured": true, "restartNeeded": false,
  "cpuShown": "tctl", "cpuOffset": 0, "cpuShownNames": ["Tctl (ponto mais quente)", "CCD1 (chip dos núcleos)", "Soquete (sensor da placa)"],
  "cpuOptions": [{ "id": "tctl", "name": "Tctl", "value": 67.0 }, { "id": "ccd", "name": "CCD1", "value": 61.5 }, { "id": "socket", "name": "Soquete", "value": 45.0 }] }
```

`cpuShown` (PC 3.31): `tctl` (padrão), `ccd` ou `socket`; `cpuOffset`: −30 a 30 °C somados à temperatura da CPU mostrada. Valem só para a tela
(medidor, bandeja e gabinete do PC; no `/api/status` vêm em `cpuShown`, um `{id:"cpu:shown", label, value}`, e `virtual:cpu` continua o Tctl puro porque os alertas do celular comparam com ele); a segurança de 85 °C, as curvas e a Saúde usam sempre o Tctl. `cpuOptions` traz a leitura
de agora de cada opção (`value` é `null` se o sensor não existe), para a pessoa comparar com o Armoury Crate.

`intervalMs`: 250, 500, 1000, 2000 ou 3000. `safetyTemp`: 60 a 100 °C (acima disso todas as ventoinhas vão a 100%).
`safetyHysteresis`: 2 a 20 °C. `chartMinutes`: 1, 5, 10, 30 ou 60. `theme`: `Sistema`, `Claro` ou `Escuro`; vale depois que
o programa reinicia (`restartNeeded: true` até lá). `autostart` pode vir `null` se o Windows não responder.
`aiProvider`, `aiName` e `aiConfigured` são só leitura (a chave da IA só se coloca no PC).

### Assistente de IA

| Rota | Corpo | Resposta |
|---|---|---|
| `GET /api/ai` | | Estado da IA (abaixo) |
| `POST /api/ai/profile` | `{"use":"jogar","priority":"frio","name":"IA · Jogos"}` ou `{"activity":"texto livre","priority":"silencioso"}` | `202` + estado |
| `POST /api/ai/profile/apply` | `{"name":"opcional"}` | Status (o perfil novo já ativo); `409` sem sugestão |
| `POST /api/ai/ask` | `{"question":"Por que a GPU esquenta tanto?"}` | `202` + estado; a resposta vem em `text` |

```json
{ "configured": true, "aiName": "Gemini · gemini-flash-lite-latest", "missing": null,
  "kind": "profile", "busy": false, "request": "Vou jogar jogos pesados por algumas horas.",
  "text": "explicação ou resposta", "at": "2026-11-29T20:30:00", "error": null,
  "suggestion": { "name": "IA · Jogos", "explanation": "…", "applied": false,
    "fans": [{ "id": "/lpc/nct6798d/control/0", "name": "CPU Fan", "summary": "Curva seguindo Processador (CPU) + Placa de vídeo (GPU)",
               "reason": "…", "settings": { "mode": "Curva", "curve": [] } }] } }
```

`use`: `jogar`, `trabalhar`, `renderizar` ou `noite` (ou `activity` com até 500 letras). `priority`: `silencioso`,
`equilibrado` (padrão) ou `frio`. `name` até 40 letras (padrão "IA · Jogos" etc.); um perfil com o mesmo nome é trocado.
Um pedido por vez: `409` se a IA ainda estiver pensando, ou se não estiver configurada no PC. Depois de uma pergunta,
a sugestão de perfil ainda não aplicada continua em `suggestion`. Leva de 10 a 40 s (IA local: minutos).

### App do celular (atualização pela rede)

| Rota | Resposta |
|---|---|
| `GET /api/app` | `{"versionCode":4,"versionName":"2.1.0","size":17360379,"sha256":"..."}`; `404` se o PC não tiver o APK |
| `GET /api/app/apk` | o arquivo (`application/vnd.android.package-archive`, aceita `Range`) |

O PC entrega o `CentralDoPC.apk` que estiver ao lado do `CentralDoPC.exe`. `versionCode`/`versionName` vêm do
`CentralDoPC.apk.json` ao lado (se faltar, vêm `null` e o app compara o `sha256`). `size` e `sha256` o PC calcula.

## Menu do celular (versão 3.5.1)

Mesma autenticação e formato. Servidor antigo responde `404`: o app esconde a tela.

### Perfis

| Rota | Corpo | Resposta |
|---|---|---|
| `GET /api/profiles` | | a lista (abaixo) |
| `POST /api/profiles` | `{"name":"Noite","copyFrom":"Silencioso","activate":false}` | a lista. `copyFrom` ausente = copia o ativo. `409` se o nome já existe (sem diferenciar maiúscula) ou já são 20 perfis; `404` se `copyFrom` não existe |
| `POST /api/profiles/rename` | `{"from":"Noite","to":"Madrugada"}` | a lista. `404` se `from` não existe; `409` se é um perfil do programa ou o nome novo já existe |
| `DELETE /api/profiles/{name}` | | a lista. Nome codificado (`Uri.EscapeDataString`). `409` no perfil ativo e nos perfis do programa |
| `POST /api/profiles/auto` | `{"enabled":true,"game":"Desempenho","night":{"profile":"Silencioso","from":"23:00","to":"07:00"}}` | a lista. Campos opcionais; `game:null` e `night:null` desligam cada troca. `400` se o perfil não existe ou o horário não é `HH:mm` |

Para ativar um perfil continua `POST /api/profile {"name":"..."}`.

```json
{
  "active": "Equilibrado",
  "profiles": [
    { "name": "BIOS (automático)", "summary": "Tudo pela BIOS", "builtin": true, "canRename": false, "canDelete": false },
    { "name": "Equilibrado", "summary": "CPU em curva · 3 ventoinhas em 50% · GPU pela BIOS", "builtin": true, "canRename": false, "canDelete": false },
    { "name": "Meu perfil", "summary": "Tudo em curva", "builtin": false, "canRename": true, "canDelete": true }
  ],
  "auto": { "enabled": true, "game": "Desempenho", "night": { "profile": "Silencioso", "from": "23:00", "to": "07:00" },
            "applied": "Silencioso", "reason": "night" }
}
```

- Perfis do programa (`builtin`): BIOS (automático), Silencioso, Equilibrado e Desempenho. Não dá para renomear
  nem apagar (o programa cria de novo ao abrir); dá para duplicar e mexer na cópia.
- `summary`: as ventoinhas visíveis agrupadas pelo modo ("pela BIOS", "em 50%", "em curva").
- Troca automática: quando um jogo abre (o mesmo detector das sessões) troca para `game` e volta ao perfil
  anterior quando fecha. Entre `from` e `to` (pode passar da meia-noite) troca para `night.profile`. O jogo vence a noite.
  Se a pessoa trocar o perfil na mão no meio, o PC não volta por cima. `applied`/`reason` (`game` ou `night`)
  dizem se a troca automática está valendo agora (`null` quando não). O PC mostra um aviso perto do relógio a cada troca.
- Perfil por jogo (3.25): `POST /api/profiles/auto {"games":[{"exe":"eldenring","name":"Elden Ring","profile":"Desempenho"}]}`
  troca a lista inteira (`[]` apaga). `exe` é o nome do programa sem pasta (o `.exe` é tirado), `name` é opcional.
  Até 40 jogos; `400` se o perfil não existe. O perfil do jogo vence `game` (que vira o perfil geral de jogo).
  Na resposta, `auto.games` (os com perfil próprio) e `auto.seen` (até 20 jogos que o PC viu abrir, o mais recente
  primeiro, cada um com `profile` = o perfil próprio ou `null`). Renomear um perfil leva os jogos junto; apagar tira os jogos dele.

### Ligar e desligar

| Rota | Corpo | Resposta |
|---|---|---|
| `GET /api/power` | | o estado (abaixo) |
| `POST /api/power` | `{"action":"sleep"}` (`sleep`, `lock`, `restart`, `shutdown`, `cancel`) | `202` com o estado |
| `POST /api/power/schedule` | `{"shutdownAt":"01:00","skipIfGame":true,"afterIdleNetwork":false,"skipTimer":false}` | o estado. Campos opcionais; `shutdownAt:null` desliga o horário; `skipTimer` (3.27) tira o aviso de 30 s dos comandos |

```json
{
  "uptimeSec": 11520, "os": "Windows 11", "name": "FREITAS04",
  "mac": "A8:A1:59:3C:0F:22", "broadcast": "192.168.0.255", "wired": true, "adapter": "Realtek Gaming 2.5GbE",
  "gameRunning": false,
  "pending": { "action": "shutdown", "at": "2026-11-29T23:10:30", "secondsLeft": 24, "reason": "Pedido pelo celular." },
  "schedule": { "shutdownAt": "01:00", "skipIfGame": true, "afterIdleNetwork": false, "skipTimer": false },
  "network": null
}
```

- `sleep` suspende 1,5 s depois de responder. `lock` bloqueia a tela na hora.
- `restart`/`shutdown` abrem um aviso no PC ("O PC vai desligar em 30 s") com Cancelar e Desligar agora;
  `pending` mostra a contagem e `cancel` cancela pelo celular. O desligamento não força o fechamento de programas
  com trabalho não salvo (o Windows pode pedir para salvar).
- `mac`/`broadcast`: a placa de rede que tem o IP por onde o celular falou com o PC (para o Wake-on-LAN do celular).
  `wired` diz se é cabo; pelo Wi-Fi o Wake-on-LAN normalmente não funciona. Qualquer um pode vir `null`.
- `skipTimer` (3.27, padrão `false`): **"Executar ações de energia sem o aviso de 30 s"**. Ligado, `restart`, `shutdown` e `POST /api/bootswitch`
  rodam logo depois da confirmação do aparelho: o PC espera só **2 s** (para a resposta HTTP chegar antes de a rede cair) e `pending`
  aparece com `secondsLeft` ≤ 2; `cancel` ainda cancela nesses 2 s. Vale só para os comandos (celular, relógio e janela do PC): o desligamento
  agendado, o timer e o fim do download continuam com o aviso de 30 s. Quem lê o `schedule.skipTimer` deve esconder o "cancele em 30 s" e pedir
  a confirmação no próprio aparelho (2 etapas ou 3 s). A configuração é única do PC (celular e relógio leem e mudam pela mesma rota).
- `shutdownAt`: desliga todo dia nesse horário (com o mesmo aviso de 30 s). `skipIfGame`: não desliga sozinho
  com um jogo aberto (vale para o horário e para o fim do download).
- `afterIdleNetwork`: desliga quando a internet ficar parada (menos de 150 KB/s recebidos) por 10 minutos seguidos.
  Vale uma vez só e não fica salvo (desliga sozinho depois de disparar ou se o programa reiniciar). Enquanto está
  ligado, `network` traz `{"downKBps":12.3,"idleSec":300}` (`downKBps` é `null` até a primeira medida, uns 20 s).

## Clima lá fora (versão 3.14.0)

O PC busca a temperatura de fora no Open-Meteo (grátis, sem chave) a cada 15 min (5 min depois de um erro),
para a cidade em `Clima` do config.json (padrão Santa Luzia/MG). Nos dias quentes as curvas sobem: reforço =
`maxBoost × (temp − threshold) / 8`, de 0 até o máximo, arredondado, só no modo Curva, sem passar de 100% nem do
máximo de cada ventoinha. Leitura com mais de 3 h não conta. O status traz `clima` (mesmo formato abaixo; null em PC antigo)
e o `status` de cada ventoinha ganha `· clima +N%`.

| Método | Rota | Corpo | Resposta |
|---|---|---|---|
| GET | `/api/clima` | — | `ClimaDto` |
| POST | `/api/clima` | `{"enabled"?, "adjustCurves"?, "threshold"? (18–40), "maxBoost"? (0–30)}` | `ClimaDto` (400 fora da faixa) |
| POST | `/api/clima/refresh` | — | 202 `ClimaDto` (409 com o clima desligado) |

`ClimaDto`: `{enabled, adjustCurves, threshold, maxBoost, city, temp?, apparent?, humidity?, code? (WMO), description?,
isDay?, todayMax?, todayMin?, when?, boost, hot, error?}`. `boost` = pontos de % somados agora; `hot` = a máxima de hoje
passa do limite.

## Luzes RGB (versão 3.12.0)

As luzes da placa-mãe (ASUS Aura) e o que estiver no conector ARGB, pelo **OpenRGB** com o servidor SDK
(TCP 6742, no Windows e no Linux). A Central do PC conversa direto com o OpenRGB (protocolo 3) e pode abrir
o OpenRGB sozinha (`--server`). Mesma autenticação; servidor antigo responde `404`: o app mostra o aviso para atualizar o PC.

| Rota | Corpo | Resposta |
|---|---|---|
| `GET /api/rgb` | | o estado (abaixo) |
| `POST /api/rgb` | qualquer campo das preferências (abaixo), só muda o que vier | o estado. `400` com o motivo se algo for inválido |
| `POST /api/rgb/device` | `{"device":"<key>","included":false}` | o estado. Tira (ou devolve) um aparelho do controle da Central |
| `POST /api/rgb/zone` | `{"device":"<key>","zone":1,"leds":60}` | o estado. Quantos LEDs tem um conector ARGB (o OpenRGB guarda). `409` se não der |
| `POST /api/rgb/reconnect` | | o estado. Procura o OpenRGB de novo na hora |
| `POST /api/rgb/armoury/stop` | | o estado. Só Windows: para o serviço de luzes da Armoury Crate (`LightingService`), que briga com o OpenRGB. `409` com o motivo se não der |

Preferências (`POST /api/rgb`):

- `enabled`: a Central controla as luzes. Desligar devolve cada aparelho ao modo em que estava.
- `effect`: `Free` (livre: a Central não mexe, só copia a cor da placa para o desenho), `Off`, `Static`,
  `Breathing`, `Temperature` (azul → verde → amarelo → vermelho pela temperatura de `tempSource`) ou `Wave`
  (onda do vermelho ao azul e volta, sem rosa nem roxo).
- `color` (`#RRGGBB`), `brightness` e `speed` (0 a 100).
- `tempSource`: `virtual:max`, `virtual:cpu`, `virtual:gpu` ou o id de um sensor.
- `alertFlash`: pisca em vermelho enquanto houver aviso de temperatura ou ventoinha parada.
- `nightOff`, `nightFrom`, `nightTo` (`HH:mm`, pode passar da meia-noite): apaga as luzes à noite.
- `caseMirror`: o desenho do gabinete (PC e celular) mostra as cores das luzes de verdade.
- `startOpenRgb`, `host`, `port`, `openRgbPath` (`null` = procurar sozinho): onde está o OpenRGB.

```json
{
  "enabled": true, "effect": "Static", "color": "#009739", "brightness": 100, "speed": 50,
  "tempSource": "virtual:max", "alertFlash": true, "nightOff": false, "nightFrom": "23:00", "nightTo": "07:00",
  "caseMirror": true, "startOpenRgb": true, "host": "127.0.0.1", "port": 6742, "openRgbPath": null,
  "state": "connected", "message": "Conectado ao OpenRGB · controlando 1 de 1 aparelho(s)", "controlling": true, "protocol": 3,
  "temp": 52.0, "alertNow": false, "nightNow": false, "live": "#009739", "armouryRunning": false, "windows": true,
  "devices": [ { "key": "ASUS ROG STRIX B550-F GAMING WIFI II|HID: /dev/hidraw3", "name": "ASUS ROG STRIX B550-F GAMING WIFI II",
    "type": "Placa-mãe", "included": true, "leds": 65, "mode": "Static",
    "zones": [ { "index": 0, "name": "Aura Mainboard", "leds": 5, "min": 5, "max": 5 },
               { "index": 1, "name": "Aura Addressable 1", "leds": 60, "min": 0, "max": 120 } ] } ],
  "effects": [ { "id": "Static", "name": "Cor fixa", "hint": "…" } ],
  "presets": [ { "name": "Verde Brasil", "color": "#009739" } ],
  "tempSources": [ { "id": "virtual:max", "label": "A maior (processador ou placa de vídeo)" } ]
}
```

- `state`: `off`, `starting`, `missing` (OpenRGB não instalado), `noServer` (aberto sem o servidor SDK),
  `searching`, `connected` ou `error`. `message` explica em português.
- `live`: cor do primeiro LED agora. `mode`: o modo do aparelho no OpenRGB agora. `type` já vem em português
  (Placa-mãe, Memória RAM, Teclado…). `key` é nome + local no OpenRGB, para `/api/rgb/device` e `/api/rgb/zone`.
- Um conector ARGB com `min` menor que `max` pode mudar de tamanho; o OpenRGB começa o "Aura Addressable" com 0 LEDs,
  então a Central põe 60 na primeira vez (senão nada acende nele).

Desde a 3.12.0 o status traz também `"rgb"` (ou `null` com o RGB desligado ou `caseMirror` desligado):

```json
"rgb": { "effect": "Wave", "color": "#00B4FF", "brightness": 1.0, "speed": 0.45, "temp": null,
         "alert": false, "dark": false, "clock": 81234.512 }
```

O celular calcula as mesmas cores com `ControleVentoinhas/RgbLook.cs` (`CaseLights`) para as luzes do desenho.
`brightness`/`speed` vão de 0 a 1; `alert` = piscando no aviso; `dark` = apagado à noite. `clock` é o relógio do PC
em segundos: o celular acerta o seu por ele, e o Respirar e a Onda do desenho ficam no mesmo passo dos LEDs.

## Fora de casa pelo Tailscale (versão 3.17.0)

O celular usa o app pelos dados móveis (ou o Wi‑Fi de outro lugar) pelo Tailscale, sem porta aberta no roteador.

- O servidor só aceita um pedido que não é da rede de casa se ele chegou **pela placa do Tailscale**: endereço de
  origem e de destino em 100.64.0.0/10 ou fd7a:115c:a1e0::/48, e o destino é um endereço de uma placa com
  "tailscale" no nome/descrição. Um 100.x do CGNAT da operadora direto no PC não vale. Fora disso: 403.
- Só com `RemoteAway` ligado (padrão: ligado; Configurações › Celular › "Também fora de casa"). O token continua exigido.
- Windows: regra extra de firewall "Central do PC (celular fora de casa)" (perfil qualquer, TCP da porta, só de
  100.64.0.0/10 e fd7a:115c:a1e0::/48). Desligar a chave apaga a regra e derruba quem está conectado pelo Tailscale.
- `GET /api/remote` → `{"away":true,"via":"lan|tailscale|local","port":5577,"tailscale":{"installed":true,"running":true,"ip":"100.101.102.103","ipv6":"fd7a:..."}}`
- `POST /api/remote {"away":true|false}` → mesmo formato.
- O celular aprende `ip`/`ipv6` no Wi‑Fi de casa (a cada 10 min) e só tenta endereços 100.x com o Tailscale ligado
  no celular (VPN com endereço do Tailscale). Volta sozinho para o endereço de casa quando o Wi‑Fi aparece.
- Compressão (3.17): respostas HTTP JSON/CSV em gzip (`Accept-Encoding: gzip`) e WebSocket com permessage-deflate
  (status de ~3,3 KB vira ~100 B). Com o app aberto, ~0,6 MB por hora.

## WebSocket `GET /ws?token=...`

- O servidor envia `{"type":"status","data":{...Status...}}` logo ao conectar e a cada leitura (padrão 1 s).
- O cliente pode enviar:
  - `{"type":"setProfile","name":"Desempenho"}`
  - `{"type":"setPause","paused":true}`
  - `{"type":"setFanMode","id":"/lpc/...","mode":"Manual","manualPercent":60}`
  - `{"type":"cycleProfile"}`: próximo perfil da lista (pula "BIOS (automático)"), para o widget.
  - `{"type":"setRate","ms":250}`: intervalo mínimo entre status para este celular (250 a 10000 ms; 0 volta ao normal).
    O servidor nunca manda mais rápido do que o PC lê (`intervalMs`). Vale até o socket fechar.
  - `{"type":"ping"}`
- Falhas voltam como `{"type":"error","message":"..."}`. O resultado de um comando chega no próximo `status`.

## Descoberta (UDP)

Envie o texto `CV_DISCOVER` em broadcast para a porta 5578. Cada PC responde
`{"app":"ControleVentoinhas","name":"MEU-PC","port":5577,"version":"3.11.0","id":"9f2c...","os":"Windows"}` para o endereço de origem.
`port` é a porta TCP de verdade (mesmo se o usuário trocou). No Windows a resposta não para mais depois que um
celular fecha a busca (o erro "porta inalcançável" do Windows derrubava a descoberta até reabrir o programa).

## QR code de pareamento

Com o servidor ligado, Configurações → Celular mostra um QR code com este link:

```
cventoinhas://pair?hosts=192.168.0.15,10.0.0.5&port=5577&code=123456&name=MEU-PC&id=9f2c00aa11bb22cc&os=Windows
```

- `id` e `os` (3.11+): identidade e sistema. Com `id`, o app só aceita um endereço da lista que responda com a mesma identidade.

- `hosts`: endereços IPv4 de rede local do PC (vírgula; pode vir como `%2C`). O app testa todos em paralelo com `GET /api/info` e usa o primeiro que responde.
- `code`: o código de pareamento atual. O QR muda junto com o código (depois de cada pareamento ou em "Gerar outro código").
- O app lê o QR pelo botão "Ler QR code do PC". Se o QR for lido pela câmera do próprio Android, o link `cventoinhas://` abre o app direto no pareamento.

## Firewall

Ao ligar, o programa (que já roda como administrador) cria a regra
"Controle de Ventoinhas (celular)" liberando as duas portas só para a sub-rede local, nos perfis
Privado e Domínio (TCP da porta escolhida e UDP 5578). Se a rede do Windows estiver marcada como **Pública**,
o celular não conecta: mude para Privada em Configurações do Windows → Rede.

Se a porta não abrir (o programa anterior ainda fechando depois de atualizar, outro programa usando), o servidor
tenta de novo sozinho: 2, 4, 8, 16, 32 s e depois a cada minuto (Windows e Linux).

A conexão é HTTP sem criptografia na rede de casa (pelo Tailscale ela vai criptografada pelo WireGuard). O token impede que outros aparelhos da rede
controlem as ventoinhas, mas não esconde as leituras de quem estiver escutando a rede.

## Processos (PC 3.15.0)

O PC só lê os processos quando alguém pede (tela aberta no celular); duas leituras a menos de 1 s devolvem a mesma.

`GET /api/processes` →
```json
{ "os": "Windows", "cores": 16, "ramTotalMb": 32768, "ramPercent": 42.1, "cpu": 44.0, "ramUsedMb": 13900, "count": 214,
  "groups": [ { "key": "chrome", "name": "Google Chrome", "exe": "chrome", "title": "YouTube - Google Chrome",
                "kind": "app", "count": 24, "cpu": 6.2, "ramMb": 2457.3, "diskKBps": 12.5, "path": "C:\\...\\chrome.exe",
                "canClose": true, "protect": null } ] }
```
- Processos do mesmo programa (mesmo nome de arquivo) vêm juntos. `cpu` = % do PC inteiro.
- `kind`: `app` (tem janela; no Linux, tudo o que é do usuário), `background`, `system` (não pode ser fechado; `protect` diz por quê: partes do Windows/Linux, serviços, área de trabalho e a própria Central).

`POST /api/processes/close` `{"key":"chrome","force":false}` →
`{"key","name","force","asked","remaining","closed","message"}` (espera até 3 s).
- `force:false`: Windows manda WM_CLOSE para as janelas (como clicar no X; o programa pode perguntar se quer salvar); Linux manda SIGTERM. Sem janela: 409 pedindo "Forçar".
- `force:true`: encerra na hora (TerminateProcess / SIGKILL).
- 404 se o programa não está mais aberto, 409 se é protegido.

## Linha do tempo de eventos (PC 3.18.0)

O PC anota o que aconteceu de diferente: queda de FPS, engasgo e jogo parado (só no Windows, pelo FPS do jogo aberto), temperatura alta e subida rápida, modo de segurança, ventoinha parada, aviso de sensor, PC travado (relógio parado), PC dormiu, desligou sem avisar ou tela azul (na volta), driver de vídeo, erro de hardware, memória cheia, programa que não responde ou fechou com erro (Windows: Visualizador de Eventos; Linux: mensagens do kernel), jogo aberto/fechado e perfil trocado. Cada evento guarda as leituras naquele instante, os programas que mais usavam o processador e a memória, as janelas abertas (Windows) e um trecho do gráfico de 45 s antes a 30 s depois. Fica em `linha-do-tempo.jsonl` na pasta de configuração, por 30 dias.

- `GET /api/timeline?days=7&limit=400&filter=all|problems|temp|fps|erro|sistema&since=<version>&epoch=<epoch>` → `{epoch, version, delta, fps:{available, reason}, settings:{enabled, measureFps, keepDays, hotCpu, hotGpu, autoHot}, counts:{all, problems, temp, fps, erro, sistema}, events:[...]}`. Com `since` e o mesmo `epoch`, `delta: true` e só vêm os eventos que mudaram (campo `rev` maior que `since`). Na lista o evento vem sem `trace` e `windows`, e só com os 3 primeiros `procs`.
- Evento: `{id, at, seconds, kind, level (0 informação, 1 atenção, 2 grave), title, detail, count, open (ainda acontecendo), game, app, state:{cpu, gpu, cpuLoad, gpuLoad, ram, fps, watts, profile}, procs:[{name, cpu (% do processador inteiro), mem (MB), count}], windows:[nome], trace:{stepMs, at, end, cpu[], gpu[], fps[]}, rev}`. Tipos (`kind`): `temp_high, temp_rise, safety, sensor_alert, fan_stop, fps_drop, stutter, game_freeze, pc_freeze, crash, hang, app_crash, driver, hw_error, memory, game_start, game_end, profile, sleep, boot`.
- `GET /api/timeline/{id}` → o evento completo.
- `DELETE /api/timeline` → apaga tudo (responde a lista vazia).
- `POST /api/timeline/settings` `{enabled?, measureFps?, keepDays?, hotCpu?, hotGpu?}` (`hotCpu`/`hotGpu` null = automático, segurança − 10 °C).
- `GET /api/history` ganhou `events:[{id, kind, level, title, i, j}]`: posição do começo e do fim de cada evento nos `values` das séries (para marcar no gráfico).

## Diagnóstico e assistente de montagem (PC 3.28.0)

O PC faz o trabalho; o celular e a janela do Linux só pedem e mostram. Um diagnóstico e uma simulação por vez (o mesmo resultado aparece na janela do PC). Modelos em `ControleVentoinhas/DiagnosticoModel.cs`.

- `GET /api/diagnostico` → `DiagState` `{busy, step, error, aiConfigured, aiName, report, previousScore, previousAt}`. `report` = `{at, score (0–100), summary, byAi, aiName, aiNote, seconds, os, items:[{level: critico|atencao|dica|ok, area, title, detail, action}], facts:[{area, label, value}]}`. O último resultado fica gravado (`diagnostico.json` na pasta da configuração).
- `POST /api/diagnostico` (corpo vazio) → 202 + `DiagState`. 409 se já estiver rodando. Lê temperaturas (agora e última hora), ventoinhas, discos (SMART e espaço), RAM, gabinete, energia, linha do tempo e, fora da linha da interface, drivers e sistema (Windows: PowerShell/CIM; Linux: sysfs, dmidecode, systemctl). Se a IA estiver configurada, ela revisa a lista (os itens graves das regras nunca somem).
- `GET /api/montagem` → `MountState` `{busy, progress (0–1), error, report}`. `report` = `{at, cpuW, gpuW, ambientC, tested, simulated, seconds, summary, slots, plans:[...]}`; `plans[0]` é a montagem de hoje (`current: true`), as outras são as sugestões (melhor no geral, mais fria, menos poeira). Cada plano: `{title, badge, current, fans:[{name, slot, slotName, side, pos, intake, filter, cfm, moved}], cpuAirC, gpuAirC, interiorC, exhaustC, pressurePa, unfilteredPct, throughCfm, noiseDb, cpuDeltaC, gpuDeltaC, score, steps, why}`.
- `POST /api/montagem` (corpo vazio) → 202 + `MountState`; 409 se já estiver rodando. Leva de ~10 s (8 núcleos) a ~40 s.

## Saúde do resfriamento (PC 3.22.0)

Desgaste das ventoinhas, teste "antes e depois", Silêncio (barulho medido pelo microfone do celular) e horas
ligadas por mês. Modelo em `ControleVentoinhas/SaudeModel.cs` (comum ao PC, ao Linux e ao app).

- `GET /api/saude` → `{fans:[{id,name,isGpu,level(-1 aprendendo,0 boa,1 atenção,2 trocar),text,days,daysLeft,percent,baseRpm,nowRpm,dropPct,perMonthPct,weeksLeft,points:[{date,rpm}]}], running, tests:[...], compare, noise, months:[{month,os,self,hours,kwh,cost}], tariffKwh, thisOs}`.
  O desgaste é medido sozinho: quando uma ventoinha fica 20 s parada num % (de 5 em 5%), a rotação entra na média do dia
  (`saude.json`). Compara o % mais usado; o primeiro resultado sai com 10 dias medidos em 2 semanas.
- `POST /api/saude/teste` `{label?, kind:"antes"|"depois"|"outro", room?:°C}` começa o teste (10 min: 120 s parado,
  360 s com todos os núcleos em 100%, 120 s esfriando; ventoinhas presas em 60%). 409 se já tem um rodando ou se o PC
  está quente. Para sozinho perto do limite de segurança. `DELETE /api/saude/teste` cancela; `DELETE /api/saude/teste/{id}` apaga.
  `compare`: o último "depois" contra o "antes" mais recente (ou os dois últimos), descontando a diferença do ambiente
  (`room` digitado, ou o clima lá fora).
- `POST /api/saude/ruido` `{enabled?, limitDb?, releaseTemp?, points?:[{pct,db}]}` grava a medição e o limite. Com o limite
  ligado, as curvas (só modo Curva) ficam no maior % cujo barulho medido não passa do limite. Acima de `releaseTemp`
  (padrão 80 °C, processador ou placa de vídeo) o teto é liberado; segurança e avisos continuam em 100%.
- `POST /api/saude/ruido/segurar` `{percent|null, seconds≤20}` prende todas as ventoinhas num % enquanto o celular mede
  (expira sozinho). Devolve `noise`.
- `POST /api/saude/ruido/ao-vivo` `{db}` barulho de agora (a cada 2 s com a tela aberta e "Ajustar ao vivo"): acima do
  limite +1 dB o teto baixa 2%, abaixo do limite −2 dB sobe 1% (no máximo +15). Sem leituras por 5 min, volta 1% por minuto.
## Backup, tela do PC, timer e avisos do PC (PC 3.23.0)

### Backup das configurações
- `GET /api/backup` → `{app, kind:"backup", version, os, name, id, createdAt, profiles, config:{...}}`. `config` é o config.json inteiro, **sem** `RemoteDevices` e `RemoteId` (são de cada instalação).
- `POST /api/backup/restore` `{"config":{...}, "from":"JULIO-PC (01/12 14:40)"}` (até 4 MB) → **202** `{restarting:true, profiles, message}`. O PC mantém o pareamento, a identidade, a porta e o "fora de casa" daqui, grava o backup e reabre em ~1,5 s (Windows: o programa fecha e abre; Linux: o serviço sai com código 75 e o systemd abre de novo). O celular reconecta sozinho.
- O celular guarda os backups em `AppDataDirectory/backups/<id do PC>/*.json` (1 por dia, só se mudou; os 10 últimos) e exporta um arquivo `.centraldopc` cifrado: `{app:"CentralDoPC", kind:"backup-cifrado", v:1, kdf:"pbkdf2-sha256", iterations, salt, nonce, tag, data}` (AES-256-GCM, base64). Também abre o `config.json` exportado no PC.

### Tela do PC
- `GET /api/screen/info` → `{supported, problem, screens:[{index, name, width, height, primary}]}`.
- `GET /api/screen?w=1280&q=70&screen=-1` → a imagem (`image/jpeg`; no Linux pode vir `image/png` sem ffmpeg/ImageMagick). `w` 160–3840 (reduz, nunca aumenta), `q` 20–95, `screen` -1 = principal. Cabeçalhos `X-Screen-Width`/`X-Screen-Height` (tamanho real). Uma foto por vez (503 se outra está saindo). **501** `{error}` quando não dá (tela bloqueada; Linux sem sessão gráfica ou sem ferramenta: grim, spectacle, gnome-screenshot, import, scrot, maim ou ffmpeg).

### Timer e contagem do desligamento
- `POST /api/power/schedule` aceita `"timerMinutes": 1..1440` (liga; desliga sozinho com o aviso de 30 s) ou `null` (desliga o timer). Não fica salvo (vale até desligar).
- `GET /api/power` → `schedule` ganhou `timerMinutes`, `timerAt`, `timerSecondsLeft`, e a resposta ganhou `next` (igual ao `shutdown` do status).
- Status (e WebSocket): `"shutdown": {kind, secondsLeft, at, text, action}` ou `null`. `kind`: `pending` (aviso de 30 s contando; `action` restart ou shutdown), `timer`, `schedule` (horário de todo dia, sempre o próximo) ou `download` (sem hora: `secondsLeft` null). Conte a partir de `secondsLeft` na chegada, não pelo relógio do PC.

### Avisos do PC
- Status: `"notices": [{id, kind, title, text, ageSec}]` (últimos 30 min, até 8) ou `null`. `id` sempre cresce (ms desde 1970): o celular notifica só os de `id` maior que o último visto e com `ageSec` ≤ 15 min. `kind`: `download`, `render`, `game_update`, `test`.
- `GET /api/notices` → `{download, render, gameUpdate, extraRenderApps, downloadDirs, steamLibraries, recent}`; `POST /api/notices` muda qualquer um desses (bools; `extraRenderApps` = nomes de executável, até 20). `POST /api/notices/test` cria um aviso de teste.
- Só procura com o celular ligado no PC. Download: arquivo novo (≥ 256 KB) na pasta Downloads que parou de crescer por 8 s (ignora .crdownload, .part etc.). Render: Blender, Premiere, Media Encoder, After Effects, DaVinci, HandBrake, FFmpeg, Vegas, Kdenlive/Shotcut (melt) e outros usando ≥ 1 núcleo (ou a GPU ≥ 70% sem jogo) por 1 min, avisa quando para por 25 s ou fecha. Jogo: `appmanifest_*.acf` da Steam (todas as bibliotecas) que volta a `StateFlags 4` com `LastUpdated` novo. No Linux o serviço olha as pastas de todos os usuários em /home.

## Aparelhos pareados e registro de comandos (PC 3.25.0)

| Rota | Resposta |
|---|---|
| `GET /api/devices` | `{"devices":[{"id","name","pairedAt","lastSeen","lastIp","lastAway","online","you"}]}`, o último usado primeiro |
| `DELETE /api/devices/{id}` | a lista. Esquece só esse aparelho (o token dele para de valer na hora e o WebSocket cai). `404` se o id não existe. O próprio aparelho pode se apagar (`you: true`) |

- `id` é curto e não serve como token. `lastSeen` muda no máximo uma vez por minuto (`null` em aparelho que não usou desde a 3.25). `lastAway` = o último acesso veio pelo Tailscale. `online` = WebSocket aberto agora.
- Pareamento novo: os celulares recebem em `notices` do status um aviso `{"kind":"paired","title":"Novo celular pareado","text":"<nome> às HH:mm"}`.
- Linha do tempo: tipo novo `remote` ("Comando de outro aparelho", grupo `sistema`), com o nome do aparelho no `detail`
  ("Pedido por Galaxy S25 Ultra."). Entra em: `/api/power` (dormir, bloquear, reiniciar e desligar; cancelar com nível 0),
  overclock da GPU (aplicar, padrão, parar), fechar programa, restaurar backup, pareamento novo e aparelho desconectado.
- Linux: `/api/local/info` → `remote.devices[]` ganhou `id`, `lastSeen`, `seen` (texto pronto: "há 5 min"), `lastAway` e `online`.

## Reiniciar no outro sistema (PC 3.26.0)

Windows <-> Debian pelo `BootNext` do UEFI, só para a próxima inicialização (a ordem de boot do firmware não muda). Servidor antigo responde `404`: o app esconde o botão.

- O status (`GET /api/status`, e o WebSocket) ganhou `"os": "windows"` ou `"linux"` (minúsculo; o `os` de `/api/info` continua "Windows"/"Linux"). Mostre **"Reiniciar no Linux"** quando for `windows` e **"Reiniciar no Windows"** quando for `linux`.
- `/api/power` > `pending` ganhou `target` (`"linux"`/`"windows"`, `null` num reinício normal) e `targetLabel` ("Debian", "Windows"). `pending.action` continua `"restart"`, então app antigo mostra "reiniciando" sem quebrar. O aviso é o mesmo de 30 s (`secondsLeft`), cancelável com `POST /api/power {"action":"cancel"}`.

| Rota | Corpo | Resposta |
|---|---|---|
| `GET /api/bootswitch` | | o estado (abaixo) |
| `POST /api/bootswitch` | `{"confirm":true}` | `202` + o JSON de `/api/power` (com `pending.target`). `400` sem `confirm`; `409` se não dá (`reason` em português, ex. UEFI/efibootmgr ausente, entrada não achada ou ambígua) ou se já tem aviso contando |
| `POST /api/bootswitch/entry` | `{"id":"{GUID}"}` ou `{"id":"0003"}` ou `{}`/`null` | o estado. Escolhe na mão a entrada do outro sistema; ausente/null = achar sozinho. `404` se o id não está nas `entries` |

```json
{ "os": "windows", "target": "linux", "targetLabel": "Debian", "available": true, "reason": null,
  "entry": { "id": "{11111111-2222-3333-4444-555555555555}", "name": "debian", "auto": true },
  "entries": [ { "id": "{1111...}", "name": "debian" } ],
  "bitlocker": "on" }
```

- `available=false` quando não dá (`reason` explica; `entry` fica `null`). `bitlocker`: só no Windows (`on`/`off`/`unknown`).
- Comando perigoso: o app confirma em 2 etapas (ou contagem cancelável de 3 s) antes de chamar. O PC registra na Linha do tempo (`remote`, nível 2): "Pedido para reiniciar no Windows", com o nome do aparelho.
- O `BootNext` só é armado quando o aviso de 30 s termina (cancelar não deixa nada armado). Windows: suspende o BitLocker por 1 reinício (se estiver ligado), `bcdedit /set {fwbootmgr} bootsequence {GUID}` e `shutdown /r /t 3`; se gravar falhar, retoma o BitLocker e avisa na bandeja. Linux: `efibootmgr --bootnext XXXX` (confere o `BootNext:`) e `systemctl reboot`.
- Depois de pedir, o app mostra "Reiniciando FREITAS04 no <sistema>…" e reconecta sozinho quando o outro sistema subir. Cada sistema tem o próprio pareamento e `id` (veja "Identidade do sistema"): o app troca sozinho.
- Linux: o serviço roda como root, então não precisa de sudo. Para usar o `efibootmgr` na mão com um usuário comum, a regra é (arquivo `/etc/sudoers.d/centraldopc-boot`, modo 0440, sem a senha só para estes dois comandos):

```
%sudo ALL=(root) NOPASSWD: /usr/bin/efibootmgr, /usr/bin/systemctl reboot
```
  O `.deb` recomenda o pacote `efibootmgr`; sem ele (ou fora do modo UEFI) `GET /api/bootswitch` devolve `available:false` com o motivo.
- Teste: `linux/teste/efibootmgr-falso.sh` (variáveis `CENTRALDOPC_EFIBOOTMGR`, `CENTRALDOPC_EFI_STATE`, `CENTRALDOPC_FAKEREBOOT`, `CENTRALDOPC_COUNTDOWN`).


## Pacote 3.27.0: identidade do PC, Tailscale, visita e antes do login

### Identidade do PC físico (`pcId`)

Cada sistema (Windows, Debian) tem a sua identidade (`id`) e o seu pareamento. O **`pcId`** é o mesmo nos dois sistemas do mesmo computador: 16 letras/números
minúsculos, hash do UUID da placa-mãe (SMBIOS), com o menor MAC de uma placa física como reserva. Vem em:

- `GET /api/info` (sem token), a resposta do pareamento (`POST /api/pair`), a descoberta UDP (`CV_DISCOVER`), `GET /api/status` (`pcId`) e o cabeçalho `X-CV-Pc` de toda resposta (inclusive `401`).
- Pode faltar (`null`/ausente) só se o firmware não der UUID e não houver placa de rede física. Servidor antigo não manda: trate como "não sei".
- Uso: dois pareamentos com o mesmo `pcId` são o mesmo PC. Se o `id` que responde no endereço mudou mas o `pcId` é o mesmo, é o outro sistema subindo: use o pareamento dele (ou peça o código uma vez). O Tailscale tem **um endereço 100.x por sistema** (cada sistema é um nó): guarde o 100.x de cada `id`.
- O UUID nunca sai do PC, só o hash.

### Tailscale: `GET /api/tailscale`

Diagnóstico feito no PC (`tailscale status --json`, em cache de 15 s; `?fresh=1` confere na hora). Windows e Debian.

```json
{ "installed": true, "daemonRunning": true, "authenticated": true, "state": "Running",
  "ip": "100.101.102.103", "ipv6": "fd7a:115c:a1e0::1", "hostName": "fernandes", "dnsName": "fernandes.tail1234.ts.net",
  "version": "1.78.1", "health": [], "peersOnline": 2, "peersTotal": 3,
  "ok": true, "level": 0, "summary": "Tailscale conectado em 100.101.102.103 (fernandes). 2 de 3 aparelhos da sua rede estão online.",
  "authUrl": null, "awayAllowed": true, "reachable": true, "os": "Linux", "checkedAt": "2026-12-02T05:40:00" }
```

- `state`: `Running`, `Starting`, `NeedsLogin`, `NeedsMachineAuth`, `Stopped`, `DaemonStopped` (serviço `tailscaled` parado), `NotInstalled`, `Unknown`.
- `level`: 0 tudo certo, 1 atenção, 2 problema. `summary` já vem em português com o que fazer. `authUrl` (só em `NeedsLogin`) é o endereço para entrar.
- `reachable`: o celular consegue chegar por `100.x` agora (`ok` + "fora de casa" ligado em `GET /api/remote` + tem IP).
- Visita (token de visita) recebe `403`.

### Acesso de visita (token temporário)

Token de **1 h, 4 h ou 24 h**, revogável, que só deixa **ver o PC e trocar o perfil**. Quem tem o QR da visita não desliga, não reinicia, não troca de sistema, não mexe em curvas, configurações, perfis, aparelhos nem tailscale.
O PC guarda só o hash do token (como nos aparelhos pareados) e o config.json guarda as visitas ativas (as vencidas somem ao reabrir o programa).

| Rota | Corpo | Resposta |
|---|---|---|
| `POST /api/guests` | `{"hours":1\|4\|24,"name":"Visita Ana"}` (`name` opcional, até 40 letras) | `201` `{"id","name","token","hours","expiresAt","hosts":[...],"port","link"}`. `400` se `hours` não for 1, 4 ou 24; `409` com 20 visitas ativas |
| `GET /api/guests` | | `{"guests":[{"id","name","createdAt","expiresAt","secondsLeft","lastSeen","lastIp","online"}]}` (sem o token; só as ainda válidas) |
| `DELETE /api/guests/{id}` | | a lista nova (revoga na hora e derruba o WebSocket dela); `404` se já não existe |
| `DELETE /api/guests` | | a lista nova, vazia (revoga todas) |
| `GET /api/guests/me` | | para qualquer token: `{"guest":false}` ou `{"guest":true,"id","name","expiresAt","secondsLeft","allowed":["view","profile"]}` |

- `link` (é o que vai no QR): `cventoinhas://guest?hosts=192.168.0.15,100.101.102.103&port=5577&token=...&name=MEU-PC&id=<id do sistema>&os=Windows&pc=<pcId>&exp=<unix>&visit=Visita%20Ana`.
  `hosts` traz a rede local e, com o Tailscale ligado, o 100.x. O app da visita guarda `token` e usa como `X-Token`; `exp` (segundos Unix) e `GET /api/guests/me` dizem quando acaba.
- A visita pode: `GET` de `/api/status`, `/api/info`, `/api/sensors`, `/api/history`, `/api/profiles`, `/api/fans/{id}`, `/api/guests/me`; `POST /api/profile` e `POST /api/profile/next`; o WebSocket (`/ws`) com `setProfile`, `cycleProfile`, `setRate` e `ping`. **Todo o resto dá `403`** `{"error":"Acesso de visita: só dá para ver o PC e trocar o perfil de ventoinhas."}` (no WebSocket: `{"type":"error",...}`).
- Visita vencida ou revogada: `401` com `{"error":"O acesso de visita acabou. Peça um QR code novo."}`; a faxina roda a cada 30 s e derruba o WebSocket vencido.
- Só um aparelho pareado (não visita) cria, lista e revoga. Cada criação e revogação vai para a Linha do tempo (`remote`, "Acesso de visita criado: Visita Ana", com o nome de quem pediu).
- A lista de aparelhos pareados (`GET /api/devices`) **não** mostra visitas.
- Teste: `CENTRALDOPC_GUEST_SECONDS` (1 a 3600) encurta qualquer visita para esse tempo.

### Servidor antes do login (só Windows)

Em Configurações › Inicialização: **"Servir o celular antes do login"** (desligado por padrão). Cria a tarefa agendada `ControleVentoinhasAntesDoLogin`
(gatilho de inicialização do PC, conta SYSTEM, `--antes-do-login --config="<pasta do usuário>"`). A Central abre sem janela e sem ícone, lê o `config.json` do usuário
e serve o celular e o relógio na tela de entrada do Windows: status, ventoinhas, trocar perfil, desligar, reiniciar e reiniciar no outro sistema (o aviso de 30 s só vale pela API).
Quando o usuário entra, a Central normal pede a vez (evento `Global\ControleVentoinhas_SairAntesDoLogin`), a sem janela devolve as ventoinhas à BIOS e sai, e a normal assume (o celular reconecta em poucos segundos).
Desmarcar a opção apaga a tarefa. Não tem rota nova: o celular só percebe que o PC respondeu antes do login.
Limites: depois de **sair da conta (logoff)** o servidor para até o próximo boot; e não é um Serviço do Windows de verdade (isso exigiria separar o programa em serviço + janela, como no Linux).

### Firewall do Debian (script, nunca executado pelo pacote)

`linux/firewall/centraldopc-firewall.sh` (no `.deb`: `/usr/bin/centraldopc-firewall`): ufw liberando só `tailscale0`, a rede de casa (`192.168.0.0/24`) em 5577/tcp e 5578/udp e o SSH (se ativo) da rede de casa e do Tailscale.
Mostra antes (`--mostrar`, padrão), pede `sim`, tem rede de segurança de 60 s e não derruba conexões abertas. Detalhes em `linux/firewall/LEIA-ME.md`.

## Monitor: brilho, contraste, volume, entrada e energia (PC 3.30.0)

Controla o monitor físico por **DDC/CI** (o canal de comandos do cabo de vídeo). Windows: API de monitores do sistema (`dxva2.dll`), sem programa extra.
Linux: o programa `ddcutil` (pacote `ddcutil`; o serviço carrega o módulo `i2c-dev` sozinho). O PC descobre o que cada monitor aceita: o que ele não tem vem `null`.
Visita não vê nem muda o monitor (`403`). Os valores de brilho, contraste e volume são **porcentagem 0 a 100** (`raw`/`max` são os do monitor).

### `GET /api/monitors` (`?fresh=1` procura de novo)

```json
{ "scanning": false, "supported": true, "backend": "ddcutil", "reason": null, "screenOffSupported": false,
  "invalid": ["AOC Q27G2"],
  "monitors": [{
    "id": "3f9a1c2e", "name": "LG ULTRAGEAR", "manufacturer": "GSM", "model": "LG ULTRAGEAR", "connector": "DP-1", "primary": true,
    "ok": true, "error": null, "settling": false,
    "brightness": { "value": 60, "raw": 60, "max": 100 }, "contrast": { "value": 50, "raw": 50, "max": 100 }, "volume": null,
    "input": { "value": 15, "name": "DisplayPort-1", "optionsKnown": true, "options": [{ "value": 15, "name": "DisplayPort-1" }, { "value": 17, "name": "HDMI-1" }] },
    "power": { "state": "on", "raw": 1 } }],
  "checkedAt": "2026-12-29T19:40:00" }
```

- `supported: false` + `reason` (texto em português): sem `ddcutil`, sem o módulo `i2c-dev`, nenhum monitor com DDC/CI, "DDC/CI" desligado no menu do monitor etc. `invalid` lista monitores que o sistema vê mas que não responderam.
- A primeira chamada procura os monitores (no Linux leva segundos): se a procura e a leitura passarem de 5 s (o app desiste em 6) volta `scanning: true` e `monitors: []`; pergunte de novo em 2 a 3 s. Depois a lista fica em cache de 10 min.
- `id` é estável entre reinícios (vem do fabricante, produto e série), não do cabo. Se `GET` ou `POST` der `404`, peça a lista de novo com `?fresh=1`.
- `ok: false` num monitor = ele não respondeu agora (desligado, em outra entrada ou DDC/CI desligado); `error` diz por quê. Os outros seguem normais.
- `input.options` vem do que o monitor informou (`optionsKnown: true`); se não informou, só traz a entrada atual. Nomes: `VGA-1`, `DVI-1`, `DisplayPort-1/2`, `HDMI-1/2`; outros viram `Entrada 0x1B`.
- Leia ao abrir a tela e depois de mudar; não faça polling (cada leitura conversa com o monitor, 0,3 a 2 s no Linux).

### `GET /api/monitors/{id}` e `POST /api/monitors/{id}`

`POST` aceita qualquer combinação (valida tudo antes de mexer em qualquer coisa) e devolve o monitor como no `GET`:

| Campo | Valor | Regra |
|---|---|---|
| `brightness`, `contrast`, `volume` | 0 a 100 | `409` se o monitor não tem o recurso. Mande ao soltar o controle (um por vez; pedido durante outro espera até 8 s e depois dá `409`) |
| `input` | código (`17`) ou nome (`"HDMI-1"`, `"dp 1"`) | exige `"confirm": true` (a tela pode ficar sem sinal). Só entradas que o monitor listou; outra entrada só com `"force": true`. `409` diz as que ele aceita |
| `power` | `"on"` ou `"off"` | `"off"` exige `"confirm": true` e vai para a Linha do tempo. Monitor desligado pelo DDC/CI não responde: pode precisar do botão dele (ou de `"on"`, se ele ainda ouvir) |
| `mode` | número do modo de imagem (VCP 0xDC) | só valores de `mode.options` (o que o monitor listou); outro valor dá `409`. Sem `confirm` |
| `extras` | `{"E2": 2}` (código do fabricante E0 a FF → valor) | exige `"confirm": true`; valor de 0 a `max`; só os que `extras[]` listou. Valor fora do que o monitor listou: `409`, ou `"force": true` |
| `labels` | `{"E2": "Tempo de resposta", "DC:03": "Cinema"}` | nome que a pessoa dá a um ajuste (`E2`) ou a um valor do modo (`DC:03`); texto vazio apaga; vale no PC e no app (`MonitorLabels` no `config.json`) |

**Modo de imagem e ajustes do fabricante (PC 3.32).** Cada monitor da lista traz `mode` (`value`, `name`, `optionsKnown`, `options[]`; `null` se o monitor não responde ao 0xDC) e `extras[]` (`code` em hex, `label`, `value`, `max`, `options[]`) com os códigos E0 a FF que ele respondeu (Tempo de Resposta, Adaptive-Sync, Estabilizador de preto… no LG). O padrão MCCS só dá nome a alguns valores do 0xDC (Padrão, Filme, Jogos…); o resto aparece como `Modo 0x05` até a pessoa nomear (`labels`). **A Central não sabe o que cada código do fabricante faz**: o app deve mostrar o `label` ou o código e deixar a pessoa testar e nomear. Mudar `mode` e `extras` vai para a Linha do tempo.

`settling: true` = o monitor ainda não confirmou (trocar de entrada e ligar/desligar levam segundos); leia de novo depois de 3 s.
Trocar a entrada e a energia vão para a Linha do tempo (`Audit`). Erros: `400` valor inválido ou falta `confirm`, `404` monitor não está mais na lista, `409` recurso que o monitor não tem, comando recusado ou monitor ocupado.

### `POST /api/monitors/screen` (só Windows)

`{"state":"off"|"on"}`: apaga ou acende as telas pelo Windows (como o tempo de tela do sistema; o computador para de mandar sinal). Volta com qualquer mexida no mouse ou no teclado ou com `"on"`,
ao contrário de desligar pelo DDC/CI. `screenOffSupported` em `GET /api/monitors` diz se existe; no Linux dá `409`.
