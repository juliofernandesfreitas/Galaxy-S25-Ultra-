# Central do PC para Android

App .NET MAUI (Android) que conecta ao servidor local do programa do PC
(ver `docs/API-celular.md`) para ver temperaturas e RPM e trocar perfis e modos.

## Telas

- **Conectar**: procura PCs na rede (UDP 5578, `CV_DISCOVER`) ou aceita o endereço digitado (`192.168.0.15` ou `192.168.0.15:5577`).
- **Parear**: código de 6 dígitos mostrado no PC em Configurações → Celular. O token fica no SecureStorage do Android.
- **Painel**: CPU/GPU (temperatura e uso), perfis em botões grandes, ventoinhas, temperaturas, discos (saúde do SSD) e Pausar/Retomar.
- **Jogo**: FPS do jogo, medidores de temperatura e uso de CPU/GPU, RAM, clocks e consumo; perfil com um toque; tela cheia e tela sempre ligada. Pede `setRate` 250 ms pelo WebSocket.
- **Widget** (tela inicial): temperatura e uso de CPU/GPU, FPS, perfil ativo e 4 botões de perfil. Atualiza a cada minuto por alarme e a cada 3 s com o app aberto.
- **Ventoinhas**: Auto (BIOS) / Manual / Curva por ventoinha; no Manual, controle deslizante (envia ao soltar).
- **Ajustes**: PC conectado, trocar/esquecer PC, manter tela ligada, vibrar em alerta.

Atualização ao vivo pelo WebSocket `/ws` (plano B: consulta HTTP a cada 2 s). Comandos vão por HTTP.
Se o PC recusar o token (401), o app volta para o pareamento.

## Compilar

Requisitos: .NET 10 SDK, `dotnet workload install maui-android`, JDK 17+ e Android SDK (plataforma 36).

```bash
cd android/ControleVentoinhasMobile
dotnet publish -c Release -f net10.0-android
# APK: bin/Release/net10.0-android/publish/com.juliofreitas.controleventoinhas-Signed.apk
```

Para manter a mesma assinatura entre versões (e poder atualizar sem desinstalar), passe a keystore:
`-p:AndroidKeyStore=true -p:AndroidSigningKeyStore=... -p:AndroidSigningKeyAlias=ventoinhas -p:AndroidSigningStorePass=... -p:AndroidSigningKeyPass=...`.
No GitHub Actions use os segredos `ANDROID_KEYSTORE_B64` e `ANDROID_KEYSTORE_PASS`.

## Testes

`tests/mock` é um servidor falso que segue o contrato da API; `tests/client` testa
`ApiClient`, `Discovery` e o WebSocket contra ele:

```bash
cd android/tests
dotnet run --project mock &
dotnet run --project mock -- --antigo &   # servidor antigo, sem "perf"
dotnet run --project client
```

Visual no estilo CyberHUD da Central do PC (mesma paleta do `Theme.cs`). Fontes Rajdhani e JetBrains Mono (SIL OFL, ver `licencas-fontes/`).
