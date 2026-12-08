cmake_minimum_required(VERSION 3.20)
project(StockAutoTraderLauncher LANGUAGES CXX)

if(NOT MSVC)
    message(FATAL_ERROR "StockAutoTrader.Launcher 必须使用 MSVC 编译")
endif()

if(NOT CMAKE_SIZEOF_VOID_P EQUAL 8)
    message(FATAL_ERROR "StockAutoTrader.Launcher 必须按 x64 编译")
endif()

add_executable(StockAutoTrader.Launcher WIN32
    Launcher.cpp
    StockAutoTrader.Launcher.manifest
)

target_compile_features(StockAutoTrader.Launcher PRIVATE cxx_std_17)
target_compile_definitions(StockAutoTrader.Launcher PRIVATE
    UNICODE
    _UNICODE
    WIN32_LEAN_AND_MEAN
    NOMINMAX
    WINVER=0x0601
    _WIN32_WINNT=0x0601
)
target_compile_options(StockAutoTrader.Launcher PRIVATE /W4 /WX /permissive- /utf-8)
target_link_options(StockAutoTrader.Launcher PRIVATE /SUBSYSTEM:WINDOWS,6.01)

set_target_properties(StockAutoTrader.Launcher PROPERTIES
    OUTPUT_NAME "StockAutoTrader.Launcher"
    MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>"
    RUNTIME_OUTPUT_DIRECTORY_RELEASE "${CMAKE_BINARY_DIR}/bin"
)
