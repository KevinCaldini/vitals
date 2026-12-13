<p align="center"><img src="src/Vitals/Assets/vitals.png" width="96" alt="Vitals"></p>

<h1 align="center">Vitals</h1>
<p align="center">Monitor de hardware na bandeja do Windows 11. Um clique e você vê como o PC está.</p>

<p align="center"><img src="docs/telas/painel.jpg" width="900" alt="Vitals: painel aberto acima da barra de tarefas"></p>

## Telas

<table>
<tr>
<td width="50%"><img src="docs/telas/grade.jpg" alt="Layout em grade"><br><b>Layout em grade</b>: cards quadrados, dois por linha. Escolha entre lista e grade na engrenagem.</td>
<td width="50%"><img src="docs/telas/modo-claro.jpg" alt="Modo claro"><br><b>Modo claro</b>: fica claro ou escuro junto com o Windows, ou do jeito que você escolher.</td>
</tr>
<tr>
<td width="50%"><img src="docs/telas/conta-de-luz.jpg" alt="Conta de luz"><br><b>Conta de luz</b>: quanto o PC gastou no mês, a previsão e o que mais pesa.</td>
<td width="50%"><img src="docs/telas/lento.jpg" alt="Por que o PC está lento?"><br><b>Por que o PC está lento?</b>: o culpado do momento, o que fazer e a limpeza dos arquivos temporários.</td>
</tr>
<tr>
<td width="50%"><img src="docs/telas/espaco.jpg" alt="Espaço no disco"><br><b>Espaço no disco</b>: jogos, aplicativos, vídeos e o resto, do maior para o menor.</td>
<td width="50%"><img src="docs/telas/processador.jpg" alt="Processador"><br><b>Processador</b>: temperatura das últimas horas, quem está usando e o alerta de calor.</td>
</tr>
<tr>
<td width="50%"><img src="docs/telas/configuracoes.jpg" alt="Configurações"><br><b>Configurações</b>: tema, layout dos cards, atualizações e barra de tarefas.</td>
<td width="50%"><img src="docs/telas/menu.jpg" alt="Menu do ícone"><br><b>Menu do ícone</b>: botão direito no ícone perto do relógio, no estilo do Windows 11.</td>
</tr>
</table>

<sub>Imagens com dados fictícios.</sub>

## Como funciona

O Vitals fica como um ícone de medidor ao lado do relógio. Clicando nele, abre um painel no estilo do Windows 11 com um card para cada peça do computador:

| Card | O que mostra |
|---|---|
| Conta de luz | quanto o PC gasta agora e quanto gastou hoje, na semana e no mês, em reais. A setinha mostra o gráfico, a previsão do mês e o que mais pesa |
| Processador | uso, temperatura, fan e clock |
| Placa-mãe | modelo, temperaturas do chipset, do sistema e do VRM, velocidade dos fans |
| Memória RAM | quanto está em uso, livre, velocidade e módulos |
| Placa de vídeo | uso, temperatura, fan e memória de vídeo |
| SSD / NVMe / Disco Rígido | espaço usado, temperatura, atividade e unidades (C:, D:...). A setinha mostra o que está ocupando espaço |
| Bateria (só notebook) | carga, saúde da bateria, capacidade e ciclos |

Os números se atualizam a cada segundo enquanto o painel está aberto.

No topo do painel, o botão **Por que o PC está lento?** observa o PC por alguns segundos e explica em português simples o culpado do momento (um programa, memória cheia, disco no máximo, temperatura, pouco espaço no C:...) e o que fazer.

A **velocidade da internet** aparece no topo do painel e na barra de tarefas, ao lado do relógio. O **alerta de temperatura** avisa quando o processador ou a placa de vídeo passam do limite (ajustável na setinha do Processador e da Placa de vídeo).

O **vigia da inicialização** avisa quando um programa novo se coloca para abrir junto com o Windows, e deixa bloquear na hora. Na engrenagem dá para ver e desligar todos os programas que abrem com o Windows. Os cards com setinha (Conta de luz, Processador, Placa de vídeo, SSD e HD) abrem mais dados e os ajustes daquele card. O lápis no canto muda a ordem dos cards e a engrenagem abre as configurações gerais.

### Como a conta de luz é calculada

O processador e a placa de vídeo informam quantos watts estão gastando. Placa-mãe, memória, discos e fans entram com um valor fixo estimado, a perda da fonte é somada, e o monitor entra com o valor que você ajusta. A energia do processador é dividida entre os programas pelo uso de processador de cada um, a da placa de vídeo pelo uso de placa de vídeo, e o resto vai para o programa que está na tela. Quando o PC fica 15 minutos sem mouse e teclado, com pouco uso e sem vídeo tocando, o gasto conta como "PC ligado parado". O valor fica perto do real, mas é uma estimativa: para o número exato, só com uma tomada que mede consumo.

## Baixar

Baixe o instalador mais novo em **[Releases](../../releases/latest)** (`Vitals-Instalador-X.Y.Z.exe`) e abra.
O Vitals abre junto com o Windows e se atualiza sozinho quando sai uma versão nova.

### Por que ele roda como administrador?

A temperatura do processador e a velocidade dos fans da placa-mãe só podem ser lidas com permissão de administrador. O instalador cria uma tarefa agendada que abre o Vitals como administrador quando você entra no Windows, sem perguntar toda vez. Ele também instala o driver [PawnIO](https://pawnio.eu/), usado para ler esses sensores.

## Notas de atualização

Veja o [CHANGELOG.md](CHANGELOG.md) ou, no Vitals, **engrenagem > Notas de atualização**.

## Para quem programa

- C# / WPF, .NET 10 (`src/Vitals`)
- Instalador com NSIS (`installer/vitals.nsi`)
- `./build.sh` gera `publish/Vitals.exe` e `installer/Vitals-Instalador-X.Y.Z.exe` (precisa do .NET SDK 10 e do `makensis`)

Sensores lidos com a [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (MPL-2.0).

## Licença

[MIT](LICENSE)
