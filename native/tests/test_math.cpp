// Verificação matemática dos filtros contra a TEORIA (não contra a própria implementação):
//  1) resposta ao degrau do EMA = exponencial exata, com passos de tempo irregulares
//  2) resposta em frequência (ganho e fase) do EMA = passa-baixo de 1ª ordem
//  3) EMA independente da taxa de polling (125 Hz ... 8 kHz)
//  4) regime estacionário (rampa) do One Euro e do Adaptive = fórmulas fechadas
//  5) conversor inteiro de DPI por eixo: conservação do resto e simetria
#include "filters.hpp"
#include <algorithm>
#include <cmath>
#include <cstdlib>
#include <complex>
#include <cstdio>
#include <random>
#include <vector>

using namespace sa;
static int g_checks = 0, g_fail = 0;
#define CHECK(c) do { ++g_checks; if (!(c)) { ++g_fail; std::printf("  FALHOU %s:%d  %s\n", __FILE__, __LINE__, #c); } } while (0)
#define CHECK_NEAR(a, b, tol) do { ++g_checks; const double _a = (a), _b = (b); if (!(std::fabs(_a - _b) <= (tol))) { ++g_fail; std::printf("  FALHOU %s:%d  %s=%.12g  %s=%.12g (tol %.3g)\n", __FILE__, __LINE__, #a, _a, #b, _b, double(tol)); } } while (0)

// 1) pending(t) = (P0 + D) * exp(-(soma dos dt) / tau): exato para QUALQUER sequência de dt.
static void TestEmaStepResponse() {
  std::printf("[1] EMA: resposta ao degrau = exponencial exata (dt irregular)\n");
  std::mt19937 rng(42);
  for (int smooth : {2, 10, 30, 55, 80, 100}) {
    const double tau = 0.050 * std::pow((smooth - 1) / 99.0, 1.5);   // definição documentada
    CHECK_NEAR(MapSmoothing(smooth).emaTau, tau, 1e-15);
    for (double hz : {125.0, 1000.0, 8000.0}) {
      MotionFilter f; f.Configure(Algorithm::Ema, smooth); f.SetPollingHz(hz);
      const double h = 1.0 / hz;
      for (int i = 0; i < 20; ++i) f.Process(1, 0, h);                 // aquecimento (1º evento sincroniza)
      const double p0 = f.PendingX(), D = 640.0;
      double sumDt = h;
      f.Process(D, 0, h);
      for (int i = 0; i < 200; ++i) { const double dt = h * (0.25 + 3.0 * (rng() % 1000) / 1000.0); sumDt += dt; f.Process(0, 0, dt); }
      CHECK_NEAR(f.PendingX(), (p0 + D) * std::exp(-sumDt / tau), 1e-9 * D);
      CHECK_NEAR(f.PendingY(), 0.0, 1e-12);
    }
  }
}

