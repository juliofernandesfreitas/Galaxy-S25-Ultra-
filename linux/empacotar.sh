#!/usr/bin/env bash
# Monta os pacotes da Central do PC para Linux (x86_64):
#   centraldopc_<versão>_amd64.deb         Ubuntu, Linux Mint, Debian, Pop!_OS, Zorin...
#   CentralDoPC-<versão>-x86_64.AppImage   as outras distribuições (Fedora, Arch, openSUSE...)
# e um .sha256 de cada um (a atualização pela janela confere por ele).
#
# Uso: linux/empacotar.sh [pasta-de-saída]
# Precisa do .NET 10 SDK. O AppImage precisa do mksquashfs (squashfs-tools) e do runtime do AppImage:
# o script baixa do GitHub (AppImage/type2-runtime) ou usa o arquivo em $APPIMAGE_RUNTIME.
# A versão vem do csproj do Windows: um número só para os dois programas.
set -euo pipefail

RAIZ="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
SAIDA="${1:-$RAIZ/linux/pacotes}"
mkdir -p "$SAIDA"
SAIDA="$(cd "$SAIDA" && pwd)"
VERSAO="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$RAIZ/ControleVentoinhas/ControleVentoinhas.csproj" | head -1)"
[ -n "$VERSAO" ] || { echo "Não achei a <Version> no csproj do Windows." >&2; exit 1; }
TRAB="$(mktemp -d)"
trap 'rm -rf "$TRAB"' EXIT
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 AVALONIA_TELEMETRY_OPTOUT=1
REPO_URL="https://github.com/juliofernandesfreitas/Galaxy-S25-Ultra-"
DEB="centraldopc_${VERSAO}_amd64.deb"
APPIMAGE="CentralDoPC-${VERSAO}-x86_64.AppImage"

echo "== Central do PC $VERSAO para Linux"

# ---------- 1. Compilar (com o .NET junto: não precisa instalar nada além do pacote) ----------
publicar() {
    dotnet publish "$1" -c Release -r linux-x64 --self-contained true \
        -p:DebugType=None -p:DebugSymbols=false -p:SatelliteResourceLanguages=pt-BR \
        --nologo -v quiet -o "$2"
}
publicar "$RAIZ/linux/Servico/CentralDoPC.Servico.csproj" "$TRAB/servico"
publicar "$RAIZ/linux/Janela/CentralDoPC.Janela.csproj" "$TRAB/janela"
chmod 755 "$TRAB/servico/centraldopc-servico" "$TRAB/janela/centraldopc"
"$TRAB/servico/centraldopc-servico" --versao >/dev/null   # confere que o binário roda aqui

# Arquivos que vão nos dois pacotes
ICONE="$RAIZ/ControleVentoinhas/logo.png"
cat > "$TRAB/centraldopc.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=Central do PC
GenericName=Controle das ventoinhas
Comment=Ventoinhas, temperaturas, consumo de energia e controle pelo celular
Exec=centraldopc
Icon=centraldopc
Terminal=false
Categories=System;Monitor;
Keywords=ventoinha;ventilador;fan;temperatura;sensores;pwm;energia;
StartupWMClass=centraldopc
EOF

# ---------- 2. Pacote .deb ----------
D="$TRAB/deb"
mkdir -p "$D/DEBIAN" "$D/opt/centraldopc" "$D/usr/bin" "$D/usr/share/applications" \
         "$D/usr/share/icons/hicolor/512x512/apps" "$D/usr/lib/systemd/system" "$D/usr/share/doc/centraldopc"
