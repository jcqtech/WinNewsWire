const status = document.querySelector("#status");
const errorMessage = document.querySelector("#error");
const feedList = document.querySelector("#feed-list");
const fieldset = document.querySelector("#feeds");
const subscribe = document.querySelector("#subscribe");
const refresh = document.querySelector("#refresh");
let tabId, pageUrl;
let generation = 0;

function showError(error) {
    errorMessage.textContent = error.message;
    errorMessage.hidden = false;
}

async function send(message) {
    const result = await chrome.runtime.sendMessage(message);
    if (!result) throw new Error("The extension did not respond. Reload it and try again.");
    if (result.error) throw new Error(result.error);
    return result;
}

async function search(force = false) {
    const current = ++generation;
    subscribe.disabled = refresh.disabled = true;
    errorMessage.hidden = true;
    fieldset.hidden = true;
    feedList.replaceChildren();
    status.textContent = "Looking for feeds...";
    try {
        const result = await send({ type: "discover-feeds", tabId, refresh: force });
        if (current !== generation) return;
        pageUrl = result.url;
        for (const [index, feed] of result.feeds.entries()) {
            const label = document.createElement("label");
            label.className = "feed";
            const radio = document.createElement("input");
            radio.type = "radio";
            radio.name = "feed";
            radio.value = feed.url;
            radio.checked = index === 0;
            const info = document.createElement("span");
            info.className = "feed-info";
            const title = document.createElement("span");
            title.className = "feed-title";
            title.textContent = feed.title + " (" + feed.format + ")";
            const url = document.createElement("a");
            url.className = "feed-url";
            url.textContent = feed.url;
            url.href = feed.url;
            url.title = feed.url;
            url.target = "_blank";
            url.rel = "noopener noreferrer";
            url.addEventListener("click", event => {
                event.preventDefault();
                radio.checked = true;
            });
            info.append(title, url);
            label.append(radio, info);
            feedList.append(label);
        }
        fieldset.hidden = result.feeds.length === 0;
        subscribe.disabled = result.feeds.length === 0;
        status.textContent = result.feeds.length
            ? `${result.feeds.length} ${result.feeds.length === 1 ? "feed" : "feeds"} confirmed. Choose one to subscribe.`
            : "No feeds found. The site may not publish one, or its feed may require a login.";
        if (result.limited) status.textContent += " The search reached its 12-address limit.";
    } catch (error) {
        status.textContent = "Could not complete the feed search.";
        showError(error);
    } finally {
        if (current === generation) refresh.disabled = false;
    }
}

document.querySelector("#subscribe-form").addEventListener("submit", async event => {
    event.preventDefault();
    const selected = feedList.querySelector("input:checked");
    if (subscribe.disabled || !selected) return;
    subscribe.disabled = refresh.disabled = true;
    errorMessage.hidden = true;
    try {
        await send({ type: "subscribe-feed", tabId, pageUrl, feedUrl: selected.value });
        status.textContent = "Opening the reader. Confirm the subscription there.";
    } catch (error) {
        showError(error);
    } finally {
        subscribe.disabled = refresh.disabled = false;
    }
});
refresh.addEventListener("click", () => search(true));
document.querySelector("#settings").addEventListener("click", () => chrome.runtime.openOptionsPage().catch(showError));

async function initialize() {
    try {
        const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
        if (!tab || !/^https?:\/\//i.test(tab.url ?? "")) throw new Error("Open an HTTP or HTTPS website to look for feeds.");
        tabId = tab.id;
        const page = document.querySelector("#page");
        page.textContent = new URL(tab.url).hostname;
        page.title = tab.url;
        const settings = await chrome.storage.local.get({ useDefaultReader: false });
        subscribe.textContent = settings.useDefaultReader === true ? "Open in default feed reader" : "Open in WinNewsWire";
        await search();
    } catch (error) {
        status.textContent = "Feed discovery is unavailable.";
        showError(error);
    }
}
initialize();
