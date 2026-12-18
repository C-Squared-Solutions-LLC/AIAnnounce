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
import kotlinx.coroutines.flow.flatMapLatest
import kotlinx.coroutines.flow.flowOf
import com.csquaredsolutions.aiannounce.PcState
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull
import org.json.JSONArray
import org.json.JSONObject

// Holds the link to the PC open while the app is in the background, so a session that needs you
// reaches the phone within a second or two. Its own notification is the minimum Android allows.
@OptIn(kotlinx.coroutines.ExperimentalCoroutinesApi::class)
class RemoteService : Service() {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main)
    private var watcher: Job? = null

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        val app = App.of(this)
        val notification = app.notifier.serviceNotification("Connecting…")
        val type = if (Build.VERSION.SDK_INT >= 34) ServiceInfo.FOREGROUND_SERVICE_TYPE_REMOTE_MESSAGING else 0
        ServiceCompat.startForeground(this, Notifier.SERVICE_ID, notification, type)
        if (!app.pcs.paired || !app.prefs.keepConnected) {
            stopSelf()
            return START_NOT_STICKY
        }
        app.pcs.startAll()
        if (watcher == null) watcher = scope.launch {
            // one line for all the PCs: "DESK · 1 needs you · 2 working  ·  LAPTOP · offline"
            app.pcs.list.flatMapLatest { list ->
                if (list.isEmpty()) flowOf(emptyList())
                else combine(list.map { r -> combine(r.status, r.state) { st, s -> Triple(r, st, s) } }) { it.toList() }
            }.collect { all ->
                if (all.isEmpty()) { stopSelf(); return@collect }
                val text = all.joinToString("  ·  ") { (r, st, s) -> line(r, st, s, all.size == 1) }
                NotificationManagerCompat.from(this@RemoteService).notify(Notifier.SERVICE_ID, app.notifier.serviceNotification(text))
            }
        }
        return START_STICKY
    }

    private fun line(r: Remote, st: Remote.Status, s: PcState?, only: Boolean): String = when (st) {
        Remote.Status.Connected -> {
            val alerts = s?.alerts?.size ?: 0
            val working = s?.working ?: 0
            "${r.name} · " + (if (alerts > 0) "$alerts need${if (alerts == 1) "s" else ""} you · " else "") + "$working working"
        }
        Remote.Status.Connecting -> if (only) "Connecting to ${r.name}…" else "${r.name} · connecting"
        Remote.Status.Offline -> if (only) "Can't reach ${r.name}, retrying" else "${r.name} · offline"
        Remote.Status.Unpaired -> "${r.name} · not paired"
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
                // the PC the notification came from; the one on screen for the widget's button
                val remote = app.pcs.get(intent.getStringExtra(Notifier.EXTRA_PC)) ?: app.remote
                withTimeoutOrNull(12_000) { remote.status.first { it == Remote.Status.Connected } }
                delay(300)  // the first state arrives right after connecting
                when (intent.action) {
                    Notifier.ACTION_ANSWER -> {
                        val key = SessionKey.parse(intent.getStringExtra(Notifier.EXTRA_SESSION)) ?: return@launch
                        val keys = intent.getStringArrayExtra(Notifier.EXTRA_KEYS) ?: return@launch
                        remote.session("keys", key) { put("keys", JSONArray(keys.toList())) }
                        app.notifier.cancel(intent.getIntExtra(Notifier.EXTRA_NOTIFICATION, 0))
                    }
                    Notifier.ACTION_REPLY -> {
                        val key = SessionKey.parse(intent.getStringExtra(Notifier.EXTRA_SESSION)) ?: return@launch
                        val text = RemoteInput.getResultsFromIntent(intent)?.getCharSequence(Notifier.REPLY_KEY)?.toString() ?: return@launch
                        remote.session("send", key) { put("text", text) }
                        app.notifier.cancel(intent.getIntExtra(Notifier.EXTRA_NOTIFICATION, 0))
                    }
                    Notifier.ACTION_PAUSE -> remote.request("pauseToggle", JSONObject())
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
