// One tooltip for everything that carries a data-tip.
const tip = document.getElementById('tip');
document.addEventListener('pointermove', e => {
    const text = e.target.closest?.('[data-tip]')?.dataset.tip;
    tip.hidden = !text;
    if (!text) return;
    tip.textContent = text;
    const x = Math.min(e.clientX + 14, innerWidth - tip.offsetWidth - 8);
    const y = e.clientY + 18 + tip.offsetHeight > innerHeight ? e.clientY - tip.offsetHeight - 10 : e.clientY + 18;
    tip.style.left = `${Math.max(8, x)}px`;
    tip.style.top = `${y}px`;
});
document.addEventListener('pointerleave', () => tip.hidden = true);
// Keyboard and touch reach the explanations behind an "i" by focusing it.
document.addEventListener('focusin', e => {
    if (!e.target.matches?.('.info')) return;
    const box = e.target.getBoundingClientRect();
    tip.textContent = e.target.dataset.tip;
    tip.hidden = false;
    tip.style.left = `${Math.max(8, Math.min(box.left, innerWidth - tip.offsetWidth - 8))}px`;
    tip.style.top = `${box.bottom + 6}px`;
});
document.addEventListener('focusout', () => tip.hidden = true);

// The message list follows the newest message, unless the reader has scrolled up.
let list, newest, following = true;
const isList = el => el.classList?.contains('messages');
const atBottom = el => el.scrollHeight - el.scrollTop - el.clientHeight < 30;
document.addEventListener('scroll', e => { if (isList(e.target)) following = atBottom(e.target); }, true);
document.addEventListener('toggle', e => { // opening a message must not make it jump away later
    const parent = e.target.closest?.('.messages');
    if (parent) following = atBottom(parent);
}, true);
function follow() {
    const current = document.querySelector('.messages');
    const last = current?.querySelector(':scope > details:last-of-type');
    if (current !== list) following = true; // first shown, or another channel chosen
    if (current && following && (current !== list || last !== newest)) current.scrollTop = current.scrollHeight;
    list = current;
    newest = last;
}
document.addEventListener('submit', () => following = true); // show what was just sent
new MutationObserver(follow).observe(document.body, { childList: true, subtree: true });
follow();

// Sections marked data-keep stay open or closed as the reader left them, also after a restart.
// data-open says how one starts out. The page never sets "open" itself, so a redraw leaves the reader's choice alone.
const kept = id => localStorage.getItem(`open ${id}`);
function keep() {
    for (const d of document.querySelectorAll('details[data-keep]')) {
        const want = (kept(d.dataset.keep) ?? d.dataset.open) === '1';
        if (d.dataset.set !== d.dataset.keep + want) { d.open = want; d.dataset.set = d.dataset.keep + want; }
    }
}
document.addEventListener('toggle', e => {
    const d = e.target;
    if (!d.dataset?.keep || d.dataset.set === d.dataset.keep + d.open) return; // set by keep(), not by the reader
    localStorage.setItem(`open ${d.dataset.keep}`, d.open ? '1' : '0');
    d.dataset.set = d.dataset.keep + d.open;
}, true);
new MutationObserver(keep).observe(document.body, { childList: true, subtree: true, attributes: true, attributeFilter: ['data-open', 'data-keep'] });
keep();

// The button in the masthead goes round: as Windows is set, light, dark. The choice is kept for next time.
document.addEventListener('click', e => {
    if (!e.target.closest?.('.theme')) return;
    const root = document.documentElement;
    const next = { undefined: 'light', light: 'dark' }[root.dataset.theme];
    if (next) { root.dataset.theme = next; localStorage.setItem('theme', next); }
    else { delete root.dataset.theme; localStorage.removeItem('theme'); }
});

// The tab title follows the page heading.
const app = document.title;
new MutationObserver(() => {
    const heading = document.querySelector('h1')?.textContent;
    const title = !heading || heading === 'Overview' ? app : `${heading} · ${app}`;
    if (document.title !== title) document.title = title;
}).observe(document.body, { childList: true, subtree: true, characterData: true });

// Blazor reveals this element when the page can no longer update. Reload, but never in a loop.
new MutationObserver(() => {
    if (document.getElementById('blazor-error-ui')?.style.display !== 'block') return;
    if (Date.now() - (sessionStorage.recovered ?? 0) < 30000) return;
    sessionStorage.recovered = Date.now();
    location.reload();
}).observe(document.body, { attributes: true, attributeFilter: ['style'], subtree: true });

// In the program's own window, buttons marked data-app ask the window itself to do something.
const shell = window.chrome?.webview;
if (shell) {
    document.documentElement.classList.add('in-app');
    document.addEventListener('click', e => {
        const ask = e.target.closest?.('[data-app]')?.dataset.app;
        if (ask) shell.postMessage(ask);
    });
}
