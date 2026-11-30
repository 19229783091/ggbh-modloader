#include "il2cpp_api.h"
#include "detour.h"
#include "clr_host.h"
#include "signal_chain.h"

#include <jni.h>
#include <string>
#include <pthread.h>
#include <unistd.h>
#include <sys/stat.h>
#include <dlfcn.h>
#include <cstdio>
#include <cstring>
#include <cstdlib>
#include <cstddef>
#include <atomic>
#include <android/log.h>

#define TAG "GGBHNative"

static char libPath[512] = "libil2cpp.so";
static void evidence(const char* tag);
static std::atomic<int> g_loadedModCount{-1};
static std::atomic<bool> g_configurationReady{false};
using ManagedEngineCallback = int (*)();
static std::atomic<ManagedEngineCallback> g_managedEngineCallback{nullptr};
static volatile int g_clrStarted = 0;
using InstanceVoidMethod = void (*)(Il2CppObject*, const MethodInfo*);
static InstanceVoidMethod g_confInitOrig = nullptr;
static InstanceVoidMethod g_readyCallbackOrig = nullptr;
static std::string  g_runtimeRoot;
static std::string  g_bridgeDll;   // 游戏 libil2cpp.so 的绝对路径（preload 时确定）
static FILE* g_nativeLog = nullptr;
static void nativeLogOpen() {
    if (g_nativeLog) return;
    // 用 freopen 把 stderr 指到文件（clr_host 验证过这条路在这台设备上可写）
    if (!freopen("/data/data/com.ggbh.loader/files/native.log", "a", stderr)) return;
    g_nativeLog = stderr;
    fprintf(g_nativeLog, "=== native log open ===\n");
    fflush(g_nativeLog);
}
#define LOGI(...) do { __android_log_print(ANDROID_LOG_INFO, TAG, __VA_ARGS__); \
    nativeLogOpen(); if (g_nativeLog) { fprintf(g_nativeLog, "[I] "); fprintf(g_nativeLog, __VA_ARGS__); \
    fputc('\n', g_nativeLog); fflush(g_nativeLog); } } while (0)
#define LOGE(...) do { __android_log_print(ANDROID_LOG_ERROR, TAG, __VA_ARGS__); \
    nativeLogOpen(); if (g_nativeLog) { fprintf(g_nativeLog, "[E] "); fprintf(g_nativeLog, __VA_ARGS__); \
    fputc('\n', g_nativeLog); fflush(g_nativeLog); } } while (0)

namespace ggbh {

Il2CppApi api;
void*     il2cppBase = nullptr;
size_t    il2cppSize = 0;

namespace {
struct Entry { const char* name; size_t off; };

#define E(field) { "il2cpp_" #field, offsetof(Il2CppApi, field) }

const Entry kEntries[] = {
    E(domain_get), E(thread_attach), E(thread_detach), E(domain_get_assemblies),
    E(assembly_get_image), E(image_get_name),
    E(class_from_name), E(class_from_type), E(class_get_parent), E(class_get_name),
    E(class_get_element_class), E(class_get_methods), E(class_get_method_from_name),
    E(class_get_nested_types), E(class_get_type),
    E(method_get_name), E(method_get_param_count), E(method_get_param),
    { "il2cpp_method_get_pointer", offsetof(Il2CppApi, method_get_pointer) },
    E(field_get_name), E(field_get_flags), E(field_get_offset), E(field_get_type),
    E(class_get_field_from_name), E(class_get_fields),
    E(field_get_value), E(field_set_value), E(field_set_value_object), E(field_static_get_value),
    E(field_static_set_value),
    E(type_get_type), E(object_get_class), E(object_new), E(object_unbox), E(runtime_class_init),
    E(runtime_invoke),
    E(string_new), E(string_length), E(string_chars),
    E(array_length), E(array_element_size), E(array_new),
    E(gchandle_new), E(gchandle_free), E(gc_wbarrier_set_field),
};
#undef E

/* /proc/self/maps 兜底：RTLD_NOLOAD 失败时按模块名取基址与长度 */
void scanMaps(const char* needle) {
    FILE* f = fopen("/proc/self/maps", "re");
    if (!f) return;
    char line[512];
    uintptr_t lo = UINTPTR_MAX, hi = 0;
    while (fgets(line, sizeof line, f)) {
        if (!strstr(line, needle)) continue;
        uintptr_t a, b;
        if (sscanf(line, "%lx-%lx", &a, &b) == 2) {
            if (a < lo) lo = a;
            if (b > hi) hi = b;
        }
    }
    fclose(f);
    if (hi > lo) { il2cppBase = (void*) lo; il2cppSize = hi - lo; }
}
}  // namespace

/** 从全局符号表解析（Unity 用 RTLD_GLOBAL 加载 il2cpp，所以 dlsym(RTLD_DEFAULT) 就能拿到）。 */
bool resolveDefault() {
    size_t missing = 0;
    for (const Entry& e : kEntries) {
        void* sym = dlsym(RTLD_DEFAULT, e.name);
        if (!sym) { ++missing; continue; }
        *(void**) ((char*) &api + e.off) = sym;
    }
    return missing == 0;
}

bool resolve(void* h) {
    size_t missing = 0;
    char first[96] = {0};
    for (const Entry& e : kEntries) {
        void* sym = dlsym(h, e.name);
        if (!sym) {
            if (!first[0]) snprintf(first, sizeof first, "%s", e.name);
            ++missing;
            continue;
        }
        *(void**) ((char*) &api + e.off) = sym;
    }
    if (missing) {
        char buf[192];
        snprintf(buf, sizeof buf, "missing %zu exports, first=%s", missing, first);
        evidence(buf);
    }
    // 原版也是逐项 dlsym、缺了继续；只要核心符号在就够用
    return api.runtime_invoke && api.domain_get && api.thread_attach
        && api.class_from_name && api.class_get_method_from_name
        && api.class_get_field_from_name && api.image_get_name
        && api.assembly_get_image && api.domain_get_assemblies
        && api.string_new && api.runtime_class_init;
}

Il2CppThread* attach() {
    if (!api.domain_get || !api.thread_attach) return nullptr;
    Il2CppDomain* d = api.domain_get();
    return d ? api.thread_attach(d) : nullptr;
}

void detach(Il2CppThread* t) { if (t && api.thread_detach) api.thread_detach(t); }

}  // namespace ggbh

using namespace ggbh;