// 2) x(t)=A sin(wt): ganho e fase medidos = os do filtro discreto exato e ≈ passa-baixo contínuo 1/(1+jw tau).
static void TestEmaFrequencyResponse() {
  std::printf("[2] EMA: ganho e fase = passa-baixo de 1ª ordem\n");
  const int smooth = 55;
  const double tau = MapSmoothing(smooth).emaTau, A = 200.0;
  for (double fs : {1000.0, 8000.0}) {
    const double h = 1.0 / fs;
    for (double fHz : {1.0, 5.0, 10.0, 20.0}) {
      const double w = 2.0 * kPi * fHz;
      MotionFilter f; f.Configure(Algorithm::Ema, smooth); f.SetPollingHz(fs);
      const int warm = int(10 * tau * fs) + 1, periods = 6, N = int(std::lround(periods * fs / fHz));
      double prev = 0;
      double sc = 0, ss = 0, oc = 0, os = 0;   // projeção de entrada/saída em cos e sin
      for (int k = 1; k <= warm + N; ++k) {
        const double x = A * std::sin(w * k * h);
        const FilterOutput o = f.Process(x - prev, 0, h); prev = x;
        if (k > warm) {
          const double t = k * h;
          sc += x * std::cos(w * t); ss += x * std::sin(w * t);
          oc += o.x * std::cos(w * t); os += o.x * std::sin(w * t);
        }
      }
      const double gainMeasured = std::hypot(oc, os) / std::hypot(sc, ss);
      double phaseMeasured = std::atan2(oc, os) - std::atan2(sc, ss); // saída atrasada: fase negativa
      while (phaseMeasured > 0) phaseMeasured -= 2 * kPi;
      const double a = std::exp(-h / tau);                            // pólo do filtro discreto exato
      const std::complex<double> z = std::polar(1.0, -w * h);
      const std::complex<double> Hd = (1.0 - a) / (1.0 - a * z);
      CHECK_NEAR(gainMeasured, std::abs(Hd), 2e-4);
      CHECK_NEAR(phaseMeasured, std::arg(Hd), 2e-3);
      const std::complex<double> Hc = 1.0 / std::complex<double>(1.0, w * tau);  // contínuo
      CHECK_NEAR(gainMeasured, std::abs(Hc), 0.02 * std::abs(Hc) + 0.003);
      CHECK_NEAR(phaseMeasured, std::arg(Hc), 0.55 * w * h + 0.005);              // desvio teórico: meio passo de amostragem (w*h/2)
    }
  }
}

// 3) mesma trajetória, taxas diferentes: a diferença é só o meio passo de amostragem (≤ v_max * h / 2),
//    inerente à discretização, e encolhe proporcionalmente a h (125 Hz ... 8 kHz).
static void TestEmaRateIndependence() {
  std::printf("[3] EMA: independente da taxa de polling (erro O(h), limitado por v*h/2)\n");
  const double A = 100.0, w = 2.0 * kPi * 7.0, vmax = A * w + 40.0;
  auto run = [&](double fs) {
    MotionFilter f; f.Configure(Algorithm::Ema, 55); f.SetPollingHz(fs);
    double prev = 0, out = 0; const int N = int(0.5 * fs);
    for (int k = 1; k <= N; ++k) { const double x = A * std::sin(w * k / fs) + 40.0 * k / fs; out = f.Process(x - prev, 0, 1.0 / fs).x; prev = x; }
    return out;
  };
  const double ref = run(8000.0);
  double errFast = 0, errSlow = 0;
  for (double fs : {4000.0, 2000.0, 1000.0, 500.0, 250.0, 125.0}) {
    const double err = std::fabs(run(fs) - ref), h = 1.0 / fs;
    CHECK(err <= 0.6 * vmax * h);                    // limite teórico (com margem)
    if (fs == 4000.0) errFast = err;
    if (fs == 125.0) errSlow = err;
  }
  CHECK(errSlow > 5.0 * errFast);                    // o erro encolhe ao subir a taxa
}

