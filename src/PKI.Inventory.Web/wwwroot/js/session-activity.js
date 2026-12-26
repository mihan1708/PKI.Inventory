(() => {
    let lastActivity = Date.now();
    let lastPing = 0;
    const mark = () => { lastActivity = Date.now(); };
    ["pointerdown", "keydown", "wheel", "touchstart", "click"].forEach(name =>
        document.addEventListener(name, mark, { passive: true, capture: true }));
    window.setInterval(async () => {
        const now = Date.now();
        if (now - lastActivity > 60_000 || now - lastPing < 55_000) return;
        lastPing = now;
        try {
            const response = await fetch("/session/ping", { method: "GET", credentials: "same-origin", cache: "no-store" });
            if (response.redirected && response.url.includes("/login")) window.location.assign("/login");
        }
        catch { /* Network interruptions are handled by the next authenticated request. */ }
    }, 10_000);
})();
