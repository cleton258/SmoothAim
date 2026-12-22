# GODΛL AIM

> O executável continua a chamar-se `SmoothAim.exe` (nome técnico, usado pela atualização automática). A marca visível é **GODΛL AIM**; a fonte é Audiowide (licença OFL), descarregada pelo CI.

Aplicação Windows 10/11 x64 para precisão do rato: aceleração OFF (movimento 1:1), motor de suavização
(EMA, One Euro, Adaptive Low-Pass), monitor em tempo real e monitor de integridade de cliques.

- Interface: C# .NET 8 WPF (`src/SmoothAim.App`), lógica testável em `src/SmoothAim.Core`
- Motor: C++ nativo (`native/`), `SmoothAimEngine.dll` — Raw Input, filtros, contadores
- CI: `.github/workflows/build.yml` compila, testa e publica o artifact **SmoothAim.exe** (self-contained, não precisa de .NET instalado)

## Como obter o SmoothAim.exe
1. Faça push para o GitHub (ou execute o workflow *build* em *Actions → Run workflow*).
2. Abra a execução e descarregue o artifact **SmoothAim** (contém `SmoothAim.exe`).

## Compilar localmente (Windows, Visual Studio 2022 Build Tools + .NET 8 SDK + CMake)
```powershell
cmake -S native -B native/build -A x64
cmake --build native/build --config Release
ctest --test-dir native/build -C Release --output-on-failure
mkdir src\SmoothAim.App\native
copy native\build\Release\SmoothAimEngine.dll src\SmoothAim.App\native\
dotnet test tests/SmoothAim.Core.Tests -c Release
dotnet publish src/SmoothAim.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish
```
(Nos testes do motor em Linux/macOS: `g++ -std=c++17 -O2 -Inative/src native/tests/test_main.cpp -pthread && ./a.out`.)

## Utilização
A janela tem uma barra lateral com 4 páginas. **Cada página tem APLICAR e DESATIVAR**, uma etiqueta ATIVO/DESATIVADO e uma mensagem de estado ("Alterações por aplicar" até carregar em APLICAR):
- **Suavização**: slider 1–100 e algoritmo (EMA, One Euro, Adaptive Low-Pass). DESATIVAR desliga o filtro por completo (movimento original). O interruptor FILTRO por baixo do rato faz o mesmo.
- **DPI e sensibilidade**: **taxa de polling do rato (Hz)** (campo + atalhos 125…8000; guardada nos perfis e enviada ao motor, que a usa no intervalo nominal entre eventos, na estimativa de velocidade dos filtros e na latência estimada), DPI do sensor + **DPI X e DPI Y independentes** (slider ou valor exato; "Ligar X e Y" opcional). Velocidade do ponteiro do Windows 1–11 (6/11 = 1:1) e aceleração OFF (MouseSpeed, MouseThreshold1, MouseThreshold2 = 0). APLICAR faz backup e aplica ao Windows sem reiniciar. DESATIVAR volta ao movimento 1:1 por eixo (não mexe no Windows).
- **Cliques**: contadores por botão (↓/↑), integridade da sequência, frequência e latência de contabilização. DESATIVAR pára só a observação (os cliques do sistema nunca são afetados).
- **Sistema e perfis**: perfis JSON (guardar/carregar/apagar; o seletor no topo carrega e aplica um perfil), iniciar com o Windows, RESTORE (repõe o último backup), RESTORE DEFAULTS, APLICAR TUDO e DESATIVAR/ATIVAR MOTOR.
- O rato ao centro mostra os contadores de cada botão e o DPI X/Y; clicar numa etiqueta abre a página correspondente. Backups em `%AppData%\SmoothAim\backups`, perfis em `%AppData%\SmoothAim\profiles`.

## Limites (leia isto)
- **A suavização NÃO é aplicada ao cursor nem aos jogos nesta versão.** Raw Input só lê eventos; não permite substituir o movimento original. O motor processa e mostra o movimento filtrado no monitor. A interface mostra este estado ("NÃO DISPONÍVEL"). Existe a interface `ICursorOutputLayer` para uma futura camada de saída segura (sem drivers de kernel, sem injeção que cause feedback).
- **Aceleração OFF e velocidade** são reais (definições do Windows). Isto **não** muda o DPI físico do sensor.
- **Cliques**: apenas observados e contados (por botão, sequência, taxa, latência). Nunca filtrados, atrasados, descartados, duplicados ou reordenados. Caminho separado do movimento (fila e thread próprias).
- **Latência estimada** = tempo medido de processamento + atraso teórico do filtro em movimento lento + meio intervalo de polling (0,5 / Hz). Não inclui latência do sistema/ecrã.

## Modelo dos filtros
Os filtros atuam sobre a posição acumulada; saída = diferença da posição filtrada. Por isso a soma dos deltas filtrados + atraso pendente = soma dos deltas originais (sem acumulação nem perda). Constantes de tempo (`alpha = 1 − exp(−dt/τ)`) tornam-nos independentes da taxa de polling. Mesmo alpha nos dois eixos (não distorce a direção). Primeira ordem: sem overshoot. Pausa > 100 ms: sincroniza com o original.

## Testes
- C++ (`native/tests`): slider 1 ≈ original, conservação de deltas, convergência, movimentos muito rápidos, inversões bruscas de direção, redução de jitter, adaptação à velocidade, integridade e stress de cliques (200 000 eventos), fila lock-free (2 threads), custo por evento.
- C# (`tests/SmoothAim.Core.Tests`): backup antes de aplicar, restore exato, perfis JSON (corrompido, limites, nomes seguros), layout das estruturas de interop.

## Testes e verificação (o que cada um prova)

| Teste | Onde corre | O que garante |
|---|---|---|
| `native/tests/test_math.cpp` | CI Windows e Linux | Os filtros batem com a **teoria**: resposta ao degrau exata (exp(−dt/τ)), ganho e fase de um passa-baixo de 1ª ordem, regime estacionário em rampa (One Euro / Adaptive), conservação do resto no DPI por eixo |
| `native/tests/test_main.cpp`, `test_fuzz.cpp` | CI Windows e Linux | Conservação do movimento, sem overshoot, mudanças de direção, cliques, fila SPSC, 2,8 M de entradas aleatórias/inválidas |
| `native/tests/test_engine_sim.cpp` | CI Linux (ASan/UBSan/TSan) | O **motor real** (`engine.cpp`) com a API Win32 simulada: threads, Raw Input, cliques por botão, escala por eixo, Start/Stop ×150, configuração concorrente, tempo de resposta do EMA ponta a ponta |
| `tests/SmoothAim.Core.Tests` | CI Windows | Perfis, backup/restore, DPI por eixo (reduzir e aumentar), polling, interop, atraso igual ao do motor |
| `tools/check_xaml.py` | CI Windows | Cada binding, comando, evento e recurso do XAML existe no código |
| `--selftest` | CI Windows | O exe isolado carrega o motor embebido e chama todas as entradas nativas |
| `--uitest` (`UiSelfTest.cs`) | CI Windows, variante de teste | Janela real: páginas, comandos, DPI, perfis, SPI do Windows e movimento/clique reais via SendInput |

Localmente (Linux/macOS, só precisa de g++):

```bash
cd native
g++ -std=c++17 -O1 -fsanitize=address,undefined -Isrc tests/test_math.cpp -o /tmp/m && /tmp/m
g++ -std=c++17 -O1 -fsanitize=thread -Itests/winmock -Isrc tests/test_engine_sim.cpp -pthread -o /tmp/s && /tmp/s
```
