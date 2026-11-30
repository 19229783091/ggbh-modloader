package com.ggbh.loader;

import android.app.Activity;
import android.app.Fragment;
import android.content.Intent;
import android.content.pm.ApplicationInfo;
import android.content.res.AssetManager;
import android.content.res.Configuration;
import android.os.Bundle;
import android.util.Log;
import android.view.InputEvent;
import android.view.KeyEvent;
import android.view.MotionEvent;
import android.view.View;
import android.view.Window;
import android.view.WindowManager;
import android.widget.TextView;

import java.io.File;
import java.lang.reflect.Constructor;
import java.lang.reflect.Method;

/**
 * 伪 Unity Activity：不继承 UnityPlayerActivity，而是把 Unity 需要的 Context 面
 * 全部自己实现，再把 this 当成游戏 Activity 传给反射构造出来的 UnityPlayer。
 *
 * 顺序很重要：
 *   1. dlopen 游戏 so（libmain/libunity/libil2cpp, RTLD_GLOBAL）
 *   2. 装 runtime + 起 CoreCLR（此时 il2cpp 还没有 domain，托管侧在等）
 *   3. 构造 UnityPlayer -> Unity 初始化 -> il2cpp domain 就绪
 *   4. 托管侧轮询到 domain 后启动 Il2CppInterop + 加载 Mods
 */
public final class HostActivity extends Activity {
    private static final String TAG = "GGBHLoader";

    private TextView progress;
    private ClassLoader engineLoader;
    private AssetManager engineAssets;
    private ApplicationInfo engineInfo;
    private Class<?> playerClass;
    private Object mUnityPlayer;

