# Notas de atualização do Vitals

## 1.9.0
- Novo: overlay de desempenho na tela. Nos cards Processador, Placa de vídeo e Memória RAM há um ícone de tela ao lado do ">" que liga ou desliga cada um no overlay. O FPS (atual, mínimo, médio e máximo) aparece junto sempre que pelo menos um estiver ligado.
- O overlay não pega cliques nem o foco do jogo e fica por cima das outras janelas. Mede o FPS de jogos em DirectX, OpenGL e Vulkan (como o Minecraft Java). Em tela cheia exclusiva nenhuma janela fica por cima; use tela cheia sem bordas.
- Nas configurações, seção Overlay: posição em 9 lugares da tela, tamanho do texto, cor de cada texto, cor e opacidade do fundo e "Zerar FPS".
- Novo: a tela Internet ganhou duas abas no topo. "Visão geral" tem tudo o que já existia, e "Ferramentas" mostra os detalhes da rede (IPs, gateway, máscara, classe da rede, DNS e interface, com botão de copiar).
- Novo: troca de DNS com um clique (Automático, Cloudflare, Google, AdGuard ou Personalizado) e teste de ping para comparar os servidores.
- Visual: a janela do Vitals ficou 8 px mais larga.

## 1.8.0
- Novo: "Consumo por aplicativo" na tela Internet. Mostra quanto cada programa está baixando e enviando agora, com o ícone e o nome, do que mais usa para o que menos usa.
- Novo: botão "Cortar" em cada programa, que corta a internet só dele pelo Firewall do Windows (a placa de rede não é desligada), e "Liberar" para devolver. Os programas cortados ficam no topo da lista com a etiqueta "Bloqueado", mesmo depois de reiniciar.
- Peças internas do Windows (como svchost e o antivírus) mostram um aviso curto antes de cortar. Apps comuns da Microsoft, como Copilot e Fotos, cortam direto.
- A lista começa a ser medida quando o painel abre, então a tela Internet já abre pronta, e não zera ao sair e voltar.
- Visual: as setas de download e upload da tabela são as mesmas do botão da internet no topo (azul e roxa).
- Visual: a área que rola de todas as telas ganhou margem embaixo e cantos internos arredondados de 8 px.

## 1.7.1
- Segurança: a atualização automática só é instalada depois de conferida (SHA-256), e é conferida de novo logo antes de rodar, com o arquivo travado contra troca.
- Segurança: na instalação, o .NET só roda com a assinatura da Microsoft, e o driver PawnIO só roda com a assinatura do autor dele.

## 1.7.0
- Novo: na tela de espaço de cada disco, os grupos (Jogos, Aplicativos, Downloads...) abrem e mostram o que tem dentro, do maior para o menor. Cada item tem "Abrir pasta", e jogos e programas têm "Desinstalar", que abre o desinstalador oficial (ou a Steam). Quando não dá para saber qual é, abre "Aplicativos instalados" do Windows. O Vitals nunca apaga arquivos.
- Novo: o histórico de temperatura do Processador e da Placa de vídeo agora fica salvo e não zera ao fechar o Vitals, reiniciar o PC ou atualizar. As horas em que o Vitals estava fechado ficam vazias.
- Visual: os mini cards dos aparelhos no rodapé mostram uma rodinha enquanto o Vitals procura, e ficam apagados quando o aparelho está desligado.

## 1.6.1
- Corrigido: teclados sem fio (como o BA-KEY308) apareciam com o ícone de mouse no rodapé. O tipo de cada aparelho agora vem do que ele informa ao Windows, da classe do Bluetooth e do nome, e um aparelho sem pistas ganha um ícone neutro em vez de mouse.
- A dica de cada aparelho no rodapé mostra o nome, o tipo e a bateria (por exemplo "BA-KEY308 · Teclado · 100%").
- Corrigido: enfeites de tela de outros apps (como a neve do Utilo) apareciam na frente do painel. Agora o painel fica acima deles, e a barra de tarefas continua por cima do painel.

## 1.6.0
- Novo: tela da Memória RAM. O card ganhou a setinha e mostra quanto está em uso, o que está em cache e quem está usando, separado em grupos (Navegadores, Jogos e launchers, Comunicação e social, Desenvolvimento e ferramentas, Mídia e criação, Sistema e Windows, Outros aplicativos). Cada grupo abre a lista dos programas, e os vários processos do mesmo programa (como o Chrome) viram uma linha só.
- Novo: página da Internet. Clique na velocidade no topo do painel ou no contador da barra de tarefas para ver o provedor, a conexão, o teste de velocidade comparado ao seu plano e as quedas e oscilações das últimas 24 horas.
- Novo: quando a internet cai, aparece um triângulo amarelo com "!" no contador da barra de tarefas (ou no ícone do Vitals) e no topo do painel.
- Visual: as telas deslizam para o lado ao abrir e ao voltar.
- Visual: o ícone de "Por que o PC está lento?" virou um caracol.
- Corrigido: a sombra do painel escurecia a barra de tarefas ao passar o mouse nos aparelhos do rodapé.
- Corrigido: o mouse sem fio podia sumir do rodapé depois de carregar ou quando ficava parado. Agora o Vitals tenta de novo sozinho e lê outra vez quando algo é ligado no USB.
- Corrigido: o painel abria no canto de cima quando outro app (como a Barra Superior do Utilo) reservava a borda de cima da tela.
- Corrigido: as telas do Processador e da Placa de vídeo podiam ficar em branco.

