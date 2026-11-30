#pragma once
#include <string>

namespace clrHost {
/**
 * 照原版序列启动托管运行时（hostfxr 三段式 + mono profiler/checker）。
 * 内部起独立 pthread，不阻塞调用方。
 */
void preload(const std::string& runtimeRoot);
void start(const std::string& runtimeRoot, const std::string& bridgeDll, const std::string& modRoot);
}
