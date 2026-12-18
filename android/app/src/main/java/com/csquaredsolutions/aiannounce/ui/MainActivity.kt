package com.csquaredsolutions.aiannounce.ui

import android.Manifest
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle
import android.os.SystemClock
import android.view.WindowManager
import androidx.activity.compose.BackHandler
import androidx.activity.compose.setContent
import androidx.activity.SystemBarStyle
import androidx.activity.enableEdgeToEdge
import androidx.biometric.BiometricManager
import androidx.biometric.BiometricManager.Authenticators.BIOMETRIC_STRONG
import androidx.biometric.BiometricManager.Authenticators.BIOMETRIC_WEAK
import androidx.biometric.BiometricManager.Authenticators.DEVICE_CREDENTIAL
import androidx.biometric.BiometricPrompt
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Lock
import androidx.compose.material3.Button
import androidx.compose.material3.Icon
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.content.ContextCompat
import androidx.fragment.app.FragmentActivity
import com.csquaredsolutions.aiannounce.App
import com.csquaredsolutions.aiannounce.Media
import com.csquaredsolutions.aiannounce.net.Remote
import com.csquaredsolutions.aiannounce.notify.Notifier

sealed interface Screen {
    data object Home : Screen
    data class Session(val tag: String) : Screen
    // gallery: the pictures to step through with next/previous, in the order the chat shows them
    data class Viewer(val media: Media, val gallery: List<Media> = listOf(media)) : Screen
    data object Settings : Screen
    data object NewSession : Screen
    data object FindSession : Screen
}

class Nav {
    val stack = mutableStateListOf<Screen>(Screen.Home)
    val top get() = stack.last()
    fun go(s: Screen) { if (stack.last() != s) stack.add(s) }
    fun back(): Boolean = if (stack.size > 1) { stack.removeAt(stack.lastIndex); true } else false
    fun home() { stack.clear(); stack.add(Screen.Home) }
}

val LocalNav = staticCompositionLocalOf { Nav() }
val LocalSnack = staticCompositionLocalOf { SnackbarHostState() }

class MainActivity : FragmentActivity() {
    private val nav = Nav()
    private val snack = SnackbarHostState()
    private val locked = mutableStateOf(false)
    private var backgroundAt = 0L
    private var unlockedOnce = false

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        // dark UI regardless of the system theme: light status and navigation bar icons
        enableEdgeToEdge(SystemBarStyle.dark(android.graphics.Color.TRANSPARENT), SystemBarStyle.dark(android.graphics.Color.TRANSPARENT))
        applySecureFlag()
        locked.value = lockAvailable() && App.of(this).prefs.appLock
        unlockedOnce = !locked.value
        handle(intent)
        setContent {
            AppTheme {
                CompositionLocalProvider(LocalNav provides nav, LocalSnack provides snack) {
                    Box(Modifier.fillMaxSize().background(Palette.Background)) {
                        if (locked.value) LockScreen { unlock() } else Root()
                        SnackbarHost(snack, Modifier.align(Alignment.BottomCenter).padding(bottom = 80.dp))
                    }
                }
            }
        }
        if (locked.value) unlock()
    }

    @Composable
    private fun Root() {
        val app = App.of(this)
        val current by app.pcs.current.collectAsState()
        // a different PC is a fresh set of screens: everything below reads app.remote again
        key(current.id) { Screens(app) }
    }

    @Composable
    private fun Screens(app: App) {
        val status by app.remote.status.collectAsState()
        BackHandler(enabled = nav.stack.size > 1) { nav.back() }
        if (status == Remote.Status.Unpaired && app.remote.connection == null) {
            PairScreen()
            return
        }
        when (val s = nav.top) {
            Screen.Home -> HomeScreen()
            is Screen.Session -> SessionScreen(s.tag)
            is Screen.Viewer -> MediaScreen(s.media, s.gallery)
            Screen.Settings -> SettingsScreen()
            Screen.NewSession -> NewSessionScreen()
            Screen.FindSession -> FindSessionScreen()
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        handle(intent)
    }

    private fun handle(intent: Intent?) {
        val app = App.of(this)
        app.pcs.get(intent?.getStringExtra(Notifier.EXTRA_PC))?.let { if (it != app.remote) { app.pcs.select(it); nav.home() } }
        val tag = intent?.getStringExtra(Notifier.EXTRA_SESSION) ?: return
        nav.home()
        nav.go(Screen.Session(tag))
    }

    override fun onStart() {
        super.onStart()
        val app = App.of(this)
        applySecureFlag()
        if (lockAvailable() && app.prefs.appLock && unlockedOnce && SystemClock.elapsedRealtime() - backgroundAt > 60_000) {
            locked.value = true
            unlock()
        }
        app.pcs.setForeground(true)
        App.startLink(this)
        if (Build.VERSION.SDK_INT >= 33 && app.pcs.paired &&
            ContextCompat.checkSelfPermission(this, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) {
            requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), 1)
        }
    }

    override fun onStop() {
        super.onStop()
        backgroundAt = SystemClock.elapsedRealtime()
        val app = App.of(this)
        app.pcs.setForeground(false)
        if (!app.prefs.keepConnected && !isChangingConfigurations) app.pcs.stopAll()
    }

    fun applySecureFlag() {
        if (App.of(this).prefs.hideInRecents) window.addFlags(WindowManager.LayoutParams.FLAG_SECURE)
        else window.clearFlags(WindowManager.LayoutParams.FLAG_SECURE)
    }

    private val authenticators get() =
        if (Build.VERSION.SDK_INT >= 30) BIOMETRIC_STRONG or DEVICE_CREDENTIAL else BIOMETRIC_WEAK or DEVICE_CREDENTIAL

    // No screen lock on the phone means nothing to unlock with; the app lock then stays off.
    fun lockAvailable() = BiometricManager.from(this).canAuthenticate(authenticators) == BiometricManager.BIOMETRIC_SUCCESS

    private fun unlock() {
        val prompt = BiometricPrompt(this, ContextCompat.getMainExecutor(this), object : BiometricPrompt.AuthenticationCallback() {
            override fun onAuthenticationSucceeded(result: BiometricPrompt.AuthenticationResult) {
                locked.value = false
                unlockedOnce = true
            }
        })
        prompt.authenticate(
            BiometricPrompt.PromptInfo.Builder()
                .setTitle("Unlock AI Announce")
                .setSubtitle("It can type into your PC's terminals")
                .setAllowedAuthenticators(authenticators)
                .build(),
        )
    }
}

@Composable
private fun LockScreen(onUnlock: () -> Unit) {
    Column(
        Modifier.fillMaxSize().padding(32.dp),
        verticalArrangement = Arrangement.Center,
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        Icon(Icons.Default.Lock, null, tint = Palette.Dim)
        Spacer(Modifier.height(16.dp))
        Text("AI Announce is locked", color = Palette.Text, fontSize = 18.sp)
        Spacer(Modifier.height(8.dp))
        Text("It can answer prompts and type into your PC, so it asks for your fingerprint or screen lock.", color = Palette.Dim, textAlign = TextAlign.Center)
        Spacer(Modifier.height(24.dp))
        Button(onClick = onUnlock) { Text("Unlock") }
    }
}
