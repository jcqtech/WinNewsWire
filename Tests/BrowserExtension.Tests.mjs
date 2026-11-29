import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import test from "node:test";
import vm from "node:vm";

const source = name => readFileSync(new URL("../Windows/BrowserExtension/" + name, import.meta.url), "utf8");
const urls = vm.createContext({ URL });
vm.runInContext(source("subscription-url.js").replaceAll("export ", ""), urls);
const subscriptionUrl = urls.subscriptionUrl;
const preferenceKey = "subscribeToFeedsInDefaultBrowser";

async function popup({ url = "https://example.test/rss?x=a%26b#feed", settings = {}, saveError } = {}) {
    const controls = new Map();
    for (const id of ["page", "subscribe", "default-reader", "status"]) {
        const attributes = new Map();
        controls.set(id, {
            textContent: "", checked: false, disabled: false, listeners: {},
            addEventListener(name, callback) { this.listeners[name] = callback; },
            setAttribute(name, value) { attributes.set(name, value); },
            getAttribute(name) { return attributes.get(name) ?? null; },
            removeAttribute(name) { attributes.delete(name); },
            get href() { return attributes.get("href") ?? ""; },
            set href(value) { attributes.set("href", value); }
        });
    }
    const writes = [];
    const chrome = {
        tabs: { query: async () => [{ active: true, url }] },
        storage: { local: {
            get: async () => settings,
            set: async value => {
                if (saveError) throw saveError;
                writes.push(value);
            }
        } }
    };
    await vm.runInNewContext("(async () => {" + source("popup.js").replace(/^import .*;\r?\n/, "") + "})()", {
        document: { getElementById: id => controls.get(id) }, chrome,
        URL, Error, TypeError, preferenceKey, subscriptionUrl
    });
    return { controls, writes };
}

test("the shipped popup preserves escaped query strings and fragments for either reader", () => {
    const page = "https://example.test/rss?x=a%26b&url=https%3A%2F%2Fother.test#feed";
    assert.equal(subscriptionUrl(page), "x-winnewswire-feed:" + page);
    assert.equal(subscriptionUrl(page, true), "feed:" + page);
    for (const invalid of ["edge://settings", "file:///C:/private.xml", "javascript:alert(1)", "", undefined]) {
        assert.throws(() => subscriptionUrl(invalid), /web page URL|HTTP and HTTPS/);
    }
    assert.throws(() => subscriptionUrl(page, "false"), /default feed reader/);
});

test("a canceled external handoff remains retryable and never claims the feed was added", async () => {
    const { controls, writes } = await popup();
    const subscribe = controls.get("subscribe");
    const target = subscribe.href;
    for (let attempt = 0; attempt < 3; attempt++) {
        let prevented = false;
        subscribe.listeners.click({ preventDefault() { prevented = true; } });
        assert.equal(prevented, false);
        assert.equal(subscribe.href, target);
        assert.equal(subscribe.getAttribute("aria-disabled"), "false");
        assert.match(controls.get("status").textContent, /No feed is added until you confirm/);
    }
    assert.equal(writes.length, 0);
});

test("the shipped popup blocks unsupported pages even after changing reader preference", async () => {
    const { controls } = await popup({ url: "file:///C:/private.xml" });
    const subscribe = controls.get("subscribe");
    let prevented = false;
    subscribe.listeners.click({ preventDefault() { prevented = true; } });
    assert.equal(prevented, true);
    assert.equal(subscribe.href, "");
    controls.get("default-reader").checked = true;
    await controls.get("default-reader").listeners.change();
    assert.equal(subscribe.href, "");
    assert.equal(subscribe.getAttribute("aria-disabled"), "true");
});

test("a failed preference save retains the original reader and reports the error", async () => {
    const { controls, writes } = await popup({ saveError: new Error("Write denied") });
    const original = controls.get("subscribe").href;
    const preference = controls.get("default-reader");
    preference.checked = true;
    await preference.listeners.change();
    assert.equal(preference.checked, false);
    assert.equal(preference.disabled, false);
    assert.equal(controls.get("subscribe").href, original);
    assert.match(controls.get("status").textContent, /Could not save.*Write denied/);
    assert.equal(writes.length, 0);
});

test("a confirmed preference change changes only the next handoff protocol", async () => {
    const { controls, writes } = await popup();
    controls.get("default-reader").checked = true;
    await controls.get("default-reader").listeners.change();
    assert.equal(writes.length, 1);
    assert.equal(writes[0][preferenceKey], true);
    assert.equal(controls.get("subscribe").href, "feed:https://example.test/rss?x=a%26b#feed");
    assert.match(controls.get("status").textContent, /preference saved/);
});