## 1.5.0
- Novo: bateria dos fones, mouses, teclados e controles sem fio no rodapé do painel. Cada aparelho ganha um mini card com uma bolinha verde, amarela ou vermelha, o ícone e a porcentagem. Passando o mouse aparece o nome do aparelho e se ele está carregando.
- Funciona com aparelhos Bluetooth e com receptores USB da Logitech (Unifying, Bolt e Lightspeed), Razer, SteelSeries, HyperX, MCHOSE, Delux, Attack Shark, Inphic e outros que informam a bateria pelo padrão do USB. O Vitals só pergunta a bateria e não muda nada no aparelho.
- Novo: card "Saúde do disco" na setinha de cada HD, SSD e NVMe. Mostra se o disco está Saudável, pede Atenção ou tem Risco de falha, com a vida útil restante, os setores com defeito, o tempo ligado e o que fazer, em português simples.
- Novo: aviso com antecedência. O Vitals confere os discos a cada 6 horas e avisa quando algum piora, sugerindo o backup antes que o disco pare.
- Visual: todas as dicas do painel usam a caixinha escura do Vitals no lugar da caixa branca do Windows.
- O botão "Abrir Gerenciador de Tarefas" saiu do rodapé. Ele continua em "Por que o PC está lento?".

## 1.4.0
- Novo: modo claro. Por padrão o Vitals fica claro ou escuro junto com o Windows. Na engrenagem, em Aparência, dá para escolher Automático, Claro ou Escuro.
- Novo: layout em grade. Os cards viram quadrados, dois por linha, com o modelo, a barra e os números principais. Escolha entre Lista e Grade na engrenagem, em Aparência, olhando as miniaturas.
- Novo: "Limpar arquivos temporários" no fim de "Por que o PC está lento?". Mostra quanto dá para liberar e apaga o que tem em %TEMP%, C:\Windows\Temp e Prefetch. O que estiver em uso é pulado sozinho, sem janela de erro.
- Novo: menu no botão direito do ícone perto do relógio, no estilo do Windows 11: Abrir o Vitals, Por que o PC está lento?, Configurações e Sair do Vitals.

## 1.3.0
- Novo: card "Conta de luz", que mostra quanto o PC está gastando agora e quanto gastou hoje, nos últimos 7 dias e no mês, em reais.
- Novo: na setinha da Conta de luz aparecem um gráfico por hora, por dia da semana ou por dia do mês, a previsão de quanto o mês vai fechar e "O que mais pesa", com o jogo, o navegador, o PC ligado parado de madrugada e os outros programas.
- Novo: o processador e a placa de vídeo são medidos pelos sensores de energia. O resto do PC e o monitor entram como estimativa.
- Novo: escolha da distribuidora (36 do Brasil, com a tarifa aproximada já com impostos), tarifa ajustável, bandeira tarifária, o consumo do monitor e um aviso quando o mês passar de um valor.
- Novo: quando o PC fica muito tempo ligado sem uso, aparece a dica para deixar ele dormir sozinho, com um botão que ativa isso.
- Novo: setinha nos cards do Processador e da Placa de vídeo, com a temperatura das últimas 12 horas, a mais alta do dia, os programas que mais estão usando agora e os ajustes do alerta de temperatura.
- O alerta de temperatura agora liga e desliga separado para o processador e para a placa de vídeo.
- Visual: os ajustes de cada card ficam dentro da setinha dele. A engrenagem ficou só com Atualizações, Barra de tarefas, Inicialização do Windows e Sobre.
- Visual: o painel ocupa no máximo 2/3 da altura da tela, e o resto rola.
- Visual: rolagem com a roda do mouse bem mais lisa. Ela desliza e freia aos poucos, sem trancos e sem andar em degraus.
- Visual: no gráfico, a barra fica azul ao passar o mouse e aparece uma dica escura com o horário e o valor.
- Visual: as linhas das listas ganham e perdem o fundo cinza devagar ao passar o mouse.

## 1.2.1
- Visual: ícone redesenhado em vetor, mais nítido em todos os tamanhos, com o mesmo desenho e as mesmas cores.

