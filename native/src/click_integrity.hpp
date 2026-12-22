// Click Integrity Engine: apenas OBSERVA e conta. Nunca filtra, atrasa, descarta,
// duplica ou reordena eventos de botão (o Raw Input é só leitura).
#pragma once
#include <atomic>
#include <cstdint>

namespace sa {

enum Button : int { kLeft = 0, kRight = 1, kMiddle = 2, kX1 = 3, kX2 = 4, kButtonCount = 5 };

// Valores de RAWMOUSE::usButtonFlags (iguais aos RI_MOUSE_* do Windows).
constexpr uint16_t kBtnDownFlag[kButtonCount] = {0x0001, 0x0004, 0x0010, 0x0040, 0x0100};
constexpr uint16_t kBtnUpFlag[kButtonCount]   = {0x0002, 0x0008, 0x0020, 0x0080, 0x0200};
constexpr uint16_t kAllButtonMask = 0x03FF;  // exclui roda (0x0400/0x0800)

class ClickTracker {
 public:
  // Devolve o nº de transições observadas. Chamado só pela thread de input.
  int Observe(uint16_t flags, int64_t tsUs) {
    int n = 0;
    for (int b = 0; b < kButtonCount; ++b) {
      if (flags & kBtnDownFlag[b]) {
        if (known_[b] && down_[b]) anomalies_.fetch_add(1, std::memory_order_relaxed);  // down duplicado
        down_[b] = true; known_[b] = true;
        downs_[b].fetch_add(1, std::memory_order_relaxed);
        ++n;
      }
      if (flags & kBtnUpFlag[b]) {
        if (known_[b] && !down_[b]) anomalies_.fetch_add(1, std::memory_order_relaxed);  // up órfão
        down_[b] = false; known_[b] = true;  // 1º up sem down visto: botão já estava premido ao iniciar
        ups_[b].fetch_add(1, std::memory_order_relaxed);
        ++n;
      }
    }
    if (n > 0) {
      transitions_.fetch_add(n, std::memory_order_relaxed);
      sequence_.fetch_add(n, std::memory_order_relaxed);
      UpdateRate(tsUs, n);
    }
    return n;
  }

  uint64_t Downs(int b) const { return downs_[b].load(std::memory_order_relaxed); }
  uint64_t Ups(int b) const { return ups_[b].load(std::memory_order_relaxed); }
  uint64_t Transitions() const { return transitions_.load(std::memory_order_relaxed); }
  uint64_t Anomalies() const { return anomalies_.load(std::memory_order_relaxed); }
  uint64_t Sequence() const { return sequence_.load(std::memory_order_relaxed); }
  double RateHz(int64_t nowUs) const {
    // Se já passou muito tempo sem cliques, a taxa é 0.
    if (nowUs - lastEventUs_.load(std::memory_order_relaxed) > 2000000) return 0.0;
    return rate_.load(std::memory_order_relaxed);
  }
  void ResetState() {  // só com a thread de input parada
    for (int b = 0; b < kButtonCount; ++b) { down_[b] = false; known_[b] = false; }
    winStart_ = winCount_ = 0; rate_ = 0.0;
  }
  void ResetCounters() {
    for (int b = 0; b < kButtonCount; ++b) { downs_[b] = 0; ups_[b] = 0; }
    transitions_ = 0; anomalies_ = 0; sequence_ = 0; rate_ = 0.0;
  }

 private:
  void UpdateRate(int64_t tsUs, int n) {
    if (tsUs - lastEventUs_.load(std::memory_order_relaxed) > 2000000) { winStart_ = 0; winCount_ = 0; }  // pausa longa
    lastEventUs_.store(tsUs, std::memory_order_relaxed);
    if (winStart_ == 0) winStart_ = tsUs;
    winCount_ += n;
    if (tsUs - winStart_ >= 1000000) {
      rate_.store(winCount_ * 1e6 / double(tsUs - winStart_), std::memory_order_relaxed);
      winStart_ = tsUs; winCount_ = 0;
    }
  }
  // Estado privado da thread de input:
  bool down_[kButtonCount] = {};
  bool known_[kButtonCount] = {};
  int64_t winStart_ = 0;
  int64_t winCount_ = 0;
  // Lidos por outras threads (UI):
  std::atomic<uint64_t> downs_[kButtonCount] = {};
  std::atomic<uint64_t> ups_[kButtonCount] = {};
  std::atomic<uint64_t> transitions_{0}, anomalies_{0}, sequence_{0};
  std::atomic<double> rate_{0.0};
  std::atomic<int64_t> lastEventUs_{0};
};

}  // namespace sa