static bool locateIl2cpp() {
    void* h = dlopen("libil2cpp.so", RTLD_NOW | RTLD_NOLOAD);
    if (!h) {
        LOGI("RTLD_NOLOAD miss, falling back to maps + dlopen");
        scanMaps("libil2cpp.so");
        h = dlopen("libil2cpp.so", RTLD_NOW);
    }
    if (!h) { LOGE("libil2cpp.so not loadable: %s", dlerror()); return false; }
    if (!il2cppBase) scanMaps("libil2cpp.so");

    char buf[64];
    snprintf(buf, sizeof buf, "%p", il2cppBase);
    setenv("GGBH_IL2CPP_BASE", buf, 1);
    snprintf(buf, sizeof buf, "%zu", il2cppSize);
    setenv("GGBH_IL2CPP_SIZE", buf, 1);
    setenv("GGBH_IL2CPP_PATH", "libil2cpp.so", 1);

    LOGI("il2cpp base=%p size=%zu", il2cppBase, il2cppSize);
    return resolve(h);
}

extern "C" JNIEXPORT jint JNICALL
Java_com_ggbh_loader_NativeBridge_preload(JNIEnv* env, jclass, jstring jdir) {
    const char* dir = env->GetStringUTFChars(jdir, nullptr);
    const char* libs[] = {"libmain.so", "libunity.so", "libil2cpp.so"};
    int loaded = 0;
    for (const char* lib : libs) {
        char path[512];
        snprintf(path, sizeof path, "%s/%s", dir, lib);
        if (dlopen(path, RTLD_NOW | RTLD_GLOBAL)) { ++loaded; LOGI("preloaded %s", lib); }
        else LOGE("preload %s: %s", lib, dlerror());
    }
    // 加载完立刻把 il2cpp api 表建起来（只 dlsym，不调用任何函数，安全）
    char il2cppPath[512];
    snprintf(il2cppPath, sizeof il2cppPath, "%s/libil2cpp.so", dir);
    strncpy(libPath, il2cppPath, sizeof libPath - 1);
    void* h = dlopen(il2cppPath, RTLD_NOW | RTLD_GLOBAL);
    if (h) {
        if (resolve(h))            LOGI("preload: il2cpp api resolved (%zu exports)", sizeof(kEntries)/sizeof(kEntries[0]));
        else if (resolveDefault()) LOGI("preload: il2cpp api resolved via RTLD_DEFAULT");
        else                       LOGE("preload: il2cpp api resolve FAILED");
    } else {
        LOGE("preload: dlopen(%s) failed: %s", il2cppPath, dlerror());
    }
    LOGI("preload done: domain_get=%p thread_attach=%p", (void*) api.domain_get, (void*) api.thread_attach);

    env->ReleaseStringUTFChars(jdir, dir);
    return loaded == 3 ? 0 : -1;
}

extern "C" JNIEXPORT jint JNICALL
Java_com_ggbh_loader_NativeBridge_bootstrap(JNIEnv* env, jclass, jstring jruntime, jstring jdll,
                                           jstring jmodroot) {
    if (!locateIl2cpp()) return -2;

    // CoreCLR 会接管 SIGSEGV/SIGILL/SIGTRAP；先把 Unity/ART 的 handler 存下来做链式转发
    signalChain::beforeClr();

    const char* runtime = env->GetStringUTFChars(jruntime, nullptr);
    const char* dll     = env->GetStringUTFChars(jdll, nullptr);
    const char* modroot = jmodroot ? env->GetStringUTFChars(jmodroot, nullptr) : nullptr;
    if (modroot) setenv("GGBH_MOD_ROOT", modroot, 1);
    setenv("GGBH_RUNTIME_ROOT", runtime, 1);
    clrHost::start(std::string(runtime), std::string(dll), std::string(modroot ? modroot : ""));
    env->ReleaseStringUTFChars(jruntime, runtime);
    env->ReleaseStringUTFChars(jdll, dll);
    if (modroot) env->ReleaseStringUTFChars(jmodroot, modroot);

    signalChain::afterClr();
    LOGI("clr host thread started (hostfxr)");
    return 0;
}

extern "C" JNIEXPORT jboolean JNICALL
Java_com_ggbh_loader_NativeBridge_engineReady(JNIEnv*, jclass) {
    return (api.domain_get && api.domain_get() != nullptr) ? JNI_TRUE : JNI_FALSE;
}

JNIEXPORT jint JNI_OnLoad(JavaVM*, void*) {
    LOGI("libggbhbridge loaded");
    return JNI_VERSION_1_6;
}

namespace {

/* UTF-16 -> UTF-8，只在 BMP + 代理对内处理，够读路径/名字用 */
int utf16ToUtf8(const uint16_t* in, int32_t len, char* out, int cap) {
    int o = 0;
    for (int32_t i = 0; i < len && o < cap - 4; ++i) {
        uint32_t c = in[i];
        if (c >= 0xD800 && c <= 0xDBFF && i + 1 < len) {
            uint32_t lo = in[i + 1];
            if (lo >= 0xDC00 && lo <= 0xDFFF) { c = 0x10000 + ((c - 0xD800) << 10) + (lo - 0xDC00); ++i; }
        }
        if (c < 0x80) out[o++] = (char) c;
        else if (c < 0x800) { out[o++] = (char) (0xC0 | (c >> 6)); out[o++] = (char) (0x80 | (c & 0x3F)); }
        else if (c < 0x10000) {
            out[o++] = (char) (0xE0 | (c >> 12));
            out[o++] = (char) (0x80 | ((c >> 6) & 0x3F));
            out[o++] = (char) (0x80 | (c & 0x3F));
        } else {
            out[o++] = (char) (0xF0 | (c >> 18));
            out[o++] = (char) (0x80 | ((c >> 12) & 0x3F));
            out[o++] = (char) (0x80 | ((c >> 6) & 0x3F));
            out[o++] = (char) (0x80 | (c & 0x3F));
        }
    }
    out[o] = 0;
    return o;
}

}  // namespace

/* 托管侧：把当前线程挂到 il2cpp domain */
extern "C" __attribute__((visibility("default"))) void* ggbh_il2cpp_attach() { return ggbh::attach(); }

