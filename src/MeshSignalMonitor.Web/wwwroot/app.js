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
