// Restore the shared palette and personal color mode before the first paint.
(() => {
    const root = document.documentElement;
    const cacheKey = "openkern.installation-theme.v1:" + document.baseURI;
    const modeKey = "openkern.color-mode";
    const style = document.createElement("style");
    document.head.append(style);
    let generation = 0;
    const pixel = document.createElement("canvas").getContext("2d", { willReadFrequently: true });
    const mode = () => root.classList.contains("dark");

    function savedMode() {
        try {
            const saved = localStorage.getItem(modeKey);
            if (saved === "dark" || saved === "light") return saved === "dark";
            const previous = JSON.parse(localStorage.getItem("bb-theme"));
            if (typeof previous?.isDarkMode === "boolean") return previous.isDarkMode;
        } catch { }
        return matchMedia("(prefers-color-scheme: dark)").matches;
    }

    function setMode(dark) {
        root.classList.toggle("dark", dark);
        try { localStorage.setItem(modeKey, dark ? "dark" : "light"); } catch { }
    }

    function apply(theme) {
        const sheet = style.sheet;
        while (sheet.cssRules.length) sheet.deleteRule(0);
        for (const name of ["light", "dark"]) {
            const selector = name === "dark" ? "html:root.dark" : "html:root:not(.dark)";
            const index = sheet.insertRule(selector + ",.appearance-samples > ." + name + "[data-base-color]{}", sheet.cssRules.length);
            const properties = sheet.cssRules[index].style;
            for (const [key, value] of Object.entries(theme?.palette?.[name] ?? {})) {
                if (/^[a-z][a-z0-9-]{0,40}$/.test(key) && typeof value === "string" && value.length <= 256 &&
                    !/[;{}<>\\]/.test(value) && !/(?:url|var|image|attr)\s*\(/i.test(value))
                    properties.setProperty("--" + key, value);
            }
        }
        generation++;
        refreshAppearanceDefaults();
    }

    function restore() {
        let theme;
        try { theme = JSON.parse(localStorage.getItem(cacheKey)); } catch { }
        apply(theme);
    }

    function install(theme, expectedGeneration) {
        if (expectedGeneration !== undefined && generation !== expectedGeneration) return;
        apply(theme);
        try { localStorage.setItem(cacheKey, JSON.stringify(theme)); } catch { }
    }

    function hex(color, element = root) {
        const token = /^var\((--[a-z0-9-]+)\)$/.exec(color);
        const resolved = token ? getComputedStyle(element).getPropertyValue(token[1]).trim() : color;
        if (/^#[0-9a-f]{6}$/i.test(resolved)) return resolved.toLowerCase();
        pixel.clearRect(0, 0, 1, 1);
        pixel.fillStyle = resolved;
        pixel.fillRect(0, 0, 1, 1);
        return "#" + Array.from(pixel.getImageData(0, 0, 1, 1).data.slice(0, 3),
            channel => channel.toString(16).padStart(2, "0")).join("");
    }

    // Native color inputs and placeholders need literal hex even when their default is a CSS token.
    function refreshAppearanceDefaults() {
        for (const editor of document.querySelectorAll(".picker-body[data-default-color]")) {
            const value = hex(editor.dataset.defaultColor);
            editor.querySelector("input[placeholder]").placeholder = value;
            const swatch = editor.querySelector('input[type=color][data-use-default=true]');
            if (swatch) swatch.value = value;
        }
    }

    root.dataset.baseColor = "stone";
    root.dataset.primaryColor = "emerald";
    root.classList.toggle("dark", savedMode());
    restore();
    window.addEventListener("storage", event => {
        if (event.key === cacheKey || event.key === null) restore();
        if (event.key === modeKey || event.key === null) root.classList.toggle("dark", savedMode());
    });
    new MutationObserver(refreshAppearanceDefaults).observe(root, { attributes: true, attributeFilter: ["class"] });
    function inspect(element, names) {
        const computed = getComputedStyle(element);
        return Object.fromEntries(names.map(name => [name, name.startsWith("font-") || name === "radius"
            ? computed.getPropertyValue("--" + name).trim() : hex("var(--" + name + ")", element)]));
    }
    let publicEndpoint;
    async function refresh() {
        if (!publicEndpoint) return;
        const version = generation;
        try {
            const response = await fetch(publicEndpoint, { credentials: "omit", cache: "no-store" });
            if (response.ok) install({palette: await response.json()}, version);
        } catch { /* Keep the last published palette offline. */ }
    }
    function connect(endpoint) {
        if (publicEndpoint === endpoint) return;
        publicEndpoint = endpoint;
        document.addEventListener("visibilitychange", () => { if (!document.hidden) refresh(); });
        return refresh();
    }
    window.openKernColors = { hex, inspect, mode, setMode, install, connect, refresh };
})();
