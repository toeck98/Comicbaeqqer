// Document level keyboard shortcuts of the quick editing mode (module web-explorer-editor, plan 07 section 7.7).
// The pre-filter below mirrors Shortcuts.Resolve (C#): it only decides, synchronously, whether the browser default is suppressed;
// the C# side decides again and executes. Shortcuts are not active while a modal dialog is open and never steal keys that
// mean something else in the focused element (the "?" character, Alt+Arrow in drop downs).
const TEXT_INPUT_TYPES = new Set(["text", "search", "email", "url", "number", "password", "tel", ""]);

function describe(target) {
    if (document.querySelector(".mud-dialog-container .mud-dialog, .mud-dialog")) {
        return "modal";
    }

    if (!target || !target.tagName) {
        return "other";
    }

    const tag = target.tagName;
    if (tag === "SELECT" || target.getAttribute("role") === "combobox" || target.getAttribute("aria-haspopup")
        || target.hasAttribute("list") || (target.closest && target.closest(".mud-select, .mud-autocomplete"))) {
        return "popup";
    }

    if (tag === "TEXTAREA" || target.isContentEditable) {
        return "text";
    }

    if (tag === "INPUT") {
        return TEXT_INPUT_TYPES.has((target.getAttribute("type") || "").toLowerCase()) ? "text" : "other";
    }

    return "other";
}

function isShortcut(e, context) {
    if (context === "modal") {
        return false;
    }

    const mod = e.ctrlKey || e.metaKey;
    const key = e.key;
    if (mod && !e.altKey && !e.shiftKey && (key === "s" || key === "S" || key === "Enter" || key === "k" || key === "K")) {
        return true;
    }

    if (mod && !e.altKey && (key === "b" || key === "B")) {
        return true; // Ctrl+B / Ctrl+Shift+B: collapse the side columns (plan 08)
    }

    if (e.altKey && !mod && !e.shiftKey && context !== "popup" && (key === "ArrowDown" || key === "ArrowUp")) {
        return true;
    }

    return key === "?" && !mod && !e.altKey && context === "other";
}

export function attach(dotNetRef) {
    const listener = (e) => {
        if (e.defaultPrevented || e.isComposing || e.repeat) {
            return;
        }

        const context = describe(e.target);
        if (!isShortcut(e, context)) {
            return;
        }

        e.preventDefault();
        dotNetRef.invokeMethodAsync("OnShortcutAsync", e.key, e.ctrlKey || e.metaKey, e.altKey, e.shiftKey, context);
    };

    document.addEventListener("keydown", listener);
    return {
        dispose() {
            document.removeEventListener("keydown", listener);
        },
    };
}

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

// Opens the tab (when the field is not rendered yet) and focuses the input of the field; tab only targets focus the tab header.
export async function jumpToField(testId, tabText) {
    await sleep(120); // the palette dialog restores the focus when it closes

    const findField = () => (testId ? document.querySelector(`[data-testid="${testId}"]`) : null);
    const findTab = () => Array.from(document.querySelectorAll(".mud-tab")).find((t) => t.textContent.trim() === tabText);

    let element = findField();
    if (!element && tabText) {
        const tab = findTab();
        if (tab) {
            tab.click();
        }
    }

    for (let i = 0; i < 30 && testId && !element; i++) {
        await sleep(50);
        element = findField();
    }

    if (!testId) {
        const tab = findTab();
        if (tab) {
            tab.focus();
            return true;
        }

        return false;
    }

    if (!element) {
        return false;
    }

    const input = element.matches("input, textarea, select") ? element : element.querySelector("input, textarea, select");
    const target = input || element;
    target.focus();
    if (input && typeof input.select === "function" && input.type !== "checkbox") {
        try {
            input.select();
        } catch {
            // some input types have no selection
        }
    }

    return true;
}
