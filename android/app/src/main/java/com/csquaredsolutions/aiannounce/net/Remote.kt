package com.csquaredsolutions.aiannounce.net

import android.content.Context
import android.net.ConnectivityManager
import android.net.Network
import android.os.Build
import android.util.Base64
import com.csquaredsolutions.aiannounce.ChatPage
import com.csquaredsolutions.aiannounce.Connection
import com.csquaredsolutions.aiannounce.Machine
import com.csquaredsolutions.aiannounce.PairingInfo
import com.csquaredsolutions.aiannounce.PcState
import com.csquaredsolutions.aiannounce.SecureStore
import com.csquaredsolutions.aiannounce.SessionKey
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeout
import kotlinx.coroutines.withTimeoutOrNull
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import org.json.JSONObject
import java.io.IOException
import java.security.MessageDigest
import java.security.SecureRandom
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicLong
import javax.net.ssl.SSLContext
import javax.net.ssl.X509TrustManager

class RemoteError(message: String) : IOException(message)

// Trusts exactly one key: the PC's, whose SHA-256 came in the pairing QR code. No CA, no hostname
// check; the identity is the key, so an address change or a self-signed certificate doesn't matter
// and nobody else's certificate is ever accepted.
class PinnedTrust(private val pin: String) : X509TrustManager {
    override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) = throw CertificateException("not a server")
    override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) {
        val leaf = chain?.firstOrNull() ?: throw CertificateException("no certificate")
        val actual = Base64.encodeToString(MessageDigest.getInstance("SHA-256").digest(leaf.publicKey.encoded), Base64.NO_WRAP)
        if (!MessageDigest.isEqual(actual.toByteArray(), pin.toByteArray())) throw CertificateException("This isn't the paired PC (certificate pin mismatch)")
    }
    override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()

    companion object {
        fun client(pin: String, builder: OkHttpClient.Builder = OkHttpClient.Builder()): OkHttpClient {
            val trust = PinnedTrust(pin)
            val tls = SSLContext.getInstance("TLS").apply { init(null, arrayOf(trust), SecureRandom()) }
            return builder
                .sslSocketFactory(tls.socketFactory, trust)
                .hostnameVerifier { _, _ -> true }
                .connectTimeout(5, TimeUnit.SECONDS)
                .readTimeout(40, TimeUnit.SECONDS)
                .build()
        }
    }
}

class Remote(private val context: Context) {
    enum class Status { Unpaired, Connecting, Connected, Offline }

    val store = SecureStore(context)
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val _status = MutableStateFlow(if (store.load() == null) Status.Unpaired else Status.Offline)
    private val _detail = MutableStateFlow<String?>(null)
    private val _state = MutableStateFlow<PcState?>(null)
    private val _machine = MutableStateFlow<Machine?>(null)
    private val _events = MutableSharedFlow<JSONObject>(extraBufferCapacity = 64)
    val status: StateFlow<Status> = _status
    val detail: StateFlow<String?> = _detail
    val state: StateFlow<PcState?> = _state
    val machine: StateFlow<Machine?> = _machine
    val events: SharedFlow<JSONObject> = _events

    private val pending = ConcurrentHashMap<Long, CompletableDeferred<JSONObject>>()
    private val ids = AtomicLong(1)
    private val wake = Channel<Unit>(Channel.CONFLATED)
    @Volatile private var socket: WebSocket? = null
    @Volatile private var host: String? = null
    private var loop: Job? = null
    private var baseClient: OkHttpClient? = null
    private var pinFor: String? = null

    @Volatile var foreground = false
        set(v) {
            field = v
            socket?.send(JSONObject().put("id", 0).put("action", "quiet").put("args", JSONObject().put("on", !v)).toString())
        }

    init {
        val cm = context.getSystemService(ConnectivityManager::class.java)
        cm?.registerDefaultNetworkCallback(object : ConnectivityManager.NetworkCallback() {
            override fun onAvailable(network: Network) { wake.trySend(Unit) }
        })
    }

    val connection: Connection? get() = store.load()

    // One pinned client per paired PC; media loaders share it.
    @Synchronized
    fun http(): OkHttpClient? {
        val c = store.load() ?: return null
        if (baseClient == null || pinFor != c.pin) {
            baseClient = PinnedTrust.client(c.pin, OkHttpClient.Builder().pingInterval(20, TimeUnit.SECONDS))
            pinFor = c.pin
        }
        return baseClient
    }

