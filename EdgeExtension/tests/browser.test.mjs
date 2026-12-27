import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import test from "node:test";
import { runBrowserHtml } from "../tools/browser.mjs";

const source = name => readFileSync(new URL("../" + name, import.meta.url), "utf8");
function pageHtml(name) {
    const html = source(name + ".html");
    const styles = Array.from(html.matchAll(/<link[^>]+rel="stylesheet"[^>]+href="([^"]+)"[^>]*>/g),
        ([, path]) => source(path)).join("\n");
    return html.replace(/<link[^>]+>|<script[^>]+><\/script>/g, "")
        .replace("</head>", "<style>" + styles + "</style></head>")
        .replace("</body>", "");
}

function browserResult(html, files) {
    const output = runBrowserHtml(html, files).match(/<pre id="test-results">([^<]+)<\/pre>/)?.[1];
    assert.ok(output, "The browser must finish all checks.");
    const result = JSON.parse(output);
    assert.deepEqual(result.errors, []);
    return result;
}

test("native browser parsing recognizes real RSS, Atom and JSON feeds without trusting HTML or MIME hints", () => {
    const result = browserResult(`<!doctype html><pre id="test-results"></pre>
<script>${source("feed-document.js")}</script>
<script>
const errors = [];
let checks = 0;
function check(name, action) { try { action(); checks++; } catch (error) { errors.push(name + ": " + error.message); } }
function require(value, message) { if (!value) throw new Error(message); }
const parse = text => WinNewsWireFeedDocument.parse(text, "https://example.com/blog/page");
check("RSS", () => {
    const result = parse('<rss version="2.0"><channel><title>News &amp; Views</title></channel></rss>');
    require(result.kind === "feed" && result.format === "RSS" && result.title === "News & Views", "RSS title/format");
});
check("RSS 1.0", () => require(parse('<rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#" xmlns="http://purl.org/rss/1.0/"><channel><title>RDF</title></channel></rdf:RDF>').format === "RSS", "RDF feed"));
check("Atom", () => require(parse('<feed xmlns="http://www.w3.org/2005/Atom"><title>Atom</title></feed>').format === "Atom", "Atom namespace"));
check("JSON Feed", () => require(parse(JSON.stringify({ version: "https://jsonfeed.org/version/1.1", title: "JSON", items: [{ id: "1", content_text: "Article" }] })).format === "JSON Feed", "JSON Feed version"));
check("ordinary JSON", () => require(parse('{"title":"Not a feed","items":[]}').kind === "invalid", "JSON must declare its format"));
check("bad JSON items", () => require(parse('{"version":"https://jsonfeed.org/version/1","title":"Bad","items":[null]}').kind === "invalid", "Reject invalid items"));
check("malformed XML", () => require(parse('<rss><channel></rss>').kind === "invalid", "Do not accept broken XML"));
check("RSS without a channel", () => require(parse('<rss/>').kind === "invalid", "Require a channel"));
check("wrong Atom namespace", () => require(parse('<feed xmlns="https://not-atom.example/"/>').kind === "invalid", "Reject unrelated XML"));
check("DTD", () => require(parse('<!DOCTYPE rss [<!ENTITY title "Injected">]><rss><channel><title>&title;</title></channel></rss>').kind === "invalid", "Do not expand entities"));
check("HTML posing as RSS", () => require(parse('<!doctype html><html><head><title>Error</title></head><body>RSS unavailable</body></html>').kind === "html", "HTML must not be a feed"));
check("metadata and links", () => {
    const document = new DOMParser().parseFromString('<html><head><base href="https://feeds.example.net/blog/"><link rel="alternate stylesheet" type="application/rss+xml; charset=utf-8" href="../rss?x=1&amp;y=2#top" title="News"><link rel="alternate" type="application/atom+xml" href="../rss?x=1&amp;y=2#other"><link rel="alternate" type="application/feed+json" href="index.json"><link rel="alternate" type="text/html" href="about"></head><body><a href="/atom.xml">Atom</a><a href="javascript:alert(1)">Feed</a><a href="https://user:secret@example.com/rss">Private</a><a href="/about.html">About</a></body></html>', "text/html");
    const result = WinNewsWireFeedDocument.collect(document, "https://example.com/page");
    require(result.candidates.length === 3, "Deduplicate and filter candidates");
    require(result.candidates[0].url === "https://feeds.example.net/rss?x=1&y=2", "Resolve base/relative links and preserve queries");
    require(result.candidates[1].url === "https://feeds.example.net/blog/index.json", "JSON metadata");
});
check("same-language alternate pages", () => {
    const result = parse('<html lang="en-GB"><head><link rel="alternate" hreflang="en" href="/blog/page"><link rel="alternate" hreflang="fr" href="/fr"><link rel="alternate" hreflang="en" href="https://user:secret@example.com/private"><link rel="alternate" hreflang="en-gb" href="https://regional.example.net/news"><link rel="alternate" type="text/html" hreflang="en-US" href="/us"><link rel="alternate" hreflang="en-AU" href="/au"></head></html>');
    require(result.kind === "html" && result.candidates.length === 0, "HTML alternates are not feed candidates");
    require(result.alternatePages?.length === 2, "Bound same-language alternatives and exclude self, other languages, and credentials");
    require(result.alternatePages[0].url === "https://regional.example.net/news", "Preserve the cross-domain regional alternate");
    require(result.alternatePages[1].url === "https://example.com/us", "Resolve the second alternate against the page");
});
document.getElementById("test-results").textContent = JSON.stringify({ checks, errors });
</script>`);
    assert.equal(result.checks, 13);
});