/* 托管侧：读游戏自己的 ModMgr.pathModExportData（静态字段） */
extern "C" __attribute__((visibility("default"))) int ggbh_read_mod_path(char* out, int cap) {
    if (!out || cap < 8) return 0;
    out[0] = 0;
    const char* activeRoot = getenv("GGBH_MOD_ROOT");
    if (activeRoot && *activeRoot) {
        size_t length = strlen(activeRoot);
        if (length >= (size_t) cap) return 0;
        memcpy(out, activeRoot, length + 1);
        return (int) length;
    }
    if (!api.domain_get || !api.class_from_name) return 0;

    Il2CppThread* thread = ggbh::attach();
    int written = 0;

    Il2CppDomain* domain = api.domain_get();
    if (domain) {
        size_t count = 0;
        const Il2CppAssembly** asms = api.domain_get_assemblies(domain, &count);
        Il2CppClass* cls = nullptr;
        for (size_t i = 0; i < count && !cls; ++i) {
            const Il2CppImage* img = api.assembly_get_image(asms[i]);
            const char* name = api.image_get_name(img);
            if (!name || strncmp(name, "Assembly-CSharp", 16) != 0) continue;
            cls = api.class_from_name(img, "", "ModMgr");
        }
        if (cls && api.class_get_field_from_name && api.field_static_get_value) {
            FieldInfo* f = api.class_get_field_from_name(cls, "pathModExportData");
            if (f) {
                Il2CppString* value = nullptr;
                api.field_static_get_value(f, &value);
                if (value && api.string_chars && api.string_length) {
                    written = utf16ToUtf8(api.string_chars(value), api.string_length(value), out, cap);
                }
            } else {
                LOGE("ModMgr.pathModExportData not found");
            }
        }
    }
    if (thread) ggbh::detach(thread);
    return written;
}

/* ------------------------------------------------------------------ 自研 hook 基建 */

namespace {

Il2CppClass* findClass(const char* assembly, const char* namesp, const char* klass) {
    if (!api.domain_get) return nullptr;
    Il2CppDomain* d = api.domain_get();
    if (!d) return nullptr;
    size_t n = 0;
    const Il2CppAssembly** asms = api.domain_get_assemblies(d, &n);
    for (size_t i = 0; i < n; ++i) {
        const Il2CppImage* img = api.assembly_get_image(asms[i]);
        const char* name = api.image_get_name(img);
        if (!name) continue;
        if (assembly && *assembly && strncmp(name, assembly, strlen(assembly)) != 0) continue;
        Il2CppClass* c = api.class_from_name(img, namesp, klass);
        if (c) return c;
    }
    return nullptr;
}

void* methodAddr(const MethodInfo* m) {
    if (!m) return nullptr;
    if (api.method_get_pointer) return api.method_get_pointer(m);
    return *(void**) m;              // MethodInfo 首字段就是 methodPointer
}

}  // namespace

/** 列出某类的全部方法：name/paramCount@address，用 ';' 分隔。返回写入长度。 */
extern "C" __attribute__((visibility("default")))
int ggbh_dump_methods(const char* assembly, const char* namesp, const char* klass, char* out, int cap) {
    if (!out || cap < 8) return 0;
    out[0] = 0;
    Il2CppThread* t = ggbh::attach();
    int off = 0;
    Il2CppClass* c = findClass(assembly, namesp, klass);
    if (c) {
        void* iter = nullptr;
        int guard = 0;
        while (const MethodInfo* m = api.class_get_methods(c, &iter)) {
            if (++guard > 500) break;
            const char* nm = api.method_get_name(m);
            void* addr = methodAddr(m);
            int pc = api.method_get_param_count ? (int) api.method_get_param_count(m) : -1;
            int w = snprintf(out + off, cap - off, "%s/%d@%p;", nm ? nm : "?", pc, addr);
            if (w <= 0 || off + w >= cap - 1) break;
            off += w;
        }
    } else {
        off = snprintf(out, cap, "CLASS_NOT_FOUND:%s/%s/%s", assembly, namesp, klass);
    }
    (void) t;   // 线程保持 attached，交给调用方统一 detach
    return off;
}

/** 按 类名+方法名 取函数地址（不 hook，只查）。 */
extern "C" __attribute__((visibility("default")))
void* ggbh_find_method(const char* assembly, const char* namesp, const char* klass, const char* method, int paramCount) {
    Il2CppThread* t = ggbh::attach();
    void* addr = nullptr;
    Il2CppClass* c = findClass(assembly, namesp, klass);
    if (c && api.class_get_method_from_name) {
        const MethodInfo* m = api.class_get_method_from_name(c, method, paramCount);
        addr = methodAddr(m);
    }
    (void) t;
    return addr;
}

/** 自己给自己装 hook：目标按 类名+方法名 解析，replace 由托管/Java 侧决定不了，这里只做 demo 级封装。 */
extern "C" __attribute__((visibility("default")))
int ggbh_hook_method(const char* assembly, const char* namesp, const char* klass,
                     const char* method, int paramCount, void* replace, void** origin) {
    void* target = ggbh_find_method(assembly, namesp, klass, method, paramCount);
    if (!target) { LOGE("hook target not found: %s.%s", klass, method); return -1; }
    void* o = ggbh::hook(target, replace, origin);
    LOGI("hook %s.%s @%p -> %p (orig %p)", klass, method, target, replace, o);
    return o ? 0 : -2;
}

/* ------------------------------------------------------------------ JNI 包装 */

extern "C" JNIEXPORT jstring JNICALL
Java_com_ggbh_loader_NativeBridge_dumpMethods(JNIEnv* env, jclass, jstring jasm, jstring jns, jstring jklass) {
    const char* asm_ = jasm ? env->GetStringUTFChars(jasm, nullptr) : "";
    const char* ns   = jns  ? env->GetStringUTFChars(jns, nullptr)  : "";
    const char* k    = jklass ? env->GetStringUTFChars(jklass, nullptr) : "";
    static char buf[32 * 1024];
    int n = ggbh_dump_methods(asm_, ns, k, buf, sizeof buf);
    if (jasm) env->ReleaseStringUTFChars(jasm, asm_);
    if (jns)  env->ReleaseStringUTFChars(jns, ns);
    if (jklass) env->ReleaseStringUTFChars(jklass, k);
    return env->NewStringUTF(n > 0 ? buf : "");
}

extern "C" JNIEXPORT jstring JNICALL
Java_com_ggbh_loader_NativeBridge_readModPath(JNIEnv* env, jclass) {
    char buf[1024];
    int n = ggbh_read_mod_path(buf, sizeof buf);
    return env->NewStringUTF(n > 0 ? buf : "");
}

extern "C" JNIEXPORT jlong JNICALL
Java_com_ggbh_loader_NativeBridge_findMethod(JNIEnv* env, jclass, jstring jasm, jstring jns,
                                             jstring jklass, jstring jmethod, jint pc) {
    const char* asm_ = env->GetStringUTFChars(jasm, nullptr);
    const char* ns   = env->GetStringUTFChars(jns, nullptr);
    const char* k    = env->GetStringUTFChars(jklass, nullptr);
    const char* m    = env->GetStringUTFChars(jmethod, nullptr);
    void* addr = ggbh_find_method(asm_, ns, k, m, pc);
    env->ReleaseStringUTFChars(jasm, asm_);
    env->ReleaseStringUTFChars(jns, ns);
    env->ReleaseStringUTFChars(jklass, k);
    env->ReleaseStringUTFChars(jmethod, m);
    return (jlong) (uintptr_t) addr;
}

