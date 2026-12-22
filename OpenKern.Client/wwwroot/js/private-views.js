export function list(prefix) {
    return Object.keys(localStorage)
        .filter(key => key.startsWith(prefix))
        .map(key => localStorage.getItem(key))
        .filter(value => value !== null);
}
