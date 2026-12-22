// Testes aleatórios e de regressão dos filtros.
#include <cstdio>
#include <limits>
#include <random>
#include "click_integrity.hpp"
#include "filters.hpp"
using namespace sa;
static long fails = 0, checks = 0;
#define CHECK(c) do { ++checks; if (!(c)) { if (++fails < 20) std::printf("FALHOU linha %d: %s\n", __LINE__, #c); } } while (0)

int main() {
  const Algorithm algos[] = {Algorithm::Off, Algorithm::Ema, Algorithm::OneEuro, Algorithm::AdaptiveLowPass};
  for (auto a : algos)
    for (int s = 1; s <= 100; ++s)
      for (double hz : {125.0, 500.0, 1000.0, 8000.0}) {
        std::mt19937 r(s * 31 + int(hz));
        std::uniform_int_distribution<int> d(-200, 200), pause(0, 199);
        MotionFilter f; f.Configure(a, s);
        double in = 0, out = 0;
        for (int i = 0; i < 600; ++i) {
          const int dx = d(r);
          const auto o = f.Process(dx, -dx, pause(r) == 0 ? 0.3 : (pause(r) < 5 ? 0.0 : 1.0 / hz));
          in += dx; out += o.dx;
          CHECK(std::isfinite(o.dx) && std::isfinite(o.dy));
          CHECK(std::fabs(in - out - f.PendingX()) < 1e-6);   // nada se perde
          CHECK(std::fabs(o.x + o.y) < 1e-6);                 // direção preservada
        }
        for (int i = 0; i < 4000; ++i) out += f.Process(0, 0, 0.002).dx;
        CHECK(std::fabs(in - out) < 0.01);                    // converge
      }
  const double nan = std::numeric_limits<double>::quiet_NaN(), inf = std::numeric_limits<double>::infinity();
  for (auto a : algos) {
    MotionFilter f; f.Configure(a, 60);
    f.Process(5, 5, 0.001);
    for (double bad : {nan, inf, -inf}) { auto o = f.Process(bad, bad, bad); CHECK(std::isfinite(o.x) && std::isfinite(o.y)); }
    CHECK(std::isfinite(f.Process(3, 3, 0.001).x));
    AxisScaler sc; sc.Set(nan, inf); CHECK(sc.ScaleX() == 1.0 && sc.ScaleY() == 1.0);
    // passos de escoamento entre eventos não podem alterar muito o resultado
    MotionFilter p, q; p.Configure(a, 70); q.Configure(a, 70);
    for (int i = 0; i < 500; ++i) {
      p.Process(4, 0, 0.008);
      q.Process(4, 0, 0.002);                                  // mesmo tempo total: 8 ms
      for (int k = 0; k < 3; ++k) q.Process(0, 0, 0.002);
      CHECK(std::fabs(p.PendingX() - q.PendingX()) < 1e-6);
    }
  }
  std::mt19937 r(7);
  ClickTracker t; bool down[5] = {}; uint64_t n = 0; int64_t ts = 1;
  for (int i = 0; i < 200000; ++i) {
    const int b = r() % 5;
    t.Observe(down[b] ? kBtnUpFlag[b] : kBtnDownFlag[b], ts += 1000); down[b] = !down[b]; ++n;
  }
  CHECK(t.Transitions() == n && t.Anomalies() == 0);
  t.ResetState(); t.Observe(kBtnDownFlag[0], ts); t.ResetState(); t.Observe(kBtnDownFlag[0], ts);
  CHECK(t.Anomalies() == 0);
  ClickTracker u;
  u.Observe(1, 1000000);
  for (int i = 0; i <= 10; ++i) u.Observe(i % 2 ? 1 : 2, 60000000 + i * 100000);
  CHECK(u.RateHz(61000000) > 9.0);                            // pausa não dilui a taxa
  std::printf("%ld verificacoes, %ld falhas\n", checks, fails);
  return fails != 0;
}
