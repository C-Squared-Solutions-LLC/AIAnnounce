package com.csquaredsolutions.aiannounce

import org.json.JSONArray
import org.json.JSONObject
import java.time.Instant

// The PC's state as AI Announce publishes it: one snapshot of the overlay.

data class SessionKey(val pid: Int, val procStart: Long, val id: String) {
    fun json(): JSONObject = JSONObject().put("pid", pid).put("procStart", procStart).put("id", id)
    val tag: String get() = "$pid:$procStart:$id"

    companion object {
        fun from(o: JSONObject?): SessionKey? = o?.let {
            val pid = it.optInt("pid"); val start = it.optLong("procStart"); val id = it.optString("id")
            if (pid > 0 && id.isNotEmpty()) SessionKey(pid, start, id) else null
        }
        fun parse(tag: String?): SessionKey? {
            val parts = tag?.split(':', limit = 3) ?: return null
            if (parts.size != 3) return null
            return SessionKey(parts[0].toIntOrNull() ?: return null, parts[1].toLongOrNull() ?: return null, parts[2])
        }
    }
}

data class Item(val kind: String, val label: String, val detail: String?, val activity: String?, val started: Instant?)

data class Session(
    val key: SessionKey,
    val source: String,
    val product: String,
    val title: String,
    val project: String,
    val cwd: String,
    val state: String,          // Busy, Idle, Waiting, Asked
    val statusText: String,
    val since: Instant?,
    val attention: String?,
    val attentionKind: String?, // permission, question, plan, input, asked, dialog, other
    val attentionKey: String,
    val activity: String?,
    val alert: Boolean,
    val paused: Boolean,
    val pauseLabel: String?,
    val pauseError: String?,
    val takesPrompt: Boolean,
    val takesQueued: Boolean, // Claude is mid-turn: a message waits in its queue until the turn ends
    val cpu: Double?,         // % of the whole PC, over the session's process tree; null until measured
    val memory: Long?,        // private bytes of that tree
    val closing: Boolean,
    val backgroundOnly: Boolean,
    val canRestart: Boolean,
    val restarting: Boolean,
    val version: String?,
    val latestVersion: String?,
    val hasChat: Boolean,
    val model: String? = null,    // "Opus 5.5"
    val effort: String? = null,   // known once /effort has run
    val preset: String? = null,   // the PC's preset this session is on
    val switching: Boolean = false,
    val items: List<Item>,
) {
    val working get() = state == "Busy"
    val waiting get() = state == "Waiting"
}

data class Limit(
    val label: String, val percent: Double, val available: Boolean, val warning: Boolean, val critical: Boolean,
    val resetsAt: Instant?, val pauseAt: Int?,
)

data class Usage(val provider: String, val name: String, val plan: String?, val live: Boolean, val message: String?, val limits: List<Limit>)
data class LimitHit(val provider: String, val name: String, val label: String, val percent: Double, val threshold: Int)
data class Login(val id: String, val email: String?, val name: String?, val org: String?, val plan: String?, val active: Boolean, val expired: Boolean) {
    val title get() = email ?: name ?: "Claude account"
}

// A named set of slash commands on the PC; the phone sends the name, the PC types the commands.
data class Preset(val name: String, val commands: List<String>)

data class PcSettings(
    val notifications: Boolean, val sound: Boolean, val finishedNotify: Boolean, val finishedSound: Boolean,
    val planUsage: Boolean, val hideIdle: Boolean, val collapsed: Boolean, val overlayVisible: Boolean, val claudeFeed: Boolean,
    val pauseChoices: List<Int>,
)

