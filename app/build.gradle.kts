plugins { id("com.android.application") }

android {
    namespace = "com.ggbh.loader"
    compileSdk = 34
    ndkVersion = "26.3.11579264"

    defaultConfig {
        applicationId = "com.ggbh.loader"
        minSdk = 23
        // 关键：27 = hidden-API 宽松策略 + 允许匿名 PROT_EXEC（CLR JIT 依赖）
        targetSdk = 27
        versionCode = 1
        versionName = "0.1.0"
        ndk { abiFilters += listOf("arm64-v8a") }
        externalNativeBuild {
            cmake {
                arguments += listOf("-DANDROID_STL=c++_shared")
                cppFlags += listOf("-std=c++20", "-fno-exceptions", "-fno-rtti")
            }
        }
    }

    externalNativeBuild {
        cmake { path = file("src/main/cpp/CMakeLists.txt"); version = "3.22.1" }
    }

    // so 必须落地，dlopen(RTLD_NOLOAD) 与 System.load 都依赖它
    packaging {
        jniLibs { useLegacyPackaging = true }
    }

    buildTypes {
        release { isMinifyEnabled = false }
    }

    // targetSdk 27 是本项目刻意的选择（hidden API 宽松 + CLR JIT 需要可执行匿名页），
    // Play 的 ExpiredTargetSdkVersion 检查在这里没有意义。
    lint {
        checkReleaseBuilds = false
        abortOnError = false
    }
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
}

dependencies {
    // 宿主侧不引入任何第三方运行时依赖，保持 :game 进程干净
}