/* ------------------------------------------------------------------ 自研 Mod 引导 */



namespace {

struct ProbeCtx { char dummy; };

void* modHookThread(void*) {
    // 绝不主动 dlopen libil2cpp.so —— 提前加载会让 il2cpp 在 Unity 初始化前跑起来，
    // 内部 assert 直接 abort。这里只用 RTLD_NOLOAD 轮询"Unity 是否已经把它加载进来"。
    int waited = 0;
    Il2CppThread* thread = nullptr;
    while (waited < 2400) {                       // 最多 120s
        if (!api.domain_get) {
            if (resolveDefault()) {
                LOGI("mod hook: il2cpp api resolved via RTLD_DEFAULT");
            } else {
                void* h = dlopen("libil2cpp.so", RTLD_NOW | RTLD_NOLOAD);
                if (!h) h = dlopen(libPath, RTLD_NOW | RTLD_NOLOAD);
                if (h) {
                    LOGI("mod hook: libil2cpp handle=%p", h);
                    if (resolve(h)) LOGI("mod hook: il2cpp api resolved via handle");
                    else            LOGE("mod hook: il2cpp api incomplete");
                }
            }
        }
        if (api.domain_get && api.thread_attach) {
            Il2CppDomain* d = api.domain_get();
            if (d) {
                thread = api.thread_attach(d);
                if (thread) break;
            }
        }
        if (waited < 3 || waited % 50 == 0) LOGI("mod hook: waiting il2cpp (%d)", waited);
        usleep(100 * 1000);
        ++waited;
    }
    if (!thread) {
        LOGE("mod hook: il2cpp never became ready (waited=%d)", waited);
        return nullptr;
    }
    LOGI("mod hook: il2cpp domain ready (%d x 50ms)", waited);

    static char buf[64 * 1024];
    const char* classes[] = {"ModMgr", "ModImportTool", "ConfMgr", "ModExcelMgr", "ModInfo", "ModData"};
    for (const char* cls : classes) {
        int n = ggbh_dump_methods("Assembly-CSharp", "", cls, buf, sizeof buf);
        if (n > 0) LOGI("class %s -> %.*s", cls, n, buf);
        else       LOGI("class %s -> (not found)", cls);
    }
    LOGI("mod hook: probe done");
    if (thread) ggbh::detach(thread);
    return nullptr;
}

}  // namespace

extern "C" JNIEXPORT jint JNICALL
Java_com_ggbh_loader_NativeBridge_startModHook(JNIEnv* env, jclass, jstring jdir) {
    if (jdir) {
        const char* dir = env->GetStringUTFChars(jdir, nullptr);
        snprintf(libPath, sizeof libPath, "%s/libil2cpp.so", dir);
        env->ReleaseStringUTFChars(jdir, dir);
    }
    LOGI("mod hook: target %s", libPath);
    pthread_t th;
    int rc = pthread_create(&th, nullptr, modHookThread, nullptr);
    if (rc != 0) { LOGE("mod hook thread failed rc=%d", rc); return -1; }
    pthread_detach(th);
    LOGI("mod hook thread started");
    return 0;
}

/* ------------------------------------------------------------------ 自研 Mod 装配 */

extern "C" __attribute__((visibility("default")))
int ggbh_set_mod_root(const char* path) {
    if (!api.class_from_name || !path) return -1;
    Il2CppThread* t = ggbh::attach();
    int rc = -2;
    Il2CppClass* c = findClass("Assembly-CSharp", "", "ModMgr");
    if (c) {
        FieldInfo* f = api.class_get_field_from_name(c, "pathModExportData");
        if (f) {
            Il2CppString* s = api.string_new(path);
            api.field_static_set_value(f, s);
            void* back = nullptr;
            api.field_static_get_value(f, &back);
            if (back && api.string_chars) {
                const uint16_t* u = api.string_chars((Il2CppString*) back);
                char out[512]; int i = 0;
                for (; u && u[i] && i < 500; ++i) out[i] = (char) u[i];
                out[i] = 0;
                LOGI("pathModExportData set -> %s", out);
            } else {
                LOGI("pathModExportData set (unreadable)");
            }
            rc = 0;
        } else LOGE("field pathModExportData not found");
    } else LOGE("class ModMgr not found");
    if (t) ggbh::detach(t);
    return rc;
}

extern "C" __attribute__((visibility("default")))
int ggbh_load_all_mods() {
    Il2CppThread* t = ggbh::attach();
    int rc = -2;
    Il2CppClass* c = findClass("Assembly-CSharp", "", "ModMgr");
    if (c) {
        const MethodInfo* m = api.class_get_method_from_name(c, "LoadAllMod", 0);
        if (m) {
            void* exc = nullptr;
            api.runtime_invoke(m, nullptr, nullptr, (Il2CppException**) &exc);
            if (exc) { LOGE("LoadAllMod threw"); rc = -3; }
            else rc = 0;
        } else LOGE("ModMgr.LoadAllMod not found");
    }
    if (t) ggbh::detach(t);
    return rc;
}

extern "C" __attribute__((visibility("default")))
int ggbh_loaded_mod_count() {
    Il2CppThread* t = ggbh::attach();
    int n = -1;
    Il2CppClass* c = findClass("Assembly-CSharp", "", "ModMgr");
    if (c) {
        const MethodInfo* m = api.class_get_method_from_name(c, "get_loadedModCount", 0);
        if (m) {
            void* exc = nullptr;
            Il2CppObject* r = api.runtime_invoke(m, nullptr, nullptr, (Il2CppException**) &exc);
            if (r && !exc) n = *(int*) api.object_unbox(r);
        }
    }
    if (t) ggbh::detach(t);
    return n;
}

/* JNI 门面 */
extern "C" JNIEXPORT jint JNICALL
Java_com_ggbh_loader_NativeBridge_setModRoot(JNIEnv* env, jclass, jstring jpath) {
    const char* p = env->GetStringUTFChars(jpath, nullptr);
    int rc = ggbh_set_mod_root(p);
    env->ReleaseStringUTFChars(jpath, p);
    return rc;
}

extern "C" JNIEXPORT jint JNICALL
Java_com_ggbh_loader_NativeBridge_loadAllMods(JNIEnv*, jclass) { return ggbh_load_all_mods(); }

