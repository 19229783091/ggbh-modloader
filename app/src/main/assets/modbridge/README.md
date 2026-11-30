# assets/modbridge/

构建前这里应存在两个文件，由 `tools/03-pack-runtime.sh` 生成：

- `runtime.zip`   —— .NET 8 运行时 + interop/*.dll + 我们编译的 BridgeRuntime.dll
- `runtime.payload` —— runtime.zip 的 sha256，供 RuntimeInstaller 做原子升级判定

底座（dotnet/ 与 interop/）直接取自目标游戏的 assets/modbridge/runtime.zip；
只有 BridgeRuntime.dll / BridgeRuntime.runtimeconfig.json 被替换成本仓库的产物。
若游戏版本变了，需要重跑 01/02 脚本重新生成 interop/。
