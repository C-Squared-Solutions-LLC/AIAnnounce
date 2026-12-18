package com.csquaredsolutions.aiannounce

import com.csquaredsolutions.aiannounce.Markdown.Align
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class MarkdownTest {
    @Test fun table() {
        val b = Markdown.parse(
            """
            Here's the breakdown:

            | Option | Cost | Notes |
            |:-------|-----:|:-----:|
            | **A**  | 20   | uses `a|b` |
            | B      | 5 |
            """.trimIndent(),
        )
        assertEquals(2, b.size)
        assertEquals(Markdown.Paragraph("Here's the breakdown:"), b[0])
        val t = b[1] as Markdown.Table
        assertEquals(listOf("Option", "Cost", "Notes"), t.header)
        assertEquals(listOf(Align.Start, Align.End, Align.Center), t.align)
        assertEquals(listOf("**A**", "20", "uses `a|b`"), t.rows[0])
        assertEquals(listOf("B", "5", ""), t.rows[1]) // short rows padded
    }

    @Test fun tableRightAfterText() {
        val b = Markdown.parse("Results:\n| a | b |\n|---|---|\n| 1 | 2 |")
        assertEquals(Markdown.Paragraph("Results:"), b[0])
        assertTrue(b[1] is Markdown.Table)
    }

    @Test fun pipeInProseIsNotATable() {
        val b = Markdown.parse("Run `a | b` then check.\nNext line.")
        assertEquals(listOf(Markdown.Paragraph("Run `a | b` then check.\nNext line.")), b)
    }

    @Test fun blocks() {
        val b = Markdown.parse(
            """
            ## Summary
            - first
              wraps here
            - second
              1. nested
            
            > quoted **bit**

            ```kotlin
            val x = 1
            
            println(x)
            ```
            ---
            Done.
            """.trimIndent(),
        )
        assertEquals(Markdown.Heading(2, "Summary"), b[0])
        val items = (b[1] as Markdown.Items).items
        assertEquals(listOf(0, 0, 1), items.map { it.depth })
        assertEquals("first\nwraps here", items[0].text)
        assertEquals("1.", items[2].marker)
        assertEquals(Markdown.Quote(listOf(Markdown.Paragraph("quoted **bit**"))), b[2])
        assertEquals(Markdown.Code("kotlin", "val x = 1\n\nprintln(x)"), b[3])
        assertEquals(Markdown.Rule, b[4])
        assertEquals(Markdown.Paragraph("Done."), b[5])
    }

    @Test fun unclosedFenceKeepsTheRest() {
        assertEquals(listOf(Markdown.Code("", "a\nb")), Markdown.parse("```\na\nb"))
    }

    @Test fun inline() {
        val i = Markdown.inline("Use **bold _and italic_**, `code_here`, ~~old~~ and [docs](https://x.y/z).")
        assertEquals("Use bold and italic, code_here, old and docs.", i.text)
        val styles = i.spans.map { it.style to i.text.substring(it.start, it.end) }.toSet()
        assertEquals(
            setOf(
                Markdown.Style.Italic to "and italic",
                Markdown.Style.Bold to "bold and italic",
                Markdown.Style.Code to "code_here",
                Markdown.Style.Strike to "old",
                Markdown.Style.Link to "docs",
            ),
            styles,
        )
        assertEquals("https://x.y/z", i.spans.single { it.style == Markdown.Style.Link }.url)
    }

    @Test fun plainTextStaysPlain() {
        for (s in listOf("snake_case_name and 2 * 3 * 4", "file_path:12", "a ** b", "C:\\Users\\me\\file.txt")) {
            val i = Markdown.inline(s)
            assertEquals(s, i.text)
            assertTrue(s, i.spans.isEmpty())
        }
    }

    @Test fun escapes() {
        assertEquals("*not italic*", Markdown.inline("\\*not italic\\*").text)
    }
}
