// Teste do motor REAL (engine.cpp) com a API Win32 simulada: threads, filas, Raw Input, cliques.
// Linux/macOS apenas:  g++ -std=c++17 -O1 -Itests/winmock -Isrc tests/test_engine_sim.cpp -pthread
#include "winmock/windows.h"
#include "../src/engine.cpp"

#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <limits>
#include <random>
#include <thread>
#include <vector>

static int g_checks = 0, g_fail = 0;
#define CHECK(c) do { ++g_checks; if (!(c)) { ++g_fail; std::printf("  FALHOU %s:%d  %s\n", __FILE__, __LINE__, #c); } } while (0)
static void SleepMs(int ms) { std::this_thread::sleep_for(std::chrono::milliseconds(ms)); }

struct Sums { double rx = 0, ry = 0, fx = 0, fy = 0; size_t n = 0; };
static void DrainAll(Sums& s) {
  static SA_Sample buf[1024];
  int n;
  while ((n = SA_DrainSamples(buf, 1024)) > 0)
    for (int i = 0; i < n; ++i) { s.rx += buf[i].rawDx; s.ry += buf[i].rawDy; s.fx += buf[i].filtDx; s.fy += buf[i].filtDy; ++s.n; }
}
static SA_Stats Stats() { SA_Stats st; SA_GetStats(&st); return st; }
static bool WaitFor(bool (*pred)(uint64_t), uint64_t arg, int timeoutMs = 8000) {
  for (int t = 0; t < timeoutMs; t += 2) { if (pred(arg)) return true; SleepMs(2); }
  return false;
}
static bool MovesReached(uint64_t n) { return Stats().moveEvents >= n; }
static bool ClicksReached(uint64_t n) { return Stats().clickTransitions >= n; }

// Watchdog: se algum teste bloquear (deadlock), falha em vez de ficar pendurado.
static void StartWatchdog(int seconds) {
  std::thread([seconds] { SleepMs(seconds * 1000); std::printf("WATCHDOG: deadlock ou bloqueio (>%d s)\n", seconds); std::fflush(stdout); std::_Exit(3); }).detach();
}

static void TestConservationAndScale() {
  std::printf("[1] conservação do movimento, escala por eixo, filtros\n");
  for (int algo = 0; algo <= 3; ++algo) {
    CHECK(SA_Start() == 0);
    SA_ResetStats();
    SA_Configure(algo, 60); SA_SetAxisScale(0.5, 2.0); SA_SetPollingRate(1000); SA_SetClickMonitor(1);
    std::mt19937 rng(1234 + algo);
    Sums s; double ex = 0, ey = 0; uint64_t nz = 0;
    for (int i = 0; i < 3000; ++i) {
      int dx = int(rng() % 41) - 20, dy = int(rng() % 41) - 20;
      if (dx == 0 && dy == 0) dx = 1;
      ex += dx * 0.5; ey += dy * 2.0; ++nz;
      CHECK(InjectRawMouse(dx, dy));
      if (i % 100 == 99) { SleepMs(2); DrainAll(s); }
    }
    CHECK(WaitFor(MovesReached, nz));
    SleepMs(600);   // deixa o filtro escoar o atraso pendente
    DrainAll(s);
    const SA_Stats st = Stats();
    CHECK(st.moveEvents == nz);
    CHECK(st.droppedSamples == 0);
    CHECK(std::fabs(s.rx - ex) < 1e-6 && std::fabs(s.ry - ey) < 1e-6);        // escala por eixo exata (X ×0.5, Y ×2)
    CHECK(std::fabs(s.fx - s.rx) < 0.1 && std::fabs(s.fy - s.ry) < 0.1);       // soma filtrada = soma original (sem perda)
    CHECK(st.filterActive == (algo != 0 ? 1 : 0));
    CHECK(st.running == 1);
    SA_Stop();
    CHECK(Stats().running == 0);
  }
}

