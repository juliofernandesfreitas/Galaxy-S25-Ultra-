# Central do PC

Controle de ventoinhas e monitor do PC (Windows e Linux), com app Android e app de relógio (Wear OS).
O usuário escreve em português: textos da interface, commits e PRs em português.

- `ControleVentoinhas/`: programa do PC no Windows (C# WinForms, .NET 10) e o servidor que o celular usa (`RemoteServer.cs`).
- `linux/`: programa do PC no Linux.
- `android/ControleVentoinhasMobile/`: app do celular (.NET MAUI, `net10.0-android`).
- `android/CentralRelogio/`: app do relógio (Wear OS, sem MAUI; linka `Models`, `ApiClient` e `Discovery` do celular).
- `docs/API-celular.md`: contrato da API entre o PC e o celular.
- `ControleVentoinhas/Versoes.json`: histórico de versões mostrado no PC e no celular.

Regras visuais (PC, celular e relógio): estilo CyberHUD colorido; nunca rosa nem roxo.

## App do celular (Android)

Aparelho do usuário: Galaxy S25 Ultra (One UI, tela de 120 Hz).

- Pacote `com.juliofreitas.controleventoinhas`, só arm64. Versão em `ControleVentoinhasMobile.csproj`
  (`ApplicationDisplayVersion` + `ApplicationVersion`). A cada versão nova, ponha a entrada no topo do produto
  `app` em `ControleVentoinhas/Versoes.json`.
- O APK publicado fica em `ControleVentoinhas/app-celular/` (`CentralDoPC.apk` + `.apk.json` + `NOVIDADES.md`).
  Mudar esses arquivos na main publica o release `celular-vX.Y.Z` (workflow `versao-celular.yml`). Só gere e assine
  o APK quando o usuário pedir; mudar só o código não publica nada.
- `android-apk.yml` compila o app em todo push: use como conferência quando não houver SDK Android no ambiente.
- Telas em `Pages/` (herdam `LivePage`), serviços em `Services/`, código só do Android em `Platforms/Android/`
  (partial classes `X.Android.cs`). Preferências do celular em `ConnectionStore` (`Preferences`).
- 120 Hz: anime pelo `Views/FrameClock.cs` / `ViewLoop` / `Motion` (nunca `IDispatcherTimer` nem `FadeTo`);
  desenhe com `Hud.Draw` (Canvas nativo do Android), não com o `ICanvas` do MAUI; nada de `Shadow` em view grande.
- Alertas: `Services/AlertMonitor.cs` recebe cada status (app aberto ou serviço em segundo plano) e avisa por
  notificação; cada tipo tem canal e vibração própria em `Platforms/Android/Background/Notifications.cs`.
- Comandos perigosos (desligar, reiniciar, overclock) passam por `SecureConfirm.AskAsync` (digital ou PIN).
- Windows e Debian do mesmo PC: dois pareamentos (`SavedPc.Id`) ligados pelo `PcId` (hash do UUID da placa-mãe, igual nos dois;
  cabeçalho `X-CV-Pc`). `ConnectionStore.WakeTarget()` empresta a placa de rede (MAC) de um sistema ao outro; `BootSwitch` guarda
  "esperando o PC" (reiniciar no outro sistema ou Wake-on-LAN): enquanto espera, o `LiveService` procura a cada 2 s e `AlertMonitor`
  avisa qual sistema subiu. Ligar o PC: diálogo + contagem de 3 s cancelável (`PowerPage.WakeAsync`).
- `CommandQueue`: fila de comandos sem sinal, SÓ não destrutivos (hoje `profile`); expira em `ExpireMinutes` e dispara em `LiveService.Publish`
  quando o PC volta. Nunca ponha desligar, reiniciar, trocar de sistema ou overclock nela.
- Visitas (PC 3.27): `Pages/GuestsPage.cs` cria/lista/revoga (`/api/guests`) e mostra o QR (`BarcodeGeneratorView`); a visita entra por
  `QrPairing.TryParseGuest` (`cventoinhas://guest?...`, sem código; `SavedPc.GuestUntil`). O PC é quem barra o resto (403).
- Monitor (PC 3.30): `Pages/MonitorPage.cs` (`/api/monitors`, rota `monitor`): sliders mandam só ao soltar (`DragCompleted`), trocar entrada e desligar pedem `confirm` (desligar também `SecureConfirm`), nada de polling; 409/400 mostram o texto do PC. Energia: cartão "Gasto por sistema" (`EnergyPage.ShowSystems`).
  Modo de imagem e ajustes do fabricante (PC 3.32, `MonitorModeDto`/`MonitorExtraDto`): chips do modo (tocar troca, sem `confirm`), cada ajuste E0..FF com chips ou slider (sempre `confirm`, diálogo antes) e `labels` para a pessoa dar nome (os códigos do LG não são confirmados: o app mostra o nome dado ou o código).
- Testes sem aparelho: `android/tests/client` (API contra o mock), `android/tests/fila` (fila, espera do PC, MAC por pcId, QR de visita) e
  `reconexao`/`foradecasa` (precisam do serviço Linux).
- O relógio usa código do celular: ao mudar `Models`, `ApiClient` ou `Discovery`, confira que o relógio ainda compila.
- Testes: `android/tests` (servidor falso + cliente), só para `Services`.

## App do relógio (Wear OS)

Aparelho do usuário: Galaxy Watch (tela redonda). Código em `android/CentralRelogio/`, sem MAUI (Activity e Views do
Android direto). Versão própria 1.x em `CentralRelogio.csproj` (`ApplicationDisplayVersion` + `ApplicationVersion`);
a cada versão nova, ponha a entrada no topo do produto `relogio` em `ControleVentoinhas/Versoes.json`.

- Pacote `com.juliofreitas.controleventoinhas` (IGUAL ao do celular; o Wear Data Layer exige mesmo pacote e mesma chave),
  arm + arm64. `PcLink.cs`: `PhoneLink` (Bluetooth: manda `/cv/req` ao `WatchBridgeService` do celular, que responde
  `/cv/resp`), `DirectLink` (Wi‑Fi do relógio, `PcStore.UseWifi` prende o processo no Wi‑Fi) e `AutoLink` (padrão: BT • Celular → Wi‑Fi Local → Tailscale; sem Bluetooth/celular por perto vira "Nuvem • Celular" e os diretos vão na frente; caminho que falha entra em recuperação com espera 3/6/12 s em `PathHealth`; endereço Tailscale do PC em `host_ts` (de `GET /api/remote` ou digitado em "Pelo Tailscale" no pareamento; esse caminho pede a rede móvel por `PcStore.CellularReadyAsync`, amarra o app à rede VPN que o Android enxerga só durante o pedido e tem prazo de 7 s; o Wi‑Fi tem 4,5 s); o caminho direto guarda um token por sistema do PC (`pc_id`, `tok_<id>`; Windows e Debian têm pareamentos e ids separados) e troca no 401 com X-CV-Id diferente; o 100.x do Tailscale também é um por sistema (`host_ts_<id>`, `PcStore.Directs`); sem pareamento direto (token) os diretos nem são tentados: o Diagnóstico (1.13.2) mostra o motivo por `Diag.DirectReason`/`Diag.VpnState`, e o pareamento "Pelo Tailscale" passa pelo túnel com `DirectLink.OnTailscale`; longe do celular (nuvem), leitura (GET) corre os diretos e a nuvem juntos (`AutoLink.Race`; comando nunca corre em dobro); Offline = 10 s sem leitura, `s_okat`; aviso único após 2 min offline no `MonitorService`). Modo em `PcStore.Mode` (auto/phone/wifi). O código da 1.1.0 foi recuperado do APK.
- Interface (1.13): `MainActivity` hospeda `PagerLayout` com cinco `RoundPage` desenhadas em Canvas (`TelemetryPage`, `PerfisPage` = carrossel vertical de cartões, um por perfil do PC (cor/ícone pelo nome: BIOS verde, Silencioso ciano, Equilibrado azul, Desempenho âmbar, Game laranja, "IA…" verde‑limão; nunca magenta), botão ATIVAR/ATIVO e pílula de duração Permanente/15/30/60 min; arrasto com encaixe, coroa; `PowerPage`,
  `SettingsPage`, `DiagPage` = diagnóstico de rede com `Diag.cs` e "Testar agora") e `DotsView`; `HudState` é o estado compartilhado e `Theme.cs` tem `Pal` (5 temas, fundo #000000) e `Hud.Line/Block`
  (texto que reduz a letra ou quebra em 2 linhas, nunca reticências). Tela 1 sem anéis (pílula do perfil, CPU/GPU com barrinha, Online/Offline); tela 2 = 4 botões + "Desligar PC em:" 15m/30m/1h + "Reiniciar no Linux/Windows" (`BootSwitch.cs`: lê `GET /api/bootswitch` e `os` do status, 2 toques, aviso "Reiniciando FREITAS04 no Debian 13…" em `bs_*` até o PC voltar no sistema pedido ou 5 min; a ponte do celular só repassa `/api/*`). Coroa troca o perfil só na tela 1 (ou no modo clean), somando o eixo Scroll em unidades de giro, e passa os cartões na aba Perfis; perfil com duração volta ao anterior pelo relógio (`PcStore.RevertProfileIfDueAsync`, chaves `pt_prev`/`pt_at`; a API do PC não tem perfil temporário);
  toque longo na tela 1 alterna completo/clean; deslizar para baixo na tela 1 abre a gaveta de conexão (canal em `PcStore.Channel`: bt/wifi/tailscale, gravado em `s_chan`). Arrastar à direita na tela 1 sai do app (`windowSwipeToDismiss` desligado em `styles.xml`).
- CPU na tela (1.14.1): `PcStore.Save` guarda `s_cpu` = `StatusDto.CpuDisplay` (o `cpuShown` do PC com escolha e ajuste; é o que telas, Bloco e complicações mostram) e `s_cpu_raw` = Tctl puro (`Snapshot.CpuRaw`: cor vermelha de 85 °C); o alerta do PC vem do status (`safety`/ventoinha), não de comparar temperatura.
- Relatórios de erro (1.14, celular 2.30): `ErrorReport.cs` guarda a fila em `erros.jsonl` (queda do app, erro do Bloco, 2 min offline, "Testar agora" com falha; um por assinatura a cada 30 min) e manda ao celular em `/cv/erro` pelo Data Layer; o celular (`Platforms/Android/WatchErrors.cs`, chamado pelo `WatchBridgeService`) grava `relatorios-relogio.log` e avisa (canal `rel`; tocar abre o compartilhar).
- Bloco (sem botões Perfil/30 min desde a 1.10; só +15 e Cancelar com desligamento marcado): `PcTileService` desenha sempre da última leitura salva (nunca espera a rede) e cai num texto de erro (grava `tile-erro.txt`)
  se o desenho falhar. O desenho é em Java (`Java/PcTile.java`, `AndroidJavaSource`), com a API original da ProtoLayout: a ligação C#
  devolvia nulos no aparelho (NullPointerException). O C# chama `PcTile.build(...)` por reflexão com os textos e cores prontos.
  Dá para testar o Java numa JVM comum (jars extraídos dos AARs do NuGet). Regras do R8 em `proguard-rules.pro`.
  Ao vivo (1.6.2, `PcStore.TileLive`): `OnTileEnterEvent` lê o PC a cada 1,5 s (e o `AutoLink` põe o Wi‑Fi direto na corrida se o celular passar de 2 s) enquanto o bloco está à vista (`OnTileLeaveEvent` para); `PcStore.NotifyViews`
  pede o redesenho a cada leitura (mínimo 1,5 s, 0,4 s ao vivo; com um pedido agendado para a última leitura); validade do desenho = 5 s.
- `PcStore.cs`: PC pareado, última leitura guardada (o bloco e a complicação mostram dela) e o desligar com contagem.
- `PcTileService.cs` (bloco), `PcPowerTileService.cs` + `Java/PcPowerTile.java` (2º bloco "Ventoinhas e energia": perfil anterior/próximo, Suspender, Ligar/WoL e Reiniciar no outro sistema; energia pede 2 toques em 3 s), `CpuComplicationService.cs` (complicação "CPU do PC") e `Complications.cs` (GPU, Exaustor, PC online e Sistema; base `PcComplicationBase`, `RequestAll`), `MonitorService.cs` (serviço em
  primeiro plano `specialUse`: alerta vibrando, avisos do PC e desligamento com Cancelar; chave "Avisos" no app).
- Não monte layouts da ProtoLayout em C# (a ligação veio sem `DimensionBuilders` e com `Build()` devolvendo `ILayoutElement`):
  mexa em `Java/PcTile.java`.
- Sem SDK Android aqui? `android-apk.yml` também compila o relógio. O APK do relógio só vai para
  `/mnt/project-files/app-android/relogio/` (não para `ControleVentoinhas/`), e só quando o usuário pedir.
- 1.13: trava "Só no pulso" em `Wrist.cs` (sensor off-body, chave `wrist_lock`, comandos críticos; sem sensor passa); `skipTimer` do PC lido de `/api/power` (`skip_timer`) e alterado em Ajustes; atividade em andamento (Ongoing Activity, `Xamarin.AndroidX.Wear.Ongoing`) feita no `MonitorService.Operation()` (id 5, canal `atividade`, abre a tela Energia pelo extra `go`); `MonitorService.Nudge()` acorda o laço depois de um comando. Pinça dupla: sem API pública, só o botão Cancelar da notificação.
- Nunca foi testado num Galaxy Watch real: ao mexer no bloco ou na complicação, mantenha o código defensivo.

## Programa do PC (Windows e Linux)

Hardware do usuário: ROG STRIX B550-F GAMING WIFI II (Nuvoton NCT6798D), Ryzen 7 5700X, GTX 1050 Ti, monitor de 75 Hz.

- Uma versão só para os dois sistemas: `<Version>` de `ControleVentoinhas/ControleVentoinhas.csproj`. A cada versão
  nova, ponha a entrada no topo do produto `pc` em `ControleVentoinhas/Versoes.json`. Mudar a versão na main
  publica o release `vX.Y.Z` (Windows) e depois o `.deb`/AppImage do Linux no mesmo release.
- Windows (`ControleVentoinhas/`): WinForms + LibreHardwareMonitor. `MainForm.cs` (abas e Configurações; seções em
  `Section(...)`), `MainForm.*.cs` (partes: celular/perfis automáticos em `MainForm.Phone.cs`, perfil por jogo em
  `MainForm.GameProfiles.cs`, clima), `HardwareService.cs` (leitura numa thread própria, snapshot `Latest`,
  segurança de 85 °C), `Config.cs` (`config.json` em %AppData%; `EnsureDefaults` normaliza tudo que vem do disco).
- Servidor do celular (comum aos dois sistemas): `RemoteServer.cs` (Kestrel, pareamento, token, WebSocket) e as rotas
  em `RemoteApi*.cs` (partial). Comandos rodam na thread da interface por `OnUi(...)`. Comando perigoso que vem de
  fora chama `Audit(ctx, ...)` (vai para a Linha do tempo com o nome do aparelho). Toda rota nova vai em `docs/API-celular.md`.
- Linux (`linux/`): `Servico/` é o serviço root do systemd que reaproveita os arquivos do Windows por links no
  `.csproj` (arquivo novo comum ao servidor precisa de um `<Compile Include=... Link=...>` lá), com `Lhm/` imitando a
  LibreHardwareMonitor sobre o sysfs e `ServiceHost.cs` no papel do `MainForm`. `Janela/` é a janela Avalonia (só
  código, sem XAML), que fala com o serviço pela mesma API (+ `/api/local/*`). O que muda em `MainForm.Phone.cs`
  quase sempre precisa do mesmo em `ServiceHost.cs`.
- No Linux não há FPS de jogos nem a aba Overclock.
- Pacote 3.27: `PowerPrefs.SkipTimer` ("sem aviso de 30 s": só nos comandos Desligar/Reiniciar/Reiniciar no outro sistema, executa em 2 s; horário, timer e fim do download mantêm o aviso);
  `PcIdentity.cs` (`pcId`, igual no Windows e no Linux do mesmo PC, vai em `/api/info`, pareamento, descoberta, status e `X-CV-Pc`); `TailscaleDiag.cs` + `RemoteApiTailscale.cs` (`GET /api/tailscale`);
  `RemoteApiGuests.cs` (visita: `RemoteDevice.Guest` + `ExpiresAt`, token de 1/4/24 h; escopo em `GuestAllowed`, o resto dá 403; `AppConfig.PairedDevices` é a lista sem visitas, use-a em telas de aparelhos);
  `linux/firewall/centraldopc-firewall.sh` (ufw, só entregue, nunca executado pelo pacote; teste `bash linux/teste/firewall-teste.sh`);
  Windows antes do login: `PreLogin.cs` + `PreLoginTask.cs` (tarefa de boot como SYSTEM, `--antes-do-login --config=...`, `Program.BeforeLogin`, `AppConfig.FolderOverride`, passagem de turno por mutex/evento `Global\ControleVentoinhas_*AntesDoLogin`; nunca testado no Windows real).
  Variáveis só de teste: `CENTRALDOPC_DDCUTIL` (+ `CENTRALDOPC_DDC_STATE`), `CENTRALDOPC_UUID`, `CENTRALDOPC_TAILSCALE` (+ `CENTRALDOPC_TS_STATE`), `CENTRALDOPC_GUEST_SECONDS`.
- Monitor por DDC/CI (3.30): `MonitorModel.cs` (leitores puros: ddcutil, texto MCCS do Windows, EDID, nomes de entrada, porcentagem), `MonitorHub.cs` (cache da procura, trava única, regras: `confirm` para trocar entrada e desligar, `force` para entrada que o monitor não listou),
  `MonitorBackend.cs` (Windows, dxva2; também apaga/acende as telas) e `linux/Servico/Plataforma/MonitorBackend.cs` (ddcutil, carrega i2c-dev sozinho), `RemoteApiMonitors.cs` (`/api/monitors`; visita leva 403). Teste do Linux com `linux/teste/ddcutil-falso.sh`
  (`CENTRALDOPC_DDCUTIL` + `CENTRALDOPC_DDC_STATE`, arquivo `caso`: ok, semi2c, vazio, invalido). O Windows só compila aqui, nunca falou com monitor de verdade.
  Aba Energia: `SystemsView` (Windows) e `Sistemas(e)` (`linux/Janela/Paginas/Energia.cs`) mostram o gasto de cada sistema (`systems` da API, com `todayCost`/`last30Cost`).
- Modo de imagem e ajustes do monitor (3.32): `Vcp.DisplayMode` (0xDC) e os códigos de fabricante 0xE0..0xFF que o monitor respondeu viram `mode` e `extras[]` em `/api/monitors`; `MonitorChange.Extras` (`mode`, `extras`, `labels` no POST; fabricante exige `confirm`). Os códigos do LG NÃO foram confirmados (só se sabe pelas fotos do OnScreen Control): a pessoa testa e dá nome (`AppConfig.MonitorLabels`, "idDoMonitor:E2" e "idDoMonitor:DC:03"). Teste: `ddcutil-falso.sh` (LG responde DC e E2).
- Testador (3.35): `TestadorForm.cs` (`--testador`) roda `Recovery.Probes` + `Testes.Extra` (`Testes.cs`), cada um em processo `--teste=id --detalhe=arq`, mais perguntas manuais; relatório .zip em Documentos\CentralDoPC-Testes. Testes só LEEM. Ao criar recurso novo que dê para verificar, acrescente um teste ou uma pergunta.
- Temperatura da CPU na tela (3.31): `AppConfig.CpuShown` (`CpuChoice`: tctl padrão, ccd, socket) + `CpuOffset` (±30 °C, só na tela). `HardwareSnapshot.CpuDisplay`/`CpuShownName` alimentam medidor, bandeja e gabinete do PC e o `cpuShown` do `/api/status` (o `virtual:cpu` fica Tctl puro: o `AlertMonitor` do celular compara com ele; o celular ainda não mostra `cpuShown`); segurança de 85 °C, curvas e Saúde usam `snap.Cpu` (Tctl puro). `/api/settings` traz `cpuShown`, `cpuOffset` e `cpuOptions` (leitura de cada opção). O "CPU" do Armoury Crate (56 quando o Package marca 67) não existe no LibreHardwareMonitor para a B550-F WIFI II: por isso o ajuste manual.
- Reiniciar no outro sistema (3.26): `BootSwitch.cs` (comum: modelo e leitura do bcdedit/efibootmgr), `BootSwitch.Windows.cs`
  (bcdedit, BitLocker, `Prepare`), `linux/Servico/Plataforma/BootSwitchLinux.cs`, `RemoteApiBoot.cs` (rotas) e
  `PowerControl.RestartInto` (só arma o BootNext no fim do aviso de 30 s). Testes do Linux com `linux/teste/efibootmgr-falso.sh`.
  O Windows não roda aqui: bcdedit/BitLocker só foram compilados e o parser testado com texto de exemplo (inglês e português).

Compilar e testar aqui (sem Windows): `apt-get install -y dotnet-sdk-10.0`; Windows com
`dotnet build -p:EnableWindowsTargeting=true` em `ControleVentoinhas/` (só compila, não roda). Linux de verdade:

```sh
python3 linux/teste/pc-simulado.py /tmp/sim &          # sysfs falso igual ao PC do usuário
CENTRALDOPC_SYSFS=/tmp/sim CENTRALDOPC_RUN=/tmp/sim/run XDG_CONFIG_HOME=/tmp/sim/config \
  linux/Servico/bin/Debug/net10.0/centraldopc-servico &
cd linux/teste/cliente && dotnet run -- /tmp/sim/run     # testa as rotas com o ApiClient do celular
```

A janela tira fotos sem tela: `centraldopc --prints PASTA --abas Config` (com as mesmas variáveis do serviço).
O usuário pediu para não gerar prévias (fotos/vídeos) antes de juntar: só aplicar.