    // An authenticated client for media: the token is only ever sent to the paired PC's address.
    fun mediaClient(): OkHttpClient? {
        val c = store.load() ?: return null
        return http()?.newBuilder()?.addInterceptor { chain ->
            val req = chain.request()
            val ok = req.url.port == c.port && (req.url.host in c.hosts || req.url.host == host)
            chain.proceed(if (ok) req.newBuilder().header("Authorization", "Bearer ${c.token}").build() else req)
        }?.build()
    }

    fun mediaUrl(ref: String): String? {
        val c = store.load() ?: return null
        val h = host ?: store.lastGoodHost ?: c.hosts.firstOrNull() ?: return null
        return "https://$h:${c.port}/api/media/$ref"
    }

    fun start() {
        if (loop?.isActive == true) {
            wake.trySend(Unit)
            return
        }
        loop = scope.launch { run() }
    }

    fun stop() {
        loop?.cancel()
        loop = null
        socket?.close(1000, "bye")
        socket = null
        if (_status.value != Status.Unpaired) _status.value = Status.Offline
    }

    fun reconnectNow() = wake.trySend(Unit)

    private sealed class Outcome {
        data object Failed : Outcome()
        data object Closed : Outcome()
        data object Unauthorized : Outcome()
    }

    private suspend fun run() {
        var backoff = 1000L
        while (scope.isActive) {
            val c = store.load()
            if (c == null) {
                _status.value = Status.Unpaired
                return
            }
            val hosts = (listOfNotNull(store.lastGoodHost).filter { it in c.hosts } + c.hosts).distinct()
            var opened = false
            for (h in hosts) {
                _status.value = Status.Connecting
                _detail.value = h
                when (connectOnce(c, h)) {
                    Outcome.Unauthorized -> {
                        store.clear()
                        _state.value = null
                        _status.value = Status.Unpaired
                        _detail.value = "This phone was removed on the PC. Pair it again."
                        return
                    }
                    Outcome.Closed -> { opened = true; break }
                    Outcome.Failed -> continue
                }
            }
            if (opened) backoff = 1000L
            _status.value = Status.Offline
            _detail.value = if (opened) "Connection lost. Reconnecting…" else "Can't reach ${c.pc}. Is it on, with Phone access allowed, and is Tailscale connected?"
            withTimeoutOrNull(backoff) { wake.receive() }
            backoff = (backoff * 2).coerceAtMost(60_000L)
        }
    }