## 1.2.0
- Novo: botão "Por que o PC está lento?" no topo do painel. O Vitals observa o PC por alguns segundos e explica em português simples quem é o culpado do momento (um programa, a memória cheia, o disco no máximo, temperatura alta, pouco espaço no C: ou muitos dias sem reiniciar) e o que fazer.
- Quando o PC está ligado há muitos dias, aparece o botão "Reiniciar o PC" (pede confirmação). Explica que o "Desligar" normal não zera o sistema por causa da Inicialização Rápida.
- Reconhece a máquina virtual do WSL/Docker (vmmem) e o Ollama, e explica como liberar a memória que eles seguram.
- Quando o culpado é um programa aberto, aparece um botão para fechar ele (funciona como clicar no X, então nada é perdido sem perguntar).
- Reconhece o que o Windows faz sozinho, como o antivírus verificando arquivos, o Windows Update e a pesquisa do Windows, e avisa que é só esperar.
- Novo card "Bateria" (só em notebook): carga, saúde da bateria (quanto ela já perdeu da capacidade original), capacidade em Wh e ciclos de carga.
- Novo: vigia da inicialização. Quando um programa se coloca para abrir junto com o Windows, o Vitals avisa no canto da tela e você bloqueia na hora.
- Novo: setinha no canto dos cards de SSD e HD que mostra o que está ocupando espaço: jogos, aplicativos, vídeos, fotos, músicas, documentos, downloads, dados dos programas, arquivos temporários, lixeira e as pastas grandes. Clicando numa linha, a pasta abre no Explorador.
- O painel e as configurações agora cabem na tela: quando passam da altura, aparece uma barra de rolagem fina.
- As configurações e as outras telas ficam com a mesma altura da tela de desempenho; o resto rola.
- Visual novo igual ao painel de configurações rápidas do Windows 11: fundo acrílico escuro com um toque da cor do papel de parede, cantos arredondados e sombra do próprio Windows.
- Animação de abrir e fechar mais suave: o painel sobe de dentro da barra de tarefas e desce de volta até ela, sem engasgar.
- Rolagem suave com a roda do mouse.
- O contador de internet agora fica dentro da própria barra de tarefas, com a mesma letra do relógio. Ele não some mais quando um painel do Windows (volume, internet) abre.
- O que ocupa espaço no disco aparece na hora quando você reabre a tela (o Vitals confere de novo por trás).
- Corrigido: às vezes o painel não abria de novo logo depois de fechar.
- Corrigido: a sombra do painel escurecia a barra de tarefas.
- Mais leve: com o painel fechado, o Vitals não redesenha nada à toa.
- Novo: velocidade da internet (o que está chegando e saindo agora) no topo do painel, ao lado do lápis, e na barra de tarefas, colada nos ícones perto do relógio. O contador da barra pode ser desligado na engrenagem.
- Novo: alerta de temperatura. Avisa no canto da tela quando o processador ou a placa de vídeo passam do limite. Em processadores Intel, o limite vem do máximo de fábrica informado pelo próprio processador. Nos outros, usa uma média segura. Os dois limites podem ser ajustados na engrenagem.
- Novo: lista de todos os programas que abrem com o Windows, com um botão de liga/desliga para cada um (engrenagem > Programas que abrem com o Windows).

## 1.1.0
- Novo: engrenagem ao lado do lápis, com as configurações do Vitals.
- Novo: o Vitals procura atualizações sozinho. Quando sai uma versão nova, ele baixa em segundo plano e avisa no canto da tela. É só clicar para atualizar.
- Novo: botão "Procurar atualizações" e opção "Atualizar sozinho" nas configurações.
- Novo: notas de atualização dentro do aplicativo, com o histórico de todas as versões.
- Ícone do lápis menor, do tamanho do ícone do "Desempenho".
- O Vitals agora tem código aberto no GitHub.

## 1.0.2
- Animação de abrir e fechar no estilo do Windows 11: o painel sobe de dentro da barra de tarefas e desce ao fechar.
- Novo: lápis no canto superior direito para mudar a ordem dos cards, arrastando ou com as setas. A ordem fica salva.

## 1.0.1
- Novo card "Placa-mãe", com o modelo da placa, as temperaturas do chipset, do sistema e do VRM e a velocidade dos fans.
- O painel ganha barra de rolagem quando não cabe na tela.

## 1.0.0
- Primeira versão: ícone de medidor na bandeja do Windows que abre um painel no estilo do Windows 11.
- Cards de Processador, Memória RAM, Placa de vídeo, SSD NVMe e Disco Rígido, com o modelo de cada peça.
- Uso, temperatura, fans, clock, memória usada e espaço em disco, atualizados a cada segundo.
- Abre junto com o Windows, como administrador, sem pedir permissão toda vez.
