package com.csquaredsolutions.aiannounce

// The Markdown Claude writes: headings, lists, quotes, fenced code, rules, tables, and inline
// bold, italic, code, strikethrough and links. Pure Kotlin so it can be tested off the device.
object Markdown {

    sealed interface Block
    data class Heading(val level: Int, val text: String) : Block
    data class Paragraph(val text: String) : Block
    data class Code(val lang: String, val text: String) : Block
    data class Quote(val blocks: List<Block>) : Block
    data class ListItem(val depth: Int, val marker: String, val text: String)
    data class Items(val items: List<ListItem>) : Block
    data class Table(val header: List<String>, val align: List<Align>, val rows: List<List<String>>) : Block
    data object Rule : Block

    enum class Align { Start, Center, End }

    private val heading = Regex("""^ {0,3}(#{1,6})\s+(.*?)\s*#*\s*$""")
    private val fence = Regex("""^ {0,3}(`{3,}|~{3,})\s*(\S*).*$""")
    private val rule = Regex("""^ {0,3}([-*_])(\s*\1){2,}\s*$""")
    private val item = Regex("""^(\s*)([-*+]|\d{1,9}[.)])\s+(.*)$""")
    private val quote = Regex("""^ {0,3}>\s?(.*)$""")
    private val tableSep = Regex("""^\s*\|?\s*:?-+:?\s*(\|\s*:?-+:?\s*)*\|?\s*$""")

    fun parse(source: String): List<Block> = blocks(source.replace("\r\n", "\n").split('\n'))

    private fun blocks(lines: List<String>): List<Block> {
        val out = ArrayList<Block>()
        var i = 0
        while (i < lines.size) {
            val line = lines[i]
            if (line.isBlank()) { i++; continue }

            val f = fence.matchEntire(line)
            if (f != null) {
                val mark = f.groupValues[1]
                val body = ArrayList<String>()
                i++
                while (i < lines.size && !lines[i].trimStart().startsWith(mark)) body.add(lines[i++])
                i++ // the closing fence, if there is one
                out.add(Code(f.groupValues[2], body.joinToString("\n")))
                continue
            }

            val h = heading.matchEntire(line)
            if (h != null) { out.add(Heading(h.groupValues[1].length, h.groupValues[2])); i++; continue }
            if (rule.matches(line)) { out.add(Rule); i++; continue }

            if (startsTable(lines, i)) {
                val header = cells(line)
                val align = cells(lines[i + 1]).map {
                    val l = it.startsWith(':'); val r = it.endsWith(':')
                    if (l && r) Align.Center else if (r) Align.End else Align.Start
                }
                i += 2
                val rows = ArrayList<List<String>>()
                while (i < lines.size && lines[i].isNotBlank() && lines[i].contains('|')) rows.add(cells(lines[i++]))
                val width = maxOf(header.size, rows.maxOfOrNull { it.size } ?: 0)
                fun pad(r: List<String>) = r + List(width - r.size) { "" }
                out.add(Table(pad(header), (align + List(width) { Align.Start }).take(width), rows.map { pad(it).take(width) }))
                continue
            }

            if (quote.matches(line)) {
                val inner = ArrayList<String>()
                while (i < lines.size && lines[i].isNotBlank()) {
                    val q = quote.matchEntire(lines[i])
                    inner.add(q?.groupValues?.get(1) ?: lines[i])
                    i++
                }
                out.add(Quote(blocks(inner)))
                continue
            }

            if (item.matches(line)) {
                val items = ArrayList<ListItem>()
                val indents = ArrayList<Int>()
                while (i < lines.size) {
                    val l = lines[i]
                    val m = item.matchEntire(l)
                    if (m != null) {
                        val indent = m.groupValues[1].replace("\t", "    ").length
                        while (indents.isNotEmpty() && indents.last() > indent) indents.removeAt(indents.size - 1)
                        if (indents.isEmpty() || indents.last() < indent) indents.add(indent)
                        items.add(ListItem(indents.size - 1, m.groupValues[2], m.groupValues[3]))
                        i++
                    } else if (l.isNotBlank() && l.startsWith(" ") && items.isNotEmpty()) {
                        // a wrapped item carries on, indented, on the next line
                        val last = items.removeAt(items.size - 1)
                        items.add(last.copy(text = last.text + "\n" + l.trim()))
                        i++
                    } else if (l.isBlank() && i + 1 < lines.size && item.matches(lines[i + 1])) {
                        i++ // a loose list: blank lines between its items
                    } else break
                }
                out.add(Items(items))
                continue
            }

            val para = ArrayList<String>()
            while (i < lines.size) {
                val l = lines[i]
                if (l.isBlank() || fence.matches(l) || heading.matches(l) || rule.matches(l) || quote.matches(l) || item.matches(l)) break
                if (para.isNotEmpty() && startsTable(lines, i)) break
                para.add(l.trimEnd()); i++
            }
            // Claude's line breaks are meant: keep them rather than reflowing the paragraph
            out.add(Paragraph(para.joinToString("\n") { it.trimStart() }))
        }
        return out
    }

