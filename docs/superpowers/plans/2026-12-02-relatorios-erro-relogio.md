# Relatórios de erro do relógio para o celular Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Quando o relógio dá erro (queda do app, erro do Bloco, sem conexão com o PC, teste de conexão que falha), ele manda um relatório para o celular pelo Bluetooth e o celular avisa com uma notificação que abre o "compartilhar" com o texto.

**Architecture:** O relógio guarda os relatórios numa fila em arquivo (`erros.jsonl`, até 30) e os envia pelo Wear Data Layer (`MessageClient`, caminho `/cv/erro`); só sai da fila quando o envio é aceito, então volta a tentar quando o celular aparece. O celular (`WatchBridgeService`) grava em `relatorios-relogio.log` e notifica.

**Tech Stack:** .NET 10 for Android, Wear Data Layer, `NotificationCompat`.

**Spec:** pedido do Júlio na thread do relógio (2026-12-02): "Consegue criar um sistema para encaminhar relatórios de erro para o telefone?" ("Pode ser").

## Global Constraints

- Relógio 1.14.0 (`ApplicationVersion` 20) e celular 2.30.0 (`ApplicationVersion` 39), cada um com entrada no topo do seu produto em `ControleVentoinhas/Versoes.json`.
- Relatório sem token do PC; nada de rosa, roxo ou magenta; textos em português.
- Mensagem do Data Layer até 8 000 bytes (corta o texto).
- O APK do celular fica só em `/mnt/project-files/app-android/` (a publicação do release `celular-v…` só quando o Júlio pedir); o do relógio em `/mnt/project-files/app-android/relogio/`.

## Review Focus

- Celular desligado/longe: o relatório fica na fila e sai quando ele aparecer.
- O mesmo erro em laço: no máximo um por 30 min por assinatura (sem inundar o celular).
- Queda do app: o relatório é gravado antes de o processo morrer e enviado na próxima abertura.
- Celular com app antigo (sem `/cv/erro`): a mensagem é ignorada sem derrubar a ponte.
- Texto enorme: cortado em 8 000 bytes, ainda válido como UTF‑8.

---

### Task 1: `ErrorReport` no relógio

**Files:**
- Create: `android/CentralRelogio/ErrorReport.cs`
- Modify: `MainActivity.cs` (`OnCreate`: `ErrorReport.Install(this)`; `RunTest`: relatório se algum caminho falhou; `Poll` bom: `_ = ErrorReport.FlushAsync()`), `MonitorService.cs` (`OnCreate` Install; laço: `FlushAsync`; aviso de 2 min offline: `Add("offline", …)`), `PcTileService.cs` e `PcPowerTileService.cs` (no catch que grava `tile-erro.txt`: `Add("bloco", …)`)

**Interfaces:**
- Produces: `static void ErrorReport.Install(Context ctx)`; `static void Add(string kind, string title, string detail)` (assinatura = `kind + title`, no máximo um por 30 min; grava na fila e chama `FlushAsync`); `static Task FlushAsync()` (no máximo uma execução por vez e a cada 20 s); `static string Snapshot()`: versão, aparelho, modo, canal, estado do túnel, `Diag.DirectReason`, resultado de cada caminho.

- [ ] **Step 1:** `Install` guarda o contexto de aplicação e liga `AppDomain.CurrentDomain.UnhandledException`, `TaskScheduler.UnobservedTaskException` e `AndroidEnvironment.UnhandledExceptionRaiser` a `Add("queda", …)`.
- [ ] **Step 2:** `Add` acrescenta uma linha JSON `{id, at, v, kind, title, text}` a `erros.jsonl` (fila de no máximo 30; descarta a mais antiga), com `text = detail + "\n\n" + Snapshot()` cortado em 8 000 bytes.
- [ ] **Step 3:** `FlushAsync` pega os nós conectados (`GetNodeClient(...).GetConnectedNodes()`), manda cada relatório em `/cv/erro` ao nó mais próximo e remove da fila os aceitos.
- [ ] **Step 4:** Ligar os pontos de captura (lista em Files). Compilar: `dotnet build -c Debug` → "0 Error(s)".

### Task 2: Recepção no celular

**Files:**
- Create: `android/ControleVentoinhasMobile/Platforms/Android/WatchErrors.cs`
- Modify: `WatchBridgeService.cs` (`OnMessageReceived`: caminho `/cv/erro` vai para `WatchErrors.Receive`), `Background/Notifications.cs` (canal `rel`), `ControleVentoinhasMobile.csproj` (2.30.0 / 39)

**Interfaces:**
- Produces: `static void WatchErrors.Receive(Context ctx, byte[] data)`: lê `{id, at, v, kind, title, text}`, acrescenta a `relatorios-relogio.log` (guarda os últimos 64 KB) e notifica; tocar na notificação abre o "compartilhar" com o texto completo. Ignora o mesmo `id` duas vezes.

- [ ] **Step 1:** Canal `rel` "Relatórios de erro do relógio" em `Notifications.Kinds` (um toque curto).
- [ ] **Step 2:** `Receive` como descrito; JSON inválido é ignorado.
- [ ] **Step 3:** Compilar o celular (Debug): "0 Error(s)".

### Task 3: Versões, juntar e APKs

- [ ] **Step 1:** `CentralRelogio.csproj` 1.14.0 / 20; `Versoes.json` (`relogio` e `app`); CLAUDE.md (relógio e celular).
- [ ] **Step 2:** PR, CI verde, juntar.
- [ ] **Step 3:** APKs assinados conferidos (`aapt` + SHA-256 `2f01f9fc…8911aa`): relógio 1.14.0 e celular 2.30.0.
- [ ] **Step 4:** Responder com os dois caminhos e dizer que o celular precisa do 2.30.0 para receber.
