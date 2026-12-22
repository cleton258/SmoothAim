// Motor nativo GODΛL AIM (Windows x64).
//  - Thread de INPUT: janela message-only + Raw Input (RIDEV_INPUTSINK, só leitura).
//      * cliques -> ClickTracker (caminho próprio, nunca filtrado, processado primeiro)
//      * movimento -> fila SPSC para a thread de MOVIMENTO
//  - Thread de MOVIMENTO: aplica o filtro e publica amostras para o monitor.
// O motor NÃO injeta eventos nem altera o cursor: Raw Input por si só não permite
// substituir o movimento original (ver README, camada de integração futura).
#include "engine_api.h"

#ifndef NOMINMAX
#define NOMINMAX  // evita que as macros min/max partam std::min/std::max
#endif
#include <windows.h>

#include <atomic>
#include <future>
#include <thread>

#include "click_integrity.hpp"
#include "filters.hpp"
#include "ring_buffer.hpp"

namespace {
using namespace sa;

struct RawMotion { int64_t tsUs; int32_t dx, dy; };

struct Engine {
  std::atomic<bool> running{false};
  std::thread inputThread, motionThread;
  std::atomic<DWORD> inputThreadId{0};
  HANDLE motionEvent = nullptr;
  SpscRing<RawMotion, 4096> motionQ;
  SpscRing<SA_Sample, 8192> sampleQ;
  ClickTracker clicks;
  std::atomic<int> algo{0}, smooth{1}, cfgVersion{1};
  std::atomic<double> scaleX{1.0}, scaleY{1.0};
  std::atomic<double> pollHz{kDefaultPollingHz};
  std::atomic<bool> clickMon{true};
  std::atomic<uint64_t> moveEvents{0}, motionDropped{0};
  std::atomic<double> moveRateHz{0}, avgProcUs{0}, maxProcUs{0};
  std::atomic<double> avgClickLatUs{0}, maxClickLatUs{0}, filterDelayMs{0};
};
Engine* g = nullptr;

int64_t NowUs() {
  static const LARGE_INTEGER freq = [] { LARGE_INTEGER f; QueryPerformanceFrequency(&f); return f; }();
  LARGE_INTEGER c; QueryPerformanceCounter(&c);
  return (c.QuadPart / freq.QuadPart) * 1000000 + (c.QuadPart % freq.QuadPart) * 1000000 / freq.QuadPart;
}

void HandleRawInput(HRAWINPUT h) {
  const int64_t t0 = NowUs();
  alignas(8) BYTE buf[128];  // RAWINPUT de rato cabe aqui: sem alocações por evento
  UINT size = sizeof(buf);
  if (GetRawInputData(h, RID_INPUT, buf, &size, sizeof(RAWINPUTHEADER)) == (UINT)-1) return;
  const RAWINPUT* ri = reinterpret_cast<const RAWINPUT*>(buf);
  if (ri->header.dwType != RIM_TYPEMOUSE) return;
  const RAWMOUSE& m = ri->data.mouse;

  // 1) Cliques primeiro, em caminho separado e sem qualquer filtro.
  if (g->clickMon.load(std::memory_order_relaxed) && (m.usButtonFlags & kAllButtonMask)) {
    g->clicks.Observe(m.usButtonFlags, t0);
    const double lat = double(NowUs() - t0);
    g->avgClickLatUs.store(g->avgClickLatUs.load() + 0.05 * (lat - g->avgClickLatUs.load()));
    if (lat > g->maxClickLatUs.load()) g->maxClickLatUs.store(lat);
  }
  // 2) Movimento relativo -> thread de movimento.
  if (!(m.usFlags & MOUSE_MOVE_ABSOLUTE) && (m.lLastX != 0 || m.lLastY != 0)) {
    if (!g->motionQ.Push({t0, m.lLastX, m.lLastY})) g->motionDropped.fetch_add(1);
    SetEvent(g->motionEvent);
  }
}

LRESULT CALLBACK WndProc(HWND h, UINT msg, WPARAM w, LPARAM l) {
  if (msg == WM_INPUT) {
    HandleRawInput(reinterpret_cast<HRAWINPUT>(l));
    return DefWindowProcW(h, msg, w, l);  // exigido pela documentação do Raw Input
  }
  return DefWindowProcW(h, msg, w, l);
}

void InputThreadMain(std::promise<int>* ready) {
  g->inputThreadId.store(GetCurrentThreadId());
  const wchar_t* cls = L"SmoothAimRawInputSink";
  HINSTANCE inst = GetModuleHandleW(nullptr);
  WNDCLASSEXW wc{}; wc.cbSize = sizeof(wc); wc.lpfnWndProc = WndProc; wc.hInstance = inst; wc.lpszClassName = cls;
  RegisterClassExW(&wc);
  HWND hwnd = CreateWindowExW(0, cls, L"", 0, 0, 0, 0, 0, HWND_MESSAGE, nullptr, inst, nullptr);
  if (!hwnd) { ready->set_value(-2); UnregisterClassW(cls, inst); return; }
  RAWINPUTDEVICE rid{0x01, 0x02, RIDEV_INPUTSINK, hwnd};  // generic desktop / mouse
  if (!RegisterRawInputDevices(&rid, 1, sizeof(rid))) {
    ready->set_value(-3); DestroyWindow(hwnd); UnregisterClassW(cls, inst); return;
  }
  ready->set_value(0);
  MSG msg;
  while (GetMessageW(&msg, nullptr, 0, 0) > 0) { TranslateMessage(&msg); DispatchMessageW(&msg); }
  RAWINPUTDEVICE rm{0x01, 0x02, RIDEV_REMOVE, nullptr};
  RegisterRawInputDevices(&rm, 1, sizeof(rm));
  DestroyWindow(hwnd);
  UnregisterClassW(cls, inst);
}

void MotionThreadMain() {
  SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_ABOVE_NORMAL);
  MotionFilter filter;
  int ver = 0;
  int64_t lastTs = 0, winStart = NowUs();
  uint64_t winCount = 0;
  RawMotion batch[256];

