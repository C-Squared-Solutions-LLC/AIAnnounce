package com.csquaredsolutions.aiannounce.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.Send
import androidx.compose.material.icons.filled.MoreVert
import androidx.compose.material.icons.filled.PlayCircle
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.FilterChip
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import coil.ImageLoader
import coil.compose.AsyncImage
import com.csquaredsolutions.aiannounce.App
import com.csquaredsolutions.aiannounce.ChatMessage
import com.csquaredsolutions.aiannounce.Media
import com.csquaredsolutions.aiannounce.Preset
import com.csquaredsolutions.aiannounce.Session
import com.csquaredsolutions.aiannounce.SessionKey
import com.csquaredsolutions.aiannounce.net.Remote
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import okhttp3.OkHttpClient
import org.json.JSONArray
import java.time.Instant

// Loaded chat: newest page plus any older pages fetched, oldest first.
private class ChatState {
    var messages by mutableStateOf<List<ChatMessage>>(emptyList())
    var cursor by mutableStateOf<Long?>(null)
    var note by mutableStateOf<String?>(null)
    var loaded by mutableStateOf(false)
    var loadingOlder by mutableStateOf(false)
    var error by mutableStateOf<String?>(null)

    suspend fun refresh(remote: Remote, key: SessionKey) {
        val p = try { remote.chat(key, null) } catch (e: Exception) { error = e.message; return }
        error = null
        note = p.note
        val first = p.messages.firstOrNull()?.id
        val at = if (first == null) -1 else messages.indexOfFirst { it.id == first }
        when {
            at >= 0 -> messages = messages.subList(0, at) + p.messages
            else -> { messages = p.messages; cursor = p.before }
        }
        if (!loaded) cursor = p.before
        loaded = true
    }

    suspend fun older(remote: Remote, key: SessionKey) {
        val before = cursor ?: return
        if (loadingOlder) return
        loadingOlder = true
        try {
            val p = remote.chat(key, before)
            val have = messages.map { it.id }.toHashSet()
            messages = p.messages.filter { it.id !in have } + messages
            cursor = p.before
        } catch (e: Exception) {
            error = e.message
        } finally {
            loadingOlder = false
        }
    }
}

@Composable
fun rememberImageLoader(): ImageLoader {
    val app = App.of(LocalContext.current)
    val pin = app.remote.connection?.pin
    return remember(pin) {
        ImageLoader.Builder(app).okHttpClient { app.remote.mediaClient() ?: OkHttpClient() }.crossfade(true).build()
    }
}

