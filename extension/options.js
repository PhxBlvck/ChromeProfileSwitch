const shortcut = document.getElementById("shortcut");

async function refreshShortcut() {
    try {
        const commands = await chrome.commands.getAll();
        const action = commands.find(command => command.name === "_execute_action");
        shortcut.textContent = action?.shortcut || "未分配";
    } catch {
        shortcut.textContent = "请在 Chrome 快捷键页面查看";
    }
}

document.getElementById("edit").addEventListener("click", async () => {
    try {
        await chrome.tabs.create({ url: "chrome://extensions/shortcuts" });
    } catch {
        document.getElementById("hint").textContent = "请在地址栏输入 chrome://extensions/shortcuts 更改快捷键。";
    }
});
window.addEventListener("focus", refreshShortcut);
document.addEventListener("visibilitychange", () => {
    if (!document.hidden) refreshShortcut();
});
refreshShortcut();