extern "C" JNIEXPORT jint JNICALL
Java_com_ggbh_loader_NativeBridge_loadedModCount(JNIEnv*, jclass) { return ggbh_loaded_mod_count(); }

/* ------------------------------------------------------------------ 引擎线程上的装配 */

namespace {

char g_modRoot[512] = {0};
int  (*g_orig_il2cpp_init)(const char*) = nullptr;

/** 在 UnityMain 线程上执行（il2cpp_init 已经被调完，运行时完全就绪）。 */
void installModSupportOnEngineThread() {
    void* h = dlopen("libil2cpp.so", RTLD_NOW | RTLD_NOLOAD);
    if (h && !api.domain_get) {
        if (resolve(h)) LOGI("engine thread: il2cpp api resolved");
    }
    LOGI("engine thread: installing mod support, root=%s", g_modRoot);

    Il2CppClass* c = findClass("Assembly-CSharp", "", "ModMgr");
    if (!c) { LOGE("engine thread: ModMgr not found"); return; }

    FieldInfo* f = api.class_get_field_from_name(c, "pathModExportData");
    if (!f) { LOGE("engine thread: pathModExportData not found"); return; }

    void* s = api.string_new(g_modRoot);
    api.field_static_set_value(f, s);

    void* back = nullptr;
    api.field_static_get_value(f, &back);
    if (back && api.string_chars) {
        const uint16_t* u = api.string_chars((Il2CppString*) back);
        char out[512]; int i = 0;
        for (; u && u[i] && i < 500; ++i) out[i] = (char) u[i];
        out[i] = 0;
        LOGI("engine thread: pathModExportData = %s", out);
    }
}

int my_il2cpp_init(const char* domain) {
    int r = g_orig_il2cpp_init ? g_orig_il2cpp_init(domain) : 0;
    LOGI("il2cpp_init observed (domain=%s) -> installing on engine thread", domain ? domain : "?");
    installModSupportOnEngineThread();
    return r;
}

}  // namespace

extern "C" __attribute__((visibility("default")))
int ggbh_install_init_hook(const char* modRoot) {
    if (modRoot) {
        strncpy(g_modRoot, modRoot, sizeof g_modRoot - 1);
        g_modRoot[sizeof g_modRoot - 1] = 0;
    }
    void* p = dlsym(RTLD_DEFAULT, "il2cpp_init");
    if (!p) { LOGE("il2cpp_init not resolvable (libil2cpp not loaded yet?)"); return -1; }
    void* orig = nullptr;
    if (!ggbh::hook(p, (void*) my_il2cpp_init, &orig)) { LOGE("hook il2cpp_init failed"); return -2; }
    g_orig_il2cpp_init = (int (*)(const char*)) orig;
    LOGI("il2cpp_init hooked @%p (orig %p), modRoot=%s", p, orig, g_modRoot);
    return 0;
}

extern "C" JNIEXPORT jint JNICALL
Java_com_ggbh_loader_NativeBridge_installInitHook(JNIEnv* env, jclass, jstring jroot) {
    const char* r = env->GetStringUTFChars(jroot, nullptr);
    int rc = ggbh_install_init_hook(r);
    env->ReleaseStringUTFChars(jroot, r);
    return rc;
}

/* ------------------------------------------------------------------ 用 getter hook 接管 mod 路径 */

static bool s_pathHooked = false;
static bool s_initHooked = false;
static bool s_loadAllHooked = false;

static void evidence(const char* tag) {
    __android_log_print(ANDROID_LOG_INFO, "GGBHEV", "%s", tag);
    FILE* f = fopen("/storage/emulated/0/Android/data/com.ggbh.loader/files/hook.log", "a");
    if (f) { fprintf(f, "%s\n", tag); fflush(f); fclose(f); }
}



namespace {

Il2CppString* g_modRootString = nullptr;

/** 替换 ModMgr.get_pathModExportData()：任何时候游戏读这个属性都拿到我们的目录。 */
Il2CppString* my_getPathModExportData() {
    evidence("get_pathModExportData CALLED");
    if (!g_modRootString) g_modRootString = api.string_new(g_modRoot);
    return g_modRootString;
}

}  // namespace

/** 在 il2cpp 已就绪的任意线程上调用（02:20 实测 probe 线程可以 findClass）。 */
extern "C" __attribute__((visibility("default")))
int ggbh_install_path_hook(const char* modRoot) {
    if (s_pathHooked) return 0;
    evidence("install_path_hook enter");
    if (modRoot) {
        strncpy(g_modRoot, modRoot, sizeof g_modRoot - 1);
        g_modRoot[sizeof g_modRoot - 1] = 0;
    }
    // 先把 il2cpp api 表建起来（preload 只 dlopen，没 dlsym）
    if (!api.domain_get) {
        if (resolveDefault()) {
            LOGI("path hook: api resolved via RTLD_DEFAULT");
        } else {
            void* h = dlopen("libil2cpp.so", RTLD_NOW | RTLD_NOLOAD);
            if (!h) h = dlopen(libPath, RTLD_NOW | RTLD_NOLOAD);
            if (h && resolve(h)) LOGI("path hook: api resolved via handle");
            else { LOGE("path hook: cannot resolve il2cpp api"); return -1; }
        }
    }

    Il2CppThread* t = ggbh::attach();
    if (!t) { LOGE("path hook: attach failed (domain=%p)", (void*) api.domain_get()); return -1; }

    int rc = -2;
    Il2CppClass* c = findClass("Assembly-CSharp", "", "ModMgr");
    if (!c) { LOGE("path hook: ModMgr not found"); ggbh::detach(t); return -3; }

    const MethodInfo* m = api.class_get_method_from_name(c, "get_pathModExportData", 0);
    if (!m) { LOGE("path hook: getter not found"); ggbh::detach(t); return -4; }

    void* target = methodAddr(m);
    void* orig = nullptr;
    if (target && ggbh::hook(target, (void*) my_getPathModExportData, &orig)) {
        LOGI("path hook installed: %p -> %p (root=%s)", target, my_getPathModExportData, g_modRoot);
        evidence("path hook installed");
        s_pathHooked = true;
        rc = 0;
    } else {
        LOGE("path hook: hook failed target=%p", target);
    }
    ggbh::detach(t);
    return rc;
}

extern "C" JNIEXPORT jint JNICALL
Java_com_ggbh_loader_NativeBridge_installPathHook(JNIEnv* env, jclass, jstring jroot) {
    const char* r = env->GetStringUTFChars(jroot, nullptr);
    int rc = ggbh_install_path_hook(r);
    env->ReleaseStringUTFChars(jroot, r);
    return rc;
}

