package com.csquaredsolutions.aiannounce.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.IntrinsicSize
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.unit.TextUnit
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.csquaredsolutions.aiannounce.Markdown

private val CodeBack = Color(14, 14, 17)
private val CodeText = Color(214, 200, 160)

/** Claude's reply drawn the way the terminal shows it: headings, lists, code, quotes and tables. */
@Composable
fun MarkdownText(source: String, modifier: Modifier = Modifier, color: Color = Palette.Text, size: TextUnit = 15.sp) {
    val blocks = remember(source) { Markdown.parse(source) }
    SelectionContainer(modifier) {
        Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
            for (b in blocks) Block(b, color, size)
        }
    }
}

@Composable
private fun Block(b: Markdown.Block, color: Color, size: TextUnit) {
    val line = (size.value * 1.4f).sp
    when (b) {
        is Markdown.Heading -> Text(
            styled(b.text),
            color = color,
            fontWeight = FontWeight.Bold,
            fontSize = when (b.level) { 1 -> size * 1.35f; 2 -> size * 1.2f; 3 -> size * 1.08f; else -> size },
            lineHeight = line * 1.15f,
            modifier = Modifier.padding(top = if (b.level <= 2) 4.dp else 0.dp),
        )
        is Markdown.Paragraph -> Text(styled(b.text), color = color, fontSize = size, lineHeight = line)
        is Markdown.Code -> Box(
            Modifier.fillMaxWidth().clip(RoundedCornerShape(6.dp)).background(CodeBack)
                .horizontalScroll(rememberScrollState()).padding(horizontal = 10.dp, vertical = 8.dp),
        ) {
            Text(b.text, color = CodeText, fontFamily = FontFamily.Monospace, fontSize = size * 0.8f, lineHeight = line * 0.8f, softWrap = false)
        }
        is Markdown.Quote -> Row(Modifier.height(IntrinsicSize.Min)) {
            Box(Modifier.width(3.dp).fillMaxHeight().background(Palette.Border))
            Column(Modifier.padding(start = 10.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                for (inner in b.blocks) Block(inner, Palette.Dim, size)
            }
        }
        is Markdown.Items -> Column(verticalArrangement = Arrangement.spacedBy(3.dp)) {
            for (item in b.items) Row(Modifier.padding(start = (item.depth * 16).dp)) {
                val ordered = item.marker.first().isDigit()
                Text(
                    if (ordered) item.marker.dropLast(1) + "." else if (item.depth == 0) "•" else "◦",
                    color = Palette.Dim, fontSize = size, lineHeight = line,
                    modifier = Modifier.width(if (ordered) 26.dp else 16.dp),
                )
                Text(styled(item.text), color = color, fontSize = size, lineHeight = line)
            }
        }
        is Markdown.Table -> MarkdownTable(b, color, size)
        Markdown.Rule -> Box(Modifier.fillMaxWidth().padding(vertical = 4.dp).height(1.dp).background(Palette.Border))
    }
}

@Composable
private fun MarkdownTable(t: Markdown.Table, color: Color, size: TextUnit) {
    // Each column as wide as its longest cell wants, within limits; wide tables scroll sideways.
    val widths = remember(t) {
        (t.header.indices).map { c ->
            val longest = (listOf(t.header) + t.rows).maxOf { Markdown.inline(it.getOrElse(c) { "" }).text.length }
            (longest * 7.5f + 20f).coerceIn(56f, 240f).dp
        }
    }
    val small = size * 0.87f
    Box(Modifier.clip(RoundedCornerShape(6.dp)).border(1.dp, Palette.Border, RoundedCornerShape(6.dp)).horizontalScroll(rememberScrollState())) {
        Column {
            TableRow(t.header, t.align, widths, Palette.Header, color, small, bold = true)
            t.rows.forEachIndexed { r, row ->
                Box(Modifier.height(1.dp).width(widths.fold(0.dp) { a, w -> a + w } + (widths.size - 1).dp).background(Palette.Border))
                TableRow(row, t.align, widths, if (r % 2 == 0) Color.Transparent else Color(255, 255, 255, 8), color, small, bold = false)
            }
        }
    }
}

@Composable
private fun TableRow(
    cells: List<String>, align: List<Markdown.Align>, widths: List<androidx.compose.ui.unit.Dp>,
    back: Color, color: Color, size: TextUnit, bold: Boolean,
) {
    Row(Modifier.height(IntrinsicSize.Min).background(back)) {
        cells.forEachIndexed { c, cell ->
            if (c > 0) Box(Modifier.width(1.dp).fillMaxHeight().background(Palette.Border))
            Text(
                styled(cell),
                color = color, fontSize = size, lineHeight = (size.value * 1.35f).sp,
                fontWeight = if (bold) FontWeight.SemiBold else null,
                textAlign = when (align.getOrNull(c)) { Markdown.Align.Center -> TextAlign.Center; Markdown.Align.End -> TextAlign.End; else -> TextAlign.Start },
                modifier = Modifier.width(widths[c]).padding(horizontal = 8.dp, vertical = 6.dp),
            )
        }
    }
}

private fun styled(source: String): AnnotatedString {
    val parsed = Markdown.inline(source)
    return buildAnnotatedString {
        append(parsed.text)
        for (s in parsed.spans) addStyle(
            when (s.style) {
                Markdown.Style.Bold -> SpanStyle(fontWeight = FontWeight.Bold)
                Markdown.Style.Italic -> SpanStyle(fontStyle = FontStyle.Italic)
                Markdown.Style.Strike -> SpanStyle(textDecoration = TextDecoration.LineThrough)
                Markdown.Style.Code -> SpanStyle(fontFamily = FontFamily.Monospace, background = CodeBack, color = CodeText)
                // shown, not followed: a link in a reply shouldn't open anything from a tap meant to select text
                Markdown.Style.Link -> SpanStyle(color = Palette.Accent, textDecoration = TextDecoration.Underline)
            },
            s.start, s.end,
        )
    }
}
