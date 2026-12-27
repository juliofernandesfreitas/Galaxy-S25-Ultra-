# Protótipo da janela nova no Windows: plano de implementação

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** abrir no Windows a janela Avalonia (`linux/Janela`) ligada ao programa atual, para o usuário sentir a troca entre Ventoinhas e Configurações.

**Architecture:** o programa WinForms segue como motor e, com `--janela-nova`, sobe o servidor e abre a janela como processo filho, passando porta e chave por variável de ambiente (sem arquivo em disco). As rotas `/api/local/*` passam a ser comuns aos dois sistemas.

**Tech Stack:** .NET 10, Avalonia 11.3, Kestrel (já usado), TestesPC.

**Spec:** `docs/superpowers/specs/2026-12-27-interface-windows-gpu-design.md` (etapa 1)

## Global Constraints
- Textos em português. Estilo CyberHUD, nunca rosa nem roxo.
- Sem `--janela-nova`, o programa se comporta exatamente como hoje. Sem mudança de versão nem publicação.
- A aba Gabinete não muda. A janela do Linux não pode mudar de comportamento.
- `/api/local/*` só aceita 127.0.0.1 com a chave local; chave de celular recebe 403.

## Review Focus
- Celular desligado nas Configurações: a janela nova funciona e o PC não fica visível na rede.
- Porta ocupada (Central instalada aberta): mensagem clara, sem travar.
- Janela fechada ou morta: ventoinhas continuam controladas; abrir de novo funciona.
- Programa fechado com a janela aberta: a janela fecha junto.
- Ação da aba Configurações que o Windows ainda não tem: avisa "use a tela atual", sem erro técnico.

---

### Task 1: Rotas locais comuns
**Files:** Create `ControleVentoinhas/RemoteApi.Local.cs`; Modify `linux/Servico/RemoteServer.Linux.cs`, `linux/Servico/CentralDoPC.Servico.csproj` (link); Test `TestesPC/Program.cs`.
**Interfaces produzidas:** `RemoteServer.LocalTokenHash` (SHA-256 hex, como hoje), a trava de `/api/local`, `GET /api/local/fans`, `POST /api/local/fans/{id}/identify|calibrate`, `POST /api/local/pair/new`, `POST /api/local/devices/forget`, `GET|POST /api/local/ai`, `GET|POST /api/local/datalog`; `partial void MapPlatformLocal(RouteGroupBuilder g)` para o que é de cada sistema (`/info`, `/remote`, `/update*`, `/events`, `/sensors/watch`, `/case`). `IRemoteHost` ganha `bool Identify(string fanId)` e `string? Calibrate(string fanId, bool cancel)`.
- [ ] Teste `TestLocalRoutes`: servidor em loopback com hardware `Offline`; `GET /api/local/fans` sem chave = 401/403; com chave de aparelho pareado = 403; com a chave local = 200 e campo `fans`.
- [ ] Rodar no CI "Testes do PC": falha por rota inexistente.
- [ ] Mover o código comum para `RemoteApi.Local.cs`; Linux fica só com `MapPlatformLocal`.
- [ ] Verificar: compilam Windows e serviço; `linux/teste/cliente` passa como antes; CI verde. Commit.

### Task 2: Windows responde à janela
**Files:** Create `ControleVentoinhas/RemoteApi.Local.Windows.cs`; Modify `ControleVentoinhas/MainForm.cs`; Test `TestesPC/Program.cs`.
**Interfaces:** `GET /api/local/info` com os mesmos campos do Linux (`version`, `lastEvent`, dados de celular/pareamento); `POST /api/local/remote`; `/update`, `/update/check`, `/update/install` respondem 409 "Atualize pela tela atual."; `/events` devolve lista vazia; `/sensors/watch` liga a leitura de todos por 30 s; `/case` 409 "Gabinete: use a tela atual."
- [ ] Teste: `/api/local/info` traz `version`; `/api/local/update/install` = 409.
- [ ] Implementar; CI verde. Commit.

### Task 3: A janela compila e conecta no Windows
**Files:** Modify `linux/Janela/Conexao.cs`, `linux/Janela/Hud.cs`, `linux/Janela/Program.cs`.
**Interfaces:** variável `CENTRALDOPC_JANELA="porta:chave"` tem prioridade em `Conexao.ReadKey`; no Windows não chamar `systemctl`/`pkexec` (mostrar "Abra a Central do PC"), abrir links com `UseShellExecute`, `Win32PlatformOptions` padrão (placa de vídeo).
- [ ] Verificar no Linux simulado: `--prints` das abas Ventoinhas e Config sai igual antes e depois.
- [ ] `dotnet build -r win-x64` sem erros. Commit.

### Task 4: Abrir e empacotar para o teste
**Files:** Create `ControleVentoinhas/MainForm.NewWindow.cs`; Modify `ControleVentoinhas/Program.cs`, `.github/workflows/testes-pc.yml`.
**Interfaces:** `--janela-nova`: gera a chave, define `LocalTokenHash`, sobe o servidor (`LoopbackOnly` se o celular estiver desligado) e inicia `janela\centraldopc.exe` ao lado do executável com `CENTRALDOPC_JANELA`; fecha o filho ao sair.
- [ ] O workflow publica a janela em `pacote/janela/` junto do pacote de teste (artefato `CentralDoPC-teste`).
- [ ] Remover `MainForm.Medida.cs` só depois de colher os tempos da tela atual.
- [ ] Verificar no PC do usuário: abrir com `--janela-nova`, trocar entre Ventoinhas e Configurações; o usuário diz se está fluido. Parar aqui.
