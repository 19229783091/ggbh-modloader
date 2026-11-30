# BridgeCompat 离线兼容契约

实现范围：`ResMgr.Load`、`ModelRenderTexture` 两个旧构造器、timer cast、事件 string/ulong、视频 9 个接口、Canvas renderMode、AudioSource playOnAwake。所有规则是完整 owner/name/instance/return/参数/泛型 arity 白名单；未知签名保持原指令并写入 skipped，不按同名猜测。

## IL 与栈

- `ResMgr.Load<T>(string)`：旧 `callvirt !!0 ResMgr::Load<T>(string)` 替换为 `call T GGBH.Compat.GameApi::Load<T>(ResMgr,string)`；旧非泛型 `Object Load(string)` 替换为 `call Object ...::Load(ResMgr,string)`。调用点入栈为 receiver,path，静态 helper 消费 2 项并返回 1 项，净栈不变；helper 调用新 `Load(path,true)`。
- `ModelRenderTexture::.ctor(GameObject,RawImage,Vector2)` 的 `newobj` 替换为 `call ModelRenderTexture GGBH.Compat.GameApi::CreateModelTexture(...)`；五参构造器对应 `CreateModelTextureSized`。两者消费原构造参数并返回对象，净栈保持 `newobj` 的 1 项返回；helper 追加 `true,true` 调实际 Android 构造器。
- `g::get_timer()` 旧返回 `TimerMgr` 替换为 `call TimerMgr GGBH.Compat.GameApi::GetTimer()`；helper 读取当前 `ITimerMgr` 并调用 `Cast<TimerMgr>()`，getter 原有 0→1 栈效应保持。
- 事件 `EventsMgr.On/Off/Emit` 的旧首个显式参数为 `string`，替换 helper 参数首位为 receiver，随后保持原参数顺序。helper 将普通字符串交给 `EventStrToUlong`，将 `OneOpenUIEnd` 产生的 `\u001eGGBH.Compat/EventId/v1:<16位hex>` 解码为精确 `ulong`，再调用 Android `On/Off/Emit(ulong,...)`。事件方法净栈和返回类型分别保持 `void` 或 `bool`。
- `EGameType/EBattleType` 旧零参 string getter：插入 `ldstr <去掉get_的名称>`，调用 `GetGameEventName/GetBattleEventName`；旧 getter 的 string 返回和 1 项净返回保持。对于参数式 `OneOpenUIEnd(UITypeBase)`，helper 以 marker string 保留旧调用契约，事件边界再还原 ulong。

## 视频/音频 native ABI

所有 delegate 使用 `UnmanagedFunctionPointer(Cdecl)`，直接 icall ABI，不追加 `MethodInfo*`。对象 receiver 用 `IL2CPP.Il2CppObjectBaseToPtrNotNull`；可空对象参数用 `Il2CppObjectBaseToPtr`；返回对象的零指针转 null、非零用 Unity wrapper(IntPtr)。

- `VideoPlayer::Play(IntPtr self)`；
- `set_playOnAwake(IntPtr self, [MarshalAs(UnmanagedType.I1)] bool value)`；
- `set_isLooping(IntPtr self, I1 bool)`；
- `set_renderMode(IntPtr self, int32 value)`；
- `set_targetTexture(IntPtr self, IntPtr value)`，null 为 zero；`get_targetTexture(IntPtr self)->IntPtr`；
- `set_audioOutputMode(IntPtr self, int32 value)`；
- `set_url(IntPtr self, IntPtr il2cppString)`；
- `SetDirectAudioVolume(IntPtr self, uint16 track, float32 volume)`；
- Canvas `set_renderMode(IntPtr self,int32)` 与 AudioSource `set_playOnAwake(IntPtr self,I1 bool)` 使用同一套直接 icall binding。

binding 按完整 icall 名懒解析并缓存，零地址抛 `MissingMethodException`，不吞 native 缺失。

## 验证边界

`CompatRewrite --self-test` 只构造/写出/重读 Cecil metadata，不执行任何目标程序集、icall、Harmony 或设备代码。正例 22、负例 83；`BoolI1=I1`；所有 branch/EH target 均指向派生模块的活动指令。原 DLL 不写入，派生程序集 MVID 独立生成，manifest 独立记录输入 SHA、helper SHA、规则版本和变更点。
