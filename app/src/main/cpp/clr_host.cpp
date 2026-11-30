#include "clr_host.h"

#include <dlfcn.h>
#include <pthread.h>
#include <unistd.h>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <cstdint>
#include <string>
#include <android/log.h>

#define TAG "GGBHNative"
#define LOGI(...) do { __android_log_print(ANDROID_LOG_INFO, TAG, __VA_ARGS__); \
                       fprintf(stderr, "[ggbh] " __VA_ARGS__); fputc('\n', stderr); fflush(stderr); } while (0)
#define LOGE(...) do { __android_log_print(ANDROID_LOG_ERROR, TAG, __VA_ARGS__); \
                       fprintf(stderr, "[ggbh:E] " __VA_ARGS__); fputc('\n', stderr); fflush(stderr); } while (0)

/*
 * 完全照原版 libggbhbridge.so 的运行时启动序列（地址级证据见 README）：
 *
 *   dlopen(libcoreclr.so, 0x102)                  <- 让 mono 常驻
 *   prof = mono_profiler_create(NULL)
 *   mono_profiler_set_thread_started_callback(prof, managedThreadStarted)
 *        managedThreadStarted 就是 `ldr x0,[coop_aware]; br x0`
 *   coop_aware = mono_thread_set_coop_aware        （0 参数，标记当前线程 [info+0x774]=1）
 *   mono_melonloader_set_thread_checker(shouldSuspendMonoThread)   （等效恒返回 1）
 *   susppend_reload = mono_melonloader_thread_suspend_reload
 *   setenv DOTNET_ROOT / DOTNET_SYSTEM_GLOBALIZATION_INVARIANT
 *   dlopen(libhostfxr.so, 0x102)
 *   hostfxr_initialize_for_runtime_config(config, {size=0x18,host_path=NULL,dotnet_root=root}, &ctx)
 *   hostfxr_get_runtime_delegate(ctx, 5, &fn)     <- hdt_load_assembly_and_get_function_pointer
 *   hostfxr_close(ctx)
 *   fn(dll, "Bridge.Entry, BridgeRuntime", "Bootstrap", (char*)-1, NULL, &entry)
 *   entry(NULL, 0)
 *
 * 关键点：必须在调托管之前把 profiler 的 thread_started 回调装上并指向
 * mono_thread_set_coop_aware，否则 Mono 会 g_error("Threads explicit registering
 * is not previously enabled") 并 exit(255)——就是我们之前踩的那个坑。
 */

namespace {

typedef void* (*fn_void_p)(void*);
typedef void  (*fn_void_v)(void);
typedef void* (*fn_set_checker)(void*);
typedef void  (*fn_thread_cb_set)(void*, void*);
typedef void  (*fn_thread_cb)(void*, uintptr_t);

void*  g_coopAware      = nullptr;   // mono_thread_set_coop_aware
void*  g_suspendReload  = nullptr;   // mono_melonloader_thread_suspend_reload

/* 原版 managedThreadStarted：ldr x0,[coop_aware]; br x0  —— 就是调 coop_aware() */
void managedThreadStarted(void* prof, uintptr_t tid) {
    (void) prof; (void) tid;
    if (g_coopAware) ((fn_void_v) g_coopAware)();
}

/* 原版 shouldSuspendMonoThread 在 mono 场景下等效恒返回 1 */
int shouldSuspendMonoThread(void* tid) {
    (void) tid;
    return 1;
}

/* ---- hostfxr 结构 ---- */
struct hostfxr_initialize_parameters {
    size_t size;
    const char* host_path;
    const char* dotnet_root;
};

typedef int (*fn_initialize_for_runtime_config)(const char*, const hostfxr_initialize_parameters*, void**);
typedef int (*fn_get_runtime_delegate)(void*, int, void**);
typedef int (*fn_close)(void*);
typedef int (*fn_load_asm)(const char*, const char*, const char*, const char*, void*, void**);

}  // namespace

