#!/usr/bin/env bash
# Testa linux/firewall/centraldopc-firewall.sh com um ufw falso (nada é mudado de verdade): bash linux/teste/firewall-teste.sh
set -u
AQUI="$(cd "$(dirname "$0")" && pwd)"
SCRIPT="$AQUI/../firewall/centraldopc-firewall.sh"
TMP="$(mktemp -d)"; trap 'rm -rf "$TMP"' EXIT
cat > "$TMP/ufw" <<'FAKE'
#!/bin/sh
echo "$*" >> "$UFW_LOG"
exit 0
FAKE
chmod +x "$TMP/ufw"
export CENTRALDOPC_UFW="$TMP/ufw" UFW_LOG="$TMP/log"
falhas=0
ok() { echo "OK    $1"; }
nok() { echo "FALHA $1"; falhas=$((falhas+1)); }
checa() { if eval "$2"; then ok "$1"; else nok "$1"; fi; }

# 1. Só mostrar: não roda nada
: > "$UFW_LOG"
saida="$(bash "$SCRIPT" --sem-ssh 2>&1)"
checa "mostrar não chama o ufw" '[ ! -s "$UFW_LOG" ]'
checa "mostrar lista as regras da Central (5577/tcp e 5578/udp da rede de casa)" 'echo "$saida" | grep -q "port 5577 proto tcp" && echo "$saida" | grep -q "port 5578 proto udp" && echo "$saida" | grep -q "192.168.0.0/24"'
checa "mostrar libera o tailscale0" 'echo "$saida" | grep -q "allow in on tailscale0"'
checa "sem SSH ativo e com --sem-ssh não abre a porta 22" '! echo "$saida" | grep -q "port 22 "'

# 2. Aplicar: libera antes de bloquear e de ligar; nunca reset
: > "$UFW_LOG"
bash "$SCRIPT" --aplicar --sim --ssh-porta 2222 --porta 5590 --rede 10.0.0.0/24 >/dev/null 2>&1
checa "aplicar libera a porta e a rede escolhidas" 'grep -q "allow from 10.0.0.0/24 to any port 5590 proto tcp" "$UFW_LOG"'
checa "aplicar libera o SSH só da rede de casa e do tailscale0" 'grep -q "allow from 10.0.0.0/24 to any port 2222 proto tcp" "$UFW_LOG" && grep -q "allow in on tailscale0 to any port 2222 proto tcp" "$UFW_LOG" && ! grep -q "allow 2222\|allow 22/" "$UFW_LOG"'
checa "aplicar nunca faz reset" '! grep -qi "reset" "$UFW_LOG"'
ln_allow="$(grep -n "allow in on tailscale0 comment" "$UFW_LOG" | head -1 | cut -d: -f1)"
ln_deny="$(grep -n "default deny incoming" "$UFW_LOG" | head -1 | cut -d: -f1)"
ln_enable="$(grep -n -- "--force enable" "$UFW_LOG" | head -1 | cut -d: -f1)"
checa "ordem: libera, depois bloqueia, depois liga (não derruba a sessão aberta)" '[ -n "$ln_allow" ] && [ "$ln_allow" -lt "$ln_deny" ] && [ "$ln_deny" -lt "$ln_enable" ]'
checa "aplicar não bloqueia o que sai (default allow outgoing)" 'grep -q "default allow outgoing" "$UFW_LOG"'

# 3. Sem "sim": cancela e não muda nada
: > "$UFW_LOG"
echo "nao" | bash "$SCRIPT" --aplicar --sem-ssh >/dev/null 2>&1
checa "responder diferente de sim cancela (o ufw não é chamado)" '[ ! -s "$UFW_LOG" ]'

# 4. Remover: só tira as regras da Central e desliga
: > "$UFW_LOG"
bash "$SCRIPT" --remover --sem-ssh >/dev/null 2>&1
checa "remover apaga as regras da Central e desliga o ufw" 'grep -q -- "--force delete allow in on tailscale0" "$UFW_LOG" && grep -q -- "--force disable" "$UFW_LOG" && ! grep -qi "reset" "$UFW_LOG"'

# 5. Entradas inválidas
checa "porta inválida é recusada" '! bash "$SCRIPT" --porta abc >/dev/null 2>&1'
checa "rede inválida é recusada" '! bash "$SCRIPT" --rede "1.2.3.4; rm -rf /" >/dev/null 2>&1'
checa "opção desconhecida é recusada" '! bash "$SCRIPT" --apagar-tudo >/dev/null 2>&1'

# 6. Sessão SSH de fora das redes liberadas: avisa e não aplica
: > "$UFW_LOG"
SSH_CONNECTION="8.8.8.8 50000 192.168.0.9 22" bash "$SCRIPT" --aplicar --sim --sem-ssh >/dev/null 2>&1; rc=$?
checa "sessão SSH vinda de fora da rede liberada: recusa (código 3) sem mudar nada" '[ "$rc" -eq 3 ] && [ ! -s "$UFW_LOG" ]'
: > "$UFW_LOG"
SSH_CONNECTION="192.168.0.50 50000 192.168.0.9 22" bash "$SCRIPT" --aplicar --sim --sem-ssh >/dev/null 2>&1
checa "sessão SSH da rede de casa: aplica" 'grep -q -- "--force enable" "$UFW_LOG"'

bash -n "$SCRIPT" && ok "sintaxe do script (bash -n)" || nok "sintaxe do script"
[ "$falhas" -eq 0 ] && echo "Tudo certo." || { echo "$falhas falha(s)."; exit 1; }
