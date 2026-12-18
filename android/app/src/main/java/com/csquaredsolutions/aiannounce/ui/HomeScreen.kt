package com.csquaredsolutions.aiannounce.ui

import androidx.compose.runtime.key
import androidx.compose.material3.FilterChip
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Add
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.Pause
import androidx.compose.material.icons.filled.PlayArrow
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material.icons.filled.Search
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material.icons.filled.Stop
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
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
import com.csquaredsolutions.aiannounce.Limit
import com.csquaredsolutions.aiannounce.Machine
import com.csquaredsolutions.aiannounce.PcState
import com.csquaredsolutions.aiannounce.Session
import com.csquaredsolutions.aiannounce.Usage
import com.csquaredsolutions.aiannounce.net.Remote
import kotlinx.coroutines.delay
import java.time.Instant

// With two or more PCs paired: one chip each, lit for the PC on screen, with its link's colour and
// how many of its sessions need you. The others stay connected, so their counts stay live.
@OptIn(androidx.compose.material3.ExperimentalMaterial3Api::class)
@Composable
private fun PcChips() {
    val app = App.of(LocalContext.current)
    val nav = LocalNav.current
    val pcs by app.pcs.list.collectAsState()
    if (pcs.size < 2) return
    Row(
        Modifier.fillMaxWidth().background(Palette.Header).horizontalScroll(rememberScrollState()).padding(horizontal = 12.dp).padding(bottom = 6.dp),
        horizontalArrangement = Arrangement.spacedBy(8.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        for (r in pcs) key(r.id) {
            val st by r.status.collectAsState()
            val s by r.state.collectAsState()
            val alerts = s?.alerts?.size ?: 0
            FilterChip(
                selected = r == app.remote,
                onClick = { if (r != app.remote) { nav.home(); app.pcs.select(r) } },
                leadingIcon = { Dot(when (st) { Remote.Status.Connected -> Palette.Ok; Remote.Status.Connecting -> Palette.Amber; else -> Palette.Hot }) },
                label = { Text(r.name + if (alerts > 0) "  ✋$alerts" else "", maxLines = 1) },
            )
        }
        TextButton(onClick = { app.pcs.pairAnother() }) { Text("+ PC") }
    }
}

@Composable
fun HomeScreen() {
    val app = App.of(LocalContext.current)
    val nav = LocalNav.current
    val state by app.remote.state.collectAsState()
    val status by app.remote.status.collectAsState()
    val detail by app.remote.detail.collectAsState()
    val machine by app.remote.machine.collectAsState()
    val act = rememberActions()
    var now by remember { mutableStateOf(Instant.now()) }
    var confirmStop by remember { mutableStateOf(false) }
    var showIdle by remember { mutableStateOf(false) }
    var closeTarget by remember { mutableStateOf<Session?>(null) }
    LaunchedEffect(Unit) { while (true) { delay(1000); now = Instant.now() } }

    val s = state
    val limitHit = s?.limitHits?.isNotEmpty() == true
    Column(Modifier.fillMaxSize().background(if (limitHit) Palette.LimitBackground else Palette.Background)) {
        TopBar(
            title = s?.pcName ?: app.remote.connection?.pc ?: "AI Announce",
            subtitle = when (status) {
                Remote.Status.Connected -> "Connected" + (s?.version?.let { " · AI Announce $it" } ?: "")
                Remote.Status.Connecting -> "Connecting…"
                Remote.Status.Offline -> detail ?: "Offline"
                Remote.Status.Unpaired -> "Not paired"
            },
            back = false,
            background = if (limitHit) Palette.LimitHeader else Palette.Header,
        ) {
            Dot(
                when (status) {
                    Remote.Status.Connected -> Palette.Ok
                    Remote.Status.Connecting -> Palette.Amber
                    else -> Palette.Hot
                },
            )
            if (status != Remote.Status.Connected) IconButton(onClick = { app.remote.reconnectNow(); App.startLink(app) }) {
                Icon(Icons.Default.Refresh, "Reconnect", tint = Palette.Soft)
            }
            if (status == Remote.Status.Connected) {
                IconButton(onClick = { nav.go(Screen.FindSession) }) { Icon(Icons.Default.Search, "Find a session", tint = Palette.Soft) }
                IconButton(onClick = { nav.go(Screen.NewSession) }) { Icon(Icons.Default.Add, "New session", tint = Palette.Soft) }
            }
            IconButton(onClick = { nav.go(Screen.Settings) }) { Icon(Icons.Default.Settings, "Settings", tint = Palette.Soft) }
        }
        PcChips()

        if (s == null) {
            Box(Modifier.fillMaxSize().padding(32.dp), contentAlignment = Alignment.Center) {
                Text(
                    if (status == Remote.Status.Connected) "Waiting for the PC…" else detail ?: "Connecting to your PC…",
                    color = Palette.Dim,
                )
            }
            return@Column
        }

        val sorted = s.sessions.sortedWith(
            compareByDescending<Session> { it.alert }.thenByDescending { it.working }.thenByDescending { it.since ?: Instant.EPOCH },
        )
        val hidden = if (s.settings.hideIdle && !showIdle) sorted.count { !it.alert && !it.working && !it.paused } else 0
        val shown = if (hidden > 0) sorted.filter { it.alert || it.working || it.paused } else sorted

        LazyColumn(
            Modifier.fillMaxSize(),
            contentPadding = PaddingValues(start = 12.dp, end = 12.dp, top = 10.dp, bottom = 96.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            if (limitHit) item { LimitBanner(s, act) }
            machine?.let { m -> item { MachineStrip(m) } }
            item { ActionRow(s, act) { confirmStop = true } }
            if (s.pauseError != null) item { Text(s.pauseError, color = Palette.Hot, fontSize = 13.sp) }
            if (s.usage.isNotEmpty()) item { UsageCard(s.usage, s.settings.pauseChoices, act, now) }
            if (s.sessions.isEmpty()) item { Text("No AI sessions running on ${s.pcName}.", color = Palette.Dim, modifier = Modifier.padding(8.dp)) }
            items(shown, key = { it.key.tag }) { session -> SessionCard(session, now, close = { closeTarget = session }) { nav.go(Screen.Session(session.key.tag)) } }
            if (hidden > 0) item {
                TextButton(onClick = { showIdle = true }) { Text("Show $hidden idle session${if (hidden == 1) "" else "s"}") }
            }
        }
    }

    if (confirmStop) AlertDialog(
        onDismissRequest = { confirmStop = false },
        title = { Text("Stop everything?") },
        text = { Text("Presses Esc in every working session on ${s?.pcName ?: "the PC"}. Background commands they started keep running.") },
        confirmButton = {
            TextButton(onClick = { confirmStop = false; act.request("stop", "stopAll", "Stopped") }) { Text("Stop all", color = Palette.Hot) }
        },
        dismissButton = { TextButton(onClick = { confirmStop = false }) { Text("Cancel") } },
    )
    closeTarget?.let { target -> CloseDialog(target, act) { closeTarget = null } }
}

@Composable
private fun LimitBanner(s: PcState, act: Actions) {
    val hit = s.limitHits.first()
    Column(
        Modifier.fillMaxWidth().clip(RoundedCornerShape(10.dp)).background(Palette.LimitHeader).padding(14.dp),
        verticalArrangement = Arrangement.spacedBy(6.dp),
    ) {
        Text("⛔ ${hit.name} ${hit.label} at ${hit.percent.toInt()}%", color = Color.White, fontWeight = FontWeight.Bold, fontSize = 16.sp)
        Text(
            "It passed your pause-at ${hit.threshold}%, so working sessions were paused. Press Play to carry on anyway, or switch Claude login in Settings.",
            color = Color(255, 220, 220), fontSize = 13.sp,
        )
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            FilledTonalButton(onClick = { act.request("dismiss", "dismissLimit") }) { Text("Dismiss") }
        }
    }
}

@Composable
private fun MachineStrip(m: Machine) {
    Row(
        Modifier.fillMaxWidth().clip(RoundedCornerShape(10.dp)).background(Palette.Card).padding(horizontal = 12.dp, vertical = 8.dp),
        horizontalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        Metric("CPU", m.cpu?.let { "${it.toInt()}%" } ?: "–", ((m.cpu ?: 0.0) / 100).toFloat(), Modifier.weight(1f))
        if (m.memTotal > 0) Metric("RAM", bytes(m.memUsed), (m.memUsed.toDouble() / m.memTotal).toFloat(), Modifier.weight(1f))
        if (m.gpuTotal > 0) Metric("GPU", bytes(m.gpuUsed), (m.gpuUsed.toDouble() / m.gpuTotal).toFloat(), Modifier.weight(1f))
    }
}

@Composable
private fun ActionRow(s: PcState, act: Actions, stopAll: () -> Unit) {
    val paused = s.pausedCount > 0
    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        FilledTonalButton(onClick = { act.request("pause", "pauseToggle") }, enabled = !s.pauseChanging, modifier = Modifier.weight(1f)) {
            Icon(if (paused) Icons.Default.PlayArrow else Icons.Default.Pause, null)
            Spacer(Modifier.width(4.dp))
            Text(if (paused) "Play (${s.pausedCount})" else "Pause all", maxLines = 1)
        }
        FilledTonalButton(onClick = stopAll, enabled = s.working > 0, modifier = Modifier.weight(1f)) {
            Icon(Icons.Default.Stop, null, tint = if (s.working > 0) Palette.Hot else Palette.Faint)
            Spacer(Modifier.width(4.dp))
            Text("Stop all", maxLines = 1)
        }
    }
}

