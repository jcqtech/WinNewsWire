import { FeedController } from "./feed-controller.js";
import { normalizedFeedUrl } from "./feed-discovery.js";

const feeds = new FeedController(chrome);
const reportError = error => console.error("Subscribe to Feed:", error);

async function initializeActions() {
    const tabs = await chrome.tabs.query({});
    await Promise.all(tabs.map(tab => chrome.action[normalizedFeedUrl(tab.url) ? "enable" : "disable"](tab.id)));
}

chrome.runtime.onInstalled.addListener(() => initializeActions().catch(reportError));
chrome.runtime.onStartup.addListener(() => initializeActions().catch(reportError));
chrome.tabs.onUpdated.addListener((tabId, change, tab) => feeds.updated(tabId, change, tab).catch(reportError));
chrome.tabs.onRemoved.addListener(tabId => feeds.remove(tabId));
chrome.runtime.onMessage.addListener((message, sender, respond) => {
    if (sender.id !== chrome.runtime.id || message?.target) return;
    let operation;
    if (message?.type === "page-feeds" && sender.tab && sender.frameId === 0
        && normalizedFeedUrl(sender.url) === normalizedFeedUrl(message.page?.url)) {
        operation = feeds.scan(sender.tab.id, message.page);
    } else if (!sender.tab && sender.url === chrome.runtime.getURL("popup.html") && Number.isInteger(message?.tabId)) {
        if (message.type === "discover-feeds") operation = feeds.open(message.tabId, message.refresh === true);
        else if (message.type === "subscribe-feed") operation = feeds.subscribe(message.tabId, message.pageUrl, message.feedUrl);
    }
    if (!operation) return;
    operation.then(respond, error => { reportError(error); respond({ error: error.message }); });
    return true;
});
