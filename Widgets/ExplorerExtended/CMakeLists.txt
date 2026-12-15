cmake_minimum_required(VERSION 3.25)
project(ExplorerExtended VERSION 0.1.0 LANGUAGES CXX RC)

if(NOT WIN32 OR NOT MSVC)
    message(FATAL_ERROR "Build ExplorerExtended with MSVC and the Windows SDK.")
endif()

add_executable(ExplorerExtended WIN32
    src/Main.cpp
    src/Home.cpp
    src/HomeSources.cpp
    src/WindowUi.cpp
    src/Projects.cpp
    resources/ExplorerExtended.rc
    resources/ExplorerExtended.manifest
)
target_compile_features(ExplorerExtended PRIVATE cxx_std_20)
target_compile_definitions(ExplorerExtended PRIVATE
    UNICODE _UNICODE NOMINMAX WIN32_LEAN_AND_MEAN
    _WIN32_WINNT=0x0601
)
target_compile_options(ExplorerExtended PRIVATE
    $<$<COMPILE_LANGUAGE:CXX>:/W4 /EHsc /utf-8>
)
target_link_libraries(ExplorerExtended PRIVATE
    advapi32 comctl32 dwmapi gdi32 ole32 shell32 user32 uuid uxtheme
)
set_property(TARGET ExplorerExtended PROPERTY
    MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>"
)
