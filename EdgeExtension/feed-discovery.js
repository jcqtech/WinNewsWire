const maximumBytes = 2 * 1024 * 1024;
const maximumCandidates = 12;

export function normalizedFeedUrl(value, base) {
    if (typeof value !== "string") return null;
    try {
        const url = new URL(value, base);
        if (!["http:", "https:"].includes(url.protocol) || url.username || url.password) return null;
        url.hash = "";
        return url.href;
    } catch { return null; }
}

export function fallbackFeedUrls(pageUrl) {
    const page = new URL(pageUrl);
    return [...new Set([
        new URL("feed/", page).href, new URL("index.xml", page).href,
        ...["/feed", "/feed/", "/index.xml", "/rss.xml", "/atom.xml", "/feed.json", "/feed.xml", "/rss"]
            .map(path => new URL(path, page.origin).href)
    ])];
}

async function readResponse(response, signal) {
    if (Number(response.headers.get("content-length")) > maximumBytes) {
        await response.body?.cancel();
        throw new Error("The response exceeds the 2 MB feed-check limit.");
    }
    if (!response.body) throw new Error("The feed response was empty.");
    const reader = response.body.getReader();
    const chunks = [];
    let length = 0;
    try {
        while (true) {
            signal.throwIfAborted();
            const { done, value } = await reader.read();
            if (done) break;
            length += value.byteLength;
            if (length > maximumBytes) throw new Error("The response exceeds the 2 MB feed-check limit.");
            chunks.push(value);
        }
    } finally {
        await reader.cancel();
        reader.releaseLock();
    }
    const bytes = new Uint8Array(length);
    let offset = 0;
    for (const chunk of chunks) { bytes.set(chunk, offset); offset += chunk.length; }
    const headerEncoding = /charset\s*=\s*["']?([^;"'\s]+)/i.exec(response.headers.get("content-type") ?? "")?.[1];
    const bomEncoding = bytes[0] === 0xff && bytes[1] === 0xfe ? "utf-16le"
        : bytes[0] === 0xfe && bytes[1] === 0xff ? "utf-16be" : undefined;
    const prefix = new TextDecoder(bomEncoding ?? "utf-8").decode(bytes.subarray(0, 256));
    const xmlEncoding = /^\s*<\?xml[^>]*encoding\s*=\s*["']([^"']+)/i.exec(prefix)?.[1];
    return new TextDecoder(bomEncoding || headerEncoding || xmlEncoding || "utf-8").decode(bytes);
}

export async function discoverFeeds(page, { fetch: request = fetch, parse, signal, deep = false,
    requestTimeout = 5000 } = {}) {
    const pageUrl = normalizedFeedUrl(page.url);
    if (!pageUrl) throw new Error("Open an HTTP or HTTPS page to look for feeds.");
    const queue = [];
    const seen = new Set();
    const feeds = new Map();
    const alternatePages = new Map();
    const issues = [];
    let checked = 0;
    function add(candidate, { followHtml = false, priority = false } = {}) {
        const url = normalizedFeedUrl(candidate?.url, pageUrl);
        if (!url) return;
        if (seen.has(url)) {
            const index = priority ? queue.findIndex(candidate => candidate.url === url) : -1;
            if (index >= 0) queue.unshift(...queue.splice(index, 1));
            return;
        }
        seen.add(url);
        const next = { url, title: typeof candidate.title === "string" ? candidate.title.slice(0, 200) : "", followHtml };
        if (priority) queue.unshift(next);
        else queue.push(next);
    }
    function collectAlternatePages(candidates) {
        for (const candidate of (Array.isArray(candidates) ? candidates : []).slice(0, 2)) {
            const url = normalizedFeedUrl(candidate?.url, pageUrl);
            if (url && url !== pageUrl && !seen.has(url) && alternatePages.size < 2) {
                alternatePages.set(url, { url, title: candidate.title });
            }
        }
    }
    if (page.direct) add({ url: pageUrl }, { followHtml: true });
    for (const candidate of (Array.isArray(page.candidates) ? page.candidates : []).slice(0, maximumCandidates)) {
        add(candidate, { followHtml: deep });
    }
    if (deep && queue.length === 0) add({ url: pageUrl }, { followHtml: true });
    collectAlternatePages(page.alternatePages);

    async function check(candidate) {
        const timeout = AbortSignal.timeout(requestTimeout);
        const requestSignal = AbortSignal.any([signal, timeout].filter(Boolean));
        try {
            const response = await request(candidate.url, {
                credentials: "omit", referrerPolicy: "no-referrer", signal: requestSignal,
                headers: { Accept: "application/rss+xml, application/atom+xml, application/feed+json, application/xml, text/xml, application/json, text/html;q=0.5" }
            });
            if (!response.ok) {
                issues.push({ url: candidate.url, message: `HTTP ${response.status}` });
                if (!candidate.followHtml) {
                    await response.body?.cancel();
                    return;
                }
            }
            const url = normalizedFeedUrl(response.url || candidate.url);
            if (!url) {
                await response.body?.cancel();
                throw new Error("The feed redirected to an unsupported address.");
            }
            const text = await readResponse(response, requestSignal);
            requestSignal.throwIfAborted();
            const result = await parse(text, url);
            requestSignal.throwIfAborted();
            if (response.ok && result.kind === "feed") {
                feeds.set(url, { url, title: result.title || candidate.title || new URL(url).hostname, format: result.format });
            } else if (result.kind === "html" && candidate.followHtml) {
                // Check publisher links before remaining guesses, preserving their listed order.
                for (const link of result.candidates.slice(0, maximumCandidates).reverse()) add(link, { priority: true });
                collectAlternatePages(result.alternatePages);
            } else if (response.ok) {
                issues.push({ url: candidate.url, message: result.reason || "The address returned a web page, not a feed." });
            }
        } catch (error) {
            if (signal?.aborted) throw signal.reason;
            issues.push({ url: candidate.url, message: timeout.aborted ? "The feed check timed out." : error.message });
        }
    }
    async function drain() {
        while (queue.length && checked < maximumCandidates) {
            signal?.throwIfAborted();
            const batch = queue.splice(0, Math.min(3, maximumCandidates - checked));
            checked += batch.length;
            await Promise.all(batch.map(check));
        }
    }
    await drain();
    if (deep && feeds.size === 0 && checked < maximumCandidates) {
        for (const candidate of alternatePages.values()) add(candidate, { followHtml: true });
        await drain();
    }
    if (deep && feeds.size === 0 && checked < maximumCandidates) {
        for (const url of fallbackFeedUrls(pageUrl)) add({ url }, { followHtml: true });
        await drain();
    }
    return { feeds: Array.from(feeds.values()), issues, checked, limited: checked === maximumCandidates || queue.length > 0 };
}