@Composable
private fun UsageCard(usage: List<Usage>, choices: List<Int>, act: Actions, now: Instant) {
    Column(
        Modifier.fillMaxWidth().clip(RoundedCornerShape(10.dp)).background(Palette.Card).padding(12.dp),
        verticalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text("Plan usage", color = Palette.Soft, fontWeight = FontWeight.SemiBold, modifier = Modifier.weight(1f))
            Text("Refresh", color = Palette.Accent, fontSize = 13.sp, modifier = Modifier.clickable { act.request("refresh", "refreshUsage", "Refreshing usage") })
        }
        for (u in usage) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(u.name, color = providerColor(u.provider), fontWeight = FontWeight.SemiBold, fontSize = 14.sp)
                if (u.plan != null) Text("  ${u.plan}", color = Palette.Dim, fontSize = 12.sp)
            }
            if (u.message != null && u.limits.none { it.available }) Text(u.message, color = Palette.Dim, fontSize = 12.sp)
            for (l in u.limits.filter { it.available }) LimitRow(u, l, choices, act, now)
        }
    }
}

@Composable
private fun LimitRow(u: Usage, l: Limit, choices: List<Int>, act: Actions, now: Instant) {
    var menu by remember { mutableStateOf(false) }
    Column {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(l.label, color = Palette.Soft, fontSize = 13.sp, modifier = Modifier.width(92.dp), maxLines = 1, overflow = TextOverflow.Ellipsis)
            Bar((l.percent / 100).toFloat(), Modifier.weight(1f))
            Text(" ${l.percent.toInt()}%", color = if (l.critical) Palette.Hot else if (l.warning) Palette.Amber else Palette.Soft, fontSize = 13.sp, modifier = Modifier.width(44.dp))
            Box {
                Text(
                    l.pauseAt?.let { "pause $it%" } ?: "pause off",
                    color = if (l.pauseAt != null) Palette.AmberText else Palette.Faint,
                    fontSize = 12.sp,
                    modifier = Modifier.clip(RoundedCornerShape(6.dp)).clickable { menu = true }.padding(horizontal = 6.dp, vertical = 2.dp),
                )
                DropdownMenu(expanded = menu, onDismissRequest = { menu = false }) {
                    Text("Pause everything at", color = Palette.Dim, fontSize = 12.sp, modifier = Modifier.padding(horizontal = 12.dp, vertical = 4.dp))
                    DropdownMenuItem(text = { Text("Off" + if (l.pauseAt == null) "  ✓" else "") }, onClick = {
                        menu = false
                        act.request("pauseAt", "setPauseAt", args = { put("provider", u.provider); put("label", l.label); put("percent", org.json.JSONObject.NULL) })
                    })
                    for (c in choices) DropdownMenuItem(text = { Text("$c%" + if (l.pauseAt == c) "  ✓" else "") }, onClick = {
                        menu = false
                        act.request("pauseAt", "setPauseAt", args = { put("provider", u.provider); put("label", l.label); put("percent", c) })
                    })
                }
            }
        }
        if (l.resetsAt != null) Text(resetText(l.resetsAt, now), color = Palette.Faint, fontSize = 11.sp, modifier = Modifier.padding(start = 92.dp))
    }
}

