chrome.runtime.sendMessage({ type: "receive-profile-switch" }).then((result) => {
    if (!result?.ok) {
        const showError = () => { document.body.textContent = "切换未完成，可以关闭此标签页。"; };
        if (document.body) showError();
        else document.addEventListener("DOMContentLoaded", showError, { once: true });
    }
}).catch(() => {});
