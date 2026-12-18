// The chat window's Markdown parser against the same cases as the phone's MarkdownTest.kt.
// Run: node tests/chat/markdown.test.js
"use strict";
const assert = require("node:assert/strict");
const path = require("node:path");
const Markdown = require(path.join(__dirname, "..", "..", "src", "Chat", "web", "markdown.js"));

const tests = {
  table() {
    const b = Markdown.parse([
      "Here's the breakdown:",
      "",
      "| Option | Cost | Notes |",
      "|:-------|-----:|:-----:|",
      "| **A**  | 20   | uses `a|b` |",
      "| B      | 5 |",
    ].join("\n"));
    assert.equal(b.length, 2);
    assert.deepEqual(b[0], { type: "paragraph", text: "Here's the breakdown:" });
    assert.equal(b[1].type, "table");
    assert.deepEqual(b[1].header, ["Option", "Cost", "Notes"]);
    assert.deepEqual(b[1].align, ["start", "end", "center"]);
    assert.deepEqual(b[1].rows[0], ["**A**", "20", "uses `a|b`"]);
    assert.deepEqual(b[1].rows[1], ["B", "5", ""]); // short rows padded
  },

  tableRightAfterText() {
    const b = Markdown.parse("Results:\n| a | b |\n|---|---|\n| 1 | 2 |");
    assert.deepEqual(b[0], { type: "paragraph", text: "Results:" });
    assert.equal(b[1].type, "table");
  },

  pipeInProseIsNotATable() {
    assert.deepEqual(Markdown.parse("Run `a | b` then check.\nNext line."), [{ type: "paragraph", text: "Run `a | b` then check.\nNext line." }]);
  },

  blocks() {
    const b = Markdown.parse([
      "## Summary",
      "- first",
      "  wraps here",
      "- second",
      "  1. nested",
      "",
      "> quoted **bit**",
      "",
      "```kotlin",
      "val x = 1",
      "",
      "println(x)",
      "```",
      "---",
      "Done.",
    ].join("\n"));
    assert.deepEqual(b[0], { type: "heading", level: 2, text: "Summary" });
    const items = b[1].items;
    assert.deepEqual(items.map((i) => i.depth), [0, 0, 1]);
    assert.equal(items[0].text, "first\nwraps here");
    assert.equal(items[2].marker, "1.");
    assert.deepEqual(b[2], { type: "quote", blocks: [{ type: "paragraph", text: "quoted **bit**" }] });
    assert.deepEqual(b[3], { type: "code", lang: "kotlin", text: "val x = 1\n\nprintln(x)" });
    assert.deepEqual(b[4], { type: "rule" });
    assert.deepEqual(b[5], { type: "paragraph", text: "Done." });
  },

  unclosedFenceKeepsTheRest() {
    assert.deepEqual(Markdown.parse("```\na\nb"), [{ type: "code", lang: "", text: "a\nb" }]);
  },

  inline() {
    const nodes = Markdown.inline("Use **bold _and italic_**, `code_here`, ~~old~~ and [docs](https://x.y/z).");
    assert.equal(Markdown.plain(nodes), "Use bold and italic, code_here, old and docs.");
    const styles = new Set();
    const visit = (list) => list.forEach((n) => {
      if (n.t !== "text") styles.add(n.t + ":" + Markdown.plain([n]));
      if (n.kids) visit(n.kids);
    });
    visit(nodes);
    assert.deepEqual(styles, new Set(["bold:bold and italic", "italic:and italic", "code:code_here", "strike:old", "link:docs"]));
    assert.equal(nodes.find((n) => n.t === "link").url, "https://x.y/z");
  },

  plainTextStaysPlain() {
    for (const s of ["snake_case_name and 2 * 3 * 4", "file_path:12", "a ** b", "C:\\Users\\me\\file.txt"]) {
      const nodes = Markdown.inline(s);
      assert.equal(Markdown.plain(nodes), s);
      assert.ok(nodes.every((n) => n.t === "text"), s);
    }
  },

  escapes() {
    assert.equal(Markdown.plain(Markdown.inline("\\*not italic\\*")), "*not italic*");
  },
};

let failed = 0;
for (const [name, run] of Object.entries(tests)) {
  try { run(); }
  catch (e) { failed++; console.log(`FAIL ${name}: ${e.message}`); }
}
console.log(failed ? `${failed} of ${Object.keys(tests).length} failed` : `PASS: ${Object.keys(tests).length} Markdown checks`);
process.exit(failed ? 1 : 0);
