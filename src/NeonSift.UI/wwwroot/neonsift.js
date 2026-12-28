// The little the grid needs from the browser that Blazor cannot give it: how wide it is,
// and moving keyboard focus between photos. Nothing here talks to the network.

export function observeWidth(element, dotnet) {
    let last = -1;
    const report = () => {
        const width = element.clientWidth;
        if (width > 0 && width !== last) {
            last = width;
            dotnet.invokeMethodAsync("OnWidthChanged", width);
        }
    };
    const observer = new ResizeObserver(report);
    observer.observe(element);
    report();
    return { dispose: () => observer.disconnect() };
}

// Focus the photo at a catalog position, if it is on the page. Returns whether it was.
export function focusCell(element, index) {
    const cell = element.querySelector(`[data-index="${index}"]`);
    if (!cell) {
        return false;
    }
    cell.focus({ preventScroll: false });
    return true;
}

// "/" anywhere on the page puts the cursor in the search box, as on most sites with one.
// Not while typing somewhere else, and not with a modifier (Ctrl+/ and the like stay free).
export function focusOnSlash(input) {
    const onKey = (event) => {
        if (event.key !== "/" || event.ctrlKey || event.metaKey || event.altKey) {
            return;
        }
        const target = event.target;
        if (target instanceof HTMLElement && (target.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(target.tagName))) {
            return;
        }
        event.preventDefault();
        input.focus();
        input.select();
    };
    document.addEventListener("keydown", onKey);
    return { dispose: () => document.removeEventListener("keydown", onKey) };
}

// Scroll so a given row is in view; used when the keyboard moves past what is rendered.
export function scrollToRow(element, row, rowHeight) {
    const top = element.getBoundingClientRect().top + window.scrollY + row * rowHeight;
    window.scrollTo({ top: Math.max(0, top - window.innerHeight / 3) });
}

// Back (a phone's button or gesture, a browser's arrow) closes the photo that is open, where
// it would otherwise leave the page behind it, or on a phone the whole app. An entry is put
// in the history while the photo is open; going back over it is the signal. Closed any other
// way, the entry is taken out again so that Back does not then do nothing once.
export function closeOnBack(dotnet) {
    let open = true;
    history.pushState({ neonsiftPhoto: true }, "");
    const onBack = () => {
        if (open) {
            open = false;
            dotnet.invokeMethodAsync("OnBack");
        }
    };
    window.addEventListener("popstate", onBack);
    return {
        dispose: () => {
            window.removeEventListener("popstate", onBack);
            if (open) {
                open = false;
                if (history.state && history.state.neonsiftPhoto) {
                    history.back();
                }
            }
        }
    };
}
