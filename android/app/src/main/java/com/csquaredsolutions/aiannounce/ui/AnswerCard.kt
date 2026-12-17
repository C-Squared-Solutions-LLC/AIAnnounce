package com.csquaredsolutions.aiannounce.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.Send
import androidx.compose.material.icons.filled.ExpandLess
import androidx.compose.material.icons.filled.ExpandMore
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import coil.ImageLoader
import com.csquaredsolutions.aiannounce.Dialog
import com.csquaredsolutions.aiannounce.Media
import com.csquaredsolutions.aiannounce.Session
import com.csquaredsolutions.aiannounce.SessionKey
import com.csquaredsolutions.aiannounce.net.Remote
import kotlinx.coroutines.channels.Channel
import org.json.JSONArray

// What the session's terminal shows in its dialog area, refreshed on a timer and after every key.
// Keys go through a queue, so quick taps are sent in order instead of being dropped.
class DialogState {
    var dialog by mutableStateOf<Dialog?>(null)
    var error by mutableStateOf<String?>(null)
    var queued by mutableIntStateOf(0)
    private val keys = Channel<List<String>>(Channel.UNLIMITED)

    fun press(vararg k: String) {
        queued++
        keys.trySend(k.toList())
    }

    suspend fun refresh(remote: Remote, key: SessionKey) {
        try {
            dialog = Dialog.parse(remote.session("screen", key))
            error = null
        } catch (e: Exception) {
            error = e.message
        }
    }

    // Runs for as long as the session screen is open.
    suspend fun sendKeys(remote: Remote, key: SessionKey) {
        for (batch in keys) {
            try {
                Dialog.parse(remote.session("keys", key) { put("keys", JSONArray(batch)) })?.let { dialog = it }
                error = null
            } catch (e: Exception) {
                error = e.message
            } finally {
                queued--
            }
        }
    }
}

private fun heading(s: Session) = when (s.attentionKind) {
    "permission" -> "Permission needed"
    "question" -> "Question for you"
    "plan" -> "Plan to approve"
    "input" -> "Needs your input"
    "asked" -> "Asked you"
    else -> "Waiting for you"
}

@Composable
fun AnswerCard(s: Session, state: DialogState, act: Actions, loader: ImageLoader, open: (Media) -> Unit, sent: () -> Unit) {
    val d = state.dialog
    var expanded by remember(s.attentionKey) { mutableStateOf(true) }
    var showKeys by remember(s.attentionKey) { mutableStateOf(false) }
    var pick by remember(s.attentionKey) { mutableStateOf<Int?>(null) }
    var answer by remember(s.attentionKey) { mutableStateOf("") }
    val answerFocus = remember { FocusRequester() }
    val busy = act.busy.value == "choose"
    // Claude's own question text is complete in the conversation; other prompts read best off the screen.
    val text = when (s.attentionKind) {
        "question", "asked" -> s.attention ?: d?.text
        else -> d?.text?.takeIf { it.isNotBlank() } ?: s.attention
    } ?: "Waiting for you"
    val maxHeight = (LocalConfiguration.current.screenHeightDp * 0.62f).dp

    fun reply(r: org.json.JSONObject?) {
        Dialog.parse(r)?.let { state.dialog = it }
        sent()
    }

    Column(Modifier.fillMaxWidth().background(Color(44, 37, 20))) {
        Row(
            Modifier.fillMaxWidth().clickable { expanded = !expanded }.padding(horizontal = 12.dp, vertical = 8.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Text("✋ " + heading(s), color = Palette.AmberText, fontSize = 14.sp, fontWeight = FontWeight.SemiBold, modifier = Modifier.weight(1f))
            Icon(if (expanded) Icons.Default.ExpandLess else Icons.Default.ExpandMore, if (expanded) "Collapse" else "Expand", tint = Palette.Soft)
        }
        if (!expanded) {
            Text(text, color = Palette.Text, fontSize = 13.sp, maxLines = 1, overflow = TextOverflow.Ellipsis,
                modifier = Modifier.padding(start = 12.dp, end = 12.dp, bottom = 8.dp))
            return@Column
        }
        Column(
            Modifier.heightIn(max = maxHeight).verticalScroll(rememberScrollState()).padding(start = 12.dp, end = 12.dp, bottom = 12.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            SelectionContainer { Text(text, color = Palette.Text, fontSize = 15.sp, lineHeight = 21.sp) }

            if (d != null && d.media.isNotEmpty()) {
                Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    for (m in d.media) MediaThumb(m, loader, width = 220, height = 160) { open(m) }
                }
            }

            if (s.waiting && d != null && d.options.isNotEmpty()) {
                Text("Tap an answer, then Send.", color = Palette.Dim, fontSize = 12.sp)
                // In Claude's questions the last option is the free-text one: tapping it goes to the answer box.
                val freeText = if (s.attentionKind == "question") d.options.last().n else null
                for (o in d.options) {
                    val picked = pick == o.n
                    Row(
                        Modifier
                            .fillMaxWidth()
                            .clip(RoundedCornerShape(8.dp))
                            .background(if (picked) Color(86, 68, 24) else Color(34, 30, 20))
                            .border(1.dp, if (picked) Palette.AmberText else Color(70, 60, 36), RoundedCornerShape(8.dp))
                            .clickable {
                                if (o.n == freeText) { pick = null; answerFocus.requestFocus() } else pick = if (picked) null else o.n
                            }
                            .padding(10.dp),
                    ) {
                        Text("${o.n}", color = Palette.AmberText, fontSize = 15.sp, fontWeight = FontWeight.Bold, modifier = Modifier.width(24.dp))
                        Column(Modifier.weight(1f)) {
                            Text(if (o.n == freeText) "Your own answer" else o.label, color = Palette.Text, fontSize = 15.sp, fontWeight = FontWeight.SemiBold)
                            if (o.n == freeText) Text("Type it in the box below.", color = Palette.Dim, fontSize = 13.sp)
                            if (o.description.isNotBlank()) Text(o.description, color = Palette.Dim, fontSize = 13.sp, lineHeight = 18.sp)
                            if (o.selected) Text("highlighted in the terminal", color = Palette.Faint, fontSize = 11.sp)
                        }
                    }
                }
            }

            if (s.waiting && s.attentionKind == "question") {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    OutlinedTextField(
                        value = answer,
                        onValueChange = { if (it.length <= 2000) answer = it },
                        placeholder = { Text("Or type your own answer") },
                        modifier = Modifier.weight(1f).focusRequester(answerFocus),
                        maxLines = 4,
                    )
                    IconButton(
                        onClick = { act.run("choose", "Sent your answer", { session("choose", s.key) { put("text", answer.trim()) } }) { r -> answer = ""; reply(r) } },
                        enabled = answer.isNotBlank() && !busy,
                    ) { Icon(Icons.AutoMirrored.Filled.Send, "Send answer", tint = if (answer.isNotBlank()) Palette.Accent else Palette.Faint) }
                }
            }

            if (s.waiting) {
                val noOptions = d == null || d.options.isEmpty()
                if (!noOptions) TextButton(onClick = { showKeys = !showKeys }, contentPadding = PaddingValues(0.dp)) {
                    Text(if (showKeys) "Hide terminal and keys" else "Show terminal and keys", color = Palette.Accent, fontSize = 13.sp)
                }
                if (showKeys || noOptions) TerminalKeys(d, state)
            }

            state.error?.let { Text(it, color = Palette.Hot, fontSize = 12.sp) }
        }
        // Outside the scrolling part, so it's on screen however long the question is.
        pick?.let { n ->
            val label = d?.options?.firstOrNull { it.n == n }?.label
            Button(
                onClick = { act.run("choose", "Sent option $n", { session("choose", s.key) { put("n", n) } }) { r -> pick = null; reply(r) } },
                enabled = !busy && s.waiting,
                modifier = Modifier.fillMaxWidth().padding(start = 12.dp, end = 12.dp, bottom = 10.dp),
            ) {
                if (busy) CircularProgressIndicator(Modifier.size(18.dp))
                else Text("Send $n" + (label?.let { ": $it" } ?: ""), maxLines = 1, overflow = TextOverflow.Ellipsis)
            }
        }
    }
}

