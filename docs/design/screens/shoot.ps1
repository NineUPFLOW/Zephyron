# Снимки всех экранов прототипа в png\ (Edge без окна, 1920×1080).
param([string[]]$Only)
$d = $PSScriptRoot
$edge = @("C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe","C:\Program Files\Microsoft\Edge\Application\msedge.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
$all = "main","vpn","desync","routes","tg","check","hosts","watch","dns","diag","look","settings","update","path","tray","mode","welcome","addsub","main/server","main/preset","vpn/vpnparams","vpn/pool","desync/autopick","routes/filters","routes/addroute","routes/list","settings/confirm","main/donate","main/bug","look/catalog","look/themeedit","desk","desk/min","main/updating","restart","main/whatsnew","settings/backup","routes/routepick","routes/routeset","vpn/subedit","main/upfail"
New-Item -ItemType Directory -Force "$d\png" | Out-Null
foreach ($k in ($(if ($Only) { $Only } else { $all }))) {
  $url = "file:///" + ($d -replace '\\','/') + "/index.html?shot#$k"
  & $edge --headless=new --disable-gpu --hide-scrollbars --window-size=1920,1080 --virtual-time-budget=3000 "--screenshot=$d\png\$($k -replace '/','-').png" $url 2>$null | Out-Null
}
