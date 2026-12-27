import assert from "node:assert/strict";
import { readFileSync, existsSync } from "node:fs";
import test from "node:test";
import vm from "node:vm";
import { isSubscribablePageUrl, subscriptionUrl } from "../feed-url.js";
import { FeedController } from "../feed-controller.js";
import { normalizedFeedUrl } from "../feed-discovery.js";

const source = name => readFileSync(new URL("../" + name, import.meta.url), "utf8");

function worker({ settings = {}, storageError, launchError, availabilityError, discover,
    pageUrl = "https://example.com/article" } = {}) {
    const calls = { tabs: [], errors: [], icons: [], badges: [] };
    const listeners = {};
    const tab = { id: 17, url: pageUrl };
    const feed = { url: "https://feeds.example.com/rss?category=news&lang=en", title: "Example", format: "RSS" };
    let controller;
    const chrome = {
        runtime: {
            id: "test",
            getURL: path => "chrome-extension://test/" + path,
            onInstalled: { addListener: listener => { listeners.install = listener; } },
            onStartup: { addListener: listener => { listeners.startup = listener; } },
            onMessage: { addListener: listener => { listeners.message = listener; } },
            getContexts: async () => [{ contextType: "OFFSCREEN_DOCUMENT" }],
            sendMessage: async () => ({ result: { kind: "feed", format: "RSS", title: "Example" } })
        },
        action: {
            onClicked: { addListener: listener => { listeners.click = listener; } },
            enable: async () => { if (availabilityError) throw availabilityError; calls.enabled = true; },
            disable: async () => { calls.enabled = false; },
            setIcon: async value => { calls.icons.push(value); },
            setBadgeText: async value => { calls.badges.push(value); },
            setBadgeBackgroundColor: async () => {},
            setTitle: async value => { calls.title = value.title; }
        },
        storage: {
            local: {
                get: async defaults => {
                    if (storageError) throw storageError;
                    return { ...defaults, ...settings };
                }
            }
        },
        offscreen: { createDocument: async () => {} },
        tabs: {
            query: async () => [{ ...tab }],
            get: async () => ({ ...tab }),
            sendMessage: async () => ({ url: tab.url, candidates: [{ url: feed.url }] }),
            onUpdated: { addListener: listener => { listeners.updated = listener; } },
            onRemoved: { addListener: listener => { listeners.removed = listener; } },
            create: async details => {
                calls.tabs.push(details);
                if (launchError) throw launchError;
            }
        }
    };
    vm.runInNewContext(source("background.js").replace(/^import .*;\r?\n/gm, ""), {
        chrome, isSubscribablePageUrl, subscriptionUrl, normalizedFeedUrl,
        FeedController: class extends FeedController {
            constructor(api) {
                super(api, discover ?? (async () => ({ feeds: [feed], issues: [], checked: 1, limited: false })));
                controller = this;
            }
        },
        console: { error: (...args) => calls.errors.push(args) }
    });
    const message = (value, sender = { id: "test", url: "chrome-extension://test/popup.html" }) =>
        new Promise(resolve => {
            if (!listeners.message || listeners.message(value, sender, resolve) !== true) resolve(undefined);
        });
    return { calls, tab, feed, chrome, get controller() { return controller; }, ...listeners, message,
        open: () => message({ type: "discover-feeds", tabId: tab.id }),
        subscribe: (url = feed.url) => message({ type: "subscribe-feed", tabId: tab.id, pageUrl: tab.url, feedUrl: url })
    };
}

for (const url of [
    "https://example.com/", "http://example.com/feed.xml",
    "https://example.com/?q=a%26b&url=https%3A%2F%2Fother.test#section",
    "HTTPS://example.com/Page", "https://example.com/caf%C3%A9"
]) {
    test("wraps the complete web address: " + url, () => {
        assert.equal(isSubscribablePageUrl(url), true);
        assert.equal(subscriptionUrl(url), "x-winnewswire-feed:" + url);
        assert.equal(subscriptionUrl(url, true), "feed:" + url);
    });
}

test("rejects non-web, missing, and malformed URLs", () => {
    for (const url of [
        undefined, null, "", "not a URL", "https://", "edge://settings",
        "chrome://extensions", "file:///C:/private.xml", "javascript:alert(1)",
        "data:text/html,test", "chrome-extension://test/options.html",
        "feed:https://example.com/", { toString: () => "https://example.com/" }
    ]) {
        assert.equal(isSubscribablePageUrl(url), false);
        assert.throws(() => subscriptionUrl(url), /HTTP or HTTPS/);
    }
});

