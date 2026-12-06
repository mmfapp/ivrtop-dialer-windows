# Spike build: the baresip engine (ivrtop_sip.h) as a shared library + an interactive test CLI.
# Prerequisite: libre and baresip built into mac/build (see mac/spike/README.md).
cmake_minimum_required(VERSION 3.20)
project(ivrtop_sip_baresip_spike C)

set(BUILD_ROOT "${CMAKE_CURRENT_SOURCE_DIR}/../build" CACHE PATH "Folder with re/ and baresip/ checkouts and builds")
set(OPUS_LIBRARY "" CACHE FILEPATH "libopus static library")

# RE_DEFINITIONS / RE_LIBS / RE_INCLUDE_DIRS (platform checks) from libre's own CMake config
find_package(re CONFIG REQUIRED HINTS "${BUILD_ROOT}/re/cmake")

if(MSVC)
  set(CFG Release)
  set(RE_LIB      "${BUILD_ROOT}/re/out/${CFG}/re-static.lib")
  set(BARESIP_LIB "${BUILD_ROOT}/baresip/out/${CFG}/libbaresip.lib")
  set(MODS g711 opus srtp presence wasapi stun turn ice ausine aufile)
  set(MOD_LIBS "")
  foreach(m IN LISTS MODS)
    list(APPEND MOD_LIBS "${BUILD_ROOT}/baresip/out/modules/${m}/${m}.dir/${CFG}/${m}.lib")
  endforeach()
  set(PLATFORM_SRC ../native/ivr_sysroots_win.c)
  set(PLATFORM_LIBS ws2_32 iphlpapi winmm gdi32 crypt32 strmiids ole32 oleaut32 dnsapi avrt ksuser)
else()
  message(FATAL_ERROR "This spike CMake file is Windows-only for now; the macOS build comes with mac/scripts/build-engine.sh")
endif()

add_library(ivrtop_sip_bs SHARED ../native/ivrtop_sip_baresip.c ${PLATFORM_SRC})
target_include_directories(ivrtop_sip_bs PRIVATE
  "${CMAKE_CURRENT_SOURCE_DIR}/../../windows/src/IVRTOP.Dialer.Native/native"
  ${RE_INCLUDE_DIRS} "${BUILD_ROOT}/re/include" "${BUILD_ROOT}/baresip/include")
target_compile_definitions(ivrtop_sip_bs PRIVATE ${RE_DEFINITIONS} STATIC IVR_SPIKE_TRACE)
# modules first, then baresip, then re (static link order)
target_link_libraries(ivrtop_sip_bs PRIVATE ${MOD_LIBS} "${BARESIP_LIB}" ${MOD_LIBS} "${RE_LIB}"
  "${OPUS_LIBRARY}" ${RE_LIBS} ${PLATFORM_LIBS})

add_executable(ivr_spike ivr_spike.c)
target_include_directories(ivr_spike PRIVATE "${CMAKE_CURRENT_SOURCE_DIR}/../../windows/src/IVRTOP.Dialer.Native/native")
target_link_libraries(ivr_spike PRIVATE ivrtop_sip_bs)
