# Reiniciar no outro sistema (celular) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: superpowers:executing-plans. Steps use checkbox syntax.

**Goal:** Botão "Reiniciar no Linux/Windows" no app do celular (Galaxy S25 Ultra), usando as rotas do PC 3.26.0.

**Architecture:** O app lê `os` do status e `GET /api/bootswitch`, confirma em 2 etapas (diálogo + digital/PIN, depois o aviso de 30 s do PC, cancelável) e chama `POST /api/bootswitch`. Um estado estático (`BootSwitchState`) lembra o destino para mostrar "Reiniciando FREITAS04 no Debian 13…" e avisar quando o outro sistema subir; a reconexão já é feita pelo `LiveService` pela identidade do sistema.

**Tech Stack:** .NET MAUI (Android), C#.

**Spec:** pedido do Júlio de 2026-12-02 e `docs/API-celular.md` > "Reiniciar no outro sistema (PC 3.26.0)".

## Global Constraints

- Textos em português; sem rosa nem roxo; versão do app 2.27.0 (vc 36) com entrada em `Versoes.json`.
- `Models.cs`/`ModelsFull.cs`/`ApiClient.cs` são compartilhados com o relógio: só acrescentar campos (nunca renomear).
- Servidor antigo responde 404 em `/api/bootswitch`: esconder o cartão.

## Review Focus

- PC antigo (404) esconde o cartão sem erro.
- `available=false` mostra o `reason` e desativa o botão.
- Já existe aviso de 30 s contando (409): mostrar o motivo, sem travar a tela.
- PC volta no mesmo sistema (não trocou): o estado "Reiniciando…" expira em 10 min.

### Task 1: Modelos
**Files:** Modify `Services/Models.cs` (StatusDto), `Services/ModelsFull.cs`
**Produces:** `StatusDto.Os`, `PowerPendingDto.Target/TargetLabel`, `BootSwitchDto`, `BootSwitchEntryDto`.
- [ ] Acrescentar os campos; compilar o app e o relógio (CI `android-apk.yml`).

### Task 2: Estado e serviço
**Files:** Create `Services/BootSwitch.cs`
**Produces:** `BootSwitch.TargetName(string target) -> string` ("Debian 13"/"Windows"), `BootSwitch.Begin(string target)`, `BootSwitch.Waiting -> string?`, `BootSwitch.OnStatus(StatusDto)` (limpa e avisa ao chegar no destino).
- [ ] Implementar com `Preferences` (destino + hora, expira em 10 min); `AlertMonitor.OnStatus` chama `BootSwitch.OnStatus`.

### Task 3: Cartão na tela Ligar e desligar
**Files:** Modify `Pages/PowerPage.cs`
- [ ] Cartão "Reiniciar no outro sistema": botão pelo `os`, motivo se `available=false`, aviso do BitLocker, diálogo + `SecureConfirm.AskAsync`, `POST /api/bootswitch {confirm:true}`, aviso pendente com "Reiniciando FREITAS04 no Debian 13…".

### Task 4: Versão e entrega
**Files:** `ControleVentoinhasMobile.csproj` (2.27.0 vc 36), `Versoes.json`, `ControleVentoinhas/app-celular/*`
- [ ] CI verde, juntar, gerar o APK assinado, avisar o relógio.
