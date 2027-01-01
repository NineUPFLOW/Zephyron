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
/* wiki patch: theme wallpapers ("фон темы") + toggle in the picker */
(function () {
  var d = document.documentElement;
  var WALLS = { dark: 1, aurora: 1, neon: 1, peach: 1, nyaview: 1 };

  function pref() {
    try {
      return localStorage.getItem("wallpaper");
    } catch (e) {
      return null;
    }
  }

  function apply() {
    var theme = d.dataset.colorTheme || "dark";
    var saved = pref();
    var on = !!WALLS[theme] && saved !== "off";
    d.dataset.wallpaper = on ? "on" : "off";
    var cb = document.getElementById("tp-wall-toggle");
    if (cb) cb.checked = on;
    var row = cb && cb.closest(".tp-wall");
    if (row) row.style.display = WALLS[theme] ? "" : "none";
  }

  function mount() {
    var menu = document.getElementById("theme-picker-menu");
    if (!menu || menu.querySelector(".tp-wall")) return;
    var row = document.createElement("label");
    row.className = "tp-wall";
    var cb = document.createElement("input");
    cb.type = "checkbox";
    cb.id = "tp-wall-toggle";
    cb.addEventListener("change", function () {
      try {
        localStorage.setItem("wallpaper", cb.checked ? "on" : "off");
      } catch (e) {}
      apply();
    });
    var text = document.createElement("span");
    text.textContent = "Фон темы";
    row.appendChild(cb);
    row.appendChild(text);
    menu.appendChild(row);
    apply();
  }

  apply();
  document.addEventListener("themechange", apply);
  try {
    new MutationObserver(apply).observe(d, { attributes: true, attributeFilter: ["data-color-theme"] });
  } catch (e) {}
  document.addEventListener("nav", mount);
  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", mount);
  else mount();
})();
