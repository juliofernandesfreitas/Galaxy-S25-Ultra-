# Firewall da Central do PC no Debian 13

O script `centraldopc-firewall.sh` (no `.deb`: `/usr/bin/centraldopc-firewall`) liga o `ufw` deixando entrar só:

- tudo que vem pela placa do **Tailscale** (`tailscale0`);
- a rede de casa (`192.168.0.0/24`, mude com `--rede`) **só** nas portas da Central do PC: `5577/tcp` (celular e relógio) e `5578/udp` (descoberta);
- o **SSH**, só da rede de casa e do Tailscale, **se o SSH estiver ativo** neste PC.

O resto que chega de fora é bloqueado. O que sai do PC não muda. As conexões que já estão abertas (inclusive a sua por SSH)
continuam, porque o ufw aceita o tráfego `RELATED,ESTABLISHED` antes das regras. O script nunca faz `ufw reset` nem apaga regras suas.

O pacote **não executa** o script: você escolhe quando.

```sh
sudo apt install ufw                      # se ainda não tiver
centraldopc-firewall                      # só MOSTRA os comandos (não muda nada)
sudo centraldopc-firewall --aplicar       # pede "sim", aplica e dá 60 s para você confirmar que ainda tem acesso
sudo centraldopc-firewall --remover       # tira as regras da Central e desliga o ufw
centraldopc-firewall --status             # ufw status verbose
```

Opções: `--porta N` (se mudou a porta da Central em Configurações), `--rede CIDR`, `--ssh-porta N`, `--sem-ssh`,
`--seguro SEGUNDOS` (rede de segurança; 0 desliga), `--sim` (não pergunta), `--forcar`.

Segurança contra se trancar para fora:

- A rede de segurança: depois de ligar, o script espera você digitar `sim` em 60 s; sem resposta, **desliga o ufw** (as regras ficam guardadas).
- Se você está por SSH de um endereço que não é da rede de casa nem do Tailscale, o script recusa aplicar (use `--forcar` só se for de propósito).
- Se a porta da Central mudar, rode de novo com `--porta`.
- O `ufw` controla só o que chega; o Tailscale continua funcionando porque `tailscale0` fica liberada.

Teste do script (com um `ufw` falso, não muda nada): `bash linux/teste/firewall-teste.sh`.