/* ------------------------------------------------------------------ 观察 Mod 加载结果 */

namespace {

InstanceVoidMethod g_orig_loadAllMod = nullptr;

void my_loadAllMod(Il2CppObject* self, const MethodInfo* method) {
    evidence("LoadAllMod CALLED");
    if (g_orig_loadAllMod) g_orig_loadAllMod(self, method);
    Il2CppClass* c = findClass("Assembly-CSharp", "", "ModMgr");
    if (!c) { LOGE("LoadAllMod: ModMgr gone"); return; }
    const MethodInfo* m = api.class_get_method_from_name(c, "get_loadedModCount", 0);
    if (!m) return;
    void* exc = nullptr;
    Il2CppObject* r = api.runtime_invoke(m, self, nullptr, (Il2CppException**) &exc);
    if (r && !exc) {
        char message[96];
        int count = *(int*) api.object_unbox(r);
        g_loadedModCount.store(count, std::memory_order_release);
        snprintf(message, sizeof message, "LoadAllMod done, loadedModCount=%d", count);
        evidence(message);
    } else evidence("LoadAllMod done, count unreadable");
}

}  // namespace

extern "C" __attribute__((visibility("default")))
int ggbh_hook_load_all() {
    if (s_loadAllHooked) return 0;
    Il2CppClass* c = findClass("Assembly-CSharp", "", "ModMgr");
    if (!c) return -1;
    const MethodInfo* m = api.class_get_method_from_name(c, "LoadAllMod", 0);
    if (!m) return -2;
    void* target = methodAddr(m);
    if (!target) return -3;
    void* orig = nullptr;
    if (!ggbh::hook(target, (void*) my_loadAllMod, &orig)) return -4;
    g_orig_loadAllMod = (InstanceVoidMethod) orig;
    s_loadAllHooked = true;
    LOGI("LoadAllMod hooked @%p", target);
    evidence("LoadAllMod hooked");
    return 0;
}

extern "C" JNIEXPORT jint JNICALL
Java_com_ggbh_loader_NativeBridge_hookLoadAll(JNIEnv*, jclass) { return ggbh_hook_load_all(); }

/* ------------------------------------------------------------------ 在引擎线程写字段 */

namespace {

void* g_orig_modInit = nullptr;

/**
 * C# 里 `ModMgr.pathModExportData` 大概率被内联成字段访问，不经过 getter，
 * 所以 hook getter 不生效。改成 hook ModMgr.Init —— 它在引擎线程、
 * 而且在读路径之前调用（原版日志：ModMgr.Init captured -> ... -> LoadAllMod entered）。
 */
/* 原版 hook 表里的 "ModMgr original ready callback"（<Init>b__0）。
   原版日志：Registered original-engine configuration boundary callback; generation=1
   紧接着才是 ConfMgr.Init entered -> Original ModMgr.LoadAllMod entered。
   也就是说 ConfMgr.Init 要在这个"配置边界回调"里调，不能在 Init 的栈上。 */
/* 游戏在 Init/ConfMgr 阶段直接读字段而不是 getter；必须在原配置回调之前预置。 */
void presetModRootField() {
    if (!g_modRoot[0]) return;
    Il2CppClass* mgr = findClass("Assembly-CSharp", "", "ModMgr");
    if (!mgr) { evidence("preset: ModMgr missing"); return; }
    FieldInfo* f = api.class_get_field_from_name(mgr, "pathModExportData");
    if (!f) f = api.class_get_field_from_name(mgr, "<pathModExportData>k__BackingField");
    if (!f) { evidence("preset: field missing"); return; }
    /* 字段存父目录（.../files），游戏 getter 自己拼 /ModExportData */
    std::string root(g_modRoot);
    size_t slash = root.rfind('/');
    std::string parent = (slash == std::string::npos) ? root : root.substr(0, slash);
    api.field_static_set_value(f, api.string_new(parent.c_str()));
    evidence("pathModExportData preset on engine thread");
}

void my_confInitProbe(Il2CppObject* self, const MethodInfo* method) {
    presetModRootField();
    evidence("ConfMgr.Init entered (game's own call)");
    if (g_confInitOrig) g_confInitOrig(self, method);
    evidence("ConfMgr.Init returned");
    // Mobile builds do not naturally enter the PC Mod loader. Resolve the live
    // manager instead of treating instance methods as static (null this).
    static bool modsRequested = false;
    if (modsRequested) return;
    modsRequested = true;
    Il2CppClass* globals = findClass("Assembly-CSharp", "", "g");
    Il2CppClass* mgr = findClass("Assembly-CSharp", "", "ModMgr");
    const MethodInfo* getMod = globals ? api.class_get_method_from_name(globals, "get_mod", 0) : nullptr;
    const MethodInfo* load = mgr ? api.class_get_method_from_name(mgr, "LoadAllMod", 0) : nullptr;
    Il2CppException* error = nullptr;
    Il2CppObject* instance = getMod ? api.runtime_invoke(getMod, nullptr, nullptr, &error) : nullptr;
    if (!instance || error || !load) {
        evidence("configuration complete: ModMgr instance or loader missing");
        return;
    }
    evidence("configuration complete: loading mods on engine thread");
    api.runtime_invoke(load, instance, nullptr, &error);
    evidence(error ? "configuration complete: mod loader threw" : "configuration complete: mod loader returned");
    g_configurationReady.store(!error, std::memory_order_release);
}

void my_readyCallback(Il2CppObject* self, const MethodInfo* method) {
    // This instance closure invokes its captured Action; preserving it resumes startup
    // on the engine's own thread. Il2CppInterop is not a thread dispatcher.
    evidence("<Init>b__0 CALLED (configuration boundary)");
    presetModRootField();
    if (__sync_bool_compare_and_swap(&g_clrStarted, 0, 1)) {
        evidence("Starting private development managed runtime");
        clrHost::start(g_runtimeRoot, g_bridgeDll, g_modRoot);
    }
    if (g_readyCallbackOrig) {
        evidence("Continuing original configuration callback");
        g_readyCallbackOrig(self, method);
        evidence("Original configuration callback returned");
    } else evidence("ERROR: original configuration callback missing");
}

/* 原版 0x53398：只捕获 + 打日志 + 尾调原函数。Init 返回后再主动触发一次加载并读回数量。 */
void my_modInit(Il2CppObject* self, Il2CppObject* callback, const MethodInfo* method) {
    evidence("ModMgr.Init captured; waiting for original DLC configuration callback");
    if (g_orig_modInit) ((void (*)(Il2CppObject*, Il2CppObject*, const MethodInfo*)) g_orig_modInit)(self, callback, method);
    evidence("ModMgr.Init returned");
}

}  // namespace