test("installation and startup enable web tabs but disable internal tabs", async () => {
    const fixture = worker();
    await fixture.install();
    assert.equal(fixture.calls.enabled, true);
    fixture.tab.url = "edge://settings";
    await fixture.startup();
    assert.equal(fixture.calls.enabled, false);
    assert.equal(fixture.calls.tabs.length, 0);
});

test("discovery updates the toolbar without launching an app; explicit selection sends the actual feed", async () => {
    const fixture = worker();
    const result = await fixture.open();
    assert.ok(result?.feeds, "The toolbar must discover feeds instead of immediately handing off the page URL.");
    assert.equal(result.feeds[0].url, fixture.feed.url);
    assert.equal(fixture.calls.tabs.length, 0);
    assert.match(fixture.calls.icons[0].path[16], /feed-inactive/);
    assert.equal(fixture.calls.icons.at(-1).path[16], "icons/feed-16.png");
    assert.equal(fixture.calls.badges.at(-1).text, "1");
    assert.equal(fixture.calls.enabled, true);
    await fixture.subscribe();
    assert.equal(fixture.calls.tabs.length, 1);
    assert.equal(fixture.calls.tabs[0].url, "x-winnewswire-feed:" + fixture.feed.url);
    assert.equal(fixture.tab.url, "https://example.com/article");
    assert.equal(fixture.calls.errors.length, 0);
});

test("the saved default-reader preference changes the handoff protocol", async () => {
    const fixture = worker({ settings: { useDefaultReader: true } });
    await fixture.open();
    await fixture.subscribe();
    assert.equal(fixture.calls.tabs[0].url, "feed:" + fixture.feed.url);
});

test("changed alternate-page metadata invalidates the page discovery cache", async () => {
    const scanned = [];
    const fixture = worker({ discover: async page => {
        scanned.push(page.alternatePages);
        return { feeds: [], issues: [], checked: 0, limited: false };
    } });
    await fixture.controller.scan(fixture.tab.id, { url: fixture.tab.url, candidates: [], alternatePages: [] });
    const alternatePages = [{ url: "https://regional.example.net/news" }];
    await fixture.controller.scan(fixture.tab.id, { url: fixture.tab.url, candidates: [], alternatePages });
    assert.deepEqual(scanned, [[], alternatePages]);
});

test("invalid settings never silently select a different reader", async () => {
    const fixture = worker({ settings: { useDefaultReader: "false" } });
    await fixture.open();
    await fixture.subscribe();
    assert.equal(fixture.calls.tabs[0].url, "x-winnewswire-feed:" + fixture.feed.url);
});

test("unconfirmed URLs, new navigations, and unsupported tabs cannot launch an app", async () => {
    const fixture = worker();
    assert.match((await fixture.subscribe()).error, /confirmed/);
    await fixture.open();
    assert.match((await fixture.subscribe(fixture.tab.url)).error, /confirmed/);
    fixture.tab.url = "https://another.example/";
    assert.match((await fixture.subscribe()).error, /confirmed|changed/);
    fixture.tab.url = "edge://settings";
    assert.match((await fixture.open()).error, /HTTP/);
    assert.equal(fixture.calls.tabs.length, 0);
});

test("storage failure is surfaced rather than launching the wrong reader", async () => {
    const fixture = worker({ storageError: new Error("Storage unavailable") });
    await fixture.open();
    assert.equal((await fixture.subscribe()).error, "Storage unavailable");
    assert.equal(fixture.calls.errors.length, 1);
    assert.equal(fixture.calls.tabs.length, 0);
});

test("handoff failures are returned to the chooser instead of claiming success", async () => {
    const fixture = worker({ launchError: new Error("Blocked <app> & protocol #1") });
    await fixture.open();
    assert.equal((await fixture.subscribe()).error, "Blocked <app> & protocol #1");
    assert.equal(fixture.calls.errors.length, 1);
    assert.equal(fixture.calls.tabs.length, 1);
});

test("action setup failures are logged", async () => {
    const fixture = worker({ availabilityError: new Error("Action unavailable") });
    await fixture.install();
    assert.match(String(fixture.calls.errors[0]), /Action unavailable/);
});

