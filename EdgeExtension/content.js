(() => {
    let previous = "";
    let timer;
    const snapshot = () => WinNewsWireFeedDocument.collect(document, location.href);
    function announce() {
        const page = snapshot();
        const signature = JSON.stringify(page);
        if (signature === previous) return;
        previous = signature;
        chrome.runtime.sendMessage({ type: "page-feeds", page }).then(result => {
            if (result?.error) console.warn("WinNewsWire feed discovery:", result.error);
        }).catch(error => {
            console.warn("WinNewsWire feed discovery is unavailable. Reload this page after updating the extension.", error);
        });
    }
    chrome.runtime.onMessage.addListener((message, sender, respond) => {
        if (sender.id === chrome.runtime.id && message?.type === "collect-feeds") respond(snapshot());
    });
    const observer = new MutationObserver(records => {
        if (!records.some(record => record.target.localName === "link"
            || Array.from(record.addedNodes).some(node => node.nodeName === "LINK"))) return;
        clearTimeout(timer);
        timer = setTimeout(announce, 300);
    });
    if (document.head) observer.observe(document.head, { subtree: true, childList: true, attributes: true,
        attributeFilter: ["href", "rel", "type", "title", "hreflang"] });
    addEventListener("pageshow", announce);
    announce();
})();
