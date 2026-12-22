// Keep native disclosure menus usable with the pointer and keyboard throughout navigation.
document.addEventListener("click", event => {
    const trigger = event.target.closest("summary");
    for (const menu of document.querySelectorAll("details.action-menu[open]")) {
        const summary = menu.querySelector("summary");
        if (trigger === summary) continue;
        if (menu.contains(event.target) && menu.contains(document.activeElement))
            summary.focus({preventScroll: true});
        menu.open = false;
    }
});

document.addEventListener("keydown", event => {
    if (event.key !== "Escape") return;
    const menu = document.activeElement?.closest("details.action-menu[open]");
    if (!menu) return;
    menu.open = false;
    menu.querySelector("summary").focus();
    event.preventDefault();
    event.stopPropagation();
}, true);

// Animate only the table inside the scrollport. Passive listeners preserve native panning and zoom.
const reducedMotion = window.matchMedia("(prefers-reduced-motion: reduce)");
const edgeReturns = new Map();

function edgeTable(target, direction) {
    if (reducedMotion.matches || !direction) return null;
    const viewport = target.closest(".result-table");
    if (!viewport || viewport.closest(".occasional-action")) return null;

    const limit = viewport.scrollWidth - viewport.clientWidth;
    if (limit <= 1) return null;
    const rtl = getComputedStyle(viewport).direction === "rtl";
    const atEdge = direction < 0
        ? viewport.scrollLeft <= (rtl ? -limit : 0) + 1
        : viewport.scrollLeft >= (rtl ? 0 : limit) - 1;
    return atEdge ? viewport.querySelector(":scope > table") : null;
}

function returnToEdge(table, frames) {
    const spring = table.animate(frames, { duration: 210, easing: "ease-out" });
    edgeReturns.set(table, spring);
    const clear = () => edgeReturns.delete(table);
    spring.finished.then(clear, clear);
}

document.addEventListener("wheel", event => {
    if (event.ctrlKey || Math.abs(event.deltaX) <= Math.abs(event.deltaY)) return;
    const table = edgeTable(event.target, event.deltaX);
    if (!table || edgeReturns.has(table)) return;
    const offset = -9 * Math.tanh(event.deltaX / 36);
    returnToEdge(table, [{ translate: "0" }, { translate: offset + "px", offset: .24 }, { translate: "0" }]);
}, { passive: true });

let drag;
function releaseDrag() {
    if (drag?.table) {
        const { table } = drag;
        const offset = table.style.translate;
        table.style.removeProperty("translate");
        if (!reducedMotion.matches) returnToEdge(table, [{ translate: offset }, { translate: "0" }]);
    }
    drag = null;
}

document.addEventListener("touchstart", event => {
    releaseDrag();
    if (reducedMotion.matches || event.touches.length !== 1 || !event.target.closest(".result-table")) return;
    const { clientX, clientY } = event.touches[0];
    drag = { x: clientX, y: clientY, distance: 0 };
}, { passive: true });

document.addEventListener("touchmove", event => {
    if (!drag) return;
    const { clientX, clientY } = event.touches[0];
    const dx = clientX - drag.x;
    const dy = clientY - drag.y;
    drag.x = clientX;
    drag.y = clientY;
    if (!dx || Math.abs(dx) <= Math.abs(dy)) return;
    const table = edgeTable(event.target, -dx);
    if (!table || edgeReturns.has(table)) {
        if (drag.table) releaseDrag();
        return;
    }
    drag.table = table;
    drag.distance += dx;
    table.style.translate = (9 * Math.tanh(drag.distance / 45)) + "px";
}, { passive: true });

document.addEventListener("touchend", releaseDrag, { passive: true });
document.addEventListener("touchcancel", releaseDrag, { passive: true });
reducedMotion.addEventListener("change", () => {
    if (!reducedMotion.matches) return;
    releaseDrag();
    for (const animation of edgeReturns.values()) animation.cancel();
});
