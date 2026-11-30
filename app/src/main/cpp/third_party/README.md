# 第三方原生依赖

## Dobby（内联 hook，必需）

```bash
git clone --depth 1 https://github.com/jmpews/Dobby.git third_party/dobby
```

CMake 会自动把 `third_party/dobby/src/*.{c,cc}` 编成静态库。

若你不想编源码，也可以放预编译产物：`third_party/dobby/arm64-v8a/libdobby.so`。

## 为什么不用 xhook/android-inline-hook

Dobby 的 `DobbyHook(target, replace, &origin)` 语义最贴近托管侧需要的
"任意函数可被替换且能拿到 trampoline"，而且支持 arm64 的 PC 相对寻址重定位。
