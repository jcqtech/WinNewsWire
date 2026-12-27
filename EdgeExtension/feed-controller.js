import { discoverFeeds, normalizedFeedUrl } from "./feed-discovery.js";
import { subscriptionUrl } from "./feed-url.js";

export class FeedController {
    constructor(api, discover = discoverFeeds) {
        this.api = api;
        this.discover = discover;
        this.states = new Map();
        this.creatingParser = null;
    }

    async parse(text, url) {
        if (!this.creatingParser) {
            this.creatingParser = (async () => {
                const contexts = await this.api.runtime.getContexts({
                    contextTypes: ["OFFSCREEN_DOCUMENT"],
                    documentUrls: [this.api.runtime.getURL("feed-parser.html")]
                });
                if (!contexts.length) {
                    await this.api.offscreen.createDocument({
                        url: "feed-parser.html", reasons: ["DOM_PARSER"],
                        justification: "Validate RSS, Atom and JSON Feed documents without executing website scripts."
                    });
                }
            })().finally(() => { this.creatingParser = null; });
        }
        await this.creatingParser;
        const response = await this.api.runtime.sendMessage({ target: "feed-parser", text, url });
        if (!response?.result) throw new Error(response?.error || "The feed parser did not respond.");
        return response.result;
    }

    async show(tabId, state) {
        const count = state?.feeds.length ?? 0;
        const prefix = count ? "feed" : "feed-inactive";
        await Promise.all([
            ...(state ? [this.api.action.enable(tabId)] : []),
            this.api.action.setIcon({ tabId, path: { 16: `icons/${prefix}-16.png`, 32: `icons/${prefix}-32.png` } }),
            this.api.action.setBadgeText({ tabId, text: count ? String(count) : state?.error ? "!" : "" }),
            this.api.action.setBadgeBackgroundColor({ tabId, color: "#dc5f0a" }),
            this.api.action.setTitle({ tabId, title: count ? `${count} ${count === 1 ? "feed" : "feeds"} found - Subscribe in WinNewsWire`
                : state?.status === "searching" ? "Looking for feeds..."
                : state?.error ? "Feed search failed - click for details" : "Look for feeds on this page" })
        ]);
    }

    remove(tabId) {
        this.states.get(tabId)?.controller.abort(new Error("The page changed or the tab was closed."));
        this.states.delete(tabId);
    }

    async collect(tab) {
        try {
            const page = await this.api.tabs.sendMessage(tab.id, { type: "collect-feeds" }, { frameId: 0 });
            if (!page || normalizedFeedUrl(page.url) !== normalizedFeedUrl(tab.url)) {
                throw new Error("The page changed while reading feed links.");
            }
            return page;
        } catch (error) {
            // Already-open tabs may not have the content script after an extension update.
            console.warn("Could not read live feed links; checking the public page response instead.", error.message);
            return { url: tab.url, candidates: [], direct: true };
        }
    }

    async updated(tabId, change, tab) {
        if (change.status !== "loading" && !change.url) return;
        this.remove(tabId);
        await this.api.action[normalizedFeedUrl(tab.url) ? "enable" : "disable"](tabId);
        if (this.states.has(tabId)) return;
        await this.show(tabId);
        if (change.url && change.status !== "loading" && normalizedFeedUrl(tab.url)) {
            await this.scan(tabId, await this.collect(tab));
        }
    }

    result(state) {
        return { url: state.url, status: state.status, feeds: state.feeds, issues: state.issues,
            checked: state.checked, limited: state.limited, error: state.error };
    }

    async scan(tabId, page, { deep = false, refresh = false } = {}) {
        const tab = await this.api.tabs.get(tabId);
        const url = normalizedFeedUrl(tab.url);
        if (!url || normalizedFeedUrl(page?.url) !== url) throw new Error("The page changed. Reopen the feed chooser.");
        const signature = JSON.stringify([url, page.direct, page.candidates, page.alternatePages]);
        const previous = this.states.get(tabId);
        if (!refresh && !deep && previous?.url === url && previous.deep && previous.status === "searching") {
            return previous.promise;
        }
        if (!refresh && previous?.signature === signature && (previous.deep || !deep)) return previous.promise;
        this.remove(tabId);
        const state = { url, signature, deep, status: "searching", feeds: [], issues: [], checked: 0,
            limited: false, error: null, controller: new AbortController() };
        this.states.set(tabId, state);
        state.promise = (async () => {
            try {
                await this.show(tabId, state);
                const signal = AbortSignal.any([state.controller.signal, AbortSignal.timeout(20000)]);
                const result = await this.discover(page, { signal, deep, parse: (text, address) => this.parse(text, address) });
                const current = await this.api.tabs.get(tabId);
                if (this.states.get(tabId) !== state || normalizedFeedUrl(current.url) !== url) {
                    throw new Error("The page changed while looking for feeds.");
                }
                Object.assign(state, result, { status: "complete" });
                await this.show(tabId, state);
            } catch (error) {
                if (this.states.get(tabId) !== state) return { error: "The page changed while looking for feeds." };
                state.status = "error";
                state.error = error.name === "TimeoutError" ? "The feed search timed out. Try searching again." : error.message;
                console.warn("WinNewsWire feed search failed:", state.error);
                await this.show(tabId, state);
            }
            return this.result(state);
        })();
        return state.promise;
    }

    async open(tabId, refresh = false) {
        const tab = await this.api.tabs.get(tabId);
        if (!normalizedFeedUrl(tab.url)) throw new Error("Open an HTTP or HTTPS website to look for feeds.");
        const existing = this.states.get(tabId);
        if (!refresh && existing?.url === normalizedFeedUrl(tab.url)) {
            const result = await existing.promise;
            if (result.feeds?.length || existing.deep) return result;
        }
        return this.scan(tabId, await this.collect(tab), { deep: true, refresh });
    }

    async subscribe(tabId, pageUrl, feedUrl) {
        const state = this.states.get(tabId);
        if (!state || state.url !== normalizedFeedUrl(pageUrl) || !state.feeds.some(feed => feed.url === feedUrl)) {
            throw new Error("Choose a feed that was confirmed on this page.");
        }
        const settings = await this.api.storage.local.get({ useDefaultReader: false });
        const tab = await this.api.tabs.get(tabId);
        if (this.states.get(tabId) !== state || normalizedFeedUrl(tab.url) !== state.url) {
            throw new Error("The page changed. Search for feeds again before subscribing.");
        }
        await this.api.tabs.create({ url: subscriptionUrl(feedUrl, settings.useDefaultReader === true) });
        return { opened: true };
    }
}