// The dialog as the terminal draws it, with the keys to drive it. Each press comes back with the
// screen after it, so you see the highlight move.
@Composable
private fun TerminalKeys(d: Dialog?, state: DialogState) {
    Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
        if (d != null && d.lines.isNotEmpty()) {
            Box(
                Modifier.fillMaxWidth().clip(RoundedCornerShape(6.dp)).background(Color(12, 12, 14))
                    .horizontalScroll(rememberScrollState()).padding(8.dp),
            ) {
                Text(d.lines.joinToString("\n"), color = Palette.Soft, fontSize = 11.sp, fontFamily = FontFamily.Monospace, lineHeight = 14.sp, softWrap = false)
            }
        }
        Row(verticalAlignment = Alignment.CenterVertically) {
            // the terminal view already shows the hint; say it only when there's nothing else to go on
            d?.hint?.takeIf { d.lines.isEmpty() }?.let { Text(it, color = Palette.Faint, fontSize = 11.sp, modifier = Modifier.weight(1f)) } ?: Spacer(Modifier.weight(1f))
            if (state.queued > 0) CircularProgressIndicator(Modifier.size(14.dp), strokeWidth = 2.dp)
        }
        val pad = PaddingValues(horizontal = 12.dp, vertical = 4.dp)
        Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            OutlinedButton(onClick = { state.press("up") }, contentPadding = pad) { Text("↑") }
            OutlinedButton(onClick = { state.press("down") }, contentPadding = pad) { Text("↓") }
            OutlinedButton(onClick = { state.press("left") }, contentPadding = pad) { Text("←") }
            OutlinedButton(onClick = { state.press("right") }, contentPadding = pad) { Text("→") }
            FilledTonalButton(onClick = { state.press("enter") }, contentPadding = pad) { Text("Enter") }
            OutlinedButton(onClick = { state.press("esc") }, contentPadding = pad) { Text("Esc") }
        }
        Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            OutlinedButton(onClick = { state.press("tab") }, contentPadding = pad) { Text("Tab") }
            OutlinedButton(onClick = { state.press("shifttab") }, contentPadding = pad) { Text("⇧Tab") }
            OutlinedButton(onClick = { state.press("space") }, contentPadding = pad) { Text("Space") }
            OutlinedButton(onClick = { state.press("backspace") }, contentPadding = pad) { Text("⌫") }
            for (n in listOf("1", "2", "3", "4")) OutlinedButton(onClick = { state.press(n) }, contentPadding = pad) { Text(n) }
            OutlinedButton(onClick = { state.press("y") }, contentPadding = pad) { Text("y") }
            OutlinedButton(onClick = { state.press("n") }, contentPadding = pad) { Text("n") }
        }
    }
}
