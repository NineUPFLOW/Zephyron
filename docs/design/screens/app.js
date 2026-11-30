// Прототип Zephyron: все разделы и окна, каждая кнопка что-то делает.
(() => {
  const $ = (s, r = document) => r.querySelector(s);
  const $$ = (s, r = document) => [...r.querySelectorAll(s)];
  const el = (html) => { const t = document.createElement("template"); t.innerHTML = html.trim(); return t.content.firstElementChild; };
  const wait = (ms) => new Promise((r) => setTimeout(r, ms));

  // ---------- Иконки из референса, цвет — currentColor ----------
  const icon = (name, cls = "") => {
    const d = window.ICONS[name];
    return d ? `<svg class="i ${cls}" data-icon="${name}" viewBox="${d.vb}" fill="none">${d.g}</svg>` : "";
  };
  const paint = (root = document) =>
    $$("i[data-i]", root).forEach((n) => {
      const svg = el(icon(n.dataset.i, n.className));
      if (!svg) return;
      for (const a of n.attributes) if (a.name !== "class" && a.name !== "data-i") svg.setAttribute(a.name, a.value);
      n.replaceWith(svg);
    });
  const setIcon = (svg, name) => { const d = window.ICONS[name]; svg.setAttribute("viewBox", d.vb); svg.innerHTML = d.g; svg.dataset.icon = name; };

  // ---------- Привязки текста ----------
  const bind = (key, html) => $$(`[data-bind="${key}"]`).forEach((n) => (n.innerHTML = html));

  // ---------- Сообщение внизу ----------
  let toastTimer;
  const toast = (text) => {
    const t = $("#toast");
    t.textContent = text;
    t.classList.add("show");
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => t.classList.remove("show"), 2600);
  };

  // ---------- Флаги ----------
  const FLAGS = {
    nl: ["#ae1c28", "#fff", "#21468b"], fr: ["#002395|v", "#fff|v", "#ed2939|v"], pl: ["#fff", "#dc143c"], ch: ["#d52b1e"],
    us: ["#b22234", "#fff", "#3c3b6e"], tr: ["#e30a17"], de: ["#000", "#dd0000", "#ffce00"], fi: ["#fff", "#003580", "#fff"],
    se: ["#006aa7", "#fecc00", "#006aa7"], ee: ["#0072ce", "#000", "#fff"], it: ["#009246|v", "#fff|v", "#ce2b37|v"],
  };
  const flag = (code, w = 30, h = 20) => {
    const c = FLAGS[code] || ["#555"];
    const vertical = c[0].endsWith("|v");
    const stripes = c.map((x) => `<i style="flex:1;background:${x.split("|")[0]}"></i>`).join("");
    return `<span style="display:inline-flex;flex-direction:${vertical ? "row" : "column"};width:${w}px;height:${h}px;border-radius:4px;overflow:hidden;flex:none">${stripes}</span>`;
  };
  $$("[data-flag]").forEach((n) => (n.outerHTML = flag(n.dataset.flag, 36, 24)));

  // ---------- Логотипы сайтов (из кэша значков программы) ----------
  // Значка нет в кэше — первая буква вместо логотипа, без лишнего запроса к диску
  const logo = (host, cls = "") => (window.SITES || new Set()).has(host)
    ? `<img class="logo ${cls}" src="img/sites/${host}.png" alt="" loading="lazy">`
    : `<span class="logo ltr ${cls}">${host.replace(/^www\./, "")[0].toUpperCase()}</span>`;
  const site = (host) => `<span class="site">${logo(host)}${host}</span>`;

  // ---------- Схема «Состояние» ----------
  // Состояние: по работающим путям спокойно бегут точки — это и есть трафик. Выключено — линии серые и стоят.
  const dots = (id, n, dur, cls) => Array.from({ length: n }, (_, k) => `<circle r="2.6" class="${cls}"><animateMotion dur="${dur}s" begin="-${(dur / n) * k}s" repeatCount="indefinite" rotate="auto"><mpath href="#${id}"/></animateMotion></circle>`).join("");
  const drawFlow = (on) => {
    const blue = on ? "#3d91ff" : "rgba(255,255,255,0.18)";
    $("#flow").innerHTML = `
      <svg class="lines ${on ? "" : "idle"}" viewBox="0 0 760 104" preserveAspectRatio="none">
        <g fill="none" stroke-width="1.2">
          <path id="fd" d="M44 52 C80 52 80 17 130 17 L674 17 C709 17 709 52 719 52" stroke="${blue}"/>
          <path id="fn" d="M44 52 L719 52" stroke="rgba(255,255,255,${on ? 0.3 : 0.12})"/>
          <path id="ft" d="M44 52 C80 52 80 87 130 87 L674 87 C709 87 709 52 719 52" stroke="${blue}"/>
        </g>
        ${on ? `<g class="flowdots">${dots("fd", 3, 3.6, "fdot")}${dots("ft", 3, 3.6, "fdot")}${dots("fn", 2, 5, "fdot dim")}</g>` : ""}
      </svg>
      <span style="position:absolute;left:20px;top:40px;color:${on ? "var(--accent)" : "var(--faint)"}">${icon("Display")}</span>
      <span style="position:absolute;left:717px;top:40px;color:${on ? "var(--accent)" : "var(--faint)"}">${icon("EarthLine")}</span>
      <span class="tag ${on ? "acc" : ""} hov" data-p-go="desync" style="left:290px;top:5px">десинк ${icon("Settings3Fill1", "s14")}</span>
      <span class="tag hov" data-p-go="routes" style="left:290px;top:40px">напрямую</span>
      <span class="tag ${on ? "acc" : ""} hov" data-p-go="vpn" style="left:290px;top:75px">туннель ${icon("Settings3Fill1", "s14")}</span>`;
    if ($("#stage").classList.contains("still")) $("#flow svg").pauseAnimations();
  };
  // ---------- Данные ----------
  // Как в программе: изменения, которым нужен перезапуск, предлагают его внизу окна
  const offerRestart = (text) => { bind("rbartext", text); $("#rbar").classList.add("show"); };
  const SERVERS = [["", "Авто", "самый быстрый"], ["ee", "Эстония", 112], ["nl", "Нидерланды", 142], ["fr", "Франция", 191], ["pl", "Польша", 237], ["ch", "Швейцария", 195],
    ["se", "Швеция", 207], ["de", "Германия", 264], ["fi", "Финляндия", 288], ["us", "США", 415], ["tr", "Турция", 476]];
  let currentServer = "Эстония";
  // Быстрая смена — только «Авто» и избранные (звёздочка в списке подписки), а не все серверы: их может быть тысяча.
  const FAVS = new Set(["Эстония", "Нидерланды", "Франция"]);
  let srvQ = "";
  const renderServers = () => {
    const quick = SERVERS.filter(([f, n]) => !f || FAVS.has(n));
    $("#servers").innerHTML = quick.map(([f, n, ms]) => {
      const on = n === currentServer;
      return `<div class="hov srv" data-s="${n}" style="height:64px;border-radius:10px;border:1px solid ${on ? "rgba(61,145,255,0.6)" : "var(--line)"};background:${on ? "rgba(61,145,255,0.1)" : "rgba(255,255,255,0.02)"};display:flex;flex-direction:column;align-items:center;justify-content:center;gap:5px">
        <div style="display:flex;align-items:center;gap:6px;font-size:13px">${f ? flag(f, 18, 12) : icon("AutoGraph", "s14")}${n}</div>
        <div style="font-size:12px;color:${f ? "var(--accent)" : "var(--faint)"}">${f ? ms + " мс" : ms}</div></div>`;
    }).join("") + `<div class="hov" data-open="server" style="height:64px;border-radius:10px;border:1px dashed rgba(255,255,255,0.15);display:flex;flex-direction:column;align-items:center;justify-content:center;gap:4px;font-size:13px;color:var(--muted)">Все серверы<span class="note">с поиском</span></div>`;
    const all = SERVERS.filter(([f, n]) => !srvQ || n.toLowerCase().includes(srvQ));
    $("#serverPick").innerHTML = (all.length ? "" : '<div class="note" style="padding:10px 0">Ничего не нашлось.</div>') + all.map(([f, n, ms]) => `<div class="opt ${n === currentServer ? "on" : ""}" data-v="${n}" style="display:flex;align-items:center;gap:12px;margin-bottom:6px">${f ? flag(f, 24, 16) : icon("AutoGraph", "s16")}<b style="margin:0">${n}</b><span class="note" style="margin-left:auto">${f ? ms + " мс" : ms}</span>${f ? `<span class="star ${FAVS.has(n) ? "on" : ""}" data-fav="${n}" title="В быструю смену">${FAVS.has(n) ? "★" : "☆"}</span>` : ""}</div>`).join("");
  };
  const pickServer = (n) => {
    currentServer = n;
    const s = SERVERS.find((x) => x[1] === n);
    renderServers();
    bind("nowname", n === "Авто" ? "Самый быстрый — Нидерланды" : n);
    bind("nowflag", flag(s[0] || "nl", 36, 24));
    bind("nowsub", n === "Авто" ? "Подписка 2 · выбирается сам" : "Подписка 2 · выбран вручную");
    bind("nowping", n === "Авто" ? "работает · 142 мс" : `работает · ${s[2]} мс`);
    bind("server", n === "Авто" ? "Основной" : n);
    bind("exit", n === "Авто" ? "Нидерланды" : n);
    bind("trayflag", flag(s[0] || "nl", 16, 11));
    if ($("#subs")) renderSubs();
    toast(n === "Авто" ? "Сервер выбирается сам — самый быстрый" : `Переключаюсь на «${n}»`);
  };
  renderServers();

  const SUBS = [
    { name: "Подписка 2", used: true, gb: "569 из 1050 ГБ", pct: 54, till: "до 28.04.2027", msg: "Продлите до 28.04 — скидка 20% в боте поставщика.", open: true,
      list: [["nl", "Нидерланды · Амстердам", 142], ["ee", "Эстония · Таллин", 112], ["fi", "Финляндия · Хельсинки", 288], ["de", "Германия · Франкфурт", 264], ["pl", "Польша · Варшава", 237], ["se", "Швеция · Стокгольм", 207], ["fr", "Франция · Париж", 191], ["us", "США · Нью-Йорк", 415], ["tr", "Турция · Стамбул", 0]], more: 26 },
    { name: "Мой VPN", gb: "без ограничений", pct: 0, till: "до 03.01.2027", open: false,
      list: [["de", "Германия", 98], ["nl", "Нидерланды", 104], ["ch", "Швейцария", 195], ["it", "Италия", 0]], more: 8 },
    { name: "Отдельные ключи", keys: true, gb: "добавлены вручную", pct: 0, till: "", open: false, list: [["de", "Германия · мой ключ", 88], ["nl", "Нидерланды · ключ друга", 131]], more: 0 },
    { name: "Старая подписка", gb: "закончилась 01.11.2026", pct: 100, till: "", expired: true, open: false, list: [], more: 0 },
  ];
  const svRow = ([f, n, ms], si) => {
    const cur = n.split(" · ")[0] === currentServer;
    return `<div class="sv">${flag(f, 24, 16)}<span style="flex:1;color:var(--text)">${n}</span><span class="ms ${!ms ? "dead" : ms > 250 ? "slow" : ""}">${ms ? ms + " мс" : "не отвечает"}</span>
      <span style="width:100px;text-align:right">${cur ? '<span class="pill ok">идёт сейчас</span>' : ms ? `<span class="btn sm" data-sv="${n.split(" · ")[0]}">Выбрать</span>` : ""}</span>
      <span class="star ${FAVS.has(n.split(" · ")[0]) ? "on" : ""}" data-fav="${n.split(" · ")[0]}" title="В быструю смену">${FAVS.has(n.split(" · ")[0]) ? "★" : "☆"}</span></div>`;
  };
  let subQ = "";
  const renderSubs = () => ($("#subs").innerHTML = SUBS.map((x) => ({ ...x, list: x.list.filter(([, n]) => !subQ || n.toLowerCase().includes(subQ)), open: x.open || (subQ && x.list.some(([, n]) => n.toLowerCase().includes(subQ))) })).map((x, i) => `<div class="subx ${x.open ? "" : "closed"}">
      <div class="subh" data-subfold="${i}">${icon("ArrowDownSLine", "s16 fold-ch")}
        <div style="flex:1">
          <div style="display:flex;align-items:center;gap:10px;font-size:16px">${x.name}${x.used ? ' <span class="pill acc">используется</span>' : ""}${x.expired ? ' <span class="pill bad">закончилась</span>' : ""}</div>
          ${x.pct && !x.expired ? `<div class="prog" style="margin:10px 0 6px;width:360px"><i style="width:${x.pct}%"></i></div>` : '<div style="height:8px"></div>'}
          <div class="note" ${i ? "" : 'data-bind="subnote"'}>${x.gb}${x.till ? " · действует " + x.till : ""}${x.list.length ? ` · ${x.list.length + x.more} серверов` : ""}</div>
        </div>
        ${x.expired ? '<span class="btn sm" data-toast="Открываю страницу продления">Продлить</span>' : x.keys ? "" : '<span class="btn sm" data-run="subupd">Обновить</span>'}<span class="hov" data-menu="${x.keys ? "keys" : "sub"}" style="color:var(--faint);display:flex">${icon("MoreLine")}</span>
      </div>
      ${x.list.length ? `<div class="subl">${x.msg ? `<div class="msg" style="margin:8px 0 6px"><b style="color:var(--text);font-weight:500">Сообщение от поставщика:</b> ${x.msg}</div>` : ""}${x.list.map((r) => svRow(r, i)).join("")}
        ${x.more && !subQ ? `<div class="note" style="padding-top:10px"><span class="link" style="font-size:13px" data-submore="${i}">Ещё ${x.more} серверов</span></div>` : ""}</div>` : ""}
    </div>`).join(""));
  renderSubs();
  const POOLS = [{ name: "gemini", note: "для Gemini", on: true, open: false, list: [["pl", "Польша", 237], ["ch", "Швейцария", 195], ["se", "Швеция", 207], ["de", "Германия", 264], ["fi", "Финляндия", 288], ["nl", "Нидерланды", 142]] },
    { name: "игры", note: "для Roblox и Steam", on: false, open: false, list: [["de", "Германия", 98], ["nl", "Нидерланды", 104]] }];
  const renderPools = () => ($("#pools").innerHTML = POOLS.map((x, i) => `<div class="subx ${x.open ? "" : "closed"}">
      <div class="subh" data-poolfold="${i}">${icon("ArrowDownSLine", "s16 fold-ch")}<span style="font-size:15px">${x.name}</span><span class="note">${x.list.length} серверов · ${x.note}</span>
        <span style="margin-left:auto;display:flex;align-items:center;gap:10px"><span class="note">самый быстрый</span><span class="sw ${x.on ? "on" : ""}"></span><span class="hov" data-menu="pool" style="color:var(--faint);display:flex">${icon("MoreLine")}</span></span></div>
      <div class="subl">${x.list.map(([f, n, ms]) => `<div class="sv">${flag(f, 24, 16)}<span style="flex:1;color:var(--text)">${n}</span><span class="ms">${ms} мс</span><span class="link red" style="font-size:13px;width:90px;text-align:right" data-toast="Сервер убран из группы">убрать</span></div>`).join("")}</div>
    </div>`).join(""));
  renderPools();


  const PRESETS = [["Zephyron Adaptive", "Сам подбирает способ для YouTube и Discord.", "рекомендуем"], ["Zephyron Stable", "Строгий обход плюс сайты на Cloudflare."], ["Zephyron Strict", "Для провайдеров, которые режут строже обычного."]];
  const MORE = ["Universal V12 Lite", "Universal V12", "Universal V11 Lite", "Universal V11", "Default v1", "Default v2", "Default v3", "Default v4", "Default v5", "white sni", "shadow probes", "Ростелеком"];
  let preset = "Zephyron Stable";
  const presetRow = ([n, d, tag]) => `<div class="row" style="min-height:58px;gap:10px"><div><div style="color:var(--text);font-size:15px">${n} ${tag ? `<span class="pill acc">${tag}</span>` : ""}</div><div class="note">${d}</div></div>
    <span class="v">${n === preset ? '<span class="pill ok">выбран</span>' : `<span class="btn sm" data-preset="${n}">Выбрать</span>`}<span class="hov adv" data-menu="preset" style="color:var(--faint);display:flex">${icon("MoreLine", "s16")}</span></span></div>`;
  const renderPresets = () => {
    $("#presets").innerHTML = PRESETS.map(presetRow).join('<div class="sep"></div>');
    $("#presetsU").innerHTML = MORE.slice(0, 4).map((n) => presetRow([n, n.includes("Lite") ? "Облегчённый: меньше нагрузка, подходит слабым компьютерам." : "Полный набор: YouTube, Discord, игры и сайты на Cloudflare."])).join('<div class="sep"></div>');
    $("#presets2").innerHTML = MORE.slice(4).map((n) => presetRow([n, { "white sni": "Для провайдеров, что пропускают только «белые» сайты.", "shadow probes": "Если провайдер проверяет соединения повторно.", "Ростелеком": "Собран под сеть Ростелекома." }[n] || "Классический набор из сообщества."])).join('<div class="sep"></div>');
    $("#presetPick").innerHTML = [...PRESETS.map((p) => p[0]), ...MORE.slice(0, 4)].map((n) => `<div class="opt ${n === preset ? "on" : ""}" data-v="${n}" style="margin-bottom:6px"><b style="margin:0">${n}</b></div>`).join("");
  };
  const pickPreset = (n) => {
    preset = n;
    renderPresets();
    bind("preset", n);
    bind("presetnote", (PRESETS.find((p) => p[0] === n) || [0, "Набор рецептов из каталога."])[1] + " Включается при запуске обхода.");
    offerRestart(`Пресет «${n}» включится после перезапуска обхода`);
  };
  renderPresets();
  drawFlow(true);

  // ---------- Маршруты ----------
  const ROUTES = [
    ["L", "discord.com", "Discord", "десинк", [["Сайт и приложение", "12 доменов"], ["Голосовые серверы", "8 доменов"], ["Голос по адресам", "6 сетей"], ["Обновления", "2 домена"], ["Картинки", "3 домена"], ["Вложения", "2 домена"], ["Стримы", "4 домена"], ["Vencord", "1 домен"]]],
    ["L", "youtube.com", "YouTube", "десинк", [["Видео", "1 домен"], ["Сайт", "23 домена"], ["Превью", "1 домен"], ["Видео по адресам", "12 сетей"]], true],
    ["L", "telegram.org", "Telegram", "VPN", [["Сайт и веб-версия", "6 доменов"], ["Серверы", "4 сети"]]],
    ["L", "instagram.com", "Instagram", "десинк", [["Сайт", "4 домена"], ["Картинки и видео", "6 доменов"]]],
    ["R", "twitch.tv", "Twitch", "напрямую", [["Сайт", "5 доменов"], ["Видео", "3 домена"], ["Чат", "2 домена"]]],
    ["R", "roblox.com", "Roblox", "десинк", [["Сайт", "4 домена"], ["Игровые серверы", "9 сетей"], ["Голос", "2 домена"]]],
    ["R", "chatgpt.com", "ChatGPT", "VPN", [["Сайт", "5 доменов"], ["Приложение", "3 домена"]]],
    ["R", "gemini.google.com", "Gemini", "VPN · gemini", [["Сайт", "3 домена"], ["Ответы", "2 домена"], ["Файлы", "2 домена"]]],
    ["R", "steampowered.com", "Steam", "напрямую", [["Магазин", "6 доменов"], ["Загрузки", "4 домена"]]],
    ["R", "spotify.com", "Spotify", "десинк", [["Сайт", "5 доменов"], ["Музыка", "3 домена"]]],
    ["R", "minecraft.net", "Minecraft", "десинк", [["Вход и сайт", "6 доменов"], ["Моды и лаунчеры", "14 доменов"], ["Серверы", "3 сети"], ["Скины", "2 домена"], ["Обновления", "4 домена"]]],
  ];
  const count = (n) => `${n} ${n % 10 === 1 && n % 100 !== 11 ? "маршрут" : n % 10 >= 2 && n % 10 <= 4 && (n % 100 < 10 || n % 100 >= 20) ? "маршрута" : "маршрутов"}`;
  const renderRoutes = (q = "") => {
    const html = (side) => ROUTES.map((r, i) => [r, i]).filter(([r]) => r[0] === side && (!q || r[2].toLowerCase().includes(q) || r[4].some((s) => s[0].toLowerCase().includes(q))))
      .map(([[, host, name, path, subs, open], i]) => `<div class="card" data-r="${i}">
        <div class="svc hov ${open ? "open" : ""}" data-fold="${i}"><span class="tri">${open ? "▼" : "▶"}</span>${logo(host)}${name}<span class="sum">${count(subs.length)} ${path.startsWith("напрям") ? "напрямую" : "везде " + path}</span>
        <span class="path hov" data-path="${i}">${icon("ArrowDownSLine", "s16")}${path}</span><span class="more hov" data-menu="folder" data-i2="${i}">${icon("MoreLine")}</span></div>
        ${open ? '<div class="subs">' + subs.map(([n, s]) => `<div class="sub">${logo(host)}${n}<span class="sum">${s}</span>
          <span class="path hov" data-path="${i}" data-part="${n}">${icon("ArrowDownSLine", "s16")}${path}</span>
          <span class="tools adv"><span class="hov" data-list="${n}" title="Список">${icon("File3Line")}</span><span class="hov" data-open="preset" title="Рецепт">${icon("BrushLine")}</span><span class="hov" data-p-go="watch" title="Наблюдение">${icon("AutoGraph")}</span><span class="hov" data-menu="part">${icon("MoreLine")}</span></span></div>`).join("")
          + `</div><div class="addzone hov" data-open="addroute">добавить маршрут в эту папку</div>` : ""}
      </div>`).join("");
    $("#routesL").innerHTML = html("L");
    $("#routesR").innerHTML = html("R");
  };
  renderRoutes();
  let pathTarget = 0;

  // ---------- Проверка блокировок ----------
  let CHECKS = [["battle.net", "bad", "закрыт провайдером", "Провайдер не пускает к этому адресу. Поможет VPN.", "Открыть через VPN"],
    ["virustotal.com", "bad", "закрыт провайдером", "Провайдер режет по имени сайта. Поможет десинк.", "Починить"],
    ["seriesgraph.com", "warn", "обрывается", "Страница начинает грузиться и замирает.", "Починить"],
    ["netflix.com", "warn", "сайт отказывает", "Сайт сам не работает в вашей стране — связь в порядке. Поможет VPN.", "Открыть через VPN"]];
  const OKS = ["youtube.com", "discord.com", "instagram.com", "x.com", "chatgpt.com", "twitch.tv"];
  let checkFilter = "problems";
  const renderChecks = () => {
    const rows = checkFilter === "ok" ? OKS.map((s) => [s, "ok", "открывается", "Открывается через обход.", ""]) : CHECKS.filter((c) => checkFilter === "problems" || c[1] === checkFilter);
    bind("checktitle", checkFilter === "ok" ? "Что открывается" : "Что не открывается");
    const det = (k) => (k === "ok" ? "TCP ✓ · TLS ✓ · QUIC ✓" : k === "bad" ? "TCP ✓ · TLS ✗ · QUIC ✗" : "TCP ✓ · TLS ✓ · данные ✗");
    $("#checks").innerHTML = rows.length ? rows.map(([s, k, t, d, a], i) => `${i ? '<div class="sep"></div>' : ""}<div class="row" style="min-height:58px;gap:14px">
      <div style="width:220px;color:var(--text);font-size:15px">${site(s)}</div><span class="pill ${k}">${t}</span>
      <span class="note" style="flex:1">${d}</span><span class="adv mono note" style="width:190px">${det(k)}</span>${a ? `<span class="btn sm" data-fix="${s}">${a}</span>` : ""}</div>`).join("") : '<div class="note" style="padding:14px 0">Здесь пусто — всё открывается.</div>';
    $("#checkPills").children[1].textContent = `закрыто · ${CHECKS.filter((c) => c[1] === "bad").length}`;
    $("#checkPills").children[2].textContent = `с оговорками · ${CHECKS.filter((c) => c[1] === "warn").length}`;
  };
  renderChecks();

  // ---------- Автоподбор маршрутов ----------
  const RP_ALL = [["discord.com", "десинк", "десинк", "same"], ["x.com", "десинк", "через VPN", "change"], ["chatgpt.com", "напрямую", "через VPN", "change"], ["twitch.tv", "напрямую", "десинк", "change"], ["netflix.com", "через VPN", "через VPN", "same"], ["battle.net", "десинк", "—", "fail"], ["youtube.com", "десинк", "десинк", "same"]];
  let rpRows = [], rpF = "Все";
  const renderRp = () => {
    const rows = rpRows.filter((r) => rpF === "Все" || (rpF === "Будет изменено" ? r[3] === "change" : r[3] === "fail"));
    $("#rpTable").innerHTML = `<tr><th>Сайт</th><th>Сейчас</th><th>Подобрано</th><th></th></tr>` + (rows.length ? rows.map(([s, a, b, k]) => `<tr><td>${site(s)}</td><td class="m">${a}</td><td>${b}</td><td style="text-align:right">${k === "change" ? '<span class="pill acc">изменится</span>' : k === "fail" ? '<span class="pill bad">не помогло</span>' : '<span class="pill">без изменений</span>'}</td></tr>`).join("") : '<tr><td colspan="4" class="m">Здесь появятся сайты по мере проверки.</td></tr>');
  };
  renderRp();

  // ---------- Hosts ----------
  // [сайт, IP, откуда, состояние]
  let HOSTS = [["chatgpt.com", "185.250.151.49", "z", "ok"], ["gemini.google.com", "185.250.151.49", "z", "ok"], ["spotify.com", "50.7.87.85", "z", "ok"], ["deepseek.com", "185.250.151.49", "z", "ok"],
    ["claude.ai", "185.250.151.49", "z", "ok"], ["modrinth.com", "104.19.143.108", "z", "ok"], ["discord.com", "162.159.135.232", "u", "warn"], ["mysite.local", "192.168.1.20", "u", "ok"], ["router.home", "192.168.1.1", "u", "ok"]];
  const HOSTS_MORE = [["grok.com", "185.250.151.49", "z", "ok"], ["perplexity.ai", "185.250.151.49", "z", "ok"], ["mistral.ai", "185.250.151.49", "z", "ok"], ["huggingface.co", "50.7.85.222", "z", "dead"]];
  let hostSrc = "", hostShowAll = false, hostQ = "";
  const HST = { ok: ["ok", "отвечает"], warn: ["warn", "мешает маршруту"], dead: ["bad", "не отвечает"], new: ["acc", "проверяется"] };
  const renderHosts = () => {
    const rows = (hostShowAll ? [...HOSTS, ...HOSTS_MORE] : HOSTS).filter((h) => (!hostSrc || h[2] === hostSrc) && (!hostQ || (h[0] + h[1]).includes(hostQ)));
    $("#hostsTable").innerHTML = `<tr><th style="width:30px"></th><th>Сайт</th><th>IP-адрес</th><th>Откуда</th><th>Состояние</th><th style="text-align:right">Вкл</th><th style="width:30px"></th></tr>` +
      rows.map(([s, ip, src, st]) => `<tr><td><i class="chk hchk" data-i="CheckboxBlankLine"></i></td><td>${site(s)}</td><td class="mono" style="color:var(--muted)">${ip}</td><td class="m">${src === "z" ? "Zephyron" : "вы"}</td>
        <td><span class="pill ${HST[st][0]}">${HST[st][1]}</span></td><td style="text-align:right"><span class="sw ${st === "warn" ? "" : "on"}" style="display:inline-block"></span></td>
        <td style="text-align:right"><span class="hov" data-menu="host" style="color:var(--faint);display:inline-flex">${icon("MoreLine", "s16")}</span></td></tr>`).join("");
  };
  renderHosts();

  // ---------- Наблюдение ----------
  const WATCH = [["Discord", "gateway.discord.gg", "acc", "десинк", "только что"], ["Chrome", "www.youtube.com", "acc", "десинк", "только что"], ["Telegram", "web.telegram.org", "", "прокси Telegram", "1 мин назад"],
    ["Chrome", "gemini.google.com", "ok", "через VPN", "2 мин назад"], ["Steam", "store.steampowered.com", "", "напрямую", "3 мин назад"], ["Chrome", "chatgpt.com", "ok", "через VPN", "4 мин назад"],
    ["Discord", "cdn.discordapp.com", "acc", "десинк", "5 мин назад"]];
  let watchRows = [...WATCH], watchF = "Все", watchQ = "";
  const renderWatch = () => {
    const f = { "Через VPN": "через VPN", "Десинк": "десинк", "Напрямую": "напрямую" }[watchF];
    const rows = watchRows.filter((r) => (!f || r[3] === f) && (!watchQ || (r[0] + r[1]).toLowerCase().includes(watchQ)));
    $("#watchTable").innerHTML = `<tr><th>Программа</th><th>Сайт</th><th>Куда идёт</th><th style="text-align:right">Когда</th></tr>` +
      (rows.length ? rows.map(([p, s, k, to, t]) => `<tr><td>${p}</td><td class="m">${site(s)}</td><td><span class="pill ${k}">${to}</span></td><td class="m" style="text-align:right">${t}</td><td style="text-align:right;width:30px"><span class="hov" data-menu="watch" style="color:var(--faint);display:inline-flex">${icon("MoreLine", "s16")}</span></td></tr>`).join("") : `<tr><td colspan="4" class="m">Соединений пока нет.</td></tr>`);
  };
  renderWatch();

  // ---------- DNS ----------
  // [название, значок, мс (0 — не отвечает), вид: "" | "ad" без рекламы | "fam" для семьи]
  const DNSROWS = [["Cloudflare", "one.one.one.one", 18], ["Google", "dns.google", 24], ["Quad9", "quad9.net", 46], ["AdGuard", "adguard-dns.io", 52, "ad"], ["Comss.one", "comss.one", 31, "ad"],
    ["Яндекс", "dns.yandex.ru", 12], ["ControlD", "controld.com", 58], ["NextDNS", "nextdns.io", 61, "ad"], ["DNS.SB", "dns.sb", 74], ["OpenDNS", "www.opendns.com", 66],
    ["Alibaba", "alidns.com", 140], ["DNSPod (Tencent)", "doh.pub", 0], ["Wikimedia DNS", "wikimedia-dns.org", 88], ["Digitale Gesellschaft", "digitale-gesellschaft.ch", 81], ["UncensoredDNS", "uncensoreddns.org", 79],
    ["Applied Privacy", "applied-privacy.net", 84], ["RESTENA", "restena.lu", 90], ["CIRA Canadian Shield", "cira.ca", 0], ["CleanBrowsing", "cleanbrowsing.org", 70, "fam"], ["Quad9 без фильтра", "quad9.net", 47],
    ["Cloudflare Security", "cloudflare.com", 19, "fam"], ["XBOX DNS", "xbox.com", 34], ["Zapret DNS", "zapret.dns", 29], ["AdGuard Семейный", "adguard-dns.io", 53, "fam"], ["ControlD без рекламы", "controld.com", 59, "ad"],
    ["MSK-IX", "msk-ix.ru", 9], ["НСДИ", "nsdi.ru", 0]];
  let dnsCurrent = "Cloudflare", dnsF = "Все", dnsAll = false;
  const renderDns = () => {
    const rows = DNSROWS.filter((d) => dnsF === "Все" || (dnsF === "Работают" ? d[2] : dnsF === "Без рекламы" ? d[3] === "ad" : d[3] === "fam"));
    $("#dnsTable").innerHTML = `<tr><th>Сервер</th><th>Состояние</th><th style="text-align:right">Отклик</th><th style="text-align:right;width:120px"></th></tr>` +
      (dnsAll ? rows : rows.slice(0, 10)).map(([n, h, ms, kind]) => `<tr><td><span class="site">${logo(h)}${n}</span>${kind ? ` <span class="pill" style="margin-left:6px">${kind === "ad" ? "без рекламы" : "для семьи"}</span>` : ""}</td>
        <td>${ms ? '<span class="pill ok">работает</span>' : '<span class="pill bad">не отвечает</span>'}</td><td class="m" style="text-align:right">${ms ? ms + " мс" : "—"}</td>
        <td style="text-align:right">${n === dnsCurrent ? '<span class="pill acc">используется</span>' : ms ? `<span class="link" data-dnsuse="${n}">Использовать</span>` : ""}</td></tr>`).join("");
    bind("dnscount", `${DNSROWS.length} · работают ${DNSROWS.filter((d) => d[2]).length}`);
  };
  renderDns();
  let DNSTUN = [["Cloudflare", "one.one.one.one", 21], ["Google", "dns.google", 27], ["Quad9", "quad9.net", 49]];
  const renderTun = () => ($("#dnsTun").innerHTML = DNSTUN.map(([n, h, ms]) => `<div class="row" style="min-height:40px;border-bottom:1px solid var(--line)"><span class="site" style="color:var(--text)">${logo(h)}${n}</span><span class="v"><span class="note">${ms} мс</span><span class="link red" style="font-size:13px;margin-left:12px" data-tundel="${n}">удалить</span></span></div>`).join("") || '<div class="note">Пусто — программа выберет сама.</div>');
  renderTun();
  const DNSCRYPT = [["Cloudflare", "cloudflare.com", 22, "DNSCrypt"], ["Quad9", "quad9.net", 49, "DNSCrypt"], ["AdGuard", "adguard-dns.io", 55, "DNSCrypt"], ["Cloudflare через посредника", "cloudflare.com", 64, "ODoH"]];
  const renderCrypt = () => ($("#dnsCrypt").innerHTML = DNSCRYPT.map(([n, h, ms, k]) => `<div class="row" style="min-height:40px;border-bottom:1px solid var(--line)"><span class="site" style="color:var(--text)">${logo(h)}${n}</span><span class="pill" style="margin-left:10px">${k === "ODoH" ? "скрывает и от сервера" : "шифрованный"}</span><span class="v"><span class="note">${ms} мс</span></span></div>`).join(""));
  renderCrypt();

  // ---------- Диагностика и журнал ----------
  const DIAG = [["Права администратора", "в порядке"], ["Обход и VPN", "работают"], ["Маршруты", "42 правила, без конфликтов"], ["Адреса сайтов (DNS)", "шифрованный DNS работает"],
    ["Браузеры", "ничего не мешает"], ["Прокси Telegram", "работает"], ["Другие VPN и обходы", "не найдены"]];
  $("#diagList").innerHTML = DIAG.map(([n, v]) => `<div class="row" style="min-height:34px"><span style="color:var(--ok);margin-right:10px">●</span><span style="color:var(--text)">${n}</span><span class="v" style="color:var(--muted)">${v}</span></div>`).join("");
  $("#comps").innerHTML = [["Обход без VPN", "работает · 16:50:03"], ["VPN-туннель", "работает · Эстония"], ["Прокси Telegram", "работает · мосты 20 из 20"], ["Шифрованный DNS", "работает · Cloudflare"], ["Перехват трафика", "работает"]].map(([n, v]) => `<div class="row" style="min-height:32px"><span style="color:var(--ok);margin-right:10px">●</span><span style="color:var(--text)">${n}</span><span class="v" style="color:var(--muted)">${v}</span></div>`).join("");
  const LOG = [["16:09", "Обход запущен", ""], ["16:09", "VPN подключён · Нидерланды", ""], ["16:10", "Мосты Telegram: работают 20 из 20", ""], ["16:12", "Сервер «Франция» не ответил — выбран «Нидерланды»", "warn"],
    ["15:53", "Записи hosts проверены — менять нечего", ""], ["15:51", "Замер: 85,9 Мбит/с", ""], ["15:40", "Discord: основной способ не сработал, включён запасной", "warn"], ["15:30", "Обновление подписки «Подписка 2»: 35 серверов", ""]];
  let logOnlyErr = false, logSrc = "Все";
  const SRC = (m) => (/VPN|Сервер|подписк/.test(m) ? "VPN" : /Обход|Discord|hosts/.test(m) ? "Обход" : "Программа");
  const renderLog = () => {
    $("#events").innerHTML = LOG.slice(0, 5).map(([t, m, k]) => `<div class="row" style="min-height:32px;gap:14px"><span style="color:var(--faint);width:40px">${t}</span><span style="color:${k ? "var(--warn)" : "var(--text)"}">${m}</span></div>`).join("");
    $("#logList").innerHTML = LOG.filter((l) => (!logOnlyErr || l[2]) && (logSrc === "Все" || SRC(l[1]) === logSrc)).map(([t, m, k]) => `<div class="row" style="min-height:36px;gap:14px;border-bottom:1px solid var(--line)"><span style="color:var(--faint);width:40px">${t}</span><span style="color:${k ? "var(--warn)" : "var(--text)"}">${m}</span></div>`).join("");
  };
  renderLog();
  const WHERE = { "discord.com": "через десинк · пресет Stable", "youtube.com": "через десинк · пресет Stable", "gemini.google.com": "через VPN · группа gemini", "chatgpt.com": "через VPN · Нидерланды", "web.telegram.org": "через прокси Telegram", "store.steampowered.com": "напрямую" };

  // ---------- Оформление ----------
  const THEMES = [["Сигнал", "#171717", "#3d91ff"], ["Светлая", "#f3f4f7", "#2f7cf0"], ["Зефирная", "#1a1418", "#ff8fb6"], ["Графитовая", "#1b1b1d", "#d0d0d0"], ["Небесная", "#0f1720", "#5fb4ff"],
    ["Лавандовая", "#17131f", "#b48cff"], ["Морская", "#0c1a1a", "#3fd0b8"], ["Карамельная", "#1c150e", "#f0a24a"], ["Розовая", "#1f1116", "#ff5f8f"], ["Аврора", "#10121d", "#7c6cff"]];
  let theme = "Сигнал";
  const tile = ([n, bg, ac], small) => `<div class="hov" data-theme="${n}" style="text-align:center"><div style="height:${small ? 60 : 70}px;border-radius:10px;background:${bg};border:${n === theme ? "2px solid var(--accent)" : "1px solid var(--line)"};padding:12px;display:flex;flex-direction:column;gap:6px">
      <span style="height:8px;width:60%;border-radius:4px;background:${ac}"></span><span style="height:6px;width:80%;border-radius:3px;background:rgba(128,128,128,.35)"></span></div>
      <div style="font-size:12px;margin-top:6px;color:${n === theme ? "var(--text)" : "var(--muted)"}">${n}</div></div>`;
  const renderThemes = () => ($("#themes").innerHTML = THEMES.map((t) => tile(t)).join(""));
  renderThemes();
  // Предпросмотр: всё, что меняется слева, сразу видно справа
  // ---------- Оформление: всё меняется сначала в предпросмотре, в окно — по «Применить» ----------
  const pv = () => $("#pv");
  const pvSet = (k, v) => pv().style.setProperty(k, v);
  const FONTS = { "как в теме": "", "Onest": '"Onest", sans-serif', "Segoe UI": '"Segoe UI", sans-serif', "Моноширинный": "Consolas, monospace" };
  const DIM = { "Как задумал автор": 0.1, "Чуть темнее": 0.06, "Значительно темнее": 0.03 };
  const LOOK = { theme: "Сигнал", bg: "#171717", acc: "#3d91ff", light: false, art: true, artUrl: "", dim: "Как задумал автор", blur: true, font: "как в теме", scale: "100%", anim: true, fx: "Авто", wide: false, trayBlur: true, trayA: 90, fit: "На всё окно", video: false, text: "", cardA: 2 };
  let APPLIED = { ...LOOK };
  const isLight = (t) => t[3] === "light" || t[0] === "Светлая";
  const FIT = (L) => ({ backgroundSize: L.fit === "Целиком" ? "contain" : L.fit === "Мозаикой" ? "240px" : "cover", backgroundRepeat: L.fit === "Мозаикой" ? "repeat" : "no-repeat", backgroundPosition: "center" });
  const blurPx = (L) => (!L.blur || L.fx === "Лёгкий" ? "0px" : L.fx === "Сбалансированный" ? "6px" : "12.5px");
  const pvPulse = () => { if (LOOK.anim && LOOK.fx !== "Лёгкий") { pv().classList.remove("anim"); void pv().offsetWidth; pv().classList.add("anim"); } };
  const syncLookControls = () => {
    const sw = (r, on) => $$(`[data-run="${r}"]`).forEach((n) => n.classList.toggle("on", on));
    sw("artsw", LOOK.art); sw("blursw", LOOK.blur); sw("animsw", LOOK.anim); sw("widesw", LOOK.wide); sw("trayblur", LOOK.trayBlur);
    $$('[data-run-seg="dim"] span').forEach((x) => x.classList.toggle("on", x.textContent === LOOK.dim));
    $$('[data-run-seg="fit"] span').forEach((x) => x.classList.toggle("on", x.textContent === LOOK.fit));
    $$('[data-pick="fx"] [data-v]').forEach((o) => o.classList.toggle("on", o.dataset.v === LOOK.fx));
    bind("font", LOOK.font); bind("scale", LOOK.scale);
    $("#trayAlpha").value = LOOK.trayA; $("#trayAlphaV").textContent = LOOK.trayA + "%";
    bind("artname", LOOK.artUrl ? (LOOK.video ? "своё видео" : "своя картинка") : "картинка темы");
  };
  const drawPv = () => {
    const L = LOOK;
    pvSet("--pv-bg", L.bg); pvSet("--pv-acc", L.acc); pv().classList.toggle("light", L.light);
    pvSet("--pv-art", L.art ? DIM[L.dim] * (L.artUrl ? 3 : 2) : 0); $(".pv-art").style.filter = L.artUrl ? "none" : "";
    $(".pv-art").style.backgroundImage = L.artUrl && !L.video ? `url("${L.artUrl}")` : "";
    $(".pv-art").innerHTML = L.artUrl && L.video ? `<video src="${L.artUrl}" autoplay muted loop playsinline style="width:100%;height:100%;object-fit:cover"></video>` : "";
    Object.assign($(".pv-art").style, FIT(L));
    pvSet("--pv-text", L.text || (L.light ? "#1b1b1f" : "#fff"));
    $$(".pv-card").forEach((c) => (c.style.backgroundColor = `rgba(${L.light ? "0,0,0" : "255,255,255"},${L.cardA / 100})`));
    pvSet("--pv-blur", blurPx(L)); pvSet("--pv-font", FONTS[L.font] || "var(--font)"); pvSet("--pv-scale", parseInt(L.scale) / 100);
    $("#pvMain").classList.toggle("wide", L.wide);
    pvSet("--pv-tblur", L.trayBlur ? "12.5px" : "0px"); pvSet("--pv-tray", L.trayA / 100);
    bind("pvname", L.theme);
    theme = L.theme; renderThemes();
    $("#lookBar").style.display = JSON.stringify(L) !== JSON.stringify(APPLIED) ? "" : "none";
    $("#themeDel").style.display = THEMES.findIndex((t) => t[0] === L.theme) >= 10 ? "" : "none";
    syncLookControls();
  };
  const setLook = (k, v) => { LOOK[k] = v; drawPv(); pvPulse(); };
  const pickThemeDraft = (name) => { const t = THEMES.find((x) => x[0] === name) || THEMES[0]; Object.assign(LOOK, { theme: t[0], bg: t[1], acc: t[2], light: isLight(t) }); drawPv(); pvPulse(); };
  const applyLook = () => {
    const L = LOOK, st = $("#stage");
    document.documentElement.style.setProperty("--accent", L.acc);
    st.style.setProperty("--bg", L.bg); st.classList.toggle("light", L.light);
    const art = $(".art"); art.style.display = L.art ? "" : "none"; art.style.opacity = DIM[L.dim] * (L.artUrl ? 3 : 1); art.style.backgroundImage = L.artUrl && !L.video ? `url("${L.artUrl}")` : ""; art.style.filter = L.artUrl ? "none" : "";
    art.innerHTML = L.artUrl && L.video ? `<video src="${L.artUrl}" autoplay muted loop playsinline style="width:100%;height:100%;object-fit:cover"></video>` : "";
    if (L.artUrl) Object.assign(art.style, FIT(L)); else ["backgroundSize", "backgroundRepeat", "backgroundPosition"].forEach((k) => (art.style[k] = ""));
    if (L.text) st.style.setProperty("--text", L.text); else st.style.removeProperty("--text");
    st.style.setProperty("--glass", `rgba(${L.light ? "255,255,255" : "255,255,255"},${L.cardA / 100})`);
    st.classList.toggle("off-blur", blurPx(L) === "0px");
    st.style.fontFamily = FONTS[L.font];
    $$(".page").forEach((x) => (x.style.zoom = parseInt(L.scale) / 100));
    const still = !L.anim || L.fx === "Лёгкий"; st.classList.toggle("still", still);
    const fs = $("#flow svg"); if (fs) fs[still ? "pauseAnimations" : "unpauseAnimations"]();
    $("#p-main .body").style.width = L.wide ? "1490px" : "760px";
    st.style.setProperty("--tray-b", L.trayBlur ? "12.5px" : "0px"); st.style.setProperty("--tray-a", L.trayA / 100);
    APPLIED = { ...L };
  };
  $("#catalogBody").innerHTML = [["Неон", "#0b0b14", "#00e5ff", "@grandfather"], ["Сакура", "#1a1015", "#ff7aa8", "автор Sergey"], ["Мята", "#0e1714", "#5ee6a8", "каталог"], ["Песок", "#1a1712", "#e2b86b", "каталог"], ["Океан", "#08131c", "#3aa0ff", "каталог"], ["Полночь", "#0a0a0f", "#9a7bff", "каталог"]]
    .map(([n, bg, ac, by]) => `<div class="opt" style="margin:0"><div style="height:70px;border-radius:8px;background:${bg};margin-bottom:10px;padding:12px"><span style="display:block;height:8px;width:60%;border-radius:4px;background:${ac}"></span></div><b>${n}</b><span class="note">${by}</span><div style="margin-top:10px"><span class="btn sm" data-install="${n}|${bg}|${ac}">Установить</span></div></div>`).join("");

  // ---------- Настройки (референс) ----------
  const sec = (t, rows, closed) => `<div class="sset ${closed ? "closed" : ""}" style="margin-bottom:22px"><div class="st">${t}<i data-i="ArrowDownSLine" class="s16 fold-ch"></i></div><div class="sb">${rows}</div></div>`;
  const more2 = (t, rows, adv) => `<div class="more2 closed ${adv ? "adv" : ""}"><div class="st">${t}<i data-i="ArrowDownSLine" class="s16 fold-ch"></i></div><div class="sb">${rows}</div></div>`;
  const r = (label, right, adv) => `<div class="row srow ${adv ? "adv" : ""}" style="min-height:32px">${label}<span class="v">${right}</span></div>`;
  const box = (on) => `<i class="chk ${on ? "on" : ""}" data-i="${on ? "CheckboxLine" : "CheckboxBlankLine"}"></i>`;
  $("#settingsBody").innerHTML =
    sec("Интерфейс", `<div class="srow" style="padding:4px 0 2px"><div class="seg" data-run-seg="uimode"><span class="on">Простой</span><span>Продвинутый</span></div>
      <div class="note" style="margin-top:8px" data-bind="uinote">Видно только то, что нужно каждый день. Тонкие настройки — в продвинутом режиме.</div></div>`) +
    sec("Обновления", r("Проверять обновления при запуске", box(true)) + r("Ставить обновления автоматически", box(true))) +
    sec("Общие", r("Запускать Zephyron при старте системы", box(true)) + r("Вернуть заводские настройки", '<span class="link red" data-confirm="reset">Сбросить</span>') +
      r("Забыть маршруты", '<span class="link red" data-confirm="routes">Забыть</span>', 1) + r("Удалить рабочие файлы", '<span class="link red" data-confirm="files">Удалить</span>', 1) + r("Сбросить сетевые настройки Windows", '<span class="link red" data-confirm="net">Сбросить</span>', 1) + r("Записывать журнал работы", box(true), 1)) +
    sec("Первое знакомство", `<div class="row srow" style="align-items:flex-start"><span style="max-width:300px;line-height:1.4">Выбор темы, режима работы и подписки VPN. Ничего из настроенного не сбрасывает.</span><span class="v"><span class="link" data-open="welcome">Запустить</span></span></div>`) +
    sec("Антивирус", `<div class="row srow" style="align-items:flex-start"><span style="max-width:300px;line-height:1.4">Исключается только папка программы, защита остаётся включённой. Без этого Защитник может удалить файл обхода.</span><span class="v"><span class="link" data-toast="Папка программы добавлена в исключения Защитника">Исключить</span></span></div>`) +
    sec("Если что-то не работает", `<div class="row srow" style="align-items:flex-start"><span style="max-width:300px;line-height:1.4">Проверка найдёт, что мешает, а отчёт поможет разобраться автору.</span><span class="v" style="flex-direction:column;align-items:flex-end;gap:6px"><span class="link" data-p-go="diag">Диагностика</span><span class="link" data-open="bug">Нашли баг?</span></span></div>`) +
    sec("Каталоги", r("Папка программы", '<span class="link" data-toast="Открываю папку программы">Открыть</span>') + r("Настройки", '<span class="link" data-toast="Открываю папку config">Открыть</span>', 1) + r("Пресеты", '<span class="link" data-toast="Открываю папку presets">Открыть</span>', 1) + r("Отчёты", '<span class="link" data-toast="Открываю папку reports">Открыть</span>') + r("Журналы", '<span class="link" data-toast="Открываю папку logs">Открыть</span>', 1) + r("Сохранить копию настроек", '<span class="link" data-open="backup">Сохранить</span>') + r("Восстановить из копии", '<span class="link" data-toast="Выберите файл .zybackup и введите пароль">Выбрать</span>')) +
    sec("О программе", `<div class="srow" style="display:flex;align-items:center;gap:14px;margin:6px 0 10px"><img src="img/logo.png" style="width:44px;height:44px;border-radius:11px" alt=""><div style="flex:1"><div style="font-size:16px">Zephyron <span data-bind="ver">1.8.2</span></div><div class="note" data-bind="verstate">Есть новая версия 1.8.3</div></div><span class="link" data-open="update" data-bind="verbtn">Обновить</span></div>` +
      r("Проверить обновления", '<span class="link" data-run="vercheck">Проверить</span>') +
      more2("Ссылки", r("Исходный код", '<span class="link" data-toast="Открываю GitHub">GitHub</span>') + r("Написать об ошибке", '<span class="link" data-open="bug">Написать</span>') + r("Обсуждения", '<span class="link" data-toast="Открываю обсуждения на GitHub">Открыть</span>') + r("Канал в Telegram", '<span class="link" data-toast="Открываю канал в Telegram">Открыть</span>') + r("Поддержать", '<span class="link" data-open="donate">Поддержать</span>')) +
      more2("Что внутри", r("Обход без VPN", '<span style="color:var(--muted)">winws2</span>') + r("VPN-туннель", '<span style="color:var(--muted)">sing-box</span>') + r("Прокси Telegram", '<span style="color:var(--muted)">tg-ws-proxy</span>') + r("Шифрованный DNS", '<span style="color:var(--muted)">dnscrypt-proxy</span>') + r("Перехват трафика", '<span style="color:var(--muted)">WinDivert</span>') + r("Лицензии", '<span class="link" data-toast="Открываю список лицензий">Открыть</span>'), 1));
  const CONFIRMS = {
    reset: ["Вернуть заводские настройки?", "Подписки и маршруты останутся, остальное вернётся как после установки.", "Настройки сброшены"],
    routes: ["Забыть свои маршруты?", "Удалятся ваши правила и папки. Заводские маршруты останутся.", "Свои маршруты удалены"],
    files: ["Удалить рабочие файлы?", "Журналы, замеры и временные файлы. Обход перезапустится.", "Рабочие файлы удалены"],
    net: ["Сбросить сетевые настройки Windows?", "Поможет, если интернет пропал после другого VPN. Компьютер нужно будет перезагрузить.", "Сетевые настройки сброшены — перезагрузите компьютер"],
    sub: ["Удалить «Подписку 2»?", "Её серверы пропадут из списка. Ссылку можно добавить снова.", "Подписка удалена"],
    pool: ["Удалить группу «gemini»?", "Сайты из неё пойдут через общий сервер.", "Группа удалена"],
  };
  let confirmKey = "reset";

  // ---------- Окно обновления ----------
  const NOTES = {
    "1.8.3": ["Вышла версия 1.8.3", "У вас 1.8.2 · скачать 126 МБ · займёт около минуты", [["НОВОЕ", [["Программа занимает меньше памяти", "Окно больше не растёт со временем, в трее — около 25 МБ."], ["Discord сам меняет способ обхода", "Если основной способ не работает, включается запасной."]]], ["ИСПРАВЛЕНО", [["Прокси Telegram запускается сразу после установки", ""]]]]],
    "1.8.2": ["Версия 1.8.2 — стоит сейчас", "Вышла 23 ноября", [["НОВОЕ", [["Серверы больше не «не отвечают» из-за десинка", "Десинк не трогает соединения с серверами VPN."], ["Мосты Telegram находятся при любом DNS", ""]]]]],
    "1.8.1": ["Версия 1.8.1", "Вышла 23 ноября", [["НОВОЕ", [["Путь сразу для всего сервиса", "Одна кнопка ставит путь всем частям — у Discord их восемь."]]], ["ИСПРАВЛЕНО", [["Adaptive снова открывает YouTube", ""]]]]],
  };
  const renderNotes = (v) => {
    const [title, sub, blocks] = NOTES[v];
    $("#updNotes").innerHTML = `<div style="font-size:24px;font-weight:600">${title}</div><div class="note" style="margin:6px 0 20px">${sub}</div>` +
      blocks.map(([h, items]) => `<div class="link" style="font-size:12px;letter-spacing:.04em;margin:14px 0 8px">${h}</div>` + items.map(([b, n]) => `<div class="opt"><b>${b}</b>${n ? `<span class="note">${n}</span>` : ""}</div>`).join("")).join("");
  };
  renderNotes("1.8.3");

  // ---------- Первое знакомство (референс zeph_main1) ----------
  let wStep = 0;
  const WTITLES = ["Покажу тебе принцип работы", "Проверю блокировки твоего оператора", "Подберу пресет под тебя", "Вставлю твою VPN подписку", "Поставим тебе красивую тему", "Покажу важные настройки"];
  const wcard = (title, body) => `<div class="card" style="margin-bottom:20px"><div class="hd">${title}</div><div class="bd">${body}</div></div>`;
  const WSTEPS = [
    () => `<div style="display:flex;gap:10px;margin-bottom:20px"><input class="field" style="flex:1;height:44px" value="discord.com"><div class="seg"><span class="on">Быстрая</span><span>Полная</span></div><span class="btn primary" style="height:44px" data-run="wcheck">Проверить адрес</span></div>`
      + wcard("Проверка идёт через обход", '<div class="note" style="font-size:14px">Видно, как сайты открываются у тебя сейчас. Чтобы узнать, что закрывает провайдер без обхода, выключи обход и проверь снова.</div>')
      + wcard('Результат<span class="r" style="color:var(--accent);font-size:14px">открываются · 2</span>', `<table><tr><th>Сайт</th><th>Сеть</th><th>Итог</th></tr>
        <tr><td>discord.com</td><td class="m">Cloudflare</td><td style="color:var(--accent)">открывается</td></tr>
        <tr><td>www.youtube.com</td><td class="m">Google</td><td style="color:var(--accent)">открывается</td></tr>
        <tr><td>x.com</td><td class="m">Twitter</td><td style="color:var(--danger)">закрыт · поможет VPN</td></tr></table>`)
      + wcard("С прошлой проверки", '<div class="note" style="font-size:14px">16.11, 23:29 — без перемен: что открывалось, то и открывается.</div>'),
    () => wcard("Как это работает", `<div style="display:grid;grid-template-columns:repeat(3,1fr);gap:14px">
        <div class="opt" style="margin:0;padding:18px"><span style="color:var(--accent)">${icon("TestTubeLine")}</span><b style="margin-top:12px">Десинк</b><span class="note">Хитро меняет пакеты, и провайдер не узнаёт, куда ты идёшь. Без VPN и бесплатно — YouTube, Discord и большинство сайтов.</span></div>
        <div class="opt" style="margin:0;padding:18px"><span style="color:var(--accent)">${icon("ShieldKeyholeLine")}</span><b style="margin-top:12px">VPN</b><span class="note">Для сайтов, которые закрыты для России, — через сервер твоей подписки или бесплатный WARP.</span></div>
        <div class="opt" style="margin:0;padding:18px"><span style="color:var(--accent)">${icon("MindMap")}</span><b style="margin-top:12px">Маршруты</b><span class="note">Решают, что куда идёт. Всё уже настроено — менять ничего не нужно.</span></div></div>`)
      + wcard("Режим", `<div data-pick="wmode" style="display:grid;grid-template-columns:repeat(3,1fr);gap:14px">
        <div class="opt" data-v="Десинк" style="margin:0"><b>Десинк</b><span class="note">Только без VPN.</span></div>
        <div class="opt on" data-v="Гибрид" style="margin:0"><b>Гибрид <span class="pill acc">советую</span></b><span class="note">Десинк + VPN где нужно.</span></div>
        <div class="opt" data-v="Туннель" style="margin:0"><b>Туннель</b><span class="note">Всё через VPN.</span></div></div>`),
    () => wcard("Проверяю, что у тебя открывается", `<table><tr><th>Сайт</th><th>Итог</th></tr>${[["youtube.com", 1], ["discord.com", 1], ["instagram.com", 1], ["x.com", 0], ["chatgpt.com", 0], ["twitch.tv", 1]].map(([s, ok]) => `<tr><td>${s}</td><td style="color:${ok ? "var(--accent)" : "var(--danger)"}">${ok ? "открывается через десинк" : "закрыт — пойдёт через VPN"}</td></tr>`).join("")}</table>`)
      + wcard("Итог", '<div style="font-size:16px">4 сайта из 6 открываются без VPN. Остальные включу через VPN — сам.</div>'),
    () => wcard("Подбираю пресет", `<div style="font-size:18px">Лучше всего у тебя работает <span style="color:var(--accent)">Zephyron Adaptive</span></div>
        <div style="height:6px;border-radius:3px;background:var(--accent);margin:16px 0 10px"></div><div class="note">Проверил 3 пресета на YouTube, Discord и сайтах на Cloudflare.</div>`)
      + wcard("Можно выбрать другой", `<div data-pick="wpreset">${PRESETS.map(([n, d], i) => `<div class="opt ${i ? "" : "on"}" data-v="${n}"><b>${n}</b><span class="note">${d}</span></div>`).join("")}</div>`),
    () => wcard("Твоя VPN подписка", `<div class="note" style="font-size:14px;margin-bottom:12px">Ссылка из бота или сайта твоего VPN. Если подписки нет — пропусти: будет работать десинк и бесплатный WARP.</div>
        <input class="field" style="width:100%;height:44px" placeholder="https://… или vless://…"><div class="note" style="margin-top:12px">Ссылка остаётся только на этом компьютере.</div>`),
    () => wcard("Выбери тему", `<div style="display:grid;grid-template-columns:repeat(5,1fr);gap:10px">${THEMES.map((t) => tile(t, true)).join("")}</div>`),
    () => wcard("Сколько всего показывать", `<div data-pick="wui" style="display:grid;grid-template-columns:1fr 1fr;gap:14px">
        <div class="opt ${$("#stage").classList.contains("adv") ? "" : "on"}" data-v="Простой" style="margin:0"><b>Простой <span class="pill acc">советую</span></b><span class="note">Только главное: включить, выбрать сервер, проверить сайт. Всё остальное программа делает сама.</span></div>
        <div class="opt ${$("#stage").classList.contains("adv") ? "on" : ""}" data-v="Продвинутый" style="margin:0"><b>Продвинутый</b><span class="note">Плюс DNS, файл hosts, наблюдение за соединениями и тонкие настройки.</span></div></div>
        <div class="note" style="margin-top:12px">Поменять можно в любой момент — переключатель вверху окна.</div>`)
      + wcard("Важные настройки", `
        <div class="row" style="min-height:48px;color:var(--text);font-size:15px">Запускать вместе с Windows<span class="v"><span class="sw on"></span></span></div>
        <div class="row" style="min-height:48px;color:var(--text);font-size:15px">Прокси для Telegram<span class="v"><span class="sw on"></span></span></div>
        <div class="row" style="min-height:48px;color:var(--text);font-size:15px">Ставить обновления самому<span class="v"><span class="sw on"></span></span></div>
        <div class="row" style="min-height:48px;color:var(--text);font-size:15px">Добавить в исключения антивируса<span class="v"><span class="sw on"></span></span></div>`)
      + wcard("Готово", '<div style="font-size:16px">Обход включится сам. Если что-то не откроется — «Проверка блокировок» подскажет, что делать.</div>'),
  ];
  const renderWelcome = () => {
    $("#wHello").innerHTML = wStep === 0
      ? `<div style="font-size:56px;color:var(--accent);font-weight:500">Привет 👋</div><div style="font-size:24px;color:var(--muted);margin-top:8px;line-height:1.25">Давай настроим твоё устройство<br><span style="color:var(--faint)">(не переживай, я всё сделаю сам,<br>а ты просто посмотри)</span></div>`
      : `<div class="note" style="font-size:14px">Шаг ${wStep} из 6</div><div style="font-size:32px;font-weight:600;margin-top:6px;line-height:1.2">${WTITLES[wStep - 1]}</div>`;
    $("#wSteps").innerHTML = WTITLES.map((t, i) => `<li style="display:flex;gap:10px;color:${i + 1 === wStep ? "var(--text)" : i + 1 < wStep ? "var(--accent)" : "var(--muted)"}"><span style="width:20px">${i + 1 < wStep ? "✓" : i + 1 + "."}</span>${t}</li>`).join("");
    $("#wBody").innerHTML = WSTEPS[wStep]();
    $('[data-run="wnext"]').textContent = wStep === 0 ? "Приступим" : wStep === WSTEPS.length - 1 ? "Готово" : "Дальше";
    $('[data-run="wback"]').style.display = wStep ? "" : "none";
  };
  renderWelcome();

  // ---------- Меню ----------
  const MENUS = {
    sub: [["Страница подписки (продлить)", "toast:Открываю личный кабинет поставщика"], ["Проверить отклик", "toast:Отвечают 14 из 35 серверов"], ["Поднять наверх", "toast:Подписка теперь первая в списке"], ["Скопировать ссылку", "toast:Ссылка подписки скопирована"], ["Править…", "open:subedit"], ["Удалить", "confirm:sub", "red"]],
    keys: [["Проверить отклик", "toast:Отвечают оба ключа"], ["Стереть все ключи", "toast:Отдельные ключи удалены", "red"]],
    preset: [["Сделать копию…", "toast:Копия пресета создана — её можно править"], ["Задать другое имя…", "toast:Пресет переименован"], ["Показать файл", "toast:Открываю папку presets"]],
    watch: [["Почему так решено", "toast:gemini.google.com → через VPN: маршрут «Gemini», группа gemini"], ["Проверить сайт", "page:check"], ["Добавить маршрут…", "open:addroute"], ["Копировать имя", "toast:Имя скопировано"], ["Показать только эту программу", "toast:Показаны соединения одной программы"]],
    pool: [["Изменить серверы", "open:pool"], ["Переименовать", "toast:Название изменено"], ["Удалить", "confirm:pool", "red"]],
    folder: [["Путь для всех частей", "path"], ["Проверить автоподбором", "open:routepick"], ["Добавить маршрут…", "open:addroute"], ["Задать другое имя…", "toast:Папка переименована"], ["Разобрать папку", "toast:Маршруты достал из папки"], ["Удалить папку", "toast:Папка удалена", "red"]],
    part: [["Переложить в новую папку…", "toast:Маршрут переложен в новую папку"], ["Достать из папки", "toast:Маршрут достал из папки"], ["Проверить, открывается ли", "page:check"], ["Удалить маршрут", "toast:Маршрут удалён", "red"]],
    font: [["как в теме", "set:font=как в теме"], ["Onest", "set:font=Onest"], ["Segoe UI", "set:font=Segoe UI"], ["Моноширинный", "set:font=Моноширинный"]],
    scale: [["90%", "set:scale=90%"], ["100%", "set:scale=100%"], ["110%", "set:scale=110%"], ["125%", "set:scale=125%"]],
    subfreq: [["раз в час", "set:subfreq=раз в час"], ["раз в день", "set:subfreq=раз в день"], ["вручную", "set:subfreq=вручную"]],
    catch: [["Лишь сайты", "set:catch=Лишь сайты"], ["Как в пресете", "set:catch=Как в пресете"], ["Всё", "set:catch=Всё"]],
    cfwait: [["3 секунды", "set:cfwait=3 секунды"], ["5 секунд", "set:cfwait=5 секунд"], ["10 секунд", "set:cfwait=10 секунд"]],
    warpc: [["ближайшая", "set:warpc=ближайшая"], ["Нидерланды", "set:warpc=Нидерланды"], ["Германия", "set:warpc=Германия"], ["Финляндия", "set:warpc=Финляндия"]],
    srv: [["Замерить этот сервер", "toast:Сервер отвечает: 142 мс"], ["Не выбирать автоматически", "toast:Автоподбор этот сервер больше не выберет"], ["Добавить в группу", "open:pool"]],
    trmode: [["Десинк — без VPN", "set:trmode=Десинк"], ["Туннель — всё через VPN", "set:trmode=Туннель"], ["Гибрид — по маршрутам", "set:trmode=Гибрид"]],
    host: [["Изменить адрес", "toast:Введите новый IP-адрес — сохранится сразу"], ["Проверить", "toast:Адрес отвечает: 64 мс"], ["Выключить", "toast:Запись выключена"], ["Удалить", "toast:Запись удалена", "red"]],
  };
  const menu = $("#menu");
  let menuCtx = null;
  const openMenu = (name, anchor) => {
    menuCtx = anchor;
    menu.innerHTML = MENUS[name].map(([l, a, c]) => `<div class="${c || ""}" data-act="${a}">${l}</div>`).join("");
    const st = $("#stage").getBoundingClientRect(), k = st.width / 1920, b = anchor.getBoundingClientRect();
    menu.style.left = Math.min((b.left - st.left) / k, 1920 - 240) + "px";
    menu.style.top = ((b.bottom - st.top) / k + 6) + "px";
    menu.classList.add("show");
  };
  const act = (a) => {
    const [kind, rest] = [a.split(":")[0], a.slice(a.indexOf(":") + 1)];
    if (kind === "toast") toast(rest);
    else if (kind === "open") openDialog(rest);
    else if (kind === "page") go(rest);
    else if (kind === "confirm") { confirmKey = rest; bind("cftitle", CONFIRMS[rest][0]); bind("cfnote", CONFIRMS[rest][1]); openDialog("confirm"); }
    else if (kind === "path") { pathTarget = +menuCtx.dataset.i2; bind("pathtitle", ROUTES[pathTarget][2] + " — все части"); openDialog("path"); }
    else if (kind === "set") { const [k, v] = rest.split("="); if (k === "font" || k === "scale") return setLook(k, v); bind(k, v); toast("Сохранено"); }
  };

  // ---------- Разделы и окна (адрес: #раздел или #раздел/окно) ----------
  const DEFAULT_PAGE = { update: "main", path: "routes", mode: "main", welcome: "main", addsub: "vpn", updating: "main", whatsnew: "main" };
  let page = "main";
  const show = () => {
    const [p, w] = location.hash.slice(1).split("/");
    const desk = p === "desk" || p === "tray";
    $("#desk").classList.toggle("show", desk);
    $("#restart").classList.toggle("show", p === "restart");
    if (desk) {
      $("#traym").classList.toggle("show", p === "tray");
      $("#trayOver").classList.remove("show");
      $("#tbApp").style.display = w === "min" ? "" : "none";
      $("#tbApp").classList.toggle("run", w === "min");
      $("#dhint").innerHTML = w === "min" ? "Окно Zephyron свёрнуто в панель задач.<br>Нажмите на значок Zephyron внизу." : "Zephyron свёрнут в трей — обход работает.<br>Нажмите на значок Zephyron справа внизу.";
      $("#wtoast").classList.toggle("show", p === "desk" && w !== "min");
      return;
    }
    if (p === "restart") return;
    const standalone = DEFAULT_PAGE[p] && !$("#p-" + p);
    page = standalone ? DEFAULT_PAGE[p] : p || "main";
    const win = standalone ? p : w;
    $$(".page").forEach((s) => s.classList.toggle("show", s.id === "p-" + page));
    $$(".nav a").forEach((a) => a.classList.toggle("active", a.dataset.p === page));
    $("#stage").dataset.page = page;
    $$(".scrim").forEach((s) => s.classList.toggle("show", s.id === "w-" + win));
    menu.classList.remove("show");
  };
  const go = (p) => (location.hash = p);
  const openDialog = (id) => (location.hash = page + "/" + id);
  const closeDialog = () => (location.hash = page);
  addEventListener("hashchange", show);

  // ---------- Действия по data-run ----------
  let powerOn = true;
  const busy = async (btn, text, ms) => { const old = btn.innerHTML; btn.innerHTML = `<span class="spin"></span> ${text}`; await wait(ms); btn.innerHTML = old; };
  const RUN = {
    power() {
      powerOn = !powerOn;
      $$(".power").forEach((p) => { p.classList.toggle("on", powerOn); p.querySelector("span").textContent = powerOn ? "Выключить обход" : "Включить обход"; });
      $("#trayPw").classList.toggle("on", powerOn);
      bind("traysub", powerOn ? "Гибрид · всё открывается" : "сайты идут как без программы");
      bind("traystate", powerOn ? "Обход работает" : "Обход выключен");
      bind("uptime", powerOn ? "Работает: 0:00:01" : "Выключен");
      ["vpn", "desync", "tg"].forEach((k) => $$(`[data-bind="${k}"]`).forEach((n) => { n.textContent = powerOn ? "Вкл" : "Выкл"; n.classList.toggle("on", powerOn); }));
      drawFlow(powerOn);
      toast(powerOn ? "Обход включён" : "Обход выключен — сайты идут как без программы");
    },
    pw(n) {
      n.classList.toggle("on");
      const on = n.classList.contains("on"), name = n.dataset.name;
      const key = { "VPN": "vpn", "Десинк": "desync", "TG Proxy": "tg" }[name];
      $$(`.nav [data-bind="${key}"]`).forEach((v) => { v.textContent = on ? "Вкл" : "Выкл"; v.classList.toggle("on", on); });
      toast(`${name} ${on ? "включён" : "выключен"}`);
    },
    async measure(n) {
      await busy(n, "Замеряю…", 1600);
      SERVERS.forEach((s) => { if (s[0]) s[2] = Math.max(90, Math.round(s[2] * (0.8 + Math.random() * 0.4))); });
      renderServers();
      toast("Замер готов: отвечают 14 из 29 серверов");
    },
    auto() { pickServer("Авто"); },
    async subupd(n) { await busy(n, "", 1000); bind("subnote", "569 из 1050 ГБ · действует до 28.04.2027 · 35 серверов · обновлена только что"); toast("Подписка обновлена: 35 серверов"); },
    morepresets(n) { const c = $("#morePresets"); const open = c.style.display === "none"; c.style.display = open ? "" : "none"; n.textContent = open ? "Скрыть другие пресеты" : "Другие пресеты — 12"; },
    pathapply() {
      const v = $('[data-pick="path"] .opt.on').dataset.v;
      ROUTES[pathTarget][3] = v === "как задумано" ? "десинк" : v;
      renderRoutes($("#routeSearch").value.toLowerCase());
      closeDialog();
      offerRestart(`«${ROUTES[pathTarget][2]}»: путь «${v}» включится после перезапуска обхода`);
    },
    tgsw(n) { const on = n.classList.contains("on"); bind("tgstate", on ? "работает" : "выключен"); $$('.nav [data-bind="tg"]').forEach((v) => { v.textContent = on ? "Вкл" : "Выкл"; v.classList.toggle("on", on); }); toast(on ? "Прокси Telegram включён" : "Прокси Telegram выключен"); },
    async bridges(n) { await busy(n, "Проверяю…", 1500); bind("bridges", "20 из 20"); bind("bridgestime", "только что"); toast("Мосты проверены: работают 20 из 20"); },
    async check(n) { await busy(n, "Проверяю…", 2000); checkFilter = "problems"; renderChecks(); bind("checktime", "Проверено только что · через обход"); toast("Проверено 108 сайтов"); },
    cf(n) { checkFilter = checkFilter === n.dataset.k ? "problems" : n.dataset.k; renderChecks(); },
    warppaste() { const t = $("#warpText"), show = t.style.display === "none"; t.style.display = show ? "" : "none"; $("#warpTextBtn").style.display = show ? "" : "none"; },
    warpapply() { if (!$("#warpText").value.includes("PrivateKey")) return toast("Это не похоже на файл WARP — нужны строки PrivateKey и Endpoint"); useWarp("свой, вставлен текстом"); $("#warpText").value = ""; RUN.warppaste(); },
    warpreset() { bind("warpsrc", "встроенный"); $("#warpReset").style.display = "none"; toast("Снова встроенный WARP"); },
    updlater() { $("#updCard").style.display = "none"; toast("Напомню при следующем запуске"); },
    suphide() { $("#supCard").style.display = "none"; toast("Больше не покажу"); },
    skipver() { closeDialog(); $("#updCard").style.display = "none"; $("#updBtn").style.display = "none"; $("#newBadge").style.display = "none"; toast("Версию 1.8.3 пропускаю — предложу следующую"); },
    upretry() { closeDialog(); runUpdate(); },
    rlater() { $("#rbar").classList.remove("show"); },
    async rnow(n) { await busy(n, "Перезапускаю…", 900); $("#rbar").classList.remove("show"); toast("Обход перезапущен"); },
    wskip() { closeDialog(); wStep = 0; renderWelcome(); toast("Оставил настройки как есть. Пройти снова — в «Настройках»"); },
    subclip() { $("#subUrl").value = "https://sub.example.net/AbC123"; toast("Ссылка вставлена из буфера обмена"); },
    subadd() { const name = $("#subName").value.trim() || "Новая подписка"; SUBS.unshift({ name, gb: "обновляется…", pct: 0, till: "", open: true, list: [["nl", "Нидерланды", 120], ["de", "Германия", 140]], more: 22 }); renderSubs(); closeDialog(); $("#subName").value = ""; $("#subUrl").value = ""; },
    subsave() { closeDialog(); toast("Подписка сохранена"); },
    async rprun(n) {
      const one = $("#rpSite").value.trim(); rpRows = []; renderRp(); await busy(n, "Подбираю…", 300);
      const list = one ? [[one, "напрямую", "десинк", "change"]] : RP_ALL;
      for (let i = 0; i < list.length; i++) { $("#rpbar").style.width = ((i + 1) / list.length) * 100 + "%"; bind("rpnote", `Проверено ${i + 1} из ${list.length}`); rpRows.push(list[i]); renderRp(); await wait(160); }
      bind("rpnote", `Готово: изменится ${rpRows.filter((r) => r[3] === "change").length}, не помогло ${rpRows.filter((r) => r[3] === "fail").length}`);
    },
    rpundo() { rpRows = []; renderRp(); $("#rpbar").style.width = "0"; bind("rpnote", "Всё вернул как было."); },
    rpapply() { if (!rpRows.some((r) => r[3] === "change")) return toast("Сначала запустите автоподбор"); closeDialog(); offerRestart(`Записал ${rpRows.filter((r) => r[3] === "change").length} маршрута — включатся после перезапуска обхода`); },
    routesexport() { const txt = ROUTES.map((r) => `${r[2]}: ${r[3]}`).join("\n"); const a = document.createElement("a"); a.href = URL.createObjectURL(new Blob([txt], { type: "text/plain" })); a.download = "zephyron-routes.txt"; a.click(); toast("Маршруты выгружены в zephyron-routes.txt"); },
    tefix() { $("#teText").value = $("#teLight").classList.contains("on") ? "#1b1b1f" : "#ffffff"; $("#teCard").value = 4; LOOK.text = $("#teText").value; LOOK.cardA = 4; drawPv(); toast("Подобрал читаемые цвета"); },
    async hostscheck(n) { await busy(n, "Проверяю…", 1300); toast("Все 9 адресов отвечают — менять нечего"); },
    hostsall(n) { hostShowAll = !hostShowAll; renderHosts(); $("#hostsMore").textContent = hostShowAll ? "Показаны все записи." : "Ещё 89 записей."; n.textContent = hostShowAll ? "Свернуть" : "Показать все"; },
    hostadd() {
      if ($("#hostList").style.display !== "none") { const n = $("#hostList").value.split("\n").filter((l) => l.trim()).length; $("#hostList").value = ""; return toast(n ? `Добавлено записей: ${n}` : "Вставьте строки вида «IP имя»"); }
      const s = $("#hostNew").value.trim() || "example.com", ip = $("#hostIp").value.trim();
      HOSTS.push([s, ip || "подбирается…", "u", ip ? "ok" : "new"]); renderHosts(); $("#hostNew").value = ""; $("#hostIp").value = "";
      toast(ip ? `${s} → ${ip}: запись добавлена` : `${s}: подбираю рабочий адрес`);
    },
    hostauto(n) { toast(n.classList.contains("on") ? "Нерабочие адреса будут заменяться сами" : "Адреса больше не меняются сами — только вручную"); },
    hostsdel() { const rows = $$("#hostsTable tr").slice(1); const del = rows.map((r, i) => r.querySelector(".chk.on") ? i : -1).filter((i) => i >= 0); HOSTS = HOSTS.filter((_, i) => !del.includes(i)); renderHosts(); $("#hostsBulk").classList.remove("show"); toast(`Удалено записей: ${del.length}`); },
    hostson() { $$("#hostsTable tr").slice(1).forEach((r) => { if (r.querySelector(".chk.on")) r.querySelector(".sw").classList.add("on"); }); toast("Отмеченные записи включены"); },
    hostsoff() { $$("#hostsTable tr").slice(1).forEach((r) => { if (r.querySelector(".chk.on")) r.querySelector(".sw").classList.remove("on"); }); toast("Отмеченные записи выключены"); },
    suball(n) { const open = n.textContent === "Раскрыть все"; SUBS.forEach((x) => (x.open = open && x.list.length > 0)); renderSubs(); n.textContent = open ? "Свернуть все" : "Раскрыть все"; },
    async warpm(n) { await busy(n, "Замеряю…", 1000); bind("warpms", "44 мс"); toast("WARP отвечает: 44 мс"); },
    async dnscm(n) { await busy(n, "Замеряю…", 1000); toast("Самый быстрый шифрованный — Cloudflare, 22 мс"); },
    async router(n) { await busy(n, "Опрашиваю…", 1100); bind("routernote", "Роутер отвечает. Он пересылает запросы провайдеру — без шифрования. Лучше оставить «Шифрованный DNS»."); },
    async dnsadd(n) { await busy(n, "Проверяю…", 1100); toast("Сервер отвечает за 37 мс — добавлен в список"); },
    dnsall(n) { dnsAll = !dnsAll; renderDns(); n.textContent = dnsAll ? "Свернуть" : "Показать все 27"; },
    artpick() { $("#artFile").click(); },
    artclear() { LOOK.video = false; setLook("artUrl", ""); },
    animsw(n) { setLook("anim", n.classList.contains("on")); },
    widesw(n) { setLook("wide", n.classList.contains("on")); },
    trayblur(n) { setLook("trayBlur", n.classList.contains("on")); },
    themenew() { const n = "Моя тема " + (THEMES.length - 9); THEMES.push([n, LOOK.bg, LOOK.acc, LOOK.light ? "light" : ""]); pickThemeDraft(n); RUN.themeedit(); },
    themeedit() { const t = THEMES.find((x) => x[0] === LOOK.theme); if (THEMES.indexOf(t) < 10) return RUN.themenew(); $("#teName").value = t[0]; $("#teBg").value = t[1]; $("#teAc").value = t[2]; $("#teLight").classList.toggle("on", isLight(t)); openDialog("themeedit"); },
    themefile() { const t = { name: LOOK.theme, background: LOOK.bg, accent: LOOK.acc, light: LOOK.light }; const a = document.createElement("a"); a.href = URL.createObjectURL(new Blob([JSON.stringify(t, null, 2)], { type: "application/json" })); a.download = `${LOOK.theme}.json`; a.click(); toast(`Тема сохранена в файл «${LOOK.theme}.json»`); },
    lookapply() { applyLook(); drawPv(); toast("Оформление применено"); },
    lookreset() { Object.assign(LOOK, APPLIED); drawPv(); toast("Вернул как было"); },
    themedel() { const i = THEMES.findIndex((t) => t[0] === LOOK.theme); if (i < 10) return; THEMES.splice(i, 1); pickThemeDraft("Сигнал"); toast("Тема удалена"); },
    themesave() { const t = THEMES.find((x) => x[0] === LOOK.theme); const name = $("#teName").value.trim() || t[0]; t[0] = name; t[1] = $("#teBg").value; t[2] = $("#teAc").value; t[3] = $("#teLight").classList.contains("on") ? "light" : ""; pickThemeDraft(name); closeDialog(); toast(`Тема «${name}» готова — нажмите «Применить»`); },
    async vercheck(n) { await busy(n, "Проверяю…", 900); toast(ver === "1.8.3" ? "У вас последняя версия" : "Есть новая версия 1.8.3"); },
    upcancel() { upCancel = true; closeDialog(); toast("Обновление отменено — напомню позже"); },
    watchclear() { watchRows = []; renderWatch(); bind("wconn", "0"); bind("wsites", "0"); bind("wrules", "0"); toast("Список стёрт"); },
    watchsw(n) { const on = n.textContent === "Остановить"; n.textContent = on ? "Запустить" : "Остановить"; toast(on ? "Наблюдение остановлено" : "Наблюдение идёт — открывайте сайты"); if (!on) { watchRows = [...WATCH]; renderWatch(); bind("wconn", "43"); bind("wsites", "8"); bind("wrules", "4"); } },
    async dnscheck(n) { await busy(n, "", 1200); toast("Проверено 5 серверов: 4 работают, провайдер подменяет ответы"); },
    async diagrun(n) { await busy(n, "Проверяю…", 1500); bind("diagsum", "27 проверок, проблем нет · только что"); toast("Проблем не найдено"); },
    async report(n) { await busy(n, "Собираю…", 1500); toast("Отчёт сохранён: reports\\zephyron-report-20261125.zip"); },
    where() { const s = $("#whereSite").value.trim().toLowerCase(); bind("wheresite", s); bind("whereto", WHERE[s] || "через десинк · пресет Stable"); },
    alllog() { const seg = $('[data-run-seg="diagtab"]'); seg.children[0].classList.remove("on"); seg.children[1].classList.add("on"); SEG.diagtab("Журнал"); },
    artsw(n) { setLook("art", n.classList.contains("on")); },
    blursw(n) { setLook("blur", n.classList.contains("on")); },
    cfok() { closeDialog(); toast(CONFIRMS[confirmKey][2]); },
    doupdate() { runUpdate(); },
    wnext() { if (wStep < WSTEPS.length - 1) { wStep++; renderWelcome(); } else { closeDialog(); wStep = 0; renderWelcome(); toast("Готово — обход включён"); } },
    async wcheck(n) { await busy(n, "Проверяю…", 1200); toast("discord.com открывается через обход"); },
    wback() { if (wStep) { wStep--; renderWelcome(); } },
    "apply-ap"() { closeDialog(); pickPreset("Zephyron Adaptive"); },
  };

  // ---------- Переключатели-сегменты с действием ----------
  const setMode = (adv) => {
    $("#stage").classList.toggle("adv", adv);
    $$('[data-run-seg="uimode"]').forEach((g) => [...g.children].forEach((x, i) => x.classList.toggle("on", i === +adv)));
    $$('[data-pick="wui"] [data-v]').forEach((o) => o.classList.toggle("on", (o.dataset.v === "Продвинутый") === adv));
    layoutNav();
    if (!adv && $(".nav a.adv.active")) go("main");
    bind("uinote", adv ? "Видны все настройки, служебные папки и подробности для опытных." : "Видно только то, что нужно каждый день. Тонкие настройки — в продвинутом режиме.");
    try { localStorage.setItem("zeph-adv", adv ? "1" : ""); } catch {}
  };
  // Меню слева: пункты идут подряд, без дыр от скрытых; после TG Proxy — отступ, как в макете
  const layoutNav = () => { let top = 0; $$(".nav a").forEach((x) => { if (getComputedStyle(x).display === "none") return; x.style.top = top + "px"; top += x.dataset.p === "tg" ? 70 : 50; }); };
  const SEG = {
    checkscope(v) { const one = v === "Один сервис"; $("#checkSite").style.display = one ? "none" : ""; $("#checkSvc").style.display = one ? "" : "none"; },
    subkind(v) { const keys = v === "Ключи"; $("#subUrl").style.display = keys ? "none" : ""; $("#subKeys").style.display = keys ? "" : "none"; },
    killsw(v) { bind("killnote", v.startsWith("Не") ? "Сайты из «Через VPN» подождут, пока VPN вернётся — провайдер их не увидит." : "Сайты из «Через VPN» пойдут напрямую, пока VPN не вернётся. Закрытые для России не откроются."); },
    rpf(v) { rpF = v; renderRp(); },
    logsrc(v) { logSrc = v; renderLog(); },
    fit(v) { setLook("fit", v); },
    uimode(v) { setMode(v === "Продвинутый"); toast(v === "Продвинутый" ? "Продвинутый режим: видны все настройки" : "Простой режим: только главное"); },
    hostsrc(v) { hostSrc = v.startsWith("Zephyron") ? "z" : v.startsWith("Мои") ? "u" : ""; renderHosts(); },
    hostmode(v) { const list = v === "Список строк"; $("#hostOne").style.display = list ? "none" : ""; $("#hostList").style.display = list ? "" : "none"; },
    dnsvpn(v) { bind("dnsvpnnote", { "Авто": "Сайты, которые идут через VPN, программа сама спрашивает там, где ответ честнее.", "Напрямую": "Адреса узнаются с этого компьютера, даже для сайтов через VPN.", "Через VPN": "Адреса для сайтов через VPN узнаются на сервере VPN — провайдер их не видит." }[v]); },
    dnsf(v) { dnsF = v; renderDns(); },
    dim(v) { setLook("dim", v); },
    catch(v) { bind("catch", v); offerRestart(`Через десинк: ${v.toLowerCase()} — после перезапуска обхода`); },
    exitkind(v) { const warp = v.startsWith("WARP"); $$("#p-vpn .vsub").forEach((c) => (c.style.display = warp ? "none" : "")); $$("#p-vpn .vwarp").forEach((c) => (c.style.display = warp ? "" : "none")); if (warp) { bind("nowname", "Cloudflare WARP"); bind("nowsub", "бесплатно, без подписки"); bind("exitnote", "WARP — замена, если VPN нет: бесплатно, но сайты, закрытые для России, не откроет."); bind("nowping", "работает · 48 мс"); bind("nowflag", ""); } else { pickServer(currentServer); bind("exitnote", "Через выбранный путь идут только сайты из «Маршрутов»."); } },
    watchf(v) { watchF = v; renderWatch(); },
    diagtab(v) { $("#diagChecks").style.display = v === "Журнал" ? "none" : "flex"; $("#diagLog").style.display = v === "Журнал" ? "" : "none"; },
    logf(v) { logOnlyErr = v !== "Всё"; renderLog(); },
    rf(v) { toast(v === "Все" ? "Показаны все маршруты" : `Показаны маршруты: ${v.toLowerCase()}`); },
  };
  // ---------- Выбор одного из группы (data-pick) ----------
  const PICK = {
    wui(v) { setMode(v === "Продвинутый"); },
    dns(v) { $$('.nav [data-bind="dns"]').forEach((n) => (n.textContent = { "Авто": "Авто", "DNSCrypt": "Защищён", "Системный": "Windows", "Роутер": "Роутер" }[v])); bind("dnsnow", { "Авто": "автоматически · Cloudflare", "DNSCrypt": "DNSCrypt · Cloudflare", "Системный": "Windows · 192.168.1.1", "Роутер": "роутер · 192.168.1.1" }[v]); bind("dnsstate", v === "Системный" || v === "Роутер" ? "без защиты" : "защищено"); toast(`DNS: ${{ "Авто": "автоматически", "DNSCrypt": "шифрованный", "Системный": "как в Windows", "Роутер": "через роутер" }[v]}`); },
    fx(v) { setLook("fx", v); },
    mode(v) { bind("mode", v + " ›"); bind("trmode", v); closeDialog(); offerRestart(`Режим «${v}» включится после перезапуска обхода`); },
    server(v) { pickServer(v); closeDialog(); },
    preset(v) { pickPreset(v); closeDialog(); },
    ver(v) { renderNotes(v); },
  };

  // ---------- Один обработчик на всё ----------
  document.addEventListener("click", (e) => {
    const t = e.target;
    const m = t.closest("#menu div[data-act]");
    if (m) { menu.classList.remove("show"); act(m.dataset.act); return; }
    if (!t.closest("[data-menu]")) menu.classList.remove("show");

    const nav = t.closest(".nav a"); if (nav) return go(nav.dataset.p);
    const pg = t.closest("[data-p-go]"); if (pg) return go(pg.dataset.pGo);
    const mn = t.closest("[data-menu]"); if (mn) { e.stopPropagation(); return openMenu(mn.dataset.menu, mn); }
    const x = t.closest(".x"); if (x) return closeDialog();
    const fv = t.closest("[data-fav]");
    if (fv) { e.stopPropagation(); const n = fv.dataset.fav; if (FAVS.has(n)) FAVS.delete(n); else if (FAVS.size >= 8) return toast("В быстрой смене до 8 серверов"); else FAVS.add(n); renderServers(); renderSubs(); return toast(FAVS.has(n) ? `«${n}» — в быстрой смене` : `«${n}» убран из быстрой смены`); }
    const dm = t.closest("[data-demo]"); if (dm) { e.preventDefault(); $("#demo").classList.remove("open"); location.hash = "main/update"; return; }
    if (t.closest("#demo > b")) return $("#demo").classList.toggle("open");
    if (t.closest("#demo a")) $("#demo").classList.remove("open");
    const dk = t.closest("[data-desk]"); if (dk) { location.hash = dk.dataset.desk === "min" ? "desk/min" : dk.dataset.desk === "tray" && dk.classList.contains("link") ? "tray" : "desk"; return; }
    const tr = t.closest("[data-tray]");
    if (tr) {
      const a = tr.dataset.tray;
      if (a === "menu") { $("#wtoast").classList.remove("show"); return $("#traym").classList.toggle("show"); }
      if (a === "open") return go(page);
      if (a === "check") return go("check");
      if (a === "server") return (location.hash = "vpn");
      if (a === "restart") { $("#traym").classList.remove("show"); return toast("Обход перезапущен — соединения обновятся за пару секунд"); }
      if (a === "over") return $("#trayOver").classList.toggle("show");
      if (a === "quitkeep") { $("#traym").classList.remove("show"); $("#trayIcon").style.display = "none"; $("#dhint").innerHTML = "Zephyron закрыт, обход продолжает работать.<br>Откройте программу с рабочего стола."; return; }
      if (a === "quitall") { $("#traym").classList.remove("show"); $("#trayIcon").style.display = "none"; $("#dhint").innerHTML = "Zephyron закрыт, обход выключен.<br>Откройте программу с рабочего стола."; return; }
    }
    if (t.closest("#desk") && !t.closest("#traym")) { $("#traym").classList.remove("show"); if (t.closest(".dicon[data-dbl]")) { $("#trayIcon").style.display = ""; return go(page); } return; }
    const ch = t.closest(".card[data-c] > .hd"); if (ch && !t.closest(".hd .r")) return ch.parentElement.classList.toggle("closed");
    const ss = t.closest(".sset > .st, .more2 > .st"); if (ss) return ss.parentElement.classList.toggle("closed");
    const sf = t.closest("[data-subfold]"); if (sf && !t.closest(".btn, [data-menu]")) { const x2 = SUBS[+sf.dataset.subfold]; if (!x2.list.length) return toast("В этой подписке нет серверов — продлите её"); x2.open = !x2.open; return renderSubs(); }
    const pf = t.closest("[data-poolfold]"); if (pf && !t.closest(".sw, [data-menu]")) { POOLS[+pf.dataset.poolfold].open = !POOLS[+pf.dataset.poolfold].open; return renderPools(); }
    const sm = t.closest("[data-submore]"); if (sm) { sm.parentElement.innerHTML = '<span class="note">Показаны все серверы.</span>'; return toast("Остальные серверы подписки показаны"); }
    const svb = t.closest("[data-sv]"); if (svb) return pickServer(svb.dataset.sv);
    const td = t.closest("[data-tundel]"); if (td) { DNSTUN = DNSTUN.filter((d) => d[0] !== td.dataset.tundel); renderTun(); return toast("Сервер убран"); }
    const scrim = t.classList.contains("scrim") && t.id !== "w-welcome" ? t : null; if (scrim) return closeDialog();

    const sw = t.closest(".sw");
    if (sw) { sw.classList.toggle("on"); if (sw.dataset.run) RUN[sw.dataset.run](sw); else toast(sw.classList.contains("on") ? "Включено" : "Выключено"); return; }
    const chk = t.closest("svg.chk");
    if (chk) { chk.classList.toggle("on"); setIcon(chk, chk.classList.contains("on") ? "CheckboxLine" : "CheckboxBlankLine"); if (chk.classList.contains("hchk")) { const n = $$("#hostsTable .chk.on").length; $("#hostsBulk").classList.toggle("show", n > 0); bind("hostsel", n); } return; }
    const segItem = t.closest(".seg span");
    if (segItem) { [...segItem.parentElement.children].forEach((s) => s.classList.toggle("on", s === segItem)); const fn = segItem.parentElement.dataset.runSeg; if (fn) SEG[fn](segItem.textContent); return; }
    const pick = t.closest("[data-pick] [data-v]");
    if (pick) { const g = pick.closest("[data-pick]"); $$("[data-v]", g).forEach((o) => o.classList.toggle("on", o === pick)); const fn = PICK[g.dataset.pick]; if (fn) fn(pick.dataset.v); return; }
    const multi = t.closest(".multi .pill"); if (multi) return multi.classList.toggle("acc");

    const srv = t.closest(".srv"); if (srv) return pickServer(srv.dataset.s);
    const pr = t.closest("[data-preset]"); if (pr) return pickPreset(pr.dataset.preset);
    const fold = t.closest("[data-path]");
    if (fold) { pathTarget = +fold.dataset.path; bind("pathtitle", fold.dataset.part ? `${ROUTES[pathTarget][2]} — ${fold.dataset.part}` : `${ROUTES[pathTarget][2]} — все части`); return openDialog("path"); }
    const head = t.closest("[data-fold]"); if (head) { const rr = ROUTES[+head.dataset.fold]; rr[5] = !rr[5]; return renderRoutes($("#routeSearch").value.toLowerCase()); }
    const list = t.closest("[data-list]");
    if (list) { bind("listtitle", `Список: ${list.dataset.list}`); $("#listBody").innerHTML = ["discord.com", "discordapp.com", "discord.gg", "discordapp.net", "discord.media", "discordcdn.com"].map((d) => `<div style="display:flex;border-bottom:1px solid var(--line)">${d}<span class="link red" style="margin-left:auto;font-size:13px" data-toast="Имя убрано из маршрута">убрать</span></div>`).join(""); return openDialog("list"); }
    const fix = t.closest("[data-fix]"); if (fix) { const s = fix.dataset.fix; CHECKS = CHECKS.filter((c) => c[0] !== s); OKS.unshift(s); renderChecks(); return toast(`${s} добавлен в маршруты — теперь открывается`); }
    const th = t.closest("[data-theme]"); if (th) { const inLook = !!th.closest("#p-look"); pickThemeDraft(th.dataset.theme); if (!inLook) { applyLook(); renderWelcome(); return toast(`Тема «${theme}»`); } return; }
    const inst = t.closest("[data-install]"); if (inst) { const [n, bg, ac] = inst.dataset.install.split("|"); if (!THEMES.some((x) => x[0] === n)) THEMES.push([n, bg, ac]); pickThemeDraft(n); closeDialog(); return toast(`Тема «${n}» в предпросмотре — нажмите «Применить»`); }
    const cf = t.closest("[data-confirm]"); if (cf) return act("confirm:" + cf.dataset.confirm);
    const du = t.closest("[data-dnsuse]"); if (du) { dnsCurrent = du.dataset.dnsuse; renderDns(); bind("dnsnow", "DNSCrypt · " + dnsCurrent); return toast(`DNS-сервер: ${dnsCurrent}`); }

    const run = t.closest("[data-run]");
    if (run) { RUN[run.dataset.run](run); if (run.hasAttribute("data-close")) closeDialog(); return; }
    const open = t.closest("[data-open]"); if (open) return openDialog(open.dataset.open);
    const cl = t.closest("[data-close]"); if (cl) { closeDialog(); if (cl.dataset.toast) toast(cl.dataset.toast); return; }
    const ts = t.closest("[data-toast]"); if (ts) return toast(ts.dataset.toast);
  });

  // Поиск: маршруты, наблюдение, настройки
  $("#routeSearch").addEventListener("input", (e) => renderRoutes(e.target.value.toLowerCase()));
  $("#watchSearch").addEventListener("input", (e) => { watchQ = e.target.value.toLowerCase(); renderWatch(); });
  $("#setSearch").addEventListener("input", (e) => { const q = e.target.value.toLowerCase(); $$(".sset").forEach((s) => { const rows = $$(".srow", s); let any = false; rows.forEach((r) => { const m = !q || r.textContent.toLowerCase().includes(q); r.style.display = m ? "" : "none"; any ||= m; }); s.style.display = any ? "" : "none"; }); });
  $("#whereSite").addEventListener("keydown", (e) => e.key === "Enter" && RUN.where());

  $("#hostSearch").addEventListener("input", (e) => { hostQ = e.target.value.trim().toLowerCase(); renderHosts(); });
  $("#subFile").addEventListener("change", (e) => { const f = e.target.files[0]; e.target.value = ""; if (f) { $("#subName").value = f.name.replace(/\.[^.]+$/, ""); toast(f.type.startsWith("image/") ? "QR-код прочитан — ссылка вставлена" : "Ключи из файла прочитаны"); } });
  $("#routesFile").addEventListener("change", (e) => { const f = e.target.files[0]; e.target.value = ""; if (f) toast(`«${f.name}»: добавится 12 маршрутов, изменится 3 — подтвердите в окне`); });
  ["#teText", "#teCard"].forEach((id) => $(id).addEventListener("input", () => { LOOK.text = $("#teText").value; LOOK.cardA = +$("#teCard").value; drawPv(); }));
  $("#srvSearch").addEventListener("input", (e) => { srvQ = e.target.value.toLowerCase(); renderServers(); });
  $("#subSearch").addEventListener("input", (e) => { subQ = e.target.value.toLowerCase().trim(); renderSubs(); });
  const useWarp = (name) => { bind("warpsrc", name); $("#warpReset").style.display = ""; toast("Свой WARP подключён — проверяю"); };
  $("#warpFile").addEventListener("change", (e) => { const f = e.target.files[0]; if (f) useWarp("свой: " + f.name); e.target.value = ""; });
  $("#presetSearch").addEventListener("input", (e) => { const q = e.target.value.toLowerCase(); $$("#presets2 > .row").forEach((r) => (r.style.display = !q || r.textContent.toLowerCase().includes(q) ? "" : "none")); });
  $("#trayAlpha").addEventListener("input", (e) => setLook("trayA", +e.target.value));
  $("#artFile").addEventListener("change", (e) => { const f = e.target.files[0]; if (!f) return; if (!/^(image|video)\//.test(f.type)) return toast("Нужна картинка (PNG, JPG, GIF) или видео MP4"); LOOK.art = true; LOOK.video = f.type.startsWith("video/"); setLook("artUrl", URL.createObjectURL(f)); e.target.value = ""; });
  $("#themeFile").addEventListener("change", async (e) => { const f = e.target.files[0]; e.target.value = ""; if (!f) return; try { const t = JSON.parse(await f.text()); if (!/^#[0-9a-f]{6}$/i.test(t.background) || !/^#[0-9a-f]{6}$/i.test(t.accent)) throw 0; const n = String(t.name || "Тема из файла").slice(0, 40); if (!THEMES.some((x) => x[0] === n)) THEMES.push([n, t.background, t.accent, t.light ? "light" : ""]); pickThemeDraft(n); toast(`Тема «${n}» в предпросмотре`); } catch { toast("Это не файл темы Zephyron"); } });
  ["#teBg", "#teAc"].forEach((id) => $(id).addEventListener("input", () => { LOOK.bg = $("#teBg").value; LOOK.acc = $("#teAc").value; drawPv(); }));
  $("#teLight").addEventListener("click", () => setTimeout(() => { LOOK.light = $("#teLight").classList.contains("on"); drawPv(); }));

  // ---------- Обновление целиком: скачивание → проверка → установка → перезапуск → «что нового» ----------
  let ver = "1.8.2", upCancel = false;
  const upStep = (k) => $$("#upsteps [data-s]").forEach((d) => { const i = +d.dataset.s; d.style.color = i < k ? "var(--accent)" : i === k ? "var(--text)" : "var(--faint)"; d.textContent = (i < k ? "✓ " : i === k ? "● " : "○ ") + d.textContent.slice(2); });
  const runUpdate = async () => {
    upCancel = false; openDialog("updating"); upStep(0); bind("uptitle", "Скачиваю версию 1.8.3");
    for (let p = 0; p <= 126; p += 6) { if (upCancel) return; $("#upbar").style.width = (p / 126) * 100 + "%"; bind("upnote", `${p} из 126 МБ · 12 МБ/с`); bind("upleft", `осталось ${Math.max(0, Math.round((126 - p) / 12))} с`); await wait(90); }
    upStep(1); bind("uptitle", "Проверяю файл"); bind("upleft", ""); await wait(700); if (upCancel) return;
    upStep(2); bind("uptitle", "Ставлю новую версию"); await wait(900); if (upCancel) return;
    upStep(3); bind("uptitle", "Перезапускаю Zephyron"); await wait(500); if (upCancel) return;
    location.hash = "restart"; await wait(1600);
    ver = "1.8.3"; bind("ver", "1.8.3"); bind("verstate", "Последняя версия"); bind("verbtn", "Что нового"); $("#updBtn").style.display = "none"; $("#newBadge").style.display = "none"; $("#updCard").style.display = "none";
    location.hash = "main/whatsnew";
  };
  // Свернуть/развернуть у карточек: стрелка в заголовке
  $$(".card[data-c] > .hd").forEach((h) => h.insertAdjacentHTML("afterbegin", icon("ArrowDownSLine", "s16 fold-ch")));
  drawPv(); applyLook();

  // Подбор под сеть: идёт сам, пока окно открыто
  addEventListener("hashchange", async () => {
    if (!location.hash.endsWith("/autopick")) return;
    const bar = $("#apbar"); bar.style.width = "0"; $("#apApply").style.display = "none";
    bind("aptitle", "Проверяю пресеты на YouTube, Discord и сайтах на Cloudflare"); bind("apnote", "Займёт около двух минут. Обход ненадолго перезапустится.");
    for (let p = 0; p <= 100; p += 5) { if (!location.hash.endsWith("/autopick")) return; bar.style.width = p + "%"; await wait(110); }
    bind("aptitle", "Лучше всего у вас работает Zephyron Adaptive"); bind("apnote", "Открылись YouTube, Discord и 31 из 32 сайтов на Cloudflare.");
    $("#apApply").style.display = "";
  });

  // Столбики
  $$(".bars").forEach((b) => (b.innerHTML = Array.from({ length: +b.dataset.bars }, (_, i) => `<i style="height:${35 + ((i * 37) % 60)}%"></i>`).join("")));

  if (location.search.includes("shot")) document.body.classList.add("shot");
  let advStart = location.search.includes("adv");
  try { advStart ||= !location.search.includes("shot") && localStorage.getItem("zeph-adv") === "1"; } catch {}
  setMode(advStart);
  paint();
  show();

  // Окно 1920×1080 вписывается в экран
  const fit = () => {
    const k = Math.min(innerWidth / 1920, innerHeight / 1080), st = $("#stage");
    st.style.transform = `scale(${k})`;
    st.style.left = (innerWidth - 1920 * k) / 2 + "px";
    st.style.top = (innerHeight - 1080 * k) / 2 + "px";
  };
  addEventListener("resize", fit);
  fit();

  // Иконки в окнах, которые рисуются позже
  new MutationObserver(() => paint()).observe($("#stage"), { childList: true, subtree: true });
})();
