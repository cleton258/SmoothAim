// Testes do motor: filtros, movimentos rápidos, mudanças bruscas de direcção, integridade de cliques.
#include <atomic>
#include <chrono>
#include <cstdio>
#include <thread>
#include <vector>

#include "click_integrity.hpp"
#include "filters.hpp"
#include "ring_buffer.hpp"

using namespace sa;

static int g_fail = 0, g_checks = 0;
#define CHECK(c) do { ++g_checks; if (!(c)) { ++g_fail; std::printf("FALHOU %s:%d  %s\n", __FILE__, __LINE__, #c); } } while (0)

static const Algorithm kAlgos[] = {Algorithm::Ema, Algorithm::OneEuro, Algorithm::AdaptiveLowPass};
static const char* Name(Algorithm a) { return a == Algorithm::Ema ? "EMA" : a == Algorithm::OneEuro ? "OneEuro" : "Adaptive"; }

struct Lcg { uint32_t s = 12345; double next() { s = s * 1664525u + 1013904223u; return (s >> 8) / double(1 << 24); } };  // [0,1)

static void TestMapping() {
  CHECK(MapSmoothing(1).emaTau == 0.0);
  CHECK(std::fabs(MapSmoothing(100).emaTau - 0.050) < 1e-12);
  CHECK(MapSmoothing(-50).emaTau == MapSmoothing(1).emaTau);   // clamp
  CHECK(MapSmoothing(999).emaTau == MapSmoothing(100).emaTau);
  for (Algorithm a : kAlgos) {
    double prev = -1;
    for (int s = 1; s <= 100; ++s) { double d = EstimatedDelayMs(a, s); CHECK(d >= prev); prev = d; }  // monótono
  }
  CHECK(EstimatedDelayMs(Algorithm::Off, 100) == 0.0);
}

static void TestOffAndMinimum() {
  MotionFilter off; off.Configure(Algorithm::Off, 100);
  Lcg r; double sumRaw = 0, sumF = 0;
  for (int i = 0; i < 1000; ++i) { double d = int(r.next() * 20) - 10; auto o = off.Process(d, -d, 0.001); sumRaw += d; sumF += o.dx; CHECK(o.dx == d && o.dy == -d); }
  CHECK(sumRaw == sumF);
  for (Algorithm a : kAlgos) {  // slider = 1: praticamente original
    MotionFilter f; f.Configure(a, 1);
    double maxErr = 0;
    for (int i = 0; i < 2000; ++i) {
      double d = 3.0 + 2.0 * std::sin(i * 0.05);
      auto o = f.Process(d, 0.5 * d, 0.001);
      maxErr = std::max(maxErr, std::fabs(o.dx - d));
    }
    std::printf("  smooth=1 %-8s erro maximo = %.2e\n", Name(a), maxErr);
    CHECK(maxErr < 1e-3);
  }
}

static void TestConservationAndConvergence() {
  for (Algorithm a : kAlgos) for (int s : {10, 50, 100}) {
    MotionFilter f; f.Configure(a, s);
    Lcg r; double sumRaw = 0, sumF = 0; double t = 0;
    for (int i = 0; i < 5000; ++i) {
      double d = (r.next() - 0.5) * 40; double dt = 0.0005 + r.next() * 0.004;
      if (i % 700 == 699) dt = 0.5;  // pausas longas (reset por inactividade)
      auto o = f.Process(d, d * 0.3, dt); sumRaw += d; sumF += o.dx; t += dt;
    }
    CHECK(std::fabs((sumF + f.PendingX()) - sumRaw) < 1e-6);  // sem acumulação/perda de deltas
    for (int i = 0; i < 3000; ++i) { auto o = f.Process(0, 0, 0.001); sumF += o.dx; }  // drenagem
    CHECK(std::fabs(f.PendingX()) < 0.5);
    CHECK(std::fabs(sumF - sumRaw) < 0.5);
  }
}

static void TestFastMotionNoOvershoot() {
  for (Algorithm a : kAlgos) for (int s : {30, 70, 100}) {
    MotionFilter f; f.Configure(a, s);
    double prevX = 0;
    for (int i = 0; i < 300; ++i) {
      double d = (i < 100) ? 200.0 : (i < 200 ? 3.0 : 0.0);  // arranque muito rápido, abrandamento, paragem
      auto o = f.Process(d, 0, 0.001);
      CHECK(std::isfinite(o.x) && std::isfinite(o.dx));
      CHECK(o.x <= f.RawX() + 1e-9);   // nunca ultrapassa o original (sem overshoot)
      CHECK(o.x >= prevX - 1e-9);      // monótono
      prevX = o.x;
    }
    for (int i = 0; i < 4000; ++i) f.Process(0, 0, 0.001);
    CHECK(f.Pending() < 0.5);
  }
}

