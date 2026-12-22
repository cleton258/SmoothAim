// Fila SPSC sem bloqueios e sem alocações (um produtor, um consumidor).
#pragma once
#include <atomic>
#include <cstddef>
#include <cstdint>

namespace sa {

template <typename T, size_t N>
class SpscRing {
  static_assert((N & (N - 1)) == 0, "N tem de ser potência de 2");
 public:
  bool Push(const T& v) {
    const size_t h = head_.load(std::memory_order_relaxed);
    const size_t t = tail_.load(std::memory_order_acquire);
    if (h - t == N) { dropped_.fetch_add(1, std::memory_order_relaxed); return false; }
    buf_[h & (N - 1)] = v;
    head_.store(h + 1, std::memory_order_release);
    return true;
  }
  size_t Pop(T* out, size_t max) {
    const size_t t = tail_.load(std::memory_order_relaxed);
    const size_t h = head_.load(std::memory_order_acquire);
    size_t n = h - t;
    if (n > max) n = max;
    for (size_t i = 0; i < n; ++i) out[i] = buf_[(t + i) & (N - 1)];
    tail_.store(t + n, std::memory_order_release);
    return n;
  }
  uint64_t Dropped() const { return dropped_.load(std::memory_order_relaxed); }
  void ClearWhenIdle() { head_ = 0; tail_ = 0; dropped_ = 0; }  // só com as threads paradas

 private:
  T buf_[N];
  alignas(64) std::atomic<size_t> head_{0};
  alignas(64) std::atomic<size_t> tail_{0};
  std::atomic<uint64_t> dropped_{0};
};

}  // namespace sa
