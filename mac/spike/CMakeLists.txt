# Spike build: the baresip engine (ivrtop_sip.h) as a shared library + an interactive test CLI.
# Prerequisite: libre and baresip built into mac/build (see mac/spike/README.md).
cmake_minimum_required(VERSION 3.20)
project(ivrtop_sip_baresip_spike C)

set(BUILD_ROOT "${CMAKE_CURRENT_SOURCE_DIR}/../build" CACHE PATH "Folder with re/ and baresip/ checkouts and builds")
set(OPUS_LIBRARY "" CACHE FILEPATH "libopus static library")
# webrtc-audio-processing 1.3 (static, abseil inside), for baresip's webrtc_aec module; empty = no echo canceller
set(WEBRTC_AP_LIBRARY "" CACHE FILEPATH "libwebrtc-audio-processing-1 static library")

# RE_DEFINITIONS / RE_LIBS / RE_INCLUDE_DIRS (platform checks) from libre's own CMake config
find_package(re CONFIG REQUIRED HINTS "${BUILD_ROOT}/re/cmake")

if(MSVC)
  set(CFG Release)
  set(RE_LIB      "${BUILD_ROOT}/re/out/${CFG}/re-static.lib")
  set(BARESIP_LIB "${BUILD_ROOT}/baresip/out/${CFG}/libbaresip.lib")
  set(MODS g711 opus srtp presence wasapi stun turn ice ausine aufile)
  if(WEBRTC_AP_LIBRARY)
    list(APPEND MODS webrtc_aec)
  endif()
  set(MOD_LIBS "")
  foreach(m IN LISTS MODS)
    list(APPEND MOD_LIBS "${BUILD_ROOT}/baresip/out/modules/${m}/${m}.dir/${CFG}/${m}.lib")
  endforeach()
  set(PLATFORM_SRC ../native/ivr_sysroots_win.c)
  set(PLATFORM_LIBS ws2_32 iphlpapi winmm gdi32 crypt32 strmiids ole32 oleaut32 dnsapi avrt ksuser)
elseif(APPLE)
  # Built by mac/scripts/build-engine.sh (Ninja, universal arm64 + x86_64). baresip's modules are OBJECT
  # libraries in a STATIC build, so their objects are already inside libbaresip.a.
  set(RE_LIB      "${BUILD_ROOT}/re/out/libre.a")
  set(BARESIP_LIB "${BUILD_ROOT}/baresip/out/libbaresip.a")
  set(MOD_LIBS "")
  set(PLATFORM_SRC ../native/ivr_sysroots_apple.c)
  set(PLATFORM_LIBS "-framework CoreFoundation" "-framework CoreAudio" "-framework AudioToolbox"
                    "-framework AudioUnit" "-framework Security" "-framework SystemConfiguration")
else()
  message(FATAL_ERROR "Unsupported platform for the engine spike")
endif()

add_library(ivrtop_sip_bs SHARED ../native/ivrtop_sip_baresip.c ${PLATFORM_SRC})
target_include_directories(ivrtop_sip_bs PRIVATE
  "${CMAKE_CURRENT_SOURCE_DIR}/../../windows/src/IVRTOP.Dialer.Native/native"
  ${RE_INCLUDE_DIRS} "${BUILD_ROOT}/re/include" "${BUILD_ROOT}/baresip/include")
target_compile_definitions(ivrtop_sip_bs PRIVATE ${RE_DEFINITIONS} STATIC IVR_SPIKE_TRACE)
# modules first, then baresip, then re (static link order)
target_link_libraries(ivrtop_sip_bs PRIVATE ${MOD_LIBS} "${BARESIP_LIB}" ${MOD_LIBS} "${RE_LIB}"
  "${OPUS_LIBRARY}" ${RE_LIBS} ${PLATFORM_LIBS})
set(AEC_LIBS "")
if(WEBRTC_AP_LIBRARY)
  target_compile_definitions(ivrtop_sip_bs PRIVATE IVR_HAVE_WEBRTC_AEC)
  set(AEC_LIBS "${WEBRTC_AP_LIBRARY}")
  if(APPLE)
    list(APPEND AEC_LIBS c++)   # the module and the library are C++
  endif()
  target_link_libraries(ivrtop_sip_bs PRIVATE ${AEC_LIBS})
endif()

if(APPLE)
  # Production flavour for the app (no spike test hooks): static, packed into IVRTOPSip.xcframework by
  # mac/scripts/build-engine.sh together with baresip, libre, Opus and OpenSSL.
  add_library(ivrtop_sip_static STATIC ../native/ivrtop_sip_baresip.c ${PLATFORM_SRC})
  target_include_directories(ivrtop_sip_static PRIVATE
    "${CMAKE_CURRENT_SOURCE_DIR}/../../windows/src/IVRTOP.Dialer.Native/native"
    ${RE_INCLUDE_DIRS} "${BUILD_ROOT}/re/include" "${BUILD_ROOT}/baresip/include")
  target_compile_definitions(ivrtop_sip_static PRIVATE ${RE_DEFINITIONS} STATIC)
  if(WEBRTC_AP_LIBRARY)
    target_compile_definitions(ivrtop_sip_static PRIVATE IVR_HAVE_WEBRTC_AEC)
  endif()
endif()

add_executable(ivr_spike ivr_spike.c)
target_include_directories(ivr_spike PRIVATE "${CMAKE_CURRENT_SOURCE_DIR}/../../windows/src/IVRTOP.Dialer.Native/native")
target_link_libraries(ivr_spike PRIVATE ivrtop_sip_bs)
