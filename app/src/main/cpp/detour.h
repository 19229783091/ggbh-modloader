#pragma once
#include <cstdint>

namespace ggbh {
/** 内联 hook：成功返回目标原地址（写进 origin），失败返回 nullptr。 */
void* hook(void* target, void* replace, void** origin);
int   unhook(void* target);
/** 把 [addr, addr+len) 所在页改成 RWX（部分 ROM 需要先放开再 hook）。 */
bool  makeWritable(void* addr, size_t len);
}  // namespace ggbh
