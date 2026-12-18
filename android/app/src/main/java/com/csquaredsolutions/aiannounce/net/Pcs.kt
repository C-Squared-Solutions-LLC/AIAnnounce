package com.csquaredsolutions.aiannounce.net

import android.content.Context
import android.net.ConnectivityManager
import android.net.Network
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import org.json.JSONArray
import com.csquaredsolutions.aiannounce.SecureStore
import java.util.UUID

// Every PC this phone is paired with, each with its own link, all open at once so alerts come from
// all of them. One is selected: that's the PC the screens show.
class Pcs(private val context: Context) {
    private val raw = context.getSharedPreferences("pcs", Context.MODE_PRIVATE)
    private val _list = MutableStateFlow<List<Remote>>(emptyList())
    private val _current: MutableStateFlow<Remote>

    // the paired PCs, in the order they were paired
    val list: StateFlow<List<Remote>> = _list
    // the PC on screen; an unpaired one while pairing
    val current: StateFlow<Remote>

    // called once for each PC as it joins the list, and when it leaves
    var onAdded: (Remote) -> Unit = {}
    var onRemoved: (Remote) -> Unit = {}

    init {
        var ids = runCatching { JSONArray(raw.getString("ids", "[]")).let { a -> (0 until a.length()).map { a.getString(it) } } }.getOrDefault(emptyList())
        // before there were several, the one PC lived under "main"
        if (ids.isEmpty() && SecureStore(context, MAIN).load() != null) ids = listOf(MAIN)
        _list.value = ids.map { Remote(context, it) }.filter { it.connection != null }
        save()
        val selected = raw.getString("selected", null)
        _current = MutableStateFlow(_list.value.firstOrNull { it.id == selected } ?: _list.value.firstOrNull() ?: Remote(context, MAIN))
        current = _current

        // a network coming back wakes every link rather than waiting out its back-off
        context.getSystemService(ConnectivityManager::class.java)?.registerDefaultNetworkCallback(object : ConnectivityManager.NetworkCallback() {
            override fun onAvailable(network: Network) { _list.value.forEach { it.reconnectNow() } }
        })
    }

    val paired get() = _list.value.isNotEmpty()

    fun get(id: String?): Remote? = _list.value.firstOrNull { it.id == id }

    fun select(r: Remote) {
        _current.value = r
        if (r in _list.value) raw.edit().putString("selected", r.id).apply()
    }

    // A fresh, unpaired link for the pairing screen; it joins the list once pairing works.
    fun pairAnother() {
        select(Remote(context, if (_list.value.none { it.id == MAIN } && SecureStore(context, MAIN).load() == null) MAIN else UUID.randomUUID().toString().take(8)))
    }

    // Pairing went through: the same PC paired again replaces its old entry.
    fun paired(r: Remote) {
        val pin = r.connection?.pin
        for (old in _list.value.filter { it.id != r.id && it.connection?.pin == pin }) remove(old)
        if (r !in _list.value) {
            _list.value = _list.value + r
            save()
            onAdded(r)
        }
        select(r)
    }

    fun remove(r: Remote) {
        r.forget()
        if (r in _list.value) {
            _list.value = _list.value - r
            save()
            onRemoved(r)
        }
        if (_current.value == r) {
            val next = _list.value.firstOrNull()
            if (next != null) select(next) else { _current.value = Remote(context, MAIN); raw.edit().remove("selected").apply() }
        }
    }

    // Leaves the pairing screen without pairing, back to a paired PC.
    fun cancelPairing() {
        val r = _current.value
        if (r in _list.value) remove(r) else _list.value.firstOrNull()?.let(::select)
    }

    fun startAll() = _list.value.forEach { it.start() }
    fun stopAll() = _list.value.forEach { it.stop() }
    fun setForeground(on: Boolean) = _list.value.forEach { it.foreground = on }

    private fun save() = raw.edit().putString("ids", JSONArray(_list.value.map { it.id }).toString()).apply()

    companion object {
        const val MAIN = "main"
    }
}
