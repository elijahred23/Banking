(() => {
    const board = document.getElementById("market-board");
    const status = document.getElementById("market-status");
    let busy = false;
    async function refresh() {
        if (busy || document.hidden || board.contains(document.activeElement)) return;
        busy = true;
        try {
            const response = await fetch(board.dataset.url, { cache: "no-store" });
            if (!response.ok || response.redirected) throw new Error();
            const next = document.createElement("template");
            next.innerHTML = await response.text();
            if (next.content.querySelector("[data-market-bank]")?.dataset.marketBank !==
                board.querySelector("[data-market-bank]").dataset.marketBank) throw new Error();
            if (!board.contains(document.activeElement)) board.replaceChildren(next.content);
            status.textContent = "Updated " + new Date().toLocaleTimeString();
        } catch {
            status.textContent = "Snapshot may be stale. Refresh the page or wait for a retry.";
        } finally {
            busy = false;
        }
    }
    setInterval(refresh, 15000);
    document.addEventListener("visibilitychange", refresh);
    if (window.signalR) {
        const hub = new signalR.HubConnectionBuilder().withUrl("/hubs/fed-funds").withAutomaticReconnect().build();
        hub.on("MarketChanged", refresh);
        hub.onreconnected(refresh);
        hub.start().catch(() => { status.textContent = "Refreshing every 15 seconds"; });
    }
})();
