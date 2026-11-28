import { readFileSync } from "node:fs";
import crypto from "node:crypto";
const src = readFileSync("src/mesh.part.js","utf8");
const helpers = readFileSync("src/helpers.part.js","utf8");
// fake environment
const db = { groups: new Map(), nodes: new Map(), users: new Map() }; const kv = new Map(); const audits=[];
const sent = [];
function fakeWs(){ const L={}; const ws={ accept(){ setTimeout(()=>emit({action:"serverinfo"}),5); },
  addEventListener(t,f){(L[t]??=[]).push(f);}, close(){}, send(s){ const m=JSON.parse(s); sent.push(m); let r={responseid:m.responseid};
   if(m.action==="meshes") r={...r,action:"meshes",meshes:[{_id:"mesh//EXIST",name:"Servers"}]};
   else if(m.action==="createmesh") r={...r,action:"createmesh",result:"ok",meshid:"mesh//NEW"+m.meshname.length};
   else r={...r,action:m.action,result:"ok"};
   setTimeout(()=>emit(r),2);} };
  function emit(m){ for(const f of L.message||[]) f({data:JSON.stringify(m)}); } return ws; }
let lastUrl;
globalThis.fetch = async (u)=>{ lastUrl=u; return { status:101, webSocket: fakeWs() }; };
const one = async (env, sql, ...a) => {
  if (sql.includes("FROM mesh_groups")) { const v=db.groups.get(a[0]); return v?{meshid:v}:null; }
  if (sql.includes("FROM mesh_nodes")) { const v=db.nodes.get(a.join("|")); return v?{node:v.node,gkey:v.gkey}:null; }
  if (sql.includes("FROM mesh_users")) { const v=db.users.get(a[0]); return v?{muser:v}:null; }
  if (sql.includes("FROM orgs")) return {name:"Acme Ltd"};
  if (sql.includes("FROM devices")) return {id:a[0],sub:a[1],status:"active",pc_name:"PC-1"};
  return null; };
const run = async (env, sql, ...a) => {
  if (sql.includes("mesh_groups")) db.groups.set(a[0],a[1]);
  if (sql.includes("mesh_nodes")) db.nodes.set(a.slice(0,3).join("|"),{node:a[3],gkey:a[4]});
  if (sql.includes("mesh_users")) db.users.set(a[0],a[1]); };
const all = async()=>[];
const isSuper = (w)=>w==="boss@si.in";
const pcHelpAccess = async (env, who, d)=> d ? {assist:true} : null;
const audit = async (...a)=>audits.push(a);
const env = { MESH_URL:"https://help.shavi.in", MESH_USER:"SIadmin", MESH_KEY: crypto.randomBytes(80).toString("hex"),
  REQS:{ get:async k=>kv.get(k), put:async(k,v)=>kv.set(k,v), delete:async k=>kv.delete(k) } };
globalThis.SUPER_ADMINS=["boss@si.in"];
const f = new Function("one","run","all","isSuper","pcHelpAccess","audit", helpers + "\n" + src + "\nreturn {meshCookie, meshApplyPing, meshRoutes, meshNodeId};");
const M = f(one,run,all,isSuper,pcHelpAccess,audit);
let ok=0, bad=0; const t=(c,n)=>{ if(c) ok++; else { bad++; console.log("FAIL",n);} };
// 1. cookie decodes like MeshCentral's decodeCookie
const ck = await M.meshCookie(env,{u:"user//siadmin",a:3});
const key = Buffer.from(env.MESH_KEY,"hex");
const c = Buffer.from(ck.replace(/@/g,"+").replace(/\$/g,"/"),"base64");
const d = crypto.createDecipheriv("aes-256-gcm", key.slice(0,32), c.slice(0,12)); d.setAuthTag(c.slice(12,28));
const o = JSON.parse(d.update(c.slice(28),"binary","utf8")+d.final("utf8"));
t(o.u==="user//siadmin" && o.a===3 && Math.abs(o.time-Date.now()/1000)<5, "cookie decodes");
// 2. PC check-in: group made for org, consent set, install link
const out={}; await M.meshApplyPing(env,"pc",{sub:"s1",org_id:"o1"},"aaaaaaaaaaaaaaaaaaaaaaaa",{node:"ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789abcd+/"},out);
t(out.mesh && out.mesh.group==="NEW8" && out.mesh.install.includes("meshagents?id=4&meshid=NEW8"), "pc gets install link "+JSON.stringify(out));
t(sent.some(m=>m.action==="editmesh"&&m.meshid==="mesh//NEW8"&&m.consent===120), "pc group asks consent");
t(lastUrl.startsWith("https://help.shavi.in/control.ashx?auth="), "control url");
t(db.nodes.get("pc|s1|aaaaaaaaaaaaaaaaaaaaaaaa").node==="node//ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789abcd@$", "node stored normalised");
// 3. server heartbeat: existing Servers group reused
const o2={}; await M.meshApplyPing(env,"server",{sub:"s1"},"",{node:"node//SERVERNODEaaaaaaaaaaaaaaaaaaaaaa"},o2);
t(o2.mesh.group==="EXIST" && sent.some(m=>m.action==="editmesh"&&m.meshid==="mesh//EXIST"&&m.consent===71), "servers group reused, notify consent");
// 4. second check-in does not open the websocket
const n0=sent.length; await M.meshApplyPing(env,"pc",{sub:"s1",org_id:"o1"},"aaaaaaaaaaaaaaaaaaaaaaaa",null,{}); t(sent.length===n0,"cached group");
// 5. open as super
let r = await (await M.meshRoutes(env,"boss@si.in","/mesh/open","POST",{sub:"s1",pc:"aaaaaaaaaaaaaaaaaaaaaaaa"})).json();
t(r.ok && r.url.includes("/?login=") && r.url.includes("gotonode=ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789abcd@$") && r.url.endsWith("viewmode=11&hide=31"), "super open "+r.url);
// 6. open as local admin: helper user + device right, token for helper
const n1=sent.length;
r = await (await M.meshRoutes(env,"local@acme.in","/mesh/open","POST",{sub:"s1",pc:"aaaaaaaaaaaaaaaaaaaaaaaa"})).json();
const add=sent.slice(n1).find(m=>m.action==="adduser"), right=sent.slice(n1).find(m=>m.action==="adddeviceuser");
t(r.ok && add && /^sih-[0-9a-f]{16}$/.test(add.username) && right.rights===(8|512|2048) && right.userids[0]==="user//"+add.username, "helper user");
const tk = decodeURIComponent(/login=([^&]+)/.exec(r.url)[1]); const cc=Buffer.from(tk.replace(/@/g,"+").replace(/\$/g,"/"),"base64");
const dd=crypto.createDecipheriv("aes-256-gcm", key.slice(0,32), cc.slice(0,12)); dd.setAuthTag(cc.slice(12,28));
t(JSON.parse(dd.update(cc.slice(28),"binary","utf8")+dd.final("utf8")).u==="user//"+add.username, "helper token");
// 7. no node yet
r = await M.meshRoutes(env,"boss@si.in","/mesh/open","POST",{sub:"s1",pc:"bbbbbbbbbbbbbbbbbbbbbbbb"}); t(r.status===409,"not installed yet");
// 8. off without variables
const o3={}; await M.meshApplyPing({},"pc",{sub:"s1"},"x",null,o3); t(!o3.mesh,"off when unset");
console.log(ok,"passed",bad,"failed");