namespace clrHost {

static void*  g_hMono = nullptr;
static std::string g_dotnetRoot;
static bool   g_preloaded = false;

/**
 * 在 Activity 之前（startModSupport 阶段）调用：
 * dlopen libcoreclr + 装 profiler/checker。
 * 必须早做 —— 和 Unity 主线程同时 dlopen 会抢 linker 锁，直接卡死启动画面。
 */
void preload(const std::string& root) {
    if (g_preloaded) return;
    g_preloaded = true;
    g_dotnetRoot = root + "/dotnet";
    std::string monoPath = root + "/dotnet/shared/Microsoft.NETCore.App/8.0.6/libcoreclr.so";
    LOGI("preload mono: %s", monoPath.c_str());
    g_hMono = dlopen(monoPath.c_str(), RTLD_NOW | RTLD_GLOBAL);
    if (!g_hMono) { LOGE("preload dlopen mono failed: %s", dlerror()); return; }
    LOGI("mono preloaded");

    auto profCreate = (fn_void_p) dlsym(g_hMono, "mono_profiler_create");
    auto profSetThread = (fn_thread_cb_set) dlsym(g_hMono, "mono_profiler_set_thread_started_callback");
    g_coopAware = dlsym(g_hMono, "mono_thread_set_coop_aware");
    if (profCreate && profSetThread) {
        void* prof = profCreate(nullptr);
        profSetThread(prof, (void*) managedThreadStarted);
        LOGI("profiler installed (prof=%p coop=%p)", prof, g_coopAware);
    }
    auto setChecker = (fn_set_checker) dlsym(g_hMono, "mono_melonloader_set_thread_checker");
    if (setChecker) { setChecker((void*) shouldSuspendMonoThread); LOGI("checker installed"); }
    g_suspendReload = dlsym(g_hMono, "mono_melonloader_thread_suspend_reload");
    setenv("DOTNET_ROOT", g_dotnetRoot.c_str(), 1);
    setenv("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT", "1", 1);
}

static void* hostThreadMain(void* arg) {
    std::string* s = (std::string*) arg;
    size_t a = s->find('\n'), b = s->find('\n', a + 1);
    std::string root = s->substr(0, a);
    std::string dll  = s->substr(a + 1, b - a - 1);
    std::string mod  = s->substr(b + 1);
    delete s;

    /* stderr 落到 modRoot/clr-host.log，方便排障 */
    {
        std::string logPath = mod + "/clr-host.log";
        freopen(logPath.c_str(), "a", stderr);
    }
    std::string dotnetRoot = root + "/dotnet";     // hostfxr 认的 .NET location
    std::string monoPath = root + "/dotnet/shared/Microsoft.NETCore.App/8.0.6/libcoreclr.so";
    std::string fxrPath  = root + "/dotnet/host/fxr/8.0.6/libhostfxr.so";
    std::string cfgPath  = dll.substr(0, dll.rfind('/')) + "/BridgeRuntime.runtimeconfig.json";

    LOGI("=== hostfxr bootstrap (original sequence) ===");
    LOGI("mono=%s", monoPath.c_str());

    /* mono/profiler/checker 已经在 preload 阶段做好 */
    if (!g_hMono) { LOGE("mono not preloaded"); return nullptr; }
    setenv("GGBH_MOD_ROOT", mod.c_str(), 1);
    LOGI("env set (DOTNET_ROOT=%s), loading hostfxr", dotnetRoot.c_str());

    void* hFxr = dlopen(fxrPath.c_str(), RTLD_NOW | RTLD_GLOBAL);
    if (!hFxr) { LOGE("dlopen hostfxr failed: %s", dlerror()); return nullptr; }
    auto initCfg = (fn_initialize_for_runtime_config) dlsym(hFxr, "hostfxr_initialize_for_runtime_config");
    auto getDel  = (fn_get_runtime_delegate) dlsym(hFxr, "hostfxr_get_runtime_delegate");
    auto closeFx = (fn_close) dlsym(hFxr, "hostfxr_close");
    if (!initCfg || !getDel || !closeFx) { LOGE("hostfxr api missing"); return nullptr; }

    hostfxr_initialize_parameters params;
    params.size = sizeof(params);
    params.host_path = nullptr;
    params.dotnet_root = dotnetRoot.c_str();

    void* ctx = nullptr;
    int rc = initCfg(cfgPath.c_str(), &params, &ctx);
    if (rc != 0 || !ctx) { LOGE("initialize_for_runtime_config rc=%d", rc); return nullptr; }
    LOGI("runtime config ok (rc=%d)", rc);

    void* fn = nullptr;
    rc = getDel(ctx, 5, &fn);
    closeFx(ctx);
    if (rc != 0 || !fn) { LOGE("get_runtime_delegate rc=%d", rc); return nullptr; }
    LOGI("got load_assembly_and_get_function_pointer");

    void* entry = nullptr;
    rc = ((fn_load_asm) fn)(dll.c_str(), "Bridge.Entry, BridgeRuntime", "Bootstrap",
                            (const char*) (intptr_t) -1, nullptr, &entry);
    if (rc != 0 || !entry) { LOGE("load_assembly_and_get_function_pointer rc=%d", rc); return nullptr; }
    LOGI("entry resolved, invoking");

    int r = ((int (*)(void*, int)) entry)(nullptr, 0);
    LOGI("managed Bootstrap returned %d", r);
    return nullptr;
}

void start(const std::string& root, const std::string& bridgeDll, const std::string& modRoot) {
    std::string* p = new std::string(root + "\n" + bridgeDll + "\n" + modRoot);
    pthread_t th;
    pthread_create(&th, nullptr, hostThreadMain, p);
    pthread_detach(th);
}

}  // namespace clrHost
