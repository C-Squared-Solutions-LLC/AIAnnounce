package com.csquaredsolutions.aiannounce.ui

import android.annotation.SuppressLint
import android.app.Activity
import android.content.Intent
import android.media.RingtoneManager
import android.net.Uri
import android.os.PowerManager
import android.provider.Settings
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.csquaredsolutions.aiannounce.App
import com.csquaredsolutions.aiannounce.BuildConfig
import com.csquaredsolutions.aiannounce.Login
import com.csquaredsolutions.aiannounce.PairingInfo
import com.csquaredsolutions.aiannounce.instant
import com.csquaredsolutions.aiannounce.net.Remote
import com.csquaredsolutions.aiannounce.notify.Notifier
import com.csquaredsolutions.aiannounce.objects
import org.json.JSONObject
import java.time.Instant

@Composable
fun SettingsScreen() {
    val context = LocalContext.current
    val activity = context as? MainActivity
    val app = App.of(context)
    val nav = LocalNav.current
    val prefs = app.prefs
    val state by app.remote.state.collectAsState()
    val status by app.remote.status.collectAsState()
    val act = rememberActions()
    var tick by remember { mutableIntStateOf(0) }
    var pickingFor by remember { mutableStateOf<Notifier.Category?>(null) }
    var switchTo by remember { mutableStateOf<Login?>(null) }
    var forget by remember { mutableStateOf<Login?>(null) }
    var restartPrompt by remember { mutableStateOf<Int?>(null) }
    var confirmUnpair by remember { mutableStateOf(false) }
    var devices by remember { mutableStateOf<List<JSONObject>>(emptyList()) }
    var extraHost by remember { mutableStateOf(app.remote.store.extraHost ?: "") }

    fun changed() { tick++; app.notifier.ensureChannels() }

    LaunchedEffect(status) {
        if (status == Remote.Status.Connected) runCatching { app.remote.requestArray("devices") }.getOrNull()?.let { devices = it.objects() }
    }

    val picker = rememberLauncherForActivityResult(ActivityResultContracts.StartActivityForResult()) { r ->
        val c = pickingFor ?: return@rememberLauncherForActivityResult
        pickingFor = null
        if (r.resultCode != Activity.RESULT_OK) return@rememberLauncherForActivityResult
        @Suppress("DEPRECATION")
        val uri: Uri? = r.data?.getParcelableExtra(RingtoneManager.EXTRA_RINGTONE_PICKED_URI)
        val default = RingtoneManager.getDefaultUri(RingtoneManager.TYPE_NOTIFICATION)
        prefs.setSound(c.id, when { uri == null -> ""; uri == default || uri.toString() == Settings.System.DEFAULT_NOTIFICATION_URI.toString() -> null; else -> uri.toString() })
        changed()
    }

    fun pickSound(c: Notifier.Category) {
        pickingFor = c
        val existing = when (val s = prefs.sound(c.id)) { null -> Settings.System.DEFAULT_NOTIFICATION_URI; "" -> null; else -> Uri.parse(s) }
        picker.launch(
            Intent(RingtoneManager.ACTION_RINGTONE_PICKER)
                .putExtra(RingtoneManager.EXTRA_RINGTONE_TYPE, RingtoneManager.TYPE_NOTIFICATION)
                .putExtra(RingtoneManager.EXTRA_RINGTONE_SHOW_DEFAULT, true)
                .putExtra(RingtoneManager.EXTRA_RINGTONE_SHOW_SILENT, true)
                .putExtra(RingtoneManager.EXTRA_RINGTONE_TITLE, "${c.name} sound")
                .putExtra(RingtoneManager.EXTRA_RINGTONE_EXISTING_URI, existing),
        )
    }

    Column(Modifier.fillMaxSize()) {
        TopBar("Settings", state?.pcName ?: app.remote.connection?.pc)
        @Suppress("UNUSED_EXPRESSION") tick
        Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).navigationBarsPadding().padding(bottom = 24.dp)) {

            Section("Phone notifications")
            val pausedUntil = prefs.pausedUntil
            if (prefs.paused) {
                Row(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                    Text(
                        if (pausedUntil == Long.MAX_VALUE) "Notifications are off" else "Notifications off until ${timeOf(Instant.ofEpochMilli(pausedUntil))}",
                        color = Palette.AmberText, modifier = Modifier.weight(1f),
                    )
                    OutlinedButton(onClick = { prefs.pausedUntil = 0; changed() }) { Text("Turn on") }
                }
            } else {
                Text("Snooze all", color = Palette.Soft, modifier = Modifier.padding(start = 16.dp, top = 8.dp))
                Row(Modifier.padding(horizontal = 16.dp, vertical = 4.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    for ((label, ms) in listOf("1 hour" to 3_600_000L, "8 hours" to 28_800_000L)) {
                        OutlinedButton(onClick = { prefs.pausedUntil = System.currentTimeMillis() + ms; changed() }) { Text(label) }
                    }
                    OutlinedButton(onClick = { prefs.pausedUntil = Long.MAX_VALUE; changed() }) { Text("Until I turn on") }
                }
            }
            SwitchRow("Silent", "Notifications arrive without sound or vibration", prefs.silent) { prefs.silent = it; changed() }
            for (c in Notifier.CATEGORIES) {
                SwitchRow(c.name, c.description, prefs.enabled(c.id)) { prefs.setEnabled(c.id, it); changed() }
                if (prefs.enabled(c.id) && !prefs.silent) {
                    ClickRow("Sound", app.notifier.soundName(c), indent = true) { pickSound(c) }
                    SwitchRow("Vibrate", null, prefs.vibrate(c.id), indent = true) { prefs.setVibrate(c.id, it); changed() }
                }
            }
            SwitchRow("Answer from notifications", "Allow / Deny and Reply buttons; the phone must be unlocked to use them", prefs.quickAnswers) { prefs.quickAnswers = it; changed() }
            ClickRow("Android notification settings", "Importance, lock screen, Do Not Disturb override") {
                context.startActivity(Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS).putExtra(Settings.EXTRA_APP_PACKAGE, context.packageName))
            }

            Section("Connection")
            ClickRow("Pair another PC", "Run sessions on several PCs: each keeps its own link, and alerts come from all of them") {
                app.pcs.pairAnother()
                nav.home()
            }
            SwitchRow("Stay connected in the background", "Alerts arrive within seconds. Shows a quiet ongoing notification.", prefs.keepConnected) {
                prefs.keepConnected = it
                if (it) App.startLink(context) else context.stopService(Intent(context, com.csquaredsolutions.aiannounce.notify.RemoteService::class.java))
                changed()
            }
            val pm = context.getSystemService(PowerManager::class.java)
            if (prefs.keepConnected && pm != null && !pm.isIgnoringBatteryOptimizations(context.packageName)) {
                ClickRow("Let it run in the background", "Battery optimization can cut the link while the phone sleeps") {
                    @SuppressLint("BatteryLife")
                    val i = Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, Uri.parse("package:${context.packageName}"))
                    context.startActivity(i)
                }
            }
            val conn = app.remote.connection
            if (conn != null) Text(
                "Addresses: ${conn.hosts.joinToString(", ")} · port ${conn.port}",
                color = Palette.Dim, fontSize = 13.sp, modifier = Modifier.padding(horizontal = 16.dp, vertical = 6.dp),
            )
            Row(Modifier.padding(horizontal = 16.dp), verticalAlignment = Alignment.CenterVertically) {
                OutlinedTextField(
                    value = extraHost, onValueChange = { extraHost = it.trim() }, singleLine = true,
                    label = { Text("Extra address (Tailscale name or IP)") }, modifier = Modifier.weight(1f),
                    isError = extraHost.isNotEmpty() && !PairingInfo.validHost(extraHost),
                )
                TextButton(onClick = {
                    app.remote.store.extraHost = extraHost.ifEmpty { null }
                    app.remote.reconnectNow()
                    changed()
                }) { Text("Save") }
            }

            Section("Security")
            if (activity?.lockAvailable() == true) {
                SwitchRow("App lock", "Fingerprint or screen lock to open, and again after a minute away", prefs.appLock) { prefs.appLock = it; changed() }
            } else {
                Text("Set a screen lock on this phone to use the app lock.", color = Palette.Dim, fontSize = 13.sp, modifier = Modifier.padding(16.dp))
            }
            SwitchRow("Hide from screenshots and Recents", null, prefs.hideInRecents) { prefs.hideInRecents = it; activity?.applySecureFlag(); changed() }

            val s = state
            if (s != null) {
                Section("On the PC")
                fun set(name: String, value: Boolean) = act.request("setting", "setSetting", args = { put("name", name); put("value", value) })
                SwitchRow("Desktop notifications", "Windows toasts when a session needs you", s.settings.notifications) { set("notifications", it) }
                SwitchRow("Desktop sound", "The chime when a session needs you", s.settings.sound) { set("sound", it) }
                SwitchRow("Announce finished", "Tell me when a working session finishes", s.settings.finishedNotify) { set("finishedNotify", it) }
                SwitchRow("Finished chime", null, s.settings.finishedSound) { set("finishedSound", it) }
                SwitchRow("Plan usage", "Show Claude, Codex and agy plan limits", s.settings.planUsage) { set("planUsage", it) }
                SwitchRow("Claude status-line feed", "Exact session and week numbers from Claude's status line", s.settings.claudeFeed) { set("claudeFeed", it) }
                SwitchRow("Hide idle sessions", null, s.settings.hideIdle) { set("hideIdle", it) }
                SwitchRow("Collapse the overlay", null, s.settings.collapsed) { set("collapsed", it) }
                SwitchRow("Show the overlay", null, s.settings.overlayVisible) { set("overlayVisible", it) }
                ClickRow("Restart idle Claude sessions", "Pick up a new login or version; sessions resume their conversation") { restartPrompt = -1 }

                Section("Claude login")
                if (s.logins.isEmpty()) Text(
                    "No saved logins yet. Each time you sign in to Claude Code on the PC (claude /login), AI Announce keeps that login, encrypted, so you can switch back to it here.",
                    color = Palette.Dim, fontSize = 13.sp, modifier = Modifier.padding(16.dp),
                )
                for (l in s.logins) {
                    Row(
                        Modifier.fillMaxWidth().clickable(enabled = !l.active) { switchTo = l }.padding(horizontal = 16.dp, vertical = 10.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Column(Modifier.weight(1f)) {
                            Text(l.title + if (l.active) "  ✓" else "", color = if (l.active) Palette.Accent else Palette.Text)
                            Text(
                                listOfNotNull(l.org, l.plan, if (l.expired) "sign in again on the PC" else null).joinToString(" · "),
                                color = if (l.expired) Palette.Hot else Palette.Dim, fontSize = 12.sp,
                            )
                        }
                        if (!l.active) TextButton(onClick = { forget = l }) { Text("Forget", color = Palette.Dim) }
                    }
                }
            }

            Section("Paired phones")
            for (d in devices) {
                val you = d.optBoolean("you")
                Text(
                    d.optString("name") + (if (you) " (this phone)" else "") + " · last seen " + timeOf(d.instant("lastSeen")),
                    color = Palette.Soft, fontSize = 14.sp, modifier = Modifier.padding(horizontal = 16.dp, vertical = 4.dp),
                )
            }
            Text("Remove other phones from the PC: Phone access → Paired phones.", color = Palette.Dim, fontSize = 12.sp, modifier = Modifier.padding(horizontal = 16.dp, vertical = 4.dp))
            ClickRow("Unpair from ${app.remote.name}", "Forgets this PC here and revokes this phone's token on it. Other PCs stay paired.") { confirmUnpair = true }

            Section("About")
            Text(
                "AI Announce for Android ${BuildConfig.VERSION_NAME}" + (s?.version?.let { " · PC $it" } ?: ""),
                color = Palette.Dim, fontSize = 13.sp, modifier = Modifier.padding(horizontal = 16.dp, vertical = 4.dp),
            )
            if (conn != null) Text(
                "PC key: ${conn.pin.take(16)}…",
                color = Palette.Faint, fontSize = 12.sp, modifier = Modifier.padding(horizontal = 16.dp),
            )
        }
    }

    switchTo?.let { l ->
        AlertDialog(
            onDismissRequest = { switchTo = null },
            title = { Text("Switch Claude to ${l.title}?") },
            text = { Text("New Claude sessions use it right away. Running ones keep the old login until they restart.") },
            confirmButton = {
                TextButton(onClick = {
                    switchTo = null
                    act.request("switch", "switchLogin", "Switched to ${l.title}", args = { put("id", l.id) }) { r ->
                        val n = r?.optInt("restartable") ?: 0
                        if (n > 0) restartPrompt = n
                    }
                }) { Text("Switch") }
            },
            dismissButton = { TextButton(onClick = { switchTo = null }) { Text("Cancel") } },
        )
    }
    restartPrompt?.let { n ->
        AlertDialog(
            onDismissRequest = { restartPrompt = null },
            title = { Text("Restart idle Claude sessions?") },
            text = {
                Text(
                    (if (n > 0) "$n idle Claude session${if (n == 1) "" else "s"} can restart now. " else "") +
                        "Each one exits and comes back with --resume, keeping its conversation. Working sessions are left alone.",
                )
            },
            confirmButton = {
                TextButton(onClick = {
                    restartPrompt = null
                    act.request("restart", "restartClaude", "Restarting idle Claude sessions")
                }) { Text("Restart") }
            },
            dismissButton = { TextButton(onClick = { restartPrompt = null }) { Text("Not now") } },
        )
    }
    forget?.let { l ->
        AlertDialog(
            onDismissRequest = { forget = null },
            title = { Text("Forget ${l.title}?") },
            text = { Text("Deletes the saved copy of this login from the PC. Sign in to it again with claude /login to bring it back.") },
            confirmButton = { TextButton(onClick = { forget = null; act.request("forget", "forgetLogin", "Forgotten", args = { put("id", l.id) }) }) { Text("Forget", color = Palette.Hot) } },
            dismissButton = { TextButton(onClick = { forget = null }) { Text("Cancel") } },
        )
    }
    if (confirmUnpair) AlertDialog(
        onDismissRequest = { confirmUnpair = false },
        title = { Text("Unpair from ${app.remote.name}?") },
        text = { Text("You'll need to scan a new pairing code on that PC to connect to it again.") },
        confirmButton = {
            TextButton(onClick = {
                confirmUnpair = false
                act.run("unpair", null, { runCatching { request("unpairSelf") }; null }) {
                    app.pcs.remove(app.remote)
                    if (!app.pcs.paired) context.stopService(Intent(context, com.csquaredsolutions.aiannounce.notify.RemoteService::class.java))
                    nav.home()
                }
            }) { Text("Unpair", color = Palette.Hot) }
        },
        dismissButton = { TextButton(onClick = { confirmUnpair = false }) { Text("Cancel") } },
    )
}

