export function restoreIssueFocus(id) {
    const target = document.getElementById("issue-" + id) ?? document.querySelector(".board-main h1");
    target?.focus({preventScroll: true});
}