static void TestClicks() {
  std::printf("[2] cliques: cada botão com contagens DIFERENTES, rodinha ignorada, monitor on/off, anomalias\n");
  // flags RI_MOUSE_* do Windows, escritas à mão (independentes do código do motor)
  const uint16_t DOWN[5] = {0x0001, 0x0004, 0x0010, 0x0040, 0x0100};   // esq, dir, meio, X1, X2
  const uint16_t UP[5]   = {0x0002, 0x0008, 0x0020, 0x0080, 0x0200};
  CHECK(SA_Start() == 0);
  SA_ResetStats(); SA_Configure(1, 50); SA_SetClickMonitor(1);
  const int n[5] = {100, 50, 7, 10, 5};                    // pares up/down por botão (todos diferentes)
  uint64_t total = 0;
  for (int b = 0; b < 5; ++b) {                            // down, (up, down) x n  ->  downs = n+1, ups = n
    InjectRawMouse(0, 0, DOWN[b]); ++total;
    for (int i = 0; i < n[b]; ++i) { InjectRawMouse(0, 0, UP[b]); InjectRawMouse(0, 0, DOWN[b]); total += 2; }
  }
  for (int i = 0; i < 20; ++i) InjectRawMouse(0, 0, 0x0400);   // rodinha: não é clique
  CHECK(WaitFor(ClicksReached, total)); SleepMs(50);
  SA_Stats st = Stats();
  for (int b = 0; b < 5; ++b) { CHECK(st.buttonDowns[b] == uint64_t(n[b] + 1)); CHECK(st.buttonUps[b] == uint64_t(n[b])); }
  CHECK(st.clickTransitions == total);
  CHECK(st.clickAnomalies == 0);
  for (int b = 0; b < 5; ++b) InjectRawMouse(0, 0, UP[b]);     // solta tudo
  total += 5; CHECK(WaitFor(ClicksReached, total)); SleepMs(20);
  st = Stats();
  for (int b = 0; b < 5; ++b) CHECK(st.buttonUps[b] == st.buttonDowns[b]);
  CHECK(st.clickAnomalies == 0 && st.moveEvents == 0);     // cliques sem movimento não geram amostras de movimento
  Sums s; DrainAll(s); CHECK(s.n == 0);
  // anomalias: up órfão e down duplicado
  InjectRawMouse(0, 0, UP[0]);                             // up sem down (o botão já estava solto)
  InjectRawMouse(0, 0, DOWN[0]); InjectRawMouse(0, 0, DOWN[0]);   // down duplicado
  total += 3; CHECK(WaitFor(ClicksReached, total)); SleepMs(20);
  CHECK(Stats().clickAnomalies == 2);
  InjectRawMouse(0, 0, UP[0]); total += 1; CHECK(WaitFor(ClicksReached, total)); SleepMs(20);
  // monitor desligado: nada é contado (e nada é alterado)
  SA_SetClickMonitor(0);
  InjectRawMouse(0, 0, DOWN[1]); InjectRawMouse(0, 0, UP[1]); SleepMs(60);
  CHECK(Stats().clickTransitions == total);
  SA_SetClickMonitor(1);
  SA_ResetStats(); st = Stats();
  CHECK(st.clickTransitions == 0 && st.buttonDowns[0] == 0 && st.clickAnomalies == 0);
  SA_Stop();
}

static void TestIgnoredEvents() {
  std::printf("[3] eventos absolutos e sem movimento são ignorados\n");
  CHECK(SA_Start() == 0); SA_ResetStats(); SA_Configure(0, 1); SA_SetAxisScale(1, 1);
  InjectRawMouse(500, 500, 0, MOUSE_MOVE_ABSOLUTE);   // touch/RDP/tablet: posição absoluta, não é delta
  InjectRawMouse(0, 0);                                // sem movimento
  InjectRawMouse(3, -4);                               // este conta
  CHECK(WaitFor(MovesReached, 1)); SleepMs(50);
  Sums s; DrainAll(s);
  CHECK(Stats().moveEvents == 1 && s.n >= 1);
  CHECK(std::fabs(s.rx - 3) < 1e-9 && std::fabs(s.ry + 4) < 1e-9);
  CHECK(std::fabs(s.fx - 3) < 1e-9 && std::fabs(s.fy + 4) < 1e-9);   // filtro desligado: saída = entrada
  SA_Stop();
}

static void TestStartStopCycles() {
  std::printf("[4] 150 ciclos Start/Stop com tráfego (sem deadlock, sem fugas)\n");
  for (int i = 0; i < 150; ++i) {
    CHECK(SA_Start() == 0);
    CHECK(SA_Start() == 1);                            // já a correr
    for (int k = 0; k < 20; ++k) InjectRawMouse(1 + k % 3, -1);
    if (i % 10 == 0) SleepMs(5);
    SA_Stop(); SA_Stop();                              // Stop duplo é inofensivo
    CHECK(Stats().running == 0);
    CHECK(!InjectRawMouse(1, 1));                      // Raw Input foi removido
  }
}

static void TestConcurrentConfig() {
  std::printf("[5] configuração/estatísticas/drain concorrentes durante tráfego (TSan)\n");
  CHECK(SA_Start() == 0); SA_ResetStats();
  std::atomic<bool> stop{false};
  std::atomic<uint64_t> injected{0};
  std::thread producer([&] {
    std::mt19937 rng(7);
    while (!stop.load()) {
      for (int k = 0; k < 20; ++k) { InjectRawMouse(int(rng() % 31) - 15, int(rng() % 31) - 15 + 16, uint16_t((rng() % 8 == 0) ? 0x0001 : 0)); ++injected; }
      SleepMs(1);
    }
  });
  Sums s; std::mt19937 rng(99);
  for (int i = 0; i < 1500; ++i) {
    SA_Configure(int(rng() % 4), int(rng() % 100) + 1);
    SA_SetAxisScale(0.1 + (rng() % 300) / 100.0, 0.1 + (rng() % 300) / 100.0);
    SA_SetPollingRate(125.0 * double(1 << (rng() % 7)));
    SA_SetClickMonitor(int(rng() % 2));
    (void)Stats(); DrainAll(s);
    if (i % 400 == 399) SA_ResetStats();
    SleepMs(1);
  }
  stop = true; producer.join();
  SleepMs(700); DrainAll(s);
  const SA_Stats st = Stats();
  if (st.droppedSamples == 0) CHECK(std::fabs(s.fx - s.rx) < 0.2 && std::fabs(s.fy - s.ry) < 0.2);   // conservação mesmo com troca de filtro/escala em pleno movimento
  else std::printf("  (aviso: %llu amostras descartadas; verificação de conservação ignorada)\n", (unsigned long long)st.droppedSamples);
  CHECK(std::isfinite(st.avgProcessingUs) && std::isfinite(st.moveRateHz));
  SA_Stop();
}