static void TestSharpDirectionChange() {
  for (Algorithm a : kAlgos) for (int s : {40, 100}) {
    MotionFilter f; f.Configure(a, s);
    double minRaw = 0, maxRaw = 0, minF = 0, maxF = 0;
    for (int i = 0; i < 400; ++i) {
      double d = (i < 100) ? 50 : (i < 200 ? -50 : (i < 300 ? 50 : -50));
      auto o = f.Process(d, 0, 0.001);
      minRaw = std::min(minRaw, f.RawX()); maxRaw = std::max(maxRaw, f.RawX());
      minF = std::min(minF, o.x); maxF = std::max(maxF, o.x);
      CHECK(std::fabs(o.y) < 1e-12);  // sem fuga para o outro eixo
      CHECK(o.x >= minRaw - 1e-9 && o.x <= maxRaw + 1e-9);  // dentro do intervalo do original
    }
    CHECK(minF >= minRaw - 1e-9 && maxF <= maxRaw + 1e-9);
    for (int i = 0; i < 4000; ++i) f.Process(0, 0, 0.001);
    CHECK(f.Pending() < 0.5);
  }
}

static double StdDevOfOutput(Algorithm a, int s, bool useRaw) {
  MotionFilter f; f.Configure(a, s);
  Lcg r; std::vector<double> v;
  for (int i = 0; i < 4000; ++i) {
    double d = 1.0 + (r.next() - 0.5) * 1.2;  // ~1000 contagens/s com ruído
    auto o = f.Process(d, 0, 0.001);
    if (i >= 3000) v.push_back(useRaw ? d : o.dx);
  }
  double m = 0; for (double x : v) m += x; m /= v.size();
  double q = 0; for (double x : v) q += (x - m) * (x - m);
  return std::sqrt(q / v.size());
}

static void TestJitterReduction() {
  for (Algorithm a : kAlgos) {
    double raw = StdDevOfOutput(a, 60, true);
    double f30 = StdDevOfOutput(a, 30, false), f60 = StdDevOfOutput(a, 60, false), f90 = StdDevOfOutput(a, 90, false);
    std::printf("  jitter %-8s raw=%.3f s30=%.3f s60=%.3f s90=%.3f\n", Name(a), raw, f30, f60, f90);
    CHECK(f60 < 0.7 * raw);
    CHECK(f90 < f30);  // mais slider => mais suavização
  }
}

static void TestIdleReset() {
  MotionFilter f; f.Configure(Algorithm::Ema, 100);
  for (int i = 0; i < 50; ++i) f.Process(30, 10, 0.001);
  CHECK(f.Pending() > 1.0);
  auto o = f.Process(5, 5, 0.5);  // pausa > 100 ms
  CHECK(f.Pending() < 1e-9);
  CHECK(std::isfinite(o.dx));
}

static void TestAdaptiveBehaviour() {
  // Movimento rápido deve ser menos atrasado do que movimento lento (ajuste automático à velocidade).
  auto lagRatio = [](double perMs) {
    MotionFilter f; f.Configure(Algorithm::AdaptiveLowPass, 80);
    for (int i = 0; i < 500; ++i) f.Process(perMs, 0, 0.001);
    return f.PendingX() / (perMs * 1000.0);  // atraso relativo à velocidade (= tempo de atraso em s)
  };
  double slow = lagRatio(0.3), fast = lagRatio(8.0);
  std::printf("  atraso adaptativo: lento=%.4fs rapido=%.4fs\n", slow, fast);
  CHECK(fast < slow);
  // One Euro: atraso diminui com a velocidade.
  auto lagOE = [](double perMs) { MotionFilter f; f.Configure(Algorithm::OneEuro, 80);
    for (int i = 0; i < 500; ++i) f.Process(perMs, 0, 0.001);
    return f.PendingX() / (perMs * 1000.0); };
  CHECK(lagOE(8.0) < lagOE(0.3));
}

