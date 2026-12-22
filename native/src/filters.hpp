// GODΛL AIM - filtros de movimento (portáteis, sem dependências do Windows).
// Todos os filtros actuam sobre a POSIÇÃO acumulada (soma dos deltas) e a saída é a
// diferença da posição filtrada. Assim a soma dos deltas filtrados + o atraso pendente
// é sempre igual à soma dos deltas originais (sem perda nem acumulação de erro).
#pragma once
#include <algorithm>
#include <cmath>
#include <cstdint>

namespace sa {

enum class Algorithm : int { Off = 0, Ema = 1, OneEuro = 2, AdaptiveLowPass = 3 };

constexpr double kPi = 3.14159265358979323846;
constexpr double kIdleResetSeconds = 0.100;  // pausa longa: o filtro sincroniza com o original
constexpr double kMinDt = 1e-5;
constexpr double kMinPollingHz = 100.0, kMaxPollingHz = 16000.0, kDefaultPollingHz = 1000.0;

inline double Clamp(double v, double lo, double hi) { return v < lo ? lo : (v > hi ? hi : v); }

// Taxa de polling do rato (Hz) declarada pelo utilizador; entradas inválidas -> 1000 Hz.
inline double SafePollingHz(double hz) { return std::isfinite(hz) ? Clamp(hz, kMinPollingHz, kMaxPollingHz) : kDefaultPollingHz; }
inline double PollingIntervalSec(double hz) { return 1.0 / SafePollingHz(hz); }

inline double SafeScale(double s) { return std::isfinite(s) ? Clamp(s, 0.05, 40.0) : 1.0; }

struct Params {
  double emaTau;        // constante de tempo (s)
  double oeMinCutoff;   // Hz
  double oeBeta;        // Hz por (contagem/s)
  double oeDCutoff;     // Hz (filtro da derivada)
  double alTauSlow;     // s, movimento lento
  double alTauFast;     // s, movimento rápido
  double alSpeedRef;    // contagens/s a partir das quais se usa tauFast
};

// Slider 1..100 -> parâmetros. 1 = praticamente original, 100 = suavização máxima.
inline Params MapSmoothing(int smooth) {
  const int s = std::min(100, std::max(1, smooth));
  const double t = (s - 1) / 99.0;
  Params p{};
  p.emaTau = 0.050 * std::pow(t, 1.5);
  p.oeMinCutoff = 5000.0 * std::pow(0.0003, t);  // 5000 Hz -> 1.5 Hz
  p.oeBeta = 0.02;
  p.oeDCutoff = 15.0;
  p.alTauSlow = 0.060 * t;
  p.alTauFast = 0.004 * t;
  p.alSpeedRef = 3000.0;
  return p;
}

// alpha = 1 - exp(-dt/tau): independente da taxa de polling (125 Hz ... 8 kHz).
inline double AlphaFromTau(double tau, double dt) {
  if (tau <= 0.0) return 1.0;
  return 1.0 - std::exp(-dt / tau);
}

// Atraso estimado (ms) do filtro em movimento lento (pior caso).
inline double EstimatedDelayMs(Algorithm a, int smooth) {
  const Params p = MapSmoothing(smooth);
  switch (a) {
    case Algorithm::Ema: return p.emaTau * 1000.0;
    case Algorithm::OneEuro: return 1000.0 / (2.0 * kPi * p.oeMinCutoff);
    case Algorithm::AdaptiveLowPass: return p.alTauSlow * 1000.0;
    default: return 0.0;
  }
}

struct FilterOutput {
  double dx, dy;  // delta filtrado deste evento
  double x, y;    // posição filtrada acumulada
};

class MotionFilter {
 public:
  void Configure(Algorithm a, int smooth) {
    algo_ = a;
    params_ = MapSmoothing(smooth);
  }
  Algorithm algorithm() const { return algo_; }

  // Taxa de polling do rato (Hz). Define o intervalo nominal entre relatórios, usado para limitar
  // o dt mínimo na estimativa de velocidade (eventos em rajada não inflacionam a velocidade).
  void SetPollingHz(double hz) { pollHz_ = SafePollingHz(hz); }
  double PollingHz() const { return pollHz_; }

  void Reset() { *this = MotionFilter(algo_, params_, pollHz_); }

