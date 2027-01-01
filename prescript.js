(function(){var d=document.documentElement,t=null;try{t=localStorage.getItem("color-theme")}catch(e){}
if(!t)t="dark";d.dataset.colorTheme=t;var LIGHT={light:1,cream:1},set=function(s){
try{d.style.colorScheme=LIGHT[s]?"light":"dark"}catch(e){}};set(t);
document.addEventListener("themechange",function(){set(d.dataset.colorTheme)});
try{new MutationObserver(function(){set(d.dataset.colorTheme)}).observe(d,{attributes:true,attributeFilter:["data-color-theme"]})}catch(e){}})();
(function(){var t=!1,d=n=>{let e=new CustomEvent("readermodechange",{detail:{mode:n}});document.dispatchEvent(e)};document.addEventListener("nav",()=>{let n=()=>{t=!t;let e=t?"on":"off";document.documentElement.setAttribute("reader-mode",e),d(e)};for(let e of document.getElementsByClassName("readermode"))e.addEventListener("click",n),window.addCleanup(()=>e.removeEventListener("click",n));document.documentElement.setAttribute("reader-mode",t?"on":"off")})})();
/* wiki patch: deterministic "Markdown" copy button.
   The bundled handler swallows every failure into "Не вышло" and depends on the
   Clipboard API being allowed. This one keeps the original button, copies through
   Clipboard API with a textarea fallback, and reports honestly. */