data class PcState(
    val version: String,
    val pcName: String,
    val sessions: List<Session>,
    val usage: List<Usage>,
    val limitHits: List<LimitHit>,
    val pausedCount: Int,
    val pauseChanging: Boolean,
    val pauseError: String?,
    val settings: PcSettings,
    val logins: List<Login>,
    val presets: List<Preset> = emptyList(),
) {
    val alerts get() = sessions.filter { it.alert }
    val working get() = sessions.count { it.working && !it.paused }

    companion object {
        fun parse(o: JSONObject): PcState {
            val s = o.optJSONObject("settings") ?: JSONObject()
            return PcState(
                version = o.optString("version"),
                pcName = o.optString("pcName", "PC"),
                sessions = o.optJSONArray("sessions").objects().mapNotNull(::session),
                usage = o.optJSONArray("usage").objects().map { u ->
                    Usage(
                        u.optString("provider"), u.optString("name"), u.str("plan"), u.optBoolean("live"), u.str("message"),
                        u.optJSONArray("limits").objects().map { l ->
                            Limit(
                                l.optString("label"), l.optDouble("percent", 0.0), l.optBoolean("available"), l.optBoolean("warning"),
                                l.optBoolean("critical"), l.instant("resetsAt"), if (l.isNull("pauseAt")) null else l.optInt("pauseAt"),
                            )
                        },
                    )
                },
                limitHits = o.optJSONArray("limitHits").objects().map {
                    LimitHit(it.optString("provider"), it.optString("name"), it.optString("label"), it.optDouble("percent"), it.optInt("threshold"))
                },
                pausedCount = o.optInt("pausedCount"),
                pauseChanging = o.optBoolean("pauseChanging"),
                pauseError = o.str("pauseError"),
                settings = PcSettings(
                    s.optBoolean("notifications"), s.optBoolean("sound"), s.optBoolean("finishedNotify"), s.optBoolean("finishedSound"),
                    s.optBoolean("planUsage"), s.optBoolean("hideIdle"), s.optBoolean("collapsed"), s.optBoolean("overlayVisible", true),
                    s.optBoolean("claudeFeed"),
                    s.optJSONArray("pauseChoices")?.let { a -> (0 until a.length()).map { a.optInt(it) } } ?: listOf(50, 70, 80, 85, 90, 95, 99, 100),
                ),
                logins = o.optJSONArray("logins").objects().map {
                    Login(it.optString("id"), it.str("email"), it.str("name"), it.str("org"), it.str("plan"), it.optBoolean("active"), it.optBoolean("expired"))
                },
                presets = o.optJSONArray("presets").objects().map { p ->
                    Preset(p.optString("name"), p.optJSONArray("commands")?.let { a -> (0 until a.length()).map { a.optString(it) } } ?: emptyList())
                }.filter { it.name.isNotEmpty() },
            )
        }

        private fun session(o: JSONObject): Session? {
            val key = SessionKey.from(o.optJSONObject("key")) ?: return null
            return Session(
                key = key,
                source = o.optString("source"),
                product = o.optString("product"),
                title = o.optString("title"),
                project = o.optString("project"),
                cwd = o.optString("cwd"),
                state = o.optString("state"),
                statusText = o.optString("statusText"),
                since = o.instant("since"),
                attention = o.str("attention"),
                attentionKind = o.str("attentionKind"),
                attentionKey = o.optString("attentionKey"),
                activity = o.str("activity"),
                alert = o.optBoolean("alert"),
                paused = o.optBoolean("paused"),
                pauseLabel = o.str("pauseLabel"),
                pauseError = o.str("pauseError"),
                takesPrompt = o.optBoolean("takesPrompt"),
                takesQueued = o.optBoolean("takesQueued"),
                cpu = if (o.isNull("cpu") || !o.has("cpu")) null else o.optDouble("cpu"),
                memory = if (o.isNull("memory") || !o.has("memory")) null else o.optLong("memory"),
                closing = o.optBoolean("closing"),
                backgroundOnly = o.optBoolean("backgroundOnly"),
                canRestart = o.optBoolean("canRestart"),
                restarting = o.optBoolean("restarting"),
                version = o.str("version"),
                latestVersion = o.str("latestVersion"),
                hasChat = o.optBoolean("hasChat"),
                model = o.str("model"),
                effort = o.str("effort"),
                preset = o.str("preset"),
                switching = o.optBoolean("switching"),
                items = o.optJSONArray("items").objects().map {
                    Item(it.optString("kind"), it.optString("label"), it.str("detail"), it.str("activity"), it.instant("started"))
                },
            )
        }
    }
}

data class Machine(val cpu: Double?, val memUsed: Long, val memTotal: Long, val gpuName: String?, val gpuUsed: Long, val gpuTotal: Long) {
    companion object {
        fun parse(o: JSONObject): Machine {
            val gpu = o.optJSONArray("gpus").objects().firstOrNull()
            return Machine(
                if (o.isNull("cpu") || !o.has("cpu")) null else o.optDouble("cpu"),
                o.optLong("memUsed"), o.optLong("memTotal"),
                gpu?.str("name"), gpu?.optLong("used") ?: 0, gpu?.optLong("total") ?: 0,
            )
        }
    }
}