extern "C" __attribute__((visibility("default")))
int ggbh_hook_mod_init() {
    if (s_initHooked) return 0;
    Il2CppClass* c = findClass("Assembly-CSharp", "", "ModMgr");
    if (!c) return -1;
    const MethodInfo* m = api.class_get_method_from_name(c, "Init", 1);
    if (!m) return -2;
    void* target = methodAddr(m);
    if (!target) return -3;
    void* orig = nullptr;
    if (!ggbh::hook(target, (void*) my_modInit, &orig)) return -4;
    g_orig_modInit = orig;
    s_initHooked = true;
    LOGI("ModMgr.Init hooked @%p", target);
    evidence("ModMgr.Init hooked");
    return 0;
}

extern "C" JNIEXPORT jint JNICALL
Java_com_ggbh_loader_NativeBridge_hookModInit(JNIEnv*, jclass) { return ggbh_hook_mod_init(); }

/* ------------------------------------------------------------------
 * 照原版：observer 线程 dlopen libil2cpp → dlsym → hook il2cpp_runtime_invoke，
 * 在"第一次 runtime_invoke"时装全部方法钩子。
 * 原版证据：nativeBootstrap -> pthread_create(0x4e118)；0x4e118 里
 *   dlopen("libil2cpp.so",6) 失败 usleep(1000) 重试
 *   dlsym 全表
 *   DobbyHook(il2cpp_runtime_invoke, 0x4eafc, &orig)
 *   0x4eafc 首次进入时装 ModMgr/ModImportTool/ConfMgr 的那些钩子
 * ------------------------------------------------------------------ */

namespace {

typedef Il2CppObject* (*runtime_invoke_fn)(const MethodInfo*, void*, void**, Il2CppException**);

runtime_invoke_fn g_origRuntimeInvoke = nullptr;
volatile int      g_hooksInstalled = 0;
char              g_modRootPath[512] = {0};

/* getter 的替换体：直接返回我们的 ModExportData 目录（原版返回 root+"/ModExportData"） */
Il2CppString* repl_pathModExportData() {
    evidence("get_pathModExportData CALLED");
    if (!g_modRootString) g_modRootString = api.string_new(g_modRootPath);
    return g_modRootString;
}

InstanceVoidMethod g_originalUpdate = nullptr;
void engineUpdate(Il2CppObject* self, const MethodInfo* method) {
    if (g_originalUpdate) g_originalUpdate(self, method);
    if (!g_configurationReady.load(std::memory_order_acquire)) return;
    auto callback = g_managedEngineCallback.exchange(nullptr, std::memory_order_acq_rel);
    if (callback) {
        evidence("engine pump: managed callback enter");
        int result = callback();
        char message[96];
        snprintf(message, sizeof message, "engine pump: managed callback returned %d", result);
        evidence(message);
    }
}

/* 一次性装好所有方法钩子（此时线程就是引擎线程，findClass / hook 都安全） */
void installAllHooks() {
    evidence("installAllHooks enter");
    Il2CppClass* mgr = findClass("Assembly-CSharp", "", "ModMgr");
    if (!mgr) { evidence("ModMgr not found"); return; }

    struct Item { const char* name; int argc; void* repl; void** orig; const char* label; };

    /* getter 一定要装：游戏读 pathModExportData 时返回我们的目录 */
    const MethodInfo* getter = api.class_get_method_from_name(mgr, "get_pathModExportData", 0);
    if (getter) {
        void* target = methodAddr(getter);
        void* orig = nullptr;
        if (target && ggbh::hook(target, (void*) repl_pathModExportData, &orig)) {
            evidence("hook ModMgr.pathModExportData = 0");
        } else evidence("hook ModMgr.pathModExportData FAILED");
    } else evidence("getter not found");

    // C# 把 lambda 放在嵌套类 ModMgr/<>c 里，<Init>b__0 在那一层
    {
        void* it = nullptr;
        int guard = 0;
        while (const Il2CppClass* n = api.class_get_nested_types ? api.class_get_nested_types(mgr, &it) : nullptr) {
            if (++guard > 20) break;
            const char* nm = api.class_get_name(n);
            char buf[160];
            snprintf(buf, sizeof buf, "nested: %s", nm ? nm : "?");
            evidence(buf);
            if (nm && strstr(nm, "<>c")) {
                const MethodInfo* ready = api.class_get_method_from_name((Il2CppClass*) n, "<Init>b__0", 0);
                if (ready) {
                    void* target = methodAddr(ready);
                    void* orig = nullptr;
                    if (target && ggbh::hook(target, (void*) my_readyCallback, &orig)) {
                        g_readyCallbackOrig = (InstanceVoidMethod) orig;
                        evidence("hook ModMgr original ready callback = 0");
                    } else evidence("hook ready callback FAILED");
                } else evidence("<Init>b__0 missing in lambda class");
            }
        }
    }

    const MethodInfo* init = api.class_get_method_from_name(mgr, "Init", 1);
    if (init) {
        void* target = methodAddr(init);
        void* orig = nullptr;
        if (target && ggbh::hook(target, (void*) my_modInit, &orig)) {
            g_orig_modInit = orig;
            evidence("hook ModMgr.Init = 0");
        } else evidence("hook ModMgr.Init FAILED");
    }

    Il2CppClass* conf = findClass("Assembly-CSharp", "", "ConfMgr");
    const MethodInfo* confInit = conf ? api.class_get_method_from_name(conf, "Init", 0) : nullptr;
    void* confTarget = methodAddr(confInit);
    void* confOrig = nullptr;
    if (confTarget && ggbh::hook(confTarget, (void*) my_confInitProbe, &confOrig)) {
        g_confInitOrig = (InstanceVoidMethod) confOrig;
        evidence("hook ConfMgr.Init diagnostics = 0");
    } else evidence("hook ConfMgr.Init diagnostics FAILED");

    Il2CppClass* globals = findClass("Assembly-CSharp", "", "g");
    const MethodInfo* update = globals ? api.class_get_method_from_name(globals, "Update", 0) : nullptr;
    void* updateTarget = methodAddr(update);
    void* updateOriginal = nullptr;
    if (updateTarget && ggbh::hook(updateTarget, (void*) engineUpdate, &updateOriginal)) {
        g_originalUpdate = (InstanceVoidMethod) updateOriginal;
        evidence("hook g.Update engine pump = 0");
    } else evidence("hook g.Update engine pump FAILED");

    if (ggbh_hook_load_all() == 0) evidence("hook ModMgr.LoadAllMod = 0");
    else evidence("hook ModMgr.LoadAllMod FAILED");

    evidence("installAllHooks done");
}

/* runtime_invoke 的替换体：第一次进来时装钩子，然后原样透传 */
Il2CppObject* repl_runtime_invoke(const MethodInfo* mi, void* obj, void** args, Il2CppException** exc) {
    if (!g_hooksInstalled) {
        __sync_lock_test_and_set(&g_hooksInstalled, 1);
        installAllHooks();
    }
    return g_origRuntimeInvoke(mi, obj, args, exc);
}

void* observerThread(void*) {
    evidence("observer thread start");
    void* h = nullptr;
    int loops = 0;
    while (!h && loops < 60000) {          // 60s 上限，1ms 间隔（原版就是 usleep(1000)）
        h = dlopen(libPath, RTLD_NOW);
        if (!h) { usleep(1000); ++loops; }
    }
    if (!h) { evidence("libil2cpp never loadable"); return nullptr; }
    evidence("libil2cpp loaded by observer");

    if (!resolve(h)) {
        evidence("il2cpp api incomplete");
        return nullptr;
    }
    evidence("il2cpp api resolved");

    void* orig = nullptr;
    if (ggbh::hook((void*) api.runtime_invoke, (void*) repl_runtime_invoke, &orig)) {
        g_origRuntimeInvoke = (runtime_invoke_fn) orig;
        evidence("hook il2cpp_runtime_invoke = 0");
    } else {
        evidence("hook il2cpp_runtime_invoke FAILED");
    }
    return nullptr;
}

}  // namespace