@Composable
fun SessionScreen(tag: String) {
    val app = App.of(LocalContext.current)
    val nav = LocalNav.current
    val state by app.remote.state.collectAsState()
    val status by app.remote.status.collectAsState()
    val key = remember(tag) { SessionKey.parse(tag) }
    val session = state?.sessions?.firstOrNull { it.key.tag == tag }
        ?: state?.sessions?.firstOrNull { key != null && it.key.pid == key.pid && it.key.id == key.id }
    val act = rememberActions()
    val chat = remember(tag) { ChatState() }
    val scope = rememberCoroutineScope()
    val list = rememberLazyListState()
    var now by remember { mutableStateOf(Instant.now()) }
    var menu by remember { mutableStateOf(false) }
    var confirmRestart by remember { mutableStateOf(false) }
    var confirmClose by remember { mutableStateOf(false) }
    val answer = remember(tag) { DialogState() }

    LaunchedEffect(Unit) { while (true) { delay(1000); now = Instant.now() } }
    // Re-read the chat when the session changes state, and on a timer while it works.
    LaunchedEffect(session?.key, session?.state, session?.since, session?.attentionKey, status) {
        val k = session?.key ?: return@LaunchedEffect
        if (status != Remote.Status.Connected) return@LaunchedEffect
        while (true) {
            chat.refresh(app.remote, k)
            delay(if (session.working) 3000 else 12000)
        }
    }
    // While it needs you, keep the terminal's dialog fresh: options, highlight, pictures it names.
    LaunchedEffect(session?.key, session?.waiting, session?.alert, session?.attentionKey, status) {
        val k = session?.key ?: return@LaunchedEffect
        if (status != Remote.Status.Connected || !(session.waiting || session.alert)) { answer.dialog = null; return@LaunchedEffect }
        while (true) {
            answer.refresh(app.remote, k)
            delay(if (session.waiting) 2500 else 10000)
        }
    }
    LaunchedEffect(session?.key) {
        val k = session?.key ?: return@LaunchedEffect
        answer.sendKeys(app.remote, k)
    }
    // Older pages load when you scroll to the top (reverse layout: the end of the list).
    LaunchedEffect(list.firstVisibleItemIndex, chat.messages.size) {
        val k = session?.key ?: return@LaunchedEffect
        val last = list.layoutInfo.visibleItemsInfo.lastOrNull()?.index ?: return@LaunchedEffect
        if (chat.cursor != null && last >= chat.messages.size - 3) chat.older(app.remote, k)
    }

    if (session == null) {
        Column(Modifier.fillMaxSize()) {
            TopBar("Session")
            Box(Modifier.fillMaxSize().padding(32.dp), contentAlignment = Alignment.Center) {
                Text(if (state == null) "Connecting…" else "This session has ended.", color = Palette.Dim)
            }
        }
        return
    }

    val loader = rememberImageLoader()
    Column(Modifier.fillMaxSize().imePadding()) {
        val model = session.model?.let { " · $it" + (session.effort?.let { e -> " · $e" } ?: "") } ?: ""
        TopBar(session.title, "${session.product}$model · ${stateText(session, now)}") {
            Dot(stateColor(session))
            Box {
                IconButton(onClick = { menu = true }) { Icon(Icons.Default.MoreVert, "More", tint = Palette.Soft) }
                DropdownMenu(expanded = menu, onDismissRequest = { menu = false }) {
                    DropdownMenuItem(text = { Text("Stop (Esc)") }, enabled = session.working, onClick = {
                        menu = false; act.run("stop", "Stopped", { session("stop", session.key) })
                    })
                    DropdownMenuItem(text = { Text("Restart…") }, enabled = session.canRestart, onClick = { menu = false; confirmRestart = true })
                    DropdownMenuItem(text = { Text(if (session.closing) "Closing…" else "Close session…") }, enabled = !session.closing, onClick = { menu = false; confirmClose = true })
                    DropdownMenuItem(text = { Text("Dismiss alert") }, enabled = session.alert, onClick = {
                        menu = false; act.run("dismiss", null, { session("dismiss", session.key) })
                    })
                    DropdownMenuItem(text = { Text("Reload chat") }, onClick = {
                        menu = false; scope.launch { chat.refresh(app.remote, session.key) }
                    })
                }
            }
        }

        // every picture in the chat, oldest first, then the question's own: what next/previous steps through
        val pictures = remember(chat.messages, answer.dialog) {
            (chat.messages.flatMap { it.media } + (answer.dialog?.media ?: emptyList())).filter { it.kind == "image" }.distinctBy { it.ref }
        }
        val view: (Media) -> Unit = { m -> nav.go(Screen.Viewer(m, if (m.kind == "image") pictures else listOf(m))) }
        if (session.alert || session.waiting) AnswerCard(session, answer, act, loader, view) {
            scope.launch { delay(800); chat.refresh(app.remote, session.key) }
        }
        session.pauseError?.let { Text(it, color = Palette.Hot, fontSize = 13.sp, modifier = Modifier.padding(horizontal = 12.dp)) }

        Box(Modifier.weight(1f).fillMaxWidth()) {
            when {
                !session.hasChat && chat.messages.isEmpty() -> Centered("No conversation file for this session yet.")
                !chat.loaded -> Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) { CircularProgressIndicator() }
                chat.messages.isEmpty() -> Centered(chat.note ?: chat.error ?: "Nothing said yet.")
                else -> LazyColumn(
                    state = list,
                    reverseLayout = true,
                    modifier = Modifier.fillMaxSize(),
                    contentPadding = PaddingValues(horizontal = 10.dp, vertical = 8.dp),
                    verticalArrangement = Arrangement.spacedBy(6.dp),
                ) {
                    items(foldSteps(chat.messages).asReversed(), key = { it.key }) { row ->
                        when (row) {
                            is ChatRow.Said -> Message(row.m, loader, view)
                            is ChatRow.Steps -> StepsFold(row, loader, view)
                        }
                    }
                    if (chat.loadingOlder) item { Box(Modifier.fillMaxWidth().padding(8.dp), contentAlignment = Alignment.Center) { CircularProgressIndicator(Modifier.size(20.dp)) } }
                    else if (chat.cursor == null) item { Text("Start of conversation", color = Palette.Faint, fontSize = 12.sp, modifier = Modifier.fillMaxWidth().padding(8.dp)) }
                }
            }
            chat.error?.let {
                Text(it, color = Palette.Hot, fontSize = 12.sp, modifier = Modifier.align(Alignment.TopCenter).background(Palette.Header).padding(6.dp))
            }
        }

        if (session.source == "Claude" && state?.presets?.isNotEmpty() == true) PresetRow(session, state!!.presets, act)
        Composer(session, act) { scope.launch { delay(800); chat.refresh(app.remote, session.key); list.animateScrollToItem(0) } }
    }

    if (confirmClose) CloseDialog(session, act) { confirmClose = false }
    if (confirmRestart) AlertDialog(
        onDismissRequest = { confirmRestart = false },
        title = { Text("Restart ${session.title}?") },
        text = { Text("Exits Claude in that terminal and starts it again with --resume, so the conversation carries on. Use it after switching logins or to pick up a new version.") },
        confirmButton = { TextButton(onClick = { confirmRestart = false; act.run("restart", "Restarting", { session("restart", session.key) }) }) { Text("Restart") } },
        dismissButton = { TextButton(onClick = { confirmRestart = false }) { Text("Cancel") } },
    )
}

