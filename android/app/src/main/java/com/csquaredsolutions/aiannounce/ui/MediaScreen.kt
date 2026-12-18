package com.csquaredsolutions.aiannounce.ui

import androidx.annotation.OptIn
import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.gestures.rememberTransformableState
import androidx.compose.foundation.gestures.transformable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.pager.HorizontalPager
import androidx.compose.foundation.pager.rememberPagerState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.KeyboardArrowLeft
import androidx.compose.material.icons.automirrored.filled.KeyboardArrowRight
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.media3.common.MediaItem
import androidx.media3.common.util.UnstableApi
import androidx.media3.datasource.okhttp.OkHttpDataSource
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.source.DefaultMediaSourceFactory
import androidx.media3.ui.PlayerView
import coil.compose.AsyncImage
import coil.request.ImageRequest
import coil.size.Precision
import com.csquaredsolutions.aiannounce.App
import com.csquaredsolutions.aiannounce.Media
import kotlinx.coroutines.launch

@Composable
fun MediaScreen(media: Media, gallery: List<Media> = listOf(media)) {
    val app = App.of(LocalContext.current)
    if (media.kind == "video") {
        val url = app.remote.mediaUrl(media.ref)
        Column(Modifier.fillMaxSize().background(Color.Black)) {
            TopBar(media.name, media.mime, background = Color.Black)
            Box(Modifier.weight(1f), contentAlignment = Alignment.Center) {
                if (url == null) Text("Not connected to the PC.", color = Palette.Dim) else Video(url)
            }
        }
        return
    }
    val pictures = gallery.filter { it.kind == "image" }.ifEmpty { listOf(media) }
    val pager = rememberPagerState(initialPage = pictures.indexOfFirst { it.ref == media.ref }.coerceAtLeast(0)) { pictures.size }
    val scope = rememberCoroutineScope()
    var zoomed by remember { mutableStateOf(false) }
    val current = pictures[pager.currentPage]
    Column(Modifier.fillMaxSize().background(Color.Black)) {
        TopBar(current.name, if (pictures.size > 1) "${pager.currentPage + 1} of ${pictures.size} · ${current.mime}" else current.mime, background = Color.Black)
        Box(Modifier.weight(1f), contentAlignment = Alignment.Center) {
            // Swipe sideways for the next picture; while zoomed in, a drag pans the picture instead.
            HorizontalPager(pager, userScrollEnabled = !zoomed, key = { pictures[it].ref }, modifier = Modifier.fillMaxSize()) { page ->
                val url = app.remote.mediaUrl(pictures[page].ref)
                Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                    if (url == null) Text("Not connected to the PC.", color = Palette.Dim)
                    else ZoomImage(url) { if (page == pager.currentPage) zoomed = it }
                }
            }
            if (!zoomed) {
                if (pager.currentPage > 0) Step(Icons.AutoMirrored.Filled.KeyboardArrowLeft, "Previous picture", Modifier.align(Alignment.CenterStart)) {
                    scope.launch { pager.animateScrollToPage(pager.currentPage - 1) }
                }
                if (pager.currentPage < pictures.lastIndex) Step(Icons.AutoMirrored.Filled.KeyboardArrowRight, "Next picture", Modifier.align(Alignment.CenterEnd)) {
                    scope.launch { pager.animateScrollToPage(pager.currentPage + 1) }
                }
            }
        }
    }
    LaunchedEffect(pager.currentPage) { zoomed = false }
}

@Composable
private fun Step(icon: ImageVector, label: String, modifier: Modifier, onClick: () -> Unit) {
    IconButton(
        onClick = onClick,
        modifier = modifier.padding(8.dp).size(44.dp).clip(CircleShape).background(Color(0, 0, 0, 140)),
    ) { Icon(icon, label, tint = Color.White, modifier = Modifier.size(32.dp)) }
}

@Composable
private fun ZoomImage(url: String, onZoom: (Boolean) -> Unit) {
    val loader = rememberImageLoader()
    val context = LocalContext.current
    // Decode the picture itself, not a screen-sized copy, so zooming in shows its real detail.
    // 4096 px caps the bitmap's memory; anything smaller loads at full resolution.
    val request = remember(url) { ImageRequest.Builder(context).data(url).size(4096, 4096).precision(Precision.INEXACT).build() }
    var scale by remember { mutableFloatStateOf(1f) }
    var offset by remember { mutableStateOf(Offset.Zero) }
    val transform = rememberTransformableState { zoom, pan, _ ->
        scale = (scale * zoom).coerceIn(1f, 12f)
        offset = if (scale == 1f) Offset.Zero else offset + pan
        onZoom(scale > 1f)
    }
    AsyncImage(
        model = request,
        imageLoader = loader,
        contentDescription = null,
        contentScale = ContentScale.Fit,
        modifier = Modifier
            .fillMaxSize()
            .pointerInput(Unit) {
                detectTapGestures(onDoubleTap = {
                    if (scale > 1f) { scale = 1f; offset = Offset.Zero } else scale = 2.5f
                    onZoom(scale > 1f)
                })
            }
            // at normal size a one-finger drag belongs to the pager, so it can turn the page
            .transformable(transform, canPan = { scale > 1f })
            .graphicsLayer(scaleX = scale, scaleY = scale, translationX = offset.x, translationY = offset.y),
    )
}

// Streams from the PC through the pinned, authenticated client; seeking uses HTTP ranges.
@OptIn(UnstableApi::class)
@Composable
private fun Video(url: String) {
    val context = LocalContext.current
    val app = App.of(context)
    val player = remember(url) {
        val client = app.remote.mediaClient()
        val builder = ExoPlayer.Builder(context)
        if (client != null) builder.setMediaSourceFactory(DefaultMediaSourceFactory(OkHttpDataSource.Factory(client)))
        builder.build().apply {
            setMediaItem(MediaItem.fromUri(url))
            prepare()
            playWhenReady = true
        }
    }
    DisposableEffect(player) { onDispose { player.release() } }
    AndroidView(factory = { PlayerView(it).apply { this.player = player } }, modifier = Modifier.fillMaxSize())
}
