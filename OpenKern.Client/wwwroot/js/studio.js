// The native dialog traps focus, supports Escape, and restores the invoking control.
window.openKernStudio = {
    downloadJson(filename, bytes) {
        const url = URL.createObjectURL(new Blob([bytes], {type: "application/json"}));
        const link = document.createElement("a");
        link.href = url;
        link.download = filename;
        link.click();
        setTimeout(() => URL.revokeObjectURL(url), 1000);
    },
    confirmLeave(dialog) {
        if (dialog.open) return false;
        return new Promise(resolve => {
            dialog.returnValue = "";
            dialog.addEventListener("close", () => resolve(dialog.returnValue === "discard"), {once: true});
            dialog.showModal();
        });
    }
};