test("page scripts and subframes cannot request a handoff or impersonate the chooser", async () => {
    const fixture = worker();
    await fixture.open();
    const command = { type: "subscribe-feed", tabId: 17, pageUrl: fixture.tab.url, feedUrl: fixture.feed.url };
    assert.equal(await fixture.message(command, { id: "other", url: "chrome-extension://test/popup.html" }), undefined);
    assert.equal(await fixture.message(command, { id: "test", tab: fixture.tab, frameId: 0, url: fixture.tab.url }), undefined);
    assert.equal(await fixture.message({ type: "page-feeds", page: { url: fixture.tab.url } },
        { id: "test", tab: fixture.tab, frameId: 1, url: fixture.tab.url }), undefined);
    assert.equal(fixture.calls.tabs.length, 0);
});

test("late results from an old navigation cannot replace the new page's feeds or icon", async () => {
    let finishOld;
    const old = new Promise(resolve => { finishOld = resolve; });
    const fixture = worker({ discover: async page => page.url.includes("/article") ? old
        : { feeds: [], issues: [], checked: 0, limited: false } });
    const pending = fixture.open();
    await new Promise(resolve => setImmediate(resolve));
    fixture.tab.url = "https://example.com/new";
    await fixture.updated(17, { status: "loading" }, fixture.tab);
    await fixture.open();
    finishOld({ feeds: [fixture.feed], issues: [], checked: 1, limited: false });
    assert.match((await pending).error, /changed/);
    assert.equal(fixture.calls.badges.at(-1).text, "");
    assert.match(fixture.calls.icons.at(-1).path[16], /feed-inactive/);
    assert.match((await fixture.subscribe()).error, /confirmed/);
});

test("late page metadata does not cancel an in-progress user-requested deep search", async () => {
    let finish, signal, searches = 0;
    const fixture = worker({ discover: (_page, options) => {
        searches++;
        signal = options.signal;
        return new Promise(resolve => { finish = resolve; });
    } });
    const search = fixture.open();
    await new Promise(resolve => setImmediate(resolve));
    const passive = fixture.controller.scan(17, { url: fixture.tab.url, direct: false, candidates: [] });
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(searches, 1);
    assert.equal(signal.aborted, false);
    finish({ feeds: [fixture.feed], issues: [], checked: 1, limited: false });
    assert.equal((await search).feeds[0].url, fixture.feed.url);
    assert.equal((await passive).feeds[0].url, fixture.feed.url);
});

test("closed tabs cancel their requests and release discovery state", async () => {
    let signal, finish;
    const fixture = worker({ discover: (_page, options) => {
        signal = options.signal;
        return new Promise(resolve => { finish = resolve; });
    } });
    const pending = fixture.open();
    await new Promise(resolve => setImmediate(resolve));
    fixture.removed(17);
    assert.equal(signal.aborted, true);
    assert.equal(fixture.controller.states.size, 0);
    finish({ feeds: [], issues: [], checked: 0, limited: false });
    assert.match((await pending).error, /changed/);
});

test("web pages without feeds can open the chooser but internal pages disable it", async () => {
    const fixture = worker({ discover: async () => ({ feeds: [], issues: [], checked: 0, limited: false }) });
    await fixture.open();
    assert.equal(fixture.calls.enabled, true);
    assert.match(fixture.calls.icons.at(-1).path[16], /feed-inactive/);
    fixture.tab.url = "edge://settings";
    await fixture.updated(17, { status: "loading" }, fixture.tab);
    assert.equal(fixture.calls.enabled, false);
});

test("concurrent feed checks share one offscreen parser creation", async () => {
    const fixture = worker();
    fixture.chrome.runtime.getContexts = async () => [];
    let created = 0, release;
    fixture.chrome.offscreen.createDocument = async () => {
        created++;
        await new Promise(resolve => { release = resolve; });
    };
    const first = fixture.controller.parse("<rss/>", fixture.feed.url);
    const second = fixture.controller.parse("<feed/>", fixture.feed.url);
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(created, 1);
    release();
    await Promise.all([first, second]);
});

