import assert from "node:assert/strict";
import test from "node:test";
import { discoverFeeds, normalizedFeedUrl } from "../feed-discovery.js";

const page = { url: "https://example.com/blog/post", candidates: [] };
const feed = { kind: "feed", title: "News", format: "RSS" };
const parse = async text => text === "feed" ? feed : { kind: "invalid", reason: "Not a feed." };
function response(body, url, options = {}) {
    return Object.defineProperty(new Response(body, options), "url", { value: url });
}

test("candidate names and MIME types are not confirmation; redirected feeds are deduplicated", async () => {
    const requests = [];
    const result = await discoverFeeds({ ...page, candidates: [
        { url: "../fake.xml" }, { url: "/first#top" }, { url: "/second" }, { url: "javascript:alert(1)" }
    ] }, {
        parse,
        fetch: async (url, options) => {
            requests.push(url);
            assert.equal(options.credentials, "omit");
            assert.equal(options.referrerPolicy, "no-referrer");
            assert.ok(options.signal);
            return response(url.endsWith("fake.xml") ? "<html>Not a feed</html>" : "feed",
                url.endsWith("fake.xml") ? url : "https://feeds.example.net/news?tag=a%26b&lang=en#ignored",
                { headers: { "content-type": "application/rss+xml" } });
        }
    });
    assert.equal(requests.length, 3);
    assert.ok(requests.includes("https://example.com/fake.xml"));
    assert.deepEqual(result.feeds, [{ title: "News", format: "RSS", url: "https://feeds.example.net/news?tag=a%26b&lang=en" }]);
    assert.equal(result.issues.length, 1);
});

test("public HTML discovery validates its links before falling back to conventional site feeds", async () => {
    const requests = [];
    const result = await discoverFeeds(page, {
        deep: true,
        parse: async (text, url) => text === "page"
            ? { kind: "html", candidates: [{ url: new URL("/broken.xml", url).href }] } : parse(text),
        fetch: async url => {
            requests.push(url);
            if (url === page.url) return response("page", url);
            if (url === "https://example.com/feed/") return response("feed", url);
            return response("Not found", url, { status: 404 });
        }
    });
    assert.equal(result.feeds[0].url, "https://example.com/feed/");
    assert.ok(requests.includes("https://example.com/broken.xml"));
    assert.ok(requests.includes("https://example.com/blog/feed/"));
    assert.ok(requests.length <= 12);
    assert.ok(result.issues.some(issue => issue.message === "HTTP 404"));
});

test("deep discovery follows feed metadata on error pages without confirming failed responses", async () => {
    const result = await discoverFeeds({ url: "https://example.com/", candidates: [] }, {
        deep: true,
        parse: async text => text === "feed links"
            ? { kind: "html", candidates: [{ url: "/feed/all/" }, { url: "/feed/best-of/" }] } : parse(text),
        fetch: async url => {
            if (url.endsWith("/feed/")) return response("feed links", url, { status: 404 });
            if (url.endsWith("/feed/all/") || url.endsWith("/feed/best-of/")) return response("feed", url);
            return response("feed", url, { status: 403 });
        }
    });
    assert.deepEqual(result.feeds.map(feed => feed.url).sort(), [
        "https://example.com/feed/all/", "https://example.com/feed/best-of/"
    ]);
    assert.ok(result.issues.some(issue => issue.url === "https://example.com/" && issue.message === "HTTP 403"));
    assert.ok(result.issues.some(issue => issue.url === "https://example.com/feed/" && issue.message === "HTTP 404"));
});

test("fallback HTML prioritizes advertised feeds over guesses within the request budget", async () => {
    const requests = [];
    const result = await discoverFeeds({ ...page,
        candidates: Array.from({ length: 4 }, (_, index) => ({ url: `/missing-${index}.xml` }))
    }, {
        deep: true,
        parse: async text => text === "feed directory"
            ? { kind: "html", candidates: [{ url: "/rss" }, { url: "/feed/all/" }] } : parse(text),
        fetch: async url => {
            requests.push(url);
            if (url.endsWith("/feed/") && !url.includes("/blog/")) return response("feed directory", url);
            if (url.endsWith("/rss") || url.endsWith("/feed/all/")) return response("feed", url);
            return response("Not found", url, { status: 404 });
        }
    });
    assert.deepEqual(result.feeds.map(feed => feed.url).sort(), [
        "https://example.com/feed/all/", "https://example.com/rss"
    ]);
    assert.equal(requests.length, 12);
    assert.equal(new Set(requests).size, requests.length);
    assert.equal(result.limited, true);
});

test("passive discovery does not guess endpoints or download a page with no feed links", async () => {
    const result = await discoverFeeds({ ...page, alternatePages: [{ url: "https://regional.example.net/page" }] },
        { parse, fetch: async () => assert.fail("Unexpected background request") });
    assert.deepEqual(result.feeds, []);
    assert.equal(result.checked, 0);
});

test("deep discovery follows advertised alternate HTML pages before guessing feed paths", async () => {
    const requests = [];
    const regional = "https://regional.example.net/technology";
    const feedUrl = "https://feeds.example.net/technology/rss.xml";
    const result = await discoverFeeds(page, {
        deep: true,
        parse: async text => text === "modern page"
            ? { kind: "html", candidates: [], alternatePages: [{ url: regional }] }
            : text === "regional page"
                ? { kind: "html", candidates: [{ url: feedUrl }], alternatePages: [{ url: page.url }] }
                : parse(text),
        fetch: async url => {
            requests.push(url);
            if (url === page.url) return response("modern page", url);
            if (url === regional) return response("regional page", url);
            if (url === feedUrl) return response("feed", url);
            return response("Not found", url, { status: 404 });
        }
    });
    assert.deepEqual(result.feeds.map(feed => feed.url), [feedUrl]);
    assert.deepEqual(requests, [page.url, regional, feedUrl]);
});

