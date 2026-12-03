# Native part of the DSPicoRA companion: rcheevos (pinned, v12.5.0) plus a flat C shim, as one shared library
# (dspra_rc.dll / libdspra_rc.so / libdspra_rc.dylib). Only the dspra_* functions are exported.
#
#   cmake -S companion/native -B companion/native/build -G Ninja -DCMAKE_BUILD_TYPE=Release
#   cmake --build companion/native/build
#
# On Windows, build-win.cmd sets up MSVC and does both steps. The result is copied to
# companion/native/bin/<rid>/, where the .NET projects pick it up.
cmake_minimum_required(VERSION 3.16)
project(dspra_rc C)

set(RC ${CMAKE_CURRENT_SOURCE_DIR}/rcheevos)
file(GLOB RC_SOURCES
    ${RC}/src/rc_client.c
    ${RC}/src/rc_compat.c
    ${RC}/src/rc_util.c
    ${RC}/src/rc_version.c
    ${RC}/src/rapi/*.c
    ${RC}/src/rcheevos/*.c
    ${RC}/src/rhash/*.c)

add_library(dspra_rc SHARED dspra_shim.c ${RC_SOURCES})
target_include_directories(dspra_rc PRIVATE ${RC}/include ${RC}/src)
# RC_STATIC: rcheevos' own functions stay internal to the library; the shim exports dspra_*.
# rhash is compiled in full because rc_client.c references it; the companion itself never hashes (the DS does).
target_compile_definitions(dspra_rc PRIVATE RC_STATIC)
set_target_properties(dspra_rc PROPERTIES C_VISIBILITY_PRESET hidden PREFIX "")
if(MSVC)
  target_compile_definitions(dspra_rc PRIVATE _CRT_SECURE_NO_WARNINGS)
  # static CRT: the dll then needs no VC++ redistributable on the user's PC
  set_property(TARGET dspra_rc PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded")
endif()
if(UNIX AND NOT APPLE)
  target_link_libraries(dspra_rc PRIVATE pthread)
endif()

if(CMAKE_SYSTEM_NAME STREQUAL "Windows")
  set(DSPRA_RID win-x64)
elseif(APPLE)
  set(DSPRA_RID osx)
else()
  set(DSPRA_RID linux-x64)
endif()
add_custom_command(TARGET dspra_rc POST_BUILD
    COMMAND ${CMAKE_COMMAND} -E make_directory ${CMAKE_CURRENT_SOURCE_DIR}/bin/${DSPRA_RID}
    COMMAND ${CMAKE_COMMAND} -E copy $<TARGET_FILE:dspra_rc> ${CMAKE_CURRENT_SOURCE_DIR}/bin/${DSPRA_RID}/)
