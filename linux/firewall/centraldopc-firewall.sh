#!/usr/bin/env bash
# Firewall da Central do PC no Debian 13 (ufw).
#
# O que faz (só quando você manda aplicar):
#   - libera TUDO que chega pela placa do Tailscale (tailscale0);
#   - libera a rede de casa (padrão 192.168.0.0/24) só nas portas da Central do PC: 5577/tcp (celular e relógio) e 5578/udp (descoberta);
#   - libera o SSH (só da rede de casa e do Tailscale) SE o SSH estiver ativo neste PC;
#   - bloqueia o resto que chega de fora (default deny incoming). Conexões que já estão abertas (inclusive a sua, por SSH)
#     continuam: o ufw aceita o tráfego "RELATED,ESTABLISHED" antes de qualquer regra.
# O que NÃO faz: não apaga regras suas, não faz "ufw reset", não mexe no que SAI do PC.
#
# Uso:
#   centraldopc-firewall.sh                 só MOSTRA os comandos (não muda nada)
#   sudo centraldopc-firewall.sh --aplicar  mostra, pede "sim", aplica e dá 60 s para você confirmar que ainda tem acesso
#   sudo centraldopc-firewall.sh --remover  tira as regras da Central e desliga o ufw
#   centraldopc-firewall.sh --status        mostra o ufw atual
# Opções: --porta N (TCP da Central, padrão 5577)  --rede CIDR (padrão 192.168.0.0/24)  --ssh-porta N  --sem-ssh
#         --seguro SEGUNDOS (rede de segurança, padrão 60; 0 desliga)  --sim (não pergunta)  --forcar (ignora o aviso do SSH)
# Instalar o ufw:  sudo apt install ufw
# Teste: CENTRALDOPC_UFW aponta para um ufw falso.
set -euo pipefail

UFW="${CENTRALDOPC_UFW:-ufw}"
MODO=mostrar
PORTA=5577
DESCOBERTA=5578
REDE=192.168.0.0/24
SSH_PORTA=""
SEM_SSH=0
SEGURO=60
SIM=0
FORCAR=0

uso() { sed -n '2,/^set -euo/p' "$0" | sed '$d' | sed 's/^# \{0,1\}//'; }

while [ $# -gt 0 ]; do
  case "$1" in
    --mostrar) MODO=mostrar ;;
    --aplicar) MODO=aplicar ;;
    --remover) MODO=remover ;;
    --status) MODO=status ;;
    --porta) PORTA="${2:?falta o número da porta}"; shift ;;
    --rede) REDE="${2:?falta a rede, ex.: 192.168.0.0/24}"; shift ;;
    --ssh-porta) SSH_PORTA="${2:?falta a porta do SSH}"; shift ;;
    --sem-ssh) SEM_SSH=1 ;;
    --seguro) SEGURO="${2:?falta os segundos}"; shift ;;
    --sim) SIM=1 ;;
    --forcar) FORCAR=1 ;;
    -h|--ajuda|--help) uso; exit 0 ;;
    *) echo "Opção desconhecida: $1" >&2; uso >&2; exit 2 ;;
  esac
  shift
done

case "$PORTA" in ''|*[!0-9]*) echo "A porta precisa ser um número." >&2; exit 2 ;; esac
[ "$PORTA" -ge 1024 ] && [ "$PORTA" -le 65534 ] || { echo "Porta fora de 1024 a 65534." >&2; exit 2; }
case "$REDE" in *[!0-9./]*|'') echo "Rede inválida: $REDE (use algo como 192.168.0.0/24)." >&2; exit 2 ;; esac
case "$SEGURO" in ''|*[!0-9]*) echo "--seguro precisa ser um número de segundos." >&2; exit 2 ;; esac

# ---- SSH ativo? ----
ssh_ativo() {
  systemctl is-active --quiet ssh 2>/dev/null || systemctl is-active --quiet sshd 2>/dev/null
}
if [ "$SEM_SSH" -eq 0 ] && [ -z "$SSH_PORTA" ] && ssh_ativo; then
  SSH_PORTA="$(ss -H -ltnp 2>/dev/null | awk '/sshd/ { n = split($4, a, ":"); print a[n]; exit }')"
  SSH_PORTA="${SSH_PORTA:-22}"
fi
[ "$SEM_SSH" -eq 1 ] && SSH_PORTA=""

