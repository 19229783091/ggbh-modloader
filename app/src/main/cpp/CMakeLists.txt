cmake_minimum_required(VERSION 3.22)
project(ggbhbridge CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

# ---------------------------------------------------------------------------
# 内联 hook 后端
#   默认：third_party/and64inlinehook（单文件 arm64，零依赖，随源码编入）
#   可选：-DGGBH_USE_DOBBY=ON 且 third_party/dobby 存在 -> 改用 Dobby
#   兜底：运行时 dlopen libdobby.so / libshadowhook.so（见 detour.cpp）
# ---------------------------------------------------------------------------
set(AND64_DIR "${CMAKE_SOURCE_DIR}/third_party/and64inlinehook")
set(DOBBY_DIR "${CMAKE_SOURCE_DIR}/third_party/dobby")
set(HOOK_SOURCES "")
set(DOBBY_TARGET "")

if(GGBH_USE_DOBBY AND EXISTS "${DOBBY_DIR}/CMakeLists.txt")
    set(DOBBY_DEBUG OFF CACHE BOOL "" FORCE)
    set(DOBBY_GENERALIZE ON CACHE BOOL "" FORCE)
    set(BUILD_SHARED_LIBS OFF CACHE BOOL "" FORCE)
    add_subdirectory("${DOBBY_DIR}" "${CMAKE_BINARY_DIR}/dobby")
    set(DOBBY_TARGET dobby)
    message(STATUS "hook backend: dobby (source)")
elseif(EXISTS "${AND64_DIR}/And64InlineHook.cpp")
    set(HOOK_SOURCES "${AND64_DIR}/And64InlineHook.cpp")
    message(STATUS "hook backend: and64inlinehook")
else()
    message(WARNING "no in-tree hook backend, will dlopen at runtime")
endif()

add_library(ggbhbridge SHARED
        bridge.cpp
        clr_host.cpp
        signal_chain.cpp
        detour.cpp
        ${HOOK_SOURCES})

target_include_directories(ggbhbridge PRIVATE
        "${CMAKE_SOURCE_DIR}"
        "${AND64_DIR}"
        "${DOBBY_DIR}/include")

target_compile_options(ggbhbridge PRIVATE
        -Wall -Wextra -Wno-unused-parameter
        -fvisibility=hidden)

# And64InlineHook 用异常/STL 之外的裸内存操作，允许 RTTI 关闭
target_compile_options(ggbhbridge PRIVATE -fno-exceptions -fno-rtti)

target_link_options(ggbhbridge PRIVATE
        -Wl,--version-script=${CMAKE_SOURCE_DIR}/exports.map
        -Wl,-z,max-page-size=16384)

target_link_libraries(ggbhbridge log dl android)
if(DOBBY_TARGET)
    target_link_libraries(ggbhbridge ${DOBBY_TARGET})
endif()

# 管理器侧导入期 bundle 转换宿主（独立于游戏进程，不加载 il2cpp）
add_library(ggbhprepare SHARED prepare_host.cpp)
target_compile_options(ggbhprepare PRIVATE -Wall -Wextra -Wno-unused-parameter -fvisibility=hidden)
target_link_options(ggbhprepare PRIVATE -Wl,-z,max-page-size=16384)
target_link_libraries(ggbhprepare log dl)
