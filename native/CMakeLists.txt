cmake_minimum_required(VERSION 3.20)
cmake_policy(SET CMP0091 NEW)
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")  # CRT estático: sem VC++ Redistributable
project(SmoothAimEngine CXX)
set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
find_package(Threads REQUIRED)

add_executable(sa_tests tests/test_main.cpp)
target_include_directories(sa_tests PRIVATE src)
target_link_libraries(sa_tests PRIVATE Threads::Threads)
enable_testing()
add_test(NAME engine_tests COMMAND sa_tests)

add_executable(sa_fuzz tests/test_fuzz.cpp)
target_include_directories(sa_fuzz PRIVATE src)
add_test(NAME filter_fuzz COMMAND sa_fuzz)

add_executable(sa_math tests/test_math.cpp)
target_include_directories(sa_math PRIVATE src)
add_test(NAME filter_math COMMAND sa_math)

if(UNIX)
  # Motor REAL (engine.cpp) com a API Win32 simulada: threads, filas, Raw Input, cliques (sanitizers em Linux).
  add_executable(sa_sim tests/test_engine_sim.cpp)
  target_include_directories(sa_sim PRIVATE tests/winmock src)
  target_link_libraries(sa_sim PRIVATE Threads::Threads)
  add_test(NAME engine_simulation COMMAND sa_sim)
endif()

if(WIN32)
  add_library(SmoothAimEngine SHARED src/engine.cpp)
  target_include_directories(SmoothAimEngine PRIVATE src)
  target_link_libraries(SmoothAimEngine PRIVATE user32)
endif()
