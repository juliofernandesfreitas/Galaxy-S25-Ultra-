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
- O relógio usa código do celular: ao mudar `Models`, `ApiClient` ou `Discovery`, confira que o relógio ainda compila.
- Testes: `android/tests` (servidor falso + cliente), só para `Services`.