// One chip per model preset; the session's current one is filled. Tapping types its commands into
// the terminal on the PC, so it only goes while the session is idle.
@Composable
@OptIn(androidx.compose.material3.ExperimentalMaterial3Api::class)
private fun PresetRow(s: Session, presets: List<Preset>, act: Actions) {
    val idle = s.takesPrompt && !s.paused && !s.switching && !s.closing && !s.restarting && act.busy.value == null
    Row(
        Modifier.fillMaxWidth().background(Palette.Header).padding(start = 12.dp, end = 8.dp, top = 6.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(6.dp),
    ) {
        Text(
            when {
                s.switching -> "Switching…"
                !s.takesPrompt -> "Model · switch when idle"
                else -> "Model"
            },
            color = Palette.Faint, fontSize = 12.sp, modifier = Modifier.weight(1f),
        )
        for (p in presets) {
            val on = p.name == s.preset
            FilterChip(
                selected = on,
                onClick = { act.run("preset", "Switched to ${p.name}", { session("preset", s.key) { put("name", p.name) } }) },
                label = { Text(p.name, fontSize = 13.sp) },
                enabled = idle,
            )
        }
    }
}

@Composable
private fun Centered(text: String) {
    Box(Modifier.fillMaxSize().padding(32.dp), contentAlignment = Alignment.Center) { Text(text, color = Palette.Dim) }
}

@Composable
private fun Composer(s: Session, act: Actions, sent: () -> Unit) {
    var text by remember(s.key) { mutableStateOf("") }
    val busy = act.busy.value == "send"
    val hint = when {
        s.paused -> "Paused. Press Play first"
        s.takesPrompt -> "Message ${s.title}"
        s.takesQueued -> "Queue a message for after this turn"
        s.waiting -> "Answer the prompt above first"
        else -> "Working… stop it to type"
    }
    Row(
        Modifier.fillMaxWidth().background(Palette.Header).navigationBarsPadding().padding(8.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        OutlinedTextField(
            value = text,
            onValueChange = { if (it.length <= 8000) text = it },
            placeholder = { Text(hint, maxLines = 1) },
            modifier = Modifier.weight(1f),
            maxLines = 5,
        )
        IconButton(
            onClick = {
                val t = text.trim()
                val done = if (s.takesPrompt) null else "Queued. Claude sends it when this turn ends."
                act.run("send", done, { session("send", s.key) { put("text", t) } }) { text = ""; sent() }
            },
            enabled = text.isNotBlank() && (s.takesPrompt || s.takesQueued) && !s.paused && !busy,
        ) {
            if (busy) CircularProgressIndicator(Modifier.size(20.dp))
            else Icon(Icons.AutoMirrored.Filled.Send, "Send", tint = if (s.takesPrompt || s.takesQueued) Palette.Accent else Palette.Faint)
        }
    }
}

// Tool calls, their output and system notes are for the machine; a run of them folds into one line.
private val machineRoles = setOf("tool", "result", "system")

private sealed interface ChatRow {
    val key: String
    data class Said(val m: ChatMessage) : ChatRow { override val key get() = m.id }
    data class Steps(val items: List<ChatMessage>) : ChatRow { override val key get() = "steps-" + items.first().id }
}

private fun foldSteps(messages: List<ChatMessage>): List<ChatRow> {
    val rows = ArrayList<ChatRow>()
    var run = ArrayList<ChatMessage>()
    fun flush() { if (run.isNotEmpty()) { rows.add(ChatRow.Steps(run)); run = ArrayList() } }
    for (m in messages) {
        if (m.role in machineRoles) run.add(m) else { flush(); rows.add(ChatRow.Said(m)) }
    }
    flush()
    return rows
}

@Composable
private fun StepsFold(row: ChatRow.Steps, loader: ImageLoader, open: (Media) -> Unit) {
    var expanded by remember(row.key) { mutableStateOf(false) }
    val calls = row.items.filter { it.role == "tool" }
    val names = calls.mapNotNull { it.tool }.distinct()
    val failed = row.items.any { it.error }
    val media = row.items.flatMap { it.media }
    val summary = buildString {
        append(if (calls.isEmpty()) "${row.items.size} note" + (if (row.items.size == 1) "" else "s") else "${calls.size} step" + (if (calls.size == 1) "" else "s"))
        if (names.isNotEmpty()) append(" · ").append(names.take(3).joinToString(", ")).append(if (names.size > 3) " +${names.size - 3}" else "")
        if (failed) append(" · failed")
    }
    Column(Modifier.fillMaxWidth()) {
        Row(
            Modifier.clip(RoundedCornerShape(8.dp)).clickable { expanded = !expanded }.padding(horizontal = 4.dp, vertical = 4.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Text(if (expanded) "▾ " else "▸ ", color = Palette.Faint, fontSize = 12.sp)
            Text(summary, color = if (failed) Palette.Hot else Palette.Faint, fontSize = 12.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
        if (expanded) {
            Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                for (m in row.items) Message(m, loader, open)
            }
        } else if (media.isNotEmpty()) {
            // pictures stay in view even when the steps that made them are folded
            Row(Modifier.horizontalScroll(rememberScrollState()).padding(top = 4.dp), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                for (x in media) MediaThumb(x, loader) { open(x) }
            }
        }
    }
}

@Composable
private fun Message(m: ChatMessage, loader: ImageLoader, open: (Media) -> Unit) {
    val user = m.role == "user"
    val tool = m.role in machineRoles || m.tool != null
    var expanded by remember(m.id) { mutableStateOf(false) }
    Column(Modifier.fillMaxWidth(), horizontalAlignment = if (user) Alignment.End else Alignment.Start) {
        Column(
            Modifier
                .widthIn(max = if (tool) 1000.dp else 340.dp)
                .clip(RoundedCornerShape(10.dp))
                .background(
                    when {
                        user -> Palette.UserBubble
                        tool -> Color(26, 26, 31)
                        else -> Color.Transparent
                    },
                )
                .clickable(enabled = tool) { expanded = !expanded }
                .padding(horizontal = if (tool || user) 10.dp else 2.dp, vertical = 6.dp),
        ) {
            if (tool) Text(
                (if (m.error) "✗ " else "▸ ") + (m.tool ?: if (m.role == "system") "note" else "output"),
                color = if (m.error) Palette.Hot else Palette.Shell, fontSize = 12.sp, fontWeight = FontWeight.SemiBold,
            )
            if (!tool && !user && m.text != null) MarkdownText(m.text)
            else m.text?.let {
                SelectionContainer {
                    Text(
                        it,
                        color = if (tool) Palette.Dim else Palette.Text,
                        fontSize = if (tool) 12.sp else 15.sp,
                        fontFamily = if (tool) FontFamily.Monospace else FontFamily.Default,
                        maxLines = if (tool && !expanded) 6 else Int.MAX_VALUE,
                        overflow = TextOverflow.Ellipsis,
                        lineHeight = if (tool) 16.sp else 21.sp,
                    )
                }
            }
            if (m.media.isNotEmpty()) {
                Spacer(Modifier.height(6.dp))
                Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    for (media in m.media) MediaThumb(media, loader) { open(media) }
                }
            }
        }
        if (m.at != null && !tool) Text(timeOf(m.at), color = Palette.Faint, fontSize = 10.sp, modifier = Modifier.padding(horizontal = 4.dp))
    }
}

@Composable
fun MediaThumb(media: Media, loader: ImageLoader, width: Int = 150, height: Int = 110, open: () -> Unit) {
    val app = App.of(LocalContext.current)
    Box(
        Modifier.size(width = width.dp, height = height.dp).clip(RoundedCornerShape(8.dp)).background(Color(12, 12, 14)).clickable(onClick = open),
        contentAlignment = Alignment.Center,
    ) {
        if (media.kind == "image") AsyncImage(
            model = app.remote.mediaUrl(media.ref), imageLoader = loader, contentDescription = media.name,
            contentScale = ContentScale.Crop, modifier = Modifier.fillMaxSize(),
        ) else Column(horizontalAlignment = Alignment.CenterHorizontally) {
            Icon(Icons.Default.PlayCircle, "Play", tint = Palette.Soft, modifier = Modifier.size(40.dp))
            Text(media.name, color = Palette.Dim, fontSize = 11.sp, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.width(130.dp).padding(top = 4.dp))
        }
    }
}
