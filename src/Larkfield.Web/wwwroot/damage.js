// Keeps what's been typed, so a worker who leaves the page finds it again. Everything else works without this.
const form = document.getElementById("damage");
let changed = false, timer;

function save() {
    clearTimeout(timer);
    if (!changed) return;
    changed = false;
    const data = new FormData(form);
    data.delete("photos");
    fetch("/damage/save", { method: "POST", body: data, keepalive: true }).catch(() => { changed = true; });
}

form.addEventListener("input", e => {
    if (e.target.type === "file") return;
    changed = true;
    clearTimeout(timer);
    timer = setTimeout(save, 1000);
});
// A button sends everything itself. Saving as well could overwrite a new draft with the old text.
form.addEventListener("submit", () => { changed = false; clearTimeout(timer); });
addEventListener("pagehide", save);
document.addEventListener("visibilitychange", () => { if (document.hidden) save(); });
