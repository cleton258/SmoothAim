// API C do motor nativo (consumida pela app WPF via P/Invoke).
#pragma once
#include <stdint.h>
#ifdef _WIN32
#define SA_API __declspec(dllexport)
#else
#define SA_API
#endif

#ifdef __cplusplus
extern "C" {
#endif

typedef struct SA_Sample {  // 24 bytes
  int64_t timestampUs;
  float rawDx, rawDy;
  float filtDx, filtDy;
} SA_Sample;

typedef struct SA_Stats {  // 176 bytes
  uint64_t moveEvents;
  uint64_t clickTransitions;
  uint64_t buttonDowns[5];  // L, R, M, X1, X2
  uint64_t buttonUps[5];
  uint64_t clickAnomalies;
  double moveRateHz;           // eventos de movimento processados por segundo
  double clickRateHz;
  double avgProcessingUs;      // receção do evento -> filtro concluído
  double maxProcessingUs;
  double avgClickLatencyUs;    // receção -> contabilização do clique
  double maxClickLatencyUs;
  double estimatedFilterDelayMs;  // atraso teórico do filtro (movimento lento)
  uint64_t droppedSamples;
  int32_t running;
  int32_t filterActive;
} SA_Stats;

SA_API int32_t SA_Version(void);
SA_API int32_t SA_Start(void);   // 0 = ok, 1 = já a correr, <0 = erro
SA_API void    SA_Stop(void);
SA_API void    SA_Configure(int32_t algorithm, int32_t smooth);  // 0 off,1 EMA,2 OneEuro,3 Adaptive
SA_API void    SA_SetAxisScale(double scaleX, double scaleY);  // DPI efetivo por eixo = DPI alvo / DPI do sensor
SA_API void    SA_SetPollingRate(double hz);  // taxa de polling do rato em Hz (100..16000); ajuda os cálculos dos filtros
SA_API void    SA_SetClickMonitor(int32_t enabled);  // 0 = não observa/contabiliza cliques (nunca os altera)
SA_API void    SA_GetStats(SA_Stats* out);
SA_API int32_t SA_DrainSamples(SA_Sample* out, int32_t max);
SA_API void    SA_ResetStats(void);

#ifdef __cplusplus
}
static_assert(sizeof(SA_Sample) == 24, "layout SA_Sample");
static_assert(sizeof(SA_Stats) == 176, "layout SA_Stats");
#endif
