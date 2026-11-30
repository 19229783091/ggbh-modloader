#pragma once
// il2cpp 运行时的最小 API 面：够 Il2CppInterop + 反射调用用即可。
// 全部通过 dlsym 解析，不链接 libil2cpp.so（它是游戏私有库，路径随安装变化）。
#include <cstddef>
#include <cstdint>

struct Il2CppDomain;
struct Il2CppAssembly;
struct Il2CppImage;
struct Il2CppClass;
struct MethodInfo;
struct FieldInfo;
struct Il2CppObject;
struct Il2CppString;
struct Il2CppThread;
struct Il2CppException;
struct Il2CppReflectionType;
struct Il2CppType;

namespace ggbh {

struct Il2CppApi {
    Il2CppDomain*  (*domain_get)();
    Il2CppThread*  (*thread_attach)(Il2CppDomain*);
    void           (*thread_detach)(Il2CppThread*);
    const Il2CppAssembly** (*domain_get_assemblies)(const Il2CppDomain*, size_t*);

    const Il2CppImage* (*assembly_get_image)(const Il2CppAssembly*);
    const char*        (*image_get_name)(const Il2CppImage*);

    Il2CppClass*       (*class_from_name)(const Il2CppImage*, const char*, const char*);
    Il2CppClass*       (*class_from_type)(const Il2CppReflectionType*);
    Il2CppClass*       (*class_get_parent)(Il2CppClass*);
    const char*        (*class_get_name)(const Il2CppClass*);
    const Il2CppClass* (*class_get_element_class)(Il2CppClass*);
    const MethodInfo*  (*class_get_methods)(Il2CppClass*, void**);
    const MethodInfo*  (*class_get_method_from_name)(Il2CppClass*, const char*, int);
    const Il2CppClass* (*class_get_nested_types)(Il2CppClass*, void**);
    const Il2CppType*  (*class_get_type)(Il2CppClass*);

    const char*        (*method_get_name)(const MethodInfo*);
    void*              (*method_get_pointer)(const MethodInfo*);   // 部分版本没有，缺了就用 *(void**)m
    uint32_t           (*method_get_param_count)(const MethodInfo*);
    const Il2CppType*  (*method_get_param)(const MethodInfo*, uint32_t);

    const char*        (*field_get_name)(FieldInfo*);
    uint32_t           (*field_get_flags)(FieldInfo*);
    size_t             (*field_get_offset)(FieldInfo*);
    const Il2CppType*  (*field_get_type)(FieldInfo*);
    FieldInfo*         (*class_get_field_from_name)(Il2CppClass*, const char*);
    const FieldInfo*   (*class_get_fields)(Il2CppClass*, void**);
    void               (*field_get_value)(void*, FieldInfo*, void*);
    void               (*field_set_value)(void*, FieldInfo*, void*);
    void               (*field_set_value_object)(void*, FieldInfo*, Il2CppObject*);
    void               (*field_static_get_value)(FieldInfo*, void*);
    void               (*field_static_set_value)(FieldInfo*, void*);

    const Il2CppType*  (*type_get_type)(void*);
    Il2CppClass*       (*object_get_class)(Il2CppObject*);
    Il2CppObject*      (*object_new)(Il2CppClass*);
    void*              (*object_unbox)(Il2CppObject*);
    void               (*runtime_class_init)(Il2CppClass*);

    Il2CppObject*      (*runtime_invoke)(const MethodInfo*, void*, void**, Il2CppException**);

    Il2CppString*      (*string_new)(const char*);
    int32_t            (*string_length)(Il2CppString*);
    uint16_t*          (*string_chars)(Il2CppString*);

    int32_t            (*array_length)(Il2CppObject*);
    int                (*array_element_size)(const Il2CppClass*);
    Il2CppObject*      (*array_new)(const Il2CppClass*, size_t);

    uint32_t           (*gchandle_new)(Il2CppObject*, bool);
    void               (*gchandle_free)(uint32_t);
    void               (*gc_wbarrier_set_field)(Il2CppObject*, void**, Il2CppObject*);
};

extern Il2CppApi api;
extern void*     il2cppBase;
extern size_t    il2cppSize;

/** 解析全部导出；缺任何一个返回 false 并打印 Missing export: xxx。 */
bool resolve(void* il2cppHandle);

/** 在当前线程挂上 il2cpp domain（跨边界调用前必须做）。 */
Il2CppThread* attach();
void          detach(Il2CppThread*);

}  // namespace ggbh