test("the offscreen parser accepts inert styles without CSP errors and keeps scripts and network blocked", () => {
    const html = source("feed-parser.html")
        .replace('<script src="feed-document.js"></script>',
            '<script src="test-bootstrap.js"></script><script src="feed-document.js"></script>')
        + '<pre id="test-results"></pre><script src="test-driver.js"></script>';
    browserResult(html, {
        "feed-document.js": source("feed-document.js"),
        "feed-parser.js": source("feed-parser.js"),
        "test-bootstrap.js": `
const policyEvents = [];
const record = event => policyEvents.push({ directive: event.effectiveDirective, blockedURI: event.blockedURI });
document.addEventListener("securitypolicyviolation", record);
const originalParse = DOMParser.prototype.parseFromString;
DOMParser.prototype.parseFromString = function(...args) {
    const parsed = originalParse.apply(this, args);
    parsed.addEventListener("securitypolicyviolation", record);
    return parsed;
};
globalThis.chrome = { runtime: {
    id: "parser-test",
    onMessage: { addListener: listener => { globalThis.parserMessage = listener; } }
} };
`,
        "test-driver.js": `
(async () => {
    const errors = [];
    const require = (value, message) => { if (!value) throw new Error(message); };
    const settle = () => new Promise(resolve => setTimeout(resolve, 50));
    const parse = text => {
        let response;
        parserMessage({ target: "feed-parser", text, url: "https://example.com/page" },
            { id: chrome.runtime.id }, value => { response = value; });
        require(response?.result && !response.error, "The parser must return its result");
        return response.result;
    };
    try {
        require(parse('<rss><channel><title>News</title></channel></rss>').format === "RSS", "Still recognize RSS");
        require(parse('<rss><channel></rss>').kind === "invalid", "Still reject malformed XML");
        const html = parse('<html><head><style>body { color: red; }</style><link rel="alternate" type="application/rss+xml" href="/rss.xml"></head><body style="color: blue"><script>globalThis.publisherExecuted=true</script></body></html>');
        require(html.kind === "html" && html.candidates[0]?.url === "https://example.com/rss.xml",
            "Discover feeds in styled HTML");
        require(!globalThis.publisherExecuted && !document.querySelector('link[rel="alternate"]'),
            "Keep publisher documents detached and scripts inert");
        await settle();
        if (policyEvents.some(event => event.directive.startsWith("style-src") && event.blockedURI === "inline")) {
            errors.push("Parsing styled HTML and malformed XML must not emit inline-style CSP violations");
        }
        const script = document.createElement("script");
        script.textContent = "globalThis.inlineScriptExecuted=true";
        document.body.append(script);
        const stylesheet = document.createElement("link");
        stylesheet.rel = "stylesheet";
        stylesheet.href = "https://example.invalid/forbidden.css";
        document.head.append(stylesheet);
        const image = document.createElement("img");
        image.src = "https://example.invalid/forbidden.png";
        document.body.append(image);
        let fetchBlocked = false;
        try { await fetch("https://example.invalid/forbidden-data"); }
        catch { fetchBlocked = true; }
        await settle();
        require(!globalThis.inlineScriptExecuted && policyEvents.some(event =>
            event.directive === "script-src-elem" && event.blockedURI === "inline"), "Keep inline scripts blocked by CSP");
        require(fetchBlocked, "Keep parser network requests blocked");
        for (const directive of ["style-src-elem", "img-src", "connect-src"]) {
            require(policyEvents.some(event => event.directive === directive
                && event.blockedURI.startsWith("https://example.invalid")), "Keep external " + directive + " blocked by CSP");
        }
    } catch (error) { errors.push(error.message); }
    document.getElementById("test-results").textContent = JSON.stringify({ errors });
})();
`
    });
});

