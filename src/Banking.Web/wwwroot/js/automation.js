async function refreshLabHistory() {
    const panel = document.getElementById("automation-history");
    if (!panel || document.hidden || panel.contains(document.activeElement)) return;
    try {
        const response = await fetch(location.href, { cache: "no-store" });
        if (!response.ok || response.redirected) return;
        const page = new DOMParser().parseFromString(await response.text(), "text/html");
        const next = page.getElementById(panel.id);
        if (next && !panel.contains(document.activeElement)) panel.replaceWith(next);
    } catch {
        // The next poll refreshes the display after a connection interruption.
    }
}
setInterval(refreshLabHistory, 6000);
