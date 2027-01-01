(function(){var d=document.documentElement,t=null;try{t=localStorage.getItem("color-theme")}catch(e){}
if(!t)t="dark";d.dataset.colorTheme=t;var LIGHT={light:1,cream:1},set=function(s){
try{d.style.colorScheme=LIGHT[s]?"light":"dark"}catch(e){}};set(t);
document.addEventListener("themechange",function(){set(d.dataset.colorTheme)});
try{new MutationObserver(function(){set(d.dataset.colorTheme)}).observe(d,{attributes:true,attributeFilter:["data-color-theme"]})}catch(e){}})();
(function(){var t=!1,d=n=>{let e=new CustomEvent("readermodechange",{detail:{mode:n}});document.dispatchEvent(e)};document.addEventListener("nav",()=>{let n=()=>{t=!t;let e=t?"on":"off";document.documentElement.setAttribute("reader-mode",e),d(e)};for(let e of document.getElementsByClassName("readermode"))e.addEventListener("click",n),window.addCleanup(()=>e.removeEventListener("click",n));document.documentElement.setAttribute("reader-mode",t?"on":"off")})})();
