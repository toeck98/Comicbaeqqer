// Keyboard support of the file list (module web-explorer-editor): arrows, Home/End, Page up/down, Space, Enter, Ctrl+A, Esc.
// Only these keys are intercepted (Tab and typing keep working); inputs inside the list keep their native behaviour.
const handled = new Set(["ArrowDown", "ArrowUp", "PageDown", "PageUp", "Home", "End", " ", "Escape", "Enter"]);

export function attach(element, dotNetRef) {
    const listener = (e) => {
        const tag = e.target && e.target.tagName;
        if (tag === "INPUT" || tag === "SELECT" || tag === "TEXTAREA" || tag === "SUMMARY") {
            return;
        }

        const isSelectAll = (e.ctrlKey || e.metaKey) && (e.key === "a" || e.key === "A");
        const isAddToProject = (e.ctrlKey || e.metaKey) && (e.key === "p" || e.key === "P"); // Ctrl+P: add to the active project
        if (!handled.has(e.key) && !isSelectAll && !isAddToProject) {
            return;
        }

        e.preventDefault();
        dotNetRef.invokeMethodAsync("OnKeyAsync", e.key, e.ctrlKey || e.metaKey, e.shiftKey);
    };

    element.addEventListener("keydown", listener);

    // Column resizing (plan 08 8.5): while dragging only the custom property --cb-col-<name> of the list changes (no Blazor render per
    // mouse move); the final width is reported once. Double click reports 0 = back to the default width.
    const MIN = 40;
    const MAX = 800;
    let drag = null;

    const release = (name) => element.style.removeProperty("--cb-col-" + name);
    const handleOf = (e) => (e.target && e.target.closest ? e.target.closest(".cb-colresize") : null);

    const onDown = (e) => {
        const handle = handleOf(e);
        if (!handle || (e.button !== undefined && e.button !== 0)) {
            return;
        }

        const startWidth = handle.parentElement.getBoundingClientRect().width;
        drag = { name: handle.getAttribute("data-resize"), startX: e.clientX, startWidth, handle, width: Math.round(startWidth) };
        handle.setPointerCapture(e.pointerId);
        handle.classList.add("active");
        e.preventDefault();
    };

    const onMove = (e) => {
        if (!drag) {
            return;
        }

        drag.width = Math.min(Math.max(Math.round(drag.startWidth + e.clientX - drag.startX), MIN), MAX);
        element.style.setProperty("--cb-col-" + drag.name, drag.width + "px");
    };

    const onUp = (e) => {
        if (!drag) {
            return;
        }

        const { name, handle, width, startWidth } = drag;
        drag = null;
        handle.classList.remove("active");
        try {
            handle.releasePointerCapture(e.pointerId);
        } catch {
            // capture already released
        }

        if (width === Math.round(startWidth)) {
            release(name);
            return;
        }

        dotNetRef.invokeMethodAsync("OnColumnResizedAsync", name, width).finally(() => release(name));
    };

    // the handle sits inside the sortable header: a click on it must not sort
    const onClickCapture = (e) => {
        if (handleOf(e)) {
            e.stopPropagation();
        }
    };

    const onDouble = (e) => {
        const handle = handleOf(e);
        if (handle) {
            const name = handle.getAttribute("data-resize");
            release(name);
            dotNetRef.invokeMethodAsync("OnColumnResizedAsync", name, 0);
        }
    };

    element.addEventListener("pointerdown", onDown);
    element.addEventListener("pointermove", onMove);
    element.addEventListener("pointerup", onUp);
    element.addEventListener("pointercancel", onUp);
    element.addEventListener("click", onClickCapture, true);
    element.addEventListener("dblclick", onDouble);
    return {
        dispose() {
            element.removeEventListener("keydown", listener);
            element.removeEventListener("pointerdown", onDown);
            element.removeEventListener("pointermove", onMove);
            element.removeEventListener("pointerup", onUp);
            element.removeEventListener("pointercancel", onUp);
            element.removeEventListener("click", onClickCapture, true);
            element.removeEventListener("dblclick", onDouble);
        },
    };
}

// Moves the keyboard focus into the first input of the metadata editor (Enter in the list opens the file in the editor).
export function focusEditor() {
    const input = document.querySelector('[data-testid="metadata-editor"] input:not([disabled]):not([type="hidden"]), [data-testid="metadata-editor"] textarea:not([disabled])');
    if (input) {
        input.focus();
        return true;
    }

    return false;
}

// Scrolls the virtualised body so that the row at `index` is visible (rows are rendered on demand, so no element lookup).
export function ensureVisible(body, index, rowHeight) {
    if (!body) {
        return;
    }

    const top = index * rowHeight;
    const bottom = top + rowHeight;
    if (top < body.scrollTop) {
        body.scrollTop = top;
    } else if (bottom > body.scrollTop + body.clientHeight) {
        body.scrollTop = bottom - body.clientHeight;
    }
}