fun stateColor(s: Session) = when {
    s.paused -> Palette.Faint
    s.alert || s.waiting || s.state == "Asked" -> Palette.Amber
    s.working -> Palette.Accent
    s.backgroundOnly -> Palette.Shell
    else -> Palette.Ok
}

fun stateText(s: Session, now: Instant): String = when {
    s.paused -> s.pauseLabel ?: "Paused"
    s.restarting -> "Restarting…"
    else -> s.statusText.ifEmpty { s.state } + (s.since?.let { " · ${ago(it, now)}" } ?: "")
}

@Composable
private fun SessionCard(s: Session, now: Instant, close: () -> Unit, open: () -> Unit) {
    val border = if (s.alert) Palette.Amber else Palette.Border
    Column(
        Modifier.fillMaxWidth().clip(RoundedCornerShape(10.dp)).background(if (s.alert) Color(48, 40, 22) else Palette.Card)
            .border(1.dp, border.copy(alpha = if (s.alert) 0.8f else 0.4f), RoundedCornerShape(10.dp))
            .clickable(onClick = open).padding(12.dp),
        verticalArrangement = Arrangement.spacedBy(4.dp),
    ) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Dot(stateColor(s))
            Spacer(Modifier.width(8.dp))
            Text(s.title, color = Palette.Text, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f))
            Chip(s.product, providerColor(s.source))
            if (s.closing) Text("  closing…", color = Palette.Faint, fontSize = 12.sp)
            else IconButton(onClick = close, modifier = Modifier.padding(start = 2.dp).size(28.dp)) {
                Icon(Icons.Default.Close, "Close ${s.title}", tint = Palette.Faint, modifier = Modifier.size(18.dp))
            }
        }
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(stateText(s, now), color = stateColor(s), fontSize = 13.sp, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f))
            usageText(s)?.let { Text(it, color = if ((s.cpu ?: 0.0) >= 25) Palette.Amber else Palette.Faint, fontSize = 12.sp, maxLines = 1) }
        }
        if (s.alert && s.attention != null) Text("✋ ${s.attention}", color = Palette.AmberText, fontSize = 13.sp, maxLines = 3, overflow = TextOverflow.Ellipsis)
        else if (s.activity != null) Text(s.activity, color = Palette.Dim, fontSize = 12.sp, maxLines = 2, overflow = TextOverflow.Ellipsis)
        if (s.items.isNotEmpty()) Text(
            s.items.take(3).joinToString(" · ") { (if (it.kind == "Agent") "◆ " else "▸ ") + it.label } + if (s.items.size > 3) " +${s.items.size - 3}" else "",
            color = Palette.Faint, fontSize = 12.sp, maxLines = 1, overflow = TextOverflow.Ellipsis,
        )
        Text(s.project.ifEmpty { s.cwd }, color = Palette.Faint, fontSize = 11.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
    }
}
