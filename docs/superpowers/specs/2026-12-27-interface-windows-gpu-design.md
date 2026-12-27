# Interface do Windows acelerada pela placa de vídeo

Situação: aprovado. A aba Gabinete fica para o futuro (continua só na tela atual).

## Para quê
Trocar de aba sem travar. A tela atual (WinForms) desenha pelo processador, numa linha de execução só.
Medição sem hardware, em máquina de teste: abas levam até cerca de um quarto de segundo para aparecer
(as piores são Gabinete, Energia e Configurações).

## Caminhos considerados
1. **Reaproveitar a janela do Linux (Avalonia) no Windows** (recomendado). Ela já existe, desenha pela placa de
   vídeo e tem 11 das 12 abas. O programa atual segue como motor (sensores, ventoinhas, celular, bandeja) e a
   janela nova conversa com ele pela API local, como no Linux. Tela e motor ficam em processos separados.
2. Reescrever em Avalonia dentro do mesmo programa: sem a API no meio, mas quase tudo precisa ser refeito.
3. Só otimizar o WinForms: barato, mas o desenho continua no processador.

## O que muda
- **Motor (`ControleVentoinhas/`)**: ganhar as rotas `/api/local/*`, hoje só em `linux/Servico/RemoteServer.Linux.cs`,
  e gravar a chave local que a janela lê (só administradores).
- **Janela (`linux/Janela/`)**: hoje já compila para Windows; falta trocar o que é só do Linux (chave em `/run`,
  `pkexec`, atualização pelo `.deb`).

| Aba | Trabalho no Windows |
|---|---|
| Ventoinhas, Gráficos, Sensores | ligar às rotas locais e conferir com o hardware real |
| Linha do tempo, Sessões | incluir FPS de jogos, que o Linux não tem |
| Energia, Saúde, RGB, Versões | conferir |
| Configurações | somar o que é só do Windows: iniciar com o Windows, antes do login, perfil por jogo, BitLocker, instalação |
| Overclock | **criar**; não existe no Linux |

Ficam como estão: modo seguro e recuperação, instalador, leitura dos sensores, proteção de 85 °C.

## Etapas (cada uma utilizável)
1. Protótipo: a janela nova abre no Windows ao lado da atual, em modo de teste, com Ventoinhas e Configurações.
   Critério: o usuário troca de aba e diz se está fluido; o registro confirma os tempos.
2. Demais abas já existentes, menos o Gabinete.
3. Overclock e os itens só do Windows.
4. A janela nova vira a padrão. A antiga continua enquanto o Gabinete não for levado (etapa futura).

## Riscos
- O ganho só está confirmado depois da etapa 1; se não for fluida no PC do usuário, paramos ali.
- O pacote fica maior e a memória em uso sobe (dois processos).
- Se a janela fechar ou falhar, o motor continua controlando as ventoinhas.
- Estilo CyberHUD mantido, sem rosa nem roxo.