test("alternate HTML discovery is bounded and does not recursively crawl localized sites", async () => {
    const requests = [];
    await discoverFeeds({ ...page,
        alternatePages: Array.from({ length: 10 }, (_, index) => ({ url: `https://regional.example.net/${index}` }))
    }, {
        deep: true,
        parse: async () => ({ kind: "html", candidates: [], alternatePages: [{ url: "https://regional.example.net/deeper" }] }),
        fetch: async url => { requests.push(url); return response("page", url); }
    });
    assert.deepEqual(requests.filter(url => url.startsWith("https://regional.example.net/")), [
        "https://regional.example.net/0", "https://regional.example.net/1"
    ]);
    assert.ok(requests.length <= 12);
    assert.equal(new Set(requests).size, requests.length);
});

test("confirmed feeds do not trigger alternate-page downloads", async () => {
    const result = await discoverFeeds({ ...page, candidates: [{ url: "/rss" }],
        alternatePages: [{ url: "https://regional.example.net/page" }]
    }, {
        deep: true, parse,
        fetch: async url => {
            assert.equal(url, "https://example.com/rss");
            return response("feed", url);
        }
    });
    assert.equal(result.feeds.length, 1);
});

test("candidate checks have bounded parallelism and a fixed request budget", async () => {
    let active = 0, maximum = 0, count = 0;
    const result = await discoverFeeds({ ...page, candidates: Array.from({ length: 30 }, (_, index) => ({ url: `/feed/${index}` })) }, {
        parse,
        fetch: async url => {
            count++;
            maximum = Math.max(maximum, ++active);
            await new Promise(resolve => setTimeout(resolve, 2));
            active--;
            return response("feed", url);
        }
    });
    assert.equal(count, 12);
    assert.ok(maximum <= 3);
    assert.equal(result.feeds.length, 12);
    assert.equal(result.limited, true);
});

test("HTTP failures, invalid bodies, and network errors never become subscribable feeds", async () => {
    const result = await discoverFeeds({ ...page, candidates: ["denied", "invalid", "network"].map(path => ({ url: `/${path}` })) }, {
        parse,
        fetch: async url => {
            if (url.endsWith("network")) throw new TypeError("Network failed");
            return response(url.endsWith("denied") ? "feed" : "invalid", url, { status: url.endsWith("denied") ? 403 : 200 });
        }
    });
    assert.equal(result.feeds.length, 0);
    assert.deepEqual(result.issues.map(issue => issue.message).sort(), ["HTTP 403", "Network failed", "Not a feed."].sort());
});

test("declared and streamed oversize responses are cancelled before parsing", async () => {
    let cancelled = 0;
    const result = await discoverFeeds({ ...page, candidates: [{ url: "/declared" }, { url: "/streamed" }] }, {
        parse: async () => assert.fail("Oversize content must not reach the parser"),
        fetch: async url => response(new ReadableStream({
            pull(controller) { controller.enqueue(new Uint8Array(2 * 1024 * 1024 + 1)); },
            cancel() { cancelled++; }
        }), url, { headers: url.endsWith("declared") ? { "content-length": "9999999" } : {} })
    });
    assert.equal(result.feeds.length, 0);
    assert.equal(cancelled, 2);
    assert.ok(result.issues.every(issue => /2 MB/.test(issue.message)));
});

test("request timeouts are observable and navigation cancellation propagates", async () => {
    const result = await discoverFeeds({ ...page, direct: true }, {
        parse, requestTimeout: 5,
        fetch: async (url, options) => {
            await new Promise(resolve => setTimeout(resolve, 20));
            assert.equal(options.signal.aborted, true);
            throw options.signal.reason;
        }
    });
    assert.equal(result.feeds.length, 0);
    assert.equal(result.issues[0].message, "The feed check timed out.");
    const controller = new AbortController();
    const reason = new Error("Navigated away");
    controller.abort(reason);
    await assert.rejects(discoverFeeds({ ...page, direct: true }, { signal: controller.signal, parse }), error => error === reason);
});

test("XML encoding declarations are honored rather than corrupting feed titles", async () => {
    const result = await discoverFeeds({ ...page, direct: true }, {
        fetch: async url => response(Buffer.from('<?xml version="1.0" encoding="ISO-8859-1"?><rss>Caf\xe9</rss>', "latin1"), url),
        parse: async text => {
            assert.match(text, /Caf\u00e9/);
            return feed;
        }
    });
    assert.equal(result.feeds.length, 1);
});

test("UTF-16 XML is decoded using its byte-order mark", async () => {
    const result = await discoverFeeds({ ...page, direct: true }, {
        fetch: async url => response(Buffer.from('\ufeff<?xml version="1.0" encoding="UTF-16"?><rss>News</rss>', "utf16le"), url),
        parse: async text => {
            assert.match(text, /<rss>News<\/rss>/);
            return feed;
        }
    });
    assert.equal(result.feeds.length, 1);
});

test("only credential-free HTTP(S) feed addresses are accepted", () => {
    for (const url of ["javascript:alert(1)", "file:///C:/private.xml", "ftp://example.com/rss", "https://user:password@example.com/rss"]) {
        assert.equal(normalizedFeedUrl(url), null);
    }
    assert.equal(normalizedFeedUrl("../rss?a=1&b=2#top", page.url), "https://example.com/rss?a=1&b=2");
});
