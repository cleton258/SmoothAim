// Simulação mínima da API Win32 usada por native/src/engine.cpp.
// Serve só para correr o motor REAL (threads, filas, Raw Input) em Linux com sanitizers.
// NÃO é usada no build de Windows (lá usa-se o windows.h verdadeiro).
#pragma once
#include <atomic>
#include <chrono>
#include <condition_variable>
#include <cstdint>
#include <cstring>
#include <deque>
#include <map>
#include <memory>
#include <mutex>

typedef uint32_t DWORD; typedef unsigned int UINT; typedef unsigned char BYTE;
typedef uint16_t USHORT; typedef uint32_t ULONG; typedef int32_t LONG; typedef int BOOL;
typedef intptr_t LPARAM; typedef intptr_t LRESULT; typedef uintptr_t WPARAM;
typedef void* HANDLE; typedef void* HWND; typedef void* HINSTANCE; typedef void* HRAWINPUT;
typedef const wchar_t* LPCWSTR;
#define CALLBACK
#define TRUE 1
#define FALSE 0
constexpr UINT RID_INPUT = 0x10000003, RIM_TYPEMOUSE = 0, RIDEV_INPUTSINK = 0x100, RIDEV_REMOVE = 0x1;
constexpr UINT MOUSE_MOVE_ABSOLUTE = 1, WM_INPUT = 0x00FF, WM_QUIT = 0x0012;
constexpr int THREAD_PRIORITY_ABOVE_NORMAL = 1;
#define HWND_MESSAGE ((HWND)(intptr_t)-3)

struct RAWINPUTHEADER { DWORD dwType; DWORD dwSize; HANDLE hDevice; WPARAM wParam; };
struct RAWMOUSE {
  USHORT usFlags;
  union { ULONG ulButtons; struct { USHORT usButtonFlags; USHORT usButtonData; }; };
  ULONG ulRawButtons; LONG lLastX; LONG lLastY; ULONG ulExtraInformation;
};
struct RAWINPUT { RAWINPUTHEADER header; union { RAWMOUSE mouse; } data; };
struct RAWINPUTDEVICE { USHORT usUsagePage; USHORT usUsage; DWORD dwFlags; HWND hwndTarget; };
typedef LRESULT (*WNDPROC)(HWND, UINT, WPARAM, LPARAM);
struct WNDCLASSEXW {
  UINT cbSize; UINT style; WNDPROC lpfnWndProc; int cbClsExtra; int cbWndExtra; HINSTANCE hInstance;
  void* hIcon; void* hCursor; void* hbrBackground; LPCWSTR lpszMenuName; LPCWSTR lpszClassName; void* hIconSm;
};
struct MSG { HWND hwnd; UINT message; WPARAM wParam; LPARAM lParam; DWORD time; };
union LARGE_INTEGER { int64_t QuadPart; };

namespace winmock {
struct Queue { std::mutex m; std::condition_variable cv; std::deque<MSG> q; };
struct Event { std::mutex m; std::condition_variable cv; bool sig = false; };
inline std::mutex g_mu;
inline std::map<DWORD, std::unique_ptr<Queue>> g_queues;
inline thread_local DWORD t_id = 0;
inline std::atomic<DWORD> g_nextId{1};
inline WNDPROC g_proc = nullptr;
inline std::atomic<DWORD> g_inputTid{0};
inline std::atomic<bool> g_registered{false};
inline DWORD CurrentId() { if (!t_id) t_id = g_nextId++; return t_id; }
inline Queue& QueueFor(DWORD id) {
  std::lock_guard<std::mutex> l(g_mu);
  auto& p = g_queues[id]; if (!p) p = std::make_unique<Queue>(); return *p;
}
}  // namespace winmock