test("the native popup selects actual feed URLs, renders titles as text, and disables unconfirmed handoff", () => {
    const popup = pageHtml("popup");
    const result = browserResult(popup + `<style>#test-results { display: none; }</style><pre id="test-results"></pre><script>
const commands = [];
const longFeedUrl = "https://feeds.example.net/atom?source=" + "reader-".repeat(48) + "&format=atom";
let result = { url: "https://example.com/page", feeds: [
    { title: '<img src=x onerror="window.injected=true">', url: "https://example.com/rss?a=1&b=2", format: "RSS" },
    { title: "Atom", url: longFeedUrl, format: "Atom" }
], issues: [], limited: false };
globalThis.chrome = {
    tabs: { query: async () => [{ id: 17, url: "https://example.com/page" }] },
    storage: { local: { get: async () => ({ useDefaultReader: false }) } },
    runtime: {
        sendMessage: async command => { commands.push(command); return command.type === "subscribe-feed" ? { opened: true } : result; },
        openOptionsPage: async () => {}
    }
};
</script><script>${source("popup.js")}</script><script>
(async () => {
    const errors = [];
    const settle = () => new Promise(resolve => setTimeout(resolve, 0));
    const require = (value, message) => { if (!value) throw new Error(message); };
    try {
        await settle();
        require(document.querySelectorAll('#feed-list input').length === 2, "Render both feeds");
        require(!document.querySelector('#subscribe').disabled, "Enable confirmed choices");
        require(!document.querySelector('#feed-list img') && !window.injected, "Do not execute feed titles");
        const footer = document.querySelector('footer');
        const rightAction = document.querySelector('#settings').getBoundingClientRect();
        const leftAction = document.querySelector('#refresh').getBoundingClientRect();
        const primary = document.querySelector('#subscribe').getBoundingClientRect();
        const gap = parseFloat(getComputedStyle(footer).columnGap);
        const longUrl = document.querySelectorAll('.feed-url')[1];
        const header = document.querySelector('header');
        const panel = document.body.getBoundingClientRect();
        const panelStyle = getComputedStyle(document.body);
        const hitsPanel = (x, y) => document.body.contains(document.elementFromPoint(x, y));
        const corners = [[panel.left + 1, panel.top + 1], [panel.right - 1, panel.top + 1],
            [panel.left + 1, panel.bottom - 1], [panel.right - 1, panel.bottom - 1]];
        for (const [passed, message] of [
            [!document.querySelector('main').textContent.includes('A feed is added only after you confirm in the reader.'),
                "Remove the confirmation hint"],
            [Math.abs(rightAction.right - footer.getBoundingClientRect().right) < 1
                && Math.abs(rightAction.left - leftAction.right - gap) < 1,
                "Keep both footer actions together at the right edge"],
            [Math.max(leftAction.height, rightAction.height) + 4 <= primary.height,
                "Make footer actions shorter than the primary button"],
            [longUrl.getBoundingClientRect().height <= 2 * parseFloat(getComputedStyle(longUrl).lineHeight) + 1
                && longUrl.scrollHeight > longUrl.clientHeight,
                "Clamp long URLs to two visible lines"],
            [longUrl.title === longFeedUrl && longUrl.tagName === "A" && longUrl.href === longFeedUrl,
                "Keep the complete URL in the hover tooltip and native Copy link address"],
            [!document.querySelector('#diagnostics'), "Remove Feed checks from the popup"],
            [getComputedStyle(header).backgroundColor !== "rgba(0, 0, 0, 0)"
                && getComputedStyle(header).backgroundColor !== getComputedStyle(document.body).backgroundColor
                && Math.abs(header.getBoundingClientRect().left - panel.left - parseFloat(panelStyle.borderLeftWidth)) < 1
                && Math.abs(header.getBoundingClientRect().right - panel.right + parseFloat(panelStyle.borderRightWidth)) < 1,
                "Give the full-width header a different surface from the body"],
            [panel.bottom <= innerHeight && corners.every(([x, y]) => hitsPanel(x, y))
                && corners.slice(0, 2).every(([x, y]) => header.contains(document.elementFromPoint(x, y)))
                && hitsPanel(panel.left + panel.width / 2, panel.top + 2)
                && hitsPanel(panel.left + panel.width / 2, panel.bottom - 2),
                "Keep the popup corners square and completely filled"]
        ]) {
            if (!passed) errors.push(message);
        }
        const range = document.createRange();
        range.selectNodeContents(longUrl);
        const selection = document.getSelection();
        selection.removeAllRanges();
        selection.addRange(range);
        require(selection.toString() === longFeedUrl, "Keep the complete URL selectable for copying");
        selection.removeAllRanges();
        const locationBefore = location.href;
        longUrl.click();
        require(document.querySelectorAll('#feed-list input')[1].checked && location.href === locationBefore,
            "Clicking a URL still selects its feed without navigating away");
        document.querySelector('#subscribe-form').dispatchEvent(new Event("submit", { cancelable: true }));
        await settle();
        require(commands.at(-1).feedUrl === longFeedUrl, "Send the complete selected feed URL, not its clipped display");
        result = { url: "https://example.com/page", feeds: [], issues: [{ url: "https://example.com/rss", message: "HTTP 404" }], limited: false };
        document.querySelector('#refresh').click();
        await settle();
        require(document.querySelector('#subscribe').disabled && document.querySelector('#feeds').hidden, "Empty discovery disables subscription");
        require(!document.querySelector('#diagnostics'), "Do not render per-address debug checks");
        result = { error: "Network unavailable" };
        document.querySelector('#refresh').click();
        await settle();
        require(document.querySelector('#error').textContent === "Network unavailable", "Show errors");
        require(document.querySelector('#subscribe').disabled && !document.querySelector('#refresh').disabled, "Allow retry but not unconfirmed handoff");
    } catch (error) { errors.push(error.message); }
    document.getElementById("test-results").textContent = JSON.stringify({ errors });
})();
</script></body>`);
    assert.deepEqual(result.errors, []);
});