@Composable
private fun Section(title: String) {
    Spacer(Modifier.height(12.dp))
    HorizontalDivider(color = Palette.Border.copy(alpha = 0.5f))
    Text(title, color = Palette.Accent, fontWeight = FontWeight.SemiBold, fontSize = 14.sp, modifier = Modifier.padding(start = 16.dp, top = 14.dp, bottom = 4.dp))
}

@Composable
private fun SwitchRow(title: String, subtitle: String?, checked: Boolean, indent: Boolean = false, onChange: (Boolean) -> Unit) {
    Row(
        Modifier.fillMaxWidth().clickable { onChange(!checked) }.padding(start = if (indent) 40.dp else 16.dp, end = 16.dp, top = 8.dp, bottom = 8.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Column(Modifier.weight(1f)) {
            Text(title, color = Palette.Text)
            if (subtitle != null) Text(subtitle, color = Palette.Dim, fontSize = 12.sp)
        }
        Switch(checked = checked, onCheckedChange = onChange)
    }
}

@Composable
private fun ClickRow(title: String, subtitle: String?, indent: Boolean = false, onClick: () -> Unit) {
    Column(Modifier.fillMaxWidth().clickable(onClick = onClick).padding(start = if (indent) 40.dp else 16.dp, end = 16.dp, top = 12.dp, bottom = 12.dp)) {
        Text(title, color = Palette.Text)
        if (subtitle != null) Text(subtitle, color = Palette.Dim, fontSize = 12.sp)
    }
}