data class Media(val kind: String, val name: String, val ref: String, val mime: String)

data class ChatMessage(
    val id: String, val role: String, val at: Instant?, val text: String?, val tool: String?, val error: Boolean, val media: List<Media>,
) {
    companion object {
        fun parse(o: JSONObject) = ChatMessage(
            o.optString("id"), o.optString("role"), o.instant("at"), o.str("text"), o.str("tool"), o.optBoolean("error"),
            o.optJSONArray("media").objects().map { Media(it.optString("kind"), it.optString("name"), it.optString("ref"), it.optString("mime")) },
        )
    }
}

data class ChatPage(val messages: List<ChatMessage>, val before: Long?, val note: String?) {
    companion object {
        fun parse(o: JSONObject) = ChatPage(
            o.optJSONArray("messages").objects().map(ChatMessage::parse),
            if (o.isNull("before") || !o.has("before")) null else o.optLong("before"),
            o.str("note"),
        )
    }
}

// ---- org.json helpers ---------------------------------------------------------------------------

fun JSONArray?.objects(): List<JSONObject> =
    if (this == null) emptyList() else (0 until length()).mapNotNull { optJSONObject(it) }

fun JSONObject.str(name: String): String? = if (isNull(name) || !has(name)) null else optString(name).takeIf { it.isNotEmpty() }

fun JSONObject.instant(name: String): Instant? = str(name)?.let { parseInstant(it) }

fun parseInstant(s: String): Instant? {
    val t = normalizeIso(s)
    return runCatching { Instant.parse(t) }.getOrNull()
        ?: runCatching { java.time.OffsetDateTime.parse(t).toInstant() }.getOrNull()
}

// .NET's round-trip format has 7 fractional digits and no zone for UTC kind sometimes; Instant wants a Z.
internal fun normalizeIso(s: String): String {
    val t = s.trim()
    return if (t.endsWith("Z") || t.contains('+') || t.lastIndexOf('-') > 9) t else t + "Z"
}

// The dialog a waiting terminal shows, read off its screen by the PC: the question, its numbered
// options (the highlighted one marked), the raw lines, and any pictures the question names.
data class DialogOption(val n: Int, val label: String, val description: String, val selected: Boolean)

data class Dialog(val lines: List<String>, val text: String, val options: List<DialogOption>, val hint: String?, val media: List<Media>) {
    companion object {
        fun parse(o: JSONObject?): Dialog? = o?.let {
            Dialog(
                (0 until (it.optJSONArray("lines")?.length() ?: 0)).map { i -> it.getJSONArray("lines").optString(i) },
                it.optString("text"),
                it.optJSONArray("options").objects().map { x -> DialogOption(x.optInt("n"), x.optString("label"), x.optString("description"), x.optBoolean("selected")) },
                it.str("hint"),
                it.optJSONArray("media").objects().map { m -> Media(m.optString("kind"), m.optString("name"), m.optString("ref"), m.optString("mime")) },
            )
        }
    }
}

// Starting sessions: the folders new ones can go in, and past conversations found by name.
data class Projects(val root: String, val folders: List<String>) {
    companion object {
        fun parse(o: JSONObject?) = Projects(
            o?.optString("root").orEmpty(),
            o?.optJSONArray("folders").objects().map { it.optString("name") }.filter { it.isNotEmpty() },
        )
    }
}

data class PastSession(
    val cli: String, val product: String, val id: String, val title: String, val prompt: String?, val project: String,
    val lastActive: Instant?, val running: Boolean, val key: SessionKey?,
) {
    companion object {
        fun parseAll(o: JSONObject?): List<PastSession> = o?.optJSONArray("sessions").objects().map {
            PastSession(
                it.optString("cli"), it.optString("product"), it.optString("id"), it.optString("title"), it.str("prompt"),
                it.optString("project"), it.instant("lastActive"), it.optBoolean("running"), SessionKey.from(it.optJSONObject("key")),
            )
        }
    }
}
