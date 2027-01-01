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