  // dx, dy: deltas brutos; dt: segundos desde o evento anterior.
  FilterOutput Process(double dx, double dy, double dt) {
    if (!(dt > kMinDt)) dt = kMinDt;
    if (!std::isfinite(dx)) dx = 0.0;  // NaN/Inf estragaria o estado para sempre
    if (!std::isfinite(dy)) dy = 0.0;
    // A velocidade usa o tempo desde o último movimento REAL (os passos de escoamento não contam).
    const bool moved = dx != 0.0 || dy != 0.0;
    sinceMove_ += dt;
    const double mdt = std::max(sinceMove_, 1.0 / pollHz_);  // eventos em rajada não inflacionam a velocidade (intervalo nominal do polling)
    if (moved) sinceMove_ = 0.0;
    const double px = fx_, py = fy_;
    rx_ += dx;
    ry_ += dy;

    if (algo_ == Algorithm::Off || !init_ || dt > kIdleResetSeconds) {
      fx_ = rx_; fy_ = ry_;
      prx_ = rx_; pry_ = ry_;
      edx_ = edy_ = 0.0;
      sinceMove_ = 0.0;
      speed_ = 0.0;
      init_ = (algo_ != Algorithm::Off);
      return {fx_ - px, fy_ - py, fx_, fy_};
    }

    double alpha = 1.0;
    switch (algo_) {
      case Algorithm::Ema:
        alpha = AlphaFromTau(params_.emaTau, dt);
        break;
      case Algorithm::AdaptiveLowPass: {
        if (moved) speed_ += AlphaFromTau(0.010, mdt) * (std::hypot(dx, dy) / mdt - speed_);
        const double u = Clamp(speed_ / params_.alSpeedRef, 0.0, 1.0);
        const double w = u * u * (3.0 - 2.0 * u);  // smoothstep
        const double tau = params_.alTauSlow + (params_.alTauFast - params_.alTauSlow) * w;
        alpha = AlphaFromTau(tau, dt);
        break;
      }
      case Algorithm::OneEuro: {
        if (moved) {
          const double ad = AlphaFromTau(1.0 / (2.0 * kPi * params_.oeDCutoff), mdt);
          edx_ += ad * (dx / mdt - edx_);
          edy_ += ad * (dy / mdt - edy_);
          speed_ = std::hypot(edx_, edy_);
        }
        const double cutoff = params_.oeMinCutoff + params_.oeBeta * speed_;
        alpha = AlphaFromTau(1.0 / (2.0 * kPi * cutoff), dt);
        break;
      }
      default: break;
    }
    prx_ = rx_; pry_ = ry_;
    // Mesmo alpha nos dois eixos: não distorce a direcção do movimento.
    fx_ += alpha * (rx_ - fx_);
    fy_ += alpha * (ry_ - fy_);
    return {fx_ - px, fy_ - py, fx_, fy_};
  }

  // Atraso ainda não entregue (posição original - posição filtrada).
  double PendingX() const { return rx_ - fx_; }
  double PendingY() const { return ry_ - fy_; }
  double Pending() const { return std::hypot(PendingX(), PendingY()); }
  double RawX() const { return rx_; }
  double RawY() const { return ry_; }

 private:
  MotionFilter(Algorithm a, const Params& p, double hz) : algo_(a), params_(p), pollHz_(hz) {}
 public:
  MotionFilter() : algo_(Algorithm::Off), params_(MapSmoothing(1)) {}

 private:
  Algorithm algo_;
  Params params_;
  double pollHz_ = kDefaultPollingHz;
  bool init_ = false;
  double rx_ = 0, ry_ = 0, fx_ = 0, fy_ = 0, prx_ = 0, pry_ = 0;
  double edx_ = 0, edy_ = 0, speed_ = 0, sinceMove_ = 0;
};

// DPI efetivo por eixo (software): factor = DPI alvo / DPI do sensor declarado.
// Custo: 2 multiplicações por evento, sem alocações nem bloqueios.
inline double DpiFactor(double targetDpi, double sensorDpi) {
  if (!(sensorDpi > 0.0) || !(targetDpi > 0.0)) return 1.0;
  return Clamp(targetDpi / sensorDpi, 0.05, 40.0);
}

class AxisScaler {
 public:
  void Set(double sx, double sy) { sx_ = SafeScale(sx); sy_ = SafeScale(sy); }
  double ScaleX() const { return sx_; }
  double ScaleY() const { return sy_; }
  // Versão em doubles (usada pelo monitor/filtros): sem arredondamento.
  void Scale(double dx, double dy, double& ox, double& oy) const { ox = dx * sx_; oy = dy * sy_; }
  // Versão inteira com resto acumulado, para a futura camada de saída: nenhuma contagem se perde.
  void ScaleInt(int dx, int dy, int& ox, int& oy) {
    cx_ += dx * sx_; cy_ += dy * sy_;
    ox = static_cast<int>(std::trunc(cx_)); oy = static_cast<int>(std::trunc(cy_));
    cx_ -= ox; cy_ -= oy;
  }
  double CarryX() const { return cx_; }
  double CarryY() const { return cy_; }
  void ResetCarry() { cx_ = cy_ = 0.0; }
 private:
  double sx_ = 1.0, sy_ = 1.0, cx_ = 0.0, cy_ = 0.0;
};

}  // namespace sa