# ---- Regras (a ordem importa: primeiro liberar, só no fim bloquear e ligar) ----
REGRAS=(); COMENTARIOS=()
regra() { REGRAS+=("$1"); COMENTARIOS+=("$2"); }
regra "allow in on tailscale0" "Central do PC: Tailscale"
regra "allow from $REDE to any port $PORTA proto tcp" "Central do PC: celular e relogio"
regra "allow from $REDE to any port $DESCOBERTA proto udp" "Central do PC: descoberta"
if [ -n "$SSH_PORTA" ]; then
  regra "allow from $REDE to any port $SSH_PORTA proto tcp" "Central do PC: SSH da rede de casa"
  regra "allow in on tailscale0 to any port $SSH_PORTA proto tcp" "Central do PC: SSH pelo Tailscale"
fi

rodar() { echo "+ $UFW $*"; if [ "$MODO" != mostrar ]; then eval "$UFW $*"; fi; }

# ---- Aviso: a sessão SSH atual vem de fora das redes liberadas? ----
if [ "$MODO" = aplicar ] && [ -n "${SSH_CONNECTION:-}" ] && [ "$FORCAR" -eq 0 ] && command -v python3 >/dev/null 2>&1; then
  cliente="${SSH_CONNECTION%% *}"
  if ! python3 - "$cliente" "$REDE" <<'PY'
import ipaddress, sys
c = ipaddress.ip_address(sys.argv[1])
liberadas = [ipaddress.ip_network(sys.argv[2], strict=False), ipaddress.ip_network("100.64.0.0/10"), ipaddress.ip_network("fd7a:115c:a1e0::/48"), ipaddress.ip_network("127.0.0.0/8")]
sys.exit(0 if any(c in n for n in liberadas if n.version == c.version) else 1)
PY
  then
    echo "Esta sessão SSH vem de $cliente, que NÃO está na rede liberada ($REDE) nem no Tailscale." >&2
    echo "Ela continuaria aberta, mas você não conseguiria entrar de novo. Use --forcar se quer mesmo assim." >&2
    exit 3
  fi
fi

case "$MODO" in
  status) eval "$UFW status verbose"; exit 0 ;;
  mostrar)
    echo "# Isto é só uma PRÉVIA: nada foi mudado. Para aplicar: sudo $0 --aplicar"
    [ -n "$SSH_PORTA" ] && echo "# SSH ativo na porta $SSH_PORTA: liberado só da rede de casa e do Tailscale." || echo "# SSH: não encontrei ativo (ou --sem-ssh): nenhuma regra de SSH."
    ;;
  aplicar|remover)
    if [ "$(id -u)" -ne 0 ] && [ -z "${CENTRALDOPC_UFW:-}" ]; then echo "Rode com sudo." >&2; exit 1; fi
    command -v "${UFW%% *}" >/dev/null 2>&1 || { echo "O ufw não está instalado. Instale com: sudo apt install ufw" >&2; exit 1; }
    ;;
esac

if [ "$MODO" = remover ]; then
  for r in "${REGRAS[@]}"; do rodar "--force delete $r" || true; done   # o comentário não entra na busca da regra
  rodar "--force disable"
  echo "Pronto: as regras da Central foram tiradas e o ufw foi desligado."
  exit 0
fi

if [ "$MODO" = aplicar ] && [ "$SIM" -eq 0 ]; then
  printf 'Aplicar isto agora? Digite "sim": '
  read -r resp
  [ "$resp" = "sim" ] || { echo "Cancelado, nada foi mudado."; exit 0; }
fi

for i in "${!REGRAS[@]}"; do rodar "${REGRAS[$i]} comment '${COMENTARIOS[$i]}'"; done
rodar "default deny incoming"
rodar "default allow outgoing"
rodar "--force enable"

if [ "$MODO" = mostrar ]; then
  echo "# (rede de segurança ao aplicar: $SEGURO s para você confirmar; sem confirmar, o ufw é desligado)"
  exit 0
fi

echo "Firewall ligado. As conexões que já estavam abertas continuam."
if [ "$SEGURO" -gt 0 ] && [ -t 0 ] && [ "$SIM" -eq 0 ]; then
  printf 'Ainda consegue usar o PC e o celular? Digite "sim" em %s s para manter (senão o firewall é desligado): ' "$SEGURO"
  if read -r -t "$SEGURO" resp && [ "$resp" = "sim" ]; then
    echo "Mantido."
  else
    echo
    rodar "--force disable"
    echo "Sem confirmação: o firewall foi desligado. As regras continuam guardadas; ligue com: sudo ufw enable"
  fi
fi
