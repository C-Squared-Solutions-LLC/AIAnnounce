package com.csquaredsolutions.aiannounce.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

// The overlay's palette, so the phone looks like the thing on your PC.
object Palette {
    val Background = Color(22, 22, 26)
    val Header = Color(31, 31, 37)
    val Card = Color(30, 30, 36)
    val Border = Color(62, 62, 72)
    val Hover = Color(42, 42, 50)
    val Text = Color(236, 236, 241)
    val Soft = Color(200, 200, 209)
    val Dim = Color(142, 142, 154)
    val Faint = Color(100, 100, 112)
    val Accent = Color(128, 201, 235)
    val Amber = Color(245, 184, 61)
    val AmberText = Color(252, 210, 128)
    val Agent = Color(167, 139, 250)
    val Shell = Color(94, 196, 182)
    val Ok = Color(118, 185, 0)
    val Hot = Color(235, 87, 87)
    val Claude = Color(217, 119, 87)
    val Codex = Color(214, 214, 224)
    val Agy = Color(129, 212, 140)
    val LimitBackground = Color(48, 16, 20)
    val LimitHeader = Color(120, 26, 32)
    val UserBubble = Color(40, 52, 70)
}

@Composable
fun AppTheme(content: @Composable () -> Unit) {
    MaterialTheme(
        colorScheme = darkColorScheme(
            primary = Palette.Accent,
            onPrimary = Color(10, 20, 28),
            secondary = Palette.Amber,
            background = Palette.Background,
            onBackground = Palette.Text,
            surface = Palette.Header,
            onSurface = Palette.Text,
            surfaceVariant = Palette.Card,
            onSurfaceVariant = Palette.Soft,
            error = Palette.Hot,
            outline = Palette.Border,
        ),
        content = content,
    )
}

fun providerColor(source: String) = when (source) {
    "Codex" -> Palette.Codex
    "Agy" -> Palette.Agy
    else -> Palette.Claude
}

// A thin usage bar: green, amber past 70%, red past 90%.
@Composable
fun Bar(fraction: Float, modifier: Modifier = Modifier, color: Color? = null) {
    val f = fraction.coerceIn(0f, 1f)
    val c = color ?: when {
        f > 0.9f -> Palette.Hot
        f > 0.7f -> Palette.Amber
        else -> Palette.Ok
    }
    Box(modifier.height(6.dp).clip(RoundedCornerShape(3.dp)).background(Color(255, 255, 255, 40))) {
        if (f > 0f) Box(Modifier.fillMaxWidth(f).height(6.dp).clip(RoundedCornerShape(3.dp)).background(c))
    }
}

@Composable
fun Chip(text: String, color: Color, modifier: Modifier = Modifier) {
    Text(
        text,
        color = color,
        fontSize = 11.sp,
        fontWeight = FontWeight.SemiBold,
        maxLines = 1,
        modifier = modifier.clip(RoundedCornerShape(10.dp)).background(color.copy(alpha = 0.16f)).padding(horizontal = 8.dp, vertical = 2.dp),
    )
}

@Composable
fun Metric(label: String, value: String, fraction: Float, modifier: Modifier = Modifier) {
    Row(modifier, verticalAlignment = Alignment.CenterVertically) {
        Text(label, color = Palette.Faint, fontSize = 11.sp, fontWeight = FontWeight.SemiBold)
        Spacer(Modifier.width(6.dp))
        Bar(fraction, Modifier.weight(1f))
        Spacer(Modifier.width(6.dp))
        Text(value, color = Palette.Dim, fontSize = 12.sp, maxLines = 1, overflow = TextOverflow.Clip)
    }
}
