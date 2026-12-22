/* SI Remote sign-in screens: the page side of the host <-> page protocol (see docs/CONTRACT-2.3.md, "HTML screens").
   host -> page  {t:"state", state:"servers|signin|checking|connecting|failed|paused", servers:[...], server, error:{code,text,retryAfter}, hotkey (ignored since 2.4), ...}
                 2.7: updatedTo:"2.7" (once after an automatic update: a thin bar on top), updatePending:true (a downloaded update waits: a line at the bottom)
   The window is a small sign-in box (about 460 by 580 CSS pixels) while these screens show: everything is laid out in one column.
   page -> host  {t:"signin", server, user, password, remember, useSaved}  {t:"choose", server}  {t:"forget"}  {t:"cancel"}  {t:"retry"}  {t:"mstsc"}
   The page keeps no password: the box is emptied as soon as a sign-in has been sent. */
(function () {
  "use strict";

  var $ = function (id) { return document.getElementById(id); };
  var app = $("app");
  var screens = {
    servers: $("screen-servers"), signin: $("screen-signin"), busy: $("screen-busy"), failed: $("screen-failed"), paused: $("screen-paused")
  };
  var el = {
    tiles: $("tiles"), brand: $("brand"), brandLogo: $("brand-logo"), brandName: $("brand-name"), brandWelcome: $("brand-welcome"),
    form: $("form"), formSub: $("form-sub"), alert: $("alert"), alertText: $("alert-text"),
    user: $("user"), password: $("password"), eye: $("eye"), rememberRow: $("remember-row"), remember: $("remember"), connect: $("connect"),
    linkSwitch: $("link-switch"), linkForget: $("link-forget"), linkChange: $("link-change"),
    busyText: $("busy-text"), busyLogo: $("busy-logo"), busyCancel: $("busy-cancel"),
    failedText: $("failed-text"), failedRetry: $("failed-retry"), failedBack: $("failed-back"), failedMstsc: $("failed-mstsc"),
    pausedTitle: $("paused-title"), pausedText: $("paused-text"), count: $("count"), countFill: $("count-fill"), pausedBack: $("paused-back"),
    updBar: $("upd-bar"), updBarText: $("upd-bar-text"), updBarClose: $("upd-bar-close"), updFoot: $("upd-foot")
  };

  var DEFAULT_COLOR = "#1F4E9C";
  var DEFAULT_WELCOME = "Sign in to continue";

  var state = {
    name: "", servers: [], server: "", current: null, usingSaved: false, savedUser: "", allowRemember: true,
    pausedUntil: 0, pausedTotal: 0, timer: null, busyShown: 0
  };

  // ---------- host link ----------
  function post(msg) {
    try {
      if (window.chrome && window.chrome.webview) window.chrome.webview.postMessage(msg);
    } catch (e) { /* the host is gone; nothing to do */ }
  }

  // ---------- colour helpers ----------
  function hexOk(c) { return typeof c === "string" && /^#[0-9a-fA-F]{6}$/.test(c); }
  function rgb(hex) { return [parseInt(hex.substr(1, 2), 16), parseInt(hex.substr(3, 2), 16), parseInt(hex.substr(5, 2), 16)]; }
  function toHex(c) { return "#" + c.map(function (v) { v = Math.max(0, Math.min(255, Math.round(v))); return (v < 16 ? "0" : "") + v.toString(16); }).join(""); }
  function darken(hex, f) { var c = rgb(hex); return toHex([c[0] * (1 - f), c[1] * (1 - f), c[2] * (1 - f)]); }
  function luminance(hex) { var c = rgb(hex); return (0.2126 * c[0] + 0.7152 * c[1] + 0.0722 * c[2]) / 255; }
  function applyBrand(brand) {
    var color = brand && hexOk(brand.color) ? brand.color : DEFAULT_COLOR;
    var root = document.documentElement.style;
    root.setProperty("--brand", color);
    root.setProperty("--brand-dark", darken(color, 0.32));
    root.setProperty("--brand-ink", luminance(color) > 0.72 ? "#16202E" : "#FFFFFF");
  }
  function logoOk(logo) { return typeof logo === "string" && /^data:image\/(png|jpeg);base64,[A-Za-z0-9+/=]+$/.test(logo) && logo.length < 220000; }

  // ---------- screens ----------
  function show(name) {
    Object.keys(screens).forEach(function (k) {
      var on = k === name;
      screens[k].classList.toggle("active", on);
      screens[k].setAttribute("aria-hidden", on ? "false" : "true");
    });
    app.className = "state-" + name;
  }
  function esc(s) { return String(s == null ? "" : s); }

  function findServer(id) {
    for (var i = 0; i < state.servers.length; i++) if (state.servers[i].id === id) return state.servers[i];
    return null;
  }

  function brandOf(s) {
    var b = (s && s.brand) || {};
    return {
      name: typeof b.name === "string" && b.name.trim() ? b.name.trim() : (s && s.name) || "SI Remote",
      color: hexOk(b.color) ? b.color : DEFAULT_COLOR,
      welcome: typeof b.welcome === "string" && b.welcome.trim() ? b.welcome.trim() : DEFAULT_WELCOME,
      logo: logoOk(b.logo) ? b.logo : ""
    };
  }

  function lastUsedText(iso) {
    if (!iso) return "";
    var d = new Date(iso);
    if (isNaN(d.getTime())) return "";
    var now = new Date();
    var days = Math.floor((now - d) / 86400000);
    if (days <= 0 && now.getDate() === d.getDate()) return "Last used today";
    if (days <= 1) return "Last used yesterday";
    if (days < 7) return "Last used " + days + " days ago";
    return "Last used " + d.toLocaleDateString(undefined, { day: "numeric", month: "short" });
  }

  // ---------- server tiles ----------
  function renderTiles() {
    el.tiles.textContent = "";
    state.servers.forEach(function (s) {
      var b = brandOf(s);
      var t = document.createElement("button");
      t.type = "button"; t.className = "tile"; t.setAttribute("role", "listitem");
      t.style.setProperty("--tile-brand", b.color);
      t.dataset.id = s.id;
      var logo = document.createElement("div"); logo.className = "tile-logo";
      if (b.logo) { var img = document.createElement("img"); img.alt = ""; img.src = b.logo; logo.appendChild(img); }
      else logo.textContent = (b.name.trim().charAt(0) || "S").toUpperCase();
      var name = document.createElement("div"); name.className = "tile-name"; name.textContent = s.name || b.name;
      var meta = document.createElement("div"); meta.className = "tile-meta";
      meta.textContent = lastUsedText(s.lastUsed) || (b.name !== s.name ? b.name : "");
      t.appendChild(logo); t.appendChild(name); if (meta.textContent) t.appendChild(meta);
      if (s.saved) { var badge = document.createElement("div"); badge.className = "tile-badge"; badge.textContent = "Saved sign-in"; t.appendChild(badge); }
      if (s.open) { var ob = document.createElement("div"); ob.className = "tile-badge open"; ob.textContent = "Open in another window"; t.appendChild(ob); }
      t.addEventListener("click", function () { post({ t: "choose", server: s.id }); });
      el.tiles.appendChild(t);
    });
    // arrow keys move between tiles
    el.tiles.onkeydown = function (e) {
      var tiles = Array.prototype.slice.call(el.tiles.querySelectorAll(".tile"));
      var i = tiles.indexOf(document.activeElement);
      if (i < 0) return;
      var cols = Math.max(1, Math.round(el.tiles.clientWidth / (tiles[0].offsetWidth + 18)));
      var j = i;
      if (e.key === "ArrowRight") j = i + 1; else if (e.key === "ArrowLeft") j = i - 1;
      else if (e.key === "ArrowDown") j = i + cols; else if (e.key === "ArrowUp") j = i - cols; else return;
      if (j >= 0 && j < tiles.length) { tiles[j].focus(); e.preventDefault(); }
    };
  }

  function showServers() {
    renderTiles();
    show("servers");
    var pick = el.tiles.querySelector('.tile[data-id="' + CSS.escape(state.server) + '"]') || el.tiles.querySelector(".tile");
    if (pick) setTimeout(function () { pick.focus(); }, 60);
  }

  // ---------- sign-in ----------
  function setAlert(text, info) {
    if (!text) { el.alert.classList.remove("show", "shake", "info"); el.alertText.textContent = ""; return; }
    el.alertText.textContent = text;
    el.alert.classList.toggle("info", !!info);
    el.alert.classList.add("show");
    el.alert.classList.remove("shake");
    void el.alert.offsetWidth;
    if (!info) el.alert.classList.add("shake");
  }

  function setSavedMode(on) {
    state.usingSaved = on;
    el.user.readOnly = on;
    el.password.readOnly = on;
    el.eye.disabled = on;
    el.linkSwitch.classList.toggle("hidden", !on);
    el.rememberRow.classList.toggle("hidden", on || !state.allowRemember);
    if (on) { el.user.value = state.savedUser; el.password.value = "••••••••"; el.password.type = "password"; el.eye.classList.remove("shown"); }
  }

  function showSignIn(msg) {
    var s = state.current;
    var b = brandOf(s);
    applyBrand(b);
    el.brandLogo.textContent = "";
    el.brandLogo.classList.toggle("company", !b.logo);
    el.brand.classList.toggle("custom", !!b.logo);
    if (b.logo) { var img = document.createElement("img"); img.alt = ""; img.src = b.logo; el.brandLogo.appendChild(img); }
    else { var own = document.createElement("img"); own.alt = "Solution Infotech"; own.src = "logo.png"; own.draggable = false; el.brandLogo.appendChild(own); }
    el.brandName.textContent = b.name;
    el.brandWelcome.textContent = b.welcome;
    el.formSub.textContent = state.servers.length > 1
      ? "Use the Windows user name and password you were given for " + (s ? s.name : "this server") + "."
      : "Use the Windows user name and password you were given for this server.";
    state.allowRemember = msg.allowRemember !== false;
    state.savedUser = typeof msg.savedUser === "string" ? msg.savedUser : "";
    var saved = !!msg.usingSaved && state.savedUser;
    el.user.value = saved ? state.savedUser : (typeof msg.user === "string" ? msg.user : "");
    el.password.value = "";
    el.password.type = "password"; el.eye.classList.remove("shown"); el.eye.setAttribute("aria-label", "Show password"); el.eye.title = "Show password";
    el.remember.checked = false;
    setSavedMode(!!saved);
    el.linkForget.classList.toggle("hidden", !(s && s.saved));
    el.linkChange.classList.toggle("hidden", state.servers.length < 2);
    el.connect.disabled = false;
    var err = msg.error && typeof msg.error.text === "string" ? msg.error.text : "";
    setAlert(err, msg.error && msg.error.code === "info");
    show("signin");
    setTimeout(function () {
      if (state.usingSaved) el.connect.focus();
      else if (el.user.value) el.password.focus();
      else el.user.focus();
    }, 60);
  }

  el.eye.addEventListener("click", function () {
    if (state.usingSaved) return;
    var shown = el.password.type === "text";
    el.password.type = shown ? "password" : "text";
    el.eye.classList.toggle("shown", !shown);
    var label = shown ? "Show password" : "Hide password";
    el.eye.setAttribute("aria-label", label); el.eye.title = label;
    el.password.focus();
  });

  el.form.addEventListener("submit", function (e) {
    e.preventDefault();
    if (el.connect.disabled) return;
    if (state.usingSaved) {
      el.connect.disabled = true;
      post({ t: "signin", server: state.server, user: state.savedUser, password: "", remember: false, useSaved: true });
      return;
    }
    var user = el.user.value.trim();
    var password = el.password.value;
    if (!user || !password) {
      setAlert("Please type your user name and password.");
      (user ? el.password : el.user).focus();
      return;
    }
    el.connect.disabled = true;
    post({ t: "signin", server: state.server, user: user, password: password, remember: state.allowRemember && el.remember.checked, useSaved: false });
    el.password.value = "";
    el.password.type = "password"; el.eye.classList.remove("shown");
  });

  el.linkSwitch.addEventListener("click", function (e) {
    e.preventDefault();
    setSavedMode(false);
    el.user.value = state.savedUser;
    el.password.value = "";
    setAlert("");
    el.password.focus();
  });
  el.linkForget.addEventListener("click", function (e) {
    e.preventDefault();
    post({ t: "forget" });
  });
  el.linkChange.addEventListener("click", function (e) {
    e.preventDefault();
    showServers();
  });
  // 2.9: Care — the person asks the administrator for help (the host opens the Care window)
  var care = $("link-care");
  if (care) care.addEventListener("click", function (e) { e.preventDefault(); post({ t: "care" }); });
  el.user.addEventListener("input", function () { if (el.alert.classList.contains("show") && !el.alert.classList.contains("info")) setAlert(""); });
  el.password.addEventListener("input", function () { if (el.alert.classList.contains("show") && !el.alert.classList.contains("info")) setAlert(""); });

  // ---------- busy ----------
  function showBusy(text) {
    var b = brandOf(state.current);
    applyBrand(b);
    el.busyText.textContent = text;
    el.busyLogo.textContent = "";
    el.busyLogo.classList.toggle("company", !b.logo);
    var img = document.createElement("img"); img.alt = ""; img.draggable = false;
    img.src = b.logo || "logo.png";   // the server's own logo, or the company logo as the product mark
    el.busyLogo.appendChild(img); el.busyLogo.classList.add("show");
    show("busy");
    state.busyShown = Date.now();
    setTimeout(function () { el.busyCancel.focus(); }, 60);
  }
  el.busyCancel.addEventListener("click", function () { post({ t: "cancel" }); });

  // ---------- failed ----------
  function showFailed(msg) {
    applyBrand(brandOf(state.current));
    el.failedText.textContent = (msg.error && msg.error.text) || "Check that this computer is online, then try again.";
    show("failed");
    setTimeout(function () { el.failedRetry.focus(); }, 60);
  }
  el.failedRetry.addEventListener("click", function () { post({ t: "retry" }); });
  el.failedBack.addEventListener("click", function () { post({ t: "cancel" }); });
  el.failedMstsc.addEventListener("click", function (e) { e.preventDefault(); post({ t: "mstsc" }); });
  var fdiag = $("failed-diag"); if (fdiag) fdiag.addEventListener("click", function (e) { e.preventDefault(); post({ t: "diagnose" }); });

  // ---------- paused (countdown) ----------
  function fmt(sec) {
    sec = Math.max(0, Math.round(sec));
    var m = Math.floor(sec / 60), s = sec % 60;
    return m + ":" + (s < 10 ? "0" : "") + s;
  }
  function stopCount() { if (state.timer) { clearInterval(state.timer); state.timer = null; } }
  function tick() {
    var left = (state.pausedUntil - Date.now()) / 1000;
    el.count.textContent = fmt(left);
    el.countFill.style.width = state.pausedTotal > 0 ? Math.max(0, Math.min(100, left / state.pausedTotal * 100)) + "%" : "0%";
    if (left <= 0) {
      stopCount();
      // the wait is over: back to the sign-in form of the same server, nothing typed
      showSignIn({ user: state.lastUser || "", usingSaved: false, savedUser: state.savedUser, allowRemember: state.allowRemember, error: null });
    }
  }
  function showPaused(msg) {
    applyBrand(brandOf(state.current));
    var secs = msg.error && typeof msg.error.retryAfter === "number" ? msg.error.retryAfter : 30;
    secs = Math.max(1, Math.min(86400, secs));
    var code = msg.error && msg.error.code;
    el.pausedTitle.textContent = code === "blocked" ? "This PC is blocked for now" : code === "paused" ? "Sign-in paused" : "Too many wrong attempts";
    el.pausedText.textContent = (msg.error && msg.error.text) || "Please wait, then try again.";
    state.pausedTotal = secs;
    state.pausedUntil = Date.now() + secs * 1000;
    state.lastUser = typeof msg.user === "string" ? msg.user : "";
    state.savedUser = typeof msg.savedUser === "string" ? msg.savedUser : state.savedUser;
    state.allowRemember = msg.allowRemember !== false;
    stopCount();
    el.countFill.style.transition = "none"; el.countFill.style.width = "100%";
    void el.countFill.offsetWidth; el.countFill.style.transition = "";
    tick();
    state.timer = setInterval(tick, 1000);
    show("paused");
    setTimeout(function () { el.pausedBack.focus(); }, 60);
  }
  el.pausedBack.addEventListener("click", function () { stopCount(); post({ t: "cancel" }); });

  // ---------- 2.7: the automatic update ----------
  var updTimer = null;
  function onUpdate(msg) {
    // updatedTo comes once (the host remembers it was shown); the bar stays until closed, or for 12 seconds
    if (typeof msg.updatedTo === "string" && /^\d{1,3}\.\d{1,4}(\.\d{1,5})?$/.test(msg.updatedTo)) {
      el.updBarText.textContent = "Updated to " + msg.updatedTo;
      el.updBar.hidden = false;
      if (updTimer) clearTimeout(updTimer);
      updTimer = setTimeout(function () { el.updBar.hidden = true; }, 12000);
    }
    el.updFoot.hidden = msg.updatePending !== true;
  }
  el.updBarClose.addEventListener("click", function () { el.updBar.hidden = true; });

  // ---------- messages from the host ----------
  function onState(msg) {
    onUpdate(msg);
    if (Array.isArray(msg.servers)) state.servers = msg.servers.filter(function (s) { return s && typeof s.id === "string"; });
    if (typeof msg.server === "string") state.server = msg.server;
    // 4.18: the program's version, under the links and in the header ("SI Remote 4.18")
    if (typeof msg.version === "string" && /^[0-9.]{1,15}$/.test(msg.version)) {
      var ver = document.getElementById("app-ver"); if (ver) ver.textContent = "SI Remote " + msg.version;
      var bf = document.querySelector(".brand-foot"); if (bf) bf.textContent = "SI Remote " + msg.version;
    }
    state.current = findServer(state.server) || state.servers[0] || null;
    // msg.hotkey is still sent by the host; since 2.4 the screens no longer announce it (the hotkey itself keeps working)
    if (msg.state !== "paused") stopCount();
    switch (msg.state) {
      case "servers": showServers(); break;
      case "signin": showSignIn(msg); break;
      case "checking": showBusy("Checking your sign-in…"); break;
      case "connecting": showBusy("Connecting to " + (state.current ? state.current.name : "the server") + "…"); break;
      case "failed": showFailed(msg); break;
      case "paused": showPaused(msg); break;
      default: break;
    }
  }

  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.addEventListener("message", function (e) {
      var msg = e.data;
      if (typeof msg === "string") { try { msg = JSON.parse(msg); } catch (err) { return; } }
      if (!msg || typeof msg !== "object") return;
      if (msg.t === "state") onState(msg);
    });
  }

  // Escape goes back (cancel) from the busy, failed and paused screens; nothing leaves the page otherwise
  document.addEventListener("keydown", function (e) {
    if (e.key === "Escape") {
      if (screens.busy.classList.contains("active") || screens.failed.classList.contains("active") || screens.paused.classList.contains("active")) { stopCount(); post({ t: "cancel" }); }
      else if (screens.servers.classList.contains("active") && state.servers.length > 1 && state.current) showSignIn({ user: "", usingSaved: false, savedUser: state.savedUser, allowRemember: state.allowRemember });
    }
  });
  document.addEventListener("contextmenu", function (e) { e.preventDefault(); });
  document.addEventListener("dragover", function (e) { e.preventDefault(); });
  document.addEventListener("drop", function (e) { e.preventDefault(); });

  post({ t: "ready" });
})();
