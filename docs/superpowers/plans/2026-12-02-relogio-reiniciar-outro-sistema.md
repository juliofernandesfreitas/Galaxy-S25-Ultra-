# Relógio: "Reiniciar no outro sistema" Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans (a thread só tem um implementador). Steps usam `- [ ]`.

**Goal:** O relógio (Galaxy Watch 7) mostra "Reiniciar no Linux" (PC em Windows) ou "Reiniciar no Windows" (PC em Debian), confirma em 2 toques, avisa "Reiniciando FREITAS04 no Debian 13…" e reconecta sozinho quando o outro sistema sobe.

**Architecture:** O PC (3.26.0) e o celular (2.27.0) já estão na main. A ponte `WatchBridgeService` do celular repassa qualquer rota `/api/*` (GET/POST), então `/api/bootswitch` passa sem mudar o celular. O relógio lê `os` no status e `GET /api/bootswitch` (a cada 10 leituras e quando o `os` muda), desenha o botão na tela Energia e chama `POST /api/bootswitch {"confirm":true}`. Como cada sistema do PC tem pareamento e id próprios, o caminho direto do relógio (Wi‑Fi/Tailscale) guarda um token por id (`tok_<id>`) e troca sozinho no 401 com `X-CV-Id` diferente.

**Tech Stack:** .NET 10 para Android (sem MAUI), Canvas, ApiClient/Models compartilhados do celular.

**Spec:** pedido do Júlio de 2026-12-02 04:03 UTC (thread do relógio) + `docs/API-celular.md` › "Reiniciar no outro sistema (PC 3.26.0)".

## Global Constraints

- Versão do relógio 1.12.0, `ApplicationVersion` 16; entrada no topo do produto `relogio` em `ControleVentoinhas/Versoes.json`.
- Fundo #000000, nunca rosa/roxo/magenta; 5 temas, coroa, gaveta, Diagnóstico e R8 intactos; a ponte e o failover não mudam.
- Texto: "Reiniciando FREITAS04 no Debian 13…" / "Reiniciando FREITAS04 no Windows…" (nome do PC vem do status).
- Servidor sem a rota (404) ou `available=false`: botão desativado com o `reason`.
- APK só em `/mnt/project-files/app-android/relogio/CentralDoPC-Relogio-1.12.0.apk`.

## Review Focus

- PC antigo (404 em `/api/bootswitch`): botão some/desativa, sem erro na tela.
- `available=false` (sem UEFI/efibootmgr): mostra o `reason`, toque não chama o PC.
- Segundo toque depois de 3 s: volta a pedir confirmação (nada é enviado).
- Cancelar o aviso de 30 s: limpa o estado "Reiniciando…" e nada fica armado.
- PC volta em outro sistema com token diferente (401): usa o token guardado desse id; sem token, mensagem clara para parear, sem apagar o outro pareamento.
- PC não volta em 5 min: o aviso "Reiniciando…" expira sozinho.

### Task 1: Estado do boot e chamada na API (`PcStore.cs`, `MainActivity.cs`, `Theme.cs`)

**Files:** Modify `PcStore.cs`, `Theme.cs` (HudState), `MainActivity.cs`.

**Interfaces:**
- Produces: `PcStore.Boot` record `(string Os, string Target, string Label, bool Available, string? Reason, bool Known)`; `PcStore.LoadBoot(Context)`/`SaveBoot(Context, JsonElement?)`; `PcStore.Switching(Context)` → `(string Label, long Until)?`; `PcStore.StartSwitching/EndSwitching`; `HudState.Boot`, `HudState.SwitchLabel`, `Snapshot.Os`.

- [ ] Guardar `s_os` no `Save` (de `StatusDto.Os`) e as chaves `bs_*` da resposta de `GET /api/bootswitch` (404 → `Known=false`).
- [ ] `Poll` lê `/api/bootswitch` junto do `/api/power` (a cada 10 leituras) e sempre que `s.Os` mudar; `SyncState` copia para `HudState`.
- [ ] `Power("bootswitch")` faz `POST /api/bootswitch {"confirm":true}`, marca `bs_to`/`bs_until` (5 min) e mostra "Reiniciando <PC> no <sistema>…"; `Poll` encerra o aviso quando `s.Os == target` ("<PC> voltou no <sistema>").

### Task 2: Botão na tela Energia (`PowerPage.cs`)

**Files:** Modify `PowerPage.cs`.

- [ ] Pílula "Reiniciar no <alvo>" abaixo de "Desligar PC em:", com toque 1 = "Confirmar" (3 s, mesmo `St.Armed` dos outros botões, id `bootswitch`) e toque 2 = `St.Power("bootswitch")`; desativada (cinza + `reason` na linha de status) se `!Available`; escondida sem `Boot.Known`.
- [ ] Com aviso de 30 s contando, o painel de contagem ocupa o lugar e diz "Reinicia no Debian em" (alvo vem de `bs_to`); toque cancela e limpa `bs_to`.
- [ ] Linha de status mostra "Reiniciando FREITAS04 no Debian 13…" enquanto `Switching` valer.

### Task 3: Pareamento por sistema no caminho direto (`PcLink.cs`, `MainActivity.cs`)

**Files:** Modify `PcLink.cs` (DirectLink), `MainActivity.cs` (pareamento), `MonitorService.cs`.

- [ ] No pareamento gravar `pc_id` e `tok_<id>`; no primeiro sucesso sem `pc_id`, gravar a partir de `ApiClient.ServerId`.
- [ ] `DirectLink.Run`: 401 com `ServerId` diferente de `pc_id` e `tok_<ServerId>` existente → troca `token`/`pc_id`, refaz uma vez; sem token → `UnauthorizedLinkException("O PC voltou em outro sistema (<os>). Pareie o relógio com ele em Ajustes › Parear.")`.
- [ ] `MonitorService` não se encerra por 401 enquanto `Switching` valer.

### Task 4: Versão, docs, build e entrega

- [ ] `CentralRelogio.csproj` 1.12.0/16; `Versoes.json`; `CLAUDE.md` (tela Energia, `tok_<id>`); nota de memória.
- [ ] `dotnet build -c Debug` sem erros; `dotnet publish -c Release` assinado; conferir versão e SHA-256 `2f01f9fc…8911aa`.
- [ ] Commit, PR, juntar na main e responder com o caminho do APK.