static void TestClickIntegrity() {
  ClickTracker t;
  t.Observe(kBtnDownFlag[kLeft], 1000); t.Observe(kBtnUpFlag[kLeft], 2000);
  t.Observe(kBtnDownFlag[kRight], 3000); t.Observe(kBtnUpFlag[kRight], 4000);
  t.Observe(kBtnDownFlag[kX1] | kBtnDownFlag[kMiddle], 5000);  // dois botões no mesmo evento
  t.Observe(kBtnUpFlag[kX1] | kBtnUpFlag[kMiddle], 6000);
  CHECK(t.Downs(kLeft) == 1 && t.Ups(kLeft) == 1 && t.Downs(kRight) == 1 && t.Ups(kRight) == 1);
  CHECK(t.Downs(kX1) == 1 && t.Ups(kX1) == 1 && t.Downs(kMiddle) == 1 && t.Ups(kMiddle) == 1);
  CHECK(t.Transitions() == 8 && t.Sequence() == 8 && t.Anomalies() == 0);
  CHECK(t.Observe(0x0400, 7000) == 0);  // roda não é clique
  // Anomalias reais: down duplicado e up órfão (depois de sincronizado).
  ClickTracker u;
  u.Observe(kBtnUpFlag[kLeft], 1);          // botão já estava premido ao iniciar: não é anomalia
  CHECK(u.Anomalies() == 0);
  u.Observe(kBtnDownFlag[kLeft], 2); u.Observe(kBtnDownFlag[kLeft], 3);
  CHECK(u.Anomalies() == 1);
  u.Observe(kBtnUpFlag[kLeft], 4); u.Observe(kBtnUpFlag[kLeft], 5);
  CHECK(u.Anomalies() == 2);
}

static void TestClickStress() {
  ClickTracker t; Lcg r; uint64_t d[5] = {}, u[5] = {}; bool down[5] = {}; int64_t ts = 0;
  for (int i = 0; i < 200000; ++i) {
    int b = int(r.next() * 5) % 5; ts += 1000;
    uint16_t fl = 0;
    if (down[b]) { fl = kBtnUpFlag[b]; ++u[b]; down[b] = false; } else { fl = kBtnDownFlag[b]; ++d[b]; down[b] = true; }
    if (r.next() < 0.1) { int c = (b + 1) % 5; if (!down[c]) { fl |= kBtnDownFlag[c]; ++d[c]; down[c] = true; } }
    t.Observe(fl, ts);
  }
  uint64_t td = 0, tu = 0;
  for (int b = 0; b < 5; ++b) { CHECK(t.Downs(b) == d[b] && t.Ups(b) == u[b]); td += d[b]; tu += u[b]; }
  CHECK(t.Anomalies() == 0 && t.Transitions() == td + tu && t.Sequence() == td + tu);
}

static void TestRing() {
  SpscRing<int, 8> q; int out[16];
  for (int i = 0; i < 8; ++i) CHECK(q.Push(i));
  CHECK(!q.Push(99) && q.Dropped() == 1);
  CHECK(q.Pop(out, 3) == 3 && out[0] == 0 && out[2] == 2);
  for (int i = 8; i < 11; ++i) CHECK(q.Push(i));  // wrap-around
  size_t n = q.Pop(out, 16); CHECK(n == 8);
  for (size_t i = 0; i < n; ++i) CHECK(out[i] == int(i + 3));

  static SpscRing<uint32_t, 1024> big; const uint32_t kN = 2000000; std::atomic<bool> ok{true};
  std::thread prod([&] { for (uint32_t i = 0; i < kN; ++i) while (!big.Push(i)) std::this_thread::yield(); });
  uint32_t expect = 0; uint32_t buf[64];
  while (expect < kN) { size_t k = big.Pop(buf, 64); for (size_t i = 0; i < k; ++i) if (buf[i] != expect++) ok = false; if (!k) std::this_thread::yield(); }
  prod.join(); CHECK(ok.load());
}

static void TestPerformance() {
  for (Algorithm a : kAlgos) {
    MotionFilter f; f.Configure(a, 50); Lcg r; volatile double sink = 0;
    auto t0 = std::chrono::steady_clock::now();
    for (int i = 0; i < 2000000; ++i) sink = sink + f.Process(r.next() - 0.5, 0.2, 0.000125).dx;
    double ns = std::chrono::duration<double, std::nano>(std::chrono::steady_clock::now() - t0).count() / 2000000;
    std::printf("  custo %-8s %.0f ns/evento\n", Name(a), ns);
    CHECK(ns < 2000);  // muito abaixo de 125 us (8 kHz)
  }
}

