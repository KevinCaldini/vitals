<p align="center"><img src="src/Vitals/Assets/vitals.png" width="96" alt="Vitals"></p>

<h1 align="center">Vitals</h1>
<p align="center">Monitor de hardware na bandeja do Windows 11. Um clique e você vê como o PC está.</p>

## Como funciona

O Vitals fica como um ícone de medidor ao lado do relógio. Clicando nele, abre um painel no estilo do Windows 11 com um card para cada peça do computador:

| Card | O que mostra |
|---|---|
| Processador | uso, temperatura, fan e clock |
| Placa-mãe | modelo, temperaturas do chipset, do sistema e do VRM, velocidade dos fans |
| Memória RAM | quanto está em uso, livre, velocidade e módulos |
| Placa de vídeo | uso, temperatura, fan e memória de vídeo |
| SSD / NVMe / Disco Rígido | espaço usado, temperatura, atividade e unidades (C:, D:...). A setinha mostra o que está ocupando espaço |
| Bateria (só notebook) | carga, saúde da bateria, capacidade e ciclos |

Os números se atualizam a cada segundo enquanto o painel está aberto.

No topo do painel, o botão **Por que o PC está lento?** observa o PC por alguns segundos e explica em português simples o culpado do momento (um programa, memória cheia, disco no máximo, temperatura, pouco espaço no C:...) e o que fazer.

A **velocidade da internet** aparece no topo do painel e na barra de tarefas, ao lado do relógio. O **alerta de temperatura** avisa quando o processador ou a placa de vídeo passam do limite (ajustável na engrenagem).

O **vigia da inicialização** avisa quando um programa novo se coloca para abrir junto com o Windows, e deixa bloquear na hora. Na engrenagem dá para ver e desligar todos os programas que abrem com o Windows. O lápis no canto muda a ordem dos cards e a engrenagem abre as configurações.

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
