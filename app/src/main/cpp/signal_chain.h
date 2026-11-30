#pragma once
namespace signalChain {
void beforeClr();       // 保存 Unity/ART 的 handler
void afterClr();        // 包一层：先让 CLR 判，未处理再转给旧 handler
}
