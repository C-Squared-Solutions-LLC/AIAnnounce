package com.csquaredsolutions.aiannounce.ui

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.systemBarsPadding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.QrCodeScanner
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalClipboardManager
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.activity.compose.rememberLauncherForActivityResult
import com.csquaredsolutions.aiannounce.App
import com.csquaredsolutions.aiannounce.PairingInfo
import com.csquaredsolutions.aiannounce.net.Remote
import com.journeyapps.barcodescanner.ScanContract
import com.journeyapps.barcodescanner.ScanOptions
import kotlinx.coroutines.launch

@Suppress("DEPRECATION")
@Composable
fun PairScreen() {
    val app = App.of(LocalContext.current)
    val scope = rememberCoroutineScope()
    val clipboard = LocalClipboardManager.current
    val detail by app.remote.detail.collectAsState()
    var link by remember { mutableStateOf("") }
    var error by remember { mutableStateOf<String?>(null) }
    var working by remember { mutableStateOf(false) }

    fun pair(text: String) {
        val info = PairingInfo.parse(text)
        if (info == null) {
            error = "That isn't an AI Announce pairing code."
            return
        }
        working = true
        error = null
        scope.launch {
            val remote = app.remote
            error = remote.pair(info, Remote.deviceName())
            working = false
            if (error == null) app.pcs.paired(remote)
        }
    }

    val scanner = rememberLauncherForActivityResult(ScanContract()) { result -> result.contents?.let(::pair) }

    Column(
        Modifier.fillMaxSize().systemBarsPadding().verticalScroll(rememberScrollState()).padding(24.dp),
        verticalArrangement = Arrangement.spacedBy(14.dp),
    ) {
        val others = app.pcs.list.collectAsState().value.filter { it != app.remote }
        if (others.isNotEmpty()) {
            // pairing another PC (or one that dropped this phone): the paired ones are a tap away
            TextButton(onClick = { app.pcs.cancelPairing() }) { Text("← Back to ${others.first().name}") }
            Text("Pair another PC", color = Palette.Text, fontSize = 26.sp, fontWeight = FontWeight.Bold)
            Text("Each PC keeps its own link. Alerts come from all of them, and the PC chips on the home screen switch between them.", color = Palette.Soft)
        } else {
            Spacer(Modifier.height(24.dp))
            Text("AI Announce", color = Palette.Text, fontSize = 26.sp, fontWeight = FontWeight.Bold)
            Text(
                "Watch your Claude, Codex and agy sessions from your phone, answer them, and get told when one needs you.",
                color = Palette.Soft,
            )
        }
        Spacer(Modifier.height(4.dp))
        Text("On your PC", color = Palette.Accent, fontWeight = FontWeight.SemiBold)
        Text(
            "1. Right-click the overlay (or its tray icon) → Phone access → Allow phone access.\n" +
                "2. Phone access → Pair a phone…\n" +
                "3. Scan the QR code it shows.",
            color = Palette.Soft,
        )
        Text(
            "Away from home? Install Tailscale on the PC and this phone and sign both into the same account. The QR code lists the PC's Tailscale address first.",
            color = Palette.Dim, fontSize = 13.sp,
        )
        if (detail != null) Text(detail!!, color = Palette.AmberText, fontSize = 13.sp)
        Button(
            onClick = {
                scanner.launch(ScanOptions().setDesiredBarcodeFormats(ScanOptions.QR_CODE).setPrompt("Scan the code in AI Announce's Pair a phone window").setBeepEnabled(false).setOrientationLocked(false))
            },
            enabled = !working,
            modifier = Modifier.fillMaxWidth(),
        ) {
            Icon(Icons.Default.QrCodeScanner, null)
            Spacer(Modifier.padding(4.dp))
            Text("Scan pairing code")
        }
        Text("Or paste the link from Copy pairing link:", color = Palette.Dim, fontSize = 13.sp)
        OutlinedTextField(
            value = link, onValueChange = { link = it.trim() }, singleLine = true,
            placeholder = { Text("aiannounce://pair?d=…") }, modifier = Modifier.fillMaxWidth(),
        )
        Column(horizontalAlignment = Alignment.End, modifier = Modifier.fillMaxWidth()) {
            androidx.compose.foundation.layout.Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedButton(onClick = { clipboard.getText()?.text?.let { link = it.trim() } }, enabled = !working) { Text("Paste") }
                Button(onClick = { pair(link) }, enabled = !working && link.isNotEmpty()) { Text("Pair") }
            }
        }
        if (working) CircularProgressIndicator()
        error?.let { Text(it, color = Palette.Hot) }
        Spacer(Modifier.height(8.dp))
        Text(
            "The link is TLS encrypted. This phone only trusts the certificate in the QR code, and the PC only accepts the token it gives this phone when you pair.",
            color = Palette.Faint, fontSize = 12.sp,
        )
    }
}