// 4) velocidade constante v: pendente estacionário p = v*h*a/(1-a), com a = exp(-h/tau_ss).
static void TestSteadyStateRamp() {
  std::printf("[4] One Euro e Adaptive: regime estacionário em rampa\n");
  const double h = 0.001;
  for (int smooth : {40, 100}) {
    const Params P = MapSmoothing(smooth);
    for (double v : {100.0, 1000.0, 5000.0}) {
      for (int algo = 2; algo <= 3; ++algo) {
        MotionFilter f; f.Configure(static_cast<Algorithm>(algo), smooth); f.SetPollingHz(1000);
        const double vx = v * 0.6, vy = v * 0.8;      // |v| = v, direção (0,6;0,8)
        for (int k = 0; k < 4000; ++k) f.Process(vx * h, vy * h, h);
        double tau;
        if (algo == 2) tau = 1.0 / (2.0 * kPi * (P.oeMinCutoff + P.oeBeta * v));
        else { const double u = std::min(1.0, v / P.alSpeedRef), w = u * u * (3.0 - 2.0 * u); tau = P.alTauSlow + (P.alTauFast - P.alTauSlow) * w; }
        const double a = std::exp(-h / tau), p = v * h * a / (1.0 - a);
        CHECK_NEAR(f.Pending(), p, 1e-6 * std::max(1.0, p));
        // mesmo alpha nos dois eixos: o atraso aponta exatamente na direção do movimento
        if (p > 1e-6) { CHECK_NEAR(f.PendingX() / f.Pending(), 0.6, 1e-9); CHECK_NEAR(f.PendingY() / f.Pending(), 0.8, 1e-9); }
      }
    }
  }
  // slider 1 = original (sem atraso), qualquer algoritmo
  for (int algo = 1; algo <= 3; ++algo) {
    MotionFilter f; f.Configure(static_cast<Algorithm>(algo), 1); f.SetPollingHz(1000);
    std::mt19937 rng(5); double maxPending = 0;
    for (int k = 0; k < 5000; ++k) { f.Process(int(rng() % 41) - 20, int(rng() % 41) - 20, h); maxPending = std::max(maxPending, f.Pending()); }
    CHECK(maxPending < 1e-6);
  }
}

// 5) ScaleInt: nenhuma contagem se perde; movimentos opostos anulam-se.
static void TestAxisScalerInt() {
  std::printf("[5] DPI por eixo (inteiro): conservação do resto\n");
  std::mt19937 rng(9);
  for (double sx : {0.05, 0.25, 0.5, 0.75, 1.0, 1.5, 2.0, 7.3, 40.0}) {
    const double sy = 1.0 / sx > 40 ? 40 : (sx > 1 ? 0.3 : 3.1);
    AxisScaler s; s.Set(sx, sy);
    double inX = 0, inY = 0; long outX = 0, outY = 0;
    for (int i = 0; i < 100000; ++i) {
      const int dx = int(rng() % 61) - 30, dy = int(rng() % 61) - 30; int ox, oy;
      s.ScaleInt(dx, dy, ox, oy); inX += dx * s.ScaleX(); inY += dy * s.ScaleY(); outX += ox; outY += oy;
    }
    CHECK_NEAR(double(outX) + s.CarryX(), inX, 1e-6);
    CHECK_NEAR(double(outY) + s.CarryY(), inY, 1e-6);
    CHECK(std::fabs(s.CarryX()) < 1.0 && std::fabs(s.CarryY()) < 1.0);
  }
  { AxisScaler s; s.Set(0.5, 0.5); long sum = 0; for (int i = 0; i < 1000; ++i) { int ox, oy; s.ScaleInt(1, 0, ox, oy); sum += ox; } CHECK(sum == 500); }   // metade da velocidade
  { AxisScaler s; s.Set(0.3, 0.3); long sum = 0; for (int i = 0; i < 1000; ++i) { int ox, oy; s.ScaleInt(+1, 0, ox, oy); sum += ox; }
    for (int i = 0; i < 1000; ++i) { int ox, oy; s.ScaleInt(-1, 0, ox, oy); sum += ox; } CHECK(std::labs(sum) <= 1); }                     // ida e volta: sem deriva
  { AxisScaler s; s.Set(2.0, 0.5); int ox, oy; s.ScaleInt(3, 3, ox, oy); CHECK(ox == 6 && oy == 1); s.ScaleInt(3, 3, ox, oy); CHECK(ox == 6 && oy == 2); }
}

int main() {
  std::printf("== Verificação matemática dos filtros ==\n");
  TestEmaStepResponse();
  TestEmaFrequencyResponse();
  TestEmaRateIndependence();
  TestSteadyStateRamp();
  TestAxisScalerInt();
  std::printf("%d verificações, %d falhas\n", g_checks, g_fail);
  return g_fail == 0 ? 0 : 1;
}
