# API do servidor local (PC → celular)

O app do PC liga um servidor HTTP + WebSocket na rede local quando o usuário marca
**Configurações → Celular → Permitir controlar pelo celular**. JSON em camelCase, enums como texto.

| Item | Valor |
|---|---|
| Porta TCP (HTTP e WebSocket) | 5577 (configurável) |
| Porta UDP de descoberta | porta TCP + 1 (5578) |
| Autenticação | header `X-Token: <token>` (no WebSocket também `?token=`) |
| Quem pode conectar | só endereços de rede privada (10.x, 172.16–31.x, 192.168.x, link-local) |

## Pareamento

1. O PC mostra um código de 6 dígitos em Configurações → Celular.
2. O app chama `POST /api/pair` com `{"code":"123456","device":"Galaxy S25 Ultra"}`.
3. Resposta `200 {"token":"...","name":"<nome do PC>"}`. O app guarda o token.

- Código errado: `401`. Após 5 erros seguidos do mesmo IP: `429` por 60 s.
- Cada código vale para um celular: depois de um pareamento ele muda.
- O PC guarda só o hash SHA-256 do token. "Desconectar todos os celulares" invalida todos.
- Qualquer `401` em outra rota significa que o app precisa parear de novo.

## Rotas HTTP

| Método e rota | Corpo | Resposta |
|---|---|---|
| `GET /api/info` (sem token) | | `{"app":"ControleVentoinhas","version","name","pairingRequired":true}` |
| `POST /api/pair` (sem token) | `{"code","device"}` | `{"token","name"}` |
| `GET /api/status` | | Status (abaixo) |
| `POST /api/profile` | `{"name":"Silencioso"}` | Status; `404` se o perfil não existir |
| `POST /api/pause` | `{"paused":true}` | Status |
| `POST /api/fans/{id}/mode` | `{"mode":"Auto\|Manual\|Curva","manualPercent":60}` | Status; `400` modo inválido; `404` ventoinha |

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
Só as ventoinhas visíveis no PC aparecem.

## WebSocket `GET /ws?token=...`

- O servidor envia `{"type":"status","data":{...Status...}}` logo ao conectar e a cada leitura (padrão 1 s).
- O cliente pode enviar:
  - `{"type":"setProfile","name":"Desempenho"}`
  - `{"type":"setPause","paused":true}`
  - `{"type":"setFanMode","id":"/lpc/...","mode":"Manual","manualPercent":60}`
  - `{"type":"ping"}`
- Falhas voltam como `{"type":"error","message":"..."}`. O resultado de um comando chega no próximo `status`.

## Descoberta (UDP)

Envie o texto `CV_DISCOVER` em broadcast para a porta 5578. Cada PC responde
`{"app":"ControleVentoinhas","name":"MEU-PC","port":5577,"version":"2.0.0"}` para o endereço de origem.

## QR code de pareamento

Com o servidor ligado, Configurações → Celular mostra um QR code com este link:

```
cventoinhas://pair?hosts=192.168.0.15,10.0.0.5&port=5577&code=123456&name=MEU-PC
```

- `hosts`: endereços IPv4 de rede local do PC (vírgula; pode vir como `%2C`). O app testa todos em paralelo com `GET /api/info` e usa o primeiro que responde.
- `code`: o código de pareamento atual. O QR muda junto com o código (depois de cada pareamento ou em "Gerar outro código").
- O app lê o QR pelo botão "Ler QR code do PC". Se o QR for lido pela câmera do próprio Android, o link `cventoinhas://` abre o app direto no pareamento.

## Firewall

Ao ligar, o programa (que já roda como administrador) cria a regra
"Controle de Ventoinhas (celular)" liberando as duas portas só para a sub-rede local, nos perfis
Privado e Domínio. Se a rede do Windows estiver marcada como **Pública**, o celular não conecta:
mude para Privada em Configurações do Windows → Rede.

A conexão é HTTP sem criptografia (rede de casa). O token impede que outros aparelhos da rede
controlem as ventoinhas, mas não esconde as leituras de quem estiver escutando a rede.