    private suspend fun connectOnce(c: Connection, h: String): Outcome {
        val done = CompletableDeferred<Outcome>()
        var wasOpen = false
        val client = http() ?: return Outcome.Failed
        val request = Request.Builder().url("https://$h:${c.port}/api/ws").header("Authorization", "Bearer ${c.token}").build()
        val ws = client.newWebSocket(request, object : WebSocketListener() {
            override fun onOpen(webSocket: WebSocket, response: Response) {
                wasOpen = true
                socket = webSocket
                host = h
                store.lastGoodHost = h
                _status.value = Status.Connected
                _detail.value = h
                webSocket.send(JSONObject().put("id", 0).put("action", "quiet").put("args", JSONObject().put("on", !foreground)).toString())
            }

            override fun onMessage(webSocket: WebSocket, text: String) = handle(text)

            override fun onClosing(webSocket: WebSocket, code: Int, reason: String) {
                webSocket.close(1000, null)
            }

            override fun onClosed(webSocket: WebSocket, code: Int, reason: String) {
                done.complete(if (wasOpen) Outcome.Closed else Outcome.Failed)
            }

            override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
                if (response?.code == 401) done.complete(Outcome.Unauthorized)
                else {
                    if (!wasOpen && t is javax.net.ssl.SSLException) _detail.value = t.message
                    done.complete(if (wasOpen) Outcome.Closed else Outcome.Failed)
                }
            }
        })
        return try {
            done.await()
        } finally {
            if (socket === ws) socket = null
            ws.cancel()
            pending.values.forEach { it.completeExceptionally(RemoteError("Connection lost")) }
            pending.clear()
        }
    }

    private fun handle(text: String) {
        val o = runCatching { JSONObject(text) }.getOrNull() ?: return
        when (o.optString("t")) {
            "state" -> o.optJSONObject("state")?.let { s -> runCatching { PcState.parse(s) }.getOrNull()?.let { _state.value = it } }
            "machine" -> o.optJSONObject("machine")?.let { _machine.value = Machine.parse(it) }
            "event" -> o.optJSONObject("event")?.let { _events.tryEmit(it) }
            "reply" -> pending.remove(o.optLong("id"))?.complete(o)
        }
    }

    // Sends one request and waits for the PC's answer. Throws RemoteError with the PC's reason.
    suspend fun request(action: String, args: JSONObject = JSONObject()): JSONObject? {
        val ws = socket ?: throw RemoteError("Not connected to the PC.")
        val id = ids.incrementAndGet()
        val reply = CompletableDeferred<JSONObject>()
        pending[id] = reply
        if (!ws.send(JSONObject().put("id", id).put("action", action).put("args", args).toString())) {
            pending.remove(id)
            throw RemoteError("Not connected to the PC.")
        }
        val o = try {
            withTimeout(45_000) { reply.await() }
        } finally {
            pending.remove(id)
        }
        if (!o.optBoolean("ok")) throw RemoteError(o.optString("error", "The PC refused that."))
        return o.optJSONObject("data")
    }

    suspend fun requestArray(action: String, args: JSONObject = JSONObject()): org.json.JSONArray? {
        val ws = socket ?: throw RemoteError("Not connected to the PC.")
        val id = ids.incrementAndGet()
        val reply = CompletableDeferred<JSONObject>()
        pending[id] = reply
        ws.send(JSONObject().put("id", id).put("action", action).put("args", args).toString())
        val o = try { withTimeout(45_000) { reply.await() } } finally { pending.remove(id) }
        if (!o.optBoolean("ok")) throw RemoteError(o.optString("error", "The PC refused that."))
        return o.optJSONArray("data")
    }

    suspend fun session(action: String, key: SessionKey, extra: JSONObject.() -> Unit = {}) =
        request(action, JSONObject().put("session", key.json()).apply(extra))

    suspend fun chat(key: SessionKey, before: Long?): ChatPage {
        val data = session("chat", key) { if (before != null) put("before", before) } ?: JSONObject()
        return ChatPage.parse(data)
    }

    // Pairs with the PC in the QR code. Returns null on success, or why it failed.
    suspend fun pair(info: PairingInfo, deviceName: String): String? = withContext(Dispatchers.IO) {
        val client = PinnedTrust.client(info.pin, OkHttpClient.Builder().callTimeout(15, TimeUnit.SECONDS))
        var last = "Couldn't reach ${info.pc}."
        for (h in info.hosts) {
            try {
                val body = JSONObject().put("code", info.code).put("name", deviceName).toString().toRequestBody("application/json".toMediaType())
                client.newCall(Request.Builder().url("https://$h:${info.port}/api/pair").post(body).build()).execute().use { r ->
                    val text = r.body?.string() ?: ""
                    if (r.code == 403) return@withContext text.ifEmpty { "The pairing code was refused. Open Pair a phone on the PC again." }
                    if (!r.isSuccessful) { last = "The PC answered ${r.code}."; return@use }
                    val o = JSONObject(text)
                    store.save(Connection(o.optString("pcName", info.pc), info.hosts, info.port, info.pin, o.getString("deviceId"), o.getString("token")))
                    store.lastGoodHost = h
                    synchronized(this@Remote) { baseClient = null }
                    _detail.value = null
                    _status.value = Status.Offline
                    start()
                    return@withContext null
                }
            } catch (e: javax.net.ssl.SSLPeerUnverifiedException) {
                return@withContext "That isn't the PC in the QR code."
            } catch (e: IOException) {
                last = if (e.message?.contains("pin mismatch") == true) "That isn't the PC in the QR code." else "Couldn't reach ${info.pc} at $h: ${e.message}"
            }
        }
        last
    }

    fun forget() {
        stop()
        store.clear()
        _state.value = null
        _machine.value = null
        _detail.value = null
        _status.value = Status.Unpaired
        // alerts from the PC you just unpaired mean nothing now
        context.getSystemService(android.app.NotificationManager::class.java)?.cancelAll()
    }

    companion object {
        fun deviceName(): String = "${Build.MANUFACTURER.replaceFirstChar { it.uppercase() }} ${Build.MODEL}".trim()
    }
}
