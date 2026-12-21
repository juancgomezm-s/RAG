"use strict";
// Muestra la identidad Windows verificada en servidor y sus roles. La UI no decide permisos: solo informa.
function identityStatusText(v){
 if(v?.enabled===false&&v.mode==="abierto-sin-identidad")return "Sin cuentas: acceso abierto por red";
 if(!v||v.enabled!==true)return "Sin identidad: modo local en este equipo";
 const roles=(v.grants??[]).map(g=>`${g.role==="Administrator"?"administrador":g.role==="Contributor"?"contribuidor":"lector"} en ${g.space==="*"?"todo":g.space}`);
 return `${v.name} · ${roles.length?roles.join(", "):"sin permisos"}`;
}
fetch("/api/identity",{cache:"no-store"}).then(r=>r.ok?r.json():null).then(v=>{const n=document.getElementById("identity-status");if(n)n.textContent=identityStatusText(v);}).catch(()=>{});
if(typeof module!=="undefined")module.exports={identityStatusText};
