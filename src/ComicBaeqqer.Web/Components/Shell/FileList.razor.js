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
    return {
        dispose() {
            element.removeEventListener("keydown", listener);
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
