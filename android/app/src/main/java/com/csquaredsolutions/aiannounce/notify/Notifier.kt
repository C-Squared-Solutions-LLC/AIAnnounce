package com.csquaredsolutions.aiannounce.notify

import android.Manifest
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.media.AudioAttributes
import android.media.RingtoneManager
import android.net.Uri
import android.os.Build
import androidx.core.app.NotificationCompat
import androidx.core.app.RemoteInput
import androidx.core.content.ContextCompat
import com.csquaredsolutions.aiannounce.PcState
import com.csquaredsolutions.aiannounce.Prefs
import com.csquaredsolutions.aiannounce.R
import com.csquaredsolutions.aiannounce.Session
import com.csquaredsolutions.aiannounce.ui.MainActivity
import org.json.JSONObject

// Turns the PC's state into phone notifications. A session needing you is announced once per
// episode (its attention key), and the notification goes away when it no longer needs you.
class Notifier(private val context: Context, private val prefs: Prefs) {
    private val nm = context.getSystemService(NotificationManager::class.java)
    private val notified = HashMap<String, String>()  // "pc|session tag" -> attention key announced

    init {
        runCatching {
            val saved = JSONObject(prefs.raw.getString("notified", "{}") ?: "{}")
            // keys from before there could be several PCs had no "pc|": they name nothing now
            saved.keys().forEach { if ('|' in it) notified[it] = saved.getString(it) }
        }
        ensureChannels()
    }

    data class Category(val id: String, val name: String, val description: String, val importance: Int)

    companion object {
        val NEEDS = Category("needs", "Needs you", "A session is waiting for an answer or asked you something", NotificationManager.IMPORTANCE_HIGH)
        val FINISHED = Category("finished", "Finished", "A working session finished its turn", NotificationManager.IMPORTANCE_DEFAULT)
        val LIMIT = Category("limit", "Usage limit", "A plan limit hit your pause-at setting", NotificationManager.IMPORTANCE_HIGH)
        val CATEGORIES = listOf(NEEDS, FINISHED, LIMIT)
        const val SERVICE_CHANNEL = "connection"
        const val SERVICE_ID = 1
        const val EXTRA_SESSION = "session"
        const val EXTRA_PC = "pc"
        const val ACTION_ANSWER = "com.csquaredsolutions.aiannounce.ANSWER"
        const val ACTION_REPLY = "com.csquaredsolutions.aiannounce.REPLY"
        const val ACTION_PAUSE = "com.csquaredsolutions.aiannounce.PAUSE"
        const val EXTRA_KEYS = "keys"
        const val EXTRA_NOTIFICATION = "notification"
        const val REPLY_KEY = "reply"

        fun idFor(tag: String) = 1000 + (tag.hashCode() and 0x7ffffff)
    }

    fun channelId(c: Category) = if (prefs.silent) "${c.id}_silent" else "${c.id}_v${prefs.version(c.id)}"