(function () {
  var LABEL_OK = "Скопировано";
  var LABEL_ERR = "Не вышло";

  function fallbackCopy(text) {
    var ta = document.createElement("textarea");
    ta.value = text;
    ta.setAttribute("readonly", "");
    ta.style.position = "fixed";
    ta.style.top = "-1000px";
    ta.style.opacity = "0";
    document.body.appendChild(ta);
    ta.select();
    var ok = false;
    try {
      ok = document.execCommand("copy");
    } catch (e) {
      ok = false;
    }
    document.body.removeChild(ta);
    if (!ok) throw new Error("copy failed");
  }

  function copyText(text) {
    if (navigator.clipboard && navigator.clipboard.writeText) {
      return navigator.clipboard.writeText(text).catch(function () {
        fallbackCopy(text);
      });
    }
    return Promise.resolve().then(function () {
      fallbackCopy(text);
    });
  }

  function flash(label, msg) {
    if (!label) return;
    var orig = label.getAttribute("data-orig") || label.textContent;
    label.setAttribute("data-orig", orig);
    label.textContent = msg;
    clearTimeout(label.__t);
    label.__t = setTimeout(function () {
      label.textContent = orig;
    }, 1600);
  }

  document.addEventListener(
    "click",
    function (ev) {
      var btn = ev.target && ev.target.closest && ev.target.closest("#copy-md-btn");
      if (!btn) return;
      ev.preventDefault();
      ev.stopImmediatePropagation();
      var label = btn.querySelector(".cm-label");
      fetch(btn.dataset.md, { cache: "no-store" })
        .then(function (r) {
          if (!r.ok) throw new Error("http " + r.status);
          return r.text();
        })
        .then(copyText)
        .then(function () {
          flash(label, LABEL_OK);
        })
        .catch(function () {
          flash(label, LABEL_ERR);
        });
    },
    true
  );
})();
/* wiki patch: theme wallpapers ("фон темы"), background dimming and the donation dialog */
(function () {
  var d = document.documentElement;
  var WALLS = { dark: 1, aurora: 1, neon: 1, peach: 1, nyaview: 1 };

  function get(k, fallback) {
    try {
      var v = localStorage.getItem(k);
      return v === null ? fallback : v;
    } catch (e) {
      return fallback;
    }
  }

  function set(k, v) {
    try {
      localStorage.setItem(k, v);
    } catch (e) {}
  }

  function dimValue() {
    var v = parseInt(get("wallpaper-dim", "30"), 10);
    if (isNaN(v)) v = 30;
    return Math.min(90, Math.max(0, v));
  }

  function applyWallpaper() {
    var theme = d.dataset.colorTheme || "dark";
    var on = !!WALLS[theme] && get("wallpaper", "on") !== "off";
    d.dataset.wallpaper = on ? "on" : "off";
    d.style.setProperty("--tp-dim", (dimValue() / 100).toFixed(2));
    var toggle = document.getElementById("tp-wall-toggle");
    if (toggle) toggle.checked = on;
    var row = toggle && toggle.closest(".tp-wall");
    if (row) row.style.display = WALLS[theme] ? "" : "none";
    var dimRow = document.querySelector(".tp-dim");
    if (dimRow) {
      dimRow.style.display = WALLS[theme] && on ? "" : "none";
      var range = dimRow.querySelector("input[type=range]");
      if (range) range.value = String(dimValue());
      var out = dimRow.querySelector("output");
      if (out) out.textContent = dimValue() + "%";
    }
  }

  function menuRow(className, build) {
    var menu = document.getElementById("theme-picker-menu");
    if (!menu || menu.querySelector("." + className)) return;
    var row = build();
    row.className = className;
    menu.appendChild(row);
    applyWallpaper();
  }

  function mountWallpaperControls() {
    menuRow("tp-wall", function () {
      var label = document.createElement("label");
      var box = document.createElement("input");
      box.type = "checkbox";
      box.id = "tp-wall-toggle";
      box.addEventListener("change", function () {
        set("wallpaper", box.checked ? "on" : "off");
        applyWallpaper();
      });
      var text = document.createElement("span");
      text.textContent = "Фон темы";
      label.appendChild(box);
      label.appendChild(text);
      return label;
    });
    menuRow("tp-dim", function () {
      var row = document.createElement("label");
      var text = document.createElement("span");
      text.textContent = "Затемнение";
      var range = document.createElement("input");
      range.type = "range";
      range.min = "0";
      range.max = "90";
      range.step = "5";
      range.id = "tp-dim-range";
      var out = document.createElement("output");
      range.addEventListener("input", function () {
        set("wallpaper-dim", range.value);
        applyWallpaper();
      });
      row.appendChild(text);
      row.appendChild(range);
      row.appendChild(out);
      return row;
    });
  }

  var DONATE = [
    {
      href: "https://web.tribute.tg/d/TBY",
      title: "Tribute",
      sub: "страница поддержки tribute.tg, откроется в новой вкладке",
    },
    {
      href: "https://tips.tips/ru/000487908",
      title: "tips.tips",
      sub: "сервис чаевых tips.tips, откроется в новой вкладке",
    },
  ];

  var dialog = null;
  var lastFocus = null;

  function buildDialog() {
    var wrap = document.createElement("div");
    wrap.className = "zd-overlay";
    wrap.hidden = true;
    wrap.setAttribute("data-zeph-dialog", "donate");

    var card = document.createElement("div");
    card.className = "zd-card";
    card.setAttribute("role", "dialog");
    card.setAttribute("aria-modal", "true");
    card.setAttribute("aria-labelledby", "zd-title");

    var close = document.createElement("button");
    close.type = "button";
    close.className = "zd-close";
    close.setAttribute("aria-label", "Закрыть");
    close.textContent = "\u00d7";

    var title = document.createElement("h2");
    title.id = "zd-title";
    title.textContent = "Поддержать Zephyron";

    var lead = document.createElement("p");
    lead.textContent = "Программа бесплатная, с открытым кодом (MIT). Если хотите отблагодарить автора — выберите, куда удобнее:";

    var options = document.createElement("div");
    options.className = "zd-options";
    DONATE.forEach(function (item) {
      var a = document.createElement("a");
      a.className = "zd-opt";
      a.href = item.href;
      a.target = "_blank";
      a.rel = "noopener noreferrer";
      var t = document.createElement("span");
      t.className = "zd-opt-title";
      t.textContent = item.title;
      var s = document.createElement("span");
      s.className = "zd-opt-sub";
      s.textContent = item.sub;
      a.appendChild(t);
      a.appendChild(s);
      options.appendChild(a);
    });

    var note = document.createElement("p");
    note.className = "zd-note";
    var bug = document.createElement("a");
    bug.href = "https://github.com/NineUPFLOW/Zephyron/issues";
    bug.target = "_blank";
    bug.rel = "noopener noreferrer";
    bug.textContent = "Нашли ошибку или есть идея → GitHub";
    note.appendChild(bug);

    card.appendChild(close);
    card.appendChild(title);
    card.appendChild(lead);
    card.appendChild(options);
    card.appendChild(note);
    wrap.appendChild(card);

    wrap.addEventListener("click", function (e) {
      if (e.target === wrap) closeDialog();
    });
    close.addEventListener("click", closeDialog);

    document.body.appendChild(wrap);
    return wrap;
  }

  function openDialog(trigger) {
    if (!dialog) dialog = buildDialog();
    lastFocus = trigger || document.activeElement;
    dialog.hidden = false;
    document.documentElement.classList.add("zd-locked");
    var first = dialog.querySelector(".zd-opt");
    if (first) first.focus();
    document.addEventListener("keydown", onKey);
  }

  function closeDialog() {
    if (!dialog) return;
    dialog.hidden = true;
    document.documentElement.classList.remove("zd-locked");
    document.removeEventListener("keydown", onKey);
    if (lastFocus && lastFocus.focus) lastFocus.focus();
  }

  function onKey(e) {
    if (e.key === "Escape") {
      closeDialog();
      return;
    }
    if (e.key !== "Tab" || !dialog) return;
    var items = dialog.querySelectorAll("a[href], button");
    if (!items.length) return;
    var first = items[0];
    var last = items[items.length - 1];
    if (e.shiftKey && document.activeElement === first) {
      e.preventDefault();
      last.focus();
    } else if (!e.shiftKey && document.activeElement === last) {
      e.preventDefault();
      first.focus();
    }
  }

  function isDonateLink(a) {
    if (!a || !a.getAttribute) return false;
    if (a.hasAttribute("data-donate")) return true;
    var href = a.getAttribute("href") || "";
    return href.indexOf("tribute.tg") !== -1 || href.indexOf("tips.tips") !== -1;
  }

  function onDocumentClick(e) {
    var a = e.target.closest ? e.target.closest("a") : null;
    if (!isDonateLink(a)) return;
    e.preventDefault();
    openDialog(a);
  }

  document.addEventListener("click", onDocumentClick, true);
  applyWallpaper();
  document.addEventListener("themechange", applyWallpaper);
  try {
    new MutationObserver(applyWallpaper).observe(d, { attributes: true, attributeFilter: ["data-color-theme"] });
  } catch (e) {}
  function mountAll() {
    mountWallpaperControls();
    applyWallpaper();
  }
  document.addEventListener("nav", mountAll);
  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", mountAll);
  else mountAll();
})();
