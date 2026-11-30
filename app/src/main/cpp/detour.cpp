#include "detour.h"

#include <dlfcn.h>
#include <sys/mman.h>
#include <unistd.h>
#include <android/log.h>

#define LOGE(...) __android_log_print(ANDROID_LOG_ERROR, "GGBHLoader", __VA_ARGS__)
#define LOGI(...) __android_log_print(ANDROID_LOG_INFO,  "GGBHLoader", __VA_ARGS__)

// 三个后端，按可用性降级：
//   1) And64InlineHook（源码编进来，arm64 单文件，零依赖）—— 默认
//   2) Dobby（静态链接或 libdobby.so）
//   3) ShadowHook（libshadowhook.so）
extern "C" {
__attribute__((weak)) void A64HookFunction(void* const symbol, void* const replace, void** result);
__attribute__((weak)) int  DobbyHook(void* address, void* replace, void** origin);
__attribute__((weak)) int  DobbyDestroy(void* address);
__attribute__((weak)) int  shadowhook_hook_sym_addr(void* sym, void* new_addr, void** orig);
}

namespace ggbh {
namespace {

struct Backend {
    int (*hook)(void*, void*, void**);
    int (*unhook)(void*);
    const char* name;
} g = {nullptr, nullptr, nullptr};

int a64Hook(void* target, void* replace, void** origin) {
    A64HookFunction(target, replace, origin);
    return (origin && *origin) ? 0 : -1;
}
int a64Unhook(void*) { return -1; }  // And64InlineHook 不支持还原

bool ensure() {
    if (g.hook) return true;

    // Prefer the original bridge's Dobby backend when the APK ships it. The
    // managed Il2CppInterop provider depends on Dobby's trampoline semantics;
    // And64InlineHook remains the fallback for the bootstrap hooks.
    if (void* h = dlopen("libdobby.so", RTLD_NOW | RTLD_GLOBAL)) {
        auto hook = (int (*)(void*, void*, void**)) dlsym(h, "DobbyHook");
        auto destroy = (int (*)(void*)) dlsym(h, "DobbyDestroy");
        if (hook && destroy) { g = {hook, destroy, "dobby-so"}; return true; }
    }
    if (DobbyHook && DobbyDestroy) {
        g = {DobbyHook, DobbyDestroy, "dobby-static"};
        return true;
    }
    if (A64HookFunction) { g = {a64Hook, a64Unhook, "and64inlinehook"}; return true; }
    if (void* h = dlopen("libshadowhook.so", RTLD_NOW | RTLD_GLOBAL)) {
        auto hook = (int (*)(void*, void*, void**)) dlsym(h, "shadowhook_hook_sym_addr");
        auto unhook = (int (*)(void*)) dlsym(h, "shadowhook_unhook");
        if (hook) { g = {hook, unhook, "shadowhook"}; return true; }
    }

    LOGE("no inline-hook backend available");
    return false;
}

}  // namespace

bool makeWritable(void* addr, size_t len) {
    long page = sysconf(_SC_PAGESIZE);
    uintptr_t start = (uintptr_t) addr & ~((uintptr_t) page - 1);
    uintptr_t end   = ((uintptr_t) addr + len + page - 1) & ~((uintptr_t) page - 1);
    return mprotect((void*) start, end - start, PROT_READ | PROT_WRITE | PROT_EXEC) == 0;
}

void* hook(void* target, void* replace, void** origin) {
    if (!ensure() || !target || !replace) return nullptr;
    void* original = nullptr;
    int rc = g.hook(target, replace, &original);
    if (rc != 0) {
        makeWritable(target, 32);
        rc = g.hook(target, replace, &original);
    }
    if (rc != 0) { LOGE("%s hook failed @%p rc=%d", g.name, target, rc); return nullptr; }
    LOGI("%s hooked %p -> %p (orig %p)", g.name, target, replace, original);
    if (origin) *origin = original;
    return original;
}

int unhook(void* target) {
    if (!g.unhook || !target) return -1;
    return g.unhook(target);
}

}  // namespace ggbh

extern "C" __attribute__((visibility("default"))) void* ggbh_mod_hook(void* target, void* replace, void** origin) {
    return ggbh::hook(target, replace, origin);
}
extern "C" __attribute__((visibility("default"))) int ggbh_mod_unhook(void* target) { return ggbh::unhook(target); }
