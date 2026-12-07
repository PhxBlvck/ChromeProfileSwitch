const status = document.querySelector("main");

(async () => {
    const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
    if (tab?.id === undefined || tab.incognito) {
        status.textContent = "找不到可切换的个人资料标签页。";
        return;
    }

    const request = { type: "switch-profile", tabId: tab.id, windowId: tab.windowId, url: tab.url };
    let result = await chrome.runtime.sendMessage(request);
    if (result?.needsSource) {
        // Chrome supplies a parent window handle only to a native call from the popup.
        const identity = await chrome.runtime.sendNativeMessage("local.chrome_profile_switch", { operation: "identify-source" });
        if (!identity?.ok) {
            status.textContent = identity?.error || "无法识别当前个人资料。";
            return;
        }
        result = await chrome.runtime.sendMessage({ ...request, source: identity.source });
    }
    if (!result?.ok) status.textContent = result?.error ?? "切换未完成。";
})().catch(() => {
    status.textContent = "无法连接本机切换组件。";
});