// Resposta ao degrau ponta a ponta: com os timestamps que o motor reporta, o atraso pendente tem de
// decair EXATAMENTE como exp(-dt/tau), tau = 50 ms (EMA, nível 100). Apanha erros de unidade de tempo,
// de constante de tempo e de ligação dos eventos ao filtro.
static void TestStepResponseEndToEnd() {
  std::printf("[7] resposta ao degrau do EMA no motor (tau = 50 ms)\n");
  CHECK(SA_Start() == 0); SA_ResetStats(); SA_Configure(1, 100); SA_SetAxisScale(1, 1); SA_SetPollingRate(1000);
  for (int i = 0; i < 30; ++i) { InjectRawMouse(1, 0); SleepMs(1); }    // aquecimento (o 1º evento sincroniza o filtro)
  InjectRawMouse(1000, 0);                                               // degrau
  CHECK(WaitFor(MovesReached, 31));
  SleepMs(800);                                                          // >= 15 tau
  std::vector<SA_Sample> v; { SA_Sample buf[1024]; int n; while ((n = SA_DrainSamples(buf, 1024)) > 0) v.insert(v.end(), buf, buf + n); }
  size_t step = v.size();
  for (size_t i = 0; i < v.size(); ++i) if (v[i].rawDx == 1000.0f) { step = i; break; }
  CHECK(step > 0 && step < v.size());
  if (step > 0 && step < v.size()) {
    double rawSum = 0, filtSum = 0;
    for (size_t i = 0; i < step; ++i) { rawSum += v[i].rawDx; filtSum += v[i].filtDx; }
    double pending = rawSum - filtSum, worst = 0;
    const double tau = 0.050;
    for (size_t j = step; j < v.size(); ++j) {
      const double dt = std::max(double(v[j].timestampUs - v[j - 1].timestampUs) * 1e-6, 1e-5);
      if (j == step) pending += 1000.0;
      pending *= std::exp(-dt / tau);                                    // previsão teórica
      rawSum += v[j].rawDx; filtSum += v[j].filtDx;
      worst = std::max(worst, std::fabs((rawSum - filtSum) - pending));  // observado (do motor) vs teórico
    }
    CHECK(worst < 0.05);
    CHECK(std::fabs(rawSum - filtSum) < 0.06);                           // no fim, o atraso foi todo entregue
    const double spanMs = double(v.back().timestampUs - v[step].timestampUs) * 1e-3;
    CHECK(spanMs > 5 * 50.0);                                            // o escoamento durou vários tau (o filtro suaviza mesmo)
  }
  SA_Stop();
}

static void TestApiRobustness() {
  std::printf("[6] API C: argumentos inválidos\n");
  SA_GetStats(nullptr);
  SA_Sample buf[4];
  CHECK(SA_DrainSamples(nullptr, 10) == 0);
  CHECK(SA_DrainSamples(buf, 0) == 0);
  CHECK(SA_DrainSamples(buf, -5) == 0);
  SA_Configure(99, 100000); CHECK(g->algo.load() == 0 && g->smooth.load() == 100);
  SA_Configure(-1, -50);    CHECK(g->algo.load() == 0 && g->smooth.load() == 1);
  SA_SetAxisScale(std::numeric_limits<double>::quiet_NaN(), std::numeric_limits<double>::infinity());
  CHECK(g->scaleX.load() == 1.0 && g->scaleY.load() == 1.0);
  SA_SetAxisScale(1000.0, 0.0001); CHECK(g->scaleX.load() == 40.0 && g->scaleY.load() == 0.05);
  SA_SetPollingRate(std::numeric_limits<double>::quiet_NaN()); CHECK(g->pollHz.load() == 1000.0);
  SA_SetPollingRate(-5); CHECK(g->pollHz.load() == 100.0);
  SA_SetPollingRate(1e9); CHECK(g->pollHz.load() == 16000.0);
  CHECK(SA_Version() == 1);
}

int main() {
  StartWatchdog(240);
  TestConservationAndScale();
  TestClicks();
  TestIgnoredEvents();
  TestStartStopCycles();
  TestConcurrentConfig();
  TestApiRobustness();
  TestStepResponseEndToEnd();
  std::printf("%d verificações, %d falhas\n", g_checks, g_fail);
  return g_fail == 0 ? 0 : 1;
}