static void TestAxisDpi() {
  CHECK(DpiFactor(800, 800) == 1.0);
  CHECK(std::fabs(DpiFactor(1600, 800) - 2.0) < 1e-12);
  CHECK(DpiFactor(0, 800) == 1.0 && DpiFactor(800, 0) == 1.0);       // entradas inválidas -> neutro
  CHECK(DpiFactor(1e9, 100) == 40.0 && DpiFactor(1, 1e9) == 0.05);    // limites
  AxisScaler s; s.Set(1.0, 1.0); double ox, oy;
  s.Scale(7, -3, ox, oy); CHECK(ox == 7 && oy == -3);                 // 1:1 exato
  s.Set(DpiFactor(1600, 800), DpiFactor(400, 800));                   // X x2, Y x0.5 (eixos independentes)
  s.Scale(10, 10, ox, oy); CHECK(ox == 20 && oy == 5);
  // Versão inteira: nenhuma contagem se perde (soma saída + resto == soma escalada).
  AxisScaler c; c.Set(0.37, 1.61); Lcg r; long sumX = 0, sumY = 0; double expX = 0, expY = 0;
  for (int i = 0; i < 100000; ++i) {
    int dx = int(r.next() * 21) - 10, dy = int(r.next() * 21) - 10, ix, iy;
    c.ScaleInt(dx, dy, ix, iy); sumX += ix; sumY += iy; expX += dx * 0.37; expY += dy * 1.61;
  }
  CHECK(std::fabs((sumX + c.CarryX()) - expX) < 1e-6 && std::fabs((sumY + c.CarryY()) - expY) < 1e-6);
  CHECK(std::fabs(c.CarryX()) < 1.0 && std::fabs(c.CarryY()) < 1.0);
  // Custo de latência: deve ser desprezável.
  AxisScaler p; p.Set(1.7, 0.6); volatile double sink = 0; double a, b;
  auto t0 = std::chrono::steady_clock::now();
  for (int i = 0; i < 5000000; ++i) { p.Scale(i & 15, 3, a, b); sink = sink + a + b; }
  double ns = std::chrono::duration<double, std::nano>(std::chrono::steady_clock::now() - t0).count() / 5000000;
  std::printf("  custo do DPI por eixo: %.2f ns/evento\n", ns);
  CHECK(ns < 50);
  // Escala + filtro: eixos independentes sem fuga de um para o outro.
  MotionFilter f; f.Configure(Algorithm::Ema, 60); double maxY = 0;
  for (int i = 0; i < 500; ++i) { p.Scale(10, 0, a, b); maxY = std::max(maxY, std::fabs(f.Process(a, b, 0.001).dy)); }
  CHECK(maxY < 1e-12);
}

static void TestPollingRate() {
  CHECK(SafePollingHz(1000) == 1000 && SafePollingHz(8000) == 8000);
  CHECK(SafePollingHz(0) == 1000 || SafePollingHz(0) == kMinPollingHz);   // inválido -> limite seguro
  CHECK(SafePollingHz(-5) == kMinPollingHz && SafePollingHz(1e9) == kMaxPollingHz);
  CHECK(SafePollingHz(std::nan("")) == kDefaultPollingHz && SafePollingHz(INFINITY) == kDefaultPollingHz);
  CHECK(std::fabs(PollingIntervalSec(1000) - 0.001) < 1e-12 && std::fabs(PollingIntervalSec(125) - 0.008) < 1e-12);
  // A velocidade estimada em rajada é limitada pelo intervalo nominal: com Hz baixo o Adaptive reage menos a rajadas.
  auto burst = [](double hz) {
    MotionFilter f; f.Configure(Algorithm::AdaptiveLowPass, 80); f.SetPollingHz(hz);
    f.Process(1, 0, 0.001);
    double last = 0; for (int i = 0; i < 40; ++i) last = f.Process(5, 0, 0.0001).dx;   // 10 kHz em rajada
    return last;
  };
  CHECK(std::isfinite(burst(125)) && std::isfinite(burst(8000)));
  // Conservação de deltas mantém-se para qualquer taxa.
  for (double hz : {125.0, 500.0, 1000.0, 4000.0, 8000.0}) {
    MotionFilter f; f.Configure(Algorithm::OneEuro, 70); f.SetPollingHz(hz);
    Lcg r; double sumR = 0, sumF = 0; const double dt = 1.0 / hz;
    for (int i = 0; i < 2000; ++i) { double d = int(r.next() * 20) - 10; sumR += d; sumF += f.Process(d, 0, dt).dx; }
    for (int i = 0; i < 20000; ++i) sumF += f.Process(0, 0, dt).dx;
    CHECK(std::fabs(sumF - sumR) < 1e-6);
  }
  MotionFilter m; m.SetPollingHz(2000); m.Reset(); CHECK(m.PollingHz() == 2000);   // Reset conserva o Hz
}

int main() {
  std::printf("== Testes do motor GODΛL AIM ==\n");
  TestMapping(); TestOffAndMinimum(); TestConservationAndConvergence(); TestFastMotionNoOvershoot();
  TestSharpDirectionChange(); TestJitterReduction(); TestIdleReset(); TestAdaptiveBehaviour();
  TestClickIntegrity(); TestClickStress(); TestRing(); TestPerformance(); TestAxisDpi(); TestPollingRate();
  std::printf("%d verificacoes, %d falhas\n", g_checks, g_fail);
  return g_fail ? 1 : 0;
}