inline DWORD GetCurrentThreadId() { return winmock::CurrentId(); }
inline void* GetCurrentThread() { return nullptr; }
inline BOOL SetThreadPriority(void*, int) { return TRUE; }
inline HINSTANCE GetModuleHandleW(LPCWSTR) { return reinterpret_cast<HINSTANCE>(1); }
inline uint16_t RegisterClassExW(const WNDCLASSEXW* wc) { winmock::g_proc = wc->lpfnWndProc; return 1; }
inline BOOL UnregisterClassW(LPCWSTR, HINSTANCE) { return TRUE; }
inline HWND CreateWindowExW(DWORD, LPCWSTR, LPCWSTR, DWORD, int, int, int, int, HWND, void*, HINSTANCE, void*) { return reinterpret_cast<HWND>(0x1234); }
inline BOOL DestroyWindow(HWND) { return TRUE; }
inline BOOL RegisterRawInputDevices(const RAWINPUTDEVICE* d, UINT, UINT) {
  if (d[0].dwFlags & RIDEV_REMOVE) { winmock::g_registered = false; return TRUE; }
  winmock::g_inputTid = GetCurrentThreadId(); winmock::g_registered = true; return TRUE;
}
inline LRESULT DefWindowProcW(HWND, UINT, WPARAM, LPARAM) { return 0; }
inline BOOL GetMessageW(MSG* m, HWND, UINT, UINT) {
  auto& q = winmock::QueueFor(GetCurrentThreadId());
  std::unique_lock<std::mutex> l(q.m);
  q.cv.wait(l, [&] { return !q.q.empty(); });
  *m = q.q.front(); q.q.pop_front();
  return m->message == WM_QUIT ? 0 : 1;
}
inline BOOL TranslateMessage(const MSG*) { return TRUE; }
inline LRESULT DispatchMessageW(const MSG* m) {
  LRESULT r = winmock::g_proc ? winmock::g_proc(m->hwnd, m->message, m->wParam, m->lParam) : 0;
  if (m->message == WM_INPUT) delete reinterpret_cast<RAWINPUT*>(m->lParam);
  return r;
}
inline BOOL PostThreadMessageW(DWORD tid, UINT msg, WPARAM w, LPARAM l) {
  auto& q = winmock::QueueFor(tid);
  { std::lock_guard<std::mutex> lk(q.m); q.q.push_back(MSG{nullptr, msg, w, l, 0}); }
  q.cv.notify_one(); return TRUE;
}
inline UINT GetRawInputData(HRAWINPUT h, UINT cmd, void* data, UINT* size, UINT) {
  if (cmd != RID_INPUT || !data || *size < sizeof(RAWINPUT)) return (UINT)-1;
  std::memcpy(data, h, sizeof(RAWINPUT)); *size = sizeof(RAWINPUT); return sizeof(RAWINPUT);
}
inline BOOL QueryPerformanceFrequency(LARGE_INTEGER* f) { f->QuadPart = 1000000000LL; return TRUE; }
inline BOOL QueryPerformanceCounter(LARGE_INTEGER* c) {
  c->QuadPart = std::chrono::duration_cast<std::chrono::nanoseconds>(std::chrono::steady_clock::now().time_since_epoch()).count(); return TRUE;
}
inline HANDLE CreateEventW(void*, BOOL, BOOL, LPCWSTR) { return new winmock::Event(); }
inline BOOL SetEvent(HANDLE h) {
  auto* e = static_cast<winmock::Event*>(h);
  { std::lock_guard<std::mutex> l(e->m); e->sig = true; } e->cv.notify_one(); return TRUE;
}
inline DWORD WaitForSingleObject(HANDLE h, DWORD ms) {
  auto* e = static_cast<winmock::Event*>(h);
  std::unique_lock<std::mutex> l(e->m);
  if (!e->cv.wait_for(l, std::chrono::milliseconds(ms), [&] { return e->sig; })) return 258;  // WAIT_TIMEOUT
  e->sig = false; return 0;  // auto-reset
}
inline BOOL CloseHandle(HANDLE h) { delete static_cast<winmock::Event*>(h); return TRUE; }

// Injeta um evento Raw Input de rato na thread de input do motor (como o Windows faria).
inline bool InjectRawMouse(int dx, int dy, uint16_t buttonFlags = 0, uint16_t usFlags = 0) {
  if (!winmock::g_registered) return false;
  auto* ri = new RAWINPUT{};
  ri->header.dwType = RIM_TYPEMOUSE; ri->header.dwSize = sizeof(RAWINPUT);
  ri->data.mouse.usFlags = usFlags; ri->data.mouse.usButtonFlags = buttonFlags;
  ri->data.mouse.lLastX = dx; ri->data.mouse.lLastY = dy;
  PostThreadMessageW(winmock::g_inputTid, WM_INPUT, 0, reinterpret_cast<LPARAM>(ri));
  return true;
}
