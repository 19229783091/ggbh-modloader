#include "signal_chain.h"

#include <signal.h>
#include <string.h>
#include <android/log.h>

#define TAG "GGBHLoader"
#define LOGE(...) __android_log_print(ANDROID_LOG_ERROR, TAG, __VA_ARGS__)

namespace {
const int kSignals[] = {SIGSEGV, SIGILL, SIGTRAP, SIGBUS, SIGFPE, SIGABRT};
constexpr int N = sizeof(kSignals) / sizeof(kSignals[0]);

struct sigaction gBefore[N];
struct sigaction gClr[N];
bool gInstalled = false;

void forward(int idx, int sig, siginfo_t* info, void* uc) {
    const struct sigaction& prev = gBefore[idx];
    if (prev.sa_flags & SA_SIGINFO) { prev.sa_sigaction(sig, info, uc); return; }
    if (prev.sa_handler == SIG_DFL || prev.sa_handler == SIG_IGN) { signal(sig, prev.sa_handler); return; }
    prev.sa_handler(sig);
}

template <int IDX>
void handler(int sig, siginfo_t* info, void* uc) {
    // CLR 会自己装 handler 处理 null-check / GC 写屏障的故障页；
    // 这里先试 CLR 的，若它直接返回（未处理）再交给原来的（Unity/ART）。
    const struct sigaction& clr = gClr[IDX];
    if ((clr.sa_flags & SA_SIGINFO) && clr.sa_sigaction) clr.sa_sigaction(sig, info, uc);
    forward(IDX, sig, info, uc);
}

struct Installer {
    template <int I> static void one() {
        struct sigaction sa;
        memset(&sa, 0, sizeof sa);
        sa.sa_sigaction = &handler<I>;
        sa.sa_flags = SA_SIGINFO | SA_ONSTACK;
        sigemptyset(&sa.sa_mask);
        sigaction(kSignals[I], &sa, &gClr[I]);
    }
    static void all() { one<0>(); one<1>(); one<2>(); one<3>(); one<4>(); one<5>(); }
};
}  // namespace

void signalChain::beforeClr() {
    for (int i = 0; i < N; ++i) sigaction(kSignals[i], nullptr, &gBefore[i]);
}

void signalChain::afterClr() {
    Installer::all();
    gInstalled = true;
    for (int i = 0; i < N; ++i) {
        if (gClr[i].sa_sigaction == nullptr) LOGE("no handler captured for signal %d", kSignals[i]);
    }
}
