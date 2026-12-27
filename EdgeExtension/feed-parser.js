chrome.runtime.onMessage.addListener((message, sender, respond) => {
    if (sender.id !== chrome.runtime.id || sender.tab || message?.target !== "feed-parser") return;
    try {
        respond({ result: WinNewsWireFeedDocument.parse(message.text, message.url) });
    } catch (error) {
        respond({ error: "Could not parse the feed response: " + error.message });
    }
});
