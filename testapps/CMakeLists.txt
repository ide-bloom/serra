cmake_minimum_required(VERSION 3.25)
project(serra_testapps LANGUAGES CXX)

# Test applications with deliberate, known incompatibilities. Every binary is built with CFG,
# CET compatibility, ASLR and the static CRT, so the only incompatibilities are the intended ones.
if(NOT MSVC)
  message(FATAL_ERROR "The Serra test applications require MSVC.")
endif()

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")

add_compile_options(/W4 /WX /guard:cf /permissive- /utf-8)
add_link_options(/guard:cf /DYNAMICBASE)
add_compile_definitions(UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX)
if(CMAKE_VS_PLATFORM_NAME STREQUAL "x64" OR CMAKE_SYSTEM_PROCESSOR MATCHES "AMD64|x86_64")
  add_link_options(/CETCOMPAT /HIGHENTROPYVA)
endif()

add_library(ann-plugin SHARED src/ann-plugin.cpp)

add_executable(ann-clean src/ann-clean.cpp)
add_executable(ann-jit src/ann-jit.cpp)
add_executable(ann-spawn src/ann-spawn.cpp)
add_executable(ann-loader src/ann-loader.cpp)
add_executable(ann-remote src/ann-remote.cpp)
add_executable(ann-gui WIN32 src/ann-gui.cpp)
target_link_libraries(ann-gui PRIVATE user32 gdi32)

# The loader programs load the plug-in at run time, never at link time.
add_dependencies(ann-loader ann-plugin)
add_dependencies(ann-remote ann-plugin)