    // a row with pipes, then a separator row of dashes with pipes
    private fun startsTable(lines: List<String>, i: Int) =
        lines[i].contains('|') && i + 1 < lines.size && lines[i + 1].contains('|') && tableSep.matches(lines[i + 1])

    private fun cells(row: String): List<String> {
        var s = row.trim()
        if (s.startsWith("|")) s = s.substring(1)
        if (s.endsWith("|") && !s.endsWith("\\|")) s = s.dropLast(1)
        val out = ArrayList<String>()
        val cur = StringBuilder()
        var code = false
        var k = 0
        while (k < s.length) {
            val c = s[k]
            when {
                c == '\\' && k + 1 < s.length && s[k + 1] == '|' -> { cur.append('|'); k++ }
                c == '`' -> { code = !code; cur.append(c) }
                c == '|' && !code -> { out.add(cur.toString().trim()); cur.clear() }
                else -> cur.append(c)
            }
            k++
        }
        out.add(cur.toString().trim())
        return out
    }

    // ---- inline --------------------------------------------------------------------------

    enum class Style { Bold, Italic, Code, Strike, Link }
    data class Span(val start: Int, val end: Int, val style: Style, val url: String? = null)
    data class Inline(val text: String, val spans: List<Span>)

    private val inlineRules: List<Pair<Regex, Style>> = listOf(
        Regex("""`([^`\n]+)`""") to Style.Code,
        Regex("""\[([^\]\n]+)]\(([^)\s]+)\)""") to Style.Link,
        Regex("""\*\*(?=\S)(.+?)(?<=\S)\*\*""") to Style.Bold,
        Regex("""(?<![\w])__(?=\S)(.+?)(?<=\S)__(?![\w])""") to Style.Bold,
        Regex("""~~(?=\S)(.+?)(?<=\S)~~""") to Style.Strike,
        Regex("""(?<![*\w])\*(?=[^\s*])(.+?)(?<=[^\s*])\*(?![*\w])""") to Style.Italic,
        Regex("""(?<![\w])_(?=\S)(.+?)(?<=\S)_(?![\w])""") to Style.Italic,
    )

    fun inline(source: String): Inline {
        val text = StringBuilder()
        val spans = ArrayList<Span>()
        fun walk(s: String) {
            var at = 0
            while (at < s.length) {
                var best: MatchResult? = null
                var bestStyle = Style.Bold
                for ((re, style) in inlineRules) {
                    val m = re.find(s, at) ?: continue
                    if (best == null || m.range.first < best.range.first) { best = m; bestStyle = style }
                }
                if (best == null) { text.append(s, at, s.length); break }
                text.append(s, at, best.range.first)
                val start = text.length
                when (bestStyle) {
                    Style.Code -> text.append(best.groupValues[1])
                    else -> walk(best.groupValues[1])
                }
                spans.add(Span(start, text.length, bestStyle, if (bestStyle == Style.Link) best.groupValues[2] else null))
                at = best.range.last + 1
            }
        }
        // an escaped marker (\*) is hidden from the rules as a private-use character, then put back
        walk(source.replace(escaped) { (Masked + it.groupValues[1][0].code).toChar().toString() })
        for (k in text.indices) if (text[k].code in Masked..Masked + 0x7F) text.setCharAt(k, (text[k].code - Masked).toChar())
        return Inline(text.toString(), spans)
    }

    private val escaped = Regex("""\\([\\`*_{}\[\]()#+\-.!|~>])""")
    private const val Masked = 0xE000
}
