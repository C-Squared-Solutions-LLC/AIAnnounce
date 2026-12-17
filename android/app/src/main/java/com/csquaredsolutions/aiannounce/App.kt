package com.csquaredsolutions.aiannounce

import android.app.Application
import android.content.Context
import android.content.Intent
import androidx.core.content.ContextCompat
import com.csquaredsolutions.aiannounce.net.Remote
import com.csquaredsolutions.aiannounce.notify.Notifier
import com.csquaredsolutions.aiannounce.notify.RemoteService
import com.csquaredsolutions.aiannounce.widget.StatusWidget
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.launch

class App : Application() {
    lateinit var prefs: Prefs
    lateinit var remote: Remote
    lateinit var notifier: Notifier
    val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)

    override fun onCreate() {
        super.onCreate()
        prefs = Prefs(this)
        remote = Remote(this)
        notifier = Notifier(this, prefs)
        // Whatever the PC says becomes notifications and the widget, whether or not a screen is open.
        scope.launch { remote.state.collect { s -> if (s != null) notifier.onState(s) } }
        scope.launch { remote.events.collect { notifier.onEvent(it) } }
        scope.launch {
            combine(remote.state, remote.status) { s, st -> s to st }.collect { (s, st) -> StatusWidget.refresh(this@App, s, st) }
        }
        if (remote.connection != null) startLink(this)
    }

    companion object {
        fun of(context: Context) = context.applicationContext as App

        // With "Stay connected" on, a foreground service keeps the link open in the background so
        // alerts arrive at once; otherwise the link lives while the app is open.
        fun startLink(context: Context) {
            val app = of(context)
            if (app.remote.connection == null) return
            if (app.prefs.keepConnected) {
                runCatching { ContextCompat.startForegroundService(context, Intent(context, RemoteService::class.java)) }
                    .onFailure { app.remote.start() }
            } else app.remote.start()
        }
    }
}
