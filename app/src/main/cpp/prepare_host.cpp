#include <jni.h>
#include <android/log.h>
#include <dirent.h>
#include <dlfcn.h>
#include <sys/stat.h>

#include <unistd.h>

#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <string>
#include <vector>

#define LOG_TAG "GGBHPrepare"
#define LOGI(...) __android_log_print(ANDROID_LOG_INFO, LOG_TAG, __VA_ARGS__)
#define LOGE(...) __android_log_print(ANDROID_LOG_ERROR, LOG_TAG, __VA_ARGS__)

namespace {

struct hostfxr_initialize_parameters {
    size_t size;
    const char* host_path;
    const char* dotnet_root;
};

typedef int (*fn_initialize_for_runtime_config)(const char*, const hostfxr_initialize_parameters*, void**);
typedef int (*fn_get_runtime_delegate)(void*, int, void**);
typedef int (*fn_close)(void*);
typedef int (*fn_load_asm)(const char*, const char*, const char*, const char*, void*, void**);
typedef void (*fn_set_error_writer)(void (*)(const char*));

void HostfxrError(const char* message) { LOGE("hostfxr: %s", message); }

std::string FindHostfxr(const std::string& runtimeDir) {
    std::string base = runtimeDir + "/dotnet/host/fxr";
    DIR* dir = opendir(base.c_str());
    if (!dir) return "";
    std::string found;
    while (dirent* entry = readdir(dir)) {
        if (entry->d_name[0] == '.') continue;
        std::string candidate = base + "/" + entry->d_name + "/libhostfxr.so";
        struct stat st {};
        if (stat(candidate.c_str(), &st) == 0 && S_ISREG(st.st_mode)) { found = candidate; break; }
    }
    closedir(dir);
    return found;
}

}  // namespace

extern "C" JNIEXPORT jint JNICALL
Java_com_ggbh_loader_NativeBridge_nativeConvert(JNIEnv* env, jclass, jstring jRuntimeDir, jbyteArray jJson) {
    if (!jRuntimeDir || !jJson) return -1;
    const char* rootChars = env->GetStringUTFChars(jRuntimeDir, nullptr);
    if (!rootChars) return -1;
    std::string runtimeDir(rootChars);
    env->ReleaseStringUTFChars(jRuntimeDir, rootChars);

    const jsize length = env->GetArrayLength(jJson);
    std::vector<unsigned char> payload(static_cast<size_t>(length));
    env->GetByteArrayRegion(jJson, 0, length, reinterpret_cast<jbyte*>(payload.data()));

    std::string fxrPath = FindHostfxr(runtimeDir);
    if (fxrPath.empty()) { LOGE("libhostfxr.so not found under %s", runtimeDir.c_str()); return -2; }

    std::string dotnetRoot = runtimeDir + "/dotnet";
    std::string config = runtimeDir + "/BundlePrep.runtimeconfig.json";
    std::string assembly = runtimeDir + "/BundlePrep.dll";
    if (access(config.c_str(), R_OK) != 0) { LOGE("missing %s", config.c_str()); return -3; }
    if (access(assembly.c_str(), R_OK) != 0) { LOGE("missing %s", assembly.c_str()); return -4; }

    setenv("DOTNET_ROOT", dotnetRoot.c_str(), 1);
    setenv("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT", "1", 1);

    void* handle = dlopen(fxrPath.c_str(), RTLD_NOW | RTLD_GLOBAL);
    if (!handle) { LOGE("dlopen hostfxr failed: %s", dlerror()); return -5; }

    auto initialize = reinterpret_cast<fn_initialize_for_runtime_config>(dlsym(handle, "hostfxr_initialize_for_runtime_config"));
    auto getDelegate = reinterpret_cast<fn_get_runtime_delegate>(dlsym(handle, "hostfxr_get_runtime_delegate"));
    auto closeFxr = reinterpret_cast<fn_close>(dlsym(handle, "hostfxr_close"));
    if (!initialize || !getDelegate || !closeFxr) { LOGE("hostfxr api missing"); return -6; }
    auto setErrorWriter = reinterpret_cast<fn_set_error_writer>(dlsym(handle, "hostfxr_set_error_writer"));
    if (setErrorWriter) setErrorWriter(HostfxrError);

    hostfxr_initialize_parameters params{};
    params.size = sizeof(params);
    params.host_path = nullptr;
    params.dotnet_root = dotnetRoot.c_str();

    void* context = nullptr;
    int rc = initialize(config.c_str(), &params, &context);
    // 0=Success, 1=Success_HostAlreadyInitialized, 2=Success_DifferentRuntimeProperties
    if ((rc != 0 && rc != 1 && rc != 2) || !context) { LOGE("initialize_for_runtime_config rc=%d (0x%08x)", rc, (unsigned)rc); return -7; }

    void* loadAssembly = nullptr;
    rc = getDelegate(context, 5, &loadAssembly);
    closeFxr(context);
    if (rc != 0 || !loadAssembly) { LOGE("get_runtime_delegate rc=%d", rc); return -8; }

    void* entry = nullptr;
    rc = reinterpret_cast<fn_load_asm>(loadAssembly)(
            assembly.c_str(), "GGBH.BundlePrep.BundlePreparation, BundlePrep", "ConvertBundle",
            reinterpret_cast<const char*>(static_cast<intptr_t>(-1)), nullptr, &entry);
    if (rc != 0 || !entry) { LOGE("load_assembly_and_get_function_pointer rc=%d", rc); return -9; }

    int result = reinterpret_cast<int (*)(void*, int)>(entry)(payload.data(), length);
    LOGI("ConvertBundle returned %d", result);
    return result;
}
