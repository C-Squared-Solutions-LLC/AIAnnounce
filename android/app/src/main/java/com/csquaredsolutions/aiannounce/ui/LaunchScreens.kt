package com.csquaredsolutions.aiannounce.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Add
import androidx.compose.material.icons.filled.Folder
import androidx.compose.material.icons.filled.Search
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.FilterChip
import androidx.compose.material3.Icon
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.csquaredsolutions.aiannounce.App
import com.csquaredsolutions.aiannounce.PastSession
import com.csquaredsolutions.aiannounce.Projects
import kotlinx.coroutines.delay
import org.json.JSONObject

private val clis = listOf("claude" to "Claude", "codex" to "Codex", "agy" to "Gemini")
// what the PC accepts as a new folder's name: letters, digits, space . _ ( ) + -, starting and ending plainly
private val folderName = Regex("""^[A-Za-z0-9](?:[A-Za-z0-9 ._()+-]{0,62}[A-Za-z0-9)_])?$""")

// A new session: which CLI, then a folder in the PC's projects folder, or a new folder by name.
@Composable
fun NewSessionScreen() {
    val app = App.of(LocalContext.current)
    val nav = LocalNav.current
    val act = rememberActions()
    var cli by rememberSaveable { mutableStateOf("claude") }
    var text by rememberSaveable { mutableStateOf("") }
    var projects by remember { mutableStateOf<Projects?>(null) }
    var error by remember { mutableStateOf<String?>(null) }
    var confirm by remember { mutableStateOf<Pair<String, Boolean>?>(null) }  // folder, make it new

    LaunchedEffect(Unit) {
        try { projects = Projects.parse(app.remote.request("projects")) } catch (e: Exception) { error = e.message ?: "Couldn't load the folders." }
    }

    val p = projects
    val typed = text.trim()
    val shown = p?.folders?.filter { typed.isEmpty() || it.contains(typed, ignoreCase = true) } ?: emptyList()
    val exact = p?.folders?.any { it.equals(typed, ignoreCase = true) } == true
    val product = clis.first { it.first == cli }.second

    Column(Modifier.fillMaxSize().background(Palette.Background).imePadding()) {
        TopBar("New session", p?.root?.let { "In $it" })
        Column(Modifier.padding(horizontal = 12.dp, vertical = 8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                for ((id, label) in clis) FilterChip(selected = cli == id, onClick = { cli = id }, label = { Text(label) })
            }
            OutlinedTextField(
                value = text,
                onValueChange = { if (it.length <= 64) text = it },
                placeholder = { Text("Find a folder, or name a new one") },
                singleLine = true,
                leadingIcon = { Icon(Icons.Default.Search, null, tint = Palette.Dim) },
                keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.None, imeAction = ImeAction.Done),
                modifier = Modifier.fillMaxWidth(),
            )
            if (typed.isNotEmpty() && !exact && p != null) {
                val valid = folderName.matches(typed)
                Button(onClick = { confirm = typed to true }, enabled = valid && act.busy.value == null, modifier = Modifier.fillMaxWidth()) {
                    Icon(Icons.Default.Add, null, modifier = Modifier.size(18.dp))
                    Text("  New folder “$typed”, start $product", maxLines = 1, overflow = TextOverflow.Ellipsis)
                }
                if (!valid) Text("Letters, numbers, spaces, dots, dashes and underscores; start and end with a letter or number.", color = Palette.Amber, fontSize = 12.sp)
            }
            error?.let { Text(it, color = Palette.Hot, fontSize = 13.sp) }
        }
        when {
            p == null && error == null -> Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) { CircularProgressIndicator() }
            else -> LazyColumn(
                contentPadding = PaddingValues(start = 12.dp, end = 12.dp, bottom = 24.dp),
                verticalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                items(shown, key = { it }) { name ->
                    Row(
                        Modifier.fillMaxWidth().clip(RoundedCornerShape(10.dp)).background(Palette.Card)
                            .clickable { confirm = name to false }.padding(horizontal = 14.dp, vertical = 14.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Icon(Icons.Default.Folder, null, tint = Palette.Dim, modifier = Modifier.size(20.dp))
                        Text(name, color = Palette.Text, fontSize = 15.sp, modifier = Modifier.padding(start = 12.dp).weight(1f), maxLines = 1, overflow = TextOverflow.Ellipsis)
                    }
                }
                if (p != null && shown.isEmpty() && typed.isEmpty()) item { Text("No folders in ${p.root} yet.", color = Palette.Dim, modifier = Modifier.padding(8.dp)) }
            }
        }
    }

    confirm?.let { (name, create) ->
        AlertDialog(
            onDismissRequest = { confirm = null },
            title = { Text(if (create) "Make $name and start $product?" else "Start $product in $name?") },
            text = { Text("It opens in a new terminal tab on ${app.remote.connection?.pc ?: "the PC"}.") },
            confirmButton = {
                TextButton(onClick = {
                    confirm = null
                    act.request("launch", "launch", "Started $product in $name", {
                        put("cli", cli); put("folder", name); put("create", create)
                    }) { nav.back() }
                }) { Text("Start") }
            },
            dismissButton = { TextButton(onClick = { confirm = null }) { Text("Cancel") } },
        )
    }
}

