package com.csquaredsolutions.aiannounce

import android.app.Application
import android.content.Context
import android.content.Intent
import androidx.core.content.ContextCompat
import com.csquaredsolutions.aiannounce.net.Pcs
import com.csquaredsolutions.aiannounce.net.Remote
import com.csquaredsolutions.aiannounce.notify.Notifier
import com.csquaredsolutions.aiannounce.notify.RemoteService
import com.csquaredsolutions.aiannounce.widget.StatusWidget
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.flatMapLatest
import kotlinx.coroutines.launch

class App : Application() {
    lateinit var prefs: Prefs
    lateinit var pcs: Pcs
    lateinit var notifier: Notifier
    val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
    private val watchers = HashMap<String, Job>()

    // the PC the screens show
    val remote: Remote get() = pcs.current.value

    @OptIn(ExperimentalCoroutinesApi::class)
    override fun onCreate() {
        super.onCreate()
        prefs = Prefs(this)
        pcs = Pcs(this)
        notifier = Notifier(this, prefs)
        // Whatever each PC says becomes notifications, whether or not a screen is open.
        pcs.onAdded = ::watch
        pcs.onRemoved = { r -> watchers.remove(r.id)?.cancel(); notifier.forgetPc(r.id) }
        pcs.list.value.forEach(::watch)
        // the widget follows the PC on screen
        scope.launch {
            pcs.current.flatMapLatest { r -> combine(r.state, r.status) { s, st -> Triple(r, s, st) } }
                .collect { (r, s, st) -> StatusWidget.refresh(this@App, r, s, st) }
        }
        if (pcs.paired) startLink(this)
    }

    private fun watch(r: Remote) {
        watchers[r.id]?.cancel()
        watchers[r.id] = scope.launch {
            launch { r.state.collect { s -> if (s != null) notifier.onState(r.id, s) } }
            launch { r.events.collect { notifier.onEvent(r.id, it) } }
        }
    }

    companion object {
        fun of(context: Context) = context.applicationContext as App

        // With "Stay connected" on, a foreground service keeps every PC's link open in the
        // background so alerts arrive at once; otherwise the links live while the app is open.
        fun startLink(context: Context) {
            val app = of(context)
            if (!app.pcs.paired) return
            if (app.prefs.keepConnected) {
                runCatching { ContextCompat.startForegroundService(context, Intent(context, RemoteService::class.java)) }
                    .onFailure { app.pcs.startAll() }
            } else app.pcs.startAll()
        }
    }
}
