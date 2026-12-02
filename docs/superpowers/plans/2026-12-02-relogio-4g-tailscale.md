# Relógio no 4G pelo Tailscale Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** O Galaxy Watch 7 (com o app Tailscale instalado) chega ao PC pelo 4G sozinho, e a aba Diagnóstico diz o motivo exato quando não chega.

**Architecture:** Os caminhos diretos (`DirectLink`) já existem; faltava (a) o relógio ter pareamento direto (token) e o endereço 100.x do PC, (b) o pareamento "Pelo Tailscale" falar pela VPN (hoje não amarra a rede), (c) o Diagnóstico explicar por que Wi‑Fi e Tailscale "nem são tentados" (`·`) e o que fazer.

**Tech Stack:** .NET 10 for Android (sem MAUI), `ConnectivityManager`, Wear OS 5.

**Spec:** pedido do Júlio na thread do relógio (2026-12-02): "Não estou conseguindo conectar com os dados móveis" + foto do Diagnóstico (v1.13.1: BT ✗, Wi‑Fi ·, TS ·, "VPN não detectado", `http://100.107.38.113:5557`); nota do coordenador (Tailscale 1.62.0 instalado e autenticado no relógio).

## Global Constraints

- Nunca rosa, roxo ou magenta; fundo #000000; textos em português.
- Rede (BT→Wi‑Fi→Tailscale, `PathHealth`, `AutoLink.Race`), temas, coroa, gaveta, Diagnóstico por último e regras do R8 ficam como estão.
- Versão do relógio 1.13.2, `ApplicationVersion` 19; entrada no topo de `relogio` em `ControleVentoinhas/Versoes.json`; CLAUDE.md atualizado.
- Pacote `com.juliofreitas.controleventoinhas`; APK assinado só em `/mnt/project-files/app-android/relogio/`.

## Review Focus

- Relógio só pareado pelo celular (sem token direto): Diagnóstico mostra "Sem pareamento direto" em vez de "·" mudo e o teste marca TS ✗ com o motivo.
- Tailscale instalado mas desligado: mensagem "ligue no app Tailscale", não "não detectado".
- Android não lista a rede VPN mas existe `tun`: avisa e ainda tenta.
- Porta guardada diferente de 5577 (a foto mostra 5557): o pareamento "Pelo Tailscale" usa a porta guardada antes da padrão.
- Pareamento pelo Tailscale com o app preso ao BT/Wi‑Fi: tem de passar pelo túnel, como as leituras.

---

### Task 1: Diagnóstico com o motivo de cada caminho

**Files:**
- Modify: `android/CentralRelogio/Diag.cs`, `DiagPage.cs`, `AndroidManifest.xml` (`<queries>` do pacote `com.tailscale.ipn`)

**Interfaces:**
- Produces: `Diag.VpnState(Context) -> (string Text, bool Ok)`, `Diag.DirectReason(Context) -> string?`, `Diag.TunnelInterface() -> bool`, `Diag.TailscaleInstalled(Context) -> bool?`.

- [x] **Step 1:** `VpnNetwork` aceita VPN sem a capacidade INTERNET e a rede ativa; `VpnState` distingue ligado / interface existe / app instalado e desligado / não instalado.
- [x] **Step 2:** `DirectReason` devolve "Sem pareamento direto…" (sem `token` ou `host`) ou "Sem endereço do PC no Tailscale…"; null se pode tentar.
- [x] **Step 3:** `DiagPage` mostra `VpnState` e, na linha do destino, o motivo no lugar do endereço quando houver.
- [ ] **Step 4:** Compilar Debug sem erros: `dotnet build -c Debug -p:AndroidSdkDirectory=/root/android-sdk` → "0 Erro(s)".

### Task 2: Teste e pareamento pelo túnel

**Files:**
- Modify: `android/CentralRelogio/PcLink.cs` (`DirectLink.OnTailscale<T>`), `MainActivity.cs` (`RunTest`, `AskTailscale`, `AskCode`)

**Interfaces:**
- Produces: `static Task<T> DirectLink.OnTailscale<T>(Context ctx, Func<Task<T>> call)`: mesma amarra de `RunTailscale` (Gate, rede móvel, VPN), reutilizada por ele e pelo pareamento.

- [ ] **Step 1:** Extrair a amarra de `RunTailscale` para `OnTailscale`; `RunTailscale` passa a chamá-la (comportamento igual).
- [ ] **Step 2:** `AskCode` pareando um host `tailscale` executa `PairAsync` e o `GET /api/remote` dentro de `OnTailscale`.
- [ ] **Step 3:** `AskTailscale` monta o `DiscoveredPc` com a porta guardada (`port`) se houver, senão `Discovery.DefaultPort`; se der "recusado", tenta a outra.
- [ ] **Step 4:** `RunTest`: se `Diag.DirectReason` != null, `Diag.Fail("tailscale", "Tailscale", motivo)` e `Diag.Fail("wifi", …)` para que o Diagnóstico mostre ✗ e a mensagem.
- [ ] **Step 5:** Compilar Debug: "0 Erro(s)".

### Task 3: Versão 1.13.2, juntar e APK

- [ ] **Step 1:** `CentralRelogio.csproj` 1.13.2 / 19; `Versoes.json` (topo de `relogio`); CLAUDE.md (Diagnóstico com motivos, `DirectLink.OnTailscale`).
- [ ] **Step 2:** Commit, PR com o corpo de atribuição, CI verde, juntar (squash).
- [ ] **Step 3:** `dotnet publish` Release assinado; `aapt dump badging` → `versionName='1.13.2' versionCode='19'`; `apksigner verify --print-certs` com SHA-256 `2f01f9fc…8911aa`; copiar para `/mnt/project-files/app-android/relogio/CentralDoPC-Relogio-1.13.2.apk`.
- [ ] **Step 4:** Responder ao Júlio com o passo dele (parear uma vez por sistema em Ajustes › Parear › Pelo Tailscale) e o APK; nota na memória.
