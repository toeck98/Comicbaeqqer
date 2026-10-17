// Context menu support (module web-explorer-editor; plan 08 section 8.2).
// Replaces the browser context menu ONLY inside elements marked [data-cb-ctx-area] (file list, folder tree, projects panel) and never
// in inputs; rows carry data-cb-ctx="kind:key". Reports right click, Menu key / Shift+F10 (for the marked or focused row) and touch long
// press to the host component; positions the open menu inside the window and restores the keyboard focus when it closes.
const AREA = "[data-cb-ctx-area]";
const ROW = "[data-cb-ctx]";
const EDITABLE = "input:not([type=checkbox]):not([type=radio]), textarea, select, [contenteditable='true'], [contenteditable='']";
const LONG_PRESS_MS = 550;
const MOVE_TOLERANCE = 10;

export function attach(dotNetRef) {
    let lastTrigger = 0;
    let timer = null;
    let start = null;
    let previousFocus = null;

    const report = (row, x, y) => {
        const value = row.getAttribute("data-cb-ctx") || "";
        const split = value.indexOf(":");
        if (split <= 0) {
            return;
        }

        lastTrigger = Date.now();
        previousFocus = document.activeElement;
        dotNetRef.invokeMethodAsync("OnTriggerAsync", value.slice(0, split), value.slice(split + 1), x, y);
    };

    const onContextMenu = (e) => {
        const target = e.target instanceof Element ? e.target : null;
        if (!target || target.closest(EDITABLE) || !target.closest(AREA)) {
            return; // inputs and everything outside the areas keep the browser menu
        }

        e.preventDefault();
        if (Date.now() - lastTrigger < 800) {
            return; // the long press already opened the menu
        }

        const row = target.closest(ROW);
        if (row) {
            report(row, e.clientX, e.clientY);
        }
    };

    const onKeyDown = (e) => {
        const isMenuKey = e.key === "ContextMenu" || (e.shiftKey && e.key === "F10");
        if (!isMenuKey) {
            return;
        }

        const target = e.target instanceof Element ? e.target : null;
        const area = target ? target.closest(AREA) : null;
        if (!area || target.closest(EDITABLE)) {
            return;
        }

        const row = target.closest(ROW)
            || area.querySelector(ROW + ".focus")
            || area.querySelector(ROW + "[aria-selected='true']")
            || area.querySelector(ROW + ".current");
        if (!row) {
            return;
        }

        e.preventDefault();
        const rect = row.getBoundingClientRect();
        report(row, rect.left + Math.min(32, rect.width / 2), rect.top + rect.height / 2);
    };

    const cancelPress = () => {
        if (timer) {
            clearTimeout(timer);
            timer = null;
        }
    };

    const onPointerDown = (e) => {
        if (e.pointerType !== "touch") {
            return;
        }

        const target = e.target instanceof Element ? e.target : null;
        const row = target && !target.closest(EDITABLE) && target.closest(AREA) ? target.closest(ROW) : null;
        cancelPress();
        if (!row) {
            return;
        }

        start = { x: e.clientX, y: e.clientY };
        timer = setTimeout(() => {
            timer = null;
            report(row, start.x, start.y);
        }, LONG_PRESS_MS);
    };

    const onPointerMove = (e) => {
        if (timer && start && Math.hypot(e.clientX - start.x, e.clientY - start.y) > MOVE_TOLERANCE) {
            cancelPress();
        }
    };

    const dismiss = () => {
        if (document.querySelector("[data-testid='context-menu']")) {
            dotNetRef.invokeMethodAsync("DismissAsync");
        }
    };

    document.addEventListener("contextmenu", onContextMenu);
    document.addEventListener("keydown", onKeyDown);
    document.addEventListener("pointerdown", onPointerDown);
    document.addEventListener("pointermove", onPointerMove);
    document.addEventListener("pointerup", cancelPress);
    document.addEventListener("pointercancel", cancelPress);
    window.addEventListener("resize", dismiss);
    window.addEventListener("blur", dismiss);

    return {
        // Keeps the panel inside the window (flips to the left/top when it would overflow), flips sub menus the same way, takes the focus.
        open(panel) {
            if (!panel) {
                return;
            }

            const margin = 4;
            const rect = panel.getBoundingClientRect();
            let left = rect.left;
            let top = rect.top;
            if (left + rect.width > window.innerWidth - margin) {
                left = Math.max(margin, left - rect.width);
            }

            if (top + rect.height > window.innerHeight - margin) {
                top = Math.max(margin, window.innerHeight - margin - rect.height);
            }

            panel.style.left = Math.max(margin, left) + "px";
            panel.style.top = Math.max(margin, top) + "px";
            panel.dataset.flipSub = rect.left + rect.width * 2 > window.innerWidth ? "left" : "right";
            panel.focus({ preventScroll: true });
        },

        close() {
            const target = previousFocus;
            previousFocus = null;
            if (target && target.isConnected && typeof target.focus === "function") {
                target.focus({ preventScroll: true });
            }
        },

        dispose() {
            cancelPress();
            document.removeEventListener("contextmenu", onContextMenu);
            document.removeEventListener("keydown", onKeyDown);
            document.removeEventListener("pointerdown", onPointerDown);
            document.removeEventListener("pointermove", onPointerMove);
            document.removeEventListener("pointerup", cancelPress);
            document.removeEventListener("pointercancel", cancelPress);
            window.removeEventListener("resize", dismiss);
            window.removeEventListener("blur", dismiss);
        },
    };
}
