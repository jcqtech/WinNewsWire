(() => {
    const feedTypes = new Set([
        "application/rss+xml", "application/atom+xml", "application/rdf+xml",
        "application/feed+json", "application/json", "text/xml", "application/xml"
    ]);
    const limit = 12;

    function feedUrl(value, base) {
        try {
            const url = new URL(value, base);
            if (!["http:", "https:"].includes(url.protocol) || url.username || url.password) return null;
            url.hash = "";
            return url.href;
        } catch { return null; }
    }

    function collect(document, pageUrl) {
        const candidates = [];
        const alternatePages = [];
        const seen = new Set();
        const base = feedUrl(document.querySelector("base[href]")?.getAttribute("href") ?? pageUrl, pageUrl) ?? pageUrl;
        function add(value, title) {
            const url = feedUrl(value, base);
            if (!url || seen.has(url) || candidates.length >= limit) return;
            seen.add(url);
            candidates.push({ url, title: (title ?? "").trim().slice(0, 200) });
        }
        const root = document.documentElement;
        const language = (root?.getAttribute("lang") ?? "").toLowerCase().split("-")[0];
        const direct = ["rss", "RDF", "feed"].includes(root?.localName)
            || /(?:xml|json|rss|atom)/i.test(document.contentType ?? "");
        if (direct) add(pageUrl, document.title);
        for (const link of document.querySelectorAll("link[href][rel]")) {
            const type = (link.getAttribute("type") ?? "").split(";")[0].trim().toLowerCase();
            if (!(link.getAttribute("rel") ?? "").toLowerCase().split(/\s+/).includes("alternate")) continue;
            if (feedTypes.has(type)) {
                add(link.getAttribute("href"), link.getAttribute("title"));
            } else if (language && ["", "text/html", "application/xhtml+xml"].includes(type)
                && (link.getAttribute("hreflang") ?? "").toLowerCase().split("-")[0] === language) {
                const url = feedUrl(link.getAttribute("href"), base);
                if (url && url !== feedUrl(pageUrl) && alternatePages.length < 2
                    && !alternatePages.some(page => page.url === url)) {
                    alternatePages.push({ url, title: (link.getAttribute("title") ?? "").trim().slice(0, 200) });
                }
            }
        }
        for (const link of Array.from(document.querySelectorAll("a[href]")).slice(0, 2000)) {
            const url = feedUrl(link.getAttribute("href"), base);
            if (!url) continue;
            const parsed = new URL(url);
            const type = (link.getAttribute("type") ?? "").split(";")[0].trim().toLowerCase();
            if (feedTypes.has(type)
                || /(?:^|\/)(?:feeds?|rss|atom)(?:[./_-]|$)|\.(?:rss|atom|xml|json)$/i.test(parsed.pathname)
                || /^(?:rss|rss2|atom|json)$/i.test(parsed.searchParams.get("feed") ?? parsed.searchParams.get("format") ?? "")) {
                add(url, link.getAttribute("title") || link.textContent);
            }
        }
        return { url: pageUrl, candidates, direct, alternatePages };
    }

    function parseHtml(text, url) {
        const { candidates, alternatePages } = collect(new DOMParser().parseFromString(text, "text/html"), url);
        return { kind: "html", candidates, alternatePages };
    }

    function parse(text, url) {
        const trimmed = text.trim();
        if (trimmed.startsWith("{")) {
            try {
                const data = JSON.parse(trimmed);
                if (!/^https:\/\/jsonfeed\.org\/version\/1(?:\.1)?$/.test(data.version)
                    || typeof data.title !== "string" || !Array.isArray(data.items)
                    || !data.items.every(item => item && typeof item === "object" && typeof item.id === "string")) {
                    return { kind: "invalid", reason: "The JSON document is not a JSON Feed." };
                }
                return { kind: "feed", format: "JSON Feed", title: data.title.trim().slice(0, 200) };
            } catch {
                return { kind: "invalid", reason: "The JSON document is malformed." };
            }
        }
        if (/^\s*(?:<!doctype\s+html\b|<html\b)/i.test(trimmed)) {
            return parseHtml(text, url);
        }
        // Feeds do not need DTDs; do not expand publisher-supplied XML entities.
        if (/<!doctype\b/i.test(text.replace(/<!\[CDATA\[[\s\S]*?\]\]>|<!--[\s\S]*?-->/g, ""))) {
            return { kind: "invalid", reason: "XML feeds using a DTD are not supported." };
        }
        const document = new DOMParser().parseFromString(text, "text/xml");
        const root = document.documentElement;
        const malformed = Array.from(document.getElementsByTagNameNS("*", "parsererror")).some(element =>
            ["http://www.w3.org/1999/xhtml", "http://www.mozilla.org/newlayout/xml/parsererror.xml"].includes(element.namespaceURI));
        if (!root || malformed) {
            if (/<(?:html|head|body|link)\b/i.test(trimmed.slice(0, 4096))) {
                return parseHtml(text, url);
            }
            return { kind: "invalid", reason: "The response is not well-formed feed XML." };
        }
        const child = (element, name) => Array.from(element.children).find(item => item.localName === name);
        let container, format;
        if (root.localName === "rss" && !root.namespaceURI) {
            container = child(root, "channel");
            format = "RSS";
        } else if (root.localName === "RDF" && root.namespaceURI === "http://www.w3.org/1999/02/22-rdf-syntax-ns#") {
            container = Array.from(root.children).find(item => item.localName === "channel"
                && item.namespaceURI === "http://purl.org/rss/1.0/");
            format = "RSS";
        } else if (root.localName === "feed" && root.namespaceURI === "http://www.w3.org/2005/Atom") {
            container = root;
            format = "Atom";
        } else if (root.localName === "html") {
            return parseHtml(text, url);
        }
        if (!container) return { kind: "invalid", reason: "The document is not an RSS, Atom, or JSON feed." };
        return { kind: "feed", format, title: child(container, "title")?.textContent.trim().slice(0, 200) ?? "" };
    }

    globalThis.WinNewsWireFeedDocument = Object.freeze({ collect, parse });
})();
