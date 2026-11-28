/* ───────────────────────── start ───────────────────────── */
// 2.4: the company logo for the styles (the gate cards' mark); the picture itself is inside the script
try { document.documentElement.style.setProperty("--logo", 'url("' + LOGO_PNG + '")'); } catch { /* an odd browser: the cards simply have no mark */ }
boot();