// Past conversations on the PC by name, folder or first prompt; open ones go to their session,
// the rest can be resumed in a new terminal tab.
@Composable
fun FindSessionScreen() {
    val app = App.of(LocalContext.current)
    val nav = LocalNav.current
    val act = rememberActions()
    var query by rememberSaveable { mutableStateOf("") }
    var results by remember { mutableStateOf<List<PastSession>?>(null) }
    var error by remember { mutableStateOf<String?>(null) }
    var confirm by remember { mutableStateOf<PastSession?>(null) }

    LaunchedEffect(query) {
        delay(if (results == null) 0 else 300)  // wait for typing to settle
        try {
            results = PastSession.parseAll(app.remote.request("findSessions", JSONObject().put("query", query.trim())))
            error = null
        } catch (e: Exception) { error = e.message ?: "Couldn't search." }
    }

    Column(Modifier.fillMaxSize().background(Palette.Background).imePadding()) {
        TopBar("Find a session")
        OutlinedTextField(
            value = query,
            onValueChange = { if (it.length <= 200) query = it },
            placeholder = { Text("Name, folder or what you asked it") },
            singleLine = true,
            leadingIcon = { Icon(Icons.Default.Search, null, tint = Palette.Dim) },
            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
            modifier = Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 8.dp),
        )
        error?.let { Text(it, color = Palette.Hot, fontSize = 13.sp, modifier = Modifier.padding(horizontal = 12.dp)) }
        val r = results
        when {
            r == null -> Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) { CircularProgressIndicator() }
            r.isEmpty() -> Text(if (query.isBlank()) "No past sessions on the PC." else "Nothing matches.", color = Palette.Dim, modifier = Modifier.padding(16.dp))
            else -> LazyColumn(
                contentPadding = PaddingValues(start = 12.dp, end = 12.dp, bottom = 24.dp),
                verticalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                items(r, key = { it.cli + it.id }) { s ->
                    Column(
                        Modifier.fillMaxWidth().clip(RoundedCornerShape(10.dp)).background(Palette.Card)
                            .clickable { if (s.running && s.key != null) nav.go(Screen.Session(s.key.tag)) else confirm = s }
                            .padding(horizontal = 14.dp, vertical = 10.dp),
                    ) {
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            if (s.running) { Dot(Palette.Accent); Spacer(Modifier.width(8.dp)) }
                            Text(s.title, color = Palette.Text, fontSize = 15.sp, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f))
                        }
                        Text(
                            listOf(s.project, s.product, if (s.running) "open now" else ago(s.lastActive) + " ago").joinToString(" · "),
                            color = if (s.running) Palette.Accent else Palette.Dim, fontSize = 12.sp, maxLines = 1,
                        )
                        s.prompt?.takeIf { it != s.title }?.let { Text(it, color = Palette.Faint, fontSize = 12.sp, maxLines = 1, overflow = TextOverflow.Ellipsis) }
                    }
                }
            }
        }
    }

    confirm?.let { s ->
        AlertDialog(
            onDismissRequest = { confirm = null },
            title = { Text("Resume ${s.title}?") },
            text = { Text("${s.product} opens it in ${s.project}, in a new terminal tab on ${app.remote.connection?.pc ?: "the PC"}.") },
            confirmButton = {
                TextButton(onClick = {
                    confirm = null
                    act.request("resume", "resume", "Resuming ${s.title}", { put("cli", s.cli); put("id", s.id) }) { nav.back() }
                }) { Text("Resume") }
            },
            dismissButton = { TextButton(onClick = { confirm = null }) { Text("Cancel") } },
        )
    }
}