    private volatile boolean resumed;
    private boolean constructingPlayer;

    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        requestWindowFeature(Window.FEATURE_NO_TITLE);
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);

        progress = new TextView(this);
        progress.setText("正在装配引擎…");
        progress.setTextSize(15f);
        progress.setGravity(android.view.Gravity.CENTER);
        progress.setTextColor(0xFFEEEEEE);
        progress.setBackgroundColor(0xFF0B0E13);
        setContentView(progress);

        if (HostApplication.fatal != null) {
            showFatal(HostApplication.fatal);
            return;
        }
        new Thread(this::prepareEngine, "engine-prepare").start();
    }

    // ---------------------------------------------------------------- engine

    private void prepareEngine() {
        try {
            engineLoader = HostApplication.gameLoader;
            if (engineLoader == null) throw new IllegalStateException("game loader not installed");

            engineInfo = new ApplicationInfo(HostApplication.gameInfo);
            engineInfo.sourceDir       = HostApplication.gameApk;
            engineInfo.publicSourceDir = HostApplication.gameApk;
            engineInfo.nativeLibraryDir = HostApplication.gameInfo.nativeLibraryDir;

            // 只加载游戏 so（不调用任何 il2cpp API），api 表在 preload 里 dlsym 好
            int preload = NativeBridge.preload(engineInfo.nativeLibraryDir);
            AppLog.i(TAG, "preload rc=" + preload);

            // 先把 runtime.zip 解出来，拿到真实路径（内部 files/modbridge/runtime）
            File runtime = RuntimeInstaller.install(this);
            File bridge  = new File(runtime, "BridgeRuntime.dll");
            if (!bridge.isFile()) throw new java.io.IOException("BridgeRuntime.dll missing");
            AppLog.i(TAG, "runtime installed: " + runtime);

            File modRoot = new File(getExternalFilesDir(null), "ModExportData");
            modRoot.mkdirs();
            AppLog.i(TAG, "startModSupport rc=" + NativeBridge.startModSupport(
                    engineInfo.nativeLibraryDir, modRoot.getAbsolutePath(),
                    runtime.getAbsolutePath(), bridge.getAbsolutePath()));

            AppLog.i(TAG, "engine located; booting player");
            runOnUiThread(this::bootPlayer);
        } catch (Throwable t) {
            fail(t);
        }
    }

    private void bootPlayer() {
        try {
            connectActivityLoader();
            prepareResources();

            playerClass = Class.forName("com.unity3d.player.UnityPlayer", false, engineLoader);

            constructingPlayer = true;   // 原版从扫描构造器起就置位

            Constructor<?> ctor = null;
            for (Constructor<?> c : playerClass.getDeclaredConstructors()) {
                Class<?>[] p = c.getParameterTypes();
                if (p.length == 1 && p[0].isInstance(this)) { ctor = c; break; }
            }
            if (ctor == null) throw new NoSuchMethodException("UnityPlayer(Context)");

            ctor.setAccessible(true);
            try {
                mUnityPlayer = ctor.newInstance(this);
            } finally {
                constructingPlayer = false;
            }

            View view = (View) playerClass.getMethod("getView").invoke(mUnityPlayer);
            setContentView(view);
            view.requestFocus();

            if (resumed) playerCall("resume");
            playerCallBool("windowFocusChanged", hasWindowFocus());
            AppLog.i(TAG, "unity player started");

        } catch (Throwable t) {
            fail(t);
        }
    }

    /** 让 :game 进程里所有组件解析都走同一个 loader（否则 TapTap / billing 的类会解析到宿主的副本）。 */
    private void connectActivityLoader() throws Exception {
        Object pkgInfo = Reflect.get(Reflect.field(getBaseContext().getClass(), "mPackageInfo"), getBaseContext());
        Reflect.set(Reflect.field(pkgInfo.getClass(), "mClassLoader"), pkgInfo, engineLoader);
        Thread.currentThread().setContextClassLoader(engineLoader);
        AppLog.i(TAG, "classloader swapped into ActivityThread");
    }

    /**
     * UnityPlayer 构造时会 getResources().getString(R.string.xxx) 取无障碍描述，
     * 宿主自己的 Resources 里那些资源 ID 全是 0x0 -> NotFoundException。
     * 必须把 Resources 换成原游戏包的。
     */
    /**
     * 原版做法：不做 getResourcesForApplication，直接把游戏 APK 挂到 Activity 的 AssetManager。
     * Activity.getAssets() 背后是 LoadedApk 的共享 AssetManager —— 挂上去之后
     * 整个进程所有 Activity（包括 TapSDK 的 TapTapActivity）都能解析游戏资源 ID。
     */
    private void prepareResources() throws Exception {
        Method addAssetPath = AssetManager.class.getMethod("addAssetPath", String.class);
        engineAssets = super.getAssets();
        int cookie = (Integer) addAssetPath.invoke(engineAssets, engineInfo.sourceDir);
        AppLog.i(TAG, "addAssetPath(activity) cookie=0x" + Integer.toHexString(cookie));
        if (cookie == 0) throw new java.io.IOException("无法读取原版游戏资源");

        AssetManager ctxAm = getApplicationContext().getAssets();
        if (ctxAm != engineAssets) {
            addAssetPath.invoke(ctxAm, engineInfo.sourceDir);
            AppLog.i(TAG, "addAssetPath(application) done");
        }
    }

    // ------------------------------------------------------- Context overrides

    @Override public AssetManager getAssets() {
        return engineAssets != null ? engineAssets : super.getAssets();
    }

    @Override public ClassLoader getClassLoader() {
        return engineLoader != null ? engineLoader : super.getClassLoader();
    }

    @Override public String getPackageCodePath() {
        return engineInfo != null ? engineInfo.sourceDir : super.getPackageCodePath();
    }

    @Override public String getPackageResourcePath() {
        return engineInfo != null ? engineInfo.sourceDir : super.getPackageResourcePath();
    }

    @Override public ApplicationInfo getApplicationInfo() {
        return engineInfo != null ? engineInfo : super.getApplicationInfo();
    }

    @Override public String getPackageName() {
        // 参考原版 HostActivity.getPackageName() 的字节码：
        //     return constructingPlayer ? "com.guigugame.guigubahuang" : super.getPackageName();
        //
        // 构造 UnityPlayer 期间必须伪装成游戏包名，Unity 内部要靠它匹配 Resources；
        // 其余时间返回宿主包名，TapSDK 用 getPackageName() 拼的显式 Intent 才会落到
        // 我们在清单里声明的 com.ggbh.loader/com.taptap.sdk.TapLoginHelperActivity。
        if (constructingPlayer) {
            return engineInfo != null ? engineInfo.packageName : SigCheck.gamePkg;
        }
        return super.getPackageName();
    }

    /**
     * TapTap 计费请求转发（照原版 billingRequest）：
     * action 是 com.play.taptap.billing.InAppBillingAct 且 pkg 命中宿主时，
     * 改成 setPackage("com.taptap") 并把原包名塞回去，交给 TapTap 客户端处理。
     */
    private Intent billingRequest(Intent intent) {
        if (intent == null) return null;
        if (!"com.play.taptap.billing.InAppBillingAct".equals(intent.getAction())) return intent;
        String cmd = intent.getStringExtra("cmd");
        String pkg = intent.getStringExtra("pkg");
        if (!"query".equals(cmd) && !"order".equals(cmd)) return intent;
        if (engineInfo == null || !super.getPackageName().equals(pkg)) return intent;

        Intent out = new Intent(intent);
        out.setPackage("com.taptap");
        out.putExtra("pkg", engineInfo.packageName);
        AppLog.i(TAG, "billing " + cmd + " -> com.taptap pkg=" + engineInfo.packageName);
        return out;
    }

    @Override public void startActivity(Intent intent) {
        super.startActivity(billingRequest(intent));
    }

    @Override public void startActivityForResult(Intent intent, int requestCode) {
        super.startActivityForResult(billingRequest(intent), requestCode);
    }

    @Override public void startActivityForResult(Intent intent, int requestCode, Bundle options) {
        super.startActivityForResult(billingRequest(intent), requestCode, options);
    }

    // framework Fragment 的启动路径直接走 Instrumentation，需单独接入原版路由。
    @Override public void startActivityFromFragment(Fragment fragment, Intent intent,
                                                   int requestCode, Bundle options) {
        super.startActivityFromFragment(fragment, billingRequest(intent), requestCode, options);
    }

    @Override public void onActivityResult(int requestCode, int resultCode, Intent data) {
        if (data != null && data.hasExtra("RESPONSE_CODE")) {
            AppLog.i(TAG, "activityResult req=" + requestCode + " res=" + resultCode
                    + " responseCode=" + data.getIntExtra("RESPONSE_CODE", -1)
                    + " hasPurchaseData=" + data.hasExtra("INAPP_PURCHASE_DATA")
                    + " hasSignature=" + data.hasExtra("INAPP_DATA_SIGNATURE"));
        }
        super.onActivityResult(requestCode, resultCode, data);
    }

    // ------------------------------------------------------------ forwarding

    private void playerCall(String method) {
        if (mUnityPlayer == null || playerClass == null) return;
        try {
            playerClass.getMethod(method).invoke(mUnityPlayer);
        } catch (Throwable t) {
            Log.e(TAG, "unity lifecycle: " + method, t);
        }
    }

    private void playerCallBool(String method, boolean arg) {
        if (mUnityPlayer == null || playerClass == null) return;
        try {
            playerClass.getMethod(method, boolean.class).invoke(mUnityPlayer, arg);
        } catch (Throwable t) {
            Log.e(TAG, "unity lifecycle: " + method, t);
        }
    }

    private boolean inject(InputEvent e) {
        if (mUnityPlayer == null || playerClass == null || e == null) return false;
        try {
            Method m = playerClass.getMethod("injectEvent", InputEvent.class);
            return (Boolean) m.invoke(mUnityPlayer, e);
        } catch (Throwable t) {
            Log.e(TAG, "unity injectEvent", t);
            return false;
        }
    }

    // 完全照原版 HostActivity 的字节码：
    //   onPause : playerCall("pause"); super.onPause();
    //   onResume: super.onResume();    playerCall("resume");
    //   onWindowFocusChanged: super -> playerCall("windowFocusChanged", focus)
    @Override protected void onResume() {
        super.onResume();
        resumed = true;
        playerCall("resume");
    }

    @Override protected void onPause() {
        resumed = false;
        playerCall("pause");
        super.onPause();
    }

    @Override protected void onDestroy() {
        playerCall("quit");
        mUnityPlayer = null;
        super.onDestroy();
    }

    @Override public void onLowMemory() {
        super.onLowMemory();
        playerCall("lowMemory");
    }

    @Override public void onWindowFocusChanged(boolean focus) {
        super.onWindowFocusChanged(focus);
        playerCallBool("windowFocusChanged", focus);
    }

    @Override public void onConfigurationChanged(Configuration cfg) {
        super.onConfigurationChanged(cfg);
        if (mUnityPlayer == null || playerClass == null) return;
        try {
            playerClass.getMethod("configurationChanged", Configuration.class).invoke(mUnityPlayer, cfg);
        } catch (Throwable t) {
            AppLog.e(TAG, "unity configurationChanged", t);
        }
    }

    @Override protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        setIntent(intent);
    }

    @Override public boolean onTouchEvent(MotionEvent e) { return inject(e) || super.onTouchEvent(e); }
    @Override public boolean onGenericMotionEvent(MotionEvent e) { return inject(e) || super.onGenericMotionEvent(e); }
    @Override public boolean onKeyDown(int code, KeyEvent e) { return inject(e) || super.onKeyDown(code, e); }
    @Override public boolean onKeyUp(int code, KeyEvent e) { return inject(e) || super.onKeyUp(code, e); }

    // ---------------------------------------------------------------- errors

    /**
     * 引擎起来后枚举 Mod 相关类的方法清单（自研 Mod 接口的第一步：
     * 先知道 ModMgr / ModImportTool / ConfMgr 有哪些方法、地址在哪，再决定 hook 谁）。
     */
    /**
     * 稳定性优先：这一版不做任何 native il2cpp 调用。
     * 之前 probe 会在枚举/设置字段后触发 il2cpp 内部 abort（tombstone #04 是我们的 so），
     * 先把这条链路整体停掉，确认"能进游戏 + 能登录"稳定，再逐步加回。
     */
    private void fail(Throwable t) {
        Diag.d(this, "engine boot failed", t);
        runOnUiThread(() -> showFatal(Log.getStackTraceString(t)));
    }

    private void showFatal(String text) {
        TextView tv = new TextView(this);
        tv.setText("启动失败\n\n" + text + "\n\n日志目录: " + AppLog.logDir()
                + "\n（管理器里有\"查看日志\"按钮，可直接复制）");
        tv.setTextSize(11f);
        tv.setTextIsSelectable(true);
        tv.setTextColor(0xFFFFB4AB);
        tv.setBackgroundColor(0xFF0B0E13);
        tv.setPadding(dp(16), dp(40), dp(16), dp(16));
        setContentView(tv);
    }

    private int dp(float v) {
        return Math.round(v * getResources().getDisplayMetrics().density);
    }
}
