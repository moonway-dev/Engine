cmake_minimum_required(VERSION 3.21)
project(EngineTemporalNative LANGUAGES CXX)

if(NOT WIN32 OR NOT CMAKE_SIZEOF_VOID_P EQUAL 8 OR CMAKE_GENERATOR_PLATFORM MATCHES "[Aa][Rr][Mm]")
    message(FATAL_ERROR "Engine.Temporal.Native requires Windows x64")
endif()

set(STREAMLINE_SDK_DIR "" CACHE PATH "NVIDIA Streamline 2.14.16 SDK directory")
set(FIDELITYFX_SDK_DIR "" CACHE PATH "AMD FSR SDK 2.4.0 directory")

add_library(Engine.Temporal.Native SHARED TemporalNative.cpp)
target_compile_features(Engine.Temporal.Native PRIVATE cxx_std_20)
target_compile_definitions(Engine.Temporal.Native PRIVATE NOMINMAX WIN32_LEAN_AND_MEAN)
set_property(TARGET Engine.Temporal.Native PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
install(TARGETS Engine.Temporal.Native RUNTIME DESTINATION temporal)

if(STREAMLINE_SDK_DIR OR FIDELITYFX_SDK_DIR)
    find_package(Vulkan REQUIRED)
    target_link_libraries(Engine.Temporal.Native PRIVATE Vulkan::Vulkan d3d12 dxgi)
endif()

if(STREAMLINE_SDK_DIR)
    set(streamline_bin "${STREAMLINE_SDK_DIR}/bin/x64")
    if(NOT EXISTS "${STREAMLINE_SDK_DIR}/include/sl.h" OR NOT EXISTS "${streamline_bin}/sl.interposer.dll")
        message(FATAL_ERROR "STREAMLINE_SDK_DIR must point to the extracted Streamline x64 SDK")
    endif()
    target_sources(Engine.Temporal.Native PRIVATE StreamlineProvider.cpp)
    target_compile_definitions(Engine.Temporal.Native PRIVATE ENGINE_WITH_STREAMLINE)
    target_include_directories(Engine.Temporal.Native PRIVATE "${STREAMLINE_SDK_DIR}/include")
    target_link_libraries(Engine.Temporal.Native PRIVATE wintrust crypt32)
    install(FILES
        "${streamline_bin}/sl.interposer.dll" "${streamline_bin}/sl.common.dll"
        "${streamline_bin}/sl.dlss.dll" "${streamline_bin}/sl.dlss_d.dll" "${streamline_bin}/sl.dlss_g.dll"
        "${streamline_bin}/sl.reflex.dll" "${streamline_bin}/sl.pcl.dll"
        "${streamline_bin}/nvngx_dlss.dll" "${streamline_bin}/nvngx_dlssd.dll" "${streamline_bin}/nvngx_dlssg.dll"
        "${streamline_bin}/NvLowLatencyVk.dll" "${streamline_bin}/nvngx_dlss.license.txt" "${streamline_bin}/reflex.license.txt"
        "${STREAMLINE_SDK_DIR}/license.txt" "${STREAMLINE_SDK_DIR}/3rd-party-licenses.md"
        DESTINATION temporal/streamline)
endif()

if(FIDELITYFX_SDK_DIR)
    set(fidelityfx "${FIDELITYFX_SDK_DIR}/Kits/FidelityFX")
    set(fidelityfx_bin "${fidelityfx}/signedbin")
    if(NOT EXISTS "${fidelityfx}/api/include/ffx_api.h" OR NOT EXISTS "${fidelityfx_bin}/amd_fidelityfx_loader_dx12.dll")
        message(FATAL_ERROR "FIDELITYFX_SDK_DIR must point to the extracted AMD FSR SDK")
    endif()
    target_sources(Engine.Temporal.Native PRIVATE FidelityFxProvider.cpp)
    target_compile_definitions(Engine.Temporal.Native PRIVATE ENGINE_WITH_FIDELITYFX)
    target_include_directories(Engine.Temporal.Native PRIVATE
        "${fidelityfx}/api/include" "${fidelityfx}/framegeneration/include" "${fidelityfx}/upscalers/include")
    install(FILES
        "${fidelityfx_bin}/amd_fidelityfx_loader_dx12.dll" "${fidelityfx_bin}/amd_fidelityfx_loader_vk.dll"
        "${fidelityfx_bin}/amd_fidelityfx_upscaler_dx12.dll" "${fidelityfx_bin}/amd_fidelityfx_upscaler_vk.dll"
        "${fidelityfx_bin}/amd_fidelityfx_framegeneration_dx12.dll" "${fidelityfx_bin}/amd_fidelityfx_framegeneration_vk.dll"
        "${FIDELITYFX_SDK_DIR}/docs/license.md" "${FIDELITYFX_SDK_DIR}/3rdpartynotice.md"
        DESTINATION temporal/fidelityfx)
endif()
