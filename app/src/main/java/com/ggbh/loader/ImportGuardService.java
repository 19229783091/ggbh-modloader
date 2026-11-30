package com.ggbh.loader;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.Service;
import android.content.Intent;
import android.os.Build;
import android.os.IBinder;

/**
 * 导入/资源转换的「保活壳」：只负责前台通知，真正的活还在管理器进程里干。
 *
 * <p>为什么要它：导入大 Mod + 准备资源可能十几分钟，用户切到后台时 Activity
 * 会被系统回收、进程被判为后台被杀，导入就中断。挂一个前台服务把进程钉在
 * 前台，导入线程（ManagerActivity 里的单线程池）就能跑完，通知栏还能看到进度。
 */
public final class ImportGuardService extends Service {
    static final String ACTION_START = "com.ggbh.loader.IMPORT_GUARD_START";
    static final String ACTION_UPDATE = "com.ggbh.loader.IMPORT_GUARD_UPDATE";
    static final String ACTION_STOP = "com.ggbh.loader.IMPORT_GUARD_STOP";
    static final String EXTRA_TEXT = "text";

    private static final String CHANNEL = "ggbh_import";
    private static final int NOTIFICATION_ID = 0x6D0D; // 'm','o','d'

    @Override public IBinder onBind(Intent intent) { return null; }

    @Override public int onStartCommand(Intent intent, int flags, int startId) {
        String action = intent == null ? null : intent.getAction();
        if (ACTION_STOP.equals(action)) {
            stopForeground(true);
            stopSelf();
            return START_NOT_STICKY;
        }
        String text = intent == null ? "正在导入 Mod…" : intent.getStringExtra(EXTRA_TEXT);
        if (text == null || text.isEmpty()) text = "正在导入 Mod…";
        startForeground(NOTIFICATION_ID, notification(text));
        return START_NOT_STICKY;
    }

    private Notification notification(String text) {
        NotificationManager nm = (NotificationManager) getSystemService(NOTIFICATION_SERVICE);
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            NotificationChannel ch = new NotificationChannel(CHANNEL, "Mod 导入",
                    NotificationManager.IMPORTANCE_LOW);
            ch.setDescription("导入与资源准备进度");
            ch.setShowBadge(false);
            nm.createNotificationChannel(ch);
        }
        Notification.Builder b = Build.VERSION.SDK_INT >= Build.VERSION_CODES.O
                ? new Notification.Builder(this, CHANNEL)
                : new Notification.Builder(this);
        b.setContentTitle("mod管理器优化版")
                .setContentText(text)
                .setSmallIcon(android.R.drawable.stat_sys_download)
                .setOngoing(true)
                .setOnlyAlertOnce(true)
                .setProgress(0, 0, true);
        return b.build();
    }
}
