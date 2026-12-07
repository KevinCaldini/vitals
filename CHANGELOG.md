# Notas de atualização do Vitals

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
