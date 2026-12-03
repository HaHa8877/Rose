// Rose 换肤桥 —— Pengu Loader 插件（无界面）
// 两件事：
//   1. 盯住选人阶段，把当前英雄 + 选中的皮肤（含客户端显示的名字）推给注入器
//      （http://127.0.0.1:47312/?champ=&skin=&champname=&skinname=）。注入器用名字去
//      公共皮肤镜像把本机没有的 .fantome 下下来，然后建 overlay、起 runoverlay。
//   2. 解锁轮播里未拥有皮肤的预览，让玩家能点选。
(function roseSkinBridge() {
  const PUSH = "http://127.0.0.1:47312";
  const TAG = "[RoseSkinBridge]";
  const log = (...a) => console.log(TAG, ...a);

  let championId = 0;
  let skinId = 0;
  let phase = "";

  const champNames = new Map();   // championId -> "Aatrox"（alias，语言无关，和皮肤镜像目录同名）
  const skinNames = new Map();    // "champ/skin" -> "Odyssey Aatrox"

  // ---------- 名字表 ----------
  async function loadChampionNames() {
    if (champNames.size) return;
    try {
      const list = await fetch("/lol-game-data/assets/v1/champion-summary.json").then((r) => r.json());
      for (const c of list || []) {
        if (c && c.id > 0) champNames.set(Number(c.id), String(c.name || ""));
      }
      log("champion names", champNames.size);
    } catch (e) { log("champion names fail", e); }
  }

  async function rememberSkinNames(champion) {
    try {
      const list = await fetch("/lol-champ-select/v1/skin-carousel-skins").then((r) => r.json());
      for (const s of list || []) {
        if (!s || !s.id || !s.championId) continue;
        skinNames.set(`${s.championId}/${s.id}`, String(s.name || ""));
      }
    } catch (e) { log("skin names fail", e); }
  }

  function nameOf(cid, sid) {
    return [champNames.get(cid) || "", skinNames.get(`${cid}/${sid}`) || ""];
  }

  // ---------- 观察 LCU ----------
  function patchFetch() {
    if (window.__roseSkinPatched) return;
    window.__roseSkinPatched = true;
    const orig = window.fetch;
    window.fetch = async function (input, init) {
      const res = await orig.apply(this, arguments);
      try {
        const url = typeof input === "string" ? input : (input && input.url) || "";
        if (url.includes("/lol-champ-select/v1/session")) {
          res.clone().json().then(onSession).catch(() => {});
        } else if (url.includes("/lol-gameflow/v1/gameflow-phase")) {
          res.clone().json().then((p) => { phase = String(p || ""); onPhase(); }).catch(() => {});
        } else if (url.includes("/lol-champ-select/v1/skin-carousel-skins")) {
          return new Response(res.clone().then((r) => unlock(r)), {
            status: res.status, statusText: res.statusText, headers: res.headers,
          });
        }
      } catch (e) { /* ignore */ }
      return res;
    };
  }

  async function unlock(r) {
    try {
      const data = await r.json();
      const arr = Array.isArray(data) ? data : [];
      for (const s of arr) {
        if (s && s.ownership) s.ownership.owned = true;
        if (s && s.purchaseable === false) s.purchaseable = true;
        if (s && s.id && s.championId) skinNames.set(`${s.championId}/${s.id}`, String(s.name || ""));
      }
      return new Response(JSON.stringify(arr), {
        status: r.status, headers: { "Content-Type": "application/json" },
      });
    } catch {
      return r;
    }
  }

  function onSession(s) {
    try {
      const me = s.localPlayerCellId;
      const mine = (s.myTeam || []).find((c) => c.cellId === me) || (s.myTeam || [])[0];
      const cid = mine && Number(mine.championId || 0);
      const sid = mine && Number(mine.selectedSkinId || 0);
      const champChanged = cid && cid !== championId;
      const skinChanged = sid && sid !== skinId;
      if (champChanged) championId = cid;
      if (skinChanged) skinId = sid;
      if (champChanged || skinChanged) push(championId, skinId);
    } catch (e) { log("session parse fail", e); }
  }

  // 告诉注入器：哪个英雄、哪张皮肤、客户端上显示的名字。
  async function push(cid, sid) {
    if (!cid) return;
    await loadChampionNames();
    if (sid) await rememberSkinNames(cid);
    const [cn, sn] = sid ? nameOf(cid, sid) : [nameOf(cid, 0)[0], ""];
    const q = new URLSearchParams({ champ: String(cid) });
    if (sid) q.set("skin", String(sid));
    if (cn) { q.set("champname", cn); q.set("champalias", cn); }
    if (sn) q.set("skinname", sn);
    try {
      const t = await fetch(`${PUSH}/?${q.toString()}`).then((r) => r.text());
      log("push", cid, sid, cn, sn, t);
    } catch (e) { /* injector not up yet */ }
  }

  function onPhase() {
    // 每次阶段变化都重推：注入器按 champ/skin 去重（回 already），
    // 这样即使第一次推的时候注入器还没起来，也能自动补上。
    if (championId && /ChampSelect|FINALIZATION|PLANNING/.test(phase)) push(championId, skinId);
  }

  // ---------- 启动 ----------
  function boot() {
    patchFetch();
    loadChampionNames();
    setInterval(async () => {
      try {
        const r = await fetch("/lol-gameflow/v1/gameflow-phase").then((x) => x.json());
        phase = String(r || "");
        onPhase();
      } catch { }
      try {
        const s = await fetch("/lol-champ-select/v1/session").then((x) => (x.ok ? x.json() : null));
        if (s) onSession(s);
      } catch { }
    }, 2000);
    log("ready");
  }

  if (document.body) boot();
  else document.addEventListener("DOMContentLoaded", boot);
})();
