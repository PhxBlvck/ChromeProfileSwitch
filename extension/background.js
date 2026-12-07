const host = "local.chrome_profile_switch";
const popupUrl = chrome.runtime.getURL("popup.html");
let sourceProfile;
let idlePort;
let idleTimer;
const switchingWindows = new Set();
const newTabUrl = "chrome://newtab/";
const marker = /^http:\/\/127\.0\.0\.1:(\d{1,5})\/__chrome_profile_switch__\/([a-f0-9]{32})$/;

chrome.runtime.onMessage.addListener((message, sender, respond) => {
    if (message?.type === "switch-profile" && sender.url === popupUrl) {
        if (!sourceProfile && !message.source) {
            respond({ needsSource: true });
            return;
        }
        sourceProfile = message.source || sourceProfile;
        switchProfile(message).then(respond, () => respond({ error: "切换未完成。" }));
        return true;
    }
    const match = marker.exec(sender.url ?? "");
    if (message?.type !== "receive-profile-switch" || !match || sender.frameId !== 0 ||
        sender.tab?.id === undefined || sender.tab.incognito) return;

    receiveSwitch(sender.tab, Number(match[1]), match[2]).then(
        () => respond({ ok: true }),
        () => respond({ ok: false }),
    );
    return true;
});

// Sites can update the fragment without leaving the document. Keep the latest one.
function samePage(left, right) {
    return left === right || (typeof left === "string" && typeof right === "string" &&
        left.split("#", 1)[0] === right.split("#", 1)[0]);
}

function transferableUrl(url) {
    if (!url) return null;
    if (/^(?:chrome:\/\/new-tab-page(?:-third-party)?\/|chrome-search:\/\/local-ntp\/)/i.test(url))
        return newTabUrl;
    if (/^(?:https?|file|chrome):\/\//i.test(url) || /^about:blank(?:[#?]|$)/i.test(url) ||
        /^view-source:https?:\/\//i.test(url)) return url;
    // Other profiles may not have the originating extension or the object behind a blob URL.
    if (url.split(/[?#]/, 1)[0] === chrome.runtime.getURL("options.html")) return url;
    return null;
}

// Lend one host to one request at a time. Opposite-direction switches must be
// able to claim while a launch on another port is still waiting for confirmation.
function nativeRequest(message) {
    clearTimeout(idleTimer);
    let port = idlePort;
    idlePort = null;
    if (!port) {
        port = chrome.runtime.connectNative(host);
        port.onDisconnect.addListener(() => {
            void chrome.runtime.lastError;
            if (idlePort === port) idlePort = null;
        });
    }

    return new Promise((resolve, reject) => {
        function disconnected() {
            reject(new Error(chrome.runtime.lastError?.message || "本机连接已断开。"));
        }
        function received(reply) {
            port.onMessage.removeListener(received);
            port.onDisconnect.removeListener(disconnected);
            if (idlePort) {
                port.disconnect();
            } else {
                idlePort = port;
                idleTimer = setTimeout(() => {
                    if (idlePort === port) {
                        idlePort = null;
                        port.disconnect();
                    }
                }, 45000);
            }
            resolve(reply);
        }
        port.onDisconnect.addListener(disconnected);
        port.onMessage.addListener(received);
        port.postMessage(message);
    });
}

async function switchProfile({ tabId, windowId, url }) {
    if (switchingWindows.has(windowId)) return { error: "此窗口正在切换。" };
    switchingWindows.add(windowId);
    try {
        const tab = await chrome.tabs.get(tabId);
        if (tab.incognito || !tab.active || tab.windowId !== windowId || !samePage(tab.url, url) ||
            (tab.pendingUrl && !samePage(tab.pendingUrl, url))) {
            return { error: "当前标签页已变化，请重试。" };
        }

        let destination = transferableUrl(tab.url);
        if (destination?.startsWith("file:") && !await chrome.extension.isAllowedFileSchemeAccess())
            destination = null;

        const reply = await nativeRequest({ operation: "open", source: sourceProfile, url: destination || newTabUrl });
        if (!reply?.ok) throw new Error(reply?.error || "未能发送打开请求。");
        if (destination) {
            const current = await chrome.tabs.get(tabId).catch(() => null);
            if (current?.active && current.windowId === windowId && current.url === tab.url &&
                (!current.pendingUrl || current.pendingUrl === tab.url)) {
                await chrome.tabs.remove(tabId);
                return { ok: true };
            }
        }
        await chrome.action.setBadgeText({ tabId, text: "" }).catch(() => {});
        await chrome.action.setTitle({ tabId, title: chrome.runtime.getManifest().action.default_title }).catch(() => {});
        return { ok: true };
    } catch (error) {
        await Promise.allSettled([
            chrome.action.setBadgeText({ tabId, text: "!" }),
            chrome.action.setTitle({ tabId, title: "切换未完成。" + error.message }),
        ]);
        return { error: error.message };
    } finally {
        switchingWindows.delete(windowId);
    }
}

async function receiveSwitch(markerTab, port, token) {
    const request = await nativeRequest({
        operation: "claim", port, token,
    });
    if (!request?.ok || !transferableUrl(request.url)) {
        throw new Error("No pending switch");
    }

    await chrome.tabs.create({ windowId: markerTab.windowId, url: request.url, active: true });
    await chrome.tabs.remove(markerTab.id).catch(() => {});
    if (request.oneWay) return;
    // A source still running the previous version expects confirmation.
    const result = await nativeRequest({
        operation: "confirm", port, token,
    });
    if (!result?.ok) throw new Error("The source window did not receive confirmation");
}