    // Android fixes a channel's sound once created, so a new sound means a new channel version.
    fun ensureChannels() {
        nm.createNotificationChannel(NotificationChannel(SERVICE_CHANNEL, "Connection", NotificationManager.IMPORTANCE_MIN).apply {
            description = "Keeps the link to your PC open so alerts arrive right away"
            setShowBadge(false)
        })
        for (c in CATEGORIES) {
            val current = channelId(c)
            if (nm.getNotificationChannel(current) == null) {
                val ch = NotificationChannel(current, c.name + if (prefs.silent) " (silent)" else "", c.importance)
                ch.description = c.description
                if (prefs.silent) {
                    ch.setSound(null, null)
                    ch.enableVibration(false)
                } else {
                    val attrs = AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_NOTIFICATION).setContentType(AudioAttributes.CONTENT_TYPE_SONIFICATION).build()
                    when (val s = prefs.sound(c.id)) {
                        null -> ch.setSound(RingtoneManager.getDefaultUri(RingtoneManager.TYPE_NOTIFICATION), attrs)
                        "" -> ch.setSound(null, null)
                        else -> ch.setSound(Uri.parse(s), attrs)
                    }
                    ch.enableVibration(prefs.vibrate(c.id))
                    if (prefs.vibrate(c.id)) ch.vibrationPattern = longArrayOf(0, 250, 120, 250)
                }
                nm.createNotificationChannel(ch)
            }
            // old versions of this category's channel
            nm.notificationChannels.filter { it.id.startsWith(c.id + "_v") && it.id != current }.forEach { nm.deleteNotificationChannel(it.id) }
        }
    }

    private fun allowed(c: Category): Boolean {
        if (!prefs.enabled(c.id) || prefs.paused) return false
        if (Build.VERSION.SDK_INT >= 33 &&
            ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) return false
        return true
    }

    private fun open(pc: String?, tag: String?): PendingIntent {
        val intent = Intent(context, MainActivity::class.java).apply {
            flags = Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP
            if (pc != null) putExtra(EXTRA_PC, pc)
            if (tag != null) putExtra(EXTRA_SESSION, tag)
        }
        return PendingIntent.getActivity(context, "$pc|$tag".hashCode(), intent, PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)
    }

    // Only this PC's notifications are added or taken away; the other PCs' stay as they are.
    @Synchronized
    fun onState(pc: String, state: PcState) {
        val alerts = state.sessions.filter { it.alert }
        for (s in alerts) {
            val key = "$pc|${s.key.tag}"
            if (notified[key] == s.attentionKey) continue
            notified[key] = s.attentionKey
            postNeeds(pc, s, state.pcName)
        }
        val live = alerts.map { "$pc|${it.key.tag}" }.toSet()
        for (key in notified.keys.filter { it.startsWith("$pc|") && it !in live }) {
            nm.cancel(idFor(key))
            notified.remove(key)
        }
        save()
    }

    // An unpaired PC's alerts mean nothing now.
    @Synchronized
    fun forgetPc(pc: String) {
        for (key in notified.keys.filter { it.startsWith("$pc|") }) {
            nm.cancel(idFor(key))
            notified.remove(key)
        }
        save()
    }

    private fun save() = prefs.raw.edit().putString("notified", JSONObject(notified as Map<*, *>).toString()).apply()

    private fun postNeeds(pc: String, s: Session, pcName: String) {
        if (!allowed(NEEDS)) return
        val tag = s.key.tag
        val id = idFor("$pc|$tag")
        val title = if (s.state == "Asked") "✋ ${s.title} asked you something" else "✋ ${s.title} needs you"
        val text = s.attention ?: "Waiting for your input"
        val b = NotificationCompat.Builder(context, channelId(NEEDS))
            .setSmallIcon(R.drawable.ic_notify)
            .setContentTitle(title)
            .setContentText(text)
            .setStyle(NotificationCompat.BigTextStyle().bigText(text))
            .setSubText("${s.product} · $pcName")
            .setCategory(NotificationCompat.CATEGORY_MESSAGE)
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .setContentIntent(open(pc, tag))
            .setAutoCancel(true)
            .setOnlyAlertOnce(true)
            .setVisibility(NotificationCompat.VISIBILITY_PRIVATE)
            .setPublicVersion(
                NotificationCompat.Builder(context, channelId(NEEDS)).setSmallIcon(R.drawable.ic_notify)
                    .setContentTitle("A session needs you").setContentText("Unlock to see it").build(),
            )
        if (s.waiting && s.attentionKind == "permission" && prefs.quickAnswers) {
            b.addAction(answer("Allow", pc, tag, "1", id, 1))
            b.addAction(answer("Deny", pc, tag, "esc", id, 2))
        }
        if (s.state == "Asked" || (s.takesPrompt && !s.waiting)) {
            val input = RemoteInput.Builder(REPLY_KEY).setLabel("Reply to ${s.title}").build()
            val intent = Intent(context, ActionReceiver::class.java).setAction(ACTION_REPLY)
                .putExtra(EXTRA_PC, pc).putExtra(EXTRA_SESSION, tag).putExtra(EXTRA_NOTIFICATION, id)
            val pi = PendingIntent.getBroadcast(context, id + 3, intent, PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_MUTABLE)
            b.addAction(
                NotificationCompat.Action.Builder(R.drawable.ic_notify, "Reply", pi).addRemoteInput(input)
                    .setAuthenticationRequired(true).setAllowGeneratedReplies(false).build(),
            )
        }
        nm.notify(id, b.build())
    }

    private fun answer(label: String, pc: String, tag: String, key: String, id: Int, n: Int): NotificationCompat.Action {
        val intent = Intent(context, ActionReceiver::class.java).setAction(ACTION_ANSWER)
            .putExtra(EXTRA_PC, pc).putExtra(EXTRA_SESSION, tag).putExtra(EXTRA_KEYS, arrayOf(key)).putExtra(EXTRA_NOTIFICATION, id)
        val pi = PendingIntent.getBroadcast(context, id + n, intent, PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)
        // answering a prompt types into your PC: unlock the phone first
        return NotificationCompat.Action.Builder(R.drawable.ic_notify, label, pi).setAuthenticationRequired(true).build()
    }

    fun onEvent(pc: String, e: JSONObject) {
        val kind = e.optString("kind")
        val c = when (kind) { "finished" -> FINISHED; "limit" -> LIMIT; else -> return }
        if (!allowed(c)) return
        val tag = e.optJSONObject("session")?.let { "${it.optInt("pid")}:${it.optLong("procStart")}:${it.optString("id")}" }
        val b = NotificationCompat.Builder(context, channelId(c))
            .setSmallIcon(R.drawable.ic_notify)
            .setContentTitle(e.optString("title"))
            .setContentText(e.optString("text"))
            .setStyle(NotificationCompat.BigTextStyle().bigText(e.optString("text")))
            .setContentIntent(open(pc, tag))
            .setAutoCancel(true)
            .setVisibility(NotificationCompat.VISIBILITY_PRIVATE)
            .setPriority(if (c == LIMIT) NotificationCompat.PRIORITY_HIGH else NotificationCompat.PRIORITY_DEFAULT)
        val id = if (c == LIMIT) 900 + (pc.hashCode() and 0x3f) else 2000 + (("$pc|" + (tag ?: e.optString("id"))).hashCode() and 0xffffff)
        nm.notify(id, b.build())
    }

    fun serviceNotification(text: String): Notification =
        NotificationCompat.Builder(context, SERVICE_CHANNEL)
            .setSmallIcon(R.drawable.ic_notify)
            .setContentTitle("AI Announce")
            .setContentText(text)
            .setOngoing(true)
            .setSilent(true)
            .setContentIntent(open(null, null))
            .setPriority(NotificationCompat.PRIORITY_MIN)
            .build()

    fun cancel(id: Int) = nm.cancel(id)

    fun soundName(c: Category): String = when (val s = prefs.sound(c.id)) {
        null -> "Default"
        "" -> "None"
        else -> runCatching { RingtoneManager.getRingtone(context, Uri.parse(s))?.getTitle(context) }.getOrNull() ?: "Custom"
    }
}
