package com.csquaredsolutions.aiannounce.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.csquaredsolutions.aiannounce.App
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.TextButton
import com.csquaredsolutions.aiannounce.Session
import com.csquaredsolutions.aiannounce.net.Remote
import kotlinx.coroutines.launch
import org.json.JSONObject
import java.time.Duration
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter

// Runs a request against the PC; failures show as a snackbar with the PC's reason.
class Actions(private val remote: Remote, private val launch: (suspend () -> Unit) -> Unit, private val say: (String) -> Unit) {
    val busy = mutableStateOf<String?>(null)

    fun run(label: String, done: String? = null, block: suspend Remote.() -> JSONObject?, then: (JSONObject?) -> Unit = {}) {
        if (busy.value != null) return
        busy.value = label
        launch {
            try {
                val r = remote.block()
                done?.let(say)
                then(r)
            } catch (e: Exception) {
                say(e.message ?: "That didn't work.")
            } finally {
                busy.value = null
            }
        }
    }

    fun request(label: String, action: String, done: String? = null, args: JSONObject.() -> Unit = {}, then: (JSONObject?) -> Unit = {}) =
        run(label, done, { request(action, JSONObject().apply(args)) }, then)
}

@Composable
fun rememberActions(): Actions {
    val app = App.of(LocalContext.current)
    val scope = rememberCoroutineScope()
    val snack = LocalSnack.current
    return remember {
        Actions(app.remote, { block -> scope.launch { block() } }, { msg -> scope.launch { snack.showSnackbar(msg) } })
    }
}

@Composable
fun TopBar(title: String, subtitle: String? = null, back: Boolean = true, background: Color = Palette.Header, actions: @Composable () -> Unit = {}) {
    val nav = LocalNav.current
    Row(
        Modifier.fillMaxWidth().background(background).statusBarsPadding().padding(horizontal = 4.dp, vertical = 4.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        if (back) IconButton(onClick = { nav.back() }) { Icon(Icons.AutoMirrored.Filled.ArrowBack, "Back", tint = Palette.Soft) }
        else Box(Modifier.size(12.dp))
        androidx.compose.foundation.layout.Column(Modifier.weight(1f)) {
            Text(title, color = Palette.Text, fontSize = 17.sp, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
            if (subtitle != null) Text(subtitle, color = Palette.Dim, fontSize = 12.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
        Row(horizontalArrangement = Arrangement.End, verticalAlignment = Alignment.CenterVertically) { actions() }
    }
}

@Composable
fun Dot(color: Color, size: Int = 9) {
    Box(Modifier.size(size.dp).clip(CircleShape).background(color))
}

private val clock = DateTimeFormatter.ofPattern("h:mm a").withZone(ZoneId.systemDefault())
private val dayClock = DateTimeFormatter.ofPattern("EEE h:mm a").withZone(ZoneId.systemDefault())

fun ago(t: Instant?, now: Instant = Instant.now()): String {
    if (t == null) return ""
    val s = Duration.between(t, now).seconds.coerceAtLeast(0)
    return when {
        s < 60 -> "${s}s"
        s < 3600 -> "${s / 60}m"
        s < 86400 -> "${s / 3600}h ${(s % 3600) / 60}m"
        else -> "${s / 86400}d"
    }
}

fun resetText(t: Instant?, now: Instant = Instant.now()): String {
    if (t == null) return ""
    val s = Duration.between(now, t).seconds
    if (s <= 0) return "resetting"
    val left = when {
        s < 3600 -> "${s / 60}m"
        s < 86400 -> "${s / 3600}h ${(s % 3600) / 60}m"
        else -> "${s / 86400}d ${(s % 86400) / 3600}h"
    }
    return "resets in $left (${if (s < 86400) clock.format(t) else dayClock.format(t)})"
}

fun timeOf(t: Instant?): String = t?.let { if (Duration.between(it, Instant.now()).toHours() < 20) clock.format(it) else dayClock.format(it) } ?: ""

fun bytes(n: Long): String {
    val g = n / 1073741824.0
    return if (g >= 10) "${g.toInt()}G" else String.format("%.1fG", g)
}

// What a session's processes use, the way the PC measures it: "412 MB · 3% CPU" (CPU once it's 1% or more)
fun usageText(s: Session): String? {
    val m = s.memory ?: return null
    val mem = if (m >= 1L shl 30) String.format("%.1f GB", m / 1073741824.0) else "${maxOf(1, m shr 20)} MB"
    val cpu = s.cpu?.takeIf { it >= 1 }?.let { " · ${it.toInt()}% CPU" } ?: ""
    return mem + cpu
}

// Confirms closing a session; the PC stops a running turn first, quits the CLI and closes its tab.
@Composable
fun CloseDialog(s: Session, act: Actions, done: () -> Unit) {
    val first = when {
        s.working -> "It's working: the turn is stopped first. "
        s.alert -> "It's waiting on you: that's dismissed first. "
        else -> ""
    }
    AlertDialog(
        onDismissRequest = done,
        title = { Text("Close ${s.title}?") },
        text = {
            Text("$first${s.product} quits and its terminal tab closes" + (usageText(s)?.let { ", freeing $it" } ?: "") +
                ". You can resume it later from Find a session.")
        },
        confirmButton = {
            TextButton(onClick = { done(); act.run("close", "Closing ${s.title}", { session("close", s.key) }) }) { Text("Close", color = Palette.Hot) }
        },
        dismissButton = { TextButton(onClick = done) { Text("Cancel") } },
    )
}
