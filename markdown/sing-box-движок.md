← Оглавление
🧱 Движок sing-box: выбор и особенности
Проверено на sing-box 1.13.19 (windows-amd64), лежит в tools/.
Один движок, не два
Первоначально предполагалась связка sing-box + Xray: подписка пользователя
показывала транспорт XHTTP, а его sing-box не поддерживает — это транспорт Xray.
Разбор реальной подписки показал, что вывод был поспешным:



































Протокол / транспортСерверовsing-boxXrayhysteria27данетtrojan / tcp / reality4дадаvless / tcp / reality3дадаvless / xhttp / reality4нетда
sing-box покрывает 14 серверов из 18, Xray — 11, потому что не умеет Hysteria2.
Поэтому движок один — sing-box, а четыре XHTTP-сервера просто недоступны.
Если они когда-нибудь понадобятся, Xray добавляется вторым процессом с
SOCKS-инбаундом, к которому sing-box подключается через socks-outbound;
такой конфиг тоже проверен и работает.
Особенности, на которые уходит время
UTF-8 без BOM. Go спотыкается о метку порядка байт: invalid character &#039;ï&#039; looking for beginning of value. Генератор обязан писать конфиг без BOM.
route.default_domain_resolver обязателен начиная с 1.12. Без него запуск
падает с требованием выставить ENABLE_DEPRECATED_MISSING_DOMAIN_RESOLVER.
DNS-сервер по имени требует резолвера. &quot;server&quot;: &quot;dns.google&quot; не пройдёт
без явного domain_resolver; проще указывать адресом.
Проверка без запуска и без прав администратора:
tools\sing-box-1.13.19-windows-amd64\sing-box.exe check -c config.json

Возвращает 0 при успехе. Это позволяет отлаживать генератор конфига полностью
локально, не поднимая TUN.
Проверенный скелет
Ниже то, что генератор должен собирать. Учётные данные подставные.
{
  &quot;log&quot;: { &quot;level&quot;: &quot;warn&quot; },
  &quot;dns&quot;: {
    &quot;servers&quot;: [
      { &quot;tag&quot;: &quot;remote&quot;, &quot;type&quot;: &quot;https&quot;, &quot;server&quot;: &quot;8.8.8.8&quot; },
      { &quot;tag&quot;: &quot;fake&quot;, &quot;type&quot;: &quot;fakeip&quot;, &quot;inet4_range&quot;: &quot;198.18.0.0/15&quot;, &quot;inet6_range&quot;: &quot;fc00::/18&quot; }
    ],
    &quot;rules&quot;: [{ &quot;query_type&quot;: [&quot;A&quot;, &quot;AAAA&quot;], &quot;server&quot;: &quot;fake&quot; }],
    &quot;independent_cache&quot;: true
  },
  &quot;inbounds&quot;: [
    {
      &quot;type&quot;: &quot;tun&quot;,
      &quot;tag&quot;: &quot;tun-in&quot;,
      &quot;address&quot;: [&quot;172.19.0.1/30&quot;],
      &quot;auto_route&quot;: true,
      &quot;strict_route&quot;: false,
      &quot;stack&quot;: &quot;gvisor&quot;
    }
  ],
  &quot;outbounds&quot;: [
    { &quot;type&quot;: &quot;direct&quot;, &quot;tag&quot;: &quot;direct&quot; },
    {
      &quot;type&quot;: &quot;hysteria2&quot;,
      &quot;tag&quot;: &quot;hy2&quot;,
      &quot;server&quot;: &quot;example.com&quot;,
      &quot;server_port&quot;: 4443,
      &quot;password&quot;: &quot;PLACEHOLDER&quot;,
      &quot;tls&quot;: { &quot;enabled&quot;: true, &quot;server_name&quot;: &quot;example.com&quot; }
    },
    {
      &quot;type&quot;: &quot;vless&quot;,
      &quot;tag&quot;: &quot;vl-reality&quot;,
      &quot;server&quot;: &quot;example.com&quot;,
      &quot;server_port&quot;: 443,
      &quot;uuid&quot;: &quot;PLACEHOLDER&quot;,
      &quot;flow&quot;: &quot;xtls-rprx-vision&quot;,
      &quot;tls&quot;: {
        &quot;enabled&quot;: true,
        &quot;server_name&quot;: &quot;example.com&quot;,
        &quot;utls&quot;: { &quot;enabled&quot;: true, &quot;fingerprint&quot;: &quot;chrome&quot; },
        &quot;reality&quot;: { &quot;enabled&quot;: true, &quot;public_key&quot;: &quot;PLACEHOLDER&quot;, &quot;short_id&quot;: &quot;PLACEHOLDER&quot; }
      }
    },
    { &quot;type&quot;: &quot;selector&quot;, &quot;tag&quot;: &quot;auto&quot;, &quot;outbounds&quot;: [&quot;hy2&quot;, &quot;vl-reality&quot;], &quot;default&quot;: &quot;hy2&quot; }
  ],
  &quot;route&quot;: {
    &quot;rules&quot;: [
      { &quot;action&quot;: &quot;sniff&quot; },
      { &quot;protocol&quot;: &quot;dns&quot;, &quot;action&quot;: &quot;hijack-dns&quot; },
      { &quot;ip_is_private&quot;: true, &quot;outbound&quot;: &quot;direct&quot; },
      { &quot;process_name&quot;: [&quot;steam.exe&quot;], &quot;outbound&quot;: &quot;direct&quot; },
      { &quot;domain_suffix&quot;: [&quot;rutracker.org&quot;], &quot;outbound&quot;: &quot;auto&quot; }
    ],
    &quot;final&quot;: &quot;direct&quot;,
    &quot;auto_detect_interface&quot;: true,
    &quot;default_domain_resolver&quot;: { &quot;server&quot;: &quot;remote&quot; }
  },
  &quot;experimental&quot;: {
    &quot;clash_api&quot;: { &quot;external_controller&quot;: &quot;127.0.0.1:9090&quot; }
  }
}
Соответствие правилам Zephyron: mode: proxy → outbound с тегом сервера или
auto; mode: direct и mode: desync → direct. Различие между последними
двумя появится, когда desync-трафик потребуется уводить мимо TUN целиком.
Формат ссылок в подписке
Тело подписки приходит в base64, внутри — по URI на строку. Наблюдённые формы:
hysteria2://&lt;пароль&gt;@&lt;хост&gt;:&lt;порт&gt;/?sni=&lt;имя&gt;#&lt;название&gt;
trojan://&lt;пароль&gt;@&lt;хост&gt;:&lt;порт&gt;?security=reality&amp;sni=&amp;fp=&amp;pbk=&amp;sid=&amp;type=tcp#&lt;название&gt;
vless://&lt;uuid&gt;@&lt;хост&gt;:&lt;порт&gt;?security=reality&amp;encryption=none&amp;flow=&amp;fp=&amp;pbk=&amp;sid=&amp;sni=&amp;type=tcp#&lt;название&gt;
vless://&lt;uuid&gt;@&lt;хост&gt;:&lt;порт&gt;?security=reality&amp;encryption=none&amp;type=xhttp&amp;mode=&amp;path=&amp;extra=&amp;fp=&amp;pbk=&amp;sid=&amp;sni=#&lt;название&gt;

Ловушка для парсера: у hysteria2 между портом и ? стоит /, так что порт
нельзя брать до первого ? — надо сперва отрезать путь.
Заголовки ответа несут данные для интерфейса: subscription-userinfo
(upload, download, total, expire — квота и срок), profile-title
(base64 с названием подписки), profile-update-interval.