test("the native options page matches the popup theme and preserves reader settings", () => {
    const result = browserResult(pageHtml("options") + `<pre id="test-results"></pre><script>
const saved = [];
let failSave = false;
globalThis.chrome = { storage: { local: {
    get: async () => ({ useDefaultReader: true }),
    set: async value => { if (failSave) throw new Error("Storage unavailable"); saved.push(value); }
} } };
</script><script>
globalThis.optionsReady = (async () => { ${source("options.js")} })();
</script><script>
(async () => {
    const errors = [];
    const require = (value, message) => { if (!value) throw new Error(message); };
    const settle = () => new Promise(resolve => setTimeout(resolve, 0));
    try {
        await optionsReady;
        const reference = document.createElement("iframe");
        reference.style.cssText = "position:fixed;left:-10000px;top:0;width:370px;border:0";
        const loaded = new Promise(resolve => { reference.onload = resolve; });
        reference.srcdoc = ${JSON.stringify(pageHtml("popup") + "</body>")};
        document.body.append(reference);
        await loaded;
        const popup = reference.contentDocument;
        const popupPrimary = popup.querySelector("#subscribe");
        const header = document.querySelector("header");
        const form = document.querySelector("#settings");
        const save = form.querySelector("button");
        // Compare settled styling rather than the disabled-to-enabled animation.
        for (const button of [save, popupPrimary]) button.style.transition = "none";
        popupPrimary.disabled = false;
        const primaryStyle = reference.contentWindow.getComputedStyle(popupPrimary);
        const buttonDifferences = ["backgroundImage", "borderRadius", "boxShadow", "color"]
            .filter(property => getComputedStyle(save)[property] !== primaryStyle[property])
            .map(property => property + ": " + getComputedStyle(save)[property] + " instead of " + primaryStyle[property]);
        for (const [passed, message] of [
            [header && Math.abs(header.getBoundingClientRect().left) < 1
                && Math.abs(header.getBoundingClientRect().right - document.documentElement.clientWidth) < 1,
                "Give options a full-width branded header"],
            [header && getComputedStyle(header).backgroundColor === reference.contentWindow.getComputedStyle(popup.querySelector("header")).backgroundColor
                && getComputedStyle(document.body).backgroundColor === reference.contentWindow.getComputedStyle(popup.body).backgroundColor
                && getComputedStyle(header).backgroundColor !== getComputedStyle(document.body).backgroundColor,
                "Match the popup's two-tone header and body colors"],
            [buttonDifferences.length === 0,
                "Give Save the same primary button styling as the popup: " + buttonDifferences.join("; ")],
            [document.body.getBoundingClientRect().width > 370
                && document.documentElement.scrollWidth <= document.documentElement.clientWidth,
                "Keep the settings page responsive rather than popup-sized"]
        ]) {
            if (!passed) errors.push(message);
        }
        require(form.elements.reader.value === "default" && !save.disabled, "Restore the saved reader in the styled form");
        form.elements.reader.value = "winnewswire";
        form.dispatchEvent(new Event("submit", { cancelable: true }));
        await settle();
        require(saved[0]?.useDefaultReader === false && document.querySelector("#status").textContent === "Settings saved.",
            "Save the reader preference and retain its confirmation");
        failSave = true;
        form.dispatchEvent(new Event("submit", { cancelable: true }));
        await settle();
        require(!document.querySelector("#error").hidden && document.querySelector("#error").textContent.includes("Storage unavailable")
            && document.querySelector("#status").textContent === "" && !save.disabled,
            "Keep save errors visible and allow retry");
    } catch (error) { errors.push(error.message); }
    document.getElementById("test-results").textContent = JSON.stringify({ errors });
})();
</script></body>`);
    assert.deepEqual(result.errors, []);
});
