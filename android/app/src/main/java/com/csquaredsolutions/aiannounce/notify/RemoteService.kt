package com.csquaredsolutions.aiannounce.notify

import android.app.Service
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.Build
import android.os.IBinder
import androidx.core.app.NotificationManagerCompat
import androidx.core.app.RemoteInput
import androidx.core.app.ServiceCompat
import com.csquaredsolutions.aiannounce.App
import com.csquaredsolutions.aiannounce.SessionKey
import com.csquaredsolutions.aiannounce.net.Remote
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull
import org.json.JSONArray
import org.json.JSONObject

// Holds the link to the PC open while the app is in the background, so a session that needs you
// reaches the phone within a second or two. Its own notification is the minimum Android allows.
class RemoteService : Service() {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main)
    private var watcher: Job? = null

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        val app = App.of(this)
        val notification = app.notifier.serviceNotification("Connecting…")
        val type = if (Build.VERSION.SDK_INT >= 34) ServiceInfo.FOREGROUND_SERVICE_TYPE_REMOTE_MESSAGING else 0
        ServiceCompat.startForeground(this, Notifier.SERVICE_ID, notification, type)
        if (app.remote.connection == null || !app.prefs.keepConnected) {
            stopSelf()
            return START_NOT_STICKY
        }
        app.remote.start()
        if (watcher == null) watcher = scope.launch {
            combine(app.remote.status, app.remote.state) { st, s -> st to s }.collect { (st, s) ->
                val text = when (st) {
                    Remote.Status.Connected -> {
                        val alerts = s?.alerts?.size ?: 0
                        val working = s?.working ?: 0
                        "${s?.pcName ?: "PC"} · " + (if (alerts > 0) "$alerts need${if (alerts == 1) "s" else ""} you · " else "") + "$working working"
                    }
                    Remote.Status.Connecting -> "Connecting to ${app.remote.connection?.pc ?: "PC"}…"
                    Remote.Status.Offline -> "Can't reach ${app.remote.connection?.pc ?: "PC"}, retrying"
                    Remote.Status.Unpaired -> { stopSelf(); "Not paired" }
                }
                NotificationManagerCompat.from(this@RemoteService).notify(Notifier.SERVICE_ID, app.notifier.serviceNotification(text))
            }
        }
        return START_STICKY
    }

    override fun onDestroy() {
        scope.cancel()
        super.onDestroy()
    }
}

class BootReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action == Intent.ACTION_BOOT_COMPLETED || intent.action == Intent.ACTION_MY_PACKAGE_REPLACED) App.startLink(context)
    }
}

// Buttons on notifications and the widget. Answers wait briefly for the link if it's reconnecting.
class ActionReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        val app = App.of(context)
        val pending = goAsync()
        CoroutineScope(SupervisorJob() + Dispatchers.IO).launch {
            try {
                App.startLink(context)
                withTimeoutOrNull(12_000) { app.remote.status.first { it == Remote.Status.Connected } }
                delay(300)  // the first state arrives right after connecting
                when (intent.action) {
                    Notifier.ACTION_ANSWER -> {
                        val key = SessionKey.parse(intent.getStringExtra(Notifier.EXTRA_SESSION)) ?: return@launch
                        val keys = intent.getStringArrayExtra(Notifier.EXTRA_KEYS) ?: return@launch
                        app.remote.session("keys", key) { put("keys", JSONArray(keys.toList())) }
                        app.notifier.cancel(intent.getIntExtra(Notifier.EXTRA_NOTIFICATION, 0))
                    }
                    Notifier.ACTION_REPLY -> {
                        val key = SessionKey.parse(intent.getStringExtra(Notifier.EXTRA_SESSION)) ?: return@launch
                        val text = RemoteInput.getResultsFromIntent(intent)?.getCharSequence(Notifier.REPLY_KEY)?.toString() ?: return@launch
                        app.remote.session("send", key) { put("text", text) }
                        app.notifier.cancel(intent.getIntExtra(Notifier.EXTRA_NOTIFICATION, 0))
                    }
                    Notifier.ACTION_PAUSE -> app.remote.request("pauseToggle", JSONObject())
                }
            } catch (e: Exception) {
                android.util.Log.w("AIAnnounce", "action failed: ${e.message}")
                android.os.Handler(android.os.Looper.getMainLooper()).post {
                    android.widget.Toast.makeText(context, "AI Announce: ${e.message}", android.widget.Toast.LENGTH_LONG).show()
                }
            } finally {
                pending.finish()
            }
        }
    }
}