  auto publish = [&](int64_t ts, double rdx, double rdy, const FilterOutput& o) {
    SA_Sample s{ts, float(rdx), float(rdy), float(o.dx), float(o.dy)};
    g->sampleQ.Push(s);
  };

  while (g->running.load()) {
    const bool draining = filter.Pending() > 0.05;
    WaitForSingleObject(g->motionEvent, draining ? 2 : 50);
    const int v = g->cfgVersion.load();
    if (v != ver) {
      filter.Configure(static_cast<Algorithm>(g->algo.load()), g->smooth.load());
      g->filterDelayMs.store(EstimatedDelayMs(static_cast<Algorithm>(g->algo.load()), g->smooth.load()));
      ver = v;
    }
    filter.SetPollingHz(g->pollHz.load(std::memory_order_relaxed));
    const double sx = g->scaleX.load(std::memory_order_relaxed), sy = g->scaleY.load(std::memory_order_relaxed);
    size_t n;
    bool any = false;
    while ((n = g->motionQ.Pop(batch, 256)) > 0) {
      any = true;
      for (size_t i = 0; i < n; ++i) {
        const RawMotion& e = batch[i];
        const double dt = lastTs ? double(e.tsUs - lastTs) * 1e-6 : PollingIntervalSec(filter.PollingHz());
        lastTs = e.tsUs;
        const double sdx = e.dx * sx, sdy = e.dy * sy;   // DPI efetivo por eixo: 2 multiplicações
        const FilterOutput o = filter.Process(sdx, sdy, dt);
        publish(e.tsUs, sdx, sdy, o);
        const double proc = double(NowUs() - e.tsUs);
        g->avgProcUs.store(g->avgProcUs.load() + 0.02 * (proc - g->avgProcUs.load()));
        if (proc > g->maxProcUs.load()) g->maxProcUs.store(proc);
        g->moveEvents.fetch_add(1);
        ++winCount;
      }
    }
    const int64_t now = NowUs();
    if (!any && lastTs && filter.Pending() > 0.05) {
      // Sem novos eventos: entrega o atraso pendente do filtro (o total filtrado converge para o original).
      const double dt = double(now - lastTs) * 1e-6;
      lastTs = now;
      publish(now, 0, 0, filter.Process(0, 0, dt));
    }
    if (now - winStart >= 500000) {
      g->moveRateHz.store(winCount * 1e6 / double(now - winStart));
      winStart = now; winCount = 0;
    }
  }
}

}  // namespace

