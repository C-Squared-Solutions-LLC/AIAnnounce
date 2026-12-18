"use strict";
// The Markdown Claude writes: headings, lists, quotes, fenced code, rules, tables, and inline bold,
// italic, code, strikethrough and links. A port of the phone app's Markdown.kt, so both read a reply
// the same way. parse() and inline() return plain trees; render() turns one into DOM nodes with
// textContent only, so nothing in a reply is ever treated as HTML.
const Markdown = (() => {
  const heading = /^ {0,3}(#{1,6})\s+(.*?)\s*#*\s*$/;
  const fence = /^ {0,3}(`{3,}|~{3,})\s*(\S*).*$/;
  const rule = /^ {0,3}([-*_])(\s*\1){2,}\s*$/;
  const item = /^(\s*)([-*+]|\d{1,9}[.)])\s+(.*)$/;
  const quote = /^ {0,3}>\s?(.*)$/;
  const tableSep = /^\s*\|?\s*:?-+:?\s*(\|\s*:?-+:?\s*)*\|?\s*$/;
  const blank = (s) => /^\s*$/.test(s);

  function parse(source) {
    return blocks(String(source).replace(/\r\n/g, "\n").split("\n"));
  }

  function blocks(lines) {
    const out = [];
    let i = 0;
    while (i < lines.length) {
      const line = lines[i];
      if (blank(line)) { i++; continue; }

      const f = fence.exec(line);
      if (f) {
        const mark = f[1];
        const body = [];
        i++;
        while (i < lines.length && !lines[i].trimStart().startsWith(mark)) body.push(lines[i++]);
        i++; // the closing fence, if there is one
        out.push({ type: "code", lang: f[2], text: body.join("\n") });
        continue;
      }

      const h = heading.exec(line);
      if (h) { out.push({ type: "heading", level: h[1].length, text: h[2] }); i++; continue; }
      if (rule.test(line)) { out.push({ type: "rule" }); i++; continue; }

      if (startsTable(lines, i)) {
        const header = cells(line);
        const align = cells(lines[i + 1]).map((c) => {
          const l = c.startsWith(":"), r = c.endsWith(":");
          return l && r ? "center" : r ? "end" : "start";
        });
        i += 2;
        const rows = [];
        while (i < lines.length && !blank(lines[i]) && lines[i].includes("|")) rows.push(cells(lines[i++]));
        const width = Math.max(header.length, ...rows.map((r) => r.length), 0);
        const pad = (r) => r.concat(Array(Math.max(0, width - r.length)).fill(""));
        out.push({
          type: "table",
          header: pad(header),
          align: align.concat(Array(width).fill("start")).slice(0, width),
          rows: rows.map((r) => pad(r).slice(0, width)),
        });
        continue;
      }

      if (quote.test(line)) {
        const inner = [];
        while (i < lines.length && !blank(lines[i])) {
          const q = quote.exec(lines[i]);
          inner.push(q ? q[1] : lines[i]);
          i++;
        }
        out.push({ type: "quote", blocks: blocks(inner) });
        continue;
      }

      if (item.test(line)) {
        const items = [];
        const indents = [];
        while (i < lines.length) {
          const l = lines[i];
          const m = item.exec(l);
          if (m) {
            const indent = m[1].replace(/\t/g, "    ").length;
            while (indents.length && indents[indents.length - 1] > indent) indents.pop();
            if (!indents.length || indents[indents.length - 1] < indent) indents.push(indent);
            items.push({ depth: indents.length - 1, marker: m[2], text: m[3] });
            i++;
          } else if (!blank(l) && l.startsWith(" ") && items.length) {
            // a wrapped item carries on, indented, on the next line
            items[items.length - 1].text += "\n" + l.trim();
            i++;
          } else if (blank(l) && i + 1 < lines.length && item.test(lines[i + 1])) {
            i++; // a loose list: blank lines between its items
          } else break;
        }
        out.push({ type: "list", items });
        continue;
      }

      const para = [];
      while (i < lines.length) {
        const l = lines[i];
        if (blank(l) || fence.test(l) || heading.test(l) || rule.test(l) || quote.test(l) || item.test(l)) break;
        if (para.length && startsTable(lines, i)) break;
        para.push(l.trimEnd());
        i++;
      }
      // Claude's line breaks are meant: keep them rather than reflowing the paragraph
      out.push({ type: "paragraph", text: para.map((p) => p.trimStart()).join("\n") });
    }
    return out;
  }

  // a row with pipes, then a separator row of dashes with pipes
  function startsTable(lines, i) {
    return lines[i].includes("|") && i + 1 < lines.length && lines[i + 1].includes("|") && tableSep.test(lines[i + 1]);
  }

  function cells(row) {
    let s = row.trim();
    if (s.startsWith("|")) s = s.slice(1);
    if (s.endsWith("|") && !s.endsWith("\\|")) s = s.slice(0, -1);
    const out = [];
    let cur = "";
    let code = false;
    for (let k = 0; k < s.length; k++) {
      const c = s[k];
      if (c === "\\" && s[k + 1] === "|") { cur += "|"; k++; }
      else if (c === "`") { code = !code; cur += c; }
      else if (c === "|" && !code) { out.push(cur.trim()); cur = ""; }
      else cur += c;
    }
    out.push(cur.trim());
    return out;
  }

  // ---- inline -------------------------------------------------------------------------------

  const rules = [
    [/`([^`\n]+)`/g, "code"],
    [/\[([^\]\n]+)\]\(([^)\s]+)\)/g, "link"],
    [/\*\*(?=\S)(.+?)(?<=\S)\*\*/g, "bold"],
    [/(?<!\w)__(?=\S)(.+?)(?<=\S)__(?!\w)/g, "bold"],
    [/~~(?=\S)(.+?)(?<=\S)~~/g, "strike"],
    [/(?<![*\w])\*(?=[^\s*])(.+?)(?<=[^\s*])\*(?![*\w])/g, "italic"],
    [/(?<!\w)_(?=\S)(.+?)(?<=\S)_(?!\w)/g, "italic"],
  ];
  // an escaped marker (\*) is hidden from the rules as a private-use character, then put back
  const escaped = /\\([\\`*_{}[\]()#+\-.!|~>])/g;
  const Masked = 0xe000;
  const mask = (s) => s.replace(escaped, (_, c) => String.fromCharCode(Masked + c.charCodeAt(0)));
  const unmask = (s) => s.replace(/[-]/g, (c) => String.fromCharCode(c.charCodeAt(0) - Masked));

  // [{t:"text",text}, {t:"code",text}, {t:"bold"|"italic"|"strike", kids}, {t:"link", kids, url}]
  function inline(source) {
    return walk(mask(String(source)));
  }

  function walk(s) {
    const out = [];
    let at = 0;
    while (at < s.length) {
      let best = null, style = null;
      for (const [re, st] of rules) {
        re.lastIndex = at;
        const m = re.exec(s);
        if (m && (!best || m.index < best.index)) { best = m; style = st; }
      }
      if (!best) { out.push({ t: "text", text: unmask(s.slice(at)) }); break; }
      if (best.index > at) out.push({ t: "text", text: unmask(s.slice(at, best.index)) });
      if (style === "code") out.push({ t: "code", text: unmask(best[1]) });
      else if (style === "link") out.push({ t: "link", kids: walk(best[1]), url: unmask(best[2]) });
      else out.push({ t: style, kids: walk(best[1]) });
      at = best.index + best[0].length;
    }
    return out;
  }

  // plain text of an inline tree, for measuring table columns
  function plain(nodes) {
    return nodes.map((n) => (n.kids ? plain(n.kids) : n.text)).join("");
  }

  // ---- DOM ----------------------------------------------------------------------------------

  function el(tag, cls, text) {
    const e = document.createElement(tag);
    if (cls) e.className = cls;
    if (text != null) e.textContent = text;
    return e;
  }

  // open(url) is called when a link is clicked; links never navigate on their own
  function render(source, open) {
    const root = el("div", "md");
    for (const b of parse(source)) root.append(block(b, open));
    return root;
  }

  function block(b, open) {
    switch (b.type) {
      case "heading": {
        const h = el("div", "md-h md-h" + Math.min(b.level, 4));
        h.append(spans(b.text, open));
        return h;
      }
      case "paragraph": {
        const p = el("p");
        p.append(spans(b.text, open));
        return p;
      }
      case "code": {
        const pre = el("pre", "md-code");
        const code = el("code", null, b.text);
        if (b.lang) pre.dataset.lang = b.lang;
        pre.append(code);
        return pre;
      }
      case "quote": {
        const q = el("blockquote");
        for (const inner of b.blocks) q.append(block(inner, open));
        return q;
      }
      case "list": {
        const list = el("div", "md-list");
        for (const it of b.items) {
          const row = el("div", "md-item");
          row.style.paddingLeft = it.depth * 18 + "px";
          const ordered = /^\d/.test(it.marker);
          row.append(el("span", ordered ? "md-num" : "md-bullet", ordered ? it.marker.slice(0, -1) + "." : it.depth === 0 ? "•" : "◦"));
          const text = el("span", "md-item-text");
          text.append(spans(it.text, open));
          row.append(text);
          list.append(row);
        }
        return list;
      }
      case "table": {
        const wrap = el("div", "md-table");
        const t = el("table");
        const head = el("tr");
        b.header.forEach((c, k) => head.append(cell("th", c, b.align[k], open)));
        const thead = el("thead");
        thead.append(head);
        t.append(thead);
        const body = el("tbody");
        for (const r of b.rows) {
          const tr = el("tr");
          r.forEach((c, k) => tr.append(cell("td", c, b.align[k], open)));
          body.append(tr);
        }
        t.append(body);
        wrap.append(t);
        return wrap;
      }
      default:
        return el("hr");
    }
  }

  function cell(tag, text, align, open) {
    const c = el(tag);
    if (align !== "start") c.style.textAlign = align === "end" ? "right" : "center";
    c.append(spans(text, open));
    return c;
  }

  function spans(source, open) {
    const frag = document.createDocumentFragment();
    for (const n of inline(source)) frag.append(span(n, open));
    return frag;
  }

  function span(n, open) {
    switch (n.t) {
      case "text": return document.createTextNode(n.text);
      case "code": return el("code", "md-inline-code", n.text);
      case "link": {
        const a = el("a");
        a.href = "#";
        a.title = n.url;
        for (const k of n.kids) a.append(span(k, open));
        a.addEventListener("click", (e) => { e.preventDefault(); if (open) open(n.url); });
        return a;
      }
      default: {
        const e = el(n.t === "bold" ? "strong" : n.t === "italic" ? "em" : "s");
        for (const k of n.kids) e.append(span(k, open));
        return e;
      }
    }
  }

  return { parse, inline, plain, render };
})();

if (typeof module !== "undefined") module.exports = Markdown;
