// Select the culture before Blazor loads its language resources and makes the first workspace request.
(() => {
    const key = "openkern.language";
    let preference = null;
    try {
        const saved = localStorage.getItem(key);
        if (saved === "en" || saved === "de") preference = saved;
    } catch { /* Use the browser language when storage is disabled. */ }

    window.openKernLanguage = {
        current: () => preference,
        change(language) {
            if (language) localStorage.setItem(key, language);
            else localStorage.removeItem(key);
            location.reload();
        }
    };

    Blazor.start(preference ? { applicationCulture: preference } : {});
})();
