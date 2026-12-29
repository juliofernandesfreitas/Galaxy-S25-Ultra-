# Central do PC para Linux

A mesma Central do PC do Windows, em duas partes:

- **Serviço** (`centraldopc.service`): roda como root pelo systemd, mesmo sem ninguém logado. Lê os sensores pelo
  hwmon do kernel (nct6775/nct6798 e asus-ec nas placas ASUS, k10temp no Ryzen, NVMe, drivetemp nos SATA), mede o
  consumo do processador (RAPL) e da placa de vídeo NVIDIA (NVML), controla as ventoinhas por PWM e atende o celular
  na porta 5577. Quando para (ou cai), devolve as ventoinhas para a BIOS.
- **Janela** (`centraldopc`): o programa do menu, com o mesmo visual e as mesmas abas do Windows (Ventoinhas,
  Gabinete 3D, Gráficos, Sensores, Sessões, Energia, Configurações e o Assistente IA). Pode fechar à vontade: o
  serviço continua controlando as ventoinhas.

O app do celular conecta no Linux do mesmo jeito que no Windows (mesmo código de pareamento e QR code).

## Instalar

Na página de [Releases](https://github.com/juliofernandesfreitas/Galaxy-S25-Ultra-/releases/latest):

- **Ubuntu, Linux Mint, Debian, Pop!_OS, Zorin**: baixe o `centraldopc_X.Y.Z_amd64.deb` e abra com dois cliques, ou
  `sudo apt install ./centraldopc_X.Y.Z_amd64.deb`. O serviço já fica ligado e inicia com o computador.
- **Outras distribuições** (Fedora, Arch, openSUSE...): baixe o `CentralDoPC-X.Y.Z-x86_64.AppImage`, dê permissão de
  execução (`chmod +x`) e abra. Na primeira vez a janela instala o serviço em `/opt/centraldopc` (pede a senha).

A chave que a janela usa para falar com o serviço só pode ser lida pelos administradores do PC (grupo `sudo` ou `wheel`).
Se o seu usuário não for administrador, a janela pede a senha de um administrador uma vez e guarda a chave só para você.

As versões novas aparecem em **Configurações › Sobre**. Pelo `.deb`, o serviço baixa, confere o sha256 e instala
sozinho. Pelo AppImage, a janela baixa o AppImage novo por cima do atual e depois atualiza o serviço.

## O que muda em relação ao Windows

- Não tem o FPS dos jogos nem a aba Overclock da placa de vídeo.
- As sessões de jogo são detectadas pelos processos do Steam (inclusive Proton), Lutris e Heroic.
- Desligar, suspender e "desligar todo dia às" usam o systemd (`systemctl poweroff/suspend`).

## Se faltar sensor

A aba Configurações › Sobre mostra os drivers que o Linux carregou e o que falta. O mais comum:

- Placa-mãe sem ventoinhas na lista: `sudo modprobe nct6775`. Em placas ASUS mais antigas ou com o kernel antigo,
  pode ser preciso o parâmetro `acpi_enforce_resources=lax` no GRUB.
- `centraldopc-servico --sensores` (em `/opt/centraldopc/servico`) lista tudo o que foi achado, sem mexer em nada.
- Registro do serviço: `journalctl -u centraldopc`.

## Monitor pelo celular (opcional)

Brilho, contraste, volume, entrada e energia do monitor pelo app usam o DDC/CI. Instale o `ddcutil` (`sudo apt install ddcutil`);
o serviço carrega o módulo `i2c-dev` sozinho (para valer em todo boot: `echo i2c-dev | sudo tee /etc/modules-load.d/i2c-dev.conf`).
Se o monitor não aparecer, ligue "DDC/CI" no menu dele e use cabo DisplayPort ou HDMI direto, sem adaptador. Na placa NVIDIA, use o driver proprietário.

## Firewall (opcional)

O pacote traz `centraldopc-firewall` (ufw: libera só o Tailscale, a rede de casa nas portas da Central e o SSH, se ativo).
Ele não roda sozinho. Veja `linux/firewall/LEIA-ME.md`.

## Remover

- `.deb`: `sudo apt remove centraldopc` (`purge` apaga também a configuração em `/var/lib/centraldopc`).
- AppImage: `sudo /opt/centraldopc/servico/centraldopc-servico --desinstalar` e apague o arquivo `.AppImage`.

## Para quem mexe no código

- `linux/Servico`: o serviço. Reaproveita o código do Windows (`ControleVentoinhas/`) com uma camada que imita a
  LibreHardwareMonitor em cima do sysfs (`Lhm/`).
- `linux/Janela`: a janela em Avalonia. Fala com o serviço pela mesma API do celular, mais as rotas `/api/local/*`
  (só deste PC, com a chave de `/run/centraldopc/janela.json`).
- `linux/teste/pc-simulado.py`: cria um sysfs falso igual ao PC do Júlio (ROG STRIX B550-F, Ryzen 7 5700X) e mexe as
  leituras. Rodar o serviço com `CENTRALDOPC_SYSFS=<pasta> CENTRALDOPC_RUN=<pasta>/run` usa esse PC simulado.
- `linux/teste/cliente`: testa as rotas do celular e da janela com o código do próprio app (`dotnet run -- <pasta>/run`).
- `centraldopc --prints <pasta> [--estados] [--claro]`: tira uma foto de cada aba (sem abrir janela).
- `linux/empacotar.sh`: monta o `.deb` e o AppImage. O workflow `versao-linux.yml` publica os dois no Releases
  da mesma versão do Windows (a `<Version>` de `ControleVentoinhas/ControleVentoinhas.csproj`).
