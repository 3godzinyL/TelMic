cmake_minimum_required(VERSION 3.22.1)
project(telmic C CXX)

# libopus 1.6.1 — źródła w podkatalogu opus/ (pobierz: scripts/fetch-opus.sh).
# Strony 16 KB: ANDROID_SUPPORT_FLEXIBLE_PAGE_SIZES=ON (Android 17, ustawiane w Gradle).
if(NOT EXISTS ${CMAKE_CURRENT_SOURCE_DIR}/opus/CMakeLists.txt)
    message(FATAL_ERROR
        "Brak źródeł libopus. Uruchom scripts/fetch-opus.sh, aby je pobrać.")
endif()

# Oficjalny system budowania opus (poprawne źródła, makra i NEON per architektura).
set(OPUS_BUILD_SHARED_LIBRARY OFF CACHE BOOL "" FORCE)
set(OPUS_BUILD_TESTING OFF CACHE BOOL "" FORCE)
set(OPUS_BUILD_PROGRAMS OFF CACHE BOOL "" FORCE)
set(OPUS_INSTALL_PKG_CONFIG_MODULE OFF CACHE BOOL "" FORCE)
set(OPUS_INSTALL_CMAKE_CONFIG_MODULE OFF CACHE BOOL "" FORCE)
add_subdirectory(opus)

# Most JNI (opus_jni.cpp) + statyczny libopus w jednej bibliotece .so.
add_library(telmic-opus SHARED opus_jni.cpp)
target_link_libraries(telmic-opus PRIVATE opus)

find_library(log-lib log)
target_link_libraries(telmic-opus PRIVATE ${log-lib})