extern "C" __attribute__((visibility("default")))
int ggbh_start_mod_support(const char* libDir, const char* modRoot) {
    if (libDir) {
        snprintf(libPath, sizeof libPath, "%s/libil2cpp.so", libDir);
    }
    if (modRoot) {
        strncpy(g_modRoot, modRoot, sizeof g_modRoot - 1);
        strncpy(g_modRootPath, modRoot, sizeof g_modRootPath - 1);
    }
    /* Java 已经传了真实路径就不要再推导 */
    if (g_runtimeRoot.empty()) {
        std::string root(modRoot ? modRoot : "");
        size_t slash = root.rfind('/');                 // .../files/ModExportData
        if (slash != std::string::npos) {
            std::string files = root.substr(0, slash);  // .../files
            g_runtimeRoot = files + "/modbridge/runtime";
            g_bridgeDll   = g_runtimeRoot + "/BridgeRuntime.dll";
            LOGI("clr paths: root=%s dll=%s", g_runtimeRoot.c_str(), g_bridgeDll.c_str());
        }
    }
    mkdir(g_modRootPath, 0700);            // 原版在 nativeBootstrap 里就 mkdir(root+"/ModExportData")
    setenv("GGBH_MOD_ROOT", g_modRootPath, 1);
    setenv("GGBH_RUNTIME_ROOT", g_runtimeRoot.c_str(), 1);
    setenv("GGBH_IL2CPP_PATH", libPath, 1);
    evidence("start_mod_support");

    /* 原版 nativeBootstrap 阶段就 dlopen 了 libcoreclr；必须同样早做，
       否则会和 Unity 主线程抢 linker 锁，卡在"健康游戏忠告"画面。 */
    if (!g_runtimeRoot.empty()) {
        clrHost::preload(g_runtimeRoot);
        evidence("mono preloaded in nativeBootstrap phase");
    }

    pthread_t th;
    if (pthread_create(&th, nullptr, observerThread, nullptr) != 0) {
        evidence("observer thread create FAILED");
        return -1;
    }
    pthread_detach(th);
    return 0;
}

extern "C" JNIEXPORT jint JNICALL
Java_com_ggbh_loader_NativeBridge_startModSupport(JNIEnv* env, jclass, jstring jlib, jstring jroot,
                                                 jstring jrt, jstring jdll) {
    const char* lib = env->GetStringUTFChars(jlib, nullptr);
    const char* root = env->GetStringUTFChars(jroot, nullptr);
    const char* rt = jrt ? env->GetStringUTFChars(jrt, nullptr) : nullptr;
    const char* dll = jdll ? env->GetStringUTFChars(jdll, nullptr) : nullptr;
    if (rt) g_runtimeRoot = rt;
    if (dll) g_bridgeDll = dll;
    int rc = ggbh_start_mod_support(lib, root);
    env->ReleaseStringUTFChars(jlib, lib);
    env->ReleaseStringUTFChars(jroot, root);
    if (rt) env->ReleaseStringUTFChars(jrt, rt);
    if (dll) env->ReleaseStringUTFChars(jdll, dll);
    return rc;
}

extern "C" __attribute__((visibility("default")))
void ggbh_register_engine_callback(ManagedEngineCallback callback) {
    g_managedEngineCallback.store(callback, std::memory_order_release);
    evidence("managed engine callback registered");
}
extern "C" __attribute__((visibility("default")))
int ggbh_loaded_mod_count_cached() { return g_loadedModCount.load(std::memory_order_acquire); }
extern "C" __attribute__((visibility("default")))
uint8_t ggbh_engine_ready() { return api.domain_get && api.domain_get() ? 1 : 0; }

/* ------------------------------------------------------------------ 托管侧调用入口 */

extern "C" __attribute__((visibility("default")))
int ggbh_conf_init() {
    evidence("conf_init: enter");
    Il2CppThread* t = ggbh::attach();
    evidence(t ? "conf_init: attached" : "conf_init: attach failed");
    if (!t) return -1;
    Il2CppClass* c = findClass("Assembly-CSharp", "", "ConfMgr");
    evidence(c ? "conf_init: ConfMgr found" : "conf_init: ConfMgr missing");
    if (!c) { ggbh::detach(t); return -2; }
    const MethodInfo* m = api.class_get_method_from_name(c, "Init", 0);
    evidence(m ? "conf_init: Init found, invoking" : "conf_init: ConfMgr.Init missing");
    if (!m) { ggbh::detach(t); return -3; }
    void* e = nullptr;
    api.runtime_invoke(m, nullptr, nullptr, (Il2CppException**) &e);
    evidence(e ? "conf_init: ConfMgr.Init threw" : "conf_init: ConfMgr.Init returned");
    ggbh::detach(t);
    return e ? -4 : 0;
}

extern "C" JNIEXPORT jint JNICALL
Java_com_ggbh_loader_NativeBridge_confInit(JNIEnv*, jclass) { return ggbh_conf_init(); }