extern "C" {

SA_API int32_t SA_Version(void) { return 1; }

SA_API int32_t SA_Start(void) {
  if (g && g->running.load()) return 1;
  if (!g) g = new Engine();
  g->motionEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
  if (!g->motionEvent) return -1;
  g->motionQ.ClearWhenIdle(); g->sampleQ.ClearWhenIdle();
  g->cfgVersion.fetch_add(1);
  g->clicks.ResetState();  // botões podem ter mudado enquanto parado
  g->running = true;
  std::promise<int> ready;
  auto fut = ready.get_future();
  g->inputThread = std::thread([&ready] { InputThreadMain(&ready); });
  const int rc = fut.get();
  if (rc != 0) {
    g->running = false;
    g->inputThread.join();
    CloseHandle(g->motionEvent); g->motionEvent = nullptr;
    return rc;
  }
  g->motionThread = std::thread(MotionThreadMain);
  return 0;
}

SA_API void SA_Stop(void) {
  if (!g || !g->running.exchange(false)) return;
  PostThreadMessageW(g->inputThreadId.load(), WM_QUIT, 0, 0);
  SetEvent(g->motionEvent);
  if (g->inputThread.joinable()) g->inputThread.join();
  if (g->motionThread.joinable()) g->motionThread.join();
  CloseHandle(g->motionEvent); g->motionEvent = nullptr;
}

SA_API void SA_Configure(int32_t algorithm, int32_t smooth) {
  if (!g) g = new Engine();
  if (algorithm < 0 || algorithm > 3) algorithm = 0;
  g->algo.store(algorithm);
  g->smooth.store(smooth < 1 ? 1 : (smooth > 100 ? 100 : smooth));
  g->cfgVersion.fetch_add(1);
}

SA_API void SA_SetAxisScale(double scaleX, double scaleY) {
  if (!g) g = new Engine();
  g->scaleX.store(SafeScale(scaleX));
  g->scaleY.store(SafeScale(scaleY));
}

SA_API void SA_SetPollingRate(double hz) {
  if (!g) g = new Engine();
  g->pollHz.store(SafePollingHz(hz));
}

SA_API void SA_SetClickMonitor(int32_t enabled) {
  if (!g) g = new Engine();
  g->clickMon.store(enabled != 0);
}

SA_API void SA_GetStats(SA_Stats* o) {
  if (!o) return;
  *o = SA_Stats{};
  if (!g) return;
  o->moveEvents = g->moveEvents.load();
  o->clickTransitions = g->clicks.Transitions();
  for (int b = 0; b < 5; ++b) { o->buttonDowns[b] = g->clicks.Downs(b); o->buttonUps[b] = g->clicks.Ups(b); }
  o->clickAnomalies = g->clicks.Anomalies();
  o->moveRateHz = g->moveRateHz.load();
  o->clickRateHz = g->clicks.RateHz(NowUs());
  o->avgProcessingUs = g->avgProcUs.load();
  o->maxProcessingUs = g->maxProcUs.load();
  o->avgClickLatencyUs = g->avgClickLatUs.load();
  o->maxClickLatencyUs = g->maxClickLatUs.load();
  o->estimatedFilterDelayMs = g->filterDelayMs.load();
  o->droppedSamples = g->sampleQ.Dropped() + g->motionDropped.load();
  o->running = g->running.load() ? 1 : 0;
  o->filterActive = g->algo.load() != 0 ? 1 : 0;
}

SA_API int32_t SA_DrainSamples(SA_Sample* out, int32_t max) {
  if (!g || !out || max <= 0) return 0;
  return static_cast<int32_t>(g->sampleQ.Pop(out, static_cast<size_t>(max)));
}

SA_API void SA_ResetStats(void) {
  if (!g) return;
  g->clicks.ResetCounters();
  g->moveEvents = 0; g->motionDropped = 0;
  g->maxProcUs = 0; g->maxClickLatUs = 0;
}

}  // extern "C"