cp -a "$TRAB/servico" "$D/opt/centraldopc/servico"
cp -a "$TRAB/janela" "$D/opt/centraldopc/janela"
# O .NET vai nas duas pastas; os arquivos iguais na pasta da janela viram links para os do serviço (pacote com metade do tamanho)
(
    cd "$D/opt/centraldopc/janela"
    find . -type f -print0 | while IFS= read -r -d '' f; do
        rel="${f#./}"
        orig="../servico/$rel"
        barras="${rel//[^\/]/}"
        for ((i = 0; i < ${#barras}; i++)); do orig="../$orig"; done
        if [ -f "$D/opt/centraldopc/servico/$rel" ] && cmp -s "$f" "$D/opt/centraldopc/servico/$rel"; then ln -sf "$orig" "$f"; fi
    done
)
ln -s /opt/centraldopc/janela/centraldopc "$D/usr/bin/centraldopc"
cp "$TRAB/centraldopc.desktop" "$D/usr/share/applications/centraldopc.desktop"
# Script de firewall (ufw): só é instalado, nunca executado pelo pacote. Uso em /usr/share/doc/centraldopc/LEIA-ME-firewall.md
install -Dm755 "$RAIZ/linux/firewall/centraldopc-firewall.sh" "$D/usr/bin/centraldopc-firewall"
cp "$RAIZ/linux/firewall/LEIA-ME.md" "$D/usr/share/doc/centraldopc/LEIA-ME-firewall.md"
cp "$ICONE" "$D/usr/share/icons/hicolor/512x512/apps/centraldopc.png"
"$TRAB/servico/centraldopc-servico" --unidade > "$D/usr/lib/systemd/system/centraldopc.service"
cat > "$D/usr/share/doc/centraldopc/copyright" <<EOF
Central do PC
$REPO_URL
EOF

cat > "$D/DEBIAN/control" <<EOF
Package: centraldopc
Version: $VERSAO
Architecture: amd64
Maintainer: Central do PC <noreply@github.com>
Installed-Size: $(du -sk --apparent-size "$D" | cut -f1)
Depends: libc6, libgcc-s1, libstdc++6, zlib1g, libssl3t64 | libssl3 | libssl1.1, libicu76 | libicu75 | libicu74 | libicu73 | libicu72 | libicu71 | libicu70 | libicu69 | libicu67 | libicu66, libx11-6, libice6, libsm6, libfontconfig1, kmod, pkexec | policykit-1, systemd
Recommends: lm-sensors, efibootmgr, ddcutil
Section: utils
Priority: optional
Homepage: $REPO_URL
Description: Ventoinhas, temperaturas, consumo e controle pelo celular
 A Central do PC controla as ventoinhas da placa-mãe (PWM pelo hwmon do
 kernel) com perfis e curvas, mostra temperaturas, gráficos, consumo de
 energia e sessões de jogo, e deixa o app Central do PC no Android ver e
 controlar o computador pela rede local.
 .
 O serviço (centraldopc.service) roda como root e devolve as ventoinhas
 para a BIOS quando para. A janela é o programa "Central do PC" do menu.
EOF

cat > "$D/DEBIAN/postinst" <<'EOF'
#!/bin/sh
set -e
if [ "$1" = "configure" ]; then
    # Instalação feita antes pelo AppImage: a unidade do pacote passa a valer
    if [ -f /etc/systemd/system/centraldopc.service ] && grep -q "/opt/centraldopc/servico" /etc/systemd/system/centraldopc.service; then
        rm -f /etc/systemd/system/centraldopc.service
    fi
    rm -f /etc/modules-load.d/centraldopc.conf
    if [ -d /run/systemd/system ]; then
        systemctl daemon-reload || true
        systemctl enable centraldopc.service >/dev/null 2>&1 || true
        systemctl restart centraldopc.service || echo "Central do PC: o serviço não ligou. Veja: journalctl -u centraldopc" >&2
    fi
    command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database -q /usr/share/applications || true
    command -v gtk-update-icon-cache >/dev/null 2>&1 && gtk-update-icon-cache -q -t -f /usr/share/icons/hicolor || true
fi
exit 0
EOF

cat > "$D/DEBIAN/prerm" <<'EOF'
#!/bin/sh
set -e
# Parar o serviço devolve as ventoinhas para a BIOS (ExecStopPost)
if [ -d /run/systemd/system ]; then
    case "$1" in
        remove|deconfigure) systemctl disable --now centraldopc.service >/dev/null 2>&1 || true ;;
        upgrade) systemctl stop centraldopc.service || true ;;
    esac
fi
exit 0
EOF

cat > "$D/DEBIAN/postrm" <<'EOF'
#!/bin/sh
set -e
if [ -d /run/systemd/system ]; then systemctl daemon-reload || true; fi
if [ "$1" = "purge" ]; then rm -rf /var/lib/centraldopc; fi
exit 0
EOF
chmod 755 "$D/DEBIAN/postinst" "$D/DEBIAN/prerm" "$D/DEBIAN/postrm"
find "$D" -path "$D/DEBIAN" -prune -o -type d -exec chmod 755 {} +
dpkg-deb --root-owner-group -Zxz --build "$D" "$SAIDA/$DEB" >/dev/null
echo "   $DEB ($(du -h "$SAIDA/$DEB" | cut -f1))"

# ---------- 3. AppImage ----------
if ! command -v mksquashfs >/dev/null 2>&1; then
    echo "   (sem mksquashfs: o AppImage não foi montado; instale squashfs-tools)"
else
    A="$TRAB/AppDir"
    mkdir -p "$A/usr/lib/centraldopc"
    cp -a "$TRAB/servico" "$A/usr/lib/centraldopc/servico"   # o squashfs junta sozinho os arquivos repetidos
    cp -a "$TRAB/janela" "$A/usr/lib/centraldopc/janela"
    cp "$TRAB/centraldopc.desktop" "$A/centraldopc.desktop"
    cp "$ICONE" "$A/centraldopc.png"
    ln -s centraldopc.png "$A/.DirIcon"
    cat > "$A/AppRun" <<'EOF'
#!/bin/sh
# AppImage da Central do PC: abre a janela. O serviço vai junto e é instalado pela própria janela (pede a senha).
AQUI="$(dirname "$(readlink -f "$0")")"
exec "$AQUI/usr/lib/centraldopc/janela/centraldopc" "$@"
EOF
    chmod 755 "$A/AppRun"
    RUNTIME="${APPIMAGE_RUNTIME:-$TRAB/runtime-x86_64}"
    if [ ! -f "$RUNTIME" ]; then
        curl -fsSL --retry 3 -o "$RUNTIME" "https://github.com/AppImage/type2-runtime/releases/download/continuous/runtime-x86_64"
    fi
    mksquashfs "$A" "$TRAB/app.squashfs" -root-owned -noappend -comp zstd -Xcompression-level 19 -quiet -no-progress >/dev/null
    cat "$RUNTIME" "$TRAB/app.squashfs" > "$SAIDA/$APPIMAGE"
    chmod 755 "$SAIDA/$APPIMAGE"
    echo "   $APPIMAGE ($(du -h "$SAIDA/$APPIMAGE" | cut -f1))"
fi

# ---------- 4. Hashes ----------
cd "$SAIDA"
for f in "$DEB" "$APPIMAGE"; do
    [ -f "$f" ] && sha256sum "$f" | cut -d' ' -f1 | tr -d '\n' > "$f.sha256"
done
echo "== Pronto em $SAIDA"