async function options({ settings = {}, getError, setError, hash = "" } = {}) {
    const error = { hidden: true, textContent: "" };
    const status = { textContent: "" };
    const fieldset = { disabled: true };
    const button = { disabled: true };
    let submit;
    const form = {
        elements: { reader: { value: "winnewswire" } },
        querySelector: selector => selector === "fieldset" ? fieldset : button,
        addEventListener: (name, listener) => { if (name === "submit") submit = listener; }
    };
    const saved = [];
    const history = [];
    const context = {
        document: { querySelector: selector => ({ "#settings": form, "#error": error, "#status": status })[selector] },
        location: { hash, pathname: "/options.html" },
        history: { replaceState: (...args) => history.push(args) },
        chrome: {
            storage: {
                local: {
                    get: async defaults => {
                        if (getError) throw getError;
                        return { ...defaults, ...settings };
                    },
                    set: async value => {
                        if (setError) throw setError;
                        saved.push(value);
                    }
                }
            }
        }
    };
    await vm.runInNewContext("(async () => {\n" + source("options.js") + "\n})()", context);
    return { form, error, status, fieldset, button, saved, history,
        submit: () => submit({ preventDefault() {} }) };
}

test("settings restore the reader choice and persist changes with confirmation", async () => {
    const fixture = await options({ settings: { useDefaultReader: true } });
    assert.equal(fixture.form.elements.reader.value, "default");
    assert.equal(fixture.fieldset.disabled, false);
    fixture.form.elements.reader.value = "winnewswire";
    await fixture.submit();
    assert.equal(fixture.saved[0].useDefaultReader, false);
    fixture.form.elements.reader.value = "default";
    await fixture.submit();
    assert.equal(fixture.saved[1].useDefaultReader, true);
    assert.equal(fixture.status.textContent, "Settings saved.");
    assert.equal(fixture.button.disabled, false);
});

test("settings remain disabled when the saved choice cannot be read", async () => {
    const fixture = await options({ getError: new Error("Read failed") });
    assert.equal(fixture.fieldset.disabled, true);
    assert.equal(fixture.button.disabled, true);
    assert.equal(fixture.error.hidden, false);
    assert.match(fixture.error.textContent, /Read failed/);
});

test("settings save errors do not claim success and allow retry", async () => {
    const fixture = await options({ setError: new Error("Write failed") });
    await fixture.submit();
    assert.equal(fixture.status.textContent, "");
    assert.equal(fixture.error.hidden, false);
    assert.match(fixture.error.textContent, /Write failed/);
    assert.equal(fixture.button.disabled, false);
});

test("help renders launch errors as text and removes them from the address", async () => {
    const fixture = await options({ hash: "#error=" + encodeURIComponent("<script>alert(1)</script>") });
    assert.equal(fixture.error.textContent, "<script>alert(1)</script>");
    assert.equal(fixture.error.hidden, false);
    assert.equal(fixture.history[0][2], "/options.html");
});

test("malformed help fragments show an error without breaking settings", async () => {
    const fixture = await options({ hash: "#error=%zz" });
    assert.match(fixture.error.textContent, /Could not read/);
    assert.equal(fixture.button.disabled, false);
});

test("extension branding uses different artwork from the RSS toolbar action", () => {
    const manifest = JSON.parse(source("manifest.json"));
    const toolbarIcons = new Set(Object.values(manifest.action.default_icon));
    for (const icon of Object.values(manifest.icons)) {
        assert.equal(toolbarIcons.has(icon), false, "Extension branding must not reuse a toolbar icon.");
    }
    for (const [size, toolbarIcon] of Object.entries(manifest.action.default_icon)) {
        const branding = readFileSync(new URL("../" + manifest.icons[size], import.meta.url));
        const toolbar = readFileSync(new URL("../" + toolbarIcon, import.meta.url));
        assert.equal(branding.equals(toolbar), false, `The ${size}-pixel icons must contain different artwork.`);
    }
});

test("the manifest includes discovery components and only HTTP(S) top-frame website access", () => {
    const manifest = JSON.parse(source("manifest.json"));
    assert.equal(manifest.manifest_version, 3);
    assert.equal(manifest.background.type, "module");
    assert.equal(manifest.action.default_state, undefined);
    assert.deepEqual(manifest.permissions.toSorted(), ["activeTab", "storage", "offscreen"].toSorted());
    assert.deepEqual(manifest.host_permissions, ["http://*/*", "https://*/*"]);
    assert.equal(manifest.content_scripts[0].all_frames, false);
    assert.deepEqual(manifest.content_scripts[0].matches, manifest.host_permissions);
    for (const asset of [
        manifest.background.service_worker, manifest.options_ui.page, manifest.action.default_popup,
        ...manifest.content_scripts[0].js, "feed-parser.html", "feed-parser.js", "feed-controller.js", "feed-discovery.js",
        ...Object.values(manifest.icons), ...Object.values(manifest.action.default_icon)
    ]) {
        assert.ok(existsSync(new URL("../" + asset, import.meta.url)), asset);
    }
});
