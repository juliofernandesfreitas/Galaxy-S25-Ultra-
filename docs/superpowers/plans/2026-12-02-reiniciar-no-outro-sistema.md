# Reiniciar no outro sistema (PC 3.26.0) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans. Plano curto: a parte do PC (Windows e Linux) vem primeiro; celular e relógio ficam para as threads deles, com o contrato abaixo.

**Goal:** Reiniciar o PC (FREITAS04) direto no outro sistema, Windows ↔ Debian 13, usando o `BootNext` do UEFI uma vez só, sem mexer na ordem permanente.

**Architecture:** `BootSwitch` (comum): modelo, leitura dos textos do `bcdedit /enum firmware` e do `efibootmgr`, escolha da entrada. Uma parte por sistema faz a leitura real e o `Prepare`. `PowerControl.RestartInto` reaproveita o aviso de 30 s (cancelável) e só no fim prepara o boot e reinicia, para um cancelamento nunca deixar o `BootNext` armado. Rotas em `RemoteApiBoot.cs`.

**Tech Stack:** C# .NET 10, `bcdedit`, PowerShell (`Get-BitLockerVolume`, `Suspend-BitLocker`), `efibootmgr`, `systemctl reboot`.

**Spec:** pedido do Júlio na thread (4 seções: Windows, Linux, interface/segurança, entrega).

## Global Constraints
- Windows: `bcdedit /set {fwbootmgr} bootsequence {GUID}` (nunca `displayorder`); BitLocker ligado em `C:` → `Suspend-BitLocker -MountPoint "C:" -RebootCount 1` ANTES; depois `shutdown /r /t 3`.
- Linux: `efibootmgr --bootnext XXXX` e `systemctl reboot`; `BootOrder` intacto. O serviço já é root: sudoers só vale para uso manual (documentado).
- Status do servidor informa `"os": "windows"` ou `"linux"`.
- Comando perigoso: exige `{"confirm":true}`, passa pelo `Audit` (Linha do tempo, nível 2) e pelo aviso de 30 s no PC.
- Texto da interface em português; nunca rosa nem roxo; versão PC 3.26.0 e entrada no `Versoes.json`.

## Review Focus
- bcdedit em português (chaves "identificador"/"descrição"): o parser não pode depender do idioma.
- Mais de uma entrada parecida com Debian/Windows: não adivinhar; pedir escolha manual.
- PC em BIOS legado, sem `efibootmgr`, ou BitLocker não detectável: mensagem clara, nada é alterado.
- Cancelar o aviso de 30 s não pode deixar `BootNext` armado.
- Falha ao gravar o `bootsequence` depois de suspender o BitLocker: retomar a proteção.

### Task 1: Modelo e parsers (`ControleVentoinhas/BootSwitch.cs`)
**Interfaces:**
- Produces: `record BootEntry(string Id, string Name)`; `record BootState(string Os, string Target, string TargetLabel, bool Available, string? Reason, BootEntry? Entry, bool Auto, List<BootEntry> Entries, string? BitLocker)`; `BootSwitch.ParseBcd(string)`, `ParseEfi(string)`, `Build(string os, List<BootEntry>, string? chosen, string? bitlocker, string? error)`; `BootSwitch.Read(string? chosen)` e `Prepare(BootEntry)` por sistema (`partial`).
- [ ] Testes (cliente Linux, entradas simuladas): bcd em inglês e em português; efibootmgr com Debian e Windows; duas entradas Debian → `Available=false` com `Reason`; escolha manual vence.
- [ ] Config: `BootSwitchPrefs.Entry` (id validado: `{GUID}` ou 4 hex).

### Task 2: Windows e Linux (`BootSwitch.Windows.cs`, `linux/Servico/Plataforma/BootSwitchLinux.cs`)
- [ ] Windows `Read`: `bcdedit /enum firmware` + BitLocker. `Prepare`: suspender → `bootsequence` → (falhou: `Resume-BitLocker`).
- [ ] Linux `Read`: `efibootmgr` (env `CENTRALDOPC_EFIBOOTMGR` para teste). `Prepare`: `--bootnext` e conferir a linha `BootNext:`.
- [ ] `PowerControl.RestartInto(BootEntry, string label)` nos dois; Execute prepara e reinicia (Linux: env `CENTRALDOPC_FAKEREBOOT` grava em arquivo em vez de reiniciar, só para teste).

### Task 3: API (`RemoteApiBoot.cs`, `docs/API-celular.md`)
- [ ] `GET /api/bootswitch`, `POST /api/bootswitch {"confirm":true}` (202 + `/api/power`), `POST /api/bootswitch/entry {"id":...|null}`; `os` no status; `pending.target` no `/api/power`.
- [ ] Testes no cliente Linux: sem `confirm` → 400; entrada ambígua → 409; pedido → pending com alvo e `cancel` não deixa nada armado; linha do tempo com o nome do aparelho.

### Task 4: Telas do PC e entrega
- [ ] Windows: cartão em Configurações (entrada, BitLocker, botão com confirmação). Linux: botão no cartão "Ligar e desligar" + escolha da entrada.
- [ ] Versão 3.26.0, `Versoes.json`, `CLAUDE.md`, build dos 3 projetos, teste do cliente Linux, PR e merge.
