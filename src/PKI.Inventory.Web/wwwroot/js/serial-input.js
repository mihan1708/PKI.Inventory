const attached = new WeakMap();

// A keyboard-wedge scanner emits a burst of keydown events at a much higher
// and more regular rate than ordinary human typing. Manual input is never
// auto-submitted: it is submitted only with Enter or the form button.
export function attach(input, dotnet) {
    if (!input || attached.has(input)) return;

    let scanTimer = null;
    let scanCandidate = false;
    let scanCharCount = 0;
    let scanStartedAt = 0;
    let lastKeyAt = 0;
    let completed = false;

    const resetScan = () => {
        if (scanTimer !== null) {
            clearTimeout(scanTimer);
            scanTimer = null;
        }
        scanCandidate = false;
        scanCharCount = 0;
        scanStartedAt = 0;
        lastKeyAt = 0;
    };

    const complete = () => {
        resetScan();
        const value = input.value ?? "";
        if (value.trim().length > 0 && !completed) {
            completed = true;
            dotnet.invokeMethodAsync("SerialInputCompleted", value)
                .catch(() => {})
                .finally(() => { completed = false; });
        }
    };

    const onKeyDown = event => {
        if (event.key === "Enter") {
            event.preventDefault();
            complete();
            return;
        }

        // Ignore navigation, modifier and control keys; only printable input
        // participates in scanner-burst detection.
        if (event.key.length !== 1 || event.ctrlKey || event.altKey || event.metaKey || event.isComposing) {
            return;
        }

        const now = performance.now();
        const gap = lastKeyAt === 0 ? 0 : now - lastKeyAt;
        const isFastContinuation = lastKeyAt !== 0 && gap <= 25;

        if (!isFastContinuation) {
            scanCandidate = true;
            scanCharCount = 1;
            scanStartedAt = now;
        } else {
            scanCharCount++;
        }
        lastKeyAt = now;

        if (scanTimer !== null) clearTimeout(scanTimer);

        // Only a compact, rapid burst (typical scanner keyboard-wedge output)
        // is auto-completed. Normal typing, including pauses between keys,
        // remains in the field until the user presses Enter or clicks Create.
        scanTimer = setTimeout(() => {
            scanTimer = null;
            const duration = now - scanStartedAt;
            if (scanCandidate && scanCharCount >= 6 && duration <= 250) {
                complete();
            }
        }, 120);
    };

    input.addEventListener("keydown", onKeyDown);
    attached.set(input, () => {
        resetScan();
        input.removeEventListener("keydown", onKeyDown);
    });
}

export function detach(input) {
    const cleanup = input ? attached.get(input) : null;
    if (cleanup) {
        cleanup();
        attached.delete(input);
    }
}
