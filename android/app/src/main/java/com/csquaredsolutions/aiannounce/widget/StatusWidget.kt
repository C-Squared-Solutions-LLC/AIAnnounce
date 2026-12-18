package com.csquaredsolutions.aiannounce.widget

import android.app.PendingIntent
import android.appwidget.AppWidgetManager
import android.appwidget.AppWidgetProvider
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.widget.RemoteViews
import com.csquaredsolutions.aiannounce.App
import com.csquaredsolutions.aiannounce.PcState
import com.csquaredsolutions.aiannounce.R
import com.csquaredsolutions.aiannounce.net.Remote
import com.csquaredsolutions.aiannounce.notify.ActionReceiver
import com.csquaredsolutions.aiannounce.notify.Notifier
import com.csquaredsolutions.aiannounce.ui.MainActivity

// Home screen widget: who needs you, what's working, the tightest usage limit, and Pause/Play.
class StatusWidget : AppWidgetProvider() {
    override fun onUpdate(context: Context, manager: AppWidgetManager, ids: IntArray) {
        val app = App.of(context)
        last = null
        refresh(context, app.remote, app.remote.state.value, app.remote.status.value)
        App.startLink(context)
    }

    companion object {
        @Volatile private var last: String? = null

        fun refresh(context: Context, remote: Remote, state: PcState?, status: Remote.Status) {
            val manager = AppWidgetManager.getInstance(context)
            val ids = manager.getAppWidgetIds(ComponentName(context, StatusWidget::class.java))
            if (ids.isEmpty()) return
            val c = Content.of(state, status, remote.connection?.pc)
            val signature = remote.id + c.toString()
            if (signature == last) return
            last = signature
            val views = RemoteViews(context.packageName, R.layout.widget_status)
            views.setTextViewText(R.id.widget_pc, c.pc)
            views.setTextViewText(R.id.widget_status, c.status)
            views.setTextViewText(R.id.widget_headline, c.headline)
            views.setTextColor(R.id.widget_headline, c.headlineColor)
            views.setTextViewText(R.id.widget_detail, c.detail)
            views.setTextViewText(R.id.widget_usage, c.usage)
            views.setTextViewText(R.id.widget_pause, if (c.paused) "▶ Play" else "❚❚ Pause")
            val open = PendingIntent.getActivity(
                context, 0,
                Intent(context, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP)
                    .apply { putExtra(Notifier.EXTRA_PC, remote.id); c.alertTag?.let { putExtra(Notifier.EXTRA_SESSION, it) } },
                PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
            )
            views.setOnClickPendingIntent(R.id.widget_root, open)
            val pause = PendingIntent.getBroadcast(
                context, 1, Intent(context, ActionReceiver::class.java).setAction(Notifier.ACTION_PAUSE).putExtra(Notifier.EXTRA_PC, remote.id),
                PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
            )
            views.setOnClickPendingIntent(R.id.widget_pause, pause)
            manager.updateAppWidget(ids, views)
        }
    }

    data class Content(
        val pc: String, val status: String, val headline: String, val headlineColor: Int, val detail: String,
        val usage: String, val paused: Boolean, val alertTag: String?,
    ) {
        companion object {
            private const val AMBER = 0xFFF2B84B.toInt()
            private const val RED = 0xFFEF5350.toInt()
            private const val GREEN = 0xFF7BD389.toInt()
            private const val DIM = 0xFFB4B4C0.toInt()

            fun of(s: PcState?, status: Remote.Status, pc: String?): Content {
                val name = s?.pcName ?: pc ?: "AI Announce"
                val st = when (status) {
                    Remote.Status.Connected -> "● live"
                    Remote.Status.Connecting -> "○ connecting"
                    Remote.Status.Offline -> "○ offline"
                    Remote.Status.Unpaired -> "not paired"
                }
                if (s == null) return Content(name, st, if (status == Remote.Status.Unpaired) "Open to pair" else "Waiting for the PC…", DIM, "", "", false, null)
                val alerts = s.alerts
                val (headline, color) = when {
                    s.limitHits.isNotEmpty() -> "⛔ ${s.limitHits[0].name} ${s.limitHits[0].label} hit" to RED
                    alerts.isNotEmpty() -> "✋ ${alerts.size} need${if (alerts.size == 1) "s" else ""} you" to AMBER
                    else -> "✓ All clear" to GREEN
                }
                val detail = buildList {
                    alerts.firstOrNull()?.let { add(it.title + (it.attention?.let { a -> ": $a" } ?: "")) }
                    if (s.pausedCount > 0) add("${s.pausedCount} paused")
                    add("${s.working}/${s.sessions.size} working")
                }.joinToString(" · ")
                val usage = s.usage.mapNotNull { u ->
                    val shown = u.limits.filter { it.available }.take(2)
                    if (shown.isEmpty()) null else u.name.substringBefore(" ·") + " " + shown.joinToString(" ") { "${it.label} ${it.percent.toInt()}%" }
                }.joinToString("  ·  ")
                return Content(name, if (status == Remote.Status.Connected) st else "$st (last known)", headline, color, detail, usage, s.pausedCount > 0, alerts.firstOrNull()?.key?.tag)
            }
        }
    }
}
